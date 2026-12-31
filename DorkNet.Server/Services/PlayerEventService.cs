using System.Text.Json;
using DorkNet.Server.Binding;
using DorkNet.Server.Controllers.Match;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Services;

/// <summary>
/// Who may see and enter a player event, and the room instances it runs in.
///
/// Public events are in every list. Unlisted ones are in none, but anyone with
/// the link can open and join them. Private ones exist only for their organizer
/// and the players who were invited: those have a
/// <see cref="PlayerEventResponseEntity"/>, answered or not.
///
/// An event has room instances of its own, so its guests don't end up between
/// the players who happen to be in the room. Everyone comes together in the
/// first one; a multi-instance event opens the next one when that is full.
/// </summary>
public sealed class PlayerEventService(DorkNetDbContext db, PlayerPresenceService presence)
{
    /// <summary>The game offers organizers their event an hour early
    /// (HPIOAGDJHDH.CDJMGHEILFE).</summary>
    private static readonly TimeSpan OrganizerHeadStart = TimeSpan.FromHours(1);

    /// <summary>Bits 16-23 of an event instance's id, next to 0xDD for dorms and
    /// 0xEE for private rooms (<see cref="PrivateInstanceService"/>).</summary>
    private const long InstanceMarker = 0xEF0000;

    /// <summary>Events for the lists everybody sees.</summary>
    public IQueryable<PlayerEventEntity> Listed() =>
        InExistingRooms().Where(e => e.Accessibility == (int)WireAccessibility.Public);

    /// <summary>Events for a list of one room or club: the public ones, and those
    /// the player organizes or was invited to.</summary>
    public IQueryable<PlayerEventEntity> ListedFor(long playerId) =>
        InExistingRooms().Where(e => e.Accessibility == (int)WireAccessibility.Public
            || e.CreatorPlayerId == playerId
            || db.PlayerEventResponses.Any(r => r.EventId == e.Id && r.PlayerId == playerId));

    /// <summary>Events the player can open, by link too.</summary>
    public IQueryable<PlayerEventEntity> VisibleTo(long playerId) =>
        db.PlayerEvents.Where(e => e.Accessibility != (int)WireAccessibility.Private
            || e.CreatorPlayerId == playerId
            || db.PlayerEventResponses.Any(r => r.EventId == e.Id && r.PlayerId == playerId));

    private IQueryable<PlayerEventEntity> InExistingRooms() =>
        db.PlayerEvents.Where(e => db.Rooms.Any(r => r.Id == e.RoomId && r.State == 0));

    /// <summary>Whether a player may hold events in a room: any room others can
    /// enter, and the private ones they own or have a role in.</summary>
    public Task<bool> CanHostInAsync(long roomId, long playerId) =>
        db.Rooms.AnyAsync(r => r.Id == roomId && r.State == 0
            && (r.Accessibility != 0 || r.CreatorPlayerId == playerId
                || db.RoomRoles.Any(role => role.RoomId == roomId && role.PlayerId == playerId && role.Accepted)));

    /// <summary>Why a player can't go to an event now, or Success.</summary>
    public async Task<MatchmakingError> CanEnterAsync(PlayerEventEntity evt, long playerId)
    {
        if (!await VisibleTo(playerId).AnyAsync(e => e.Id == evt.Id)) return MatchmakingError.EventIsPrivate;
        var now = DateTime.UtcNow;
        var opens = evt.CreatorPlayerId == playerId ? evt.StartsAt - OrganizerHeadStart : evt.StartsAt;
        if (now < opens) return MatchmakingError.EventNotStarted;
        if (now >= evt.EndsAt) return MatchmakingError.EventAlreadyFinished;
        // Somebody who made the room private takes it away from other people's events.
        return await CanHostInAsync(evt.RoomId, evt.CreatorPlayerId) ? MatchmakingError.Success : MatchmakingError.NoSuchRoom;
    }

    /// <summary>The event's instances with somebody in them.</summary>
    public List<(RoomInstanceDto Room, List<long> PlayerIds)> Instances(PlayerEventEntity evt) =>
        presence.EnumerateActiveInstances(evt.RoomId, includePrivate: true)
            .Where(i => i.Room.EventId == evt.Id)
            .OrderBy(i => i.Room.RoomInstanceId)
            .ToList();

