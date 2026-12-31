using System.Text.RegularExpressions;
using DorkNet.Server.Auth;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using DorkNet.Server.Services.Operations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Controllers.Admin;

/// <summary>
/// The admin dashboard's read side: overview, server health, the players
/// table, one player's history, the report queue and the admin activity log.
/// Actions (ban, kick, move, …) stay in <see cref="AdminController"/>; the
/// only writes here are admin notes and closing several reports at once.
/// </summary>
[ApiController]
[Route("api/admin/v1")]
[Authorize]
[AdminOnly]
public partial class AdminOperationsController(
    DorkNetDbContext db,
    PlayerPresenceService presence,
    ServerHealthService health) : ControllerBase
{
    private const int Tokens = 2;

    private long CurrentAdminId => this.RequireCurrentPlayerId();

    // ── Summary, overview ────────────────────────────────────────────────────

    /// <summary>Counts for the menu and the "1 problem" indicator. Polled by
    /// every open page, so it stays cheap.</summary>
    [HttpGet("summary")]
    public async Task<ActionResult> Summary(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var online = presence.RecentlyActivePlayerIds();
        return Ok(new
        {
            PlayersOnline = online.Count,
            LiveRooms = online.Select(presence.GetRoom).Where(r => r is not null)
                .Select(r => r!.RoomInstanceId).Distinct().Count(),
            OpenReports = await db.Reports.CountAsync(r => r.ResolvedAt == null, ct),
            Banned = await db.Players.CountAsync(p => p.BannedUntil != null && p.BannedUntil > now, ct),
            Problems = Problems(await health.GetAsync(ct)),
        });
    }

    private static readonly Dictionary<string, (TimeSpan Length, TimeSpan Step, TimeSpan Compare)> OverviewRanges = new()
    {
        // Short ranges compare with the same time last week, because weekends
        // and weekdays differ; long ones with the period just before.
        ["1h"] = (TimeSpan.FromHours(1), TimeSpan.FromMinutes(5), TimeSpan.FromDays(7)),
        ["24h"] = (TimeSpan.FromHours(24), TimeSpan.FromMinutes(30), TimeSpan.FromDays(7)),
        ["7d"] = (TimeSpan.FromDays(7), TimeSpan.FromHours(3), TimeSpan.FromDays(7)),
        ["30d"] = (TimeSpan.FromDays(30), TimeSpan.FromHours(12), TimeSpan.FromDays(30)),
    };

    [HttpGet("overview")]
    public async Task<ActionResult> Overview([FromQuery] string range = "24h", CancellationToken ct = default)
    {
        if (!OverviewRanges.TryGetValue(range, out var span)) return BadRequest(new { error = "unknown_range" });
        var now = DateTime.UtcNow;
        var from = now - span.Length;
        var earliest = from - span.Compare;
        var samples = await db.ServerSamples.AsNoTracking()
            .Where(s => s.At >= earliest)
            .Select(s => new { s.At, s.PlayersOnline })
            .ToListAsync(ct);
        var online = presence.RecentlyActivePlayerIds().Count;

        // The most players seen in each step; null where nothing was recorded,
        // so the chart shows a gap instead of an empty server.
        List<int?> Series(DateTime start) => Steps(start, span.Length, span.Step)
            .Select(s => samples.Where(x => x.At >= s && x.At < s + span.Step).Max(x => (int?)x.PlayersOnline))
            .ToList();
        var current = Series(from);
        current[^1] = online;

        var inRange = samples.Where(s => s.At >= from).ToList();
        var peak = inRange.MaxBy(s => s.PlayersOnline);
        var livePeak = peak is null || online >= peak.PlayersOnline;
        return Ok(new
        {
            Now = now,
            From = from,
            StepMinutes = (int)span.Step.TotalMinutes,
            CompareDays = (int)span.Compare.TotalDays,
            Online = online,
            Peak = livePeak ? online : peak!.PlayersOnline,
            PeakAt = livePeak ? now : Utc(peak!.At),
            // Everyone seen since: LastSeenAt only moves forward.
            Played = await db.Players.CountAsync(p => p.LastSeenAt >= from && p.Id != PlayerService.SystemAccountId, ct),
            NewAccounts = await db.Players.CountAsync(p => p.CreatedAt >= from && p.Id != PlayerService.SystemAccountId, ct),
            Players = current,
            Before = Series(from - span.Compare),
        });
    }

    // ── Health ───────────────────────────────────────────────────────────────

    private static readonly Dictionary<string, (TimeSpan Length, TimeSpan Step)> HealthRanges = new()
    {
        ["1h"] = (TimeSpan.FromHours(1), TimeSpan.FromMinutes(5)),
        ["8h"] = (TimeSpan.FromHours(8), TimeSpan.FromMinutes(15)),
        ["7d"] = (TimeSpan.FromDays(7), TimeSpan.FromHours(3)),
    };

    [HttpGet("health")]
    public async Task<ActionResult> Health(CancellationToken ct)
    {
        var state = await health.GetAsync(ct);
        return Ok(new { state.CheckedAt, state.StartedAt, state.Checks, Problems = Problems(state) });
    }

    /// <summary>Failures and answer times over a range, and which requests
    /// they were.</summary>
    [HttpGet("health/requests")]
    public async Task<ActionResult> HealthRequests([FromQuery] string range = "8h", CancellationToken ct = default)
    {
        if (!HealthRanges.TryGetValue(range, out var span)) return BadRequest(new { error = "unknown_range" });
        var now = DateTime.UtcNow;
        var from = OperationsRecorder.SlotOf(now - span.Length);

        var metrics = db.RequestMetrics.AsNoTracking().Where(m => m.At >= from
            && m.Route != OperationsRecorder.StorageRead && m.Route != OperationsRecorder.StorageWrite);
        var bySlot = await Totals(metrics.GroupBy(m => m.At)).ToListAsync(ct);
        var byRoute = await Totals(metrics.GroupBy(m => m.Route)).ToListAsync(ct);

        var steps = Steps(from, now - from, span.Step).Select(start =>
        {
            var rows = bySlot.Where(r => r.At >= start && r.At < start + span.Step).ToList();
            return new
            {
                Failed = rows.Sum(r => r.Failed),
                Median = LatencyHistogram.Median(Add(rows)),
                Requests = rows.Sum(r => r.Count),
            };
        }).ToList();

        var failures = await db.RequestFailures.AsNoTracking()
            .Where(f => f.At >= from)
            .OrderByDescending(f => f.At)
            .Take(50)
            .ToListAsync(ct);
        var names = await NamesAsync(failures.Select(f => f.PlayerId ?? 0), ct);
        return Ok(new
        {
            From = from,
            Now = now,
            StepMinutes = (int)span.Step.TotalMinutes,
            ServerHealthService.SlowMs,
            Failed = steps.Select(s => s.Failed),
            Median = steps.Select(s => s.Median),
            Requests = steps.Select(s => s.Requests),
            Routes = byRoute
                .Select(r => new { r.Route, r.Count, r.Failed, r.Refused, Median = LatencyHistogram.Median(r.Latency) })
                .OrderByDescending(r => r.Failed).ThenByDescending(r => r.Count),
            Failures = failures.Select(f => new
            {
                f.Id, At = Utc(f.At), f.Route, f.Status, f.Error, f.PlayerId,
                PlayerName = f.PlayerId is long id ? names.GetValueOrDefault(id) : null,
            }),
        });
    }

    private sealed class Total
    {
        public string Route { get; init; } = "";
        public DateTime At { get; init; }
        public int Count { get; init; }
        public int Failed { get; init; }
        public int Refused { get; init; }
        public int[] Latency { get; init; } = [];
    }

    /// <summary>Adds rows up in the database: a week of five-minute rows per
    /// route is too much to send over for one chart. Only the grouped-by one
    /// of <c>Route</c> and <c>At</c> means anything in the result.</summary>
    private static IQueryable<Total> Totals<TKey>(IQueryable<IGrouping<TKey, RequestMetricEntity>> groups) =>
        groups.Select(g => new Total
        {
            Route = g.Min(m => m.Route)!,
            At = g.Min(m => m.At),
            Count = g.Sum(m => m.Count),
            Failed = g.Sum(m => m.Failed),
            Refused = g.Sum(m => m.Refused),
            Latency = new[]
            {
                g.Sum(m => m.Ms10), g.Sum(m => m.Ms25), g.Sum(m => m.Ms50), g.Sum(m => m.Ms75),
                g.Sum(m => m.Ms100), g.Sum(m => m.Ms150), g.Sum(m => m.Ms250), g.Sum(m => m.Ms500),
                g.Sum(m => m.Ms1000), g.Sum(m => m.Ms2500), g.Sum(m => m.MsOver),
            },
        });

    private static int[] Add(IEnumerable<Total> rows)
    {
        var sum = new int[11];
        foreach (var row in rows)
            for (var i = 0; i < sum.Length; i++) sum[i] += row.Latency[i];
        return sum;
    }

    // ── Players ──────────────────────────────────────────────────────────────

    /// <summary>The players table: one page of a view, filtered and sorted.
    /// Views are <c>online</c>, <c>everyone</c>, <c>new</c> (this week),
    /// <c>reported</c>, <c>banned</c> and <c>admins</c>.</summary>
    [HttpGet("players/table")]
    public async Task<ActionResult> PlayersTable(
        [FromQuery] string view = "online", [FromQuery] string? query = null, [FromQuery] long? roomId = null,
        [FromQuery] int? minLevel = null, [FromQuery] int? maxLevel = null, [FromQuery] int? joinedDays = null,
        [FromQuery] string sort = "reports", [FromQuery] bool ascending = false,
        [FromQuery] int skip = 0, [FromQuery] int take = 25, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var week = now.AddDays(-7);
        var online = presence.RecentlyActivePlayerIds().ToList();
        var rooms = online.Select(id => (Id: id, Room: presence.GetRoom(id)))
            .Where(x => x.Room is not null).ToDictionary(x => x.Id, x => x.Room!);
        var people = db.Players.AsNoTracking().Where(p => p.Id != PlayerService.SystemAccountId);
        var openReports = db.Reports.Where(r => r.ResolvedAt == null);

        IQueryable<PlayerEntity>? View(string name) => name switch
        {
            "online" => people.Where(p => online.Contains(p.Id)),
            "everyone" => people,
            "new" => people.Where(p => p.CreatedAt >= week),
            "reported" => people.Where(p => openReports.Any(r => r.TargetPlayerId == p.Id)),
            "banned" => people.Where(p => p.BannedUntil != null && p.BannedUntil > now),
            "admins" => people.Where(p => p.IsAdmin),
            _ => null,
        };
        if (View(view) is not { } rows) return BadRequest(new { error = "unknown_view" });

        var text = query?.Trim().TrimStart('@', '#').ToLower();
        if (!string.IsNullOrEmpty(text))
        {
            var number = long.TryParse(text, out var parsed) ? parsed : -1;
            rows = rows.Where(p => p.Id == number || p.Username.ToLower().Contains(text) || p.DisplayName.ToLower().Contains(text));
        }
        if (roomId is long room)
        {
            var inside = rooms.Where(r => r.Value.RoomId == room).Select(r => r.Key).ToList();
            rows = rows.Where(p => inside.Contains(p.Id));
        }
        if (minLevel is int low) rows = rows.Where(p => p.Level >= low);
        if (maxLevel is int high) rows = rows.Where(p => p.Level <= high);
        if (joinedDays is int days)
        {
            var since = now.AddDays(-Math.Clamp(days, 1, 3650));
            rows = rows.Where(p => p.CreatedAt >= since);
        }

        var shaped = rows.Select(p => new
        {
            p.Id, p.Username, p.DisplayName, p.ProfileImageName, p.Level, p.CreatedAt, p.LastSeenAt, p.BannedUntil,
            p.IsAdmin, p.IsDeveloper, p.IsCommunityTeam, p.IsJunior,
            Reports = openReports.Count(r => r.TargetPlayerId == p.Id),
            Tokens = db.CurrencyBalances.Where(c => c.PlayerId == p.Id && c.CurrencyType == Tokens).Sum(c => (long?)c.Balance) ?? 0,
        });
        var sorted = (sort, ascending) switch
        {
            ("name", true) => shaped.OrderBy(p => p.DisplayName.ToLower()),
            ("name", false) => shaped.OrderByDescending(p => p.DisplayName.ToLower()),
            ("level", true) => shaped.OrderBy(p => p.Level),
            ("level", false) => shaped.OrderByDescending(p => p.Level),
            ("tokens", true) => shaped.OrderBy(p => p.Tokens),
            ("tokens", false) => shaped.OrderByDescending(p => p.Tokens),
            ("joined", true) => shaped.OrderBy(p => p.CreatedAt),
            ("joined", false) => shaped.OrderByDescending(p => p.CreatedAt),
            ("seen", true) => shaped.OrderBy(p => p.LastSeenAt),
            ("seen", false) => shaped.OrderByDescending(p => p.LastSeenAt),
            (_, true) => shaped.OrderBy(p => p.Reports),
            _ => shaped.OrderByDescending(p => p.Reports),
        };
        var total = await rows.CountAsync(ct);
        // The id settles ties, or a player could show on two pages.
        var page = await sorted.ThenByDescending(p => p.LastSeenAt).ThenBy(p => p.Id)
            .Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 100)).ToListAsync(ct);

        var onlineSet = online.ToHashSet();
        var roomNames = await RoomNamesAsync(rooms.Values.Select(r => r.RoomId), ct);
        return Ok(new
        {
            Total = total,
            Counts = new
            {
                Online = await View("online")!.CountAsync(ct),
                Everyone = await people.CountAsync(ct),
                New = await View("new")!.CountAsync(ct),
                Reported = await View("reported")!.CountAsync(ct),
                Banned = await View("banned")!.CountAsync(ct),
                Admins = await View("admins")!.CountAsync(ct),
            },
            LiveRooms = roomNames.Select(r => new { Id = r.Key, Name = r.Value }).OrderBy(r => r.Name),
            Rows = page.Select(p =>
            {
                rooms.TryGetValue(p.Id, out var current);
                return new
                {
                    p.Id, p.Username, p.DisplayName, p.ProfileImageName, p.Level, p.Tokens, p.Reports,
                    CreatedAt = Utc(p.CreatedAt), LastSeenAt = Utc(p.LastSeenAt), BannedUntil = Utc(p.BannedUntil),
                    p.IsAdmin, p.IsDeveloper, p.IsCommunityTeam, p.IsJunior,
                    Online = onlineSet.Contains(p.Id),
                    RoomId = current?.RoomId,
                    RoomName = current is null ? null : roomNames.GetValueOrDefault(current.RoomId, current.Name),
                };
            }),
        });
    }

    /// <summary>What the player page shows beside the account record: where
    /// they are now, their moderation record and the admins' notes.</summary>
    [HttpGet("players/{id:long}/summary")]
    public async Task<ActionResult> PlayerSummary(long id, CancellationToken ct)
    {
        if (!await db.Players.AnyAsync(p => p.Id == id, ct)) return NotFound(new { error = "player_not_found" });

        var room = presence.IsRecentlyActive(id) ? presence.GetRoom(id) : null;
        DateTime? joined = null;
        string? roomName = null;
        var inside = 0;
        if (room is not null)
        {
            joined = await db.PlayerActivity
                .Where(a => a.PlayerId == id && a.Kind == PlayerActivityEntity.Room && a.InstanceId == room.RoomInstanceId)
                .OrderByDescending(a => a.At).Select(a => (DateTime?)a.At).FirstOrDefaultAsync(ct);
            roomName = (await RoomNamesAsync([room.RoomId], ct)).GetValueOrDefault(room.RoomId, room.Name);
            inside = presence.RecentlyActivePlayerIds().Count(p => presence.GetRoom(p)?.RoomInstanceId == room.RoomInstanceId);
        }

        var record = await db.AdminActions.AsNoTracking()
            .Where(a => a.TargetType == "player" && a.TargetId == id && (a.Action == "ban_player" || a.Action == "kick_player"))
            .OrderByDescending(a => a.Timestamp)
            .Select(a => new { a.Action, a.AdminPlayerId, a.Reason, a.Timestamp })
            .ToListAsync(ct);
        var notes = await db.PlayerNotes.AsNoTracking().Where(n => n.PlayerId == id)
            .OrderByDescending(n => n.CreatedAt).ToListAsync(ct);
        var names = await NamesAsync(record.Select(r => r.AdminPlayerId).Concat(notes.Select(n => n.AdminPlayerId)), ct);
        var ban = record.FirstOrDefault(r => r.Action == "ban_player");
        var kicks = record.Where(r => r.Action == "kick_player").ToList();
        return Ok(new
        {
            Room = room is null ? null : new
            {
                room.RoomId, Name = roomName, RoomInstanceId = room.RoomInstanceId.ToString(),
                room.IsPrivate, room.MaxCapacity, Players = inside, Since = Utc(joined),
            },
            OpenReports = await db.Reports.Where(r => r.TargetPlayerId == id && r.ResolvedAt == null)
                .OrderByDescending(r => r.CreatedAt).Select(r => r.Id).ToListAsync(ct),
            Bans = record.Count(r => r.Action == "ban_player"),
            LastBan = ban is null ? null : new { At = Utc(ban.Timestamp), ban.Reason, By = names.GetValueOrDefault(ban.AdminPlayerId) },
            Kicks = kicks.Count,
            LastKickAt = Utc(kicks.FirstOrDefault()?.Timestamp),
            Notes = notes.Select(n => new { n.Id, n.Text, CreatedAt = Utc(n.CreatedAt), n.AdminPlayerId, By = names.GetValueOrDefault(n.AdminPlayerId) }),
        });
    }

    private sealed record HistoryItem(DateTime At, string Kind, string Key)
    {
        /// <summary>Admin action name, for <c>admin</c> items.</summary>
        public string? Action { get; init; }
        public long? ActorId { get; init; }
        public string? ActorName { get; init; }
        public long? RefId { get; init; }
        public string? Text { get; init; }
        public long? Amount { get; init; }
        public int? CurrencyType { get; init; }
        public bool? Resolved { get; init; }
        public string? InstanceId { get; init; }
    }

    /// <summary>One list of everything that happened to a player, newest
    /// first. <paramref name="kind"/> narrows it: <c>all</c>,
    /// <c>moderation</c>, <c>rooms</c> or <c>purchases</c>. Page with
    /// <paramref name="before"/> set to the last item's time.</summary>
    [HttpGet("players/{id:long}/history")]
    public async Task<ActionResult> PlayerHistory(
        long id, [FromQuery] string kind = "all", [FromQuery] DateTime? before = null,
        [FromQuery] int take = 40, CancellationToken ct = default)
    {
        if (kind is not ("all" or "moderation" or "rooms" or "purchases")) return BadRequest(new { error = "unknown_kind" });
        var player = await db.Players.AsNoTracking().Where(p => p.Id == id)
            .Select(p => new { p.CreatedAt }).FirstOrDefaultAsync(ct);
        if (player is null) return NotFound(new { error = "player_not_found" });
        take = Math.Clamp(take, 1, 100);
        var until = before?.ToUniversalTime() ?? DateTime.MaxValue.ToUniversalTime();
        var items = new List<HistoryItem>();

        if (kind is "all" or "moderation")
        {
            var reports = await db.Reports.AsNoTracking()
                .Where(r => r.TargetPlayerId == id && r.CreatedAt < until)
                .OrderByDescending(r => r.CreatedAt).Take(take + 1).ToListAsync(ct);
            var actions = await db.AdminActions.AsNoTracking()
                .Where(a => a.TargetType == "player" && a.TargetId == id && a.Timestamp < until)
                .OrderByDescending(a => a.Timestamp).Take(take + 1).ToListAsync(ct);
            var names = await NamesAsync(reports.Select(r => r.ReporterPlayerId).Concat(actions.Select(a => a.AdminPlayerId)), ct);
            items.AddRange(reports.Select(r => new HistoryItem(Utc(r.CreatedAt), "report", $"report-{r.Id}")
            {
                RefId = r.Id, ActorId = r.ReporterPlayerId, ActorName = names.GetValueOrDefault(r.ReporterPlayerId),
                Text = r.Message, Resolved = r.ResolvedAt is not null,
            }));
            items.AddRange(actions.Select(a => new HistoryItem(Utc(a.Timestamp), "admin", $"admin-{a.Id}")
            {
                Action = a.Action, ActorId = a.AdminPlayerId, ActorName = names.GetValueOrDefault(a.AdminPlayerId), Text = a.Reason,
            }));
        }

        string[] kinds = kind switch
        {
            "all" => [PlayerActivityEntity.Online, PlayerActivityEntity.Offline, PlayerActivityEntity.Room, PlayerActivityEntity.Purchase],
            "rooms" => [PlayerActivityEntity.Room],
            "purchases" => [PlayerActivityEntity.Purchase],
            _ => [],
        };
        if (kinds.Length > 0)
        {
            var activity = await db.PlayerActivity.AsNoTracking()
                .Where(a => a.PlayerId == id && a.At < until && kinds.Contains(a.Kind))
                .OrderByDescending(a => a.At).Take(take + 1).ToListAsync(ct);
            var bought = await PurchaseNamesAsync(
                activity.Where(a => a.Kind == PlayerActivityEntity.Purchase).Select(a => a.Detail), ct);
            items.AddRange(activity.Select(a => new HistoryItem(Utc(a.At), a.Kind, $"activity-{a.Id}")
            {
                RefId = a.Kind == PlayerActivityEntity.Room ? a.RefId : null,
                InstanceId = a.Kind == PlayerActivityEntity.Room ? a.InstanceId.ToString() : null,
                Text = a.Kind == PlayerActivityEntity.Purchase ? bought[a.Detail] : a.Detail,
                Amount = a.Kind == PlayerActivityEntity.Purchase ? a.Amount : null,
                CurrencyType = a.Kind == PlayerActivityEntity.Purchase ? (int)a.RefId : null,
            }));
        }

        if (kind == "all" && player.CreatedAt < until)
        {
            var code = await db.SignupCodes.Where(c => c.RedeemedByPlayerId == id).Select(c => c.Code).FirstOrDefaultAsync(ct);
            items.Add(new HistoryItem(Utc(player.CreatedAt), "created", "created") { Text = code });
        }

        var ordered = items.OrderByDescending(i => i.At).ToList();
        return Ok(new { Items = ordered.Take(take), More = ordered.Count > take });
    }

    /// <summary>Turns the reasons purchases are booked under
    /// (<c>buyItem:{slug}</c>, <c>buyInvention:{id}</c>, …) into the name of
    /// the thing bought.</summary>
    private async Task<Dictionary<string, string>> PurchaseNamesAsync(IEnumerable<string> reasons, CancellationToken ct)
    {
        var result = new Dictionary<string, string>();
        foreach (var reason in reasons.Distinct())
        {
            var split = reason.IndexOf(':');
            var kind = split < 0 ? reason : reason[..split];
            var what = split < 0 ? "" : reason[(split + 1)..];
            if (kind == "giftItem" && what.LastIndexOf("->", StringComparison.Ordinal) is > 0 and var arrow) what = what[..arrow];
            Guid.TryParse(what, out var guid);
            long.TryParse(what, out var number);
            result[reason] = kind switch
            {
                "purchase" or "buyItem" or "giftItem" or "freeGiftButton" or "buyPurchaseReminder" =>
                    await db.StoreItems.Where(i => i.Slug == what).Select(i => i.DisplayName).FirstOrDefaultAsync(ct) ?? "a store item",
                "customAvatarItem" =>
                    await db.CustomAvatarItems.Where(i => i.PublicId == guid).Select(i => i.Name).FirstOrDefaultAsync(ct) ?? "a custom shirt",
                "roomConsumable" =>
                    await db.RoomConsumables.Where(i => i.PublicId == guid).Select(i => i.Name).FirstOrDefaultAsync(ct) ?? "a room item",
                "buyRoomKey" =>
                    await db.RoomKeys.Where(k => k.Id == number).Select(k => k.Name).FirstOrDefaultAsync(ct) ?? "a room key",
                "buyInvention" =>
                    await db.Inventions.Where(i => i.Id == number).Select(i => i.Name).FirstOrDefaultAsync(ct) ?? "an invention",
                "roomCurrency" => "room currency",
                "progressionEventXpBoost" => "an XP boost",
                "buyTier" => "a season tier",
                "buyElite" => "the elite season pass",
                _ => "something",
            };
            if (kind == "giftItem") result[reason] += " as a gift";
        }
        return result;
    }

    // ── Notes ────────────────────────────────────────────────────────────────

    public sealed record NoteRequest(string? Text);

    [HttpPost("players/{id:long}/notes")]
    public async Task<ActionResult> AddNote(long id, [FromBody] NoteRequest body)
    {
        var text = body.Text?.Trim() ?? "";
        if (text.Length is 0 or > 1000) return BadRequest(new { error = "A note needs 1 to 1,000 characters." });
        if (!await db.Players.AnyAsync(p => p.Id == id)) return NotFound(new { error = "player_not_found" });
        var note = new PlayerNoteEntity { PlayerId = id, AdminPlayerId = CurrentAdminId, Text = text };
        db.PlayerNotes.Add(note);
        await db.SaveChangesAsync();
        return Ok(new { note.Id });
    }

    [HttpDelete("notes/{id:long}")]
    public async Task<ActionResult> DeleteNote(long id)
    {
        var note = await db.PlayerNotes.FirstOrDefaultAsync(n => n.Id == id);
        if (note is null) return NotFound(new { error = "note_not_found" });
        db.PlayerNotes.Remove(note);
        // The log keeps the words: removing what another admin wrote shouldn't
        // be invisible.
        Log("delete_note", "player", note.PlayerId, note.Text);
        await db.SaveChangesAsync();
        return Ok(new { id });
    }

    // ── Reports ──────────────────────────────────────────────────────────────

    /// <summary>Reports with everything needed to act on them: who, about
    /// what, and where the reported player is now. <paramref name="about"/>
    /// keeps one reported thing: <c>player-12</c>, <c>room-5</c>,
    /// <c>invention-7</c> or <c>event-3</c>.</summary>
    [HttpGet("reports/queue")]
    public async Task<ActionResult> ReportQueue(
        [FromQuery] string state = "open", [FromQuery] long? playerId = null, [FromQuery] string? about = null,
        [FromQuery] int take = 200, CancellationToken ct = default)
    {
        if (state is not ("open" or "closed")) return BadRequest(new { error = "unknown_state" });
        take = Math.Clamp(take, 1, 500);
        var query = db.Reports.AsNoTracking().Where(r => (r.ResolvedAt == null) == (state == "open"));
        if (playerId is long player) query = query.Where(r => r.TargetPlayerId == player);
        if (!string.IsNullOrEmpty(about))
        {
            var parts = about.Split('-', 2);
            if (parts.Length != 2 || !long.TryParse(parts[1], out var target)) return BadRequest(new { error = "unknown_target" });
            // The same order as the target below: an invention or event wins
            // over the room it was seen in, and all of them over the owner.
            switch (parts[0])
            {
                case "invention": query = query.Where(r => r.TargetInventionId == target); break;
                case "event": query = query.Where(r => r.TargetEventId == target && r.TargetInventionId <= 0); break;
                case "room": query = query.Where(r => r.TargetRoomId == target && r.TargetInventionId <= 0 && r.TargetEventId <= 0); break;
                case "player": query = query.Where(r => r.TargetPlayerId == target && r.TargetRoomId <= 0 && r.TargetInventionId <= 0 && r.TargetEventId <= 0); break;
                default: return BadRequest(new { error = "unknown_target" });
            }
        }
        var rows = state == "open"
            ? await query.OrderByDescending(r => r.CreatedAt).Take(take).ToListAsync(ct)
            : await query.OrderByDescending(r => r.ResolvedAt).Take(take).ToListAsync(ct);

        var people = await PeopleAsync(rows.SelectMany(r => new[] { r.ReporterPlayerId, r.TargetPlayerId, r.ResolverAdminId ?? 0 }), ct);
        var where = rows.Select(r => r.TargetPlayerId).Distinct()
            .Where(presence.IsRecentlyActive).ToDictionary(id => id, id => presence.GetRoom(id)?.RoomId);
        var rooms = await RoomNamesAsync(rows.SelectMany(r => new[] { r.RoomId, r.TargetRoomId })
            .Concat(where.Values.Select(r => r ?? 0)), ct);
        var inventionIds = rows.Select(r => r.TargetInventionId).Where(i => i > 0).Distinct().ToList();
        var inventions = await db.Inventions.Where(i => inventionIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.Name, ct);
        var eventIds = rows.Select(r => r.TargetEventId).Where(i => i > 0).Distinct().ToList();
        var events = await db.PlayerEvents.Where(e => eventIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.Title, ct);

        return Ok(rows.Select(r =>
        {
            (string type, long id, string? name) =
                r.TargetInventionId > 0 ? ("invention", r.TargetInventionId, inventions.GetValueOrDefault(r.TargetInventionId))
                : r.TargetEventId > 0 ? ("event", r.TargetEventId, events.GetValueOrDefault(r.TargetEventId))
                : r.TargetRoomId > 0 ? ("room", r.TargetRoomId, rooms.GetValueOrDefault(r.TargetRoomId))
                : ("player", r.TargetPlayerId, people.GetValueOrDefault(r.TargetPlayerId)?.Name);
            where.TryGetValue(r.TargetPlayerId, out var nowIn);
            return new
            {
                r.Id, r.Message, CreatedAt = Utc(r.CreatedAt),
                // What was reported; for a room or invention the player is its owner.
                TargetType = type, TargetId = id, TargetName = name,
                Player = people.GetValueOrDefault(r.TargetPlayerId),
                Reporter = people.GetValueOrDefault(r.ReporterPlayerId),
                RoomId = r.RoomId > 0 ? r.RoomId : (long?)null,
                RoomName = rooms.GetValueOrDefault(r.RoomId),
                Online = where.ContainsKey(r.TargetPlayerId),
                NowInRoom = nowIn is long current ? rooms.GetValueOrDefault(current) : null,
                ResolvedAt = Utc(r.ResolvedAt), r.ResolutionNote,
                Resolver = r.ResolverAdminId is long admin ? people.GetValueOrDefault(admin) : null,
            };
        }));
    }

    public sealed record CloseReportsRequest(long[]? Ids, string? Note);

    [HttpPost("reports/close")]
    public async Task<ActionResult> CloseReports([FromBody] CloseReportsRequest body)
    {
        var ids = body.Ids?.Distinct().Take(500).ToList() ?? [];
        if (ids.Count == 0) return BadRequest(new { error = "No reports to close." });
        var note = (body.Note ?? "").Trim();
        if (note.Length > 512) note = note[..512];
        // Only open ones: another admin's decision on a closed report stands.
        var rows = await db.Reports.Where(r => ids.Contains(r.Id) && r.ResolvedAt == null).ToListAsync();
        foreach (var report in rows)
        {
            report.ResolvedAt = DateTime.UtcNow;
            report.ResolverAdminId = CurrentAdminId;
            report.ResolutionNote = note;
            Log("resolve_report", "report", report.Id, note);
        }
        await db.SaveChangesAsync();
        return Ok(new { Closed = rows.Count });
    }

    // ── Bans ─────────────────────────────────────────────────────────────────

    /// <summary>Players banned right now, soonest to end first, with who
    /// banned them and why.</summary>
    [HttpGet("bans")]
    public async Task<ActionResult> Bans([FromQuery] int? endingHours = null, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var query = db.Players.AsNoTracking().Where(p => p.BannedUntil != null && p.BannedUntil > now);
        if (endingHours is int hours)
        {
            var limit = now.AddHours(Math.Clamp(hours, 1, 24 * 365));
            query = query.Where(p => p.BannedUntil <= limit);
        }
        var players = await query.OrderBy(p => p.BannedUntil).Take(500)
            .Select(p => new { p.Id, p.Username, p.DisplayName, p.ProfileImageName, p.BannedUntil, p.LastIp, p.BannedAt, p.BanReason }).ToListAsync(ct);
        var ids = players.Select(p => p.Id).ToList();
        var actions = (await db.AdminActions.AsNoTracking()
                .Where(a => a.Action == "ban_player" && a.TargetType == "player" && ids.Contains(a.TargetId))
                .ToListAsync(ct))
            .GroupBy(a => a.TargetId).ToDictionary(g => g.Key, g => g.MaxBy(a => a.Timestamp)!);
        var names = await NamesAsync(actions.Values.Select(a => a.AdminPlayerId), ct);
        return Ok(players.Select(p =>
        {
            // Bans issued in the game itself aren't in the admin log.
            var ban = actions.GetValueOrDefault(p.Id);
            return new
            {
                p.Id, p.Username, p.DisplayName, p.ProfileImageName, BannedUntil = Utc(p.BannedUntil), p.LastIp,
                BannedAt = Utc(ban?.Timestamp ?? p.BannedAt), Reason = ban?.Reason ?? p.BanReason,
                BannedBy = ban is null ? null : names.GetValueOrDefault(ban.AdminPlayerId),
            };
        }));
    }

    // ── Admin activity ───────────────────────────────────────────────────────

    /// <summary>The audit log with names instead of numbers, newest first.
    /// Page with <paramref name="before"/> set to the last row's id.</summary>
    [HttpGet("activity")]
    public async Task<ActionResult> Activity(
        [FromQuery] long? before = null, [FromQuery] long? adminId = null, [FromQuery] string? target = null,
        [FromQuery] string? action = null, [FromQuery] int take = 50, CancellationToken ct = default)
    {
        take = Math.Clamp(take, 1, 200);
        var query = db.AdminActions.AsNoTracking().AsQueryable();
        if (before is long last) query = query.Where(a => a.Id < last);
        if (adminId is long admin) query = query.Where(a => a.AdminPlayerId == admin);
        if (!string.IsNullOrEmpty(action)) query = query.Where(a => a.Action == action);
        if (target is "player" or "room" or "report")
            query = query.Where(a => a.TargetType == target);
        else if (target == "server")
            query = query.Where(a => a.TargetType != "player" && a.TargetType != "room" && a.TargetType != "report");
        var rows = await query.OrderByDescending(a => a.Id).Take(take + 1).ToListAsync(ct);
        var more = rows.Count > take;
        if (more) rows.RemoveAt(take);

        var reportIds = rows.Where(r => r.TargetType == "report").Select(r => r.TargetId).ToList();
        var reported = await db.Reports.Where(r => reportIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.TargetPlayerId, ct);
        var names = await NamesAsync(rows.Select(r => r.AdminPlayerId)
            .Concat(rows.Where(r => r.TargetType == "player").Select(r => r.TargetId)).Concat(reported.Values)
            .Concat(Mentioned(rows, PlayerMention())), ct);
        var rooms = await RoomNamesAsync(rows.Where(r => r.TargetType == "room").Select(r => r.TargetId)
            .Concat(Mentioned(rows, RoomMention())), ct);
        var admins = await db.AdminActions.Select(a => a.AdminPlayerId).Distinct().ToListAsync(ct);
        var adminNames = await NamesAsync(admins, ct);
        return Ok(new
        {
            More = more,
            Admins = adminNames.Select(a => new { Id = a.Key, Name = a.Value }).OrderBy(a => a.Name),
            // By id, for the players and rooms a reason mentions ("player=12 room=4").
            PlayerNames = names,
            RoomNames = rooms,
            Items = rows.Select(r => new
            {
                r.Id, At = Utc(r.Timestamp), AdminId = r.AdminPlayerId, AdminName = names.GetValueOrDefault(r.AdminPlayerId),
                r.Action, r.TargetType,
                // Instance ids don't survive as JavaScript numbers.
                TargetId = r.TargetId.ToString(),
                TargetName = r.TargetType switch
                {
                    "player" => names.GetValueOrDefault(r.TargetId),
                    "room" => rooms.GetValueOrDefault(r.TargetId),
                    "report" => reported.TryGetValue(r.TargetId, out var who) ? names.GetValueOrDefault(who) : null,
                    _ => null,
                },
                r.Reason,
            }),
        });
    }

    [GeneratedRegex(@"\b(?:player|from|to|recipient)=(\d{1,18})\b")]
    private static partial Regex PlayerMention();

    [GeneratedRegex(@"\broom=(\d{1,18})\b")]
    private static partial Regex RoomMention();

    private static IEnumerable<long> Mentioned(IEnumerable<AdminActionEntity> rows, Regex mention) =>
        rows.SelectMany(r => mention.Matches(r.Reason ?? "")).Select(m => long.Parse(m.Groups[1].Value));

    // ── Search ───────────────────────────────────────────────────────────────

    /// <summary>Players and rooms whose name matches, best matches first, for
    /// the search box every page has.</summary>
    [HttpGet("search")]
    public async Task<ActionResult> Search([FromQuery] string? q, CancellationToken ct)
    {
        var text = q?.Trim().TrimStart('@', '#', '^').ToLower() ?? "";
        if (text.Length == 0) return Ok(new { Players = Array.Empty<object>(), Rooms = Array.Empty<object>() });
        var number = long.TryParse(text, out var parsed) ? parsed : -1;

        var players = await db.Players.AsNoTracking()
            .Where(p => p.Id != PlayerService.SystemAccountId
                && (p.Id == number || p.Username.ToLower().Contains(text) || p.DisplayName.ToLower().Contains(text)))
            .OrderByDescending(p => p.Id == number || p.Username.ToLower() == text || p.DisplayName.ToLower() == text)
            .ThenByDescending(p => p.Username.ToLower().StartsWith(text) || p.DisplayName.ToLower().StartsWith(text))
            .ThenByDescending(p => p.LastSeenAt)
            .Take(6)
            .Select(p => new
            {
                p.Id, p.Username, p.DisplayName, p.Level, p.LastSeenAt, p.BannedUntil, p.IsAdmin,
                Reports = db.Reports.Count(r => r.ResolvedAt == null && r.TargetPlayerId == p.Id),
            })
            .ToListAsync(ct);
        var rooms = await db.Rooms.AsNoTracking()
            .Where(r => !r.IsDormRoom && (r.Id == number || r.Name.ToLower().Contains(text)))
            .OrderByDescending(r => r.Id == number || r.Name.ToLower() == text)
            .ThenByDescending(r => r.Name.ToLower().StartsWith(text))
            .ThenByDescending(r => r.VisitCount)
            .Take(5)
            .Select(r => new { r.Id, r.Name, r.CreatorPlayerId, r.VisitCount, r.State })
            .ToListAsync(ct);

        var online = presence.RecentlyActivePlayerIds().ToHashSet();
        var inRooms = online.Select(presence.GetRoom).Where(r => r is not null).Select(r => r!.RoomId).ToList();
        var where = players.Where(p => online.Contains(p.Id)).ToDictionary(p => p.Id, p => presence.GetRoom(p.Id)?.RoomId);
        var roomNames = await RoomNamesAsync(where.Values.Select(r => r ?? 0), ct);
        var owners = await NamesAsync(rooms.Select(r => r.CreatorPlayerId), ct);
        return Ok(new
        {
            Players = players.Select(p => new
            {
                p.Id, p.Username, p.DisplayName, p.Level, p.Reports, p.IsAdmin,
                LastSeenAt = Utc(p.LastSeenAt), BannedUntil = Utc(p.BannedUntil),
                Online = online.Contains(p.Id),
                RoomName = where.GetValueOrDefault(p.Id) is long room ? roomNames.GetValueOrDefault(room) : null,
            }),
            Rooms = rooms.Select(r => new
            {
                r.Id, r.Name, r.VisitCount, Archived = r.State != 0,
                OwnerName = owners.GetValueOrDefault(r.CreatorPlayerId),
                PlayersNow = inRooms.Count(id => id == r.Id),
            }),
        });
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private sealed record Person(long Id, string Username, string Name, string? ProfileImageName);

    private async Task<Dictionary<long, Person>> PeopleAsync(IEnumerable<long> ids, CancellationToken ct)
    {
        var wanted = ids.Where(i => i > 0).Distinct().ToList();
        return await db.Players.AsNoTracking().Where(p => wanted.Contains(p.Id))
            .Select(p => new Person(p.Id, p.Username, p.DisplayName != "" ? p.DisplayName : p.Username, p.ProfileImageName))
            .ToDictionaryAsync(p => p.Id, ct);
    }

    private async Task<Dictionary<long, string>> NamesAsync(IEnumerable<long> ids, CancellationToken ct) =>
        (await PeopleAsync(ids, ct)).ToDictionary(p => p.Key, p => p.Value.Name);

    private async Task<Dictionary<long, string>> RoomNamesAsync(IEnumerable<long> ids, CancellationToken ct)
    {
        var wanted = ids.Where(i => i > 0).Distinct().ToList();
        return await db.Rooms.AsNoTracking().Where(r => wanted.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
    }

    private static object Problems(ServerHealth state) =>
        state.Problems.Select(p => new { p.Key, p.Title, p.Detail, Since = Utc(p.Since) }).ToList();

    private static IEnumerable<DateTime> Steps(DateTime from, TimeSpan length, TimeSpan step)
    {
        var count = (int)Math.Ceiling(length / step);
        return Enumerable.Range(0, count).Select(i => from + step * i);
    }

    /// <summary>SQLite hands times back without a zone; without one the
    /// browser would read them as local time.</summary>
    private static DateTime Utc(DateTime at) => DateTime.SpecifyKind(at, DateTimeKind.Utc);
    private static DateTime? Utc(DateTime? at) => at is DateTime value ? Utc(value) : null;

    private void Log(string action, string targetType, long targetId, string reason) =>
        db.AdminActions.Add(new AdminActionEntity
        {
            AdminPlayerId = CurrentAdminId,
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
            Reason = reason.Length > 512 ? reason[..512] : reason,
        });
}
