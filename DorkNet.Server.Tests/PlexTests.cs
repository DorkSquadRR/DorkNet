using Microsoft.AspNetCore.Mvc.Testing;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DorkNet.Server.Controllers.Cdn;
using DorkNet.Server.Controllers.Match;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using DorkNet.Server.Services.Plex;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DorkNet.Server.Tests;

/// <summary>Plex on Remote Video Players: who may browse, what they may see,
/// and that a picked title reaches the game as a seekable MP4 whether Plex
/// stores it that way or has to convert it (HLS).</summary>
public sealed partial class PlexTests
{
    private const long DirectMovie = 100, ConvertedMovie = 101, PrivateMovie = 900;

    // ── Links ────────────────────────────────────────────────────────────

    [Fact]
    public void A_link_opens_only_its_own_title_until_it_expires()
    {
        var clock = new Clock();
        var links = new PlexLinks(Config(), clock);
        var link = links.Create(DirectMovie);

        Assert.Matches(@"^plex/100-\d+-[0-9a-f]{20}\.mp4$", link);
        Assert.Equal(DirectMovie, links.Read(link));
        Assert.Null(links.Read(link.Replace("plex/100-", "plex/101-")));
        Assert.Null(links.Read(Regex.Replace(link, @"-(\d+)-", m => $"-{long.Parse(m.Groups[1].Value) + 60}-")));
        Assert.Null(links.Read("plex/100.mp4"));
        Assert.Null(links.Read("cb_video_1.mp4"));
        Assert.Null(links.Read(null));

        clock.Now += PlexLinks.Lifetime;
        Assert.Null(links.Read(link));
        Assert.Equal(DirectMovie, links.Read(link, allowExpired: true));
    }

    // ── The library ──────────────────────────────────────────────────────

    [Fact]
    public async Task Libraries_that_are_not_shared_cannot_be_seen_or_played()
    {
        using var fake = new FakePlex();
        var (plex, links) = fake.Services(("DorkNet:Plex:Libraries", "films"));

        Assert.Equal(["Films"], (await plex.GetSectionsAsync(default)).Select(s => s.Title));
        Assert.DoesNotContain(await plex.SearchAsync("e", 50, default), i => i.Id == PrivateMovie);
        Assert.Null(await plex.GetItemAsync(PrivateMovie, default));
        Assert.Equal([DirectMovie], (await plex.GetItemsAsync([DirectMovie, PrivateMovie], default)).Select(i => i.Id));
        var (_, response) = await Request(plex, links, links.Create(PrivateMovie));
        Assert.Equal(404, response.StatusCode);
    }

    [Fact]
    public async Task After_a_season_comes_the_next_one()
    {
        using var fake = new FakePlex();
        var (plex, _) = fake.Services();
        async Task<long?> After(long id) => (await plex.NextEpisodeAsync((await plex.GetItemAsync(id, default))!, default))?.Id;

        Assert.Equal(FakePlex.Episode + 1, await After(FakePlex.Episode));
        Assert.Equal(FakePlex.LaterEpisode, await After(FakePlex.Episode + 1));
        Assert.Null(await After(FakePlex.LaterEpisode));
        Assert.Null(await After(FakePlex.Special)); // not on to season 1
        Assert.Null(await After(DirectMovie));
        Assert.Null(await After(FakePlex.Show));
    }

    [Theory]
    [InlineData("mp4", "h264", "aac", "high", 1080, 8000, true)]
    [InlineData("mp4", "h264", "aac", "high 10", 1080, 8000, false)]
    [InlineData("mkv", "h264", "aac", "high", 1080, 8000, false)]
    [InlineData("mp4", "hevc", "aac", "main", 1080, 8000, false)]
    [InlineData("mp4", "h264", "eac3", "high", 1080, 8000, false)]
    [InlineData("mp4", "h264", "aac", "high", 2160, 8000, false)]
    [InlineData("mp4", "h264", "aac", "high", 1080, 40000, false)]
    [InlineData("mp4", "h264", "aac", "high", 1080, 0, false)] // unknown
    public void Only_files_the_game_can_open_are_passed_through(
        string container, string video, string audio, string profile, int height, long bitrate, bool direct)
    {
        var json = JsonSerializer.SerializeToElement(new
        {
            ratingKey = "5", type = "movie", title = "T",
            Media = new[] { new { container, videoCodec = video, audioCodec = audio, videoProfile = profile, height, bitrate, Part = new[] { new { key = "/library/parts/5/f" } } } },
        });

        Assert.Equal(direct, PlexItem.Read(json, 1)!.DirectMedia(1080, 12000) is not null);
    }

    // ── Streaming ────────────────────────────────────────────────────────

    [Theory]
    [InlineData("api.example.com")]
    [InlineData("example.com")]
    public async Task Video_is_served_only_on_the_cdn_hosts(string host)
    {
        using var fake = new FakePlex();
        var (plex, links) = fake.Services();

        var (_, response) = await Request(plex, links, links.Create(DirectMovie), host: host);

        Assert.Equal(404, response.StatusCode);
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task A_playable_file_is_passed_through_with_its_range()
    {
        using var fake = new FakePlex();
        var (plex, links) = fake.Services();

        var (body, response) = await Request(plex, links, links.Create(DirectMovie), "bytes=2-5", "cdn-dev.example.com");

        Assert.Equal(206, response.StatusCode);
        Assert.Equal("bytes 2-5/10", response.Headers.ContentRange.ToString());
        Assert.Equal("private, no-store", response.Headers.CacheControl.ToString());
        Assert.Equal("2345", Encoding.ASCII.GetString(body));
    }

    [Fact]
    public async Task A_client_that_plays_anything_gets_the_original_file()
    {
        using var fake = new FakePlex();
        var (plex, links) = fake.Services();

        var (body, response) = await Request(plex, links, links.Create(ConvertedMovie), "bytes=2-5", query: "?original=1");

        Assert.Equal(206, response.StatusCode);
        Assert.Equal("2345", Encoding.ASCII.GetString(body));
        Assert.Equal("private, no-store", response.Headers.CacheControl.ToString());
        Assert.DoesNotContain(fake.Requests, r => r.Contains("/transcode/"));
    }

    [Fact]
    public async Task An_original_over_the_limit_is_converted()
    {
        using var fake = new FakePlex();
        var (plex, links) = fake.Services(("DorkNet:Plex:OriginalBitrate", "999")); // the file has 1000

        var (body, response) = await Request(plex, links, links.Create(ConvertedMovie), query: "?original=1");

        Assert.Equal("video/mp4", response.ContentType);
        Assert.Equal("ftyp", Boxes(body)[0].Type);
    }

    [Fact]
    public async Task Asking_for_the_original_opens_nothing_more()
    {
        using var fake = new FakePlex();
        var (plex, links) = fake.Services(("DorkNet:Plex:Libraries", "Films"));

        var (_, unshared) = await Request(plex, links, links.Create(PrivateMovie), "bytes=0-1", query: "?original=1");
        var (_, forged) = await Request(plex, links, $"plex/{DirectMovie}-9999999999-00000000000000000000.mp4", "bytes=0-1", query: "?original=1");

        Assert.Equal(404, unshared.StatusCode);
        Assert.Equal(404, forged.StatusCode);
        Assert.DoesNotContain(fake.Requests, r => r.Contains("/library/parts/"));
    }

    [Fact]
    public async Task A_converted_title_is_one_mp4_that_reads_the_same_in_pieces()
    {
        using var fake = new FakePlex();
        var (plex, links) = fake.Services();
        var conversions = new PlexConversions(plex, NullLogger<PlexConversions>.Instance);

        var (whole, response) = await Request(plex, links, links.Create(ConvertedMovie), conversions: conversions);
        Assert.Equal(200, response.StatusCode);
        Assert.Equal(whole.Length, response.ContentLength);

        var boxes = Boxes(whole);
        Assert.Equal(["ftyp", "moov", "free", "sidx"], boxes.Take(4).Select(b => b.Type));
        Assert.Equal("mfra", boxes[^1].Type);
        // Eight 3 s segments make three parts of at most 9.5 s, all one size.
        var moofs = boxes.Where(b => b.Type == "moof").Select(b => b.Offset).ToList();
        Assert.Equal(3, moofs.Count);
        Assert.Equal(moofs[1] - moofs[0], moofs[2] - moofs[1]);
        // The index in front reaches exactly to the one at the end. Players
        // built on FFmpeg otherwise read, so convert, the whole title to open it.
        var sidx = boxes[3].Offset;
        var references = Enumerable.Range(0, 3).Select(i => System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(whole.AsSpan(sidx + 32 + i * 12))).ToList();
        Assert.Equal(moofs[1] - moofs[0], references[0]);
        Assert.Equal(boxes[^1].Offset, moofs[0] + references.Sum());
        // They also take the title's length from it, in the units of the video
        // track and not in the ones it states: the two have to be the same.
        Assert.Equal(FragmentedMp4.VideoTimescale, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(whole.AsSpan(sidx + 16)));
        var length = Enumerable.Range(0, 3).Sum(i => System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(whole.AsSpan(sidx + 36 + i * 12)));
        Assert.InRange(length / (double)FragmentedMp4.VideoTimescale, 23.9, 24.1);
        // Every picture made it: 24 s at 23.976 fps, the count in the source.
        Assert.Equal(575, moofs.Sum(o => SampleCount(whole, o)));

        foreach (var (from, to) in new[] { (0, 99), (4000, 5000), (moofs[1] - 10, moofs[1] + 5000), (whole.Length - 500, whole.Length - 1) })
        {
            var (piece, partial) = await Request(plex, links, links.Create(ConvertedMovie), $"bytes={from}-{to}", conversions: conversions);
            Assert.Equal(206, partial.StatusCode);
            Assert.Equal($"bytes {from}-{to}/{whole.Length}", partial.Headers.ContentRange.ToString());
            Assert.Equal(whole[from..(to + 1)], piece);
        }
        if (Environment.GetEnvironmentVariable("PLEX_TEST_DUMP") is { Length: > 0 } dump) await File.WriteAllBytesAsync(dump, whole);
        var (_, beyond) = await Request(plex, links, links.Create(ConvertedMovie), $"bytes={whole.Length}-", conversions: conversions);
        Assert.Equal(416, beyond.StatusCode);
        Assert.Single(fake.Requests, r => r.Contains("start.m3u8"));
    }

    [Fact]
    public async Task Opening_a_converted_title_reads_only_its_start()
    {
        using var fake = new FakePlex();
        var (plex, links) = fake.Services();
        var conversions = new PlexConversions(plex, NullLogger<PlexConversions>.Instance);

        // What Windows asks for first: the header, then the index at the end,
        // fetched in whole pages so it starts a little early.
        var conversion = await conversions.GetAsync(ConvertedMovie, default);
        await Request(plex, links, links.Create(ConvertedMovie), "bytes=0-1000", conversions: conversions);
        await Request(plex, links, links.Create(ConvertedMovie), $"bytes={conversion.Length - 70000}-", conversions: conversions);

        Assert.Equal(["00000", "00001", "00002"], fake.Segments);
    }

    [Fact]
    public async Task A_conversion_plex_dropped_is_started_again()
    {
        using var fake = new FakePlex();
        var (plex, links) = fake.Services();
        var conversions = new PlexConversions(plex, NullLogger<PlexConversions>.Instance);
        var (whole, _) = await Request(plex, links, links.Create(ConvertedMovie), conversions: conversions);
        var conversion = await conversions.GetAsync(ConvertedMovie, default);

        // Closed under a viewer who paused for long: they get the rest from
        // another one, which counts as any other.
        await conversion.CloseAsync();
        Assert.Contains(fake.Requests, r => r.Contains("/stop?"));
        fake.DropSessions();
        var again = new MemoryStream();
        await conversions.CopyToAsync(conversion, ConvertedMovie, 0, again, 0, conversion.Length, default);
        Assert.Equal(whole, again.ToArray());

        // Dropped by Plex without us knowing.
        fake.DropSessions();
        var other = await PlexConversion.StartAsync(plex, ConvertedMovie, plex.ConvertBitrate, NullLogger.Instance, default);
        fake.DropSessions();
        again = new MemoryStream();
        await other.CopyToAsync(again, 0, other.Length, default);
        Assert.Equal(whole, again.ToArray());
    }

    [Fact]
    public async Task Parts_over_their_size_keep_the_layout()
    {
        using var fake = new FakePlex();
        // The sample is far below the lowest bitrate allowed, so make
        // its pictures larger instead.
        var (plex, links) = fake.Services(("DorkNet:Plex:ConvertBitrate", "500"));
        fake.Bloat = 400;

        var (whole, response) = await Request(plex, links, links.Create(ConvertedMovie));

        Assert.Equal(200, response.StatusCode);
        var moofs = Boxes(whole).Where(b => b.Type == "moof").Select(b => b.Offset).ToList();
        Assert.Equal(3, moofs.Count);
        Assert.InRange(moofs.Sum(o => SampleCount(whole, o)), 3, 574); // some were dropped
        Assert.Equal(moofs[1] - moofs[0], moofs[2] - moofs[1]);
    }

    [Fact]
    public async Task Conversions_are_shared_and_limited()
    {
        using var fake = new FakePlex();
        var (plex, links) = fake.Services(("DorkNet:Plex:MaxConversions", "1"));
        var conversions = new PlexConversions(plex, NullLogger<PlexConversions>.Instance);

        var both = await Task.WhenAll(conversions.GetAsync(ConvertedMovie, default), conversions.GetAsync(ConvertedMovie, default));
        Assert.Same(both[0], both[1]);

        var (_, busy) = await Request(plex, links, links.Create(ConvertedMovie + 1), conversions: conversions);
        Assert.Equal(503, busy.StatusCode);

        // The end of a range can be any number.
        var (piece, response) = await Request(plex, links, links.Create(ConvertedMovie), $"bytes={both[0].Length - 4}-{long.MaxValue}", conversions: conversions);
        Assert.Equal((206, 4), (response.StatusCode, piece.Length));
    }

    [Fact]
    public async Task A_conversion_that_fails_to_start_is_stopped()
    {
        using var fake = new FakePlex { Variant = "session/nobody/base/index.m3u8" };
        var (plex, _) = fake.Services();
        await Assert.ThrowsAsync<PlexUnavailableException>(() =>
            PlexConversion.StartAsync(plex, ConvertedMovie, plex.ConvertBitrate, NullLogger.Instance, default));
        Assert.Contains(fake.Requests, r => r.Contains("/stop?"));
    }

    [Fact]
    public async Task A_server_without_paging_gets_the_same_pages()
    {
        using var fake = new FakePlex { Unpaged = true };
        var (plex, _) = fake.Services();
        async Task<(string, int)> Page(int offset, int count)
        {
            var page = await plex.GetSectionItemsAsync(1, offset, count, default);
            return (string.Join(',', page.Items.Select(i => i.Id)), page.Total);
        }
        Assert.Equal(($"{DirectMovie},{ConvertedMovie}", 3), await Page(0, 2));
        Assert.Equal(($"{ConvertedMovie + 1}", 3), await Page(2, 2));
        Assert.Equal(($"{ConvertedMovie + 1}", 3), await Page(2, 3));
    }

    [Fact]
    public async Task Playlists_cannot_point_the_server_elsewhere()
    {
        using var fake = new FakePlex { Variant = "http://elsewhere.example.net/index.m3u8" };
        var (plex, links) = fake.Services();

        var (_, response) = await Request(plex, links, links.Create(ConvertedMovie));

        Assert.Equal(503, response.StatusCode);
        Assert.DoesNotContain(fake.Requests, r => r.Contains("elsewhere"));
    }

    // ── API access ───────────────────────────────────────────────────────

    [Fact]
    public async Task Only_allowed_players_get_the_library()
    {
        using var fake = new FakePlex();
        using var factory = new DorkNetServerFactory();
        using var app = Host(factory, fake);
        using var client = app.CreateClient();
        var url = $"http://api.{factory.ApexDomain}/api/plex/v1/status";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(url)).StatusCode);

