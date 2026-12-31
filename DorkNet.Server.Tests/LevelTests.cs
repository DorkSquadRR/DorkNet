using DorkNet.Models.Config;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using static DorkNet.Server.Tests.TestHelpers;

namespace DorkNet.Server.Tests;

/// <summary>Levels as the game shows them: its bar is the XP since the last
/// level divided by what the config says the next one takes.</summary>
public sealed class LevelTests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    [Theory]
    [InlineData(1, 0), InlineData(2, 100), InlineData(4, 940), InlineData(15, 20_000), InlineData(101, 1_000_000)]
    public async Task The_level_bar_is_never_overfull(int level, int total)
    {
        using var player = await TestPlayer.SignInAsync(factory);
        await factory.DbAsync(db => db.Players.Where(p => p.Id == player.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Level, level).SetProperty(p => p.XP, total)));

        var (shown, xp) = await ShownAsync(player);
        Assert.Equal(level, shown);
        Assert.Equal(level, LevelService.LevelForXp(total));
        var steps = Prop((await player.GetAsync("api", "api/config/v2")).Body, "LevelProgressionMaps").EnumerateArray()
            .ToDictionary(e => Prop(e, "Level").GetInt32(), e => Prop(e, "RequiredXp").GetInt32());
        if (steps.TryGetValue(level + 1, out var next)) Assert.InRange(xp, 0, next - 1);
        else Assert.True(level >= LevelProgressionEntry.MaxLevel);
    }

    [Fact]
    public async Task A_level_out_of_a_box_stays()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var (before, _) = await ShownAsync(player);
        await OpenAsync(new() { Level = 3 });
        Assert.Equal((before + 3, 0), await ShownAsync(player));
        await OpenAsync(new() { Xp = 25 });
        Assert.Equal((before + 3, 25), await ShownAsync(player));

        async Task OpenAsync(GiftPackageEntity box)
        {
            box.RecipientPlayerId = player.Id;
            box.Message = "";
            await factory.AddAsync(box);
            Assert.Equal(200, (await player.FormAsync(HttpMethod.Post, "api", "api/avatar/v2/gifts/consume/", ("Id", box.Id), ("UnlockedLevel", 1))).Status);
        }
    }

    private static async Task<(int Level, int Xp)> ShownAsync(TestPlayer player)
    {
        var body = (await player.GetAsync("api", $"api/players/v2/progression/{player.Id}")).Body;
        return (Prop(body, "Level").GetInt32(), Prop(body, "XP").GetInt32());
    }
}
