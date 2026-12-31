using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit.Abstractions;

namespace DorkNet.Server.Tests;

/// <summary>
/// Sends every request the 2023-03-21 client can issue, the way the client sends
/// it, and checks that the answer is one the client can read.
///
/// <see cref="ClientRouteCoverageTests"/> asks whether a route has a handler. That
/// is necessary and nowhere near sufficient: a handler that binds a form field as
/// an int answers 400 to a client that sends the enum's name, and one that returns
/// an object where the client reads an array answers 200 and breaks the feature
/// with no error on either side. Both passed the route check for months.
///
/// The requests come from <c>data/client-contract-2023.json</c>, written by
/// <c>tools/extract-client-contract.py</c> from the client's call sites: verbs
/// (including ones picked at runtime), path, parameter names and types, and the
/// type each call site deserialises the body into. Regenerate it, don't edit it.
/// </summary>
public abstract class ClientWireContractTests(DorkNetServerFactory factory, ITestOutputHelper output, int shard)
    : IClassFixture<DorkNetServerFactory>
{
    /// <summary>The requests are split over this many classes, which xUnit runs in
    /// parallel, each against its own server and database.</summary>
    private const int Shards = 6;

    private sealed record Param(string Name, string Type, bool List, string[]? Enum);
    private sealed record Response(string Kind, string? Type, string? Reader, bool Envelope, string[]? Nothing);
    private sealed record Request(string[] Verbs, string Path, string Source, Param[] Params, string Body, Response Response);

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>Requests that are deliberately not served, with the reason. See
    /// "Known and deliberately not served" in the client API doc.</summary>
    private static readonly (string Path, string Reason)[] NotServed =
    [
        ("ado/", "Rec Room's internal bug tracker, used by staff builds only"),
        ("sigs/", "a file-signature set only Rec Room can produce; the CDN answers it empty, and the client logs that and carries on"),
        ("reports/", "Send Game Log tool, hidden by the client unless a gameconfig key we never send enables it"),
    ];

    /// <summary>Keys a reader accepts that we leave out on purpose. The room blob is
    /// decided per instance and per sub-room; a room-level answer overrides those and
    /// broke dorms (see <see cref="ClientDtoParityTests"/>).</summary>
    private static readonly HashSet<string> LeftOut =
    [
        "GLEGPFFPDBE.DataBlob", "GLEGPFFPDBE.DataBlobHash",
        // Services this server has no account with, so no key to send.
        "NNAGOPNGJFE.RudderStackKey", "NNAGOPNGJFE.UseRudderStack", "NNAGOPNGJFE.StatSigKey",
        // Crash reports are not collected.
        "CHKOLCGMCKJ.FilterType", "CHKOLCGMCKJ.LogLineCount", "CHKOLCGMCKJ.CaptureNativeCrashes",
        "CHKOLCGMCKJ.ANRThresholdMs", "CHKOLCGMCKJ.MessageCount", "CHKOLCGMCKJ.MessageRegex",
        "CHKOLCGMCKJ.VersionRegex",
        // The client has its own values for these.
        "CDEDNEPPPND.StorefrontConfig", "CDEDNEPPPND.RoomKeyConfig", "CDEDNEPPPND.RoomCurrencyConfig",
    ];

    /// <summary>Requests whose rows the contract extractor can't type, because the
    /// game puts them together for many ids at once.</summary>
    private static readonly Dictionary<string, string> RowReaders = new()
    {
        ["account/bulk"] = "AEGCKMKICFG",
        ["api/customAvatarItems/v1/bulk"] = "ANNOJCNMHIG",
        ["api/images/v5/bulk"] = "BLADEIPEPOH",
        ["api/inventions/v1/featured"] = "IOEPPCKGBFL",
        ["api/inventions/v1/featureddormskins"] = "IOEPPCKGBFL",
        ["api/inventions/v1/fromcreators"] = "IOEPPCKGBFL",
        ["api/inventions/v1/toptoday"] = "IOEPPCKGBFL",
        ["api/inventions/v2/batch"] = "IOEPPCKGBFL",
        ["api/playerReputation/v2/bulk"] = "GFMOBMCIOJI",
        ["api/players/v2/progression/bulk"] = "FIFFMMLKKCJ",
        ["api/relationships/v2/get"] = "FNIDAIDJBBO",
        ["api/roomconsumables/v1/roomConsumable/room/{1}"] = "FCIBLPCOODP",
        ["api/roomconsumables/v1/roomConsumable/room/{1}/me"] = "CICEHLNDLDE",
        ["api/roomcurrencies/v1/getPurchaseOffersBatch"] = "LKBGCOELLIN",
        ["api/roomkeys/v1/owns/bulk"] = "KHFKIJEGPDG",
        ["api/ugcPurchasables/v1/items/bulk"] = "KFPHOKPEMOF",
        ["api/ugcPurchasables/v1/items/room/{1}"] = "KFPHOKPEMOF",
        ["player"] = "HHJLCKPJOIA",
        ["playersettings"] = "IDBLMMAGACO",
    };

    [Fact]
    public async Task Every_client_request_gets_an_answer_the_client_can_read()
    {
        var requests = JsonSerializer.Deserialize<Request[]>(
            await File.ReadAllTextAsync(Path.Join(AppContext.BaseDirectory, "data", "client-contract-2023.json")), Web)!;
        var readers = JsonSerializer.Deserialize<Dictionary<string, string[]>>(
            await File.ReadAllTextAsync(Path.Join(AppContext.BaseDirectory, "data", "client-dto-keys-2023.json")))!;
        Assert.NotEmpty(requests);

        var storage = new InMemoryObjectStorage();
        await using var app = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.AddSingleton<IStartupFilter, ReportEndpoint>();
            s.RemoveAll<IObjectStorage>();
            s.AddSingleton<IObjectStorage>(storage);
        }));
        using var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var log = new StringBuilder();
        var failures = new List<string>();
        var served = requests
            .Where((_, i) => i % Shards == shard)
            .Where(r => !NotServed.Any(n => r.Path.StartsWith(n.Path, StringComparison.OrdinalIgnoreCase)));
        foreach (var request in served)
        {
            foreach (var verb in request.Verbs)
            {
                var world = await World.CreateAsync(app.Services, client, factory.ApexDomain, request.Path);
                using var message = Build(request, verb, world);
                using var response = await client.SendAsync(message);
                var body = await response.Content.ReadAsStringAsync();
                var handler = response.Headers.TryGetValues("X-Endpoint", out var e) ? e.First() : null;
                var problem = Judge(request, response.StatusCode, handler, body, readers);
                log.AppendLine($"{(problem is null ? "ok" : "FAIL")}\t{(int)response.StatusCode}\t{verb}\t{request.Path}\t{request.Source}\t{handler}\t{problem}\t{Excerpt(body)}");
                if (problem is not null) failures.Add($"{verb} {request.Path} ({request.Source}): {problem}");
            }
        }
        if (Environment.GetEnvironmentVariable("CLIENT_CONTRACT_REPORT") is { Length: > 0 } report)
            await File.WriteAllTextAsync($"{report}.{shard}", log.ToString());

        output.WriteLine($"{requests.Length} request contracts, {failures.Count} failures");
        Assert.True(failures.Count == 0,
            $"{failures.Count} client requests get an answer the client cannot use:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    // ---- judging ---------------------------------------------------------

    private static string? Judge(Request request, HttpStatusCode status, string? handler, string body,
        Dictionary<string, string[]> readers)
    {
        if (handler is null) return $"{(int)status}: no handler";
        if ((int)status >= 500) return $"{(int)status}: {Excerpt(body)}";
        if (status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.MethodNotAllowed
            or HttpStatusCode.UnsupportedMediaType)
            return $"{(int)status}: {Excerpt(body)}";
        // To some requests 404 is an answer: there is none.
        if (status == HttpStatusCode.NotFound && request.Response.Nothing is { } nothing && nothing.Contains("404")) return null;
        if ((int)status >= 300) return $"{(int)status}: refused, so the response was not checked";

        if (CdnPaths.Contains(request.Path)) return body.Length > 0 ? null : "empty file";
        var expected = request.Response;
        if (request.Verbs is ["GET", ..] or ["POST"] && RowReaders.TryGetValue(request.Path, out var rows))
            expected = expected with { Kind = "array", Type = "rows", Reader = rows };
        if (expected.Kind == "any" && !expected.Envelope) return null;
        if (body.Trim() is "" or "null" && expected.Nothing?.Contains("blank") == true) return null;
        JsonElement root;
        try { root = JsonDocument.Parse(body).RootElement; }
        catch (JsonException) { return $"expected {expected.Kind}, got a body that is not JSON: '{Excerpt(body)}'"; }

        if (expected.Kind == "result")
            return Has(root, "success") ? null : $"expected {{Success, Error}}, got {Excerpt(body)}";
        if (expected.Envelope)
        {
            if (!Has(root, "success") || !Has(root, "value")) return $"expected {{success, value, error}}, got {Excerpt(body)}";
            root = root.EnumerateObject().First(p => p.Name.Equals("value", StringComparison.OrdinalIgnoreCase)).Value;
        }

        var kind = root.ValueKind switch
        {
            JsonValueKind.True or JsonValueKind.False => "boolean",
            var k => k.ToString().ToLowerInvariant(),
        };
        if (expected.Kind != "any" && kind != expected.Kind)
            return kind == "null" ? "null body" : $"expected {expected.Kind} ({expected.Type}), got {kind}: {Excerpt(body)}";
        if (expected.Reader is null || !readers.TryGetValue(expected.Reader, out var keys)) return null;
        var item = kind == "array" ? root.EnumerateArray().FirstOrDefault() : root;
        if (item.ValueKind != JsonValueKind.Object) return null;
        var missing = keys.Where(k => !Has(item, k) && !LeftOut.Contains($"{expected.Reader}.{k}")).ToList();
        return missing.Count == 0 ? null : $"{expected.Reader} also reads {string.Join(", ", missing)}";
    }

    private static bool Has(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object
        && element.EnumerateObject().Any(p => p.Name.Equals(key, StringComparison.OrdinalIgnoreCase));

    private static string Excerpt(string text)
    {
        var flat = Regex.Replace(text, @"\s+", " ");
        return flat.Length <= 300 ? flat : flat[..300] + "…";
    }

    private static readonly HashSet<string> CdnPaths =
        ["config/{0}", "data/{0}", "invention/{x}", "room/{x}", "unity_assets/{0}/{1}/{2}"];

    // ---- building --------------------------------------------------------

    private static HttpRequestMessage Build(Request request, string verb, World world)
    {
        var index = 0;
        var path = Regex.Replace(request.Path, @"\{[^}]*\}", _ => Uri.EscapeDataString(world.PathValue(request.Path, index++)));
        var values = request.Params.Where(p => !path.Contains($"{p.Name}=", StringComparison.OrdinalIgnoreCase))
            .Select(p => KeyValuePair.Create(p.Name, world.ParamValue(request.Path, p.Name, p.Type, p.Enum)))
            .ToList();
        var message = new HttpRequestMessage(new HttpMethod(verb), "");
        if (verb is "GET" or "DELETE")
        {
            // The client appends the fields to the query on verbs without a body.
            var query = string.Join('&', values.Select(v => $"{Uri.EscapeDataString(v.Key)}={Uri.EscapeDataString(v.Value)}"));
            if (query.Length > 0) path += (path.Contains('?') ? "&" : "?") + query;
        }
        else if (request.Body == "json")
        {
            message.Content = new StringContent(world.JsonBody(request.Path), Encoding.UTF8, "application/json");
        }
        else if (request.Body == "file")
        {
            var form = new MultipartFormDataContent();
            foreach (var (key, value) in values) form.Add(new StringContent(value), key);
            form.Add(new ByteArrayContent([1, 2, 3, 4]), request.Path == "upload" ? "File" : "image", "file.bin");
            message.Content = form;
        }
        else
        {
            message.Content = new FormUrlEncodedContent(values);
        }
        // Files come from the CDN host, everything else is routed the same on any host.
        var host = CdnPaths.Contains(request.Path) ? "cdn" : "api";
        message.RequestUri = new Uri($"http://{host}.{world.Apex}/{path}");
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", world.Token);
        message.Headers.UserAgent.ParseAdd("RecRoom/2023.03.21");
        message.Headers.TryAddWithoutValidation("X-DorkNet-Version", "march_2023_03_21");
        return message;
    }

    /// <summary>Two players and one of each thing a request can name, all owned by
    /// the caller. Made fresh per request, so requests that delete or ban cannot
    /// affect the ones after them.</summary>
    private sealed class World
    {
        public required string Apex { get; init; }
        public required string Token { get; init; }
        public required long Me { get; init; }
        public required long Other { get; init; }
        public required string Tag { get; init; }
        public RoomEntity Room = null!;
        public RoomSceneEntity Scene = null!, SecondScene = null!;
        public ClubEntity Club = null!;
        public PlaylistEntity Playlist = null!;
        public PlayerEventEntity Event = null!;
        public InventionEntity Invention = null!;
        public PhotoEntity Photo = null!;
        public RoomKeyEntity Key = null!;
        public RoomCurrencyEntity Currency = null!;
        public RoomCurrencyPurchaseOfferEntity Offer = null!;
        public RoomConsumableEntity Consumable = null!;
        public CustomAvatarItemEntity AvatarItem = null!;
        public KeepsakeEntity Keepsake = null!;
        public ClubAnnouncementEntity Announcement = null!;
        public ChatThreadEntity Thread = null!;
        public ChatMessageEntity Message = null!;
        public MessageEntity Mail = null!;
        public PlayerInventoryEntity Stack = null!;
        public StoreItemEntity Food = null!;
        public GiftPackageEntity Gift = null!;
        public RoomDataBlobEntity Save = null!, SaveMeta = null!, InventionBlob = null!;
        public string AssetId = "";
        public string Skin = "";
        public TestCaseEntity TestCase = null!;
        public TestPassEntity TestPass = null!;
        public StoreItemEntity Item = null!;
        public long CommentId;
        public long Third;
        public long InstanceId = 1;
        public readonly Guid KeepsakeId = Guid.NewGuid();
        public Guid XpBoost;
        public int XpBoostCost, XpBoostXp;

        /// <summary>Requests that only make sense from someone in a room.</summary>
        private static bool InRoom(string path) =>
            path is "invite" || path.StartsWith("roominstance/") || path.Contains("broadcast");

        /// <summary>The world a request runs in: the defaults, adjusted for the ones a
        /// club or room owner cannot make, or that answer something already pending.</summary>
        private async Task ArrangeAsync(DorkNetDbContext db, string path)
        {
            var mine = await db.ClubMemberships.FirstAsync(m => m.ClubId == Club.Id && m.PlayerId == Me);
            var theirs = await db.ClubMemberships.FirstAsync(m => m.ClubId == Club.Id && m.PlayerId == Other);
            switch (path)
            {
                case "club/{0}/members/acceptinvite" or "club/{0}/members/declineinvite":
                    Club.CreatorPlayerId = Other;
                    mine.Permissions = ClubService.PermsPending | ClubService.PermsInvited;
                    break;
                case "club/{0}/members/leave":
                    Club.CreatorPlayerId = Other;
                    mine.Permissions = 0;
                    break;
                case "club/{0}/members/requesttojoin" or "club/{0}/members/directJoin":
                    Club.CreatorPlayerId = Other;
                    db.Remove(mine);
                    break;
                case "club/{0}/members/acceptrequest" or "club/{0}/members/acceptrequests"
                    or "club/{0}/members/denyrequest" or "club/{0}/members/denyrequests" or "club/{0}/members/requests"
                    or "club/{0}/members/requests/search":
                    theirs.Permissions = ClubService.PermsPending;
                    break;
                case "club/{0}/members/invite" or "club/{0}/members/invitemembers":
                    db.Remove(theirs);
                    break;
                case "api/customAvatarItems/v1/{1}/report" or "econ/customAvatarItems/v1/{1}/purchase/?requestedPrice={2}":
                    AvatarItem.CreatorPlayerId = Other;
                    break;
                case "api/PlayerReporting/v1/instantKick":
                    (await db.Players.FirstAsync(p => p.Id == Me)).IsAdmin = true;
                    break;
            }
            await db.SaveChangesAsync();
        }

        public static async Task<World> CreateAsync(IServiceProvider services, HttpClient client, string apex, string path)
        {
            client.DefaultRequestHeaders.Authorization = null;
            var me = await GameClientSessionFactory.CreateAsync(client, apex);
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            var tag = Guid.NewGuid().ToString("N")[..10];
            var other = new PlayerEntity { Username = $"other{tag}", DisplayName = $"other{tag}" };
            var third = new PlayerEntity { Username = $"third{tag}", DisplayName = $"third{tag}" };
            db.Players.AddRange(other, third);
            await db.SaveChangesAsync();
            var w = new World { Tag = tag, Apex = apex, Token = me.AccessToken, Me = me.PlayerId, Other = other.Id, Third = third.Id };
            var now = DateTime.UtcNow;
            db.Rooms.Add(w.Room = new RoomEntity { Name = $"Room{tag}", CreatorPlayerId = w.Me, CloningAllowed = true, Accessibility = 1 });
            db.Clubs.Add(w.Club = new ClubEntity { Name = $"Club{tag}", CreatorPlayerId = w.Me });
            db.Playlists.Add(w.Playlist = new PlaylistEntity { Name = $"List{tag}", CreatorPlayerId = w.Me });
            db.ChatThreads.Add(w.Thread = new ChatThreadEntity { ThreadKey = $"t{tag}", CreatorPlayerId = w.Me });
            db.CustomAvatarItems.Add(w.AvatarItem = new CustomAvatarItemEntity { Name = $"Shirt{tag}", CreatorPlayerId = w.Me, IsPublic = true });
            db.Keepsakes.Add(w.Keepsake = new KeepsakeEntity { PlayerId = w.Me, Category = "room", EventKey = "" });
            await db.SaveChangesAsync();
            w.Keepsake.EventKey = $"room:{w.Room.Id}:-:0:{w.KeepsakeId:N}";
            db.RoomScenes.Add(w.Scene = new RoomSceneEntity { RoomId = w.Room.Id, Name = "Home", OrderIndex = 0 });
            db.RoomScenes.Add(w.SecondScene = new RoomSceneEntity { RoomId = w.Room.Id, Name = "Second", OrderIndex = 1 });
            db.ClubMemberships.Add(new ClubMembershipEntity { ClubId = w.Club.Id, PlayerId = w.Me, Permissions = ClubService.MembershipTypeOwner });
            db.ClubMemberships.Add(new ClubMembershipEntity { ClubId = w.Club.Id, PlayerId = w.Other, Permissions = ClubService.MembershipTypeMember });
            db.PlaylistRooms.Add(new PlaylistRoomEntity { PlaylistId = w.Playlist.Id, RoomId = w.Room.Id });
            db.ChatThreadMembers.Add(new ChatThreadMemberEntity { ThreadKey = w.Thread.ThreadKey, PlayerId = w.Me });
            db.ChatThreadMembers.Add(new ChatThreadMemberEntity { ThreadKey = w.Thread.ThreadKey, PlayerId = w.Other });
            db.ChatMessages.Add(w.Message = new ChatMessageEntity { ThreadKey = w.Thread.ThreadKey, SenderPlayerId = w.Me });
            db.PlayerEvents.Add(w.Event = new PlayerEventEntity { CreatorPlayerId = w.Me, RoomId = w.Room.Id, Title = $"Event{tag}", StartsAt = now.AddMinutes(-5), EndsAt = now.AddHours(1) });
            db.Inventions.Add(w.Invention = new InventionEntity { CreatorPlayerId = w.Me, Name = $"Inv{tag}", ReplicationId = Guid.NewGuid().ToString(), GeneralPermission = 20, IsPublished = true, CreationRoomId = w.Room.Id });
            db.Photos.Add(w.Photo = new PhotoEntity { UploaderPlayerId = w.Me, BlobName = $"{tag}.png", RoomId = w.Room.Id });
            db.RoomKeys.Add(w.Key = new RoomKeyEntity { RoomId = w.Room.Id, CreatorPlayerId = w.Me, Name = "Key", Price = 10 });
            db.RoomCurrencies.Add(w.Currency = new RoomCurrencyEntity { RoomId = w.Room.Id, CreatorPlayerId = w.Me, Name = "Coins" });
            db.RoomConsumables.Add(w.Consumable = new RoomConsumableEntity { RoomId = w.Room.Id, CreatorPlayerId = w.Me, Name = "Potion", Price = 1 });
            db.ClubAnnouncements.Add(w.Announcement = new ClubAnnouncementEntity { ClubId = w.Club.Id, AuthorPlayerId = w.Me, Title = "News", Body = "Hello" });
            await db.SaveChangesAsync();
            db.RoomCurrencyPurchaseOffers.Add(w.Offer = new RoomCurrencyPurchaseOfferEntity { RoomCurrencyId = w.Currency.Id, Name = "Pack", Amount = 10, Price = 1 });
            db.InventionVersions.Add(new InventionVersionEntity { InventionId = w.Invention.Id, VersionNumber = 1 });
            db.RoomConsumableOwnership.Add(new RoomConsumableOwnershipEntity { PlayerId = w.Me, RoomConsumableId = w.Consumable.Id, Count = 3 });
            w.Item = await db.StoreItems.FirstAsync(i => i.IsActive && i.CurrencyType == 2);
            db.Add(w.Mail = new MessageEntity { SenderPlayerId = w.Other, RecipientPlayerId = w.Me, Body = "hi" });
            w.Food = await db.StoreItems.FirstAsync(i => i.IsActive && i.Slug.StartsWith("consumable-foodconsumable-"));
            db.AddRange(new FreeGiftStockEntity { PlayerId = w.Me, ItemSlug = w.Food.Slug, Quantity = 3 },
                new FreeGiftStockEntity { PlayerId = w.Other, ItemSlug = w.Food.Slug, Quantity = 3 });
            db.Add(w.Stack = new PlayerInventoryEntity { PlayerId = w.Me, ItemSlug = $"consumable-{tag}", Quantity = 3 });
            db.Add(w.Gift = new GiftPackageEntity { RecipientPlayerId = w.Me, CurrencyType = 2, Currency = 5 });
            db.Add(w.TestPass = new TestPassEntity { Id = (uint)w.Room.Id, Name = "Pass" });
            db.Add(w.TestCase = new TestCaseEntity { Id = tag, Key = tag, Title = "Case" });
            w.CommentId = w.Room.Id;
            db.Add(w.Save = new RoomDataBlobEntity { RoomId = w.Room.Id, SubRoomId = 1, BlobName = $"room_{w.Room.Id}_v1.dat", UploadedByPlayerId = w.Me, Description = "First" });
            db.Add(w.SaveMeta = new RoomDataBlobEntity { BlobName = $"roommeta_{tag}.bin", UploadedByPlayerId = w.Me });
            db.Add(w.InventionBlob = new RoomDataBlobEntity { BlobName = $"invention_{tag}.dat", UploadedByPlayerId = w.Me });
            w.Scene.StudioUnityAssetId = w.AssetId = $"asset{tag}";
            w.Scene.StudioSubRoomDataSaveId = w.Room.Id;
            w.Scene.StudioAssetBundleNamesCsv = $"{w.Room.Id}__bundle_t1_v1.assetbundle";
            var storage = scope.ServiceProvider.GetRequiredService<IObjectStorage>();
            foreach (var file in new[] { w.Save.BlobName, w.SaveMeta.BlobName, w.InventionBlob.BlobName, w.Scene.StudioAssetBundleNamesCsv })
            {
                var (bucket, key) = BlobRouter.Route(file);
                await storage.PutAsync(bucket, key, [8, 1], "application/octet-stream");
            }
            w.Skin = Guid.NewGuid().ToString();
            db.Add(new PlayerInventoryEntity { PlayerId = w.Me, ItemSlug = StoreService.EquipmentSkinSlug("[Paintball_Pistol]", w.Skin), Quantity = 1 });
            db.Add(new PlayerSettingEntity
            {
                PlayerId = w.Me, Key = $"roomcomment:{w.Room.Id}:{w.CommentId}",
                Value = JsonSerializer.Serialize(new { Message = "hi", CreatedAt = now }),
            });
            db.Add(new RoomRoleEntity { RoomId = w.Room.Id, PlayerId = w.Other, Role = RoomRoleRules.StoredCoOwner, Accepted = true });
            await db.SaveChangesAsync();
            await w.ArrangeAsync(db, path);
            if (path.Contains("/xpboosts/") || path.EndsWith("buyProgressionEventXpBoost"))
            {
                using var ask = new HttpRequestMessage(HttpMethod.Get, $"http://api.{apex}/api/progressionEvents/{ProgressionEvent}/xpboosts");
                ask.Headers.Authorization = new AuthenticationHeaderValue("Bearer", w.Token);
                using var answer = await client.SendAsync(ask);
                using var boosts = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
                w.XpBoost = boosts.RootElement[0].GetProperty("ProgressionEventPurchasableXpBoostId").GetGuid();
                w.XpBoostCost = boosts.RootElement[0].GetProperty("Cost").GetInt32();
                w.XpBoostXp = boosts.RootElement[0].GetProperty("XpCap").GetInt32();
            }
            if (InRoom(path))
            {
                using var join = new HttpRequestMessage(HttpMethod.Post, $"http://match.{apex}/matchmake/room/{w.Room.Id}");
                join.Headers.Authorization = new AuthenticationHeaderValue("Bearer", w.Token);
                join.Content = new FormUrlEncodedContent([]);
                using var joined = await client.SendAsync(join);
                using var json = JsonDocument.Parse(await joined.Content.ReadAsStringAsync());
                w.InstanceId = json.RootElement.GetProperty("roomInstance").GetProperty("roomInstanceId").GetInt64();
            }
            return w;
        }

        public string PathValue(string path, int index)
        {
            switch (path)
            {
                case "config/{0}": return "LoadingScreenTipData";
                case "room/{x}": return Save.BlobName;
                case "data/{0}": return SaveMeta.BlobName;
                case "invention/{x}": return InventionBlob.BlobName;
                case "unity_assets/{0}/{1}/{2}": return index == 0 ? AssetId : "1";
                case "comments/create/{0}": return Room.Id.ToString();
                case "api/playerevents/v2/delete/{0}": return Event.Id.ToString();
                case "api/inventions/v1/version?inventionId={1}&version={2}": return index == 0 ? Invention.Id.ToString() : "1";
            }
            var p = path.ToLowerInvariant();
            // The literal just before the placeholder names what it identifies.
            var before = Regex.Split(p, @"\{[^}]*\}")[index].TrimEnd('/', '=').Split('/', '?').Last();
            object value = before switch
            {
                "subrooms" => RoomSceneIds.ToWire(SecondScene.OrderIndex),
                "rooms" or "room" or "visitedby" when p.StartsWith("rooms/visitedby") => Other,
                "rooms" or "room" or "room?roomid" or "room?id" or "earningsdistribution" => Room.Id,
                "club" => Club.Id,
                "subscription" => Other,
                "announcements/club" => Club.Id,
                "playlists" => Playlist.Id,
                "members" or "role" or "player" or "account" or "subscribercount" or "details" when p.StartsWith("api/inventions") => Invention.Id,
                "members" or "role" or "player" or "account" or "subscribercount" or "fromcreator" or "createdby" or "ownedby" => Other,
                "thread" => Thread.Id,
                "message" => Message.Id,
                "cheer" or "images" or "v6" => Photo.Id,
                "customavataritems" => AvatarItem.PublicId,
                "roomconsumable" => Consumable.PublicId,
                "keepsakes" => KeepsakeId,
                "comments/delete" or "delete" => CommentId,
                "roominstance" => InstanceId,
                "invite" => Mail.Id,
                "roles" => Other,
                "permissions" when p.StartsWith("club") => nameof(DorkNet.Server.Binding.WireClubMembership.Moderator),
                "receives" => "GameplayInvites",
                "testcase" => TestCase.Id,
                "testpass" => TestPass.Id,
                "xpboosts" => XpBoost,
                "collect" when index == 1 => 0,
                "progressionevents" or "event" or "record" or "collect" when p.StartsWith("api/progressionevents") => ProgressionEvent,
                _ when p.StartsWith("api/progressionevents") => 0,
                _ when p.StartsWith("api/customavataritems") || p.StartsWith("econ/customavataritems") => AvatarItem.PublicId,
                _ when p.StartsWith("api/roomkeys") => Key.Id,
                _ when p.StartsWith("api/playerevents") => Event.Id,
                _ when p.StartsWith("api/inventions") => Invention.Id,
                _ when p.StartsWith("api/images") => Photo.Id,
                _ when p.StartsWith("announcements") => index == 0 ? Club.Id : Announcement.Id,
                _ when p.StartsWith("playlists") => Room.Id,
                _ when p.StartsWith("account") => Other,
                _ => 1,
            };
            return value.ToString()!;
        }

        /// <summary>The live event is the one that started this week's Sunday.</summary>
        private static long ProgressionEvent => long.Parse(DateTime.UtcNow.Date
            .AddDays(-(int)DateTime.UtcNow.DayOfWeek).ToString("yyyyMMdd", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

        public string ParamValue(string path, string name, string type, string[]? names)
        {
            if (names is not null) return names[^1];
            var n = name.ToLowerInvariant();
            var p = path.ToLowerInvariant();
            if (type.EndsWith("Boolean") || type.EndsWith("Boolean>")) return "True"; // boxed Boolean.ToString()
            if (n == "purchasablexpboostid") return XpBoost.ToString();
            if (type.EndsWith("Guid") || type.EndsWith("Guid>"))
                return (n.Contains("offer") ? Offer.PublicId : Currency.PublicId).ToString();
            object? id = n switch
            {
                "roominstanceid" => InstanceId,
                "subroomdatasaveid" => Save.Id,
                "role" when p is "rooms/{0}/roles/{1}" => 10,
                "role" when p is "rooms/{0}/roles/{1}/invite" => 30,
                "id" when p is "api/avatar/v2/gifts/consume" => Gift.Id,
                "permissionlevel" => 20,
                "requestedamount" => Offer.Amount,
                "progressioneventid" => ProgressionEvent,
                "expectedxp" => XpBoostXp,
                "requestedprice" when p.EndsWith("xpboost") => XpBoostCost,
                "membershiptype" => ClubService.MembershipTypeModerator,
                "purchasereminderid" => Item.Id,
                "requestedprice" when p.EndsWith("buypurchasereminder") => Item.Price,
                "requestedprice" => Offer.Price,
                "metadata" => JsonSerializer.Serialize(new { Name = "New shirt", Description = "New", Price = 200, Accessibility = 1, BaseAvatarItemColor = "#FF8800", BaseAvatarItemId = 1 }),
                "messagecontents" => JsonSerializer.Serialize(new { Type = 0, Data = "hello", Version = 1 }),
                "displayemoji" => "🔥",
                "name" when p is "api/images/v6" => Photo.BlobName,
                "clubid" => Club.Id,
                "inventionid" => Invention.Id,
                "roomkeyid" => Key.Id,
                "subroomid" => RoomSceneIds.ToWire(Scene.OrderIndex),
                "roomids" => Room.Id,
                "newroomid" => Room.Id,
                "roomname" => Room.Name,
                "announcementid" => Announcement.Id,
                _ when n.Contains("roomid") => Room.Id,
                _ when n.Contains("player") && n.Contains("id") || n.Contains("accountid") => Other,
                "id" or "ids" => IdFor(p),
                _ => null,
            };
            if (id is not null) return id.ToString()!;
            if (type.Contains("Int") || type.Contains("Byte")) return "1";
            return n switch
            {
                "name" when p is "rooms" or "rooms/bulk" => Room.Name,
                "name" when p is "playlists" or "playlists/bulk" => Playlist.Name,
                "name" when p is "club" => Club.Name,
                "username" when p is "account" => $"other{Tag}",
                "username" => $"renamed{Tag}",
                "take" or "skip" or "pid" or "count" => "1",
                "ids" => $"{Other}",
                _ when n.StartsWith("height") || n.StartsWith("position") => "1.5",
                "birthday" => "2000-01-01",
                "starttime" => DateTime.UtcNow.AddHours(1).ToString("o"),
                "endtime" => DateTime.UtcNow.AddHours(2).ToString("o"),
                "email" => "player@example.com",
                "phone" or "phonenumber" => "+15555550100",
                "platform" or "mode" => "0",
                _ => $"value{Me}",
            };
        }

        private long IdFor(string path) =>
            path.StartsWith("account") || path.StartsWith("player") || path.Contains("reputation") || path.Contains("progression") ? Other
            : path.Contains("club") || path.StartsWith("members") ? Club.Id
            : path.Contains("playlist") ? Playlist.Id
            : path.Contains("invention") ? Invention.Id
            : path.Contains("event") ? Event.Id
            : path.Contains("image") ? Photo.Id
            : Room.Id;

        /// <summary>What the client serialises for the requests with a JSON body. The
        /// field names are those of the client's own request types: the JSON keys its
        /// generated formatter writes, or the field names where it uses JsonUtility.</summary>
        public string JsonBody(string path)
        {
            object body = path switch
            {
                "api/AppIntegrity/v1/iospaymentqueuefailed" => new { Identifier = "app", Error = "error", Genuine = true, GenuineCheckAvailable = true },
                "api/AppIntegrity/v1/iosproducts" => new { Identifier = "app", Genuine = true, GenuineCheckAvailable = true, Products = new[] { new { ProductId = "p", Name = "n", Price = "1" } } },
                "api/challenge/v2/updateProgress" => new { ChallengeMapId = $"{WeeklyChallengeCatalog.WeekOf(DateTime.UtcNow)}", ChallengeId = $"{WeeklyChallengeCatalog.WeekOf(DateTime.UtcNow)}0", Config = "{}", Complete = "False" },
                "api/checklist/v1/complete" => new { ItemIndex = 0 },
                "api/consumables/v1/consume" => new { Stack.Id, DeltaCount = 1 },
                "api/consumables/v1/updateActive" => new { Stack.Id, IsActive = true },
                "api/consumables/v1/transfer" => new { CreatorPlayerId = Other, ConsumableItemDesc = Stack.ItemSlug },
                "api/customAvatarItems/v1/{1}" => new { Name = "New name", Description = "New", Price = 200, Accessibility = 1 },
                "api/customAvatarItems/v1/{1}/report" => new { ReportCategory = 1, Details = "bad", ReportedPlayerId = Other },
                "api/equipment/v1/update" => new[] { new { PrefabName = "[Paintball_Pistol]", ModificationGuid = Skin, FriendlyName = "", Tooltip = "", Rarity = 0, Favorited = true } },
                "api/freegifts/v1/sendmultiple" => new { ToPlayerIds = new[] { Other }, Message = "hi", GiftContext = 0 },
                "api/images/v1/cheer" => new { SavedImageId = Photo.Id, Cheer = true },
                "api/images/v1/deletesaved" or "api/images/v1/sendlink" => new { ImageName = Photo.BlobName },
                "api/images/v1/modifyaccessibility" => new { ImageName = Photo.BlobName, Accessibility = 0 },
                "api/inventions/v1/cheer" => new { InventionId = Invention.Id, Cheer = true },
                "api/inventions/v1/report" => new { InventionId = Invention.Id, Details = "bad", ReportCategory = 1 },
                "api/inventions/v1/settags" => new { InventionId = Invention.Id, AutoTags = new[] { "auto" }, CustomTags = new[] { "mine" } },
                "api/inventions/v1/updateprice" => new { InventionId = Invention.Id, Price = 25 },
                "api/inventions/v4/addversion" => new { inventionId = Invention.Id, instantiationCost = 1, lightsCost = 0, chipsCost = 1, cloudVariablesCost = 0, aiCost = 0, creationRoomId = Room.Id, inventionDataFilename = "a.inv", referencedInventions = Array.Empty<long>() },
                "api/inventions/v6/save" => new { name = "Invention", description = "", imageName = "", instantiationCost = 1, lightsCost = 0, chipsCost = 1, cloudVariablesCost = 0, aiCost = 0, creationRoomId = Room.Id, inventionDataFilename = "a.inv", referencedInventions = Array.Empty<long>(), creatorAccountRole = 0 },
                "api/keepsakes" => new { RoomId = Room.Id, SubRoomId = (long)RoomSceneIds.ToWire(0), KeepsakeCategory = 1 },
                "api/messages/v1/sendMultiple" => new { ToPlayerIds = new[] { Other }, Type = 30, Data = "hello", RoomId = Room.Id },
                "api/messages/v3/delete" => new { MessageIds = new[] { Mail.Id } },
                "api/objectives/v1/cleargroup" or "api/objectives/v1/completegroup" => new { Group = 1 },
                "api/objectives/v1/updateobjective" => new { Group = 1, Index = 0, Progress = 1, VisualProgress = 1, IsCompleted = false, IsRewarded = false },
                "api/playerevents/v1/broadcast" => new { PlayerEventId = Event.Id, BroadcastRoomInstanceId = 1 },
                "api/playerevents/v1/bulkInvite" => new { PlayerEventId = Event.Id, InvitedPlayerIds = new[] { Other } },
                "api/playerevents/v1/deleteResponse" => new { PlayerEventId = Event.Id },
                "api/playerevents/v1/respond" => new { PlayerEventId = Event.Id, Type = 0 },
                "api/playerevents/v1/report" => new { PlayerEventId = Event.Id, ReportCategory = 1, Details = "bad" },
                "api/playerevents/v2" or "api/playerevents/v2/{0}" => new
                {
                    RoomId = Room.Id, SubRoomId = (long?)null, ClubId = (long?)Club.Id, Name = "Party", Description = "Fun", ImageName = "",
                    StartTime = DateTime.UtcNow.AddHours(1), EndTime = DateTime.UtcNow.AddHours(2), Accessibility = 1, IsMultiInstance = false,
                    SupportMultiInstanceRoomChat = false, DefaultBroadcastPermissions = 0, CanRequestBroadcastPermissions = 0, Tags = new[] { "party" },
                },
                "api/playerevents/v2/{0}/tags" => new[] { "party" },
                "api/PlayerReporting/v1/instantKick" => new { GameSessionId = 1L, PlayerIds = new[] { Other } },
                "api/players/v4/current/contact" => new { MarketingEmails = false, FriendRequestEmails = false, InviteEmails = true, PlayerEventInviteEmails = true, PlayerEventReminderEmails = true, NewPhotoTagEmails = true, CreatorPublishedNewRoomEmails = true, MyRoomSummaryEmails = true, GameClientTextInvites = true },
                "api/relationships/sendfriendintroductions" => new { ToPlayerIds = new[] { Other }, AboutPlayerId = Third },
                "api/relationships/v1/bulkignoreplatformusers" => new { Platform = 0, PlatformIds = new[] { "123" } },
                "api/roomconsumables/v1/roomConsumable" => new { RoomConsumableId = Consumable.PublicId, RoomId = Room.Id, Name = "Potion", Description = "", ImageName = "", PriceAndCurrency = new { Price = 1, CurrencyId = (Guid?)null } },
                "api/roomconsumables/v1/roomconsumable/{0}/purchase/currency" or "api/roomconsumables/v1/roomconsumable/{0}/purchase/tokens" =>
                    new { ExpectedPriceAndCurrency = new { Price = 1, CurrencyId = path.EndsWith("currency") ? Currency.PublicId : (Guid?)null }, ConcurrencyCodes = new { CurrentConcurrencyCode = (Guid?)null, NewConcurrencyCode = Guid.NewGuid() } },
                "api/roomconsumables/v1/roomConsumable/{1}/consume" => new { CurrentConcurrencyCode = (Guid?)null, NewConcurrencyCode = Guid.NewGuid() },
                "api/roomcurrencies/v1/awardCurrency/bulk" => new[] { new { CurrencyId = Currency.PublicId, RecipientId = Other, Amount = 5, TransactionId = Guid.NewGuid() } },
                "api/roomEarningsDistributions/v1/earningsDistribution" => new { RoomId = Room.Id, EarningsDistributionMethod = 1, EarningsDistributionMapping = new Dictionary<string, int> { [Me.ToString()] = 100 } },
                "api/roomkeys/v1/owns/bulk" => new[] { Key.Id },
                "api/royale/v2/matchcomplete" => new { Rank = 1, NumEliminations = 2, SecondsAlive = 60, WalkGame = false, CustomGame = false, ChestsOpened = 1, ShieldPotionsConsumed = 0, HealthPotionsConsumed = 0, SecondsInAir = 5 },
                "api/sanitize/v1" => new { Value = "hello", ReplacementChar = 42, Context = 0, Intent = 0, ruleset = 0 },
                "api/sanitize/v1/isPure" => new { Value = "hello", Context = "Room Name", Intent = 0, ruleset = 0 },
                "api/storefronts/v1/buyForFreeGiftButton" => new { PurchasableItemId = Food.Id, CouponConsumablePlayerMappingId = (long?)null, RequestedPrice = Food.Price, CreatorPlayerId = Other, Count = 1 },
                "api/storefronts/v1/objectives" => new[] { new { objectiveType = 1, completionPercentage = 1.0f, roomId = Room.Id } },
                "api/storefronts/v2/balance" => new { CurrencyType = 1, BalanceAdds = new[] { new { Multiplier = 1, BalanceAddType = 0 } } },
                "api/storefronts/v2/buyItem" or "api/storefronts/v2/buyElite" or "api/storefronts/v2/buyTier" =>
                    new { StorefrontType = 1, CurrencyType = 2, PurchasableItemId = Item.Id, RequestedPrice = Item.Price, CouponConsumablePlayerMappingId = (long?)null, Gift = (object?)null },
                "api/testcasemanagement/v1/testcase/{x}/comment" => "looks good",
                "api/testcasemanagement/v1/testcase/{x}/status" => 1,
                "api/ugcPurchasables/v1/items/bulk" => new { RoomId = Room.Id, Ids = new[] { new { itemType = 1, itemId = Consumable.PublicId } } },
                "leaderboard/CheckAndSetStat" => new { StatChannel = 0, StatValue = 5, CurrentStatValue = 1, RoomId = Room.Id },
                "leaderboard/GetPlayerRank" => new { PlayerId = Me, StatChannel = 0, RoomId = Room.Id, FilterType = 0, SortAscending = false },
                "leaderboard/GetNearbyScores" => new { PlayerId = Me, StatChannel = 0, RoomId = Room.Id, FilterType = 0, SortAscending = false, WindowSize = 5 },
                "leaderboard/GetRanks" => new { PlayerId = Me, StatChannel = 0, RoomId = Room.Id, FilterType = 0, SortAscending = false, RankStart = 0, RankEnd = 10 },
                "preferences" => new { MutedCategories = new[] { 1 } },
                "remote-run/push-to-studio" => new { SessionId = "session", RoomId = Room.Id, SubRoomId = (long)RoomSceneIds.ToWire(0), UnityAssetId = AssetId, RoomData = new { Filename = SaveMeta.BlobName }, SubRoomData = new { Filename = Save.BlobName }, SavedByAccountId = Me },
                "rooms/{0}/subrooms/{1}/data" => new { RoomData = new { Filename = SaveMeta.BlobName }, SubRoomData = new { Filename = Save.BlobName }, UnityAssetId = AssetId, Description = "save", PersistenceVersion = 1, AutoPublish = true, InventionUsage = "" },
                "rooms/{0}/subrooms/{1}/permissions" => new[] { new { Role = 0, Type = 0, Permission = 1, Value = 1, Override = true } },
                _ => new { },
            };
            return JsonSerializer.Serialize(body);
        }
    }

    /// <summary>Names the matched handler on the response, so a 404 from a handler
    /// ("no such club") can be told from one because no route matched.</summary>
    private sealed class ReportEndpoint : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, proceed) =>
            {
                context.Response.OnStarting(() =>
                {
                    if (context.GetEndpoint()?.DisplayName is { } name)
                        context.Response.Headers["X-Endpoint"] = name;
                    return Task.CompletedTask;
                });
                await proceed();
            });
            next(app);
        };
    }
}

public sealed class ClientWireContractTests1(DorkNetServerFactory f, ITestOutputHelper o) : ClientWireContractTests(f, o, 0);
public sealed class ClientWireContractTests2(DorkNetServerFactory f, ITestOutputHelper o) : ClientWireContractTests(f, o, 1);
public sealed class ClientWireContractTests3(DorkNetServerFactory f, ITestOutputHelper o) : ClientWireContractTests(f, o, 2);
public sealed class ClientWireContractTests4(DorkNetServerFactory f, ITestOutputHelper o) : ClientWireContractTests(f, o, 3);
public sealed class ClientWireContractTests5(DorkNetServerFactory f, ITestOutputHelper o) : ClientWireContractTests(f, o, 4);
public sealed class ClientWireContractTests6(DorkNetServerFactory f, ITestOutputHelper o) : ClientWireContractTests(f, o, 5);
