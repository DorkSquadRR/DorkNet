using DorkNet.Server.Auth;
using DorkNet.Server.Services.RoomImport;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DorkNet.Server.Controllers.Admin;

/// <summary>
/// Zips with rooms, straight from an admin's computer. The admin site sends
/// them in pieces and then works with them like with the archive
/// (<see cref="RoomArchiveController"/>); <c>zip-bulk-import</c> takes one in a
/// single request, for scripts.
/// </summary>
[ApiController]
[Route("api/admin/v1/rooms")]
[Authorize]
[AdminOnly]
public sealed class RoomZipImportController(RoomImporter importer, UploadedZips uploads) : ControllerBase
{
    private long AdminId => this.RequireCurrentPlayerId();

    /// <summary>POST <c>zip-bulk-import</c>: imports every room and invention in the
    /// zip as it is, without converting.</summary>
    [HttpPost("zip-bulk-import")]
    [DisableRequestSizeLimit]
    [RequestFormLimits(MultipartBodyLengthLimit = UploadedZips.LargestZip)]
    public async Task<IActionResult> ZipImport(
        [FromForm(Name = "archive")] IFormFile? archive,
        [FromForm(Name = "creatorPlayerId")] long? creatorPlayerId,
        [FromForm(Name = "normalizeBlobs")] bool? normalizeBlobs)
    {
        if (archive is null || archive.Length == 0)
            return BadRequest(new { error = "missing_archive" });
        await using var stream = archive.OpenReadStream();
        var outcome = await importer.ImportAsync(
            stream, archive.Length, creatorPlayerId ?? AdminId, AdminId, null, null, normalizeBlobs ?? false);
        return outcome.Success ? Ok(outcome.Payload) : BadRequest(outcome.Payload);
    }

    public sealed record UploadRequest(string FileName, long TotalBytes);

    /// <summary>POST <c>zip-upload-init</c>: makes room for a zip and returns its <c>uploadId</c>.</summary>
    [HttpPost("zip-upload-init")]
    public IActionResult Start([FromBody] UploadRequest body)
    {
        if (body.TotalBytes is <= 0 or > UploadedZips.LargestZip)
            return BadRequest(new { error = "invalid_size", maxBytes = UploadedZips.LargestZip, gotBytes = body.TotalBytes });
        return Ok(new { uploadId = uploads.Start(body.FileName ?? string.Empty, body.TotalBytes, AdminId).Id });
    }

    /// <summary>POST <c>zip-upload-chunk/{id}?offset=N</c>: the body is the piece
    /// at that place. Under 100 MB, the most Cloudflare lets through.</summary>
    [HttpPost("zip-upload-chunk/{id:guid}")]
    [RequestSizeLimit(100_000_000)]
    public async Task<IActionResult> Chunk(Guid id, [FromQuery] long offset, CancellationToken ct)
    {
        if (uploads.Find(id, AdminId) is not { } upload) return NotFound(new { error = "unknown_session" });
        if (offset < 0 || offset >= upload.Bytes || Request.ContentLength is not { } length || offset + length > upload.Bytes)
            return BadRequest(new { error = "bad_offset", offset, total = upload.Bytes });
        if (!upload.StartWriting()) return Conflict(new { error = "already_read" });
        try
        {
            await using var file = new FileStream(upload.ZipPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            file.Position = offset;
            await Request.Body.CopyToAsync(file, ct);
        }
        finally { upload.StopWriting(); }
        return Ok(new { uploadId = id, offset, total = upload.Bytes });
    }

    /// <summary>DELETE <c>zip-upload-abort/{id}</c>: throws an uploaded zip away.</summary>
    [HttpDelete("zip-upload-abort/{id:guid}")]
    public IActionResult Abort(Guid id)
    {
        if (uploads.Find(id, AdminId) is { } upload) uploads.DropUnused(upload);
        return Ok();
    }
}