    /// <summary>The live instance with this id, private ones included. The room
    /// is packed into the id, in one of the ways the instances are numbered.</summary>
    public async Task<(RoomInstanceDto Room, List<long> PlayerIds)?> FindInstanceAsync(long instanceId)
    {
        var rooms = new List<long> { instanceId / 100_000, (instanceId >> 24) & 0xFFFF };
        if ((instanceId & 0xFF0000) == InstanceMarker)
        {
            var eventId = (instanceId >> 24) & 0xFFFFFFFF;
            rooms.AddRange(await db.PlayerEvents.Where(e => e.Id == eventId).Select(e => e.RoomId).ToListAsync());
        }
        foreach (var roomId in rooms.Where(id => id > 0).Distinct())
            foreach (var live in presence.EnumerateActiveInstances(roomId, includePrivate: true))
                if (live.Room.RoomInstanceId == instanceId) return live;
        return null;
    }

    /// <summary>Turns the room's normal instance, already moved to the right
    /// sub-room, into the event's. <paramref name="number"/> is the instance to
    /// use; without one it is the first with a place left. False when the event
    /// is full.</summary>
    public bool Enter(RoomInstanceDto instance, PlayerEventEntity evt, long playerId, bool newInstance = false, int? number = null)
    {
        if (evt.Capacity > 0) instance.MaxCapacity = Math.Min(instance.MaxCapacity, evt.Capacity);
        if (number is null)
        {
            var inside = Instances(evt).Where(i => i.Room.SubRoomId == instance.SubRoomId)
                .ToDictionary(i => Number(i.Room), i => i.PlayerIds);
            if (!evt.IsMultiInstance)
            {
                if (inside.TryGetValue(0, out var players) && IsFull(players)) return false;
                number = 0;
            }
            else
            {
                number = Enumerable.Range(0, 0x10000).First(n =>
                    !inside.TryGetValue(n, out var players) || (!newInstance && !IsFull(players)));
            }
        }

        var baseName = instance.PhotonRoomId;
        instance.RoomInstanceId = InstanceMarker + number.Value + (evt.Id << 24) + ((instance.SubRoomId & 0x7F) << 56);
        instance.PhotonRoomId = $"{baseName}_event{evt.Id}" + (number > 0 ? $"_{number}" : string.Empty);
        instance.EventId = evt.Id;
        instance.RoomInstanceType = (int)(evt.IsMultiInstance ? WireRoomInstanceType.MultiInstanceEvent : WireRoomInstanceType.Event);
        instance.IsPrivate = evt.Accessibility == (int)WireAccessibility.Private;
        return true;

        bool IsFull(List<long> players) =>
            instance.MaxCapacity > 0 && players.Count >= instance.MaxCapacity && !players.Contains(playerId);
    }

    /// <summary>Which of its event's instances this is, counted from 0.</summary>
    public static int Number(RoomInstanceDto instance) => (int)(instance.RoomInstanceId & 0xFFFF);

    /// <summary>What events had no columns for used to be JSON in the player
    /// settings, so no list could look at it. Moves it over once.</summary>
    public static async Task MoveSettingsAsync(DorkNetDbContext db)
    {
        var rows = await db.PlayerSettings.Where(s => s.Key.StartsWith("playerevent:")).ToListAsync();
        if (rows.Count == 0) return;
        foreach (var row in rows)
        {
            if (row.Key.Split(':') is not [_, var number, "wire"] || !long.TryParse(number, out var id)
                // Players write their own settings, so only the organizer's row counts.
                || await db.PlayerEvents.FindAsync(id) is not { } evt || evt.CreatorPlayerId != row.PlayerId) continue;
            OldSettings? old;
            try { old = JsonSerializer.Deserialize<OldSettings>(row.Value); }
            catch (JsonException) { continue; }
            if (old is null) continue;
            evt.SubRoomId = old.SubRoomId;
            evt.ClubId = old.ClubId;
            // An event without a picture used to be saved with the word "null".
            evt.ImageName = old.ImageName is null or "null" ? string.Empty : old.ImageName;
            evt.Accessibility = old.Accessibility;
            evt.IsMultiInstance = old.IsMultiInstance;
            evt.SupportMultiInstanceRoomChat = old.SupportMultiInstanceRoomChat;
            evt.DefaultBroadcastPermissions = old.DefaultBroadcastPermissions;
            evt.CanRequestBroadcastPermissions = old.CanRequestBroadcastPermissions;
            evt.BroadcastingRoomInstanceId = old.BroadcastingRoomInstanceId;
            evt.Tags = old.Tags ?? [];
        }
        db.PlayerSettings.RemoveRange(rows);
        await db.SaveChangesAsync();
    }

    private sealed record OldSettings(
        long? SubRoomId, long? ClubId, string? ImageName, bool IsMultiInstance, bool SupportMultiInstanceRoomChat,
        int DefaultBroadcastPermissions, int CanRequestBroadcastPermissions, long? BroadcastingRoomInstanceId,
        List<string>? Tags, int Accessibility = (int)WireAccessibility.Public);
}
