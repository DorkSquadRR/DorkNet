using System.Text.Json;
using DorkNet.Server.Controllers.Match;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static DorkNet.Server.Tests.TestHelpers;

namespace DorkNet.Server.Tests;

/// <summary>Who may get into a club, and how.</summary>
public sealed class ClubMembership2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    private const int Open = 0, InviteOnly = 1, AskToJoin = 2;

    [Fact]
    public async Task Asking_to_join_is_not_an_invite_you_can_accept_yourself()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var player = await TestPlayer.SignInAsync(factory);
        var club = await ClubAsync(owner, AskToJoin);

        Assert.True(await OkAsync(player, HttpMethod.Put, club, "requesttojoin"));
        Assert.Equal(ClubService.MembershipTypeRequested, await TypeAsync(club, player));
        Assert.False(await OkAsync(player, HttpMethod.Post, club, "acceptinvite"));
        Assert.Equal(ClubService.MembershipTypeRequested, await TypeAsync(club, player));

        // Not a member yet, so not counted or listed as one.
        var (_, details) = await owner.GetAsync("clubs", $"club/{club}/details");
        Assert.Equal(1, details.GetProperty("Club").GetProperty("MemberCount").GetInt32());
        Assert.Equal(ClubEntity.DefaultImageName, details.GetProperty("Club").GetProperty("MainImageName").GetString());
        Assert.Empty((await player.GetAsync("clubs", "club/mine/member")).Body.EnumerateArray());

        var (_, requests) = await owner.GetAsync("clubs", $"club/{club}/members/requests");
        var row = Assert.Single(requests.GetProperty("value").EnumerateArray());
        Assert.Equal(1, row.GetProperty("MembershipStatus").GetInt32());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("InviterAccountId").ValueKind);

        Assert.True(await OkAsync(owner, HttpMethod.Post, club, "acceptrequest", ("accountId", player.Id)));
        Assert.Equal(ClubService.MembershipTypeMember, await TypeAsync(club, player));
    }

    [Fact]
    public async Task The_home_club_is_one_the_player_chose_and_is_in()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var player = await TestPlayer.SignInAsync(factory);
        var club = await ClubAsync(owner, Open);
        Assert.True(await OkAsync(player, HttpMethod.Post, club, "directJoin"));
        Assert.Equal(0, await HomeAsync(player));
        await player.FormAsync(HttpMethod.Put, "clubs", "club/home/me", ("clubId", club));
        Assert.Equal(club, await HomeAsync(player));

        Assert.True(await OkAsync(owner, HttpMethod.Post, club, "remove", ("accountId", player.Id)));
        Assert.Equal(0, await HomeAsync(player));

        static async Task<long> HomeAsync(TestPlayer player) =>
            (await player.GetAsync("clubs", "club/home/me")).Body.GetProperty("ClubId").GetInt64();
    }

    [Theory]
    [InlineData(ClubService.MembershipTypeMember, 200)]
    [InlineData(ClubService.MembershipTypeModerator, 201)]
    [InlineData(ClubService.MembershipTypeCoOwner, 202)]
    public async Task An_invite_sends_its_message_and_gives_the_offered_role(int role, int messageType)
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var player = await TestPlayer.SignInAsync(factory);
        var club = await ClubAsync(owner, InviteOnly);

        Assert.True(await OkAsync(owner, HttpMethod.Put, club, "invite", ("accountId", player.Id), ("membershipType", role)));
        Assert.Equal(ClubService.MembershipTypeInvited, await TypeAsync(club, player));
        var message = Assert.Single(await UnreadAsync(player), m => m.Type == messageType);
        Assert.Equal(club.ToString(), message.Body);
        Assert.Equal(owner.Id, message.SenderPlayerId);

        // Asking twice doesn't ring twice, and an invite isn't a request to approve.
        Assert.True(await OkAsync(owner, HttpMethod.Put, club, "invite", ("accountId", player.Id), ("membershipType", role)));
        Assert.Single(await UnreadAsync(player), m => m.Type == messageType);
        Assert.False(await OkAsync(owner, HttpMethod.Post, club, "acceptrequest", ("accountId", player.Id)));
        Assert.Empty((await owner.GetAsync("clubs", $"club/{club}/members/requests")).Body.GetProperty("value").EnumerateArray());
        var (_, invited) = await owner.GetAsync("clubs", $"club/{club}/members/requests/search?parameters.status=0");
        Assert.Equal(owner.Id, Assert.Single(invited.GetProperty("MembershipRequests").EnumerateArray())
            .GetProperty("InviterAccountId").GetInt64());

        Assert.True(await OkAsync(player, HttpMethod.Post, club, "acceptinvite"));
        Assert.Equal(role, await TypeAsync(club, player));
        Assert.DoesNotContain(await UnreadAsync(player), m => m.Type == messageType);
    }

    [Fact]
    public async Task Inviting_never_demotes_a_member_and_never_outranks_the_inviter()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var moderator = await TestPlayer.SignInAsync(factory);
        using var player = await TestPlayer.SignInAsync(factory);
        var club = await ClubAsync(owner, InviteOnly, (moderator, 24));

        Assert.False(await OkAsync(owner, HttpMethod.Put, club, "invite", ("accountId", moderator.Id), ("membershipType", 10)));
        await OkAsync(moderator, HttpMethod.Post, club, "invitemembers", ("accountIds", owner.Id), ("accountIds", player.Id));
        Assert.Equal(ClubService.MembershipTypeModerator, await TypeAsync(club, moderator));
        Assert.Equal(ClubService.MembershipTypeInvited, await TypeAsync(club, player));

        var (status, _) = await moderator.FormAsync(HttpMethod.Put, "clubs", $"club/{club}/members/invite",
            ("accountId", player.Id), ("membershipType", ClubService.MembershipTypeCoOwner));
        Assert.Equal(403, status);
    }

    [Fact]
    public async Task A_club_code_only_opens_a_private_club_when_it_comes_from_someone_who_may_invite()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var member = await TestPlayer.SignInAsync(factory);
        using var player = await TestPlayer.SignInAsync(factory);
        var club = await ClubAsync(owner, InviteOnly, (member, 0));

        Assert.False(await OkAsync(player, HttpMethod.Post, club, "directJoin", ("joinability", 0), ("inviterAccountId", member.Id)));
        Assert.False(await OkAsync(player, HttpMethod.Post, club, "directJoin", ("joinability", 0), ("inviterAccountId", player.Id)));
        Assert.False(await OkAsync(player, HttpMethod.Put, club, "requesttojoin"));
        Assert.Equal(ClubService.MembershipTypeNotMember, await TypeAsync(club, player));
        Assert.True(await OkAsync(player, HttpMethod.Post, club, "directJoin", ("joinability", 1), ("inviterAccountId", owner.Id)));
        Assert.Equal(ClubService.MembershipTypeMember, await TypeAsync(club, player));
    }

    [Fact]
    public async Task A_ban_survives_everything_except_an_unban()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var player = await TestPlayer.SignInAsync(factory);
        var club = await ClubAsync(owner, Open, (player, 0));
        Assert.True(await OkAsync(owner, HttpMethod.Post, club, "ban", ("accountId", player.Id)));

        Assert.False(await OkAsync(player, HttpMethod.Put, club, "requesttojoin"));
        Assert.False(await OkAsync(player, HttpMethod.Post, club, "directJoin", ("inviterAccountId", owner.Id)));
        await OkAsync(player, HttpMethod.Post, club, "leave");
        await OkAsync(player, HttpMethod.Post, club, "declineinvite");
        await OkAsync(owner, HttpMethod.Post, club, "denyrequest", ("accountId", player.Id));
        await OkAsync(owner, HttpMethod.Post, club, "remove", ("accountId", player.Id));
        Assert.False(await OkAsync(owner, HttpMethod.Put, club, "invite", ("accountId", player.Id), ("membershipType", 10)));
        await player.FormAsync(HttpMethod.Post, "api", $"api/groups/v1/{club}/join");
        Assert.Equal(ClubService.MembershipTypeBanned, await TypeAsync(club, player));

        Assert.True(await OkAsync(owner, HttpMethod.Post, club, "unban", ("accountId", player.Id)));
        Assert.True(await OkAsync(player, HttpMethod.Put, club, "requesttojoin"));
        Assert.Equal(ClubService.MembershipTypeMember, await TypeAsync(club, player));
    }

    [Fact]
    public async Task Denying_or_unbanning_leaves_real_members_alone()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var member = await TestPlayer.SignInAsync(factory);
        var club = await ClubAsync(owner, Open, (member, 24));
        await OkAsync(owner, HttpMethod.Post, club, "denyrequest", ("accountId", member.Id));
        await OkAsync(owner, HttpMethod.Post, club, "unban", ("accountId", member.Id));
        // Joining a club you are already in used to reset your role.
        await OkAsync(member, HttpMethod.Put, club, "requesttojoin");
        Assert.Equal(ClubService.MembershipTypeModerator, await TypeAsync(club, member));
    }

    [Fact]
    public async Task The_saved_role_permissions_are_enforced()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var moderator = await TestPlayer.SignInAsync(factory);
        using var coOwner = await TestPlayer.SignInAsync(factory);
        using var player = await TestPlayer.SignInAsync(factory);
        var club = await ClubAsync(owner, Open, (moderator, 24), (coOwner, 124), (player, 0));

        Assert.Equal(403, await BanAsync(moderator, coOwner));
        Assert.True(await SetBanAsync(owner, false));
        Assert.Equal(403, await BanAsync(moderator, player));
        Assert.False(await SetBanAsync(moderator, true));
        Assert.Equal(200, await BanAsync(coOwner, player));

        async Task<bool> SetBanAsync(TestPlayer by, bool allowed) =>
            (await by.FormAsync(HttpMethod.Put, "clubs", $"club/{club}/permissions/Moderator", ("banUnban", allowed))).Body.GetProperty("success").GetBoolean();
        async Task<int> BanAsync(TestPlayer by, TestPlayer target) =>
            (await by.FormAsync(HttpMethod.Post, "clubs", $"club/{club}/members/ban", ("accountId", target.Id))).Status;
    }

    [Fact]
    public async Task Minimum_level_applies_to_joining()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var player = await TestPlayer.SignInAsync(factory);
        var club = await ClubAsync(owner, Open);
        await owner.FormAsync(HttpMethod.Put, "clubs", $"club/{club}/minlevel", ("minLevel", 90));
        Assert.False(await OkAsync(player, HttpMethod.Put, club, "requesttojoin"));
    }

    [Fact]
    public async Task Subscriptions_name_the_creator_and_page_and_sort()
    {
        using var me = await TestPlayer.SignInAsync(factory);
        using var fan = await TestPlayer.SignInAsync(factory);
        using var popular = await TestPlayer.SignInAsync(factory);
        using var recent = await TestPlayer.SignInAsync(factory);
        // The club on the list is the one subscribers are in, not one they own.
        await ClubAsync(popular, Open);
        await me.FormAsync(HttpMethod.Post, "clubs", $"subscription/{popular.Id}", ("roomId", -1));
        await fan.FormAsync(HttpMethod.Post, "clubs", $"subscription/{popular.Id}", ("roomId", -1));
        await me.FormAsync(HttpMethod.Post, "clubs", $"subscription/{recent.Id}", ("roomId", -1));

        var top = Assert.Single(await ListAsync("sort=MemberCount_Desc&skip=0&take=1"));
        Assert.Equal((popular.Id, await CreatorClubAsync(popular), 2), top);
        Assert.Equal([recent.Id, popular.Id], (await ListAsync("sort=NewestFirst&skip=0&take=10")).Select(r => r.Account));
        Assert.Equal((recent.Id, await CreatorClubAsync(recent), 1), Assert.Single(await ListAsync("sort=OldestFirst&skip=1&take=10")));

        async Task<List<(long Account, long Club, int Count)>> ListAsync(string query) =>
            (await me.GetAsync("clubs", $"subscription/mine/member?{query}")).Body.EnumerateArray()
                .Select(r => (r.GetProperty("accountId").GetInt64(), r.GetProperty("clubId").GetInt64(), r.GetProperty("subscriberCount").GetInt32()))
                .ToList();
    }

    [Fact]
    public async Task What_a_player_announces_reaches_their_subscribers()
    {
        using var creator = await TestPlayer.SignInAsync(factory);
        using var fan = await TestPlayer.SignInAsync(factory);
        var ordinary = await ClubAsync(creator, Open);
        // Their own card always has a club to post to, and it is always the same one.
        var club = (await creator.GetAsync("clubs", $"subscription/details/{creator.Id}")).Body.GetProperty("clubId").GetInt64();
        Assert.NotEqual(0, club);
        Assert.NotEqual(ordinary, club);
        // The game waits for a number in the envelope; it says "failed" without one.
        Assert.Equal(club, TestHelpers.Value(await fan.FormAsync(HttpMethod.Post, "clubs", $"subscription/{creator.Id}", ("roomId", -1))).GetInt64());
        Assert.Equal(club, (await fan.GetAsync("clubs", $"subscription/details/{creator.Id}")).Body.GetProperty("clubId").GetInt64());

        const string meta = """{"Type":3,"JsonData":"{\"InventionId\":7}"}""";
        await creator.FormAsync(HttpMethod.Post, "clubs", $"announcements/club/{club}",
            ("title", "New Invention"), ("body", "Look"), ("imageName", "a.png"), ("meta", meta));
        await creator.FormAsync(HttpMethod.Post, "clubs", $"announcements/club/{club}",
            ("title", "Broken"), ("body", "Look"), ("meta", "{\"Type\":"));
        Assert.False((await fan.FormAsync(HttpMethod.Post, "clubs", $"announcements/club/{club}", ("title", "Mine now"), ("body", "x"))).Body.GetProperty("success").GetBoolean());

        var board = Assert.Single(Value(await fan.GetAsync("clubs", "announcements/subscription/mine")).EnumerateArray());
        Assert.Equal(club, Prop(board, "ClubId").GetInt64());
        var news = Prop(board, "Announcements").EnumerateArray().ToDictionary(a => Prop(a, "Title").GetString()!, a => Prop(a, "Meta").GetString());
        Assert.Equal(meta, news["New Invention"]);
        Assert.Equal(string.Empty, news["Broken"]);

        // Editing sends no target; the button stays.
        var id = await factory.DbAsync(db => db.ClubAnnouncements.Where(a => a.ClubId == club && a.Meta != "").Select(a => a.Id).SingleAsync());
        await creator.FormAsync(HttpMethod.Put, "clubs", $"announcements/club/{club}/{id}", ("title", "Newer"), ("body", "Look"), ("imageName", ""));
        Assert.Equal(meta, await factory.DbAsync(db => db.ClubAnnouncements.Where(a => a.Id == id).Select(a => a.Meta).SingleAsync()));

        await fan.FormAsync(HttpMethod.Delete, "clubs", $"subscription/{creator.Id}");
        Assert.Equal(0, Value(await fan.GetAsync("clubs", "announcements/subscription/mine")).GetArrayLength());
    }

    [Fact]
    public async Task A_private_club_is_only_for_those_who_are_in_it()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var other = await TestPlayer.SignInAsync(factory);
        var name = $"Club{Guid.NewGuid():N}"[..20];
        var made = (await owner.FormAsync(HttpMethod.Post, "clubs", "club/create", ("name", name), ("description", ""), ("category", "Creative"))).Body
            .GetProperty("value").GetProperty("Club");
        var club = made.GetProperty("ClubId").GetInt64();
        // Everyone finds a new club, but nobody joins it uninvited.
        Assert.Equal((1, 1), (made.GetProperty("Visibility").GetInt32(), made.GetProperty("Joinability").GetInt32()));
        Assert.Equal((0, 1), await Set("Private", "InviteOnly"));

        string[] lists = [$"club/search?query={name}", $"account/{owner.Id}/clubs", $"club/account/{owner.Id}/created", $"club?name={name}"];
        async Task<string> Finds(TestPlayer who) =>
            string.Join(" ", (await Task.WhenAll(lists.Select(list => who.GetAsync("clubs", list)))).Select(a => a.Body.ValueKind != JsonValueKind.Undefined && a.Body.GetRawText().Contains(name) ? 1 : 0));
        Assert.Equal("0 0 0 0", await Finds(other));
        Assert.Equal("0 1 1 1", await Finds(owner));
        Assert.False((await other.GetAsync("clubs", $"club/{club}/members")).Body.GetProperty("success").GetBoolean());
        Assert.Equal(403, (await other.GetAsync("clubs", $"club/{club}/members/search")).Status);
        Assert.Contains($"{owner.Id}", (await owner.GetAsync("clubs", $"club/{club}/members")).Body.GetRawText());

        async Task<(int, int)> Set(string visibility, string joinability)
        {
            var now = (await owner.FormAsync(HttpMethod.Put, "clubs", $"club/{club}/modifydetails",
                ("visibility", visibility), ("joinability", joinability), ("allowJuniors", "True"), ("customTags", ""))).Body.GetProperty("value").GetProperty("Club");
            return (now.GetProperty("Visibility").GetInt32(), now.GetProperty("Joinability").GetInt32());
        }
        Assert.Equal((1, 2), await Set("Public", "AskToJoin"));
        Assert.Equal("1 1 1 1", await Finds(other));
        Assert.Equal((0, 1), await Set("Private", "Open"));
    }

    [Fact]
    public async Task Clubs_from_when_visibility_meant_nothing_are_public()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        async Task<long> Old(int joinability) =>
            (await factory.AddAsync(new ClubEntity { Name = $"Club{Guid.NewGuid():N}"[..20], CreatorPlayerId = owner.Id, Joinability = joinability })).Id;
        long[] ids = [await Old(Open), await Old(InviteOnly), await Old(2)];

        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ClubService>().RepairVisibilityAsync();

        Assert.Equal([1, 0, 1], await factory.DbAsync(db => db.Clubs.Where(c => ids.Contains(c.Id)).OrderBy(c => c.Id).Select(c => c.Visibility).ToListAsync()));
    }

    [Fact]
    public async Task The_club_search_sorts_as_asked_and_has_more_pages()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var member = await TestPlayer.SignInAsync(factory);
        var category = $"c{Guid.NewGuid():N}"[..12];
        // Oldest first: one member, two members, one member.
        var ids = new List<long>();
        foreach (var both in new[] { false, true, false })
        {
            var id = await ClubAsync(owner, Open, both ? [(member, 0)] : []);
            var made = DateTime.UtcNow.AddDays(ids.Count - 5);
            await factory.DbAsync(db => db.Clubs.Where(c => c.Id == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Category, category).SetProperty(c => c.CreatedAt, made)));
            ids.Add(id);
        }
        async Task<(List<long> Ids, string Next)> Page(int sort, int count, string token = "")
        {
            var body = (await owner.GetAsync("clubs", $"club/search?sort={sort}&category={category}&count={count}&continuationToken={token}")).Body;
            Assert.Equal(3, body.GetProperty("TotalClubs").GetInt32());
            return (body.GetProperty("Clubs").EnumerateArray().Select(c => c.GetProperty("ClubId").GetInt64()).ToList(), body.GetProperty("ContinuationToken").GetString()!);
        }

        Assert.Equal(ids[1], (await Page(0, 30)).Ids[0]);
        Assert.Equal([ids[2], ids[1], ids[0]], (await Page(1, 30)).Ids);
        var (first, next) = await Page(2, 2);
        Assert.Equal([ids[0], ids[1]], first);
        var (rest, end) = await Page(2, 2, next);
        Assert.Equal([ids[2]], rest);
        Assert.Equal("", end);
    }

    [Fact]
    public async Task Creator_clubs_stay_hidden_and_shut()
    {
        using var creator = await TestPlayer.SignInAsync(factory);
        using var other = await TestPlayer.SignInAsync(factory);
        var club = (await creator.GetAsync("clubs", $"subscription/details/{creator.Id}")).Body.GetProperty("clubId").GetInt64();
        var name = await factory.DbAsync(db => db.Clubs.Where(c => c.Id == club).Select(c => c.Name).SingleAsync());

        foreach (var list in new[] { "club/mine/member", "club/mine/created", $"club/search?query={Uri.EscapeDataString(name)}" })
            Assert.DoesNotContain(name, (await creator.GetAsync("clubs", list)).Body.GetRawText());
        // The portfolio page is the creator club's page: it closes when any of this is refused.
        foreach (var who in new[] { creator, other })
            foreach (var part in new[] { "details", "members?sortBy=0", "members?membershipType=100&sortBy=0" })
                Assert.Equal(200, (await who.GetAsync("clubs", $"club/{club}/{part}")).Status);
        Assert.False(await OkAsync(other, HttpMethod.Put, club, "requesttojoin"));
        Assert.False((await creator.FormAsync(HttpMethod.Put, "clubs", $"club/{club}/modify", ("name", "Mine"))).Body.GetProperty("success").GetBoolean());
        Assert.Equal(403, (await creator.FormAsync(HttpMethod.Delete, "clubs", $"club/{club}")).Status);
    }

    [Fact]
    public async Task Subscriptions_from_before_creator_clubs_move_into_them()
    {
        using var creator = await TestPlayer.SignInAsync(factory);
        using var fan = await TestPlayer.SignInAsync(factory);
        using var member = await TestPlayer.SignInAsync(factory);
        var ordinary = await ClubAsync(creator, Open);
        // Somebody already has the name the creator club would get.
        var username = await factory.DbAsync(db => db.Players.Where(p => p.Id == creator.Id).Select(p => p.Username).SingleAsync());
        await factory.AddAsync(new ClubEntity { Name = $"@{username}", CreatorPlayerId = member.Id });
        await factory.AddAsync(new SubscriptionEntity { SubscriberPlayerId = fan.Id, TargetPlayerId = creator.Id });
        await factory.AddAsync(
            new ClubSubscriptionEntity { ClubId = ordinary, PlayerId = fan.Id },
            new ClubSubscriptionEntity { ClubId = ordinary, PlayerId = member.Id });

        using (var scope = factory.Services.CreateScope())
        {
            var clubs = scope.ServiceProvider.GetRequiredService<ClubService>();
            await clubs.EnsureCreatorClubsAsync();
            await clubs.EnsureCreatorClubsAsync();
        }

        var club = await CreatorClubAsync(creator);
        Assert.NotEqual(0, club);
        Assert.Equal([club], await factory.DbAsync(db => db.ClubSubscriptions.Where(s => s.PlayerId == fan.Id).Select(s => s.ClubId).ToListAsync()));
        Assert.Equal([ordinary], await factory.DbAsync(db => db.ClubSubscriptions.Where(s => s.PlayerId == member.Id).Select(s => s.ClubId).ToListAsync()));

        // A new username, a new name.
        var renamed = $"n{Guid.NewGuid():N}"[..16];
        await factory.DbAsync(db => db.Players.Where(p => p.Id == creator.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Username, renamed)));
        await creator.GetAsync("clubs", $"subscription/details/{creator.Id}");
        Assert.Equal($"@{renamed}", await factory.DbAsync(db => db.Clubs.Where(c => c.Id == club).Select(c => c.Name).SingleAsync()));
    }

    [Fact]
    public async Task Members_can_enter_a_private_clubhouse_and_nobody_else()
    {
        using var creator = await TestPlayer.SignInAsync(factory);
        using var member = await TestPlayer.SignInAsync(factory);
        using var invited = await TestPlayer.SignInAsync(factory);
        using var banned = await TestPlayer.SignInAsync(factory);
        using var stranger = await TestPlayer.SignInAsync(factory);
        var house = (await RoomAsync(creator)).Id;
        var others = (await RoomAsync(stranger)).Id;
        var club = await ClubAsync(creator, Open, (member, 0),
            (invited, ClubService.PermsPending | ClubService.PermsInvited), (banned, ClubService.PermsBanned));

        Assert.Equal(MatchmakingError.ClubHasNoClubhouse, await VisitAsync(member, $"club/{club}"));
        Assert.Equal(MatchmakingError.NoSuchClub, await VisitAsync(member, "club/987654321"));

        // Somebody else's room would become open to the whole club.
        foreach (var action in new[] { "clubhouse", "modify" })
        {
            var field = action == "modify" ? "ClubhouseRoomId" : "roomId";
            var (_, refused) = await creator.FormAsync(HttpMethod.Put, "clubs", $"club/{club}/{action}", (field, others));
            Assert.False(refused.GetProperty("success").GetBoolean());
        }
        Assert.Equal(MatchmakingError.ClubHasNoClubhouse, await VisitAsync(member, $"club/{club}"));

        var (_, set) = await creator.FormAsync(HttpMethod.Put, "clubs", $"club/{club}/clubhouse", ("roomId", house));
        Assert.True(set.GetProperty("success").GetBoolean());

        foreach (var inside in new[] { creator, member })
        {
            Assert.Equal(MatchmakingError.Success, await VisitAsync(inside, $"club/{club}"));
            Assert.Equal(MatchmakingError.Success, await VisitAsync(inside, $"room/{house}"));
        }
        foreach (var outside in new[] { invited, stranger })
        {
            Assert.Equal(MatchmakingError.NotAMemberOfClub, await VisitAsync(outside, $"club/{club}"));
            Assert.Equal(MatchmakingError.NoSuchRoom, await VisitAsync(outside, $"room/{house}"));
        }
        Assert.Equal(MatchmakingError.BannedFromClub, await VisitAsync(banned, $"club/{club}"));
        Assert.Equal(MatchmakingError.NoSuchRoom, await VisitAsync(banned, $"room/{house}"));

        // Being in the club doesn't open the creator's other private rooms.
        Assert.Equal(MatchmakingError.NoSuchRoom, await VisitAsync(member, $"room/{(await RoomAsync(creator)).Id}"));
    }

    /// <summary>"If you turn off club chat all messages will be erased", the
    /// game asks before it does that.</summary>
    [Fact]
    public async Task Turning_a_club_chat_off_closes_and_erases_it()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var member = await TestPlayer.SignInAsync(factory);
        var club = await ClubAsync(owner, Open, (member, 0));
        async Task<List<JsonElement>> ChatAsync(TestPlayer who) =>
            (await who.GetAsync("chat", $"thread/club/{club}")).Body.EnumerateArray().ToList();
        async Task SwitchAsync(bool on) => Assert.True((await owner.FormAsync(
            HttpMethod.Put, "clubs", $"club/{club}/clubChatEnabled", ("clubChatEnabled", on))).Body.GetProperty("success").GetBoolean());

        var thread = Assert.Single(await ChatAsync(member)).GetProperty("chatThreadId").GetInt64();
        Task<(int Status, JsonElement Body)> SayAsync() =>
            member.FormAsync(HttpMethod.Post, "chat", $"thread/{thread}", ("messageContents", "{\"Type\":0,\"Version\":1,\"Data\":\"Hi\"}"));
        await SayAsync();
        Task<int> SaidAsync() => factory.DbAsync(db => db.ChatMessages.CountAsync(m => m.ThreadKey == ClubService.ChatKey(club) && m.Body == "Hi"));
        Assert.Equal(1, await SaidAsync());

        await SwitchAsync(false);
        Assert.Empty(await ChatAsync(member));
        await SayAsync();
        Assert.Equal(0, await SaidAsync());

        await SwitchAsync(true);
        Assert.Single(await ChatAsync(member));
        await SayAsync();
        Assert.Equal(1, await SaidAsync());
    }

    [Fact]
    public async Task The_page_of_a_club_you_just_deleted_still_loads_once()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var member = await TestPlayer.SignInAsync(factory);
        var club = await ClubAsync(owner, Open, (member, 0));
        string[] page = [$"club/{club}/details", $"club/{club}/hasDisabledClubChat"];

        Assert.True((await owner.SendAsync(HttpMethod.Delete, "clubs", $"club/{club}", null)).Body.GetProperty("success").GetBoolean());
        foreach (var part in page)
        {
            Assert.Equal(200, (await owner.GetAsync("clubs", part)).Status);
            Assert.Equal(404, (await member.GetAsync("clubs", part)).Status);
        }
        Assert.True((await owner.GetAsync("clubs", $"club/{club}/members")).Body.GetProperty("success").GetBoolean());
        Assert.False((await member.GetAsync("clubs", $"club/{club}/members")).Body.GetProperty("success").GetBoolean());
        Assert.Empty((await owner.GetAsync("clubs", "club/mine/member")).Body.EnumerateArray());

        var before = DateTime.UtcNow.AddMinutes(-2);
        await factory.DbAsync(db => db.Clubs.Where(c => c.Id == club).ExecuteUpdateAsync(s => s.SetProperty(c => c.UpdatedAt, before)));
        Assert.Equal(404, (await owner.GetAsync("clubs", page[0])).Status);
    }

    private Task<RoomEntity> RoomAsync(TestPlayer creator) => factory.AddAsync(new RoomEntity
    {
        Name = $"House{Guid.NewGuid():N}"[..20], CreatorPlayerId = creator.Id, Accessibility = 0,
        LocationReplicationId = "76d98498-60a1-430c-ab76-b54a29b7a163",
    });

    private static async Task<MatchmakingError> VisitAsync(TestPlayer player, string where)
    {
        var (status, body) = await player.FormAsync(HttpMethod.Post, "match", $"matchmake/{where}", ("JoinMode", 0));
        Assert.Equal(200, status);
        return (MatchmakingError)body.GetProperty("errorCode").GetInt32();
    }

    private Task<long> CreatorClubAsync(TestPlayer player) => factory.DbAsync(db => db.Clubs
        .Where(c => c.CreatorPlayerId == player.Id && c.ClubType == ClubEntity.TypeCreator).Select(c => c.Id).SingleOrDefaultAsync());

    private Task<List<MessageEntity>> UnreadAsync(TestPlayer player) => factory.DbAsync(db =>
        db.Messages.Where(m => m.RecipientPlayerId == player.Id && m.ReadAt == null).ToListAsync());

    private Task<int> TypeAsync(long clubId, TestPlayer player) => factory.DbAsync(async db =>
        await db.ClubMemberships.FirstOrDefaultAsync(m => m.ClubId == clubId && m.PlayerId == player.Id) is { } row
            ? ClubService.MembershipTypeFromPerms(row.Permissions)
            : ClubService.MembershipTypeNotMember);

    private static async Task<bool> OkAsync(
        TestPlayer by, HttpMethod method, long club, string action, params (string, object?)[] fields)
    {
        var (status, body) = await by.FormAsync(method, "clubs", $"club/{club}/members/{action}", fields);
        Assert.Equal(200, status);
        return body.GetProperty("success").GetBoolean();
    }

    private async Task<long> ClubAsync(TestPlayer owner, int joinability, params (TestPlayer Player, int Perms)[] members)
    {
        var club = await factory.AddAsync(new ClubEntity
        {
            Name = $"Club{Guid.NewGuid():N}"[..20], CreatorPlayerId = owner.Id, Joinability = joinability,
            Visibility = joinability == InviteOnly ? 0 : ClubEntity.VisibilityPublic,
        });
        await factory.AddAsync(
            new ClubMembershipEntity { ClubId = club.Id, PlayerId = owner.Id, Permissions = 127 },
            members.Select(m => (object)new ClubMembershipEntity { ClubId = club.Id, PlayerId = m.Player.Id, Permissions = m.Perms }).ToArray());
        return club.Id;
    }
}
