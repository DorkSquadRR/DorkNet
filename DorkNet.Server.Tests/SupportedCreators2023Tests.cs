using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Tests;

/// <summary>Supporting a creator, and what other players' profiles show of it.</summary>
public sealed class SupportedCreators2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    private const string Program = "api/influencerpartnerprogram/";

    [Fact]
    public async Task A_profile_shows_whom_the_player_supports()
    {
        using var fan = await TestPlayer.SignInAsync(factory);
        using var creator = await TestPlayer.SignInAsync(factory);

        Assert.Equal(0, await SupportedByAsync(creator, fan.Id));
        Assert.Equal(200, (await fan.FormAsync(HttpMethod.Post, "econ", Program + "support", ("influencerAccountId", creator.Id))).Status);

        Assert.Equal(creator.Id, await SupportedByAsync(creator, fan.Id));
        Assert.Equal(creator.Id, (await fan.GetAsync("econ", Program + "myinfluencer")).Body.GetInt64());
        Assert.Equal(0, await SupportedByAsync(fan, creator.Id));

        Assert.Equal(400, (await fan.FormAsync(HttpMethod.Post, "econ", Program + "support", ("influencerAccountId", fan.Id))).Status);
        Assert.Equal(200, (await fan.FormAsync(HttpMethod.Post, "econ", Program + "remove", ("influencerAccountId", creator.Id))).Status);
        Assert.Equal(0, await SupportedByAsync(creator, fan.Id));
    }

    [Fact]
    public async Task Only_players_who_published_something_are_influencers()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        await AddAsync(new RoomEntity { Name = "Dorm of " + player.Id, CreatorPlayerId = player.Id, IsDormRoom = true, Accessibility = 1 });
        await AddAsync(new RoomEntity { Name = "Secret of " + player.Id, CreatorPlayerId = player.Id, Accessibility = 0 });
        await AddAsync(new InventionEntity { Name = "Draft", CreatorPlayerId = player.Id });
        Assert.DoesNotContain(player.Id, await InfluencersAsync(player));

        await AddAsync(new InventionEntity { Name = "Chair", CreatorPlayerId = player.Id, IsPublished = true });
        Assert.Contains(player.Id, await InfluencersAsync(player));
    }

    private Task<int> AddAsync(object it) => factory.DbAsync(async db => { db.Add(it); return await db.SaveChangesAsync(); });

    private static async Task<long> SupportedByAsync(TestPlayer asks, long about) =>
        (await asks.GetAsync("econ", Program + "influencer?accountId=" + about)).Body.GetInt64();

    private static async Task<List<long>> InfluencersAsync(TestPlayer asks) =>
        (await asks.GetAsync("econ", Program + "influencers?take=1000")).Body.GetProperty("InfluencerIds").EnumerateArray().Select(id => id.GetInt64()).ToList();
}
