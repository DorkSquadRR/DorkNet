using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;
using DorkNet.Server.Data;
using DorkNet.Server.Services.Plex;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DorkNet.Server.Tests;

/// <summary>Signing in to Plex on the admin panel: the account, its server,
/// the libraries, and the user whose history gets what rooms watch.</summary>
public sealed partial class PlexTests
{
    [Fact]
    public async Task An_admin_signs_in_and_players_get_the_library()
    {
        using var tv = new FakeTv();
        using var factory = new DorkNetServerFactory();
        using var app = tv.Host(factory);
        var (admin, player) = (await AdminAsync(app, factory, tv, admin: true), await AdminAsync(app, factory, tv, admin: false));
        await Allow(app.Services, player.Id, admin: false, plex: true);
        Task<HttpResponseMessage> Library() => player.Client.GetAsync($"http://api.{factory.ApexDomain}/api/plex/v1/libraries");

        Assert.Equal(HttpStatusCode.Forbidden, (await player.Send(HttpMethod.Get, "")).StatusCode);
        Assert.Equal("none", (await admin.Json(HttpMethod.Get, "")).GetProperty("Source").GetString());
        await admin.Fails("not-signed-in", HttpMethod.Get, "servers");
        await admin.Fails("not-signed-in", HttpMethod.Get, "libraries");
        Assert.Equal(HttpStatusCode.NotFound, (await Library()).StatusCode);

        var begun = await admin.Json(HttpMethod.Post, "sign-in");
        Assert.StartsWith("https://app.plex.tv/auth#?clientID=dorknet-", begun.GetProperty("Url").GetString());
        Assert.Contains("&code=code-1&", begun.GetProperty("Url").GetString());
        var id = begun.GetProperty("Id").GetString();
        async Task<string?> Check(Admin by, string? which) =>
            (await by.Json(HttpMethod.Post, "sign-in/check", new { Id = which })).GetProperty("State").GetString();
        Assert.Equal("waiting", await Check(admin, id));
        tv.Claimed = true;
        Assert.Equal("expired", await Check(admin, "made up"));
        var other = await AdminAsync(app, factory, tv, admin: true);
        Assert.Equal("expired", await Check(other, id)); // began by someone else
        Assert.Equal("done", await Check(admin, id));
        Assert.Equal("done", await Check(admin, id));

        var view = await admin.Json(HttpMethod.Get, "");
        Assert.Equal(("account", "Host", FakeTv.Main, "Living Room"), (view.GetProperty("Source").GetString(),
            view.GetProperty("Account").GetProperty("Name").GetString(), view.GetProperty("Server").GetProperty("Id").GetString(),
            view.GetProperty("Server").GetProperty("Name").GetString()));
        Assert.Equal(JsonValueKind.Null, view.GetProperty("Server").GetProperty("Error").ValueKind);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("Watcher").ValueKind);

