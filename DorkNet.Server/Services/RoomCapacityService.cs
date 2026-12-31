using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Services;

/// <summary>How many players fit. The owner sets it per sub-room in the game
/// ("Max Player Count in This Subroom"); there is no field for the whole room,
/// only the choice which sub-rooms count (<c>MaxPlayerCalculationMode</c>,
/// client enum DDIFIKACNBN: AllSubrooms 0, OnlyEntrySubrooms 1).</summary>
public sealed class RoomCapacityService(DorkNetDbContext db, PlayerPresenceService presence)
{
    public const int Most = 80;

    /// <summary>The room's own number: the biggest of the sub-rooms that count.</summary>
    public static int Of(RoomEntity room, IReadOnlyCollection<RoomSceneEntity> scenes)
    {
        var counted = room.MaxPlayerCalculationMode == 1
            ? scenes.Where(s => s.WireAccessibility(room.Accessibility) != 0).ToList()
            : scenes;
        if (counted.Count == 0) counted = scenes;
        return counted.Count == 0 ? room.MaxCapacity : Math.Clamp(counted.Max(s => s.MaxPlayers), 1, Most);
    }

    /// <summary>What an instance of one sub-room holds. A built-in room keeps
    /// the room's number, as does one with a single sub-room, where an admin
    /// may have raised it.</summary>
    public async Task<int> InstanceLimitAsync(long roomId, long subRoomId, int roomLimit)
    {
        var scenes = await db.RoomScenes.AsNoTracking().Where(s => s.RoomId == roomId)
            .Select(s => new { s.OrderIndex, s.MaxPlayers }).ToListAsync();
        if (scenes.Count < 2 || scenes.FirstOrDefault(s => s.OrderIndex == subRoomId) is not { } scene) return roomLimit;
        var builtIn = await db.Rooms.AnyAsync(r =>
            r.Id == roomId && r.IsAGRoom && r.CreatorPlayerId == PlayerService.SystemAccountId);
        return builtIn ? roomLimit : Math.Clamp(scene.MaxPlayers, 1, Most);
    }

    /// <summary>Gives the instances that already exist the limits set now.</summary>
    public async Task RefreshInstancesAsync(RoomEntity room)
    {
        var limits = new Dictionary<long, int>();
        async Task<int> LimitAsync(long subRoomId) => limits.TryGetValue(subRoomId, out var known)
            ? known
            : limits[subRoomId] = await InstanceLimitAsync(room.Id, subRoomId, room.MaxCapacity);

        foreach (var row in await db.PrivateInstances.Where(p => p.RoomId == room.Id).ToListAsync())
            row.MaxCapacity = await LimitAsync(row.SubRoomId);
        await db.SaveChangesAsync();

        // An event brings its own limit.
        foreach (var (instance, players) in presence.EnumerateActiveInstances(room.Id, includePrivate: true)
                     .Where(i => i.Room.EventId <= 0).ToList())
        {
            var limit = await LimitAsync(instance.SubRoomId);
            foreach (var player in players)
            {
                if (presence.GetRoom(player) is not { } here || here.RoomInstanceId != instance.RoomInstanceId
                    || here.MaxCapacity == limit) continue;
                here.MaxCapacity = limit;
                presence.SetRoom(player, here);
            }
        }
    }
}
