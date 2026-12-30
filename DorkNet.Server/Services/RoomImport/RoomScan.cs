using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Google.Protobuf;

namespace DorkNet.Server.Services.RoomImport;

/// <summary>Reads one room of the archive into its <see cref="ArchivedRoom"/>.</summary>
public static partial class RoomScan
{
    public const string StudioFile = "room.json";
    public const string ExportFile = "RoomDetails.json";

    /// <summary>What a bundle without a version in its name was baked for.</summary>
    private const int Untagged = 5;

    // A save is a few megabytes; more is not one.
    private const long LargestBlob = 300_000_000;
    private const long LargestJson = 20_000_000;

    private static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>Null when the folder isn't a room after all.</summary>
    public static async Task<ArchivedRoom?> ReadAsync(
        RoomFiles files, string path, string? inZip, string stamp, CancellationToken ct)
    {
        var studio = files.Sizes.ContainsKey(StudioFile);
        var room = new ArchivedRoom
        {
            Id = ArchivedRoom.IdOf(path, inZip), Path = path, InZip = inZip, Stamp = stamp,
            Format = studio ? ArchivedRoom.Studio : ArchivedRoom.Export,
            Files = files.Sizes.Count, Bytes = files.Sizes.Values.Sum(),
        };
        JsonDocument details;
        try { details = await JsonAsync(files, studio ? StudioFile : ExportFile, ct); }
        catch (Exception e) when (Unreadable(e))
        {
            return room with { Name = FromFolder(room.FolderName).Name, Problem = "Its details file can't be read." };
        }

        using (details)
        {
            var d = details.RootElement;
            if (d.ValueKind != JsonValueKind.Object) return null;
            var listed = Items(d, "SubRooms").Where(s => s.ValueKind == JsonValueKind.Object).ToList();
            var subRooms = studio
                ? await StudioSubRoomsAsync(files, listed, ct)
                : await ExportSubRoomsAsync(files, ct);
            if (subRooms.Count == 0) return null;
            var name = Text(d, "Name");
            return Assess(room with
            {
                RoomId = Text(d, "RoomId") ?? FromFolder(room.FolderName).Id ?? string.Empty,
                Name = string.IsNullOrWhiteSpace(name) ? FromFolder(room.FolderName).Name : name.Trim(),
                Description = Text(d, "Description")?.Trim() ?? string.Empty,
                CreatorId = Text(d, "CreatorAccountId"),
                Tags = Items(d, "Tags").Select(t => Text(t, "Tag")).OfType<string>().Where(t => t.Length > 0).Distinct().ToList(),
                CreatedAt = Date(d, "CreatedAt"),
                LastSavedAt = subRooms.Max(s => s.SavedAt) ?? Date(d, "ModifiedAt"),
                Picture = PictureOf(files, Text(d, "ImageName")),
                SubRooms = subRooms,
            });
        }
    }

    /// <summary>Works out <see cref="ArchivedRoom.Needs"/> from the sub-rooms.</summary>
    public static ArchivedRoom Assess(ArchivedRoom room)
    {
        var needs = new List<string>();
        void When(string need, Func<ArchivedSubRoom, bool> test) { if (room.SubRooms.Any(test)) needs.Add(need); }
        When(Need.Circuits, s => s.CircuitsVersion > RoomBlobVersions.ClientCircuits);
        When(Need.Objects, s => s.ObjectsVersion > RoomBlobVersions.ClientObjects);
        When(Need.Scenery, s => s.Scenery?.Version is { } v && v != StudioBundles.ClientVersion);
        When(Need.SceneryMissing, s => s.Scenery is { Version: null });
        When(Need.BaseScene, s => BaseScenes.ForClient(s.BaseScene) != s.BaseScene);
        When(Need.SaveDamaged, s => s.Problem is not null);
        // Nothing would be left to import.
        var problem = room.Problem ?? (room.SubRooms.Count > 0 && room.SubRooms.All(s => s.Problem is not null) ? room.SubRooms[0].Problem : null);
        return room with { Needs = needs, Problem = problem };
    }

