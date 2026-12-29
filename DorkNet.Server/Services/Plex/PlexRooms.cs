using System.Text.Json;
using DorkNet.Server.Controllers.Match;
using Microsoft.Extensions.Caching.Memory;
using StackExchange.Redis;

namespace DorkNet.Server.Services.Plex;

/// <summary>A subtitle or sound track as a viewer's player finds it: by its
/// place in the file or, without one, as a file of its own.</summary>
public sealed record PlexTrack(long Id, int? Index);

/// <summary>What a room's owner picked for a title. No subtitles means off,
/// no sound means the file's usual one.</summary>
/// <param name="Adding">Subtitles that will be picked once Plex has them.
/// Part of this, so a pick of others ends that in the same step.</param>
public sealed record PlexChoice(PlexTrack? Subtitles, PlexTrack? Sound, PlexAdding? Adding = null);

/// <summary>One video player as one viewer sees it.</summary>
/// <param name="Drift">Seconds ahead of the room; negative is behind.</param>
/// <param name="AnyFormat">Plays with mpv, so tracks can be switched.</param>
public sealed record PlexViewing(long Title, string State, double Position, double Drift, bool AnyFormat);

/// <summary>A title waiting its turn in a room.</summary>
/// <param name="By">Who added it.</param>
/// <param name="Suggested">Not in the queue until an owner takes it.</param>
/// <param name="Video">A YouTube video's id, with its <paramref name="Name"/>;
/// null for a Plex title.</param>
public sealed record PlexQueued(string Id, long Title, long By, bool Suggested, string? Video = null, string? Name = null);

/// <summary>The outcome of a subtitle search.</summary>
public sealed record PlexFound(string Language, IReadOnlyList<PlexFoundSubtitles> Subtitles);

/// <summary>Subtitles Plex is downloading for a room.</summary>
/// <param name="Before">The files the title had, so what's new shows.</param>
/// <param name="Until">After this they aren't expected any more.</param>
public sealed record PlexAdding(string Language, IReadOnlyList<long> Before, DateTimeOffset Until, DateTimeOffset LookedAt);

/// <summary>What follows a video, once someone was told to start it.</summary>
/// <param name="Entry">The one of the queue it came from, if any.</param>
public sealed record PlexTurn(PlexPlay Play, DateTimeOffset At, string? Entry = null);

