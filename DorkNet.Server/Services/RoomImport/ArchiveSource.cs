using Renci.SshNet;
using Renci.SshNet.Common;

namespace DorkNet.Server.Services.RoomImport;

public sealed record ArchiveItem(string Name, bool IsFolder, long Size, DateTime Modified);

/// <summary>The room archive. It can only be listed and read. Paths are
/// relative to the archive's root and use <c>/</c>. Safe to use from several
/// threads.</summary>
public interface IArchiveSource : IDisposable
{
    IReadOnlyList<ArchiveItem> List(string path);

    /// <summary>A stream that can seek, so a zip can be read in place.</summary>
    Stream OpenRead(string path);
}

/// <summary>Something about the archive that an admin can act on; the message is for them.</summary>
public sealed class ArchiveException(string message, Exception? inner = null) : Exception(message, inner);

public static class ArchivePath
{
    public static string Join(string folder, string name) => folder.Length == 0 ? name : $"{folder}/{name}";

    /// <summary>Refuses a path that could leave the root.</summary>
    public static string Checked(string path) =>
        path.StartsWith('/') || path.Contains('\\') || path.Contains('\0') || path.Split('/').Any(p => p is ".." or ".")
            ? throw new IOException("That path isn't inside the archive.") : path;
}

/// <summary>An archive in a folder of this machine, and an uploaded zip.</summary>
public sealed class FolderSource(string root) : IArchiveSource
{
    private readonly string _root = Path.GetFullPath(root);

    public IReadOnlyList<ArchiveItem> List(string path) =>
        new DirectoryInfo(Full(path)).EnumerateFileSystemInfos()
            .Where(i => i.LinkTarget is null)
            .Select(i => new ArchiveItem(i.Name, i is DirectoryInfo, (i as FileInfo)?.Length ?? 0, i.LastWriteTimeUtc))
            .ToList();

    public Stream OpenRead(string path) =>
        new FileStream(Full(path), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);

    private string Full(string path)
    {
        var full = Path.GetFullPath(Path.Join(_root, ArchivePath.Checked(path)));
        return full == _root || full.StartsWith(Path.TrimEndingDirectorySeparator(_root) + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? full : throw new IOException("That path isn't inside the archive.");
    }

    public void Dispose() { }
}

/// <summary>An archive on an SFTP server. Only lists folders and opens files for reading.</summary>
public sealed class SftpSource : IArchiveSource
{
    // One connection only gets a few megabytes a second. More are opened when
    // several files are read at once; storage providers allow about ten.
    private const int MostConnections = 5;

    private sealed class Connection
    {
        public readonly Lock Opening = new();
        public SftpClient? Client;
        public int InUse;
    }

    private readonly RoomArchiveSettings _settings;
    private readonly string _root;
    private readonly Connection[] _connections = [.. Enumerable.Range(0, MostConnections).Select(_ => new Connection())];
    private volatile bool _disposed;

    public SftpSource(RoomArchiveSettings settings)
    {
        _settings = settings;
        _root = settings.Root;
        Open(_connections[0]);
    }

    /// <summary>The connection broke, or the server stopped answering.</summary>
    public static bool IsLost(Exception e) =>
        e is SshConnectionException or SshOperationTimeoutException or ObjectDisposedException or System.Net.Sockets.SocketException;

    public IReadOnlyList<ArchiveItem> List(string path)
    {
        var connection = Take();
        try
        {
            return Try(connection, c => c.ListDirectory(Full(path))
                .Where(f => f.Name is not ("." or "..") && !f.IsSymbolicLink && (f.IsDirectory || f.IsRegularFile))
                .Select(f => new ArchiveItem(f.Name, f.IsDirectory, f.Length, f.LastWriteTimeUtc))
                .ToList());
        }
        finally { Give(connection); }
    }

    public Stream OpenRead(string path)
    {
        var connection = Take();
        try
        {
            return new BlockStream(Try(connection, c => (Stream)c.Open(Full(path), FileMode.Open, FileAccess.Read)), () => Give(connection));
        }
        catch { Give(connection); throw; }
    }

    private string Full(string path) => Under(_root, ArchivePath.Checked(path));

    public static string Under(string root, string path) => path.Length == 0
        ? root.Length == 0 ? "." : root
        : root == "/" ? "/" + path : ArchivePath.Join(root, path);

    private Connection Take()
    {
        lock (_connections)
        {
            var connection = _connections.MinBy(c => c.InUse)!;
            connection.InUse++;
            return connection;
        }
    }

    private void Give(Connection connection) { lock (_connections) connection.InUse--; }

    // A connection dropped between two requests is opened again once.
    private T Try<T>(Connection connection, Func<SftpClient, T> work)
    {
        try { return work(Open(connection)); }
        catch (Exception e) when (IsLost(e) && !_disposed) { return work(Open(connection)); }
    }

