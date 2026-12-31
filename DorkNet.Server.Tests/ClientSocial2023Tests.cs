using System.Text.Json;
using static DorkNet.Server.Tests.TestHelpers;
using DorkNet.Server.Binding;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Hubs;
using DorkNet.Server.Services;
using DorkNet.Server.Startup;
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

    /// <summary>"Do you want to invite your party to go with you?": everyone
    /// named gets an invite that leads into the leader's place, also a private
    /// one.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public async Task The_party_is_invited_to_where_its_leader_goes(int accessibility)
    {
        var (server, hub) = WithCapturingHub();
        var players = await SignInAsync(server, 3);
        var (leader, member, other) = (players[0], players[1], players[2]);
        var room = await RoomAsync(leader);
        await factory.DbAsync(db => db.Rooms.Where(r => r.Id == room).ExecuteUpdateAsync(s => s.SetProperty(r => r.Accessibility, accessibility)));

        var (_, went) = await leader.FormAsync(HttpMethod.Post, "match", $"matchmake/room/{room}", ("AdditionalPlayerIds", member.Id));
        var place = Prop(Prop(went, "roomInstance"), "roomInstanceId").GetInt64();

        var invite = Assert.Single(Frames(hub, member, Message)).Msg;
        Assert.Equal((6, room), (invite.GetProperty("Type").GetInt32(), invite.GetProperty("RoomId").GetInt64()));
        Assert.Empty(Frames(hub, other, Message));
        Assert.Empty(Frames(hub, leader, Message));

        var (_, followed) = await member.FormAsync(HttpMethod.Post, "match", $"matchmake/invite/{invite.GetProperty("Id").GetInt64()}");
        Assert.Equal(place, Prop(Prop(followed, "roomInstance"), "roomInstanceId").GetInt64());
    }

    /// <summary>Answering "wants to join your game" with Invite makes the game
    /// send the invite and, while it removes the request, "declined" too.</summary>
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task Inviting_who_asked_to_join_is_not_a_decline(bool invites, int declined)
    {
        var (server, hub) = WithCapturingHub();
        var players = await SignInAsync(server, 2);
        var (host, asker) = (players[0], players[1]);
        var room = await RoomAsync(host);
        await JoinAsync(room, host);

        if (invites)
            Assert.Equal(200, (await host.FormAsync(HttpMethod.Post, "match", "invite",
                ("playerId", asker.Id), ("roomInstanceId", room * 100_000))).Status);
        Assert.Equal(200, (await host.FormAsync(HttpMethod.Post, "api", "api/messages/v2/send",
            ("ToPlayerId", asker.Id), ("Type", 11), ("Data", ""))).Status);

        Assert.Equal(declined, Frames(hub, asker, Message).Count(f => f.Msg.GetProperty("Type").GetInt32() == 11));
    }

    // ── Friends ──────────────────────────────────────────────────────────

    /// <summary>The game counts the friend requests among its messages.</summary>
    [Theory]
    [InlineData("acceptfriendrequest")]
    [InlineData("removefriend")]
    public async Task An_answered_friend_request_is_gone_from_the_messages(string answer)
    {
        var (server, hub) = WithCapturingHub();
        var players = await SignInAsync(server, 2);
        var (asker, me) = (players[0], players[1]);
        await me.FormAsync(HttpMethod.Post, "api", "api/relationships/v1/mute", ("PlayerId", asker.Id));
        await asker.GetAsync("api", $"api/relationships/v2/sendfriendrequest?id={me.Id}");
        var request = Assert.Single(await RequestsAsync());

        await me.GetAsync("api", $"api/relationships/v2/{answer}?id={asker.Id}");

        Assert.Empty(await RequestsAsync());
        Assert.Equal(request, Assert.Single(Frames(hub, me, "3")).Msg.GetProperty("Id").GetInt64());
        var (_, seen) = await me.GetAsync("api", $"api/relationships/v2/personaldetails/{asker.Id}");
        Assert.Equal((answer == "removefriend" ? 0 : 3, 1), (Prop(seen, "RelationshipType").GetInt32(), Prop(seen, "Muted").GetInt32()));

        async Task<long[]> RequestsAsync() =>
            (await me.GetAsync("api", "api/messages/v2/get")).Body.EnumerateArray().Where(m => Prop(m, "Type").GetInt32() == 4).Select(m => Prop(m, "Id").GetInt64()).ToArray();
    }

    [Fact]
    public async Task Requests_answered_long_ago_are_cleared_away()
    {
        var (server, _) = WithCapturingHub();
        var players = await SignInAsync(server, 3);
        var (friend, asker, me) = (players[0].Id, players[1].Id, players[2].Id);

        var left = await factory.DbAsync(async db =>
        {
            db.Relationships.AddRange(
                new() { RequesterId = friend, TargetId = me, Status = RelationshipStatus.Friend },
                new() { RequesterId = asker, TargetId = me, Status = RelationshipStatus.PendingSent });
            db.Messages.AddRange(new[] { friend, asker }.Select(from => new MessageEntity
            {
                SenderPlayerId = from, RecipientPlayerId = me, Type = SystemNotificationService.MessageType.FriendInvite,
            }));
            await db.SaveChangesAsync();
            await DatabaseBootstrap.DropAnsweredFriendRequestsAsync(db);
            return await db.Messages.Where(m => m.RecipientPlayerId == me).Select(m => m.SenderPlayerId).ToListAsync();
        });

        Assert.Equal([asker], left);
    }

    // ── Ignoring ─────────────────────────────────────────────────────────

    /// <summary>The client ends an "ignore" with two requests at once and shows
    /// what it was told last.</summary>
    [Fact]
    public async Task Ending_an_ignore_is_the_last_thing_the_client_hears()
    {
        var (server, hub) = WithCapturingHub();
        var players = await SignInAsync(server, 2);
        var (me, other) = (players[0], players[1]);
        Task Send(string what) => me.FormAsync(HttpMethod.Post, "api", $"api/relationships/v1/{what}", ("PlayerId", other.Id));

        for (var round = 0; round < 15; round++)
        {
            await Task.WhenAll(Send("ignore"), Send("mute"));
            await Task.WhenAll(Send("unignore"), Send("unmute"));

            var last = Frames(hub, me, "1").Last().Msg;
            Assert.Equal((0, 0), (last.GetProperty("Ignored").GetInt32(), last.GetProperty("Muted").GetInt32()));
        }
        Assert.Equal(60, Frames(hub, me, "1").Count);
    }

    private static async Task<bool> VoteAsync(TestPlayer voter, TestPlayer target, bool yes, string reason = "") =>
        Prop((await voter.FormAsync(HttpMethod.Post, "api", "api/PlayerReporting/v3/voteToKick",
            ("PlayerId", target.Id), ("Response", yes), ("Reason", reason), ("GameSessionId", 0))).Body, "Success").GetBoolean();

    private static async Task<bool> InstantKickAsync(TestPlayer by, TestPlayer target) =>
        Prop((await by.JsonAsync(HttpMethod.Post, "api", "api/PlayerReporting/v1/instantKick",
            new { GameSessionId = 0, PlayerIds = new[] { target.Id } })).Body, "Success").GetBoolean();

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

    [Fact]
    public async Task A_deleted_comment_disappears_for_the_people_in_the_room()
    {
        var (server, hub) = WithCapturingHub();
        var players = await SignInAsync(server, 3);
        var (owner, author, guest) = (players[0], players[1], players[2]);
        var room = await RoomAsync(owner);
        await JoinAsync(room, [guest]);
        var (_, made) = await author.FormAsync(HttpMethod.Post, "roomcomments", $"comments/create/{room}", ("message", "hi"), ("style", 0));
        var id = Prop(Prop(made, "value"), "CommentId").GetInt64();

        await guest.SendAsync(HttpMethod.Delete, "roomcomments", $"comments/delete/{id}", null);
        Assert.Empty(Frames(hub, guest, "RoomCommentDeleted"));
        await owner.SendAsync(HttpMethod.Delete, "roomcomments", $"comments/delete/{id}", null);
        foreach (var player in players)
            Assert.Equal(id, Prop(Assert.Single(Frames(hub, player, "RoomCommentDeleted")).Msg, "CommentId").GetInt64());
    }

    /// <summary>Message 110. Moderators and up look after a room's comments.</summary>
    [Fact]
    public async Task Those_who_look_after_a_room_hear_of_new_comments_once()
    {
        var (server, hub) = WithCapturingHub();
        var players = await SignInAsync(server, 4);
        var (owner, moderator, host, author) = (players[0], players[1], players[2], players[3]);
        var room = await RoomAsync(owner);
        await factory.AddAsync(
            new RoomRoleEntity { RoomId = room, PlayerId = moderator.Id, Role = RoomRoleRules.StoredModerator, Accepted = true },
            new RoomRoleEntity { RoomId = room, PlayerId = host.Id, Role = RoomRoleRules.StoredHost, Accepted = true });

        foreach (var text in new[] { "one", "two" })
            await author.FormAsync(HttpMethod.Post, "roomcomments", $"comments/create/{room}", ("message", text), ("style", 0));
        foreach (var player in new[] { owner, moderator })
        {
            var notice = Assert.Single(await NoticesAsync(player));
            Assert.Equal(room, Prop(notice, "RoomId").GetInt64());
            Assert.Equal(2, Frames(hub, player, Message).Count);
        }
        Assert.Empty(await NoticesAsync(host));

        // Somebody's own comment is no news to them.
        await owner.FormAsync(HttpMethod.Post, "roomcomments", $"comments/create/{room}", ("message", "three"), ("style", 0));
        Assert.Equal(2, Frames(hub, owner, Message).Count);
        Assert.Empty(await NoticesAsync(author));

        async Task<List<JsonElement>> NoticesAsync(TestPlayer player) =>
            [.. (await player.GetAsync("api", "api/messages/v2/get")).Body.EnumerateArray().Where(m => Prop(m, "Type").GetInt32() == 110)];
    }

    // ── Gifts, introductions, cheers ─────────────────────────────────────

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

    /// <summary>The game ignores both answers: it opens the choice on the push
    /// and shows the item it gets as a gift box.</summary>
    [Fact]
    public async Task A_reward_choice_is_pushed_and_the_chosen_item_comes_once_in_a_box()
    {
        var (server, hub) = WithCapturingHub();
        var player = (await SignInAsync(server, 1))[0];
        await player.FormAsync(HttpMethod.Post, "api", "api/gamerewards/v1/request", ("rewardType", 2), ("giftContext", 0));
        var offer = Assert.Single(Frames(hub, player, "RewardSelectionReceived")).Msg;
        var chosen = offer.GetProperty("GiftDrop2");
        var pending = Assert.Single((await player.GetAsync("api", "api/gamerewards/v1/pending")).Body.EnumerateArray());
        Assert.Equal(offer.GetProperty("RewardSelectionId").GetInt64(), Prop(pending, "RewardSelectionId").GetInt64());

        Assert.Equal([true, false], new List<bool> { await SelectAsync(), await SelectAsync() });

        var box = Assert.Single(Frames(hub, player, "31")).Msg;
        Assert.Equal(chosen.GetProperty("AvatarItemDesc").GetString() ?? "", box.GetProperty("AvatarItemDesc").GetString() ?? "");
        Assert.Contains(chosen.GetProperty("FriendlyName").GetString()!, box.GetProperty("Message").GetString());
        Assert.Equal(1, await factory.DbAsync(db => db.GiftPackages.CountAsync(g => g.RecipientPlayerId == player.Id)));

        async Task<bool> SelectAsync() => Prop((await player.FormAsync(HttpMethod.Post, "api", "api/gamerewards/v1/select",
            ("rewardSelectionId", offer.GetProperty("RewardSelectionId").GetInt64()),
            ("giftDropId", chosen.GetProperty("GiftDropId").GetInt32()))).Body, "Success").GetBoolean();
    }

    // ── Chat ─────────────────────────────────────────────────────────────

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
        // Any number here makes it a club chat for the client, 0 as well.
        Assert.Equal(JsonValueKind.Null, Prop((await a.GetAsync("chat", $"thread/{thread}")).Body, "clubId").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, (await SnoozeAsync(true)).ValueKind);
        Assert.Equal(JsonValueKind.Null, (await SnoozeAsync(false)).ValueKind);

        async Task<JsonElement> SnoozeAsync(bool on) =>
            Prop((await a.FormAsync(HttpMethod.Post, "chat", $"thread/{thread}/snooze", ("snooze", on))).Body, "snoozedUntil");
    }

    /// <summary>The version says how the text is packed, so it has to come
    /// back as it was sent. Messages from before it was kept are told apart by
    /// their packing.</summary>
    [Theory]
    [InlineData(2, "<=>&lt;noparse&gt;Hi&lt;/noparse&gt;", 2)]
    [InlineData(1, "Hi", 1)]
    [InlineData(0, "<=>&lt;noparse&gt;Hi&lt;/noparse&gt;", 2)]
    [InlineData(0, "Hi", 1)]
    public async Task A_message_keeps_the_version_it_was_packed_in(int sent, string data, int expected)
    {
        using var a = await TestPlayer.SignInAsync(factory);
        using var b = await TestPlayer.SignInAsync(factory);
        await a.FormAsync(HttpMethod.Post, "chat", "thread", ("ids", b.Id),
            ("messageContents", JsonSerializer.Serialize(new { Type = 0, Version = sent, Data = data })));
        var message = await factory.DbAsync(db => db.ChatMessages.OrderByDescending(m => m.Id).FirstAsync());
        Assert.Equal(sent, message.Version);

        var thread = await factory.DbAsync(db => db.ChatThreads.Where(t => t.ThreadKey == message.ThreadKey).Select(t => t.Id).SingleAsync());
        using var contents = JsonDocument.Parse(Prop(Prop((await b.FormAsync(HttpMethod.Get, "chat", $"thread/{thread}")).Body, "latestMessage"), "contents").GetString()!);
        Assert.Equal((expected, data), (contents.RootElement.GetProperty("Version").GetInt32(), contents.RootElement.GetProperty("Data").GetString()));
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

    [Fact]
    public async Task Photo_lists_have_numbers_and_follow_the_sort_and_filter()
    {
        var players = await SignInAsync(factory, 2);
        var (me, room) = (players[0], 8_800_000L + Random.Shared.Next(100_000));
        await AddAsync("mine", me.Id, 1, isPublic: false);
        await AddAsync("theirs", players[1].Id, 2, isPublic: false);
        await AddAsync("cheered", players[1].Id, 3, cheers: 5);
        await AddAsync("ofme", players[1].Id, 4, tagged: $"7,{me.Id}");
        await AddAsync("outfit", me.Id, 5, type: 2);

        Assert.Equal(["ofme", "cheered"], await NamesAsync("sort=CreatedAt_Desc&filter=PublicOnly"));
        Assert.Equal(["ofme", "cheered"], await NamesAsync("take=8"));
        Assert.Equal(["mine", "cheered", "ofme"], await NamesAsync("sort=CreatedAt_Asc&filter=VisibleToPlayer"));
        Assert.Equal(["cheered", "ofme", "mine"], await NamesAsync("sort=1&filter=0"));
        Assert.Equal(["ofme"], await NamesAsync("filter=PublicLocalPlayerTagged"));

        async Task AddAsync(string name, long by, int minute, bool isPublic = true, int cheers = 0, string tagged = "", int type = 1) =>
            await factory.AddAsync(new PhotoEntity
            {
                UploaderPlayerId = by, BlobName = name, RoomId = room, IsPublic = isPublic, CheerCount = cheers,
                TaggedPlayerIdsCsv = tagged, SavedImageType = type, CreatedAt = new DateTime(2026, 1, 1, 0, minute, 0, DateTimeKind.Utc),
            });
        async Task<List<string>> NamesAsync(string query)
        {
            var photos = (await me.GetAsync("api", $"api/images/v4/room/{room}?{query}")).Body.EnumerateArray().ToList();
            Assert.All(photos, p => Assert.True(Prop(p, "SavedImageId").GetInt64() > 0));
            return photos.Select(p => Prop(p, "ImageName").GetString()!).ToList();
        }
    }

    [Fact]
    public async Task Old_pictures_of_saved_outfits_are_told_from_photos()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        await factory.AddAsync(new PhotoEntity { UploaderPlayerId = player.Id, BlobName = $"outfit{player.Id}.jpg", IsPublic = false });
        await factory.AddAsync(new PhotoEntity { UploaderPlayerId = player.Id, BlobName = $"photo{player.Id}.jpg", IsPublic = false });
        await factory.DbAsync(async db =>
        {
            var avatar = await db.Avatars.FirstOrDefaultAsync(a => a.PlayerId == player.Id) ?? db.Avatars.Add(new AvatarEntity { PlayerId = player.Id }).Entity;
            avatar.SavedOutfitsJson = $$"""[{"PreviewImageName":"outfit{{player.Id}}.jpg"}]""";
            await db.SaveChangesAsync();
            await DatabaseBootstrap.MarkOutfitPicturesAsync(db);
            return 0;
        });

        var album = (await player.GetAsync("api", $"api/images/v5/player/{player.Id}")).Body.EnumerateArray().ToList();
        Assert.Equal($"photo{player.Id}.jpg", Prop(Assert.Single(album), "ImageName").GetString());
    }

    [Fact]
    public async Task A_player_can_cheer_and_both_sides_see_their_new_numbers()
    {
        var (server, hub) = WithCapturingHub();
        await using var _ = server;
        var players = await SignInAsync(server, 2);
        var (me, friend) = (players[0], players[1]);
        async Task<JsonElement> NumbersAsync(TestPlayer of) => Assert.Single((await me.GetAsync(
            "api", $"api/playerReputation/v2/bulk?id={of.Id}")).Body.EnumerateArray().ToList());
        Task<(int Status, JsonElement Body)> CheerAsync(int category) => me.FormAsync(HttpMethod.Post, "api",
            "api/PlayerCheer/v1/create", ("PlayerIdTo", friend.Id), ("CheerCategory", category), ("Anonymous", false));

        var left = Prop(await NumbersAsync(me), "CheerCredit").GetInt32();
        Assert.Equal(ReputationService.CheersPerDay, left);
        foreach (var category in ReputationService.Categories)
            Assert.True(Prop((await CheerAsync(category)).Body, "Success").GetBoolean());
        Assert.False(Prop((await CheerAsync(ReputationService.Helpful)).Body, "Success").GetBoolean());
        Assert.False(Prop((await CheerAsync(3)).Body, "Success").GetBoolean());

        Assert.Equal(left - 5, Prop(await NumbersAsync(me), "CheerCredit").GetInt32());
        var got = await NumbersAsync(friend);
        foreach (var key in new[] { "CheerGeneral", "CheerHelpful", "CheerSportsman", "CheerGreatHost", "CheerCreative" })
            Assert.Equal(1, Prop(got, key).GetInt32());
        Assert.Equal(left - 5, Prop(Frames(hub, me, "ReputationUpdate")[^1].Msg, "CheerCredit").GetInt32());
        Assert.Equal(1, Prop(Frames(hub, friend, "ReputationUpdate")[^1].Msg, "CheerCreative").GetInt32());

        // Yesterday's cheers don't count against today's.
        await factory.DbAsync(db => db.Cheers.Where(c => c.FromPlayerId == me.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CheeredAt, DateTime.UtcNow.AddDays(-2))));
        Assert.Equal(left, Prop(await NumbersAsync(me), "CheerCredit").GetInt32());
        await factory.AddAsync(new CheerEntity { FromPlayerId = me.Id, TargetPlayerId = 900_000_000, TargetRoomId = 1 },
            Enumerable.Range(2, left - 1).Select(i => (object)new CheerEntity
                { FromPlayerId = me.Id, TargetPlayerId = 900_000_000, TargetRoomId = i }).ToArray());
        Assert.False(Prop((await CheerAsync(ReputationService.General)).Body, "Success").GetBoolean());
    }

    [Fact]
    public async Task Only_a_recent_ban_takes_a_players_good_standing()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        using var other = await TestPlayer.SignInAsync(factory);
        async Task<bool> StandingAsync(int bannedUntilDays)
        {
            await factory.DbAsync(db => db.Players.Where(p => p.Id == player.Id).ExecuteUpdateAsync(s =>
                s.SetProperty(p => p.BannedUntil, DateTime.UtcNow.AddDays(bannedUntilDays))));
            return Prop((await other.GetAsync(
                "api", $"api/playerReputation/v2/bulk?id={player.Id}")).Body[0], "IsCheerful").GetBoolean();
        }

        Assert.True(Prop((await player.GetAsync(
            "api", $"api/playerReputation/v2/bulk?id={player.Id}")).Body[0], "IsCheerful").GetBoolean());
        Assert.False(await StandingAsync(3));
        Assert.False(await StandingAsync(-3));
        Assert.True(await StandingAsync(-31));
    }

    [Fact]
    public async Task The_cheer_badge_can_be_taken_off()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        async Task<JsonElement> BadgeAsync() => Prop((await player.GetAsync(
            "api", $"api/playerReputation/v2/bulk?id={player.Id}")).Body[0], "SelectedCheer");

        await player.FormAsync(HttpMethod.Post, "api", "api/PlayerCheer/v1/SetSelectedCheer", ("CheerCategory", 30));
        Assert.Equal(30, (await BadgeAsync()).GetInt32());
        await player.FormAsync(HttpMethod.Post, "api", "api/PlayerCheer/v1/SetSelectedCheer");
        Assert.Equal(JsonValueKind.Null, (await BadgeAsync()).ValueKind);
    }

    [Fact]
    public async Task Badges_with_the_old_numbers_get_the_right_ones()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        await factory.AddAsync(new CheerEntity { FromPlayerId = 1, TargetPlayerId = player.Id, Type = 1 },
            new CheerEntity { FromPlayerId = 1, TargetPlayerId = player.Id, Type = 2 },
            new CheerEntity { FromPlayerId = 1, TargetPlayerId = player.Id, Type = 30 },
            new CheerEntity { FromPlayerId = 1, TargetPlayerId = player.Id, Type = 5 });
        await using (var scope = factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ReputationService>().RepairCategoriesAsync();
        Assert.Equal([10, 30], await factory.DbAsync(db => db.Cheers.Where(c => c.TargetPlayerId == player.Id)
            .Select(c => c.Type).OrderBy(t => t).ToListAsync()));
    }

    [Fact]
    public async Task Subscribing_tells_the_client_so_that_its_button_changes()
    {
        var (server, hub) = WithCapturingHub();
        await using var _ = server;
        var players = await SignInAsync(server, 2);
        var path = $"subscription/{players[1].Id}";

        await players[0].FormAsync(HttpMethod.Post, "clubs", path);
        await players[0].FormAsync(HttpMethod.Delete, "clubs", path);
        var sent = Frames(hub, players[0], "CreatorClubSubscriptionUpdate");
        Assert.Equal([10, 0], sent.Select(f => Prop(f.Msg, "MembershipType").GetInt32()));
        Assert.All(sent, f => Assert.Equal(players[1].Id, Prop(f.Msg, "CreatorAccountId").GetInt64()));
        Assert.True(Prop(sent[0].Msg, "ClubId").GetInt64() > 0);
    }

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
