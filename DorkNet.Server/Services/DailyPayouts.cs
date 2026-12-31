using DorkNet.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Services;

/// <summary>What can be earned once a day counts by the player's day, not by
/// the UTC one.</summary>
public static class DailyPayouts
{
    private const string DailyChallenges = "group:0";

    /// <summary>Names the player's day. It starts when the client clears the
    /// daily challenges, at midnight where the player lives, which can be in
    /// the middle of a UTC day.</summary>
    public static async Task<string> DayKeyAsync(this DorkNetDbContext db, long playerId)
    {
        var started = await db.ObjectiveProgress.Where(o => o.PlayerId == playerId && o.Key == DailyChallenges)
            .Select(o => o.ClearedAt).FirstOrDefaultAsync();
        return started is { } at && DateTime.UtcNow - at < TimeSpan.FromDays(1) ? $"{at:yyyyMMddHHmmssfff}" : $"{DateTime.UtcNow:yyyyMMdd}";
    }

    /// <summary>Clearing is up to the client, so it can't be what limits the
    /// payouts: two in 24 hours is the most that a midnight in between gives.</summary>
    public static async Task<bool> PaidTwiceTodayAsync(this DorkNetDbContext db, long playerId, string reason)
    {
        var prefix = $"reward:{reason}:";
        var since = DateTime.UtcNow.AddDays(-1);
        return await db.ObjectiveProgress.CountAsync(o =>
            o.PlayerId == playerId && o.Key.StartsWith(prefix) && o.ClearedAt > since) >= 2;
    }
}
