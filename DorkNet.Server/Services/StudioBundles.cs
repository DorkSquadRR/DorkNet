using System.Globalization;
using System.Text.RegularExpressions;

namespace DorkNet.Server.Services;

/// <summary>One baked Rec Room Studio bundle file,
/// <c>&lt;save&gt;__bundle_t&lt;target&gt;[_v&lt;version&gt;].assetbundle</c>.</summary>
public sealed record StudioBundleInfo(long SaveId, int Target, int Version, string Filename);

/// <summary>
/// Picks the Studio bundle a 2023 client can load.
///
/// <para>The version in the file name is the Unity version it was baked with:
/// 1 = 2020.3.33 (this client), 2 and 3 = 2021.3, 5 and untagged = Unity 6.
/// A client given a later one never finishes loading the room. A client given
/// an asset id without a file asks the CDN for <c>/room/</c> with no name,
/// gets a 404 and is sent back to the dorm with "Error downloading room
/// assets". So a sub-room without a loadable bundle must not name an asset at
/// all; it then opens without its Studio scenery.</para>
/// </summary>
public static partial class StudioBundles
{
    public const int ClientVersion = 1;

    /// <summary>Windows, the client's <c>unityAssetTarget=0</c>.</summary>
    public const int WindowsTarget = 0;

    /// <summary>Column size of <c>RoomScenes.StudioAssetBundleNamesCsv</c>.</summary>
    public const int MaxCsvLength = 4096;

    public static StudioBundleInfo? Parse(string fileName)
    {
        var name = Path.GetFileName(fileName);
        var match = BundleName().Match(name);
        if (!match.Success
            || !long.TryParse(match.Groups["save"].Value, CultureInfo.InvariantCulture, out var saveId)
            || !int.TryParse(match.Groups["target"].Value, CultureInfo.InvariantCulture, out var target))
            return null;
        var version = 0;
        if (match.Groups["version"].Success
            && !int.TryParse(match.Groups["version"].Value, CultureInfo.InvariantCulture, out version))
            return null;
        return new StudioBundleInfo(saveId, target, version, name);
    }

    /// <summary>The loadable bundles of one save. Dumps don't repeat a bundle
    /// for every save, so for each platform the current save falls back to the
    /// newest save that has one; an older save only gets its own.</summary>
    public static List<StudioBundleInfo> ForSave(string? namesCsv, long saveId, long? currentSaveId)
    {
        var all = (namesCsv ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(Parse)
            .OfType<StudioBundleInfo>()
            .Where(b => b.Version == ClientVersion)
            .ToList();
        var isCurrent = (currentSaveId ?? 0) == saveId;
        return all
            .GroupBy(b => b.Target)
            .Select(g => g.FirstOrDefault(b => b.SaveId == saveId)
                ?? (isCurrent ? g.MaxBy(b => b.SaveId) : null))
            .OfType<StudioBundleInfo>()
            .OrderBy(b => b.Target)
            .ToList();
    }

    /// <summary>The asset id to send for a sub-room's current save where the
    /// request does not say which platform asks (joining, sub-room lists):
    /// empty when there is no Windows bundle this client can load.</summary>
    public static string AssetId(string? assetId, string? namesCsv, long? currentSaveId)
        => ForSave(namesCsv, currentSaveId ?? 0, currentSaveId ?? 0).Any(b => b.Target == WindowsTarget)
            ? assetId ?? string.Empty : string.Empty;

    /// <summary>The names worth storing for a sub-room: loadable ones, newest
    /// save first, as many as fit the column. The newest of each platform
    /// always fits: that is the one the room opens with.</summary>
    public static string ToCsv(IEnumerable<string> names)
    {
        var all = names
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(Parse)
            .OfType<StudioBundleInfo>()
            .Where(b => b.Version == ClientVersion)
            .OrderByDescending(b => b.SaveId)
            .ThenBy(b => b.Target)
            .ToList();
        var kept = new HashSet<StudioBundleInfo>();
        var length = -1; // no comma before the first
        foreach (var bundle in all.DistinctBy(b => b.Target).Union(all))
        {
            length += bundle.Filename.Length + 1;
            if (length > MaxCsvLength) break;
            kept.Add(bundle);
        }
        return string.Join(',', all.Where(kept.Contains).Select(b => b.Filename));
    }

    [GeneratedRegex(@"^(?<save>\d+)__bundle_t(?<target>\d+)(?:_v(?<version>\d+))?\.assetbundle$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BundleName();
}
