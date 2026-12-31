using System.Net;
using System.Net.Http.Headers;
using DorkNet.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DorkNet.Server.Tests;

/// <summary>Every request needs a signed-in player, except the ones listed
/// here. A new open one has to be added on purpose.</summary>
public sealed class OpenRequestsTests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    private static readonly string[] Open =
    [
        // Finding the server, and what the game asks before it signs in.
        "Ns.Root", "Ns.Services", "Ns.Ping", "Health.Healthz", "VersionCheck.Check", "GameConfigurations.GetAll",
        "Config.GetAmplitude", "GameSight.Event", "Strings.GetServerStrings", "AvatarItems.DefaultUnlocked",
        "Accounts.Bulk",
        // The game sends no login to the cdn host.
        "Cdn.Serve", "Cdn.ServeUnityAsset",
        // Signing in and making an account.
        "Auth.Token", "Auth.OpenIdConfig", "Auth.EacChallenge", "Auth.DeviceAuthorization",
        "Auth.CachedLoginsForPlatform", "Auth.CachedLoginsForPlatformIds", "PlatformLogin.Login",
        "PlatformLogin.GetCachedLogins", "PlatformLogin.LoginToCachedAccount", "PlatformLogin.Refresh",
        "PlatformLogin.ResetPassword", "AccountApi.CreateAccount", "AccountApi.NameGen", "Accounts.CreateAccount",
        "Accounts.NameGen", "AdminLogin.Login", "AdminLogin.Sso", "ExternalSignIn.Login", "ExternalSignIn.Complete",
        "ExternalSignIn.Link", "ExternalSignIn.Unlink", "ExternalSignIn.Logout", "ExternalSignIn.Me",
        // Photon's servers, which check the ticket inside themselves.
        "PhotonAuth.Authenticate", "PhotonCustomAuth.Authenticate",
        // Links with their own signature or code, opened by a browser or a video player.
        "PlexVideo.Get", "PlexVideo.Subtitles", "Link.ActionLinkGet", "Link.ActionLinkConsume", "Link.DataLinkGet",
        // Public photos and the website.
        "Images.ServeImageFromApiHost", "Root.GetImage", "Statsig.Initialize", "Statsig.LogEvents", "Photos.Feed", "Photos.FeedQuery", "Photos.Get",
        "Photos.ByPlayer", "Photos.OfPlayer", "Photos.InRoom", "Downloads.GetManifest", "Downloads.GetFile",
        "PublicSite.Feed", "PublicSite.GetPhoto", "PublicSite.GetPhotosOfPlayer", "PublicSite.GetPlayer",
        "PublicSite.GetPlayerPhotos", "PublicSite.GetPlayerRooms", "PublicSite.JoinPendingDevices",
        "PublicSite.JoinRedeem", "PublicSite.SearchPlayers", "PublicSite.SearchRooms", "PublicSite.Stats",
        "PublicSite.BanAppeal",
        "PublicSite.Shared",
    ];

    [Fact]
    public void Only_these_requests_work_without_signing_in()
    {
        _ = factory.CreateClient();
        var open = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null || e.Metadata.GetMetadata<IAuthorizeData>() is null)
            .Select(e => e.Metadata.GetMetadata<ControllerActionDescriptor>() is { } a ? $"{a.ControllerName}.{a.ActionName}" : e.DisplayName ?? "?")
            .Distinct().Order(StringComparer.Ordinal).ToList();
        Assert.Equal(Open.Order(StringComparer.Ordinal), open);
    }

    [Theory]
    [InlineData("cdn", "room/{0}.room", true)]
    [InlineData("cdn", "data/{0}.dat", true)]
    [InlineData("cdn", "invention/{0}.inv", true)]
    [InlineData("cdn", "{0}.room", true)]
    [InlineData("cdn", "unity_assets/{0}/1/1", true)]
    [InlineData("storage", "unity_assets/{0}/1/1", false)]
    [InlineData("storage", "{0}.room", false)]
    [InlineData("img", "{0}.room", false)]
    [InlineData("img", "data/{0}.room.", false)] // Windows drops the last dot
    public async Task What_players_built_comes_without_a_login_only_from_the_cdn_host(string host, string path, bool open)
    {
        var name = $"test{Guid.NewGuid():N}";
        path = string.Format(path, name);
        var (bucket, key) = BlobRouter.Route(Path.GetFileName(path));
        await factory.Services.GetRequiredService<IObjectStorage>().PutAsync(bucket, key, [8, 1], "application/octet-stream");
        var isBundle = path.StartsWith("unity_assets/", StringComparison.Ordinal);
        if (isBundle)
        {
            var bundle = $"{Random.Shared.NextInt64(1L << 40)}__bundle_t1_v1.assetbundle";
            (bucket, key) = BlobRouter.Route(bundle);
            await factory.Services.GetRequiredService<IObjectStorage>().PutAsync(bucket, key, [8, 1], "application/octet-stream");
            await factory.DbAsync(db => db.RoomScenes.Where(s => s.Id == db.RoomScenes.Min(x => x.Id)).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.StudioUnityAssetId, name).SetProperty(x => x.StudioAssetBundleNamesCsv, bundle)));
        }
        using var client = factory.CreateClient();
        var session = await GameClientSessionFactory.CreateAsync(client, factory.ApexDomain);

        // How the game asks for it: OFDONCPGFIP.FMKKFFNMJPO leaves the cdn host
        // out of those that get its login. A 401 here means nobody can enter a room.
        using var noLogin = await GetAsync(client, host, path);
        if (open)
        {
            Assert.Equal(HttpStatusCode.OK, noLogin.StatusCode);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Unauthorized, noLogin.StatusCode);
            Assert.NotEqual([8, 1], await noLogin.Content.ReadAsByteArrayAsync());
        }

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var player = await GetAsync(client, host, path);
        Assert.DoesNotContain(player.StatusCode, Refused);
        if (isBundle) Assert.Equal([8, 1], await player.Content.ReadAsByteArrayAsync());
        // Nothing in between may hand it to somebody else.
        if (player.IsSuccessStatusCode) Assert.True(player.Headers.CacheControl?.Private, player.Headers.CacheControl?.ToString());
    }

    [Theory]
    [InlineData("img", "some.png")]
    [InlineData("img", "NoExtension")]
    [InlineData("cdn", "data/some.jpg")]
    [InlineData("cdn", "video/some.mp4")]
    [InlineData("cdn", "config/LoadingScreenTipData")]
    [InlineData("cdn", "sigs/some")]
    public async Task Pictures_videos_and_what_the_game_loads_first_are_open(string host, string path)
    {
        using var client = factory.CreateClient();
        using var response = await GetAsync(client, host, path);
        Assert.DoesNotContain(response.StatusCode, Refused);
    }

    private static readonly HttpStatusCode[] Refused = [HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden];

    private Task<HttpResponseMessage> GetAsync(HttpClient client, string host, string path) =>
        client.GetAsync($"http://{host}.{factory.ApexDomain}/{path}");
}
