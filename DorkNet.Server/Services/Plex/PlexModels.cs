using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DorkNet.Server.Services.Plex;

/// <summary>A movie or TV library.</summary>
public sealed record PlexSection(long Id, string Title, string Type);

/// <summary>A pick: the value for a player's "Video Url", and its title.</summary>
public sealed record PlexPlay(string Url, string Title);

/// <summary>One page of titles.</summary>
public sealed record PlexPage(IReadOnlyList<PlexItem> Items, int Total);

/// <summary>A sound or subtitle track of a file, or a subtitle file next to it.</summary>
/// <param name="Index">Its place among the file's streams; null for a file of its own.</param>
/// <param name="Key">Where Plex serves it, when it's a file of its own.</param>
/// <param name="Detail">What tells subtitles in the same language apart.</param>
/// <param name="Language">Two letters, for subtitles when Plex knows it.</param>
public sealed record PlexStream(long Id, bool IsSubtitles, int? Index, string Title, string? Key, string Detail = "", string? Language = null);

/// <summary>Subtitles Plex found online for a title.</summary>
/// <param name="Id">Only known to the search that found them.</param>
/// <param name="Name">The release they were made for.</param>
public sealed record PlexFoundSubtitles(long Id, string Name, string Detail);

/// <summary>A quality Plex can convert to, as its own apps offer them.</summary>
public sealed record PlexQuality(int Kbps, string Title)
{
    private static readonly int[] Steps = [20000, 12000, 8000, 4000, 3000, 1500];

    /// <summary>The picture height that suits a bitrate.</summary>
    public static int HeightAt(int kbps) => kbps >= 8000 ? 1080 : kbps >= 2500 ? 720 : 480;

    /// <summary>What makes a file smaller, within the server's limits. Wide
    /// films have fewer lines than their format's name says.</summary>
    public static IReadOnlyList<PlexQuality> Below(PlexMedia source, int maxHeight, int maxBitrate) =>
        Steps.Where(k => k < source.Bitrate && k <= maxBitrate && HeightAt(k) <= maxHeight && source.Height >= HeightAt(k) * 0.74)
            .Select(k => new PlexQuality(k, $"{HeightAt(k)}p, {Mbps(k)}")).ToList();

    public static string Mbps(long kbps) => string.Create(CultureInfo.InvariantCulture, $"{kbps / 1000.0:0.#} Mbps");
}

/// <summary>One version of a film or episode (Plex calls these "Media").</summary>
public sealed record PlexMedia(
    string Container, string VideoCodec, string AudioCodec, string VideoProfile,
    int Height, long Bitrate, IReadOnlyList<string> PartKeys, IReadOnlyList<PlexStream> Streams)
{
    /// <summary>Whether the game's video player can open the file as it is: an
    /// MP4 with 8-bit H.264 and AAC or MP3 sound, which Windows and the Quest
    /// both decode. Everything else goes through <see cref="PlexConversion"/>.</summary>
    public bool Playable =>
        PartKeys.Count == 1
        && (Container is "mp4" or "m4v")
        && VideoCodec == "h264"
        && !VideoProfile.Contains("10", StringComparison.Ordinal)
        && !VideoProfile.Contains("4:", StringComparison.Ordinal)
        && (AudioCodec is "aac" or "mp3" or "");
}

