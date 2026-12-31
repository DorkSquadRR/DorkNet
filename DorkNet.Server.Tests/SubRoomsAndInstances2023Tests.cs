using System.Net.Http.Headers;
using System.Text.Json;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Hubs;
using DorkNet.Server.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DorkNet.Server.Tests;

/// <summary>
/// Sub-room ids and the room instance browser for the 2023 client.
/// <list type="bullet">
/// <item>The client will not load a sub-room whose id is not positive
/// (SubroomModel.DOKCPLJOKIE: <c>RoomId &gt; 0 &amp;&amp; SubroomId &gt; 0</c>),
/// so the wire SubRoomId is OrderIndex + 1 everywhere the client sees it:
/// room details, sub-room routes, matchmaking and the instance browser.</item>
/// <item>A new room always owns a real, named entry sub-room, and a startup
/// pass repairs rooms that lack one.</item>
/// <item><c>GET room/{id}/instances</c> lists live instances with their real
/// players, including the private instance of a private room for the people
/// allowed into it.</item>
/// </list>
/// </summary>
public sealed class SubRoomsAndInstances2023Tests : IClassFixture<DorkNetServerFactory>
{
    private readonly DorkNetServerFactory _factory;

    public SubRoomsAndInstances2023Tests(DorkNetServerFactory factory) => _factory = factory;

    [Fact]
    public void Wire_sub_room_ids_are_positive_and_round_trip()
    {
        Assert.Equal(1, RoomSceneIds.ToWire(0));
        Assert.Equal(3, RoomSceneIds.ToWire(2));
        Assert.Equal(0, RoomSceneIds.ToOrderIndex(1));
        Assert.Equal(2, RoomSceneIds.ToOrderIndex(3));
        // 0 (cached client state, bare matchmake) is the entry sub-room.
        Assert.Equal(0, RoomSceneIds.ToOrderIndex(0));
        Assert.Equal(0, RoomSceneIds.ToOrderIndex(-1));
    }

