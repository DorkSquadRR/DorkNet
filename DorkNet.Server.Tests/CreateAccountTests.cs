using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using DorkNet.Server.Data;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DorkNet.Server.Tests;

/// <summary>
/// <c>grant_type=create_account</c> on <c>/connect/token</c>. The client sends
/// it by itself at a first start, to get this device's account, and when
/// "Create Account" is pressed on the title screen, to get another one.
/// </summary>
public sealed class CreateAccountTests : IClassFixture<DorkNetServerFactory>
{
    private readonly DorkNetServerFactory _factory;
    private readonly string _device = $"create-device-{Guid.NewGuid():N}";
    private readonly string _platformId = $"{Random.Shared.NextInt64(10_000_000_000, 99_999_999_999)}";

    public CreateAccountTests(DorkNetServerFactory factory) => _factory = factory;

    [Fact]
    public async Task A_new_player_never_gets_a_name_that_is_taken()
    {
        var asked = new List<string>();
        var name = await PlayerService.FreeUsernameAsync(n =>
        {
            asked.Add(n);
            return Task.FromResult(n.Length <= "Player_99999".Length); // all the short ones
        });
        Assert.True(asked.Count > 1);
        Assert.Equal(asked[^1], name);
        Assert.True(name.Length > "Player_99999".Length);
        Assert.True(RelationshipQueries.IsPlaceholderUsername(name));
    }

    [Fact]
    public async Task The_button_makes_another_account_when_logged_in()
    {
        using var client = Client();
        // "1" is what a headset without its own Meta app sends: nothing is
        // remembered for it, so only the login tells.
        var (first, token) = await CreateAsync(client, "1");
        var (again, _) = await CreateAsync(client, "1");
        Assert.Equal(first, again);

        var (second, _) = await CreateAsync(client, "1", token);
        Assert.NotEqual(first, second);

        // The next start gets the one that was used last.
        var (next, _) = await CreateAsync(client, "1");
        Assert.Equal(second, next);
    }

    [Fact]
    public async Task The_button_makes_another_account_when_accounts_are_remembered()
    {
        using var client = Client();
        var (first, _) = await CreateAsync(client, _platformId);
        var (second, _) = await CreateAsync(client, _platformId);
        Assert.NotEqual(first, second);

        var remembered = await client.GetStringAsync($"/cachedlogin/forplatformid/0/{_platformId}");
        using var list = JsonDocument.Parse(remembered);
        var ids = list.RootElement.EnumerateArray().Select(a => a.GetProperty("accountId").GetInt64()).ToList();
        Assert.Contains(first, ids);
        Assert.Contains(second, ids);
    }

    [Fact]
    public async Task Disabled_signups_refuse_the_button_with_a_text_the_client_shows()
    {
        using var client = Client();
        var (first, token) = await CreateAsync(client, "1");
        await SignupsDisabledAsync(true);
        try
        {
            using var refused = await SendAsync(client, "1", token);
            await AssertRefusedAsync(refused);

            // Coming back to an account that exists still works.
            var (again, _) = await CreateAsync(client, "1");
            Assert.Equal(first, again);

            await using var scope = _factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            Assert.Equal(1, await db.Players.CountAsync(p => p.DeviceId == _device));
            Assert.True(await db.PendingDevices.AnyAsync(d => d.DeviceId == _device));
        }
        finally { await SignupsDisabledAsync(false); }
    }

    [Fact]
    public async Task Disabled_signups_refuse_a_new_device()
    {
        using var client = Client();
        await SignupsDisabledAsync(true);
        try
        {
            using var refused = await SendAsync(client, "1");
            await AssertRefusedAsync(refused);
        }
        finally { await SignupsDisabledAsync(false); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_wrong_name_or_password_uses_the_word_the_client_knows(bool nameExists)
    {
        using var client = Client();
        var name = "NobodyWithThisName";
        if (nameExists)
        {
            var (id, _) = await CreateAsync(client, "1");
            await using var scope = _factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            var player = await db.Players.FirstAsync(p => p.Id == id);
            player.PasswordHash = BCrypt.Net.BCrypt.HashPassword("the right one", 4);
            await db.SaveChangesAsync();
            name = player.Username;
        }

        using var response = await client.PostAsync("/connect/token", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = "password", ["username"] = name, ["password"] = "a wrong one",
                ["device_id"] = _device, ["platform"] = "0", ["platform_id"] = _platformId,
            }));
        // Above 400 the client does not read the reason.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("invalid_grant", json.RootElement.GetProperty("error").GetString());
        Assert.Equal("invalid_username_or_password", json.RootElement.GetProperty("error_description").GetString());
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("invalid_grant", json.RootElement.GetProperty("error").GetString());
        // The client cuts this prefix off and shows the rest.
        var text = json.RootElement.GetProperty("error_description").GetString()!;
        Assert.StartsWith("account creation blocked: ", text);
        Assert.Contains("disabled", text["account creation blocked: ".Length..]);
    }

