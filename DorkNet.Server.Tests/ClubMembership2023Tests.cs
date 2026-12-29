using System.Text.Json;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;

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
        Assert.Empty((await player.GetAsync("clubs", "club/mine/member")).Body.EnumerateArray());

        var (_, requests) = await owner.GetAsync("clubs", $"club/{club}/members/requests");
        var row = Assert.Single(requests.GetProperty("value").EnumerateArray());
        Assert.Equal(1, row.GetProperty("Status").GetInt32());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("InviterAccountId").ValueKind);

        Assert.True(await OkAsync(owner, HttpMethod.Post, club, "acceptrequest", ("accountId", player.Id)));
        Assert.Equal(ClubService.MembershipTypeMember, await TypeAsync(club, player));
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
            (await by.FormAsync(HttpMethod.Put, "clubs", $"club/{club}/permissions/20", ("banUnban", allowed))).Body.GetProperty("success").GetBoolean();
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
        var club = await ClubAsync(popular, Open);
        await me.FormAsync(HttpMethod.Post, "clubs", $"subscription/{popular.Id}", ("roomId", -1));
        await fan.FormAsync(HttpMethod.Post, "clubs", $"subscription/{popular.Id}", ("roomId", -1));
        // This one owns no club, and still belongs on the list.
        await me.FormAsync(HttpMethod.Post, "clubs", $"subscription/{recent.Id}", ("roomId", -1));

        var top = Assert.Single(await ListAsync("sort=MemberCount_Desc&skip=0&take=1"));
        Assert.Equal((popular.Id, club, 2), top);
        Assert.Equal([recent.Id, popular.Id], (await ListAsync("sort=NewestFirst&skip=0&take=10")).Select(r => r.Account));
        Assert.Equal((recent.Id, 0, 1), Assert.Single(await ListAsync("sort=OldestFirst&skip=1&take=10")));

        async Task<List<(long Account, long Club, int Count)>> ListAsync(string query) =>
            (await me.GetAsync("clubs", $"subscription/mine/member?{query}")).Body.EnumerateArray()
                .Select(r => (r.GetProperty("accountId").GetInt64(), r.GetProperty("clubId").GetInt64(), r.GetProperty("subscriberCount").GetInt32()))
                .ToList();
    }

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
        });
        await factory.AddAsync(
            new ClubMembershipEntity { ClubId = club.Id, PlayerId = owner.Id, Permissions = 127 },
            members.Select(m => (object)new ClubMembershipEntity { ClubId = club.Id, PlayerId = m.Player.Id, Permissions = m.Perms }).ToArray());
        return club.Id;
    }
}
