using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DorkNet.ClientMod;
using DorkNet.Server.Data;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DorkNet.Server.Tests;

/// <summary>
/// The Statsig answer the client's SDK parses (StatsigUnity.Runtime in the
/// 2023-03-21 build) and the admin endpoint behind it. The SDK reads names as
/// Base64(SHA-256(name)) and keeps a gate only when <c>name</c>, <c>value</c>
/// and <c>rule_id</c> are all there.
/// </summary>
public sealed class SplitTestsTests : IClassFixture<DorkNetServerFactory>
{
    private readonly DorkNetServerFactory _factory;

    public SplitTestsTests(DorkNetServerFactory factory) => _factory = factory;

    private static SplitTestOverride Set(string test, string? parameter, object value)
        => new(test, parameter, JsonSerializer.SerializeToElement(value));

    private static string Hash(string name) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(name)));

    private static JsonElement Statsig(params SplitTestOverride[] overrides)
        => JsonSerializer.SerializeToElement(SplitTests.ToStatsig(SplitTests.Normalize(overrides)));

    [Fact]
    public void A_gate_carries_the_fields_the_sdk_requires()
    {
        var gate = Statsig(Set("photo_roll_gate", null, true)).GetProperty("feature_gates").GetProperty(Hash("photo_roll_gate"));

        Assert.True(gate.GetProperty("value").GetBoolean());
        Assert.Equal(Hash("photo_roll_gate"), gate.GetProperty("name").GetString());
        Assert.NotEmpty(gate.GetProperty("rule_id").GetString()!);
        Assert.Equal(JsonValueKind.Array, gate.GetProperty("secondary_exposures").ValueKind);
    }

    [Fact]
    public void A_test_is_sent_as_experiment_and_layer_with_only_the_values_that_were_set()
    {
        var body = Statsig(
            Set("watch_layer", "play_tab_enabled", true),
            Set("watch_layer", "home_banner", "hot"),
            Set("community_q4_club_chat_toast_rate_limiting", "LIMITING_ENABLED", true));

        foreach (var map in new[] { "dynamic_configs", "layer_configs" })
        {
            Assert.Equal(2, body.GetProperty(map).EnumerateObject().Count());
            var value = body.GetProperty(map).GetProperty(Hash("watch_layer")).GetProperty("value");
            Assert.Equal(["home_banner", "play_tab_enabled"], value.EnumerateObject().Select(p => p.Name));
            Assert.Equal("hot", value.GetProperty("home_banner").GetString());
            // Names keep their case.
            Assert.True(body.GetProperty(map).GetProperty(Hash("community_q4_club_chat_toast_rate_limiting"))
                .GetProperty("value").GetProperty("LIMITING_ENABLED").GetBoolean());
        }
        Assert.Empty(body.GetProperty("feature_gates").EnumerateObject());
    }

    [Fact]
    public void Every_catalog_entry_can_be_set()
    {
        Assert.Equal(SplitTests.Catalog.Count, SplitTests.Catalog.Select(t => t.Name).Distinct().Count());
        var all = SplitTests.Catalog.SelectMany(t => t.Parameters.Select(p => Set(t.Name, p.Name, p.Type switch
        {
            "bool" => true,
            "int" => 1,
            "float" => 1.5,
            "string" => "x",
            "list" => new[] { "x" },
            _ => throw new InvalidOperationException(p.Type),
        }))).ToList();

        Assert.Equal(all.Count, SplitTests.Normalize(all).Count);
    }

    public static TheoryData<string, string?, object?> Unreadable => new()
    {
        { "watch_layer", "play_tab_enabled", "true" },
        { "watch_layer", "carousel_order", "Rooms_Hot" },
        { "watch_layer", null, true },
        { "photo_roll_gate", "enabled", true },
        { "photo_roll_gate", null, 1 },
        { "econ_q2_campaign_popup_cooldown", "cooldownInMinutes", 1.5 },
        { "econ_q2_campaign_popup_cooldown", "cooldownInMinutes", -1 },
        { "rrplus_upsells", "slot_count_rrplus", 1_000_000 },
        { "some_new_test", "size", 1e300 },
        { "some_new_test", "size", null },
        { "not a name", "size", 1 },
        { "", "size", 1 },
    };

    [Theory]
    [MemberData(nameof(Unreadable))]
    public void A_value_the_client_could_not_read_is_refused(string test, string? parameter, object? value)
        => Assert.Throws<SplitTestValueException>(() => SplitTests.Normalize([Set(test, parameter, value!)]));

    [Fact]
    public void The_same_setting_twice_is_refused()
        => Assert.Throws<SplitTestValueException>(() => SplitTests.Normalize(
            [Set("photo_roll_gate", null, true), Set("photo_roll_gate", "", false)]));

    // ── A player's own values, which the client mod puts on top ───────────

    [Fact]
    public void A_players_own_value_wins_and_the_rest_of_the_answer_stays()
    {
        var answer = Statsig(Set("watch_layer", "play_tab_enabled", true), Set("watch_layer", "home_banner", "hot"),
            Set("photo_roll_gate", null, true)).GetRawText();
        var own = new JsonObject();
        SplitTestValues.Set(own, "watch_layer", "play_tab_enabled", false);
        SplitTestValues.Set(own, "econ_store_layer", "has_warning_banner", true);
        SplitTestValues.Set(own, "canseeusernameemoji", "", true);

        var merged = JsonDocument.Parse(SplitTestValues.Merge(answer, own)).RootElement;

        foreach (var map in new[] { "dynamic_configs", "layer_configs" })
        {
            var watch = merged.GetProperty(map).GetProperty(Hash("watch_layer")).GetProperty("value");
            Assert.False(watch.GetProperty("play_tab_enabled").GetBoolean());
            Assert.Equal("hot", watch.GetProperty("home_banner").GetString());
            var store = merged.GetProperty(map).GetProperty(Hash("econ_store_layer"));
            Assert.True(store.GetProperty("value").GetProperty("has_warning_banner").GetBoolean());
            // Every field the server sends for a test is there for an own one.
            foreach (var field in JsonDocument.Parse(answer).RootElement.GetProperty(map).GetProperty(Hash("watch_layer")).EnumerateObject())
                Assert.Equal(field.Value.ValueKind, store.TryGetProperty(field.Name, out var there)
                    ? there.ValueKind : throw new KeyNotFoundException($"{map}: {field.Name}"));
        }
        Assert.True(merged.GetProperty("feature_gates").GetProperty(Hash("photo_roll_gate")).GetProperty("value").GetBoolean());
        Assert.True(merged.GetProperty("feature_gates").GetProperty(Hash("canseeusernameemoji")).GetProperty("value").GetBoolean());
        // The page shows what the server chose next to it.
        Assert.True(SplitTestValues.FromServer(answer, "watch_layer", "play_tab_enabled")!.GetValue<bool>());
        Assert.True(SplitTestValues.FromServer(answer, "photo_roll_gate", "")!.GetValue<bool>());
        Assert.Null(SplitTestValues.FromServer(answer, "econ_store_layer", "has_warning_banner"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("not json")]
    public void A_players_own_values_work_without_an_answer(string? answer)
    {
        var own = new JsonObject();
        SplitTestValues.Set(own, "photo_roll_gate", "", true);
        var merged = JsonDocument.Parse(SplitTestValues.Merge(answer, own)).RootElement;
        Assert.True(merged.GetProperty("feature_gates").GetProperty(Hash("photo_roll_gate")).GetProperty("value").GetBoolean());
        Assert.Null(SplitTestValues.FromServer(answer, "photo_roll_gate", ""));
    }

    [Fact]
    public void Resetting_a_players_own_value_leaves_no_trace_of_it()
    {
        var own = new JsonObject();
        SplitTestValues.Set(own, "watch_layer", "play_tab_enabled", true);
        SplitTestValues.Set(own, "photo_roll_gate", "", false);
        Assert.Equal("""{"watch_layer":{"play_tab_enabled":true},"photo_roll_gate":false}""", own.ToJsonString());
        Assert.False(SplitTestValues.Get(own, "photo_roll_gate", "")!.GetValue<bool>());
        SplitTestValues.Set(own, "watch_layer", "play_tab_enabled", null);
        SplitTestValues.Set(own, "watch_layer", "never_set", null);
        SplitTestValues.Set(own, "photo_roll_gate", "", null);
        Assert.Empty(own);
        Assert.Equal("""{"a":1}""", SplitTestValues.Merge("""{"a":1}""", own));
    }

    [Fact]
    public void Picking_a_watch_sets_and_clears_only_its_own_settings()
    {
        var own = new JsonObject { [WatchStyle.Test] = new JsonObject { ["home_banner"] = "none" } };
        void Pick(WatchStyle.Style style)
        {
            foreach (var (setting, value) in WatchStyle.Settings(style)) SplitTestValues.Set(own, WatchStyle.Test, setting, value);
        }

        foreach (var style in new[] { WatchStyle.Style.New, WatchStyle.Style.Old, WatchStyle.Style.New, WatchStyle.Style.Default })
        {
            Pick(style);
            Assert.Equal(style, WatchStyle.Of(own));
            Assert.Equal(style == WatchStyle.Style.Old, WatchStyle.IsOld(own));
        }
        Assert.Equal("""{"watch_layer":{"home_banner":"none"}}""", own.ToJsonString());

        // Only the layout, the way the menu row went missing.
        SplitTestValues.Set(own, WatchStyle.Test, "new_home_layout_enabled", true);
        Assert.Equal(WatchStyle.Style.Mixed, WatchStyle.Of(own));
    }

    [Fact]
    public void Every_setting_a_watch_style_uses_is_in_the_catalog()
    {
        var known = SplitTests.Catalog.Single(t => t.Name == WatchStyle.Test).Parameters.Select(p => p.Name);
        Assert.Empty(WatchStyle.Settings(WatchStyle.Style.New).Select(s => s.Setting).Except(known));
    }

    /// <summary>The new home page looks this room up as soon as it opens, and
    /// throws when it has no name.</summary>
    [Fact]
    public async Task The_events_banner_has_a_room_that_exists()
    {
        using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        client.BaseAddress = new Uri($"http://api.{_factory.ApexDomain}");
        var rows = await client.GetFromJsonAsync<List<GameConfigurationSetting>>("api/gameconfigs/v1/all");
        var room = rows!.Single(r => r.Key == "ProgressionEvents.HubRoomName").Value;

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        Assert.True(await db.Rooms.AnyAsync(r => r.Name == room));
    }

    [Fact]
    public async Task What_an_admin_sets_reaches_the_client_and_clearing_it_does_too()
    {
        using var api = Client("api");
        var admin = await GameClientSessionFactory.CreateAsync(api, _factory.ApexDomain);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            (await db.Players.FirstAsync(p => p.Id == admin.PlayerId)).IsAdmin = true;
            await db.SaveChangesAsync();
        }
        using var panel = Client("admin", admin);

        // Nothing set: an empty answer, and no key for clients without the mod.
        Assert.Empty((await Initialize(api)).GetProperty("layer_configs").EnumerateObject());
        var keys = await api.GetFromJsonAsync<JsonElement>("api/config/v1/amplitude");
        Assert.False(keys.TryGetProperty("StatSigKey", out var key) && !string.IsNullOrEmpty(key.GetString()));

        const string cardSizes = "lifecycle_2023q1_play_menu_card_sizes_per_plat_2_1";
        using var saved = await Save(panel, Set("canaddusernameemoji", "", true), Set(cardSizes, "mid_size", true));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var body = await Initialize(api);
        Assert.True(body.GetProperty("feature_gates").GetProperty(Hash("canaddusernameemoji")).GetProperty("value").GetBoolean());
        Assert.True(body.GetProperty("dynamic_configs").GetProperty(Hash(cardSizes))
            .GetProperty("value").GetProperty("mid_size").GetBoolean());
        // Card sizes skips accounts older than a cutoff that ships as 2099.
        var rows = await api.GetFromJsonAsync<List<GameConfigurationSetting>>("api/gameconfigs/v1/all");
        Assert.Equal("2000-01-01 00:00", rows!.Single(r => r.Key == "Lifecycle.PlayMenuCardSizesAccountCreationCutoff").Value);

        // A bad value changes nothing.
        using var refused = await Save(panel, Set("canaddusernameemoji", "", "yes"));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Single((await Initialize(api)).GetProperty("feature_gates").EnumerateObject());

        var listed = await panel.GetFromJsonAsync<JsonElement>("api/admin/v1/settings/split-tests");
        Assert.Equal(2, listed.GetProperty("Overrides").GetArrayLength());
        Assert.Equal(SplitTests.Catalog.Count, listed.GetProperty("Catalog").GetArrayLength());

        using var cleared = await Save(panel);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        body = await Initialize(api);
        Assert.Empty(body.GetProperty("feature_gates").EnumerateObject());
        Assert.Empty(body.GetProperty("dynamic_configs").EnumerateObject());
    }

    [Fact]
    public async Task Only_admins_can_see_or_change_them()
    {
        using var api = Client("api");
        var player = await GameClientSessionFactory.CreateAsync(api, _factory.ApexDomain);
        using var panel = Client("admin", player);

        using var read = await panel.GetAsync("api/admin/v1/settings/split-tests");
        using var write = await Save(panel, Set("photo_roll_gate", "", true));
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
    }

    [Fact]
    public async Task The_event_log_is_accepted_so_the_sdk_does_not_resend_it()
    {
        using var api = Client("api");
        using var response = await api.PostAsJsonAsync("statsig/v1/rgstr", new { events = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private HttpClient Client(string host, GameClientSession? session = null)
    {
        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        client.BaseAddress = new Uri($"http://{host}.{_factory.ApexDomain}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        if (session is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return client;
    }

    // As the SDK sends it: no session, and Statsig's own headers.
    private static async Task<JsonElement> Initialize(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "statsig/v1/initialize")
        {
            Content = JsonContent.Create(new { user = new { userID = "1" }, statsigMetadata = new { sdkType = "unity-client" } }),
        };
        request.Headers.Add("STATSIG-API-KEY", "client-dorknet");
        request.Headers.Add("STATSIG-CLIENT-TIME", "1679400000000");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Task<HttpResponseMessage> Save(HttpClient panel, params SplitTestOverride[] overrides)
        => panel.PostAsJsonAsync("api/admin/v1/settings/split-tests",
            new { overrides = overrides.Select(o => new { test = o.Test, parameter = o.Parameter, value = o.Value }) });
}
