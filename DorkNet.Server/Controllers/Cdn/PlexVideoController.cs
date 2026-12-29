using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using DorkNet.Server.Services;
using DorkNet.Server.Services.Plex;

namespace DorkNet.Server.Controllers.Cdn;

/// <summary>
/// <c>GET cdn.{apex}/video/plex/{link}.mp4</c>: what a Remote Video Player
/// opens after a pick in the watch. Its VideoPlayer sends no
/// Authorization header, so the signed link is the permission
/// (<see cref="PlexLinks"/>). A file the game can decode is passed through
/// from Plex; anything else is read from a <see cref="PlexConversion"/>. Both
/// have a fixed length and honour Range, which seeking and the client's
/// frame-based room sync need.
///
/// <c>?original=1</c> is the PC mod asking for its mpv player, which opens any
/// format: it gets the file as it is on the Plex server. Same link, same
/// title, so it opens nothing the plain address doesn't. When the room picked
/// a quality, the link says so and everyone gets that conversion. Subtitle
/// files are below the link, at <c>/subtitles/{id}</c>.
/// </summary>
[ApiController]
[AllowAnonymous]
public sealed class PlexVideoController(
    PlexService plex, PlexLinks links, PlexConversions conversions, ILogger<PlexVideoController> log) : ControllerBase
{
    private const int CopyBuffer = 128 * 1024;

    [HttpGet("/video/plex/{link}")]
    [HttpHead("/video/plex/{link}")]
    public async Task Get(string link, CancellationToken ct)
    {
        if (Opens(link) is not var (ratingKey, kbps, _, _))
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        try
        {
            var item = await plex.GetItemAsync(ratingKey, ct);
            if (item is null || !plex.CanPlay(item))
            {
                Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            var original = kbps == 0 && Request.Query["original"] == "1" ? plex.OriginalMedia(item) : null;
            Response.ContentType = original is null ? "video/mp4" : "application/octet-stream";
            Response.Headers.AcceptRanges = "bytes";
            // Never kept by a proxy: the link is private and films are large.
            Response.Headers.CacheControl = "private, no-store";
            if (kbps == 0 && (original ?? plex.DirectMedia(item)) is { } media) await PassThroughAsync(media, ct);
            else await ConvertAsync(ratingKey, kbps, ct);
        }
        catch (Exception ex) when (ex is PlexUnavailableException or PlexBusyException)
        {
            log.LogWarning("[plex] title {Title} not served: {Reason}", ratingKey, ex.Message);
            if (Response.HasStarted) HttpContext.Abort();
            else
            {
                Response.Clear();
                Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or HttpRequestException)
        {
            // The viewer seeked or left (normal), or Plex dropped the
            // connection mid-file: end this response so the player asks again.
            if (!ct.IsCancellationRequested) log.LogInformation("[plex] stream of title {Title} ended early: {Reason}", ratingKey, ex.Message);
            HttpContext.Abort();
        }
    }

    /// <summary>GET /video/plex/{link}/subtitles/{id}: a subtitle file that
    /// lies next to the linked title.</summary>
    [HttpGet("/video/plex/{link}/subtitles/{id:long}")]
    public async Task<IActionResult> Subtitles(string link, long id, CancellationToken ct)
    {
        if (Opens(link) is not var (ratingKey, _, _, _)) return NotFound();
        try
        {
            if (await plex.GetItemAsync(ratingKey, ct) is not { } item
                || plex.Tracks(item).FirstOrDefault(t => t.Id == id) is not { } track
                || await plex.GetSubtitlesAsync(track, ct) is not { } file) return NotFound();
            Response.Headers.CacheControl = "private, no-store";
            return File(file, "application/octet-stream");
        }
        catch (PlexUnavailableException) { return StatusCode(StatusCodes.Status503ServiceUnavailable); }
    }

    /// <summary>What a link opens on this host, or null.</summary>
    private PlexLink? Opens(string link)
    {
        var host = Request.Host.Host;
        return plex.IsConfigured
               && (DomainConfig.MatchesSubdomain(host, "cdn") || DomainConfig.MatchesSubdomain(host, "storage")
                   || DomainConfig.MatchesSubdomain(host, "data"))
            ? links.Open("plex/" + link) : null;
    }

    private async Task PassThroughAsync(PlexMedia media, CancellationToken ct)
    {
        using var upstream = await plex.OpenFileAsync(media, Request.Headers.Range.ToString(), ct);
        var status = (int)upstream.StatusCode;
        if (status is not (200 or 206 or 416)) throw new PlexUnavailableException($"Plex answered {status} for the file.");
        Response.StatusCode = status;
        var content = upstream.Content.Headers;
        if (content.ContentRange is not null) Response.Headers.ContentRange = content.ContentRange.ToString();
        if (status == 416) return;
        if (content.ContentLength is long length) Response.ContentLength = length;
        if (HttpMethods.IsHead(Request.Method)) return;
        await using var body = await upstream.Content.ReadAsStreamAsync(ct);
        await body.CopyToAsync(Response.Body, CopyBuffer, ct);
    }

    private async Task ConvertAsync(long ratingKey, int kbps, CancellationToken ct)
    {
        var conversion = await conversions.GetAsync(ratingKey, kbps, ct);
        var (from, to) = (0L, conversion.Length);
        // One plain range, the only kind video players send; else the whole file.
        if (Request.GetTypedHeaders().Range is { Ranges.Count: 1 } range && range.Unit == "bytes")
        {
            var r = range.Ranges.First();
            from = r.From ?? Math.Max(0, conversion.Length - (r.To ?? 0));
            to = r.From is null ? conversion.Length : Math.Min(conversion.Length - 1, r.To ?? long.MaxValue) + 1;
            if (from >= to)
            {
                Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                Response.Headers.ContentRange = new ContentRangeHeaderValue(conversion.Length).ToString();
                return;
            }
            Response.StatusCode = StatusCodes.Status206PartialContent;
            Response.Headers.ContentRange = new ContentRangeHeaderValue(from, to - 1, conversion.Length).ToString();
        }
        Response.ContentLength = to - from;
        if (HttpMethods.IsHead(Request.Method)) return;
        await conversions.CopyToAsync(conversion, ratingKey, kbps, Response.Body, from, to, ct);
    }
}
