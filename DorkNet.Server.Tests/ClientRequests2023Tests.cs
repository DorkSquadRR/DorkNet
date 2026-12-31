using System.Text.Json;
using static DorkNet.Server.Tests.TestHelpers;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Tests;

/// <summary>Requests whose answer had the right shape but whose effect was
/// wrong: ignored fields, trusted fields, missing permission checks.</summary>
public sealed class ClientRequests2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    // ── Messages ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(50, "", "0")]
    [InlineData(51, "40", "40")]
    [InlineData(130, "12x", "0")]
    [InlineData(200, null, "0")]
    [InlineData(202, "9007199254740993", "9007199254740993")]
    [InlineData(6, "not json", """{"inviteId":0,"name":""}""")]
    [InlineData(6, """{"inviteId":null,"name":"x"}""", """{"inviteId":0,"name":""}""")]
    [InlineData(6, """{"inviteId":7,"name":"Lobby"}""", """{"inviteId":7,"name":"Lobby"}""")]
    [InlineData(30, "hello", "hello")]
    public void Message_data_is_always_readable_for_its_type(int type, string? body, string expected) =>
        Assert.Equal(expected, MessageWire.Data(type, body));

    [Fact]
    public async Task A_cheer_carries_its_category_and_a_bad_message_cannot_break_the_inbox()
    {
        using var sender = await TestPlayer.SignInAsync(factory);
        using var player = await TestPlayer.SignInAsync(factory);
        await sender.FormAsync(HttpMethod.Post, "api", "api/PlayerCheer/v1/create",
            ("PlayerIdTo", player.Id), ("CheerCategory", 30), ("Anonymous", "False"));
        await factory.AddAsync(new MessageEntity { SenderPlayerId = sender.Id, RecipientPlayerId = player.Id, Type = 50, Body = "boom" });

        var (_, inbox) = await player.GetAsync("api", "api/messages/v2/get");
        var data = inbox.EnumerateArray().Where(m => Prop(m, "Type").GetInt32() == 50)
            .Select(m => Prop(m, "Data").GetString()).Order().ToList();
        Assert.Equal(["0", "30"], data);
    }

    /// <summary>A role, a cheer or a word from Coach is the server's to tell.</summary>
    [Theory]
    [InlineData(1, 200)]
    [InlineData(30, 200)]
    [InlineData(120, 200)]
    [InlineData(4, 400)]
    [InlineData(50, 400)]
    [InlineData(60, 400)]
    [InlineData(100, 400)]
    [InlineData(110, 400)]
    [InlineData(200, 400)]
    public async Task A_player_can_only_send_what_players_send(int type, int status)
    {
        using var sender = await TestPlayer.SignInAsync(factory);
        using var player = await TestPlayer.SignInAsync(factory);
        Assert.Equal(status, (await sender.JsonAsync(HttpMethod.Post, "api", "api/messages/v1/sendMultiple",
            new { ToPlayerIds = new[] { player.Id }, Type = type, Data = "1" })).Status);
        Assert.Equal(status, (await sender.FormAsync(HttpMethod.Post, "api", "api/messages/v2/send",
            ("ToPlayerId", player.Id), ("Type", type), ("Data", "1"))).Status);
        Assert.Equal(status == 200 ? 2 : 0, (await player.GetAsync("api", "api/messages/v2/get")).Body.GetArrayLength());
    }

    [Fact]
    public async Task A_setting_that_becomes_empty_is_deleted()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        await player.FormAsync(HttpMethod.Put, "playersettings", "playersettings", ("key", "Test.Setting"), ("value", "1"));
        // The game repeats this one forever while it fails, also for what was never stored.
        foreach (var _ in new[] { 1, 2 })
            Assert.Equal(200, (await player.FormAsync(HttpMethod.Delete, "playersettings", "playersettings", ("key", "Test.Setting"), ("value", ""))).Status);

        var (_, settings) = await player.GetAsync("playersettings", "playersettings");
        Assert.DoesNotContain(settings.EnumerateArray(), s => Prop(s, "Key").GetString() == "Test.Setting");
    }

    [Fact]
    public async Task The_inbox_holds_what_a_player_got_and_not_what_they_sent()
    {
        using var sender = await TestPlayer.SignInAsync(factory);
        using var player = await TestPlayer.SignInAsync(factory);
        for (var start = 0; start < 3; start++)
            await sender.JsonAsync(HttpMethod.Post, "api", "api/messages/v1/sendMultiple",
                new { ToPlayerIds = new[] { player.Id }, Type = 20, Data = "" });
        await sender.FormAsync(HttpMethod.Post, "api", "api/messages/v2/send",
            ("ToPlayerId", player.Id), ("Type", 10), ("Data", ""));

        async Task<List<int>> Inbox(TestPlayer whose) => (await whose.GetAsync("api", "api/messages/v2/get")).Item2
            .EnumerateArray().Where(m => Prop(m, "FromPlayerId").GetInt64() == sender.Id)
            .Select(m => Prop(m, "Type").GetInt32()).Order().ToList();
        Assert.Equal([10, 20], await Inbox(player)); // "is online" is kept once
        Assert.Empty(await Inbox(sender));
    }

    // ── Chat ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Only_the_people_in_a_conversation_can_read_or_write_it()
    {
        using var a = await TestPlayer.SignInAsync(factory);
        using var b = await TestPlayer.SignInAsync(factory);
        using var c = await TestPlayer.SignInAsync(factory);
        using var stranger = await TestPlayer.SignInAsync(factory);

        foreach (var others in new[] { new[] { b.Id }, [b.Id, c.Id] })
        {
            var created = await a.FormAsync(HttpMethod.Post, "chat", "thread",
                [.. others.Select(id => ("ids", (object?)id)), ("messageContents", Text("secret"))]);
            Assert.Equal(200, created.Status);
            var thread = await factory.DbAsync(db => db.ChatThreads.OrderByDescending(t => t.Id).Select(t => t.Id).FirstAsync());

            Assert.Equal(200, (await b.GetAsync("chat", $"thread/{thread}?messageCount=5")).Status);
            Assert.Equal(404, (await stranger.GetAsync("chat", $"thread/{thread}?messageCount=5")).Status);
            Assert.Empty((await stranger.GetAsync("chat", $"thread/{thread}/message?messageCount=5&mode=2")).Body.EnumerateArray());
            await stranger.FormAsync(HttpMethod.Post, "chat", $"thread/{thread}", ("messageContents", Text("hi")));
            await stranger.FormAsync(HttpMethod.Post, "chat", $"thread/{thread}/message/1/read");
            await stranger.FormAsync(HttpMethod.Post, "chat", $"thread/{thread}/snooze", ("snooze", "True"));

            // Marking a group as read used to make you one of its members.
            Assert.Equal(404, (await stranger.GetAsync("chat", $"thread/{thread}")).Status);
            Assert.Single((await b.GetAsync("chat", $"thread/{thread}/message?messageCount=50&mode=2")).Body.EnumerateArray());
        }
    }

    [Fact]
    public async Task Opening_a_conversation_returns_the_number_of_messages_asked_for()
    {
        using var a = await TestPlayer.SignInAsync(factory);
        using var b = await TestPlayer.SignInAsync(factory);
        for (var i = 0; i < 3; i++)
            await a.FormAsync(HttpMethod.Post, "chat", "thread", ("ids", b.Id), ("messageContents", Text($"m{i}")));
        var thread = await factory.DbAsync(db => db.ChatThreads.OrderByDescending(t => t.Id).Select(t => t.Id).FirstAsync());

        var (_, two) = await a.GetAsync("chat", $"thread/{thread}?messageCount=2");
        Assert.Equal(2, Prop(two, "Messages").GetArrayLength());
        var (_, older) = await a.GetAsync("chat", $"thread/{thread}/message?messageCount=10&mode=2&referenceMessageId="
            + Prop(Prop(two, "Messages")[0], "ChatMessageId").GetRawText());
        Assert.Equal(1, older.GetArrayLength());
    }

    private static string Text(string text) => JsonSerializer.Serialize(new { Type = 0, Version = 1, Data = text });

    // ── Store ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(0, 40, 2)]   // can't afford it
    [InlineData(100, 1, 6)]  // the tile showed an old price
    [InlineData(100, 36, 0)] // 40 with the member discount
    public async Task Buying_says_why_when_it_did_not_happen(long balance, int shownPrice, int reason)
    {
        using var player = await TestPlayer.SignInAsync(factory);
        await SetBalanceAsync(player, balance);
        var slug = $"consumable-{Guid.NewGuid():N}";
        var item = await factory.AddAsync(new StoreItemEntity { Slug = slug, DisplayName = "Snack", Price = 40, CurrencyType = 2, IsActive = true });

        // The game picks its message from this; a failed request only gets a general one.
        var (status, body) = await player.JsonAsync(HttpMethod.Post, "api", "api/storefronts/v2/buyItem",
            new { StorefrontType = 1, CurrencyType = 2, PurchasableItemId = item.Id, RequestedPrice = shownPrice });

        Assert.Equal((200, reason), (status, Prop(Prop(body, "BalanceUpdates")[0], "UpdateResponse").GetInt32()));
        Assert.Equal(reason == 0, await factory.DbAsync(db => db.GiftPackages.AnyAsync(g => g.RecipientPlayerId == player.Id && g.SourceStoreItemId == item.Id)));
        Assert.Equal(reason == 0 ? balance - 36 : balance, await BalanceAsync(player));
    }

    [Fact]
    public async Task An_xp_boost_costs_and_pays_what_the_server_says()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        await SetBalanceAsync(player, 10_000);
        var eventId = (await player.GetAsync("api", "api/progressionEvents/active")).Body.GetInt64();
        var offer = (await player.GetAsync("api", $"api/progressionEvents/{eventId}/xpboosts")).Body[0];
        var id = Prop(offer, "ProgressionEventPurchasableXpBoostId").GetString();
        var cost = Prop(offer, "Cost").GetInt32();
        var xp = Prop(offer, "XpCap").GetInt32();

        Assert.Equal(409, await BuyAsync(0, 100_000));
        Assert.Equal(404, (await player.FormAsync(HttpMethod.Post, "api", "api/storefronts/v1/buyProgressionEventXpBoost",
            ("progressionEventId", eventId), ("purchasableXpBoostId", Guid.NewGuid()), ("requestedPrice", 0), ("expectedXp", 5000))).Status);
        Assert.Equal(10_000, await BalanceAsync(player));
        Assert.Equal(200, await BuyAsync(cost, xp));
        Assert.Equal(409, await BuyAsync(cost, xp)); // still cooling down

        async Task<int> BuyAsync(int price, int expectedXp) =>
            (await player.FormAsync(HttpMethod.Post, "api", "api/storefronts/v1/buyProgressionEventXpBoost",
                ("progressionEventId", eventId), ("purchasableXpBoostId", id), ("requestedPrice", price), ("expectedXp", expectedXp))).Status;
    }

    // ── Keepsakes ────────────────────────────────────────────────────────

    [Fact]
    public async Task Keepsakes_are_placed_by_the_rooms_owners_and_pay_xp_once()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var visitor = await TestPlayer.SignInAsync(factory);
        var room = await factory.AddAsync(new RoomEntity { Name = $"Keep{Guid.NewGuid():N}"[..20], CreatorPlayerId = owner.Id, Accessibility = 1 });
        var request = new { RoomId = room.Id, SubRoomId = (long?)null, KeepsakeCategory = 2 };

        Assert.False(Prop((await visitor.JsonAsync(HttpMethod.Post, "api", "api/keepsakes", request)).Body, "success").GetBoolean());
        Assert.False(Prop((await visitor.JsonAsync(HttpMethod.Post, "api", "api/keepsakes",
            new { Category = "room", EventKey = $"room:{room.Id}:-:2:{Guid.NewGuid():N}" })).Body, "success").GetBoolean());
        var keepsake = Prop((await owner.JsonAsync(HttpMethod.Post, "api", "api/keepsakes", request)).Body, "value").GetGuid();

        var before = await XpAsync(visitor);
        Assert.Equal(25, await CollectAsync(visitor));
        Assert.Equal(before + 25, await XpAsync(visitor));
        Assert.Equal(0, await CollectAsync(visitor));
        Assert.Equal(0, await CollectAsync(owner));

        async Task<int> CollectAsync(TestPlayer who) =>
            Prop(Prop((await who.FormAsync(HttpMethod.Post, "api", $"api/keepsakes/{keepsake}/collect")).Body, "value"), "TotalXp").GetInt32();
        Task<int> XpAsync(TestPlayer who) => factory.DbAsync(db => db.Players.Where(p => p.Id == who.Id).Select(p => p.XP).SingleAsync());
    }

    // ── Rooms, reports, sign-in, gifts ───────────────────────────────────

    [Fact]
    public async Task Recent_rooms_page()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        for (var i = 0; i < 3; i++)
        {
            var room = await factory.AddAsync(new RoomEntity { Name = $"V{i}{Guid.NewGuid():N}"[..20], CreatorPlayerId = player.Id, Accessibility = 1 });
            await factory.AddAsync(new RoomVisitEntity { RoomId = room.Id, PlayerId = player.Id, LastVisitAt = DateTime.UtcNow.AddMinutes(-i) });
        }
        var first = await NamesAsync(0);
        var second = await NamesAsync(2);
        Assert.Equal(2, first.Count);
        Assert.Single(second);
        Assert.Empty(first.Intersect(second));

        async Task<List<string?>> NamesAsync(int skip) =>
            (await player.GetAsync("rooms", $"rooms/visitedby/me?skip={skip}&take=2")).Body.EnumerateArray()
                .Select(r => Prop(r, "Name").GetString()).ToList();
    }

    [Fact]
    public async Task A_cheat_report_keeps_who_it_is_about()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        await player.FormAsync(HttpMethod.Post, "api", "api/PlayerReporting/v1/hile",
            ("Message", "speed"), ("Type", 4), ("ReportedPlayer", 777));
        var body = await factory.DbAsync(db => db.BugReports.Where(r => r.ReporterPlayerId == player.Id).Select(r => r.Body).SingleAsync());
        Assert.Contains("ReportedPlayer=777", body);
    }

    [Fact]
    public async Task Migrating_a_login_only_moves_your_own()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        Task<string?> PlatformIdAsync() => factory.DbAsync(db => db.Players.Where(p => p.Id == player.Id).Select(p => (string?)p.LastPlatformId).SingleAsync());
        var old = await PlatformIdAsync();
        await player.FormAsync(HttpMethod.Post, "auth", "cachedlogin/migrate", ("legacyPlatformId", "someone-else"), ("newPlatformId", "76561190000000001"));
        Assert.Equal(old, await PlatformIdAsync());
        await player.FormAsync(HttpMethod.Post, "auth", "cachedlogin/migrate", ("legacyPlatformId", old), ("newPlatformId", "76561190000000002"));
        Assert.Equal("76561190000000002", await PlatformIdAsync());
    }

    private Task<long> BalanceAsync(TestPlayer player) => factory.DbAsync(db =>
        db.CurrencyBalances.Where(b => b.PlayerId == player.Id && b.CurrencyType == 2).Select(b => b.Balance).SingleAsync());

    private Task<int> SetBalanceAsync(TestPlayer player, long balance) => factory.DbAsync(async db =>
    {
        var row = await db.CurrencyBalances.FirstOrDefaultAsync(b => b.PlayerId == player.Id && b.CurrencyType == 2);
        if (row is null) db.CurrencyBalances.Add(row = new CurrencyBalanceEntity { PlayerId = player.Id, CurrencyType = 2 });
        row.Balance = balance;
        return await db.SaveChangesAsync();
    });
}
