using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DorkNet.Server.Services.Plex;

/// <summary>What a link opens.</summary>
/// <param name="Kbps">Converted to this bitrate for everyone; 0 is the usual:
/// the file as it is where the viewer can play it.</param>
/// <param name="Video">For a YouTube video its id, and Title is the same as a
/// number; null for a Plex title.</param>
public readonly record struct PlexLink(long Title, int Kbps, long Expires, string? Video = null);

/// <summary>
/// The value a pick puts in a Remote Video Player's "Video Url":
/// <c>plex/{ratingKey}-{expiry}-{signature}.mp4</c>, or
/// <c>plex/{ratingKey}-{kbps}-{expiry}-{signature}.mp4</c> when the room
/// picked a quality. A YouTube video is
/// <c>youtube/{id}-{expiry}-{signature}.mp4</c>: this server never has the
/// video, each viewer's mod gets it from YouTube by its id.
///
/// The 2023 client refuses absolute URLs there and turns anything else into
/// <c>{cdn}/video/{value}</c>, then hands that to Unity's VideoPlayer, which
/// sends no Authorization header. So the link itself has to carry the
/// permission: only the server can sign one, it opens a single title, and it
/// stops working after <see cref="Lifetime"/>. Everyone in the room gets the
/// same link through the player's synced value.
/// </summary>
public sealed class PlexLinks
{
    /// <summary>Long enough for a film with pauses (the video player keeps
    /// sending range requests while it plays), short enough that a copied
    /// link is no lasting way into the library.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    private const string Prefix = "plex/", VideoPrefix = "youtube/";
    private const string Suffix = ".mp4";
    private const int SignatureBytes = 10;
    private static readonly byte[] Info = Encoding.UTF8.GetBytes("DorkNet.PlexLinks.v1");

    private readonly byte[] _key;
    private readonly TimeProvider _time;
    private readonly PlexConnections? _connections;

    public PlexLinks(IConfiguration config, TimeProvider time, PlexConnections? connections = null)
    {
        var secret = AuthService.ConfiguredSecret(config);
        if (string.IsNullOrEmpty(secret))
            throw new InvalidOperationException("The server secret is required to sign Plex links.");
        _key = HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret), 32, salt: null, info: Info);
        (_time, _connections) = (time, connections);
    }

    /// <summary>The "Video Url" value for a title.</summary>
    public string Create(long ratingKey, int kbps = 0) =>
        Create(new PlexLink(ratingKey, kbps, _time.GetUtcNow().Add(Lifetime).ToUnixTimeSeconds()));

    public string Create(PlexLink link) => (link.Video is null ? Prefix : VideoPrefix) + Signed(link) + Suffix;

    /// <summary>The same for a YouTube video; null when that is no id.</summary>
    public string? CreateVideo(string? id) => YouTubeId.Number(id) is long number
        ? Create(new PlexLink(number, 0, _time.GetUtcNow().Add(Lifetime).ToUnixTimeSeconds(), id)) : null;

    /// <summary>The title a "Video Url" value plays, or null when it isn't a
    /// link this server signed. Expired links still name their title when
    /// <paramref name="allowExpired"/> is set (for display only).</summary>
    public long? Read(string? videoUrl, bool allowExpired = false) => Open(videoUrl, allowExpired)?.Title;

    /// <summary>Like <see cref="Read"/>, with everything the link says.</summary>
    public PlexLink? Open(string? videoUrl, bool allowExpired = false)
    {
        var prefix = videoUrl?.StartsWith(VideoPrefix, StringComparison.Ordinal) == true ? VideoPrefix : Prefix;
        if (videoUrl is null || !videoUrl.StartsWith(prefix, StringComparison.Ordinal)
            || !videoUrl.EndsWith(Suffix, StringComparison.Ordinal)
            || videoUrl.Length <= prefix.Length + Suffix.Length)
            return null;
        var given = videoUrl[prefix.Length..^Suffix.Length];
        if ((prefix == Prefix ? Title(given) : Video(given)) is not var (link, expires)) return null;
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(Signed(link))))
            return null;
        if (!allowExpired && expires <= _time.GetUtcNow().ToUnixTimeSeconds()) return null;
        return link;
    }

    private static (PlexLink Link, long Expires)? Title(string given)
    {
        var parts = given.Split('-');
        var kbps = 0;
        return parts.Length is 3 or 4
               && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ratingKey)
               && (parts.Length == 3 || int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out kbps))
               && long.TryParse(parts[^2], NumberStyles.None, CultureInfo.InvariantCulture, out var expires)
            ? (new PlexLink(ratingKey, kbps, expires), expires) : null;
    }

    /// <summary>An id can have a "-" of its own.</summary>
    private static (PlexLink Link, long Expires)? Video(string given) =>
        given.Length > YouTubeId.Length && YouTubeId.Number(given[..YouTubeId.Length]) is long number
        && given[YouTubeId.Length..].Split('-') is ["", var until, _]
        && long.TryParse(until, NumberStyles.None, CultureInfo.InvariantCulture, out var expires)
            ? (new PlexLink(number, 0, expires, given[..YouTubeId.Length]), expires) : null;

    private string Signed(PlexLink link)
    {
        if (link.Video is { } video) return string.Create(CultureInfo.InvariantCulture, $"{video}-{link.Expires}-{Signature($"youtube:{video}:{link.Expires}")}");
        var quality = link.Kbps == 0 ? "" : link.Kbps.ToString(CultureInfo.InvariantCulture);
        var text = string.Create(CultureInfo.InvariantCulture, $"{link.Title}:{link.Expires}") + (quality.Length > 0 ? ":" + quality : "");
        // Another server has another title by that number.
        if (_connections?.Current is { Library.Length: > 0 } server) text += "@" + server.Library;
        return string.Create(CultureInfo.InvariantCulture, $"{link.Title}-{(quality.Length > 0 ? quality + "-" : "")}{link.Expires}-{Signature(text)}");
    }

    private string Signature(string text) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(text)).AsSpan(0, SignatureBytes));
}
