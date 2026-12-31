using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DorkNet.Server.Tests;

/// <summary>What a room sells: free for its owners, and paid out the way the
/// Earnings page of the room's settings says.</summary>
public sealed class RoomEarningsTests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    private sealed record Shop(long RoomId, GameClientSession Owner, GameClientSession CoOwner,
        GameClientSession Buyer, Guid Consumable, long Key, Guid Offer);

    [Fact]
    public async Task Owners_get_everything_of_their_room_for_free_and_nobody_else_does()
    {
        var shop = await OpenAsync(price: 10);

        foreach (var who in new[] { shop.Owner, shop.CoOwner })
        {
            var before = await TokensAsync(who);
            Assert.Equal(0, await BuyConsumableAsync(shop, who, 0));
            // Whoever made a key has it already.
            if (who == shop.CoOwner) Assert.True(await BuyKeyAsync(shop, who, 0));
            Assert.True(await BuyCurrencyAsync(shop, who, 0));
            Assert.Equal(before, await TokensAsync(who));
        }

        var had = await TokensAsync(shop.Buyer);
        Assert.NotEqual(0, await BuyConsumableAsync(shop, shop.Buyer, 0));
        Assert.False(await BuyKeyAsync(shop, shop.Buyer, 0));
        Assert.False(await BuyCurrencyAsync(shop, shop.Buyer, 0));
        Assert.Equal(had, await TokensAsync(shop.Buyer));
    }

    [Fact]
    public async Task Sales_are_shared_equally_and_the_odd_token_is_the_creators()
    {
        var shop = await OpenAsync(price: 11);
        var (owner, coOwner, buyer) = (await TokensAsync(shop.Owner), await TokensAsync(shop.CoOwner), await TokensAsync(shop.Buyer));

        Assert.Equal(0, await BuyConsumableAsync(shop, shop.Buyer, 11));
        Assert.True(await BuyKeyAsync(shop, shop.Buyer, 11));
        Assert.True(await BuyCurrencyAsync(shop, shop.Buyer, 11));

        Assert.Equal(buyer - 33, await TokensAsync(shop.Buyer));
        Assert.Equal(owner + 18, await TokensAsync(shop.Owner));
        Assert.Equal(coOwner + 15, await TokensAsync(shop.CoOwner));
    }

    [Fact]
    public async Task Sales_follow_the_creators_own_shares()
    {
        var shop = await OpenAsync(price: 10);

        Assert.NotEqual(HttpStatusCode.OK, await ShareAsync(shop, shop.CoOwner, 0, 100));
        Assert.NotEqual(HttpStatusCode.OK, await ShareAsync(shop, shop.Owner, 50, 80));
        Assert.NotEqual(HttpStatusCode.OK, await ShareAsync(shop, shop.Owner, 150, -50));
        Assert.Equal(HttpStatusCode.OK, await ShareAsync(shop, shop.Owner, 30, 70));

        var (owner, coOwner) = (await TokensAsync(shop.Owner), await TokensAsync(shop.CoOwner));
        Assert.Equal(0, await BuyConsumableAsync(shop, shop.Buyer, 10));

        Assert.Equal(owner + 3, await TokensAsync(shop.Owner));
        Assert.Equal(coOwner + 7, await TokensAsync(shop.CoOwner));
    }

    /// <summary>Messages 210, 211 and 212.</summary>
    [Fact]
    public async Task Owners_hear_when_the_split_changes()
    {
        var shop = await OpenAsync(price: 10);
        foreach (var _ in new[] { 1, 2 })
            await ShareAsync(shop, shop.Owner, 30, 70);
        Assert.Equal([212], await NoticesAsync(shop.CoOwner));

        using var coOwner = Client(shop.CoOwner, "rooms");
        (await coOwner.PutAsync($"/rooms/{shop.RoomId}/roles/{shop.CoOwner.PlayerId}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["role"] = "0" }))).EnsureSuccessStatusCode();
        Assert.Equal([211], await NoticesAsync(shop.Owner));

        async Task<List<int>> NoticesAsync(GameClientSession player)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return [.. scope.ServiceProvider.GetRequiredService<DorkNetDbContext>().Messages
                .Where(m => m.RecipientPlayerId == player.PlayerId && m.RoomId == shop.RoomId && m.Type >= 210 && m.Type <= 212)
                .Select(m => m.Type)];
        }
    }

    [Fact]
    public async Task The_storefront_list_has_everything_the_room_sells()
    {
        var shop = await OpenAsync(price: 10);
        Guid shirt, key;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            var shown = new CustomAvatarItemEntity { CreatorPlayerId = shop.CoOwner.PlayerId, Name = "Shirt", IsPublic = true, ItemType = 1 };
            db.AddRange(shown,
                new CustomAvatarItemEntity { CreatorPlayerId = shop.CoOwner.PlayerId, Name = "Secret" },
                new CustomAvatarItemEntity { CreatorPlayerId = shop.Buyer.PlayerId, Name = "Not theirs", IsPublic = true, ItemType = 1 },
                new RoomConsumableEntity { RoomId = shop.RoomId, CreatorPlayerId = shop.Owner.PlayerId, Name = "Gone", IsDeleted = true });
            await db.SaveChangesAsync();
            shirt = shown.PublicId;
            key = Guid.Parse(db.RoomKeys.Single(k => k.Id == shop.Key).ReplicationId);
        }
        using var client = Client(shop.Owner, "econ");

        var all = await client.GetFromJsonAsync<JsonElement>($"/api/ugcPurchasables/v1/items/room/{shop.RoomId}");
        Assert.Equal(
            [(0, key, "Key"), (1, shop.Consumable, "Cola"), (2, shop.Offer, "Bag"), (3, shirt, "Shirt")],
            all.EnumerateArray().Select(Line));
        // The client drops what doesn't belong to the room it is in.
        Assert.All(all.EnumerateArray(), line => Assert.Equal(shop.RoomId, line.GetProperty("RoomId").GetInt64()));

        using var some = await client.PostAsJsonAsync("/api/ugcPurchasables/v1/items/bulk", new Dictionary<string, object>
        {
            ["RoomId"] = shop.RoomId,
            ["Ids"] = new[] { new { itemType = 2, itemId = shop.Offer }, new { itemType = 1, itemId = Guid.NewGuid() } },
        });
        Assert.Equal([(2, shop.Offer, "Bag")],
            (await some.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().Select(Line));

        static (int, Guid, string?) Line(JsonElement line) =>
            (line.GetProperty("ItemType").GetInt32(), line.GetProperty("ItemId").GetGuid(), line.GetProperty("Name").GetString());
    }

    [Fact]
    public async Task Sales_at_the_same_moment_all_count_and_nobody_spends_what_they_don_t_have()
    {
        var shop = await OpenAsync(price: 10);
        using var setup = Client(null, "api");
        var other = await GameClientSessionFactory.CreateAsync(setup, factory.ApexDomain);
        var people = new[] { shop.Owner, shop.CoOwner, shop.Buyer, other };
        // Enough for three of the five.
        await using (var scope = factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<DorkNetDbContext>().CurrencyBalances
                .Where(c => c.PlayerId == shop.Buyer.PlayerId && c.CurrencyType == 2)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Balance, 35));
        var before = new List<long>();
        foreach (var who in people) before.Add(await TokensAsync(who));

        var bought = await Task.WhenAll(
            Enumerable.Range(0, 5).Select(i => i % 2 == 0
                ? BuyCurrencyAsync(shop, shop.Buyer, 10)
                : BuyConsumableAsync(shop, shop.Buyer, 10).ContinueWith(status => status.Result == 0))
            .Concat(Enumerable.Range(0, 3).Select(_ => BuyCurrencyAsync(shop, other, 10))));

        Assert.Equal((3, 3), (bought[..5].Count(ok => ok), bought[5..].Count(ok => ok)));
        var after = new List<long>();
        foreach (var who in people) after.Add(await TokensAsync(who));
        Assert.Equal([30, 30, -30, -30], after.Zip(before, (now, then) => now - then));
    }

    [Fact]
    public async Task A_sale_that_isn_t_paid_in_tokens_earns_none()
    {
        var shop = await OpenAsync(price: 40);
        await using var scope = factory.Services.CreateAsyncScope();
        var level = scope.ServiceProvider.GetRequiredService<LevelService>();
        await scope.ServiceProvider.GetRequiredService<DorkNetDbContext>().RoomCurrencyPurchaseOffers
            .Where(o => o.PublicId == shop.Offer).ExecuteUpdateAsync(s => s.SetProperty(o => o.CurrencyType, 1));
        await level.GrantCurrencyAsync(shop.Buyer.PlayerId, 1, 100, "test-seed");
        var before = await level.GetBalanceAsync(shop.Owner.PlayerId, 2);

        Assert.True(await BuyCurrencyAsync(shop, shop.Buyer, 40));
        Assert.Equal(60, await level.GetBalanceAsync(shop.Buyer.PlayerId, 1));
        Assert.Equal(before, await level.GetBalanceAsync(shop.Owner.PlayerId, 2));
    }

    [Fact]
    public async Task A_new_or_changed_currency_is_told_to_the_game()
    {
        var shop = await OpenAsync(price: 5);
        var (server, hub) = CapturingHubContext.Attach(factory);
        using var client = Client(shop.Owner, "econ", server);
        var me = CapturingHubContext.PlayerGroup(shop.Owner.PlayerId);

        using var made = await client.PostAsync("/api/roomcurrencies/v1/createCurrency", Form(
            ("RoomId", $"{shop.RoomId}"), ("Name", "Coins"), ("Description", "Shiny coins"), ("Limit", "600")));
        var id = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value").GetProperty("CurrencyId").GetGuid();
        Assert.Equal(id, Assert.Single(hub.To(me, "RoomCurrencyCreated")).Msg.GetProperty("CurrencyId").GetGuid());

        using var changed = await client.PostAsync("/api/roomcurrencies/v1/updateCurrency", Form(
            ("CurrencyId", $"{id}"), ("Name", "Cellar coins"), ("Limit", "700")));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var push = Assert.Single(hub.To(me, "RoomCurrencyModified")).Msg;
        Assert.Equal((id, "Cellar coins", 700L, shop.RoomId), (push.GetProperty("CurrencyId").GetGuid(),
            push.GetProperty("Name").GetString(), push.GetProperty("Limit").GetInt64(), push.GetProperty("RoomId").GetInt64()));

        static FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
            new(fields.ToDictionary(f => f.Key, f => f.Value));
    }

    [Fact]
    public async Task Only_those_who_run_the_room_hand_out_its_currency()
    {
        var shop = await OpenAsync(price: 10);
        var other = await OpenAsync(price: 10);
        var (shells, theirs) = (await CurrencyAsync(shop), await CurrencyAsync(other));

        // One that isn't allowed doesn't cost the others theirs.
        var answers = await AwardAsync(shop.CoOwner, (theirs, 5), (shells, 5), (Guid.NewGuid(), 5), (shells, 2));
        Assert.Equal(["forbidden", null, "currency_not_found", null], answers!);
        Assert.Equal(7, await HasAsync(shells));
        Assert.Equal(0, await HasAsync(theirs));

        Assert.Equal(["forbidden"], (await AwardAsync(shop.Buyer, (shells, 100)))!);
        Assert.Null(await AwardAsync(shop.Owner, [.. Enumerable.Repeat((shells, 1L), 501)]));
        Assert.Equal(7, await HasAsync(shells));

        async Task<Guid> CurrencyAsync(Shop of)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<DorkNetDbContext>().RoomCurrencies
                .Where(c => c.RoomId == of.RoomId).Select(c => c.PublicId).SingleAsync();
        }
        async Task<long> HasAsync(Guid currency)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            return await db.RoomCurrencyBalances.Where(b => b.PlayerId == shop.Buyer.PlayerId
                && db.RoomCurrencies.Any(c => c.Id == b.RoomCurrencyId && c.PublicId == currency)).SumAsync(b => b.Balance);
        }
        async Task<List<string?>?> AwardAsync(GameClientSession who, params (Guid Currency, long Amount)[] awards)
        {
            using var client = Client(who, "api");
            using var answer = await client.PostAsJsonAsync("/api/roomcurrencies/v1/awardCurrency/bulk", awards.Select(a =>
                new { CurrencyId = a.Currency, RecipientId = shop.Buyer.PlayerId, a.Amount, TransactionId = Guid.NewGuid() }));
            if (answer.StatusCode == HttpStatusCode.BadRequest) return null;
            answer.EnsureSuccessStatusCode();
            return (await answer.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()
                .Select(a => (TestHelpers.Prop(a, "Success").GetBoolean(), TestHelpers.Prop(a, "Error").GetString()))
                .Select(a => a.Item1 ? null : a.Item2).ToList();
        }
    }

    private async Task<Shop> OpenAsync(int price)
    {
        using var setup = Client(null, "api");
        var owner = await GameClientSessionFactory.CreateAsync(setup, factory.ApexDomain);
        var coOwner = await GameClientSessionFactory.CreateAsync(setup, factory.ApexDomain);
        var buyer = await GameClientSessionFactory.CreateAsync(setup, factory.ApexDomain);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        var room = new RoomEntity
        {
            Name = $"Shop{Guid.NewGuid():N}"[..20],
            CreatorPlayerId = owner.PlayerId,
            ImageName = RoomService.DefaultRoomImageName,
            Accessibility = 1,
        };
        db.Rooms.Add(room);
        await db.SaveChangesAsync();
        db.RoomRoles.Add(new RoomRoleEntity
        {
            RoomId = room.Id, PlayerId = coOwner.PlayerId, Role = RoomRoleRules.StoredCoOwner, Accepted = true,
        });
        var consumable = new RoomConsumableEntity { RoomId = room.Id, CreatorPlayerId = owner.PlayerId, Name = "Cola", Price = price };
        var key = new RoomKeyEntity { RoomId = room.Id, CreatorPlayerId = owner.PlayerId, Name = "Key", Price = price };
        var currency = new RoomCurrencyEntity { RoomId = room.Id, CreatorPlayerId = owner.PlayerId, Name = "Shells" };
        db.AddRange(consumable, key, currency);
        await db.SaveChangesAsync();
        var offer = new RoomCurrencyPurchaseOfferEntity { RoomCurrencyId = currency.Id, Name = "Bag", Amount = 5, Price = price };
        db.Add(offer);
        await db.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<LevelService>().GrantCurrencyAsync(buyer.PlayerId, 2, 100, "test-seed");
        return new Shop(room.Id, owner, coOwner, buyer, consumable.PublicId, key.Id, offer.PublicId);
    }

    private async Task<int> BuyConsumableAsync(Shop shop, GameClientSession who, int price)
    {
        using var client = Client(who, "api");
        using var answer = await client.PostAsJsonAsync(
            $"/api/roomconsumables/v1/roomconsumable/{shop.Consumable}/purchase/tokens", new Dictionary<string, object?>
            {
                ["ConcurrencyCodes"] = new Dictionary<string, object?>
                {
                    ["CurrentConcurrencyCode"] = null, ["NewConcurrencyCode"] = Guid.NewGuid(),
                },
                ["ExpectedPriceAndCurrency"] = new Dictionary<string, object?> { ["Price"] = price, ["CurrencyId"] = null },
            });
        var body = await answer.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("OperationResult").GetProperty("Status").GetInt32();
    }

    private async Task<bool> BuyKeyAsync(Shop shop, GameClientSession who, int price)
    {
        using var client = Client(who, "api");
        await client.GetAsync($"/api/storefronts/v1/buyRoomKey?roomKeyId={shop.Key}&requestedPrice={price}");
        await using var scope = factory.Services.CreateAsyncScope();
        return scope.ServiceProvider.GetRequiredService<DorkNetDbContext>().RoomKeyPurchases
            .Any(p => p.RoomKeyId == shop.Key && p.PlayerId == who.PlayerId && p.PaidPrice == price);
    }

    private async Task<bool> BuyCurrencyAsync(Shop shop, GameClientSession who, int price)
    {
        using var client = Client(who, "api");
        using var answer = await client.PostAsync("/api/roomCurrencies/v2/purchase", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["PurchaseOfferId"] = shop.Offer.ToString(), ["RequestedAmount"] = "5", ["RequestedPrice"] = $"{price}",
            }));
        var body = await answer.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("success", out var ok) && ok.GetBoolean();
    }

    private async Task<HttpStatusCode> ShareAsync(Shop shop, GameClientSession who, int owner, int coOwner)
    {
        using var client = Client(who, "api");
        using var answer = await client.PostAsJsonAsync("/api/roomEarningsDistributions/v1/earningsDistribution",
            new Dictionary<string, object>
            {
                ["RoomId"] = shop.RoomId,
                ["EarningsDistributionMethod"] = RoomEarningsService.MethodCustom,
                ["EarningsDistributionMapping"] = new Dictionary<string, int>
                {
                    [$"{shop.Owner.PlayerId}"] = owner, [$"{shop.CoOwner.PlayerId}"] = coOwner,
                },
            });
        var body = await answer.Content.ReadAsStringAsync();
        return answer.IsSuccessStatusCode && body.Contains("\"success\":false") ? HttpStatusCode.BadRequest : answer.StatusCode;
    }

    private async Task<long> TokensAsync(GameClientSession who)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<LevelService>().GetBalanceAsync(who.PlayerId, 2);
    }

    private HttpClient Client(GameClientSession? session, string service, WebApplicationFactory<Program>? server = null)
    {
        var client = (server ?? factory).CreateClient(new() { AllowAutoRedirect = false });
        client.BaseAddress = new Uri($"http://{service}.{factory.ApexDomain}");
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-DorkNet-Version", "march_2023_03_21");
        if (session is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return client;
    }
}