        // All of them, then one of them, then none.
        var libraries = await admin.Json(HttpMethod.Get, "libraries");
        Assert.True(libraries.GetProperty("All").GetBoolean());
        Assert.Equal(["1 Films movie True", "9 Home Videos movie True"], libraries.GetProperty("Items").EnumerateArray()
            .Select(l => $"{l.GetProperty("Id").GetString()} {l.GetProperty("Title").GetString()} {l.GetProperty("Type").GetString()} {l.GetProperty("Shared").GetBoolean()}"));
        Assert.Equal(2, (await (await Library()).Content.ReadFromJsonAsync<JsonElement>()).GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Send(HttpMethod.Put, "libraries", new { Ids = new[] { "1", "77" }, Server = libraries.GetProperty("Server").GetString() })).StatusCode);
        Assert.Equal("Films", Assert.Single((await (await Library()).Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()).GetProperty("Title").GetString());
        await admin.Fails("none-selected", HttpMethod.Put, "libraries", new { Ids = Array.Empty<string>() });
        // Read before another admin changed the server: the same ids, other libraries.
        await admin.Fails("server-changed", HttpMethod.Put, "libraries", new { Ids = new[] { "9" }, Server = "srv-other" });
        libraries = await admin.Json(HttpMethod.Get, "libraries");
        Assert.False(libraries.GetProperty("All").GetBoolean());
        Assert.Equal([true, false], libraries.GetProperty("Items").EnumerateArray().Select(l => l.GetProperty("Shared").GetBoolean()));

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            var row = await db.PlexAccount.AsNoTracking().SingleAsync();
            Assert.All(new[] { row.AccountToken, row.ServerToken! }, stored => Assert.DoesNotContain("token", stored));
            // The same sign-in as another replica finds it.
            var replica = ActivatorUtilities.CreateInstance<PlexConnections>(app.Services);
            Assert.Null(replica.Current);
            await replica.ReloadAsync(default);
            Assert.Equal((FakeTv.Main, FakePlex.Token), (replica.Current!.Library, replica.Current.Token));
        }

        Assert.Equal(HttpStatusCode.NoContent, (await admin.Send(HttpMethod.Delete, "")).StatusCode);
        Assert.Equal("none", (await admin.Json(HttpMethod.Get, "")).GetProperty("Source").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await Library()).StatusCode);
        Assert.Contains("DELETE /api/v2/users/signout", tv.Requests);
        Assert.Equal("expired", await Check(admin, id)); // that token is no good now

        using var after = app.Services.CreateScope();
        Assert.Equal(["plex_sign_in: Host", "plex_libraries: Films", "plex_sign_out: Host"],
            (await after.ServiceProvider.GetRequiredService<DorkNetDbContext>().AdminActions.AsNoTracking()
                .Where(a => a.Action.StartsWith("plex_")).OrderBy(a => a.Id).ToListAsync()).Select(a => $"{a.Action}: {a.Reason}"));
    }

    [Fact]
    public async Task The_watcher_can_be_anyone_in_the_home_with_their_PIN()
    {
        using var tv = new FakeTv { Claimed = true };
        using var factory = new DorkNetServerFactory();
        using var app = tv.Host(factory);
        var admin = await AdminAsync(app, factory, tv, admin: true);
        await admin.SignInAsync();

        Assert.Equal(["1 Host True", "2 Kid False", "3 Guest False"], (await admin.Json(HttpMethod.Get, "users")).EnumerateArray()
            .Select(u => $"{u.GetProperty("Id").GetString()} {u.GetProperty("Name").GetString()} {u.GetProperty("HasPin").GetBoolean()}"));
        await admin.Fails("pin-required", HttpMethod.Put, "watcher", new { User = "1" });
        await admin.Fails("pin-wrong", HttpMethod.Put, "watcher", new { User = "1", Pin = "0000" });
        await admin.Fails("pin-wrong", HttpMethod.Put, "watcher", new { User = "1", Pin = "1234&x=1" });
        await admin.Fails("no-access", HttpMethod.Put, "watcher", new { User = "3" });
        await admin.Fails("no-access", HttpMethod.Put, "watcher", new { User = "4" });
        Assert.Equal(JsonValueKind.Null, (await admin.Json(HttpMethod.Get, "")).GetProperty("Watcher").ValueKind);

        async Task<string?> Pick(object body) =>
            (await admin.Json(HttpMethod.Put, "watcher", body)).GetProperty("Watcher") is { ValueKind: JsonValueKind.Object } w ? w.GetProperty("Name").GetString() : null;
        Assert.Equal("Host", await Pick(new { User = "1", Pin = "1234" }));
        Assert.Equal("Kid", await Pick(new { User = "2" }));
        // Signing in again to the same account keeps it.
        tv.AccountToken = "account-token-2";
        await admin.SignInAsync();
        Assert.Equal("Kid", (await admin.Json(HttpMethod.Get, "")).GetProperty("Watcher").GetProperty("Name").GetString());
        Assert.Null(await Pick(new { User = (string?)null }));

        tv.HasHome = false;
        Assert.Equal("Host", Assert.Single((await admin.Json(HttpMethod.Get, "users")).EnumerateArray()).GetProperty("Name").GetString());
        Assert.Equal("Host", await Pick(new { User = "1" }));

        using var scope = app.Services.CreateScope();
        Assert.DoesNotContain(await scope.ServiceProvider.GetRequiredService<DorkNetDbContext>().AdminActions.AsNoTracking().ToListAsync(),
            a => a.Reason.Contains("1234"));
    }

    [Fact]
    public async Task A_change_from_before_another_one_is_refused()
    {
        using var tv = new FakeTv { Claimed = true };
        using var factory = new DorkNetServerFactory();
        using var app = tv.Host(factory);
        var admin = await AdminAsync(app, factory, tv, admin: true);
        await admin.SignInAsync();

        // Another admin picks another server while Plex is asked.
        void SwitchDuring(string path) => tv.Meanwhile = async asked =>
        {
            if (asked != path) return;
            tv.Meanwhile = null;
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            var row = await db.PlexAccount.SingleAsync();
            (row.ServerId, row.WatcherId, row.UpdatedAt) = (row.ServerId + "-other", null, row.UpdatedAt.AddSeconds(1));
            await db.SaveChangesAsync();
            await app.Services.GetRequiredService<PlexConnections>().ReloadAsync(default);
        };
        SwitchDuring("/api/home/users/2/switch");
        await admin.Fails("server-changed", HttpMethod.Put, "watcher", new { User = "2" });
        Assert.Equal(JsonValueKind.Null, (await admin.Json(HttpMethod.Get, "")).GetProperty("Watcher").ValueKind);

        await admin.Json(HttpMethod.Put, "server", new { Id = FakeTv.Main });
        await admin.Send(HttpMethod.Put, "libraries", new { Ids = (string[]?)null }); // drops what is cached
        SwitchDuring("/library/sections");
        await admin.Fails("server-changed", HttpMethod.Get, "libraries");
        Assert.Null(tv.Meanwhile);
    }

    [Fact]
    public async Task A_server_is_picked_at_an_address_that_answers_as_it()
    {
        using var tv = new FakeTv { Claimed = true, Servers = 2 };
        using var factory = new DorkNetServerFactory();
        using var app = tv.Host(factory);
        var admin = await AdminAsync(app, factory, tv, admin: true);
        await admin.SignInAsync();
        Assert.Equal(JsonValueKind.Null, (await admin.Json(HttpMethod.Get, "")).GetProperty("Server").ValueKind);
        Assert.Equal(["Living Room True", "A Friend's False"], (await admin.Json(HttpMethod.Get, "servers")).EnumerateArray()
            .Select(s => $"{s.GetProperty("Name").GetString()} {s.GetProperty("Owned").GetBoolean()}"));
        await admin.Fails("unreachable", HttpMethod.Put, "server", new { Id = "srv-friend" });
        await admin.Fails("no-access", HttpMethod.Put, "server", new { Id = "srv-unknown" });
        var picked = await admin.Json(HttpMethod.Put, "server", new { Id = FakeTv.Main });
        Assert.Equal(JsonValueKind.Null, picked.GetProperty("Server").GetProperty("Error").ValueKind);
        Assert.Equal("plex.internal", app.Services.GetRequiredService<PlexConnections>().Current!.BaseUri.Host);
        // The one that pretended to be it never got the token.
        Assert.DoesNotContain(tv.Requests, r => r.Contains("wrong.example") && !r.Contains("/identity"));

        // Only the relay is left, then the usual address is back.
        tv.Dead = "plex.internal";
        async Task FindAgain()
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PlexAccounts>().FindAgainAsync(default);
        }
        await admin.Send(HttpMethod.Put, "libraries", new { Ids = (string[]?)null }); // drops what is cached
        await FindAgain();
        Assert.Equal("relay.example", app.Services.GetRequiredService<PlexConnections>().Current!.BaseUri.Host);
        Assert.Contains("relay", (await admin.Json(HttpMethod.Get, "")).GetProperty("Server").GetProperty("Error").GetString());
        tv.Dead = null;
        await FindAgain();
        Assert.Equal("plex.internal", app.Services.GetRequiredService<PlexConnections>().Current!.BaseUri.Host);

        tv.Down = true;
        await admin.Fails("plex-unavailable", HttpMethod.Get, "servers", HttpStatusCode.BadGateway);
    }

    [Fact]
    public async Task A_sign_in_wins_over_the_environment_until_signed_out()
    {
        using var tv = new FakeTv { Claimed = true };
        using var factory = new DorkNetServerFactory();
        using var app = tv.Host(factory).WithWebHostBuilder(b =>
        {
            foreach (var (k, v) in FakePlex.Settings) b.UseSetting(k, v);
        });
        var admin = await AdminAsync(app, factory, tv, admin: true);
        var links = app.Services.GetRequiredService<PlexLinks>();
        async Task<string?> Source() => (await admin.Json(HttpMethod.Get, "")).GetProperty("Source").GetString();

        Assert.Equal("environment", await Source());
        Assert.True((await admin.Json(HttpMethod.Get, "libraries")).GetProperty("All").GetBoolean());
        await admin.Fails("not-signed-in", HttpMethod.Put, "libraries", new { Ids = new[] { "1" } });
        var old = links.Create(DirectMovie);

        await admin.SignInAsync();
        Assert.Equal("account", await Source());
        // The number means another title on another server.
        Assert.Null(links.Read(old));
        Assert.Equal(DirectMovie, links.Read(links.Create(DirectMovie)));

        await admin.Send(HttpMethod.Delete, "");
        Assert.Equal("environment", await Source());
        Assert.Equal(DirectMovie, links.Read(old));
    }

    [Fact]
    public async Task What_a_room_watches_is_recorded_once_for_the_watcher()
    {
        var clock = new Clock();
        using var tv = new FakeTv { Claimed = true };
        using var factory = new DorkNetServerFactory();
        using var app = tv.Host(factory, clock);
        var admin = await AdminAsync(app, factory, tv, admin: true);
        await admin.SignInAsync();
        var cinema = await Cinema.OpenAsync(app, factory);
        var (owner, guest) = (await cinema.EnterAsync(owner: true), await cinema.EnterAsync(owner: false));
        var pilot = cinema.Links.Create(FakePlex.Episode);
        async Task<string[]> Sent(int count)
        {
            for (var i = 0; i < 100 && tv.Timeline.Count < count; i++) await Task.Delay(20);
            await Task.Delay(50); // and no more than that
            return [.. tv.Timeline];
        }

        await owner.Report(pilot, "playing", 600);
        Assert.Empty(await Sent(0)); // nobody was picked

        await admin.Json(HttpMethod.Put, "watcher", new { User = "2" });
        await owner.Report(pilot, "playing", 10); // only a look
        await owner.Report(pilot, "loading", 600);
        await owner.Report(pilot, "playing", 601);
        await guest.Report(pilot, "playing", 601);
        Assert.Equal(["server-token-2 502 playing 601000/1320000"], await Sent(1));
        clock.Now += TimeSpan.FromSeconds(4);
        await guest.Report(pilot, "paused", 605);
        Assert.Equal("server-token-2 502 paused 605000/1320000", (await Sent(2))[1]);

        // Everyone left.
        var watching = app.Services.GetRequiredService<PlexWatching>();
        await watching.CloseAsync();
        Assert.Equal(2, tv.Timeline.Count);
        clock.Now += TimeSpan.FromSeconds(31);
        await watching.CloseAsync();
        await watching.CloseAsync();
        Assert.Equal("server-token-2 502 stopped 605000/1320000", (await Sent(3))[2]);
        Assert.Equal(3, tv.Timeline.Count);

        // The admin sees when Plex refuses, and when it's fine again.
        async Task<string?> Error()
        {
            await Sent(0);
            return (await admin.Json(HttpMethod.Get, "")).GetProperty("Watcher").GetProperty("Error").GetString();
        }
        Assert.Null(await Error());
        tv.Refuses = true;
        await owner.Report(pilot, "playing", 700);
        Assert.Contains("Pick them again", await Error());
        tv.Refuses = false;
        clock.Now += TimeSpan.FromSeconds(11);
        await owner.Report(pilot, "playing", 711);
        Assert.Null(await Error());
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    private static async Task<Admin> AdminAsync(WebApplicationFactory<Program> app, DorkNetServerFactory factory, FakeTv tv, bool admin)
    {
        var client = app.CreateClient();
        var player = await GameClientSessionFactory.CreateAsync(client, factory.ApexDomain);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", player.AccessToken);
        await Allow(app.Services, player.PlayerId, admin, plex: false);
        return new Admin(client, $"http://api.{factory.ApexDomain}/api/admin/v1/plex", player.PlayerId, tv);
    }

    private sealed record Admin(HttpClient Client, string Api, long Id, FakeTv Tv)
    {
        public async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body = null)
        {
            var answer = await Client.SendAsync(new HttpRequestMessage(method, path.Length > 0 ? $"{Api}/{path}" : Api)
            { Content = body is null ? null : JsonContent.Create(body, options: JsonSerializerOptions.Default) });
            var text = await answer.Content.ReadAsStringAsync();
            Assert.DoesNotContain(FakePlex.Token, text);
            Assert.DoesNotContain("account-token", text);
            Assert.DoesNotContain("server-token", text);
            return answer;
        }

        public async Task<JsonElement> Json(HttpMethod method, string path, object? body = null)
        {
            var answer = await Send(method, path, body);
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            return await answer.Content.ReadFromJsonAsync<JsonElement>();
        }

        public async Task Fails(string error, HttpMethod method, string path, object? body = null, HttpStatusCode code = HttpStatusCode.UnprocessableEntity)
        {
            var answer = await Send(method, path, body);
            Assert.Equal(code, answer.StatusCode);
            var problem = await answer.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(error, problem.GetProperty("Error").GetString());
            Assert.NotEmpty(problem.GetProperty("Message").GetString()!);
        }

        public Task Fails(string error, HttpMethod method, string path, HttpStatusCode code) => Fails(error, method, path, null, code);

        public async Task SignInAsync()
        {
            var id = (await Json(HttpMethod.Post, "sign-in")).GetProperty("Id").GetString();
            Assert.Equal("done", (await Json(HttpMethod.Post, "sign-in/check", new { Id = id })).GetProperty("State").GetString());
        }
    }

    /// <summary>plex.tv with one account: a Home of three, and one or two
    /// servers, of which the first is <see cref="FakePlex"/>.</summary>
    private sealed class FakeTv : HttpMessageHandler
    {
        public const string Main = "srv-main";
        private readonly List<string> _requests = [], _timeline = [];
        private readonly HashSet<string> _signedOut = [];
        private readonly HttpMessageInvoker _server;
        private int _pins;

        public FakeTv() => _server = new(Server.Handler, disposeHandler: false);

        public FakePlex Server { get; } = new();
        public bool Claimed { get; set; }
        public bool HasHome { get; set; } = true;
        public bool Down { get; set; }
        public bool Refuses { get; set; }
        public string? Dead { get; set; }
        public Func<string, Task>? Meanwhile { get; set; } // before anything is answered
        public int Servers { get; init; } = 1;
        public string AccountToken { get; set; } = "account-token";
        public List<string> Requests { get { lock (_requests) return [.. _requests]; } }
        public List<string> Timeline { get { lock (_requests) return [.. _timeline]; } }

        public WebApplicationFactory<Program> Host(DorkNetServerFactory factory, TimeProvider? clock = null) => factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Jwt:Secret", FakePlex.Settings[0].Item2);
            b.ConfigureServices(s =>
            {
                if (clock is not null) s.AddSingleton(clock);
                foreach (var name in new[] { PlexService.HttpClientName, PlexTv.HttpClientName })
                    s.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => new Shared(this));
            });
        });

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            await Task.Yield();
            var url = req.RequestUri!;
            var query = HttpUtility.ParseQueryString(url.Query);
            var token = req.Headers.TryGetValues(PlexService.TokenHeader, out var sent) ? sent.Single() : null;
            lock (_requests) _requests.Add(url.Host == "plex.tv" ? $"{req.Method} {url.AbsolutePath}" : url.AbsoluteUri);
            if (Meanwhile is { } happens) await happens(url.AbsolutePath);
            if (url.Host == "plex.tv")
            {
                Assert.Equal("https", url.Scheme);
                Assert.NotEmpty(req.Headers.GetValues("X-Plex-Client-Identifier").Single());
                return Down ? throw new HttpRequestException("refused") : Tv(req.Method.Method, url.AbsolutePath, query, token);
            }
            if (url.Host == Dead || url.Host is not ("plex.internal" or "relay.example" or "wrong.example")) throw new HttpRequestException("refused");
            if (url.AbsolutePath == "/identity")
            {
                Assert.Null(token);
                return Json(new { MediaContainer = new { machineIdentifier = url.Host == "wrong.example" ? "srv-other" : Main } });
            }
            if (url.AbsolutePath == "/:/timeline")
            {
                Assert.Equal("POST", req.Method.Method);
                Assert.StartsWith("dorknet-room-", req.Headers.GetValues("X-Plex-Client-Identifier").Single());
                Assert.NotEmpty(req.Headers.GetValues("X-Plex-Session-Identifier").Single());
                Assert.Equal($"/library/metadata/{query["ratingKey"]}", query["key"]);
                lock (_requests) _timeline.Add($"{token} {query["ratingKey"]} {query["state"]} {query["time"]}/{query["duration"]}");
                return new(Refuses ? HttpStatusCode.Unauthorized : HttpStatusCode.OK);
            }
            return await _server.SendAsync(req, ct);
        }

        private HttpResponseMessage Tv(string method, string path, System.Collections.Specialized.NameValueCollection query, string? token)
        {
            if (path == "/api/v2/pins" && method == "POST") return Json(new { id = ++_pins, code = $"code-{_pins}", expiresIn = 900, authToken = (string?)null });
            if (path.StartsWith("/api/v2/pins/"))
                return query["code"] == "code-" + path[13..] ? Json(new { id = _pins, authToken = Claimed ? AccountToken : null }) : new(HttpStatusCode.NotFound);
            if (token is null || _signedOut.Contains(token) || !token.StartsWith("account-token") && !token.StartsWith("user-token")) return new(HttpStatusCode.Unauthorized);
            if (path == "/api/v2/users/signout" && method == "DELETE") { _signedOut.Add(token); return new(HttpStatusCode.NoContent); }
            if (path == "/api/v2/user") return Json(new { id = 1, title = "Host", username = "host", email = "host@example.com" });
            if (path == "/api/home/users")
                return HasHome ? Xml("""
                    <home id="5"><User id="1" title="Host" admin="1" protected="1"/><User id="2" title="Kid" protected="0" restricted="1"/><User id="3" title="Guest" protected="0"/></home>
                    """) : Xml("<home/>");
            if (path.StartsWith("/api/home/users/") && path.EndsWith("/switch") && method == "POST")
            {
                var user = path.Split('/')[4];
                return user == "1" && query["pin"] != "1234" ? new(HttpStatusCode.Unauthorized) : Xml($"<user id=\"{user}\" authenticationToken=\"user-token-{user}\"/>");
            }
            if (path != "/api/v2/resources") return new(HttpStatusCode.NotFound);
            object Address(string uri, bool relay = false) => new { protocol = "https", uri, local = false, relay };
            var main = new
            {
                name = "Living Room", provides = "server", clientIdentifier = Main, owned = true,
                accessToken = token.StartsWith("user-") ? "server-" + token[5..] : FakePlex.Token,
                connections = new[] { Address("https://relay.example:443", relay: true), Address("https://down.example:32400"), Address("https://wrong.example:32400"), Address("http://plex.internal:32400") },
            };
            var phone = new { name = "Phone", provides = "client,player", clientIdentifier = "phone", owned = true, accessToken = "x", connections = Array.Empty<object>() };
            var friend = new { name = "A Friend's", provides = "server", clientIdentifier = "srv-friend", owned = false, accessToken = "y", connections = new[] { Address("https://down.example:1") } };
            return token == "user-token-3" ? Json(new object[] { phone }) : Json(new object[] { phone, main, friend }[..(Servers + 1)]);
        }

        private static HttpResponseMessage Json(object body) => new() { Content = JsonContent.Create(body, options: JsonSerializerOptions.Default) };
        private static HttpResponseMessage Xml(string body) => new() { Content = new StringContent(body) };

        protected override void Dispose(bool disposing)
        {
            Server.Dispose();
            base.Dispose(disposing);
        }

        /// <summary>The factory disposes its handlers; this one is ours.</summary>
        private sealed class Shared(FakeTv tv) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) => tv.SendAsync(req, ct);
        }
    }
}
