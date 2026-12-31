using System.Text.Json;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Services;

/// <summary>What a room sells for tokens: its owners get it for free, and
/// anybody else's tokens are shared between the owners the way the room's
/// Earnings page says.</summary>
public sealed class RoomEarningsService(DorkNetDbContext db, LevelService level)
{
    private const int TokenCurrencyType = 2;
    public const int MethodEqual = 0;
    public const int MethodCustom = 1;

    private sealed class StoredDistribution
    {
        public int Method { get; set; }
        public Dictionary<long, int>? Mapping { get; set; }
    }

    private static string SettingKey(long roomId) => $"room:earningsdist:{roomId}";

    /// <summary>What a buyer pays who agreed to a price, or null when that is
    /// not the price. The client shows a co-owner and up 0 for everything of
    /// the room they are in ("As an owner of this room, you will not be
    /// charged for this purchase.", MFDJOKOMILJ..ctor: role 30 and up).</summary>
    public async Task<long?> PriceForAsync(long roomId, long playerId, long price, long? agreed) =>
        agreed == price ? price
        : agreed == 0 && await OwnsRoomAsync(roomId, playerId) ? 0
        : null;

    private async Task<bool> OwnsRoomAsync(long roomId, long playerId) =>
        await db.Rooms.AnyAsync(r => r.Id == roomId && r.CreatorPlayerId == playerId)
        || await db.RoomRoles.AnyAsync(r => r.RoomId == roomId && r.PlayerId == playerId
            && r.Accepted && r.Role == RoomRoleRules.StoredCoOwner);

    /// <summary>Who a sale is shared between: the creator, then the co-owners.</summary>
    public async Task<long[]> OwnersAsync(long roomId)
    {
        var creator = await db.Rooms.Where(r => r.Id == roomId).Select(r => r.CreatorPlayerId).FirstOrDefaultAsync();
        var coOwners = await db.RoomRoles
            .Where(r => r.RoomId == roomId && r.Accepted && r.Role == RoomRoleRules.StoredCoOwner && r.PlayerId != creator)
            .Select(r => r.PlayerId).Distinct().OrderBy(id => id).ToListAsync();
        return [creator, .. coOwners];
    }

    /// <summary>Pay a sale out. Equal: "divided equally between the total
    /// number of co-owners", the creator being one of them. Custom: the
    /// percentages, of players who are still owners. What is left over, such as
    /// a token that can't be split, goes to the creator.</summary>
    public async Task PayOutAsync(long roomId, long tokens, string reason)
    {
        if (tokens <= 0) return;
        if (await OwnersAsync(roomId) is not [var creator, .. var coOwners] || creator <= 0) return;
        var (method, shares) = await LoadAsync(roomId, creator);

        var left = tokens;
        foreach (var id in coOwners)
        {
            var share = method == MethodCustom
                ? tokens * Math.Clamp(shares.GetValueOrDefault(id), 0, 100) / 100
                : tokens / (coOwners.Length + 1);
            share = Math.Min(share, left);
            left -= share;
            await level.GrantCurrencyAsync(id, TokenCurrencyType, share, reason);
        }
        await level.GrantCurrencyAsync(creator, TokenCurrencyType, left, reason);
    }

    public async Task<(int Method, Dictionary<long, int> Mapping)> LoadAsync(long roomId, long creatorId)
    {
        var key = SettingKey(roomId);
        var value = await db.PlayerSettings
            .Where(s => s.PlayerId == creatorId && s.Key == key).Select(s => s.Value).FirstOrDefaultAsync();
        if (value is not null)
        {
            try
            {
                if (JsonSerializer.Deserialize<StoredDistribution>(value) is { } stored)
                    return (stored.Method, stored.Mapping ?? []);
            }
            catch (JsonException) { /* unreadable: the default */ }
        }
        return (MethodEqual, new Dictionary<long, int> { [creatorId] = 100 });
    }

    public async Task SaveAsync(long roomId, long creatorId, int method, Dictionary<long, int> mapping)
    {
        var key = SettingKey(roomId);
        var payload = JsonSerializer.Serialize(new StoredDistribution { Method = method, Mapping = mapping });
        var row = await db.PlayerSettings.FirstOrDefaultAsync(s => s.PlayerId == creatorId && s.Key == key);
        if (row is null) db.PlayerSettings.Add(new PlayerSettingEntity { PlayerId = creatorId, Key = key, Value = payload });
        else row.Value = payload;
        await db.SaveChangesAsync();
    }
}
