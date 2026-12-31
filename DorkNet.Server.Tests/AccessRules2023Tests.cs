using System.Text.Json;
using System.Web;
using DorkNet.Server.Controllers.Match;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static DorkNet.Server.Tests.TestHelpers;

namespace DorkNet.Server.Tests;

/// <summary>What a player may do to others, and what the server believes when
/// a game says so.</summary>
public sealed class AccessRules2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    private const int Tokens = 2;

    [Fact]
    public async Task A_banned_player_stays_out_whichever_way_they_come()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var guest = await TestPlayer.SignInAsync(factory);
        var room = await RoomAsync(owner.Id);
        Assert.Equal(MatchmakingError.Success, await JoinAsync(guest, $"matchmake/room/{room}"));
        Assert.Equal(MatchmakingError.Success, await JoinAsync(owner, $"matchmake/room/{room}"));

        await BanAsync(owner, room, guest.Id, 0);
        Assert.Equal(MatchmakingError.BannedFromRoom, await JoinAsync(guest, $"matchmake/room/{room}"));
        Assert.Equal(MatchmakingError.BannedFromRoom, await JoinAsync(guest, $"matchmake/player/{owner.Id}"));
        Assert.Equal(MatchmakingError.Success, await JoinAsync(owner, $"matchmake/room/{room}"));

        Assert.Equal(200, (await owner.FormAsync(HttpMethod.Delete, "rooms", $"rooms/{room}/bans/{guest.Id}", ("banMask", "0"))).Status);
        Assert.Equal(MatchmakingError.Success, await JoinAsync(guest, $"matchmake/room/{room}"));
    }

    [Fact]
    public async Task A_player_banned_while_the_room_loads_does_not_get_in()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var guest = await TestPlayer.SignInAsync(factory);
        var room = await RoomAsync(owner.Id);
        var presence = factory.Services.GetRequiredService<PlayerPresenceService>();

        var (_, joined) = await guest.FormAsync(HttpMethod.Post, "match", $"matchmake/room/{room}");
        var instance = Prop(Prop(joined, "roomInstance"), "roomInstanceId").GetInt64();
        // The row alone: what is left of a ban that came before the player did.
        await factory.AddAsync(new RoomBanEntity { RoomId = room, BannedPlayerId = guest.Id, BannedByPlayerId = owner.Id, BanType = 1 });
        await guest.FormAsync(HttpMethod.Post, "match", $"roominstance/{instance}/reportjoinresult", ("result", 0));
        Assert.NotEqual(room, presence.GetRoom(guest.Id)?.RoomId);

        // The requests of older builds.
        const int banned = (int)DorkNet.Models.GameSessions.JoinGameErrorCode.Banned;
        var ask = new { RoomId = $"{room}", ActivityLevelId = "", RegionId = "us" };
        var (_, session) = await owner.JsonAsync(HttpMethod.Post, "api", "api/GameSessions/v2/joinRandom", ask);
        var id = Prop(Prop(session, "GameSession"), "GameSessionId").GetInt64();
        Assert.Equal(banned, Prop((await guest.JsonAsync(HttpMethod.Post, "api", "api/GameSessions/v2/joinRandom", ask)).Body, "Result").GetInt32());
        Assert.Equal(banned, Prop((await guest.JsonAsync(HttpMethod.Post, "api", "api/GameSessions/v2/joinById", new { GameSessionId = id })).Body, "Result").GetInt32());
        Assert.Equal(404, (await guest.GetAsync("api", $"api/GameSessions/v2/{id}")).Status);
        Assert.Equal(banned, Prop((await guest.JsonAsync(HttpMethod.Post, "match", "v1/find", ask)).Body, "Result").GetInt32());
        Assert.Equal(banned, Prop((await guest.FormAsync(HttpMethod.Post, "match", $"v1/join/{id}")).Body, "Result").GetInt32());
        Assert.Equal(404, (await guest.GetAsync("match", $"v1/session/{id}")).Status);
    }

    [Fact]
    public async Task A_lost_kick_is_made_up_for_by_the_next_heartbeat()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var guest = await TestPlayer.SignInAsync(factory);
        var room = await RoomAsync(owner.Id);
        foreach (var player in new[] { owner, guest })
        {
            var (_, joined) = await player.FormAsync(HttpMethod.Post, "match", $"matchmake/room/{room}");
            var instance = Prop(Prop(joined, "roomInstance"), "roomInstanceId").GetInt64();
            await player.FormAsync(HttpMethod.Post, "match", $"roominstance/{instance}/reportjoinresult", ("result", 0));
        }
        Assert.Equal(room, await HereAsync(guest));
        var here = factory.Services.GetRequiredService<PlayerPresenceService>().GetRoom(owner.Id);

        await BanAsync(owner, room, guest.Id, 0);
        Assert.True(await factory.DbAsync(async db =>
        {
            var dorm = await HereAsync(guest);
            return await db.Rooms.AnyAsync(r => r.Id == dorm && r.IsDormRoom && r.CreatorPlayerId == guest.Id);
        }));
        Assert.Equal(room, await HereAsync(owner));

        // Banned from where they are going: they stay where they are.
        var next = await RoomAsync(guest.Id);
        var (_, going) = await owner.FormAsync(HttpMethod.Post, "match", $"matchmake/room/{next}");
        var target = JsonSerializer.Deserialize<RoomInstanceDto>(Prop(going, "roomInstance"), JsonSerializerOptions.Web)!;
        factory.Services.GetRequiredService<PlayerPresenceService>().SetRoom(owner.Id, here!);
        factory.Services.GetRequiredService<JoinTimeoutService>().MarkPending(owner.Id, target, deferPresenceCommit: true);
        Assert.Equal(next, await HereAsync(owner));
        await BanAsync(guest, next, owner.Id, 0);
        Assert.Equal(room, await HereAsync(owner));

        static async Task<long> HereAsync(TestPlayer player) =>
            Prop(Prop((await player.FormAsync(HttpMethod.Post, "match", "player/heartbeat", ("LoginLock", ""))).Body, "roomInstance"), "roomId").GetInt64();
    }

    [Fact]
    public async Task A_kick_lets_the_player_come_back_and_an_old_ban_does_not()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var guest = await TestPlayer.SignInAsync(factory);
        var room = await RoomAsync(owner.Id);

        await AskAsync(new { RoomId = room, PlayerId = guest.Id, BanType = 0 });
        Assert.Equal(MatchmakingError.Success, await JoinAsync(guest, $"matchmake/room/{room}"));
        await AskAsync(new { RoomId = room, PlayerId = guest.Id });
        Assert.Equal(MatchmakingError.BannedFromRoom, await JoinAsync(guest, $"matchmake/room/{room}"));

        // Bans from the game's window used to be stored with a kick's number.
        await factory.DbAsync(db => db.RoomBans.Where(b => b.RoomId == room).ExecuteUpdateAsync(s => s.SetProperty(b => b.BanType, 0)));
        Assert.Equal(MatchmakingError.BannedFromRoom, await JoinAsync(guest, $"matchmake/room/{room}"));

        // Who gets the room is free of it.
        await factory.DbAsync(db => db.Rooms.Where(r => r.Id == room).ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatorPlayerId, guest.Id)));
        Assert.Equal(MatchmakingError.Success, await JoinAsync(guest, $"matchmake/room/{room}"));
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<RoomEntryService>().ActiveBans(room).ToListAsync());

        async Task AskAsync(object ban) => Assert.Equal(200, (await owner.JsonAsync(HttpMethod.Post, "api", "api/rooms/v2/banfromroom", ban)).Status);
    }

    [Fact]
    public async Task Asking_each_other_makes_friends()
    {
        using var one = await TestPlayer.SignInAsync(factory);
        using var other = await TestPlayer.SignInAsync(factory);
        Assert.Equal(1, await AskAsync(one, other));
        Assert.Equal(1, await AskAsync(one, other)); // asking twice is still one side
        Assert.Equal(3, await AskAsync(other, one));

        static async Task<int> AskAsync(TestPlayer who, TestPlayer whom) =>
            Prop((await who.GetAsync("api", $"api/relationships/v2/sendfriendrequest?id={whom.Id}")).Body, "RelationshipType").GetInt32();
    }

    [Fact]
    public async Task A_code_is_used_no_more_often_than_it_says()
    {
        using var maker = await TestPlayer.SignInAsync(factory);
        var users = new List<TestPlayer>();
        for (var i = 0; i < 6; i++) users.Add(await TestPlayer.SignInAsync(factory));
        var payload = new ActionLinkPayload { MaxCount = 2 };
        var row = await factory.AddAsync(new PlayerSettingEntity { PlayerId = maker.Id, Key = $"{ActionLink.KeyPrefix}RACE{maker.Id}", Value = JsonSerializer.Serialize(payload) });
        Assert.Equal(2, (await Task.WhenAll(users.Select(u => AddAsync(u, $"RACE{maker.Id}")))).Count(type => type == 3));
        Assert.Contains("\"u\":2", await factory.DbAsync(db => db.PlayerSettings.Where(s => s.Id == row.Id).Select(s => s.Value).SingleAsync()));

        // Two players who both read the code before either one used it.
        payload = new ActionLinkPayload { MaxCount = 1 };
        await factory.AddAsync(new PlayerSettingEntity { PlayerId = maker.Id, Key = $"{ActionLink.KeyPrefix}LAST{maker.Id}", Value = JsonSerializer.Serialize(payload) });
        await using (var a = factory.Services.CreateAsyncScope())
        await using (var b = factory.Services.CreateAsyncScope())
        {
            var (first, second) = (a.ServiceProvider.GetRequiredService<DorkNetDbContext>(), b.ServiceProvider.GetRequiredService<DorkNetDbContext>());
            var (mine, theirs) = (await first.FindActionLinkAsync($"LAST{maker.Id}"), await second.FindActionLinkAsync($"LAST{maker.Id}"));
            Assert.True(await first.TryUseAsync(mine!));
            Assert.False(await second.TryUseAsync(theirs!));
        }

        using var newcomer = await TestPlayer.SignInAsync(factory);
        // What the use was for fails: the code is as good as before.
        payload = new ActionLinkPayload { MaxCount = 1 };
        await factory.AddAsync(new PlayerSettingEntity { PlayerId = maker.Id, Key = $"{ActionLink.KeyPrefix}BACK{maker.Id}", Value = JsonSerializer.Serialize(payload) });
        Assert.True(await factory.DbAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            return await db.TryUseAsync((await db.FindActionLinkAsync($"BACK{maker.Id}"))!);
        }));
        Assert.Equal(3, await AddAsync(newcomer, $"BACK{maker.Id}"));
        // The friendship got lost after the code was used: asking again brings it.
        await factory.DbAsync(db => db.Relationships.Where(r => r.RequesterId == newcomer.Id || r.TargetId == newcomer.Id).ExecuteDeleteAsync());
        Assert.Equal(3, await AddAsync(newcomer, $"BACK{maker.Id}"));
        Assert.Equal(1, (await factory.DbAsync(db => db.FindActionLinkAsync($"BACK{maker.Id}")))!.Payload.Uses);

        // An unlimited one that has no room left to count is still renewed.
        payload = new ActionLinkPayload { Uses = 9, ExpiresAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 300).UtcDateTime };
        payload.Data = new string('x', ActionLink.ValueLimit - JsonSerializer.Serialize(payload).Length);
        await factory.AddAsync(new PlayerSettingEntity { PlayerId = maker.Id, Key = $"{ActionLink.KeyPrefix}LONG{maker.Id}", Value = JsonSerializer.Serialize(payload) });
        Assert.True(await factory.DbAsync(async db => await db.TryUseAsync((await db.FindActionLinkAsync($"LONG{maker.Id}"))!, renewHours: 5)));
        payload = (await factory.DbAsync(db => db.FindActionLinkAsync($"LONG{maker.Id}")))!.Payload;
        Assert.Equal(9, payload.Uses);
        Assert.True(payload.ExpiresAt > DateTime.UtcNow.AddHours(4));

        // One without an end doesn't get one.
        payload = new ActionLinkPayload { Uses = 9 };
        payload.Data = new string('x', ActionLink.ValueLimit - JsonSerializer.Serialize(payload).Length);
        await factory.AddAsync(new PlayerSettingEntity { PlayerId = maker.Id, Key = $"{ActionLink.KeyPrefix}EVER{maker.Id}", Value = JsonSerializer.Serialize(payload) });
        Assert.True(await factory.DbAsync(async db => await db.TryUseAsync((await db.FindActionLinkAsync($"EVER{maker.Id}"))!, renewHours: 5)));
        Assert.Null((await factory.DbAsync(db => db.FindActionLinkAsync($"EVER{maker.Id}")))!.Payload.ExpiresAt);

        // No room left to count the tenth use: not used, instead of free for all.
        payload = new ActionLinkPayload { MaxCount = 10, Uses = 9 };
        payload.Data = new string('x', ActionLink.ValueLimit - JsonSerializer.Serialize(payload).Length);
        await factory.AddAsync(new PlayerSettingEntity { PlayerId = maker.Id, Key = $"{ActionLink.KeyPrefix}FULL{maker.Id}", Value = JsonSerializer.Serialize(payload) });
        using var late = await TestPlayer.SignInAsync(factory);
        Assert.Equal(0, await AddAsync(late, $"FULL{maker.Id}"));
        Assert.Equal(400, (await maker.FormAsync(HttpMethod.Post, "link", "actionlink", ("data", payload.Data), ("validHours", "0"), ("maxCount", 10), ("codeType", 0))).Status);
        foreach (var user in users) user.Dispose();

        static async Task<int> AddAsync(TestPlayer who, string code) =>
            Prop((await who.GetAsync("api", $"api/relationships/v1/addfriendwithcode?code={code}")).Body, "RelationshipType").GetInt32();
    }

    [Fact]
    public async Task A_report_does_not_give_a_private_photo_away()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var other = await TestPlayer.SignInAsync(factory);
        var hidden = await factory.AddAsync(new PhotoEntity { UploaderPlayerId = owner.Id, BlobName = $"{Guid.NewGuid():N}.png", IsPublic = false });
        var open = await factory.AddAsync(new PhotoEntity { UploaderPlayerId = owner.Id, BlobName = $"{Guid.NewGuid():N}.png", IsPublic = true });
        Assert.Equal(404, (await other.FormAsync(HttpMethod.Post, "api", $"api/images/v1/{hidden.Id}/report")).Status);
        Assert.Equal(200, (await other.FormAsync(HttpMethod.Post, "api", $"api/images/v1/{open.Id}/report")).Status);

        var detail = $"api/PlayerReporting/v2/detail?playerId={owner.Id}";
        Assert.Equal(403, (await other.GetAsync("api", detail)).Status);
        await factory.DbAsync(db => db.Players.Where(p => p.Id == other.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsAdmin, true)));
        Assert.Contains(open.BlobName, (await other.GetAsync("api", detail)).Body.ToString());
    }

    [Fact]
    public async Task A_ban_reaches_the_other_rooms_that_were_ticked()
    {
        using var staff = await TestPlayer.SignInAsync(factory);
        using var other = await TestPlayer.SignInAsync(factory);
        using var guest = await TestPlayer.SignInAsync(factory);
        var created = await RoomAsync(staff.Id);
        var createdToo = await RoomAsync(staff.Id);
        var coOwned = await RoomAsync(other.Id, (staff.Id, RoomRoleRules.StoredCoOwner));
        var moderated = await RoomAsync(other.Id, (staff.Id, RoomRoleRules.StoredModerator));
        // Nobody bans their equals, wherever the ban was made.
        var friendly = await RoomAsync(other.Id, (staff.Id, RoomRoleRules.StoredModerator), (guest.Id, RoomRoleRules.StoredModerator));
        var strange = await RoomAsync(other.Id);

        await BanAsync(staff, created, guest.Id, 0);
        Assert.Equal([created], await BannedFromAsync(guest.Id));
        await BanAsync(staff, created, guest.Id, 4);
        Assert.Equal([created, createdToo], await BannedFromAsync(guest.Id));
        await BanAsync(staff, created, guest.Id, 7);
        Assert.Equal([created, createdToo, coOwned, moderated], await BannedFromAsync(guest.Id));
        Assert.DoesNotContain(friendly, await BannedFromAsync(guest.Id));
        Assert.DoesNotContain(strange, await BannedFromAsync(guest.Id));

        Assert.Equal(200, (await staff.FormAsync(HttpMethod.Delete, "rooms", $"rooms/{created}/bans/{guest.Id}", ("banMask", "2"))).Status);
        Assert.Equal([createdToo, moderated], await BannedFromAsync(guest.Id));
    }

    [Fact]
    public async Task A_friend_code_makes_friends_at_once_and_nothing_else_does()
    {
        using var maker = await TestPlayer.SignInAsync(factory);
        using var user = await TestPlayer.SignInAsync(factory);
        using var late = await TestPlayer.SignInAsync(factory);
        const int none = 0, friend = 3;
        var forOne = await CodeAsync("0", maxCount: 1);

        Assert.Equal(none, await AddAsync(maker, forOne)); // one's own
        Assert.Equal(friend, await AddAsync(user, forOne.ToLowerInvariant()));
        Assert.Equal([user.Id], await FriendsAsync(maker));
        Assert.Equal([maker.Id], await FriendsAsync(user));

        Assert.Equal(none, await AddAsync(late, forOne)); // used up
        Assert.Equal(none, await AddAsync(late, await CodeAsync("2", maxCount: 5))); // a meetup's
        Assert.Equal(none, await AddAsync(late, maker.Id.ToString())); // nobody agreed to this
        Assert.Empty(await FriendsAsync(late));

        // What the game sends after a handshake, a used code or for a Steam
        // friend: just a number, so it takes more than that to be friends.
        const int sent = 1;
        Assert.Equal(sent, await DirectlyAsync(late, maker));
        Assert.DoesNotContain(late.Id, await FriendsAsync(maker));
        Assert.Equal(friend, await DirectlyAsync(maker, late)); // both want it now

        using var newcomer = await TestPlayer.SignInAsync(factory);
        var code = await CodeAsync("0", maxCount: 1);
        await newcomer.FormAsync(HttpMethod.Post, "link", $"actionlink/{code}/consume", ("id", code), ("codeType", "0"));
        Assert.Equal(friend, await DirectlyAsync(newcomer, maker));

        using var shaker = await TestPlayer.SignInAsync(factory);
        var center = await factory.DbAsync(db => db.Rooms.Where(r => r.Name == "RecCenter").Select(r => r.Id).SingleAsync());
        await shaker.FormAsync(HttpMethod.Post, "match", $"matchmake/room/{center}");
        await maker.FormAsync(HttpMethod.Post, "match", $"matchmake/room/{center}");
        Assert.Equal(friend, await DirectlyAsync(shaker, maker));

        static async Task<int> DirectlyAsync(TestPlayer who, TestPlayer other) =>
            Prop((await who.GetAsync("api", $"api/relationships/v2/addfriend?id={other.Id}")).Body, "RelationshipType").GetInt32();
        async Task<string> CodeAsync(string type, int maxCount)
        {
            var (_, link) = await maker.FormAsync(HttpMethod.Post, "link", "actionlink", ("data", "{}"), ("validHours", "168"), ("maxCount", maxCount), ("codeType", type));
            return HttpUtility.ParseQueryString(new Uri(link.GetString()!).Query)["a"]!;
        }

        static async Task<int> AddAsync(TestPlayer who, string code)
        {
            var (_, body) = await who.GetAsync("api", $"api/relationships/v1/addfriendwithcode?code={code}");
            return Prop(body, "RelationshipType").GetInt32();
        }

        static async Task<long[]> FriendsAsync(TestPlayer who)
        {
            var (_, all) = await who.GetAsync("api", "api/relationships/v2/get");
            return all.EnumerateArray().Where(r => Prop(r, "RelationshipType").GetInt32() == friend).Select(r => Prop(r, "PlayerID").GetInt64()).ToArray();
        }
    }

    [Fact]
    public async Task A_private_room_in_a_playlist_is_only_listed_for_its_owner()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var visitor = await TestPlayer.SignInAsync(factory);
        var open = await RoomAsync(owner.Id);
        var hidden = await RoomAsync(owner.Id);
        await factory.DbAsync(db => db.Rooms.Where(r => r.Id == hidden).ExecuteUpdateAsync(s => s.SetProperty(r => r.Accessibility, 0)));
        var list = await factory.AddAsync(new PlaylistEntity { Name = $"list{open}", CreatorPlayerId = owner.Id, Accessibility = 1 });
        await factory.AddAsync(new PlaylistRoomEntity { PlaylistId = list.Id, RoomId = open }, new PlaylistRoomEntity { PlaylistId = list.Id, RoomId = hidden });

        Assert.Equal([open, hidden], await ListedAsync(owner));
        Assert.Equal([open], await ListedAsync(visitor));

        async Task<List<long>> ListedAsync(TestPlayer who) => (await who.GetAsync("rooms", $"playlists/{list.Id}?include=1")).Body
            .GetProperty("Rooms").EnumerateArray().Select(r => r.GetProperty("RoomId").GetInt64()).Order().ToList();
    }

    /// <summary>Laser tag tickets and quest loot are the game's to give, tokens aren't.</summary>
    [Theory]
    [InlineData(1, 200)]
    [InlineData(100, 200)]
    [InlineData(101, 200)]
    [InlineData(0, 400)]
    [InlineData(Tokens, 400)]
    [InlineData(3, 400)]
    public async Task A_game_pays_out_its_own_currency_and_no_tokens(int currency, int status)
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var before = await BalanceAsync(player, currency);

        Assert.Equal(status, (await player.JsonAsync(HttpMethod.Post, "api", "api/storefronts/v2/balance",
            new { CurrencyType = currency, BalanceAdds = new[] { new { Multiplier = 1f, BalanceAddType = 1 } } })).Status);

        Assert.Equal(status == 200, await BalanceAsync(player, currency) > before);
    }

    /// <summary>The page with the daily challenges shows 25 each and 150 for
    /// all of them; what else a game reports is worth XP only.</summary>
    [Theory]
    [InlineData(10, 25)]
    [InlineData(13, 150)]
    [InlineData(14, 0)]
    [InlineData(15, 0)]
    [InlineData(4000, 0)]
    [InlineData(300, 0)]
    public async Task Only_the_daily_challenges_pay_tokens(int objective, int tokens)
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var before = await BalanceAsync(player, Tokens);
        Task<PlayerEntity> MeAsync() => factory.DbAsync(db => db.Players.AsNoTracking().SingleAsync(p => p.Id == player.Id));
        var was = await MeAsync();

        Assert.Equal(200, (await player.JsonAsync(HttpMethod.Post, "api", "api/storefronts/v1/objectives",
            new[] { new { objectiveType = objective, completionPercentage = 1f } })).Status);

        var now = await MeAsync();
        Assert.True(now.XP > was.XP);
        var levelUps = 100 * (now.Level - was.Level);
        Assert.Equal(before + tokens + levelUps, await BalanceAsync(player, Tokens));
    }

    [Fact]
    public async Task The_currency_of_a_purchase_is_the_items()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        // Free Gift Buttons hand out food and potions.
        var item = await factory.DbAsync(async db => (await db.StoreItems
                .Where(i => i.IsActive && i.CurrencyType == Tokens && i.Price > 0).OrderBy(i => i.Id).ToListAsync())
            .First(i => StoreService.TryGetConsumableItemDesc(i.Slug, out _) && !StoreService.TryGetHairDyePayload(i.Slug, out _)));
        await SetBalanceAsync(player, Tokens, item.Price * 3);
        await SetBalanceAsync(player, 1, 1_000_000);
        var left = item.Price * 3 - RecRoomPlus.PriceFor(item.Price, Tokens) * 2;

        Assert.Equal((true, ""), await PressAsync(count: 2, item.Price * 2));
        Assert.Equal(left, await BalanceAsync(player, Tokens));
        Assert.Equal(1_000_000, await BalanceAsync(player, 1));

        Assert.Equal((false, "Price changed."), await PressAsync(count: 1, 0));
        Assert.Equal((false, "Invalid count."), await PressAsync(count: 0, 0));
        Assert.Equal((false, "Invalid count."), await PressAsync(count: -1, 0));
        Assert.Equal(left, await BalanceAsync(player, Tokens));

        async Task<(bool Bought, string? Error)> PressAsync(int count, long shown)
        {
            var (_, body) = await player.JsonAsync(HttpMethod.Post, "api", "api/storefronts/v1/buyForFreeGiftButton?currencyType=1",
                new { CreatorPlayerId = player.Id, PurchasableItemId = StoreService.PurchasableItemIdFor(item), Count = count, RequestedPrice = shown });
            return (Prop(body, "success").GetBoolean(), Prop(body, "error").GetString());
        }
    }

    [Fact]
    public async Task A_game_is_only_believed_so_many_rewards_an_hour()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        for (var i = 0; i < GameRewardLimit.PerHour; i++)
            Assert.Equal(200, (await BoxAsync(player)).Status);

        Assert.Equal(429, (await BoxAsync(player)).Status);
        using var other = await TestPlayer.SignInAsync(factory);
        Assert.Equal(200, (await BoxAsync(other)).Status);

        static Task<(int Status, JsonElement Body)> BoxAsync(TestPlayer who) =>
            who.FormAsync(HttpMethod.Post, "api", "api/avatar/v2/gifts/generate", ("GiftContext", 12000), ("IsGameGift", "True"), ("Message", ""));
    }

    private async Task<long> BalanceAsync(TestPlayer player, int currency) => await factory.DbAsync(db =>
        db.CurrencyBalances.Where(c => c.PlayerId == player.Id && c.CurrencyType == currency).Select(c => c.Balance).SingleOrDefaultAsync());

    private Task SetBalanceAsync(TestPlayer player, int currency, long balance) => factory.DbAsync(async db =>
    {
        var row = await db.CurrencyBalances.SingleOrDefaultAsync(c => c.PlayerId == player.Id && c.CurrencyType == currency);
        if (row is null) db.Add(row = new CurrencyBalanceEntity { PlayerId = player.Id, CurrencyType = currency });
        row.Balance = balance;
        return await db.SaveChangesAsync();
    });

    private static async Task<MatchmakingError> JoinAsync(TestPlayer player, string path, params (string, object?)[] fields)
    {
        var answer = await player.FormAsync(HttpMethod.Post, "match", path, fields);
        Assert.Equal(200, answer.Status);
        return (MatchmakingError)answer.Body.GetProperty("errorCode").GetInt32();
    }

    private static async Task BanAsync(TestPlayer staff, long room, long player, int mask) =>
        Assert.Equal(200, (await staff.FormAsync(HttpMethod.Post, "rooms", $"rooms/{room}/bans",
            ("banMask", $"{mask}"), ("id", $"{player}"))).Status);

    private Task<List<long>> BannedFromAsync(long player) => factory.DbAsync(db =>
        db.RoomBans.Where(b => b.BannedPlayerId == player).Select(b => b.RoomId).Order().ToListAsync());

    private Task<long> RoomAsync(long owner, params (long Player, int Role)[] staff) => factory.DbAsync(async db =>
    {
        var room = new RoomEntity
        {
            Name = $"Entry{Guid.NewGuid():N}"[..20],
            CreatorPlayerId = owner,
            Accessibility = 1,
            IsAGRoom = false,
            LocationReplicationId = "76d98498-60a1-430c-ab76-b54a29b7a163",
        };
        db.Rooms.Add(room);
        await db.SaveChangesAsync();
        db.RoomRoles.AddRange(staff.Select(x => new RoomRoleEntity { RoomId = room.Id, PlayerId = x.Player, Role = x.Role, Accepted = true }));
        await db.SaveChangesAsync();
        return room.Id;
    });
}
