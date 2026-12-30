using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Services;

/// <summary>What a player plays on, and how they move in VR. The game names its
/// device at every sign-in (<c>device_class</c> of <c>connect/token</c>) and its
/// movement mode with <c>PUT player/vrmovementmode</c>; other players see both
/// in the presence.</summary>
/// <param name="DeviceClass">Unknown 0, VR 1, Screen 2, Mobile 3, VRLow 4, Quest2 5.</param>
/// <param name="VrMovementMode">Walk 0, Teleport 1.</param>
public readonly record struct PlayerDevice(int DeviceClass, int VrMovementMode)
{
    public const int Teleport = 1;

    /// <summary>PlayerSettings keys, next to the other matchmaking choices.</summary>
    public const string ClassKey = "pref:deviceClass";
    public const string MovementKey = "pref:vrMovementMode";

    public bool IsScreen => DeviceClass is 2 or 3;
    public bool IsVr => DeviceClass is 1 or 4 or 5;

    public static async Task<PlayerDevice> GetAsync(DorkNetDbContext db, long playerId) =>
        (await GetManyAsync(db, [playerId])).GetValueOrDefault(playerId);

    /// <summary>Players nothing is known about are absent.</summary>
    public static async Task<Dictionary<long, PlayerDevice>> GetManyAsync(DorkNetDbContext db, IReadOnlyCollection<long> playerIds)
    {
        if (playerIds.Count == 0) return [];
        var rows = await db.PlayerSettings.AsNoTracking()
            .Where(s => (s.Key == ClassKey || s.Key == MovementKey) && playerIds.Contains(s.PlayerId))
            .Select(s => new { s.PlayerId, s.Key, s.Value })
            .ToListAsync();
        return rows.GroupBy(r => r.PlayerId).ToDictionary(g => g.Key, g =>
        {
            int Value(string key) => int.TryParse(g.FirstOrDefault(r => r.Key == key)?.Value, out var v) ? v : 0;
            return new PlayerDevice(Value(ClassKey), Value(MovementKey));
        });
    }

    public static async Task RememberClassAsync(DorkNetDbContext db, long playerId, int? deviceClass)
    {
        if (deviceClass is not (>= 1 and <= 5) || playerId <= 0) return;
        var value = deviceClass.Value.ToString();
        var row = await db.PlayerSettings.FirstOrDefaultAsync(s => s.PlayerId == playerId && s.Key == ClassKey);
        if (row is null) db.PlayerSettings.Add(new PlayerSettingEntity { PlayerId = playerId, Key = ClassKey, Value = value });
        else if (row.Value == value) return;
        else row.Value = value;
        await db.SaveChangesAsync();
    }
}
