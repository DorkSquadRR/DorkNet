using System.Diagnostics;
using System.Text.Json;
using DorkNet.Server.Data;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace DorkNet.Server.Services.RoomImport;

/// <summary>What is running, for the admin site to show.</summary>
public sealed class RoomJob
{
    public Guid Id { get; init; }
    /// <summary>"scan" (the archive), "read" (an uploaded zip) or "import".</summary>
    public string Kind { get; init; } = string.Empty;
    /// <summary>"running", "done", "failed" or "stopped".</summary>
    public string State { get; set; } = "running";
    public DateTime StartedAt { get; init; } = DateTime.UtcNow;
    public DateTime? FinishedAt { get; set; }
    public string? Now { get; set; }
    public int Done { get; set; }
    public int Total { get; set; }
    public string? Error { get; set; }
    public Guid? UploadId { get; init; }
    public List<RoomJobItem> Items { get; init; } = [];
}

public sealed class RoomJobItem
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    /// <summary>"waiting", "working", "done" or "failed".</summary>
    public string State { get; set; } = "waiting";
    /// <summary>The step it is at, or why it failed.</summary>
    public string? Note { get; set; }
    public long? RoomId { get; set; }
    /// <summary>What was changed and what was lost.</summary>
    public List<string> Report { get; set; } = [];
}

