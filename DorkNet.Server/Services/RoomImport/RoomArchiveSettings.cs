namespace DorkNet.Server.Services.RoomImport;

/// <summary>
/// Where the room archive is (<c>RoomArchive</c> in the configuration).
/// The login comes from files, so it can be a Docker secret: by default
/// <c>/run/secrets/room_archive_password</c> and
/// <c>/run/secrets/room_archive_key</c>. They are read when connecting, never
/// logged and never sent to the admin site.
/// </summary>
public sealed class RoomArchiveSettings(IConfiguration config)
{
    private const string Secrets = "/run/secrets/";

    public string? Host => Text("Host");
    public int Port => config.GetValue<int?>("RoomArchive:Port") ?? 22;
    public string? Username => Text("Username");

    /// <summary>The server's key fingerprint, <c>SHA256:…</c>; several with commas.</summary>
    public string? HostKey => Text("HostKey");

    /// <summary>The folder with the rooms. Nothing outside it is read. Empty is
    /// the folder the login starts in, which need not be <c>/</c>.</summary>
    public string Root
    {
        get
        {
            var root = (Text("Root") ?? string.Empty).Replace('\\', '/');
            return root.StartsWith('/') && root.Trim('/').Length == 0 ? "/" : root.TrimEnd('/');
        }
    }

    /// <summary>A folder on this machine instead of an SFTP server.</summary>
    public string? Folder => Text("Path");

    /// <summary>The room converter, such as <c>http://room-converter:8090</c>.</summary>
    public Uri? Converter =>
        Uri.TryCreate(Text("ConverterUrl"), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri : null;

    public bool Configured => Folder is not null || Host is not null;

    /// <summary>What to show as the place, without the login.</summary>
    public string? Place => Folder ?? (Host is null ? null : Root.Length > 0 ? $"{Host}, {Root}" : Host);

    /// <summary>What is missing before it can connect, in words; null when nothing is.</summary>
    public string? Missing()
    {
        if (Folder is not null) return Directory.Exists(Folder) ? null : "The archive folder doesn't exist on the server.";
        if (Host is null) return "No archive is set up.";
        if (Username is null) return "RoomArchive__Username isn't set.";
        if (Root.Split('/').Contains("..")) return "RoomArchive__Root can't contain \"..\".";
        try
        {
            return Password is null && PrivateKey is null
                ? "There is no login: the server found neither the password secret nor the key secret." : null;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return "The secret file is there, but the server isn't allowed to read it.";
        }
    }

    public string? Password => Secret("Password", "room_archive_password");
    public string? PrivateKey => Secret("PrivateKey", "room_archive_key");
    public string? Passphrase => Secret("Passphrase", "room_archive_passphrase");

    private string? Text(string name) => config[$"RoomArchive:{name}"] is { } v && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    private string? Secret(string name, string file)
    {
        var path = Text($"{name}File") ?? Secrets + file;
        if (!File.Exists(path)) return null;
        var text = File.ReadAllText(path).TrimEnd('\r', '\n');
        return text.Length > 0 ? text : null;
    }
}
