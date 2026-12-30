using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text.Json;
using DorkNet.Models.Notification;
using DorkNet.Server.Auth;
using DorkNet.Server.Binding;
using DorkNet.Server.Controllers.Match;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;

namespace DorkNet.Server.Controllers.API.PlayerEvents;

/// <summary>
/// api.rec.net/api/playerevents/v1|v2/* — create, browse, edit, RSVP and
/// broadcast for player-scheduled gatherings.
///
/// The 2023-03-21 client's event API surface is <c>RecNet.Runtime/CBKANFIOBCF</c>
/// (route literals at <c>CBKANFIOBCF.txt:161-4156</c>). Three wire types drive
/// nearly every handler here:
///   * <b>HPIOAGDJHDH</b> (PlayerEvent) — 17 keys, formatter
///     <c>HPMMKFGDAEC.txt:1139-1518</c>.
///   * <b>MDCBEPJCJPO</b> (PlayerEvent + <c>Tags:[{Tag,Type}]</c>) — formatter
///     <c>CENEMCMGDKG.txt:1191-1586</c>, tag entry keys
///     <c>PCMLHLIBLNJ.txt:191-218</c>.
///   * <b>PHHAKLPGNGC</b> (<c>{PlayerEvent,Result,TagModifyResult}</c>) —
///     formatter <c>EEAAGIJHLOJ.txt:267-326</c>, <c>TagModifyResult</c> keys
///     <c>ALJPHDEAHBK.txt:191-218</c>. Every v2 create/edit/delete/field
///     mutation deserialises this wrapper, so a flat event body leaves the
///     client's <c>PlayerEvent</c> null after a save.
/// </summary>
[ApiController]
[Authorize]
public class PlayerEventsController(
    DorkNetDbContext db,
    NotificationService notifications,
    SystemNotificationService systemNotifications,
    PlayerEventService events,
    ClubService clubs) : ControllerBase
{
    private long Me => this.RequireCurrentPlayerId();

    /// <summary>Who is looking, 0 when nobody is signed in.</summary>
    private long Viewer => this.CurrentPlayerId() ?? 0;

    /// <summary>The client's BNCFHOOCHAI, the ones the server gives. The
    /// <c>Result</c> of every change; the client shows its own text for it and
    /// leaves its copy of the event alone unless it is Success.</summary>
    public enum EventResult
    {
        Success = 0,
        DoesNotExist = 2,
        PlayerDoesNotExist = 3,
        RoomDoesNotExist = 4,
        PrivateEvent = 6,
        SomethingWentWrong = 7,
        PlayerAlreadyInvited = 10,
        EventDatesInvalid = 11,
        DoesNotOwnEvent = 19,
        InvalidClubPermissions = 21,
        SubRoomDoesNotExist = 23,
    }

    // ── Browse ───────────────────────────────────────────────────────────

    /// <summary>GET <c>api/playerevents/v2</c> (and <c>v1</c>) — upcoming
    /// events list, a BARE JSON array of PlayerEvent.
    ///
    /// The 2023 watch's Events tab reads the unversioned path: HIHEFBMPOGC
    /// returns <c>List&lt;HPIOAGDJHDH&gt;</c> and dispatches with verb 0
    /// (<c>CBKANFIOBCF.txt:1305</c>, route literal <c>:1304</c>). Only
    /// <c>[HttpPost]</c> was registered on <c>api/playerevents/v1</c>, so the
    /// whole tab 405'd.</summary>
    [HttpGet("api/playerevents/v2")]
    [HttpGet("api/playerevents/v1")]
    public async Task<ActionResult> ListUpcoming(
        [FromQuery] int skip = 0, [FromQuery] int take = 50)
    {
        skip = Math.Max(0, skip);
        take = Math.Clamp(take, 1, 100);
        var rows = await events.Listed()
            .Where(e => e.EndsAt > DateTime.UtcNow)
            .OrderBy(e => e.StartsAt)
            .Skip(skip)
            .Take(take)
            .ToListAsync();
        return Ok(await ToWireManyAsync(rows));
    }

    /// <summary>GET <c>api/playerevents/v1|v2/{id}</c>. The client calls this
    /// three ways — plain (NLEFILEAMIP → HPIOAGDJHDH) and with
    /// <c>?includeDetails=</c> / <c>?clubId=</c> (HLJBCGMONEH / OAKKDBLNKLG →
    /// MDCBEPJCJPO, query keys at
    /// <c>CBKANFIOBCF_NestedType_DEIBMMABHIK.txt:86,99</c>). Both DTOs are the
    /// same object, the detail one just adds <c>Tags</c>, and the Utf8Json
    /// formatters skip unknown keys — so we always emit the superset and no
    /// branch is needed.</summary>
    [HttpGet("api/playerevents/v2/{eventId:long}")]
    [HttpGet("api/playerevents/v1/{eventId:long}")]
    public async Task<ActionResult> GetOne(long eventId)
    {
        var ev = await events.VisibleTo(Viewer).FirstOrDefaultAsync(e => e.Id == eventId);
        if (ev is null) return NotFound();
        return Ok(await ToWireOneAsync(ev));
    }

    /// <summary>GET <c>api/playerevents/v1/search</c>. Query keys are
    /// <c>query</c>, <c>sort</c> and <c>scheduleFilter</c>
    /// (<c>CBKANFIOBCF_NestedType_IONCOJJGHNJ.txt:99,113,126</c>); the latter
    /// two are enums sent by name.</summary>
    [HttpGet("api/playerevents/v1/search")]
    public async Task<ActionResult> Search(
        [FromQuery] string? q = null,
        [FromQuery] string? query = null,
        [FromQuery] WireEventSort? sort = null,
        [FromQuery] WireEventSchedule? scheduleFilter = null,
        [FromQuery] int skip = 0,
        [FromQuery] int take = 50)
    {
        skip = Math.Max(0, skip);
        take = Math.Clamp(take, 1, 100);

        var rows = ApplyQuery(ApplyScheduleFilter(events.Listed(), scheduleFilter), q ?? query);
        var result = await ApplySort(rows, sort)
            .Skip(skip)
            .Take(take)
            .ToListAsync();
        return Ok(await ToWireManyAsync(result));
    }

    /// <summary>GET <c>api/playerevents/v1/searchlive</c> — "happening now".
    /// Separate handler from <see cref="Search"/> because the response element
    /// type differs: FIKHCEPDIBF returns <c>List&lt;CLDDIKOJMAM&gt;</c>, which
    /// is the PlayerEvent object plus <c>PlayerCount</c> (Int32) and
    /// <c>IsFull</c> (Boolean) — formatter <c>PDIFGFKAMBG.txt:1267,1294</c>.
    /// The players are the ones in the event's own instances.</summary>
    [HttpGet("api/playerevents/v1/searchlive")]
    public async Task<ActionResult> SearchLive(
        [FromQuery] string? q = null,
        [FromQuery] string? query = null,
        [FromQuery] int take = 50)
    {
        take = Math.Clamp(take, 1, 100);
        var rows = await ApplyQuery(ApplyScheduleFilter(events.Listed(), WireEventSchedule.Active), q ?? query)
            .OrderBy(e => e.StartsAt).Take(take).ToListAsync();
        var wire = await ToWireManyAsync(rows);
        for (var i = 0; i < rows.Count; i++)
        {
            var instances = events.Instances(rows[i]);
            wire[i]["PlayerCount"] = instances.Sum(l => l.PlayerIds.Count);
            wire[i]["IsFull"] = !rows[i].IsMultiInstance && instances.Any(IsFull);
        }
        return Ok(wire);
    }

    [HttpGet("api/playerevents/v1/room/{roomId:long}")]
    public async Task<ActionResult> ForRoom(long roomId)
    {
        var rows = await events.ListedFor(Viewer)
            .Where(e => e.RoomId == roomId && e.EndsAt > DateTime.UtcNow)
            .OrderBy(e => e.StartsAt)
            .Take(100)
            .ToListAsync();
        return Ok(await ToWireManyAsync(rows));
    }

    /// <summary>GET <c>api/playerevents/v1/club/{clubId}</c>. PHNEDJAPIKI
    /// returns IOKLNPFOLGI — an OBJECT
    /// <c>{Events:[PlayerEvent],ContinuationToken:String}</c>
    /// (<c>GHBIGGJKPFI.txt:203-238</c>), not a bare array, and passes
    /// <c>take</c> / <c>continuationToken</c> query params
    /// (<c>CBKANFIOBCF_NestedType_PKDDOCBDBIM.txt:80,89</c>). The token here is
    /// just the next skip offset; empty string means "no more pages" (the
    /// client's field is a plain String, so never emit null).</summary>
    [HttpGet("api/playerevents/v1/club/{clubId:long}")]
    public async Task<ActionResult> ForClub(
        long clubId,
        [FromQuery] int? take = null,
        [FromQuery] string? continuationToken = null)
    {
        var pageSize = Math.Clamp(take ?? 50, 1, 100);
        var skip = int.TryParse(continuationToken, out var parsed) && parsed > 0 ? parsed : 0;

        // Fetch one extra row to find out whether another page exists.
        var rows = await ClubEventsAsync(new[] { clubId }, skip, pageSize + 1);
        var hasMore = rows.Count > pageSize;
        if (hasMore) rows.RemoveAt(rows.Count - 1);

        return Ok(new
        {
            Events = await ToWireManyAsync(rows),
            ContinuationToken = hasMore ? (skip + pageSize).ToString() : string.Empty,
        });
    }

    /// <summary>GET <c>api/playerevents/v1/clubs</c> — events for a specific
    /// set of clubs. IEGLMOOPLED appends one repeated <c>id</c> query value per
    /// club (<c>CBKANFIOBCF_NestedType_LKJFABHPIAN.txt:59</c>); ignoring them
    /// returned every club's events and the watch could not bucket the list.
    /// </summary>
    [HttpGet("api/playerevents/v1/clubs")]
    [HttpPost("api/playerevents/v1/clubs")]
    public async Task<ActionResult> ClubEvents([FromQuery] int take = 100)
    {
        take = Math.Clamp(take, 1, 200);
        var clubIds = new List<long>();
        foreach (var value in Request.Query["id"]) AddDelimitedIds(clubIds, value);
        // The client switches to a POST form once the list gets long.
        if (Request.HasFormContentType)
            foreach (var value in (await Request.ReadFormAsync())["id"]) AddDelimitedIds(clubIds, value);
        var rows = await ClubEventsAsync(clubIds.Distinct().ToList(), 0, take);
        return Ok(await ToWireManyAsync(rows));
    }

    public sealed class EventBulkRequest
    {
        public List<long>? PlayerEventIds { get; set; }
        public List<long>? EventIds { get; set; }
        public List<long>? Ids { get; set; }
    }

    /// <summary>POST <c>api/playerevents/v1/bulk</c> — verb 2 at
    /// <c>CBKANFIOBCF.txt:660</c>; the form field is <c>Ids</c>
    /// (<c>CBKANFIOBCF_NestedType_PIKPJPBHOAC.txt:64</c>). GET is kept for the
    /// 2020 client, which puts the ids in the query string.</summary>
    [HttpPost("api/playerevents/v1/bulk")]
    [HttpGet("api/playerevents/v1/bulk")]
    public async Task<ActionResult> Bulk()
    {
        var ids = await ReadEventIdsAsync();
        if (ids.Count == 0) return Ok(Array.Empty<object>());
        var rows = await events.VisibleTo(Viewer)
            .Where(e => ids.Contains(e.Id))
            .ToListAsync();
        return Ok(await ToWireManyAsync(rows));
    }

    /// <summary>GET <c>api/playerevents/v1/tagfilters</c> — AKCLLEJNFFD reads
    /// three String lists: <c>PinnedFilters</c>, <c>PopularFilters</c> and
    /// <c>TrendingFilters</c> (<c>HMDONHHKKGA.txt:279-346</c>). A missing key
    /// leaves the list null and the chips UI NREs when it enumerates.</summary>
    [HttpGet("api/playerevents/v1/tagfilters")]
    public IActionResult TagFilters() => Ok(new
    {
        PinnedFilters = new[] { "game", "social", "competition", "class", "club" },
        PopularFilters = new[] { "game", "social", "competition", "class", "club" },
        TrendingFilters = new[] { "game", "social", "competition", "class", "club" },
    });

    /// <summary>GET <c>api/playerevents/v1/all</c> — the watch's
    /// <c>LocalPlayerEventInfo</c> fetch (caller's created + RSVP'd events).
    /// PCELKKHNPHJ is <c>{Created:[PlayerEvent], Responses:[COAGAJPELCG]}</c>
    /// (<c>ENJDEONHNMO.txt:191-218</c>) where each response entry is
    /// <c>{PlayerEvent, PlayerEventResponse}</c> (<c>HJKLIIPPPEM.txt:215-258</c>)
    /// — a flat response row leaves <c>PlayerEvent</c> null and the My Events
    /// page NREs.</summary>
    [HttpGet("api/playerevents/v1/all")]
    public async Task<ActionResult> AllPlayerEvents()
    {
        var pid = this.CurrentPlayerId();
        if (pid is not long me)
            return Ok(new { Created = Array.Empty<object>(), Responses = Array.Empty<object>() });
        return await AllForPlayerAsync(me);
    }

    [HttpGet("api/playerevents/v1/all/{accountId:long}")]
    public Task<ActionResult> AllPlayerEventsForAccount(long accountId)
        => AllForPlayerAsync(accountId);

    /// <summary>Somebody else's list has the events the caller could open.</summary>
    private async Task<ActionResult> AllForPlayerAsync(long playerId)
    {
        var created = await events.VisibleTo(Viewer)
            .Where(e => e.CreatorPlayerId == playerId)
            .OrderByDescending(e => e.StartsAt)
            .Take(200)
            .ToListAsync();

        var responses = await db.PlayerEventResponses
            .Where(r => r.PlayerId == playerId)
            .OrderByDescending(r => r.CreatedAt)
            .Take(200)
            .ToListAsync();

        // Each response entry embeds its own event, which may not be one the
        // caller created — pull those in too so PlayerEvent is never null.
        var createdIds = created.Select(e => e.Id).ToHashSet();
        var missingIds = responses.Select(r => r.EventId).Where(id => !createdIds.Contains(id)).Distinct().ToList();
        var extraEvents = new List<PlayerEventEntity>();
        if (missingIds.Count > 0)
            extraEvents = await events.VisibleTo(Viewer).Where(e => missingIds.Contains(e.Id)).ToListAsync();

        var all = created.Concat(extraEvents).ToList();
        var wire = await ToWireMapAsync(all);

        return Ok(new
        {
            Created = created.Select(e => wire[e.Id]).ToList(),
            Responses = responses
                .Where(r => wire.ContainsKey(r.EventId))
                .Select(r => new
                {
                    PlayerEvent = wire[r.EventId],
                    PlayerEventResponse = ResponseWire(r),
                })
                .ToList(),
        });
    }

    /// <summary>GET <c>api/playerevents/v1/{eventId}/responses</c> — the event
    /// detail page's attendee list. DFABBIDLDPE dispatches with verb 0
    /// (<c>CBKANFIOBCF.txt:1699</c>, route literal <c>:1689</c>) and reads
    /// <c>List&lt;JPIKCIGABBI&gt;</c>; the path was registered POST-only, so
    /// the list 405'd.</summary>
    [HttpGet("api/playerevents/v1/{eventId:long}/responses")]
    public async Task<ActionResult> ResponsesForEvent(long eventId)
    {
        var rows = await db.PlayerEventResponses
            .Where(r => r.EventId == eventId && events.VisibleTo(Viewer).Any(e => e.Id == eventId))
            .OrderBy(r => r.CreatedAt)
            .Take(500)
            .ToListAsync();
        return Ok(rows.Select(ResponseWire).ToList());
    }

    // ── Event instance browser ───────────────────────────────────────────

    /// <summary>GET <c>event/{eventId}/instances</c> — the "which instance of
    /// this event are my friends in" browser behind the event card's join
    /// button. Served from the MATCHMAKING-HOST root (no <c>api/</c> prefix),
    /// which is why it lives on an absolute route here even though the feature
    /// is a player-event one.
    ///
    /// Binary evidence: <c>Matchmaking+&lt;GetEventInstanceBrowser&gt;b__0</c>
    /// (<c>Matchmaking_NestedType_CBMHJMNIHNN.txt:14</c>) formats the literal
    /// <c>"event/{0}/instances"</c> at <c>:296</c> with <c>[rdi+16]</c> — the
    /// PlayerEventId off the HPIOAGDJHDH the lambda closes over — then news up
    /// BNDIAONDFFF with <c>rdx = 0</c> at <c>:124</c>, i.e.
    /// <c>BestHTTP.HTTPMethods.Get</c>. The declared return type is
    /// <c>FGLDKEJLAKB&lt;List&lt;PNDCMIMEJLD&gt;&gt;</c>, so the body is a BARE
    /// JSON ARRAY. PNDCMIMEJLD's getters (<c>PNDCMIMEJLD.txt:3-197</c>) are, in
    /// order, Int64/Int64/Int64/Boolean/DateTime/List&lt;Int32&gt;/String/Int32/
    /// Boolean/String = RoomInstanceId, RoomId, SubRoomId, IsFull, CreatedAt,
    /// PlayerIds, SubroomName, PlayerCount, HasModPresent, HashedInstanceId —
    /// byte-for-byte the SimpleRoomInstance the <c>room/{id}/instances</c>
    /// browser already returns (<c>Matchmaking.txt:14237</c> issues the room
    /// variant through the identical BNDIAONDFFF/verb-0 sequence). The last
    /// four are filled in locally on the watch and are not read back off the
    /// wire, so we emit the same six camelCase keys
    /// (<c>Controllers/Match/MatchController.cs:545-553</c>); the 2023 Utf8Json
    /// formatters carry a camelCase variant per key, so both client
    /// generations parse it.
    ///
    /// Only the event's own instances are listed. The room's other ones are not
    /// part of it.</summary>
    [HttpGet("/event/{eventId:long}/instances")]
    public async Task<IActionResult> EventInstances(long eventId)
    {
        var evt = await events.VisibleTo(Viewer).FirstOrDefaultAsync(e => e.Id == eventId);
        if (evt is null) return NotFound();
        return Ok(events.Instances(evt).Select(i => new
        {
            roomInstanceId = i.Room.RoomInstanceId,
            roomId = i.Room.RoomId,
            subRoomId = i.Room.WireSubRoomId,
            isFull = IsFull(i),
            // Nothing keeps when a live instance opened.
            createdAt = DateTime.UtcNow,
            playerIds = i.PlayerIds.Select(p => (int)p).ToArray(),
        }).ToList());
    }

    private static bool IsFull((RoomInstanceDto Room, List<long> PlayerIds) instance) =>
        instance.Room.MaxCapacity > 0 && instance.PlayerIds.Count >= instance.Room.MaxCapacity;

    // ── Wire shape ───────────────────────────────────────────────────────

    /// <summary>Wire shape verified against the client's Utf8Json formatter
    /// <c>HPMMKFGDAEC.txt:1139-1518</c> (and the details variant
    /// <c>CENEMCMGDKG.txt:1191-1586</c>): PascalCase keys <c>PlayerEventId,
    /// CreatorPlayerId, RoomId, SubRoomId, ClubId, Name, Description,
    /// ImageName, StartTime, EndTime, AttendeeCount, Accessibility,
    /// IsMultiInstance, SupportMultiInstanceRoomChat,
    /// DefaultBroadcastPermissions, CanRequestBroadcastPermissions,
    /// BroadcastingRoomInstanceId</c> — property types read off the getters in
    /// <c>HPIOAGDJHDH.txt</c>. Server-side we store some of these under other
    /// names (Title, StartsAt, EndsAt), so remap explicitly.</summary>
    private static Dictionary<string, object?> ToWire(PlayerEventEntity ev, int attendeeCount) => new()
    {
        ["PlayerEventId"] = ev.Id,
        ["CreatorPlayerId"] = (int)ev.CreatorPlayerId,
        ["RoomId"] = ev.RoomId,
        ["SubRoomId"] = ev.SubRoomId,
        ["ClubId"] = ev.ClubId,
        ["Name"] = ev.Title,
        ["Description"] = ev.Description,
        ["ImageName"] = ev.ImageName,
        ["StartTime"] = ev.StartsAt,
        ["EndTime"] = ev.EndsAt,
        ["AttendeeCount"] = attendeeCount,
        ["Accessibility"] = ev.Accessibility,
        ["IsMultiInstance"] = ev.IsMultiInstance,
        ["SupportMultiInstanceRoomChat"] = ev.SupportMultiInstanceRoomChat,
        ["DefaultBroadcastPermissions"] = ev.DefaultBroadcastPermissions,
        ["CanRequestBroadcastPermissions"] = ev.CanRequestBroadcastPermissions,
        ["BroadcastingRoomInstanceId"] = ev.BroadcastingRoomInstanceId,
        // MDCBEPJCJPO (the includeDetails DTO) is this same object plus
        // Tags:[{Tag,Type}] (entry keys PCMLHLIBLNJ.txt:191-218). The tagless
        // formatter skips unknown keys, so emitting Tags unconditionally is
        // inert there and saves branching on includeDetails. Type is the
        // KIKIEHKBHNM ordinal — we only ever store free-form tags, so 0.
        ["Tags"] = ev.Tags.Select(t => new { Tag = t, Type = 0 }).ToList(),
    };

    /// <summary>JPIKCIGABBI — <c>{PlayerEventResponseId, PlayerEventId,
    /// PlayerId(Int32), CreatedAt, Type}</c>, keys at
    /// <c>DDDLCGDEPNH.txt:395-502</c>, types off the getters in
    /// <c>JPIKCIGABBI.txt</c>.</summary>
    private static object ResponseWire(PlayerEventResponseEntity r) => new
    {
        PlayerEventResponseId = r.Id,
        PlayerEventId = r.EventId,
        PlayerId = (int)r.PlayerId,
        r.CreatedAt,
        Type = r.Response,
    };

    /// <summary>PHHAKLPGNGC — the wrapper every v2 mutation deserialises.
    /// </summary>
    private static object Wrapper(PlayerEventEntity ev, int attendeeCount) => new
    {
        PlayerEvent = ToWire(ev, attendeeCount),
        Result = (int)EventResult.Success,
        TagModifyResult = new { Result = 0, Tags = ev.Tags },
    };

    /// <summary>The same wrapper for a change that wasn't made.</summary>
    private IActionResult Refused(EventResult why) => Ok(new
    {
        PlayerEvent = (object?)null,
        Result = (int)why,
        TagModifyResult = new { Result = 0, Tags = Array.Empty<string>() },
    });

    private async Task<List<Dictionary<string, object?>>> ToWireManyAsync(IReadOnlyList<PlayerEventEntity> rows)
    {
        if (rows.Count == 0) return [];
        var counts = await AttendeeCountsAsync(rows.Select(r => r.Id).ToList());
        return rows.Select(r => ToWire(r, counts.GetValueOrDefault(r.Id))).ToList();
    }

    private async Task<Dictionary<long, Dictionary<string, object?>>> ToWireMapAsync(
        IReadOnlyList<PlayerEventEntity> rows) =>
        (await ToWireManyAsync(rows)).Zip(rows).ToDictionary(x => x.Second.Id, x => x.First);

    private async Task<Dictionary<string, object?>> ToWireOneAsync(PlayerEventEntity ev)
        => (await ToWireManyAsync(new[] { ev }))[0];

    private async Task<Dictionary<long, int>> AttendeeCountsAsync(IReadOnlyCollection<long> eventIds)
    {
        if (eventIds.Count == 0) return new Dictionary<long, int>();
        var ids = eventIds.ToList();
        var rows = await db.PlayerEventResponses
            .Where(r => ids.Contains(r.EventId) && r.Response == PlayerEventResponseEntity.Going)
            .GroupBy(r => r.EventId)
            .Select(g => new { EventId = g.Key, Count = g.Count() })
            .ToListAsync();
        return rows.ToDictionary(r => r.EventId, r => r.Count);
    }

    // ── Query shaping ────────────────────────────────────────────────────

    /// <summary>What was typed or picked in the search: words from the name or
    /// description, and #tags.</summary>
    private IQueryable<PlayerEventEntity> ApplyQuery(IQueryable<PlayerEventEntity> rows, string? query)
    {
        var words = (query ?? string.Empty).ToLowerInvariant()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var tag in words.Where(w => w.Length > 1 && w[0] == '#').Select(w => $",{w[1..]},"))
            rows = rows.Where(e => ("," + e.TagsCsv.ToLower() + ",").Contains(tag));
        foreach (var name in words.Where(w => w.Length > 1 && w[0] == '@').Select(w => w[1..]))
            rows = rows.Where(e => db.Players.Any(p => p.Id == e.CreatorPlayerId && p.Username.ToLower().StartsWith(name)));
        foreach (var name in words.Where(w => w.Length > 1 && w[0] == '^').Select(w => w[1..]))
            rows = rows.Where(e => db.Rooms.Any(r => r.Id == e.RoomId && r.Name.ToLower().StartsWith(name)));
        var text = string.Join(' ', words.Where(w => w[0] is not ('#' or '@' or '^')));
        return text.Length == 0 ? rows
            : rows.Where(e => e.Title.ToLower().Contains(text) || e.Description.ToLower().Contains(text));
    }

    /// <summary>The search panel's "happening now" / "upcoming" tabs. Without a
    /// filter, everything that has not ended yet.</summary>
    private static IQueryable<PlayerEventEntity> ApplyScheduleFilter(
        IQueryable<PlayerEventEntity> rows, WireEventSchedule? scheduleFilter)
    {
        var now = DateTime.UtcNow;
        return scheduleFilter switch
        {
            WireEventSchedule.Active => rows.Where(e => e.StartsAt <= now && e.EndsAt > now),
            WireEventSchedule.Upcoming => rows.Where(e => e.StartsAt > now),
            _ => rows.Where(e => e.EndsAt > now),
        };
    }

    /// <summary>Soonest first, or most attended first.</summary>
    private IQueryable<PlayerEventEntity> ApplySort(
        IQueryable<PlayerEventEntity> rows, WireEventSort? sort) => sort switch
    {
        WireEventSort.Attendance => rows
            .OrderByDescending(e => db.PlayerEventResponses.Count(r => r.EventId == e.Id && r.Response == PlayerEventResponseEntity.Going))
            .ThenBy(e => e.StartsAt),
        _ => rows.OrderBy(e => e.StartsAt),
    };

    /// <summary>The clubs' own events that the caller may know about.</summary>
    private Task<List<PlayerEventEntity>> ClubEventsAsync(
        IReadOnlyCollection<long> clubIds, int skip, int take) => events.ListedFor(Viewer)
            .Where(e => e.ClubId != null && clubIds.Contains(e.ClubId.Value) && e.EndsAt > DateTime.UtcNow)
            .OrderBy(e => e.StartsAt).ThenBy(e => e.Id).Skip(skip).Take(take).ToListAsync();

    // ── Create / edit (v2) ───────────────────────────────────────────────

    /// <summary>POST <c>api/playerevents/v2</c> — the 2023 create-event flow.
    /// KKMMBCDGFFN posts BIEFKAOABMP as a RawJsonForm body (verb 2 at
    /// <c>CBKANFIOBCF.txt:2390</c>) whose 14 keys are
    /// <c>RoomId, SubRoomId, ClubId, Name, Description, Tags, ImageName,
    /// StartTime, EndTime, Accessibility, IsMultiInstance,
    /// SupportMultiInstanceRoomChat, DefaultBroadcastPermissions,
    /// CanRequestBroadcastPermissions</c> (<c>ACKNGEEHHAE.txt:935-1234</c>),
    /// and reads the PHHAKLPGNGC wrapper back. Only <c>[HttpGet]</c> was
    /// registered on this path, so creating an event 405'd.</summary>
    [HttpPost("api/playerevents/v2")]
    public async Task<IActionResult> CreateV2()
    {
        var name = (await ReadStringFieldAsync("Name", "name", "title"))?.Trim() ?? string.Empty;
        if (name.Length == 0) return BadRequest("missing_name");

        var start = await ReadDateFieldAsync("StartTime", "startTime", "startsAt") ?? DateTime.UtcNow;
        var evt = new PlayerEventEntity
        {
            CreatorPlayerId = Me,
            RoomId = await ReadLongFieldAsync("RoomId", "roomId") ?? 0,
            Title = Clamp(name, 128),
            StartsAt = start,
            EndsAt = await ReadDateFieldAsync("EndTime", "endTime", "endsAt") ?? start.AddHours(1),
        };
        await ApplyBodyAsync(evt);
        if (await CheckAsync(evt, times: true, place: true, club: true) is { } why) return Refused(why);
        db.PlayerEvents.Add(evt);
        await db.SaveChangesAsync();
        await NotifyEventCreatedAsync(evt);
        return Ok(await WrapperAsync(evt));
    }

    private async Task<object> WrapperAsync(PlayerEventEntity ev) =>
        Wrapper(ev, (await AttendeeCountsAsync(new[] { ev.Id })).GetValueOrDefault(ev.Id));

    /// <summary>Whether an event can be like this, for the parts that are being
    /// changed. Null when it can.</summary>
    private async Task<EventResult?> CheckAsync(
        PlayerEventEntity evt, bool times = false, bool place = false, bool club = false)
    {
        if (times && (evt.EndsAt <= evt.StartsAt || evt.EndsAt <= DateTime.UtcNow)) return EventResult.EventDatesInvalid;
        if (place)
        {
            if (!await events.CanHostInAsync(evt.RoomId, evt.CreatorPlayerId)) return EventResult.RoomDoesNotExist;
            if (evt.SubRoomId is long sub)
            {
                var index = RoomSceneIds.ToOrderIndex(sub);
                // A room nobody saved yet has no rows, only its first sub-room.
                if (index > 0 && !await db.RoomScenes.AnyAsync(r => r.RoomId == evt.RoomId && r.OrderIndex == index))
                    return EventResult.SubRoomDoesNotExist;
            }
        }
        if (club && evt.ClubId is long clubId
            && (await clubs.GetByIdAsync(clubId) is not { } theirs || !await clubs.CanAsync(theirs, Me, p => p.CreateEvent)))
            return EventResult.InvalidClubPermissions;
        return null;
    }

    /// <summary>Saves a change, unless the event can't be like that, and tells
    /// the guests.</summary>
    private async Task<IActionResult> SaveAsync(
        PlayerEventEntity evt, bool times = false, bool place = false, bool club = false)
    {
        if (await CheckAsync(evt, times, place, club) is { } why) return Refused(why);
        evt.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await NotifyEventUpdatedAsync(evt);
        return Ok(await WrapperAsync(evt));
    }

    /// <summary>POST <c>api/playerevents/v2/{eventId}</c> — edit-event save.
    /// IOEJKIPJFOI posts the same BIEFKAOABMP body with verb 2
    /// (<c>CBKANFIOBCF.txt:2595</c>, route literal <c>:2579</c>); the path was
    /// GET-only, so editing 405'd.</summary>
    [HttpPost("api/playerevents/v2/{eventId:long}")]
    public async Task<IActionResult> EditV2(long eventId)
    {
        var evt = await GetOwnedEventAsync(eventId);
        if (evt is null) return Refused(EventResult.DoesNotOwnEvent);

        var name = (await ReadStringFieldAsync("Name", "name", "title"))?.Trim();
        if (!string.IsNullOrEmpty(name)) evt.Title = Clamp(name, 128);
        var (room, sub, clubBefore, starts, ends) = (evt.RoomId, evt.SubRoomId, evt.ClubId, evt.StartsAt, evt.EndsAt);
        if (await ReadLongFieldAsync("RoomId", "roomId") is long roomId and > 0) evt.RoomId = roomId;
        evt.StartsAt = await ReadDateFieldAsync("StartTime", "startTime", "startsAt") ?? evt.StartsAt;
        evt.EndsAt = await ReadDateFieldAsync("EndTime", "endTime", "endsAt") ?? evt.EndsAt;
        await ApplyBodyAsync(evt);
        return await SaveAsync(evt, times: (starts, ends) != (evt.StartsAt, evt.EndsAt),
            place: (room, sub) != (evt.RoomId, evt.SubRoomId), club: clubBefore != evt.ClubId);
    }

    /// <summary>Copies whatever subset of the BIEFKAOABMP body is present onto
    /// <paramref name="evt"/>. Absent keys are left alone, so this serves both
    /// create and edit.</summary>
    private async Task ApplyBodyAsync(PlayerEventEntity evt)
    {
        var body = await ReadBodyAsync();
        if (body.Fields.ContainsKey("SubRoomId"))
            evt.SubRoomId = await ReadIdFieldAsync("SubRoomId");
        if (body.Fields.ContainsKey("ClubId"))
            evt.ClubId = await ReadIdFieldAsync("ClubId");

        if (await ReadStringFieldAsync("Description") is { } description) evt.Description = Clamp(description.Trim(), 2000);
        if (await ReadStringFieldAsync("ImageName") is { } image) evt.ImageName = Clamp(image.Trim(), 128);
        if (WireEnum.Parse<WireAccessibility>(await ReadStringFieldAsync("Accessibility")) is int accessibility)
            evt.Accessibility = accessibility;
        evt.IsMultiInstance = await ReadBoolFieldAsync("IsMultiInstance") ?? evt.IsMultiInstance;
        evt.SupportMultiInstanceRoomChat = await ReadBoolFieldAsync(
            "SupportMultiInstanceRoomChat", "supportsMultiInstanceRoomChat") ?? evt.SupportMultiInstanceRoomChat;
        evt.DefaultBroadcastPermissions = ParseBroadcastPermissions(
            await ReadStringFieldAsync("DefaultBroadcastPermissions")) ?? evt.DefaultBroadcastPermissions;
        evt.CanRequestBroadcastPermissions = ParseBroadcastPermissions(
            await ReadStringFieldAsync("CanRequestBroadcastPermissions")) ?? evt.CanRequestBroadcastPermissions;
        evt.Tags = await ReadStringListFieldAsync("Tags") ?? evt.Tags;
    }

    // ── Create / RSVP (v1, shared with the 2020 client) ──────────────────

    public sealed record CreateEventRequest(
        string Title, string? Description, long RoomId,
        DateTime StartsAt, DateTime EndsAt, int Capacity);

    [HttpPost("api/playerevents/v1/create")]
    [HttpPost("api/playerevents/v1")]
    public async Task<ActionResult> Create([FromBody] CreateEventRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Title))
            return BadRequest("missing_title");
        var ev = new PlayerEventEntity
        {
            CreatorPlayerId = Me,
            RoomId = req.RoomId,
            Title = req.Title.Trim(),
            Description = (req.Description ?? string.Empty).Trim(),
            StartsAt = req.StartsAt,
            EndsAt = req.EndsAt > req.StartsAt ? req.EndsAt : req.StartsAt.AddHours(1),
            Capacity = Math.Max(0, req.Capacity),
        };
        db.PlayerEvents.Add(ev);
        await db.SaveChangesAsync();
        await NotifyEventCreatedAsync(ev);
        return Ok(await ToWireOneAsync(ev));
    }

    public sealed record RsvpRequest(int Response);

    [HttpPost("api/playerevents/v1/{eventId:long}/rsvp")]
    public async Task<ActionResult> Rsvp(long eventId, [FromBody] RsvpRequest body)
    {
        if (body.Response < 0 || body.Response > 2)
            return BadRequest("invalid_response");
        // Left as the historical shape on purpose: this route is 2020-only
        // (the 2023 client GETs .../responses and POSTs v1/respond instead),
        // so there is no 2023 DTO to match here.
        return await AnswerAsync(eventId, body.Response) == EventResult.Success
            ? Ok(new { EventId = eventId, PlayerId = Me, body.Response })
            : NotFound();
    }

    /// <summary>The caller's answer to an event.</summary>
    private async Task<EventResult> AnswerAsync(long eventId, int response)
    {
        if (response is < PlayerEventResponseEntity.Going or > PlayerEventResponseEntity.NotGoing)
            return EventResult.SomethingWentWrong;
        if (await db.PlayerEvents.FirstOrDefaultAsync(e => e.Id == eventId) is not { } evt) return EventResult.DoesNotExist;
        if (!await events.VisibleTo(Me).AnyAsync(e => e.Id == eventId)) return EventResult.PrivateEvent;

        var row = await db.PlayerEventResponses.FirstOrDefaultAsync(r => r.EventId == eventId && r.PlayerId == Me);
        if (row is null) db.PlayerEventResponses.Add(row = new PlayerEventResponseEntity { EventId = eventId, PlayerId = Me });
        row.Response = response;
        await db.SaveChangesAsync();
        await NotifyResponseChangedAsync(evt, row);
        return EventResult.Success;
    }

    /// <summary>POST <c>api/playerevents/v1/{eventId}/responses</c> —
    /// alternate RSVP route the 2020 watch uses for the response-list
    /// flow (older / sub-room view). Body is the same RsvpRequest
    /// as <c>v1/{id}/rsvp</c>; behaves identically. The 2023 client GETs this
    /// path instead — see <see cref="ResponsesForEvent"/>.</summary>
    [HttpPost("api/playerevents/v1/{eventId:long}/responses")]
    public Task<ActionResult> RespondList(long eventId, [FromBody] RsvpRequest body)
        => Rsvp(eventId, body);

    /// <summary>POST <c>api/playerevents/v1/respond</c> — set the caller's RSVP
    /// state. Two client generations share this route with different
    /// contracts:
    ///   * 2020.12 posts a form and reads a BARE int (DGOPHENCPOC); returning
    ///     an object throws InvalidCastException there — see
    ///     <c>recroom-2020-client-response-contracts.md</c>.
    ///   * 2023-03 posts a RawJsonForm body <c>{PlayerEventId, Type}</c>
    ///     (NKIFBKJALEJ, keys at <c>GFHNJMMBHFD.txt:203-238</c>; body build at
    ///     <c>CBKANFIOBCF_NestedType_NFCEOKLHDAG.txt:81-112</c>) and reads
    ///     CEKABGOIOAF, an OBJECT <c>{Result:int}</c>
    ///     (<c>GJJGDENPOAP.txt:139-150</c>).
    /// Branch the response shape on the body encoding the caller actually
    /// used — that is the only signal that distinguishes them.</summary>
    [HttpPost("api/playerevents/v1/respond")]
    public async Task<IActionResult> RespondForm()
    {
        var legacyForm = Request.HasFormContentType;
        var eventId = await ReadLongFieldAsync("PlayerEventId", "playerEventId", "EventId", "eventId");
        var response = await ReadIntFieldAsync("Type", "Response") ?? PlayerEventResponseEntity.Going;
        return RespondResult(legacyForm, await AnswerAsync(eventId ?? 0, response));
    }

    /// <summary>POST <c>api/playerevents/v1/deleteResponse</c> — drop the
    /// caller's RSVP row. Same two-generation split as
    /// <see cref="RespondForm"/>. The 2023 body is
    /// <c>JsonUtility.ToJson(RecNet.Events.DeleteResponseRequest)</c>
    /// (<c>CBKANFIOBCF_NestedType_MDJMHFHPOBO.txt:65-78</c>) whose single field
    /// is name-preserved: <c>public long PlayerEventId</c>
    /// (2023.06.21 <c>dump.cs:1291301</c>).</summary>
    [HttpPost("api/playerevents/v1/deleteResponse")]
    public async Task<IActionResult> DeleteResponseForm()
    {
        var legacyForm = Request.HasFormContentType;
        var eventId = await ReadLongFieldAsync("PlayerEventId", "playerEventId", "EventId", "eventId");
        if (await db.PlayerEvents.FirstOrDefaultAsync(e => e.Id == eventId) is not { } evt)
            return RespondResult(legacyForm, EventResult.DoesNotExist);

        var row = await db.PlayerEventResponses.FirstOrDefaultAsync(r => r.PlayerId == Me && r.EventId == evt.Id);
        if (row is null) return RespondResult(legacyForm, EventResult.Success);
        if (evt.Accessibility == (int)WireAccessibility.Private)
        {
            // Still invited: without the row they couldn't open it any more.
            row.Response = PlayerEventResponseEntity.Pending;
            await db.SaveChangesAsync();
            await NotifyResponseChangedAsync(evt, row);
            return RespondResult(legacyForm, EventResult.Success);
        }
        db.PlayerEventResponses.Remove(row);
        await db.SaveChangesAsync();
        // PlayerEventResponseDeleted "84" carries only PlayerEventId, and the
        // game drops its own player's answer on it: nobody else's business.
        await notifications.NotifyAsync(Me, PushNotificationId.PlayerEventResponseDeleted,
            new { PlayerEventId = evt.Id });
        return RespondResult(legacyForm, EventResult.Success);
    }

    private IActionResult RespondResult(bool legacyForm, EventResult result)
        => legacyForm ? Ok((int)result) : Ok(new { Result = (int)result });

    /// <summary>DELETE/POST <c>api/playerevents/v2/delete/{id}</c> — hard
    /// delete an event the caller created. GJMCEDALKJO dispatches with verb 2
    /// (<c>CBKANFIOBCF.txt:4166</c>, route literal <c>:4156</c>) and reads the
    /// PHHAKLPGNGC wrapper, so POST plus the wrapper body are both required;
    /// DELETE stays for the 2020 client.</summary>
    [HttpPost("api/playerevents/v2/delete/{id:long}")]
    [HttpDelete("api/playerevents/v2/delete/{id:long}")]
    public async Task<IActionResult> DeleteByPath(long id)
    {
        var evt = await db.PlayerEvents.FirstOrDefaultAsync(e => e.Id == id && e.CreatorPlayerId == Me);
        if (evt is null) return Refused(EventResult.DoesNotOwnEvent);

        // Counted before the rows go away: the wrapper still has to echo the
        // event that was deleted.
        var attendees = (await AttendeeCountsAsync(new[] { id })).GetValueOrDefault(id);
        var notify = await AttendeeIdsAsync(evt);

        db.PlayerEvents.Remove(evt);
        await db.PlayerEventResponses.Where(r => r.EventId == id).ExecuteDeleteAsync();
        await db.SaveChangesAsync();
        await NotifyEventDeletedAsync(id, notify);
        // The game puts the event from this answer back into its memory, after
        // the push took it out, and lists what isn't over yet.
        evt.StartsAt = evt.EndsAt = DateTime.UtcNow.AddDays(-1);
        return Ok(Wrapper(evt, attendees));
    }

    // ── Field mutations (v2) ─────────────────────────────────────────────
    // Every one of these is a PUT (verb 3, e.g. CBKANFIOBCF.txt:2744) whose
    // fields arrive as x-www-form-urlencoded, and every one returns the
    // PHHAKLPGNGC wrapper — a flat event body leaves the client's PlayerEvent
    // null right after a successful save. POST is kept alongside for the 2020
    // client.

    [HttpPost("api/playerevents/v2/{eventId:long}/name")]
    [HttpPut("api/playerevents/v2/{eventId:long}/name")]
    public async Task<IActionResult> UpdateName(long eventId)
    {
        var evt = await GetOwnedEventAsync(eventId);
        if (evt is null) return Refused(EventResult.DoesNotOwnEvent);
        var value = await ReadStringFieldAsync("name", "Name", "value");
        if (string.IsNullOrWhiteSpace(value)) return BadRequest("missing_name");
        evt.Title = Clamp(value.Trim(), 128);
        return await SaveAsync(evt);
    }

    [HttpPost("api/playerevents/v2/{eventId:long}/description")]
    [HttpPut("api/playerevents/v2/{eventId:long}/description")]
    public async Task<IActionResult> UpdateDescription(long eventId)
    {
        var evt = await GetOwnedEventAsync(eventId);
        if (evt is null) return Refused(EventResult.DoesNotOwnEvent);
        var value = await ReadStringFieldAsync("description", "Description", "value") ?? string.Empty;
        evt.Description = Clamp(value.Trim(), 2000);
        return await SaveAsync(evt);
    }

    /// <summary>PUT <c>api/playerevents/v2/{id}/room</c> — FPPNHCMPAKK sends
    /// <c>roomId</c> AND an optional <c>subRoomId</c>
    /// (<c>CBKANFIOBCF_NestedType_AKPPDNLCACI.txt:88,101</c>); dropping the
    /// latter meant the event never pointed at the sub-room the host picked.
    /// </summary>
    [HttpPost("api/playerevents/v2/{eventId:long}/room")]
    [HttpPut("api/playerevents/v2/{eventId:long}/room")]
    public async Task<IActionResult> UpdateRoom(long eventId)
    {
        var evt = await GetOwnedEventAsync(eventId);
        if (evt is null) return Refused(EventResult.DoesNotOwnEvent);
        var roomId = await ReadLongFieldAsync("roomId", "RoomId", "value");
        if (roomId is not long id || id <= 0) return BadRequest("missing_room");
        evt.RoomId = id;
        evt.SubRoomId = await ReadIdFieldAsync("subRoomId");
        return await SaveAsync(evt, place: true);
    }

    [HttpPost("api/playerevents/v2/{eventId:long}/time")]
    [HttpPut("api/playerevents/v2/{eventId:long}/time")]
    public async Task<IActionResult> UpdateTime(long eventId)
    {
        var evt = await GetOwnedEventAsync(eventId);
        if (evt is null) return Refused(EventResult.DoesNotOwnEvent);
        var start = await ReadDateFieldAsync("startTime", "StartTime", "startsAt", "StartsAt");
        var end = await ReadDateFieldAsync("endTime", "EndTime", "endsAt", "EndsAt");
        if (start is null && end is null) return BadRequest("missing_time");
        evt.StartsAt = start ?? evt.StartsAt;
        evt.EndsAt = end ?? evt.EndsAt;
        return await SaveAsync(evt, times: true);
    }

    [HttpPost("api/playerevents/v2/{eventId:long}/image")]
    [HttpPut("api/playerevents/v2/{eventId:long}/image")]
    public async Task<IActionResult> UpdateImage(long eventId)
    {
        var evt = await GetOwnedEventAsync(eventId);
        if (evt is null) return Refused(EventResult.DoesNotOwnEvent);
        var value = await ReadStringFieldAsync("imageName", "ImageName", "value") ?? string.Empty;
        evt.ImageName = Clamp(value.Trim(), 128);
        return await SaveAsync(evt);
    }

    [HttpPost("api/playerevents/v2/{eventId:long}/accessibility")]
    [HttpPut("api/playerevents/v2/{eventId:long}/accessibility")]
    public async Task<IActionResult> UpdateAccessibility(long eventId)
    {
        var evt = await GetOwnedEventAsync(eventId);
        if (evt is null) return Refused(EventResult.DoesNotOwnEvent);
        var value = WireEnum.Parse<WireAccessibility>(
            await ReadStringFieldAsync("accessibility", "Accessibility", "value"));
        if (value is not int accessibility) return BadRequest("missing_accessibility");
        evt.Accessibility = accessibility;
        return await SaveAsync(evt);
    }

    /// <summary>PUT <c>api/playerevents/v2/{id}/tags</c>. JHLMDMGELFD does NOT
    /// send form fields — it serialises <c>List&lt;String&gt;</c> straight into
    /// a RawJsonForm body, i.e. a BARE JSON ARRAY
    /// (<c>CBKANFIOBCF_NestedType_PNFGKCKCGEL.txt:63-81</c>). The old field
    /// reader only looked inside JSON objects, so every save stored an empty
    /// string and silently cleared the tags. The wrapper's
    /// <c>TagModifyResult.Tags</c> is what the client re-reads afterwards.
    /// </summary>
    [HttpPost("api/playerevents/v2/{eventId:long}/tags")]
    [HttpPut("api/playerevents/v2/{eventId:long}/tags")]
    public async Task<IActionResult> UpdateTags(long eventId)
    {
        var evt = await GetOwnedEventAsync(eventId);
        if (evt is null) return Refused(EventResult.DoesNotOwnEvent);
        var tags = await ReadStringListFieldAsync("tags", "Tags", "value") ?? new List<string>();
        evt.Tags = tags;
        return await SaveAsync(evt);
    }

    /// <summary>PUT <c>api/playerevents/v2/{id}/multiinstance</c>. IEGDKKAKHBD
    /// sends FOUR form fields — <c>isMultiInstance</c>,
    /// <c>supportsMultiInstanceRoomChat</c>, <c>defaultBroadcastPermissions</c>,
    /// <c>canRequestBroadcastPermissions</c>
    /// (<c>CBKANFIOBCF_NestedType_EONGJBMLEFO.txt:122-161</c>). The handler used
    /// to look for a field named <c>multiInstance</c>, which the client never
    /// sends, so the toggle always stored false and the other three were
    /// dropped. Note the request spells it "supports…" while the response key
    /// is "Support…" — both spellings are accepted here.</summary>
    [HttpPost("api/playerevents/v2/{eventId:long}/multiinstance")]
    [HttpPut("api/playerevents/v2/{eventId:long}/multiinstance")]
    public async Task<IActionResult> UpdateMultiInstance(long eventId)
    {
        var evt = await GetOwnedEventAsync(eventId);
        if (evt is null) return Refused(EventResult.DoesNotOwnEvent);

        evt.IsMultiInstance =
            await ReadBoolFieldAsync("isMultiInstance", "IsMultiInstance", "multiInstance", "value") ?? false;
        evt.SupportMultiInstanceRoomChat =
            await ReadBoolFieldAsync("supportsMultiInstanceRoomChat", "supportMultiInstanceRoomChat",
                "SupportMultiInstanceRoomChat") ?? false;
        // These two are boxed enums (typeof(AKFCIMLMAKA) at
        // CBKANFIOBCF_NestedType_EONGJBMLEFO.txt:117-165), and a boxed non-string
        // field goes through Object.ToString (BNDIAONDFFF.txt:947, ISIL 107-110),
        // so they arrive as member NAMES. int.TryParse failed on every one and
        // the settings were always stored as 0.
        evt.DefaultBroadcastPermissions = ParseBroadcastPermissions(
            await ReadStringFieldAsync("defaultBroadcastPermissions", "DefaultBroadcastPermissions"))
            ?? evt.DefaultBroadcastPermissions;
        evt.CanRequestBroadcastPermissions = ParseBroadcastPermissions(
            await ReadStringFieldAsync("canRequestBroadcastPermissions", "CanRequestBroadcastPermissions"))
            ?? evt.CanRequestBroadcastPermissions;

        return await SaveAsync(evt);
    }

    /// <summary>PUT <c>api/playerevents/v2/{id}/club</c>. JLHJHGANFDM takes a
    /// <c>Nullable&lt;Int64&gt;</c> and boxes it into the single form field
    /// <c>clubId</c> (<c>CBKANFIOBCF_NestedType_DJLDOCJBFPO.txt:60-71</c>) — a
    /// null therefore arrives as an absent/empty field, which is the client's
    /// only way to DETACH the club. Rejecting that with 400 made detaching
    /// impossible.</summary>
    [HttpPost("api/playerevents/v2/{eventId:long}/club")]
    [HttpPut("api/playerevents/v2/{eventId:long}/club")]
    public async Task<IActionResult> UpdateClub(long eventId)
    {
        var evt = await GetOwnedEventAsync(eventId);
        if (evt is null) return Refused(EventResult.DoesNotOwnEvent);

        evt.ClubId = await ReadIdFieldAsync("clubId", "value");
        return await SaveAsync(evt, club: true);
    }

    [HttpDelete("api/playerevents/v1/{eventId:long}")]
    public async Task<ActionResult> Delete(long eventId)
    {
        var ev = await db.PlayerEvents.FirstOrDefaultAsync(e => e.Id == eventId);
        if (ev is null) return NotFound();
        if (ev.CreatorPlayerId != Me) return Forbid();
        var notify = await AttendeeIdsAsync(ev);
        db.PlayerEvents.Remove(ev);
        // Cascade-clean the responses; SQLite has no FK cascade
        // configured here so do it manually.
        var responses = db.PlayerEventResponses.Where(r => r.EventId == eventId);
        db.PlayerEventResponses.RemoveRange(responses);
        await db.SaveChangesAsync();
        await NotifyEventDeletedAsync(eventId, notify);
        return Ok();
    }

    // ── Bulk-invite ──────────────────────────────────────────────────────

    public sealed class BulkInviteRequest
    {
        public long PlayerEventId { get; set; }
        public List<int>? InvitedPlayerIds { get; set; }
    }

    /// <summary>POST <c>/api/playerevents/v1/bulkInvite</c>. Request is
    /// <c>JsonUtility.ToJson(RecNet.Events.BulkInviteRequest)</c> —
    /// name-preserved fields <c>PlayerEventId</c> / <c>InvitedPlayerIds</c>
    /// (2023.06.21 <c>dump.cs:1288323-1288324</c>, body build at
    /// <c>CBKANFIOBCF_NestedType_MIKAHKKCIEE.txt:69-96</c>). Response is
    /// IDELKAJIOLI <c>{FailedInvites, Result}</c>
    /// (<c>GAODOHODBDE.txt:203-238</c>) where each failed entry is
    /// <c>{InvitedPlayerId, Result}</c> (<c>MOJLGDKFECO.txt:203-238</c>) — the
    /// entries used to be <c>{PlayerId, Error}</c> and deserialised as all
    /// defaults. Error paths return the same JSON shape rather than a
    /// NotFound()/Forbid() body the client cannot parse.</summary>
    [HttpPost("api/playerevents/v1/bulkInvite")]
    public async Task<IActionResult> BulkInvite([FromBody] BulkInviteRequest req)
    {
        if (req?.InvitedPlayerIds is null || req.InvitedPlayerIds.Count == 0)
            return Ok(new { FailedInvites = Array.Empty<object>(), Result = 0 });

        if (await db.PlayerEvents.FirstOrDefaultAsync(e => e.Id == req.PlayerEventId) is not { } evt)
            return Answer(EventResult.DoesNotExist);
        // Guests of a public or unlisted event can invite others. To a private
        // one only its organizer can.
        if (evt.CreatorPlayerId != Me && evt.Accessibility == (int)WireAccessibility.Private)
            return Answer(EventResult.PrivateEvent);

        var ids = req.InvitedPlayerIds.Select(id => (long)id).Distinct().ToList();
        var known = await db.Players.Where(p => ids.Contains(p.Id)).Select(p => p.Id).ToListAsync();
        var already = await db.PlayerEventResponses.Where(r => r.EventId == evt.Id && ids.Contains(r.PlayerId))
            .Select(r => r.PlayerId).ToListAsync();
        var failed = new List<object>();
        foreach (var id in ids)
        {
            if (!known.Contains(id)) failed.Add(Failure(id, EventResult.PlayerDoesNotExist));
            else if (already.Contains(id) || id == evt.CreatorPlayerId) failed.Add(Failure(id, EventResult.PlayerAlreadyInvited));
            else db.PlayerEventResponses.Add(new PlayerEventResponseEntity
            {
                EventId = evt.Id, PlayerId = id, Response = PlayerEventResponseEntity.Pending,
            });
        }
        var invited = db.ChangeTracker.Entries<PlayerEventResponseEntity>()
            .Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();
        await db.SaveChangesAsync();

        foreach (var answer in invited)
        {
            // The event and their pending answer first, so the invitation in
            // their notifications finds both.
            await NotifyResponseChangedAsync(evt, answer);
            await systemNotifications.SendAsync(answer.PlayerId, SystemNotificationService.MessageType.PlayerEventInvitation,
                // "… invited you to the event 'X' in room Y": without the room the
                // game throws, and with it goes the whole list of notifications.
                fromPlayerId: Me, roomId: evt.RoomId, playerEventId: evt.Id);
        }
        return Answer(EventResult.Success, failed);

        static object Failure(long id, EventResult why) => new { InvitedPlayerId = id, Result = (int)why };
        IActionResult Answer(EventResult result, List<object>? failures = null) =>
            Ok(new { FailedInvites = failures ?? [], Result = (int)result });
    }

    /// <summary>POST <c>api/playerevents/v1/broadcast</c> — set or clear the
    /// room instance an event is being broadcast from. JBHPMONELAO posts
    /// <c>RecNet.Events.BroadcastRoomInstanceRequest</c>
    /// (<c>CBKANFIOBCF_NestedType_EHHMGKFGGCC.txt:81</c>) whose JSON keys are
    /// <c>PlayerEventId</c> and the nullable <c>BroadcastRoomInstanceId</c>
    /// (<c>EOFEKNIHNNC.txt:215-258</c>), and reads the PHHAKLPGNGC wrapper.
    /// This used to be implemented as a text-message blast to every RSVP,
    /// which both spammed attendees and returned an unparseable body.</summary>
    [HttpPost("api/playerevents/v1/broadcast")]
    public async Task<IActionResult> Broadcast()
    {
        var eventId = await ReadLongFieldAsync("PlayerEventId", "playerEventId", "EventId", "eventId");
        if (eventId is not long id) return BadRequest("missing_event");
        var evt = await GetOwnedEventAsync(id);
        if (evt is null) return Refused(EventResult.DoesNotOwnEvent);

        evt.BroadcastingRoomInstanceId = await ReadLongFieldAsync(
            "BroadcastRoomInstanceId", "BroadcastingRoomInstanceId");
        // Attendees' event cards key off BroadcastingRoomInstanceId, so they
        // get the updated event.
        return await SaveAsync(evt);
    }

    /// <summary>Everyone who was invited or answered with anything but no,
    /// except the creator.</summary>
    private async Task<List<long>> AttendeeIdsAsync(PlayerEventEntity evt) =>
        (await db.PlayerEventResponses
            .Where(r => r.EventId == evt.Id && r.Response != PlayerEventResponseEntity.NotGoing)
            .Select(r => r.PlayerId)
            .Distinct()
            .ToListAsync())
        .Where(p => p != evt.CreatorPlayerId)
        .ToList();

    /// <summary>PlayerEventCreated "80" to the creator only, carrying the full
    /// event: the game adds it to the list of its own player's events without
    /// looking whose it is (EMMAMFINMMJ.MAEMBKJEEEI), and learns of a new one
    /// no other way.</summary>
    private async Task NotifyEventCreatedAsync(PlayerEventEntity evt) =>
        await notifications.NotifyAsync(evt.CreatorPlayerId, PushNotificationId.PlayerEventCreated, await ToWireOneAsync(evt));

    /// <summary>PlayerEventUpdated "81" to the attendees, carrying the full
    /// event (MDCBEPJCJPO, formatter CENEMCMGDKG) — the same object
    /// GET api/playerevents/v2/{id} returns; the client replaces its cached
    /// event with it. The old <c>{PlayerEventId, Title}</c> overwrote the
    /// cached event with an empty name and default times, and the
    /// PlayerEventStateChanged (85) used for broadcasts has no client handler
    /// at all.</summary>
    private async Task NotifyEventUpdatedAsync(PlayerEventEntity evt)
    {
        var recipients = await AttendeeIdsAsync(evt);
        if (recipients.Count == 0) return;
        var wire = await ToWireOneAsync(evt);
        foreach (var playerId in recipients)
            await notifications.NotifyAsync(playerId, PushNotificationId.PlayerEventUpdated, wire);
    }

    /// <summary>PlayerEventDeleted "82" ({PlayerEventId}) to the caller, whose
    /// event it was, and the players who were attending, collected before the
    /// rows were removed.</summary>
    private async Task NotifyEventDeletedAsync(long eventId, IEnumerable<long> recipients)
    {
        foreach (var playerId in recipients.Append(Me))
            await notifications.NotifyAsync(playerId, PushNotificationId.PlayerEventDeleted,
                new { PlayerEventId = eventId });
    }

    /// <summary>PlayerEventResponseChanged "83" to the event's creator and the
    /// player who answered or was invited: <c>{PlayerEvent, PlayerEventResponse}</c>
    /// (COAGAJPELCG), each the same object the event and response REST routes
    /// return. The game keeps its own player's answers from the start and
    /// changes them on this push only, so without it an event somebody said yes
    /// to stayed out of their own list.</summary>
    private async Task NotifyResponseChangedAsync(PlayerEventEntity evt, PlayerEventResponseEntity response)
    {
        var answer = new { PlayerEvent = await ToWireOneAsync(evt), PlayerEventResponse = ResponseWire(response) };
        foreach (var playerId in new[] { response.PlayerId, evt.CreatorPlayerId }.Distinct())
            await notifications.NotifyAsync(playerId, PushNotificationId.PlayerEventResponseChanged, answer);
    }

    // ── Report ───────────────────────────────────────────────────────────

    public sealed class PlayerEventReportRequest
    {
        public int ReportCategory { get; set; }
        public long PlayerEventId { get; set; }
        public string? Details { get; set; }
    }

    /// <summary>POST <c>api/playerevents/v1/report</c> — file a
    /// moderation report against an event. Wire response is
    /// <c>KLAMKCBENEA{Success, Message}</c>; returning a bare
    /// <c>{Reported:true}</c> throws on the strict deserialiser.</summary>
    [HttpPost("api/playerevents/v1/report")]
    public async Task<IActionResult> Report([FromBody] PlayerEventReportRequest req)
    {
        var ev = await db.PlayerEvents.FirstOrDefaultAsync(e => e.Id == req.PlayerEventId);
        if (ev is null) return Ok(new { Success = false, Message = "no_such_event" });
        var msg = (req.Details ?? string.Empty).Trim();
        db.Reports.Add(new ReportEntity
        {
            ReporterPlayerId = Me,
            TargetPlayerId = ev.CreatorPlayerId,
            TargetEventId = req.PlayerEventId,
            Category = req.ReportCategory,
            Message = msg[..Math.Min(1000, msg.Length)],
        });
        await db.SaveChangesAsync();
        return Ok(new { Success = true, Message = string.Empty });
    }

    // ── Request parsing ──────────────────────────────────────────────────

    private static string Clamp(string value, int max)
        => value.Length <= max ? value : value[..max];

    private async Task<PlayerEventEntity?> GetOwnedEventAsync(long eventId)
        => await db.PlayerEvents.FirstOrDefaultAsync(e => e.Id == eventId && e.CreatorPlayerId == Me);

    private async Task<List<long>> ReadEventIdsAsync()
    {
        var ids = new List<long>();

        foreach (var value in Request.Query.SelectMany(q => q.Value))
            AddDelimitedIds(ids, value);

        var body = await ReadBodyAsync();
        foreach (var key in new[] { "playerEventIds", "eventIds", "ids" })
        {
            if (body.Repeated.TryGetValue(key, out var values))
                foreach (var value in values) AddDelimitedIds(ids, value);
        }
        if (body.RootArray is not null)
            foreach (var value in body.RootArray) AddDelimitedIds(ids, value);

        return ids.Distinct().Take(200).ToList();
    }

    private static void AddDelimitedIds(List<long> ids, string? value)
    {
        foreach (var part in (value ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (long.TryParse(part, out var id) && id > 0) ids.Add(id);
        }
    }

    private async Task<string?> ReadStringFieldAsync(params string[] names)
    {
        var body = await ReadBodyAsync();
        foreach (var name in names)
            if (body.Fields.TryGetValue(name, out var value))
                return value;
        return null;
    }

    /// <summary>Reads a list-valued field. Handles all three encodings the
    /// client uses: a bare JSON array body (the tags PUT), a JSON array nested
    /// under a key (the v2 create/edit body's <c>Tags</c>), and repeated /
    /// comma-joined form values.</summary>
    private async Task<List<string>?> ReadStringListFieldAsync(params string[] names)
    {
        var body = await ReadBodyAsync();
        if (body.RootArray is not null) return body.RootArray;

        foreach (var name in names)
        {
            if (body.Repeated.TryGetValue(name, out var repeated) && repeated.Count > 1)
                return repeated.Select(v => v.Trim()).Where(v => v.Length > 0).ToList();

            if (!body.Fields.TryGetValue(name, out var raw)) continue;
            raw = raw.Trim();
            if (raw.Length == 0) return new List<string>();
            if (raw.StartsWith('['))
            {
                var parsed = ParseJsonStringArray(raw);
                if (parsed is not null) return parsed;
            }
            return raw
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
        }
        return null;
    }

    private static List<string>? ParseJsonStringArray(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            return ElementToStrings(doc.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<string> ElementToStrings(JsonElement array)
    {
        var list = new List<string>();
        foreach (var item in array.EnumerateArray())
        {
            var value = item.ValueKind == JsonValueKind.String ? item.GetString() : item.GetRawText();
            if (!string.IsNullOrWhiteSpace(value)) list.Add(value.Trim());
        }
        return list;
    }

    private async Task<long?> ReadLongFieldAsync(params string[] names)
    {
        var value = await ReadStringFieldAsync(names);
        return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    /// <summary>An id that can be nothing: null when it is absent, empty or 0.</summary>
    private async Task<long?> ReadIdFieldAsync(params string[] names) =>
        await ReadLongFieldAsync(names) is long id and > 0 ? id : null;

    /// <summary>Broadcast-permission mode as a number. Members per the
    /// 2023.06.21 dump (enum KJJFEBEMPKM, mapped by
    /// EventsConfig.BroadcastPermissionsModeFriendlyNameMapping): None = 0,
    /// RoomOwners = 256, All = Int32.MaxValue. Accepts the number itself (JSON
    /// bodies send numbers), a member name, or a comma-joined flags string.
    /// Null when the value is absent or unrecognised, so the stored setting is
    /// kept rather than silently zeroed.</summary>
    public static int? ParseBroadcastPermissions(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return n;
        var total = 0;
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int? value = part.ToLowerInvariant() switch
            {
                "none" => 0,
                "roomowners" => 256,
                "all" => int.MaxValue,
                _ => null,
            };
            if (value is null) return null;
            total |= value.Value;
        }
        return total;
    }

    private async Task<int?> ReadIntFieldAsync(params string[] names)
    {
        var value = await ReadStringFieldAsync(names);
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private async Task<bool?> ReadBoolFieldAsync(params string[] names)
    {
        var value = await ReadStringFieldAsync(names);
        if (bool.TryParse(value, out var parsed)) return parsed;
        // Form-encoded booleans arrive as "True"/"False" from the client's
        // boxed-bool ToString, but a JSON body may carry 1/0.
        return value switch { "1" => true, "0" => false, _ => null };
    }

    private async Task<DateTime?> ReadDateFieldAsync(params string[] names)
    {
        var value = await ReadStringFieldAsync(names);
        // The client always sends UTC (Utf8Json ISO-8601 with a Z, or
        // DateTime.ToString() on an already-UTC value). Force the parse to land
        // on Kind=Utc so it compares correctly against DateTime.UtcNow.
        return DateTime.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;
    }

    /// <summary>Everything the request carries, read once and cached — the body
    /// stream can only be consumed a single time.</summary>
    private sealed class ParsedBody
    {
        public Dictionary<string, string> Fields { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<string>> Repeated { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Set when the whole body is a bare JSON array — the shape
        /// the tags PUT sends.</summary>
        public List<string>? RootArray { get; set; }
    }

    private const string BodyItemKey = "__playerevent_body";

    private async Task<ParsedBody> ReadBodyAsync()
    {
        if (HttpContext.Items.TryGetValue(BodyItemKey, out var cached) && cached is ParsedBody existing)
            return existing;

        var body = new ParsedBody();
        foreach (var pair in Request.Query)
        {
            body.Fields[pair.Key] = pair.Value.FirstOrDefault() ?? string.Empty;
            body.Repeated[pair.Key] = pair.Value.Where(v => v is not null).Select(v => v!).ToList();
        }

        if (Request.HasFormContentType)
        {
            var form = await Request.ReadFormAsync();
            foreach (var pair in form)
            {
                body.Fields[pair.Key] = pair.Value.FirstOrDefault() ?? string.Empty;
                body.Repeated[pair.Key] = pair.Value.Where(v => v is not null).Select(v => v!).ToList();
            }
        }
        else if ((Request.ContentLength ?? 0) > 0)
        {
            // Read the raw text rather than gating on Content-Type: the client's
            // RawJsonForm does set application/json, but the JSON path is also
            // the fallback for anything else that isn't a form.
            using var reader = new StreamReader(
                Request.Body, System.Text.Encoding.UTF8,
                detectEncodingFromByteOrderMarks: true, leaveOpen: true);
            var raw = await reader.ReadToEndAsync();
            try
            {
                using var doc = JsonDocument.Parse(raw);
                switch (doc.RootElement.ValueKind)
                {
                    case JsonValueKind.Object:
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            body.Fields[prop.Name] = prop.Value.ValueKind switch
                            {
                                JsonValueKind.String => prop.Value.GetString() ?? string.Empty,
                                JsonValueKind.Null => string.Empty,
                                _ => prop.Value.GetRawText(),
                            };
                            if (prop.Value.ValueKind == JsonValueKind.Array)
                                body.Repeated[prop.Name] = ElementToStrings(prop.Value);
                        }
                        break;
                    case JsonValueKind.Array:
                        body.RootArray = ElementToStrings(doc.RootElement);
                        break;
                }
            }
            catch (JsonException)
            {
                // Empty or non-JSON body → query/form values only.
            }
        }

        HttpContext.Items[BodyItemKey] = body;
        return body;
    }
}
