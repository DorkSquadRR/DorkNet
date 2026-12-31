using DorkNet.Server.Controllers.Health;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Services.Operations;

/// <summary>Saves what <see cref="OperationsRecorder"/> collected, takes the
/// five-minute players-online sample, and deletes rows past their keep time.</summary>
public sealed class OperationsWorker(
    IServiceScopeFactory scopes,
    OperationsRecorder recorder,
    PlayerPresenceService presence,
    ILogger<OperationsWorker> log) : BackgroundService
{
    private static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(15);

    // Samples cover "30 days compared with the 30 before".
    private static readonly TimeSpan KeepSamples = TimeSpan.FromDays(62);
    private static readonly TimeSpan KeepRequests = TimeSpan.FromDays(8);
    private static readonly TimeSpan KeepActivity = TimeSpan.FromDays(90);

    // A dropped connection that comes straight back is not a new visit.
    private static readonly TimeSpan Reconnect = TimeSpan.FromMinutes(3);

    private readonly SemaphoreSlim _saving = new(1, 1);
    private DateTime _sampled;
    private DateTime _pruned;
    private DateTime _accounts;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(SaveEvery);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                // The tables may not exist until the bootstrap is done.
                if (!HealthController.MigrationsComplete) continue;
                await TryAsync(SaveAsync, "save", stoppingToken);
                await TryAsync(SampleAsync, "sample", stoppingToken);
                await TryAsync(PruneAsync, "prune", stoppingToken);
                await TryAsync(DeleteAccountsAsync, "account deletion", stoppingToken);
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        if (HealthController.MigrationsComplete)
            await TryAsync(SaveAsync, "final save", cancellationToken);
    }

    private async Task TryAsync(Func<CancellationToken, Task> step, string name, CancellationToken ct)
    {
        try { await step(ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Bookkeeping must never take the server down; try again next tick.
            log.LogWarning(ex, "[operations] {Step} failed; retrying", name);
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    public async Task SaveAsync(CancellationToken ct = default)
    {
        await _saving.WaitAsync(ct);
        try
        {
            var batch = recorder.Take();
            if (batch.IsEmpty) return;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
                foreach (var (_, row) in batch.Metrics)
                {
                    if (row.Id == 0) db.RequestMetrics.Add(row);
                    else db.RequestMetrics.Update(row);
                }
                // An account deleted while its entries waited here stays deleted.
                var ids = batch.Activity.Select(a => a.PlayerId)
                    .Concat(batch.Failures.Select(f => f.PlayerId ?? 0)).Where(id => id > 0).Distinct().ToList();
                var existing = (await db.Players.Where(p => ids.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct)).ToHashSet();
                foreach (var failure in batch.Failures)
                    if (failure.PlayerId is long id && !existing.Contains(id)) failure.PlayerId = null;
                db.RequestFailures.AddRange(batch.Failures);
                await AddActivityAsync(db, [.. batch.Activity.Where(a => existing.Contains(a.PlayerId))], ct);
                await db.SaveChangesAsync(ct);
            }
            catch
            {
                recorder.Failed(batch);
                throw;
            }
            recorder.Saved(batch);
        }
        finally { _saving.Release(); }
    }

    /// <summary>Drops repeats this process couldn't recognise on its own: a
    /// room the player was already in, and a reconnect right after a dropped
    /// connection (which also takes back the "went offline").</summary>
    private static async Task AddActivityAsync(
        DorkNetDbContext db, List<PlayerActivityEntity> entries, CancellationToken ct)
    {
        foreach (var group in entries.GroupBy(e => e.PlayerId))
        {
            var recent = await db.PlayerActivity
                .Where(a => a.PlayerId == group.Key && a.Kind != PlayerActivityEntity.Purchase)
                .OrderByDescending(a => a.At).ThenByDescending(a => a.Id)
                .Take(2)
                .ToListAsync(ct);
            recent.Reverse();
            foreach (var entry in group)
            {
                if (entry.Kind == PlayerActivityEntity.Purchase)
                {
                    db.PlayerActivity.Add(entry);
                    continue;
                }
                var last = recent.LastOrDefault();
                if (entry.Kind == PlayerActivityEntity.Online && last is not null)
                {
                    if (last.Kind == PlayerActivityEntity.Offline && entry.At - last.At < Reconnect)
                    {
                        // Undo the drop: unsaved rows leave the change tracker,
                        // saved ones are deleted.
                        db.PlayerActivity.Remove(last);
                        recent.Remove(last);
                        continue;
                    }
                }
                if (entry.Kind == PlayerActivityEntity.Room && last?.Kind == PlayerActivityEntity.Room
                    && last.RefId == entry.RefId && last.InstanceId == entry.InstanceId)
                    continue;
                db.PlayerActivity.Add(entry);
                recent.Add(entry);
            }
        }
    }

    public async Task SampleAsync(CancellationToken ct = default)
    {
        var slot = OperationsRecorder.SlotOf(DateTime.UtcNow);
        if (_sampled == slot) return;

        var online = presence.RecentlyActivePlayerIds();
        var rooms = online.Select(presence.GetRoom).Where(r => r is not null)
            .Select(r => r!.RoomInstanceId).Distinct().Count();

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        if (!await db.ServerSamples.AnyAsync(s => s.At == slot, ct))
        {
            db.ServerSamples.Add(new ServerSampleEntity { At = slot, PlayersOnline = online.Count, RoomsOpen = rooms });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                // Another replica may have taken this slot first. Anything
                // else is a real failure.
                db.ChangeTracker.Clear();
                if (!await db.ServerSamples.AnyAsync(s => s.At == slot, ct)) throw;
            }
        }
        _sampled = slot;
    }

    public async Task PruneAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        if (now - _pruned < TimeSpan.FromHours(1)) return;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        var samples = now - KeepSamples;
        var requests = now - KeepRequests;
        var activity = now - KeepActivity;
        await db.ServerSamples.Where(s => s.At < samples).ExecuteDeleteAsync(ct);
        await db.RequestMetrics.Where(m => m.At < requests).ExecuteDeleteAsync(ct);
        await db.RequestFailures.Where(f => f.At < requests).ExecuteDeleteAsync(ct);
        await db.PlayerActivity.Where(a => a.At < activity).ExecuteDeleteAsync(ct);
        _pruned = now;
    }

    /// <summary>Accounts whose 30 days are over.</summary>
    private async Task DeleteAccountsAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        if (now - _accounts < TimeSpan.FromHours(1)) return;
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountDeletionService>().DeleteDueAsync(now, ct);
        _accounts = now;
    }
}
