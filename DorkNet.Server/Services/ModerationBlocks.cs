using Microsoft.EntityFrameworkCore;
using DorkNet.Models.Players;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Services;

/// <summary>What keeps a player in their dorm: a ban, or a warning they have
/// not confirmed yet. The game asks once after signing in
/// (<c>FPIBGPIAOBI.MFNOEFCJJJG</c>) and, while <c>Duration</c> is above 0,
/// only starts in the dorm, locks the watch and shows its ban or warning
/// screen (<c>DormroomSceneManager.JDFOLAGHMCE</c>). It looks at the duration
/// again every moment, so a <c>ModerationUnkick</c> push with 0 frees the
/// player right away.</summary>
public static class ModerationBlocks
{
    /// <summary>What a moderator typed, as much of it as is kept. Never ends
    /// in half an emoji, which Postgres wouldn't take.</summary>
    public static string Short(string? text)
    {
        const int most = 1000;
        var typed = (text ?? string.Empty).Trim();
        return typed.Length <= most ? typed : typed[..(char.IsHighSurrogate(typed[most - 1]) ? most - 1 : most)];
    }

    /// <summary>The game writes "This ban is permanent." for this number.</summary>
    public const int Permanent = int.MaxValue;

    /// <summary>Bans this far away are the panel's and the game's "for good".</summary>
    private static readonly TimeSpan ForGood = TimeSpan.FromDays(20 * 365);

    /// <summary>A warning goes away once confirmed. This is only how long it
    /// stays when the answer to that never arrives.</summary>
    private const int WarningSeconds = 300;

    public static async Task<ModerationBlockDetail> OfAsync(DorkNetDbContext db, long playerId)
    {
        var now = DateTime.UtcNow;
        var ban = await db.Players.AsNoTracking()
            .Where(p => p.Id == playerId && p.BannedUntil > now)
            .Select(p => new { p.BannedUntil, p.BannedAt, p.BanReason, p.BanCategory })
            .FirstOrDefaultAsync();
        if (ban is not null)
        {
            var left = ban.BannedUntil!.Value - now;
            return new ModerationBlockDetail
            {
                IsBan = true,
                ReportCategory = ban.BanCategory,
                Duration = left > ForGood ? Permanent : Math.Max(1, (int)Math.Ceiling(left.TotalSeconds)),
                Message = ban.BanReason ?? string.Empty,
                TimeoutStartedAt = ban.BannedAt is DateTime at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null,
            };
        }

        var warning = await Unconfirmed(db, playerId).AsNoTracking().FirstOrDefaultAsync();
        return warning is null ? new ModerationBlockDetail() : new ModerationBlockDetail
        {
            IsWarning = true,
            ReportCategory = warning.ReportCategory,
            Duration = WarningSeconds,
            Message = warning.DisplayReason,
            TimeoutStartedAt = DateTime.SpecifyKind(warning.CreatedAt, DateTimeKind.Utc),
        };
    }

    public static IQueryable<PlayerWarningEntity> Unconfirmed(DorkNetDbContext db, long playerId) =>
        db.PlayerWarnings.Where(w => w.PlayerId == playerId && w.AcknowledgedAt == null).OrderBy(w => w.Id);

    /// <summary>Warnings used to sit in the player's own settings, where the
    /// player could read the moderator's note and delete them. Codes for ban
    /// appeals and forgotten passwords that nobody ever read lay there
    /// too.</summary>
    public static async Task MoveSettingsAsync(DorkNetDbContext db)
    {
        var rows = await db.PlayerSettings.Where(s => s.Key.StartsWith("warning:")).ToListAsync();
        foreach (var row in rows)
        {
            // message|category|created|confirmed
            var parts = row.Value.Split('|');
            var created = DateTime.TryParse(parts.ElementAtOrDefault(2), null,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
                out var at) ? at : DateTime.UtcNow;
            db.PlayerWarnings.Add(new PlayerWarningEntity
            {
                PlayerId = row.PlayerId,
                DisplayReason = Short(parts[0]), // a setting may be longer than a warning
                ReportCategory = int.TryParse(parts.ElementAtOrDefault(1), out var category) ? category : 0,
                CreatedAt = created,
                AcknowledgedAt = parts.ElementAtOrDefault(3) == "true" ? created : null,
            });
        }
        db.PlayerSettings.RemoveRange(rows);
        await db.SaveChangesAsync();
        await db.PlayerSettings
            .Where(s => s.Key.StartsWith("banappeal:") || s.Key == "password_recovery_code")
            .ExecuteDeleteAsync();
    }
}
