using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Services;

/// <summary>Which inventions of other players somebody bought (or took for
/// free): one <c>invention_purchase:{id}</c> row in <c>ObjectiveProgress</c>
/// each. A buyer keeps an invention its creator stops selling.</summary>
public static class InventionOwnership
{
    private const string KeyPrefix = "invention_purchase:";

    public static ObjectiveProgressEntity Bought(long playerId, long inventionId) => new()
    {
        PlayerId = playerId,
        Key = KeyPrefix + inventionId,
        IsCompleted = true,
        ClearedAt = DateTime.UtcNow,
    };

    public static async Task<bool> OwnsInventionAsync(this DorkNetDbContext db, long playerId, InventionEntity invention) =>
        invention.CreatorPlayerId == playerId
        || await db.ObjectiveProgress.AnyAsync(o => o.PlayerId == playerId && o.Key == KeyPrefix + invention.Id);

    public static async Task<List<long>> BoughtInventionIdsAsync(this DorkNetDbContext db, long playerId) =>
        (await db.ObjectiveProgress.Where(o => o.PlayerId == playerId && o.Key.StartsWith(KeyPrefix)).Select(o => o.Key).ToListAsync())
        .Select(key => long.TryParse(key.AsSpan(KeyPrefix.Length), out var id) ? id : 0)
        .Where(id => id > 0).ToList();
}