    private async Task SignupsDisabledAsync(bool disabled)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ServerSettingsService>().SetSignupsDisabledAsync(disabled);
    }

    /// <summary>The client refreshes its login in a loop while the token and
    /// <c>account/me</c> disagree about the account being a junior one.</summary>
    [Fact]
    public async Task The_login_says_junior_when_the_account_is_one()
    {
        using var client = Client();
        var (id, before) = await CreateAsync(client, "1");
        Assert.DoesNotContain("junior", Roles(before));

        await using (var scope = _factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<DorkNetDbContext>().Players
                .Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsJunior, true));

        var (_, after) = await CreateAsync(client, "1");
        Assert.Contains("junior", Roles(after));
        Assert.DoesNotContain("developer", Roles(after));
    }

    [Fact]
    public async Task Without_remember_password_the_account_opens_only_with_it()
    {
        using var client = Client();
        var (id, token) = await CreateAsync(client, _platformId);
        string name;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            name = (await db.Players.SingleAsync(p => p.Id == id)).Username;
        }
        using (var set = new HttpRequestMessage(HttpMethod.Post, "/account/me/createpassword")
               { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["newPassword"] = "a-password" }) })
        {
            set.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            (await client.SendAsync(set)).EnsureSuccessStatusCode();
        }

        Task<HttpResponseMessage> PasswordAsync(bool require) => LoginAsync(client, new()
        {
            ["grant_type"] = "password", ["username"] = name, ["password"] = "a-password",
            ["require_password"] = require ? "True" : "False",
        });
        Task<HttpResponseMessage> RememberedAsync() => LoginAsync(client, new()
        {
            ["grant_type"] = "cached_login", ["account_id"] = $"{id}",
        });
        async Task<bool> ListSaysPasswordAsync()
        {
            using var list = JsonDocument.Parse(
                await client.GetStringAsync($"/cachedlogin/forplatformid/0/{_platformId}"));
            return list.RootElement.EnumerateArray().Single(a => a.GetProperty("accountId").GetInt64() == id)
                .GetProperty("requirePassword").GetBoolean();
        }

        Assert.False(await ListSaysPasswordAsync());
        Assert.Equal(HttpStatusCode.OK, (await RememberedAsync()).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await PasswordAsync(require: true)).StatusCode);
        Assert.True(await ListSaysPasswordAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await RememberedAsync()).StatusCode);
        // Nor by asking for "the account of this device".
        var (other, _) = await CreateAsync(client, "1");
        Assert.NotEqual(id, other);

        Assert.Equal(HttpStatusCode.OK, (await PasswordAsync(require: false)).StatusCode);
        Assert.False(await ListSaysPasswordAsync());
        Assert.Equal(HttpStatusCode.OK, (await RememberedAsync()).StatusCode);
    }

    private Task<HttpResponseMessage> LoginAsync(HttpClient client, Dictionary<string, string> form)
    {
        form["client_id"] = "recroom";
        form["platform"] = "0";
        form["platform_id"] = _platformId;
        form["device_id"] = _device;
        return client.PostAsync("/connect/token", new FormUrlEncodedContent(form));
    }

    private static string[] Roles(string token) =>
        new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(token).Claims
            .Where(c => c.Type == "role").Select(c => c.Value).ToArray();

    private async Task<HttpResponseMessage> SendAsync(HttpClient client, string platformId, string? token = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/connect/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "create_account",
                ["client_id"] = "recroom",
                ["platform"] = "0",
                ["platform_id"] = platformId,
                ["device_id"] = _device,
            }),
        };
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private async Task<(long Id, string Token)> CreateAsync(HttpClient client, string platformId, string? token = null)
    {
        using var response = await SendAsync(client, platformId, token);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}");
        using var json = JsonDocument.Parse(body);
        var access = json.RootElement.GetProperty("access_token").GetString()!;
        await using var scope = _factory.Services.CreateAsyncScope();
        return (scope.ServiceProvider.GetRequiredService<AuthService>().ValidateToken(access)!.Value, access);
    }

    private HttpClient Client()
    {
        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        client.BaseAddress = new Uri($"http://auth.{_factory.ApexDomain}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        client.DefaultRequestHeaders.UserAgent.ParseAdd("RecRoom/2023.03.21");
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-DorkNet-Version", "march_2023_03_21");
        return client;
    }
}
