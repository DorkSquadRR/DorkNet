using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using DorkNet.Server.Services.RoomImport;
using Google.Protobuf;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace DorkNet.Server.Tests;

/// <summary>The room archive: its list, what the list says a room needs, and
/// importing from it and from an uploaded zip.</summary>
public sealed class RoomArchiveTests : IClassFixture<DorkNetServerFactory>, IDisposable
{
    private const string Asset = "0b0e2a52-9c1c-4c7e-9a5c-0d3f4be6f002";
    private readonly DorkNetServerFactory _factory;
    private readonly DirectoryInfo _archive = Directory.CreateTempSubdirectory("dorknet-archive-test-");
    private readonly string _unique = Guid.NewGuid().ToString("N")[..8];

    public RoomArchiveTests(DorkNetServerFactory factory) => _factory = factory;
    public void Dispose() => _archive.Delete(recursive: true);

    [Fact]
    public async Task Without_an_archive_it_says_so_and_only_admins_get_in()
    {
        await using var server = Server(connected: false);
        using var admin = await AdminAsync(server);
        var status = await GetAsync(admin, "");
        Assert.False(status.GetProperty("Configured").GetBoolean());
        Assert.Equal("none", status.GetProperty("Converter").GetString());
        using var scan = await admin.PostAsync(Url("/scan"), null);
        Assert.Equal(HttpStatusCode.BadRequest, scan.StatusCode);

        using var player = await PlayerAsync(server);
        foreach (var path in new[] { "", "/rooms", "/rooms.json", "/job" })
        {
            using var refused = await player.GetAsync(Url(path));
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }
    }