        var player = await GameClientSessionFactory.CreateAsync(client, factory.ApexDomain);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", player.AccessToken);
        foreach (var (admin, plex) in new[] { (false, false), (false, true), (true, false) })
        {
            await Allow(app.Services, player.PlayerId, admin, plex);
            var text = await client.GetStringAsync(url);
            Assert.DoesNotContain(FakePlex.Token, text);
            Assert.Equal(admin || plex, JsonDocument.Parse(text).RootElement.GetProperty("Enabled").GetBoolean());
        }
    }

    [Fact]
    public async Task The_watch_browses_the_library_and_gets_a_link()
    {
        using var fake = new FakePlex();
        using var factory = new DorkNetServerFactory();
        using var app = Host(factory, fake);
        using var client = app.CreateClient();
        var url = $"http://api.{factory.ApexDomain}/api/plex/v1/";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(url + "libraries")).StatusCode);
        var player = await GameClientSessionFactory.CreateAsync(client, factory.ApexDomain);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", player.AccessToken);

        await Allow(app.Services, player.PlayerId, admin: false, plex: false);
        foreach (var path in new[] { "libraries", "recent", "continue", "libraries/1/items", "search?q=file", $"items/{DirectMovie}", $"items/{FakePlex.Show}/children", $"items/{DirectMovie}/image" })
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url + path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(url + $"items/{DirectMovie}/play", null)).StatusCode);

        await Allow(app.Services, player.PlayerId, admin: false, plex: true);
        async Task<JsonElement> Get(string path) => await client.GetFromJsonAsync<JsonElement>(url + path);
        static string[] Texts(JsonElement page, string name) => [.. page.GetProperty("Items").EnumerateArray().Select(i => i.GetProperty(name).GetString()!)];

        Assert.Contains((await Get("libraries")).EnumerateArray(), l => l.GetProperty("Id").GetInt64() == 1 && l.GetProperty("Title").GetString() == "Films");
        var films = await Get("libraries/1/items?offset=0&count=50");
        Assert.Equal(3, films.GetProperty("Total").GetInt32());
        Assert.False(films.GetProperty("Wide").GetBoolean());
        Assert.Equal("Direct File", Texts(films, "Title")[0]);
        var recent = await Get("recent");
        Assert.Contains("Direct File", Texts(recent, "Title"));
        Assert.NotEmpty((await Get("search?q=file")).GetProperty("Items").EnumerateArray());
        Assert.Empty((await Get("search?q=f")).GetProperty("Items").EnumerateArray());

        var show = await Get($"items/{FakePlex.Show}");
        Assert.True(show.GetProperty("Folder").GetBoolean());
        Assert.False(show.GetProperty("CanPlay").GetBoolean());
        // A season goes by its show, except on the show's own page.
        Assert.Equal(("A Show", "Season 1"), (Texts(recent, "Title")[^1], Texts(recent, "Detail")[^1]));
        var seasons = await Get($"items/{FakePlex.Show}/children");
        Assert.Equal(["Specials", "Season 1", "Season 2"], Texts(seasons, "Title"));
        Assert.Equal("2 episodes", Texts(seasons, "Detail")[1]);
        var episodes = await Get($"items/{FakePlex.Season}/children");
        Assert.True(episodes.GetProperty("Wide").GetBoolean());
        Assert.Equal(["1. Pilot", "2. Second"], Texts(episodes, "Title"));
        var pilot = await Get($"items/{FakePlex.Episode}");
        Assert.Equal("A Show · Season 1", pilot.GetProperty("Heading").GetString());
        Assert.Equal("S1 E1 · 22 min", pilot.GetProperty("Facts").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url + $"items/{FakePlex.Episode}/children")).StatusCode);

        var image = await client.GetAsync(url + $"items/{FakePlex.Episode}/image?wide=true");
        Assert.Equal("image/jpeg", image.Content.Headers.ContentType!.MediaType);
        Assert.Contains(fake.Requests, r => r.Contains("width=400&height=225") && r.Contains("still"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url + $"items/{DirectMovie}/image")).StatusCode); // it has none

        var play = await (await client.PostAsync(url + $"items/{FakePlex.Episode}/play", null)).Content.ReadFromJsonAsync<JsonElement>();
        var link = play.GetProperty("Url").GetString()!;
        Assert.Equal(FakePlex.Episode, app.Services.GetRequiredService<PlexLinks>().Read(link));
        Assert.Equal("A Show · S1 E1 · Pilot", play.GetProperty("Title").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(url + $"items/{FakePlex.Show}/play", null)).StatusCode);

        // The title on the bar is for every room owner, not just Plex users.
        await Allow(app.Services, player.PlayerId, admin: false, plex: false);
        async Task<string?> Playing(string? video) =>
            (await (await client.PostAsJsonAsync(url + "nowplaying", new { VideoUrl = video })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("Title").GetString();
        Assert.Equal("A Show · S1 E1 · Pilot", await Playing(link));
        Assert.Null(await Playing(link.Replace(".mp4", "0.mp4")));
        Assert.Null(await Playing(null));
    }

    [Fact]
    public async Task The_watch_is_told_when_plex_is_down_or_missing()
    {
        foreach (var (fake, expected) in new[] { (new FakePlex { Down = true }, HttpStatusCode.ServiceUnavailable), (null, HttpStatusCode.NotFound) })
        {
            using var _ = fake;
            using var factory = new DorkNetServerFactory();
            using var app = fake is null ? factory.WithWebHostBuilder(_ => { }) : Host(factory, fake);
            using var client = app.CreateClient();
            var player = await GameClientSessionFactory.CreateAsync(client, factory.ApexDomain);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", player.AccessToken);
            await Allow(app.Services, player.PlayerId, admin: true, plex: false);
            Assert.Equal(expected, (await client.GetAsync($"http://api.{factory.ApexDomain}/api/plex/v1/libraries")).StatusCode);
        }
    }

    // ── Watching together ────────────────────────────────────────────────

    [Fact]
    public async Task Subtitle_files_open_with_the_link_and_only_for_its_title()
    {
        using var fake = new FakePlex();
        using var factory = new DorkNetServerFactory();
        using var app = Host(factory, fake);
        using var client = app.CreateClient();
        var links = app.Services.GetRequiredService<PlexLinks>();
        string Url(long title, long track, string host = "cdn") =>
            $"http://{host}.{factory.ApexDomain}/video/{links.Create(title)}/subtitles/{track}";

        var file = await client.GetAsync(Url(DirectMovie, FakePlex.SubtitleFile));
        Assert.Equal("1\n00:00:01,000 --> 00:00:02,000\nHello", await file.Content.ReadAsStringAsync());
        Assert.True(file.Headers.CacheControl!.NoStore);
        foreach (var refused in new[]
                 {
                     Url(DirectMovie, FakePlex.SubtitleTrack), // inside the film, so not a file
                     Url(DirectMovie, FakePlex.SubtitleFile + 5), // a format of two files
                     Url(PrivateMovie, FakePlex.SubtitleFile).Replace("/900-", "/100-"),
                     Url(DirectMovie, FakePlex.SubtitleFile, "api"),
                 })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(refused)).StatusCode);
    }

    [Fact]
    public async Task A_title_that_must_be_converted_has_only_its_subtitle_files()
    {
        using var fake = new FakePlex();
        var (plex, _) = fake.Services(("DorkNet:Plex:OriginalBitrate", "500"));

        var track = Assert.Single(plex.Tracks((await plex.GetItemAsync(ConvertedMovie, default))!));

        Assert.Equal((FakePlex.SubtitleFile, null), (track.Id, track.Index));
    }

    [Fact]
    public async Task The_owner_picks_tracks_and_sees_how_everyone_is_doing()
    {
        using var fake = new FakePlex();
        using var factory = new DorkNetServerFactory();
        using var app = Host(factory, fake);
        var url = $"http://api.{factory.ApexDomain}/api/plex/v1/room/";
        var link = app.Services.GetRequiredService<PlexLinks>().Create(DirectMovie);
        async Task<(HttpClient Client, long Id)> Player()
        {
            var client = app.CreateClient();
            var player = await GameClientSessionFactory.CreateAsync(client, factory.ApexDomain);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", player.AccessToken);
            return (client, player.PlayerId);
        }
        var (owner, guest, quest, elsewhere) = (await Player(), await Player(), await Player(), await Player());
        long roomId;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            var room = new RoomEntity { Name = "Cinema", CreatorPlayerId = owner.Id };
            db.Rooms.Add(room);
            await db.SaveChangesAsync();
            roomId = room.Id;
        }
        void Enter(long player, string instance)
        {
            var presence = app.Services.GetRequiredService<PlayerPresenceService>();
            presence.SetRoom(player, new RoomInstanceDto { RoomId = roomId, RoomInstanceId = 7, PhotonRoomId = instance, IsPrivate = true });
            presence.MarkActive(player);
        }
        foreach (var id in new[] { owner.Id, guest.Id, quest.Id }) Enter(id, "here");
        Enter(elsewhere.Id, "there");
        async Task<JsonElement> Post(HttpClient client, string path, object body)
        {
            var response = await client.PostAsJsonAsync(url + path, body);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        Task<JsonElement> Report(HttpClient client, string state, double at, double drift) => Post(client, "report", new
        {
            Screens = new[] { new { VideoUrl = link, State = state, Position = at, Drift = drift, AnyFormat = true }, new { VideoUrl = "other.mp4", State = state, Position = at, Drift = drift, AnyFormat = true } },
        });

        // Everyone may report and look; only the room's owner may choose.
        var first = Assert.Single((await Report(guest.Client, "playing", 60, -4.5)).GetProperty("Screens").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("Subtitles").ValueKind);
        foreach (var stranger in new[] { guest.Client, elsewhere.Client })
        {
            Assert.Equal(2, (await Post(stranger, "view", new { VideoUrl = link })).GetProperty("Subtitles").GetArrayLength());
            Assert.Equal(HttpStatusCode.Forbidden, (await stranger.PostAsJsonAsync(url + "choose", new { VideoUrl = link, Kind = "subtitles", Track = FakePlex.SubtitleFile })).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().PostAsJsonAsync(url + "report", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.PostAsJsonAsync(url + "view", new { VideoUrl = "plex/100-1-00.mp4" })).StatusCode);

        await Report(elsewhere.Client, "playing", 1, 0);
        var view = await Post(owner.Client, "view", new { VideoUrl = link });
        Assert.Equal(["English, with sound descriptions", "Hebrew"], view.GetProperty("Subtitles").EnumerateArray().Select(t => t.GetProperty("Title").GetString()));
        Assert.Equal("English (AAC Stereo)", Assert.Single(view.GetProperty("Sounds").EnumerateArray()).GetProperty("Title").GetString());
        var people = view.GetProperty("Players").EnumerateArray().ToList();
        Assert.Equal(3, people.Count); // not the other instance
        var watching = Assert.Single(people, p => p.GetProperty("State").GetString() == "playing");
        Assert.Equal((60, -4.5), (watching.GetProperty("Position").GetDouble(), watching.GetProperty("Drift").GetDouble()));
        Assert.Equal(2, people.Count(p => p.GetProperty("State").GetString() == "unknown"));

        // Whoever starts a title sees who has loaded it, without the names.
        async Task Loaded(HttpClient client, int players, int watching, int ready)
        {
            var room = await Post(client, "ready", new { VideoUrl = link });
            Assert.Equal((players, watching, ready),
                (room.GetProperty("Players").GetInt32(), room.GetProperty("Watching").GetInt32(), room.GetProperty("Ready").GetInt32()));
        }
        await Report(owner.Client, "buffering", 0, 0);
        await Loaded(guest.Client, players: 3, watching: 2, ready: 1);
        await Report(owner.Client, "paused", 0, 0);
        await Loaded(guest.Client, players: 3, watching: 2, ready: 2);
        await Loaded(elsewhere.Client, players: 1, watching: 1, ready: 1);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.PostAsJsonAsync(url + "ready", new { VideoUrl = "plex/100-1-00.mp4" })).StatusCode);

        // A pick reaches this instance only, and stays until changed.
        await Post(owner.Client, "choose", new { VideoUrl = link, Kind = "subtitles", Track = (long?)FakePlex.SubtitleFile });
        await Post(owner.Client, "choose", new { VideoUrl = link, Kind = "sound", Track = (long?)FakePlex.SoundTrack });
        var picked = Assert.Single((await Report(guest.Client, "paused", 60, 0)).GetProperty("Screens").EnumerateArray());
        Assert.Equal(FakePlex.SubtitleFile, picked.GetProperty("Subtitles").GetProperty("Id").GetInt64());
        Assert.Equal(JsonValueKind.Null, picked.GetProperty("Subtitles").GetProperty("Index").ValueKind);
        Assert.Equal(1, picked.GetProperty("Sound").GetProperty("Index").GetInt32());
        var there = Assert.Single((await Report(elsewhere.Client, "playing", 1, 0)).GetProperty("Screens").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, there.GetProperty("Subtitles").ValueKind);
        await Post(owner.Client, "choose", new { VideoUrl = link, Kind = "subtitles", Track = (long?)null });
        view = await Post(owner.Client, "view", new { VideoUrl = link });
        Assert.Equal(JsonValueKind.Null, view.GetProperty("Subtitle").ValueKind);
        Assert.Equal(FakePlex.SoundTrack, view.GetProperty("Sound").GetInt64());

        // Not a track of this kind, not a kind, not a state.
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.PostAsJsonAsync(url + "choose", new { VideoUrl = link, Kind = "subtitles", Track = FakePlex.SoundTrack })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Client.PostAsJsonAsync(url + "choose", new { VideoUrl = link, Kind = "x" })).StatusCode);
        Assert.Empty((await Report(guest.Client, "dancing", 0, 0)).GetProperty("Screens").EnumerateArray());
    }

    [Fact]
    public async Task The_owner_picks_a_quality_for_everyone()
    {
        using var fake = new FakePlex();
        using var factory = new DorkNetServerFactory();
        using var app = Host(factory, fake);
        var links = app.Services.GetRequiredService<PlexLinks>();
        const long title = ConvertedMovie + 1;
        var original = links.Create(title);
        async Task<(HttpClient Client, long Id)> Player()
        {
            var client = app.CreateClient();
            var player = await GameClientSessionFactory.CreateAsync(client, factory.ApexDomain);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", player.AccessToken);
            return (client, player.PlayerId);
        }
        var (owner, guest) = (await Player(), await Player());
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            var room = new RoomEntity { Name = "Cinema", CreatorPlayerId = owner.Id };
            db.Rooms.Add(room);
            await db.SaveChangesAsync();
            var presence = app.Services.GetRequiredService<PlayerPresenceService>();
            foreach (var id in new[] { owner.Id, guest.Id })
            {
                presence.SetRoom(id, new RoomInstanceDto { RoomId = room.Id, RoomInstanceId = 7, PhotonRoomId = "here", IsPrivate = true });
                presence.MarkActive(id);
            }
        }
        Task<HttpResponseMessage> Send(HttpClient client, string path, object body) =>
            client.PostAsJsonAsync($"http://api.{factory.ApexDomain}/api/plex/v1/room/{path}", body);
        async Task<JsonElement> View(string url) =>
            await (await Send(owner.Client, "view", new { VideoUrl = url })).Content.ReadFromJsonAsync<JsonElement>();

        var view = await View(original);
        Assert.Equal(0, view.GetProperty("Quality").GetInt32());
        Assert.Equal(["Original (720p, 5 Mbps)", "720p, 4 Mbps", "720p, 3 Mbps", "480p, 1.5 Mbps"],
            view.GetProperty("Qualities").EnumerateArray().Select(q => q.GetProperty("Title").GetString()));

        // Only the owner, only what was offered, and only with a live link.
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(guest.Client, "quality", new { VideoUrl = original, Kbps = 3000 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(owner.Client, "quality", new { VideoUrl = original, Kbps = 12000 })).StatusCode);
        var expired = links.Create(new PlexLink(title, 0, DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds()));
        Assert.Equal(HttpStatusCode.NotFound, (await Send(owner.Client, "quality", new { VideoUrl = expired, Kbps = 3000 })).StatusCode);

        await Send(owner.Client, "choose", new { VideoUrl = original, Kind = "subtitles", Track = FakePlex.SubtitleFile });
        var answer = await (await Send(owner.Client, "quality", new { VideoUrl = original, Kbps = 3000 })).Content.ReadFromJsonAsync<JsonElement>();
        var smaller = answer.GetProperty("Url").GetString()!;
        Assert.Equal(links.Open(original)!.Value with { Kbps = 3000 }, links.Open(smaller));
        Assert.Null(links.Open(smaller.Replace("-3000-", "-4000-")));

        // Nothing follows this video, in whatever quality.
        await Send(owner.Client, "autoplay", new { VideoUrl = original, On = false });
        await Send(owner.Client, "quality", new { VideoUrl = original, Kbps = 3000 });
        Assert.False((await View(smaller)).GetProperty("Autoplay").GetBoolean());
        await Send(owner.Client, "autoplay", new { VideoUrl = original, On = true });
        await Send(owner.Client, "quality", new { VideoUrl = original, Kbps = 3000 });
        Assert.True((await View(smaller)).GetProperty("Autoplay").GetBoolean());

        // The tracks in the file are gone; the picked subtitle file stays on.
        view = await View(smaller);
        Assert.Equal((3000, FakePlex.SubtitleFile), (view.GetProperty("Quality").GetInt32(), view.GetProperty("Subtitle").GetInt64()));
        Assert.Equal("Hebrew", Assert.Single(view.GetProperty("Subtitles").EnumerateArray()).GetProperty("Title").GetString());
        Assert.Empty(view.GetProperty("Sounds").EnumerateArray());

        // Everyone gets the conversion, also players who could open the original.
        using var video = new HttpRequestMessage(HttpMethod.Get, $"http://cdn.{factory.ApexDomain}/video/{smaller}?original=1");
        video.Headers.Range = new RangeHeaderValue(4, 7);
        var piece = await app.CreateClient().SendAsync(video);
        Assert.Equal("ftyp", await piece.Content.ReadAsStringAsync());
        Assert.Contains(fake.Requests, r => r.Contains("start.m3u8") && r.Contains("maxVideoBitrate=3000") && r.Contains("videoResolution=1280x720"));

        // And back.
        answer = await (await Send(owner.Client, "quality", new { VideoUrl = smaller, Kbps = 0 })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(original, answer.GetProperty("Url").GetString());
    }

    // ── What comes next ──────────────────────────────────────────────────

    [Fact]
    public async Task Each_player_goes_on_where_they_left_off()
    {
        using var fake = new FakePlex();
        using var factory = new DorkNetServerFactory();
        using var app = Host(factory, fake);
        var cinema = await Cinema.OpenAsync(app, factory);
        var (owner, guest) = (await cinema.EnterAsync(owner: true), await cinema.EnterAsync(owner: false));
        async Task<string[]> Continue(Viewer v) =>
            [.. (await v.Get("continue")).GetProperty("Items").EnumerateArray().Select(i => $"{i.GetProperty("Title").GetString()}: {i.GetProperty("Detail").GetString()}")];
        async Task<int> Position(Viewer v, long title) => (await v.Get($"items/{title}")).GetProperty("Position").GetInt32();
        var pilot = cinema.Links.Create(FakePlex.Episode);

        await owner.Report(pilot, "playing", 5); // only a look
        await owner.Report(pilot, "loading", 700);
        Assert.Empty(await Continue(owner));

        await owner.Report(pilot, "playing", 600);
        await owner.Report(pilot, "playing", 603); // too close to save again
        Assert.Equal(["A Show: S1 E1, 12 min left"], await Continue(owner));
        Assert.Equal((600, 0), (await Position(owner, FakePlex.Episode), await Position(guest, FakePlex.Episode)));
        Assert.Empty(await Continue(guest));
        await owner.Report(pilot, "paused", 120); // back is a place too
        Assert.Equal(120, await Position(owner, FakePlex.Episode));

        // Seen: the show goes on with the next one, across seasons, and ends.
        await owner.Report(pilot, "playing", 1300);
        Assert.Equal(["A Show: Next: S1 E2"], await Continue(owner));
        Assert.Equal(0, await Position(owner, FakePlex.Episode));
        await owner.Report(cinema.Links.Create(FakePlex.Episode + 1), "playing", 1300);
        Assert.Equal(["A Show: Next: S2 E1"], await Continue(owner));
        await owner.Report(cinema.Links.Create(FakePlex.LaterEpisode), "playing", 1300);
        Assert.Empty(await Continue(owner));

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        Assert.Equal(3, await db.PlexProgress.CountAsync(p => p.PlayerId == owner.Id));
        await PlayerAccountPurge.PurgeAsync(db, owner.Id, guest.Id);
        Assert.False(await db.PlexProgress.AnyAsync());
    }

    [Fact]
    public async Task Each_player_has_a_history_of_their_own()
    {
        using var fake = new FakePlex();
        using var factory = new DorkNetServerFactory();
        using var app = Host(factory, fake);
        var cinema = await Cinema.OpenAsync(app, factory);
        var (owner, guest) = (await cinema.EnterAsync(owner: true), await cinema.EnterAsync(owner: false));
        async Task<string[]> History(Viewer v) =>
            [.. (await v.Get("history")).GetProperty("Items").EnumerateArray().Select(i => $"{i.GetProperty("Title").GetString()}: {i.GetProperty("Detail").GetString()}")];

        Assert.Empty(await History(owner));
        await owner.Report(cinema.Links.Create(FakePlex.Episode), "playing", 1300);
        await owner.Report(cinema.Links.Create(FakePlex.Episode + 1), "playing", 600);
        await guest.Report(cinema.Links.Create(DirectMovie), "playing", 40); // of 24 seconds

        // Every episode by itself, also those "Continue watching" leaves out.
        Assert.Equal(["A Show: S1 E2, 12 min left", "A Show: S1 E1, watched"], await History(owner));
        Assert.Equal(["Direct File: Watched"], await History(guest));
        await owner.Report(cinema.Links.Create(FakePlex.Episode), "paused", 120); // once more
        Assert.Equal(["A Show: S1 E1, 20 min left", "A Show: S1 E2, 12 min left"], await History(owner));

        await Allow(app.Services, guest.Id, admin: false, plex: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.Client.GetAsync(guest.Api + "history")).StatusCode);
    }

    [Fact]
    public async Task Owners_can_let_everyone_control_what_is_on()
    {
        using var fake = new FakePlex();
        using var factory = new DorkNetServerFactory();
        using var app = Host(factory, fake);
        var cinema = await Cinema.OpenAsync(app, factory);
        var (owner, guest) = (await cinema.EnterAsync(owner: true), await cinema.EnterAsync(owner: false));
        var elsewhere = await cinema.EnterAsync(owner: false, instance: "there");
        var link = cinema.Links.Create(ConvertedMovie + 1);
        async Task<(bool Owner, bool Everyone)> Control(Viewer v) =>
            await v.Get("room/control") is var c ? (c.GetProperty("Owner").GetBoolean(), c.GetProperty("Everyone").GetBoolean()) : default;
        async Task Pick(Viewer v, HttpStatusCode expected)
        {
            Assert.Equal(expected, await v.Status("room/choose", new { VideoUrl = link, Kind = "subtitles", Track = FakePlex.SubtitleFile }));
            Assert.Equal(expected, await v.Status("room/quality", new { VideoUrl = link, Kbps = 3000 }));
            Assert.Equal(expected, await v.Status("room/subtitles/search", new { VideoUrl = link, Language = "en" }));
        }

        Assert.Equal(((true, false), (false, false)), (await Control(owner), await Control(guest)));
        await Pick(guest, HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.Forbidden, await guest.Status("room/control", new { Everyone = true }));

        await owner.Post("room/control", new { Everyone = true });
        Assert.Equal(((true, true), (false, true), (false, false)), (await Control(owner), await Control(guest), await Control(elsewhere)));
        await Pick(guest, HttpStatusCode.OK);
        await Pick(elsewhere, HttpStatusCode.Forbidden);
        // What plays stays with the owners, and so does the switch.
        Assert.Equal(HttpStatusCode.Forbidden, await guest.Status("room/control", new { Everyone = false }));
        Assert.Equal(HttpStatusCode.Forbidden, await guest.Status("room/autoplay", new { VideoUrl = link, On = false }));
        Assert.Equal(HttpStatusCode.Forbidden, await guest.Status("room/queue/edit", new { Entry = "x", Change = "remove" }));
        Assert.Equal("suggested", (await guest.Post("room/queue", new { Title = DirectMovie })).GetProperty("Result").GetString());

        await owner.Post("room/control", new { Everyone = false });
        await Pick(guest, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Subtitles_found_online_are_added_and_picked()
    {
        using var fake = new FakePlex();
        using var factory = new DorkNetServerFactory();
        var clock = new Clock { Now = DateTimeOffset.UtcNow };
        using var app = Host(factory, fake, clock);
        var cinema = await Cinema.OpenAsync(app, factory);
        var (owner, second) = (await cinema.EnterAsync(owner: true), await cinema.EnterAsync(owner: true, instance: "there"));
        var link = cinema.Links.Create(DirectMovie);
        Task<HttpStatusCode> Search(string language) => owner.Status("room/subtitles/search", new { VideoUrl = link, Language = language });
        Task<HttpStatusCode> Add(Viewer v, long id) => v.Status("room/subtitles/add", new { VideoUrl = link, Id = id });

        // Plex breaks on three-letter codes, and nothing else goes to it.
        foreach (var bad in new[] { "eng", "EN", "e&", "" }) Assert.Equal(HttpStatusCode.BadRequest, await Search(bad));
        Assert.Equal(HttpStatusCode.NotFound, await owner.Status("room/subtitles/search", new { VideoUrl = "plex/100-1-00.mp4", Language = "en" }));
        Assert.Equal(HttpStatusCode.NotFound, await Add(owner, FakePlex.FoundSubtitles)); // nobody searched
        Assert.DoesNotContain(fake.Requests, r => r.Contains("/subtitles?"));

        var found = (await owner.Post("room/subtitles/search", new { VideoUrl = link, Language = "nl" })).GetProperty("Found").EnumerateArray().ToList();
        Assert.Equal(["Direct.File.1080p.BluRay: OpenSubtitles", "Direct.File.WEB: OpenSubtitles, with sound descriptions"], // no picture formats
            found.Select(f => $"{f.GetProperty("Name").GetString()}: {f.GetProperty("Detail").GetString()}"));
        Assert.Contains(fake.Requests, r => r.EndsWith($"/library/metadata/{DirectMovie}/subtitles?language=nl&hearingImpaired=0&forced=0"));

        // Only what was found, and only where it was.
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (await Add(owner, FakePlex.SoundTrack), await Add(second, FakePlex.FoundSubtitles)));
        async Task<(string? Adding, bool Failed, long? Picked)> Look(Viewer v)
        {
            clock.Now += TimeSpan.FromSeconds(3);
            var view = await v.Post("room/view", new { VideoUrl = link });
            var (adding, picked) = (view.GetProperty("Adding"), view.GetProperty("Subtitle"));
            return (adding.ValueKind == JsonValueKind.Null ? null : adding.GetProperty("Language").GetString(),
                adding.ValueKind != JsonValueKind.Null && adding.GetProperty("Failed").GetBoolean(), picked.ValueKind == JsonValueKind.Null ? null : picked.GetInt64());
        }

        // Plex takes its time, and everyone in the room sees that it does.
        Assert.Equal(HttpStatusCode.OK, await Add(owner, FakePlex.FoundSubtitles));
        Assert.Equal(("nl", false, null), await Look(owner));
        Assert.Equal((null, false, null), await Look(second));

        // Picking something else meanwhile is the last word.
        await owner.Post("room/choose", new { VideoUrl = link, Kind = "subtitles", Track = (long?)null });
        fake.FinishDownload();
        Assert.Equal((null, false, null), await Look(owner));

        // Once Plex is done, a viewer's report is enough to turn them on.
        fake.ForgetDownload();
        Assert.Equal(HttpStatusCode.OK, await Add(owner, FakePlex.FoundSubtitles));
        fake.FinishDownload();
        await owner.Report(link, "playing", 5);
        Assert.Equal((null, false, FakePlex.AddedSubtitles), await Look(owner));
        Assert.Equal((null, false, null), await Look(second));
        var added = (await owner.Post("room/view", new { VideoUrl = link })).GetProperty("Subtitles").EnumerateArray().Last();
        Assert.Equal(("Dutch", "Direct.File.1080p.BluRay, OpenSubtitles"), (added.GetProperty("Title").GetString(), added.GetProperty("Detail").GetString()));
        var file = await app.CreateClient().GetAsync($"http://cdn.{factory.ApexDomain}/video/{link}/subtitles/{FakePlex.AddedSubtitles}");
        Assert.Equal("added", await file.Content.ReadAsStringAsync());

        // Some never come. That shows for a while, and what was on stays on.
        Assert.Equal(HttpStatusCode.OK, await Add(owner, FakePlex.FoundSubtitles + 1));
        Assert.Equal(("nl", false, FakePlex.AddedSubtitles), await Look(owner));
        clock.Now += TimeSpan.FromMinutes(2);
        Assert.Equal(("nl", true, FakePlex.AddedSubtitles), await Look(owner));
    }

    [Theory]
    [InlineData("English", null, false, false, "English", "")]
    [InlineData("English", "SDH", false, false, "English, with sound descriptions", "")]
    [InlineData("English", "Forced", false, true, "English, foreign parts only", "")]
    [InlineData("English", "english", true, false, "English, with sound descriptions", "")]
    [InlineData("English", "Commentary", false, false, "English", "Commentary")]
    [InlineData(null, "Signs & Songs", false, false, "Unknown language", "Signs & Songs")]
    public void Subtitles_have_names_people_understand(string? language, string? name, bool hearing, bool forced, string title, string detail)
    {
        var stream = new { id = 5, streamType = 3, index = 2, codec = "srt", language, title = name, hearingImpaired = hearing, forced, extendedDisplayTitle = "SDH SRT (English)" };
        var item = PlexItem.Read(JsonSerializer.SerializeToElement(new { type = "movie", ratingKey = "1", Media = new[] { new { Part = new[] { new { key = "/library/parts/1/file", Stream = new[] { stream, stream } } } } } }), 1)!;
        var track = item.Media[0].Streams[0];
        Assert.Equal((title, detail), (track.Title, track.Detail));
    }

    [Theory]
    [InlineData("עברית", "he", "Hebrew")]
    [InlineData("日本語", "ja", "Japanese")]
    [InlineData("Français", "fr", "French")]
    [InlineData("Português (Brasil)", "pt-BR", "Portuguese (Brazil)")]
    [InlineData("Klingon", "not a tag", "Klingon")]
    [InlineData("Klingon", "qqq", "Klingon")]
    [InlineData("Klingon", null, "Klingon")]
    public void Languages_have_english_names(string language, string? languageTag, string name)
    {
        object Stream(int id, int streamType) => new { id, streamType, index = id, codec = "srt", language, languageTag, title = language, extendedDisplayTitle = $"{language} (AAC Stereo)" };
        var item = PlexItem.Read(JsonSerializer.SerializeToElement(new { type = "movie", ratingKey = "1", Media = new[] { new { Part = new[] { new { key = "/library/parts/1/file", Stream = new[] { Stream(1, 2), Stream(2, 3) } } } } } }), 1)!;
        Assert.Equal(new[] { ($"{name} (AAC Stereo)", ""), (name, "") }, item.Media[0].Streams.Select(s => (s.Title, s.Detail)));
    }

    [Fact]
    public void Nobody_does_more_than_allowed()
    {
        var clock = new Clock();
        using var rooms = new PlexRooms(null!, clock, NullLogger<PlexRooms>.Instance);
        bool Again(long player) => rooms.Allow("search", player, most: 2, per: TimeSpan.FromHours(1));

        Assert.Equal((true, true, false, true), (Again(1), Again(1), Again(1), Again(2)));
        clock.Now += TimeSpan.FromHours(1);
        Assert.True(Again(1));
    }

    [Fact]
    public async Task The_next_episode_is_started_by_one_owner()
    {
        using var fake = new FakePlex();
        using var factory = new DorkNetServerFactory();
        var clock = new Clock { Now = DateTimeOffset.UtcNow };
        using var app = Host(factory, fake, clock);
        var cinema = await Cinema.OpenAsync(app, factory);
        var (owner, second, guest) = (await cinema.EnterAsync(owner: true), await cinema.EnterAsync(owner: true), await cinema.EnterAsync(owner: false));
        var pilot = cinema.Links.Create(new PlexLink(FakePlex.Episode, 0, DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()));
        const string following = "A Show · S1 E2 · Second";

        // Everyone hears of it in the last minute, if an owner is there to start it.
        Assert.Null(await guest.Report(pilot, "playing", 1310));
        await owner.Report(pilot, "playing", 100);
        Assert.Equal(following, await guest.Report(pilot, "playing", 1310));
        Assert.Null(await guest.Report(pilot, "playing", 1200));
        Assert.Equal(following, (await owner.Post("room/view", new { VideoUrl = pilot })).GetProperty("Next").GetProperty("Title").GetString());

        // Unless an owner would rather stay.
        Assert.Equal(HttpStatusCode.Forbidden, await guest.Status("room/autoplay", new { VideoUrl = pilot, On = false }));
        await owner.Post("room/autoplay", new { VideoUrl = pilot, On = false });
        Assert.False((await owner.Post("room/view", new { VideoUrl = pilot })).GetProperty("Autoplay").GetBoolean());
        Assert.Null(await guest.Report(pilot, "playing", 1311));
        Assert.Null(await second.Next(pilot));
        await owner.Post("room/autoplay", new { VideoUrl = pilot, On = true });

        await owner.Post("room/choose", new { VideoUrl = pilot, Kind = "subtitles", Track = (long?)FakePlex.SubtitleFile });
        Assert.Null(await guest.Next(pilot));
        var given = (await Task.WhenAll(Enumerable.Range(0, 8).Select(i => (i % 2 == 0 ? owner : second).Next(pilot)))).OfType<string>().ToList();
        var link = cinema.Links.Open(Assert.Single(given))!.Value;
        Assert.Equal(FakePlex.Episode + 1, link.Title);
        // The subtitles stay on.
        Assert.Equal(FakePlex.SubtitleFile, (await owner.Post("room/view", new { VideoUrl = given[0] })).GetProperty("Subtitle").GetInt64());

        // Without library access the room goes on only as long as the link given to it lasts.
        await Allow(app.Services, owner.Id, admin: false, plex: false);
        var expires = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds();
        var bounded = cinema.Links.Create(new PlexLink(FakePlex.Episode, 0, expires));
        Assert.Equal(expires, cinema.Links.Open(await owner.Next(bounded))!.Value.Expires);
        var expired = cinema.Links.Create(new PlexLink(FakePlex.Episode, 0, DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds()));
        Assert.Null(await owner.Next(expired));
        Assert.NotNull(cinema.Links.Open(await second.Next(expired)));
        // Nor is one given out again to them.
        clock.Now += PlexRooms.TurnTime;
        Assert.Null(await owner.Next(expired));
        Assert.NotNull(cinema.Links.Open(await second.Next(expired)));

        Assert.Null(await second.Next(cinema.Links.Create(DirectMovie))); // nothing follows a film
        Assert.Equal(HttpStatusCode.NotFound, await owner.Status("room/next", new { VideoUrl = "plex/100-1-00.mp4" }));
    }

    [Fact]
    public async Task Owners_queue_titles_and_others_suggest_them()
    {
        using var fake = new FakePlex();
        using var factory = new DorkNetServerFactory();
        using var app = Host(factory, fake);
        var cinema = await Cinema.OpenAsync(app, factory);
        var (owner, guest) = (await cinema.EnterAsync(owner: true), await cinema.EnterAsync(owner: false));
        async Task<string> Add(Viewer v, long title) => (await v.Post("room/queue", new { Title = title })).GetProperty("Result").GetString()!;
        async Task<List<JsonElement>> Queue() => [.. (await owner.Post("room/view", new { })).GetProperty("Queue").EnumerateArray()];
        static string Show(List<JsonElement> queue) =>
            string.Join(", ", queue.Select(q => q.GetProperty("Title").GetString() + (q.GetProperty("Suggested").GetBoolean() ? "?" : "")));
        async Task Change(string title, string change) => await owner.Post("room/queue/edit", new
        {
            Entry = (await Queue()).Single(q => q.GetProperty("Title").GetString() == title).GetProperty("Id").GetString(), Change = change,
        });
        async Task<int> Waiting(Viewer v) => (await v.Get("room/suggestions")).GetProperty("Count").GetInt32();

        Assert.Equal(("added", "there"), (await Add(owner, DirectMovie), await Add(owner, DirectMovie)));
        Assert.Equal(("suggested", "there"), (await Add(guest, ConvertedMovie), await Add(guest, ConvertedMovie)));
        Assert.Equal((1, 0), (await Waiting(owner), await Waiting(guest)));
        Assert.Equal("added", await Add(owner, FakePlex.Episode));
        Assert.Equal("Direct File, A Show · S1 E1 · Pilot, Needs Converting?", Show(await Queue()));
        await Allow(app.Services, guest.Id, admin: false, plex: false);
        Assert.Equal(HttpStatusCode.Forbidden, await guest.Status("room/queue", new { Title = DirectMovie }));
        await Allow(app.Services, guest.Id, admin: false, plex: true);
        Assert.Equal(HttpStatusCode.NotFound, await owner.Status("room/queue", new { Title = FakePlex.Show }));
        Assert.Equal(HttpStatusCode.Forbidden, await guest.Status("room/queue/edit", new { Entry = "x", Change = "remove" }));
        Assert.Equal(["Direct File", "A Show · S1 E1 · Pilot"], // what's suggested is between them and the owners
            (await guest.Post("room/view", new { })).GetProperty("Queue").EnumerateArray().Select(q => q.GetProperty("Title").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, await owner.Status("room/queue/edit", new { Entry = "x", Change = "shuffle" }));

        // A suggestion waits for the owner; enough of them is enough.
        Assert.Equal(("suggested", "suggested", "full"),
            (await Add(guest, ConvertedMovie + 1), await Add(guest, FakePlex.Episode + 1), await Add(guest, FakePlex.LaterEpisode)));
        await Change("Another", "remove");
        await Change("A Show · S1 E2 · Second", "remove");
        await Change("Needs Converting", "accept");
        await Change("A Show · S1 E1 · Pilot", "first");
        Assert.Equal("A Show · S1 E1 · Pilot, Direct File, Needs Converting", Show(await Queue()));
        Assert.Equal(0, await Waiting(owner));

        // Nothing is on: only a press starts it. Then each follows the last,
        // the queue before the next episode.
        Assert.Null(await owner.Next("", now: false));
        Assert.Null(await guest.Next("", now: true));
        var first = await owner.Next("", now: true);
        Assert.Equal(FakePlex.Episode, cinema.Links.Read(first));
        await owner.Report(first!, "playing", 100);
        Assert.Equal("Direct File", await guest.Report(first!, "playing", 1310));
        var film = await owner.Next(first!);
        Assert.Equal(DirectMovie, cinema.Links.Read(film));
        Assert.Equal("Needs Converting", Show(await Queue()));
        Assert.Equal(ConvertedMovie, cinema.Links.Read(await owner.Next(film!, now: true)));
        Assert.Empty(await Queue());
    }

    // ── YouTube ──────────────────────────────────────────────────────────

    private const string Clip = "dQw4w9WgXcQ", OtherClip = "-_kE-bpKQzA";

    [Theory]
    [InlineData(Clip, true)]
    [InlineData(OtherClip, true)]
    [InlineData("dQw4w9WgXcR", false)] // its last character has bits to spare
    [InlineData("dQw4w9WgXc", false)]
    [InlineData("dQw4w9WgXcQQ", false)]
    [InlineData("dQw4w9 gXcQ", false)]
    [InlineData("../../../ab", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_youtube_ids_get_a_link(string? id, bool valid)
    {
        var clock = new Clock();
        var links = new PlexLinks(Config(), clock);
        var link = links.CreateVideo(id);
        Assert.Equal(valid, link is not null);
        if (link is null) return;

        Assert.Matches($@"^youtube/{id}-\d+-[0-9a-f]{{20}}\.mp4$", link);
        Assert.Equal(id, links.Open(link)!.Value.Video);
        Assert.Null(links.Open(link.Replace(id!, "AAAAAAAAAAA")));
        Assert.Null(links.Open(link.Replace("youtube/", "plex/")));
        Assert.Null(links.Open(links.Create(DirectMovie).Replace("plex/", "youtube/")));
        clock.Now += PlexLinks.Lifetime;
        Assert.Null(links.Open(link));
        Assert.Equal(id, links.Open(link, allowExpired: true)!.Value.Video);
    }

    [Fact]
    public async Task Owners_play_youtube_videos_without_a_plex_server()
    {
        using var factory = new DorkNetServerFactory();
        using var app = factory.WithWebHostBuilder(_ => { });
        var cinema = await Cinema.OpenAsync(app, factory);
        var (owner, guest) = (await cinema.EnterAsync(owner: true), await cinema.EnterAsync(owner: false));
        async Task Turn(bool off)
        {
            using var scope = app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ServerSettingsService>().SetYouTubeDisabledAsync(off);
        }

        var status = await guest.Get("status");
        Assert.Equal((false, true), (status.GetProperty("Enabled").GetBoolean(), status.GetProperty("YouTube").GetBoolean()));
        Assert.Equal(HttpStatusCode.Forbidden, await guest.Status("room/youtube", new { Video = Clip, Name = "A" }));
        Assert.Equal(HttpStatusCode.Forbidden, await guest.Status("room/queue", new { Video = Clip, Name = "A" }));
        Assert.Equal(HttpStatusCode.BadRequest, await owner.Status("room/youtube", new { Video = "nothing", Name = "A" }));
        Assert.Equal(HttpStatusCode.NotFound, await owner.Status("room/queue", new { Title = DirectMovie }));

        var play = await owner.Post("room/youtube", new { Video = Clip, Name = " A  song\n· live " + new string('x', 200) });
        var link = play.GetProperty("Url").GetString()!;
        var name = play.GetProperty("Title").GetString()!;
        Assert.StartsWith("A song · live xxx", name);
        Assert.Equal(120, name.Length);
        Assert.Equal(name, (await guest.Post("nowplaying", new { VideoUrl = link })).GetProperty("Title").GetString());

        // Everyone sees who watches it; there's nothing to pick.
        Assert.Null(await owner.Report(link, "playing", 100));
        await guest.Report(link, "failed", 0);
        var view = await guest.Post("room/view", new { VideoUrl = link });
        Assert.Equal(["failed", "playing"], view.GetProperty("Players").EnumerateArray().Select(p => p.GetProperty("State").GetString()).Order());
        foreach (var none in new[] { "Subtitles", "Sounds", "Qualities", "Queue" }) Assert.Equal(0, view.GetProperty(none).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, await owner.Status("room/quality", new { VideoUrl = link, Kbps = 0 }));
        Assert.Equal(HttpStatusCode.NotFound, await owner.Status("room/choose", new { VideoUrl = link, Kind = "sound", Track = (long?)null }));
        // Nobody waits for the one who can't play it.
        var ready = await owner.Post("room/ready", new { VideoUrl = link });
        Assert.Equal((2, 1, 1), (ready.GetProperty("Players").GetInt32(), ready.GetProperty("Watching").GetInt32(), ready.GetProperty("Ready").GetInt32()));

        Assert.Equal("added", (await owner.Post("room/queue", new { Video = OtherClip, Name = "Next one" })).GetProperty("Result").GetString());
        Assert.Equal("there", (await owner.Post("room/queue", new { Video = OtherClip, Name = "Again" })).GetProperty("Result").GetString());
        Assert.Equal("Next one", await guest.Report(link, "playing", 1310));

        // While it's off, nothing new starts.
        await Turn(off: true);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Client.GetAsync(guest.Api + "status")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await owner.Status("room/youtube", new { Video = Clip, Name = "A" }));
        await Turn(off: false);

        var next = await owner.Next(link);
        Assert.Equal(OtherClip, cinema.Links.Open(next)!.Value.Video);
        Assert.Equal("Next one", (await guest.Post("nowplaying", new { VideoUrl = next })).GetProperty("Title").GetString());
        Assert.Equal(0, (await owner.Post("room/view", new { VideoUrl = next })).GetProperty("Queue").GetArrayLength());
    }

    [Fact]
    public async Task Titles_and_youtube_videos_share_a_queue()
    {
        using var fake = new FakePlex();
        using var factory = new DorkNetServerFactory();
        using var app = Host(factory, fake);
        var cinema = await Cinema.OpenAsync(app, factory);
        var owner = await cinema.EnterAsync(owner: true);
        await owner.Post("room/queue", new { Video = Clip, Name = "A song" });
        await owner.Post("room/queue", new { Title = DirectMovie });
        async Task<IEnumerable<string?>> Queue() =>
            (await owner.Post("room/view", new { })).GetProperty("Queue").EnumerateArray().Select(q => q.GetProperty("Title").GetString()).ToList();
        async Task Turn(bool off)
        {
            using var scope = app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ServerSettingsService>().SetYouTubeDisabledAsync(off);
        }

        Assert.Equal(["A song", "Direct File"], await Queue());
        await Turn(off: true);
        Assert.Equal(["Direct File"], await Queue());
        Assert.Equal(HttpStatusCode.Forbidden, await owner.Status("room/youtube", new { Video = Clip, Name = "A" }));
        await Turn(off: false);

        var first = await owner.Next("", now: true);
        Assert.Equal(Clip, cinema.Links.Open(first)!.Value.Video);
        Assert.Equal(DirectMovie, cinema.Links.Read(await owner.Next(first!)));
        Assert.Empty(await Queue());
        // A video leaves nothing in the library's history.
        await owner.Report(first!, "playing", 600);
        Assert.Equal(0, (await owner.Get("history")).GetProperty("Total").GetInt32());
        Assert.DoesNotContain(fake.Requests, r => r.Contains(NumberOf(Clip)));
    }

    private static string NumberOf(string id) => YouTubeId.Number(id)!.Value.ToString();

    [Fact]
    public void The_next_link_is_given_again_when_nobody_used_it()
    {
        var clock = new Clock();
        using var rooms = new PlexRooms(null!, clock, NullLogger<PlexRooms>.Instance);
        var (given, other) = (new PlexPlay("a", "A"), new PlexPlay("b", "B"));

        Assert.Equal(given, rooms.TakeTurn("here", "1", given, "entry")?.Play);
        Assert.Null(rooms.TakeTurn("here", "1", other));
        Assert.Equal(other, rooms.TakeTurn("there", "1", other)?.Play);
        clock.Now += PlexRooms.TurnTime;
        // Whoever comes later gets what was given out, not what they brought.
        var again = rooms.TakeTurn("here", "1", other);
        Assert.Equal((given, "entry"), (again!.Play, again.Entry));

        // With nothing on, two who press at once start one thing.
        Assert.True(rooms.TakeIdleTurn("here"));
        Assert.False(rooms.TakeIdleTurn("here"));
        clock.Now += PlexRooms.IdleTurnTime;
        Assert.True(rooms.TakeIdleTurn("here"));

        // Nobody's change to the queue is lost.
        Parallel.For(0, 200, i => rooms.EditQueue("here", q => [.. q, new PlexQueued($"{i}", i, 0, false)]));
        Assert.Equal(200, rooms.Queue("here").Count);
    }

    [Fact]
    public void Picks_at_the_same_time_all_count()
    {
        var clock = new Clock();
        using var rooms = new PlexRooms(null!, clock, NullLogger<PlexRooms>.Instance);
        var link = new PlexLink(DirectMovie, 0, 0);
        var (subtitles, sound) = (new PlexTrack(1, 3), new PlexTrack(2, 1));
        for (var i = 0; i < 200; i++)
        {
            rooms.Choose("here", link, _ => new PlexChoice(null, null));
            Parallel.Invoke(() => rooms.Choose("here", link, c => c with { Subtitles = subtitles }), () => rooms.Choose("here", link, c => c with { Sound = sound }));
            Assert.Equal((subtitles, sound), (rooms.Choice("here", link).Subtitles, rooms.Choice("here", link).Sound));
        }

        // Subtitles that arrive after someone picked others change nothing.
        rooms.SetAdding("here", link, "nl", []);
        var adding = rooms.TakeLook("here", link)!;
        rooms.Choose("here", link, c => c with { Subtitles = null, Adding = null });
        rooms.Added("here", link, adding, subtitles);
        Assert.Null(rooms.Choice("here", link).Subtitles);

        rooms.SetAdding("here", link, "nl", []);
        rooms.Added("here", link, rooms.TakeLook("here", link)!, subtitles);
        Assert.Equal((subtitles, sound, null), (rooms.Choice("here", link).Subtitles, rooms.Choice("here", link).Sound, rooms.Adding("here", link)));
    }

    [Fact]
    public void A_place_is_saved_when_it_changed_or_the_end_is_reached()
    {
        using var rooms = new PlexRooms(null!, TimeProvider.System, NullLogger<PlexRooms>.Instance);
        Assert.False(rooms.Moved(1, "a", 7, 10, watched: false));
        Assert.True(rooms.Moved(1, "a", 7, 110, watched: false));
        Assert.True(rooms.Moved(1, "a", 7, 110, watched: false)); // it wasn't stored
        rooms.Saved(1, "a", 7, 110, watched: false);
        Assert.False(rooms.Moved(1, "a", 7, 113, watched: false));
        Assert.True(rooms.Moved(1, "b", 7, 113, watched: false)); // another server's title
        Assert.True(rooms.Moved(1, "a", 7, 115, watched: true));
        rooms.Saved(1, "a", 7, 115, watched: true);
        Assert.False(rooms.Moved(1, "a", 7, 120, watched: true));
    }

    [Fact]
    public async Task What_is_remembered_as_saved_was_stored_last()
    {
        using var rooms = new PlexRooms(null!, TimeProvider.System, NullLogger<PlexRooms>.Instance);
        var (stored, slow) = (new List<int>(), new TaskCompletionSource());
        Task Save(int position, Task until) => rooms.SavePlaceAsync(1, "a", 7, position, watched: false, async () =>
        {
            stored.Add(position);
            await until;
            return false;
        }, default);

        var first = Save(100, slow.Task);
        var second = Save(200, Task.CompletedTask);
        Assert.Equal([100], stored); // the second waits
        slow.SetResult();
        await Task.WhenAll(first, second);
        await Save(100, Task.CompletedTask); // back, and paused there
        Assert.Equal([100, 200, 100], stored);

        // Nothing is remembered of a place that couldn't be stored.
        await rooms.SavePlaceAsync(1, "a", 8, 100, watched: false, () => Task.FromResult<bool?>(null), default);
        Assert.True(rooms.Moved(1, "a", 8, 100, watched: false));
    }

    [Fact]
    public void A_long_audit_reason_is_cut_between_characters()
    {
        var most = new string('a', 512);
        Assert.Equal(most, PlexAccounts.Shortened(most));
        Assert.Equal(most[..511] + "…", PlexAccounts.Shortened(most + "a"));
        Assert.Equal(most[..510] + "…", PlexAccounts.Shortened(most[..510] + "😀b"));
    }

    /// <summary>A room with people in it who may use the library.</summary>
    private sealed class Cinema(WebApplicationFactory<Program> app, string apex, long roomId)
    {
        public PlexLinks Links => app.Services.GetRequiredService<PlexLinks>();

        public static async Task<Cinema> OpenAsync(WebApplicationFactory<Program> app, DorkNetServerFactory factory)
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            var room = new RoomEntity { Name = "Cinema", CreatorPlayerId = 0 };
            db.Rooms.Add(room);
            await db.SaveChangesAsync();
            return new Cinema(app, factory.ApexDomain, room.Id);
        }

        public async Task<Viewer> EnterAsync(bool owner, string instance = "here")
        {
            var client = app.CreateClient();
            var player = await GameClientSessionFactory.CreateAsync(client, apex);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", player.AccessToken);
            await Allow(app.Services, player.PlayerId, admin: false, plex: true);
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
            if (owner) db.RoomRoles.Add(new RoomRoleEntity { RoomId = roomId, PlayerId = player.PlayerId, Role = RoomRoleRules.StoredCoOwner });
            await db.SaveChangesAsync();
            var presence = app.Services.GetRequiredService<PlayerPresenceService>();
            presence.SetRoom(player.PlayerId, new RoomInstanceDto { RoomId = roomId, RoomInstanceId = 7, PhotonRoomId = instance, IsPrivate = true });
            presence.MarkActive(player.PlayerId);
            return new Viewer(client, $"http://api.{apex}/api/plex/v1/", player.PlayerId);
        }
    }

    private sealed record Viewer(HttpClient Client, string Api, long Id)
    {
        public Task<JsonElement> Get(string path) => Client.GetFromJsonAsync<JsonElement>(Api + path);
        public async Task<HttpStatusCode> Status(string path, object body) => (await Client.PostAsJsonAsync(Api + path, body)).StatusCode;

        public async Task<JsonElement> Post(string path, object body)
        {
            var response = await Client.PostAsJsonAsync(Api + path, body);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        /// <summary>One video of 22 minutes; answers what follows it.</summary>
        public async Task<string?> Report(string video, string state, double at) =>
            Assert.Single((await Post("room/report", new { Screens = new[] { new { VideoUrl = video, State = state, Position = at, Drift = 0, AnyFormat = true, Length = 1320 } } }))
                .GetProperty("Screens").EnumerateArray()).GetProperty("Next").GetString();

        public async Task<string?> Next(string video, bool now = false) =>
            (await Post("room/next", new { VideoUrl = video, Now = now })).GetProperty("Url").GetString();
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    private static WebApplicationFactory<Program> Host(DorkNetServerFactory factory, FakePlex fake, Clock? clock = null) => factory.WithWebHostBuilder(b =>
    {
        foreach (var (k, v) in FakePlex.Settings) b.UseSetting(k, v);
        b.ConfigureServices(s =>
        {
            s.AddHttpClient(PlexService.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => fake.Handler);
            if (clock is not null) s.AddSingleton<TimeProvider>(clock);
        });
    });

    private static async Task Allow(IServiceProvider services, long playerId, bool admin, bool plex)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();
        var player = await db.Players.FindAsync(playerId);
        (player!.IsAdmin, player.CanUsePlex) = (admin, plex);
        await db.SaveChangesAsync();
    }

    private static async Task<(byte[] Body, HttpResponse Response)> Request(PlexService plex, PlexLinks links, string videoUrl,
        string? range = null, string host = "cdn.example.com", PlexConversions? conversions = null, string query = "")
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = "GET";
        ctx.Request.Host = new HostString(host);
        ctx.Request.QueryString = new QueryString(query);
        if (range is not null) ctx.Request.Headers.Range = range;
        var body = new MemoryStream();
        ctx.Response.Body = body;
        var controller = new PlexVideoController(plex, links,
            conversions ?? new PlexConversions(plex, NullLogger<PlexConversions>.Instance), NullLogger<PlexVideoController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = ctx },
        };
        await controller.Get(videoUrl["plex/".Length..], default);
        return (body.ToArray(), ctx.Response);
    }

    private static List<(string Type, int Offset)> Boxes(byte[] file)
    {
        var boxes = new List<(string, int)>();
        for (var o = 0; o < file.Length;)
        {
            var size = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(o));
            Assert.InRange(size, 8, file.Length - o);
            boxes.Add((Encoding.ASCII.GetString(file, o + 4, 4), o));
            o += size;
        }
        return boxes;
    }

    // moof(8) mfhd(16) traf(8) tfhd(16) tfdt(20) trun(8 + flags 4): count.
    private static int SampleCount(byte[] file, int moof) =>
        System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(moof + 8 + 16 + 8 + 16 + 20 + 12));

    private static IConfiguration Config(params (string, string)[] extra) => new ConfigurationBuilder()
        .AddInMemoryCollection(FakePlex.Settings.Concat(extra)
            .ToLookup(p => p.Item1, p => p.Item2).ToDictionary(g => g.Key, g => (string?)g.Last())).Build();

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>The parts of a Plex server the feature uses. Conversions
    /// answer with a short real HLS stream (data/plex-hls).</summary>
    private sealed class FakePlex : IHttpClientFactory, IDisposable
    {
        public const string Token = "plex-token-for-tests";
        public const long Show = 500, Season = 501, Episode = 502, LaterSeason = 510, LaterEpisode = 511, Specials = 520, Special = 521;
        public const long SoundTrack = 71, SubtitleTrack = 72, SubtitleFile = 73, FoundSubtitles = 9001, AddedSubtitles = 90;
        public static readonly (string, string)[] Settings =
        [
            ("Jwt:Secret", "plex-tests-secret-0000000000000000000000000000000000000000000000"),
            ("DorkNet:Plex:BaseUrl", "http://plex.internal:32400"),
            ("DorkNet:Plex:Token", Token),
        ];

        private static readonly string Media = Path.Combine(AppContext.BaseDirectory, "data", "plex-hls");
        private readonly HashSet<string> _decided = [], _sessions = [];
        private readonly List<string> _requests = [];
        private bool _downloading, _added; // Plex downloads subtitles after it answered

        public FakePlex() => Handler = new Stub(Answer);

        public HttpMessageHandler Handler { get; }
        public bool Down { get; init; }
        public string? Variant { get; init; }
        public bool Unpaged { get; init; }
        public int Bloat { get; set; }
        public List<string> Requests { get { lock (_requests) return [.. _requests]; } }
        public IEnumerable<string> Segments => Requests.Select(r => Regex.Match(r, @"/(\d{5})\.ts$")).Where(m => m.Success).Select(m => m.Groups[1].Value);

        public HttpClient CreateClient(string name) => new(Handler, disposeHandler: false);
        public void FinishDownload() { lock (_requests) _added = _downloading; }
        public void ForgetDownload() { lock (_requests) _added = _downloading = false; }
        public void DropSessions() { lock (_requests) _sessions.Clear(); }
        public void Dispose() => Handler.Dispose();

        public (PlexService, PlexLinks) Services(params (string, string)[] extra)
        {
            var config = Config(extra);
            return (new PlexService(config, this, NullLogger<PlexService>.Instance), new PlexLinks(config, TimeProvider.System));
        }

        private HttpResponseMessage Answer(HttpRequestMessage req)
        {
            if (Down) throw new HttpRequestException("refused");
            var url = req.RequestUri!;
            Assert.Equal(Token, req.Headers.GetValues(PlexService.TokenHeader).Single());
            Assert.DoesNotContain(Token, url.AbsoluteUri);
            lock (_requests)
            {
                _requests.Add(url.AbsoluteUri);
                return Route(req, url, System.Web.HttpUtility.ParseQueryString(url.Query));
            }
        }

        private HttpResponseMessage Route(HttpRequestMessage req, Uri url, System.Collections.Specialized.NameValueCollection query)
        {
            var movies = new[]
            {
                Movie(DirectMovie, 1, "mp4", "Direct File"), Movie(ConvertedMovie, 1, "mkv", "Needs Converting"),
                Movie(ConvertedMovie + 1, 1, "mkv", "Another"), Movie(PrivateMovie, 9, "mp4", "Private"),
            };
            const string transcoder = "/video/:/transcode/universal/";
            var path = url.AbsolutePath;
            if (path == "/library/sections")
                return Json(new { Directory = new[] { new { key = "1", type = "movie", title = "Films" }, new { key = "9", type = "movie", title = "Home Videos" }, new { key = "5", type = "artist", title = "Music" } } });
            if (path is "/library/sections/1/all" && Unpaged) return Json(new { librarySectionID = 1, Metadata = movies[..3] });
            if (path is "/library/sections/1/all") return Json(new { librarySectionID = 1, totalSize = 3, Metadata = movies[..3] });
            if (path == "/hubs/search") return Json(new { Hub = new[] { new { type = "movie", Metadata = movies } } });
            var tv = new[]
            {
                Tv(Show, "show", "A Show", null, 1), Tv(Season, "season", "Season 1", Show, 1),
                Tv(Episode, "episode", "Pilot", Season, 1), Tv(Episode + 1, "episode", "Second", Season, 2),
                Tv(LaterSeason, "season", "Season 2", Show, 2), Tv(LaterEpisode, "episode", "Later", LaterSeason, 1, season: 2),
                Tv(Specials, "season", "Specials", Show, 0), Tv(Special, "episode", "Extra", Specials, 1, season: 0),
            };
            if (path == "/library/recentlyAdded") return Json(new { Metadata = movies.Append(tv[1]) });
            if (Regex.Match(path, @"^/library/metadata/(\d+)/children$") is { Success: true } parent)
            {
                var inside = tv.Where(m => m.GetValueOrDefault("parentRatingKey") as string == parent.Groups[1].Value).OrderBy(m => m["index"]).ToArray();
                return Json(new { totalSize = inside.Length, Metadata = inside });
            }
            if (path == $"/library/metadata/{DirectMovie}/subtitles" && req.Method == HttpMethod.Put)
            {
                _downloading = query["key"] == $"/library/streams/{FoundSubtitles}";
                return Text("");
            }
            if (Regex.IsMatch(path, @"^/library/metadata/\d+/subtitles$") && req.Method == HttpMethod.Get)
                return query["language"]?.Length != 2 ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : Json(new
                {
                    Stream = new object[]
                    {
                        new { id = FoundSubtitles, key = $"/library/streams/{FoundSubtitles}", streamType = 3, codec = "srt", title = "Direct.File.1080p.BluRay", providerTitle = "OpenSubtitles", score = "2301" },
                        new { id = FoundSubtitles + 1, key = $"/library/streams/{FoundSubtitles + 1}", streamType = 3, format = "srt", title = "Direct.File.WEB", providerTitle = "OpenSubtitles", hearingImpaired = true },
                        new { id = FoundSubtitles + 2, key = $"/library/streams/{FoundSubtitles + 2}", streamType = 3, codec = "vobsub", title = "Pictures" },
                    },
                });
            if (path == $"/library/streams/{AddedSubtitles}") return Text("added");
            if (Regex.Match(path, @"^/library/metadata/(\d+(,\d+)*)$") is { Success: true } item)
            {
                var ids = item.Groups[1].Value.Split(',');
                if (_added) movies[0] = Movie(DirectMovie, 1, "mp4", "Direct File",
                    new { id = AddedSubtitles, streamType = 3, codec = "srt", key = $"/library/streams/{AddedSubtitles}", language = "Dutch", languageTag = "nl", title = "Direct.File.1080p.BluRay", providerTitle = "OpenSubtitles", extendedDisplayTitle = "Dutch (SRT External)" });
                return Json(new { Metadata = movies.Concat(tv).Where(m => ids.Contains(m["ratingKey"])) });
            }
            if (path == "/photo/:/transcode") return Text("jpeg");
            if (path == $"/library/streams/{SubtitleFile}") return Text("1\n00:00:01,000 --> 00:00:02,000\nHello");
            if (path.StartsWith("/library/parts/"))
            {
                var range = req.Headers.Range!.Ranges.Single();
                var part = new HttpResponseMessage(HttpStatusCode.PartialContent)
                { Content = new ByteArrayContent("0123456789"u8[(int)range.From!..((int)range.To! + 1)].ToArray()) };
                part.Content.Headers.ContentRange = new ContentRangeHeaderValue(range.From!.Value, range.To!.Value, 10);
                return part;
            }
            if (path == transcoder + "decision") { _decided.Add(query["session"]!); return Json(new { }); }
            if (path == transcoder + "start.m3u8" && _decided.Contains(query["session"]!))
            {
                _sessions.Add(query["session"]!);
                return Text($"#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\n{Variant ?? $"session/{query["session"]}/base/index.m3u8"}\n");
            }
            if (path == transcoder + "stop") { _sessions.Remove(query["session"]!); return Text(""); }
            if (Regex.Match(path, @"/session/([^/]+)/base/(\w+)\.(m3u8|ts)$") is { Success: true } file && _sessions.Contains(file.Groups[1].Value))
                return file.Groups[3].Value == "m3u8"
                    ? Text(File.ReadAllText(Path.Combine(Media, "index.m3u8")))
                    : new HttpResponseMessage { Content = new ByteArrayContent(Segment(file.Groups[2].Value)) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        // More data per picture: repeat the video stream's continuation packets.
        private byte[] Segment(string name)
        {
            var data = File.ReadAllBytes(Path.Combine(Media, name + ".mpegts"));
            if (Bloat == 0) return data;
            var output = new MemoryStream();
            foreach (var packet in data.Chunk(188))
                for (var i = (packet[1] & 0x5F) != 0x01 || packet[2] != 0 ? Bloat : 0; i <= Bloat; i++) output.Write(packet);
            return output.ToArray();
        }

        private static readonly object[] Streams =
        [
            new { id = 70, streamType = 1, index = 0, codec = "h264", displayTitle = "720p" },
            new { id = SoundTrack, streamType = 2, index = 1, codec = "aac", displayTitle = "English (AAC Stereo)" },
            new { id = SubtitleTrack, streamType = 3, index = 2, codec = "srt", language = "English", title = "SDH", extendedDisplayTitle = "SDH SRT (English)" },
            new { id = SubtitleFile, streamType = 3, codec = "srt", key = $"/library/streams/{SubtitleFile}", language = "Hebrew", displayTitle = "Hebrew", extendedDisplayTitle = "Hebrew (SRT External)" },
            new { id = SubtitleFile + 5, streamType = 3, codec = "vobsub", key = $"/library/streams/{SubtitleFile + 5}", displayTitle = "French" },
        ];

        private static Dictionary<string, object> Movie(long id, int section, string container, string title, params object[] more) => new()
        {
            ["ratingKey"] = id.ToString(), ["type"] = "movie", ["title"] = title, ["duration"] = 24000, ["librarySectionID"] = section,
            ["Media"] = new[] { new { container, videoCodec = "h264", audioCodec = "aac", height = 720, bitrate = id == ConvertedMovie + 1 ? 5000 : 1000, Part = new[] { new { key = "/library/parts/1/file", Stream = Streams.Concat(more) } } } },
        };

        private static Dictionary<string, object> Tv(long id, string type, string title, long? parent, int index, int season = 1)
        {
            var item = Movie(id, 1, "mkv", title);
            (item["type"], item["index"], item["parentIndex"], item["leafCount"], item["duration"]) = (type, index, season, 2, 22 * 60 * 1000);
            (item["thumb"], item["parentThumb"]) = ("/library/still", "/library/poster");
            if (parent is null) return item;
            (item["parentRatingKey"], item["parentTitle"], item["grandparentTitle"]) =
                (parent.Value.ToString(), type == "season" ? "A Show" : $"Season {season}", "A Show");
            if (type == "episode") item["grandparentRatingKey"] = Show.ToString();
            return item;
        }

        private static HttpResponseMessage Json(object container) => Text(JsonSerializer.Serialize(new { MediaContainer = container }));
        private static HttpResponseMessage Text(string s) => new() { Content = new StringContent(s) };

        private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.Run(() => answer(request), ct);
        }
    }
}
