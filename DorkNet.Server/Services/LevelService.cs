using Microsoft.EntityFrameworkCore;
using DorkNet.Models.Config;
using DorkNet.Models.Notification;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services.Operations;

namespace DorkNet.Server.Services;

/// <summary>
/// Awards XP, computes level transitions, and adjusts currency
/// balances. Centralising these mutations behind one service avoids
/// scattered <c>db.Players.Find()</c>; <c>p.XP += n</c>; calls and
/// gives us a single place to adjust the reward curve.
///
/// Curve: <c>level = floor(sqrt(xp / 100)) + 1</c> — i.e. each level
/// costs <c>100 * (level^2 - (level-1)^2)</c> XP, scaling
/// quadratically. Level 1 starts at 0 XP, Level 2 at 100, Level 3 at
/// 400, Level 5 at 1600, Level 10 at 8100. Loose match for the
/// 2020 client's expected curve.
/// </summary>
public class LevelService(DorkNetDbContext db, NotificationService notifications, OperationsRecorder operations)
{
    public const int FirstLoginXp = 50;
    public const int InventionSavedXp = 25;
    public const int CheerReceivedXp = 10;
    public const int RoomVisitXp = 5;

    /// <summary>Add <paramref name="amount"/> XP to the player. Returns
    /// the new (level, xp) pair. Level transitions push a
    /// <c>SubscriptionUpdateProfile</c> notification with the new
    /// level. Idempotent at the row level — concurrent calls might
    /// double-grant if both load the same XP value, but the curve
    /// tolerates that.</summary>
    /// <summary>The weekly progression event, <c>yyyyMMdd</c> of its
    /// Sunday.</summary>
    public static long CurrentEventId(DateTime utcNow) =>
        long.Parse(utcNow.Date.AddDays(-(int)utcNow.DayOfWeek).ToString("yyyyMMdd"));

    /// <summary>PlayerSettings key of the XP a player earned during one
    /// event.</summary>
    public static string EventXpKey(long eventId) => $"progression.xp:{eventId}";

    public async Task<(int level, int xp)> AwardXpAsync(long playerId, int amount, string reason)
    {
        if (amount <= 0) return (1, 0);
        var player = await db.Players.FirstOrDefaultAsync(p => p.Id == playerId);
        if (player is null) return (1, 0);

        var oldLevel = player.Level;
        // A level that was given is worth its XP, or the next XP would take it away.
        player.XP = Math.Max(player.XP, LevelProgressionEntry.TotalXpFor(oldLevel)) + amount;
        player.Level = LevelForXp(player.XP);

        // The same XP moves the player along the running event's track.
        var eventKey = EventXpKey(CurrentEventId(DateTime.UtcNow));
        var eventXp = await db.PlayerSettings.FirstOrDefaultAsync(s => s.PlayerId == playerId && s.Key == eventKey);
        if (eventXp is null)
        {
            eventXp = new PlayerSettingEntity { PlayerId = playerId, Key = eventKey, Value = "0" };
            db.PlayerSettings.Add(eventXp);
        }
        eventXp.Value = ((int.TryParse(eventXp.Value, out var earned) ? earned : 0) + amount).ToString();
        await db.SaveChangesAsync();

        // Live level bar: "PlayerProgressionLevelUpdate" {PlayerId, Level, XP}
        // (handler PBOGNAPEBAI.txt:263, DTO DGFGIFIHCAJ) — the same values
        // api/players/v2/progression returns. Without it the watch kept the
        // level and XP it loaded at login until the next relog.
        await notifications.NotifyTypedAsync(playerId, "PlayerProgressionLevelUpdate",
            new { PlayerId = (int)playerId, player.Level, XP = XpInLevel(player.Level, player.XP) });

        if (player.Level > oldLevel)
        {
            // Level-up grants a small currency reward. The wallet UI
            // refreshes off the StorefrontBalanceUpdate that
            // GrantCurrencyAsync already pushes — do NOT also push
            // SubscriptionUpdateProfile ("AccountUpdate") with a
            // {Reason,Level} blob: the 2023 client deserialises that
            // channel as its Account DTO, so a non-account payload
            // decodes to a blank account (accountId 0) and logs
            // "Orphan player account (0) found" (audited 2026-07-12).
            await GrantCurrencyAsync(playerId, currencyType: 2,
                amount: 100 * (player.Level - oldLevel),
                reason: $"levelup:{oldLevel}->{player.Level}");
        }

        return (player.Level, player.XP);
    }

    /// <summary>Grant or deduct currency. <paramref name="amount"/>
    /// can be negative for deductions (e.g. spending in storefronts).
    /// Pushes <c>StorefrontBalanceUpdated</c> when the balance moves. A
    /// deduction lands in the player's purchase history unless
    /// <paramref name="isPurchase"/> is false (an admin taking tokens away).</summary>
    public async Task<long> GrantCurrencyAsync(
        long playerId, int currencyType, long amount, string reason, bool isPurchase = true)
    {
        if (amount == 0) return await GetBalanceAsync(playerId, currencyType);
        var row = await db.CurrencyBalances.FirstOrDefaultAsync(
            c => c.PlayerId == playerId && c.CurrencyType == currencyType);
        if (row is null)
        {
            row = new CurrencyBalanceEntity
            {
                PlayerId = playerId,
                CurrencyType = currencyType,
                Balance = 0,
            };
            db.CurrencyBalances.Add(row);
        }
        row.Balance = Math.Max(0, row.Balance + amount);
        row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        if (amount < 0 && isPurchase) operations.Purchased(playerId, currencyType, -amount, reason);

        // StorefrontBalanceUpdate "61" is BalanceResponseDTO {Balance,
        // CurrencyType, Platform}; the client sets that (CurrencyType,
        // Platform) bucket to Balance. Platform 0 matches every balance REST
        // response, so the buckets line up.
        await notifications.NotifyAsync(playerId,
            PushNotificationId.StorefrontBalanceUpdate,
            new { row.Balance, CurrencyType = currencyType, Platform = 0 });
        return row.Balance;
    }

    public async Task<long> GetBalanceAsync(long playerId, int currencyType) =>
        await db.CurrencyBalances
            .Where(c => c.PlayerId == playerId && c.CurrencyType == currencyType)
            .Select(c => c.Balance)
            .FirstOrDefaultAsync();

    /// <summary>Raises a player's level without XP, as some boxes do.</summary>
    public async Task GiveLevelsAsync(long playerId, int levels)
    {
        if (levels <= 0 || await db.Players.FirstOrDefaultAsync(p => p.Id == playerId) is not { } player) return;
        player.Level += levels;
        player.XP = Math.Max(player.XP, LevelProgressionEntry.TotalXpFor(player.Level));
        await db.SaveChangesAsync();
        await notifications.NotifyTypedAsync(playerId, "PlayerProgressionLevelUpdate",
            new { PlayerId = (int)playerId, player.Level, XP = XpInLevel(player.Level, player.XP) });
    }

    /// <summary>The XP since the last level, which is what the client's level
    /// bar shows; the database holds all of it.</summary>
    public static int XpInLevel(int level, int xp) => Math.Max(0, xp - LevelProgressionEntry.TotalXpFor(level));

    /// <summary>Inverse of the level→xp curve. <c>floor(sqrt(xp/100)) + 1</c>.</summary>
    public static int LevelForXp(int xp) =>
        xp <= 0 ? 1 : (int)Math.Floor(Math.Sqrt(xp / 100.0)) + 1;
}
