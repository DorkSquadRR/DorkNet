using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DorkNet.Server.Tests;

/// <summary>The 2023 save commit, the save list and "restore subroom save",
/// which sends back nothing but a SubRoomDataSaveId.</summary>
public sealed class RoomSaveHistoryTests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    [Fact]
    public async Task Each_save_is_listed_under_its_own_id_and_can_be_restored()
    {
        using var client = Client();
        var me = await SignInAsync(client);
        var (roomId, first, second) = await SeedAsync(me);

        await CommitAsync(client, roomId, subRoom: 0, first, "Before the big change");
        await CommitAsync(client, roomId, subRoom: 0, second, "After");

        var list = await JsonAsync(client, HttpMethod.Get, Path(roomId, 0, "saves?skip=0&take=10"));
        Assert.Equal(2, list.GetProperty("TotalResults").GetInt32());
        var saves = list.GetProperty("Results").EnumerateArray().ToList();
        Assert.Equal([second, first], saves.Select(s => s.GetProperty("DataBlob").GetString()));
        Assert.Equal(["After", "Before the big change"], saves.Select(s => s.GetProperty("Description").GetString()));
        Assert.Equal(2, saves.Select(s => s.GetProperty("SubRoomDataSaveId").GetInt64()).Distinct().Count());

        // Paging must not repeat or drop the current save.
        var pageTwo = await JsonAsync(client, HttpMethod.Get, Path(roomId, 0, "saves?skip=1&take=1"));
        Assert.Equal(first, Assert.Single(pageTwo.GetProperty("Results").EnumerateArray()).GetProperty("DataBlob").GetString());

        var restored = await JsonAsync(client, HttpMethod.Post, Path(roomId, 0, "publish_save"),
            new FormUrlEncodedContent([new("subRoomDataSaveId", saves[1].GetProperty("SubRoomDataSaveId").GetRawText())]));
        Assert.True(restored.GetProperty("success").GetBoolean());
        Assert.Equal(first, restored.GetProperty("value").GetProperty("SubRooms")[0].GetProperty("DataBlob").GetString());

        // The room points at the old save; the newest stays on top as the "Latest save".
        list = await JsonAsync(client, HttpMethod.Get, Path(roomId, 0, "saves"));
        Assert.Equal([second, first], list.GetProperty("Results").EnumerateArray().Select(s => s.GetProperty("DataBlob").GetString()));
    }

    [Fact]
    public async Task Restore_refuses_unknown_saves_other_rooms_saves_and_strangers()
    {
        using var client = Client();
        var me = await SignInAsync(client);
        var (roomId, first, _) = await SeedAsync(me);
        var (otherRoom, foreign, _) = await SeedAsync(me);
        await CommitAsync(client, roomId, 0, first, "");
        await CommitAsync(client, otherRoom, 0, foreign, "");
        var foreignId = (await JsonAsync(client, HttpMethod.Get, Path(otherRoom, 0, "saves")))
            .GetProperty("Results")[0].GetProperty("SubRoomDataSaveId").GetRawText();

        Assert.False(await RestoreAsync(client, roomId, foreignId));
        Assert.False(await RestoreAsync(client, roomId, "999999999"));

        await SignInAsync(client);
        var ownId = (await JsonAsync(client, HttpMethod.Get, Path(roomId, 0, "saves")))
            .GetProperty("Results")[0].GetProperty("SubRoomDataSaveId").GetRawText();
        Assert.False(await RestoreAsync(client, roomId, ownId));
        Assert.Equal(first, await RoomBlobAsync(roomId));
    }

    [Fact]
    public async Task Saving_a_second_sub_room_leaves_the_entrance_alone()
    {
        using var client = Client();
        var me = await SignInAsync(client);
        var (roomId, first, second) = await SeedAsync(me);
        await CommitAsync(client, roomId, subRoom: 0, first, "");
        await CommitAsync(client, roomId, subRoom: 1, second, "");

        Assert.Equal(first, await RoomBlobAsync(roomId));
        var entrance = await JsonAsync(client, HttpMethod.Get, Path(roomId, 0, "saves"));
        Assert.Equal(first, Assert.Single(entrance.GetProperty("Results").EnumerateArray()).GetProperty("DataBlob").GetString());
    }

    [Fact]
    public async Task A_studio_room_save_keeps_its_asset_and_counts_the_inventions_used()
    {
        using var client = Client();
        var me = await SignInAsync(client);
        var (roomId, first, second) = await SeedAsync(me);
        long inventionId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            var invention = new InventionEntity { CreatorPlayerId = me + 100_000, Name = "Lamp", ReplicationId = Guid.NewGuid().ToString() };
            db.Inventions.Add(invention);
            await db.SaveChangesAsync();
            inventionId = invention.Id;
            // The scenery both saves were made on.
            (await db.RoomScenes.FirstAsync(s => s.RoomId == roomId && s.OrderIndex == 0))
                .StudioAssetBundleNamesCsv = "42__bundle_t0_v1.assetbundle";
            await db.SaveChangesAsync();
        }

        // UnityAssetId is text. Reading it as a number rejected the whole save.
        await CommitAsync(client, roomId, 0, first, "", "3f2b8c1e", Usage(inventionId, 4));
        await CommitAsync(client, roomId, 0, second, "", "3f2b8c1e", Usage(inventionId, 6));

        var current = (await JsonAsync(client, HttpMethod.Get, Path(roomId, 0, "saves"))).GetProperty("Results")[0];
        Assert.Equal("3f2b8c1e", current.GetProperty("UnityAssetId").GetString());
        Assert.Equal("42__bundle_t0_v1.assetbundle", current.GetProperty("UnityAssetFilename").GetString());
        await using var check = factory.Services.CreateAsyncScope();
        var after = check.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        Assert.Equal(1, (await after.Inventions.FirstAsync(i => i.Id == inventionId)).NumPlayersHaveUsedInRoom);
        Assert.Equal(6, (await after.InventionUsages.SingleAsync(u => u.InventionId == inventionId)).Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not base64!")]
    [InlineData("/////w==")]
    public void Unreadable_invention_usage_counts_as_none(string? encoded) =>
        Assert.Empty(InventionUsageService.Decode(encoded));

    /// <summary>{1: version, 2: map&lt;int64,int32&gt;}, as the client packs it.</summary>
    private static string Usage(long inventionId, int count)
    {
        using var entry = new MemoryStream();
        using (var writer = new CodedOutputStream(entry, leaveOpen: true))
        {
            writer.WriteTag(1, WireFormat.WireType.Varint); writer.WriteInt64(inventionId);
            writer.WriteTag(2, WireFormat.WireType.Varint); writer.WriteInt32(count);
        }
        using var message = new MemoryStream();
        using (var writer = new CodedOutputStream(message, leaveOpen: true))
        {
            writer.WriteTag(1, WireFormat.WireType.Varint); writer.WriteInt32(1);
            writer.WriteTag(2, WireFormat.WireType.LengthDelimited); writer.WriteBytes(ByteString.CopyFrom(entry.ToArray()));
        }
        return Convert.ToBase64String(message.ToArray());
    }

    private static string Path(long roomId, int subRoom, string rest) =>
        $"/rooms/{roomId}/subrooms/{RoomSceneIds.ToWire(subRoom)}/{rest}";

    /// <summary>Refusals are a 200 with success = false, which the client can show.</summary>
    private static async Task<bool> RestoreAsync(HttpClient client, long roomId, string saveId) =>
        (await JsonAsync(client, HttpMethod.Post, Path(roomId, 0, "publish_save"),
            new FormUrlEncodedContent([new("subRoomDataSaveId", saveId)]))).GetProperty("success").GetBoolean();

    private static async Task CommitAsync(HttpClient client, long roomId, int subRoom, string blob, string description,
        string? assetId = null, string? usage = null)
    {
        var body = JsonSerializer.Serialize(new
        {
            UnityAssetId = assetId,
            RoomData = new { Filename = "" },
            SubRoomData = new { Filename = blob },
            InventionUsage = usage,
            PersistenceVersion = 38,
            Description = description,
            AutoPublish = true,
        });
        var result = await JsonAsync(client, HttpMethod.Post, Path(roomId, subRoom, "data"),
            new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.True(result.GetProperty("success").GetBoolean());
        var save = result.GetProperty("value").GetProperty("SubRoomDataSave");
        Assert.Equal(blob, save.GetProperty("DataBlob").GetString());
        Assert.True(save.GetProperty("SubRoomDataSaveId").GetInt64() > 0);
    }

    private async Task<string> RoomBlobAsync(long roomId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        return await db.Rooms.Where(r => r.Id == roomId).Select(r => r.CurrentDataBlobName).SingleAsync();
    }

    /// <summary>A two-scene room and two uploaded, uncommitted saves.</summary>
    private async Task<(long RoomId, string First, string Second)> SeedAsync(long owner)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        var tag = Guid.NewGuid().ToString("N")[..10];
        var room = new RoomEntity { Name = $"Saves{tag}", CreatorPlayerId = owner, Accessibility = 1 };
        db.Rooms.Add(room);
        await db.SaveChangesAsync();
        db.RoomScenes.Add(new RoomSceneEntity { RoomId = room.Id, Name = "Home", OrderIndex = 0 });
        db.RoomScenes.Add(new RoomSceneEntity { RoomId = room.Id, Name = "Cellar", OrderIndex = 1 });
        string first = $"room_{room.Id}_v1.dat", second = $"room_{room.Id}_v2.dat";
        db.RoomDataBlobs.Add(new RoomDataBlobEntity { RoomId = room.Id, BlobName = first, UploadedByPlayerId = owner, UploadedAt = DateTime.UtcNow.AddMinutes(-5) });
        db.RoomDataBlobs.Add(new RoomDataBlobEntity { RoomId = room.Id, BlobName = second, UploadedByPlayerId = owner });
        await db.SaveChangesAsync();
        return (room.Id, first, second);
    }

    private async Task<long> SignInAsync(HttpClient client)
    {
        client.DefaultRequestHeaders.Authorization = null;
        var session = await GameClientSessionFactory.CreateAsync(client, factory.ApexDomain);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return session.PlayerId;
    }

    private static async Task<JsonElement> JsonAsync(HttpClient client, HttpMethod method, string path, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{method} {path} -> {(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private HttpClient Client()
    {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        client.BaseAddress = new Uri($"http://rooms.{factory.ApexDomain}");
        return client;
    }
}
