using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Controllers.Match;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Models.Notification;

namespace DorkNet.Server.Services;

/// <summary>
/// Kicking a player out of a room instance, by vote or outright.
///
/// The client opens a vote and answers one with the same call,
/// <c>POST api/PlayerReporting/v3/voteToKick</c>. Everyone else in the
/// instance is asked with a <c>VoteToKick</c> message (type 5) whose
/// FromPlayerId is the player being voted on and whose Data is the reason. A
/// passed vote reaches the target as <c>ModerationKick</c> (22), a failed one
/// the player who opened it as <c>ModerationKickAttemptFailed</c> (23).
///
/// The room's VOTE_KICK_PERMISSION (matrix key "3") decides per role what the
/// kick button does: Vote 0, Instant 1, Off 2.
/// </summary>
public sealed class VoteKickService(
    DorkNetDbContext db,
    PlayerPresenceService presence,
    NotificationService notifications,
    SystemNotificationService messages,
    IServiceScopeFactory scopes,
    IHostApplicationLifetime lifetime,
    ILogger<VoteKickService> logger)
{
    /// <summary>How long a vote stays open.</summary>
    public static readonly TimeSpan VoteWindow = TimeSpan.FromMinutes(2);

    private const string KickPermission = "3";
    private const int KickByVote = 0;
    private const int KickInstantly = 1;
    private const int KickOff = 2;

    private const int VoteKickCategory = 10;

    public sealed record Outcome(bool Success, string Message)
    {
        public static readonly Outcome Done = new(true, string.Empty);
    }

    /// <summary>Open a vote on <paramref name="target"/> or answer the
    /// running one.</summary>
    public async Task<Outcome> VoteAsync(long voter, long target, bool response, string? reason)
    {
        if (target <= 0 || target == voter) return new(false, "You can't vote on that player.");
        if (SharedInstance(voter, target) is not { } instance)
            return new(false, "That player isn't in your room.");

        reason = (reason ?? string.Empty).Trim();
        if (reason.Length > 256) reason = reason[..256];

        switch (await KickModeAsync(instance, voter))
        {
            case KickOff:
                return new(false, "Kicking is turned off in this room.");
            case KickInstantly when response:
                await KickAsync(instance.RoomInstanceId, target, reason);
                return Outcome.Done;
        }

        var instanceId = instance.RoomInstanceId;
        var oldest = DateTime.UtcNow - VoteWindow;
        await db.KickVotes
            .Where(v => v.RoomInstanceId == instanceId && v.TargetPlayerId == target && v.StartedAt < oldest)
            .ExecuteDeleteAsync();

        var opening = await db.KickVotes.AsNoTracking()
            .FirstOrDefaultAsync(v => v.RoomInstanceId == instanceId && v.TargetPlayerId == target);
        // A "no" to a vote that is already over changes nothing.
        if (opening is null && !response) return Outcome.Done;

        await SaveVoteAsync(new KickVoteEntity
        {
            RoomInstanceId = instanceId,
            TargetPlayerId = target,
            VoterPlayerId = voter,
            Response = response,
            StartedByPlayerId = opening?.StartedByPlayerId ?? voter,
            Reason = opening?.Reason ?? reason,
            StartedAt = opening?.StartedAt ?? DateTime.UtcNow,
        });

        if (await TryDecideAsync(instance, target, expired: false)) return Outcome.Done;

        if (opening is null)
        {
            foreach (var player in Voters(instance, target).Where(p => p != voter))
                await messages.SendAsync(player, SystemNotificationService.MessageType.VoteToKick,
                    fromPlayerId: target, data: reason, roomId: instance.RoomId);
            _ = CloseLaterAsync(instance, target);
        }
        return Outcome.Done;
    }

    /// <summary>Kick straight away. Staff can kick anyone; everyone else has
    /// to be in the same instance, hold a room role that may, and not be
    /// outranked by the target.</summary>
    public async Task<Outcome> InstantKickAsync(long caller, bool isStaff, long target)
    {
        if (target <= 0 || target == caller) return new(false, "You can't kick that player.");
        var instance = SharedInstance(caller, target);
        if (!isStaff)
        {
            if (instance is null) return new(false, "That player isn't in your room.");
            if (await KickModeAsync(instance, caller) != KickInstantly)
                return new(false, "You don't have permission to kick players here.");
            var (room, roles) = await LoadRoomAsync(instance.RoomId);
            if (room is not null
                && RoomRoleRules.AcceptedRank(room, roles, target) > RoomRoleRules.AcceptedRank(room, roles, caller))
                return new(false, "You can't kick someone with a higher role.");
        }

        await KickAsync(
            instance?.RoomInstanceId ?? presence.GetRoom(target)?.RoomInstanceId ?? 0,
            target, "Kicked by a moderator.");
        return Outcome.Done;
    }

    private RoomInstanceDto? SharedInstance(long a, long b)
    {
        var mine = presence.GetRoom(a);
        var theirs = presence.GetRoom(b);
        return mine is not null && theirs is not null
               && PlayerPresenceService.InstanceKey(mine) == PlayerPresenceService.InstanceKey(theirs)
            ? mine
            : null;
    }

    /// <summary>Everyone in the instance except the target.</summary>
    private List<long> Voters(RoomInstanceDto instance, long target)
    {
        var key = PlayerPresenceService.InstanceKey(instance);
        return presence.EnumerateActiveInstances(instance.RoomId, includePrivate: true)
            .Where(i => PlayerPresenceService.InstanceKey(i.Room) == key)
            .SelectMany(i => i.PlayerIds)
            .Where(p => p != target)
            .Distinct()
            .ToList();
    }

    private async Task<(RoomEntity? Room, List<RoomRoleEntity> Roles)> LoadRoomAsync(long roomId) =>
        (await db.Rooms.AsNoTracking().FirstOrDefaultAsync(r => r.Id == roomId),
         await db.RoomRoles.AsNoTracking().Where(r => r.RoomId == roomId).ToListAsync());

    /// <summary>What the caller's kick button does. A cell the owner set wins;
    /// otherwise the people running the room kick and everyone else
    /// votes.</summary>
    private async Task<int> KickModeAsync(RoomInstanceDto instance, long caller)
    {
        var (room, roles) = await LoadRoomAsync(instance.RoomId);
        var rank = room is null ? RoomRoleRules.WireNone : RoomRoleRules.AcceptedRank(room, roles, caller);
        var cells = await RoomPermissionMatrix.LoadAsync(db, instance.RoomId, instance.SubRoomId);
        var cell = cells.FirstOrDefault(c => c.Permission == KickPermission && c.Role == rank);
        if (cell is not null && int.TryParse(cell.Value, out var mode) && mode is >= KickByVote and <= KickOff)
            return mode;
        return rank > RoomRoleRules.WireNone ? KickInstantly : KickByVote;
    }

    /// <summary>Insert the vote, or change it when this player already
    /// voted.</summary>
    private async Task SaveVoteAsync(KickVoteEntity vote)
    {
        Task<int> Change() => db.KickVotes
            .Where(v => v.RoomInstanceId == vote.RoomInstanceId
                        && v.TargetPlayerId == vote.TargetPlayerId
                        && v.VoterPlayerId == vote.VoterPlayerId)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.Response, vote.Response));

        if (await Change() > 0) return;
        db.KickVotes.Add(vote);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // The same player's other request got there first.
            db.Entry(vote).State = EntityState.Detached;
            if (await Change() == 0) throw;
        }
    }

    /// <summary>Close the vote if it is decided. It passes with more than half
    /// of the other players, and never on a single voice; it fails once that
    /// can't be reached any more, or when time is up.</summary>
    private async Task<bool> TryDecideAsync(RoomInstanceDto instance, long target, bool expired)
    {
        var instanceId = instance.RoomInstanceId;
        var votes = await db.KickVotes.AsNoTracking()
            .Where(v => v.RoomInstanceId == instanceId && v.TargetPlayerId == target)
            .ToListAsync();
        if (votes.Count == 0) return true;

        // Someone who left the room no longer has a say.
        var voters = Voters(instance, target).ToHashSet();
        var yes = votes.Count(v => v.Response && voters.Contains(v.VoterPlayerId));
        var no = votes.Count(v => !v.Response && voters.Contains(v.VoterPlayerId));
        var needed = Math.Max(2, voters.Count / 2 + 1);
        var passed = yes >= needed;
        if (!passed && !expired && voters.Count - no >= needed) return false;

        // Deleting the rows is what claims the decision, so two votes landing
        // together (on any replica) act on it once.
        var claimed = await db.KickVotes
            .Where(v => v.RoomInstanceId == instanceId && v.TargetPlayerId == target)
            .ExecuteDeleteAsync();
        if (claimed == 0) return true;

        // Unanswered prompts would otherwise come up again at the next login.
        var askedSince = votes[0].StartedAt;
        await db.Messages
            .Where(m => m.Type == SystemNotificationService.MessageType.VoteToKick
                        && m.SenderPlayerId == target
                        && m.RoomId == instance.RoomId
                        && m.SentAt >= askedSince)
            .ExecuteDeleteAsync();

        logger.LogInformation(
            "[mod] vote kick {Result}: instance={Instance} target={Target} yes={Yes} no={No} voters={Voters}",
            passed ? "passed" : "failed", instanceId, target, yes, no, voters.Count);
        if (passed)
            await KickAsync(instanceId, target, votes[0].Reason);
        else
            await notifications.NotifyAsync(votes[0].StartedByPlayerId,
                PushNotificationId.ModerationKickAttemptFailed, new
                {
                    ReportCategory = VoteKickCategory,
                    YesVotes = yes,
                    NoVotes = no,
                    PlayerIdReported = (int)target,
                });
        return true;
    }

    private async Task KickAsync(long instanceId, long target, string reason)
    {
        await db.KickVotes
            .Where(v => v.RoomInstanceId == instanceId && v.TargetPlayerId == target)
            .ExecuteDeleteAsync();
        await notifications.KickPlayerAsync(target, reason, instanceId);
    }

    /// <summary>Fail a vote nobody finished. If the server restarts first, the
    /// stale rows are dropped by the next vote on that player.</summary>
    private async Task CloseLaterAsync(RoomInstanceDto instance, long target)
    {
        try
        {
            await Task.Delay(VoteWindow, lifetime.ApplicationStopping);
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<VoteKickService>()
                .TryDecideAsync(instance, target, expired: true);
        }
        catch (OperationCanceledException)
        {
            // The server is shutting down. The rows stay, and the first vote on this
            // player here after they expire clears them.
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[mod] closing the vote on {Target} failed", target);
        }
    }
}
