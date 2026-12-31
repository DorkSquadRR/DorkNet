using static DorkNet.Server.Tests.TestHelpers;

namespace DorkNet.Server.Tests;

/// <summary>Parts of <c>api/config/v2</c> the game can't do without.</summary>
public sealed class StartConfig2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    [Fact]
    public async Task The_start_config_has_every_part_the_game_reads()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var config = (await player.GetAsync("api", "api/config/v2")).Body;

        // Without it "Add Key" throws in the game.
        Assert.InRange(Prop(Prop(config, "RoomKeyConfig"), "MaxKeysPerRoom").GetInt32(), 1, 1000);
        Assert.Equal(15, Prop(Prop(config, "StorefrontConfig"), "MinPlayerLevelForGifting").GetInt32());
        Assert.Equal(60, Prop(Prop(config, "RoomCurrencyConfig"), "AwardCurrencyCooldownSeconds").GetInt32());

        // The game puts the rest of the link in place of {0}.
        var link = Prop(config, "ShareBaseUrl").GetString()!;
        Assert.EndsWith("/{0}", link);
        Assert.DoesNotContain("rec.net", link);
    }
}