/// <summary>
/// Runs one scan or import at a time, whichever server was asked. With Redis
/// the job's state is shared, so any server can show or stop it; without Redis
/// there is only this one.
/// </summary>
public sealed class RoomArchiveJobs(
    RoomArchive archive, ArchiveScanner scanner, RoomConverter converter, UploadedZips uploads,
    IServiceScopeFactory scopes, ILogger<RoomArchiveJobs> log, IConnectionMultiplexer? redis = null) : IHostedService
{
    private const string LockKey = "room-archive:lock";
    private const string JobKey = "room-archive:job";
    private const string StopKey = "room-archive:stop";
    private static readonly TimeSpan LockFor = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ShareEvery = TimeSpan.FromSeconds(1);
    // Without Redis for this long, stop before another server can take over.
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(40);

    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly Lock _state = new();
    private CancellationTokenSource? _stop;
    private RoomJob? _job;
    private Task _running = Task.CompletedTask;

    public sealed record ImportOptions(long OwnerId, long AdminId, bool Replace, bool OlderSaves);

    public Task<bool> ScanAsync() => StartAsync(new RoomJob { Id = Guid.NewGuid(), Kind = "scan", Now = "Connecting" }, async (job, ct) =>
    {
        using var source = await Task.Run(archive.Open, ct);
        var before = await archive.IndexAsync(ct);
        Update(job, j => j.Total = before?.Rooms.Count ?? 0);
        var index = await scanner.ScanAsync(source, archive.Settings.Place ?? string.Empty, before,
            (count, name) => Update(job, j => { j.Done = count; j.Now = name; }), ct);
        await archive.SaveAsync(index, ct);
        Update(job, j => { j.Done = j.Total = index.Rooms.Count; j.Now = null; });
    });

    public Task<bool> ReadAsync(UploadedZips.Upload upload) =>
        StartAsync(new RoomJob { Id = Guid.NewGuid(), Kind = "read", UploadId = upload.Id, Now = upload.FileName }, async (job, ct) =>
        {
            if (!upload.StartReading()) throw new ArchiveException("The zip is still being uploaded. Try again when it is done.");
            try
            {
                using var source = new FolderSource(upload.Folder);
                var index = await scanner.ScanAsync(source, upload.FileName, null,
                    (count, name) => Update(job, j => { j.Done = count; j.Now = name; }), ct);
                if (index.Problems.Count > 0 && index.Rooms.Count == 0) throw new ArchiveException("The zip can't be read. It may be damaged or only half uploaded.");
                upload.Inventions = UploadedZips.InventionsIn(upload.ZipPath);
                upload.Index = index;
            }
            finally { upload.Busy = false; }
        });

    public Task<bool> ImportAsync(
        IReadOnlyList<ArchivedRoom> rooms, ArchiveIndex index, UploadedZips.Upload? upload,
        IReadOnlyList<UploadedZips.UploadedInvention> inventions, ImportOptions options)
    {
        var job = new RoomJob
        {
            Id = Guid.NewGuid(), Kind = "import", UploadId = upload?.Id, Now = "Connecting", Total = rooms.Count + (inventions.Count > 0 ? 1 : 0),
            Items = rooms.Select(r => new RoomJobItem { Id = r.Id, Name = r.Name }).ToList(),
        };
        if (inventions.Count > 0) job.Items.Add(new RoomJobItem { Id = "inventions", Name = inventions.Count == 1 ? "1 invention" : $"{inventions.Count} inventions" });
        return StartAsync(job, async (_, ct) =>
        {
            if (upload is not null && !upload.StartReading()) throw new ArchiveException("The upload isn't here any more. Send the zip again.");
            try
            {
                using var source = await Task.Run(() => upload is null ? archive.Open() : new FolderSource(upload.Folder), ct);
                using var reader = new RoomReader(source);
                var byId = index.Rooms.ToDictionary(r => r.Id);
                for (var i = 0; i < rooms.Count; i++)
                {
                    await ItemAsync(job, job.Items[i], item => RoomAsync(job, item, rooms[i], reader, byId, options, ct), ct);
                    reader.CloseZips(except: rooms[i].Path); // the next room is often in the same one
                }
                if (inventions.Count > 0)
                    await ItemAsync(job, job.Items[^1], item => InventionsAsync(item, upload!, inventions, options), ct);
                Update(job, j => j.Now = null);
            }
            finally { if (upload is not null) upload.Busy = false; }
        });
    }

    private async Task ItemAsync(RoomJob job, RoomJobItem item, Func<RoomJobItem, Task> work, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Update(job, j => { j.Now = item.Name; item.State = "working"; });
        try
        {
            await work(item);
            Update(job, j => { item.State = "done"; item.Note = null; j.Done++; });
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // One bad room doesn't end the rest.
            log.LogWarning(e, "[room-archive] {Room} wasn't imported", item.Name);
            Update(job, j => { item.State = "failed"; item.Note = e is ArchiveException ? e.Message : "Something went wrong on the server. Its log says what."; j.Done++; });
        }
    }

    private async Task RoomAsync(
        RoomJob job, RoomJobItem item, ArchivedRoom room, RoomReader reader, Dictionary<string, ArchivedRoom> all, ImportOptions options, CancellationToken ct)
    {
        void Step(string text) => Update(job, _ => item.Note = text);
        if (room.NeedsConverter && !converter.Configured)
            throw new ArchiveException("It was saved by a later game and has to be converted, but no converter is set up.");
        await using (var scope = scopes.CreateAsyncScope())
        {
            // Said before fetching a gigabyte, and checked again when saving.
            var here = await scope.ServiceProvider.GetRequiredService<DorkNetDbContext>().Rooms.AsNoTracking().FirstOrDefaultAsync(r => r.Name == room.Name, ct);
            if (here is not null && !options.Replace) throw new ArchiveException("A room with this name is already here.");
            if (here is not null && !RoomImporter.MayReplace(here)) throw new ArchiveException("A room with this name is already here, and it can't be replaced: it is a dorm or one of the server's own.");
        }

        var folder = Directory.CreateTempSubdirectory("dorknet-room-").FullName;
        try
        {
            Step(room.InZip is null ? "Fetching the files" : "Reading the zip");
            var zip = Path.Join(folder, "room.zip");
            await Task.Run(async () =>
            {
                var files = reader.Files(room, ct);
                await using var to = File.Create(zip);
                await RoomPackage.WriteAsync(to, room, files, id => all.TryGetValue(id, out var other) ? reader.Files(other, ct) : null, options.OlderSaves, ct);
            }, ct).WaitAsync(ct); // a request to the archive can't be stopped, so don't wait for its answer
            if (room.NeedsConverter)
            {
                Step("Converting");
                var converted = Path.Join(folder, "converted.zip");
                var report = await converter.ConvertAsync(zip, converted, options.OlderSaves, ct);
                Update(job, _ => item.Report = report.Problems == 0 ? report.Lines : ["Look at this one: a part of it couldn't be converted.", .. report.Lines]);
                zip = converted;
            }
            ct.ThrowIfCancellationRequested();
            Step("Saving");
            await using var scope = scopes.CreateAsyncScope();
            var saved = await SaveAsync(scope.ServiceProvider, zip, room, options);
            Update(job, _ =>
            {
                item.RoomId = saved.RoomId;
                // The converter says it for the rooms it had.
                var bare = room.NeedsConverter ? saved.WithoutScenery
                    : saved.WithoutScenery.Union(room.SubRooms.Where(r => r.Scenery is { Version: null }).Select(r => r.Name)).ToList();
                if (bare.Count > 0) item.Report = [.. item.Report, $"Without Studio scenery: {string.Join(", ", bare)}"];
                if (saved.Missing.Count > 0) item.Report = [.. item.Report, $"Not imported: {string.Join(", ", saved.Missing)}"];
            });
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning(e, "[room-archive] can't delete {Folder}", folder); }
        }
    }

    private sealed record Saved(long? RoomId, List<string> WithoutScenery, List<string> Missing);

    private static async Task<Saved> SaveAsync(IServiceProvider services, string zip, ArchivedRoom room, ImportOptions options)
    {
        await using var stream = File.OpenRead(zip);
        var outcome = await services.GetRequiredService<RoomImporter>()
            .ImportAsync(stream, stream.Length, options.OwnerId, options.AdminId, null, null, normalizeBlobs: false, options.Replace);
        // The importer reports to scripts as loose JSON; read the few facts shown here.
        var payload = JsonSerializer.SerializeToElement(outcome.Payload);
        if (!outcome.Success) throw new ArchiveException(Say(Text(payload, "error")));
        var report = payload.GetProperty("rooms").EnumerateArray().FirstOrDefault();
        if (report.ValueKind != JsonValueKind.Object) throw new ArchiveException("There was no room in it after converting.");
        if (!report.GetProperty("ok").GetBoolean()) throw new ArchiveException(Say(Text(report, "error")));
        return new Saved(report.GetProperty("roomId").GetInt64(), List(report, "scenesWithoutScenery"),
            [.. List(report, "missingScenes"), .. FailedInventions(payload)]);
    }

    private async Task InventionsAsync(
        RoomJobItem item, UploadedZips.Upload upload, IReadOnlyList<UploadedZips.UploadedInvention> inventions, ImportOptions options)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var stream = File.OpenRead(upload.ZipPath);
        var outcome = await scope.ServiceProvider.GetRequiredService<RoomImporter>().ImportAsync(
            stream, stream.Length, options.OwnerId, options.AdminId, ["-"], inventions.Select(i => i.Folder).ToList(), normalizeBlobs: false, options.Replace);
        var payload = JsonSerializer.SerializeToElement(outcome.Payload);
        if (!outcome.Success) throw new ArchiveException(Say(Text(payload, "error")));
        var failed = FailedInventions(payload).ToList();
        item.Report = failed.Select(i => $"Not imported: {i}").ToList();
        if (failed.Count >= inventions.Count) throw new ArchiveException("None of them could be imported.");
    }

    private static IEnumerable<string> FailedInventions(JsonElement payload) => payload.GetProperty("inventions").EnumerateArray()
        .Where(i => !i.GetProperty("ok").GetBoolean())
        .Select(i => $"{Text(i, "name") ?? Text(i, "folder")?.Split('/')[^1]} ({Say(Text(i, "error"))})");

    private static string? Text(JsonElement from, string name) =>
        from.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static List<string> List(JsonElement from, string name) =>
        from.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(i => i.GetString() ?? string.Empty).ToList() : [];

    private static string Say(string? code) => code switch
    {
        "duplicate_name" => "A room with this name is already here.",
        "creator_not_found" => "That owner's account doesn't exist any more.",
        RoomImporter.SaveDamaged => "The latest save of a sub-room is empty or damaged, so the room that is here was kept.",
        "no_resolvable_subrooms" or "empty_archive_no_manifests" => "It has no usable save.",
        "no_inv_blob" => "Its file is missing.",
        RoomImporter.StorageFailed => "The file storage didn't take its files, so nothing was changed.",
        _ => "It couldn't be saved. The server's log says why.",
    };

    // ── Running one job ───────────────────────────────────────────────

    private async Task<bool> StartAsync(RoomJob job, Func<RoomJob, CancellationToken, Task> work)
    {
        if (!await _one.WaitAsync(0)) return false;
        var started = false;
        RoomJob? before;
        lock (_state) before = _job;
        try
        {
            if (redis is not null)
            {
                var db = redis.GetDatabase();
                if (!await db.StringSetAsync(LockKey, job.Id.ToString(), LockFor, When.NotExists)) return false;
                await db.KeyDeleteAsync(StopKey);
            }
            lock (_state) _job = job;
            await ShareAsync(job);
            var stop = _stop = new CancellationTokenSource();
            started = true;
            _running = Task.Run(() => RunAsync(job, work, stop));
            return true;
        }
        finally
        {
            if (!started)
            {
                // Nothing runs, so nothing may look like it does.
                lock (_state) _job = before;
                await UnlockAsync(job);
                _one.Release();
            }
        }
    }

    /// <summary>Only takes away the lock of this job.</summary>
    private async Task UnlockAsync(RoomJob job)
    {
        if (redis is null) return;
        try { await redis.GetDatabase().LockReleaseAsync(LockKey, job.Id.ToString()); }
        catch (Exception e) when (RedisFailed(e)) { log.LogWarning(e, "[room-archive] couldn't release the lock; it ends by itself"); }
    }

    private async Task RunAsync(RoomJob job, Func<RoomJob, CancellationToken, Task> work, CancellationTokenSource stop)
    {
        using var ended = new CancellationTokenSource();
        var sharing = KeepSharingAsync(job, stop, ended.Token);
        try
        {
            await work(job, stop.Token);
            Update(job, j => { j.State = "done"; j.Error = null; });
        }
        // The reason is there when it wasn't an admin who stopped it.
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { Update(job, j => j.State = j.Error is null ? "stopped" : "failed"); }
        catch (Exception e)
        {
            log.LogWarning(e, "[room-archive] {Kind} failed", job.Kind);
            Update(job, j => { j.State = "failed"; j.Error = e is ArchiveException ? e.Message : "Something went wrong on the server. Its log says what."; });
        }
        finally
        {
            Update(job, j =>
            {
                j.FinishedAt = DateTime.UtcNow;
                EndItems(j, "Stopped before it was imported.");
            });
            await ended.CancelAsync();
            var ours = await sharing;
            try { if (ours) await ShareAsync(job); }
            catch (Exception e) when (RedisFailed(e)) { log.LogWarning(e, "[room-archive] couldn't share the end of the job"); }
            await UnlockAsync(job);
            _stop = null;
            stop.Dispose();
            _one.Release();
        }
    }

    /// <summary>Keeps the lock and shares the state until the job ends. False
    /// when the lock was lost: the job is stopped, and the shared state may
    /// already be about another server's job.</summary>
    private async Task<bool> KeepSharingAsync(RoomJob job, CancellationTokenSource stop, CancellationToken ended)
    {
        if (redis is null) return true;
        var held = Stopwatch.GetTimestamp();
        while (true)
        {
            try { await Task.Delay(ShareEvery, ended); }
            catch (OperationCanceledException) { return true; }
            var lost = false;
            try
            {
                var db = redis.GetDatabase();
                var asked = Stopwatch.GetTimestamp();
                if (await db.LockExtendAsync(LockKey, job.Id.ToString(), LockFor))
                {
                    held = asked;
                    await ShareAsync(job);
                    if (await db.StringGetAsync(StopKey) == job.Id.ToString()) await stop.CancelAsync();
                }
                else lost = true;
            }
            catch (Exception e) when (RedisFailed(e))
            {
                log.LogDebug(e, "[room-archive] couldn't share the job's state");
                lost = Stopwatch.GetElapsedTime(held) > GiveUpAfter;
            }
            if (!lost) continue;
            log.LogWarning("[room-archive] lost the lock, stopping {Kind}", job.Kind);
            Update(job, j => j.Error = "The server lost its connection to Redis and stopped.");
            await stop.CancelAsync();
            return false;
        }
    }

    // A timeout isn't a RedisException.
    private static bool RedisFailed(Exception e) => e is RedisException or TimeoutException;

    private async Task ShareAsync(RoomJob job)
    {
        if (redis is null) return;
        await redis.GetDatabase().StringSetAsync(JobKey, Snapshot(job), TimeSpan.FromDays(2));
    }

    private static void EndItems(RoomJob job, string working)
    {
        foreach (var i in job.Items.Where(i => i.State is "waiting" or "working"))
        {
            i.Note = i.State == "working" ? working : "Stopped before it was imported.";
            i.State = "failed";
        }
    }

    private void Update(RoomJob job, Action<RoomJob> change) { lock (_state) change(job); }
    private string Snapshot(RoomJob job) { lock (_state) return JsonSerializer.Serialize(job); }

    /// <summary>The running job, or the last one.</summary>
    public async Task<RoomJob?> CurrentAsync()
    {
        string? text = null;
        lock (_state) if (_job is { State: "running" } || (redis is null && _job is not null)) text = JsonSerializer.Serialize(_job);
        if (text is not null || redis is null) return text is null ? null : JsonSerializer.Deserialize<RoomJob>(text);
        var db = redis.GetDatabase();
        if (await db.StringGetAsync(JobKey) is not { HasValue: true } shared) return null;
        var job = JsonSerializer.Deserialize<RoomJob>((string)shared!)!;
        if (job.State == "running" && await db.StringGetAsync(LockKey) != job.Id.ToString())
        {
            // The server that ran it is gone.
            job.State = "failed";
            job.Error = "The server that ran this was restarted, or lost its connection to Redis.";
            EndItems(job, "The server stopped while it was working on this one. Check whether the room is here.");
        }
        return job;
    }

    public async Task StopAsync()
    {
        if (await StopOwnAsync()) return;
        if (redis is not null && await CurrentAsync() is { State: "running" } job)
            await redis.GetDatabase().StringSetAsync(StopKey, job.Id.ToString(), TimeSpan.FromMinutes(5));
    }

    private async Task<bool> StopOwnAsync()
    {
        if (_stop is not { } stop) return false;
        try { await stop.CancelAsync(); } catch (ObjectDisposedException) { /* just ended */ }
        return true;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    // A room being saved is finished before the server goes down. A job of
    // another server goes on.
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await StopOwnAsync();
        await Task.WhenAny(_running, Task.Delay(Timeout.Infinite, cancellationToken));
    }
}
