using System.Text.Json;
using DorkNet.Server.Binding;
using DorkNet.Server.Controllers.Match;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using static DorkNet.Server.Tests.TestHelpers;
using EventResult = DorkNet.Server.Controllers.API.PlayerEvents.PlayerEventsController.EventResult;

namespace DorkNet.Server.Tests;

/// <summary>Who finds, answers and enters player events.</summary>
public sealed class PlayerEvents2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    private const string Location = "76d98498-60a1-430c-ab76-b54a29b7a163";

    [Theory]
    [InlineData(WireAccessibility.Public, true, true)]
    [InlineData(WireAccessibility.Unlisted, false, true)]
    [InlineData(WireAccessibility.Private, false, false)]
    public async Task Lists_and_links_show_what_the_player_may_know(WireAccessibility accessibility, bool listed, bool opens)
    {
        using var host = await TestPlayer.SignInAsync(factory);
        using var guest = await TestPlayer.SignInAsync(factory);
        using var stranger = await TestPlayer.SignInAsync(factory);
        var evt = await EventAsync(host, e => e.Accessibility = (int)accessibility);
        Assert.Equal(EventResult.Success, await InviteAsync(host, evt, guest));

        foreach (var list in new[] { "v1", "v2", $"v1/search?query={evt.Title}", $"v1/searchlive?query={evt.Title}", $"v1/search?query=%23{evt.Tags[0]}" })
            foreach (var anyone in new[] { host, guest, stranger })
                Assert.Equal(listed, await HasAsync(anyone, list, evt));
        // The room's and the player's own lists also have what somebody is part of.
        Assert.True(await HasAsync(host, $"v1/room/{evt.RoomId}", evt));
        Assert.True(await HasAsync(guest, $"v1/room/{evt.RoomId}", evt));
        Assert.Equal(listed, await HasAsync(stranger, $"v1/room/{evt.RoomId}", evt));
        var (_, theirs) = await stranger.GetAsync("api", $"api/playerevents/v1/all/{host.Id}");
        Assert.Equal(opens, Contains(theirs.GetProperty("Created"), evt));

        Assert.Equal(200, (await guest.GetAsync("api", $"api/playerevents/v1/{evt.Id}")).Status);
        Assert.Equal(opens ? 200 : 404, (await stranger.GetAsync("api", $"api/playerevents/v1/{evt.Id}")).Status);
        Assert.Equal(opens ? 1 : 0, (await stranger.GetAsync("api", $"api/playerevents/v1/{evt.Id}/responses")).Body.GetArrayLength());
        Assert.Equal(opens ? EventResult.Success : EventResult.PrivateEvent, await AnswerAsync(stranger, evt, 0));

        var nobody = opens ? MatchmakingError.Success : MatchmakingError.EventIsPrivate;
        Assert.Equal(MatchmakingError.Success, (await GoAsync(guest, $"event/{evt.Id}")).Error);
        Assert.Equal(nobody, (await GoAsync(stranger, $"event/{evt.Id}")).Error);
        // Following a guest, or their instance, is no way around it.
        Assert.Equal(nobody, (await GoAsync(stranger, $"player/{guest.Id}")).Error);
    }

    [Fact]
    public async Task Events_are_found_by_name_tag_creator_and_room()
    {
        using var host = await TestPlayer.SignInAsync(factory);
        using var other = await TestPlayer.SignInAsync(factory);
        var evt = await EventAsync(host);
        var (creator, room) = await factory.DbAsync(async db =>
            ((await db.Players.SingleAsync(p => p.Id == host.Id)).Username, (await db.Rooms.SingleAsync(r => r.Id == evt.RoomId)).Name));
        var stranger = await factory.DbAsync(async db => (await db.Players.SingleAsync(p => p.Id == other.Id)).Username);

        foreach (var (query, found) in new[]
                 {
                     ("@" + creator, true), ("@" + creator.ToUpperInvariant(), true), ("^" + room, true), ($"#{evt.Tags[0]} @{creator} ^{room} {evt.Title}", true),
                     ("@" + stranger, false), ("^nowhere" + room, false), ($"@{creator} #other", false),
                 })
            foreach (var list in new[] { "search", "searchlive" })
                Assert.True(found == await HasAsync(other, $"v1/{list}?query={Uri.EscapeDataString(query)}", evt), $"{list} {query}");
    }

    [Fact]
    public async Task Invitations_are_answered_and_counted()
    {
        using var host = await TestPlayer.SignInAsync(factory);
        using var guest = await TestPlayer.SignInAsync(factory);
        using var friend = await TestPlayer.SignInAsync(factory);
        var evt = await EventAsync(host, e => e.Accessibility = 0);

        Assert.Equal(EventResult.Success, await InviteAsync(host, evt, guest));
        var message = await factory.DbAsync(db => db.Messages.SingleAsync(m => m.RecipientPlayerId == guest.Id && m.PlayerEventId == evt.Id));
        Assert.Equal((SystemNotificationService.MessageType.PlayerEventInvitation, evt.RoomId), (message.Type, message.RoomId));
        var (_, inbox) = await guest.GetAsync("api", "api/messages/v2/get");
        Assert.Contains(inbox.EnumerateArray(), m => m.GetProperty("PlayerEventId").ValueKind == JsonValueKind.Number
            && m.GetProperty("PlayerEventId").GetInt64() == evt.Id);
        Assert.Equal(3, await ResponseAsync(guest, evt));
        Assert.Equal(0, await AttendeesAsync(host, evt));

        // Twice, nobody, and by a guest of a private event.
        Assert.Equal(EventResult.PlayerAlreadyInvited, await InviteFailureAsync(host, evt, guest.Id));
        Assert.Equal(EventResult.PlayerDoesNotExist, await InviteFailureAsync(host, evt, 987654321));
        Assert.Equal(EventResult.PrivateEvent, await InviteAsync(guest, evt, friend));

        foreach (var (answer, attending) in new[] { (1, 0), (0, 1), (2, 0) })
        {
            Assert.Equal(EventResult.Success, await AnswerAsync(guest, evt, answer));
            Assert.Equal(attending, await AttendeesAsync(host, evt));
        }
        Assert.Equal(EventResult.SomethingWentWrong, await AnswerAsync(guest, evt, 3));
        Assert.Equal(EventResult.DoesNotExist, await AnswerAsync(guest, new PlayerEventEntity { Id = 987654321 }, 0));

        // Taking the answer back leaves the invitation.
        await guest.JsonAsync(HttpMethod.Post, "api", "api/playerevents/v1/deleteResponse", new { PlayerEventId = evt.Id });
        Assert.Equal(3, await ResponseAsync(guest, evt));

        var open = await EventAsync(host);
        Assert.Equal(EventResult.Success, await InviteAsync(guest, open, friend));
        await friend.JsonAsync(HttpMethod.Post, "api", "api/playerevents/v1/deleteResponse", new { PlayerEventId = open.Id });
        Assert.Null(await ResponseAsync(friend, open));
    }

    /// <summary>The game keeps lists of its own player's events and answers, and
    /// changes them on these pushes only.</summary>
    [Fact]
    public async Task Players_are_told_of_their_own_events_and_answers()
    {
        var (server, hub) = CapturingHubContext.Attach(factory);
        using var host = await TestPlayer.SignInAsync(server, factory.ApexDomain);
        using var guest = await TestPlayer.SignInAsync(server, factory.ApexDomain);
        var room = await RoomAsync(host);
        var (_, made) = await host.JsonAsync(HttpMethod.Post, "api", "api/playerevents/v2", new
        {
            Name = "Told", RoomId = room.Id, StartTime = DateTime.UtcNow.AddMinutes(5), EndTime = DateTime.UtcNow.AddHours(1), Accessibility = 1,
        });
        var evt = new PlayerEventEntity { Id = made.GetProperty("PlayerEvent").GetProperty("PlayerEventId").GetInt64() };
        Assert.Equal(["80"], Told(host));

        // An invitation isn't an event of one's own.
        await InviteAsync(host, evt, guest);
        Assert.Equal(["83", "2"], Told(guest));
        await AnswerAsync(guest, evt, 0);
        await guest.JsonAsync(HttpMethod.Post, "api", "api/playerevents/v1/deleteResponse", new { PlayerEventId = evt.Id });
        Assert.Equal(["83", "2", "83", "84"], Told(guest));
        Assert.Equal(["80", "83", "83"], Told(host));

        await AnswerAsync(guest, evt, 1);
        var (_, deleted) = await host.JsonAsync(HttpMethod.Post, "api", $"api/playerevents/v2/delete/{evt.Id}", new { });
        // The game remembers this event again, and leaves it out only if it's over.
        Assert.True(deleted.GetProperty("PlayerEvent").GetProperty("EndTime").GetDateTime() < DateTime.UtcNow);
        Assert.Equal("82", Told(guest)[^1]);
        Assert.Equal("82", Told(host)[^1]);

        List<string?> Told(TestPlayer who) => hub.To(CapturingHubContext.PlayerGroup(who.Id))
            .Select(f => f.Id).Where(id => id is "2" or "80" or "81" or "82" or "83" or "84").ToList();
    }

    [Fact]
    public async Task Events_open_and_close_on_time()
    {
        using var host = await TestPlayer.SignInAsync(factory);
        using var guest = await TestPlayer.SignInAsync(factory);
        var now = DateTime.UtcNow;
        var soon = await EventAsync(host, e => (e.StartsAt, e.EndsAt) = (now.AddMinutes(30), now.AddHours(2)));
        var later = await EventAsync(host, e => (e.StartsAt, e.EndsAt) = (now.AddHours(2), now.AddHours(3)));
        var over = await EventAsync(host, e => (e.StartsAt, e.EndsAt) = (now.AddHours(-2), now.AddHours(-1)));

        Assert.Equal(MatchmakingError.Success, (await GoAsync(host, $"event/{soon.Id}")).Error);
        Assert.Equal(MatchmakingError.EventNotStarted, (await GoAsync(guest, $"event/{soon.Id}")).Error);
        Assert.Equal(MatchmakingError.EventNotStarted, (await GoAsync(host, $"event/{later.Id}")).Error);
        Assert.Equal(MatchmakingError.EventAlreadyFinished, (await GoAsync(guest, $"event/{over.Id}")).Error);
        Assert.Equal(MatchmakingError.NoSuchGame, (await GoAsync(guest, "event/987654321")).Error);

        await factory.DbAsync(db => db.Rooms.Where(r => r.Id == soon.RoomId).ExecuteUpdateAsync(s => s.SetProperty(r => r.State, 1)));
        Assert.Equal(MatchmakingError.NoSuchRoom, (await GoAsync(host, $"event/{soon.Id}")).Error);
        Assert.False(await HasAsync(guest, "v1", soon));
    }

    [Fact]
    public async Task Guests_meet_in_an_instance_of_the_event()
    {
        using var host = await TestPlayer.SignInAsync(factory);
        using var guest = await TestPlayer.SignInAsync(factory);
        using var third = await TestPlayer.SignInAsync(factory);
        using var passer = await TestPlayer.SignInAsync(factory);
        // A private room of the organizer, in its second sub-room.
        var room = await RoomAsync(host, accessibility: 0);
        var evt = await EventAsync(host, e => (e.RoomId, e.SubRoomId) = (room.Id, 2));

        var first = await GoAsync(host, $"event/{evt.Id}");
        var second = await GoAsync(guest, $"event/{evt.Id}");
        Assert.Equal(evt.Id, first.Instance.GetProperty("eventId").GetInt64());
        Assert.Equal((int)WireRoomInstanceType.Event, first.Instance.GetProperty("roomInstanceType").GetInt32());
        Assert.Equal(2, first.Instance.GetProperty("subRoomId").GetInt64());
        Assert.Equal(first.Photon, second.Photon);
        Assert.Equal(first.Id, second.Id);

        // Through a door, the event goes on.
        var door = await GoAsync(guest, $"room/{room.Id}/1");
        Assert.Equal(evt.Id, door.Instance.GetProperty("eventId").GetInt64());
        Assert.NotEqual(first.Photon, door.Photon);
        // Following somebody, their instance, or an invite.
        Assert.Equal(door.Photon, (await GoAsync(third, $"player/{guest.Id}")).Photon);
        Assert.Equal(first.Photon, (await GoAsync(third, $"instance/{first.Id}")).Photon);
        // Outside of the event the room is still private.
        Assert.Equal(MatchmakingError.NoSuchRoom, (await GoAsync(passer, $"room/{room.Id}")).Error);

        var (_, instances) = await passer.GetAsync("match", $"event/{evt.Id}/instances");
        Assert.Equal(2, instances.GetArrayLength());
        var (_, live) = await passer.GetAsync("api", $"api/playerevents/v1/searchlive?query={evt.Title}");
        Assert.Equal(3, live[0].GetProperty("PlayerCount").GetInt32());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_full_event_turns_away_or_opens_another_instance(bool multi)
    {
        using var host = await TestPlayer.SignInAsync(factory);
        using var guest = await TestPlayer.SignInAsync(factory);
        using var third = await TestPlayer.SignInAsync(factory);
        var evt = await EventAsync(host, e => (e.Capacity, e.IsMultiInstance) = (1, multi));

        var first = await GoAsync(host, $"event/{evt.Id}");
        var second = await GoAsync(guest, $"event/{evt.Id}");
        // Whoever is inside can always come back.
        Assert.Equal(first.Photon, (await GoAsync(host, $"event/{evt.Id}")).Photon);
        Assert.Equal(MatchmakingError.EventIsFull, (await GoAsync(third, $"player/{host.Id}")).Error);
        if (!multi)
        {
            Assert.Equal(MatchmakingError.EventIsFull, second.Error);
            return;
        }
        Assert.Equal((int)WireRoomInstanceType.MultiInstanceEvent, second.Instance.GetProperty("roomInstanceType").GetInt32());
        Assert.NotEqual(first.Photon, second.Photon);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(2, (await host.GetAsync("match", $"event/{evt.Id}/instances")).Body.GetArrayLength());
    }

    [Fact]
    public async Task Changes_that_cannot_be_are_refused()
    {
        using var host = await TestPlayer.SignInAsync(factory);
        using var other = await TestPlayer.SignInAsync(factory);
        var mine = await RoomAsync(host);
        var hidden = await RoomAsync(other, accessibility: 0);
        var club = (await factory.AddAsync(new ClubEntity { Name = $"Club{Guid.NewGuid():N}"[..20], CreatorPlayerId = other.Id })).Id;
        await factory.AddAsync(new ClubMembershipEntity { ClubId = club, PlayerId = host.Id });
        var own = (await factory.AddAsync(new ClubEntity { Name = $"Club{Guid.NewGuid():N}"[..20], CreatorPlayerId = host.Id })).Id;
        var start = DateTime.UtcNow.AddHours(1);

        async Task<(EventResult, JsonElement)> Create(long room, long? sub = null, long? clubId = null, double hours = 1, string? image = "a.jpg")
        {
            var (_, body) = await host.JsonAsync(HttpMethod.Post, "api", "api/playerevents/v2", new
            {
                RoomId = room, SubRoomId = sub, ClubId = clubId, Name = "Party", Description = "Fun", Tags = new[] { "party" },
                ImageName = image, StartTime = start, EndTime = start.AddHours(hours), Accessibility = 2, IsMultiInstance = true,
                SupportMultiInstanceRoomChat = true, DefaultBroadcastPermissions = 256, CanRequestBroadcastPermissions = int.MaxValue,
            });
            return ((EventResult)body.GetProperty("Result").GetInt32(), body.GetProperty("PlayerEvent"));
        }

        Assert.Equal(EventResult.RoomDoesNotExist, (await Create(987654321)).Item1);
        Assert.Equal(EventResult.RoomDoesNotExist, (await Create(hidden.Id)).Item1);
        Assert.Equal(EventResult.SubRoomDoesNotExist, (await Create(mine.Id, sub: 9)).Item1);
        Assert.Equal(EventResult.InvalidClubPermissions, (await Create(mine.Id, clubId: club)).Item1);
        Assert.Equal(EventResult.EventDatesInvalid, (await Create(mine.Id, hours: -1)).Item1);

        var (result, made) = await Create(mine.Id, sub: 2, clubId: own);
        Assert.Equal(EventResult.Success, result);
        var id = made.GetProperty("PlayerEventId").GetInt64();
        var (_, read) = await host.GetAsync("api", $"api/playerevents/v1/{id}");
        Assert.Equal((2, own, "a.jpg", 2, 256, int.MaxValue), (read.GetProperty("SubRoomId").GetInt32(), read.GetProperty("ClubId").GetInt64(),
            read.GetProperty("ImageName").GetString(), read.GetProperty("Accessibility").GetInt32(),
            read.GetProperty("DefaultBroadcastPermissions").GetInt32(), read.GetProperty("CanRequestBroadcastPermissions").GetInt32()));
        Assert.True(read.GetProperty("IsMultiInstance").GetBoolean() && read.GetProperty("SupportMultiInstanceRoomChat").GetBoolean());
        Assert.Equal("party", read.GetProperty("Tags")[0].GetProperty("Tag").GetString());

        Assert.Equal(string.Empty, (await Create(mine.Id, image: null)).Item2.GetProperty("ImageName").GetString());

        async Task<EventResult> Put(TestPlayer by, string field, params (string, object?)[] form) =>
            (EventResult)(await by.FormAsync(HttpMethod.Put, "api", $"api/playerevents/v2/{id}/{field}", form)).Body.GetProperty("Result").GetInt32();

        Assert.Equal(EventResult.DoesNotOwnEvent, await Put(other, "name", ("name", "Mine")));
        Assert.Equal(EventResult.RoomDoesNotExist, await Put(host, "room", ("roomId", hidden.Id)));
        Assert.Equal(EventResult.InvalidClubPermissions, await Put(host, "club", ("clubId", club)));
        Assert.Equal(EventResult.EventDatesInvalid, await Put(host, "time", ("startTime", start), ("endTime", start.AddHours(-1))));
        Assert.Equal(EventResult.Success, await Put(host, "club", ("clubId", "")));
        Assert.Equal(EventResult.Success, await Put(host, "accessibility", ("accessibility", "Private")));
        var evt = await factory.DbAsync(db => db.PlayerEvents.SingleAsync(e => e.Id == id));
        Assert.Equal((mine.Id, null, 0, "Party"), (evt.RoomId, evt.ClubId, evt.Accessibility, evt.Title));
    }

    [Fact]
    public async Task A_club_lists_its_own_events_only()
    {
        using var host = await TestPlayer.SignInAsync(factory);
        using var other = await TestPlayer.SignInAsync(factory);
        var club = (await factory.AddAsync(new ClubEntity { Name = $"Club{Guid.NewGuid():N}"[..20], CreatorPlayerId = host.Id })).Id;
        await factory.AddAsync(new ClubMembershipEntity { ClubId = club, PlayerId = host.Id, Permissions = 127 });

        // An event of a member that has nothing to do with the club.
        var elsewhere = await EventAsync(host);
        async Task<JsonElement> Listed() => (await other.GetAsync("api", $"api/playerevents/v1/club/{club}")).Body.GetProperty("Events");
        Assert.Equal(0, (await Listed()).GetArrayLength());
        var theirs = await EventAsync(host, e => e.ClubId = club);
        await EventAsync(host, e => (e.ClubId, e.Accessibility) = (club, 0));
        Assert.True(Contains(await Listed(), theirs));
        Assert.Equal(1, (await Listed()).GetArrayLength());
        Assert.False(await HasAsync(other, $"v1/clubs?id={club}", elsewhere));
        Assert.True(await HasAsync(other, $"v1/clubs?id={club}", theirs));
    }

    [Fact]
    public async Task Settings_kept_as_json_move_into_the_event()
    {
        using var host = await TestPlayer.SignInAsync(factory);
        using var other = await TestPlayer.SignInAsync(factory);
        var evt = await EventAsync(host);
        var notTheirs = await EventAsync(host);
        await factory.AddAsync(
            // Players can write any setting of their own.
            new PlayerSettingEntity
            {
                PlayerId = other.Id, Key = $"playerevent:{notTheirs.Id}:wire", Value = """{"ImageName":"mine.jpg","Accessibility":0}""",
            },
            new PlayerSettingEntity
            {
                PlayerId = host.Id, Key = $"playerevent:{evt.Id}:wire",
                Value = """{"SubRoomId":2,"ClubId":7,"ImageName":"b.jpg","Accessibility":0,"IsMultiInstance":true,"Tags":["old","one"]}""",
            },
            new PlayerSettingEntity { PlayerId = host.Id, Key = $"playerevent:{evt.Id}:club", Value = "7" },
            new PlayerSettingEntity { PlayerId = host.Id, Key = "playerevent:987654321:wire", Value = "broken" });

        await factory.DbAsync(async db => { await PlayerEventService.MoveSettingsAsync(db); return 0; });

        var moved = await factory.DbAsync(db => db.PlayerEvents.SingleAsync(e => e.Id == evt.Id));
        Assert.Equal((2L, 7L, "b.jpg", 0, true, "old,one"),
            (moved.SubRoomId, moved.ClubId, moved.ImageName, moved.Accessibility, moved.IsMultiInstance, moved.TagsCsv));
        var kept = await factory.DbAsync(db => db.PlayerEvents.SingleAsync(e => e.Id == notTheirs.Id));
        Assert.Equal((string.Empty, 1), (kept.ImageName, kept.Accessibility));
        Assert.False(await factory.DbAsync(db => db.PlayerSettings.AnyAsync(s => s.Key.StartsWith("playerevent:"))));
    }

    [Fact]
    public async Task An_instance_somebody_closed_takes_no_followers()
    {
        using var host = await TestPlayer.SignInAsync(factory);
        using var other = await TestPlayer.SignInAsync(factory);
        var evt = await EventAsync(host);
        foreach (var where in new[] { $"event/{evt.Id}", $"room/{evt.RoomId}" })
        {
            var there = await GoAsync(host, where);
            Assert.Equal(MatchmakingError.Success, there.Error);
            Assert.Equal((MatchmakingError.Success, there.Id), await FollowAsync());
            Assert.Equal(200, (await host.SendAsync(HttpMethod.Put, "match", $"roominstance/{there.Id}/markprivate", null)).Status);
            Assert.Equal(MatchmakingError.RoomInstanceIsPrivate, (await FollowAsync()).Error);
        }

        async Task<(MatchmakingError Error, long Id)> FollowAsync()
        {
            var answer = await GoAsync(other, $"player/{host.Id}");
            return (answer.Error, answer.Id);
        }
    }

    private Task<RoomEntity> RoomAsync(TestPlayer creator, int accessibility = 1) => factory.DbAsync(async db =>
    {
        var room = new RoomEntity
        {
            Name = $"Hall{Guid.NewGuid():N}"[..20], CreatorPlayerId = creator.Id, Accessibility = accessibility,
            LocationReplicationId = Location,
        };
        db.Add(room);
        await db.SaveChangesAsync();
        for (var i = 0; i < 2; i++)
            db.Add(new RoomSceneEntity { RoomId = room.Id, OrderIndex = i, Name = $"Part{i}", RoomSceneLocationId = Location });
        await db.SaveChangesAsync();
        return room;
    });

    /// <summary>A public event that is on now.</summary>
    private async Task<PlayerEventEntity> EventAsync(TestPlayer host, Action<PlayerEventEntity>? change = null)
    {
        var name = $"e{Guid.NewGuid():N}"[..20];
        var evt = new PlayerEventEntity
        {
            CreatorPlayerId = host.Id, Title = name, Tags = [$"t{name}"],
            StartsAt = DateTime.UtcNow.AddMinutes(-5), EndsAt = DateTime.UtcNow.AddHours(1),
        };
        change?.Invoke(evt);
        if (evt.RoomId == 0) evt.RoomId = (await RoomAsync(host)).Id;
        return await factory.AddAsync(evt);
    }

    private static bool Contains(JsonElement list, PlayerEventEntity evt) =>
        list.EnumerateArray().Any(e => e.GetProperty("PlayerEventId").GetInt64() == evt.Id);

    private static async Task<bool> HasAsync(TestPlayer player, string list, PlayerEventEntity evt)
    {
        var (status, body) = await player.GetAsync("api", $"api/playerevents/{list}");
        Assert.Equal(200, status);
        return Contains(body, evt);
    }

    private static async Task<EventResult> AnswerAsync(TestPlayer player, PlayerEventEntity evt, int type) =>
        (EventResult)(await player.JsonAsync(HttpMethod.Post, "api", "api/playerevents/v1/respond",
            new { PlayerEventId = evt.Id, Type = type })).Body.GetProperty("Result").GetInt32();

    private static async Task<JsonElement> InviteBodyAsync(TestPlayer by, PlayerEventEntity evt, long id) =>
        (await by.JsonAsync(HttpMethod.Post, "api", "api/playerevents/v1/bulkInvite",
            new { PlayerEventId = evt.Id, InvitedPlayerIds = new[] { id } })).Body;

    private static async Task<EventResult> InviteAsync(TestPlayer by, PlayerEventEntity evt, TestPlayer who) =>
        (EventResult)(await InviteBodyAsync(by, evt, who.Id)).GetProperty("Result").GetInt32();

    private static async Task<EventResult> InviteFailureAsync(TestPlayer by, PlayerEventEntity evt, long id) =>
        (EventResult)(await InviteBodyAsync(by, evt, id)).GetProperty("FailedInvites")[0].GetProperty("Result").GetInt32();

    private Task<int?> ResponseAsync(TestPlayer player, PlayerEventEntity evt) => factory.DbAsync(db => db.PlayerEventResponses
        .Where(r => r.EventId == evt.Id && r.PlayerId == player.Id).Select(r => (int?)r.Response).SingleOrDefaultAsync());

    private static async Task<int> AttendeesAsync(TestPlayer player, PlayerEventEntity evt) =>
        (await player.GetAsync("api", $"api/playerevents/v1/{evt.Id}")).Body.GetProperty("AttendeeCount").GetInt32();

    private static async Task<(MatchmakingError Error, JsonElement Instance, string? Photon, long Id)> GoAsync(TestPlayer player, string where)
    {
        var (status, body) = await player.FormAsync(HttpMethod.Post, "match", $"matchmake/{where}", ("JoinMode", 0));
        Assert.Equal(200, status);
        var instance = body.GetProperty("roomInstance");
        var there = instance.ValueKind == JsonValueKind.Object;
        return ((MatchmakingError)body.GetProperty("errorCode").GetInt32(), instance,
            there ? instance.GetProperty("photonRoomId").GetString() : null, there ? instance.GetProperty("roomInstanceId").GetInt64() : 0);
    }
}
