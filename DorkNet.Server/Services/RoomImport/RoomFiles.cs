using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace DorkNet.Server.Services.RoomImport;

/// <summary>The files of one room, in a folder or in a zip. Names are relative
/// to the room's folder.</summary>
public abstract class RoomFiles
{
    public abstract IReadOnlyDictionary<string, long> Sizes { get; }
    public abstract Stream Open(string name);

    public async Task<byte[]> ReadAsync(string name, CancellationToken ct)
    {
        await using var stream = Open(name);
        using var buffer = new MemoryStream((int)Math.Min(Sizes[name], int.MaxValue / 2));
        await stream.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }
}

/// <param name="names">Every name as it is written in the folder: the server
/// may tell <c>Saves</c> and <c>saves</c> apart.</param>
public sealed class FolderFiles(
    IArchiveSource source, string folder, IReadOnlyDictionary<string, long> sizes, IReadOnlyDictionary<string, string> names) : RoomFiles
{
    public override IReadOnlyDictionary<string, long> Sizes => sizes;
    public override Stream Open(string name) => source.OpenRead(ArchivePath.Join(folder, names.GetValueOrDefault(name, name)));

    /// <summary>Lists the folder with everything below it. The stamp changes
    /// when a file is added, removed, renamed or written.</summary>
    public static (FolderFiles Files, string Stamp) List(IArchiveSource source, string folder, CancellationToken ct)
    {
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var stamp = new SortedSet<string>(StringComparer.Ordinal);
        void Walk(string below, int depth)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var item in source.List(ArchivePath.Join(folder, below).TrimEnd('/')))
            {
                var name = ArchivePath.Join(below, item.Name);
                if (item.IsFolder) { if (depth < 6) Walk(name, depth + 1); continue; }
                sizes[name] = item.Size;
                names[name] = name;
                stamp.Add($"{name}|{item.Size}|{item.Modified.Ticks}");
            }
        }
        Walk(string.Empty, 0);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', stamp)));
        return (new FolderFiles(source, folder, sizes, names), Convert.ToHexStringLower(hash)[..32]);
    }
}

public sealed class ZipFiles : RoomFiles
{
    private readonly Dictionary<string, ZipArchiveEntry> _entries;

    private ZipFiles(Dictionary<string, ZipArchiveEntry> entries)
    {
        _entries = entries;
        Sizes = entries.ToDictionary(e => e.Key, e => e.Value.Length, StringComparer.OrdinalIgnoreCase);
    }

    public override IReadOnlyDictionary<string, long> Sizes { get; }
    public override Stream Open(string name) => _entries[name].Open();

    public static string Normal(string name) => name.Replace('\\', '/').TrimStart('/');

    /// <summary>The rooms in a zip, by the folder they are in ("" is the zip itself).</summary>
    public static Dictionary<string, ZipFiles> Rooms(ZipArchive zip)
    {
        var all = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
            if (!entry.FullName.EndsWith('/') && !entry.FullName.EndsWith('\\')) all[Normal(entry.FullName)] = entry;
        var roots = all.Keys
            .Where(n => n.Split('/')[^1] is var file
                && (file.Equals(RoomScan.StudioFile, StringComparison.OrdinalIgnoreCase) || file.Equals(RoomScan.ExportFile, StringComparison.OrdinalIgnoreCase)))
            .Select(FolderOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = roots.ToDictionary(r => r, _ => new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        foreach (var (name, entry) in all)
        {
            // The nearest room above the file owns it.
            for (var at = FolderOf(name); ; at = FolderOf(at))
            {
                if (found.TryGetValue(at, out var room)) { room[at.Length == 0 ? name : name[(at.Length + 1)..]] = entry; break; }
                if (at.Length == 0) break;
            }
        }
        return found.ToDictionary(f => f.Key, f => new ZipFiles(f.Value), StringComparer.OrdinalIgnoreCase);
    }

    private static string FolderOf(string name) => name.LastIndexOf('/') is var slash and >= 0 ? name[..slash] : string.Empty;
}