    [Fact]
    public async Task Details_matchmaking_and_sub_room_routes_share_the_wire_id()
    {
        var owner = await PlayerAsync();
        var roomId = await SeedRoomAsync(owner.PlayerId, accessibility: 1, scenes: new[] { "Home", "Arena" });

        using var rooms = Client("rooms", owner);
        var details = await GetJsonAsync(rooms, $"/roomserver/rooms/{roomId}");
        var subRooms = details.GetProperty("SubRooms").EnumerateArray().ToList();
        Assert.Equal(new long[] { 1, 2 }, subRooms.Select(s => s.GetProperty("SubRoomId").GetInt64()));
        Assert.Equal("Home", subRooms[0].GetProperty("Name").GetString());

        // matchmake/room/{id}/{sub} takes the wire id and echoes it.
        using var match = Client("match", owner);
        var arena = await PostFormAsync(match, $"/matchmake/room/{roomId}/2");
        Assert.Equal(2, arena.GetProperty("roomInstance").GetProperty("subRoomId").GetInt64());
        var lobby = await PostFormAsync(match, $"/matchmake/room/{roomId}");
        Assert.Equal(1, lobby.GetProperty("roomInstance").GetProperty("subRoomId").GetInt64());

        // A sub-room route addressed by wire id 2 edits OrderIndex 1.
        using (var rename = await rooms.PutAsync($"/roomserver/rooms/{roomId}/subrooms/2/name",
                   new FormUrlEncodedContent(new Dictionary<string, string> { ["name"] = "Basement" })))
            Assert.True(rename.IsSuccessStatusCode, await rename.Content.ReadAsStringAsync());

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        Assert.Equal("Basement", (await db.RoomScenes.SingleAsync(s => s.RoomId == roomId && s.OrderIndex == 1)).Name);
        Assert.Equal("Home", (await db.RoomScenes.SingleAsync(s => s.RoomId == roomId && s.OrderIndex == 0)).Name);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)] // a private room keeps one instance row per sub-room
    public async Task The_owners_player_limit_is_the_rooms(int accessibility)
    {
        var owner = await PlayerAsync();
        var roomId = await SeedRoomAsync(owner.PlayerId, accessibility, scenes: new[] { "Home", "Cellar" });
        using var rooms = Client("rooms", owner);
        using var match = Client("match", owner);
        Assert.Equal(8, await EnterAsync(1));

        // The owner is inside while changing it.
        Assert.Equal(12, await SetAsync("subrooms/1/maxplayers", "maxPlayers", "12"));
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var inside = scope.ServiceProvider.GetRequiredService<PlayerPresenceService>().GetRoom(owner.PlayerId);
            Assert.Equal(12, inside!.MaxCapacity);
        }
        Assert.Equal(12, await SetAsync("subrooms/2/modify", "maxPlayers", "4"));
        Assert.Equal((12, 4), (await EnterAsync(1), await EnterAsync(2)));

        // Which sub-rooms count is up to the owner as well.
        Assert.Equal(20, await SetAsync("subrooms/2/maxplayers", "maxPlayers", "20"));
        if (accessibility == 1)
        {
            Assert.Equal(20, await SetAsync("subrooms/2/accessibility", "accessibility", "Private"));
            Assert.Equal(12, await SetAsync("max_player_calculation_mode", "maxPlayerCalculationMode", "OnlyEntrySubrooms"));
            Assert.Equal(20, await SetAsync("max_player_calculation_mode", "maxPlayerCalculationMode", "AllSubrooms"));
        }
        using var gone = await rooms.DeleteAsync($"/roomserver/rooms/{roomId}/subrooms/2");
        Assert.Equal(12, Limit(JsonDocument.Parse(await gone.Content.ReadAsStringAsync()).RootElement));

        async Task<int> EnterAsync(int subRoom) => (await PostFormAsync(match, $"/matchmake/room/{roomId}/{subRoom}"))
            .GetProperty("roomInstance").GetProperty("maxCapacity").GetInt32();
        async Task<int> SetAsync(string route, string key, string value)
        {
            using var answer = await rooms.PutAsync($"/roomserver/rooms/{roomId}/{route}",
                new FormUrlEncodedContent(new Dictionary<string, string> { [key] = value }));
            var text = await answer.Content.ReadAsStringAsync();
            Assert.True(answer.IsSuccessStatusCode, text);
            return Limit(JsonDocument.Parse(text).RootElement);
        }
        static int Limit(JsonElement answer) => answer.GetProperty("value").GetProperty("MaxPlayers").GetInt32();
    }

    [Fact]
    public async Task Cloning_a_template_without_scene_rows_creates_a_named_home_sub_room()
    {
        var owner = await PlayerAsync();
        var templateId = await SeedRoomAsync(1, accessibility: 1, scenes: Array.Empty<string>(), isAg: true);

        using var rooms = Client("rooms", owner);
        using var resp = await rooms.PostAsync($"/roomserver/rooms/{templateId}/clone",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["name"] = $"Fresh{Guid.NewGuid():N}"[..20] }));
        var text = await resp.Content.ReadAsStringAsync();
        Assert.True(resp.IsSuccessStatusCode, text);
        using var json = JsonDocument.Parse(text);
        var value = json.RootElement.GetProperty("value");
        var cloneId = value.GetProperty("RoomId").GetInt64();
        var sub = value.GetProperty("SubRooms").EnumerateArray().Single();
        Assert.Equal(1, sub.GetProperty("SubRoomId").GetInt64());
        Assert.Equal("Home", sub.GetProperty("Name").GetString());

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        var scene = await db.RoomScenes.SingleAsync(s => s.RoomId == cloneId);
        Assert.Equal(0, scene.OrderIndex);
        Assert.Equal("Home", scene.Name);
        Assert.Equal("a75f7547-79eb-47c6-8986-6767abcb4f92", scene.RoomSceneLocationId);
    }

    [Fact]
    public async Task Startup_repair_gives_scene_less_rooms_a_home_and_names_blank_rows()
    {
        var bare = await SeedRoomAsync(1, accessibility: 0, scenes: Array.Empty<string>());
        var blank = await SeedRoomAsync(1, accessibility: 0, scenes: new[] { "", " " });

        await using var scope = _factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<RoomService>();
        var (added, renamed) = await service.RepairRoomScenesAsync();
        Assert.True(added >= 1);
        Assert.True(renamed >= 2);

        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        var home = await db.RoomScenes.SingleAsync(s => s.RoomId == bare);
        Assert.Equal((0, "Home"), (home.OrderIndex, home.Name));
        var names = await db.RoomScenes.Where(s => s.RoomId == blank).OrderBy(s => s.OrderIndex).Select(s => s.Name).ToListAsync();
        Assert.Equal(new[] { "Home", "Subroom 2" }, names);

        // Idempotent.
        Assert.Equal((0, 0), await service.RepairRoomScenesAsync());
    }

    [Fact]
    public async Task Room_level_restore_also_restores_the_entry_sub_room()
    {
        var owner = await PlayerAsync();
        var roomId = await SeedRoomAsync(owner.PlayerId, accessibility: 0, scenes: new[] { "Home", "Back" });
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            await db.RoomScenes.Where(s => s.RoomId == roomId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.DataBlobName, "blob-old"));
            db.RoomDataBlobs.Add(new RoomDataBlobEntity { RoomId = roomId, BlobName = "blob-new", UploadedByPlayerId = owner.PlayerId });
            await db.SaveChangesAsync();
        }

        using var api = Client("api", owner);
        using var response = await api.PostAsync("/api/rooms/v1/restore", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["roomId"] = roomId.ToString(), ["blobName"] = "blob-new",
        }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());

        await using var check = _factory.Services.CreateAsyncScope();
        var checkDb = check.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        var blobs = await checkDb.RoomScenes.AsNoTracking().Where(s => s.RoomId == roomId)
            .OrderBy(s => s.OrderIndex).Select(s => s.DataBlobName).ToListAsync();
        // The entry sub-room follows the restore; other sub-rooms keep theirs.
        Assert.Equal(new[] { "blob-new", "blob-old" }, blobs);
    }

    [Fact]
    public async Task Startup_repair_restores_a_missing_entry_sub_room_next_to_others()
    {
        var roomId = await SeedRoomAsync(1, accessibility: 0, scenes: new[] { "Home", "Back" });
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        await db.RoomScenes.Where(s => s.RoomId == roomId && s.OrderIndex == 0).ExecuteDeleteAsync();

        var service = scope.ServiceProvider.GetRequiredService<RoomService>();
        var (added, _) = await service.RepairRoomScenesAsync();
        Assert.True(added >= 1);

        var scenes = await db.RoomScenes.AsNoTracking().Where(s => s.RoomId == roomId)
            .OrderBy(s => s.OrderIndex).Select(s => new { s.OrderIndex, s.Name }).ToListAsync();
        Assert.Equal(new[] { (0, "Home"), (1, "Back") }, scenes.Select(s => (s.OrderIndex, s.Name)));
        Assert.Equal((0, 0), await service.RepairRoomScenesAsync());
    }

    [Fact]
    public async Task Instance_browser_lists_the_private_instance_with_its_players_for_allowed_callers()
    {
        var owner = await PlayerAsync();
        var coOwner = await PlayerAsync();
        var stranger = await PlayerAsync();
        var roomId = await SeedRoomAsync(owner.PlayerId, accessibility: 0, scenes: new[] { "Home" });
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            db.RoomRoles.Add(new RoomRoleEntity
            {
                RoomId = roomId, PlayerId = coOwner.PlayerId, Role = RoomRoleRules.StoredCoOwner, Accepted = true,
            });
            await db.SaveChangesAsync();
        }

        using var ownerMatch = Client("match", owner);
        var joined = await PostFormAsync(ownerMatch, $"/matchmake/room/{roomId}");
        var instanceId = joined.GetProperty("roomInstance").GetProperty("roomInstanceId").GetInt64();

        foreach (var viewer in new[] { owner, coOwner })
        {
            using var match = Client("match", viewer);
            var list = await GetJsonAsync(match, $"/room/{roomId}/instances");
            var row = list.EnumerateArray().Single();
            Assert.Equal(instanceId, row.GetProperty("roomInstanceId").GetInt64());
            Assert.Equal(roomId, row.GetProperty("roomId").GetInt64());
            Assert.Equal(1, row.GetProperty("subRoomId").GetInt64());
            Assert.False(row.GetProperty("isFull").GetBoolean());
            Assert.Equal(new[] { (int)owner.PlayerId },
                row.GetProperty("playerIds").EnumerateArray().Select(p => p.GetInt32()));
        }

        // Someone with no way into the private room is not shown it.
        using var strangerMatch = Client("match", stranger);
        var hidden = await GetJsonAsync(strangerMatch, $"/room/{roomId}/instances");
        Assert.Empty(hidden.EnumerateArray());
    }

    [Fact]
    public void Private_instance_visibility_rule()
    {
        var row = new PrivateInstanceEntity { Id = 5, OwnerPlayerId = 3 };
        Assert.True(Controllers.Match.MatchController.CanSeePrivateInstance(9, true, Array.Empty<long>(), row, false));
        Assert.True(Controllers.Match.MatchController.CanSeePrivateInstance(9, false, new long[] { 9 }, row, false));
        Assert.True(Controllers.Match.MatchController.CanSeePrivateInstance(3, false, Array.Empty<long>(), row, false));
        Assert.True(Controllers.Match.MatchController.CanSeePrivateInstance(9, false, Array.Empty<long>(), row, true));
        Assert.False(Controllers.Match.MatchController.CanSeePrivateInstance(9, false, Array.Empty<long>(), row, false));
        Assert.False(Controllers.Match.MatchController.CanSeePrivateInstance(0, true, Array.Empty<long>(), row, true));
    }

    // ── helpers ─────────────────────────────────────────────────────────

    /// <summary>Joining a room leads to the sub-room its owner chose to start
    /// in, with that one's own save and not the first one's.</summary>
    [Fact]
    public async Task Joining_a_room_leads_to_its_entry_sub_room()
    {
        var owner = await PlayerAsync();
        var roomId = await SeedRoomAsync(owner.PlayerId, accessibility: 0, scenes: new[] { "Home", "Cellar" });
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            await db.Rooms.Where(r => r.Id == roomId).ExecuteUpdateAsync(s => s.SetProperty(r => r.CurrentDataBlobName, "home.dat"));
            await db.RoomScenes.Where(s => s.RoomId == roomId && s.OrderIndex == 0).ExecuteUpdateAsync(s => s.SetProperty(r => r.DataBlobName, "home.dat"));
        }
        using var match = Client("match", owner);
        using var rooms = Client("rooms", owner);
        async Task ChooseAsync(int subRoom, int accessibility)
        {
            using var chosen = await rooms.PutAsync($"/roomserver/rooms/{roomId}/subrooms/{subRoom}/accessibility",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["accessibility"] = $"{accessibility}" }));
            Assert.True(chosen.IsSuccessStatusCode, await chosen.Content.ReadAsStringAsync());
        }
        async Task LandsInAsync(long subRoom, string blob)
        {
            var instance = (await PostFormAsync(match, $"/matchmake/room/{roomId}")).GetProperty("roomInstance");
            Assert.Equal((subRoom, blob), (instance.GetProperty("subRoomId").GetInt64(), instance.GetProperty("dataBlob").GetString()));
        }

        await LandsInAsync(1, "home.dat"); // nothing chosen
        await ChooseAsync(2, 1);
        await LandsInAsync(2, "");
        await ChooseAsync(1, 1);
        await LandsInAsync(1, "home.dat"); // both: the first of them
    }

    /// <summary>A save tells everyone in the instance, and the client goes to
    /// the sub-room its own presence names: that must be the one it is in.</summary>
    [Fact]
    public async Task Saving_a_sub_room_leaves_the_player_in_it()
    {
        var hub = new CapturingHubContext();
        using var server = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IHubContext<NotifyHub>>();
            s.AddSingleton<IHubContext<NotifyHub>>(hub);
        }));
        using var owner = await TestPlayer.SignInAsync(server, _factory.ApexDomain);
        var roomId = await SeedRoomAsync(owner.Id, accessibility: 0, scenes: new[] { "Home", "Cellar" });
        Assert.Equal(200, (await owner.FormAsync(HttpMethod.Put, "match", "player/statusvisibility", ("statusVisibility", 2))).Status);
        Assert.Equal(200, (await owner.FormAsync(HttpMethod.Post, "match", $"matchmake/room/{roomId}/2")).Status);

        using var friend = await TestPlayer.SignInAsync(server, _factory.ApexDomain);
        var coOwner = friend.Id;
        await _factory.DbAsync(async db =>
        {
            db.RoomRoles.Add(new RoomRoleEntity { RoomId = roomId, PlayerId = coOwner, Role = 30 });
            return await db.SaveChangesAsync();
        });
        var file = new { Filename = $"room_{roomId}_v1.dat", Hash = (string?)null, OwnershipProof = (string?)null };
        var (status, body) = await owner.JsonAsync(HttpMethod.Post, "rooms", $"rooms/{roomId}/subrooms/2/data",
            new { UnityAssetId = (long?)null, RoomData = file, SubRoomData = file });
        Assert.True(status == 200, $"{status}: {body}");

        var told = hub.To(CapturingHubContext.PlayerGroup(owner.Id));
        var presence = told.Last(f => f.Id == "PresenceUpdate").Msg;
        Assert.Equal(2, presence.GetProperty("statusVisibility").GetInt32());
        Assert.Equal(2, presence.GetProperty("roomInstance").GetProperty("subRoomId").GetInt64());
        Assert.Equal(2, told.Last(f => f.Id == "RoomInstanceUpdate").Msg.GetProperty("subRoomId").GetInt64());

        // The room itself in the form of GET rooms/{id}, with its roles.
        var expected = (await owner.GetAsync("rooms", $"rooms/{roomId}")).Body;
        foreach (var room in new[] { told.Last(f => f.Id == "RoomUpdate").Msg, body.GetProperty("value").GetProperty("Room") })
        {
            Assert.Equal(expected.EnumerateObject().Select(k => k.Name).Order(), room.EnumerateObject().Select(k => k.Name).Order());
            Assert.Equal(expected.GetProperty("Name").GetString(), room.GetProperty("Name").GetString());
            Assert.Equal(file.Filename, room.GetProperty("SubRooms")[1].GetProperty("DataBlob").GetString());
            Assert.Contains(room.GetProperty("Roles").EnumerateArray(), role => role.GetProperty("AccountId").GetInt64() == coOwner);
        }
    }

    private async Task<GameClientSession> PlayerAsync()
    {
        using var setup = Client("api");
        return await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
    }

    private async Task<long> SeedRoomAsync(long creatorId, int accessibility, string[] scenes, bool isAg = false)
    {
        var roomId = 9_200_000 + Random.Shared.Next(1, 99_999);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        db.Rooms.Add(new RoomEntity
        {
            Id = roomId,
            Name = $"Subs{Guid.NewGuid():N}"[..18],
            CreatorPlayerId = creatorId,
            ImageName = RoomService.DefaultRoomImageName,
            Accessibility = accessibility,
            CloningAllowed = true,
            IsAGRoom = isAg,
            LocationReplicationId = "a75f7547-79eb-47c6-8986-6767abcb4f92",
        });
        for (var i = 0; i < scenes.Length; i++)
            db.RoomScenes.Add(new RoomSceneEntity { RoomId = roomId, OrderIndex = i, Name = scenes[i] });
        await db.SaveChangesAsync();
        return roomId;
    }

    private static async Task<JsonElement> PostFormAsync(HttpClient client, string path)
    {
        using var response = await client.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>()));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"POST {path} -> {(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"GET {path} -> {(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private HttpClient Client(string subdomain, GameClientSession? session = null)
    {
        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        client.BaseAddress = new Uri($"http://{subdomain}.{_factory.ApexDomain}");
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        client.DefaultRequestHeaders.UserAgent.ParseAdd("RecRoom/2023.03.21");
        if (session is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return client;
    }
}
