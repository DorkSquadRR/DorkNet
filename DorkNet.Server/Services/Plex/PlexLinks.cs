using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DorkNet.Server.Services.Plex;

/// <summary>
/// The value the panel puts in a Remote Video Player's "Video Url":
/// <c>plex/{ratingKey}-{expiry}-{signature}.mp4</c>.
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

    private const string Prefix = "plex/";
    private const string Suffix = ".mp4";
    private const int SignatureBytes = 10;
    private static readonly byte[] Info = Encoding.UTF8.GetBytes("DorkNet.PlexLinks.v1");

    private readonly byte[] _key;
    private readonly TimeProvider _time;

    public PlexLinks(IConfiguration config, TimeProvider time)
    {
        var secret = AuthService.ConfiguredSecret(config);
        if (string.IsNullOrEmpty(secret))
            throw new InvalidOperationException("The server secret is required to sign Plex links.");
        _key = HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret), 32, salt: null, info: Info);
        _time = time;
    }

    /// <summary>The "Video Url" value for a title.</summary>
    public string Create(long ratingKey)
    {
        var expires = _time.GetUtcNow().Add(Lifetime).ToUnixTimeSeconds();
        return $"{Prefix}{ratingKey.ToString(CultureInfo.InvariantCulture)}-{expires.ToString(CultureInfo.InvariantCulture)}-{Sign(ratingKey, expires)}{Suffix}";
    }

    /// <summary>The title a "Video Url" value plays, or null when it isn't a
    /// link this server signed. Expired links still name their title when
    /// <paramref name="allowExpired"/> is set (for display only).</summary>
    public long? Read(string? videoUrl, bool allowExpired = false)
    {
        if (videoUrl is null || !videoUrl.StartsWith(Prefix, StringComparison.Ordinal)
            || !videoUrl.EndsWith(Suffix, StringComparison.Ordinal)
            || videoUrl.Length <= Prefix.Length + Suffix.Length)
            return null;
        var parts = videoUrl[Prefix.Length..^Suffix.Length].Split('-');
        if (parts.Length != 3
            || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ratingKey)
            || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var expires))
            return null;
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(parts[2]), Encoding.UTF8.GetBytes(Sign(ratingKey, expires))))
            return null;
        if (!allowExpired && expires <= _time.GetUtcNow().ToUnixTimeSeconds()) return null;
        return ratingKey;
    }

    private string Sign(long ratingKey, long expires) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(_key,
            Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{ratingKey}:{expires}")))
            .AsSpan(0, SignatureBytes));
}
