using System.Net.Http.Json;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DorkNet.Server.Tests;

/// <summary>Mutual friends, and the players somebody blocked on Steam.</summary>
public sealed class Friends2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    [Fact]
    public async Task Mutual_friends_are_relationships_of_mine()
    {
        using var me = await TestPlayer.SignInAsync(factory);
        using var ann = await TestPlayer.SignInAsync(factory);
        using var both = await TestPlayer.SignInAsync(factory);
        using var hers = await TestPlayer.SignInAsync(factory);
        await FriendsAsync((me.Id, ann.Id), (both.Id, me.Id), (ann.Id, both.Id), (ann.Id, hers.Id));

        var answer = await me.SendAsync(HttpMethod.Get, "api", $"api/relationships/mutualfriends?id={ann.Id}", null);
        var one = Assert.Single(answer.Body.EnumerateArray());
        Assert.Equal((both.Id, 3), (one.GetProperty("PlayerID").GetInt64(), one.GetProperty("RelationshipType").GetInt32()));
    }

    /// <summary>The number of friends on a profile is the length of this list.</summary>
    [Fact]
    public async Task Somebody_who_is_no_friend_any_more_is_not_listed()
    {
        using var me = await TestPlayer.SignInAsync(factory);
        using var ann = await TestPlayer.SignInAsync(factory);
        await FriendsAsync((me.Id, ann.Id));
        Assert.Equal(1, await ListedAsync());

        await me.SendAsync(HttpMethod.Post, "api", $"api/relationships/v1/mute?id={ann.Id}", null);
        await me.SendAsync(HttpMethod.Post, "api", $"api/relationships/v2/removefriend?id={ann.Id}", null);
        Assert.Equal(1, await ListedAsync()); // still muted
        await me.SendAsync(HttpMethod.Post, "api", $"api/relationships/v1/unmute?id={ann.Id}", null);
        Assert.Equal(0, await ListedAsync());

        async Task<int> ListedAsync() => (await me.GetAsync("api", "api/relationships/v2/get")).Body.GetArrayLength();
    }

    [Fact]
    public async Task Steam_blocks_count_here_too_and_an_unignore_lasts()
    {
        using var me = await TestPlayer.SignInAsync(factory);
        using var here = await TestPlayer.SignInAsync(factory);
        using var later = await TestPlayer.SignInAsync(factory);
        var (hereId, laterId) = ($"7656{here.Id}", $"7656{later.Id}");
        await InScopeAsync(s => s.GetRequiredService<PlayerService>().TagPlatformAsync(here.Id, 0, hereId));

        async Task ImportAsync() => Assert.Equal(200, (await me.SendAsync(HttpMethod.Post, "api",
            "api/relationships/v1/bulkignoreplatformusers",
            JsonContent.Create(new { Platform = 0, PlatformIds = new[] { hereId, laterId } }))).Status);

        await ImportAsync();
        Assert.Equal([here.Id], await IgnoredAsync(me.Id));

        await InScopeAsync(async s =>
        {
            await s.GetRequiredService<PlayerService>().TagPlatformAsync(later.Id, 0, laterId);
            await RelationshipQueries.ApplyPlatformBlocksAsync(s.GetRequiredService<DorkNetDbContext>(), later.Id);
        });
        Assert.Equal(new[] { here.Id, later.Id }.Order(), await IgnoredAsync(me.Id));

        await me.FormAsync(HttpMethod.Post, "api", "api/relationships/v1/unignore", ("PlayerId", $"{here.Id}"));
        await ImportAsync();
        Assert.Equal([later.Id], await IgnoredAsync(me.Id));
    }

    [Fact]
    public async Task A_message_to_many_may_name_a_room()
    {
        using var me = await TestPlayer.SignInAsync(factory);
        using var ann = await TestPlayer.SignInAsync(factory);
        // The game writes this one number as text.
        Assert.Equal(200, (await me.SendAsync(HttpMethod.Post, "api", "api/messages/v1/sendMultiple",
            JsonContent.Create(new { ToPlayerIds = new[] { ann.Id }, Type = 10, Data = "", RoomId = "101" }))).Status);
        await InScopeAsync(async s => Assert.Equal(101, await s.GetRequiredService<DorkNetDbContext>().Messages
            .Where(m => m.SenderPlayerId == me.Id && m.RecipientPlayerId == ann.Id).Select(m => m.RoomId).SingleAsync()));
    }

    private async Task<List<long>> IgnoredAsync(long player)
    {
        List<long> ids = [];
        await InScopeAsync(async s => ids = await s.GetRequiredService<DorkNetDbContext>().Relationships
            .Where(r => r.RequesterId == player && r.Ignored).Select(r => r.TargetId).Order().ToListAsync());
        return ids;
    }

    private Task FriendsAsync(params (long From, long To)[] pairs) => InScopeAsync(async s =>
    {
        var db = s.GetRequiredService<DorkNetDbContext>();
        db.Relationships.AddRange(pairs.Select(p => new RelationshipEntity
        {
            RequesterId = p.From, TargetId = p.To, Status = RelationshipStatus.Friend,
        }));
        await db.SaveChangesAsync();
    });

    private async Task InScopeAsync(Func<IServiceProvider, Task> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await work(scope.ServiceProvider);
    }
}