    private SftpClient Open(Connection connection)
    {
        lock (connection.Opening)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (connection.Client is { IsConnected: true } open) return open;
            connection.Client?.Dispose();
            return connection.Client = Connect(_settings);
        }
    }

    private static SftpClient Connect(RoomArchiveSettings settings)
    {
        if (settings.Missing() is { } missing) throw new ArchiveException(missing);
        var methods = new List<AuthenticationMethod>();
        if (settings.PrivateKey is { } key)
        {
            try
            {
                using var text = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(key + "\n"));
                methods.Add(new PrivateKeyAuthenticationMethod(settings.Username!, settings.Passphrase is { } phrase
                    ? new PrivateKeyFile(text, phrase) : new PrivateKeyFile(text)));
            }
            catch (Exception e) when (e is SshException or FormatException or ArgumentException)
            {
                throw new ArchiveException("The key secret isn't a private key this server can use, or its passphrase is wrong.", e);
            }
        }
        if (settings.Password is { } password)
        {
            methods.Add(new PasswordAuthenticationMethod(settings.Username!, password));
            var ask = new KeyboardInteractiveAuthenticationMethod(settings.Username!);
            ask.AuthenticationPrompt += (_, e) => { foreach (var p in e.Prompts) p.Response = password; };
            methods.Add(ask);
        }

        var client = new SftpClient(new Renci.SshNet.ConnectionInfo(settings.Host!, settings.Port, settings.Username!, [.. methods])
        {
            Timeout = TimeSpan.FromSeconds(20),
        })
        {
            OperationTimeout = TimeSpan.FromSeconds(60),
            KeepAliveInterval = TimeSpan.FromSeconds(30),
        };
        var trusted = (settings.HostKey ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Fingerprint).ToHashSet(StringComparer.Ordinal);
        string? refused = null;
        client.HostKeyReceived += (_, e) =>
        {
            e.CanTrust = trusted.Contains(Fingerprint(e.FingerPrintSHA256));
            if (!e.CanTrust) refused = $"{e.HostKeyName} SHA256:{Fingerprint(e.FingerPrintSHA256)}";
        };
        try
        {
            client.Connect();
            return client;
        }
        catch (Exception e)
        {
            client.Dispose();
            throw new ArchiveException(
                refused is not null ? trusted.Count == 0
                    ? $"RoomArchive__HostKey isn't set. The server answered with {refused}. Check that this is really your server, then set it."
                    : $"The server answered with a key that isn't the one in RoomArchive__HostKey: {refused}. Nothing was sent to it."
                : e is SshAuthenticationException ? "The archive refused the login. Check the user name and the secret."
                : e is SshPassPhraseNullOrEmptyException ? "The key secret has a passphrase, but there is no passphrase secret."
                : "The archive can't be reached. Check the host name and port.", e);
        }
    }

    private static string Fingerprint(string text) =>
        (text.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase) ? text[7..] : text).TrimEnd('=');

    public void Dispose()
    {
        _disposed = true;
        foreach (var connection in _connections)
            lock (connection.Opening) connection.Client?.Dispose();
    }
}

/// <summary>Reads a remote file in blocks of a megabyte and keeps the last few.
/// A zip is read in many small jumps, and each would be a trip to the server.</summary>
public sealed class BlockStream(Stream inner, Action? closed = null) : Stream
{
    private const int Block = 1 << 20;
    private const int Keep = 6;
    private readonly long _length = inner.Length;
    private readonly LinkedList<(long Index, byte[] Bytes)> _blocks = new();
    private long _position;
    private bool _closed;

    public override int Read(Span<byte> buffer)
    {
        if (_position >= _length || buffer.IsEmpty) return 0;
        var bytes = Get(_position / Block);
        var from = (int)(_position % Block);
        var count = Math.Min(buffer.Length, bytes.Length - from);
        bytes.AsSpan(from, count).CopyTo(buffer);
        _position += count;
        return count;
    }

    private byte[] Get(long index)
    {
        for (var node = _blocks.First; node is not null; node = node.Next)
        {
            if (node.Value.Index != index) continue;
            _blocks.Remove(node);
            _blocks.AddFirst(node);
            return node.Value.Bytes;
        }
        var bytes = new byte[Math.Min(Block, _length - index * Block)];
        if (inner.Position != index * Block) inner.Position = index * Block;
        inner.ReadExactly(bytes);
        _blocks.AddFirst((index, bytes));
        if (_blocks.Count > Keep) _blocks.RemoveLast();
        return bytes;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _position + offset,
        _ => _length + offset,
    };

    public override long Position
    {
        get => _position;
        set { ArgumentOutOfRangeException.ThrowIfNegative(value); _position = value; }
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_closed)
        {
            _closed = true;
            try { inner.Dispose(); } finally { closed?.Invoke(); }
        }
        base.Dispose(disposing);
    }
}
