using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Services.RoomImport;

/// <summary>
/// Turns the rooms and inventions of a zip into rooms and inventions here.
/// Scoped: a background job makes its own scope.
///
/// The archive format mirrors RecNet's own room export shape so a
/// user can download a room from rec.net, drop the zip into the admin
/// page, and we re-create it with full fidelity — including the
/// <c>.htr</c> AudioSampler / Holotar assets already extracted into
/// each subroom folder so we never have to hit Rec Room's CDN:
///
///   root.zip/
///     Rooms/Room_&lt;id&gt;_&lt;name&gt;_&lt;timestamp&gt;/
///       RoomDetails.json                       (full RecNet v4 details schema)
///       RoomImage.jpg | &lt;hash&gt;.jpg
///       Promo/Image/PromoImage_*.jpg
///       SubRooms/&lt;SceneName&gt;/
///         Subroom.json                         (per-subroom manifest)
///         &lt;hash&gt;.room                    (referenced by Subroom.CurrentSave.DataBlob)
///         AudioSampler/&lt;hash&gt;.htr
///         Holotar/&lt;hash&gt;.htr
///         Image/PVImage_&lt;hash&gt;.jpg
///     Inventions/Invention_&lt;id&gt;_&lt;name&gt;_&lt;timestamp&gt;/
///       Invention.json
///       InventionDetails.json
///       InventionVersion.json
///       InventionImage.jpg
///       &lt;hash&gt;.inv
///
/// Entry-scene resolution: the order in <c>RoomDetails.SubRooms[]</c>
/// is the entry order (RecNet API convention). The first entry is the
/// entry scene. The admin can override with an explicit
/// <c>RoomDetails.EntryScene</c> field.
/// </summary>
public sealed class RoomImporter(
    DorkNetDbContext db,
    RoomBlobNormalizerService roomBlobNormalizer,
    IObjectStorage storage,
    ILogger<RoomImporter> logger)
{
    /// <summary>Write a blob to S3 at its canonical (bucket, key) AND
    /// record the metadata row in <see cref="RoomDataBlobEntity"/>.
    /// Bytes are NOT persisted on the DB row — S3 is the only place
    /// they live. Previously the importer wrote bytes to the
    /// <c>Bytes</c> column and skipped S3 entirely, so freshly
    /// imported rooms were only reachable through the read-path's
    /// DB-fallback branch. Centralised here so every importer call
    /// site (scene saves, .htr/PV/polaroid assets, .meta sentinels,
    /// invention saves, room thumbnails, promo images) ends up in
    /// S3 the same way.</summary>
    private async Task<RoomDataBlobEntity> WriteBlobAsync(
        long roomId, string blobName, byte[] bytes, long uploaderPlayerId,
        string? referencesCsv = null, string? contentTypeOverride = null,
        DateTime? uploadedAt = null, long? subRoomId = null)
    {
        var (bucket, key) = BlobRouter.Route(blobName);
        var contentType = contentTypeOverride ?? MimeFromName(blobName);
        try
        {
            await storage.PutAsync(bucket, key, bytes, contentType);
        }
        catch (Exception ex)
        {
            // A row without its bytes is a room nobody can load, and later
            // imports would take the file for stored. Ends this room's
            // transaction, so a room being replaced stays.
            throw new IOException(StorageFailed, ex);
        }

        var entity = new RoomDataBlobEntity
        {
            RoomId = roomId,
            BlobName = blobName,
            UploadedByPlayerId = uploaderPlayerId,
            UploadedAt = uploadedAt ?? DateTime.UtcNow,
            ReferencedFilenamesCsv = referencesCsv ?? string.Empty,
            SubRoomId = subRoomId,
        };
        db.RoomDataBlobs.Add(entity);
        return entity;
    }

    /// <summary>The error of a room whose files couldn't be stored.</summary>
    public const string StorageFailed = "storage_failed";
    public const string SaveDamaged = "damaged_save";
    private const string DamagedNote = " (its latest save is empty or damaged)";

    private static string MimeFromName(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".mp4" => "video/mp4",
        ".htr" => "application/octet-stream",
        ".room" => "application/octet-stream",
        ".assetbundle" => "application/octet-stream",
        ".meta" => "application/octet-stream",
        ".inv" => "application/octet-stream",
        ".dat" => "application/octet-stream",
        _ => "application/octet-stream",
    };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // RecNet serializes large snowflake-style IDs (SubRoomId, save IDs)
        // as JSON strings to avoid JS 2^53 precision loss, while smaller/older
        // IDs stay as raw numbers — and a single SubRooms[] array can mix both
        // forms (Showdown's export is numeric for entries 0-17, then string
        // from "SD_Archive_120822_Catalyst" on). Allow numeric properties to
        // read from either token so the import doesn't crash on the first
        // string-encoded ID.
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        // The list of the archive takes these too.
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    // ── RoomDetails.json DTOs ──────────────────────────────────────────

    public sealed class RoomDetailsDto
    {
        public long? RoomId { get; set; }
        public string? Name { get; set; }
        public string? FriendlyName { get; set; }
        public string? Description { get; set; }
        public string? ImageName { get; set; }
        public int? WarningMask { get; set; }
        public string? CustomWarning { get; set; }
        public long? CreatorAccountId { get; set; }
        public int? State { get; set; }
        public int? Accessibility { get; set; }
        public bool? SupportsLevelVoting { get; set; }
        public bool? IsRRO { get; set; }
        public bool? SupportsScreens { get; set; }
        public bool? SupportsWalkVR { get; set; }
        public bool? SupportsTeleportVR { get; set; }
        public bool? SupportsVRLow { get; set; }
        public bool? SupportsMobile { get; set; }
        public bool? SupportsJuniors { get; set; }
        public DateTime? CreatedAt { get; set; }
        public DateTime? PublishedAt { get; set; }
        public bool? IsDorm { get; set; }
        public int? MaxPlayers { get; set; }
        public bool? CloningAllowed { get; set; }
        public bool? DisableMicAutoMute { get; set; }
        public bool? DisableRoomComments { get; set; }
        public bool? EncryptVoiceChat { get; set; }
        public StatsDto? Stats { get; set; }
        public List<TagDto>? Tags { get; set; }
        public List<SubRoomDto>? SubRooms { get; set; }
        public string? EntryScene { get; set; } // admin override; not in real exports
    }

    public sealed class StatsDto
    {
        public int? CheerCount { get; set; }
        public int? FavoriteCount { get; set; }
        public int? VisitorCount { get; set; }
        public int? VisitCount { get; set; }
    }

    public sealed class TagDto
    {
        public string? Tag { get; set; }
        public int? Type { get; set; }
        public bool? IsPrimaryGenre { get; set; }
    }

    public sealed class SubRoomDto
    {
        public long? SubRoomId { get; set; }
        public string? UnitySceneId { get; set; }
        public string? Name { get; set; }
        public bool? IsSandbox { get; set; }
        public int? MaxPlayers { get; set; }
        public int? Accessibility { get; set; }
        public CurrentSaveDto? CurrentSave { get; set; }
    }

    public sealed class CurrentSaveDto
    {
        public long? SubRoomDataSaveId { get; set; }
        public string? DataBlob { get; set; }
    }

    /// <summary>Sidecar JSON next to a History/&lt;blob&gt;.room entry. All
    /// fields optional — the importer reads them to populate
    /// RoomDataBlobEntity.UploadedAt + audit trail when present, and falls
    /// back to <see cref="DateTime.UtcNow"/> for the timestamp otherwise.</summary>
    public sealed class HistorySidecarDto
    {
        public long? SubRoomDataSaveId { get; set; }
        /// <summary>Parent sub-room id. The Restore UI fetches
        /// <c>rooms/{roomId}/subrooms/{subRoomId}/datahistory</c>; without
        /// a SubRoomId on each row we'd have to return the whole room's
        /// blob mix under every sub-room's history list. Optional: when
        /// missing, the importer derives it from the SubRooms/&lt;scene&gt;
        /// folder name suffix (<c>SubRoomName__&lt;subRoomId&gt;</c>).</summary>
        public long? SubRoomId { get; set; }
        public string? UnityAssetId { get; set; }
        public string? DataBlob { get; set; }
        public DateTime? CreatedAt { get; set; }
        public string? Description { get; set; }
        public long? SavedByAccountId { get; set; }
    }

    // ── Invention DTOs ────────────────────────────────────────────────

    public sealed class InventionJsonDto
    {
        public long? InventionId { get; set; }
        public string? ReplicationId { get; set; }
        public long? CreatorPlayerId { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
        public string? LongDescription { get; set; }
        public string? ImageName { get; set; }
        public int? UgcVersion { get; set; }
        public int? CurrentVersionNumber { get; set; }
        public int? LatestVersionNumber { get; set; }
        public int? Accessibility { get; set; }
        public DateTime? CreatedAt { get; set; }
        public DateTime? ModifiedAt { get; set; }
        public DateTime? FirstPublishedAt { get; set; }
        public long? CreationRoomId { get; set; }
        public int? NumPlayersHaveUsedInRoom { get; set; }
        public int? CheerCount { get; set; }
        public int? CreatorPermission { get; set; }
        public int? GeneralPermission { get; set; }
        public bool? IsAgInvention { get; set; }
        public bool? IsRecRoomApproved { get; set; }
    }

    public sealed class InventionVersionDto
    {
        public int? VersionNumber { get; set; }
        public string? BlobName { get; set; }
    }

    public sealed class InventionDetailsDto
    {
        public List<TagDto>? Tags { get; set; }
    }

    /// <summary>Outcome of a single zip import. Wraps both success
    /// payloads and validation errors into one object, for the
    /// <c>zip-bulk-import</c> endpoint and the background jobs alike.</summary>
    public sealed class ImportOutcome
    {
        /// <summary>true → payload is the success response;
        /// false → payload includes an "error" property and the
        /// sync endpoint should return 400.</summary>
        public bool Success { get; init; }
        /// <summary>The anonymous payload that would have been wrapped
        /// in Ok()/BadRequest() in the sync path.</summary>
        public object Payload { get; init; } = new { };
    }

    /// <summary>Pure import worker: no HttpContext access (caller passes
    /// the resolved <paramref name="creator"/>), no IActionResult
    /// wrapping. Background jobs call this via a freshly-resolved
    /// scope so they can outlive the request that kicked them off.
    /// With <paramref name="replace"/> a room of the same name is removed in the
    /// same transaction, so it stays when the import fails. Dorms and
    /// the server's own rooms are never replaced.</summary>
    public async Task<ImportOutcome> ImportAsync(
        Stream archiveStream,
        long archiveBytes,
        long creator,
        long adminId,
        List<string>? selectedRoomFolders,
        List<string>? selectedInventionFolders,
        bool normalizeBlobs,
        bool replace = false)
    {
        if (!await db.Players.AnyAsync(p => p.Id == creator))
            return new ImportOutcome { Success = false, Payload = new { error = "creator_not_found", creator } };

        using var zip = new ZipArchive(archiveStream, ZipArchiveMode.Read, leaveOpen: false);

        // Index entries by normalized path. We do path-based lookups
        // throughout (per-room folder, per-subroom folder, per-invention
        // folder), so a flat dictionary keyed by full path is simplest.
        var entryByPath = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in zip.Entries)
        {
            if (e.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
            entryByPath[Normalize(e.FullName)] = e;
        }

        // Find every room manifest (`Rooms/<folder>/RoomDetails.json`).
        // Folder names are like "Room_3163127_YarrHarrHeist_20260509_180319"
        // but we don't parse anything out of them — RoomDetails.json is
        // the source of truth.
        var roomFolders = entryByPath.Keys
            .Where(k => k.StartsWith("Rooms/", StringComparison.OrdinalIgnoreCase)
                     && k.EndsWith("/RoomDetails.json", StringComparison.OrdinalIgnoreCase))
            .Select(k => k.Substring(0, k.Length - "/RoomDetails.json".Length))
            .ToList();

        var studioRoomFolders = entryByPath.Keys
            .Where(k => k.EndsWith("/room.json", StringComparison.OrdinalIgnoreCase))
            .Select(k => k[..^"/room.json".Length])
            .Where(f => HasStudioSaveEntries(f, entryByPath.Keys))
            .Where(f => !roomFolders.Contains(f, StringComparer.OrdinalIgnoreCase))
            .ToList();
        roomFolders.AddRange(studioRoomFolders);

        // Inventions can live either at the zip root (Inventions/Invention_<id>_<name>_<ts>/)
        // OR inside a room folder (Rooms/Room_<id>_<name>_<ts>/Inventions/Invention_…).
        // Both layouts show up in the wild — handle either.
        var inventionFolders = entryByPath.Keys
            .Where(k => k.EndsWith("/Invention.json", StringComparison.OrdinalIgnoreCase)
                     && (k.StartsWith("Inventions/", StringComparison.OrdinalIgnoreCase)
                         || k.Contains("/Inventions/", StringComparison.OrdinalIgnoreCase)))
            .Select(k => k[..^"/Invention.json".Length])
            .ToList();

        if (roomFolders.Count == 0 && inventionFolders.Count == 0)
            return new ImportOutcome { Success = false, Payload = new { error = "empty_archive_no_manifests" } };

        // If the admin supplied an explicit selection (non-null,
        // non-empty), filter to just those folders. Comparison is
        // case-insensitive and tolerates leading/trailing slashes that
        // the client might have included. Anything in the selection
        // that we can't match against the archive is just ignored —
        // the per-room report will simply not include it.
        if (selectedRoomFolders is { Count: > 0 })
        {
            var allowed = selectedRoomFolders
                .Select(s => Normalize(s).TrimEnd('/'))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            roomFolders = roomFolders.Where(f => allowed.Contains(f)).ToList();
        }
        if (selectedInventionFolders is { Count: > 0 })
        {
            var allowed = selectedInventionFolders
                .Select(s => Normalize(s).TrimEnd('/'))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            inventionFolders = inventionFolders.Where(f => allowed.Contains(f)).ToList();
        }

        var roomReports = new List<object>();
        foreach (var folder in roomFolders)
        {
            try
            {
                roomReports.Add(await ImportRoomAsync(folder, creator, adminId, entryByPath, normalizeBlobs, replace));
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "[zip-import] room folder='{Folder}' failed", folder);
                // What it had queued must not be saved with the next one.
                db.ChangeTracker.Clear();
                roomReports.Add(new { folder, ok = false, error = ex.Message });
            }
        }

        var inventionReports = new List<object>();
        foreach (var folder in inventionFolders)
        {
            try { inventionReports.Add(await ImportInventionAsync(folder, creator, adminId, entryByPath, replace)); }
            catch (Exception ex)
            {
                logger.LogError(ex, "[zip-import] invention folder='{Folder}' failed", folder);
                db.ChangeTracker.Clear();
                inventionReports.Add(new { folder, ok = false, error = ex.Message });
            }
        }

        return new ImportOutcome
        {
            Success = true,
            Payload = new
            {
                archiveBytes,
                roomCount = roomFolders.Count,
                inventionCount = inventionFolders.Count,
                rooms = roomReports,
                inventions = inventionReports,
            },
        };
    }

    /// <summary>Dorms and the rooms the server came with stay.</summary>
    public static bool MayReplace(RoomEntity room) =>
        !room.IsDormRoom && !(room.IsAGRoom && room.CreatorPlayerId == PlayerService.SystemAccountId);

    private async Task RemoveAsync(RoomEntity room, long adminId)
    {
        var blobs = await db.RoomDataBlobs
            .Where(b => b.RoomId == room.Id || (b.RoomId == 0 && room.ImageName != "" && b.BlobName == room.ImageName)).ToListAsync();
        var scenes = await db.RoomScenes.Where(s => s.RoomId == room.Id).ToListAsync();
        db.RoomDataBlobs.RemoveRange(blobs);
        db.RoomScenes.RemoveRange(scenes);
        db.Rooms.Remove(room);
        db.AdminActions.Add(new AdminActionEntity
        {
            AdminPlayerId = adminId,
            Action = "import_replace_room",
            TargetType = "room",
            TargetId = room.Id,
            Reason = $"name={room.Name} blobs={blobs.Count} scenes={scenes.Count}",
        });
        await db.SaveChangesAsync();
    }

    /// <summary>Until the transaction ends, imports on other servers wait here.
    /// SQLite only lets one transaction in anyway.</summary>
    private async Task OneAtATimeAsync()
    {
        if (db.Database.IsNpgsql()) await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(1146246988);");
    }

    // ── Per-room import ───────────────────────────────────────────────

    private async Task<object> ImportRoomAsync(
        string roomFolder,
        long creator,
        long adminId,
        Dictionary<string, ZipArchiveEntry> entries,
        bool normalizeBlobs,
        bool replace)
    {
        long roomId; // given below, where no other import can take the same one
        // RoomDetails.json. Studio single-room dumps use room.json at
        // the room root; it is the same rooms.rec.net detail payload and
        // can be read through RoomDetailsDto directly.
        var detailsKey = $"{roomFolder}/RoomDetails.json";
        var studioDetailsKey = $"{roomFolder}/room.json";
        ZipArchiveEntry detailsEntry;
        if (entries.TryGetValue(detailsKey, out var recNetDetailsEntry))
            detailsEntry = recNetDetailsEntry;
        else if (entries.TryGetValue(studioDetailsKey, out var studioDetailsEntry))
            detailsEntry = studioDetailsEntry;
        else
            throw new InvalidOperationException($"Missing RoomDetails.json or room.json in {roomFolder}");

        var details = await ReadJsonAsync<RoomDetailsDto>(detailsEntry) ?? new RoomDetailsDto();
        var name = !string.IsNullOrWhiteSpace(details.Name) ? details.Name!.Trim() : StripStudioSuffix(ZipFileName(roomFolder));

        var old = await db.Rooms.FirstOrDefaultAsync(r => r.Name == name);
        if (old is not null && !(replace && MayReplace(old)))
            return new { name, ok = false, error = "duplicate_name", folder = roomFolder };

        // Subroom manifests + blobs. Walk each folder under
        // <roomFolder>/SubRooms/<scene>/ and pair its Subroom.json with
        // the .room blob it references via CurrentSave.DataBlob, plus
        // any AudioSampler/Holotar .htr files alongside.
        var subroomRoot = $"{roomFolder}/SubRooms/";
        var scenes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rel in entries.Keys.Where(k => k.StartsWith(subroomRoot, StringComparison.OrdinalIgnoreCase))
                     .Select(k => k[subroomRoot.Length..]))
        {
            var slash = rel.IndexOf('/');
            if (slash <= 0) continue;
            var sceneName = rel.Substring(0, slash);
            if (!scenes.ContainsKey(sceneName)) scenes[sceneName] = sceneName;
        }
        var resolvedScenes = new List<ResolvedSubroom>();
        var missingScenes = new List<string>();
        // Studio sub-rooms without a bundle this client can load.
        var withoutScenery = new List<string>();

        if (scenes.Count == 0 && entries.ContainsKey(studioDetailsKey))
        {
            (resolvedScenes, missingScenes) = await ResolveStudioDumpSubroomsAsync(
                roomFolder, details, name, entries, normalizeBlobs);
        }

        foreach (var sceneName in scenes.Keys)
        {
            var sceneFolder = $"{subroomRoot}{sceneName}";
            var subroomJsonKey = $"{sceneFolder}/Subroom.json";
            if (!entries.TryGetValue(subroomJsonKey, out var subroomJsonEntry))
            {
                missingScenes.Add($"{sceneName} (missing Subroom.json)");
                continue;
            }
            var manifest = await ReadJsonAsync<SubRoomDto>(subroomJsonEntry) ?? new SubRoomDto();
            var blobFile = manifest.CurrentSave?.DataBlob;
            if (string.IsNullOrWhiteSpace(blobFile))
            {
                missingScenes.Add($"{sceneName} (no CurrentSave.DataBlob)");
                continue;
            }
            var blobKey = $"{sceneFolder}/{blobFile}";
            if (!entries.TryGetValue(blobKey, out var blobEntry))
            {
                missingScenes.Add($"{sceneName} → {blobFile}");
                continue;
            }

            var blobBytes = await ReadAllAsync(blobEntry);
            if (RoomBlobVersions.Damaged(blobBytes))
            {
                missingScenes.Add(sceneName + DamagedNote);
                continue;
            }
            // The normaliser still runs so we keep the parse-OK / parse-FAIL
            // log line — useful telemetry even when we're not persisting
            // its output. Per-import `normalizeBlobs` flag (defaulting
            // off because the re-encode currently crashes the watch on
            // load) decides which bytes actually reach S3.
            var norm = roomBlobNormalizer.Normalize(blobBytes);
            var persistedBytes = normalizeBlobs ? norm.Bytes : blobBytes;

            // Collect .htr asset blobs that live alongside this subroom.
            var htrAssets = new List<(string Name, ZipArchiveEntry Entry)>();
            foreach (var prefix in new[] { "AudioSampler", "CV2Audio", "Holotar" }.Select(sub => $"{sceneFolder}/{sub}/"))
            {
                foreach (var (k, e) in entries.Where(kv => kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                {
                    if (k.EndsWith(".htr", StringComparison.OrdinalIgnoreCase))
                        htrAssets.Add((Path.GetFileName(k), e));
                }
            }
            // Image/ folder: persistence-view previews (PVImage_<hash>.ext)
            // and — since the exporter consolidated layouts — also the
            // placed-in-world polaroids that used to live in Polaroids/.
            //
            // The watch fetches BOTH URLs for the same content:
            //   * `img.localhost/PVImage_<hash>.png` — persistence-view preview
            //   * `img.localhost/<hash>.png` — placed polaroid (room blob
            //     references this bare-hash form, decoded directly from
            //     the .room protobuf in our sample)
            // So for any `PVImage_`-prefixed file we save the bytes under
            // BOTH BlobNames. Same file in S3/DB twice is cheap and saves
            // us from missing one of the lookup paths.
            const string pvPrefix = "PVImage_";
            var pvImages = new List<(string Name, ZipArchiveEntry Entry)>();
            var polaroids = new List<(string Name, ZipArchiveEntry Entry)>();
            var imageFolderPrefix = $"{sceneFolder}/Image/";
            foreach (var (k, e) in entries.Where(kv => kv.Key.StartsWith(imageFolderPrefix, StringComparison.OrdinalIgnoreCase)))
            {
                var fileName = Path.GetFileName(k);
                pvImages.Add((fileName, e));
                if (fileName.StartsWith(pvPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    var bareHashName = fileName[pvPrefix.Length..];
                    polaroids.Add((bareHashName, e));
                }
            }
            // Legacy fallback: older archives shipped polaroids as a
            // separate Polaroids/ subfolder. Still support those so we
            // don't regress on older test zips that haven't been re-
            // exported. The persistence loop's de-dupe will collapse
            // overlaps from the Image/-derived path.
            var polaroidFolderPrefix = $"{sceneFolder}/Polaroids/";
            foreach (var (k, e) in entries.Where(kv => kv.Key.StartsWith(polaroidFolderPrefix, StringComparison.OrdinalIgnoreCase)))
            {
                polaroids.Add((Path.GetFileName(k), e));
            }

            // History/ folder — every non-canonical save dropped by the
            // studio-dump-to-import-zip converter (with --every-save). Each
            // `<DataBlob>.room` becomes a separate RoomDataBlobEntity row so
            // it shows up in `GET api/rooms/v1/datahistory/{roomId}`. The
            // optional `<DataBlob>.json` sidecar carries CreatedAt; missing
            // sidecars fall back to "now".
            var history = new List<HistorySave>();
            var historyPrefix = $"{sceneFolder}/History/";
            // Derive SubRoomId from the folder name (SubRooms/<scene>) when
            // the sidecar omits it. The converter names scene folders as
            // either the rec.net Name (no id), or — when running our own
            // dumper — the raw `<scene>__<subRoomId>`. Falling back to
            // manifest.SubRoomId catches the no-suffix case.
            long? subRoomIdFromFolder = null;
            var lastUnderscores = sceneName.LastIndexOf("__", StringComparison.Ordinal);
            if (lastUnderscores >= 0
                && long.TryParse(sceneName[(lastUnderscores + 2)..], out var parsedSub))
            {
                subRoomIdFromFolder = parsedSub;
            }
            var manifestSub = manifest.SubRoomId;
            foreach (var (k, hEntry) in entries.Where(kv =>
                kv.Key.StartsWith(historyPrefix, StringComparison.OrdinalIgnoreCase)
                && kv.Key.EndsWith(".room", StringComparison.OrdinalIgnoreCase)
                && !kv.Key[historyPrefix.Length..].Contains('/')))
            {
                var blobName = Path.GetFileName(k);
                var sidecarKey = $"{k}.json";
                HistorySidecarDto? sidecar = null;
                if (entries.TryGetValue(sidecarKey, out var sidecarEntry))
                    sidecar = await ReadJsonAsync<HistorySidecarDto>(sidecarEntry);
                history.Add(new HistorySave(
                    DataBlob: blobName,
                    RoomEntry: hEntry,
                    SubRoomId: sidecar?.SubRoomId ?? subRoomIdFromFolder ?? manifestSub,
                    SubRoomDataSaveId: sidecar?.SubRoomDataSaveId,
                    UnityAssetId: sidecar?.UnityAssetId,
                    CreatedAt: sidecar?.CreatedAt,
                    Description: sidecar?.Description,
                    SavedByAccountId: sidecar?.SavedByAccountId));
            }

            resolvedScenes.Add(new ResolvedSubroom(
                Manifest: manifest,
                SceneName: sceneName,
                Bytes: persistedBytes,
                RawBytes: blobBytes.Length,
                // When the toggle is off we still report `norm.Normalized` —
                // it reflects whether the diagnostic parse succeeded, not
                // whether we actually applied the normalised output.
                NormalizedOk: norm.Normalized,
                StudioUnityAssetId: null,
                HtrAssets: htrAssets,
                PvImages: pvImages,
                Polaroids: polaroids,
                AssetBundles: new List<(string Name, ZipArchiveEntry Entry)>(),
                History: history));
            logger.LogInformation(
                "[zip-import] room='{Room}' scene='{Scene}' blob={Blob} raw={Raw:N0} normOutput={Norm:N0} persistedFrom={Source} htr={Htr} pv={Pv} polaroids={Pol}",
                name, sceneName, blobFile, blobBytes.Length, norm.Bytes.Length,
                normalizeBlobs ? "normaliser" : "raw",
                htrAssets.Count, pvImages.Count, polaroids.Count);
        }

        // A room that works isn't given up for one that has lost a part.
        if (old is not null && missingScenes.Any(s => s.EndsWith(DamagedNote, StringComparison.Ordinal)))
            return new { name, ok = false, error = SaveDamaged, missingScenes, folder = roomFolder };
        if (resolvedScenes.Count == 0)
            return new { name, ok = false, error = "no_resolvable_subrooms", missingScenes, folder = roomFolder };

        // Entry resolution: order subrooms by manifest order if
        // RoomDetails.SubRooms[] is present; otherwise by sceneName.
        // EntryScene field overrides everything.
        var manifestOrder = (details.SubRooms ?? new())
            .Where(s => !string.IsNullOrWhiteSpace(s.Name))
            .Select(s => s.Name!)
            .ToList();
        if (manifestOrder.Count > 0)
        {
            resolvedScenes = resolvedScenes
                .OrderBy(r => manifestOrder.IndexOf(r.SceneName) is int i && i >= 0 ? i : int.MaxValue)
                .ThenBy(r => r.SceneName)
                .ToList();
        }
        else
        {
            resolvedScenes = resolvedScenes.OrderBy(r => r.SceneName).ToList();
        }

        // Entry resolution cascade:
        //   1. Explicit `RoomDetails.EntryScene` override (admin-set,
        //      not in real exports).
        //   2. <hash>.meta protobuf at the room root — RecNet's
        //      published-snapshot manifest. Field 2 is the entry
        //      subroom INDEX into RoomDetails.SubRooms[] (0-based).
        //      Decoded directly without a generated schema because
        //      the message is tiny (6 bytes total in the known sample).
        //   3. First entry in manifest order.
        //   4. Alphabetical fallback.
        ResolvedSubroom? metaEntry = null;
        int? metaIndex = null;
        string? metaFileName = null;
        var metaCandidate = entries
            .Where(kv => kv.Key.StartsWith($"{roomFolder}/", StringComparison.OrdinalIgnoreCase)
                      && !kv.Key[$"{roomFolder}/".Length..].Contains('/')
                      && kv.Key.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Value)
            .FirstOrDefault();
        if (metaCandidate is not null)
        {
            metaFileName = Path.GetFileName(metaCandidate.FullName);
            var metaBytes = await ReadAllAsync(metaCandidate);
            metaIndex = TryReadEntrySubroomIndexFromMeta(metaBytes);
            logger.LogInformation("[zip-import] room='{Room}' .meta={Meta} bytes={Bytes} entryIndex={Idx}",
                name, metaFileName, metaBytes.Length, metaIndex);
            if (metaIndex is int idx && idx >= 0 && idx < manifestOrder.Count)
            {
                var sceneAtIndex = manifestOrder[idx];
                metaEntry = resolvedScenes.FirstOrDefault(r =>
                    string.Equals(r.SceneName, sceneAtIndex, StringComparison.OrdinalIgnoreCase));
            }
        }

        ResolvedSubroom entry;
        string entrySource;
        if (!string.IsNullOrWhiteSpace(details.EntryScene)
            && resolvedScenes.FirstOrDefault(r => string.Equals(r.SceneName, details.EntryScene, StringComparison.OrdinalIgnoreCase)) is { } overrideEntry)
        {
            entry = overrideEntry; entrySource = "RoomDetails.EntryScene";
        }
        else if (metaEntry is not null)
        {
            entry = metaEntry; entrySource = $"meta_index={metaIndex}";
        }
        else
        {
            entry = resolvedScenes[0]; entrySource = manifestOrder.Count > 0 ? "manifest_first" : "alphabetical_first";
        }

        // Image: try ImageName lookup first (RecNet-style hash filename),
        // then RoomImage.* fallback (convenience format).
        ZipArchiveEntry? imageEntry = null;
        if (!string.IsNullOrWhiteSpace(details.ImageName)
            && entries.TryGetValue($"{roomFolder}/{details.ImageName}", out var hashed))
        {
            imageEntry = hashed;
        }
        else
        {
            imageEntry = entries.FirstOrDefault(kv =>
                kv.Key.StartsWith($"{roomFolder}/RoomImage.", StringComparison.OrdinalIgnoreCase)).Value;
        }
        imageEntry ??= FindStudioPhotoEntry(roomFolder, details.ImageName, entries);

        // Reorder so entry is first. Manifest order preserved for the rest.
        var ordered = new List<ResolvedSubroom> { entry };
        ordered.AddRange(resolvedScenes.Where(r => !ReferenceEquals(r, entry)));

        var slug = name.ToLowerInvariant().Replace(' ', '_');
        // Prefix with room_<id>_ so BlobRouter parks every .room scene
        // save alongside its room_<id>_v*.dat versioned snapshots in
        // saves/room/<id>/. Same routing parser handles both shapes;
        // no per-extension special case.
        string MakeBlobName(string sceneName) => $"room_{roomId}_{slug}_{sceneName.ToLowerInvariant()}.room";

        // Use the entry subroom's UnitySceneId as the room's location.
        var entryLocation = BaseScenes.ForClient(entry.Manifest.UnitySceneId) ?? BaseScenes.MakerRoom;

        // Persist .htr assets and PV images at the GLOBAL level
        // (RoomId=0) under their original hash filenames. The CDN
        // / img.* controllers look up by exact blob name, so this
        // matches what HtrAssetMirrorService would have produced if it
        // had to fetch them from rec.net.
        //
        // We track three counters per asset type:
        //   * referenced  — total unique filenames the archive points at
        //   * imported    — newly inserted into RoomDataBlobs this run
        //   * alreadyInDb — already present from a prior import / mirror
        // The third is important to surface: bulk-purge-custom keeps
        // shared assets intentionally (other rooms might use them),
        // so a re-import after purge will legitimately report 0 newly
        // imported with non-zero already-in-DB. Reporting only "0
        // imported" reads as "no HTR uploaded" which is wrong.
        var htrAssetCount = 0;
        var pvImageCount = 0;
        var polaroidCount = 0;
        var assetBundleCount = 0;
        var allHtrAssets = ordered.SelectMany(s => s.HtrAssets).ToList();
        var allPvImages = ordered.SelectMany(s => s.PvImages).ToList();
        var allPolaroids = ordered.SelectMany(s => s.Polaroids).ToList();
        var allAssetBundles = ordered.SelectMany(s => s.AssetBundles).ToList();

        // De-dupe within the archive first (same .htr can appear under
        // multiple scenes), then de-dupe against the DB. Both layers
        // matter for accurate reporting.
        var uniqueHtrNames = allHtrAssets.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var uniquePvNames  = allPvImages.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var uniquePolaroidNames = allPolaroids.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var uniqueAssetBundleNames = allAssetBundles.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // One import at a time from here, on every server: two that took the same
        // number would write each other's files, and both would add a file they
        // share.
        await using var tx = await db.Database.BeginTransactionAsync();
        await OneAtATimeAsync();
        var before = old?.Id ?? 0;
        if (await db.Rooms.AnyAsync(r => r.Name == name && r.Id != before))
            return new { name, ok = false, error = "duplicate_name", folder = roomFolder };
        roomId = (await db.Rooms.Where(r => r.Id >= 1000).MaxAsync(r => (long?)r.Id) ?? 999) + 1;

        var existingHtrNames = new HashSet<string>(
            await db.RoomDataBlobs
                .Where(b => uniqueHtrNames.Contains(b.BlobName))
                .Select(b => b.BlobName).ToListAsync(),
            StringComparer.OrdinalIgnoreCase);
        var existingPvNames = new HashSet<string>(
            await db.RoomDataBlobs
                .Where(b => uniquePvNames.Contains(b.BlobName))
                .Select(b => b.BlobName).ToListAsync(),
            StringComparer.OrdinalIgnoreCase);
        var existingPolaroidNames = new HashSet<string>(
            await db.RoomDataBlobs
                .Where(b => uniquePolaroidNames.Contains(b.BlobName))
                .Select(b => b.BlobName).ToListAsync(),
            StringComparer.OrdinalIgnoreCase);
        var existingAssetBundleNames = new HashSet<string>(
            await db.RoomDataBlobs
                .Where(b => uniqueAssetBundleNames.Contains(b.BlobName))
                .Select(b => b.BlobName).ToListAsync(),
            StringComparer.OrdinalIgnoreCase);
        var htrAlreadyInDbAtStart = existingHtrNames.Count;
        var pvAlreadyInDbAtStart  = existingPvNames.Count;
        var polaroidAlreadyInDbAtStart = existingPolaroidNames.Count;
        var assetBundleAlreadyInDbAtStart = existingAssetBundleNames.Count;

        // History (SubRooms/<scene>/History/<DataBlob>.room) — pre-load
        // existing names so the de-dup HashSet covers prior imports + same
        // hash referenced under multiple scenes. The names of a room that is
        // being replaced count too: its files have to be as they were if this
        // import fails.
        var allHistoryNames = ordered
            .SelectMany(s => s.History.Select(h => h.DataBlob))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var existingHistoryNames = new HashSet<string>(
            await db.RoomDataBlobs
                .Where(b => allHistoryNames.Contains(b.BlobName))
                .Select(b => b.BlobName).ToListAsync(),
            StringComparer.OrdinalIgnoreCase);
        var historyAlreadyInDbAtStart = existingHistoryNames.Count;
        var historyImported = 0;
        var historySkipped = 0;

        var imageBlobName = string.Empty;

        {
            if (old is not null)
            {
                await RemoveAsync(old, adminId);
                await db.Inventions.Where(i => i.CreationRoomId == old.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(i => i.CreationRoomId, roomId));
            }

            // Subroom blobs — canonical save per scene + every History/ entry
            // restoring the rec.net DataBlob filename verbatim so the in-game
            // `Restore` UI's `datahistory` list shows up as expected.
            //
            // A blob name can only be used once (`IX_RoomDataBlobs_BlobName`),
            // but two scenes, or two rooms, can share a save (common: a
            // baseline blob that didn't change between subroom edits). The
            // row is also what lists the save under its scene, so every
            // further scene gets a copy under a name of its own.
            var takenHistoryNames = new HashSet<string>(
                existingHistoryNames, StringComparer.OrdinalIgnoreCase);
            // Watch's URL uses RoomSceneEntity.OrderIndex (e.g. /datahistory
            // for `subRoom=11` is asking for the scene at OrderIndex 11),
            // NOT the rec.net SubRoomId from the manifest (e.g. 9717143).
            // RoomDataBlobs.SubRoomId must store the OrderIndex so the
            // datahistory query (`WHERE SubRoomId = subRoomId`) matches.
            // Use the same idx that the RoomSceneEntity insert loop below
            // assigns — both iterate `ordered` in lockstep.
            int historyOrderIdx = 0;
            foreach (var s in ordered)
            {
                await WriteBlobAsync(roomId, MakeBlobName(s.SceneName), s.Bytes, creator);

                var ofThisScene = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var h in s.History)
                {
                    if (!ofThisScene.Add(h.DataBlob))
                    {
                        historySkipped++;
                        continue;
                    }
                    var hBytes = await ReadAllAsync(h.RoomEntry);
                    // Don't normalise historical blobs — they're a snapshot of
                    // exactly what rec.net served at the time, and replaying
                    // them through the normaliser would mutate the bytes
                    // in subtle ways that obscure provenance. The watch reads
                    // them via CDN just like a normal save, so the same
                    // protobuf parser applies anyway.
                    // Not "room_…": the restore list leaves those out as current saves.
                    var row = await WriteBlobAsync(
                        roomId: roomId,
                        blobName: takenHistoryNames.Add(h.DataBlob) ? h.DataBlob : $"save_{roomId}_{historyOrderIdx}_{h.DataBlob}",
                        bytes: hBytes,
                        uploaderPlayerId: h.SavedByAccountId ?? creator,
                        uploadedAt: h.CreatedAt,
                        subRoomId: historyOrderIdx);
                    var description = h.Description?.Trim() ?? string.Empty;
                    row.Description = description.Length > 512 ? description[..512] : description;
                    // It opens with the sub-room's scenery if that was its own.
                    // An id the sub-room doesn't have can't be delivered.
                    if (h.UnityAssetId is { Length: > 0 and <= 64 } asset && asset == s.StudioUnityAssetId) row.UnityAssetId = asset;
                    historyImported++;
                }
                historyOrderIdx++;
            }
            logger.LogInformation(
                "[zip-import] room='{Room}' history imports={Imported} (skipped={Skipped})",
                name, historyImported, historySkipped);
            // The same file can come as a preview, a polaroid and a sound's
            // neighbour; a blob name only gets one row.
            var claimed = existingHtrNames.Concat(existingPvNames).Concat(existingPolaroidNames).Concat(existingAssetBundleNames)
                .Concat(takenHistoryNames).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // HTR assets (shared content — keyed by hash, RoomId=0)
            foreach (var (hname, hentry) in allHtrAssets)
            {
                if (!claimed.Add(hname)) continue;
                var bytes = await ReadAllAsync(hentry);
                await WriteBlobAsync(0, hname, bytes, creator);
                htrAssetCount++;
            }
            // PV images (persistence-view previews; shared)
            foreach (var (pname, pentry) in allPvImages)
            {
                if (!claimed.Add(pname)) continue;
                var bytes = await ReadAllAsync(pentry);
                await WriteBlobAsync(0, pname, bytes, creator);
                pvImageCount++;
            }
            // Polaroids (placed in-world; watch fetches by bare hash).
            foreach (var (polName, polEntry) in allPolaroids)
            {
                if (!claimed.Add(polName)) continue;
                var bytes = await ReadAllAsync(polEntry);
                await WriteBlobAsync(0, polName, bytes, creator);
                polaroidCount++;
            }
            // Studio baked Unity asset bundles. Keep original filenames;
            // Studio save metadata points the 2023 client at
            // cdn.../room/<filename>.assetbundle.
            foreach (var (bundleName, bundleEntry) in allAssetBundles)
            {
                if (!claimed.Add(bundleName)) continue;
                var bytes = await ReadAllAsync(bundleEntry);
                await WriteBlobAsync(0, bundleName, bytes, creator);
                assetBundleCount++;
            }
            // Room-root opaque marker files (e.g. <hash>.meta — 6-byte
            // sentinel the exporter drops, purpose unclear but watching
            // for fetches just in case). Rename to room_<id>_<hash>.meta
            // so BlobRouter parks them in saves/room/<id>/ alongside the
            // versioned save snapshots — keeps every byte that belongs
            // to a specific room in one S3 folder.
            var rootMetaPrefix = $"{roomFolder}/";
            foreach (var (k, mentry) in entries.Where(kv =>
                kv.Key.StartsWith(rootMetaPrefix, StringComparison.OrdinalIgnoreCase)
                && !kv.Key[rootMetaPrefix.Length..].Contains('/')
                && kv.Key.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)))
            {
                var originalName = Path.GetFileName(k);
                var fname = $"room_{roomId}_{originalName}";
                if (await db.RoomDataBlobs.AnyAsync(b => b.BlobName == fname)) continue;
                var bytes = await ReadAllAsync(mentry);
                await WriteBlobAsync(roomId, fname, bytes, creator);
            }

            // Room image
            if (imageEntry is not null)
            {
                var bytes = await ReadAllAsync(imageEntry);
                var ext = Path.GetExtension(imageEntry.Name).ToLowerInvariant();
                if (string.IsNullOrEmpty(ext)) ext = ".jpg";
                imageBlobName = $"image_room_{roomId}{ext}";
                await WriteBlobAsync(0, imageBlobName, bytes, creator);
            }

            // Promo images (kept under their original hashed names so
            // the room's promo strip resolves them via img.* CDN).
            var promoPrefix = $"{roomFolder}/Promo/Image/";
            foreach (var (k, pentry) in entries.Where(kv => kv.Key.StartsWith(promoPrefix, StringComparison.OrdinalIgnoreCase)))
            {
                var fname = Path.GetFileName(k);
                if (!claimed.Add(fname) || await db.RoomDataBlobs.AnyAsync(b => b.BlobName == fname)) continue;
                var bytes = await ReadAllAsync(pentry);
                await WriteBlobAsync(0, fname, bytes, creator);
            }
            var studioPromoPrefix = $"{roomFolder}/photos/";
            foreach (var (k, pentry) in entries.Where(kv =>
                kv.Key.StartsWith(studioPromoPrefix, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileNameWithoutExtension(kv.Key).StartsWith("promo", StringComparison.OrdinalIgnoreCase)))
            {
                var fname = $"PromoImage_{Path.GetFileName(k)}";
                if (await db.RoomDataBlobs.AnyAsync(b => b.BlobName == fname)) continue;
                var bytes = await ReadAllAsync(pentry);
                await WriteBlobAsync(0, fname, bytes, creator);
            }

            db.Rooms.Add(new RoomEntity
            {
                Id = roomId,
                Name = name,
                Description = details.Description?.Trim() ?? $"Imported from zip ({ordered.Count} scenes)",
                CreatorPlayerId = creator,
                ImageName = imageBlobName,
                State = details.State ?? 0,
                Accessibility = details.Accessibility ?? 1,
                IsAGRoom = false,
                // Someone's dorm becomes a room like any other, or it would
                // be taken for the new owner's own dorm.
                IsDormRoom = false,
                IsStudioRoom = entries.ContainsKey(studioDetailsKey),
                IsRoomLinkedToRecRoomStudio = entries.ContainsKey(studioDetailsKey),
                StudioSessionId = details.RoomId?.ToString() ?? TryParseStudioId(ZipFileName(roomFolder))?.ToString() ?? string.Empty,
                CloningAllowed = details.CloningAllowed ?? true,
                SupportsLevelVoting = details.SupportsLevelVoting ?? false,
                SupportsVRLow = details.SupportsVRLow ?? true,
                SupportsMobile = details.SupportsMobile ?? false,
                SupportsScreens = details.SupportsScreens ?? true,
                SupportsWalkVR = details.SupportsWalkVR ?? true,
                SupportsTeleportVR = details.SupportsTeleportVR ?? true,
                AllowsJuniors = details.SupportsJuniors ?? true,
                RoomWarningMask = details.WarningMask ?? 0,
                CustomRoomWarning = details.CustomWarning ?? string.Empty,
                DisableMicAutoMute = details.DisableMicAutoMute ?? false,
                DisableRoomComments = details.DisableRoomComments ?? false,
                EncryptVoiceChat = details.EncryptVoiceChat ?? false,
                LocationReplicationId = entryLocation,
                TagsCsv = EnsureStudioTags(JoinTags(details.Tags), entries.ContainsKey(studioDetailsKey)),
                CheerCount = details.Stats?.CheerCount ?? 0,
                FavoriteCount = details.Stats?.FavoriteCount ?? 0,
                VisitCount = details.Stats?.VisitCount ?? 0,
                VisitorCount = details.Stats?.VisitorCount ?? 0,
                HotScore = 5.0,
                CurrentDataBlobName = MakeBlobName(entry.SceneName),
                CreatedAt = details.CreatedAt ?? DateTime.UtcNow,
            });

            int idx = 0;
            foreach (var s in ordered)
            {
                var bundleNames = StudioBundles.ToCsv(s.AssetBundles.Select(a => a.Name));
                if (!string.IsNullOrWhiteSpace(s.StudioUnityAssetId) && StudioBundles.AssetId(
                        s.StudioUnityAssetId, bundleNames, s.Manifest.CurrentSave?.SubRoomDataSaveId).Length == 0)
                    withoutScenery.Add(s.SceneName);
                var scene = new RoomSceneEntity
                {
                    RoomId = roomId,
                    OrderIndex = idx++,
                    Name = s.SceneName,
                    RoomSceneLocationId = BaseScenes.ForClient(s.Manifest.UnitySceneId) ?? entryLocation,
                    DataBlobName = MakeBlobName(s.SceneName),
                    StudioSubRoomDataSaveId = s.Manifest.CurrentSave?.SubRoomDataSaveId,
                    StudioUnityAssetId = s.StudioUnityAssetId ?? string.Empty,
                    StudioAssetBundleNamesCsv = bundleNames,
                    MaxPlayers = s.Manifest.MaxPlayers ?? 8,
                    IsSandbox = s.Manifest.IsSandbox ?? false,
                    CanMatchmakeInto = true,
                    DataModifiedAt = DateTime.UtcNow,
                };
                // The entrance follows the room, or nobody could come in.
                if (!ReferenceEquals(s, entry) && s.Manifest.Accessibility is { } accessibility) scene.SetAccessibility(accessibility);
                db.RoomScenes.Add(scene);
            }

            db.AdminActions.Add(new AdminActionEntity
            {
                AdminPlayerId = adminId,
                Action = "zip_import_room",
                TargetType = "room",
                TargetId = roomId,
                Reason = $"name={name} scenes={ordered.Count} entry={entry.SceneName} src={entrySource} " +
                         $"htr={htrAssetCount}new+{htrAlreadyInDbAtStart}existed " +
                         $"pv={pvImageCount}new+{pvAlreadyInDbAtStart}existed " +
                         $"polaroids={polaroidCount}new+{polaroidAlreadyInDbAtStart}existed " +
                         $"bundles={assetBundleCount}new+{assetBundleAlreadyInDbAtStart}existed",
            });
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }

        return new
        {
            name,
            ok = true,
            roomId,
            folder = roomFolder,
            sceneCount = ordered.Count,
            entryScene = entry.SceneName,
            entryDetectionSource = entrySource,
            missingScenes = missingScenes.Count > 0 ? missingScenes : null,
            scenesWithoutScenery = withoutScenery.Count > 0 ? withoutScenery : null,
            tags = details.Tags?.Select(t => t.Tag).Where(t => !string.IsNullOrWhiteSpace(t)).ToList(),
            imageBlob = string.IsNullOrEmpty(imageBlobName) ? null : imageBlobName,
            htrAssets = new
            {
                referenced = uniqueHtrNames.Count,
                newlyImported = htrAssetCount,
                alreadyInDb = htrAlreadyInDbAtStart,
            },
            pvImages = new
            {
                referenced = uniquePvNames.Count,
                newlyImported = pvImageCount,
                alreadyInDb = pvAlreadyInDbAtStart,
            },
            polaroids = new
            {
                referenced = uniquePolaroidNames.Count,
                newlyImported = polaroidCount,
                alreadyInDb = polaroidAlreadyInDbAtStart,
            },
            assetBundles = new
            {
                referenced = uniqueAssetBundleNames.Count,
                newlyImported = assetBundleCount,
                alreadyInDb = assetBundleAlreadyInDbAtStart,
            },
            history = new
            {
                referenced = allHistoryNames.Count,
                newlyImported = historyImported,
                alreadyInDb = historyAlreadyInDbAtStart,
                skipped = historySkipped,
            },
            // Legacy fields kept for back-compat with anything that
            // already reads them; new code should prefer htrAssets /
            // pvImages / polaroids above.
            htrAssetsImported = htrAssetCount,
            pvImagesImported = pvImageCount,
            stats = new
            {
                cheers = details.Stats?.CheerCount ?? 0,
                favorites = details.Stats?.FavoriteCount ?? 0,
                visitors = details.Stats?.VisitorCount ?? 0,
                visits = details.Stats?.VisitCount ?? 0,
            },
            scenes = ordered.Select((s, i) => new
            {
                orderIndex = i,
                name = s.SceneName,
                blobName = MakeBlobName(s.SceneName),
                bytes = s.Bytes.Length,
                rawBytes = s.RawBytes,
                normalized = s.NormalizedOk,
                unitySceneId = s.Manifest.UnitySceneId,
                isSandbox = s.Manifest.IsSandbox,
                maxPlayers = s.Manifest.MaxPlayers,
                htrAssets = s.HtrAssets.Count,
                pvImages = s.PvImages.Count,
                assetBundles = s.AssetBundles.Count,
            }),
        };
    }

    private async Task<(List<ResolvedSubroom> Resolved, List<string> Missing)> ResolveStudioDumpSubroomsAsync(
        string roomFolder,
        RoomDetailsDto details,
        string roomName,
        Dictionary<string, ZipArchiveEntry> entries,
        bool normalizeBlobs)
    {
        var resolvedScenes = new List<ResolvedSubroom>();
        var missingScenes = new List<string>();
        var rootPrefix = $"{roomFolder}/";
        var sceneFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rel in entries.Keys.Where(k => k.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                     .Select(k => k[rootPrefix.Length..]))
        {
            var slash = rel.IndexOf('/');
            if (slash <= 0) continue;
            var sceneFolder = rel[..slash];
            if (rel[(slash + 1)..].StartsWith("saves/", StringComparison.OrdinalIgnoreCase))
                sceneFolders.Add(sceneFolder);
        }

        foreach (var sceneFolderName in sceneFolders.OrderBy(StripStudioSuffix, StringComparer.OrdinalIgnoreCase))
        {
            var sceneName = StripStudioSuffix(sceneFolderName);
            var savesPrefix = $"{rootPrefix}{sceneFolderName}/saves/";
            var saves = new List<(long SaveId, HistorySidecarDto Sidecar, ZipArchiveEntry DataEntry)>();

            // A save is its __data.room; the .json next to it only describes it.
            const string dataSuffix = "__data.room";
            foreach (var (path, file) in entries.Where(kv =>
                kv.Key.StartsWith(savesPrefix, StringComparison.OrdinalIgnoreCase)
                && !kv.Key[savesPrefix.Length..].Contains('/')))
            {
                var fileName = path[savesPrefix.Length..];
                if (fileName.EndsWith(dataSuffix, StringComparison.OrdinalIgnoreCase) && long.TryParse(fileName[..^dataSuffix.Length], out var saveId))
                {
                    var sidecar = entries.TryGetValue($"{savesPrefix}{saveId}.json", out var jsonEntry)
                        ? await ReadJsonAsync<HistorySidecarDto>(jsonEntry) : null;
                    saves.Add((saveId, sidecar ?? new HistorySidecarDto(), file));
                }
                else if (fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && long.TryParse(fileName[..^5], out saveId)
                    && !entries.ContainsKey($"{savesPrefix}{saveId}{dataSuffix}"))
                    missingScenes.Add($"{sceneName} save {saveId} (missing {saveId}{dataSuffix})");
            }

            if (saves.Count == 0)
            {
                missingScenes.Add($"{sceneName} (no usable saves)");
                continue;
            }

            var current = saves.OrderBy(s => s.SaveId).Last();
            var subroomDetails = details.SubRooms?.FirstOrDefault(s =>
                (s.SubRoomId.HasValue && s.SubRoomId == (current.Sidecar.SubRoomId ?? TryParseStudioId(sceneFolderName)))
                || string.Equals(s.Name, sceneName, StringComparison.OrdinalIgnoreCase));
            var manifest = new SubRoomDto
            {
                SubRoomId = current.Sidecar.SubRoomId ?? subroomDetails?.SubRoomId ?? TryParseStudioId(sceneFolderName),
                UnitySceneId = subroomDetails?.UnitySceneId,
                Name = subroomDetails?.Name ?? sceneName,
                IsSandbox = subroomDetails?.IsSandbox ?? true,
                MaxPlayers = subroomDetails?.MaxPlayers ?? details.MaxPlayers ?? 8,
                Accessibility = subroomDetails?.Accessibility,
                CurrentSave = new CurrentSaveDto
                {
                    SubRoomDataSaveId = current.SaveId,
                    DataBlob = current.Sidecar.DataBlob ?? ZipFileName(current.DataEntry.FullName),
                },
            };

            var blobBytes = await ReadAllAsync(current.DataEntry);
            if (RoomBlobVersions.Damaged(blobBytes))
            {
                missingScenes.Add(sceneName + DamagedNote);
                continue;
            }
            var norm = roomBlobNormalizer.Normalize(blobBytes);
            var persistedBytes = normalizeBlobs ? norm.Bytes : blobBytes;

            var htrAssets = new List<(string Name, ZipArchiveEntry Entry)>();
            var pvImages = new List<(string Name, ZipArchiveEntry Entry)>();
            var polaroids = new List<(string Name, ZipArchiveEntry Entry)>();
            // Also those of saves that aren't in the zip: the newest save may
            // use the scenery of an older one that was left out.
            var assetBundles = entries
                .Where(kv => kv.Key.StartsWith(savesPrefix, StringComparison.OrdinalIgnoreCase)
                    && !kv.Key[savesPrefix.Length..].Contains('/')
                    && StudioBundles.Parse(kv.Key) is not null)
                .Select(kv => (Name: Path.GetFileName(kv.Key), Entry: kv.Value))
                .ToList();

            foreach (var save in saves)
            {
                var refPrefix = $"{savesPrefix}{save.SaveId}__ref_";
                foreach (var (path, assetEntry) in entries.Where(kv =>
                    kv.Key.StartsWith(refPrefix, StringComparison.OrdinalIgnoreCase)
                    && !kv.Key[refPrefix.Length..].Contains('/')))
                {
                    var assetName = path[refPrefix.Length..];
                    var ext = Path.GetExtension(assetName).ToLowerInvariant();
                    if (ext == ".htr")
                    {
                        htrAssets.Add((assetName, assetEntry));
                    }
                    else if (IsImageExt(ext))
                    {
                        if (assetName.StartsWith("PVImage_", StringComparison.OrdinalIgnoreCase))
                        {
                            pvImages.Add((assetName, assetEntry));
                            polaroids.Add((assetName["PVImage_".Length..], assetEntry));
                        }
                        else
                        {
                            pvImages.Add(($"PVImage_{assetName}", assetEntry));
                            polaroids.Add((assetName, assetEntry));
                        }
                    }
                }
            }

            var history = new List<HistorySave>();
            foreach (var save in saves.Where(s => s.SaveId != current.SaveId))
            {
                history.Add(new HistorySave(
                    DataBlob: !string.IsNullOrWhiteSpace(save.Sidecar.DataBlob)
                        ? save.Sidecar.DataBlob!
                        : ZipFileName(save.DataEntry.FullName),
                    RoomEntry: save.DataEntry,
                    SubRoomId: save.Sidecar.SubRoomId ?? manifest.SubRoomId,
                    SubRoomDataSaveId: save.SaveId,
                    UnityAssetId: save.Sidecar.UnityAssetId,
                    CreatedAt: save.Sidecar.CreatedAt,
                    Description: save.Sidecar.Description,
                    SavedByAccountId: save.Sidecar.SavedByAccountId));
            }

            resolvedScenes.Add(new ResolvedSubroom(
                Manifest: manifest,
                SceneName: sceneName,
                Bytes: persistedBytes,
                RawBytes: blobBytes.Length,
                NormalizedOk: norm.Normalized,
                StudioUnityAssetId: current.Sidecar.UnityAssetId,
                HtrAssets: htrAssets,
                PvImages: pvImages,
                Polaroids: polaroids,
                AssetBundles: assetBundles,
                History: history));

            logger.LogInformation(
                "[zip-import] studio-dump room='{Room}' scene='{Scene}' save={SaveId} raw={Raw:N0} normOutput={Norm:N0} persistedFrom={Source} htr={Htr} pv={Pv} polaroids={Pol} bundles={Bundles} history={History}",
                roomName, sceneName, current.SaveId, blobBytes.Length, norm.Bytes.Length,
                normalizeBlobs ? "normaliser" : "raw",
                htrAssets.Count, pvImages.Count, polaroids.Count, assetBundles.Count, history.Count);
        }

        return (resolvedScenes, missingScenes);
    }

    // ── Per-invention import ─────────────────────────────────────────

    private async Task<object> ImportInventionAsync(
        string folder,
        long creator,
        long adminId,
        Dictionary<string, ZipArchiveEntry> entries,
        bool replace)
    {
        // Invention.json
        var meta = await ReadJsonAsync<InventionJsonDto>(entries[$"{folder}/Invention.json"])
                   ?? new InventionJsonDto();
        InventionVersionDto version = entries.TryGetValue($"{folder}/InventionVersion.json", out var ve)
            ? await ReadJsonAsync<InventionVersionDto>(ve) ?? new InventionVersionDto()
            : new InventionVersionDto();
        InventionDetailsDto extras = entries.TryGetValue($"{folder}/InventionDetails.json", out var de)
            ? await ReadJsonAsync<InventionDetailsDto>(de) ?? new InventionDetailsDto()
            : new InventionDetailsDto();

        var name = !string.IsNullOrWhiteSpace(meta.Name) ? meta.Name!.Trim() : Path.GetFileName(folder);

        // Find the .inv blob — by manifest reference if present, else
        // first .inv file in the invention folder.
        ZipArchiveEntry? blobEntry = null;
        if (!string.IsNullOrWhiteSpace(version.BlobName)
            && entries.TryGetValue($"{folder}/{version.BlobName}", out var byManifest))
        {
            blobEntry = byManifest;
        }
        else
        {
            blobEntry = entries.FirstOrDefault(kv =>
                kv.Key.StartsWith($"{folder}/", StringComparison.OrdinalIgnoreCase)
                && kv.Key.EndsWith(".inv", StringComparison.OrdinalIgnoreCase)).Value;
        }
        if (blobEntry is null)
            return new { name, ok = false, error = "no_inv_blob", folder };

        // Image (optional)
        ZipArchiveEntry? imageEntry = null;
        if (!string.IsNullOrWhiteSpace(meta.ImageName)
            && entries.TryGetValue($"{folder}/{meta.ImageName}", out var byHash))
        {
            imageEntry = byHash;
        }
        else
        {
            imageEntry = entries.FirstOrDefault(kv =>
                kv.Key.StartsWith($"{folder}/InventionImage.", StringComparison.OrdinalIgnoreCase)).Value;
        }

        var blobBytes = await ReadAllAsync(blobEntry);
        var number = meta.CurrentVersionNumber ?? version.VersionNumber ?? 1;

        // Preserve the ORIGINAL Rec Room InventionId so the .room blob's
        // embedded invention references resolve. The watch's blob format
        // stores invention refs as `InventionId` longs (verified by
        // varint-scanning a known room blob); if we let EF auto-generate
        // a new Id, every invention-spawn reference inside the blob
        // points at a non-existent id → invention shape doesn't spawn →
        // big visible holes (floor missing, custom geometry absent, etc.).
        //
        // Skip the explicit-Id path when the json doesn't carry an
        // InventionId (corrupt exports) or when our local DB already has
        // a row with that id (cross-room collision: rare, but if a single
        // zip imports two rooms that both reference the same shared
        // invention with the same id, the second import would conflict —
        // fall back to auto-id and accept the lookup loss for that one).
        long? preservedId = null;
        if (meta.InventionId is long origId && origId > 0)
        {
            var taken = await db.Inventions.FirstOrDefaultAsync(x => x.Id == origId);
            // The same invention from an earlier import, or from another room
            // that uses it: a copy under a new number would help nobody.
            if (taken is not null && taken.ReplicationId == meta.ReplicationId?.Trim())
            {
                var newer = replace && number > taken.CurrentVersionNumber;
                if (newer)
                {
                    await using var update = await db.Database.BeginTransactionAsync();
                    await OneAtATimeAsync();
                    // Another import may have brought a newer one meanwhile.
                    await db.Entry(taken).ReloadAsync();
                    if (number <= taken.CurrentVersionNumber)
                        return new { name, ok = true, alreadyHere = true, updated = false, inventionId = taken.Id, folder };
                    await AddVersionAsync(taken, number, blobBytes, creator);
                    taken.UpdatedAt = meta.ModifiedAt ?? DateTime.UtcNow;
                    db.AdminActions.Add(new AdminActionEntity
                    {
                        AdminPlayerId = adminId,
                        Action = "zip_import_invention",
                        TargetType = "invention",
                        TargetId = taken.Id,
                        Reason = $"name={name} blob={taken.CurrentBlobName} bytes={blobBytes.Length} newer version",
                    });
                    await db.SaveChangesAsync();
                    await update.CommitAsync();
                }
                else if (number == taken.CurrentVersionNumber && !string.IsNullOrEmpty(taken.CurrentBlobName))
                {
                    var (bucket, key) = BlobRouter.Route(taken.CurrentBlobName);
                    if (replace || !await storage.ExistsAsync(bucket, key))
                        await storage.PutAsync(bucket, key, blobBytes, MimeFromName(taken.CurrentBlobName));
                }
                return new { name, ok = true, alreadyHere = true, updated = newer, inventionId = taken.Id, folder };
            }
            if (taken is null) preservedId = origId;
            else logger.LogWarning("[zip-import] invention id {Id} is another invention here; using auto-id (refs from .room blob may not resolve)", origId);
        }

        // The json has the room's number on rec.net, but the game asks for a
        // room's inventions by its number here. An imported room keeps the old
        // one in StudioSessionId. Without that room, the old number stays.
        var creationRoomId = meta.CreationRoomId;
        if (creationRoomId is { } original && original.ToString() is var session)
        {
            creationRoomId = await db.Rooms
                .Where(r => r.StudioSessionId == session && r.CreatorPlayerId == creator)
                .OrderByDescending(r => r.Id).Select(r => (long?)r.Id).FirstOrDefaultAsync() ?? original;
        }

        var entity = new InventionEntity
        {
            CreatorPlayerId = creator,
            ReplicationId = !string.IsNullOrWhiteSpace(meta.ReplicationId)
                ? meta.ReplicationId!.Trim()
                : Guid.NewGuid().ToString("N"),
            Name = name,
            Description = meta.Description?.Trim() ?? string.Empty,
            ImageName = string.Empty, // set below after we know the blob name
            IsAgInvention = meta.IsAgInvention ?? true,
            IsPublished = false,
            Permission = meta.Accessibility ?? 0,
            CreatorPermission = meta.CreatorPermission ?? 100,
            GeneralPermission = meta.GeneralPermission ?? 0,
            CurrentVersionNumber = number,
            NumPlayersHaveUsedInRoom = meta.NumPlayersHaveUsedInRoom ?? 0,
            CheerCount = meta.CheerCount ?? 0,
            CreationRoomId = creationRoomId,
            TagsCsv = JoinTags(extras.Tags),
            CreatedAt = meta.CreatedAt ?? DateTime.UtcNow,
            UpdatedAt = meta.ModifiedAt ?? DateTime.UtcNow,
            FirstPublishedAt = meta.FirstPublishedAt,
        };
        if (preservedId is long pid) entity.Id = pid;
        await using var tx = await db.Database.BeginTransactionAsync();
        db.Inventions.Add(entity);
        await db.SaveChangesAsync(); // gives it its number
        var blobName = await AddVersionAsync(entity, number, blobBytes, creator);

        string? imageBlobName = null;
        if (imageEntry is not null)
        {
            var bytes = await ReadAllAsync(imageEntry);
            var ext = Path.GetExtension(imageEntry.Name).ToLowerInvariant();
            if (string.IsNullOrEmpty(ext)) ext = ".jpg";
            imageBlobName = $"image_invention_{entity.Id}{ext}";
            entity.ImageName = imageBlobName;
            await WriteBlobAsync(0, imageBlobName, bytes, creator);
        }

        db.AdminActions.Add(new AdminActionEntity
        {
            AdminPlayerId = adminId,
            Action = "zip_import_invention",
            TargetType = "invention",
            TargetId = entity.Id,
            Reason = $"name={name} blob={blobName} bytes={blobBytes.Length}",
        });
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        logger.LogInformation(
            "[zip-import] invention id={Id} name={Name} bytes={Bytes:N0} image={Image}",
            entity.Id, name, blobBytes.Length, imageBlobName ?? "(none)");

        return new
        {
            name,
            ok = true,
            inventionId = entity.Id,
            folder,
            blobName,
            imageBlob = imageBlobName,
            bytes = blobBytes.Length,
            tags = extras.Tags?.Select(t => t.Tag).Where(t => !string.IsNullOrWhiteSpace(t)).ToList(),
        };
    }

    /// <summary>Stores a version and makes it the current one. The row is what
    /// <c>/api/inventions/v1/version</c> answers with; without it a room can't
    /// find the invention's file.</summary>
    private async Task<string> AddVersionAsync(InventionEntity invention, int number, byte[] bytes, long creator)
    {
        var blobName = $"invention_{invention.Id}_v{number}.dat";
        // A removed invention or an older import may have left the row.
        if (await db.RoomDataBlobs.FirstOrDefaultAsync(b => b.BlobName == blobName) is { } left) db.RoomDataBlobs.Remove(left);
        await db.SaveChangesAsync();
        await WriteBlobAsync(0, blobName, bytes, creator);
        invention.CurrentVersionNumber = number;
        invention.CurrentBlobName = blobName;
        if (await db.InventionVersions.FirstOrDefaultAsync(v => v.InventionId == invention.Id && v.VersionNumber == number) is { } row)
            row.BlobName = blobName;
        else
            db.InventionVersions.Add(new InventionVersionEntity
            {
                InventionId = invention.Id,
                ReplicationId = invention.ReplicationId ?? Guid.NewGuid().ToString("D"),
                VersionNumber = number,
                BlobName = blobName,
                // The archives don't say what it costs.
                InstantiationCost = 0,
                LightsCost = 0,
            });
        return blobName;
    }

    // ── Helpers ──────────────────────────────────────────────────────

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');

    private static string ZipFileName(string path)
    {
        var normalized = Normalize(path).TrimEnd('/');
        var slash = normalized.LastIndexOf('/');
        return slash >= 0 ? normalized[(slash + 1)..] : normalized;
    }

    private static string StripStudioSuffix(string name)
    {
        var marker = name.LastIndexOf("__", StringComparison.Ordinal);
        return marker > 0 && long.TryParse(name[(marker + 2)..], out _)
            ? name[..marker]
            : name;
    }

    private static long? TryParseStudioId(string name)
    {
        var marker = name.LastIndexOf("__", StringComparison.Ordinal);
        return marker > 0 && long.TryParse(name[(marker + 2)..], out var id) ? id : null;
    }

    private static bool IsImageExt(string ext) => ext.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" => true,
        _ => false,
    };

    private static bool HasStudioSaveEntries(string roomFolder, IEnumerable<string> paths)
    {
        var prefix = $"{roomFolder.TrimEnd('/')}/";
        return paths.Any(k =>
        {
            if (!k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !k.EndsWith("__data.room", StringComparison.OrdinalIgnoreCase))
                return false;
            var rel = k[prefix.Length..];
            var parts = rel.Split('/');
            return parts.Length == 3
                && parts[0].Contains("__", StringComparison.Ordinal)
                && string.Equals(parts[1], "saves", StringComparison.OrdinalIgnoreCase);
        });
    }

    private static ZipArchiveEntry? FindStudioPhotoEntry(
        string roomFolder,
        string? imageName,
        Dictionary<string, ZipArchiveEntry> entries)
    {
        var photosPrefix = $"{roomFolder}/photos/";
        if (!string.IsNullOrWhiteSpace(imageName))
        {
            var byImageName = entries.FirstOrDefault(kv =>
                kv.Key.StartsWith(photosPrefix, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Path.GetFileName(kv.Key), imageName, StringComparison.OrdinalIgnoreCase)).Value;
            if (byImageName is not null) return byImageName;

            var imageStem = Path.GetFileNameWithoutExtension(imageName);
            byImageName = entries.FirstOrDefault(kv =>
                kv.Key.StartsWith(photosPrefix, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Path.GetFileNameWithoutExtension(kv.Key), imageStem, StringComparison.OrdinalIgnoreCase)).Value;
            if (byImageName is not null) return byImageName;
        }

        return entries.FirstOrDefault(kv =>
            kv.Key.StartsWith(photosPrefix, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetFileNameWithoutExtension(kv.Key), "main", StringComparison.OrdinalIgnoreCase)).Value;
    }

    private static async Task<byte[]> ReadAllAsync(ZipArchiveEntry entry)
    {
        await using var s = entry.Open();
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms);
        return ms.ToArray();
    }

    private static async Task<T?> ReadJsonAsync<T>(ZipArchiveEntry entry)
    {
        await using var s = entry.Open();
        return await JsonSerializer.DeserializeAsync<T>(s, JsonOpts);
    }

    private static string JoinTags(List<TagDto>? tags)
    {
        if (tags is null || tags.Count == 0) return "community";
        var values = tags
            .Select(t => t.Tag?.Trim())
            .Where(t => !string.IsNullOrEmpty(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return values.Count > 0 ? string.Join(',', values!) : "community";
    }

    private static string EnsureStudioTags(string tagsCsv, bool isStudioDump)
    {
        if (!isStudioDump) return tagsCsv;
        var values = (tagsCsv ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (!values.Contains("community", StringComparer.OrdinalIgnoreCase))
            values.Add("community");
        if (!values.Contains("studio", StringComparer.OrdinalIgnoreCase))
            values.Add("studio");
        if (!values.Contains("developer", StringComparer.OrdinalIgnoreCase))
            values.Add("developer");
        return string.Join(',', values);
    }

    private sealed record ResolvedSubroom(
        SubRoomDto Manifest,
        string SceneName,
        byte[] Bytes,
        int RawBytes,
        bool NormalizedOk,
        string? StudioUnityAssetId,
        List<(string Name, ZipArchiveEntry Entry)> HtrAssets,
        List<(string Name, ZipArchiveEntry Entry)> PvImages,
        List<(string Name, ZipArchiveEntry Entry)> Polaroids,
        List<(string Name, ZipArchiveEntry Entry)> AssetBundles,
        List<HistorySave> History);

    /// <summary>One historical save under SubRooms/&lt;scene&gt;/History/.
    /// The .room blob bytes go into S3 under the original
    /// <see cref="DataBlob"/> filename so the watch's `Restore` UI can
    /// fetch them by name. The optional .json sidecar carries the
    /// original <see cref="CreatedAt"/> + provenance, which we mirror
    /// into <see cref="RoomDataBlobEntity.UploadedAt"/> so the in-game
    /// history list sorts in real chronological order.</summary>
    private sealed record HistorySave(
        string DataBlob,
        ZipArchiveEntry RoomEntry,
        long? SubRoomId,
        long? SubRoomDataSaveId,
        string? UnityAssetId,
        DateTime? CreatedAt,
        string? Description,
        long? SavedByAccountId);

    /// <summary>Decode RecNet's room-snapshot manifest <c>.meta</c> and
    /// return the entry-subroom index it encodes, or null if the file
    /// isn't shaped like one. The full <c>.proto</c> schema isn't part
    /// of the generated C# bindings, but the known-sample bytes are
    /// trivially small and parseable by hand:
    ///
    ///   10 01 1A 02 08 01
    ///   ┬──── ┬──────────
    ///   │     │
    ///   │     └─ field 3 (length-delimited), inner = { field 1 (varint) = 1 }
    ///   └─ field 2 (varint) = 1
    ///
    /// Empirically field 2 is the entry subroom INDEX into
    /// <c>RoomDetails.SubRooms[]</c> (0-based), and field 3's nested
    /// field 1 echoes the same value (probably "published version =
    /// 1"). We only need field 2 for the entry-selection decision.</summary>
    private static int? TryReadEntrySubroomIndexFromMeta(byte[] bytes)
    {
        if (bytes is null || bytes.Length == 0) return null;
        try
        {
            using var input = new CodedInputStream(bytes);
            while (!input.IsAtEnd)
            {
                var tag = input.ReadTag();
                var field = WireFormat.GetTagFieldNumber(tag);
                var wire = WireFormat.GetTagWireType(tag);
                if (field == 2 && wire == WireFormat.WireType.Varint)
                {
                    return (int)input.ReadInt64();
                }
                input.SkipLastField();
            }
        }
        catch
        {
            return null;
        }
        return null;
    }
}
