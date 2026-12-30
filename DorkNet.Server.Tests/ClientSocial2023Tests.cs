using System.Text.Json;
using static DorkNet.Server.Tests.TestHelpers;
using DorkNet.Server.Binding;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Hubs;
using DorkNet.Server.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DorkNet.Server.Tests;

/// <summary>Kicking, gifts, introductions, cheers and the room switches, sent
/// with the 2023 client's own field names.</summary>
public sealed class ClientSocial2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    private const string Kicked = "22", KickFailed = "23", Message = "2";

    // ── Kicking ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_kick_vote_needs_more_than_half_of_the_others(bool secondVoteIsYes)
    {
        var (server, hub) = WithCapturingHub();
        var players = await SignInAsync(server, 5);
        var (target, opener, second, third) = (players[1], players[2], players[3], players[4]);
        await JoinAsync(await RoomAsync(players[0]), players);

        Assert.True(await VoteAsync(opener, target, true, "Trolling"));
        var ask = Assert.Single(Frames(hub, second, Message), f => f.Msg.GetProperty("Type").GetInt32() == 5);
        Assert.Equal(target.Id, ask.Msg.GetProperty("FromPlayerId").GetInt64());
        Assert.Equal("Trolling", ask.Msg.GetProperty("Data").GetString());
        Assert.DoesNotContain(Frames(hub, target, Message), f => f.Msg.GetProperty("Type").GetInt32() == 5);
        Assert.Empty(Frames(hub, target, Kicked));

        Assert.True(await VoteAsync(second, target, secondVoteIsYes));
        Assert.True(await VoteAsync(third, target, secondVoteIsYes));

        Assert.Equal(secondVoteIsYes ? 1 : 0, Frames(hub, target, Kicked).Count);
        Assert.Equal(secondVoteIsYes ? 0 : 1, Frames(hub, opener, KickFailed).Count);
    }

    [Fact]
    public async Task The_room_owner_kicks_at_once_and_cannot_be_kicked_by_a_guest()
    {
        var (server, hub) = WithCapturingHub();
        var players = await SignInAsync(server, 3);
        var (owner, guest, outsider) = (players[0], players[1], players[2]);
        await JoinAsync(await RoomAsync(owner), owner, guest);

        Assert.False(await InstantKickAsync(guest, owner));
        Assert.False(await InstantKickAsync(owner, outsider));
        Assert.Empty(Frames(hub, owner, Kicked));
        Assert.True(await InstantKickAsync(owner, guest));
        Assert.Single(Frames(hub, guest, Kicked));
    }

    private static async Task<bool> VoteAsync(TestPlayer voter, TestPlayer target, bool yes, string reason = "") =>
        Prop((await voter.FormAsync(HttpMethod.Post, "api", "api/PlayerReporting/v3/voteToKick",
            ("PlayerId", target.Id), ("Response", yes), ("Reason", reason), ("GameSessionId", 0))).Body, "Success").GetBoolean();

    private static async Task<bool> InstantKickAsync(TestPlayer by, TestPlayer target) =>
        Prop((await by.JsonAsync(HttpMethod.Post, "api", "api/PlayerReporting/v1/instantKick",
            new { GameSessionId = 0, PlayerIds = new[] { target.Id } })).Body, "Success").GetBoolean();

    [Fact]
    public async Task A_room_ban_sends_who_is_inside_to_their_dorm()
    {
        var (server, hub) = WithCapturingHub();
        var players = await SignInAsync(server, 3);
        var (owner, guest, other) = (players[0], players[1], players[2]);
        var room = await RoomAsync(owner);
        await JoinAsync(room, owner, guest, other);

        Assert.Equal(200, (await owner.FormAsync(HttpMethod.Post, "rooms", $"rooms/{room}/bans",
            ("banMask", "0"), ("id", guest.Id))).Status);
        var kick = Assert.Single(Frames(hub, guest, Kicked)).Msg;
        Assert.Equal("You were banned from this room.", kick.GetProperty("VoteKickReason").GetString());
        Assert.Empty(Frames(hub, other, Kicked));
        Assert.Empty(Frames(hub, owner, Kicked));
    }

    [Fact]
    public async Task A_party_invite_in_a_chat_leads_to_whoever_sent_it()
    {
        using var host = await TestPlayer.SignInAsync(factory);
        using var friend = await TestPlayer.SignInAsync(factory);
        using var stranger = await TestPlayer.SignInAsync(factory);
        var room = await RoomAsync(host);
        await factory.DbAsync(db => db.Rooms.Where(r => r.Id == room).ExecuteUpdateAsync(s => s.SetProperty(r => r.Accessibility, 0)));
        await JoinAsync(room, host);
        var invite = await SayAsync(1, "@Host sent a party invite!");
        var place = Prop(Prop((await host.GetAsync("match", $"player?id={host.Id}")).Body.EnumerateArray().Single(), "roomInstance"), "roomInstanceId").GetInt64();

        Assert.Equal((78, 0L), await JoinInviteAsync(stranger, invite));
        // The number of a private place opens nothing.
        Assert.Equal(78, Prop((await stranger.FormAsync(HttpMethod.Post, "match", $"matchmake/chatinvite/{host.Id}/{place}")).Body, "errorCode").GetInt32());
        Assert.Equal((0, place), await JoinInviteAsync(friend, invite));

        Assert.Equal((80, 0L), await JoinInviteAsync(friend, await SayAsync(0, "hello")));
        await factory.DbAsync(db => db.ChatMessages.Where(m => m.Id == invite.Message)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.SentAt, DateTime.UtcNow.AddMinutes(-31))));
        Assert.Equal((40, 0L), await JoinInviteAsync(friend, invite));

        async Task<(long Thread, long Message)> SayAsync(int type, string text)
        {
            await host.FormAsync(HttpMethod.Post, "chat", "thread", ("ids", friend.Id),
                ("messageContents", JsonSerializer.Serialize(new { Type = type, Version = 1, Data = text })));
            var said = await factory.DbAsync(db => db.ChatMessages.Where(m => m.SenderPlayerId == host.Id).OrderByDescending(m => m.Id).FirstAsync());
            return (await factory.DbAsync(db => db.ChatThreads.Where(t => t.ThreadKey == said.ThreadKey).Select(t => t.Id).SingleAsync()), said.Id);
        }

        static async Task<(int Error, long Place)> JoinInviteAsync(TestPlayer who, (long Thread, long Message) what)
        {
            var (_, body) = await who.FormAsync(HttpMethod.Post, "match", $"matchmake/chatinvite/{what.Thread}/{what.Message}");
            var place = Prop(body, "roomInstance");
            return (Prop(body, "errorCode").GetInt32(), place.ValueKind == JsonValueKind.Object ? Prop(place, "roomInstanceId").GetInt64() : 0);
        }
    }

    /// <summary>Every camera photo has savedImageType 1 (ShareCamera); only
    /// accessibility says whether others may see it.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task A_camera_photo_is_as_public_as_the_player_chose(int accessibility, bool seenByOthers)
    {
        var players = await SignInAsync(factory, 2);
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 0, 0]), "image", "file.bin" },
            { new StringContent($$"""{"playerIds":[],"savedImageType":1,"roomId":0,"playerEventId":0,"accessibility":{{accessibility}}}"""), "imgMeta" },
        };
        Assert.Equal(200, (await players[0].SendAsync(HttpMethod.Post, "api", "api/images/v4/uploadsaved", form)).Status);

        var album = $"api/images/v5/player/{players[0].Id}";
        Assert.Equal(seenByOthers ? 1 : 0, (await players[1].GetAsync("api", album)).Body.GetArrayLength());
        Assert.Equal(accessibility, Prop(Assert.Single((await players[0].GetAsync("api", album)).Body.EnumerateArray()), "Accessibility").GetInt32());
        Assert.Equal(1, (await players[0].GetAsync("api", "api/images/v1/listsaved")).Body.GetProperty("Images").GetArrayLength());
    }

    // ── Room switches ────────────────────────────────────────────────────

    [Fact]
    public async Task Turning_comments_off_stops_new_comments_and_encryption_reaches_the_instance()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var guest = await TestPlayer.SignInAsync(factory);
        var room = await RoomAsync(owner);

        Assert.True(await CommentAsync());
        Assert.False(Prop((await guest.FormAsync(HttpMethod.Put, "rooms", $"rooms/{room}/comments", ("disable", true))).Body, "success").GetBoolean());
        Assert.True(Prop((await owner.FormAsync(HttpMethod.Put, "rooms", $"rooms/{room}/comments", ("disable", true))).Body, "success").GetBoolean());
        Assert.False(await CommentAsync());

        await owner.FormAsync(HttpMethod.Put, "rooms", $"rooms/{room}/voice_chat_encryption", ("encryptVoiceChat", true));
        var (_, joined) = await guest.FormAsync(HttpMethod.Post, "match", $"matchmake/room/{room}", ("ClientJoinData", "door=2"));
        Assert.True(Prop(Prop(joined, "roomInstance"), "EncryptVoiceChat").GetBoolean());

        async Task<bool> CommentAsync() =>
            Prop((await guest.FormAsync(HttpMethod.Post, "roomcomments", $"comments/create/{room}",
                ("message", "hi"), ("subRoomId", 1), ("style", 0), ("positionX", 0), ("positionY", 0), ("positionZ", 0))).Body, "success").GetBoolean();
    }

    // ── Gifts, introductions, cheers ─────────────────────────────────────

    [Fact]
    public async Task A_consumable_moves_to_the_other_player_once()
    {
        using var giver = await TestPlayer.SignInAsync(factory);
        using var receiver = await TestPlayer.SignInAsync(factory);
        var slug = $"snack-{Guid.NewGuid():N}";
        await factory.AddAsync(new StoreItemEntity { Slug = slug, DisplayName = "Snack", Category = "consumable", Price = 1, IsActive = true },
            new PlayerInventoryEntity { PlayerId = giver.Id, ItemSlug = slug, Quantity = 1 });
        var desc = StoreService.TryGetConsumableItemDesc(slug, out var d) ? d : slug;

        Assert.True(await GiveAsync());
        Assert.False(await GiveAsync());
        Assert.Equal(1, await CountAsync(receiver));
        Assert.Equal(0, await CountAsync(giver));

        async Task<bool> GiveAsync() => Prop((await giver.JsonAsync(HttpMethod.Post, "api", "api/consumables/v1/transfer",
            new { CreatorPlayerId = receiver.Id, ConsumableItemDesc = desc })).Body, "Success").GetBoolean();
        Task<int> CountAsync(TestPlayer who) => factory.DbAsync(db =>
            db.PlayerInventory.Where(i => i.PlayerId == who.Id && i.ItemSlug == slug).SumAsync(i => i.Quantity));
    }

    [Fact]
    public async Task A_free_gift_arrives_once_a_day_with_its_message()
    {
        using var sender = await TestPlayer.SignInAsync(factory);
        using var friend = await TestPlayer.SignInAsync(factory);
        Assert.True(await SendAsync());
        Assert.False(await SendAsync());
        var gift = await factory.DbAsync(db => db.GiftPackages.SingleAsync(g =>
            g.RecipientPlayerId == friend.Id && g.FromPlayerId == (int)sender.Id));
        Assert.Equal("Enjoy", gift.Message);

        async Task<bool> SendAsync() => Prop((await sender.JsonAsync(HttpMethod.Post, "api", "api/freegifts/v1/sendmultiple",
            new { ToPlayerIds = new[] { friend.Id }, Message = "Enjoy", GiftContext = 0 })).Body, "Success").GetBoolean();
    }

    [Fact]
    public async Task Introductions_only_go_between_your_own_friends()
    {
        using var me = await TestPlayer.SignInAsync(factory);
        using var friend = await TestPlayer.SignInAsync(factory);
        using var about = await TestPlayer.SignInAsync(factory);
        using var stranger = await TestPlayer.SignInAsync(factory);
        foreach (var other in new[] { friend, about })
        {
            await me.FormAsync(HttpMethod.Post, "api", $"api/relationships/v2/sendfriendrequest?id={other.Id}");
            await other.FormAsync(HttpMethod.Post, "api", $"api/relationships/v2/acceptfriendrequest?id={me.Id}");
        }

        await me.JsonAsync(HttpMethod.Post, "api", "api/relationships/sendfriendintroductions",
            new { ToPlayerIds = new[] { friend.Id, stranger.Id }, AboutPlayerId = about.Id });

        var sent = await factory.DbAsync(db => db.Messages.Where(m => m.Type == 130 && m.SenderPlayerId == me.Id).ToListAsync());
        var message = Assert.Single(sent);
        Assert.Equal((friend.Id, about.Id.ToString()), (message.RecipientPlayerId, message.Body));
    }

    [Fact]
    public async Task A_photo_cheer_can_be_taken_back()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var photo = await factory.AddAsync(new PhotoEntity { UploaderPlayerId = player.Id + 1000, BlobName = $"{Guid.NewGuid():N}.jpg" });
        Assert.Equal([1, 1, 0], new List<int> { await CheerAsync(true), await CheerAsync(true), await CheerAsync(false) });

        async Task<int> CheerAsync(bool cheer)
        {
            await player.JsonAsync(HttpMethod.Post, "api", "api/images/v1/cheer", new { SavedImageId = photo.Id, Cheer = cheer });
            return await factory.DbAsync(db => db.Photos.Where(p => p.Id == photo.Id).Select(p => p.CheerCount).SingleAsync());
        }
    }

    [Fact]
    public async Task A_referral_reward_is_claimed_once_and_only_when_earned()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        await factory.AddAsync(new PlayerSettingEntity
        {
            PlayerId = player.Id, Key = $"referral:credited:{player.Id}:{player.Id + 1}", Value = DateTime.UtcNow.ToString("o"),
        });
        Assert.Equal([0, 1, 0], new List<int> { await ClaimAsync(2), await ClaimAsync(1), await ClaimAsync(1) });

        async Task<int> ClaimAsync(int tier) => Prop((await player.FormAsync(HttpMethod.Post, "api",
            "api/incentivizedreferrals/claim", ("ReferralRewardId", tier))).Body, "value").GetArrayLength();
    }

    // ── Chat ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_shared_photo_stays_a_photo_and_mute_switches_off_again()
    {
        using var a = await TestPlayer.SignInAsync(factory);
        using var b = await TestPlayer.SignInAsync(factory);
        await a.FormAsync(HttpMethod.Post, "chat", "thread", ("ids", b.Id),
            ("messageContents", JsonSerializer.Serialize(new { Type = 2, Version = 1, Data = "photo.jpg" })));
        var message = await factory.DbAsync(db => db.ChatMessages.OrderByDescending(m => m.Id).FirstAsync());
        Assert.Equal((2, "photo.jpg"), (message.Type, message.Body));

        var thread = await factory.DbAsync(db => db.ChatThreads.Where(t => t.ThreadKey == message.ThreadKey).Select(t => t.Id).SingleAsync());
        Assert.NotEqual(JsonValueKind.Null, (await SnoozeAsync(true)).ValueKind);
        Assert.Equal(JsonValueKind.Null, (await SnoozeAsync(false)).ValueKind);

        async Task<JsonElement> SnoozeAsync(bool on) =>
            Prop((await a.FormAsync(HttpMethod.Post, "chat", $"thread/{thread}/snooze", ("snooze", on))).Body, "snoozedUntil");
    }

    // ── Enum names ───────────────────────────────────────────────────────

    [Theory]
    [InlineData("Unlisted", 2)]
    [InlineData("2", 2)]
    [InlineData("nonsense", null)]
    [InlineData("99", null)]
    [InlineData(null, null)]
    public void Client_enums_arrive_as_names_or_numbers(string? raw, int? expected) =>
        Assert.Equal(expected, WireEnum.Parse<WireAccessibility>(raw));

    // ── Helpers ──────────────────────────────────────────────────────────

    private (WebApplicationFactory<Program>, CapturingHubContext) WithCapturingHub()
    {
        var hub = new CapturingHubContext();
        return (factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IHubContext<NotifyHub>>();
            services.AddSingleton<IHubContext<NotifyHub>>(hub);
        })), hub);
    }

    private async Task<TestPlayer[]> SignInAsync(WebApplicationFactory<Program> server, int count)
    {
        var players = new TestPlayer[count];
        for (var i = 0; i < count; i++) players[i] = await TestPlayer.SignInAsync(server, factory.ApexDomain);
        return players;
    }

    private static IReadOnlyList<CapturingHubContext.SentFrame> Frames(CapturingHubContext hub, TestPlayer to, string id) =>
        hub.To(CapturingHubContext.PlayerGroup(to.Id), id);

    private static async Task JoinAsync(long room, params TestPlayer[] players)
    {
        foreach (var player in players)
            Assert.Equal(200, (await player.FormAsync(HttpMethod.Post, "match", $"matchmake/room/{room}")).Status);
    }

    private async Task<long> RoomAsync(TestPlayer owner)
    {
        var room = await factory.AddAsync(new RoomEntity
        {
            Name = $"Social{Guid.NewGuid():N}"[..20], CreatorPlayerId = owner.Id, Accessibility = 1,
        });
        await factory.AddAsync(new RoomSceneEntity { RoomId = room.Id, Name = "Home", OrderIndex = 0, MaxPlayers = 12 });
        return room.Id;
    }
}
