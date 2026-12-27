using System.Diagnostics;
using DorkNet.Server.Data;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace DorkNet.Server.Services.Operations;

public static class HealthState
{
    public const string Ok = "ok";
    public const string Warn = "warn";
    public const string Down = "down";
    /// <summary>This deployment doesn't use it.</summary>
    public const string Off = "off";
}

public sealed record HealthCheckResult(string Key, string State, string Detail);

/// <param name="Since">When it started, or null if that isn't known.</param>
public sealed record ServerProblem(string Key, string Title, string Detail, DateTime? Since);

public sealed record ServerHealth(
    DateTime CheckedAt, DateTime StartedAt, IReadOnlyList<HealthCheckResult> Checks, IReadOnlyList<ServerProblem> Problems);

/// <summary>Answers "is the server all right?" for the admin dashboard: it
/// tries the database, cache and storage, and looks for requests that keep
/// failing. The answer is shared for a few seconds, so many open dashboards
/// cost one check.</summary>
public sealed class ServerHealthService(
    IServiceScopeFactory scopes,
    OperationsRecorder recorder,
    ObjectStorageService storage,
    OnlinePresenceService connections,
    ILogger<ServerHealthService> log,
    IConnectionMultiplexer? redis = null)
{
    /// <summary>A median answer time above this is a problem.</summary>
    public const int SlowMs = 250;

    // One bad request is noise: something is "failing" once it has failed
    // several times and is a real share of the traffic.
    private const int MinFailures = 3;
    private const double MinFailureShare = 0.05;
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(3);

    private readonly SemaphoreSlim _checking = new(1, 1);
    private ServerHealth? _latest;

    public async Task<ServerHealth> GetAsync(CancellationToken ct = default)
    {
        if (_latest is { } cached && DateTime.UtcNow - cached.CheckedAt < Fresh) return cached;
        await _checking.WaitAsync(ct);
        try
        {
            if (_latest is { } just && DateTime.UtcNow - just.CheckedAt < Fresh) return just;
            // Not the caller's token: the result is for everyone.
            return _latest = await CheckAsync();
        }
        finally { _checking.Release(); }
    }

    private async Task<ServerHealth> CheckAsync()
    {
        var database = ProbeAsync("database", async ct =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            await db.Database.ExecuteSqlRawAsync("SELECT 1", ct);
        });
        var cache = redis is null
            ? Task.FromResult(new HealthCheckResult("cache", HealthState.Off, "Not used on this server"))
            : ProbeAsync("cache", ct => redis.GetDatabase().PingAsync().WaitAsync(ct));
        // A key that needn't exist: "not there" is a perfectly good answer.
        var store = ProbeAsync("storage", ct => storage.GetAsync(Buckets.Content, "health/check", ct));
        await Task.WhenAll(database, cache, store);

        var recent = database.Result.State == HealthState.Down ? [] : await RecentAsync();
        var problems = new List<ServerProblem>();
        var checks = new List<HealthCheckResult>
        {
            Server(recent, problems),
            Reachable(database.Result, "The database isn't answering", problems),
            LiveUpdates(problems),
            Reachable(cache.Result, "The shared cache isn't answering", problems),
            Storage(Reachable(store.Result, "File storage isn't answering", problems), recent, problems),
        };

        foreach (var route in recent.Where(r => !IsStorage(r.Route) && IsFailing(r)).OrderByDescending(r => r.Failed))
            problems.Add(new($"route:{route.Route}", $"{route.Route} is failing",
                $"{route.Failed} of {route.Count} requests failed in the last hour.", route.FailingSince));

        return new(DateTime.UtcNow, recorder.StartedAt, checks, problems);
    }

    private async Task<HealthCheckResult> ProbeAsync(string key, Func<CancellationToken, Task> probe)
    {
        var started = Stopwatch.GetTimestamp();
        using var limit = new CancellationTokenSource(CheckLimit);
        try
        {
            await probe(limit.Token);
            var ms = Math.Max(1, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return new(key, ms > SlowMs ? HealthState.Warn : HealthState.Ok, $"{ms} ms to answer");
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "[operations] health check {Check} failed", key);
            return new(key, HealthState.Down,
                limit.IsCancellationRequested ? $"No answer in {CheckLimit.TotalSeconds:0} seconds" : "Can't connect");
        }
    }

    private static HealthCheckResult Reachable(HealthCheckResult check, string title, List<ServerProblem> problems)
    {
        if (check.State == HealthState.Down) problems.Add(new(check.Key, title, $"{check.Detail}.", null));
        return check;
    }

    private static HealthCheckResult Server(List<RecentRoute> recent, List<ServerProblem> problems)
    {
        var counts = new int[11];
        foreach (var route in recent.Where(r => !IsStorage(r.Route)))
            for (var i = 0; i < counts.Length; i++) counts[i] += route.Latency[i];
        if (LatencyHistogram.Median(counts) is not int median)
            return new("server", HealthState.Ok, "No requests in the last hour");
        // A handful of requests says nothing about how fast the server is.
        if (median > SlowMs && counts.Sum() >= 20)
        {
            problems.Add(new("server", "The server is answering slowly",
                $"Half of requests take longer than {median} ms.", null));
            return new("server", HealthState.Warn, $"{median} ms to answer");
        }
        return new("server", HealthState.Ok, $"{median} ms to answer");
    }

    private HealthCheckResult LiveUpdates(List<ServerProblem> problems)
    {
        try
        {
            var players = connections.OnlinePlayerIds().Count;
            return new("live", HealthState.Ok, players == 1 ? "1 player connected" : $"{players} players connected");
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "[operations] health check live failed");
            problems.Add(new("live", "Live updates aren't working", "The list of connected players can't be read.", null));
            return new("live", HealthState.Down, "Can't read connections");
        }
    }

    private HealthCheckResult Storage(HealthCheckResult reach, List<RecentRoute> recent, List<ServerProblem> problems)
    {
        if (reach.State == HealthState.Down) return reach;
        foreach (var (route, noun) in new[] { (OperationsRecorder.StorageWrite, "uploads"), (OperationsRecorder.StorageRead, "downloads") })
        {
            if (recent.FirstOrDefault(r => r.Route == route) is not { } use || !IsFailing(use)) continue;
            problems.Add(new("storage", $"File storage is failing some {noun}",
                $"{use.Failed} of the last {use.Count} {noun} failed.", use.FailingSince));
            return new("storage", HealthState.Warn, $"{100.0 * use.Failed / use.Count:0}% of {noun} fail");
        }
        return storage.IsS3Configured ? reach : reach with { Detail = "Saved on this server's disk" };
    }

    private static bool IsFailing(RecentRoute r) =>
        r.Failed >= MinFailures && r.Failed >= r.Count * MinFailureShare;

    public static bool IsStorage(string route) =>
        route is OperationsRecorder.StorageRead or OperationsRecorder.StorageWrite;

    private sealed record RecentRoute(string Route, int Count, int Failed, int[] Latency, DateTime? FailingSince);

    private async Task<List<RecentRoute>> RecentAsync()
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        var from = DateTime.UtcNow - Window;
        // The slot that was already running an hour ago counts too.
        var firstSlot = OperationsRecorder.SlotOf(from);
        var rows = await db.RequestMetrics.AsNoTracking().Where(m => m.At >= firstSlot).ToListAsync();
        var result = new List<RecentRoute>();
        foreach (var group in rows.GroupBy(r => r.Route))
        {
            var latency = new int[11];
            foreach (var row in group)
            {
                var counts = LatencyHistogram.Counts(row);
                for (var i = 0; i < latency.Length; i++) latency[i] += counts[i];
            }
            var route = new RecentRoute(group.Key, group.Sum(r => r.Count), group.Sum(r => r.Failed), latency, null);
            result.Add(IsFailing(route) ? route with { FailingSince = await FailingSinceAsync(db, group.Key) } : route);
        }
        return result;
    }

    /// <summary>Walk back through the failures to the start of this run of
    /// them: the first one with an hour of quiet before it.</summary>
    private static async Task<DateTime?> FailingSinceAsync(DorkNetDbContext db, string route)
    {
        var times = await db.RequestFailures.AsNoTracking()
            .Where(f => f.Route == route)
            .OrderByDescending(f => f.At)
            .Select(f => f.At)
            .Take(2_000)
            .ToListAsync();
        DateTime? since = null;
        foreach (var at in times)
        {
            if (since is { } later && later - at > Window) break;
            since = at;
        }
        return since;
    }
}
