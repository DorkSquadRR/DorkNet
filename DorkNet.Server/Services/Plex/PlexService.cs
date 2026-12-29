using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace DorkNet.Server.Services.Plex;

/// <summary>Plex didn't answer, or answered with something unusable.</summary>
public sealed class PlexUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Reads one shared Plex Media Server for the watch's video page and streams
/// its files to Remote Video Players.
///
/// Which server that is can change while running (<see cref="PlexConnections"/>);
/// without one, <see cref="IsConfigured"/> is false and the feature is off.
/// The token is only ever sent to that server's address, in a header, and
/// never reaches a game client. Titles from a library that isn't shared can
/// be neither listed nor played.
///
/// A file the game can open as it is gets passed through when it is within
/// <c>MaxHeight</c> (1080) and <c>MaxBitrate</c> (12000 kbps). Anything else
/// is converted by Plex (<see cref="PlexConversions"/>) at
/// <c>ConvertBitrate</c> (4000 kbps), up to <c>MaxConversions</c> (3) titles
/// at once; 0 turns converting off. A client that plays anything (the PC mod
/// with mpv) gets the original file instead, up to <c>OriginalBitrate</c>
/// (40000 kbps); 0 turns that off.
/// </summary>
public sealed class PlexService : IDisposable
{
    public const string HttpClientName = "plex";
    public const string TokenHeader = "X-Plex-Token";

    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(10);
    // Plex asks other sites for subtitles. The mods wait 20 seconds.
    private static readonly TimeSpan SubtitleTimeout = TimeSpan.FromSeconds(16);
    private const int MaxFound = 20;
    private static readonly TimeSpan StreamHeaderTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ListLifetime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ImageLifetime = TimeSpan.FromMinutes(30);
    private const int MaxChildren = 1000; // seasons of a show, or episodes of a season
    private const int MaxImageBytes = 4 * 1024 * 1024;
    private const int MaxSubtitleBytes = 8 * 1024 * 1024;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<PlexService> _log;
    private readonly PlexConnections _connections;
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 64 * 1024 * 1024 });

    public PlexService(IConfiguration config, IHttpClientFactory httpClientFactory, ILogger<PlexService> log, PlexConnections? connections = null)
    {
        _httpClientFactory = httpClientFactory;
        _log = log;
        _connections = connections ?? new PlexConnections(config, NullLogger<PlexConnections>.Instance);
        var maxHeight = config.GetValue<int?>("DorkNet:Plex:MaxHeight") ?? 0;
        MaxHeight = maxHeight > 0 ? maxHeight : 1080;
        var maxBitrate = config.GetValue<int?>("DorkNet:Plex:MaxBitrate") ?? 0;
        MaxBitrate = maxBitrate > 0 ? maxBitrate : 12000;
        ConvertBitrate = Math.Clamp(config.GetValue<int?>("DorkNet:Plex:ConvertBitrate") ?? 4000, 500, 20000);
        MaxConversions = Math.Max(0, config.GetValue<int?>("DorkNet:Plex:MaxConversions") ?? 3);

        OriginalBitrate = Math.Max(0, config.GetValue<int?>("DorkNet:Plex:OriginalBitrate") ?? 40000);

        log.LogInformation("[plex] files up to {MaxHeight}p / {MaxBitrate} kbps as they are, {Conversions} conversions at {ConvertBitrate} kbps, originals up to {OriginalBitrate} kbps",
            MaxHeight, MaxBitrate, MaxConversions, ConvertBitrate, OriginalBitrate);
    }

    public bool IsConfigured => _connections.Current is not null;
    /// <summary>Whose titles these are; see <see cref="PlexConnection"/>.</summary>
    public string Library => _connections.Current?.Library ?? "";
    // An admin may sign out while something is on.
    private PlexConnection Connection => _connections.Current ?? throw new PlexUnavailableException("There is no Plex server.");
    public int MaxHeight { get; }
    /// <summary>Kbps; files above it are converted instead of passed through.</summary>
    public int MaxBitrate { get; }
    /// <summary>Kbps of a converted title's video.</summary>
    public int ConvertBitrate { get; }
    public int MaxConversions { get; }
    /// <summary>Kbps; the largest file sent to clients that play anything.</summary>
    public int OriginalBitrate { get; }

    /// <summary>The version to pass through, or null when the title needs converting.</summary>
    public PlexMedia? DirectMedia(PlexItem item) => item.DirectMedia(MaxHeight, MaxBitrate);

    /// <summary>The version for a client that plays anything, or null when
    /// there is none within the limit.</summary>
    public PlexMedia? OriginalMedia(PlexItem item) => item.OriginalMedia(OriginalBitrate);

    public bool CanPlay(PlexItem item) =>
        item.IsVideo && (DirectMedia(item) is not null
                         || MaxConversions > 0 && item.Media.Count > 0 && item.Duration is not null);

    /// <summary>What a room may have a title converted to.</summary>
    public IReadOnlyList<PlexQuality> Qualities(PlexItem item) =>
        MaxConversions > 0 && item.Duration is not null && Best(item) is { } best ? PlexQuality.Below(best, MaxHeight, MaxBitrate) : [];

    /// <summary>What a title is when nobody picks a quality.</summary>
    public string OriginalQuality(PlexItem item) => Best(item) is { Height: > 0, Bitrate: > 0 } best
        ? $"Original ({best.Height}p, {PlexQuality.Mbps(best.Bitrate)})" : "Original";

    private PlexMedia? Best(PlexItem item) =>
        OriginalMedia(item) ?? item.Media.OrderByDescending(m => m.Height).ThenByDescending(m => m.Bitrate).FirstOrDefault();

    /// <summary>The tracks viewers can switch between. Those inside the file
    /// only reach a viewer who gets the original.</summary>
    public IReadOnlyList<PlexStream> Tracks(PlexItem item, bool converted = false) =>
        Numbered(!converted && OriginalMedia(item) is { } original ? original.Streams
            : item.Media.SelectMany(m => m.Streams).Where(s => s.Key is not null).DistinctBy(s => s.Id));

    /// <summary>Subtitles by the same name become "English", "English 2".</summary>
    private static List<PlexStream> Numbered(IEnumerable<PlexStream> tracks)
    {
        var seen = new Dictionary<string, int>();
        return tracks.Select(t => !t.IsSubtitles || (seen[t.Title] = seen.GetValueOrDefault(t.Title) + 1) is 1 ? t
            : t with { Title = $"{t.Title} {seen[t.Title]}" }).ToList();
    }

    /// <summary>The movie and TV libraries players may browse.</summary>
    public async Task<IReadOnlyList<PlexSection>> GetSectionsAsync(CancellationToken ct)
    {
        var shared = Connection.Shared;
        var all = await GetAllSectionsAsync(ct);
        return shared is null ? all : all.Where(shared).ToList();
    }

    /// <summary>Those and the ones players don't see, for admins.</summary>
    public Task<IReadOnlyList<PlexSection>> GetAllSectionsAsync(CancellationToken ct) =>
        CachedAsync<IReadOnlyList<PlexSection>>("sections", async () =>
        {
            using var doc = await GetJsonAsync("library/sections", ct);
            return PlexItem.Array(Container(doc), "Directory")
                .Select(d => (Id: PlexItem.Long(d, "key"), Title: PlexItem.Str(d, "title") ?? "", Type: PlexItem.Str(d, "type") ?? ""))
                .Where(s => s.Id is not null && s.Type is "movie" or "show")
                .Select(s => new PlexSection(s.Id!.Value, s.Title, s.Type))
                .ToList();
        });

    /// <summary>One page of a library, in title order.</summary>
    public Task<PlexPage> GetSectionItemsAsync(long sectionId, int offset, int count, CancellationToken ct) =>
        GetPageAsync($"library/sections/{sectionId}/all?sort=titleSort", offset, count, ct);

    /// <summary>What was last added, newest first.</summary>
    public Task<PlexPage> GetRecentlyAddedAsync(int count, CancellationToken ct) =>
        GetPageAsync("library/recentlyAdded", 0, count, ct);

    /// <summary>A show's seasons or a season's episodes.</summary>
    public Task<PlexPage> GetChildrenAsync(long ratingKey, int offset, int count, CancellationToken ct) =>
        GetPageAsync($"library/metadata/{ratingKey}/children", offset, count, ct);

    /// <summary>One title, or null when it doesn't exist or isn't shared.</summary>
    public async Task<PlexItem?> GetItemAsync(long ratingKey, CancellationToken ct) =>
        (await GetPageAsync($"library/metadata/{ratingKey}", 0, 1, ct)).Items.FirstOrDefault(i => i.Id == ratingKey);

    /// <summary>Several titles, less those that are gone or not shared.</summary>
    public async Task<IReadOnlyList<PlexItem>> GetItemsAsync(IReadOnlyCollection<long> ratingKeys, CancellationToken ct)
    {
        if (ratingKeys.Count == 0) return [];
        var found = (await GetPageAsync($"library/metadata/{string.Join(',', ratingKeys)}", 0, ratingKeys.Count, ct)).Items;
        if (found.Count > 0 || ratingKeys.Count == 1) return found;
        // One that's gone must not cost the others.
        return (await Task.WhenAll(ratingKeys.Select(id => GetItemAsync(id, ct)))).OfType<PlexItem>().ToList();
    }

    /// <summary>The episode after this one, also across seasons; null after
    /// the last, and for anything but an episode. Specials (season 0) only
    /// lead to more specials.</summary>
    public async Task<PlexItem?> NextEpisodeAsync(PlexItem item, CancellationToken ct)
    {
        if (item is not { Type: "episode", Index: int number, SeasonId: long seasonId }) return null;
        async Task<PlexItem?> After(long season, int index) =>
            (await GetChildrenAsync(season, 0, MaxChildren, ct)).Items.Where(e => e.Type == "episode" && e.Index > index).MinBy(e => e.Index);
        var next = await After(seasonId, number);
        if (next is null && item is { ParentIndex: > 0 and var current, ShowId: long show })
            foreach (var season in (await GetChildrenAsync(show, 0, MaxChildren, ct)).Items
                         .Where(s => s.Type == "season" && s.Index > current).OrderBy(s => s.Index))
                if ((next = await After(season.Id, int.MinValue)) is not null) break;
        // A list leaves out the tracks.
        return next is null ? null : await GetItemAsync(next.Id, ct);
    }

    /// <summary>Films, shows and episodes matching a name.</summary>
    public Task<IReadOnlyList<PlexItem>> SearchAsync(string query, int count, CancellationToken ct) =>
        CachedAsync<IReadOnlyList<PlexItem>>($"search:{count}:{query}", async () =>
        {
            using var doc = await GetJsonAsync($"hubs/search?query={Uri.EscapeDataString(query)}&limit={count}", ct);
            var found = new List<PlexItem>();
            foreach (var hub in PlexItem.Array(Container(doc), "Hub"))
                found.AddRange(await SharedAsync(hub, "Metadata", null, ct));
            // Films and shows before single episodes, each kept in Plex's order.
            return found.DistinctBy(i => i.Id).OrderBy(i => i.Type == "episode" ? 1 : 0).Take(count).ToList();
        });

    /// <summary>Artwork scaled to the given size, or null when unavailable.</summary>
    public Task<byte[]?> GetImageAsync(string path, int width, int height, CancellationToken ct) => GetFileAsync(
        $"img:{width}x{height}:{path}",
        $"photo/:/transcode?width={width}&height={height}&minSize=1&upscale=1&format=jpeg&url={Uri.EscapeDataString(path)}",
        "image/jpeg", MaxImageBytes, ct);

    /// <summary>A subtitle file as it is, or null when unavailable.</summary>
    public Task<byte[]?> GetSubtitlesAsync(PlexStream track, CancellationToken ct) =>
        track is { IsSubtitles: true, Key: { } path } ? GetFileAsync("sub:" + path, path.TrimStart('/'), "*/*", MaxSubtitleBytes, ct) : Task.FromResult<byte[]?>(null);

    /// <summary>Subtitles Plex can get online for a title, best first.</summary>
    /// <param name="language">Two letters: Plex fails on the longer codes.</param>
    public async Task<IReadOnlyList<PlexFoundSubtitles>> FindSubtitlesAsync(PlexItem item, string language, CancellationToken ct)
    {
        using var doc = await GetJsonAsync(
            $"library/metadata/{item.Id}/subtitles?language={Uri.EscapeDataString(language)}&hearingImpaired=0&forced=0", ct, SubtitleTimeout);
        return PlexItem.Array(Container(doc), "Stream").Select(PlexItem.Found).OfType<PlexFoundSubtitles>().Take(MaxFound).ToList();
    }

    /// <summary>Has Plex download found subtitles. They stay with the title in
    /// the library, like those added in Plex's own apps. Plex answers before
    /// it has them, and gives them another id: sooner or later there's one
    /// more among <see cref="SubtitleFilesAsync"/>.</summary>
    public async Task DownloadSubtitlesAsync(PlexItem item, PlexFoundSubtitles found, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(SubtitleTimeout);
        try
        {
            using var res = await SendAsync(HttpMethod.Put,
                $"library/metadata/{item.Id}/subtitles?key={Uri.EscapeDataString($"/library/streams/{found.Id}")}",
                "application/json", range: null, limit.Token);
            if (!res.IsSuccessStatusCode) throw new PlexUnavailableException($"Plex answered {(int)res.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new PlexUnavailableException("Plex didn't answer.", ex);
        }
    }

    /// <summary>The subtitle files a title has now, not as remembered.</summary>
    public async Task<IReadOnlyList<PlexStream>> SubtitleFilesAsync(long title, bool converted, CancellationToken ct) =>
        await GetItemAgainAsync(title, ct) is { } now ? Tracks(now, converted).Where(t => t is { IsSubtitles: true, Key: not null }).ToList() : [];

    /// <summary>One title as Plex has it now, not as remembered.</summary>
    private Task<PlexItem?> GetItemAgainAsync(long ratingKey, CancellationToken ct)
    {
        _cache.Remove($"{Connection.Number}:page:library/metadata/{ratingKey}:0:1");
        return GetItemAsync(ratingKey, ct);
    }

    private async Task<byte[]?> GetFileAsync(string key, string pathAndQuery, string accept, int maxBytes, CancellationToken ct)
    {
        key = $"{Connection.Number}:{key}";
        if (_cache.TryGetValue(key, out byte[]? hit)) return hit;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ApiTimeout);
            using var res = await SendAsync(HttpMethod.Get, pathAndQuery, accept, range: null, timeout.Token);
            if (!res.IsSuccessStatusCode || res.Content.Headers.ContentLength > maxBytes) return null;
            await res.Content.LoadIntoBufferAsync(maxBytes, timeout.Token); // throws when there's more
            var bytes = await res.Content.ReadAsByteArrayAsync(timeout.Token);
            if (bytes.Length == 0) return null;
            _cache.Set(key, bytes, new MemoryCacheEntryOptions { Size = bytes.Length, AbsoluteExpirationRelativeToNow = ImageLifetime });
            return bytes;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
                                   || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            // Costs only the picture or the subtitles; the rest goes on without.
            _log.LogDebug(ex, "[plex] {File} not available", key);
            return null;
        }
    }

    /// <summary>Opens a file for streaming, forwarding the caller's Range
    /// header. The caller owns the response.</summary>
    public async Task<HttpResponseMessage> OpenFileAsync(PlexMedia media, string? range, CancellationToken ct)
    {
        // The timeout covers only getting the headers; disposing the source
        // stops its timer before the body is streamed.
        using var headers = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headers.CancelAfter(StreamHeaderTimeout);
        try
        {
            return await SendAsync(HttpMethod.Get, media.PartKeys[0].TrimStart('/'), accept: "*/*", range, headers.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new PlexUnavailableException("Plex didn't open the file.", ex);
        }
    }

    /// <summary>GET inside the transcoder's address space. Paths come from
    /// playlists, so anything outside it is refused.</summary>
    internal async Task<HttpResponseMessage> TranscoderAsync(string pathAndQuery, string? sessionId, CancellationToken ct)
    {
        var on = Connection; // once: another server mustn't get this one's token
        var root = new Uri(on.BaseUri, "video/:/transcode/universal/");
        if (!Uri.TryCreate(root, pathAndQuery, out var url) || !root.IsBaseOf(url))
            throw new PlexUnavailableException("Plex pointed outside its transcoder.");
        return await SendAsync(HttpMethod.Get, url.AbsoluteUri, "*/*", range: null, ct, sessionId, on);
    }

    /// <summary>Tells Plex what its watcher is at.</summary>
    /// <param name="client">Told apart by it from others watching.</param>
    internal async Task<HttpStatusCode> SendTimelineAsync(PlexConnection on, PlexItem item, string state, double position, string client)
    {
        using var timeout = new CancellationTokenSource(ApiTimeout);
        try
        {
            using var res = await SendAsync(HttpMethod.Post, string.Create(CultureInfo.InvariantCulture,
                $":/timeline?key=%2Flibrary%2Fmetadata%2F{item.Id}&ratingKey={item.Id}&identifier=com.plexapp.plugins.library&state={state}&time={(long)(position * 1000)}&duration={(long)(item.Duration?.TotalMilliseconds ?? 0)}"),
                "application/json", range: null, timeout.Token, client, on with { Token = on.WatcherToken! }, session: $"{client}-{item.Id}");
            return res.StatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            throw new PlexUnavailableException("Plex didn't answer.", ex);
        }
    }

    public void Dispose()
    {
        _cache.Dispose();
    }

    private Task<PlexPage> GetPageAsync(string path, int offset, int count, CancellationToken ct) =>
        CachedAsync($"page:{path}:{offset}:{count}", async () =>
        {
            var sep = path.Contains('?') ? '&' : '?';
            using var doc = await GetJsonAsync($"{path}{sep}X-Plex-Container-Start={offset}&X-Plex-Container-Size={count}", ct);
            var container = Container(doc);
            var items = await SharedAsync(container, "Metadata", PlexItem.Long(container, "librarySectionID"), ct);
            // A server that ignores the paging parameters sends everything,
            // and doesn't say where in the list that is.
            var (total, start) = (PlexItem.Long(container, "totalSize"), PlexItem.Long(container, "offset"));
            var all = total is null && start is null;
            return new PlexPage(items.Skip(all ? offset : 0).Take(count).ToList(),
                (int)(total ?? (all ? 0 : offset) + PlexItem.Array(container, "Metadata").Count()));
        });

    /// <summary>Every list goes through here, so a title from a library that
    /// isn't shared never leaves this class.</summary>
    private async Task<List<PlexItem>> SharedAsync(JsonElement container, string name, long? sectionId, CancellationToken ct)
    {
        var allowed = (await GetSectionsAsync(ct)).Select(s => s.Id).ToHashSet();
        return PlexItem.Array(container, name)
            .Select(e => PlexItem.Read(e, sectionId))
            .OfType<PlexItem>()
            .Where(i => i.SectionId is long s && allowed.Contains(s))
            .ToList();
    }

    private async Task<T> CachedAsync<T>(string key, Func<Task<T>> load) where T : class
    {
        key = $"{Connection.Number}:{key}";
        if (_cache.TryGetValue(key, out T? hit) && hit is not null) return hit;
        var value = await load();
        // Lists are small next to artwork; a flat estimate keeps the limit honest.
        _cache.Set(key, value, new MemoryCacheEntryOptions { Size = 16 * 1024, AbsoluteExpirationRelativeToNow = ListLifetime });
        return value;
    }

    private static JsonElement Container(JsonDocument doc) =>
        doc.RootElement.ValueKind == JsonValueKind.Object
        && doc.RootElement.TryGetProperty("MediaContainer", out var c) && c.ValueKind == JsonValueKind.Object
            ? c
            : throw new PlexUnavailableException("Plex sent an unexpected answer.");

    private async Task<JsonDocument> GetJsonAsync(string pathAndQuery, CancellationToken ct, TimeSpan? within = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(within ?? ApiTimeout);
        try
        {
            using var res = await SendAsync(HttpMethod.Get, pathAndQuery, "application/json", range: null, timeout.Token);
            if (res.StatusCode == HttpStatusCode.NotFound)
                return JsonDocument.Parse("""{"MediaContainer":{}}""");
            if (!res.IsSuccessStatusCode)
                throw new PlexUnavailableException($"Plex answered {(int)res.StatusCode}.");
            return await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(timeout.Token), default, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException
                                   || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new PlexUnavailableException("Plex didn't answer.", ex);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string pathAndQuery, string accept, string? range, CancellationToken ct, string? clientId = null,
        PlexConnection? to = null, string? session = null)
    {
        to ??= Connection;
        // Not Uri's own joining: ":/timeline" would be a bad address to it.
        var url = pathAndQuery.StartsWith("http", StringComparison.Ordinal) ? pathAndQuery : to.BaseUri.AbsoluteUri + pathAndQuery;
        using var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation(TokenHeader, to.Token);
        if (session is not null) req.Headers.TryAddWithoutValidation("X-Plex-Session-Identifier", $"dorknet-{session}");
        req.Headers.TryAddWithoutValidation("X-Plex-Client-Identifier", clientId is null ? "dorknet-server" : $"dorknet-{clientId}");
        req.Headers.TryAddWithoutValidation("X-Plex-Product", "DorkNet");
        req.Headers.Accept.ParseAdd(accept);
        if (!string.IsNullOrEmpty(range) && RangeHeaderValue.TryParse(range, out var r)) req.Headers.Range = r;
        return await _httpClientFactory.CreateClient(HttpClientName)
            .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
    }
}
