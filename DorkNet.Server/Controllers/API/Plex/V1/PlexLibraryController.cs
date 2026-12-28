using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using DorkNet.Server.Auth;
using DorkNet.Server.Data;
using DorkNet.Server.Services;
using DorkNet.Server.Services.Plex;

namespace DorkNet.Server.Controllers.API.Plex.V1;

/// <summary>
/// The Plex library as data, for the video page the client mod adds to the
/// watch. Not part of the original game. For players an admin allowed
/// (<c>PlayerEntity.CanUsePlex</c>) and admins; <see cref="Status"/> and
/// <see cref="NowPlaying"/> answer everyone signed in, and watching what
/// someone else picked needs neither this API nor the mod.
/// </summary>
[ApiController]
[Authorize]
[Route("api/plex/v1")]
[PlexErrors]
public sealed class PlexLibraryController(
    PlexService plex, PlexLinks links, PlexHistory history, PlexRooms rooms, ServerSettingsService settings, DorkNetDbContext db) : ControllerBase
{
    private const int MaxPageSize = 100;
    private const int MaxResults = 40;
    private const int MaxQueryLength = 64;

    /// <param name="Id">For the other calls.</param>
    /// <param name="Title">What to write under the picture.</param>
    /// <param name="Detail">A second, shorter line; may be empty.</param>
    /// <param name="Poster">Whether there is a picture to ask for.</param>
    public sealed record Tile(long Id, string Title, string Detail, bool Poster);

    /// <param name="Wide">The pictures are 16:9 stills, not 2:3 posters.</param>
    /// <param name="Total">How many there are, for asking on.</param>
    public sealed record TilePage(bool Wide, int Total, IReadOnlyList<Tile> Items);

    public sealed record NowPlayingRequest(string? VideoUrl);

    /// <summary>GET api/plex/v1/status: whether this player may use the
    /// library, and whether room owners may play YouTube videos. 404 when
    /// there is neither.</summary>
    [HttpGet("status")]
    [PlexOpen]
    public async Task<IActionResult> Status(CancellationToken ct) =>
        Ok(new
        {
            Enabled = plex.IsConfigured && await PlexAccess.AllowedAsync(db, this.RequireCurrentPlayerId(), ct),
            YouTube = !await settings.IsYouTubeDisabledAsync(),
        });

    /// <summary>GET api/plex/v1/continue: what this player left part-way, and
    /// the next episodes of what they follow, last watched first.</summary>
    [HttpGet("continue")]
    public async Task<IActionResult> Continue(CancellationToken ct)
    {
        var items = await history.ContinueAsync(this.RequireCurrentPlayerId(), ct);
        return Ok(new TilePage(Wide: false, items.Count,
            items.Select(i => new Tile(i.Item.Id, PlexText.Name(i.Item), PlexText.Continue(i.Item, i.Left), i.Item.Poster is not null)).ToList()));
    }

    /// <summary>GET api/plex/v1/history: everything this player watched, last
    /// watched first, whoever picked it.</summary>
    [HttpGet("history")]
    public async Task<IActionResult> History(CancellationToken ct)
    {
        var items = await history.WatchedAsync(this.RequireCurrentPlayerId(), ct);
        return Ok(new TilePage(Wide: false, items.Count,
            items.Select(i => new Tile(i.Item.Id, PlexText.Name(i.Item), PlexText.History(i.Item, i.Left), i.Item.Poster is not null)).ToList()));
    }

    /// <summary>GET api/plex/v1/libraries</summary>
    [HttpGet("libraries")]
    public async Task<IActionResult> Libraries(CancellationToken ct) =>
        Ok((await plex.GetSectionsAsync(ct)).Select(s => new { s.Id, s.Title }));

    /// <summary>GET api/plex/v1/recent: newest first.</summary>
    [HttpGet("recent")]
    public async Task<IActionResult> Recent(CancellationToken ct)
    {
        var items = (await plex.GetRecentlyAddedAsync(MaxResults, ct)).Items;
        return Ok(Page(items, items.Count));
    }

    /// <summary>GET api/plex/v1/libraries/{id}/items?offset=&amp;count=</summary>
    [HttpGet("libraries/{id:long}/items")]
    public async Task<IActionResult> LibraryItems(long id, CancellationToken ct, int offset = 0, int count = 50)
    {
        if ((await plex.GetSectionsAsync(ct)).All(s => s.Id != id)) return NotFound();
        var page = await plex.GetSectionItemsAsync(id, Math.Max(0, offset), Math.Clamp(count, 1, MaxPageSize), ct);
        return Ok(Page(page.Items, page.Total));
    }

    /// <summary>GET api/plex/v1/search?q=</summary>
    [HttpGet("search")]
    public async Task<IActionResult> Search(CancellationToken ct, string q = "")
    {
        q = q.Trim();
        if (q.Length is < 2 or > MaxQueryLength) return Ok(Page([], 0));
        var found = await plex.SearchAsync(q, MaxResults, ct);
        return Ok(Page(found, found.Count));
    }

    /// <summary>GET api/plex/v1/items/{id}: Folder is true for a show or
    /// season, whose contents are at items/{id}/children. Position is where
    /// this player left off, in seconds; 0 to begin at the start.</summary>
    [HttpGet("items/{id:long}")]
    public async Task<IActionResult> Item(long id, CancellationToken ct)
    {
        if (await plex.GetItemAsync(id, ct) is not { } item) return NotFound();
        return Ok(new
        {
            item.Id,
            item.Title,
            // The page's heading: what this is part of, if anything.
            Heading = item.Type switch
            {
                "episode" => string.Join(" · ", Known(item.GrandparentTitle, item.ParentTitle)),
                "season" => item.FullTitle,
                _ => item.Title,
            },
            Facts = string.Join(" · ", Known(
                item.EpisodeCode, item.Year?.ToString(), item.Duration is TimeSpan d ? PlexText.Length(d) : null, item.ContentRating)),
            Summary = item.Summary ?? "",
            Folder = !item.IsVideo,
            CanPlay = plex.CanPlay(item),
            Wide = item.Type == "episode",
            Poster = Picture(item, item.Type == "episode") is not null,
            Position = item.IsVideo ? await history.PositionAsync(this.RequireCurrentPlayerId(), id, ct) : 0,
        });
    }

    /// <summary>GET api/plex/v1/items/{id}/children?offset=&amp;count=: a
    /// show's seasons or a season's episodes.</summary>
    [HttpGet("items/{id:long}/children")]
    public async Task<IActionResult> Children(long id, CancellationToken ct, int offset = 0, int count = 50)
    {
        if (await plex.GetItemAsync(id, ct) is not { IsVideo: false } item) return NotFound();
        var page = await plex.GetChildrenAsync(id, Math.Max(0, offset), Math.Clamp(count, 1, MaxPageSize), ct);
        return Ok(Page(page.Items, page.Total, wide: item.Type == "season", inside: true));
    }

    /// <summary>GET api/plex/v1/items/{id}/image?wide=&amp;large=: a JPEG.
    /// The sizes are fixed so clients can't make Plex scale to any other.</summary>
    [HttpGet("items/{id:long}/image")]
    public async Task<IActionResult> Image(long id, CancellationToken ct, bool wide = false, bool large = false)
    {
        if (await plex.GetItemAsync(id, ct) is not { } item || Picture(item, wide) is not { } path) return NotFound();
        var (width, height) = (wide, large) switch
        {
            (false, false) => (300, 450),
            (false, true) => (400, 600),
            (true, false) => (400, 225),
            (true, true) => (800, 450),
        };
        return await plex.GetImageAsync(path, width, height, ct) is { } jpeg ? File(jpeg, "image/jpeg") : NotFound();
    }

    /// <summary>POST api/plex/v1/items/{id}/play: the value to put in a
    /// Remote Video Player's "Video Url".</summary>
    [HttpPost("items/{id:long}/play")]
    public async Task<IActionResult> Play(long id, CancellationToken ct) =>
        await plex.GetItemAsync(id, ct) is { } item && plex.CanPlay(item)
            ? Ok(new PlexPlay(links.Create(id), item.FullTitle))
            : NotFound();

    /// <summary>POST api/plex/v1/nowplaying: the title a player's "Video Url"
    /// stands for, or null when it isn't one of our links. Any room owner may
    /// ask: the link, which only this server can sign, is what grants it.</summary>
    [HttpPost("nowplaying")]
    [RequestSizeLimit(4 * 1024)]
    [PlexOpen]
    public async Task<IActionResult> NowPlaying([FromBody] NowPlayingRequest body, CancellationToken ct) =>
        Ok(new
        {
            Title = links.Open(body.VideoUrl, allowExpired: true) switch
            {
                { Video: not null } link => rooms.Where(this.RequireCurrentPlayerId()) is var (instance, _) ? rooms.Name(instance, link) : null,
                { } link => (await plex.GetItemAsync(link.Title, ct))?.FullTitle,
                null => null,
            },
        });

    private static TilePage Page(IReadOnlyList<PlexItem> items, int total, bool wide = false, bool inside = false) =>
        new(wide, total, items.Select(i => new Tile(i.Id, PlexText.Name(i, inside), PlexText.Detail(i, inside), Picture(i, wide) is not null)).ToList());

    private static string? Picture(PlexItem item, bool wide) => wide ? item.Still : item.Poster;

    private static IEnumerable<string> Known(params string?[] parts) => parts.Where(p => !string.IsNullOrEmpty(p))!;
}

/// <summary>On what players without library access may call.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
internal sealed class PlexOpenAttribute : Attribute, IFilterMetadata;

/// <summary>404 without a Plex server, 403 without access, 503 while Plex
/// doesn't answer. What's open works without Plex, for YouTube videos.</summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class PlexErrorsAttribute : Attribute, IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var (controller, http) = ((ControllerBase)context.Controller, context.HttpContext);
        var open = context.Filters.OfType<PlexOpenAttribute>().Any();
        if (!http.RequestServices.GetRequiredService<PlexService>().IsConfigured
            && (!open || await http.RequestServices.GetRequiredService<ServerSettingsService>().IsYouTubeDisabledAsync()))
        {
            context.Result = controller.NotFound();
            return;
        }
        if (!open
            && !await PlexAccess.AllowedAsync(http.RequestServices.GetRequiredService<DorkNetDbContext>(),
                controller.RequireCurrentPlayerId(), http.RequestAborted))
        {
            context.Result = controller.Forbid();
            return;
        }
        var done = await next();
        if (done.Exception is not PlexUnavailableException) return;
        done.ExceptionHandled = true;
        done.Result = controller.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}
