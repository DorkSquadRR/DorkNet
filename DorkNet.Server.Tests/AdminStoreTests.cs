using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DorkNet.Server.Data;
using DorkNet.Server.Services;
using DorkNet.Server.Services.Operations;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DorkNet.Server.Tests;

public sealed class AdminStoreTests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    private const string Store = "/api/admin/v1/store";

    [Fact]
    public async Task Colours_of_one_item_share_a_group_and_the_game_knows_what_it_can_show()
    {
        await factory.DbAsync(async db =>
        {
            db.StoreItems.Add(new() { Slug = "not-in-the-game", DisplayName = "Not in the game", Price = 1 });
            return await db.SaveChangesAsync();
        });
        var items = await ItemsAsync(await AdminAsync());
        var colours = items.Where(i => i.GetProperty("Color").ValueKind == JsonValueKind.String)
            .GroupBy(i => i.GetProperty("Group").GetString()).MaxBy(g => g.Count())!;
        Assert.True(colours.Count() > 5);
        Assert.Equal(colours.Count(), colours.Select(i => i.GetProperty("Color").GetString()).Distinct().Count());

        var own = items.Single(i => i.GetProperty("DisplayName").GetString() == "Not in the game");
        Assert.False(own.GetProperty("InGame").GetBoolean());
        Assert.False(own.GetProperty("BuiltIn").GetBoolean());
        Assert.True(colours.First().GetProperty("BuiltIn").GetBoolean());
        Assert.True(items.Count(i => i.GetProperty("InGame").GetBoolean()) > 1000);
    }

    [Fact]
    public async Task One_change_reaches_every_chosen_item_and_is_one_line_in_the_log()
    {
        var client = await AdminAsync();
        var ids = (await ItemsAsync(client)).Take(3).Select(Id).ToArray();
        var until = new DateTime(2099, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        await OkAsync(client, new { Ids = ids, Price = 250, CurrencyType = 2, IsActive = false, Storefront = "giftdrop:2", AvailableUntil = until, Name = "Three hats" });

        var changed = (await ItemsAsync(client)).Where(i => ids.Contains(Id(i))).ToList();
        Assert.All(changed, i =>
        {
            Assert.Equal(250, i.GetProperty("Price").GetInt64());
            Assert.False(i.GetProperty("IsActive").GetBoolean());
            Assert.Equal("giftdrop:2", i.GetProperty("Storefront").GetString());
            Assert.Equal(until, i.GetProperty("AvailableUntil").GetDateTime().ToUniversalTime());
        });

        // Only the end date goes; the rest stays.
        await OkAsync(client, new { Ids = ids, NoEnd = true });
        var after = (await ItemsAsync(client)).First(i => Id(i) == ids[0]);
        Assert.Equal(JsonValueKind.Null, after.GetProperty("AvailableUntil").ValueKind);
        Assert.Equal(250, after.GetProperty("Price").GetInt64());

        await using var scope = factory.Services.CreateAsyncScope();
        var log = await scope.ServiceProvider.GetRequiredService<DorkNetDbContext>().AdminActions
            .Where(a => a.Action == "change_store_items" && a.Reason.EndsWith("name=Three hats")).ToListAsync();
        Assert.StartsWith("count=3 active=0 price=250 currency=2 shelf=giftdrop:2 until=2099-01-02T03:04:05Z", Assert.Single(log).Reason);
    }

    [Fact]
    public async Task A_change_that_cannot_be_made_changes_nothing()
    {
        var client = await AdminAsync();
        var id = Id((await ItemsAsync(client)).Last());
        foreach (var bad in new object[]
        {
            new { Ids = Array.Empty<long>(), Price = 5 }, new { Ids = new[] { id }, Price = -1 },
            new { Ids = new[] { id }, CurrencyType = 7 }, new { Ids = new[] { id }, Storefront = "nowhere" },
        })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"{Store}/change", bad)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PostAsJsonAsync($"{Store}/change", new { Ids = new[] { id, 987_654_321 }, Price = 77 })).StatusCode);
        Assert.NotEqual(77, (await ItemsAsync(client)).Single(i => Id(i) == id).GetProperty("Price").GetInt64());
    }

    [Fact]
    public async Task Prices_stay_when_the_server_starts_again()
    {
        var client = await AdminAsync();
        var two = (await ItemsAsync(client)).Where(i => i.GetProperty("InGame").GetBoolean()).TakeLast(2).Select(Id).ToArray();
        await OkAsync(client, new { Ids = new[] { two[0] }, Price = 400 });
        await OkAsync(client, new { Ids = new[] { two[1] }, Price = 0 });
        await using (var scope = factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<StoreService>().SeedAsync();
        var items = await ItemsAsync(client);
        Assert.Equal(400, items.Single(i => Id(i) == two[0]).GetProperty("Price").GetInt64());
        Assert.Equal(0, items.Single(i => Id(i) == two[1]).GetProperty("Price").GetInt64());
    }

    [Fact]
    public async Task Buying_counts_as_a_sale_and_never_costs_more_than_the_shop_showed()
    {
        var client = await AdminAsync();
        var two = (await ItemsAsync(client)).Where(i => i.GetProperty("InGame").GetBoolean() && i.GetProperty("Category").GetString() == "weapon").Select(Id).Take(2).ToArray();
        var id = two[0];
        await OkAsync(client, new { Ids = two, Price = 30, IsActive = true });
        var (buyer, game) = await PlayerAsync("api");
        await using (var scope = factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<LevelService>().GrantCurrencyAsync(buyer.PlayerId, 2, 1000, "test");
        async Task<long> Balance()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<LevelService>().GetBalanceAsync(buyer.PlayerId, 2);
        }
        // The client shows a message for each code: 2 not enough, 4 not
        // available, 6 the price has changed.
        async Task<int> BuyAsync(int currency, int shown)
        {
            using var response = await game.PostAsJsonAsync("/api/storefronts/v2/buyItem",
                new { StorefrontType = 3, PurchasableItemId = id, CurrencyType = currency, RequestedPrice = shown });
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            return body.GetProperty("BalanceUpdates")[0].GetProperty("UpdateResponse").GetInt32();
        }
        var start = await Balance();

        // The shop was loaded when it still cost 10.
        Assert.Equal(6, await BuyAsync(currency: 2, shown: 10));
        Assert.Equal(start, await Balance());
        // The item names its own currency, whatever the request says, and
        // a member pays 27 for 30.
        Assert.Equal(0, await BuyAsync(currency: 1, shown: 30));
        Assert.Equal(start - 27, await Balance());

        // Another one: the first can't be bought a second time.
        id = two[1];
        await OkAsync(client, new { Ids = new[] { id }, Price = 1_000_000 });
        Assert.Equal(2, await BuyAsync(currency: 2, shown: 1_000_000));

        await OkAsync(client, new { Ids = new[] { id }, AvailableUntil = DateTime.UtcNow.AddMinutes(-1) });
        Assert.Equal(4, await BuyAsync(currency: 2, shown: 1_000_000));
        Assert.Equal(start - 27, await Balance());

        await factory.Services.GetRequiredService<OperationsWorker>().SaveAsync();
        Assert.Equal(1, (await ItemsAsync(client)).Single(i => Id(i) == two[0]).GetProperty("Bought").GetInt32());
    }

    private static long Id(JsonElement item) => item.GetProperty("Id").GetInt64();

    private static async Task<List<JsonElement>> ItemsAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>(Store)).GetProperty("Items").EnumerateArray()];

    private static async Task OkAsync(HttpClient client, object change) =>
        (await client.PostAsJsonAsync($"{Store}/change", change)).EnsureSuccessStatusCode();

    private async Task<HttpClient> AdminAsync()
    {
        var (session, client) = await PlayerAsync("admin");
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        (await db.Players.FirstAsync(p => p.Id == session.PlayerId)).IsAdmin = true;
        await db.SaveChangesAsync();
        return client;
    }

    private async Task<(GameClientSession Session, HttpClient Client)> PlayerAsync(string host)
    {
        using var setup = factory.CreateClient();
        var session = await GameClientSessionFactory.CreateAsync(setup, factory.ApexDomain);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"http://{host}.{factory.ApexDomain}") });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-DorkNet-Version", "march_2023_03_21");
        return (session, client);
    }
}
