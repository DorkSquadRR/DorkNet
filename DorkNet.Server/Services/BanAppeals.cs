using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Services;

/// <summary>A banned player asks the game for a code, opens the website with
/// it and writes why the ban should end. That lands with the reports.</summary>
public static class BanAppeals
{
    private const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string KeyPrefix = "banappeal:";
    private const string MessagePrefix = "[ban appeal] ";
    public const int MaxLength = 900;

    /// <summary>The player's code, the same one until it is used; null when
    /// they are not banned.</summary>
    public static async Task<string?> CodeAsync(DorkNetDbContext db, long playerId)
    {
        if (!await IsBannedAsync(db, playerId)) return null;
        var key = await db.ObjectiveProgress.Where(o => o.PlayerId == playerId && o.Key.StartsWith(KeyPrefix))
            .Select(o => o.Key).FirstOrDefaultAsync();
        if (key is null)
        {
            key = KeyPrefix + RandomNumberGenerator.GetString(Alphabet, 10);
            db.ObjectiveProgress.Add(new ObjectiveProgressEntity { PlayerId = playerId, Key = key });
            await db.SaveChangesAsync();
        }
        return key[KeyPrefix.Length..];
    }

    /// <summary>Hands the appeal in. Returns what went wrong, or null.</summary>
    public static async Task<string?> SendAsync(DorkNetDbContext db, string? code, string? message)
    {
        code = code?.Trim().ToUpperInvariant();
        message = message?.Trim();
        if (string.IsNullOrEmpty(code)) return "missing_code";
        if (string.IsNullOrEmpty(message)) return "missing_message";
        if (message.Length > MaxLength) return "message_too_long";

        var key = KeyPrefix + code;
        var row = await db.ObjectiveProgress.FirstOrDefaultAsync(o => o.Key == key);
        if (row is null) return "invalid_code";
        var playerId = row.PlayerId;
        if (!await IsBannedAsync(db, playerId)) return "not_banned";
        if (await db.Reports.AnyAsync(r => r.ReporterPlayerId == playerId && r.TargetPlayerId == playerId
                                           && r.ResolvedAt == null && r.Message.StartsWith(MessagePrefix)))
            return "already_sent";

        // Of two clicks at once only one may take the code, and it is only used
        // up together with a saved appeal.
        await using var tx = await db.Database.BeginTransactionAsync();
        if (await db.ObjectiveProgress.Where(o => o.Id == row.Id).ExecuteDeleteAsync() == 0) return "invalid_code";
        db.Entry(row).State = EntityState.Detached;
        db.Reports.Add(new ReportEntity
        {
            ReporterPlayerId = playerId,
            TargetPlayerId = playerId,
            Message = MessagePrefix + message,
        });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return null;
    }

    private static Task<bool> IsBannedAsync(DorkNetDbContext db, long playerId) =>
        db.Players.AnyAsync(p => p.Id == playerId && p.BannedUntil > DateTime.UtcNow);
}
