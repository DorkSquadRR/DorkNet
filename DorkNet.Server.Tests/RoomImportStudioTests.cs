using System.IO.Compression;
using System.Net.Http.Headers;
using System.Numerics;
using System.Text;
using System.Text.Json;
using DorkNet.Server.Data;
using DorkNet.Server.Services;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DorkNet.Server.Tests;

/// <summary>
/// Imported rooms the 2023 client used to refuse. A sub-room that named a
/// Studio asset without a bundle made the client download <c>/room/</c> (404)
/// and leave; one with only a later Unity version never finished loading; a
/// base scene newer than the client was refused; and
/// the blob rewrite for the 2020 client turned most objects the wrong way.
/// </summary>
public sealed class RoomImportStudioTests : IClassFixture<DorkNetServerFactory>
{
    private const string Asset = "0b0e2a52-9c1c-4c7e-9a5c-0d3f4be6f001";
    private readonly DorkNetServerFactory _factory;

    public RoomImportStudioTests(DorkNetServerFactory factory) => _factory = factory;

    [Theory]
    [InlineData("none", null)]
    [InlineData("later", null, "900__bundle_t0_v5.assetbundle", "900__bundle_t0_v3.assetbundle", "900__bundle_t0.assetbundle")]
    [InlineData("other platform", null, "900__bundle_t2_v1.assetbundle")]
    [InlineData("older save for this platform", "800__bundle_t0_v1.assetbundle", "900__bundle_t2_v1.assetbundle", "800__bundle_t0_v1.assetbundle")]
    [InlineData("loadable", "900__bundle_t0_v1.assetbundle", "900__bundle_t0_v5.assetbundle", "900__bundle_t0_v1.assetbundle")]
    [InlineData("older save", "800__bundle_t0_v1.assetbundle", "800__bundle_t0_v1.assetbundle", "700__bundle_t0_v1.assetbundle")]
    public async Task Imported_sub_room_only_names_an_asset_it_can_deliver(string _, string? expected, params string[] bundles)
    {
        using var setup = Client("rooms");
        var admin = await GameClientSessionFactory.CreateAsync(setup, _factory.ApexDomain);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            (await db.Players.FirstAsync(p => p.Id == admin.PlayerId)).IsAdmin = true;
            await db.SaveChangesAsync();
        }

        var blob = BlobWithQuaternion(0.70710677f, 0f, 0.70710677f, 0f);
        var report = await ImportAsync(admin, blob, bundles);
        var roomId = report.GetProperty("roomId").GetInt64();
        if (expected is null) Assert.Equal("Home", report.GetProperty("scenesWithoutScenery")[0].GetString());

        using var game = Client("rooms", admin);
        var room = await GetJsonAsync(game, $"/rooms/{roomId}?include=1325&unityAssetTarget=0&unityAssetVersion=1");
        var sub = room.GetProperty("SubRooms")[0];
        var id = expected is null ? string.Empty : Asset;
        Assert.Equal(id, sub.GetProperty("UnityAssetId").GetString());
        // "Rooms 2" is not in this client.
        Assert.Equal(BaseScenes.MakerRoom, sub.GetProperty("UnitySceneId").GetString());

        var save = await GetJsonAsync(game, $"/rooms/{roomId}/subrooms/{sub.GetProperty("SubRoomId").GetInt64()}/saves/900?unityAssetTarget=0&unityAssetVersion=1");
        Assert.Equal(id, save.GetProperty("UnityAssetId").GetString());
        Assert.Equal(expected ?? string.Empty, save.GetProperty("UnityAssetFilename").GetString());

        using var match = Client("match", admin);
        using var form = new FormUrlEncodedContent([]);
        using var joined = await match.PostAsync($"/matchmake/room/{roomId}", form);
        using var instance = JsonDocument.Parse(await joined.Content.ReadAsStringAsync());
        Assert.Equal(id, instance.RootElement.GetProperty("roomInstance").GetProperty("subRoomUnityAssetId").GetString());