    [Fact]
    public async Task The_list_says_what_every_room_is_and_needs()
    {
        Studio("Friend/" + Name("Ready") + "__1", 1, Name("Ready"), Blob());
        Studio("Friend/" + Name("Later") + "__2", 2, Name("Later"), Blob(circuits: 29, objects: 3), Asset, "bundle_t0_v5.assetbundle", "bundle_t2_v5.assetbundle");
        // The scenery is only in another copy, which a friend put in a zip.
        Studio("Friend/" + Name("Borrows") + "__3", 3, Name("Borrows"), Blob(), Asset);
        Zip("Other/copies.zip", z => Studio(z, "Rooms I like/" + Name("Borrows") + "__3", 3, Name("Borrows"), Blob(), Asset, "bundle_t0_v1.assetbundle"));
        Studio("Friend/" + Name("Lacks") + "__4", 4, Name("Lacks"), Blob(), Asset);
        Zip("Other/export.zip", z => Export(z, 5, Name("Export"), Blob(circuits: 27)));
        File("Friend/Broken__6/room.json", "{ not json");
        File("Friend/Broken__6/Home__8/saves/900__data.room", Blob());
        Studio("_blobs/Hidden__7", 7, "Hidden", Blob());
        File("Other/damaged.zip", "not a zip");

        await using var server = Server();
        using var admin = await AdminAsync(server);
        await ScanAsync(admin);
        var index = await IndexAsync(admin);

        Assert.Equal(7, index.Rooms.Count);
        Assert.Contains("damaged.zip", Assert.Single(index.Problems));
        ArchivedRoom Find(string name, bool zipped = false) => Assert.Single(index.Rooms, r => r.Name == Name(name) && r.InZip is not null == zipped);
        Assert.Empty(Find("Ready").Needs);
        Assert.Equal([Need.Circuits, Need.Objects, Need.Scenery], Find("Later").Needs);
        Assert.Equal([Need.SceneryMissing], Find("Lacks").Needs);
        Assert.Equal([Need.Circuits], Find("Export", zipped: true).Needs);
        Assert.Equal(ArchivedRoom.Export, Find("Export", zipped: true).Format);
        Assert.NotNull(Assert.Single(index.Rooms, r => r.Path == "Friend/Broken__6").Problem);
        var borrows = Find("Borrows");
        Assert.Empty(borrows.Needs);
        Assert.Equal(Find("Borrows", zipped: true).Id, borrows.SubRooms[0].Scenery!.FromRoom);
        Assert.Equal("A room for " + Name("Ready"), Find("Ready").Description);
        Assert.Equal(["quest", "fun"], Find("Ready").Tags);

        // One row for the two copies, and searching finds text and folders.
        var page = await GetAsync(admin, $"/rooms?q={Name("Borrows")}");
        var row = Assert.Single(page.GetProperty("Rooms").EnumerateArray());
        Assert.Equal(2, row.GetProperty("Copies").GetInt32());
        Assert.Equal(borrows.Id, row.GetProperty("Id").GetString());
        Assert.Equal(6, page.GetProperty("Counts").GetProperty("All").GetInt32() + 5);
        Assert.Equal(2, (await GetAsync(admin, "/rooms?show=convert")).GetProperty("Total").GetInt32());

        // A second scan keeps what didn't change and sees what did.
        Studio("Friend/" + Name("New") + "__9", 9, Name("New"), Blob());
        System.IO.File.Delete(Path.Join(_archive.FullName, "Other", "damaged.zip"));
        await ScanAsync(admin);
        var second = await IndexAsync(admin);
        Assert.Equal(8, second.Rooms.Count);
        Assert.Empty(second.Problems);
        Assert.Equal(borrows.Id, Assert.Single(second.Rooms, r => r.Name == Name("Borrows") && r.InZip is null).Id);

        var details = await GetAsync(admin, $"/rooms/{borrows.Id}");
        Assert.Equal("Other/copies.zip", details.GetProperty("Borrowed")[0].GetString());
        using var picture = await admin.GetAsync(Url($"/rooms/{borrows.Id}/picture"));
        Assert.Equal("image/jpeg", picture.Content.Headers.ContentType?.MediaType);
        Assert.Equal("a picture", await picture.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Importing_converts_reports_and_only_replaces_when_asked()
    {
        var ready = Name("Ready");
        var later = Name("Later");
        Studio(ready + "__1", 1, ready, Blob(), Asset);
        Zip("copy.zip", z => Studio(z, ready + "__1", 1, ready, Blob(), Asset, "bundle_t0_v1.assetbundle", "bundle_t2_v1.assetbundle", "bundle_t0_v5.assetbundle"));
        Studio(later + "__2", 2, later, Blob(circuits: 29));
        var converter = new Converter();
        await using var server = Server(converter);
        using var admin = await AdminAsync(server);
        await ScanAsync(admin);
        var index = await IndexAsync(admin);
        var ids = new[] { index.Rooms.First(r => r.Name == ready && r.InZip is null).Id, index.Rooms.First(r => r.Name == later).Id };

        var job = await ImportAsync(admin, new { Ids = ids });
        var first = Item(job, 0, "done").GetProperty("RoomId").GetInt64();
        Assert.Equal("Home: 3 chips left out", Item(job, 1, "done").GetProperty("Report")[0].GetString());
        // Only the room that needed it went to the converter.
        Assert.Contains(later + "__2/room.json", Assert.Single(converter.Received));
        await using (var scope = server.Services.CreateAsyncScope())
        {
            // The scenery came from the copy: the files this game loads, for both platforms.
            var scene = await Db(scope).RoomScenes.SingleAsync(s => s.RoomId == first);
            Assert.Equal(Asset, scene.StudioUnityAssetId);
            Assert.Equal(["109__bundle_t0_v1.assetbundle", "109__bundle_t2_v1.assetbundle"], scene.StudioAssetBundleNamesCsv.Split(',').Order());
        }

        job = await ImportAsync(admin, new { Ids = ids[..1] });
        Assert.Contains("already here", Item(job, 0, "failed").GetProperty("Note").GetString());
        Assert.Equal(first.ToString(), (await GetAsync(admin, $"/rooms/{ids[0]}")).GetProperty("HereId").GetString());

        job = await ImportAsync(admin, new { Ids = ids[..1], Replace = true });
        var second = Item(job, 0, "done").GetProperty("RoomId").GetInt64();
        // When the new one can't be used, the old one stays.
        converter.Broken = true;
        job = await ImportAsync(admin, new { Ids = ids[1..], Replace = true });
        Assert.Contains("usable save", Item(job, 0, "failed").GetProperty("Note").GetString());
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = Db(scope);
            Assert.Equal(second, (await db.Rooms.SingleAsync(r => r.Name == ready)).Id);
            Assert.False(await db.RoomScenes.AnyAsync(s => s.RoomId == first));
            Assert.False(await db.RoomDataBlobs.AnyAsync(b => b.RoomId == first));
            var kept = await db.Rooms.SingleAsync(r => r.Name == later);
            Assert.True(await db.RoomScenes.AnyAsync(s => s.RoomId == kept.Id));
        }

        using var unknown = await admin.PostAsJsonAsync(Url("/import"), new { Ids = new[] { "../../etc/passwd" } });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task When_the_storage_is_down_the_room_that_would_be_replaced_stays()
    {
        var name = Name("Stored");
        var next = Name("Next");
        Studio("a", 1, name, Blob());
        Studio("b", 2, next, Blob());
        await using var server = Server();
        using var admin = await AdminAsync(server);
        await ScanAsync(admin);
        var ids = (await IndexAsync(admin)).Rooms.OrderBy(r => r.Path).Select(r => r.Id).ToArray();
        var first = Item(await ImportAsync(admin, new { Ids = ids[..1] }), 0, "done").GetProperty("RoomId").GetInt64();
        var storage = (InMemoryObjectStorage)server.Services.GetRequiredService<IObjectStorage>();

        storage.Down = true;
        var job = await ImportAsync(admin, new { Ids = ids, Replace = true });
        Assert.Contains("storage", Item(job, 0, "failed").GetProperty("Note").GetString());
        Item(job, 1, "failed");
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = Db(scope);
            Assert.Equal(first, (await db.Rooms.SingleAsync(r => r.Name == name)).Id);
            Assert.True(await db.RoomScenes.AnyAsync(s => s.RoomId == first));
            Assert.True(await db.RoomDataBlobs.AnyAsync(b => b.RoomId == first));
            Assert.False(await db.Rooms.AnyAsync(r => r.Name == next));
        }

        storage.Down = false;
        job = await ImportAsync(admin, new { Ids = ids, Replace = true });
        Item(job, 0, "done");
        Item(job, 1, "done");
    }

    [Fact]
    public async Task A_replacement_that_fails_halfway_leaves_the_older_saves_as_they_were()
    {
        var name = Name("Halfway");
        void Write(string older, string file)
        {
            Studio("room", 1, name, Blob());
            File("room/Home__8/saves/104.json", Json(new { SubRoomDataSaveId = 104, SubRoomId = 8, DataBlob = name + ".room" }));
            File("room/Home__8/saves/104__data.room", Blob(name: older));
            File("room/photos/" + file, older);
        }
        Write("first", "main.jpg");
        await using var server = Server();
        using var admin = await AdminAsync(server);
        await ScanAsync(admin);
        var ids = (await IndexAsync(admin)).Rooms.Select(r => r.Id).ToArray();
        var first = Item(await ImportAsync(admin, new { Ids = ids, OlderSaves = true }), 0, "done").GetProperty("RoomId").GetInt64();
        var storage = (InMemoryObjectStorage)server.Services.GetRequiredService<IObjectStorage>();
        async Task<byte[]?> OlderAsync(long room)
        {
            await using var scope = server.Services.CreateAsyncScope();
            var save = await Db(scope).RoomDataBlobs.SingleAsync(b => b.RoomId == room && b.SubRoomId != null);
            var (bucket, key) = BlobRouter.Route(save.BlobName);
            return await storage.GetAsync(bucket, key);
        }
        Assert.Equal(Blob(name: "first"), await OlderAsync(first));

        // The same save number with other bytes, and the picture can't be stored.
        Write("second", "main.jpg");
        await ScanAsync(admin);
        storage.Refuses = key => key.Contains("image_room_");
        var job = await ImportAsync(admin, new { Ids = ids, OlderSaves = true, Replace = true });
        Assert.Contains("storage", Item(job, 0, "failed").GetProperty("Note").GetString());
        Assert.Equal(Blob(name: "first"), await OlderAsync(first));

        storage.Refuses = null;
        job = await ImportAsync(admin, new { Ids = ids, OlderSaves = true, Replace = true });
        Assert.Equal(Blob(name: "second"), await OlderAsync(Item(job, 0, "done").GetProperty("RoomId").GetInt64()));
    }

    [Fact]
    public async Task Rooms_are_found_by_the_folder_or_zip_they_are_in()
    {
        Studio("Harry/old/castle", 21, Name("Castle"), Blob());
        Studio("Harry/harbour", 22, Name("Harbour"), Blob());
        Studio("Harry 2/lighthouse", 23, Name("Lighthouse"), Blob());
        // The same castle again, in a zip with several rooms, and a zip with only one.
        Zip("Zips/Phil.zip", zip => { Studio(zip, "a", 21, Name("Castle"), Blob()); Studio(zip, "b", 24, Name("Bridge"), Blob()); });
        Zip("Zips/Quarry.zip", zip => Studio(zip, "a", 25, Name("Quarry"), Blob()));
        await using var server = Server();
        using var admin = await AdminAsync(server);
        await ScanAsync(admin);

        async Task<string[]> InAsync(string folder, string more = "") =>
            (await GetAsync(admin, $"/rooms?folder={Uri.EscapeDataString(folder)}{more}")).GetProperty("Rooms").EnumerateArray()
            .Select(r => $"{r.GetProperty("Name").GetString()} {r.GetProperty("Path").GetString()} {r.GetProperty("Copies").GetInt32()}").ToArray();
        var all = await GetAsync(admin, "/rooms");
        Assert.Equal(["Harry 2", "Harry/old 1", "Harry 2 1", "Zips 3", "Zips/Phil.zip 2"],
            all.GetProperty("Folders").EnumerateArray().Select(f => $"{f.GetProperty("Path").GetString()} {f.GetProperty("Rooms").GetInt32()}"));
        Assert.Equal(5, all.GetProperty("Total").GetInt32());

        // With what is below it, but not a folder whose name only starts the same.
        Assert.Equal([Name("Castle") + " Harry/old/castle 2", Name("Harbour") + " Harry/harbour 1"], await InAsync("Harry"));
        // The copy in the folder, whichever is listed without one.
        Assert.Equal([Name("Bridge") + " Zips/Phil.zip 1", Name("Castle") + " Zips/Phil.zip 2"], await InAsync("Zips/Phil.zip"));
        Assert.Equal([Name("Bridge") + " Zips/Phil.zip 1"], await InAsync("Zips", "&q=bridge"));
        Assert.Empty(await InAsync("Nobody"));
        Assert.Equal(Name("Lighthouse"), Assert.Single((await GetAsync(admin, "/rooms/all?folder=Harry%202")).EnumerateArray()).GetProperty("Name").GetString());
    }

    [Fact]
    public async Task A_damaged_save_is_left_out_and_never_replaces_a_room()
    {
        var name = Name("Damaged");
        void Second(byte[] save) => File("room/Attic__9/saves/108__data.room", save);
        Studio("room", 1, name, Blob());
        Studio("empty", 2, Name("Empty"), []);
        Second([]);
        await using var server = Server();
        using var admin = await AdminAsync(server);
        await ScanAsync(admin);
        var index = await IndexAsync(admin);
        Assert.NotNull(index.Rooms.Single(r => r.Path == "empty").Problem);
        var room = index.Rooms.Single(r => r.Path == "room");
        Assert.Null(room.Problem);
        Assert.Contains(Need.SaveDamaged, room.Needs);

        var ids = new[] { room.Id };
        var item = Item(await ImportAsync(admin, new { Ids = ids }), 0, "done");
        Assert.Contains("Attic", item.GetProperty("Report")[0].GetString());
        Second(Blob());
        await ScanAsync(admin);
        var whole = Item(await ImportAsync(admin, new { Ids = ids, Replace = true }), 0, "done").GetProperty("RoomId").GetInt64();

        // Damaged after the list was made, so only the import can see it.
        Second([0xFF, 0xFF]);
        var job = await ImportAsync(admin, new { Ids = ids, Replace = true });
        Assert.Contains("was kept", Item(job, 0, "failed").GetProperty("Note").GetString());
        await using var scope = server.Services.CreateAsyncScope();
        Assert.Equal(whole, (await Db(scope).Rooms.SingleAsync(r => r.Name == name)).Id);
        Assert.Equal(2, await Db(scope).RoomScenes.CountAsync(s => s.RoomId == whole));
    }

    [Fact]
    public async Task A_renamed_folder_is_noticed_and_another_archive_starts_a_new_list()
    {
        Studio("room", 1, Name("Moved"), Blob());
        var room = Path.Join(_archive.FullName, "room");
        using var source = new FolderSource(_archive.FullName);
        var scanner = new ArchiveScanner(Microsoft.Extensions.Logging.Abstractions.NullLogger<ArchiveScanner>.Instance);
        Task<ArchiveIndex> Scan(string place, ArchiveIndex? before) => scanner.ScanAsync(source, place, before, (_, _) => { }, default);
        var first = await Scan("here", null);
        Directory.Move(Path.Join(room, "Home__8"), Path.Join(room, "Hall__8"));
        var second = await Scan("here", first);
        Assert.Equal("Hall__8", second.Rooms[0].SubRooms[0].Folder);

        // Nothing changed, so the last list is believed, but only here.
        var renamed = second with { Rooms = [second.Rooms[0] with { Name = "From the list" }] };
        Assert.Equal("From the list", (await Scan("here", renamed)).Rooms[0].Name);
        Assert.Equal(Name("Moved"), (await Scan("elsewhere", renamed)).Rooms[0].Name);
    }

    [Fact]
    public async Task Scenery_that_works_as_it_is_comes_before_converting()
    {
        Studio("later", 3, Name("Baked"), Blob(), Asset, "bundle_t0_v5.assetbundle");
        Studio("copy", 3, Name("Baked"), Blob(), Asset, "bundle_t0_v1.assetbundle");
        using var source = new FolderSource(_archive.FullName);
        var index = await new ArchiveScanner(Microsoft.Extensions.Logging.Abstractions.NullLogger<ArchiveScanner>.Instance)
            .ScanAsync(source, "", null, (_, _) => { }, default);
        var later = index.Rooms.Single(r => r.Path == "later");
        Assert.Empty(later.Needs);
        Assert.Equal(index.Rooms.Single(r => r.Path == "copy").Id, later.SubRooms[0].Scenery!.FromRoom);
        Assert.Null(index.Rooms.Single(r => r.Path == "copy").SubRooms[0].Scenery!.FromRoom);
    }

    [Fact]
    public async Task A_room_at_the_top_with_other_letter_cases_and_comments_is_imported()
    {
        // What a server that tells cases apart would refuse is asked for as it is written.
        Studio("", 1, Name("Top"), Blob());
        var details = Path.Join(_archive.FullName, "room.json");
        System.IO.File.WriteAllText(details, "// by hand\n" + System.IO.File.ReadAllText(details).TrimEnd('}') + ",}");
        var opened = new List<string>();
        using (var source = new CaseSource(new FolderSource(_archive.FullName), opened))
        {
            var (files, _) = FolderFiles.List(source, "", default);
            await files.ReadAsync("ROOM.JSON", default);
            await files.ReadAsync("home__8/Saves/109__DATA.room", default);
        }
        Assert.Equal(["room.json", "Home__8/saves/109__data.room"], opened);

        await using var server = Server();
        using var admin = await AdminAsync(server);
        await ScanAsync(admin);
        Item(await ImportAsync(admin, new { Ids = new[] { Assert.Single((await IndexAsync(admin)).Rooms).Id } }), 0, "done");
    }

    private sealed class CaseSource(IArchiveSource inner, List<string> opened) : IArchiveSource
    {
        public IReadOnlyList<ArchiveItem> List(string path) => inner.List(path);
        public Stream OpenRead(string path) { opened.Add(path); return inner.OpenRead(path); }
        public void Dispose() => inner.Dispose();
    }

    [Theory]
    [InlineData("/", "/", "/", "/a/b")]
    [InlineData("//", "/", "/", "/a/b")]
    [InlineData("", "", ".", "a/b")]
    [InlineData("rooms/", "rooms", "rooms", "rooms/a/b")]
    [InlineData("/srv/rooms/", "/srv/rooms", "/srv/rooms", "/srv/rooms/a/b")]
    public void The_root_of_the_server_is_not_the_folder_of_the_login(string set, string root, string top, string file)
    {
        var settings = new RoomArchiveSettings(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["RoomArchive:Root"] = set }).Build());
        Assert.Equal(root, settings.Root);
        Assert.Equal(top, SftpSource.Under(settings.Root, ""));
        Assert.Equal(file, SftpSource.Under(settings.Root, "a/b"));
    }

    [Fact]
    public async Task A_job_that_could_not_start_is_not_shown_as_running()
    {
        var redis = System.Reflection.DispatchProxy.Create<IConnectionMultiplexer, BrokenRedis>();
        var calls = (BrokenRedis)(object)redis;
        var jobs = new RoomArchiveJobs(null!, null!, null!, null!, null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<RoomArchiveJobs>.Instance, redis);
        for (var i = 1; i <= 2; i++)
        {
            await Assert.ThrowsAsync<RedisTimeoutException>(jobs.ScanAsync);
            Assert.Null(await jobs.CurrentAsync());
            Assert.Equal(i, calls.Released.Count);
        }
        Assert.Equal(calls.Locked, calls.Released);
    }

    /// <summary>Gives out the lock, then can't store the job.</summary>
    public class BrokenRedis : System.Reflection.DispatchProxy
    {
        public List<string> Locked { get; private set; } = [];
        public List<string> Released { get; private set; } = [];

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case nameof(IConnectionMultiplexer.GetDatabase):
                    var database = Create<IDatabase, BrokenRedis>();
                    var same = (BrokenRedis)(object)database;
                    (same.Locked, same.Released) = (Locked, Released);
                    return database;
                case nameof(IDatabase.StringSetAsync) when args![0]!.ToString()!.EndsWith(":lock"):
                    Locked.Add(args[1]!.ToString()!);
                    return Task.FromResult(true);
                case nameof(IDatabase.StringSetAsync): return Task.FromException<bool>(new RedisTimeoutException("Too slow.", CommandStatus.Unknown));
                case nameof(IDatabase.LockReleaseAsync): Released.Add(args![1]!.ToString()!); return Task.FromResult(true);
                case nameof(IDatabase.KeyDeleteAsync): return Task.FromResult(true);
                case nameof(IDatabase.StringGetAsync): return Task.FromResult(RedisValue.Null);
                default: throw new NotSupportedException(method.Name);
            }
        }
    }

    [Fact]
    public async Task Older_scenery_comes_along_and_shared_saves_are_listed_in_every_sub_room()
    {
        var name = Name("Older");
        Studio("room", 1, name, Blob(), Asset);
        // Only an older save has scenery, and the older saves are left out.
        File("room/Home__8/saves/104__bundle_t0_v1.assetbundle", "scenery");
        File("room/Home__8/saves/104.json", Json(new { SubRoomDataSaveId = 104, SubRoomId = 8, UnityAssetId = Asset, DataBlob = name + ".room", Description = "Before the party" }));
        File("room/room.json", Json(new
        {
            RoomId = 1, Name = name, Accessibility = 1,
            SubRooms = new[] { new { SubRoomId = 8, Name = "Home", Accessibility = 0 }, new { SubRoomId = 9, Name = "Copy", Accessibility = 0 } },
        }));
        // A sub-room that was copied from the first has the same older save.
        foreach (var save in new[] { 104, 108 })
        {
            File($"room/Copy__9/saves/{save}.json", Json(new { SubRoomDataSaveId = save, SubRoomId = 9, DataBlob = save == 104 ? name + ".room" : name + "c.room" }));
            File($"room/Copy__9/saves/{save}__data.room", Blob());
        }
        await using var server = Server();
        using var admin = await AdminAsync(server);
        await ScanAsync(admin);
        var id = Assert.Single((await IndexAsync(admin)).Rooms).Id;
        foreach (var older in new[] { false, true })
        {
            var job = await ImportAsync(admin, new { Ids = new[] { id }, Replace = older, OlderSaves = older });
            var item = Item(job, 0, "done");
            Assert.Empty(item.GetProperty("Report").EnumerateArray());
            await using var scope = server.Services.CreateAsyncScope();
            var room = item.GetProperty("RoomId").GetInt64();
            var scenes = await Db(scope).RoomScenes.Where(s => s.RoomId == room).ToListAsync();
            var home = scenes.Single(s => s.Name == "Home");
            Assert.Equal("104__bundle_t0_v1.assetbundle", home.StudioAssetBundleNamesCsv);
            Assert.Equal(Asset, StudioBundles.AssetId(home.StudioUnityAssetId, home.StudioAssetBundleNamesCsv, home.StudioSubRoomDataSaveId));
            // The entrance follows the room; other sub-rooms keep what their owner chose.
            Assert.Equal((null, true), (home.Accessibility, home.CanMatchmakeInto));
            Assert.Equal((0, false), (scenes.Single(s => s.Name == "Copy").Accessibility, scenes.Single(s => s.Name == "Copy").CanMatchmakeInto));
            var saves = await Db(scope).RoomDataBlobs.Where(b => b.RoomId == room && b.SubRoomId != null).OrderBy(b => b.SubRoomId).ToListAsync();
            Assert.Equal(older ? [0L, 1L] : [], saves.Select(b => b.SubRoomId!.Value));
            if (!older) continue;
            Assert.Equal(("Before the party", Asset), (saves[0].Description, saves[0].UnityAssetId));
            // The game's restore list leaves out names that start like this.
            Assert.DoesNotContain(saves, b => b.BlobName.StartsWith($"room_{room}_"));
        }
    }

    [Fact]
    public async Task The_newest_save_is_used_even_when_nothing_describes_it()
    {
        Studio("room", 1, Name("Bare"), Blob());
        File("room/Home__8/saves/120__data.room", Blob());
        await using var server = Server();
        using var admin = await AdminAsync(server);
        await ScanAsync(admin);
        var room = Assert.Single((await IndexAsync(admin)).Rooms);
        Assert.Equal(120, room.SubRooms[0].LatestSave);
        var item = Item(await ImportAsync(admin, new { Ids = new[] { room.Id } }), 0, "done");
        await using var scope = server.Services.CreateAsyncScope();
        var id = item.GetProperty("RoomId").GetInt64();
        Assert.Equal(120, (await Db(scope).RoomScenes.SingleAsync(s => s.RoomId == id)).StudioSubRoomDataSaveId);
    }

    [Fact]
    public void An_upload_is_not_read_and_written_at_once()
    {
        var upload = new UploadedZips.Upload { Id = Guid.NewGuid(), FileName = "a.zip", Bytes = 1, AdminId = 1, Folder = _archive.FullName };
        Assert.True(upload.StartWriting());
        Assert.False(upload.StartReading());
        Assert.False(upload.Busy);
        upload.StopWriting();
        Assert.True(upload.StartReading());
        Assert.False(upload.StartWriting());
        // Nor thrown away while it is read, nor read after that.
        Assert.False(upload.Close());
        upload.Busy = false;
        Assert.True(upload.Close());
        Assert.False(upload.StartReading());
    }

    [Fact]
    public async Task Two_imports_at_once_get_rooms_of_their_own_and_a_picture_can_come_twice()
    {
        await using var server = Server(connected: false);
        using var admin = await AdminAsync(server);
        async Task<JsonElement> Send(string name)
        {
            using var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            {
                Export(zip, 5, name, Blob(name: name));
                foreach (var folder in new[] { "Image", "Polaroids" })
                    Entry(zip, $"Rooms/Room_5_{name}/SubRooms/Home/{folder}/shared{_unique}.jpg", [1]);
            }
            using var form = new MultipartFormDataContent { { new ByteArrayContent(bytes.ToArray()), "archive", "room.zip" } };
            using var response = await admin.PostAsync("/api/admin/v1/rooms/zip-bulk-import", form);
            return (await JsonAsync(response)).GetProperty("rooms")[0].Clone();
        }
        // Three rooms, and one name that two of them want.
        var reports = await Task.WhenAll(new[] { "One", "Two", "Three", "Three" }.Select(n => Send(Name(n))));
        var done = reports.Where(r => r.GetProperty("ok").GetBoolean()).ToList();
        Assert.True(done.Count == 3, string.Join("\n", reports.Select(r => r.GetRawText())));
        Assert.Equal(3, done.Select(r => r.GetProperty("roomId").GetInt64()).Distinct().Count());
        var storage = server.Services.GetRequiredService<IObjectStorage>();
        await using var scope = server.Services.CreateAsyncScope();
        foreach (var report in done)
        {
            var id = report.GetProperty("roomId").GetInt64();
            var room = await Db(scope).Rooms.SingleAsync(r => r.Id == id);
            var (bucket, key) = BlobRouter.Route(room.CurrentDataBlobName);
            Assert.Equal(Blob(name: room.Name), await storage.GetAsync(bucket, key));
        }

        // The numbers they took are not given to the rooms players make after it.
        for (var i = 0; i < 3; i++) Db(scope).Rooms.Add(new RoomEntity { Name = Name($"After{i}"), CreatorPlayerId = 1 });
        await Db(scope).SaveChangesAsync();
    }

    [Fact]
    public async Task An_invention_belongs_to_its_room_and_a_newer_version_replaces_it()
    {
        var name = Name("Workshop");
        var lamp = "lamp2-" + _unique;
        void Write(int version) => Zip("export.zip", z =>
        {
            Export(z, 990_055, name, Blob());
            var folder = $"Rooms/Room_990055_{name}/Inventions/Invention_78_Lamp";
            Entry(z, folder + "/Invention.json", Json(new { InventionId = 990_000_078, ReplicationId = lamp, Name = "Lamp", CreationRoomId = 990_055, CurrentVersionNumber = version }));
            Entry(z, folder + "/lamp.inv", [(byte)version]);
        });
        await using var server = Server();
        using var admin = await AdminAsync(server);
        for (var version = 1; version <= 2; version++)
        {
            Write(version);
            await ScanAsync(admin);
            var job = await ImportAsync(admin, new { Ids = (await IndexAsync(admin)).Rooms.Select(r => r.Id), Replace = version == 2 });
            var item = Item(job, 0, "done");
            Assert.Empty(item.GetProperty("Report").EnumerateArray());
            await using var scope = server.Services.CreateAsyncScope();
            var invention = await Db(scope).Inventions.SingleAsync(i => i.ReplicationId == lamp);
            Assert.Equal((990_000_078, version, item.GetProperty("RoomId").GetInt64()), (invention.Id, invention.CurrentVersionNumber, invention.CreationRoomId));
            Assert.Equal(version, await Db(scope).InventionVersions.CountAsync(v => v.InventionId == invention.Id));
            var (bucket, key) = BlobRouter.Route(invention.CurrentBlobName!);
            Assert.Equal([(byte)version], await server.Services.GetRequiredService<IObjectStorage>().GetAsync(bucket, key));
        }
    }

    [Fact]
    public async Task Without_a_converter_a_later_room_is_refused_with_the_reason()
    {
        Studio("Later__2", 2, Name("Later"), Blob(circuits: 29));
        await using var server = Server();
        using var admin = await AdminAsync(server);
        await ScanAsync(admin);
        var job = await ImportAsync(admin, new { Ids = (await IndexAsync(admin)).Rooms.Select(r => r.Id) });
        Assert.Contains("no converter is set up", Item(job, 0, "failed").GetProperty("Note").GetString());
    }

    [Fact]
    public async Task An_uploaded_zip_works_like_the_archive_and_belongs_to_one_admin()
    {
        var name = Name("Sent");
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            Export(zip, 5, name, Blob());
            Entry(zip, "Inventions/Invention_77_Lamp/Invention.json", Json(new { InventionId = 990_000_077, ReplicationId = "lamp-" + _unique, Name = "Lamp" }));
            Entry(zip, "Inventions/Invention_77_Lamp/lamp.inv", [1, 2, 3]);
        }
        await using var server = Server(connected: false);
        using var admin = await AdminAsync(server);
        using var other = await AdminAsync(server);

        using var init = await admin.PostAsJsonAsync("/api/admin/v1/rooms/zip-upload-init", new { FileName = "../../room.zip", TotalBytes = bytes.Length });
        var id = (await JsonAsync(init)).GetProperty("uploadId").GetString();
        var all = bytes.ToArray();
        foreach (var offset in new[] { 0, 400 })
        {
            using var chunk = new ByteArrayContent(offset == 0 ? all[..400] : all[400..]);
            using var sent = await admin.PostAsync($"/api/admin/v1/rooms/zip-upload-chunk/{id}?offset={offset}", chunk);
            Assert.True(sent.IsSuccessStatusCode);
        }
        using var tooMuch = new ByteArrayContent([1, 2]);
        using var past = await admin.PostAsync($"/api/admin/v1/rooms/zip-upload-chunk/{id}?offset={all.Length - 1}", tooMuch);
        Assert.Equal(HttpStatusCode.BadRequest, past.StatusCode);
        using var foreign = await other.PostAsync(Url($"/uploads/{id}/read"), null);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        using var read = await admin.PostAsync(Url($"/uploads/{id}/read"), null);
        Assert.Equal(HttpStatusCode.Accepted, read.StatusCode);
        Assert.Equal("done", (await FinishedAsync(admin)).GetProperty("State").GetString());
        // What was read is what gets imported.
        using var changed = new ByteArrayContent([1, 2]);
        using var late = await admin.PostAsync($"/api/admin/v1/rooms/zip-upload-chunk/{id}?offset=0", changed);
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        var page = await GetAsync(admin, $"/rooms?source={id}");
        Assert.Equal(1, page.GetProperty("Inventions").GetInt32());
        var room = Assert.Single(page.GetProperty("Rooms").EnumerateArray()).GetProperty("Id").GetString();

        for (var again = 0; again < 2; again++)
        {
            var job = await ImportAsync(admin, new { Source = id, Ids = new[] { room }, Inventions = true, Replace = again == 1 });
            Item(job, 0, "done");
            Assert.Empty(Item(job, 1, "done").GetProperty("Report").EnumerateArray());
            await using var scope = server.Services.CreateAsyncScope();
            // Rooms refer to it by this number, so a second import must not make another.
            Assert.Equal(990_000_077, (await Db(scope).Inventions.SingleAsync(i => i.ReplicationId == "lamp-" + _unique)).Id);
        }

        using var drop = await admin.DeleteAsync($"/api/admin/v1/rooms/zip-upload-abort/{id}");
        using var gone = await admin.GetAsync(Url($"/rooms?source={id}"));
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task The_login_comes_from_files_and_never_leaves_the_server()
    {
        var secret = "s3cret-" + _unique;
        File("login.txt", secret + "\n");
        var login = Path.Join(_archive.FullName, "login.txt");
        await using var server = Server(connected: false, settings: new()
        {
            ["RoomArchive:Host"] = "127.0.0.1", ["RoomArchive:Port"] = "1", ["RoomArchive:Username"] = "reader",
            ["RoomArchive:Root"] = "rooms", ["RoomArchive:PasswordFile"] = login,
        });
        var settings = server.Services.GetRequiredService<RoomArchiveSettings>();
        Assert.Equal(secret, settings.Password);
        Assert.Null(settings.Missing());
        using var admin = await AdminAsync(server);
        Assert.Equal("127.0.0.1, rooms", (await GetAsync(admin, "")).GetProperty("Place").GetString());
        using var scan = await admin.PostAsync(Url("/scan"), null);
        var job = await FinishedAsync(admin);
        Assert.Equal("failed", job.GetProperty("State").GetString());
        Assert.Contains("can't be reached", job.GetProperty("Error").GetString());
        Assert.DoesNotContain(secret, job.GetRawText() + (await GetAsync(admin, "")).GetRawText());

        System.IO.File.Delete(login);
        Assert.Contains("no login", settings.Missing());
    }

    [Theory]
    [InlineData("../up")]
    [InlineData("a/../../up")]
    [InlineData("/etc")]
    [InlineData("a\\..\\b")]
    public void A_path_cannot_leave_the_archive(string path)
    {
        using var source = new FolderSource(_archive.FullName);
        Assert.Throws<IOException>(() => source.OpenRead(path));
        Assert.Throws<IOException>(() => source.List(path));
    }

    [Fact]
    public void Block_reads_return_the_same_bytes_as_the_file()
    {
        var bytes = new byte[9_500_000];
        new Random(4).NextBytes(bytes);
        var closed = 0;
        var stream = new BlockStream(new MemoryStream(bytes), () => closed++);
        var random = new Random(5);
        for (var i = 0; i < 300; i++)
        {
            var at = random.Next(bytes.Length);
            var buffer = new byte[Math.Min(random.Next(1, 1_500_000), bytes.Length - at)];
            stream.Position = at;
            stream.ReadExactly(buffer);
            Assert.True(buffer.AsSpan().SequenceEqual(bytes.AsSpan(at, buffer.Length)));
        }
        stream.Position = bytes.Length;
        Assert.Equal(0, stream.Read(new byte[10]));
        stream.Dispose();
        stream.Dispose();
        Assert.Equal(1, closed);
    }

    [Fact]
    public void A_damaged_zip_does_not_stay_open()
    {
        using var source = new DamagedZip();
        using var reader = new RoomReader(source);
        var room = new ArchivedRoom { Path = "rooms.zip", InZip = "Room" };
        for (var i = 1; i <= 2; i++)
        {
            Assert.Throws<InvalidDataException>(() => reader.Files(room, default));
            Assert.Equal((i, i), (source.Opened, source.Closed));
        }
    }

    private sealed class DamagedZip : IArchiveSource
    {
        public int Opened { get; private set; }
        public int Closed { get; private set; }
        public IReadOnlyList<ArchiveItem> List(string path) => [];
        public Stream OpenRead(string path)
        {
            Opened++;
            return new BlockStream(new MemoryStream(new byte[100]), () => Closed++);
        }
        public void Dispose() { }
    }

    // ── The archive ───────────────────────────────────────────────────

    private string Name(string name) => name + _unique;

    private void File(string path, byte[] bytes)
    {
        var full = Path.Join(_archive.FullName, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllBytes(full, bytes);
    }

    private void File(string path, string text) => File(path, Encoding.UTF8.GetBytes(text));

    private void Zip(string path, Action<ZipArchive> fill)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true)) fill(zip);
        File(path, bytes.ToArray());
    }

    private static byte[] Json(object value) => JsonSerializer.SerializeToUtf8Bytes(value);

    private static void Entry(ZipArchive zip, string path, byte[] bytes)
    {
        using var stream = zip.CreateEntry(path).Open();
        stream.Write(bytes);
    }

    private static IEnumerable<(string Path, byte[] Bytes)> StudioFiles(int id, string name, byte[] blob, string? asset, string[] bundles)
    {
        // rec.net counted saves across all rooms, so no two rooms share a number.
        var save = id * 100 + 9;
        yield return ("room.json", Json(new
        {
            RoomId = id, Name = name, Description = "A room for " + name, ImageName = "main.jpg",
            Tags = new[] { new { Tag = "quest" }, new { Tag = "fun" } },
            SubRooms = new[] { new { SubRoomId = 8, Name = "Home", UnitySceneId = BaseScenes.MakerRoom } },
        }));
        yield return ("photos/main.jpg", "a picture"u8.ToArray());
        yield return ($"Home__8/saves/{save - 5}__data.room", Blob());
        yield return ($"Home__8/saves/{save}.json", Json(new { SubRoomDataSaveId = save, SubRoomId = 8, UnityAssetId = asset, CreatedAt = "2023-02-01T10:00:00Z" }));
        yield return ($"Home__8/saves/{save}__data.room", blob);
        foreach (var bundle in bundles) yield return ($"Home__8/saves/{save}__{bundle}", Encoding.UTF8.GetBytes(bundle));
    }

    private void Studio(string folder, int id, string name, byte[] blob, string? asset = null, params string[] bundles)
    {
        foreach (var (path, bytes) in StudioFiles(id, name, blob, asset, bundles)) File($"{folder}/{path}", bytes);
    }

    private static void Studio(ZipArchive zip, string folder, int id, string name, byte[] blob, string? asset = null, params string[] bundles)
    {
        foreach (var (path, bytes) in StudioFiles(id, name, blob, asset, bundles)) Entry(zip, $"{folder}/{path}", bytes);
    }

    private static void Export(ZipArchive zip, int id, string name, byte[] blob)
    {
        var folder = $"Rooms/Room_{id}_{name}";
        Entry(zip, $"{folder}/RoomDetails.json", Json(new { RoomId = id, Name = name, SubRooms = new[] { new { Name = "Home" } } }));
        Entry(zip, $"{folder}/SubRooms/Home/Subroom.json", Json(new
        {
            SubRoomId = 8, Name = "Home", UnitySceneId = BaseScenes.MakerRoom, CurrentSave = new { SubRoomDataSaveId = 900, DataBlob = "home.room" },
        }));
        Entry(zip, $"{folder}/SubRooms/Home/home.room", blob);
    }

    /// <summary>A save that only has its versions (docs/recroom-room-files.md).</summary>
    private static byte[] Blob(int circuits = 26, int objects = 2, string? name = null)
    {
        using var bytes = new MemoryStream();
        using (var output = new CodedOutputStream(bytes, leaveOpen: true))
        {
            foreach (var (field, version) in new[] { (28, circuits), (29, objects) })
            {
                output.WriteTag(field, WireFormat.WireType.LengthDelimited);
                output.WriteBytes(ByteString.CopyFrom(0x08, (byte)version));
            }
            output.WriteTag(30, WireFormat.WireType.Varint);
            output.WriteInt32(16);
            if (name is not null)
            {
                output.WriteTag(1000, WireFormat.WireType.LengthDelimited);
                output.WriteString(name);
            }
        }
        return bytes.ToArray();
    }

    // ── The server ────────────────────────────────────────────────────

    /// <summary>Answers like the converter: the same room, readable now.</summary>
    private sealed class Converter : HttpMessageHandler
    {
        public ConcurrentQueue<List<string>> Received { get; } = new();
        public bool Broken { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get) return new HttpResponseMessage(HttpStatusCode.OK);
            using var zip = new ZipArchive(new MemoryStream(await request.Content!.ReadAsByteArrayAsync(ct)));
            Received.Enqueue(zip.Entries.Select(e => e.FullName).ToList());
            var bytes = new MemoryStream();
            using (var made = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var entry in zip.Entries.Where(e => !Broken || !e.FullName.EndsWith(".room")))
                {
                    using var from = entry.Open();
                    using var to = made.CreateEntry(entry.FullName).Open();
                    if (entry.FullName.EndsWith(".room")) to.Write(Blob()); else from.CopyTo(to);
                }
                Entry(made, "conversion.json", Json(new { problems = 0, lines = new[] { "Home: 3 chips left out" } }));
            }
            bytes.Position = 0;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(bytes) };
        }
    }

    private WebApplicationFactory<Program> Server(Converter? converter = null, bool connected = true, Dictionary<string, string?>? settings = null) =>
        _factory.WithWebHostBuilder(builder =>
        {
            // Settings of the machine that runs the tests must not lead to a real archive.
            var all = new[] { "Host", "Path", "ConverterUrl", "HostKey", "PrivateKeyFile", "PasswordFile" }.ToDictionary(k => $"RoomArchive:{k}", string? (_) => "");
            foreach (var (key, value) in settings ?? []) all[key] = value;
            if (connected) all["RoomArchive:Path"] = _archive.FullName;
            if (converter is not null) all["RoomArchive:ConverterUrl"] = "http://room-converter:8090";
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(all));
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IObjectStorage, InMemoryObjectStorage>();
                if (converter is not null) services.AddHttpClient(RoomConverter.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => converter);
            });
        });

    private static DorkNetDbContext Db(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();

    private async Task<HttpClient> PlayerAsync(WebApplicationFactory<Program> server, bool admin = false)
    {
        using var setup = server.CreateClient();
        setup.BaseAddress = new Uri($"http://rooms.{_factory.ApexDomain}");
        var session = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        if (admin)
        {
            await using var scope = server.Services.CreateAsyncScope();
            (await Db(scope).Players.FirstAsync(p => p.Id == session.PlayerId)).IsAdmin = true;
            await Db(scope).SaveChangesAsync();
        }
        var client = server.CreateClient();
        client.BaseAddress = new Uri($"http://admin.{_factory.ApexDomain}");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return client;
    }

    private Task<HttpClient> AdminAsync(WebApplicationFactory<Program> server) => PlayerAsync(server, admin: true);

    private static string Url(string path) => "/api/admin/v1/room-archive" + path;

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(Url(path));
        return await JsonAsync(response);
    }

    private static async Task<ArchiveIndex> IndexAsync(HttpClient admin) =>
        JsonSerializer.Deserialize<ArchiveIndex>((await GetAsync(admin, "/rooms.json")).GetRawText(), ArchiveIndex.Json)!;

    private static async Task ScanAsync(HttpClient admin)
    {
        using var started = await admin.PostAsync(Url("/scan"), null);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var job = await FinishedAsync(admin);
        Assert.True(job.GetProperty("State").GetString() == "done", job.GetRawText());
    }

    private static async Task<JsonElement> ImportAsync(HttpClient admin, object request)
    {
        using var started = await admin.PostAsJsonAsync(Url("/import"), request);
        Assert.True(started.StatusCode == HttpStatusCode.Accepted, await started.Content.ReadAsStringAsync());
        return await FinishedAsync(admin);
    }

    private static async Task<JsonElement> FinishedAsync(HttpClient admin)
    {
        for (var i = 0; i < 600; i++)
        {
            var job = (await GetAsync(admin, "/job")).GetProperty("Job");
            if (job.GetProperty("FinishedAt").ValueKind != JsonValueKind.Null) { await Task.Delay(50); return job; }
            await Task.Delay(50);
        }
        throw new TimeoutException("The job didn't end.");
    }

    private static JsonElement Item(JsonElement job, int at, string state)
    {
        var item = job.GetProperty("Items")[at];
        Assert.True(item.GetProperty("State").GetString() == state, job.GetRawText());
        return item;
    }
}