    private static async Task<List<ArchivedSubRoom>> StudioSubRoomsAsync(RoomFiles files, List<JsonElement> listed, CancellationToken ct)
    {
        var found = new List<ArchivedSubRoom>();
        var byFolder = files.Sizes.Keys
            .Select(n => (Name: n, Parts: n.Split('/')))
            .Where(n => n.Parts.Length == 3 && n.Parts[1].Equals("saves", StringComparison.OrdinalIgnoreCase))
            .GroupBy(n => n.Parts[0], n => n.Parts[2], StringComparer.OrdinalIgnoreCase);
        foreach (var folder in byFolder)
        {
            var saves = folder.Select(f => SaveFile().Match(f)).Where(m => m.Success)
                .Select(m => long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Distinct().ToList();
            if (saves.Count == 0) continue;
            var latest = saves.Max();
            var (name, id) = FromFolder(folder.Key);
            var details = listed.FirstOrDefault(s => (id is not null && Text(s, "SubRoomId") == id)
                || string.Equals(Text(s, "Name"), name, StringComparison.OrdinalIgnoreCase));
            var scenery = new SortedDictionary<long, int[]>(folder.Select(SceneryFile).OfType<StudioBundleInfo>()
                .Where(b => b.Target == StudioBundles.WindowsTarget)
                .GroupBy(b => b.SaveId)
                .ToDictionary(g => g.Key, g => g.Select(b => b.Version).Distinct().Order().ToArray()));
            var sub = new ArchivedSubRoom
            {
                Name = Text(details, "Name") ?? name, SubRoomId = id ?? Text(details, "SubRoomId") ?? string.Empty,
                Folder = folder.Key, Saves = saves.Count, LatestSave = latest,
                BaseScene = Text(details, "UnitySceneId"),
                SceneryFiles = scenery.Count > 0 ? scenery : null,
            };
            var place = $"{folder.Key}/saves/{latest}";
            if (files.Sizes.ContainsKey(place + ".json"))
            {
                try
                {
                    using var side = await JsonAsync(files, place + ".json", ct);
                    sub = sub with { SavedAt = Date(side.RootElement, "CreatedAt"), Scenery = SceneryOf(side.RootElement) };
                }
                catch (Exception e) when (Unreadable(e)) { /* the save itself is what counts */ }
            }
            found.Add(await WithVersionsAsync(files, place + "__data.room", sub, ct));
        }
        var order = listed.Select(s => Text(s, "SubRoomId")).ToList();
        return found.OrderBy(s => order.IndexOf(s.SubRoomId) is >= 0 and var i ? i : int.MaxValue).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static async Task<List<ArchivedSubRoom>> ExportSubRoomsAsync(RoomFiles files, CancellationToken ct)
    {
        var found = new List<ArchivedSubRoom>();
        foreach (var manifest in files.Sizes.Keys.Where(n => ExportSubRoom().IsMatch(n)).Order(StringComparer.OrdinalIgnoreCase))
        {
            var folder = manifest[..manifest.LastIndexOf('/')];
            var sub = new ArchivedSubRoom { Name = folder.Split('/')[^1], Folder = folder };
            try
            {
                using var json = await JsonAsync(files, manifest, ct);
                var s = json.RootElement;
                var save = s.TryGetProperty("CurrentSave", out var current) && current.ValueKind == JsonValueKind.Object ? current : default;
                sub = sub with
                {
                    Name = Text(s, "Name") ?? sub.Name, SubRoomId = Text(s, "SubRoomId") ?? string.Empty,
                    BaseScene = Text(s, "UnitySceneId"), SavedAt = Date(save, "CreatedAt"), Scenery = SceneryOf(save),
                    LatestSave = long.TryParse(Text(save, "SubRoomDataSaveId"), CultureInfo.InvariantCulture, out var id) ? id : null,
                    Saves = files.Sizes.Keys.Count(n => n.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".room", StringComparison.OrdinalIgnoreCase)),
                };
                var blob = $"{folder}/{Text(save, "DataBlob")}";
                if (!files.Sizes.ContainsKey(blob)) continue;
                found.Add(await WithVersionsAsync(files, blob, sub, ct));
            }
            catch (Exception e) when (Unreadable(e)) { found.Add(sub with { Problem = "Its details file can't be read." }); }
        }
        return found;
    }

    private static async Task<ArchivedSubRoom> WithVersionsAsync(RoomFiles files, string blob, ArchivedSubRoom sub, CancellationToken ct)
    {
        try
        {
            if (files.Sizes[blob] is 0 or > LargestBlob) return sub with { Problem = "Its latest save is empty or damaged." };
            var versions = RoomBlobVersions.Read(await files.ReadAsync(blob, ct));
            return sub with { RoomVersion = versions.Room, CircuitsVersion = versions.Circuits, ObjectsVersion = versions.Objects };
        }
        catch (Exception e) when (e is InvalidProtocolBufferException or InvalidDataException)
        {
            return sub with { Problem = "Its latest save is empty or damaged." };
        }
    }

    /// <summary>The scenery file's save, platform and Unity version; null for any other file.</summary>
    public static StudioBundleInfo? SceneryFile(string name) =>
        StudioBundles.Parse(name) is { } b ? b.Version == 0 ? b with { Version = Untagged } : b : null;

    /// <summary>Another part of a save's Windows scenery, and its Unity version.</summary>
    public static (long Save, int Version)? SceneryPart(string name) =>
        SidePart().Match(name) is { Success: true } m
            ? (long.Parse(m.Groups["save"].Value, CultureInfo.InvariantCulture),
               m.Groups["version"].Success ? int.Parse(m.Groups["version"].Value, CultureInfo.InvariantCulture) : Untagged)
            : null;

    private static ArchivedScenery? SceneryOf(JsonElement save) =>
        Text(save, "UnityAssetId") is { Length: > 0 } id ? new ArchivedScenery { AssetId = id } : null;

    private static string? PictureOf(RoomFiles files, string? image)
    {
        var pictures = files.Sizes.Keys.Where(n => PictureFile().IsMatch(n)).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var stem = System.IO.Path.GetFileNameWithoutExtension(image);
        return pictures.FirstOrDefault(p => !string.IsNullOrEmpty(stem) && System.IO.Path.GetFileNameWithoutExtension(p).Equals(stem, StringComparison.OrdinalIgnoreCase))
            ?? pictures.FirstOrDefault(p => p.StartsWith("photos/main.", StringComparison.OrdinalIgnoreCase))
            ?? pictures.FirstOrDefault(p => p.StartsWith("RoomImage.", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<JsonDocument> JsonAsync(RoomFiles files, string name, CancellationToken ct)
    {
        if (files.Sizes[name] > LargestJson) throw new InvalidDataException(name);
        using var bytes = new MemoryStream(await files.ReadAsync(name, ct));
        return await JsonDocument.ParseAsync(bytes, Lenient, ct);
    }

    private static bool Unreadable(Exception e) => e is JsonException or InvalidDataException or InvalidOperationException;

    /// <summary>"Name__123" is the name and number rec.net gave it.</summary>
    private static (string Name, string? Id) FromFolder(string folder)
    {
        var at = folder.LastIndexOf("__", StringComparison.Ordinal);
        return at > 0 && long.TryParse(folder[(at + 2)..], CultureInfo.InvariantCulture, out _) ? (folder[..at], folder[(at + 2)..]) : (folder, null);
    }

    // Numbers past 2^53 are written as text, smaller ones as numbers.
    private static string? Text(JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null } : null;

    private static DateTime? Date(JsonElement from, string name) =>
        DateTime.TryParse(Text(from, name), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    private static IEnumerable<JsonElement> Items(JsonElement from, string name) =>
        from.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    [GeneratedRegex(@"^(\d{1,18})__data\.room$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SaveFile();

    [GeneratedRegex(@"^(?<save>\d{1,18})__(?:sub|ref|refid_)\w*_t0(?:_v(?<version>\d{1,4}))?\.assetbundle$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SidePart();

    [GeneratedRegex(@"^SubRooms/[^/]+/Subroom\.json$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExportSubRoom();

    [GeneratedRegex(@"^(photos/[^/]+|[^/]+)\.(jpg|jpeg|png|webp)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PictureFile();
}
