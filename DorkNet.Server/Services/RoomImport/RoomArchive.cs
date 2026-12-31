using System.IO.Compression;
using System.Text.Json;

namespace DorkNet.Server.Services.RoomImport;

/// <summary>The archive as the admin site sees it: the saved list, and rooms
/// taken out of it.</summary>
public sealed class RoomArchive(RoomArchiveSettings settings, IObjectStorage storage, ILogger<RoomArchive> log)
{
    // Not under blob/, image/ or a save folder: no game or website address leads here.
    private const string ListKey = "room-archive/rooms.json";
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(30);
    private readonly SemaphoreSlim _reading = new(1, 1);
    private ArchiveIndex? _index;
    private DateTime _readAt;

    public RoomArchiveSettings Settings => settings;

    /// <summary>Connects. Throws <see cref="ArchiveException"/> with the reason when it can't.</summary>
    public IArchiveSource Open() =>
        settings.Missing() is { } missing ? throw new ArchiveException(missing)
        : settings.Folder is { } folder ? new FolderSource(folder) : new SftpSource(settings);

    /// <summary>The last list, or null before the first scan.</summary>
    public async Task<ArchiveIndex?> IndexAsync(CancellationToken ct)
    {
        // Another server may have made a newer one.
        if (_index is not null && DateTime.UtcNow - _readAt < Fresh) return _index;
        await _reading.WaitAsync(ct);
        try
        {
            if (_index is not null && DateTime.UtcNow - _readAt < Fresh) return _index;
            if (await storage.GetAsync(Buckets.Content, ListKey, ct) is { Length: > 0 } bytes)
            {
                try
                {
                    var read = JsonSerializer.Deserialize<ArchiveIndex>(bytes, ArchiveIndex.Json);
                    _index = read is { Format: ArchiveIndex.CurrentFormat } ? read : null;
                }
                catch (JsonException e) { log.LogError(e, "[room-archive] the saved list is damaged; scan again"); }
            }
            _readAt = DateTime.UtcNow;
            return _index;
        }
        finally { _reading.Release(); }
    }

    public async Task SaveAsync(ArchiveIndex index, CancellationToken ct)
    {
        await storage.PutAsync(Buckets.Content, ListKey, JsonSerializer.SerializeToUtf8Bytes(index, ArchiveIndex.Json), "application/json", ct);
        // A read that began before this would put the old list back.
        await _reading.WaitAsync(CancellationToken.None);
        try
        {
            _index = index;
            _readAt = DateTime.UtcNow;
        }
        finally { _reading.Release(); }
    }
}

/// <summary>Opens the files of rooms from one source and keeps the zips they are in open.</summary>
public sealed class RoomReader(IArchiveSource source) : IDisposable
{
    private readonly Dictionary<string, (ZipArchive Zip, Dictionary<string, ZipFiles> Rooms)> _zips = new(StringComparer.Ordinal);

    public RoomFiles Files(ArchivedRoom room, CancellationToken ct) =>
        Found<RoomFiles>(() => room.InZip is null ? FolderFiles.List(source, room.Path, ct).Files : Zipped(room));

    /// <summary>One file, without listing the whole room first. Null when it isn't there.</summary>
    public Stream? Open(ArchivedRoom room, string name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Found<Stream?>(() => room.InZip is null ? source.OpenRead(ArchivePath.Join(room.Path, name))
            : Zipped(room) is var files && files.Sizes.ContainsKey(name) ? files.Open(name) : null);
    }

    private ZipFiles Zipped(ArchivedRoom room)
    {
        if (!_zips.TryGetValue(room.Path, out var open))
        {
            // A damaged zip must not keep its file open.
            var stream = source.OpenRead(room.Path);
            ZipArchive? zip = null;
            try
            {
                zip = new ZipArchive(stream, ZipArchiveMode.Read);
                _zips[room.Path] = open = (zip, ZipFiles.Rooms(zip));
            }
            catch
            {
                zip?.Dispose();
                stream.Dispose();
                throw;
            }
        }
        return open.Rooms.TryGetValue(room.InZip!, out var files) ? files
            : throw new ArchiveException("The room isn't in that zip any more. Update the list.");
    }

    private static T Found<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception e) when (e is Renci.SshNet.Common.SftpPathNotFoundException or DirectoryNotFoundException or FileNotFoundException)
        {
            throw new ArchiveException("The room isn't in the archive any more. Update the list.", e);
        }
    }

    /// <summary>An open zip holds a connection and a few megabytes.</summary>
    public void CloseZips(string? except = null)
    {
        foreach (var path in _zips.Keys.Where(p => p != except).ToList())
        {
            _zips.Remove(path, out var open);
            open.Zip.Dispose();
        }
    }

    public void Dispose() => CloseZips();
}
