using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DorkNet.Server.Tests;

/// <summary>Which accounts open without a password on the title screen
/// (<c>grant_type=cached_login</c>), and how they are forgotten again.</summary>
public sealed class RememberedAccounts2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    private readonly string _device = $"remembered-{Guid.NewGuid():N}";
    private readonly string _platformId = $"{Random.Shared.NextInt64(10_000_000_000, 99_999_999_999)}";

    /// <summary>Account numbers are public, so a remembered account must not
    /// open for whoever names one.</summary>
    [Fact]
    public async Task A_remembered_account_opens_only_where_it_was_used()
    {
        using var client = Client();
        var (id, _) = await CreateAsync(client, _platformId);
        Assert.Equal(HttpStatusCode.OK, (await RememberedAsync(client, id, _platformId, _device)).StatusCode);

        foreach (var platformId in new[] { "", "0", "1", "76561190000000000" })
        {
            using var refused = await RememberedAsync(client, id, platformId, "another-device");
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            using var json = JsonDocument.Parse(await refused.Content.ReadAsStringAsync());
            Assert.Equal("invalid_grant", json.RootElement.GetProperty("error").GetString());
            using var old = await client.PostAsync($"/api/platformlogin/cached/{id}", new FormUrlEncodedContent(
                new Dictionary<string, string> { ["platformId"] = platformId, ["deviceId"] = "another-device" }));
            Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        }

        // A new device with the same platform account, while there is no
        // password to ask for. Once there is one, that device asks for it too.
        Assert.Equal(HttpStatusCode.OK, (await RememberedAsync(client, id, _platformId, "second-device")).StatusCode);
        await ChangeAsync(id, p => p.PasswordHash = BCrypt.Net.BCrypt.HashPassword("a-password", 4));
        Assert.Equal(HttpStatusCode.BadRequest, (await RememberedAsync(client, id, _platformId, "second-device")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RememberedAsync(client, id, "1", _device)).StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_platform_id_alone_does_not_open_a_staff_account(bool admin)
    {
        using var client = Client();
        var (id, _) = await CreateAsync(client, _platformId);
        await ChangeAsync(id, p => { p.IsAdmin = admin; p.IsDeveloper = !admin; });
        Assert.Equal(HttpStatusCode.BadRequest, (await RememberedAsync(client, id, _platformId, "another-device")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RememberedAsync(client, id, _platformId, _device)).StatusCode);
    }

    [Fact]
    public async Task Nobody_else_is_told_a_platform_id_that_opens_the_account()
    {
        using var client = Client();
        var (id, token) = await CreateAsync(client, _platformId);
        using var other = await TestPlayer.SignInAsync(factory);
        Assert.Equal($"\"{_platformId}\"", await GetAsync(client, token, $"/platformid/{id}"));
        Assert.Equal("", (await other.GetAsync("accounts", $"platformid/{id}")).Body.GetString());

        await ChangeAsync(id, p => p.PasswordHash = "set");
        Assert.Equal(_platformId, (await other.GetAsync("accounts", $"platformid/{id}")).Body.GetString());
    }

    [Fact]
    public async Task Unlinking_forgets_the_account_unless_it_would_be_lost()
    {
        using var client = Client();
        var (id, token) = await CreateAsync(client, _platformId);
        Assert.Equal("false", await UnlinkAsync(client, token));
        Assert.Equal(HttpStatusCode.OK, (await RememberedAsync(client, id, _platformId, _device)).StatusCode);

        var name = await ChangeAsync(id, p => p.PasswordHash = BCrypt.Net.BCrypt.HashPassword("a-password", 4));
        Assert.Equal("true", await UnlinkAsync(client, token));
        Assert.Equal("[]", await client.GetStringAsync($"/cachedlogin/forplatformid/0/{_platformId}"));
        Assert.Equal(HttpStatusCode.BadRequest, (await RememberedAsync(client, id, _platformId, _device)).StatusCode);

        // The next start makes a new account; with the password the old one is
        // this device's account again.
        Assert.NotEqual(id, (await CreateAsync(client, "1")).Id);
        using (var back = await PasswordAsync(client, name))
            Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        var (again, _) = await CreateAsync(client, "1");
        Assert.Equal(id, again);
    }

    [Fact]
    public async Task Nobody_else_can_make_the_server_forget_an_account()
    {
        using var client = Client();
        var (id, _) = await CreateAsync(client, _platformId);
        await ChangeAsync(id, p => p.PasswordHash = "set");
        using var other = await TestPlayer.SignInAsync(factory);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.DeleteAsync($"/api/platformlogin/cached?accountId={id}")).StatusCode);
        Assert.Equal(403, (await other.FormAsync(HttpMethod.Delete, "api", $"api/platformlogin/cached?accountId={id}")).Status);
        Assert.Equal(HttpStatusCode.OK, (await RememberedAsync(client, id, _platformId, _device)).StatusCode);
    }

    /// <summary>A headset without its own Meta app has no remembered accounts:
    /// its device id alone says which account it gets.</summary>
    [Fact]
    public async Task A_second_device_gets_the_account_it_logged_in_to()
    {
        using var client = Client();
        var (id, _) = await CreateAsync(client, _platformId, _device + "-first");
        var name = await ChangeAsync(id, p => p.PasswordHash = BCrypt.Net.BCrypt.HashPassword("a-password", 4));
        var (owner, _) = await CreateAsync(client, "1");
        Assert.NotEqual(id, owner);
        Assert.Equal(HttpStatusCode.OK, (await PasswordAsync(client, name)).StatusCode);
        Assert.Equal(id, (await CreateAsync(client, "1")).Id);

        // The owner plays elsewhere meanwhile: that says nothing about this device.
        await ChangeAsync(owner, p => p.LastSeenAt = DateTime.UtcNow.AddMinutes(5));
        Assert.Equal(id, (await CreateAsync(client, "1")).Id);
    }

    /// <summary>Two PCs with their own Steam accounts: each keeps listing the
    /// account, also after it was played on the other.</summary>
    [Fact]
    public async Task An_account_played_on_two_devices_stays_listed_on_both()
    {
        using var client = Client();
        var firstPlatformId = _platformId + "7";
        var (id, token) = await CreateAsync(client, firstPlatformId, _device + "-first");
        var name = await ChangeAsync(id, p => p.PasswordHash = BCrypt.Net.BCrypt.HashPassword("a-password", 4));
        Assert.DoesNotContain($":{id},", await ListedAsync(client, _platformId));
        Assert.Equal(HttpStatusCode.OK, (await PasswordAsync(client, name)).StatusCode);

        Assert.Contains($":{id},", await ListedAsync(client, _platformId));
        Assert.Contains($":{id},", await ListedAsync(client, firstPlatformId));
        Assert.Equal(HttpStatusCode.OK, (await RememberedAsync(client, id, firstPlatformId, _device + "-first")).StatusCode);
        Assert.Contains($":{id},", await ListedAsync(client, _platformId));

        // The platform gives one of them a new id.
        using (var move = new HttpRequestMessage(HttpMethod.Post, "/cachedlogin/migrate"))
        {
            move.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            move.Content = new FormUrlEncodedContent(new Dictionary<string, string>
                { ["legacyPlatformId"] = _platformId, ["newPlatformId"] = _platformId + "9" });
            (await client.SendAsync(move)).EnsureSuccessStatusCode();
        }
        Assert.Equal("[]", await ListedAsync(client, _platformId));
        Assert.Contains($":{id},", await ListedAsync(client, _platformId + "9"));

        Assert.Equal("true", await UnlinkAsync(client, token));
        Assert.Equal("[]", await ListedAsync(client, firstPlatformId));
        Assert.Equal("[]", await ListedAsync(client, _platformId + "9"));
    }

    private static Task<string> ListedAsync(HttpClient client, string platformId) =>
        client.GetStringAsync($"/cachedlogin/forplatformid/0/{platformId}");

    private static Task<HttpResponseMessage> RememberedAsync(HttpClient client, long id, string platformId, string device) =>
        client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "cached_login", ["account_id"] = $"{id}", ["client_id"] = "recroom",
            ["platform"] = "0", ["platform_id"] = platformId, ["device_id"] = device,
        }));

    [Fact]
    public async Task Accounts_from_before_get_their_own_device_recorded_once()
    {
        using var client = Client();
        var (id, _) = await CreateAsync(client, "1");
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        var players = scope.ServiceProvider.GetRequiredService<PlayerService>();
        await db.PlayerDevices.Where(d => d.PlayerId == id).ExecuteDeleteAsync();

        await players.BackfillCreationDevicesAsync();
        await players.BackfillCreationDevicesAsync();

        Assert.Equal(_device, (await db.PlayerDevices.SingleAsync(d => d.PlayerId == id)).DeviceId);
    }

    private async Task<string> ChangeAsync(long id, Action<PlayerEntity> change)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        var player = await db.Players.SingleAsync(p => p.Id == id);
        change(player);
        await db.SaveChangesAsync();
        return player.Username;
    }

    private static Task<string> UnlinkAsync(HttpClient client, string token) =>
        SendAsync(client, token, HttpMethod.Delete, "/cachedlogin/current");

    private static Task<string> GetAsync(HttpClient client, string token, string path) =>
        SendAsync(client, token, HttpMethod.Get, path);

    private static async Task<string> SendAsync(HttpClient client, string token, HttpMethod method, string path)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    private Task<HttpResponseMessage> PasswordAsync(HttpClient client, string name) =>
        client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "password", ["username"] = name, ["password"] = "a-password", ["client_id"] = "recroom",
            ["platform"] = "0", ["platform_id"] = _platformId, ["device_id"] = _device,
        }));

    /// <summary>What a device sends at its first start: it gets its account.</summary>
    private async Task<(long Id, string Token)> CreateAsync(HttpClient client, string platformId, string? device = null)
    {
        using var response = await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "create_account", ["client_id"] = "recroom",
            ["platform"] = "0", ["platform_id"] = platformId, ["device_id"] = device ?? _device,
        }));
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var token = json.RootElement.GetProperty("access_token").GetString()!;
        await using var scope = factory.Services.CreateAsyncScope();
        return (scope.ServiceProvider.GetRequiredService<AuthService>().ValidateToken(token)!.Value, token);
    }

    /// <summary>A device id is logged as the client sent it, so it must not be
    /// able to start a fake log line or flood the log.</summary>
    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("plain-device-42", "plain-device-42")]
    [InlineData("dev\r\n[auth] admin signed in", "dev__[auth] admin signed in")]
    [InlineData("tab\there\u0000", "tab_here_")]
    public void Logged_device_ids_cannot_forge_log_lines(string? sent, string logged) =>
        Assert.Equal(logged, DorkNet.Server.Controllers.Auth.AuthController.ForLog(sent));

    [Fact]
    public void Logged_device_ids_are_capped()
    {
        var logged = DorkNet.Server.Controllers.Auth.AuthController.ForLog(new string('a', 5000));
        Assert.Equal(128, logged.Length);
        Assert.EndsWith("…", logged);
        var exact = new string('b', 128);
        Assert.Equal(exact, DorkNet.Server.Controllers.Auth.AuthController.ForLog(exact));
    }

    private HttpClient Client()
    {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        client.BaseAddress = new Uri($"http://auth.{factory.ApexDomain}");
        return client;
    }
}
