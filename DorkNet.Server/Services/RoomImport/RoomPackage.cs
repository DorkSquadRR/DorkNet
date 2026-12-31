using System.IO.Compression;

namespace DorkNet.Server.Services.RoomImport;

/// <summary>Collects what one archived room needs into a zip that the
/// converter and <see cref="RoomImporter"/> read.</summary>
public static class RoomPackage
{
    /// <param name="other">The files of another room, for scenery this one lacks.</param>
    public static async Task WriteAsync(
        Stream target, ArchivedRoom room, RoomFiles files, Func<string, RoomFiles?> other, bool olderSaves, CancellationToken ct)
    {
        using var zip = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true);
        // A room at the top of the archive has no folder name; the import needs one.
        var root = (room.Format == ArchivedRoom.Studio ? string.Empty : "Rooms/") + (room.FolderName.Length > 0 ? room.FolderName : "room");
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        async Task Copy(RoomFiles from, string name, string to)
        {
            if (!written.Add(to)) return;
            ct.ThrowIfCancellationRequested();
            await using var read = from.Open(name);
            await using var write = await zip.CreateEntry($"{root}/{to}", CompressionLevel.NoCompression).OpenAsync(ct);
            await read.CopyToAsync(write, 1 << 20, ct);
        }

        foreach (var name in files.Sizes.Keys.Where(n => Wanted(room, n, olderSaves)).Order(StringComparer.Ordinal))
            await Copy(files, name, name);
        if (room.Format != ArchivedRoom.Studio) return;

        foreach (var sub in room.SubRooms)
        {
            if (sub.Scenery is not { Save: { } save, Version: { } version } scenery) continue;
            var (from, folder) = scenery.FromRoom is { } id ? (other(id), scenery.FromFolder!) : (files, sub.Folder);
            if (from is null) continue;
            var saves = $"{folder}/saves/";
            foreach (var name in from.Sizes.Keys.Where(n => n.StartsWith(saves, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
            {
                var file = name[saves.Length..];
                // What this client loads as it is comes along for every
                // platform; what needs converting only for Windows.
                var main = RoomScan.SceneryFile(file) is { } b && b.SaveId == save && b.Version == version
                           && (version == StudioBundles.ClientVersion || b.Target == StudioBundles.WindowsTarget);
                var part = version != StudioBundles.ClientVersion && RoomScan.SceneryPart(file) is { } p && p.Save == save;
                if (main || part) await Copy(from, name, $"{sub.Folder}/saves/{file}");
            }
        }
    }

    private static bool Wanted(ArchivedRoom room, string name, bool olderSaves)
    {
        var parts = name.Split('/');
        if (room.Format == ArchivedRoom.Export)
            return olderSaves || !(parts.Length > 3 && parts[0].Equals("SubRooms", StringComparison.OrdinalIgnoreCase) && parts[2].Equals("History", StringComparison.OrdinalIgnoreCase));
        if (parts.Length != 3 || !parts[1].Equals("saves", StringComparison.OrdinalIgnoreCase))
            return parts.Length == 1 ? name.Equals(RoomScan.StudioFile, StringComparison.OrdinalIgnoreCase) : parts[0].Equals("photos", StringComparison.OrdinalIgnoreCase);
        var sub = room.SubRooms.FirstOrDefault(s => s.Folder.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
        var file = parts[2];
        if (sub is null || file.EndsWith(".assetbundle", StringComparison.OrdinalIgnoreCase)) return false;
        return olderSaves || file.StartsWith($"{sub.LatestSave}__", StringComparison.Ordinal) || file.Equals($"{sub.LatestSave}.json", StringComparison.OrdinalIgnoreCase);
    }
}
