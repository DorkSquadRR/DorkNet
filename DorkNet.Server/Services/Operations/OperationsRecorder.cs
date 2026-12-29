using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Services.Operations;

/// <summary>
/// Collects what the admin dashboard charts are made of: request counts and
/// answer times, failures, and player activity. Calls only touch memory, so a
/// request never waits on (or fails because of) its own bookkeeping;
/// <see cref="OperationsWorker"/> writes the result to the database every few
/// seconds.
/// </summary>
public sealed class OperationsRecorder
{
    public static readonly TimeSpan Slot = TimeSpan.FromMinutes(5);
    public const string StorageWrite = "storage write";
    public const string StorageRead = "storage read";

    // If the database is away for a while the queues stop growing rather than
    // eating the server's memory; the newest entries are the ones dropped.
    private const int MaxQueued = 5_000;

    private readonly Lock _gate = new();
    private readonly Dictionary<(DateTime At, string Route), Counter> _counters = [];
    private readonly List<RequestFailureEntity> _failures = [];
    private readonly List<PlayerActivityEntity> _activity = [];
    private readonly Dictionary<long, long> _lastInstance = [];

    public DateTime StartedAt { get; } = DateTime.UtcNow;

    public static DateTime SlotOf(DateTime at) =>
        new(at.Ticks - at.Ticks % Slot.Ticks, DateTimeKind.Utc);

    public void Request(string route, int status, long elapsedMs, long? playerId = null, string? error = null)
    {
        var now = DateTime.UtcNow;
        route = Clip(route, 200);
        var failed = status >= 500;
        lock (_gate)
        {
            var key = (SlotOf(now), route);
            if (!_counters.TryGetValue(key, out var counter))
            {
                if (_counters.Count >= MaxQueued) return;
                _counters[key] = counter = new Counter(new RequestMetricEntity { At = key.Item1, Route = route });
            }
            var row = counter.Row;
            row.Count++;
            if (failed) row.Failed++;
            else if (status >= 400) row.Refused++;
            LatencyHistogram.Add(row, elapsedMs);
            counter.Dirty = true;

            if (failed && _failures.Count < MaxQueued)
                _failures.Add(new RequestFailureEntity
                {
                    At = now,
                    Route = route,
                    Status = status,
                    PlayerId = playerId,
                    Error = Clip(error ?? string.Empty, 500),
                });
        }
    }

    public void Storage(bool write, bool ok, long elapsedMs, string? error = null) =>
        Request(write ? StorageWrite : StorageRead, ok ? 200 : 500, elapsedMs, null, error);

    public void WentOnline(long playerId) => Activity(new() { PlayerId = playerId, Kind = PlayerActivityEntity.Online });

    public void WentOffline(long playerId)
    {
        lock (_gate) _lastInstance.Remove(playerId);
        Activity(new() { PlayerId = playerId, Kind = PlayerActivityEntity.Offline });
    }

    /// <summary>The client reports the same room again and again; only a move
    /// to another instance counts. The worker repeats this check against the
    /// database for moves this process didn't see.</summary>
    public void JoinedRoom(long playerId, long roomId, long instanceId, string? roomName)
    {
        if (roomId <= 0) return;
        lock (_gate)
        {
            if (_lastInstance.TryGetValue(playerId, out var last) && last == instanceId) return;
            _lastInstance[playerId] = instanceId;
        }
        Activity(new()
        {
            PlayerId = playerId,
            Kind = PlayerActivityEntity.Room,
            RefId = roomId,
            InstanceId = instanceId,
            Detail = Clip(roomName ?? string.Empty, 200),
        });
    }

    public void Purchased(long playerId, int currencyType, long price, string reason) => Activity(new()
    {
        PlayerId = playerId,
        Kind = PlayerActivityEntity.Purchase,
        RefId = currencyType,
        Amount = price,
        Detail = Clip(reason, 200),
    });

    private void Activity(PlayerActivityEntity entry)
    {
        if (entry.PlayerId <= 0) return;
        lock (_gate)
            if (_activity.Count < MaxQueued) _activity.Add(entry);
    }

    // ── Used by OperationsWorker ─────────────────────────────────────────────

    internal sealed class Counter(RequestMetricEntity row)
    {
        public RequestMetricEntity Row { get; } = row;
        public bool Dirty { get; set; }
    }

    internal sealed record Batch(
        List<(Counter Source, RequestMetricEntity Row)> Metrics,
        List<RequestFailureEntity> Failures,
        List<PlayerActivityEntity> Activity)
    {
        public bool IsEmpty => Metrics.Count == 0 && Failures.Count == 0 && Activity.Count == 0;
    }

    internal Batch Take()
    {
        lock (_gate)
        {
            var metrics = _counters.Values.Where(c => c.Dirty)
                .Select(c => (c, LatencyHistogram.Copy(c.Row))).ToList();
            foreach (var (source, _) in metrics) source.Dirty = false;
            var batch = new Batch(metrics, [.. _failures], [.. _activity]);
            _failures.Clear();
            _activity.Clear();
            return batch;
        }
    }

    /// <summary>Saved: remember each counter's row id, so the next save
    /// updates it, and forget counters whose slot is over.</summary>
    internal void Saved(Batch batch)
    {
        var current = SlotOf(DateTime.UtcNow);
        lock (_gate)
        {
            foreach (var (source, row) in batch.Metrics) source.Row.Id = row.Id;
            foreach (var key in _counters.Where(c => c.Key.At < current && !c.Value.Dirty).Select(c => c.Key).ToList())
                _counters.Remove(key);
        }
    }

    /// <summary>Not saved: put everything back for the next try.</summary>
    internal void Failed(Batch batch)
    {
        lock (_gate)
        {
            foreach (var (source, _) in batch.Metrics) source.Dirty = true;
            foreach (var f in batch.Failures) f.Id = 0;
            foreach (var a in batch.Activity) a.Id = 0;
            _failures.InsertRange(0, batch.Failures.Take(Math.Max(0, MaxQueued - _failures.Count)));
            _activity.InsertRange(0, batch.Activity.Take(Math.Max(0, MaxQueued - _activity.Count)));
        }
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];
}
