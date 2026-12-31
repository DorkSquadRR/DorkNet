using System.Collections.Concurrent;
using System.IO.Compression;

namespace DorkNet.Server.Services.RoomImport;

/// <summary>Walks an archive and makes its <see cref="ArchiveIndex"/>.</summary>
public sealed class ArchiveScanner(ILogger<ArchiveScanner> log)
{
    private const int DeepestFolder = 8;
    private const int AtOnce = 12;
    private const int ZipsAtOnce = 4;

    /// <param name="before">The last list: rooms whose files are the same are
    /// taken from it, unless it was made of another archive.</param>
    public async Task<ArchiveIndex> ScanAsync(
        IArchiveSource source, string place, ArchiveIndex? before, Action<int, string> progress, CancellationToken ct)
    {
        var known = before is { Format: ArchiveIndex.CurrentFormat } && before.Place == place
            ? before.Rooms.ToLookup(r => r.Path, StringComparer.Ordinal) : Array.Empty<ArchivedRoom>().ToLookup(r => r.Path);
        var rooms = new ConcurrentBag<ArchivedRoom>();
        var problems = new ConcurrentBag<string>();
        using var folders = new SemaphoreSlim(AtOnce);
        using var zips = new SemaphoreSlim(ZipsAtOnce);

        void Add(ArchivedRoom room)
        {
            if (ct.IsCancellationRequested) return;
            rooms.Add(room);
            progress(rooms.Count, room.Name);
        }

        async Task Guarded(string path, SemaphoreSlim gate, Func<Task<IReadOnlyList<Task>>> work)
        {
            IReadOnlyList<Task> next = [];
            await gate.WaitAsync(ct);
            try
            {
                // Listing a folder with thousands of files can take a minute and
                // can't be stopped. A stopped scan doesn't wait for the answer.
                try { next = await Task.Run(work, ct).WaitAsync(ct); }
                catch (Exception e) when (SftpSource.IsLost(e))
                {
                    log.LogInformation(e, "[room-archive] connection lost at {Path}; trying again", path);
                    next = await Task.Run(work, ct).WaitAsync(ct);
                }
            }
            // Without a connection every other room would be "missing": the
            // old list is better than that one.
            catch (Exception e) when (SftpSource.IsLost(e)) { throw new ArchiveException("The connection to the archive broke. The old list was kept; try again.", e); }
            catch (Exception e) when (e is not OperationCanceledException and not ArchiveException)
            {
                log.LogWarning(e, "[room-archive] can't read {Path}", path);
                problems.Add($"{path}: {(e is InvalidDataException ? "not a zip, or damaged" : "couldn't be read")}");
            }
            finally { gate.Release(); }
            // Outside the gate, or folders waiting for their subfolders would hold every place in it.
            await Task.WhenAll(next);
        }

        Task Folder(string path, int depth) => Guarded(path, folders, async () =>
        {
            var items = source.List(path);
            if (items.Any(i => !i.IsFolder && (i.Name.Equals(RoomScan.StudioFile, StringComparison.OrdinalIgnoreCase)
                                               || i.Name.Equals(RoomScan.ExportFile, StringComparison.OrdinalIgnoreCase))))
            {
                var (files, stamp) = FolderFiles.List(source, path, ct);
                var same = known[path].FirstOrDefault(r => r.InZip is null && r.Stamp == stamp);
                if ((same ?? await RoomScan.ReadAsync(files, path, null, stamp, ct)) is { } room) { Add(room); return []; }
            }
            // "_blobs" and the like belong to the program that made the archive.
            return items.Where(i => i.IsFolder && depth < DeepestFolder && i.Name[0] is not ('_' or '.'))
                .Select(i => Folder(ArchivePath.Join(path, i.Name), depth + 1))
                .Concat(items.Where(i => !i.IsFolder && i.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    .Select(i => Zip(ArchivePath.Join(path, i.Name), i)))
                .ToList();
        });

        Task Zip(string path, ArchiveItem item) => Guarded(path, zips, async () =>
        {
            var stamp = $"{item.Size}-{item.Modified:yyyyMMddHHmmssfffffff}";
            var same = known[path].Where(r => r.InZip is not null && r.Stamp == stamp).ToList();
            // One with a damaged room is read again, or the list would forget that.
            if (same.Count > 0 && !before!.Problems.Any(p => p.StartsWith(path + ", ", StringComparison.Ordinal))) { same.ForEach(Add); return []; }
            await using var stream = source.OpenRead(path);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            var found = new List<ArchivedRoom>();
            foreach (var (folder, files) in ZipFiles.Rooms(zip).OrderBy(r => r.Key, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (await RoomScan.ReadAsync(files, path, folder, stamp, ct) is { } room) found.Add(room);
                }
                // One room nobody expected doesn't take the others in the zip with it.
                catch (Exception e) when (e is not OperationCanceledException and not ArchiveException && !SftpSource.IsLost(e))
                {
                    log.LogWarning(e, "[room-archive] can't read {Folder} in {Path}", folder, path);
                    problems.Add($"{path}, {folder}: damaged");
                }
            }
            found.ForEach(Add);
            return [];
        });

        await Folder(string.Empty, 0);
        ct.ThrowIfCancellationRequested();
        return new ArchiveIndex
        {
            ScannedAt = DateTime.UtcNow,
            Place = place,
            Rooms = FindScenery(rooms).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Path, StringComparer.Ordinal).ToList(),
            Problems = problems.Order(StringComparer.Ordinal).ToList(),
        };
    }

    /// <summary>
    /// Finds the scenery file for each sub-room's latest save. A copy of the
    /// room elsewhere may have the file this one lacks: the save number is the
    /// same in every copy. Failing that, an older save's scenery is better than none.
    /// </summary>
    public static IEnumerable<ArchivedRoom> FindScenery(IReadOnlyCollection<ArchivedRoom> rooms)
    {
        var elsewhere = rooms
            .SelectMany(r => r.SubRooms.SelectMany(s => (s.SceneryFiles ?? []).Select(f => (Save: f.Key, Versions: f.Value, Room: r, Sub: s))))
            .GroupBy(f => f.Save)
            .ToDictionary(g => g.Key, g => g.OrderBy(f => Rank(f.Versions)).ThenBy(f => f.Room.InZip is not null).First());
        return rooms.Select(room => RoomScan.Assess(room with
        {
            SubRooms = room.SubRooms.Select(sub =>
            {
                if (sub.Scenery is null) return sub;
                var scenery = new ArchivedScenery { AssetId = sub.Scenery.AssetId };
                // The import can only add scenery to a Studio folder.
                if (room.Format != ArchivedRoom.Studio || sub.LatestSave is not { } latest) return sub with { Scenery = scenery };
                var own = sub.SceneryFiles ?? [];
                var found = elsewhere.TryGetValue(latest, out var other);
                // Its own file, unless only the other one works without converting.
                if (own.TryGetValue(latest, out var versions) && (!found || Rank(versions) <= Rank(other.Versions)))
                    scenery = scenery with { Save = latest, Version = Best(versions) };
                else if (found)
                    scenery = scenery with { Save = latest, Version = Best(other.Versions), FromRoom = other.Room.Id, FromFolder = other.Sub.Folder };
                else if (own.Keys.Where(s => s < latest).DefaultIfEmpty().Max() is > 0 and var older)
                    scenery = scenery with { Save = older, Version = Best(own[older]) };
                return sub with { Scenery = scenery };
            }).ToList(),
        }));
    }

    // This client's own version, else the latest: that is what the converter starts from.
    private static int Best(int[] versions) => versions.Contains(StudioBundles.ClientVersion) ? StudioBundles.ClientVersion : versions.Max();
    private static int Rank(int[] versions) => versions.Contains(StudioBundles.ClientVersion) ? 0 : 1;
}
