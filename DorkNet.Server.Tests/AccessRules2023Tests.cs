using System.Text.Json;
using System.Web;
using DorkNet.Server.Controllers.Match;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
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
        var item = await factory.DbAsync(db => db.StoreItems.Where(i => i.IsActive && i.CurrencyType == Tokens && i.Price > 0).OrderBy(i => i.Id).FirstAsync());
        await SetBalanceAsync(player, Tokens, item.Price * 3);
        await SetBalanceAsync(player, 1, 1_000_000);

        Assert.Equal((true, ""), await PressAsync(count: 2, item.Price * 2));
        Assert.Equal(item.Price, await BalanceAsync(player, Tokens));
        Assert.Equal(1_000_000, await BalanceAsync(player, 1));

        Assert.Equal((false, "Price changed."), await PressAsync(count: 1, 0));
        Assert.Equal((false, "Invalid count."), await PressAsync(count: 0, 0));
        Assert.Equal((false, "Invalid count."), await PressAsync(count: -1, 0));
        Assert.Equal(item.Price, await BalanceAsync(player, Tokens));

        async Task<(bool Bought, string? Error)> PressAsync(int count, long shown)
        {
            var (_, body) = await player.JsonAsync(HttpMethod.Post, "api", "api/storefronts/v1/buyForFreeGiftButton?currencyType=1",
                new { PurchasableItemId = StoreService.PurchasableItemIdFor(item), Count = count, RequestedPrice = shown });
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