/// <summary>A film, show, season or episode.</summary>
public sealed record PlexItem(
    long Id, string Type, string Title, string? ParentTitle, string? GrandparentTitle,
    int? Index, int? ParentIndex, int? Year, TimeSpan? Duration, string? Summary,
    string? ContentRating, string? Poster, string? Still, long? SectionId, int? LeafCount,
    long? ShowId, long? SeasonId,
    IReadOnlyList<PlexMedia> Media)
{
    public bool IsVideo => Type is "movie" or "episode";

    /// <summary>The best version that can be passed through as it is, or null
    /// when the title has to be converted. A version without a stated bitrate
    /// could be of any size.</summary>
    public PlexMedia? DirectMedia(int maxHeight, int maxBitrate) =>
        Media.Where(m => m.Playable && m.Height <= maxHeight && m.Bitrate > 0 && m.Bitrate <= maxBitrate)
            .OrderByDescending(m => m.Height).ThenByDescending(m => m.Bitrate).FirstOrDefault();

    /// <summary>The best version whatever its format, or null. A title split
    /// over several files is one only after converting.</summary>
    public PlexMedia? OriginalMedia(int maxBitrate) =>
        Media.Where(m => m.PartKeys.Count == 1 && m.Bitrate > 0 && m.Bitrate <= maxBitrate)
            .OrderByDescending(m => m.Height).ThenByDescending(m => m.Bitrate).FirstOrDefault();

    /// <summary>"Show · S1 E2 · Title" for an episode, else the title.</summary>
    public string FullTitle => Type switch
    {
        "episode" => string.Join(" · ", new[] { GrandparentTitle, EpisodeCode, Title }.Where(s => !string.IsNullOrEmpty(s))),
        "season" => string.Join(" · ", new[] { ParentTitle, Title }.Where(s => !string.IsNullOrEmpty(s))),
        _ => Title,
    };

    public string? EpisodeCode => Index is int e
        ? ParentIndex is int s ? $"S{s} E{e}" : $"E{e}"
        : null;

    /// <summary>Reads one Plex "Metadata" element; null for anything that
    /// isn't a library title (e.g. online results have no numeric key).</summary>
    public static PlexItem? Read(JsonElement e, long? containerSectionId)
    {
        var type = Str(e, "type") ?? "";
        if (type is not ("movie" or "show" or "season" or "episode")) return null;
        if (Long(e, "ratingKey") is not long id) return null;
        var media = new List<PlexMedia>();
        foreach (var m in Array(e, "Media"))
        {
            var parts = Array(m, "Part").Select(p => Str(p, "key"))
                .Where(k => k is not null && k.StartsWith("/library/parts/", StringComparison.Ordinal))
                .Select(k => k!).ToList();
            media.Add(new PlexMedia(
                Lower(m, "container"), Lower(m, "videoCodec"), Lower(m, "audioCodec"), Lower(m, "videoProfile"),
                (int)(Long(m, "height") ?? 0), Long(m, "bitrate") ?? 0, parts,
                Array(m, "Part").Take(1).SelectMany(p => Array(p, "Stream")).Select(Track).OfType<PlexStream>().ToList()));
        }
        var thumb = Image(e, "thumb");
        return new PlexItem(
            id, type, Str(e, "title") ?? "Untitled", Str(e, "parentTitle"), Str(e, "grandparentTitle"),
            (int?)Long(e, "index"), (int?)Long(e, "parentIndex"), (int?)Long(e, "year"),
            Long(e, "duration") is long ms and > 0 ? TimeSpan.FromMilliseconds(ms) : null,
            Str(e, "summary"), Str(e, "contentRating"),
            Poster: type == "episode" ? Image(e, "parentThumb") ?? Image(e, "grandparentThumb") ?? thumb
                                      : thumb ?? Image(e, "parentThumb"),
            Still: thumb,
            SectionId: Long(e, "librarySectionID") ?? containerSectionId,
            LeafCount: (int?)Long(e, "leafCount"),
            ShowId: Long(e, type == "season" ? "parentRatingKey" : "grandparentRatingKey"),
            SeasonId: type == "episode" ? Long(e, "parentRatingKey") : null,
            Media: media);
    }

    /// <summary>Lists leave the tracks out; a single title has them.</summary>
    private static PlexStream? Track(JsonElement s)
    {
        var subtitles = Long(s, "streamType") == 3;
        if (!subtitles && Long(s, "streamType") != 2 || Long(s, "id") is not long id) return null;
        var key = Str(s, "key") is { } k && k.StartsWith("/library/streams/", StringComparison.Ordinal) ? k : null;
        var index = key is null ? (int?)Long(s, "index") : null;
        // Text formats only: the picture ones come as two files.
        if (key is null ? index is null : !subtitles || !IsText(Lower(s, "codec"))) return null;
        var (own, tag) = (Str(s, "language"), Str(s, "languageTag"));
        var language = InEnglish(tag) ?? own ?? "Unknown language";
        if (!subtitles)
        {
            var title = Str(s, "extendedDisplayTitle") ?? Str(s, "displayTitle") ?? language;
            return new PlexStream(id, false, index, string.IsNullOrEmpty(own) ? title : title.Replace(own, language, StringComparison.OrdinalIgnoreCase), key);
        }
        // Plex's own names tell the file format ("SDH SRT (English)"), which
        // is no help in picking one.
        var name = Str(s, "title") ?? "";
        var hearing = Flag(s, "hearingImpaired") || Regex.IsMatch(name, @"\b(SDH|CC|HI)\b");
        var forced = Flag(s, "forced") || Regex.IsMatch(name, @"\bforced\b", RegexOptions.IgnoreCase);
        var said = name.Equals(language, StringComparison.OrdinalIgnoreCase) || name.Equals(own, StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(name, @"^\W*(SDH|CC|HI|Forced|Full)\W*$", RegexOptions.IgnoreCase);
        return new PlexStream(id, true, index, Join(language, Notes(hearing, forced)), key,
            Join(said ? null : name, Str(s, "providerTitle")), tag);
    }

    /// <summary>Plex names a language in the language itself, which only
    /// helps those who read it. Null for a tag that isn't a language's.</summary>
    private static string? InEnglish(string? tag)
    {
        if (string.IsNullOrEmpty(tag)) return null;
        try
        {
            var culture = CultureInfo.GetCultureInfo(tag, predefinedOnly: true);
            return culture.ThreeLetterISOLanguageName is "" or "ivl" ? null : culture.EnglishName;
        }
        catch (CultureNotFoundException) { return null; }
    }

    private static string? Notes(bool hearing, bool forced) =>
        hearing || forced ? Join(hearing ? "with sound descriptions" : null, forced ? "foreign parts only" : null) : null;

    private static string Join(params string?[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrEmpty(p)));

    /// <summary>One row of a subtitle search; null for what no player here shows.</summary>
    internal static PlexFoundSubtitles? Found(JsonElement s)
    {
        if (Long(s, "id") is not long id || Str(s, "key") != $"/library/streams/{id}"
            || !IsText(Str(s, "codec") is { Length: > 0 } ? Lower(s, "codec") : Lower(s, "format"))) return null;
        return new PlexFoundSubtitles(id, Str(s, "title") ?? Str(s, "displayTitle") ?? "Subtitles",
            Join(Flag(s, "perfectMatch") ? "Made for this file" : null, Str(s, "providerTitle"), Notes(Flag(s, "hearingImpaired"), Flag(s, "forced"))));
    }

    private static bool IsText(string codec) => codec is "srt" or "subrip" or "ass" or "ssa" or "vtt" or "webvtt";

    private static bool Flag(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || Str(e, name) == "1");

    internal static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            }
            : null;

    /// <summary>Plex sends ids as strings in some places and numbers in others.</summary>
    internal static long? Long(JsonElement e, string name) =>
        long.TryParse(Str(e, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    internal static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    private static string Lower(JsonElement e, string name) => Str(e, name)?.ToLowerInvariant() ?? "";

    // Only artwork stored on the Plex server itself; never an outside URL.
    private static string? Image(JsonElement e, string name) =>
        Str(e, name) is { } s && s.StartsWith("/library/", StringComparison.Ordinal) ? s : null;
}
