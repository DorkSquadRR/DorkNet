using System.Collections.Concurrent;
using System.IO.Compression;

namespace DorkNet.Server.Services.RoomImport;

/// <summary>
/// Zips an admin uploads. They come in pieces (a proxy in front may refuse a
/// request over 100 MB) into a folder of their own, which is then read like a
/// small archive. Kept by the server that received them and dropped after
/// <see cref="KeepFor"/> without use.
/// </summary>
public sealed class UploadedZips : IDisposable
{
    public const long LargestZip = 25_000_000_000L;
    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(6);
    private static readonly TimeSpan LookEvery = TimeSpan.FromMinutes(20);
    private readonly ConcurrentDictionary<Guid, Upload> _uploads = new();
    private readonly ILogger<UploadedZips> _log;
    private readonly Timer _cleaning;

    public UploadedZips(ILogger<UploadedZips> log)
    {
        _log = log;
        _cleaning = new Timer(_ => DropOld(), null, LookEvery, LookEvery);
    }

    public sealed class Upload
    {
        public required Guid Id { get; init; }
        public required string FileName { get; init; }
        public required long Bytes { get; init; }
        public required long AdminId { get; init; }
        /// <summary>A folder with only this zip in it.</summary>
        public required string Folder { get; init; }
        public string ZipPath => Path.Join(Folder, FileName);
        public DateTime UsedAt { get; set; } = DateTime.UtcNow;
        /// <summary>Set once the zip has been read.</summary>
        public ArchiveIndex? Index { get; set; }
        public List<UploadedInvention> Inventions { get; set; } = [];
        /// <summary>A job is working with it, so it isn't dropped.</summary>
        public bool Busy { get; set; }

        private readonly Lock _writing = new();
        private int _writers;
        private bool _closed;

        /// <summary>Before a piece is written. False once it is being read:
        /// what was read has to be what gets imported.</summary>
        public bool StartWriting()
        {
            lock (_writing)
            {
                if (Busy || Index is not null) return false;
                _writers++;
                return true;
            }
        }

        public void StopWriting() { lock (_writing) _writers--; }

        /// <summary>Marks it as busy. False while a piece is still coming in,
        /// and once it is thrown away.</summary>
        public bool StartReading() { lock (_writing) return _writers == 0 && !_closed && (Busy = true); }

        /// <summary>Before it is thrown away. False while a job works with it.</summary>
        public bool Close() { lock (_writing) return !Busy && (_closed = true); }
    }

    /// <summary>An invention that isn't part of a room in the zip.</summary>
    public sealed record UploadedInvention(string Folder, string Name);

    public Upload Start(string fileName, long bytes, long adminId)
    {
        var id = Guid.NewGuid();
        var name = Path.GetFileName(fileName.Replace('\\', '/'));
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || name.Length > 200) name = "upload.zip";
        var folder = Path.Join(Path.GetTempPath(), $"dorknet-upload-{id:N}");
        Directory.CreateDirectory(folder);
        var upload = new Upload { Id = id, FileName = name, Bytes = bytes, AdminId = adminId, Folder = folder };
        using (var file = File.Create(upload.ZipPath)) file.SetLength(bytes);
        return _uploads[id] = upload;
    }

    /// <summary>Null when it is gone or another admin's.</summary>
    public Upload? Find(Guid id, long adminId)
    {
        if (!_uploads.TryGetValue(id, out var upload) || upload.AdminId != adminId) return null;
        upload.UsedAt = DateTime.UtcNow;
        return upload;
    }

    public static List<UploadedInvention> InventionsIn(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        return zip.Entries.Select(e => ZipFiles.Normal(e.FullName))
            .Where(n => n.StartsWith("Inventions/", StringComparison.OrdinalIgnoreCase) && n.EndsWith("/Invention.json", StringComparison.OrdinalIgnoreCase))
            .Select(n => n[..^"/Invention.json".Length])
            .Select(f => new UploadedInvention(f, f.Split('/')[^1]))
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Throws it away, unless a job is working with it.</summary>
    public void DropUnused(Upload upload) { if (upload.Close()) Drop(upload.Id); }

    private void Drop(Guid id)
    {
        if (!_uploads.TryRemove(id, out var upload)) return;
        try { Directory.Delete(upload.Folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log.LogWarning(e, "[room-import] can't delete {Folder}", upload.Folder); }
    }

    private void DropOld()
    {
        foreach (var u in _uploads.Values)
            if (DateTime.UtcNow - u.UsedAt > KeepFor) DropUnused(u);
    }

    public void Dispose()
    {
        _cleaning.Dispose();
        foreach (var id in _uploads.Keys) Drop(id);
    }
}
