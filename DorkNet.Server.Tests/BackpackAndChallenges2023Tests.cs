using DorkNet.Server.Data.Entities;
using DorkNet.Server.Hubs;
using DorkNet.Server.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static DorkNet.Server.Tests.TestHelpers;

namespace DorkNet.Server.Tests;

/// <summary>Things a player did in the 2023 client that looked undone
/// afterwards: food, new-player challenges, hair dyes and saved outfits.</summary>
public sealed class BackpackAndChallenges2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    private const string RootBeer = "consumable-foodconsumable-rootbeer";
    private const string Added = "70";
    private const string Removed = "71";

    [Fact]
    public async Task Bought_food_reaches_the_backpack_and_leaves_it_with_the_last_one()
    {
        var hub = new CapturingHubContext();
        using var server = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IHubContext<NotifyHub>>();
            s.AddSingleton<IHubContext<NotifyHub>>(hub);
        }));
        using var player = await TestPlayer.SignInAsync(server, factory.ApexDomain);
        var item = await factory.DbAsync(db => db.StoreItems.AsNoTracking().SingleAsync(i => i.Slug == RootBeer));
        await using (var scope = factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<LevelService>().GrantCurrencyAsync(player.Id, item.CurrencyType, item.Price * 5, "test");

        // The client only downloads the list while starting, and puts a pushed
        // stack in the backpack only when it is not transferable.
        await BuyAsync();
        var first = Assert.Single(Pushed());
        Assert.Equal((Added, 1), (first.Id, Prop(first.Msg, "Count").GetInt32()));
        Assert.False(Prop(first.Msg, "IsTransferable").GetBoolean());
        Assert.Equal(StoreService.ConsumableCatalog[RootBeer].guid, Prop(first.Msg, "ConsumableItemDesc").GetString());
        var id = Prop(first.Msg, "Id").GetInt64();

        // Another one: the old stack is swapped for the new count.
        await BuyAsync();
        var second = Pushed().Skip(1).ToList();
        Assert.Equal([Removed, Added], second.Select(p => p.Id));
        Assert.All(second, p => Assert.Equal(id, Prop(p.Msg, "Id").GetInt64()));
        Assert.Equal(2, Prop(second[1].Msg, "Count").GetInt32());

        // Using one of two says nothing: 71 would take the other one as well.
        Assert.Equal(200, await UseAsync());
        Assert.Equal(3, Pushed().Count);
        var stack = Assert.Single(await BackpackAsync());
        Assert.Equal((id, 1), (Prop(stack, "Ids")[0].GetInt64(), Prop(stack, "Count").GetInt32()));
        Assert.False(Prop(stack, "IsTransferable").GetBoolean());

        Assert.Equal(200, await UseAsync());
        var last = Pushed().Skip(3).ToList();
        Assert.Equal([Removed], last.Select(p => p.Id));
        Assert.Equal(id, Prop(last[0].Msg, "Id").GetInt64());
        Assert.Empty(await BackpackAsync());
        Assert.Equal(404, await UseAsync());

        async Task BuyAsync()
        {
            var before = Pushed().Count;
            var (_, body) = await player.JsonAsync(HttpMethod.Post, "api", "api/storefronts/v2/buyItem",
                new { StorefrontType = 1, item.CurrencyType, PurchasableItemId = item.Id, RequestedPrice = item.Price });
            var update = Prop(body, "BalanceUpdates")[0];
            Assert.Equal(0, Prop(update, "UpdateResponse").GetInt32());
            // The food is in a gift box and in the backpack once that is open.
            var box = Prop(Prop(update, "Data")[0], "Id").GetInt64();
            Assert.Equal(before, Pushed().Count);
            Assert.Equal(200, (await player.FormAsync(HttpMethod.Post, "api", "api/avatar/v2/gifts/consume/", ("Id", box), ("UnlockedLevel", 1))).Status);
        }
        async Task<int> UseAsync() => (await player.JsonAsync(HttpMethod.Post, "api", "api/consumables/v1/consume",
            new { Id = id, DeltaCount = 1 })).Status;
        async Task<List<System.Text.Json.JsonElement>> BackpackAsync() =>
            (await player.GetAsync("api", "api/consumables/v2/getUnlocked")).Body.EnumerateArray().ToList();
        List<CapturingHubContext.SentFrame> Pushed() =>
            hub.To(CapturingHubContext.PlayerGroup(player.Id)).Where(f => f.Id is Added or Removed).ToList();
    }

    [Fact]
    public async Task Free_gift_buttons_give_out_what_was_bought_for_them()
    {
        var hub = new CapturingHubContext();
        using var server = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IHubContext<NotifyHub>>();
            s.AddSingleton<IHubContext<NotifyHub>>(hub);
        }));
        using var creator = await TestPlayer.SignInAsync(server, factory.ApexDomain);
        using var friend = await TestPlayer.SignInAsync(server, factory.ApexDomain);
        using var visitor = await TestPlayer.SignInAsync(server, factory.ApexDomain);
        Assert.True((await creator.GetAsync("api", "api/config/v1/freegiftbutton")).Body.GetBoolean());
        var beer = await factory.DbAsync(db => db.StoreItems.SingleAsync(i => i.Slug == RootBeer));
        var price = RecRoomPlus.PriceFor(beer.Price, 2);
        await factory.DbAsync(db => db.CurrencyBalances.Where(b => b.PlayerId == friend.Id && b.CurrencyType == 2)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.Balance, price * 2)));

        // Whoever pays, it goes to the creator's buttons and nobody's backpack.
        Assert.Equal("Price changed.", await StockAsync(friend, 2, 0));
        Assert.Equal("Price changed.", await StockAsync(friend, 2, price));
        Assert.Equal("Insufficient funds.", await StockAsync(friend, 3, price * 3));
        Assert.Null(await StockAsync(friend, 1, price));
        Assert.Null(await StockAsync(friend, 1, price));
        Assert.Equal(0, await factory.DbAsync(db => db.CurrencyBalances.Where(b => b.PlayerId == friend.Id && b.CurrencyType == 2).Select(b => b.Balance).SingleAsync()));
        Assert.Equal(0, await BackpackAsync(creator) + await BackpackAsync(friend));
        var offered = Assert.Single((await visitor.GetAsync("api", $"api/consumables/v1/getTransferable/{creator.Id}")).Body.EnumerateArray());
        Assert.Equal(2, Prop(offered, "Ids").EnumerateArray().Select(i => i.GetInt64()).Distinct().Count());
        Assert.Equal(2, Prop(offered, "CreatedAts").GetArrayLength());
        Assert.True(Prop(offered, "IsTransferable").GetBoolean());
        Assert.Empty((await visitor.GetAsync("api", $"api/consumables/v1/getTransferable/{friend.Id}")).Body.EnumerateArray());

        // Two players who fill the same new button at once.
        const string other = "consumable-headpotionconsumable-dkmode";
        var potion = await factory.DbAsync(db => db.StoreItems.AsNoTracking().SingleAsync(i => i.Slug == other));
        foreach (var payer in new[] { friend, visitor })
        {
            await factory.DbAsync(db => db.CurrencyBalances.Where(b => b.PlayerId == payer.Id && b.CurrencyType == 2).ExecuteDeleteAsync());
            await factory.AddAsync(new CurrencyBalanceEntity { PlayerId = payer.Id, CurrencyType = 2, Balance = potion.Price, UpdatedAt = DateTime.UtcNow });
        }
        await Task.WhenAll(new[] { friend, visitor }.Select(async payer => Assert.True(Prop((await payer.JsonAsync(HttpMethod.Post, "api",
            "api/storefronts/v1/buyForFreeGiftButton", new { PurchasableItemId = potion.Id, Count = 1, RequestedPrice = potion.Price, CreatorPlayerId = creator.Id })).Body,
            "success").GetBoolean())));
        Assert.Equal(2, await factory.DbAsync(db => db.FreeGiftStock.Where(s => s.PlayerId == creator.Id && s.ItemSlug == other).Select(s => s.Quantity).SingleAsync()));
        await factory.DbAsync(db => db.FreeGiftStock.Where(s => s.PlayerId == creator.Id && s.ItemSlug == other).ExecuteDeleteAsync());

        // Only in a room of theirs, and only while there are any.
        Assert.False(await TakeAsync());
        var room = await factory.AddAsync(new RoomEntity { Name = $"Gifts{Guid.NewGuid():N}"[..20], CreatorPlayerId = creator.Id, Accessibility = 1 });
        await factory.AddAsync(new RoomSceneEntity { RoomId = room.Id, Name = "Home", OrderIndex = 0, MaxPlayers = 12 });
        Assert.Equal(200, (await visitor.FormAsync(HttpMethod.Post, "match", $"matchmake/room/{room.Id}")).Status);
        Assert.True(await TakeAsync());
        Assert.Equal([(Added, 1)], Pushed(visitor));
        Assert.True(await TakeAsync());
        Assert.False(await TakeAsync());
        Assert.Equal(2, await BackpackAsync(visitor));
        Assert.Empty((await visitor.GetAsync("api", $"api/consumables/v1/getTransferable/{creator.Id}")).Body.EnumerateArray());

        async Task<string?> StockAsync(TestPlayer who, int count, long total)
        {
            var (status, answer) = await who.JsonAsync(HttpMethod.Post, "api", "api/storefronts/v1/buyForFreeGiftButton",
                new { PurchasableItemId = beer.Id, Count = count, RequestedPrice = total, CreatorPlayerId = creator.Id });
            Assert.Equal(200, status);
            return Prop(answer, "success").GetBoolean() ? null : Prop(answer, "error").GetString();
        }
        async Task<bool> TakeAsync() => Prop((await visitor.JsonAsync(HttpMethod.Post, "api", "api/consumables/v1/transfer",
            new { CreatorPlayerId = creator.Id, ConsumableItemDesc = Prop(offered, "ConsumableItemDesc").GetString() })).Body, "Success").GetBoolean();
        Task<int> BackpackAsync(TestPlayer who) => factory.DbAsync(db =>
            db.PlayerInventory.Where(i => i.PlayerId == who.Id && i.ItemSlug == RootBeer).SumAsync(i => i.Quantity));
        List<(string?, int)> Pushed(TestPlayer who) => hub.To(CapturingHubContext.PlayerGroup(who.Id))
            .Where(f => f.Id is Added or Removed).Select(f => (f.Id, Prop(f.Msg, "Count").GetInt32())).ToList();
    }

    [Fact]
    public async Task A_game_cannot_pay_itself_tokens_or_endless_rewards()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        Assert.Equal(400, (await PayAsync(2)).Status);
        Assert.Equal(400, (await PayAsync(0)).Status);
        Assert.Equal(200, (await PayAsync(1)).Status);
        for (var i = 0; i < GameRewardLimit.PerHour; i++) Assert.True(await RewardAsync());
        Assert.False(await RewardAsync());

        Task<(int Status, System.Text.Json.JsonElement Body)> PayAsync(int currency) => player.JsonAsync(HttpMethod.Post, "api",
            "api/storefronts/v2/balance", new { CurrencyType = currency, BalanceAdds = new[] { new { Multiplier = 1, BalanceAddType = 1 } } });
        async Task<bool> RewardAsync() => Prop((await player.FormAsync(HttpMethod.Post, "api", "api/gamerewards/v1/request",
            ("rewardType", 2), ("giftContext", 0))).Body, "Success").GetBoolean();
    }

    /// <summary>The game takes Count as uses, or as the seconds left of one
    /// bottle, and shows the number of bottles.</summary>
    [Fact]
    public async Task A_film_has_three_photos_and_every_potion_two_minutes()
    {
        const string film = "consumable-camerafilterconsumable-bw", potion = "consumable-headpotionconsumable-dkmode";
        using var player = await TestPlayer.SignInAsync(factory);
        await GiveAsync(film, film, potion, potion);

        Assert.Equal([6], await CountsAsync(film));
        Assert.Equal([120, 120], await CountsAsync(potion));
        var bottles = (await EntriesAsync(potion)).Select(e => Prop(e, "Ids")[0].GetInt64()).ToList();
        Assert.Equal(2, bottles.Distinct().Count());

        Assert.Equal(200, await SetActiveAsync(bottles[1], true));
        Assert.Equal(200, await DrinkAsync(bottles[1]));
        Assert.Equal([60, 120], (await CountsAsync(potion)).Order());
        Assert.Equal(200, await DrinkAsync(bottles[1]));
        Assert.Equal([120], await CountsAsync(potion));
        Assert.Equal(200, await SetActiveAsync(bottles[1], false));

        // A new one doesn't fill up the old one.
        await DrinkAsync(bottles[0]);
        await GiveAsync(potion);
        Assert.Equal([60, 120], (await CountsAsync(potion)).Order());

        async Task GiveAsync(params string[] slugs)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            foreach (var slug in slugs) await scope.ServiceProvider.GetRequiredService<StoreService>().GiveAsync(player.Id, slug);
        }
        async Task<List<System.Text.Json.JsonElement>> EntriesAsync(string slug) =>
            (await player.GetAsync("api", "api/consumables/v2/getUnlocked")).Body.EnumerateArray()
                .Where(e => Prop(e, "ConsumableItemDesc").GetString() == StoreService.ConsumableCatalog[slug].guid).ToList();
        async Task<List<int>> CountsAsync(string slug) => (await EntriesAsync(slug)).Select(e => Prop(e, "Count").GetInt32()).ToList();
        async Task<int> DrinkAsync(long id) => (await player.JsonAsync(HttpMethod.Post, "api", "api/consumables/v1/consume", new { Id = id, DeltaCount = -60 })).Status;
        async Task<int> SetActiveAsync(long id, bool on) => (await player.JsonAsync(HttpMethod.Post, "api", "api/consumables/v1/updateActive", new { Id = id, IsActive = on })).Status;
    }

    [Fact]
    public async Task Items_from_before_are_filled_up_once()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        await factory.AddAsync(Old("consumable-camerafilterconsumable-bw", 2), Old("consumable-headpotionconsumable-dkmode", 2), Old(RootBeer, 5));
        for (var start = 0; start < 2; start++)
            await factory.DbAsync(async db => { await StoreService.CountOldItemsInUsesAsync(db); return 0; });
        var counts = await factory.DbAsync(db => db.PlayerInventory.Where(p => p.PlayerId == player.Id).Select(p => p.Quantity).ToListAsync());
        Assert.Equal([5, 6, 120, 120], counts.Order());

        PlayerInventoryEntity Old(string slug, int count) => new() { PlayerId = player.Id, ItemSlug = slug, Quantity = count };
    }

    [Fact]
    public async Task Top_today_starts_with_what_sold_most()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var last = await factory.DbAsync(db => db.StoreItems.SingleAsync(i => i.Slug == RootBeer));
        await factory.AddAsync(Sold(player.Id), Sold(player.Id));
        var top = (await player.GetAsync("api", "api/storefronts/v1/toptoday")).Body.EnumerateArray().Select(e => e.GetInt32()).ToList();
        Assert.Equal(last.Id, top[0]);
        Assert.Equal(12, top.Distinct().Count());

        static PlayerActivityEntity Sold(long who) => new() { PlayerId = who, Kind = PlayerActivityEntity.Purchase, RefId = 2, Detail = $"buyItem:{RootBeer}" };
    }

    [Fact]
    public async Task A_finished_challenge_is_still_ticked_after_a_restart()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        const int newPlayerChallenges = 3; // the group the client looks them up in
        // Older clients could store one as an ordinary objective as well. The
        // client keeps the first row it reads, so there may only be one.
        await factory.AddAsync(new ObjectiveProgressEntity { PlayerId = player.Id, Key = "obj:3:0" },
            new ObjectiveProgressEntity { PlayerId = player.Id, Key = "obj:3:1" });
        Assert.DoesNotContain(await DoneAsync(), done => done);

        var list = (await player.GetAsync("api", "api/checklist/v1/current")).Body;
        var saveOutfit = Prop(list.EnumerateArray().Single(c => Prop(c, "Objective").GetInt32() == 38), "Order").GetInt32();
        Assert.Equal(200, await CompleteAsync());
        Assert.Equal(204, await CompleteAsync()); // paid once
        saveOutfit = 0; // its number before there were 38 of them
        Assert.Equal(204, await CompleteAsync());
        saveOutfit = 12345;
        Assert.Equal(404, await CompleteAsync());
        saveOutfit = 200;

        var row = Assert.Single(await RowsAsync(), r => Prop(r, "Index").GetInt32() == saveOutfit);
        Assert.True(Prop(row, "IsCompleted").GetBoolean() && Prop(row, "HasClaimedReward").GetBoolean());
        Assert.Equal((1f, 1f), (Prop(row, "Progress").GetSingle(), Prop(row, "VisualProgress").GetSingle()));
        Assert.Single(await DoneAsync(), done => done); // and none of the others

        async Task<int> CompleteAsync() => (await player.JsonAsync(HttpMethod.Post, "api", "api/checklist/v1/complete",
            new { ItemIndex = saveOutfit })).Status;
        async Task<List<System.Text.Json.JsonElement>> RowsAsync() =>
            Prop((await player.GetAsync("api", "api/objectives/v1/myprogress")).Body, "Objectives").EnumerateArray()
                .Where(o => Prop(o, "Group").GetInt32() == newPlayerChallenges).ToList();
        async Task<List<bool>> DoneAsync() => (await RowsAsync()).Select(r => Prop(r, "IsCompleted").GetBoolean()).ToList();
    }

    [Fact]
    public async Task New_player_challenges_give_what_their_picture_shows()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        // One DorkNet's first list had: finished then, finished now.
        await factory.AddAsync(new ObjectiveProgressEntity { PlayerId = player.Id, Key = "checklist:3", IsCompleted = true });
        Assert.Equal(204, (await FinishAsync(30)).Status);

        Assert.Equal(25, Prop((await FinishAsync(41)).Body, "Currency").GetInt32()); // a drink of water
        Assert.Equal("[Basketball]", Prop((await FinishAsync(42)).Body, "EquipmentPrefabName").GetString()); // the next one is to use a skin
        Assert.True(StoreService.TryGetConsumableItemDesc("consumable-camerafilterconsumable-bw", out var film));
        Assert.Equal(film, Prop((await FinishAsync(56)).Body, "ConsumableItemDesc").GetString());
        Assert.Equal("[ShareCamera]", Prop((await FinishAsync(66)).Body, "EquipmentPrefabName").GetString());
        foreach (var clothes in new[] { 44, 49, 61, 3, 75 })
            Assert.False(string.IsNullOrEmpty(Prop((await FinishAsync(clothes)).Body, "AvatarItemDesc").GetString()), $"{clothes}");

        async Task<(int Status, System.Text.Json.JsonElement Body)> FinishAsync(int objective) => await player.JsonAsync(HttpMethod.Post, "api",
            "api/checklist/v1/complete", new { ItemIndex = NewPlayerChallengeCatalog.All.Single(c => c.Objective == objective).Order });
    }

    [Fact]
    public async Task The_home_page_shows_a_room_of_this_weeks_challenges()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var settings = (await player.GetAsync("api", "api/gameconfigs/v1/all")).Body.EnumerateArray()
            .ToDictionary(s => Prop(s, "Key").GetString()!, s => Prop(s, "Value").GetString());
        var challenges = Prop((await player.GetAsync("api", "api/challenge/v2/getCurrent")).Body, "Challenges").EnumerateArray()
            .Select(c => $"This week: {Prop(c, "Description").GetString()}");
        Assert.Contains(settings["ProgressionEvents.ExplorePageBanner_DescriptionText"], challenges);
        Assert.Equal(200, (await player.GetAsync("rooms", $"rooms?name={settings["ProgressionEvents.HubRoomName"]}")).Status);

        // Every game a challenge can ask for has a room to show.
        Assert.All(Enumerable.Range(300, 40), week => Assert.NotNull(WeeklyChallengeCatalog.Featured(WeeklyChallengeCatalog.ForWeek(week), week)));
    }

    [Fact]
    public async Task A_bought_hair_dye_is_owned_and_stays_on()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        using var friend = await TestPlayer.SignInAsync(factory);
        Assert.True(StoreService.TryGetHairDyePayload("hairdye-orange", out var orange));
        await factory.AddAsync(new PlayerInventoryEntity { PlayerId = player.Id, ItemSlug = "hairdye-orange", Quantity = 1 });

        // The client unlocks the colour from a type 1 row with its bare guid.
        var owned = (await player.GetAsync("api", "api/avatar/v4/items")).Body.EnumerateArray();
        Assert.Equal(1, Prop(Assert.Single(owned, i => Prop(i, "AvatarItemDesc").GetString() == orange), "AvatarItemType").GetInt32());

        // It saves the dye in HairColor and leaves hairPrimaryColorId empty.
        const string face = """{"ver":3,"hairPrimaryColorId":""}""";
        await player.JsonAsync(HttpMethod.Post, "api", "api/avatar/v2/set", new
        {
            OutfitSelections = "", OutfitSelectionsV2 = "", FaceFeatures = face, SkinColor = "skin", HairColor = orange,
            CustomAvatarItems = Array.Empty<object>(),
        });
        foreach (var look in new[]
        {
            (await player.GetAsync("api", "api/avatar/v2")).Body,
            (await friend.GetAsync("api", $"api/avatar/v2/{player.Id}")).Body,
        })
            Assert.Equal((orange, face), (Prop(look, "HairColor").GetString(), Prop(look, "FaceFeatures").GetString()));
    }

    [Fact]
    public async Task Every_outfit_slot_of_a_member_can_be_saved()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        const int memberSlots = 200;
        // All but the last one, the way the server keeps them.
        var saved = Enumerable.Range(1, memberSlots - 1).Select(slot => new { Slot = slot, HairColor = $"hair-{slot}" });
        await factory.DbAsync(async db =>
        {
            var avatar = await db.Avatars.SingleAsync(a => a.PlayerId == player.Id);
            avatar.SavedOutfitsJson = System.Text.Json.JsonSerializer.Serialize(saved);
            return await db.SaveChangesAsync();
        });

        Assert.Equal(200, await SaveAsync(memberSlots));
        Assert.Equal(400, await SaveAsync(memberSlots + 1));
        var slots = (await player.GetAsync("api", "api/avatar/v3/saved")).Body.EnumerateArray()
            .Select(o => (Prop(o, "Slot").GetInt32(), Prop(o, "HairColor").GetString())).ToList();
        Assert.Equal(Enumerable.Range(1, memberSlots).Select(s => (s, (string?)$"hair-{s}")), slots);

        async Task<int> SaveAsync(int slot) => (await player.JsonAsync(HttpMethod.Post, "api", "api/avatar/v3/saved/set",
            new { Slot = slot, HairColor = $"hair-{slot}" })).Status;
    }
}
