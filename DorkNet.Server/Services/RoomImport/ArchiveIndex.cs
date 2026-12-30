using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DorkNet.Server.Services.RoomImport;

/// <summary>
/// The list of every room in an archive: what it is and what has to happen
/// before the 2023 client can open it. Saved as JSON; the format is written
/// down in <c>docs/room-archive.md</c>.
/// </summary>
public sealed record ArchiveIndex
{
    public const int CurrentFormat = 1;

    public int Format { get; init; } = CurrentFormat;
    public DateTime ScannedAt { get; init; }
    public string Place { get; init; } = string.Empty;
    public List<ArchivedRoom> Rooms { get; init; } = [];
    /// <summary>Folders and zips that couldn't be read, with the reason.</summary>
    public List<string> Problems { get; init; } = [];

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };
}

public sealed record ArchivedRoom
{
    public const string Studio = "studio";
    public const string Export = "export";

    /// <summary>Made from the place, so it stays the same between scans.</summary>
    public string Id { get; init; } = string.Empty;
    /// <summary>The room's folder, or the zip it is in.</summary>
    public string Path { get; init; } = string.Empty;
    /// <summary>The room's folder inside that zip.</summary>
    public string? InZip { get; init; }
    /// <summary><see cref="Studio"/> (<c>room.json</c>) or <see cref="Export"/> (<c>RoomDetails.json</c>).</summary>
    public string Format { get; init; } = Studio;

    /// <summary>The number it had on rec.net. Text: they go past what JavaScript can count to.</summary>
    public string RoomId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string? CreatorId { get; init; }
    public List<string> Tags { get; init; } = [];
    public DateTime? CreatedAt { get; init; }
    public DateTime? LastSavedAt { get; init; }
    public string? Picture { get; init; }
    public int Files { get; init; }
    public long Bytes { get; init; }

    /// <summary>See <see cref="Need"/>.</summary>
    public List<string> Needs { get; init; } = [];
    public List<ArchivedSubRoom> SubRooms { get; init; } = [];
    public string? Problem { get; init; }

    /// <summary>Changes when a file does, so a second scan only reads what is new.</summary>
    public string Stamp { get; init; } = string.Empty;

    [JsonIgnore] public bool NeedsConverter => Needs.Any(Need.ForConverter);

    /// <summary>The name of the folder itself, inside or outside a zip.</summary>
    [JsonIgnore] public string FolderName => InZip switch
    {
        null => Path.Split('/')[^1],
        "" => System.IO.Path.GetFileNameWithoutExtension(Path.Split('/')[^1]),
        _ => InZip.Split('/')[^1],
    };

    public static string IdOf(string path, string? inZip) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{path}\n{inZip}")))[..16];
}

/// <summary>What a room needs before the 2023.03.21 client can open it.</summary>
public static class Need
{
    /// <summary>Circuits newer than the client: it refuses the whole room.</summary>
    public const string Circuits = "circuits";
    /// <summary>Places and shapes are saved in the later way, which the client ignores.</summary>
    public const string Objects = "objects";
    /// <summary>The Studio scenery was baked for a later Unity.</summary>
    public const string Scenery = "scenery";
    /// <summary>The Studio scenery isn't in the archive; the room opens without it.</summary>
    public const string SceneryMissing = "sceneryMissing";
    /// <summary>A base scene the client doesn't have; the import uses the Maker Room.</summary>
    public const string BaseScene = "baseScene";
    /// <summary>A sub-room's latest save is empty or damaged; it is left out.</summary>
    public const string SaveDamaged = "saveDamaged";

    public static bool ForConverter(string need) => need is Circuits or Objects or Scenery;
}

public sealed record ArchivedSubRoom
{
    public string Name { get; init; } = string.Empty;
    public string SubRoomId { get; init; } = string.Empty;
    public string Folder { get; init; } = string.Empty;
    public int Saves { get; init; }
    public long? LatestSave { get; init; }
    public DateTime? SavedAt { get; init; }
    public string? BaseScene { get; init; }
    /// <summary>Format versions of the latest save. The client knows 16, 26 and 2.</summary>
    public int RoomVersion { get; init; }
    public int CircuitsVersion { get; init; }
    public int ObjectsVersion { get; init; }
    public ArchivedScenery? Scenery { get; init; }
    /// <summary>Windows scenery files by save number: the Unity versions they
    /// were baked for (1 is this client's).</summary>
    public SortedDictionary<long, int[]>? SceneryFiles { get; init; }
    public string? Problem { get; init; }
}

/// <summary>Where the scenery of a sub-room's latest save comes from.</summary>
public sealed record ArchivedScenery
{
    public string AssetId { get; init; } = string.Empty;
    /// <summary>Nothing is set below when the file is missing.</summary>
    public long? Save { get; init; }
    public int? Version { get; init; }
    /// <summary>The other room it was found in, by save number.</summary>
    public string? FromRoom { get; init; }
    public string? FromFolder { get; init; }
}
