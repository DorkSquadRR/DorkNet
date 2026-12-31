using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Services;

/// <summary>
/// Deleting your own account. The game tells the player: "The account will be
/// deleted unless you log back in to this account within 30 days"
/// (Assembly-CSharp RRUI.Data.BaseAccountModel.ShowDeleteAccountConfirmationDialog),
/// so the request only sets a date, any sign-in clears it, and the hourly
/// clean-up erases the accounts whose time is up.
/// </summary>
public class AccountDeletionService(
    DorkNetDbContext db,
    NotificationService notifications,
    PlayerPresenceService presence,
    ILogger<AccountDeletionService> logger)
{
    public static readonly TimeSpan Grace = TimeSpan.FromDays(30);

    /// <summary>Starts the 30 days and signs the player out everywhere.</summary>
    public async Task RequestAsync(PlayerEntity player)
    {
        player.DeletionRequestedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        // Sign-ins that were prepared before and not used yet would take the
        // request back.
        var approved = $"|{player.Id}";
        await db.PlayerSettings
            .Where(s => (s.PlayerId == player.Id && s.Key == Controllers.Accounts.AccountsController.RemoteLoginTokenKey)
                        || (s.Key.StartsWith(DeviceAuthorizations.KeyPrefix) && s.Value.EndsWith(approved)))
            .ExecuteDeleteAsync();
        logger.LogInformation("[accounts] {Id} ({Username}) will be deleted on {When:u} unless they sign in again",
            player.Id, player.Username, player.DeletionRequestedAt + Grace);
        await SignOutAsync(player.Id);
    }

    /// <summary>Whether a session was open before the player asked for the
    /// deletion. It can't be renewed: a game that is still running somewhere
    /// would take the request back by itself. Signing in again does.</summary>
    public static bool EndedByRequest(PlayerEntity player, DateTime tokenIssuedAt) =>
        player.DeletionRequestedAt is { } asked && tokenIssuedAt < asked;

    /// <summary>The player is back: the account stays.</summary>
    public async Task KeepAsync(long playerId)
    {
        var kept = await db.Players
            .Where(p => p.Id == playerId && p.DeletionRequestedAt != null)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletionRequestedAt, (DateTime?)null));
        if (kept > 0)
            logger.LogInformation("[accounts] {Id} signed in again; their account is no longer deleted", playerId);
    }

    /// <summary>Erases every account whose 30 days are over.</summary>
    public async Task<int> DeleteDueAsync(DateTime now, CancellationToken ct = default)
    {
        var limit = now - Grace;
        var due = await db.Players
            .Where(p => p.DeletionRequestedAt <= limit && !p.IsAdmin && p.Id != PlayerService.SystemAccountId)
            .Select(p => p.Id)
            .ToListAsync(ct);
        var deleted = 0;
        foreach (var id in due)
            if (await EraseAsync(id, limit, ct)) deleted++;
        return deleted;
    }

    private async Task<bool> EraseAsync(long playerId, DateTime limit, CancellationToken ct)
    {
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            // Takes hold of the row, if it is still due: a sign-in at the last
            // moment keeps the account, and only one server erases it.
            db.ChangeTracker.Clear();
            var held = await db.Players
                .Where(p => p.Id == playerId && p.DeletionRequestedAt <= limit && !p.IsAdmin)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletionRequestedAt, p => p.DeletionRequestedAt), ct);
            if (held == 0) return false;
            var summary = await PlayerAccountPurge.PurgeAsync(db, playerId, PlayerService.SystemAccountId);
            await db.Players.Where(p => p.Id == playerId).ExecuteDeleteAsync(ct);
            await tx.CommitAsync(ct);
            logger.LogInformation("[accounts] deleted {Id}, 30 days after they asked for it; {Summary}", playerId, summary);
        }
        await SignOutAsync(playerId);
        return true;
    }

    private async Task SignOutAsync(long playerId)
    {
        await notifications.LogoutAsync(playerId, NotificationService.LogoutReason.ForciblyLoggedOut);
        presence.Clear(playerId);
    }
}
