using System.Text.Json;
using DorkNet.Server.Controllers.Match;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DorkNet.Server.Tests;

/// <summary>What the game's own ban and warning screens need, and what a
/// banned player can still do.</summary>
public sealed class BansAndWarnings2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    private const string Details = "api/PlayerReporting/v1/moderationBlockDetails";

    private async Task<TestPlayer> ModeratorAsync()
    {
        var moderator = await TestPlayer.SignInAsync(factory);
        await factory.DbAsync(db => db.Players.Where(p => p.Id == moderator.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsAdmin, true)));
        return moderator;
    }

    private static Task<(int Status, JsonElement Body)> BanAsync(TestPlayer moderator, TestPlayer player, DateTime? until = null) =>
        moderator.FormAsync(HttpMethod.Post, "api", "api/PlayersBanned/v2/ban", ("PlayerId", player.Id), ("Reason", 3),
            ("DisplayReason", "Cheating"),
            ("BannedUntil", until?.ToString("MM/dd/yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public async Task A_banned_player_is_told_why_and_for_how_long()
    {
        using var moderator = await ModeratorAsync();
        using var player = await TestPlayer.SignInAsync(factory);
        Assert.Equal(0, (await player.GetAsync("api", Details)).Body.GetProperty("Duration").GetInt32());

        await BanAsync(moderator, player, DateTime.UtcNow.AddDays(2));
        var ban = (await player.GetAsync("api", Details)).Body;
        Assert.True(ban.GetProperty("IsBan").GetBoolean());
        Assert.False(ban.GetProperty("IsWarning").GetBoolean());
        Assert.Equal("Cheating", ban.GetProperty("Message").GetString());
        Assert.Equal(3, ban.GetProperty("ReportCategory").GetInt32());
        Assert.InRange(ban.GetProperty("Duration").GetInt32(), 2 * 86400 - 120, 2 * 86400);
        Assert.InRange(ban.GetProperty("TimeoutStartedAt").GetDateTime(), DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow);

        await BanAsync(moderator, player);
        Assert.Equal(int.MaxValue, (await player.GetAsync("api", Details)).Body.GetProperty("Duration").GetInt32());
    }

    [Fact]
    public async Task A_banned_player_gets_into_their_dorm_and_nowhere_else()
    {
        using var moderator = await ModeratorAsync();
        using var player = await TestPlayer.SignInAsync(factory);
        await BanAsync(moderator, player);

        Assert.Equal(200, (await player.FormAsync(HttpMethod.Post, "match", "player/login")).Status);
        Assert.Equal(200, (await player.FormAsync(HttpMethod.Post, "match", "matchmake/dorm")).Status);
        Assert.Equal(200, (await player.GetAsync("accounts", "account/me")).Status);

        Assert.Equal(403, (await player.FormAsync(HttpMethod.Post, "match", "matchmake/room/100")).Status);
        Assert.Equal(403, (await player.GetAsync("match", "matchmake/room/100")).Status);
        Assert.Equal(403, (await player.FormAsync(HttpMethod.Post, "match", $"goto/player/{moderator.Id}")).Status);
        Assert.Equal(403, (await player.FormAsync(HttpMethod.Put, "accounts", "account/me/displayname", ("displayName", "Free"))).Status);
        Assert.Equal(403, (await player.FormAsync(HttpMethod.Post, "api", "api/messages/v2/send",
            ("ToPlayerId", moderator.Id), ("Type", 30), ("Data", "hi"))).Status);

        // The game asks for these with GET, but they change something.
        foreach (var path in new[]
        {
            $"api/relationships/v2/sendfriendrequest?id={moderator.Id}", $"api/relationships/v2/addfriend?id={moderator.Id}",
            "api/relationships/v1/addfriendwithcode?code=ABC", "api/inventions/v3/publish?inventionId=1",
            "api/storefronts/v2/buyInvention?inventionId=1", "api/roomCurrencies/v2/purchase?id=1",
        })
            Assert.Equal(403, (await player.GetAsync("api", path)).Status);
        Assert.Equal(200, (await player.GetAsync("api", "api/relationships/v2/get")).Status);
    }

    [Fact]
    public async Task A_ban_takes_the_player_out_of_the_room_even_if_the_game_stays_connected()
    {
        using var moderator = await ModeratorAsync();
        using var player = await TestPlayer.SignInAsync(factory);
        await player.FormAsync(HttpMethod.Post, "match", "player/login");
        Assert.Equal(200, (await player.FormAsync(HttpMethod.Post, "match", "matchmake/dorm")).Status);
        var dorm = await HereAsync();
        var elsewhere = await factory.DbAsync(db => db.Rooms.Where(r => !r.IsDormRoom).Select(r => r.Id).FirstAsync());
        factory.Services.GetRequiredService<JoinTimeoutService>().Cancel(player.Id, "test");
        factory.Services.GetRequiredService<PlayerPresenceService>().SetRoom(player.Id,
            new RoomInstanceDto { RoomId = elsewhere, RoomInstanceId = 4711, Name = "Elsewhere" });
        Assert.Equal(elsewhere, await HereAsync());

        await BanAsync(moderator, player);
        Assert.Equal(dorm, await HereAsync());
        Assert.Equal(dorm, await HereAsync());

        async Task<long> HereAsync() => TestHelpers.Prop(TestHelpers.Prop((await player.FormAsync(
            HttpMethod.Post, "match", "player/heartbeat", ("LoginLock", ""))).Body, "roomInstance"), "roomId").GetInt64();
    }

    [Fact]
    public async Task Somebody_blocked_on_Steam_is_ignored_as_soon_as_they_sign_in()
    {
        var (server, hub) = CapturingHubContext.Attach(factory);
        using var _ = server;
        using var blocker = await TestPlayer.SignInAsync(server, factory.ApexDomain);
        using var blocked = await TestPlayer.SignInAsync(server, factory.ApexDomain);
        var them = await factory.DbAsync(db => db.Players.Where(p => p.Id == blocked.Id)
            .Select(p => new { p.LastPlatform, p.LastPlatformId, p.DeviceId }).SingleAsync());
        await factory.AddAsync(new PlatformIgnoreEntity { PlayerId = blocker.Id, Platform = them.LastPlatform, PlatformUserId = them.LastPlatformId! });

        for (var i = 0; i < 2; i++)
            Assert.Equal(200, (await blocked.FormAsync(HttpMethod.Post, "auth", "connect/token",
                ("grant_type", "cached_login"), ("account_id", blocked.Id), ("device_id", them.DeviceId))).Status);
        Assert.True(await factory.DbAsync(db => db.Relationships.Where(r => r.RequesterId == blocker.Id && r.TargetId == blocked.Id)
            .Select(r => r.Ignored).SingleAsync()));
        Assert.Single(hub.To(CapturingHubContext.PlayerGroup(blocker.Id), "50"));
    }

    [Fact]
    public async Task A_warning_stays_until_the_player_confirms_it_and_hides_the_note()
    {
        using var moderator = await ModeratorAsync();
        using var player = await TestPlayer.SignInAsync(factory);
        foreach (var reason in new[] { "Be nice", "Really" })
            Assert.True((await moderator.FormAsync(HttpMethod.Post, "api", "api/playerwarnings", ("WarnedPlayerId", player.Id),
                ("ReportCategory", 2), ("DisplayReason", reason), ("ModeratorNote", "third time"))).Body.GetProperty("success").GetBoolean());
        Assert.False((await player.FormAsync(HttpMethod.Post, "api", "api/playerwarnings", ("WarnedPlayerId", moderator.Id),
            ("DisplayReason", "You too"))).Body.GetProperty("success").GetBoolean());

        foreach (var reason in new[] { "Be nice", "Really" })
        {
            var warning = (await player.GetAsync("api", Details)).Body;
            Assert.True(warning.GetProperty("IsWarning").GetBoolean());
            Assert.True(warning.GetProperty("Duration").GetInt32() > 0);
            Assert.Equal(reason, warning.GetProperty("Message").GetString());
            await player.FormAsync(HttpMethod.Post, "api", "api/playerwarnings/acknowledge");
        }
        Assert.Equal(0, (await player.GetAsync("api", Details)).Body.GetProperty("Duration").GetInt32());

        Assert.DoesNotContain("third time", (await player.GetAsync("api", "api/playerwarnings")).Body.GetRawText());
        Assert.DoesNotContain("third time", (await player.GetAsync("playersettings", "playersettings")).Body.GetRawText());
    }

    [Fact]
    public async Task Warnings_leave_the_players_own_settings()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        await factory.AddAsync(
            new PlayerSettingEntity { PlayerId = player.Id, Key = "warning:1", Value = "Old one|2|2026-01-02T03:04:05.0000000Z|true" },
            new PlayerSettingEntity { PlayerId = player.Id, Key = "warning:2", Value = "New one|2|2026-02-02T03:04:05.0000000Z|false" },
            new PlayerSettingEntity { PlayerId = player.Id, Key = "password_recovery_code", Value = "123456|x" },
            new PlayerSettingEntity { PlayerId = player.Id, Key = "warning:3", Value = new string('x', 999) + "\U0001F600 and more" });
        await factory.DbAsync(async db => { await ModerationBlocks.MoveSettingsAsync(db); return 0; });

        Assert.Equal("New one", (await player.GetAsync("api", Details)).Body.GetProperty("Message").GetString());
        // Postgres takes neither more than 1000 characters nor half an emoji.
        Assert.True(await factory.DbAsync(db => db.PlayerWarnings.AnyAsync(w => w.PlayerId == player.Id && w.DisplayReason == new string('x', 999))));
        Assert.False(await factory.DbAsync(db => db.PlayerSettings.AnyAsync(s => s.PlayerId == player.Id
            && (s.Key.StartsWith("warning:") || s.Key == "password_recovery_code"))));
    }

    [Fact]
    public async Task A_ban_can_be_appealed_on_the_website_once_at_a_time()
    {
        using var moderator = await ModeratorAsync();
        using var player = await TestPlayer.SignInAsync(factory);
        Assert.False((await player.GetAsync("api", "api/banappeal/generateCode")).Body.GetProperty("success").GetBoolean());
        await BanAsync(moderator, player);

        // The board shows the address and its one parameter apart.
        async Task<string> CodeAsync()
        {
            var address = new Uri((await player.GetAsync("api", "api/banappeal/generateCode")).Body.GetProperty("Value").GetString()!);
            Assert.Equal("/ban-appeal", address.AbsolutePath);
            Assert.StartsWith("?code=", address.Query);
            Assert.DoesNotContain("&", address.Query);
            return address.Query["?code=".Length..];
        }
        async Task<string?> SendAsync(string code, string text)
        {
            var (status, body) = await player.JsonAsync(HttpMethod.Post, "www", "api/site/v1/ban-appeal", new { Code = code, Message = text });
            return status == 200 ? null : body.GetProperty("error").GetString();
        }

        var code = await CodeAsync();
        Assert.Equal(code, await CodeAsync());
        Assert.Equal("invalid_code", await SendAsync("NOPE", "Sorry"));
        Assert.Equal("missing_message", await SendAsync(code, " "));
        Assert.Null(await SendAsync(code.ToLowerInvariant(), "Sorry, never again"));
        Assert.Equal("invalid_code", await SendAsync(code, "Sorry"));
        Assert.Equal("already_sent", await SendAsync(await CodeAsync(), "Sorry"));

        var report = await factory.DbAsync(db => db.Reports.SingleAsync(r => r.TargetPlayerId == player.Id));
        Assert.Contains("Sorry, never again", report.Message);
    }

    [Fact]
    public async Task Forgot_password_does_not_tell_which_accounts_exist()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var name = await factory.DbAsync(db => db.Players.Where(p => p.Id == player.Id).Select(p => p.Username).SingleAsync());
        async Task<string> AskAsync(string who) => (await player.FormAsync(
            HttpMethod.Post, "auth", "account/recoverpassword", ("email", who))).Body.GetRawText();
        Assert.Equal(await AskAsync("nobody at all"), await AskAsync(name));
        Assert.False(await factory.DbAsync(db => db.PlayerSettings.AnyAsync(s => s.PlayerId == player.Id && s.Key == "password_recovery_code")));
    }
}