/// <summary>
/// What a room watching a Plex title shares beyond the video player's own
/// synchronized values: the picked tracks, the queue, whether everyone may
/// control it, and how each viewer is doing. Viewers' mods report every few seconds; the server passes it on and
/// keeps each viewer's place (<see cref="PlexHistory"/>).
///
/// All of it belongs to the live instance the player is in according to their
/// presence, never to one the client names. Like presence, they live in Redis
/// when there is one (so any replica can answer), else in this process, and
/// expire by themselves.
/// </summary>
public sealed class PlexRooms(PlayerPresenceService presence, TimeProvider time, ILogger<PlexRooms> log,
    IConnectionMultiplexer? redis = null, PlexConnections? connections = null) : IDisposable
{
    /// <summary>A few missed reports, then the viewer counts as gone.</summary>
    private static readonly TimeSpan ReportLifetime = TimeSpan.FromSeconds(12);

    /// <summary>How long whoever got the next link has to start it.</summary>
    public static readonly TimeSpan TurnTime = TimeSpan.FromSeconds(15);

    /// <summary>The same with nothing on, until everyone sees that something
    /// is. Short: whoever stops it again can start the next at once.</summary>
    public static readonly TimeSpan IdleTurnTime = TimeSpan.FromSeconds(5);

    /// <summary>Playing on changes a viewer's saved place this often; pausing
    /// or leaving loses no more than this.</summary>
    private const double SaveSeconds = 15;

    /// <summary>What Plex asks for.</summary>
    private static readonly TimeSpan RecordEvery = TimeSpan.FromSeconds(10), RecordChange = TimeSpan.FromSeconds(3);

    private readonly MemoryCache _local = new(new MemoryCacheOptions());

    private sealed record Report(string Instance, IReadOnlyList<PlexViewing> Screens);

    /// <summary>The live instance a player is in, or null.</summary>
    public (string Instance, long RoomId)? Where(long playerId) =>
        presence.GetRoom(playerId) is { } room ? (Key(room), room.RoomId) : null;

    /// <summary>Titles are numbers of one Plex server, so another one starts
    /// with nothing.</summary>
    private string Key(RoomInstanceDto room) => PlayerPresenceService.InstanceKey(room)
        + (connections?.Current is { Library.Length: > 0 } server ? "@" + server.Library : "");

    /// <summary>The tracks an instance picked, for a title in one quality:
    /// a converted title has other tracks than the file.</summary>
    public PlexChoice Choice(string instance, PlexLink link) =>
        Get<PlexChoice>(ChoiceKey(instance, link)) ?? new PlexChoice(null, null);

    /// <summary>Changes that as one step, whoever else is changing it.
    /// <paramref name="change"/> may run more than once. False when it wasn't
    /// stored.</summary>
    public bool Choose(string instance, PlexLink link, Func<PlexChoice, PlexChoice> change) =>
        Edit<PlexChoice>(ChoiceKey(instance, link), known =>
        {
            var old = known ?? new PlexChoice(null, null);
            var next = change(old);
            return ReferenceEquals(next, old) ? known : next;
        }, PlexLinks.Lifetime);

    public void Heard(long playerId, string instance, IReadOnlyList<PlexViewing> screens) =>
        Put(ReportKey(playerId), new Report(instance, screens), ReportLifetime);

    /// <summary>Everyone in an instance, with how <paramref name="title"/> is
    /// going for them; null for those whose game doesn't say.</summary>
    public IReadOnlyDictionary<long, PlexViewing?> Viewers(string instance, long roomId, long title) =>
        presence.EnumerateActiveInstances(roomId, includePrivate: true)
            .Where(i => Key(i.Room) == instance)
            .SelectMany(i => i.PlayerIds).Distinct()
            .ToDictionary(id => id, id => Get<Report>(ReportKey(id)) is { } report && report.Instance == instance
                ? report.Screens.FirstOrDefault(s => s.Title == title)
                : null);

    /// <summary>Whether the room's owners let everyone in the instance
    /// control what's on. Not until one of them says so.</summary>
    public bool OpenToAll(string instance) => Get<string>(OpenKey(instance)) is not null;

    /// <summary>False when it wasn't stored.</summary>
    public bool SetOpenToAll(string instance, bool open) =>
        Edit<string>(OpenKey(instance), _ => open ? "open" : null, PlexLinks.Lifetime);

    /// <summary>What a YouTube video is called, as the owner's game that
    /// started it says: this server doesn't ask YouTube.</summary>
    public string? Name(string instance, PlexLink link) => Get<string>(NameKey(instance, link.Title));

    public void SetName(string instance, long title, string name) => Put(NameKey(instance, title), name, PlexLinks.Lifetime);

    /// <summary>What the last subtitle search in an instance found for a
    /// title. Plex knows these only for a while.</summary>
    public PlexFound? Found(string instance, long title) => Get<PlexFound>(FoundKey(instance, title));

    public void SetFound(string instance, long title, PlexFound found) => Put(FoundKey(instance, title), found, TimeSpan.FromMinutes(15));

    /// <summary>How long Plex gets to download subtitles, how long it shows
    /// that it failed, and how often to look whether it's done.</summary>
    private static readonly TimeSpan AddingTime = TimeSpan.FromMinutes(2), AddingFailed = TimeSpan.FromSeconds(30), AddingLook = TimeSpan.FromSeconds(2);

    /// <summary>Subtitles on their way to be the room's, and whether that
    /// failed; null when there are none.</summary>
    public (string Language, bool Failed)? Adding(string instance, PlexLink link) =>
        Choice(instance, link).Adding is { } adding && time.GetUtcNow() <= adding.Until + AddingFailed
            ? (adding.Language, time.GetUtcNow() > adding.Until) : null;

    public bool SetAdding(string instance, PlexLink link, string language, IEnumerable<long> before)
    {
        var adding = new PlexAdding(language, before.ToList(), time.GetUtcNow() + AddingTime, default);
        return Choose(instance, link, choice => choice with { Adding = adding });
    }

    /// <summary>Picks subtitles that have arrived, unless someone picked
    /// others or asked for more meanwhile.</summary>
    public void Added(string instance, PlexLink link, PlexAdding adding, PlexTrack track) =>
        Choose(instance, link, choice => choice.Adding?.Until == adding.Until ? choice with { Subtitles = track, Adding = null } : choice);

    /// <summary>The same for one caller every few seconds, whose turn it is to
    /// look whether Plex is done.</summary>
    public PlexAdding? TakeLook(string instance, PlexLink link)
    {
        if (Adding(instance, link) is not { Failed: false }) return null;
        PlexAdding? mine = null;
        var now = time.GetUtcNow();
        return Choose(instance, link, choice =>
        {
            mine = null;
            if (choice.Adding is not { } adding || now > adding.Until || now - adding.LookedAt < AddingLook) return choice;
            return choice with { Adding = mine = adding with { LookedAt = now } };
        }) ? mine : null;
    }

    private sealed record Uses(int Count, DateTimeOffset Since);

    /// <summary>True unless a player did something more often than allowed.</summary>
    public bool Allow(string what, long playerId, int most, TimeSpan per)
    {
        var (allowed, now) = (false, time.GetUtcNow());
        return Edit<Uses>($"plex-uses:{what}:{playerId}", used =>
        {
            if (used is null || now - used.Since >= per) used = new Uses(0, now);
            allowed = used.Count < most;
            return used with { Count = Math.Min(used.Count + 1, most) };
        }, per) && allowed;
    }

    // ── The queue ─────────────────────────────────────────────────────────

    public IReadOnlyList<PlexQueued> Queue(string instance) => Get<List<PlexQueued>>(QueueKey(instance)) ?? [];

    /// <summary>Changes the queue as one step, whoever else is changing it.
    /// <paramref name="change"/> may run more than once; giving back what it
    /// got changes nothing. False when it wasn't stored.</summary>
    public bool EditQueue(string instance, Func<IReadOnlyList<PlexQueued>, IReadOnlyList<PlexQueued>> change) =>
        Edit<List<PlexQueued>>(QueueKey(instance), q =>
        {
            var old = q ?? [];
            var next = change(old);
            return ReferenceEquals(next, old) ? q : next.ToList();
        }, PlexLinks.Lifetime);

    /// <summary>What was given out to follow a video, if anything.</summary>
    public PlexTurn? Turn(string instance, string after) => Get<PlexTurn>(TurnKey(instance, after));

    /// <summary>For one caller at a time what they are to start, for the
    /// others null. That's what was given out before, if anything: whoever got
    /// it may have left before using it.</summary>
    public PlexTurn? TakeTurn(string instance, string after, PlexPlay play, string? entry = null)
    {
        PlexTurn? mine = null;
        var now = time.GetUtcNow();
        return Edit<PlexTurn>(TurnKey(instance, after), known =>
        {
            mine = null;
            if (known is not null && now - known.At < TurnTime) return known;
            return mine = known is null ? new PlexTurn(play, now, entry) : known with { At = now };
        }, PlexLinks.Lifetime) ? mine : null;
    }

    private sealed record Started(DateTimeOffset At);

    /// <summary>True for one caller at a time: theirs is to start something
    /// in a room where nothing is on.</summary>
    public bool TakeIdleTurn(string instance)
    {
        var (won, now) = (false, time.GetUtcNow());
        return Edit<Started>(TurnKey(instance, "idle"), known =>
        {
            won = known is null || now - known.At >= IdleTurnTime;
            return won ? new Started(now) : known;
        }, IdleTurnTime) && won;
    }

    /// <summary>Whether something may follow this video by itself.</summary>
    public bool Autoplay(string instance, PlexLink link) => Get<string>(StayKey(instance, link)) is null;

    public void SetAutoplay(string instance, PlexLink link, bool on) => Edit<string>(StayKey(instance, link), _ => on ? null : "stay", PlexLinks.Lifetime);

    /// <summary>Whether a viewer got far enough since <see cref="Saved"/>, or
    /// to the end. Per replica, which at worst saves the same place twice.</summary>
    /// <param name="library">The Plex server the title is on.</param>
    public bool Moved(long playerId, string library, long title, double position, bool watched) =>
        position >= PlexHistory.LeastSeconds
        && !(_local.TryGetValue(SavedKey(playerId, library, title), out (double Position, bool Watched) saved)
             && Math.Abs(position - saved.Position) < SaveSeconds && (saved.Watched || !watched));

    /// <summary>A viewer's place is stored.</summary>
    public void Saved(long playerId, string library, long title, double position, bool watched) =>
        _local.Set(SavedKey(playerId, library, title), (position, watched), new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(10) });

    private readonly SemaphoreSlim[] _saving = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1)).ToArray();

    /// <summary>Stores a viewer's place if it <see cref="Moved"/>. One at a
    /// time for each viewer, so that what's remembered as saved is what was
    /// stored last.</summary>
    /// <param name="save">Whether that counts as watched; null when it
    /// couldn't be stored.</param>
    public async Task SavePlaceAsync(long playerId, string library, long title, double position, bool watched, Func<Task<bool?>> save, CancellationToken ct)
    {
        if (!Moved(playerId, library, title, position, watched)) return;
        var turn = _saving[(int)((ulong)playerId % (ulong)_saving.Length)];
        await turn.WaitAsync(ct);
        try
        {
            if (Moved(playerId, library, title, position, watched) && await save() is { } seen) Saved(playerId, library, title, position, seen);
        }
        finally { turn.Release(); }
    }

    private static string SavedKey(long playerId, string library, long title) => $"plex-saved:{playerId}:{library}:{title}";

    private sealed record Recording(string State, DateTimeOffset At);

    /// <summary>True for one report in a while, and when it starts or pauses:
    /// that one goes to Plex (<see cref="PlexWatching"/>).</summary>
    public bool TakeRecording(string instance, long title, string state)
    {
        var (won, now) = (false, time.GetUtcNow());
        return Edit<Recording>(RecordingKey(instance, title), last =>
        {
            // Viewers can disagree for a moment around a pause.
            var since = last is null ? TimeSpan.MaxValue : now - last.At;
            won = since >= RecordEvery || last!.State != state && since >= RecordChange;
            return won ? new Recording(state, now) : last;
        }, TimeSpan.FromMinutes(5)) && won;
    }

    /// <summary>When that last was.</summary>
    public DateTimeOffset? Recorded(string instance, long title) => Get<Recording>(RecordingKey(instance, title))?.At;

    public void Dispose() => _local.Dispose();

    private static string ChoiceKey(string instance, PlexLink link) => $"plex-choice:{link.Title}:{link.Kbps}:{instance}";
    private static string QueueKey(string instance) => $"plex-queue:{instance}";
    private static string TurnKey(string instance, string after) => $"plex-turn:{after}:{instance}";
    private static string StayKey(string instance, PlexLink link) => $"plex-stay:{link.Title}:{link.Kbps}:{link.Expires}:{instance}";
    private static string RecordingKey(string instance, long title) => $"plex-recording:{title}:{instance}";
    private static string OpenKey(string instance) => $"plex-open:{instance}";
    private static string NameKey(string instance, long title) => $"plex-name:{title}:{instance}";
    private static string FoundKey(string instance, long title) => $"plex-found:{title}:{instance}";
    private static string ReportKey(long playerId) => $"plex-viewer:{playerId}";

    private void Put<T>(string key, T value, TimeSpan lifetime)
    {
        if (redis is null)
        {
            _local.Set(key, value, lifetime);
            return;
        }
        try { redis.GetDatabase().StringSet(key, JsonSerializer.Serialize(value), lifetime); }
        catch (Exception ex) when (ex is RedisException or TimeoutException) { log.LogWarning(ex, "[plex] room state not stored"); }
    }

    /// <summary>Read, change and write with nobody in between. Null removes
    /// it; the same object back leaves it alone.</summary>
    private bool Edit<T>(string key, Func<T?, T?> change, TimeSpan lifetime) where T : class
    {
        if (redis is null)
        {
            lock (_local)
            {
                var old = _local.Get<T>(key);
                var next = change(old);
                if (ReferenceEquals(next, old)) return true;
                if (next is null) _local.Remove(key);
                else _local.Set(key, next, lifetime);
                return true;
            }
        }
        try
        {
            var store = redis.GetDatabase();
            for (var attempt = 0; attempt < 10; attempt++)
            {
                var stored = store.StringGet(key);
                var old = stored.HasValue ? JsonSerializer.Deserialize<T>(stored.ToString()) : null;
                var next = change(old);
                if (ReferenceEquals(next, old)) return true;
                var step = store.CreateTransaction();
                step.AddCondition(stored.HasValue ? Condition.StringEqual(key, stored) : Condition.KeyNotExists(key));
                _ = next is null ? step.KeyDeleteAsync(key) : (Task)step.StringSetAsync(key, JsonSerializer.Serialize(next), lifetime);
                if (step.Execute()) return true;
            }
            log.LogWarning("[plex] room state kept changing; {Key} not stored", key.Split(':')[0]);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException) { log.LogWarning(ex, "[plex] room state not stored"); }
        return false;
    }

    private T? Get<T>(string key) where T : class
    {
        if (redis is null) return _local.Get<T>(key);
        try { return redis.GetDatabase().StringGet(key) is { HasValue: true } json ? JsonSerializer.Deserialize<T>(json.ToString()) : null; }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            log.LogWarning(ex, "[plex] room state not read");
            return null;
        }
    }
}
