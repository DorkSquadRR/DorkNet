using System.Text.Json;
using DorkNet.Server.Auth;
using DorkNet.Server.Data;
using DorkNet.Server.Services.RoomImport;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Controllers.Admin;

/// <summary>
/// The admin site's room import: the list of rooms in the archive or in an
/// uploaded zip, and importing them. See <c>docs/room-archive.md</c>.
/// Rooms are only named by their id from the list, so a request can't point
/// at any other file.
/// </summary>
[ApiController]
[Route("api/admin/v1/room-archive")]
[Authorize]
[AdminOnly]
public sealed class RoomArchiveController(
    RoomArchive archive, RoomArchiveJobs jobs, RoomConverter converter, UploadedZips uploads, DorkNetDbContext db) : ControllerBase
{
    private const int PageSize = 50;
    private const long LargestPicture = 20_000_000;

    private long AdminId => this.RequireCurrentPlayerId();

    [HttpGet]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var settings = archive.Settings;
        var index = settings.Configured ? await archive.IndexAsync(ct) : null;
        return Ok(new
        {
            settings.Configured,
            Problem = settings.Configured ? settings.Missing() : null,
            settings.Place,
            Converter = !converter.Configured ? "none" : await converter.AnswersAsync(ct) ? "ready" : "notAnswering",
            index?.ScannedAt,
            Rooms = index is null ? 0 : Best(index).Count,
            Problems = index?.Problems ?? [],
        });
    }

    /// <param name="source">Empty for the archive, or the id of an uploaded zip.</param>
    /// <param name="folder">Only rooms in this folder or zip of the archive, or below it.</param>
    /// <param name="show">"ready", "convert", "missing", "new" or "here".</param>
    [HttpGet("rooms")]
    public async Task<IActionResult> Rooms(
        [FromQuery] string? source, [FromQuery] string? q, [FromQuery] string? folder, [FromQuery] string? show, [FromQuery] int page,
        CancellationToken ct)
    {
        if (await FindIndexAsync(source, ct) is not { } index) return NotFound(new { error = "no_list" });
        var found = await SearchAsync(index, q, folder, ct);
        var shown = found.Where(r => Shows(r, show)).ToList();
        return Ok(new
        {
            Total = shown.Count,
            PageSize,
            Counts = new
            {
                All = found.Count,
                Ready = found.Count(r => Shows(r, "ready")),
                Convert = found.Count(r => Shows(r, "convert")),
                Missing = found.Count(r => Shows(r, "missing")),
                New = found.Count(r => Shows(r, "new")),
                Here = found.Count(r => Shows(r, "here")),
            },
            Inventions = FindUpload(source)?.Inventions.Count ?? 0,
            index.Problems,
            Folders = Folders(index),
            Rooms = shown.Skip(Math.Max(0, page) * PageSize).Take(PageSize).Select(r => new
            {
                r.Room.Id, r.Room.Name, r.Room.Description, r.Room.RoomId, r.Room.Path, r.Room.InZip, r.Room.LastSavedAt, r.Room.Bytes,
                r.Room.Needs, r.Room.Problem, SubRooms = r.Room.SubRooms.Count, r.Copies, r.HereId,
            }),
        });
    }

    /// <summary>Every usable room the same search shows, for "choose all".</summary>
    [HttpGet("rooms/all")]
    public async Task<IActionResult> All(
        [FromQuery] string? source, [FromQuery] string? q, [FromQuery] string? folder, [FromQuery] string? show, CancellationToken ct) =>
        await FindIndexAsync(source, ct) is { } index
            ? Ok((await SearchAsync(index, q, folder, ct)).Where(r => Shows(r, show) && r.Room.Problem is null).Select(r => new { r.Room.Id, r.Room.Name, r.Room.Needs, r.HereId }))
            : NotFound(new { error = "no_list" });

    [HttpGet("rooms/{id}")]
    public async Task<IActionResult> Room(string id, [FromQuery] string? source, CancellationToken ct)
    {
        if (await FindIndexAsync(source, ct) is not { } index || index.Rooms.Find(r => r.Id == id) is not { } room) return NotFound(new { error = "unknown_room" });
        var others = index.Rooms.Where(r => r.Id != id && SameRoom(r) == SameRoom(room)).OrderBy(r => r, BetterFirst)
            .Select(r => new { r.Id, r.Path, r.InZip, r.LastSavedAt, r.Bytes, r.Needs, r.Problem });
        // Scenery that comes from another room's folder, by where that is.
        var borrowed = room.SubRooms.Select(s => s.Scenery?.FromRoom).OfType<string>().Distinct()
            .Select(from => index.Rooms.Find(r => r.Id == from)?.Path).OfType<string>();
        return Ok(new { Room = room, Copies = others, Borrowed = borrowed, HereId = (await HereAsync([room.Name], ct)).GetValueOrDefault(room.Name) });
    }

    [HttpGet("rooms/{id}/picture")]
    public async Task<IActionResult> Picture(string id, [FromQuery] string? source, CancellationToken ct)
    {
        if (await FindIndexAsync(source, ct) is not { } index || index.Rooms.Find(r => r.Id == id) is not { Picture: { } name } room) return NotFound();
        var type = Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".webp" => "image/webp", ".gif" => "image/gif", _ => null,
        };
        if (type is null) return NotFound();
        try
        {
            var bytes = await Task.Run(async () =>
            {
                using var from = OpenSource(source);
                using var reader = new RoomReader(from);
                await using var file = reader.Open(room, name, ct);
                if (file is null) return null;
                using var picture = new MemoryStream();
                var buffer = new byte[1 << 16];
                for (int read; (read = await file.ReadAsync(buffer, ct)) > 0;)
                {
                    if (picture.Length + read > LargestPicture) return null;
                    picture.Write(buffer, 0, read);
                }
                return picture.ToArray();
            }, ct);
            if (bytes is null) return NotFound();
            Response.Headers.CacheControl = "private, max-age=3600";
            Response.Headers.XContentTypeOptions = "nosniff";
            return File(bytes, type);
        }
        catch (ArchiveException) { return NotFound(); }
    }

    /// <summary>The whole list as the JSON file the server keeps.</summary>
    [HttpGet("rooms.json")]
    public async Task<IActionResult> Download(CancellationToken ct) =>
        await FindIndexAsync(null, ct) is { } index
            ? File(JsonSerializer.SerializeToUtf8Bytes(index, ArchiveIndex.Json), "application/json", "rooms.json")
            : NotFound(new { error = "no_list" });

    [HttpPost("scan")]
    public async Task<IActionResult> Scan() =>
        archive.Settings.Missing() is { } missing ? BadRequest(new { error = missing }) : Started(await jobs.ScanAsync());

    /// <summary>Makes the list of an uploaded zip.</summary>
    /// <summary>Starts reading an uploaded zip. 200 when that was done already.</summary>
    [HttpPost("uploads/{id:guid}/read")]
    public async Task<IActionResult> Read(Guid id) =>
        uploads.Find(id, AdminId) is not { } upload ? NotFound(new { error = "The upload isn't here any more. Send the zip again." })
        : upload.Index is not null ? Ok(new { ready = true }) : Started(await jobs.ReadAsync(upload));

    public sealed record ImportRequest(
        string? Source, List<string>? Ids, long? OwnerId, bool Replace = false, bool OlderSaves = false, bool Inventions = false);

    [HttpPost("import")]
    public async Task<IActionResult> Import([FromBody] ImportRequest body, CancellationToken ct)
    {
        if (await FindIndexAsync(body.Source, ct) is not { } index) return NotFound(new { error = "There is no list of rooms. Make one first." });
        var upload = FindUpload(body.Source);
        var byId = index.Rooms.ToDictionary(r => r.Id);
        var rooms = (body.Ids ?? []).Distinct().Select(id => byId.GetValueOrDefault(id)).OfType<ArchivedRoom>().ToList();
        var inventions = body.Inventions && upload is not null ? upload.Inventions : [];
        if (rooms.Count == 0 && inventions.Count == 0) return BadRequest(new { error = "None of those rooms are in the list any more." });
        var owner = body.OwnerId ?? AdminId;
        if (!await db.Players.AnyAsync(p => p.Id == owner, ct)) return BadRequest(new { error = "There is no player with that id." });
        return Started(await jobs.ImportAsync(rooms, index, upload, inventions,
            new RoomArchiveJobs.ImportOptions(owner, AdminId, body.Replace, body.OlderSaves)));
    }

    [HttpGet("job")]
    public async Task<IActionResult> Job() => Ok(new { Job = await jobs.CurrentAsync() });

    [HttpDelete("job")]
    public async Task<IActionResult> Stop()
    {
        await jobs.StopAsync();
        return Ok(new { });
    }

    private IActionResult Started(bool started) => started
        ? Accepted(new { }) : Conflict(new { error = "Something is already running. Wait for it, or stop it." });

    // ── The list ──────────────────────────────────────────────────────

    private sealed record Folder(string Path, int Rooms);
    private sealed record Found(ArchivedRoom Room, int Copies, string? HereId);

    private UploadedZips.Upload? FindUpload(string? source) => Guid.TryParse(source, out var id) ? uploads.Find(id, AdminId) : null;

    private async Task<ArchiveIndex?> FindIndexAsync(string? source, CancellationToken ct) =>
        string.IsNullOrEmpty(source) ? await archive.IndexAsync(ct) : FindUpload(source)?.Index;

    private IArchiveSource OpenSource(string? source) =>
        string.IsNullOrEmpty(source) ? archive.Open()
        : FindUpload(source) is { } upload ? new FolderSource(upload.Folder) : throw new ArchiveException("The upload is gone.");

    private static string SameRoom(ArchivedRoom room) => room.RoomId.Length > 0 ? room.RoomId : room.Id;

    /// <summary>Of several copies of a room: one that works, then the newest, then the most complete.</summary>
    private static readonly Comparer<ArchivedRoom> BetterFirst = Comparer<ArchivedRoom>.Create((a, b) =>
    {
        static (bool, bool, long, bool, bool, bool) Rank(ArchivedRoom r) => (
            r.Problem is not null, r.Needs.Contains(Need.SaveDamaged), -r.SubRooms.Select(s => s.LatestSave ?? 0L).DefaultIfEmpty().Max(), r.Needs.Contains(Need.SceneryMissing), r.NeedsConverter, r.InZip is not null);
        return Rank(a).CompareTo(Rank(b));
    });

    /// <summary>Every room once. With a folder, only the rooms that have a
    /// copy in it, and then that copy.</summary>
    private static List<(ArchivedRoom Room, int Copies)> Best(ArchiveIndex index, string? folder = null) =>
        index.Rooms.GroupBy(SameRoom)
            .Select(g => (Room: g.Where(r => IsIn(r, folder)).Order(BetterFirst).FirstOrDefault(), Copies: g.Count()))
            .Where(r => r.Room is not null).Select(r => (r.Room!, r.Copies)).ToList();

    private static bool IsIn(ArchivedRoom room, string? folder) =>
        string.IsNullOrEmpty(folder) || room.Path == folder || room.Path.StartsWith(folder + "/", StringComparison.Ordinal);

    /// <summary>The folders with rooms in them and how many, each one after the
    /// folder it is in. A zip with several rooms counts as a folder.</summary>
    private static List<Folder> Folders(ArchiveIndex index)
    {
        var zips = index.Rooms.Where(r => r.InZip is not null).GroupBy(r => r.Path).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var rooms = new Dictionary<string, HashSet<string>>();
        foreach (var room in index.Rooms)
        {
            for (var path = zips.Contains(room.Path) ? room.Path : Above(room.Path); path.Length > 0; path = Above(path))
            {
                if (!rooms.TryGetValue(path, out var inside)) rooms[path] = inside = [];
                inside.Add(SameRoom(room));
            }
        }
        // The lowest character for "/" keeps "A/B" right after "A" and before "A 2".
        return rooms.Select(f => new Folder(f.Key, f.Value.Count)).OrderBy(f => f.Path.Replace('/', '\0'), StringComparer.OrdinalIgnoreCase).ToList();

        static string Above(string path) => path.LastIndexOf('/') is > 0 and var at ? path[..at] : string.Empty;
    }

    private async Task<List<Found>> SearchAsync(ArchiveIndex index, string? q, string? folder, CancellationToken ct)
    {
        var words = (q ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var best = Best(index, folder).Where(r => words.All(w =>
            r.Room.Name.Contains(w, StringComparison.OrdinalIgnoreCase)
            || r.Room.Description.Contains(w, StringComparison.OrdinalIgnoreCase)
            || r.Room.Path.Contains(w, StringComparison.OrdinalIgnoreCase)
            || r.Room.RoomId == w
            || r.Room.Tags.Contains(w.TrimStart('#'), StringComparer.OrdinalIgnoreCase))).ToList();
        var here = await HereAsync(best.Select(r => r.Room.Name).Distinct().ToList(), ct);
        return best.Select(r => new Found(r.Room, r.Copies, here.GetValueOrDefault(r.Room.Name)))
            .OrderBy(r => r.Room.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool Shows(Found found, string? show) => show switch
    {
        "ready" => found.Room is { Problem: null, NeedsConverter: false },
        "convert" => found.Room is { Problem: null, NeedsConverter: true },
        "missing" => found.Room.Problem is not null || found.Room.Needs.Any(n => n is Need.SceneryMissing or Need.BaseScene or Need.SaveDamaged),
        "new" => found.HereId is null,
        "here" => found.HereId is not null,
        _ => true,
    };

    /// <summary>Rooms on this server by name, which is what an import would clash with.</summary>
    private async Task<Dictionary<string, string>> HereAsync(List<string> names, CancellationToken ct) =>
        (await db.Rooms.AsNoTracking().Where(r => names.Contains(r.Name)).Select(r => new { r.Id, r.Name }).ToListAsync(ct))
            // SQLite finds a name whatever its case, Postgres only the same one.
            .ToDictionary(r => r.Name, r => r.Id.ToString(), db.Database.IsNpgsql() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
}
