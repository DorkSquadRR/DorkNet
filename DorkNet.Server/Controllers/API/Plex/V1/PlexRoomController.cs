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
/// it uses, whether everyone is at the same place, and what comes next. Not
/// part of the original game.
/// Play, pause and position aren't here: the video player synchronizes those
/// itself (see <see cref="PlexRooms"/>).
///
/// Every viewer's mod calls <see cref="Report"/> and, at the end of a video,
/// <see cref="Next"/>; whoever starts a title calls <see cref="Ready"/>.
/// Everyone in the room may <see cref="View"/> what's on. What it plays is up
/// to the room's owner and co-owners, with or without library access; they can
/// let everyone in the room pick tracks and quality (<see cref="Control"/>).
/// <see cref="Queue"/> is for players with library access: an owner adds to
/// the queue, anyone else suggests. YouTube videos (<see cref="YouTube"/>) are
/// for owners alone, unless an admin has turned them off; viewers' mods get
/// them from YouTube, so tracks and quality are not for the room to pick.
/// A video goes by the player's "Video Url", which only this server can sign.
/// </summary>
[ApiController]
[Authorize]
[Route("api/plex/v1/room")]
[PlexErrors]
[PlexOpen]
[RequestSizeLimit(8 * 1024)]
public sealed class PlexRoomController(
    PlexService plex, PlexLinks links, PlexRooms rooms, PlexHistory history, PlexUpNext upNext, PlexWatching watching,
    ServerSettingsService settings, DorkNetDbContext db) : ControllerBase
{
    private const int MaxScreens = 4;
    private const double MaxSeconds = 1_000_000;
    private const double AnnounceSeconds = 60; // before the end
    private const int MaxQueued = 50, MaxSuggestions = 3; // for a room, and from one player
    private const int MaxNameLength = 120; // of a YouTube video; YouTube allows 100
    private const int MaxSearches = 30, MaxAdded = 10; // of subtitles, for one player in an hour
    private static readonly HashSet<string> States = ["loading", "playing", "paused", "buffering", "failed"];

    /// <param name="Length">Of the whole video in seconds; 0 while unknown.</param>
    public sealed record Screen(string? VideoUrl, string? State, double Position, double Drift, bool AnyFormat, double Length = 0);
    public sealed record ReportRequest(IReadOnlyList<Screen?>? Screens);
    public sealed record ViewRequest(string? VideoUrl);

    /// <param name="Kind">"subtitles" or "sound".</param>
    /// <param name="Track">Its Id, or null for off (subtitles) or the usual one (sound).</param>
    public sealed record ChooseRequest(string? VideoUrl, string? Kind, long? Track);

    /// <param name="Kbps">One of the title's qualities, or 0 for the original.</param>
    public sealed record QualityRequest(string? VideoUrl, int Kbps);

    /// <param name="Language">Two letters, such as "en".</param>
    public sealed record FindSubtitlesRequest(string? VideoUrl, string? Language);

    /// <param name="Id">One the last search in this room found.</param>
    public sealed record AddSubtitlesRequest(string? VideoUrl, long Id);
    public sealed record ControlRequest(bool Everyone);

    /// <param name="Now">A press on "Play now", not the end of the video.</param>
    public sealed record NextRequest(string? VideoUrl, bool Now);
    public sealed record AutoplayRequest(string? VideoUrl, bool On);

    /// <param name="Title">A Plex title, or 0 with the next two.</param>
    /// <param name="Video">A YouTube video's id.</param>
    /// <param name="Name">What that is called.</param>
    public sealed record QueueRequest(long Title, string? Video = null, string? Name = null);
    public sealed record YouTubeRequest(string? Video, string? Name);

    /// <param name="Change">"accept" (a suggestion), "first" or "remove".</param>
    public sealed record QueueEditRequest(string? Entry, string? Change);

    /// <summary>POST api/plex/v1/room/report: how the caller's video players
    /// are doing; answers with the tracks the room picked for them and, in the
    /// last minute, the title that follows. Also remembers how far the caller
    /// got.</summary>
    [HttpPost("report")]
    public async Task<IActionResult> Report([FromBody] ReportRequest body, CancellationToken ct)
    {
        var me = this.RequireCurrentPlayerId();
        var screens = (body.Screens ?? []).Take(MaxScreens)
            .Select(s => (Screen: s, Link: links.Open(s?.VideoUrl, allowExpired: true)))
            .Where(s => s.Link is not null && States.Contains(s.Screen!.State ?? ""))
            .Select(s => (Screen: s.Screen!, Link: s.Link!.Value)).ToList();
        if (rooms.Where(me) is not var (instance, roomId)) return Ok(new { Screens = Array.Empty<object>() });
        var viewings = screens.Select(s => new PlexViewing(s.Link.Title, s.Screen.State!,
            Math.Clamp(s.Screen.Position, 0, MaxSeconds), Math.Clamp(s.Screen.Drift, -MaxSeconds, MaxSeconds), s.Screen.AnyFormat)).ToList();
        rooms.Heard(me, instance, viewings);
        var answers = new List<object>();
        foreach (var ((screen, link), viewing) in screens.Zip(viewings))
        {
            PlexUpNext.Upcoming? next = null;
            if (screen.State is "playing" or "paused")
                try
                {
                    await FinishAddingAsync(instance, link, ct);
                    if (link.Video is null)
                    {
                        await SavePlaceAsync(me, link.Title, viewing.Position, screen.Length, ct);
                        await watching.HeardAsync(instance, link.Title, viewing, ct);
                    }
                    if (screen.Length > 0 && screen.Length - screen.Position <= AnnounceSeconds)
                        next = await upNext.AnnounceAsync(instance, roomId, link, ct);
                }
                catch (PlexUnavailableException) { /* the tracks don't depend on it */ }
            var choice = rooms.Choice(instance, link);
            answers.Add(new { screen.VideoUrl, choice.Subtitles, choice.Sound, Next = next?.Title, NextVideo = next?.Queued?.Video });
        }
        return Ok(new { Screens = answers });
    }

    private async Task SavePlaceAsync(long playerId, long title, double position, double length, CancellationToken ct)
    {
        var library = plex.Library;
        var atEnd = length is > 0 and <= MaxSeconds && PlexHistory.IsWatched(TimeSpan.FromSeconds(length), position);
        // Not when an admin just picked another server: this may be of either.
        await rooms.SavePlaceAsync(playerId, library, title, position, atEnd, async () =>
            await plex.GetItemAsync(title, ct) is { } item && plex.Library == library
                ? await history.SaveAsync(playerId, library, item, position, ct) : null, ct);
    }

    /// <summary>POST api/plex/v1/room/ready: how many players are in the
    /// caller's room, how many of them say they have the title open, and how
    /// many of those have loaded it. Those who can't play it don't count as
    /// having it open: nobody waits for them.</summary>
    [HttpPost("ready")]
    public IActionResult Ready([FromBody] ViewRequest body)
    {
        if (links.Read(body.VideoUrl, allowExpired: true) is not long title) return NotFound();
        if (rooms.Where(this.RequireCurrentPlayerId()) is not var (instance, roomId)) return NotFound();
        var viewers = rooms.Viewers(instance, roomId, title).Values;
        return Ok(new
        {
            Players = viewers.Count(),
            Watching = viewers.Count(v => v is { State: not "failed" }),
            Ready = viewers.Count(v => v?.State is "playing" or "paused"),
        });
    }

    /// <summary>GET api/plex/v1/room/control: whether the room is the
    /// caller's, and whether everyone may control what's on in it.</summary>
    [HttpGet("control")]
    public async Task<IActionResult> Control(CancellationToken ct) =>
        Ok(new
        {
            Owner = await OwnedInstanceAsync(ct) is not null,
            Everyone = rooms.Where(this.RequireCurrentPlayerId()) is var (instance, _) && rooms.OpenToAll(instance),
        });

    /// <summary>POST api/plex/v1/room/control: an owner lets everyone in the
    /// room control what's on, or no longer. It holds for this instance.</summary>
    [HttpPost("control")]
    public async Task<IActionResult> SetControl([FromBody] ControlRequest body, CancellationToken ct)
    {
        if (await OwnedInstanceAsync(ct) is not var (instance, _)) return Forbid();
        return rooms.SetOpenToAll(instance, body.Everyone) ? Ok(new { body.Everyone }) : StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>POST api/plex/v1/room/view: a title's tracks, the ones picked,
    /// everyone in the room, and what comes next. Without a VideoUrl only the
    /// queue. For everyone in the room; only owners see what's suggested.</summary>
    [HttpPost("view")]
    public async Task<IActionResult> View([FromBody] ViewRequest body, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(body.VideoUrl) && links.Read(body.VideoUrl, allowExpired: true) is null) return NotFound();
        if (rooms.Where(this.RequireCurrentPlayerId()) is not var (instance, roomId)) return Forbid();
        var queue = await QueueAsync(instance, suggestions: await OwnedInstanceAsync(ct) is not null, ct);
        if (links.Open(body.VideoUrl, allowExpired: true) is not { } link)
            return Ok(new
            {
                Subtitles = Array.Empty<object>(), Sounds = Array.Empty<object>(), Subtitle = (long?)null, Sound = (long?)null, Adding = (object?)null,
                Qualities = Array.Empty<object>(), Quality = 0, Players = Array.Empty<object>(),
                Next = (object?)null, Autoplay = true, Queue = queue,
            });
        await FinishAddingAsync(instance, link, ct);
        var item = link.Video is null ? await plex.GetItemAsync(link.Title, ct) : null;
        if (item is null && link.Video is null) return NotFound();
        var tracks = item is null ? [] : plex.Tracks(item, converted: link.Kbps > 0);
        var choice = rooms.Choice(instance, link);
        var viewers = rooms.Viewers(instance, roomId, link.Title);
        var next = await upNext.FindAsync(instance, link, ct);
        var ids = viewers.Keys.ToList();
        var names = await db.Players.Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.DisplayName, p.Username }).ToListAsync(ct);
        return Ok(new
        {
            Subtitles = tracks.Where(t => t.IsSubtitles).Select(t => new { t.Id, t.Title, t.Detail }),
            Sounds = tracks.Where(t => !t.IsSubtitles).Select(t => new { t.Id, t.Title }),
            Subtitle = choice.Subtitles?.Id,
            Sound = choice.Sound?.Id,
            Adding = rooms.Adding(instance, link) is var (language, failed) ? new { Language = language, Failed = failed } : null,
            Qualities = item is null ? [] : plex.Qualities(item).Prepend(new PlexQuality(0, plex.OriginalQuality(item))),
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
            Next = next is null ? null : new { next.Title, Queued = next.Queued is not null },
            Autoplay = rooms.Autoplay(instance, link),
            Queue = queue,
        });
    }

    /// <summary>POST api/plex/v1/room/next: the link that follows this one,
    /// or the first of the queue when nothing is on. Url is null when nothing
    /// follows, or someone else in the room was just told to start it, and for
    /// anyone but the room's owners, whose mods needn't know that.</summary>
    [HttpPost("next")]
    public async Task<IActionResult> Next([FromBody] NextRequest body, CancellationToken ct)
    {
        PlexLink? link = links.Open(body.VideoUrl, allowExpired: true);
        if (link is null && !string.IsNullOrEmpty(body.VideoUrl)) return NotFound();
        var play = await OwnedInstanceAsync(ct) is var (instance, _)
            ? await upNext.TakeAsync(instance, this.RequireCurrentPlayerId(), link, live: links.Open(body.VideoUrl) is not null, asked: body.Now, ct)
            : null;
        return Ok(new { play?.Url, play?.Title });
    }

    /// <summary>POST api/plex/v1/room/youtube: the value to put in a player's
    /// "Video Url" for a YouTube video. For the room's owners.</summary>
    [HttpPost("youtube")]
    public async Task<IActionResult> YouTube([FromBody] YouTubeRequest body, CancellationToken ct)
    {
        if (YouTubeId.Number(body.Video) is not long number) return BadRequest();
        if (await settings.IsYouTubeDisabledAsync() || await OwnedInstanceAsync(ct) is not var (instance, _)) return Forbid();
        var name = NameOf(body.Name);
        rooms.SetName(instance, number, name);
        return Ok(new PlexPlay(links.CreateVideo(body.Video)!, name));
    }

    /// <summary>A video's name as one short line. It comes from a player.</summary>
    private static string NameOf(string? given)
    {
        var name = string.Join(' ', new string((given ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length > MaxNameLength) name = name[..(char.IsHighSurrogate(name[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength)];
        return name.Length > 0 ? name : "YouTube video";
    }

    /// <summary>POST api/plex/v1/room/autoplay: whether something may follow
    /// this video by itself. On until turned off, for this one video.</summary>
    [HttpPost("autoplay")]
    public async Task<IActionResult> Autoplay([FromBody] AutoplayRequest body, CancellationToken ct)
    {
        if (links.Open(body.VideoUrl, allowExpired: true) is not { } link) return NotFound();
        if (await OwnedInstanceAsync(ct) is not var (instance, _)) return Forbid();
        rooms.SetAutoplay(instance, link, body.On);
        return Ok(new { body.On });
    }

    /// <summary>POST api/plex/v1/room/queue: adds a title for the room to
    /// watch, or suggests it when the room isn't the caller's. A YouTube video
    /// only an owner can add. Result is "added", "suggested", "there"
    /// (already) or "full".</summary>
    [HttpPost("queue")]
    public async Task<IActionResult> Queue([FromBody] QueueRequest body, CancellationToken ct)
    {
        var me = this.RequireCurrentPlayerId();
        var suggested = await OwnedInstanceAsync(ct) is null;
        var title = body.Title;
        if (body.Video is not null)
        {
            if (YouTubeId.Number(body.Video) is not long number) return BadRequest();
            if (suggested || await settings.IsYouTubeDisabledAsync()) return Forbid();
            title = number;
        }
        else if (!await PlexAccess.AllowedAsync(db, me, ct)) return Forbid();
        else if (!plex.IsConfigured || await plex.GetItemAsync(title, ct) is not { } item || !plex.CanPlay(item)) return NotFound();
        if (rooms.Where(me) is not var (instance, _)) return NotFound();
        var result = "full";
        var stored = rooms.EditQueue(instance, queue =>
        {
            var known = queue.FirstOrDefault(q => q.Title == title);
            if (known is { Suggested: true } && !suggested)
            {
                // The owner wants it too.
                result = "added";
                return [.. queue.Where(q => q != known), known with { Suggested = false }];
            }
            result = known is not null ? "there"
                : queue.Count >= MaxQueued || suggested && queue.Count(q => q.Suggested && q.By == me) >= MaxSuggestions ? "full"
                : suggested ? "suggested" : "added";
            return result is "there" or "full" ? queue
                : [.. queue, new PlexQueued(Guid.NewGuid().ToString("N"), title, me, suggested,
                    body.Video, body.Video is null ? null : NameOf(body.Name))];
        });
        return stored ? Ok(new { Result = result }) : StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>POST api/plex/v1/room/queue/edit: takes a suggestion into the
    /// queue, moves an entry to its front, or removes one.</summary>
    [HttpPost("queue/edit")]
    public async Task<IActionResult> EditQueue([FromBody] QueueEditRequest body, CancellationToken ct)
    {
        if (body.Change is not ("accept" or "first" or "remove")) return BadRequest();
        if (await OwnedInstanceAsync(ct) is not var (instance, _)) return Forbid();
        var stored = rooms.EditQueue(instance, queue =>
        {
            if (queue.FirstOrDefault(q => q.Id == body.Entry) is not { } entry) return queue; // gone already
            var others = queue.Where(q => q != entry).ToList();
            return body.Change switch
            {
                "remove" => others,
                "first" => [entry with { Suggested = false }, .. others],
                _ => [.. others, entry with { Suggested = false }],
            };
        });
        return stored ? Ok(new { Queue = await QueueAsync(instance, suggestions: true, ct) }) : StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>GET api/plex/v1/room/suggestions: how many wait for an answer
    /// from the caller; 0 in a room that isn't theirs.</summary>
    [HttpGet("suggestions")]
    public async Task<IActionResult> Suggestions(CancellationToken ct) =>
        Ok(new
        {
            Count = rooms.Where(this.RequireCurrentPlayerId()) is var (instance, _)
                    && rooms.Queue(instance).Count(q => q.Suggested) is > 0 and var count
                    && await OwnedInstanceAsync(ct) is not null ? count : 0,
        });

    /// <summary>POST api/plex/v1/room/choose: picks a track for the room.</summary>
    [HttpPost("choose")]
    public async Task<IActionResult> Choose([FromBody] ChooseRequest body, CancellationToken ct)
    {
        if (links.Open(body.VideoUrl, allowExpired: true) is not { Video: null } link) return NotFound();
        if (body.Kind is not ("subtitles" or "sound")) return BadRequest();
        if (await ControlledInstanceAsync(ct) is not { } instance) return Forbid();
        PlexTrack? track = null;
        if (body.Track is long id)
        {
            if (await plex.GetItemAsync(link.Title, ct) is not { } item
                || plex.Tracks(item, converted: link.Kbps > 0).FirstOrDefault(t => t.Id == id && t.IsSubtitles == (body.Kind == "subtitles")) is not { } found)
                return NotFound();
            track = new PlexTrack(found.Id, found.Index);
        }
        // Subtitles on their way would replace this pick.
        return rooms.Choose(instance, link, choice => body.Kind == "subtitles" ? choice with { Subtitles = track, Adding = null } : choice with { Sound = track })
            ? Ok(new { Track = track?.Id }) : StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>POST api/plex/v1/room/subtitles/search: what Plex finds online
    /// for a title in one language, best first.</summary>
    [HttpPost("subtitles/search")]
    public async Task<IActionResult> FindSubtitles([FromBody] FindSubtitlesRequest body, CancellationToken ct)
    {
        if (links.Open(body.VideoUrl, allowExpired: true) is not { Video: null } link) return NotFound();
        if (body.Language is not { Length: 2 } language || !language.All(char.IsAsciiLetterLower)) return BadRequest();
        if (await ControlledInstanceAsync(ct) is not { } instance) return Forbid();
        if (!rooms.Allow("find-subtitles", this.RequireCurrentPlayerId(), MaxSearches, TimeSpan.FromHours(1)))
            return StatusCode(StatusCodes.Status429TooManyRequests);
        if (await plex.GetItemAsync(link.Title, ct) is not { } item) return NotFound();
        var found = await plex.FindSubtitlesAsync(item, language, ct);
        rooms.SetFound(instance, link.Title, new PlexFound(language, found));
        return Ok(new { Found = found });
    }

    /// <summary>POST api/plex/v1/room/subtitles/add: has Plex download one of
    /// those. It becomes the room's subtitles once Plex has it, unless someone
    /// picks others first; until then <see cref="View"/> says it's coming.
    /// Track is always null, for mods that expect the outcome here.</summary>
    [HttpPost("subtitles/add")]
    public async Task<IActionResult> AddSubtitles([FromBody] AddSubtitlesRequest body, CancellationToken ct)
    {
        if (links.Open(body.VideoUrl, allowExpired: true) is not { Video: null } link) return NotFound();
        if (await ControlledInstanceAsync(ct) is not { } instance) return Forbid();
        if (rooms.Found(instance, link.Title) is not { } search || search.Subtitles.FirstOrDefault(f => f.Id == body.Id) is not { } found
            || await plex.GetItemAsync(link.Title, ct) is not { } item) return NotFound();
        if (!rooms.Allow("add-subtitles", this.RequireCurrentPlayerId(), MaxAdded, TimeSpan.FromHours(1)))
            return StatusCode(StatusCodes.Status429TooManyRequests);
        // Of all versions: the room may change the quality before it's there.
        var before = await plex.SubtitleFilesAsync(link.Title, converted: true, ct);
        await plex.DownloadSubtitlesAsync(item, found, ct);
        return rooms.SetAdding(instance, link, search.Language, before.Select(t => t.Id))
            ? Ok(new { Track = (long?)null }) : StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>Turns subtitles on once Plex has downloaded them. Viewers'
    /// reports get here every few seconds, so nobody has to keep a page
    /// open for it.</summary>
    private async Task FinishAddingAsync(string instance, PlexLink link, CancellationToken ct)
    {
        if (rooms.TakeLook(instance, link) is not { } adding) return;
        // Another room can be adding to the same title.
        var added = (await plex.SubtitleFilesAsync(link.Title, converted: link.Kbps > 0, ct)).Where(t => !adding.Before.Contains(t.Id))
            .OrderByDescending(t => t.Language == adding.Language).ThenByDescending(t => t.Id).FirstOrDefault();
        if (added is not null) rooms.Added(instance, link, adding, new PlexTrack(added.Id, added.Index));
    }

    /// <summary>POST api/plex/v1/room/quality: the same title in another
    /// quality, as a new link for the room's player. It lasts no longer than
    /// the one given, so this is no way to keep a title open.</summary>
    [HttpPost("quality")]
    public async Task<IActionResult> Quality([FromBody] QualityRequest body, CancellationToken ct)
    {
        if (links.Open(body.VideoUrl) is not { Video: null } link) return NotFound();
        if (await ControlledInstanceAsync(ct) is not { } instance) return Forbid();
        if (await plex.GetItemAsync(link.Title, ct) is not { } item
            || body.Kbps != 0 && plex.Qualities(item).All(q => q.Kbps != body.Kbps)) return NotFound();
        var next = link with { Kbps = body.Kbps };
        if (next != link)
        {
            // The picked subtitles stay on where the other version has them
            // too. Those on their way are files of their own: it will.
            var (subtitles, _, adding) = rooms.Choice(instance, link);
            var has = subtitles is not null && plex.Tracks(item, converted: next.Kbps > 0).Any(t => t.IsSubtitles && t.Id == subtitles.Id);
            if (has || adding is not null)
                rooms.Choose(instance, next, choice => choice with { Subtitles = has ? subtitles : choice.Subtitles, Adding = adding });
            rooms.SetAutoplay(instance, next, rooms.Autoplay(instance, link));
        }
        return Ok(new { Url = links.Create(next) });
    }

    /// <summary>What plays first comes first, suggestions last. Titles gone
    /// from the library are left out.</summary>
    private async Task<IReadOnlyList<object>> QueueAsync(string instance, bool suggestions, CancellationToken ct)
    {
        var queue = (await upNext.QueueAsync(instance)).Where(q => suggestions || !q.Suggested).ToList();
        if (queue.Count == 0) return [];
        var titles = (await plex.GetItemsAsync(queue.Where(q => q.Video is null).Select(q => q.Title).ToList(), ct)).ToDictionary(i => i.Id, i => i.FullTitle);
        foreach (var video in queue.Where(q => q.Video is not null)) titles[video.Title] = video.Name ?? "";
        var ids = queue.Select(q => q.By).Distinct().ToList();
        var names = await db.Players.Where(p => ids.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.DisplayName.Length > 0 ? p.DisplayName : p.Username, ct);
        return queue.Where(q => titles.ContainsKey(q.Title)).OrderBy(q => q.Suggested)
            .Select(q => (object)new { q.Id, Title = titles[q.Title], By = names.GetValueOrDefault(q.By, ""), q.Suggested }).ToList();
    }

    /// <summary>The instance the caller is in, if they may control what's on:
    /// in their own room always, else while its owners let everyone.</summary>
    private async Task<string?> ControlledInstanceAsync(CancellationToken ct) =>
        await OwnedInstanceAsync(ct) is var (own, _) ? own
            : rooms.Where(this.RequireCurrentPlayerId()) is var (instance, _) && rooms.OpenToAll(instance) ? instance : null;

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
