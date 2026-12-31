using DorkNet.Server.Controllers.API.Avatar.V4;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static DorkNet.Server.Tests.TestHelpers;

namespace DorkNet.Server.Tests;

/// <summary>What the shop calls its items and charges for them (data/store_catalog.json).</summary>
public sealed class StoreCatalogTests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    private const string RootBeer = "consumable-foodconsumable-rootbeer";

    [Fact]
    public async Task Every_built_in_item_has_a_real_name_and_price()
    {
        var rows = await factory.DbAsync(db => db.StoreItems.AsNoTracking().Where(i => !i.Slug.StartsWith("dorknet-")).ToListAsync());
        Assert.True(rows.Count > 2800);
        Assert.All(rows, row =>
        {
            Assert.True(StoreService.TryGetCatalogInfo(row.Slug, out var info), $"{row.Slug} is not in the catalogue");
            Assert.Equal((info.Name, info.Price), (row.DisplayName, row.Price));
            Assert.DoesNotMatch("_|—|INTERNAL", row.DisplayName);
            Assert.InRange(row.Price, 20, 20_000);
            Assert.Contains(info.Rarity, new[] { 0, 10, 20, 30, 50 });
        });
        // Every skin this build has, and none that it doesn't.
        Assert.Equal(266, rows.Count(r => r.Slug.StartsWith(StoreService.EquipmentSkinPrefix)));
    }

    [Fact]
    public async Task Every_item_a_player_can_wear_is_sold_or_free()
    {
        var player = await TestPlayer.SignInAsync(factory);
        var (_, shop) = await player.GetAsync("commerce", "api/storefronts/v3/giftdropstore/2");
        var offered = shop.GetProperty("StoreItems").EnumerateArray().Select(i => i.GetProperty("PurchasableItemId").GetInt64()).ToHashSet();
        var rows = await factory.DbAsync(db => db.StoreItems.AsNoTracking().Where(i => i.IsActive).ToListAsync());
        // Made for a full-body avatar: whoever wears them can't be seen.
        Assert.Equal(["Boots (Full Body)", "Shorts (Full Body)"], rows.Where(r => !offered.Contains(r.Id)).Select(r => r.DisplayName).Order());

        var sold = rows.Select(r => r.Slug).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Empty(AvatarItemsController.Catalog.Keys.Where(g =>
            !sold.Contains($"wardrobe-{g}") && !AvatarItemsController.IsDefaultUnlocked(g) && !AvatarItemsController.IsBaseAvatarItemGuid(g)));
        Assert.Empty(StoreService.ColorVariantCatalog.Where(v => !sold.Contains(v.Key) && !AvatarItemsController.IsDefaultUnlocked(v.Value.descriptor)).Select(v => v.Key));
        // Ears were left out once.
        foreach (var name in new[] { "Rose Earrings", "Rec Pods (Teal)", "Hearing Aids" })
            Assert.Contains(rows, r => r.DisplayName == name);
    }

    [Fact]
    public async Task Sample_items_from_old_servers_are_hidden_until_an_admin_shows_them()
    {
        var ids = await factory.DbAsync(async db =>
        {
            StoreItemEntity[] old =
            [
                new() { Slug = "dorknet-cap-classic", DisplayName = "Classic Cap", Price = 1, IsActive = true },
                new() { Slug = "dorknet-bowler-hat", DisplayName = "Bowler Hat", Price = 1, IsActive = true },
                new() { Slug = "my-own-item", DisplayName = "Mine", Price = 1, IsActive = true },
            ];
            // An admin has changed this one.
            old[1].UpdatedAt = old[1].CreatedAt.AddDays(1);
            db.StoreItems.AddRange(old);
            await db.SaveChangesAsync();
            return old.Select(i => i.Id).ToArray();
        });
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<StoreService>().SeedAsync();

        var shown = await factory.DbAsync(db => db.StoreItems.Where(i => i.Slug.StartsWith("dorknet-") || i.Slug == "my-own-item")
            .ToDictionaryAsync(i => i.Id, i => i.IsActive));
        Assert.Equal([false, true, true], ids.Select(id => shown[id]));
        Assert.Equal(3, shown.Count);

        // Not for the other tests: they look at what the game's shop has.
        await factory.DbAsync(db => db.StoreItems.Where(i => ids.Contains(i.Id)).ExecuteDeleteAsync());
    }

    [Fact]
    public async Task What_every_player_has_from_the_start_is_not_sold()
    {
        Assert.NotEmpty(AvatarItemsController.DefaultUnlockedGuids);
        var free = AvatarItemsController.DefaultUnlockedGuids[0];
        // A server from before still has it in its shop.
        await factory.DbAsync(async db =>
        {
            db.StoreItems.Add(new StoreItemEntity { Slug = $"wardrobe-{free}", DisplayName = "Free hat", Price = 300, IsActive = true });
            return await db.SaveChangesAsync();
        });
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<StoreService>().SeedAsync();

        var sold = (await factory.DbAsync(db => db.StoreItems.Select(i => i.Slug).ToListAsync())).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(AvatarItemsController.DefaultUnlockedGuids, g => sold.Contains($"wardrobe-{g}"));
        Assert.DoesNotContain(StoreService.ColorVariantCatalog, v => AvatarItemsController.IsDefaultUnlocked(v.Value.descriptor) && sold.Contains(v.Key));
    }

    [Fact]
    public async Task Everybody_starts_with_the_free_clothes_in_all_their_colours()
    {
        var player = await TestPlayer.SignInAsync(factory);
        var (_, items) = await player.GetAsync("econ", "api/avatar/v4/items");
        var owned = items.EnumerateArray().Select(i => (Name: i.GetProperty("FriendlyName").GetString()!, Id: i.GetProperty("AvatarItemId").GetInt32(),
            Desc: i.GetProperty("AvatarItemDesc").GetString()!)).ToList();

        foreach (var name in new[] { "Box Braids with Cuff Hair", "Headband (White)", "Headband (Red)", "Tank Top (Camo)" })
            Assert.Single(owned, i => i.Name == name);
        Assert.Equal(owned.Count, owned.Select(i => i.Id).Distinct().Count());
        Assert.DoesNotContain(owned, i => i.Name.Contains('_') || i.Name.Length == 0);
        // The colours the shop does sell aren't among them.
        Assert.DoesNotContain(owned, i => i.Name == "Headband (Retro)");
    }

    [Fact]
    public async Task An_admin_finds_every_colour_by_name_and_gives_exactly_that_one()
    {
        var admin = await TestPlayer.SignInAsync(factory);
        await factory.DbAsync(db => db.Players.Where(p => p.Id == admin.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsAdmin, true)));
        var (_, list) = await admin.GetAsync("admin", "api/admin/v1/avatar-items");
        var rows = list.EnumerateArray().Select(r => (Name: Prop(r, "friendlyName").GetString()!, Desc: Prop(r, "desc").GetString()!)).ToList();
        Assert.True(rows.Count > 2400, $"{rows.Count}");
        Assert.DoesNotContain(rows, r => r.Name.Contains('_') || r.Name == "Headband (Red)");

        var cape = rows.Single(r => r.Name == "Knight Cape (Green)").Desc;
        var (status, _) = await admin.JsonAsync(HttpMethod.Post, "admin", $"api/admin/v1/players/{admin.Id}/gift", new { AvatarItemGuid = cape, AvatarItemType = 0 });
        Assert.Equal(200, status);
        Assert.Equal(cape, await factory.DbAsync(db => db.GiftPackages.Where(g => g.RecipientPlayerId == admin.Id)
            .OrderByDescending(g => g.Id).Select(g => g.AvatarItemDescOrHairDyeDesc).FirstAsync()));
    }

    [Theory]
    [InlineData("wardrobe-colored-", "Knight Cape (Green)", 3500, 50)]
    [InlineData("equipment-skin:", "Paint Pistol (Wood)", 4000, 50)]
    [InlineData("consumable-", "Sushi", 750, 30)]
    [InlineData("hairdye-", "Permanent Hair Dye (Goblin Green)", 5000, 50)]
    public async Task A_known_item_costs_what_the_shop_charged(string kind, string name, long price, int rarity)
    {
        var row = await factory.DbAsync(db => db.StoreItems.FirstAsync(i => i.Slug.StartsWith(kind) && i.DisplayName == name));
        Assert.Equal((price, rarity), (row.Price, StoreService.RarityOf(row.Slug, row.Category)));
    }

    [Fact]
    public async Task An_older_database_gets_the_names_and_prices_but_keeps_what_an_admin_set()
    {
        var clothes = AvatarItemsController.Catalog
            .Where(i => !i.Value.IsBaseAvatarItem && !AvatarItemsController.IsDefaultUnlocked(i.Key)).Take(4).ToArray();
        var slugs = clothes.Select(i => $"wardrobe-{i.Key}").ToArray();
        var old = DateTime.UtcNow.AddDays(-9);
        var fake = StoreService.EquipmentSkinSlug("[Arrow]", "b862383e-0de3-492d-8f72-25e756287687");
        await factory.DbAsync(async db =>
        {
            var rows = await db.StoreItems.Where(i => slugs.Contains(i.Slug)).ToDictionaryAsync(i => i.Slug);
            Set(0, clothes[0].Value.FriendlyName, 1, edited: false);
            Set(1, clothes[1].Value.FriendlyName, 1, edited: true);  // only hidden
            Set(2, clothes[2].Value.FriendlyName, 77, edited: true); // priced
            Set(3, "My hat", 1, edited: true);                       // renamed
            rows[slugs[1]].IsActive = false;
            db.StoreItems.Add(new StoreItemEntity { Slug = fake, DisplayName = "Arrow Skin Vitton", Price = 1 });
            return await db.SaveChangesAsync();

            void Set(int i, string name, long price, bool edited)
            {
                var row = rows[slugs[i]];
                (row.DisplayName, row.Price, row.CreatedAt, row.UpdatedAt) = (name, price, old, edited ? old.AddDays(1) : old);
            }
        });

        await SeedAsync();
        var after = await factory.DbAsync(db => db.StoreItems.AsNoTracking().Where(i => slugs.Contains(i.Slug)).ToDictionaryAsync(i => i.Slug));
        Assert.Equal((Info(0).Name, Info(0).Price), (after[slugs[0]].DisplayName, after[slugs[0]].Price));
        Assert.Equal((Info(1).Name, Info(1).Price, false), (after[slugs[1]].DisplayName, after[slugs[1]].Price, after[slugs[1]].IsActive));
        Assert.Equal((Info(2).Name, 77L), (after[slugs[2]].DisplayName, after[slugs[2]].Price));
        Assert.Equal(("My hat", 1L), (after[slugs[3]].DisplayName, after[slugs[3]].Price));
        Assert.False(await factory.DbAsync(db => db.StoreItems.AnyAsync(i => i.Slug == fake)));

        // A price of 1 set by an admin later on is theirs, so it stays.
        await factory.DbAsync(db => db.StoreItems.Where(i => i.Slug == slugs[1]).ExecuteUpdateAsync(s => s.SetProperty(i => i.Price, 1)));
        await SeedAsync();
        Assert.Equal(1, await factory.DbAsync(db => db.StoreItems.Where(i => i.Slug == slugs[1]).Select(i => i.Price).SingleAsync()));

        // The other tests share this shop.
        await factory.DbAsync(db => db.StoreItems.Where(i => slugs.Contains(i.Slug)).ExecuteDeleteAsync());
        await SeedAsync();

        StoreService.CatalogInfo Info(int i) => StoreService.TryGetCatalogInfo(slugs[i], out var info) ? info : throw new InvalidOperationException(slugs[i]);
    }

    [Fact]
    public async Task Food_goes_out_under_the_id_the_game_looks_up()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var food = StoreService.ConsumableCatalog[RootBeer];
        await factory.AddAsync(
            new PlayerInventoryEntity { PlayerId = player.Id, ItemSlug = RootBeer, Quantity = 2 },
            new PlayerInventoryEntity { PlayerId = player.Id, ItemSlug = "hairdye-green", Quantity = 1 });
        var saved = await factory.AddAsync(new GiftPackageEntity { RecipientPlayerId = player.Id, ConsumableItemDesc = food.consumable_desc });

        // The hair dye is in the wardrobe instead.
        var stack = Assert.Single((await player.GetAsync("api", "api/consumables/v2/getUnlocked")).Body.EnumerateArray());
        Assert.Equal((food.guid, 2), (Prop(stack, "ConsumableItemDesc").GetString(), Prop(stack, "Count").GetInt32()));

        await SeedAsync();
        Assert.Equal(food.guid, await factory.DbAsync(db => db.GiftPackages.Where(g => g.Id == saved.Id).Select(g => g.ConsumableItemDesc).SingleAsync()));
    }

    [Fact]
    public async Task An_invention_can_be_tried_for_five_minutes()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        Assert.Equal(5, Prop((await player.GetAsync("econ", "api/storefronts/v1/trialInvention/duration")).Body, "Duration").GetInt32());
    }

    private async Task SeedAsync()
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<StoreService>().SeedAsync();
    }
}