        // The blob reaches storage exactly as it was saved.
        await using var after = _factory.Services.CreateAsyncScope();
        var stored = after.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        var name = (await stored.RoomScenes.AsNoTracking().FirstAsync(s => s.RoomId == roomId)).DataBlobName;
        var (bucket, key) = BlobRouter.Route(name);
        Assert.Equal(blob, await after.ServiceProvider.GetRequiredService<IObjectStorage>().GetAsync(bucket, key, default));
    }

    [Fact]
    public void Each_platform_falls_back_to_its_own_newest_bundle()
    {
        const string csv = "900__bundle_t0_v1.assetbundle,800__bundle_t0_v1.assetbundle,800__bundle_t2_v1.assetbundle,700__bundle_t2_v1.assetbundle";
        Assert.Equal(["900__bundle_t0_v1.assetbundle", "800__bundle_t2_v1.assetbundle"],
            StudioBundles.ForSave(csv, 900, 900).Select(b => b.Filename));
        Assert.Equal(["700__bundle_t2_v1.assetbundle"], StudioBundles.ForSave(csv, 700, 900).Select(b => b.Filename));
        // Untagged is Unity 6, which this client can't load.
        Assert.Empty(StudioBundles.ForSave("900__bundle_t0.assetbundle", 900, 900));
    }

    [Fact]
    public void Bundle_list_always_fits_its_column_and_keeps_the_newest()
    {
        var names = Enumerable.Range(1, 400).SelectMany(save => new[]
        {
            $"{save + 200_000_000}__bundle_t0_v1.assetbundle", $"{save + 200_000_000}__bundle_t0_v5.assetbundle",
        });
        var csv = StudioBundles.ToCsv(names);
        Assert.InRange(csv.Length, 1, StudioBundles.MaxCsvLength);
        Assert.StartsWith("200000400__bundle_t0_v1.assetbundle,", csv);
        Assert.DoesNotContain("_v5", csv);

        // Many for a headset don't push out the only one for a PC.
        csv = StudioBundles.ToCsv(names.Select(n => n.Replace("_t0_", "_t2_")).Append("100000001__bundle_t0_v1.assetbundle"));
        Assert.InRange(csv.Length, 1, StudioBundles.MaxCsvLength);
        Assert.EndsWith(",100000001__bundle_t0_v1.assetbundle", csv);
        Assert.StartsWith("200000400__bundle_t2_v1.assetbundle,", csv);
    }

    [Fact]
    public void Every_rotation_survives_the_rewrite_for_the_2020_client()
    {
        var normalizer = new RoomBlobNormalizerService(NullLogger<RoomBlobNormalizerService>.Instance);
        var random = new Random(1);
        var cases = new List<Quaternion> { Quaternion.Identity };
        foreach (var x in new[] { 0f, 90f, -90f, 180f, 45f })
        foreach (var y in new[] { 0f, 90f, -90f, 180f, 30f })
        foreach (var z in new[] { 0f, 90f, -90f, 180f, 60f })
            cases.Add(Unity(x, y, z));
        for (var i = 0; i < 200; i++)
            cases.Add(Quaternion.Normalize(new Quaternion(R(), R(), R(), R())));

        foreach (var q in cases)
        {
            var output = normalizer.Normalize(BlobWithQuaternion(q.W, q.X, q.Y, q.Z));
            Assert.True(output.Normalized);
            var euler = ReadEuler(output.Bytes);
            var back = Unity(euler.X, euler.Y, euler.Z);
            Assert.True(Math.Abs(Quaternion.Dot(q, back)) > 0.9999f, $"{q} became {euler}");
        }

        float R() => (float)(random.NextDouble() * 2 - 1);
    }

    /// <summary>Unity's Quaternion.Euler: Z first, then X, then Y.</summary>
    private static Quaternion Unity(float x, float y, float z)
    {
        static Quaternion Axis(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180);
        return Axis(Vector3.UnitY, y) * Axis(Vector3.UnitX, x) * Axis(Vector3.UnitZ, z);
    }

    // PersistedRoomData { 2 persistence_views { 10 transform { 6 quaternion { w x y z } } } }
    private static byte[] BlobWithQuaternion(float w, float x, float y, float z)
        => Message(2, Message(10, Message(6, Floats(w, x, y, z))));

    private static Vector3 ReadEuler(byte[] blob)
    {
        var euler = Field(Field(Field(blob, 2), 10), 2);
        using var input = new CodedInputStream(euler);
        var v = new float[4];
        uint tag;
        while ((tag = input.ReadTag()) != 0) v[tag >> 3] = input.ReadFloat();
        return new Vector3(v[1], v[2], v[3]);
    }

    private static byte[] Field(byte[] message, int number)
    {
        using var input = new CodedInputStream(message);
        uint tag;
        while ((tag = input.ReadTag()) != 0)
        {
            if (tag >> 3 == number) return input.ReadBytes().ToByteArray();
            input.SkipLastField();
        }
        throw new InvalidOperationException($"no field {number}");
    }

    private static byte[] Message(int field, byte[] body) => Write(o =>
    {
        o.WriteTag(field, WireFormat.WireType.LengthDelimited);
        o.WriteBytes(ByteString.CopyFrom(body));
    });

    private static byte[] Floats(params float[] values) => Write(o =>
    {
        for (var i = 0; i < values.Length; i++)
        {
            o.WriteTag(i + 1, WireFormat.WireType.Fixed32);
            o.WriteFloat(values[i]);
        }
    });

    private static byte[] Write(Action<CodedOutputStream> body)
    {
        using var ms = new MemoryStream();
        using var output = new CodedOutputStream(ms);
        body(output);
        output.Flush();
        return ms.ToArray();
    }

    private async Task<JsonElement> ImportAsync(GameClientSession admin, byte[] blob, string[] bundles)
    {
        var name = $"Studio{Guid.NewGuid():N}"[..18];
        using var zipped = new MemoryStream();
        using (var zip = new ZipArchive(zipped, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, byte[] bytes) { using var s = zip.CreateEntry(path).Open(); s.Write(bytes); }
            void AddText(string path, object value) => Add(path, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)));
            var saves = $"{name}__7/Home__8/saves/";
            AddText($"{name}__7/room.json", new { RoomId = 7, Name = name, SubRooms = new[] { new { SubRoomId = 8, Name = "Home", UnitySceneId = "5d4e40d8-f289-4295-a6e1-4f907835007d" } } });
            AddText(saves + "900.json", new { SubRoomDataSaveId = 900, SubRoomId = 8, UnityAssetId = Asset, DataBlob = $"{name}.room" });
            Add(saves + "900__data.room", blob);
            foreach (var save in bundles.Select(b => b.Split("__")[0]).Where(s => s != "900").Distinct())
            {
                AddText($"{saves}{save}.json", new { SubRoomDataSaveId = long.Parse(save), SubRoomId = 8, UnityAssetId = Asset, DataBlob = $"{name}{save}.room" });
                Add($"{saves}{save}__data.room", blob);
            }
            foreach (var bundle in bundles) Add(saves + bundle, Encoding.UTF8.GetBytes(bundle));
        }

        using var client = Client("admin", admin);
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(zipped.ToArray()), "archive", "room.zip" },
            { new StringContent(admin.PlayerId.ToString()), "creatorPlayerId" },
        };
        using var response = await client.PostAsync("/api/admin/v1/rooms/zip-bulk-import", form);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, text);
        using var json = JsonDocument.Parse(text);
        var report = json.RootElement.GetProperty("rooms")[0].Clone();
        Assert.True(report.GetProperty("ok").GetBoolean(), text);
        return report;
    }

    private HttpClient Client(string service, GameClientSession? session = null)
    {
        var client = _factory.CreateClient();
        client.BaseAddress = new Uri($"http://{service}.{_factory.ApexDomain}");
        if (session is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return client;
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{path} -> {(int)response.StatusCode} {text}");
        using var json = JsonDocument.Parse(text);
        return json.RootElement.Clone();
    }
}
