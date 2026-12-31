using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static DorkNet.Server.Tests.TestHelpers;

namespace DorkNet.Server.Tests;

/// <summary>What is bought waits in a gift box: it's paid for and can't be
/// bought again, but the player only has it once they open the box.</summary>
public sealed class StoreBoxTests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    private const string Food = "consumable-foodconsumable-rootbeer", Dye = "hairdye-orange",
        Skin = "equipment-skin:[MakerPen]:BGhlN3FKGEy6w-vwc28V4A", Clothes = "wardrobe-";
    private const int Bought = 0, AlreadyOwned = 3;

    [Theory]
    [InlineData(Clothes)]
    [InlineData(Skin)]
    [InlineData(Dye)]
    [InlineData(Food)]
    public async Task An_item_is_the_players_when_the_box_is_opened(string kind)
    {
        using var player = await RichPlayerAsync();
        var item = await ItemAsync(kind, player.Id);

        var (result, box) = await BuyAsync(player, item);
        Assert.Equal(Bought, result);
        Assert.Equal(0, await CountAsync(player.Id, item.Slug));
        var level = await LevelAsync(player.Id);

        // The box is on the list the game loads while starting.
        Assert.Equal(box, Assert.Single(await BoxesAsync(player)));

        // Not twice, and it doesn't cost anything to try.
        var balance = await BalanceAsync(player.Id);
        Assert.Equal(AlreadyOwned, (await BuyAsync(player, item)).Result);
        Assert.Equal(balance, await BalanceAsync(player.Id));

        // Sent again, or twice at once: still one item.
        var answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => OpenAsync(player, box)));
        Assert.All(answers, status => Assert.Equal(200, status));
        Assert.Equal(1, await CountAsync(player.Id, item.Slug));
        Assert.Equal(level, await LevelAsync(player.Id));
        Assert.Empty(await BoxesAsync(player));

        // Food can be bought again now, the rest never.
        Assert.Equal(kind == Food ? Bought : AlreadyOwned, (await BuyAsync(player, item)).Result);
    }

    /// <summary>Postgres refuses a text longer than its column. Some colours
    /// have an id of 147 characters.</summary>
    [Fact]
    public async Task Every_item_of_the_store_fits_in_a_box()
    {
        var items = await factory.DbAsync(db => db.StoreItems.AsNoTracking().ToListAsync());
        Assert.Contains(items, i => StoreService.BoxWith(i, 1).AvatarItemDescOrHairDyeDesc.Length > 128);
        Assert.All(items, i =>
        {
            var box = StoreService.BoxWith(i, 1);
            Validator.ValidateObject(box, new ValidationContext(box), validateAllProperties: true);
        });

        var longest = items.MaxBy(i => StoreService.BoxWith(i, 1).AvatarItemDescOrHairDyeDesc.Length)!;
        using var player = await RichPlayerAsync();
        Assert.Equal(Bought, (await BuyAsync(player, longest)).Item1);
    }

    [Fact]
    public async Task Buying_twice_at_once_pays_for_one_box()
    {
        using var player = await RichPlayerAsync();
        var item = await ItemAsync(Clothes, player.Id);
        var before = await BalanceAsync(player.Id);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => BuyAsync(player, item)));

        Assert.Equal([Bought, AlreadyOwned, AlreadyOwned, AlreadyOwned], results.Select(r => r.Result).Order());
        Assert.Single(await BoxesAsync(player));
        Assert.Equal(before - RecRoomPlus.PriceFor(item.Price, item.CurrencyType), await BalanceAsync(player.Id));
    }

    [Fact]
    public async Task Boxes_opened_at_once_all_give_their_clothes()
    {
        using var player = await RichPlayerAsync();
        var clothes = await factory.DbAsync(db => db.StoreItems.AsNoTracking()
            .Where(i => i.IsActive && i.Slug.StartsWith(Clothes)).OrderBy(i => i.Id).Take(5).ToListAsync());
        await factory.AddAsync(StoreService.BoxWith(clothes[0], player.Id),
            [.. clothes.Skip(1).Select(item => (object)StoreService.BoxWith(item, player.Id))]);

        var answers = await Task.WhenAll((await BoxesAsync(player)).Select(box => OpenAsync(player, box)));

        Assert.Equal([200, 200, 200, 200, 200], answers);
        foreach (var item in clothes) Assert.Equal(1, await CountAsync(player.Id, item.Slug));
    }

    [Fact]
    public async Task Clothes_given_at_once_are_all_there()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var given = Enumerable.Range(0, 8).Select(_ => $"{Guid.NewGuid()}").ToList();

        await Task.WhenAll(given.Select(async desc =>
        {
            await using var scope = factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<StoreService>().AddToWardrobeAsync(player.Id, desc);
        }));

        var owned = await factory.DbAsync(db => db.Avatars.Where(a => a.PlayerId == player.Id).Select(a => a.InventoryJson).SingleAsync());
        Assert.All(given, desc => Assert.Contains(desc, owned));
    }

    [Fact]
    public async Task A_present_is_the_friends_when_they_open_it()
    {
        using var player = await RichPlayerAsync();
        using var friend = await TestPlayer.SignInAsync(factory);
        var item = await ItemAsync(Clothes, friend.Id);

        Assert.Equal(Bought, (await BuyAsync(player, item, friend.Id)).Result);
        Assert.Equal(AlreadyOwned, (await BuyAsync(player, item, friend.Id)).Result);
        Assert.Empty(await BoxesAsync(player));
        Assert.Equal(0, await CountAsync(friend.Id, item.Slug));

        var box = Assert.Single(await BoxesAsync(friend));
        Assert.Equal(403, await OpenAsync(player, box));
        Assert.Equal(200, await OpenAsync(friend, box));
        Assert.Equal((1, 0), (await CountAsync(friend.Id, item.Slug), await CountAsync(player.Id, item.Slug)));

        // Two friends may both bring food.
        var food = await ItemAsync(Food, friend.Id);
        Assert.Equal(Bought, (await BuyAsync(player, food, friend.Id)).Result);
        Assert.Equal(Bought, (await BuyAsync(player, food, friend.Id)).Result);
        foreach (var one in await BoxesAsync(friend)) Assert.Equal(200, await OpenAsync(friend, one));
        Assert.Equal(2, await CountAsync(friend.Id, Food));
    }

    [Fact]
    public async Task What_was_paid_for_is_in_the_box_even_if_the_store_drops_it()
    {
        using var player = await RichPlayerAsync();
        var item = await factory.AddAsync(new StoreItemEntity
        {
            Slug = $"wardrobe-{Guid.NewGuid()}", DisplayName = "Old hat", Category = "head", Price = 10, CurrencyType = 2, IsActive = true,
        });
        var other = await factory.AddAsync(new StoreItemEntity
        {
            Slug = $"wardrobe-{Guid.NewGuid()}", DisplayName = "Lost hat", Category = "head", Price = 10, CurrencyType = 2, IsActive = true,
        });
        var (_, hidden) = await BuyAsync(player, item);
        var (_, deleted) = await BuyAsync(player, other);
        await factory.DbAsync(db => db.StoreItems.Where(i => i.Id == item.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsActive, false)));
        await factory.DbAsync(db => db.StoreItems.Where(i => i.Id == other.Id).ExecuteDeleteAsync());

        Assert.Equal(200, await OpenAsync(player, hidden));
        Assert.Equal(200, await OpenAsync(player, deleted));
        Assert.Equal((1, 1), (await CountAsync(player.Id, item.Slug), await CountAsync(player.Id, other.Slug)));
    }

    /// <summary>Purchases used to be handed out while paying, with a box for
    /// show that also gave a level when it was opened.</summary>
    [Fact]
    public async Task A_box_from_before_gives_nothing_a_second_time()
    {
        using var player = await RichPlayerAsync();
        var food = StoreService.ConsumableCatalog[Food].guid;
        await factory.AddAsync(new PlayerInventoryEntity { PlayerId = player.Id, ItemSlug = Food, Quantity = 1 });
        var bought = await factory.AddAsync(new GiftPackageEntity { RecipientPlayerId = player.Id, ConsumableItemDesc = food, CurrencyType = 2, Level = 1 });
        var level = await LevelAsync(player.Id);

        Assert.Equal(200, await OpenAsync(player, bought.Id));
        Assert.Equal((1, level), (await CountAsync(player.Id, Food), await LevelAsync(player.Id)));

        // A reward that names its food pays out.
        var won = await factory.AddAsync(new GiftPackageEntity { RecipientPlayerId = player.Id, ConsumableItemDesc = food });
        Assert.Equal(200, await OpenAsync(player, won.Id));
        Assert.Equal(2, await CountAsync(player.Id, Food));
    }

    private async Task<TestPlayer> RichPlayerAsync()
    {
        var player = await TestPlayer.SignInAsync(factory);
        await factory.DbAsync(async db =>
        {
            var row = await db.CurrencyBalances.FirstOrDefaultAsync(b => b.PlayerId == player.Id && b.CurrencyType == 2);
            if (row is null) db.CurrencyBalances.Add(row = new CurrencyBalanceEntity { PlayerId = player.Id, CurrencyType = 2 });
            row.Balance = 1_000_000;
            return await db.SaveChangesAsync();
        });
        return player;
    }

    private async Task<StoreItemEntity> ItemAsync(string slug, long notOwnedBy)
    {
        var items = await factory.DbAsync(db => db.StoreItems.AsNoTracking()
            .Where(i => i.IsActive && i.CurrencyType == 2 && i.Price > 0 && (slug == Clothes ? i.Slug.StartsWith(Clothes) : i.Slug == slug))
            .OrderBy(i => i.Id).Take(50).ToListAsync());
        foreach (var item in items)
            if (await CountAsync(notOwnedBy, item.Slug) == 0) return item;
        throw new InvalidOperationException($"no {slug} for sale");
    }

    private static async Task<(int Result, long Box)> BuyAsync(TestPlayer player, StoreItemEntity item, long? friend = null)
    {
        var (status, body) = await player.JsonAsync(HttpMethod.Post, "api", "api/storefronts/v2/buyItem", new
        {
            StorefrontType = 1, item.CurrencyType, PurchasableItemId = item.Id, RequestedPrice = item.Price,
            Gift = friend is null ? null : new { ToPlayerId = friend, Message = "For you", Anonymous = false, GiftContext = 0 },
        });
        Assert.Equal(200, status);
        var update = Prop(body, "BalanceUpdates")[0];
        var boxes = Prop(update, "Data").EnumerateArray().Select(b => Prop(b, "Id").GetInt64()).ToList();
        return (Prop(update, "UpdateResponse").GetInt32(), boxes.SingleOrDefault());
    }

    private static async Task<int> OpenAsync(TestPlayer player, long box) =>
        (await player.FormAsync(HttpMethod.Post, "api", "api/avatar/v2/gifts/consume/", ("Id", box), ("UnlockedLevel", 1))).Status;

    private static async Task<List<long>> BoxesAsync(TestPlayer player) =>
        (await player.GetAsync("api", "api/avatar/v2/gifts")).Body.EnumerateArray().Select(b => Prop(b, "Id").GetInt64()).ToList();

    private Task<int> LevelAsync(long player) => factory.DbAsync(db => db.Players.Where(p => p.Id == player).Select(p => p.Level).SingleAsync());

    private Task<long> BalanceAsync(long player) => factory.DbAsync(db =>
        db.CurrencyBalances.Where(b => b.PlayerId == player && b.CurrencyType == 2).Select(b => b.Balance).SingleAsync());

    /// <summary>How many the player has, wherever that kind is kept.</summary>
    private Task<int> CountAsync(long player, string slug) => factory.DbAsync(async db =>
    {
        if (!StoreService.TryGetAvatarItemPayload(slug, out _, out var desc))
            return await db.PlayerInventory.Where(p => p.PlayerId == player && p.ItemSlug == slug).SumAsync(p => p.Quantity);
        var worn = await db.Avatars.Where(a => a.PlayerId == player).Select(a => a.InventoryJson).SingleAsync();
        return JsonSerializer.Deserialize<List<string>>(worn)!.Count(i => i == StoreService.InventoryAvatarItemDesc(desc));
    });
}
