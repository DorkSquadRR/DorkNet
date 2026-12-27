using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Auth;
using DorkNet.Server.Data;
using DorkNet.Server.Services.Plex;

namespace DorkNet.Server.Controllers.API.Plex.V1;

/// <summary>
/// The Plex panel the client mod opens beside a Remote Video Player. Not part
/// of the original game. For players an admin allowed
/// (<c>PlayerEntity.CanUsePlex</c>) and admins; watching what someone else
/// picked needs neither this API nor the mod.
/// </summary>
[ApiController]
[Authorize]
[Route("api/plex/v1")]
public sealed class PlexPanelController(PlexService plex, PlexPanelService panels, DorkNetDbContext db) : ControllerBase
{
    /// <param name="State">The last answer's State; empty for the first screen.</param>
    /// <param name="Action">The tapped region's Action; empty to refresh.</param>
    /// <param name="Playback">The player's state: 0 stopped, 1 paused, 2 playing.</param>
    /// <param name="VideoUrl">The player's current "Video Url".</param>
    public sealed record PanelRequest(string? State, string? Action, PlexPlayback Playback, string? VideoUrl);

    private static readonly Lazy<string> Button = new(() => Convert.ToBase64String(PlexCanvas.LauncherButton()));

    /// <summary>GET api/plex/v1/status: whether this player gets the panel,
    /// and if so the picture (PNG) for the button that opens it.</summary>
    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var enabled = plex.IsConfigured && await AllowedAsync(ct);
        return Ok(new { Enabled = enabled, Button = enabled ? Button.Value : null });
    }

    /// <summary>POST api/plex/v1/panel: applies a tap and returns the next
    /// screen as a JPEG with its tappable regions (in Width × Height units).
    /// Play is set when the tap picked something: put Play.Url in the
    /// player's "Video Url" and start it.</summary>
    [HttpPost("panel")]
    [RequestSizeLimit(16 * 1024)]
    public async Task<IActionResult> Panel([FromBody] PanelRequest body, CancellationToken ct)
    {
        if (!plex.IsConfigured) return NotFound();
        if (!await AllowedAsync(ct)) return Forbid();
        var playback = Enum.IsDefined(body.Playback) ? body.Playback : PlexPlayback.Stopped;
        var panel = await panels.RenderAsync(body.State, body.Action, playback, body.VideoUrl, ct);
        return Ok(new
        {
            panel.State,
            Image = Convert.ToBase64String(panel.Image),
            PlexCanvas.Width,
            PlexCanvas.Height,
            panel.Regions,
            panel.Play,
        });
    }

    private Task<bool> AllowedAsync(CancellationToken ct)
    {
        var id = this.RequireCurrentPlayerId();
        return db.Players.AnyAsync(p => p.Id == id && (p.CanUsePlex || p.IsAdmin), ct);
    }
}
