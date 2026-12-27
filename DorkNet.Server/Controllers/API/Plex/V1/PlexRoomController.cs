using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Auth;
using DorkNet.Server.Data;
using DorkNet.Server.Services;
using DorkNet.Server.Services.Plex;

namespace DorkNet.Server.Controllers.API.Plex.V1;

/// <summary>
/// A room watching a Plex title together: which subtitles, sound and quality
/// it uses, and whether everyone is at the same place. Not part of the original game.
/// Play, pause and position aren't here: the video player synchronizes those
/// itself (see <see cref="PlexRooms"/>).
///
/// Every viewer's mod calls <see cref="Report"/>, and whoever starts a title
/// <see cref="Ready"/>. The other two are for the owner and co-owners of the
/// room they're in, with or without library access.
/// All of them take the player's "Video Url", which only this server can sign.
/// </summary>
[ApiController]
[Authorize]
[Route("api/plex/v1/room")]
[PlexErrors]
[PlexOpen]
[RequestSizeLimit(8 * 1024)]
public sealed class PlexRoomController(PlexService plex, PlexLinks links, PlexRooms rooms, DorkNetDbContext db) : ControllerBase
{
    private const int MaxScreens = 4;
    private const double MaxSeconds = 1_000_000;
    private static readonly HashSet<string> States = ["loading", "playing", "paused", "buffering", "failed"];

    public sealed record Screen(string? VideoUrl, string? State, double Position, double Drift, bool AnyFormat);
    public sealed record ReportRequest(IReadOnlyList<Screen?>? Screens);
    public sealed record ViewRequest(string? VideoUrl);

    /// <param name="Kind">"subtitles" or "sound".</param>
    /// <param name="Track">Its Id, or null for off (subtitles) or the usual one (sound).</param>
    public sealed record ChooseRequest(string? VideoUrl, string? Kind, long? Track);

    /// <param name="Kbps">One of the title's qualities, or 0 for the original.</param>
    public sealed record QualityRequest(string? VideoUrl, int Kbps);

    /// <summary>POST api/plex/v1/room/report: how the caller's video players
    /// are doing; answers with the tracks the room picked for them.</summary>
    [HttpPost("report")]
    public IActionResult Report([FromBody] ReportRequest body)
    {
        var me = this.RequireCurrentPlayerId();
        var screens = (body.Screens ?? []).Take(MaxScreens)
            .Select(s => (Screen: s, Link: links.Open(s?.VideoUrl, allowExpired: true)))
            .Where(s => s.Link is not null && States.Contains(s.Screen!.State ?? ""))
            .Select(s => (Screen: s.Screen!, Link: s.Link!.Value)).ToList();
        if (rooms.Where(me) is not var (instance, _)) return Ok(new { Screens = Array.Empty<object>() });
        rooms.Heard(me, instance, screens.Select(s => new PlexViewing(s.Link.Title, s.Screen.State!,
            Math.Clamp(s.Screen.Position, 0, MaxSeconds), Math.Clamp(s.Screen.Drift, -MaxSeconds, MaxSeconds), s.Screen.AnyFormat)).ToList());
        return Ok(new
        {
            Screens = screens.Select(s =>
            {
                var choice = rooms.Choice(instance, s.Link);
                return new { s.Screen.VideoUrl, choice.Subtitles, choice.Sound };
            }),
        });
    }

    /// <summary>POST api/plex/v1/room/ready: how many players are in the
    /// caller's room, how many of them say they have the title open, and how
    /// many of those have loaded it.</summary>
    [HttpPost("ready")]
    public IActionResult Ready([FromBody] ViewRequest body)
    {
        if (links.Read(body.VideoUrl, allowExpired: true) is not long title) return NotFound();
        if (rooms.Where(this.RequireCurrentPlayerId()) is not var (instance, roomId)) return NotFound();
        var viewers = rooms.Viewers(instance, roomId, title).Values;
        return Ok(new
        {
            Players = viewers.Count(),
            Watching = viewers.Count(v => v is not null),
            Ready = viewers.Count(v => v?.State is "playing" or "paused"),
        });
    }

