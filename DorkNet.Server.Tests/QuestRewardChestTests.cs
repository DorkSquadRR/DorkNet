using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DorkNet.Server.Tests;

/// <summary>
/// The end-of-quest reward chest is the gifts/generate + gifts/consume
/// flow. This covers the load-bearing new behaviour: a gift stamped with
/// a <c>SourceStoreItemId</c> (how quest chests are built) grants exactly
/// that store item to the player's inventory when the box is opened,
/// regardless of item kind. (The room-keyed pick itself is data-driven
/// via data/quest_rewards.json and exercised once real per-quest lists
/// are configured.)
/// </summary>
public sealed class QuestRewardChestTests : IClassFixture<DorkNetServerFactory>
{
    private readonly DorkNetServerFactory _factory;

    public QuestRewardChestTests(DorkNetServerFactory factory) => _factory = factory;

    [Fact]
    public async Task Consuming_quest_chest_grants_backing_item()
    {
        using var setup = ApiClient();
        var player = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);

        long giftId;
        string wardrobeGuid;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            var item = await db.StoreItems.FirstAsync(i => i.IsActive && i.Slug.StartsWith("wardrobe-"));
            wardrobeGuid = item.Slug["wardrobe-".Length..];

            var gift = new GiftPackageEntity
            {
                RecipientPlayerId = player.PlayerId,
                AvatarItemType = 0,
                AvatarItemDescOrHairDyeDesc = wardrobeGuid + ",,,",
                Message = "You earned it!",
                SourceStoreItemId = item.Id,
                IsValid = true,
            };
            db.GiftPackages.Add(gift);
            await db.SaveChangesAsync();
            giftId = gift.Id;
        }

        using var client = ApiClient(player);
        using var consume = await client.PostAsync($"/api/avatar/v2/gifts/consume/{giftId}",
            new StringContent("{}", Encoding.UTF8, "application/json"));
        consume.EnsureSuccessStatusCode();

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            var avatar = await db.Avatars.FirstOrDefaultAsync(a => a.PlayerId == player.PlayerId);
            Assert.NotNull(avatar);
            var inv = JsonSerializer.Deserialize<List<string>>(avatar!.InventoryJson) ?? new();
            Assert.Contains(wardrobeGuid, inv);

            var gift = await db.GiftPackages.FirstAsync(g => g.Id == giftId);
            Assert.True(gift.Consumed);
        }
    }

    [Fact]
    public async Task Consuming_is_idempotent_and_does_not_double_grant()
    {
        using var setup = ApiClient();
        var player = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);

        long giftId;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            var item = await db.StoreItems.FirstAsync(i => i.IsActive && i.Slug.StartsWith("wardrobe-"));
            var gift = new GiftPackageEntity
            {
                RecipientPlayerId = player.PlayerId,
                AvatarItemType = 0,
                AvatarItemDescOrHairDyeDesc = item.Slug["wardrobe-".Length..] + ",,,",
                SourceStoreItemId = item.Id,
                IsValid = true,
            };
            db.GiftPackages.Add(gift);
            await db.SaveChangesAsync();
            giftId = gift.Id;
        }

        using var client = ApiClient(player);
        for (var i = 0; i < 2; i++)
        {
            using var r = await client.PostAsync($"/api/avatar/v2/gifts/consume/{giftId}",
                new StringContent("{}", Encoding.UTF8, "application/json"));
            r.EnsureSuccessStatusCode();
        }

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            var avatar = await db.Avatars.FirstAsync(a => a.PlayerId == player.PlayerId);
            var inv = JsonSerializer.Deserialize<List<string>>(avatar.InventoryJson) ?? new();
            // The wardrobe guid appears exactly once despite two consumes.
            Assert.Equal(inv.Distinct().Count(), inv.Count);
        }
    }

    public static TheoryData<string> NotClothes => new()
    {
        "consumable-foodconsumable-rootbeer",
        "hairdye-orange",
        "equipment-skin:[MakerPen]:BGhlN3FKGEy6w-vwc28V4A",
    };

    /// <summary>A skin, food or hair dye used to be written into the clothes
    /// list, which it replaced: the player lost everything they owned.</summary>
    [Theory]
    [MemberData(nameof(NotClothes))]
    public async Task A_reward_that_is_not_clothing_leaves_the_wardrobe_alone(string slug)
    {
        using var setup = ApiClient();
        var player = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        var before = await WardrobeAsync(db, player.PlayerId);
        Assert.NotEmpty(before);

        var item = await db.StoreItems.AsNoTracking().FirstAsync(i => i.Slug == slug);
        var gift = new GiftPackageEntity
        {
            RecipientPlayerId = player.PlayerId, SourceStoreItemId = item.Id, IsValid = true,
        };
        db.GiftPackages.Add(gift);
        await db.SaveChangesAsync();
        using var client = ApiClient(player);
        using (var consume = await client.PostAsync($"/api/avatar/v2/gifts/consume/{gift.Id}",
                   new StringContent("{}", Encoding.UTF8, "application/json")))
            consume.EnsureSuccessStatusCode();

        Assert.Equal(before, await WardrobeAsync(db, player.PlayerId));
        Assert.Equal(1, await db.PlayerInventory.CountAsync(p => p.PlayerId == player.PlayerId && p.ItemSlug == slug));
    }

    /// <summary>The bug left lists like this behind. Whatever is still in one
    /// has to survive the next piece of clothing.</summary>
    [Fact]
    public async Task Clothes_in_a_list_with_quantities_are_kept()
    {
        using var setup = ApiClient();
        var player = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        var (old, won) = (Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        await db.Avatars.Where(a => a.PlayerId == player.PlayerId).ExecuteUpdateAsync(s =>
            s.SetProperty(a => a.InventoryJson, $$"""[{"itemId":"wardrobe-{{old}}","quantity":1}]"""));
        var gift = new GiftPackageEntity { RecipientPlayerId = player.PlayerId, AvatarItemType = 0, AvatarItemDescOrHairDyeDesc = won + ",,," };
        db.GiftPackages.Add(gift);
        await db.SaveChangesAsync();

        using var client = ApiClient(player);
        using (var consume = await client.PostAsync($"/api/avatar/v2/gifts/consume/{gift.Id}",
                   new StringContent("{}", Encoding.UTF8, "application/json")))
            consume.EnsureSuccessStatusCode();

        Assert.Equal([old, won], await WardrobeAsync(db, player.PlayerId));
    }

    /// <summary>Accounts that already lost their clothes get them back at the
    /// next start, and the skins and food that took their place become usable.
    /// Wardrobes that are fine, and repaired ones, are not touched.</summary>
    [Fact]
    public async Task Damaged_wardrobes_are_repaired_once()
    {
        using var setup = ApiClient();
        var listed = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        var emptied = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        var fine = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<StoreService>();
        await store.RepairWardrobesAsync(); // what other tests left behind
        var starters = JsonSerializer.Deserialize<List<string>>(PlayerService.StarterInventoryJson)!;
        var skin = await db.StoreItems.Where(s => s.Slug.StartsWith("equipment-skin:")).Select(s => s.Slug).FirstAsync();
        const string food = "consumable-foodconsumable-rootbeer";
        Assert.True(StoreService.TryGetHairDyePayload("hairdye-orange", out var dye));
        var (won, given, fromBox, closed) =
            (Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), $"{Guid.NewGuid()},Swatch-1,Mask-2,", Guid.NewGuid().ToString());

        async Task SetAsync(long playerId, string json) => await db.Avatars.Where(a => a.PlayerId == playerId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.InventoryJson, json));
        await SetAsync(listed.PlayerId, $$"""
            [{"itemId":"wardrobe-{{won}}","quantity":1},{"itemId":"{{given}}","quantity":2},
             {"itemId":"{{skin}}","quantity":3},{"itemId":"{{food}}","quantity":4},{"itemId":"hairdye-orange","quantity":2},
             {"itemId":"equipment-skin:[Gone]:{{closed}}","quantity":1},{"itemId":"consumable-gone","quantity":6}]
            """);
        await SetAsync(emptied.PlayerId, $$"""["{{won}}"]""");
        db.PlayerInventory.Add(new PlayerInventoryEntity { PlayerId = listed.PlayerId, ItemSlug = food, Quantity = 1 });
        db.GiftPackages.AddRange(
            new GiftPackageEntity { RecipientPlayerId = emptied.PlayerId, Consumed = true, AvatarItemType = 0, AvatarItemDescOrHairDyeDesc = fromBox },
            new GiftPackageEntity { RecipientPlayerId = emptied.PlayerId, Consumed = true, AvatarItemType = 1, AvatarItemDescOrHairDyeDesc = dye },
            new GiftPackageEntity { RecipientPlayerId = emptied.PlayerId, AvatarItemType = 0, AvatarItemDescOrHairDyeDesc = closed + ",,," });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var untouched = await WardrobeAsync(db, fine.PlayerId);

        for (var start = 0; start < 2; start++)
        {
            Assert.Equal(start == 0 ? 2 : 0, await store.RepairWardrobesAsync());
            Assert.Equal([.. starters, won, given], await WardrobeAsync(db, listed.PlayerId));
            Assert.Equal([.. starters, won, fromBox], await WardrobeAsync(db, emptied.PlayerId));
            Assert.Equal(untouched, await WardrobeAsync(db, fine.PlayerId));
            var bag = await db.PlayerInventory.AsNoTracking().Where(p => p.PlayerId == listed.PlayerId)
                .ToDictionaryAsync(p => p.ItemSlug, p => p.Quantity);
            Assert.Equal((1, 5, 1), (bag[skin], bag[food], bag["hairdye-orange"]));
            // Not in the store any more, but still no clothes.
            Assert.Equal((1, 6, 5), (bag[$"equipment-skin:[Gone]:{closed}"], bag["consumable-gone"], bag.Count));
            var emptiedBag = await db.PlayerInventory.AsNoTracking().SingleAsync(p => p.PlayerId == emptied.PlayerId);
            Assert.Equal(("hairdye-orange", 1), (emptiedBag.ItemSlug, emptiedBag.Quantity));
        }
    }

    /// <summary>The same box opened several times at one moment gives its food
    /// once.</summary>
    [Fact]
    public async Task A_box_opened_twice_at_once_gives_its_food_once()
    {
        using var setup = ApiClient();
        var player = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        const string food = "consumable-foodconsumable-rootbeer";
        var gift = new GiftPackageEntity
        {
            RecipientPlayerId = player.PlayerId,
            SourceStoreItemId = await db.StoreItems.Where(s => s.Slug == food).Select(s => s.Id).SingleAsync(),
        };
        db.GiftPackages.Add(gift);
        await db.SaveChangesAsync();
        using var client = ApiClient(player);

        await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            using var consume = await client.PostAsync($"/api/avatar/v2/gifts/consume/{gift.Id}",
                new StringContent("{}", Encoding.UTF8, "application/json"));
            consume.EnsureSuccessStatusCode();
        }));

        Assert.Equal(1, (await db.PlayerInventory.SingleAsync(p => p.PlayerId == player.PlayerId && p.ItemSlug == food)).Quantity);
    }

    /// <summary>Different boxes with the same food, opened at one moment, all
    /// count.</summary>
    [Fact]
    public async Task Boxes_opened_at_once_all_give_their_food()
    {
        using var setup = ApiClient();
        var player = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        const string food = "consumable-foodconsumable-rootbeer";
        var item = await db.StoreItems.Where(s => s.Slug == food).Select(s => s.Id).SingleAsync();
        var gifts = Enumerable.Range(0, 5)
            .Select(_ => new GiftPackageEntity { RecipientPlayerId = player.PlayerId, SourceStoreItemId = item }).ToList();
        db.PlayerInventory.Add(new PlayerInventoryEntity { PlayerId = player.PlayerId, ItemSlug = food, Quantity = 1 });
        db.GiftPackages.AddRange(gifts);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        using var client = ApiClient(player);

        await Task.WhenAll(gifts.Select(async gift =>
        {
            using var body = new StringContent("{}", Encoding.UTF8, "application/json");
            using var consume = await client.PostAsync($"/api/avatar/v2/gifts/consume/{gift.Id}", body);
            consume.EnsureSuccessStatusCode();
        }));

        Assert.Equal(6, (await db.PlayerInventory.SingleAsync(p => p.PlayerId == player.PlayerId && p.ItemSlug == food)).Quantity);
    }

    /// <summary>Also when the player had none of it yet.</summary>
    [Fact]
    public async Task First_boxes_opened_at_once_all_give_their_food()
    {
        using var setup = ApiClient();
        var player = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        const string food = "consumable-foodconsumable-rootbeer";
        var item = await db.StoreItems.Where(s => s.Slug == food).Select(s => s.Id).SingleAsync();
        var gifts = Enumerable.Range(0, 5)
            .Select(_ => new GiftPackageEntity { RecipientPlayerId = player.PlayerId, SourceStoreItemId = item }).ToList();
        db.GiftPackages.AddRange(gifts);
        await db.SaveChangesAsync();
        using var client = ApiClient(player);

        await Task.WhenAll(gifts.Select(async gift =>
        {
            using var consume = await client.PostAsync($"/api/avatar/v2/gifts/consume/{gift.Id}",
                new StringContent("{}", Encoding.UTF8, "application/json"));
            consume.EnsureSuccessStatusCode();
        }));

        Assert.Equal(5, (await db.PlayerInventory.SingleAsync(p => p.PlayerId == player.PlayerId && p.ItemSlug == food)).Quantity);
    }

    /// <summary>A box with a hair dye gives the dye, once, and no clothes.</summary>
    [Fact]
    public async Task A_hair_dye_from_a_box_is_not_clothing()
    {
        using var setup = ApiClient();
        var player = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        Assert.True(StoreService.TryGetHairDyePayload("hairdye-orange", out var dye));
        var before = await WardrobeAsync(db, player.PlayerId);
        using var client = ApiClient(player);

        for (var box = 0; box < 2; box++)
        {
            var gift = new GiftPackageEntity { RecipientPlayerId = player.PlayerId, AvatarItemType = 1, AvatarItemDescOrHairDyeDesc = dye };
            db.GiftPackages.Add(gift);
            await db.SaveChangesAsync();
            using var consume = await client.PostAsync($"/api/avatar/v2/gifts/consume/{gift.Id}",
                new StringContent("{}", Encoding.UTF8, "application/json"));
            consume.EnsureSuccessStatusCode();
        }

        Assert.Equal(before, await WardrobeAsync(db, player.PlayerId));
        Assert.Equal(1, (await db.PlayerInventory.SingleAsync(p => p.PlayerId == player.PlayerId && p.ItemSlug == "hairdye-orange")).Quantity);
    }

    /// <summary>A colour is part of the item, clothes are given once and food
    /// is added to what is there.</summary>
    [Fact]
    public async Task Given_items_keep_their_colour_and_food_adds_up()
    {
        using var setup = ApiClient();
        var player = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<StoreService>();
        var before = await WardrobeAsync(db, player.PlayerId);
        var shirt = Guid.NewGuid().ToString();
        const string food = "consumable-foodconsumable-rootbeer";

        foreach (var desc in new[] { shirt, $"{shirt},Swatch-1,Mask-2,", $"{shirt},Swatch-1,Mask-2,", $"{shirt},Swatch-3,," })
            await store.AddToWardrobeAsync(player.PlayerId, desc);
        await store.GiveAsync(player.PlayerId, food, 2);
        await store.GiveAsync(player.PlayerId, food, 3);
        await store.GiveAsync(player.PlayerId, food);

        Assert.Equal([.. before, shirt, $"{shirt},Swatch-1,Mask-2,", $"{shirt},Swatch-3,,"], await WardrobeAsync(db, player.PlayerId));
        Assert.Equal(6, (await db.PlayerInventory.SingleAsync(p => p.PlayerId == player.PlayerId && p.ItemSlug == food)).Quantity);
    }

    /// <summary>The box at the end of a game holds clothes the player lacks,
    /// also when that is one colour of something, and food once they have
    /// everything. A colour used to arrive under a name the game has no item
    /// for.</summary>
    [Fact]
    public async Task A_random_box_holds_something_the_player_lacks()
    {
        using var setup = ApiClient();
        var player = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        var clothes = (await db.StoreItems.AsNoTracking().Where(i => i.IsActive && i.Slug.StartsWith("wardrobe-")).ToListAsync())
            .Where(StoreService.IsRenderableGiftDrop).ToList();
        var missing = clothes.First(i => i.Slug.StartsWith("wardrobe-colored-"));
        var missingDesc = Desc(missing);
        await db.Avatars.Where(a => a.PlayerId == player.PlayerId).ExecuteUpdateAsync(s => s.SetProperty(a => a.InventoryJson,
            JsonSerializer.Serialize(clothes.Select(Desc).Where(d => d != missingDesc).Distinct())));

        using var client = ApiClient(player);
        var box = await GenerateAsync(client, 11000);
        Assert.Equal(missingDesc, StoreService.InventoryAvatarItemDesc(box.GetProperty("AvatarItemDesc").GetString()!));
        // The game looks the item up in its list by this exact text.
        using (var list = await client.GetAsync("/api/avatar/v4/items"))
            Assert.DoesNotContain($"\"{missingDesc}", await list.Content.ReadAsStringAsync());
        // It waits in the box now, so the next one can't hold it again.
        var next = await GenerateAsync(client, 11000);
        Assert.NotEqual("", next.GetProperty("ConsumableItemDesc").GetString());

        using (var opened = await client.PostAsync($"/api/avatar/v2/gifts/consume/{box.GetProperty("Id").GetInt64()}", null))
            opened.EnsureSuccessStatusCode();
        Assert.Contains(missingDesc, await WardrobeAsync(db, player.PlayerId));
        using (var list = await client.GetAsync("/api/avatar/v4/items"))
            Assert.Contains($"\"{box.GetProperty("AvatarItemDesc").GetString()}\"", await list.Content.ReadAsStringAsync());

        static string Desc(StoreItemEntity item) =>
            StoreService.TryGetAvatarItemPayload(item.Slug, out _, out var desc) ? StoreService.InventoryAvatarItemDesc(desc) : "";
    }

    [Fact]
    public async Task A_box_for_food_holds_food()
    {
        using var setup = ApiClient();
        var player = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        using var client = ApiClient(player);
        var box = await GenerateAsync(client, 11006); // StuntRunner_TheMainEvent_Consumable
        Assert.NotEqual("", box.GetProperty("ConsumableItemDesc").GetString());
        Assert.Equal("", box.GetProperty("AvatarItemDesc").GetString());
    }

    /// <summary>A box saved while a colour was still named by its slug.</summary>
    [Fact]
    public async Task An_older_box_gives_the_colour_it_names()
    {
        using var setup = ApiClient();
        var player = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        const string slug = "colored-8c9df7cc-2ccf-4d5b-8116-2d8d6c839012-contest";
        Assert.True(StoreService.TryGetAvatarItemPayload($"wardrobe-{slug}", out _, out var desc));
        var box = new GiftPackageEntity { RecipientPlayerId = player.PlayerId, AvatarItemDescOrHairDyeDesc = $"{slug},,,", IsValid = true };
        db.GiftPackages.Add(box);
        await db.SaveChangesAsync();
        using var client = ApiClient(player);
        using (var opened = await client.PostAsync($"/api/avatar/v2/gifts/consume/{box.Id}", null))
            Assert.Contains($"\"{desc}\"", await opened.Content.ReadAsStringAsync());
        Assert.Contains(StoreService.InventoryAvatarItemDesc(desc), await WardrobeAsync(db, player.PlayerId));
    }

    private static async Task<JsonElement> GenerateAsync(HttpClient client, int giftContext)
    {
        using var answer = await client.PostAsync("/api/avatar/v2/gifts/generate", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["GiftContext"] = $"{giftContext}", ["IsGameGift"] = "True" }));
        answer.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await answer.Content.ReadAsStringAsync()).RootElement;
    }

    /// <summary>The same for "Give item" on the admin site, which also takes
    /// clothes by their GUID.</summary>
    [Fact]
    public async Task An_item_from_an_admin_leaves_the_wardrobe_alone()
    {
        using var setup = ApiClient();
        var admin = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        var player = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        (await db.Players.FirstAsync(p => p.Id == admin.PlayerId)).IsAdmin = true;
        await db.SaveChangesAsync();
        var before = await WardrobeAsync(db, player.PlayerId);
        var shirt = Guid.NewGuid().ToString();

        using var client = ApiClient(admin);
        client.BaseAddress = new Uri($"http://admin.{_factory.ApexDomain}");
        foreach (var item in new[] { shirt, shirt, "consumable-foodconsumable-rootbeer" })
        {
            using var given = await client.PostAsync($"/api/admin/v1/players/{player.PlayerId}/inventory/grant",
                new StringContent(JsonSerializer.Serialize(new { ItemId = item, Quantity = 3 }), Encoding.UTF8, "application/json"));
            given.EnsureSuccessStatusCode();
        }

        Assert.Equal([.. before, shirt], await WardrobeAsync(db, player.PlayerId));
        var food = await db.PlayerInventory.AsNoTracking().SingleAsync(p => p.PlayerId == player.PlayerId);
        Assert.Equal(("consumable-foodconsumable-rootbeer", 3), (food.ItemSlug, food.Quantity));
    }

    private static async Task<List<string>> WardrobeAsync(DorkNetDbContext db, long playerId) =>
        JsonSerializer.Deserialize<List<string>>(
            await db.Avatars.AsNoTracking().Where(a => a.PlayerId == playerId).Select(a => a.InventoryJson).SingleAsync())!;

    private HttpClient ApiClient(GameClientSession? session = null)
    {
        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        client.BaseAddress = new Uri($"http://api.{_factory.ApexDomain}");
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        client.DefaultRequestHeaders.UserAgent.ParseAdd("RecRoom/2023.03.21");
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-DorkNet-Version", "march_2023_03_21");
        if (session is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return client;
    }
}
