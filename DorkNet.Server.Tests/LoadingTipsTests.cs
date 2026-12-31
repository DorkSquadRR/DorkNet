using DorkNet.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;
using static DorkNet.Server.Tests.TestHelpers;

namespace DorkNet.Server.Tests;

public sealed class LoadingTipsTests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    [Fact]
    public async Task A_new_server_shows_its_rooms_until_an_admin_adds_tips()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var builtIn = await TipsAsync();
        Assert.True(builtIn.Length > 10);
        Assert.Contains("^Paintball", builtIn);
        Assert.DoesNotContain("^Quarry", builtIn); // has no picture of its own

        var tip = await factory.AddAsync(new LoadingScreenTipEntity { Title = "Mine", Message = "Hi" });
        Assert.Equal(["Mine"], await TipsAsync());

        // Switched off by the admin: nothing comes back in its place.
        await factory.DbAsync(db => db.LoadingScreenTips.Where(t => t.Id == tip.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsActive, false)));
        Assert.Empty(await TipsAsync());

        async Task<string[]> TipsAsync()
        {
            var tips = (await player.GetAsync("cdn", "config/LoadingScreenTipData")).Body.EnumerateArray().ToArray();
            Assert.All(tips, t => Assert.Equal(Prop(t, "ImageName").GetString() != "", Prop(t, "HasImage").GetBoolean()));
            return [.. tips.Select(t => Prop(t, "Title").GetString()!)];
        }
    }
}