    /// <summary>POST api/plex/v1/room/view: a title's tracks, the ones picked,
    /// and everyone in the room.</summary>
    [HttpPost("view")]
    public async Task<IActionResult> View([FromBody] ViewRequest body, CancellationToken ct)
    {
        if (links.Open(body.VideoUrl, allowExpired: true) is not { } link) return NotFound();
        if (await OwnedInstanceAsync(ct) is not var (instance, roomId)) return Forbid();
        if (await plex.GetItemAsync(link.Title, ct) is not { } item) return NotFound();
        var tracks = plex.Tracks(item, converted: link.Kbps > 0);
        var choice = rooms.Choice(instance, link);
        var viewers = rooms.Viewers(instance, roomId, link.Title);
        var ids = viewers.Keys.ToList();
        var names = await db.Players.Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.DisplayName, p.Username }).ToListAsync(ct);
        return Ok(new
        {
            Subtitles = tracks.Where(t => t.IsSubtitles).Select(t => new { t.Id, t.Title }),
            Sounds = tracks.Where(t => !t.IsSubtitles).Select(t => new { t.Id, t.Title }),
            Subtitle = choice.Subtitles?.Id,
            Sound = choice.Sound?.Id,
            Qualities = plex.Qualities(item).Prepend(new PlexQuality(0, plex.OriginalQuality(item))),
            Quality = link.Kbps,
            Players = names.Select(p => new { Name = p.DisplayName.Length > 0 ? p.DisplayName : p.Username, Viewing = viewers[p.Id] })
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(p => new
                {
                    p.Name,
                    State = p.Viewing?.State ?? "unknown",
                    Position = p.Viewing?.Position ?? 0,
                    Drift = p.Viewing?.Drift ?? 0,
                    AnyFormat = p.Viewing?.AnyFormat ?? false,
                }),
        });
    }

    /// <summary>POST api/plex/v1/room/choose: picks a track for the room.</summary>
    [HttpPost("choose")]
    public async Task<IActionResult> Choose([FromBody] ChooseRequest body, CancellationToken ct)
    {
        if (links.Open(body.VideoUrl, allowExpired: true) is not { } link) return NotFound();
        if (body.Kind is not ("subtitles" or "sound")) return BadRequest();
        if (await OwnedInstanceAsync(ct) is not var (instance, _)) return Forbid();
        PlexTrack? track = null;
        if (body.Track is long id)
        {
            if (await plex.GetItemAsync(link.Title, ct) is not { } item
                || plex.Tracks(item, converted: link.Kbps > 0).FirstOrDefault(t => t.Id == id && t.IsSubtitles == (body.Kind == "subtitles")) is not { } found)
                return NotFound();
            track = new PlexTrack(found.Id, found.Index);
        }
        var choice = rooms.Choice(instance, link);
        rooms.Choose(instance, link, body.Kind == "subtitles" ? choice with { Subtitles = track } : choice with { Sound = track });
        return Ok(new { Track = track?.Id });
    }

    /// <summary>POST api/plex/v1/room/quality: the same title in another
    /// quality, as a new link for the room's player. It lasts no longer than
    /// the one given, so this is no way to keep a title open.</summary>
    [HttpPost("quality")]
    public async Task<IActionResult> Quality([FromBody] QualityRequest body, CancellationToken ct)
    {
        if (links.Open(body.VideoUrl) is not { } link) return NotFound();
        if (await OwnedInstanceAsync(ct) is not var (instance, _)) return Forbid();
        if (await plex.GetItemAsync(link.Title, ct) is not { } item
            || body.Kbps != 0 && plex.Qualities(item).All(q => q.Kbps != body.Kbps)) return NotFound();
        var next = link with { Kbps = body.Kbps };
        // The picked subtitles stay on where the other version has them too.
        if (next != link && rooms.Choice(instance, link).Subtitles is { } subtitles
            && plex.Tracks(item, converted: next.Kbps > 0).Any(t => t.IsSubtitles && t.Id == subtitles.Id))
            rooms.Choose(instance, next, rooms.Choice(instance, next) with { Subtitles = subtitles });
        return Ok(new { Url = links.Create(next) });
    }

    /// <summary>The instance the caller is in, if the room is theirs to
    /// change: the same test as for the room's settings.</summary>
    private async Task<(string Instance, long RoomId)?> OwnedInstanceAsync(CancellationToken ct)
    {
        var me = this.RequireCurrentPlayerId();
        if (rooms.Where(me) is not var (instance, roomId)
            || await db.Rooms.AsNoTracking().FirstOrDefaultAsync(r => r.Id == roomId, ct) is not { } room) return null;
        var roles = await db.RoomRoles.AsNoTracking().Where(r => r.RoomId == roomId && r.PlayerId == me).ToListAsync(ct);
        return RoomRoleRules.CanEditRoom(room, roles, me) ? (instance, roomId) : null;
    }
}
