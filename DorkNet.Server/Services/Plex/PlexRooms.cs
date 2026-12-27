using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using StackExchange.Redis;

namespace DorkNet.Server.Services.Plex;

/// <summary>A subtitle or sound track as a viewer's player finds it: by its
/// place in the file or, without one, as a file of its own.</summary>
public sealed record PlexTrack(long Id, int? Index);

/// <summary>What a room's owner picked for a title. No subtitles means off,
/// no sound means the file's usual one.</summary>
public sealed record PlexChoice(PlexTrack? Subtitles, PlexTrack? Sound);

/// <summary>One video player as one viewer sees it.</summary>
/// <param name="Drift">Seconds ahead of the room; negative is behind.</param>
/// <param name="AnyFormat">Plays with mpv, so tracks can be switched.</param>
public sealed record PlexViewing(long Title, string State, double Position, double Drift, bool AnyFormat);

/// <summary>
/// What a room watching a Plex title shares beyond the video player's own
/// synchronized values: the picked tracks, and how each viewer is doing.
/// Viewers' mods report every few seconds; the server only passes it on.
///
/// Both belong to the live instance the player is in according to their
/// presence, never to one the client names. Like presence, they live in Redis
/// when there is one (so any replica can answer), else in this process, and
/// expire by themselves.
/// </summary>
public sealed class PlexRooms(PlayerPresenceService presence, ILogger<PlexRooms> log, IConnectionMultiplexer? redis = null) : IDisposable
{
    /// <summary>A few missed reports, then the viewer counts as gone.</summary>
    private static readonly TimeSpan ReportLifetime = TimeSpan.FromSeconds(12);

    private readonly MemoryCache _local = new(new MemoryCacheOptions());

    private sealed record Report(string Instance, IReadOnlyList<PlexViewing> Screens);

    /// <summary>The live instance a player is in, or null.</summary>
    public (string Instance, long RoomId)? Where(long playerId) =>
        presence.GetRoom(playerId) is { } room ? (PlayerPresenceService.InstanceKey(room), room.RoomId) : null;

    /// <summary>The tracks an instance picked, for a title in one quality:
    /// a converted title has other tracks than the file.</summary>
    public PlexChoice Choice(string instance, PlexLink link) =>
        Get<PlexChoice>(ChoiceKey(instance, link)) ?? new PlexChoice(null, null);

    public void Choose(string instance, PlexLink link, PlexChoice choice) =>
        Put(ChoiceKey(instance, link), choice, PlexLinks.Lifetime);

    public void Heard(long playerId, string instance, IReadOnlyList<PlexViewing> screens) =>
        Put(ReportKey(playerId), new Report(instance, screens), ReportLifetime);

    /// <summary>Everyone in an instance, with how <paramref name="title"/> is
    /// going for them; null for those whose game doesn't say.</summary>
    public IReadOnlyDictionary<long, PlexViewing?> Viewers(string instance, long roomId, long title) =>
        presence.EnumerateActiveInstances(roomId, includePrivate: true)
            .Where(i => PlayerPresenceService.InstanceKey(i.Room) == instance)
            .SelectMany(i => i.PlayerIds).Distinct()
            .ToDictionary(id => id, id => Get<Report>(ReportKey(id)) is { } report && report.Instance == instance
                ? report.Screens.FirstOrDefault(s => s.Title == title)
                : null);

    public void Dispose() => _local.Dispose();

    private static string ChoiceKey(string instance, PlexLink link) => $"plex-choice:{link.Title}:{link.Kbps}:{instance}";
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
