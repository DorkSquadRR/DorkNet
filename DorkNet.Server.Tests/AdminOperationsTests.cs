using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DorkNet.Server.Controllers.Match;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using DorkNet.Server.Services.Operations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DorkNet.Server.Tests;

/// <summary>The admin dashboard's API: what gets recorded, and what the
/// overview, health, players, history, reports and activity pages read back.</summary>
public sealed class AdminOperationsTests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    private const string Api = "/api/admin/v1";

    // ── Access ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("summary")]
    [InlineData("overview")]
    [InlineData("health")]
    [InlineData("health/requests")]
    [InlineData("players/table")]
    [InlineData("players/1/history")]
    [InlineData("reports/queue")]
    [InlineData("bans")]
    [InlineData("activity")]
    [InlineData("search?q=a")]
    public async Task Pages_are_for_admins_only(string path)
    {
        var player = await PlayerAsync();
        using var client = Client(player);
        using var response = await client.GetAsync($"{Api}/{path}");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ── Recording ────────────────────────────────────────────────────────────

    [Fact]
    public async Task History_merges_rooms_purchases_reports_and_admin_actions()
    {
        var (admin, client) = await AdminAsync();
        var player = await PlayerAsync();
        var reporter = await PlayerAsync();
        var recorder = Service<OperationsRecorder>();
        var worker = Service<OperationsWorker>();

        recorder.WentOnline(player.PlayerId);
        JoinRoom(player.PlayerId, roomId: 100, instanceId: 5_000_000_000_000_000_001);
        await worker.SaveAsync();
        // The client reports the same room over and over; that's one visit.
        JoinRoom(player.PlayerId, roomId: 100, instanceId: 5_000_000_000_000_000_001);
        await worker.SaveAsync();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var level = scope.ServiceProvider.GetRequiredService<LevelService>();
            await level.GrantCurrencyAsync(player.PlayerId, 2, 500, "test");
            await level.GrantCurrencyAsync(player.PlayerId, 2, -120, "buyItem:no-such-item");
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            db.Reports.Add(new ReportEntity { ReporterPlayerId = reporter.PlayerId, TargetPlayerId = player.PlayerId, Message = "Flying in Paintball." });
            await db.SaveChangesAsync();
        }
        await PostAsync(client, $"players/{player.PlayerId}/kick", new { Reason = "Blocking the door" });
        // Taking tokens away is not a purchase.
        await PostAsync(client, $"players/{player.PlayerId}/currency", new { CurrencyType = 2, Amount = -10 });
        await worker.SaveAsync();

        var items = (await GetAsync(client, $"players/{player.PlayerId}/history")).GetProperty("Items").EnumerateArray().ToList();
        Assert.Single(items, i => Kind(i) == "online");
        var room = Assert.Single(items, i => Kind(i) == "room");
        Assert.Equal("5000000000000000001", room.GetProperty("InstanceId").GetString());
        var purchase = Assert.Single(items, i => Kind(i) == "purchase");
        Assert.Equal(120, purchase.GetProperty("Amount").GetInt64());
        Assert.Equal("a store item", purchase.GetProperty("Text").GetString());
        var report = Assert.Single(items, i => Kind(i) == "report");
        Assert.Equal("Flying in Paintball.", report.GetProperty("Text").GetString());
        Assert.False(report.GetProperty("Resolved").GetBoolean());
        var kick = Assert.Single(items, i => Kind(i) == "admin" && i.GetProperty("Action").GetString() == "kick_player");
        Assert.Equal("Blocking the door", kick.GetProperty("Text").GetString());
        Assert.Equal(admin.PlayerId, kick.GetProperty("ActorId").GetInt64());
        Assert.Equal("created", Kind(items[^1]));

        var rooms = (await GetAsync(client, $"players/{player.PlayerId}/history?kind=rooms")).GetProperty("Items").EnumerateArray();
        Assert.All(rooms, i => Assert.Equal("room", Kind(i)));

        // Newest first, and the next page starts where this one stopped.
        var first = await GetAsync(client, $"players/{player.PlayerId}/history?take=2");
        Assert.True(first.GetProperty("More").GetBoolean());
        var before = first.GetProperty("Items")[1].GetProperty("At").GetString()!;
        Assert.EndsWith("Z", before);
        var second = await GetAsync(client, $"players/{player.PlayerId}/history?take=100&before={Uri.EscapeDataString(before)}");
        Assert.Equal(items.Skip(2).Select(Key), second.GetProperty("Items").EnumerateArray().Select(Key));
    }

    [Fact]
    public async Task A_dropped_connection_that_comes_back_is_not_a_new_visit()
    {
        var player = await PlayerAsync();
        var recorder = Service<OperationsRecorder>();
        var worker = Service<OperationsWorker>();
        recorder.WentOnline(player.PlayerId);
        JoinRoom(player.PlayerId, 100, 77);
        await worker.SaveAsync();
        // Split over two saves, as when another replica takes the reconnect.
        recorder.WentOffline(player.PlayerId);
        await worker.SaveAsync();
        recorder.WentOnline(player.PlayerId);
        JoinRoom(player.PlayerId, 100, 77);
        await worker.SaveAsync();
        // And within one.
        recorder.WentOffline(player.PlayerId);
        recorder.WentOnline(player.PlayerId);
        await worker.SaveAsync();

        await using var scope = factory.Services.CreateAsyncScope();
        var kinds = await scope.ServiceProvider.GetRequiredService<DorkNetDbContext>().PlayerActivity
            .Where(a => a.PlayerId == player.PlayerId).OrderBy(a => a.Id).Select(a => a.Kind).ToListAsync();
        Assert.Equal(["online", "room"], kinds);
    }

    [Fact]
    public async Task Requests_are_counted_per_route_and_saved_once()
    {
        var recorder = Service<OperationsRecorder>();
        var worker = Service<OperationsWorker>();
        var route = $"GET /test/{Guid.NewGuid():N}";
        var player = (await PlayerAsync()).PlayerId;
        for (var i = 0; i < 9; i++) recorder.Request(route, 200, 40);
        await worker.SaveAsync();
        recorder.Request(route, 404, 40);
        recorder.Request(route, 500, 3000, player, "Boom");
        await worker.SaveAsync();

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        // More than one row only if a five-minute slot ended in between.
        var rows = await db.RequestMetrics.Where(m => m.Route == route).ToListAsync();
        Assert.InRange(rows.Count, 1, 2);
        Assert.Equal(rows.Count, rows.Select(r => r.At).Distinct().Count());
        Assert.Equal((11, 1, 1), (rows.Sum(r => r.Count), rows.Sum(r => r.Failed), rows.Sum(r => r.Refused)));
        Assert.Equal((10, 1), (rows.Sum(r => r.Ms50), rows.Sum(r => r.MsOver)));
        var failure = await db.RequestFailures.SingleAsync(f => f.Route == route);
        Assert.Equal(("Boom", player, 500), (failure.Error, failure.PlayerId, failure.Status));
    }

    [Fact]
    public async Task Game_requests_are_recorded_by_route_and_the_dashboards_own_are_not()
    {
        var (_, client) = await AdminAsync();
        await GetAsync(client, "summary");
        using var game = Client(await PlayerAsync(), "api");
        using (await game.GetAsync("/api/config/v2")) { }
        using (await game.GetAsync("/no/such/address/12345")) { }
        await Service<OperationsWorker>().SaveAsync();

        await using var scope = factory.Services.CreateAsyncScope();
        var routes = await scope.ServiceProvider.GetRequiredService<DorkNetDbContext>().RequestMetrics
            .Select(m => m.Route).Distinct().ToListAsync();
        Assert.Contains("GET /api/config/v2", routes, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(routes, r => r.Contains("api/admin"));
        Assert.DoesNotContain(routes, r => r.Contains("12345"));
    }

    [Theory]
    [InlineData(new[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, null)]
    [InlineData(new[] { 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, 5)]
    [InlineData(new[] { 0, 0, 4, 4, 0, 0, 0, 0, 0, 0, 0 }, 50)]
    [InlineData(new[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3 }, 2500)]
    public void Median_is_read_off_the_range_it_falls_in(int[] counts, int? expected) =>
        Assert.Equal(expected, LatencyHistogram.Median(counts));

    // ── Overview, health ─────────────────────────────────────────────────────

    [Fact]
    public async Task Overview_shows_the_peak_and_leaves_gaps_where_nothing_was_recorded()
    {
        var (_, client) = await AdminAsync();
        var now = DateTime.UtcNow;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            db.ServerSamples.AddRange(
                new ServerSampleEntity { At = OperationsRecorder.SlotOf(now.AddHours(-10)), PlayersOnline = 9_000 },
                new ServerSampleEntity { At = OperationsRecorder.SlotOf(now.AddDays(-7).AddHours(-10)), PlayersOnline = 4_000 });
            await db.SaveChangesAsync();
        }

        var overview = await GetAsync(client, "overview?range=24h");
        Assert.Equal(9_000, overview.GetProperty("Peak").GetInt32());
        var players = overview.GetProperty("Players").EnumerateArray().ToList();
        var before = overview.GetProperty("Before").EnumerateArray().ToList();
        Assert.Equal((48, 48), (players.Count, before.Count));
        var busiest = players.FindIndex(p => p.ValueKind == JsonValueKind.Number && p.GetInt32() == 9_000);
        Assert.InRange(busiest, 26, 28);
        Assert.Equal(4_000, before[busiest].GetInt32());
        Assert.Contains(players, p => p.ValueKind == JsonValueKind.Null);
        Assert.Equal(overview.GetProperty("Online").GetInt32(), players[^1].GetInt32());

        using var unknown = await client.GetAsync($"{Api}/overview?range=5y");
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Failing_uploads_and_requests_become_problems()
    {
        // Its own server: the health answer is shared for a few seconds.
        await using var own = new DorkNetServerFactory();
        var (_, client) = await AdminAsync(own);
        var recorder = own.Services.GetRequiredService<OperationsRecorder>();
        for (var i = 0; i < 17; i++) recorder.Storage(write: true, ok: true, 20);
        for (var i = 0; i < 3; i++) recorder.Storage(write: true, ok: false, 20, "TimeoutException: too slow");
        for (var i = 0; i < 3; i++) recorder.Request("POST /api/broken", 500, 20, null, "Boom");
        // Two failures are noise.
        for (var i = 0; i < 2; i++) recorder.Request("GET /api/unlucky", 500, 20, null, "Boom");
        await own.Services.GetRequiredService<OperationsWorker>().SaveAsync();

        var health = await GetAsync(client, "health");
        var checks = health.GetProperty("Checks").EnumerateArray().ToDictionary(c => c.GetProperty("Key").GetString()!);
        Assert.Equal("ok", checks["database"].GetProperty("State").GetString());
        Assert.Equal("off", checks["cache"].GetProperty("State").GetString());
        Assert.Equal("warn", checks["storage"].GetProperty("State").GetString());
        Assert.Equal("15% of uploads fail", checks["storage"].GetProperty("Detail").GetString());
        var problems = health.GetProperty("Problems").EnumerateArray().ToDictionary(p => p.GetProperty("Key").GetString()!);
        Assert.Equal(["route:POST /api/broken", "storage"], problems.Keys.Order());
        Assert.Equal(JsonValueKind.String, problems["storage"].GetProperty("Since").ValueKind);

        var requests = await GetAsync(client, "health/requests?range=1h");
        // Storage calls are inside requests, so they aren't counted twice.
        Assert.Equal(5, requests.GetProperty("Failed").EnumerateArray().Sum(f => f.GetInt32()));
        Assert.Equal("POST /api/broken", requests.GetProperty("Routes")[0].GetProperty("Route").GetString());
        Assert.Equal("Boom", requests.GetProperty("Failures").EnumerateArray()
            .First(f => f.GetProperty("Route").GetString() == "POST /api/broken").GetProperty("Error").GetString());
    }

    // ── Players ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Players_table_filters_sorts_and_pages()
    {
        var (admin, client) = await AdminAsync();
        var tag = $"tbl{Guid.NewGuid():N}"[..12];
        var ids = new List<long>();
        for (var i = 0; i < 5; i++) ids.Add((await PlayerAsync()).PlayerId);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            foreach (var (id, i) in ids.Select((id, i) => (id, i)))
            {
                var row = await db.Players.FirstAsync(p => p.Id == id);
                (row.Username, row.DisplayName, row.Level) = ($"{tag}{i}", $"{tag.ToUpper()} {i}", i + 1);
            }
            db.Reports.Add(new ReportEntity { ReporterPlayerId = admin.PlayerId, TargetPlayerId = ids[2], Message = "x" });
            (await db.Players.FirstAsync(p => p.Id == ids[4])).BannedUntil = DateTime.UtcNow.AddDays(1);
            await db.SaveChangesAsync();
        }
        Service<PlayerPresenceService>().MarkActive(ids[1]);
        JoinRoom(ids[1], 100, 991);

        async Task<List<long>> Ids(string query) => (await GetAsync(client, $"players/table?query={tag}&{query}"))
            .GetProperty("Rows").EnumerateArray().Select(r => r.GetProperty("Id").GetInt64()).ToList();

        Assert.Equal(ids[2], (await Ids("view=everyone"))[0]);
        Assert.Equal(ids, await Ids("view=everyone&sort=level&ascending=true"));
        Assert.Equal([ids[1]], await Ids("view=online&roomId=100"));
        Assert.Equal([ids[2]], await Ids("view=reported"));
        Assert.Equal([ids[4]], await Ids("view=banned"));
        Assert.Equal([ids[3], ids[2]], await Ids("view=everyone&minLevel=3&maxLevel=4&sort=level"));
        Assert.Equal(ids.Take(4).Skip(2), await Ids("view=everyone&sort=level&ascending=true&skip=2&take=2"));

        var page = await GetAsync(client, $"players/table?query={tag}&view=everyone&take=2");
        Assert.Equal(5, page.GetProperty("Total").GetInt32());
        using var unknown = await client.GetAsync($"{Api}/players/table?view=nope");
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Notes_are_kept_with_the_player_and_removed_with_the_account()
    {
        var (_, client) = await AdminAsync();
        var player = await PlayerAsync();
        await PostAsync(client, $"players/{player.PlayerId}/notes", new { Text = "  Keep an eye on them.  " });
        await PostAsync(client, $"players/{player.PlayerId}/notes", new { Text = "Second" });
        using (var empty = await client.PostAsJsonAsync($"{Api}/players/{player.PlayerId}/notes", new { Text = " " }))
            Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        var notes = (await GetAsync(client, $"players/{player.PlayerId}/summary")).GetProperty("Notes").EnumerateArray().ToList();
        Assert.Equal(["Second", "Keep an eye on them."], notes.Select(n => n.GetProperty("Text").GetString()));
        using (var removed = await client.DeleteAsync($"{Api}/notes/{notes[0].GetProperty("Id").GetInt64()}"))
            Assert.Equal(HttpStatusCode.OK, removed.StatusCode);

        Service<OperationsRecorder>().WentOnline(player.PlayerId);
        await Service<OperationsWorker>().SaveAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        Assert.Single(await db.PlayerNotes.Where(n => n.PlayerId == player.PlayerId).ToListAsync());
        await PlayerAccountPurge.PurgeAsync(db, player.PlayerId, PlayerService.SystemAccountId);
        Assert.False(await db.PlayerNotes.AnyAsync(n => n.PlayerId == player.PlayerId));
        Assert.False(await db.PlayerActivity.AnyAsync(a => a.PlayerId == player.PlayerId));

        // Entries that were still waiting when the account went don't bring it back.
        await db.Players.Where(p => p.Id == player.PlayerId).ExecuteDeleteAsync();
        Service<OperationsRecorder>().Purchased(player.PlayerId, 2, 10, "late");
        Service<OperationsRecorder>().Request("GET /late", 500, 1, player.PlayerId, "late");
        await Service<OperationsWorker>().SaveAsync();
        Assert.False(await db.PlayerActivity.AnyAsync(a => a.PlayerId == player.PlayerId));
        Assert.Null((await db.RequestFailures.SingleAsync(f => f.Route == "GET /late")).PlayerId);
    }

    // ── Reports, bans, activity, search ──────────────────────────────────────

    [Fact]
    public async Task Report_queue_names_people_and_closing_keeps_earlier_decisions()
    {
        var (admin, client) = await AdminAsync();
        var (target, reporter) = (await PlayerAsync(), await PlayerAsync());
        long open, closed;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            var a = new ReportEntity { ReporterPlayerId = reporter.PlayerId, TargetPlayerId = target.PlayerId, RoomId = 100, Message = "Shooting through walls." };
            var b = new ReportEntity
            {
                ReporterPlayerId = reporter.PlayerId, TargetPlayerId = target.PlayerId,
                ResolvedAt = DateTime.UtcNow, ResolverAdminId = 1, ResolutionNote = "first",
            };
            db.Reports.AddRange(a, b);
            await db.SaveChangesAsync();
            (open, closed) = (a.Id, b.Id);
        }

        var row = Assert.Single((await GetAsync(client, $"reports/queue?playerId={target.PlayerId}")).EnumerateArray());
        Assert.Equal("Shooting through walls.", row.GetProperty("Message").GetString());
        Assert.Equal("player", row.GetProperty("TargetType").GetString());
        Assert.Equal(target.PlayerId, row.GetProperty("Player").GetProperty("Id").GetInt64());
        Assert.False(string.IsNullOrEmpty(row.GetProperty("Reporter").GetProperty("Name").GetString()));
        Assert.False(string.IsNullOrEmpty(row.GetProperty("RoomName").GetString()));

        // One reported thing at a time: the player's room is not the player.
        async Task<int> AboutAsync(string about) => (await GetAsync(client, $"reports/queue?about={about}")).GetArrayLength();
        Assert.Equal(1, await AboutAsync($"player-{target.PlayerId}"));
        Assert.Equal(0, await AboutAsync($"room-{target.PlayerId}"));
        using (var unknown = await client.GetAsync($"{Api}/reports/queue?about=nonsense"))
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        var result = await PostAsync(client, "reports/close", new { Ids = new[] { open, closed }, Note = "Banned for 7 days" });
        Assert.Equal(1, result.GetProperty("Closed").GetInt32());
        var done = (await GetAsync(client, $"reports/queue?state=closed&playerId={target.PlayerId}")).EnumerateArray()
            .ToDictionary(r => r.GetProperty("Id").GetInt64());
        Assert.Equal("Banned for 7 days", done[open].GetProperty("ResolutionNote").GetString());
        Assert.Equal(admin.PlayerId, done[open].GetProperty("Resolver").GetProperty("Id").GetInt64());
        Assert.Equal("first", done[closed].GetProperty("ResolutionNote").GetString());
    }

    [Fact]
    public async Task Bans_and_activity_say_who_did_what_and_why()
    {
        var (admin, client) = await AdminAsync();
        var player = await PlayerAsync();
        await PostAsync(client, $"players/{player.PlayerId}/ban", new { DurationDays = 1, Reason = "Cheating" });

        var ban = (await GetAsync(client, "bans?endingHours=48")).EnumerateArray()
            .Single(b => b.GetProperty("Id").GetInt64() == player.PlayerId);
        Assert.Equal("Cheating", ban.GetProperty("Reason").GetString());
        Assert.False(string.IsNullOrEmpty(ban.GetProperty("BannedBy").GetString()));
        Assert.DoesNotContain((await GetAsync(client, "bans?endingHours=2")).EnumerateArray(),
            b => b.GetProperty("Id").GetInt64() == player.PlayerId);

        var activity = await GetAsync(client, $"activity?adminId={admin.PlayerId}&target=player");
        var entry = Assert.Single(activity.GetProperty("Items").EnumerateArray());
        Assert.Equal("ban_player", entry.GetProperty("Action").GetString());
        Assert.Equal(player.PlayerId.ToString(), entry.GetProperty("TargetId").GetString());
        Assert.False(string.IsNullOrEmpty(entry.GetProperty("TargetName").GetString()));
        var older = await GetAsync(client, $"activity?adminId={admin.PlayerId}&before={entry.GetProperty("Id").GetInt64()}");
        Assert.Empty(older.GetProperty("Items").EnumerateArray());

        // A reason names people and rooms by number; the page needs their names.
        string username, roomName;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            username = (await db.Players.FirstAsync(p => p.Id == player.PlayerId)).DisplayName;
            var room = await db.Rooms.FirstAsync(r => !r.IsDormRoom);
            roomName = room.Name;
            db.AdminActions.Add(new()
            {
                AdminPlayerId = admin.PlayerId, Action = "test_mention", TargetType = "server", TargetId = 0,
                Reason = $"player={player.PlayerId} room={room.Id}", Timestamp = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }
        var mention = await GetAsync(client, $"activity?adminId={admin.PlayerId}&action=test_mention");
        Assert.Equal("test_mention", Assert.Single(mention.GetProperty("Items").EnumerateArray()).GetProperty("Action").GetString());
        Assert.Contains(mention.GetProperty("PlayerNames").EnumerateObject(),
            n => n.Name == player.PlayerId.ToString() && n.Value.GetString() == username);
        Assert.Contains(mention.GetProperty("RoomNames").EnumerateObject(), n => n.Value.GetString() == roomName);
    }

    [Fact]
    public async Task Room_list_says_who_made_each_room_and_how_often_it_was_visited()
    {
        var (_, client) = await AdminAsync();
        var player = await PlayerAsync();
        long roomId;
        string creator;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            var room = await db.Rooms.FirstAsync(r => !r.IsDormRoom);
            (room.CreatorPlayerId, room.VisitCount, roomId) = (player.PlayerId, 41, room.Id);
            creator = (await db.Players.FirstAsync(p => p.Id == player.PlayerId)).DisplayName;
            await db.SaveChangesAsync();
        }
        var listed = (await GetAsync(client, "rooms")).EnumerateArray().Single(r => r.GetProperty("Id").GetInt64() == roomId);
        Assert.Equal(creator, listed.GetProperty("CreatorName").GetString());
        Assert.Equal(41, listed.GetProperty("VisitCount").GetInt32());
    }

    [Fact]
    public async Task Search_finds_players_and_rooms_and_puts_exact_names_first()
    {
        var (_, client) = await AdminAsync();
        var tag = $"find{Guid.NewGuid():N}"[..12];
        var (exact, longer) = (await PlayerAsync(), await PlayerAsync());
        string roomName;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            (await db.Players.FirstAsync(p => p.Id == longer.PlayerId)).Username = $"The{tag}";
            (await db.Players.FirstAsync(p => p.Id == exact.PlayerId)).Username = tag;
            roomName = (await db.Rooms.FirstAsync(r => !r.IsDormRoom)).Name;
            await db.SaveChangesAsync();
        }
        var players = (await GetAsync(client, $"search?q={tag.ToUpper()}")).GetProperty("Players").EnumerateArray()
            .Select(p => p.GetProperty("Id").GetInt64());
        Assert.Equal([exact.PlayerId, longer.PlayerId], players);
        var rooms = (await GetAsync(client, $"search?q={Uri.EscapeDataString(roomName)}")).GetProperty("Rooms");
        Assert.Equal(roomName, rooms[0].GetProperty("Name").GetString());
        Assert.Empty((await GetAsync(client, "search?q=")).GetProperty("Players").EnumerateArray());
    }

    [Fact]
    public async Task Live_rooms_date_from_the_player_who_has_been_there_longest()
    {
        var (_, client) = await AdminAsync();
        var player = await PlayerAsync();
        const long instance = 8_100_000_000_000_000_003;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            // Someone who used this instance id last month and is gone.
            db.PlayerActivity.Add(new() { PlayerId = 999_999_1, Kind = "room", RefId = 100, InstanceId = instance, At = DateTime.UtcNow.AddDays(-30) });
            await db.SaveChangesAsync();
        }
        JoinRoom(player.PlayerId, 100, instance);
        Service<PlayerPresenceService>().MarkActive(player.PlayerId);
        await Service<OperationsWorker>().SaveAsync();
        var row = (await GetAsync(client, "instances")).EnumerateArray()
            .Single(i => i.GetProperty("RoomInstanceId").GetString() == instance.ToString());
        Assert.InRange(row.GetProperty("Since").GetDateTime(), DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(1));
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static string? Kind(JsonElement item) => item.GetProperty("Kind").GetString();
    private static string? Key(JsonElement item) => item.GetProperty("Key").GetString();

    /// <summary>A gift whose answer got lost is sent again with the same id,
    /// perhaps while the first try is still running.</summary>
    [Fact]
    public async Task A_gift_sent_again_with_the_same_id_arrives_once()
    {
        var (_, client) = await AdminAsync();
        var (player, other) = (await PlayerAsync(), await PlayerAsync());
        var id = Guid.NewGuid();
        Task<HttpResponseMessage> Send(long to, Guid? request) =>
            client.PostAsJsonAsync($"{Api}/players/{to}/gift", new { CurrencyType = 2, Currency = 500, RequestId = request });

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Send(player.PlayerId, id)));
        var ids = new HashSet<long>();
        foreach (var answer in answers)
        {
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            ids.Add((await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("Id").GetInt64());
        }
        Assert.Single(ids);
        // The same send reaches the next player, and another send is another gift.
        Assert.Equal(HttpStatusCode.OK, (await Send(other.PlayerId, id)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(player.PlayerId, Guid.NewGuid())).StatusCode);
        // Without an id every request counts, as before.
        Assert.Equal(HttpStatusCode.OK, (await Send(other.PlayerId, null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(other.PlayerId, null)).StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        Assert.Equal(2, await db.GiftPackages.CountAsync(g => g.RecipientPlayerId == player.PlayerId));
        Assert.Equal(3, await db.GiftPackages.CountAsync(g => g.RecipientPlayerId == other.PlayerId));
        Assert.Equal(2, await db.AdminActions.CountAsync(a => a.Action == "send_gift" && a.TargetId == player.PlayerId));
    }

    private T Service<T>() where T : notnull => factory.Services.GetRequiredService<T>();

    private void JoinRoom(long playerId, long roomId, long instanceId) =>
        Service<PlayerPresenceService>().SetRoom(playerId, new RoomInstanceDto
        {
            RoomInstanceId = instanceId, RoomId = roomId, Name = "Room", PhotonRoomId = $"^i{instanceId}", MaxCapacity = 8,
        });

    private async Task<GameClientSession> PlayerAsync(DorkNetServerFactory? on = null)
    {
        using var setup = Client(null, "api", on);
        return await GameClientSessionFactory.CreateAsync(setup, factory.ApexDomain);
    }

    private async Task<(GameClientSession Session, HttpClient Client)> AdminAsync(DorkNetServerFactory? on = null)
    {
        var session = await PlayerAsync(on);
        await using var scope = (on ?? factory).Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DorkNetDbContext>().Players
            .Where(p => p.Id == session.PlayerId).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsAdmin, true));
        return (session, Client(session, "admin", on));
    }

    private HttpClient Client(GameClientSession? session, string host = "admin", DorkNetServerFactory? on = null)
    {
        var client = (on ?? factory).CreateClient(new() { AllowAutoRedirect = false });
        client.BaseAddress = new Uri($"http://{host}.{factory.ApexDomain}");
        client.DefaultRequestHeaders.UserAgent.ParseAdd("RecRoom/2023.03.21");
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-DorkNet-Version", "march_2023_03_21");
        if (session is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return client;
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string path) =>
        await ReadAsync(await client.GetAsync($"{Api}/{path}"));

    private static async Task<JsonElement> PostAsync(HttpClient client, string path, object body) =>
        await ReadAsync(await client.PostAsJsonAsync($"{Api}/{path}", body));

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {text[..Math.Min(600, text.Length)]}");
            return JsonDocument.Parse(text).RootElement.Clone();
        }
    }
}
