using System.Globalization;
using System.Net;

namespace DorkNet.Server.Services.Plex;

/// <summary>
/// One conversion running on the Plex server, read as HLS: H.264/AAC in
/// MPEG-TS. Plex lists every segment of the title up front, converts ahead of
/// the last one asked for, and starts over at the new place when a far-away
/// one is requested. It drops a session nobody has read for three minutes;
/// its segments then answer 404 (<see cref="PlexSessionGoneException"/>).
/// </summary>
public sealed class PlexHlsSession
{
    // A seek restarts the encoder, which can take a while on a busy server.
    private static readonly TimeSpan SegmentTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);
    private const int MaxPlaylistBytes = 4 * 1024 * 1024;
    private const int MaxSegmentBytes = 64 * 1024 * 1024;

    private readonly PlexService _plex;
    private readonly string _id;
    private readonly List<string> _urls = [];

    private PlexHlsSession(PlexService plex, string id) => (_plex, _id) = (plex, id);

    public List<TimeSpan> Durations { get; } = [];

    public static async Task<PlexHlsSession> StartAsync(PlexService plex, long ratingKey, int bitrate, CancellationToken ct)
    {
        var session = new PlexHlsSession(plex, Guid.NewGuid().ToString());
        var resolution = PlexQuality.HeightAt(bitrate) switch { 1080 => "1920x1080", 720 => "1280x720", _ => "854x480" };
        var query = string.Join('&', new Dictionary<string, string>
        {
            ["path"] = $"/library/metadata/{ratingKey}",
            ["session"] = session._id,
            ["transcodeSessionId"] = session._id,
            ["protocol"] = "hls",
            // Always re-encode: only then are the segments short, evenly cut
            // and within the bitrate the MP4 layout is sized for.
            ["directPlay"] = "0",
            ["directStream"] = "0",
            ["directStreamAudio"] = "0",
            ["fastSeek"] = "1",
            ["copyts"] = "1",
            ["location"] = "lan",
            ["subtitles"] = "burn",
            ["videoQuality"] = "99",
            ["videoResolution"] = resolution,
            ["maxVideoBitrate"] = bitrate.ToString(CultureInfo.InvariantCulture),
            ["audioChannelCount"] = "2",
            ["X-Plex-Platform"] = "Generic",
            ["X-Plex-Client-Profile-Name"] = "Generic",
            ["X-Plex-Client-Profile-Extra"] =
                "add-transcode-target(type=videoProfile&context=streaming&protocol=hls&container=mpegts&videoCodec=h264&audioCodec=aac&replace=true)",
        }.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));

        try
        {
            // Plex refuses to start a session it hasn't made a decision for.
            await session.TextAsync($"decision?{query}", ct);
            var master = await session.TextAsync($"start.m3u8?{query}", ct);
            var variant = Lines(master).FirstOrDefault(l => !l.StartsWith('#'))
                          ?? throw new PlexUnavailableException("Plex sent an empty playlist.");
            session.ReadPlaylist(await session.TextAsync(variant, ct), variant);
            return session;
        }
        catch
        {
            await session.StopAsync(); // it may be converting already
            throw;
        }
    }

    public async Task<byte[]> GetSegmentAsync(int index, CancellationToken ct)
    {
        using var res = await SendAsync(_urls[index], ct);
        if (res.StatusCode == HttpStatusCode.NotFound) throw new PlexSessionGoneException();
        if (!res.IsSuccessStatusCode) throw new PlexUnavailableException($"Plex answered {(int)res.StatusCode} for a segment.");
        return await BodyAsync(res, MaxSegmentBytes, ct);
    }

    /// <summary>Frees the encoder on the Plex server, if that answers; else
    /// Plex does by itself after a while.</summary>
    public async Task StopAsync()
    {
        using var timeout = new CancellationTokenSource(StopTimeout);
        try { using var res = await _plex.TranscoderAsync($"stop?session={_id}&transcodeSessionId={_id}", _id, timeout.Token); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or PlexUnavailableException) { }
    }

    private void ReadPlaylist(string text, string playlistUrl)
    {
        var folder = playlistUrl[..(playlistUrl.IndexOf('?') is var q and >= 0 ? q : playlistUrl.Length)];
        folder = folder[..(folder.LastIndexOf('/') + 1)];
        var ended = false;
        TimeSpan? next = null;
        foreach (var line in Lines(text))
        {
            if (line.StartsWith("#EXTINF:", StringComparison.Ordinal)
                && double.TryParse(line[8..].Split(',')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s is > 0 and < 60)
                next = TimeSpan.FromSeconds(s);
            else if (line == "#EXT-X-ENDLIST") ended = true;
            else if (!line.StartsWith('#') && next is TimeSpan duration)
            {
                _urls.Add(line.StartsWith('/') || line.Contains("://", StringComparison.Ordinal) ? line : folder + line);
                Durations.Add(duration);
                next = null;
            }
        }
        // The whole layout is worked out from this list, so it must be final.
        if (!ended || _urls.Count == 0)
            throw new PlexUnavailableException("Plex didn't list the whole title.");
    }

    private static IEnumerable<string> Lines(string text) =>
        text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private async Task<string> TextAsync(string url, CancellationToken ct)
    {
        using var res = await SendAsync(url, ct);
        if (!res.IsSuccessStatusCode) throw new PlexUnavailableException($"Plex answered {(int)res.StatusCode} when starting a conversion.");
        return System.Text.Encoding.UTF8.GetString(await BodyAsync(res, MaxPlaylistBytes, ct));
    }

    private async Task<HttpResponseMessage> SendAsync(string url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SegmentTimeout);
        try { return await _plex.TranscoderAsync(url, _id, timeout.Token); }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new PlexUnavailableException("Plex didn't answer.", ex);
        }
    }

    private static async Task<byte[]> BodyAsync(HttpResponseMessage res, int limit, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SegmentTimeout);
        try
        {
            await res.Content.LoadIntoBufferAsync(limit, timeout.Token);
            return await res.Content.ReadAsByteArrayAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new PlexUnavailableException("Plex stopped answering.", ex);
        }
    }
}

/// <summary>Plex has dropped the conversion; a new one has to be started.</summary>
public sealed class PlexSessionGoneException() : Exception("The Plex conversion has ended.");
