using System.Text.Json;
using System.Web;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using static DorkNet.Server.Tests.TestHelpers;

namespace DorkNet.Server.Tests;

/// <summary>Codes to share a meetup, a room, a club and so on.</summary>
public sealed class ShareCodes2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    [Fact]
    public async Task A_new_code_comes_as_a_link_and_works()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        const string data = """{"RoomId":106}""";
        const string meetup = "2";

        var (status, body) = await player.FormAsync(HttpMethod.Post, "link", "actionlink", ("data", data), ("validHours", "2160"), ("codeType", meetup));

        Assert.Equal(200, status);
        var link = new Uri(body.GetString()!);
        Assert.Equal(factory.ApexDomain, link.Host);
        var code = HttpUtility.ParseQueryString(link.Query)["a"];
        Assert.Matches("^[A-Z0-9]{8}$", code);

        (status, body) = await player.FormAsync(HttpMethod.Post, "link", $"actionlink/{code}/consume", ("id", code!), ("codeType", meetup));
        Assert.Equal(200, status);
        Assert.True(Prop(body, "IsValid").GetBoolean());
        Assert.Equal((player.Id, data), (Prop(body, "CreatorPlayerId").GetInt64(), Prop(body, "Data").GetString()));
    }

    [Fact]
    public async Task The_website_shows_what_a_copied_link_leads_to_but_nothing_private()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var (open, hidden, invention, draft, item) = await factory.DbAsync(async db =>
        {
            PlayerEventEntity Event(string title, int accessibility) => new()
            {
                CreatorPlayerId = player.Id, RoomId = 106, Title = title, Accessibility = accessibility,
                StartsAt = DateTime.UtcNow.AddDays(1), EndsAt = DateTime.UtcNow.AddDays(1).AddHours(1),
            };
            PlayerEventEntity open = Event("Open party", 1), hidden = Event("Secret party", 0);
            InventionEntity published = new() { CreatorPlayerId = player.Id, Name = "Lamp", ImageName = "lamp.jpg", IsPublished = true, Price = 50 };
            InventionEntity draft = new() { CreatorPlayerId = player.Id, Name = "Draft" };
            db.AddRange(open, hidden, published, draft);
            await db.SaveChangesAsync();
            return (open.Id, hidden.Id, published.Id, draft.Id, await db.StoreItems.FirstAsync(i => i.IsActive && i.CurrencyType == 2));
        });
        using var visitor = factory.CreateClient();

        var party = await SharedAsync($"event/{open}");
        Assert.Equal(("event", "Open party"), (party?.GetProperty("kind").GetString(), party?.GetProperty("name").GetString()));
        Assert.Equal(player.Id, party?.GetProperty("byPlayerId").GetInt64());
        Assert.Null(await SharedAsync($"event/{hidden}"));

        var lamp = await SharedAsync($"invention/{invention}");
        Assert.Equal(50, lamp?.GetProperty("price").GetInt64());
        // The whole address without a size; the site adds the size.
        Assert.EndsWith("/lamp.jpg", lamp?.GetProperty("imageUrl").GetString());
        Assert.Null(await SharedAsync($"invention/{draft}"));

        Assert.Equal(item.DisplayName, (await SharedAsync($"item/{item.Id}"))?.GetProperty("name").GetString());
        Assert.Null(await SharedAsync("item/0"));

        var (_, link) = await player.FormAsync(HttpMethod.Post, "link", "actionlink", ("data", "{\"RoomId\":106}"), ("validHours", "1"), ("codeType", "5"));
        var code = HttpUtility.ParseQueryString(new Uri(link.GetString()!).Query)["a"]!;
        var room = await SharedAsync($"code/{code}");
        Assert.Equal(("room", code), (room?.GetProperty("kind").GetString(), room?.GetProperty("name").GetString()));
        Assert.DoesNotContain("106", room?.GetRawText());
        Assert.Null(await SharedAsync("code/NOTACODE"));

        async Task<JsonElement?> SharedAsync(string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/site/v1/share/{path}") { Headers = { Host = factory.ApexDomain } };
            using var response = await visitor.SendAsync(request);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        }
    }

    [Fact]
    public async Task A_friend_code_makes_friends_at_once_and_nothing_else_does()
    {
        using var maker = await TestPlayer.SignInAsync(factory);
        using var user = await TestPlayer.SignInAsync(factory);
        using var late = await TestPlayer.SignInAsync(factory);
        const int none = 0, friend = 3;
        var forOne = await CodeAsync("0", maxCount: 1);

        Assert.Equal(none, await AddAsync(maker, forOne)); // one's own
        Assert.Equal(friend, await AddAsync(user, forOne.ToLowerInvariant()));
        Assert.Equal([user.Id], await FriendsAsync(maker));
        Assert.Equal([maker.Id], await FriendsAsync(user));

        Assert.Equal(none, await AddAsync(late, forOne)); // used up
        Assert.Equal(none, await AddAsync(late, await CodeAsync("2", maxCount: 5))); // a meetup's
        Assert.Equal(none, await AddAsync(late, maker.Id.ToString())); // nobody agreed to this
        Assert.Empty(await FriendsAsync(late));

        // What the game sends after a handshake, a used code or for a Steam
        // friend: just a number, so it takes more than that to be friends.
        const int sent = 1;
        Assert.Equal(sent, await DirectlyAsync(late, maker));
        Assert.DoesNotContain(late.Id, await FriendsAsync(maker));
        Assert.Equal(friend, await DirectlyAsync(maker, late)); // both want it now

        using var newcomer = await TestPlayer.SignInAsync(factory);
        var code = await CodeAsync("0", maxCount: 1);
        await newcomer.FormAsync(HttpMethod.Post, "link", $"actionlink/{code}/consume", ("id", code), ("codeType", "0"));
        Assert.Equal(friend, await DirectlyAsync(newcomer, maker));

        using var shaker = await TestPlayer.SignInAsync(factory);
        var center = await factory.DbAsync(db => db.Rooms.Where(r => r.Name == "RecCenter").Select(r => r.Id).SingleAsync());
        await shaker.FormAsync(HttpMethod.Post, "match", $"matchmake/room/{center}");
        await maker.FormAsync(HttpMethod.Post, "match", $"matchmake/room/{center}");
        Assert.Equal(friend, await DirectlyAsync(shaker, maker));

        static async Task<int> DirectlyAsync(TestPlayer who, TestPlayer other) =>
            Prop((await who.GetAsync("api", $"api/relationships/v2/addfriend?id={other.Id}")).Body, "RelationshipType").GetInt32();
        async Task<string> CodeAsync(string type, int maxCount)
        {
            var (_, link) = await maker.FormAsync(HttpMethod.Post, "link", "actionlink", ("data", "{}"), ("validHours", "168"), ("maxCount", maxCount), ("codeType", type));
            return HttpUtility.ParseQueryString(new Uri(link.GetString()!).Query)["a"]!;
        }

        static async Task<int> AddAsync(TestPlayer who, string code)
        {
            var (_, body) = await who.GetAsync("api", $"api/relationships/v1/addfriendwithcode?code={code}");
            return Prop(body, "RelationshipType").GetInt32();
        }

        static async Task<long[]> FriendsAsync(TestPlayer who)
        {
            var (_, all) = await who.GetAsync("api", "api/relationships/v2/get");
            return all.EnumerateArray().Where(r => Prop(r, "RelationshipType").GetInt32() == friend).Select(r => Prop(r, "PlayerID").GetInt64()).ToArray();
        }
    }

    [Fact]
    public async Task Whoever_has_the_code_gets_into_the_private_room()
    {
        using var host = await TestPlayer.SignInAsync(factory);
        using var friend = await TestPlayer.SignInAsync(factory);
        var room = await factory.DbAsync(db => db.Rooms.Where(r => r.Name == "Paintball").Select(r => r.Id).SingleAsync());
        var (_, made) = await host.FormAsync(HttpMethod.Post, "match", $"matchmake/room/{room}", ("JoinMode", 2));
        var theirs = Prop(made, "roomInstance");
        var instance = Prop(theirs, "roomInstanceId").GetInt64();
        var (_, own) = await host.GetAsync("match", $"roominstance/{instance}/roomcode");
        await Joins(Prop(own, "value").GetString()!);

        // Without the code there is no way in.
        using var stranger = await TestPlayer.SignInAsync(factory);
        var (_, refused) = await stranger.FormAsync(HttpMethod.Post, "match", $"matchmake/instance/{instance}");
        Assert.Equal(26, Prop(refused, "errorCode").GetInt32());

        // A meetup's code takes the place of the one it had.
        await host.FormAsync(HttpMethod.Put, "match", $"roominstance/{instance}/roomcode", ("roomCode", "MEETUP42"), ("forceChange", false));
        await Joins("meetup42");
        var (_, old) = await friend.FormAsync(HttpMethod.Post, "match", $"matchmake/code/{room}/{Prop(own, "value").GetString()}");
        Assert.Equal(40, Prop(old, "errorCode").GetInt32());

        async Task Joins(string code)
        {
            var (_, body) = await friend.FormAsync(HttpMethod.Post, "match", $"matchmake/code/{room}/{code}");
            Assert.Equal(0, Prop(body, "errorCode").GetInt32());
            Assert.Equal(Prop(theirs, "photonRoomId").GetString(), Prop(Prop(body, "roomInstance"), "photonRoomId").GetString());
        }
    }

    [Fact]
    public void A_rooms_own_code_never_changes() => Assert.Equal("6STVXP", RoomCodeService.Generate(1338694987452575296));
}
