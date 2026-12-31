using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace DorkNet.Server.Services;

/// <summary>Paying, handing out and sharing what was paid belong together: all
/// of it is saved, or nothing.</summary>
public static class PlayerTransactions
{
    /// <summary>One request of a player's after the other: a second one waits
    /// here until the first is done, and then sees what it left. Read balances
    /// and what the player owns after this, not before.</summary>
    /// <param name="alsoPaid">Players who get a share of it. Everybody is held
    /// in the same order, so two who buy from each other at the same moment
    /// don't wait for each other forever.</param>
    public static Task<IDbContextTransaction> BeginForPlayerAsync(this DorkNetDbContext db, long playerId, params long[] alsoPaid) =>
        db.BeginForPlayersAsync(alsoPaid.Append(playerId));

    public static async Task<IDbContextTransaction> BeginForPlayersAsync(this DorkNetDbContext db, IEnumerable<long> playerIds)
    {
        var tx = await db.Database.BeginTransactionAsync();
        foreach (var id in playerIds.Distinct().Order())
            await db.Players.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.XP, p => p.XP));
        return tx;
    }

    /// <summary>Adds to a balance of tokens, acorns or tickets, or takes away
    /// from it. The database does the sum, so two payments at once both count.</summary>
    public static async Task<long> AddCurrencyAsync(this DorkNetDbContext db, long playerId, int currencyType, long amount)
    {
        var balance = db.CurrencyBalances.Where(c => c.PlayerId == playerId && c.CurrencyType == currencyType);
        await db.UpdateOrAddAsync(
            () => balance.ExecuteUpdateAsync(s => s
                .SetProperty(c => c.Balance, c => c.Balance + amount < 0 ? 0 : c.Balance + amount)
                .SetProperty(c => c.UpdatedAt, DateTime.UtcNow)),
            new CurrencyBalanceEntity
            {
                PlayerId = playerId, CurrencyType = currencyType, Balance = Math.Max(0, amount), UpdatedAt = DateTime.UtcNow,
            });
        return await balance.Select(c => c.Balance).FirstAsync();
    }

    /// <summary>The same for a currency a room made itself.</summary>
    public static async Task<long> AddRoomCurrencyAsync(this DorkNetDbContext db, long playerId, long currencyId, long amount)
    {
        var balance = db.RoomCurrencyBalances.Where(b => b.PlayerId == playerId && b.RoomCurrencyId == currencyId);
        await db.UpdateOrAddAsync(
            () => balance.ExecuteUpdateAsync(s => s
                .SetProperty(b => b.Balance, b => b.Balance + amount < 0 ? 0 : b.Balance + amount)
                .SetProperty(b => b.UpdatedAt, DateTime.UtcNow)),
            new RoomCurrencyBalanceEntity
            {
                PlayerId = playerId, RoomCurrencyId = currencyId, Balance = Math.Max(0, amount), UpdatedAt = DateTime.UtcNow,
            });
        return await balance.Select(b => b.Balance).FirstAsync();
    }

    private static async Task UpdateOrAddAsync(this DorkNetDbContext db, Func<Task<int>> update, object first)
    {
        // What the caller changed so far must not get mixed up with adding the row.
        await db.SaveChangesAsync();
        if (await update() > 0) return;
        db.Add(first);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Another request added it at the same moment.
            db.Entry(first).State = EntityState.Detached;
            if (await update() == 0) throw;
            return;
        }
        // The database keeps the balance; a copy in memory would go stale.
        db.Entry(first).State = EntityState.Detached;
    }
}
