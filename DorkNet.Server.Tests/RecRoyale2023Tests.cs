using System.Text.Json;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static DorkNet.Server.Tests.TestHelpers;

namespace DorkNet.Server.Tests;

/// <summary>Rec Royale's page on the watch: the level bar after a match and
/// the season tiers below it.</summary>
public sealed class RecRoyale2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    [Fact]
    public async Task Each_level_of_a_match_fills_the_bar_and_gives_its_acorns()
    {
        using var player = await TestPlayer.SignInAsync(factory, factory.ApexDomain);
        var (_, before) = await player.SendAsync(HttpMethod.Get, "api", "api/royale/v1/current", null);
        Assert.Equal((1, 0f), (Prop(before, "Level").GetInt32(), Bar(before)));

        // Second place without a hit: 190 XP, so level 1 (100 XP) is done.
        var small = await FinishAsync(player, rank: 2, eliminations: 0);
        Assert.Equal([(1, 1f), (2, 0.3f)], small);
        Assert.Equal(6, await AcornsAsync(player.Id));

        // 195 + 500 for the win + 250: level 2, 3 and 4 done at once.
        var win = await FinishAsync(player, rank: 1, eliminations: 10);
        Assert.Equal([2, 3, 4], win.Select(s => s.Level));
        Assert.Equal([1f, 1f], win.Take(2).Select(s => s.Bar));
        Assert.InRange(win[^1].Bar, 0.01f, 0.99f);
        Assert.Equal(6 + 7 + 8, await AcornsAsync(player.Id));

        var (_, now) = await player.SendAsync(HttpMethod.Get, "api", "api/royale/v1/current", null);
        Assert.Equal(win[^1], (Prop(now, "Level").GetInt32(), Bar(now)));
    }

    [Fact]
    public async Task A_match_gives_no_more_than_a_match_can()
    {
        using var player = await TestPlayer.SignInAsync(factory, factory.ApexDomain);
        var (status, answer) = await player.JsonAsync(HttpMethod.Post, "api", "api/royale/v2/matchcomplete", new
        {
            Rank = -1_000_000, NumEliminations = 80_000_000, SecondsAlive = int.MaxValue, WalkGame = true, CustomGame = false,
            ChestsOpened = 0, ShieldPotionsConsumed = 0, HealthPotionsConsumed = 0, SecondsInAir = 0,
        });
        Assert.Equal(200, status);
        Assert.Equal(200 + 100 * 25 + 60 * 60 / 10, Prop(answer, "TotalXPAwarded").GetInt64());
        Assert.Equal(0, await AwardedAsync(player, rank: 500_000_000));

        // Nor for more matches than anybody can play in an hour.
        for (var i = 2; i < GameRewardLimit.PerHour; i++) Assert.Equal(695, await AwardedAsync(player, rank: 1));
        Assert.Equal(0, await AwardedAsync(player, rank: 1));
    }

    private static async Task<long> AwardedAsync(TestPlayer player, int rank) =>
        Prop((await player.JsonAsync(HttpMethod.Post, "api", "api/royale/v2/matchcomplete", new { Rank = rank })).Body, "TotalXPAwarded").GetInt64();

    [Fact]
    public async Task Ten_acorns_unlock_the_next_tier_and_put_its_item_in_a_box()
    {
        using var player = await TestPlayer.SignInAsync(factory, factory.ApexDomain);
        await GrantAsync(player.Id, 200, 25);
        var season = await SeasonAsync(player);
        var tiers = Prop(season, "Tiers").EnumerateArray().ToList();
        Assert.Equal(20, tiers.Count);
        Assert.Equal(10, Price(tiers[0], 200));
        Assert.All(tiers, t => Assert.All(Prop(t, "Rewards").EnumerateArray(),
            r => Assert.Equal(JsonValueKind.Number, Prop(r, "SeasonXpBoost").ValueKind)));

        // Only the next tier is for sale, once, and only with enough acorns.
        Assert.Equal(4, (await BuyAsync(player, "buyTier", tiers[1], 200)).Result);
        Assert.Equal((0, 1), await BuyAsync(player, "buyTier", tiers[0], 200));
        Assert.Equal(4, (await BuyAsync(player, "buyTier", tiers[0], 200)).Result);
        Assert.Equal((0, 1), await BuyAsync(player, "buyTier", tiers[1], 200));
        Assert.Equal(2, (await BuyAsync(player, "buyTier", tiers[2], 200)).Result);
        Assert.Equal(5, await AcornsAsync(player.Id));
        Assert.Equal(2, Tier(await SeasonAsync(player)));

        var boxes = await BoxesAsync(player.Id);
        Assert.Equal(tiers.Take(2).Select(t => Item(t, elite: false)), boxes);
    }

    [Fact]
    public async Task Elite_gives_the_items_of_the_tiers_so_far_and_then_two_a_tier()
    {
        using var player = await TestPlayer.SignInAsync(factory, factory.ApexDomain);
        await GrantAsync(player.Id, 200, 20);
        var season = await SeasonAsync(player);
        var (tiers, elite) = (Prop(season, "Tiers").EnumerateArray().ToList(), Prop(season, "EliteUpgrade"));
        await BuyAsync(player, "buyTier", tiers[0], 200);
        await BuyAsync(player, "buyTier", tiers[1], 200);

        Assert.Equal(2, (await BuyAsync(player, "buyElite", elite, 2)).Result);
        await GrantAsync(player.Id, 2, 20_000);
        Assert.Equal((0, 2), await BuyAsync(player, "buyElite", elite, 2));
        Assert.Equal(4, (await BuyAsync(player, "buyElite", elite, 2)).Result);
        Assert.True(Prop(Prop(await SeasonAsync(player), "PersonalDetails"), "HasEliteUpgrade").GetBoolean());

        // Skipping the third one with tokens.
        Assert.Equal((0, 2), await BuyAsync(player, "buyTier", tiers[2], 2));
        Assert.Equal(3, Tier(await SeasonAsync(player)));
        Assert.Equal(
            tiers.Take(3).SelectMany(t => new[] { Item(t, elite: false), Item(t, elite: true) }).Order(),
            (await BoxesAsync(player.Id)).Order());
    }

    private static async Task<JsonElement> SeasonAsync(TestPlayer player) =>
        (await player.SendAsync(HttpMethod.Get, "api", "api/storefronts/v1/season/200", null)).Item2;

    private static int Tier(JsonElement season) =>
        Prop(Prop(season, "PersonalDetails"), "CurrentSeasonTier").GetInt32();

    /// <summary>The store item a tier gives.</summary>
    private static long Item(JsonElement tier, bool elite) =>
        Prop(Prop(Prop(tier, "Rewards").EnumerateArray().Single(r => Prop(r, "RequiresEliteUpgrade").GetBoolean() == elite),
            "GiftDrop"), "GiftDropId").GetInt64();

    private static long Price(JsonElement item, int currency) =>
        Prop(Prop(item, "Prices").EnumerateArray().Single(p => Prop(p, "CurrencyType").GetInt32() == currency), "Price").GetInt64();

    private static async Task<(int Result, int Boxes)> BuyAsync(TestPlayer player, string route, JsonElement item, int currency)
    {
        var (status, answer) = await player.JsonAsync(HttpMethod.Post, "api", $"api/storefronts/v2/{route}", new
        {
            StorefrontType = 200, PurchasableItemId = Prop(item, "PurchasableItemId").GetInt32(), CurrencyType = currency,
            RequestedPrice = Price(item, currency), Gift = (object?)null,
        });
        Assert.Equal(200, status);
        var update = Prop(answer, "BalanceUpdates")[0];
        return (Prop(update, "UpdateResponse").GetInt32(), Prop(update, "Data").GetArrayLength());
    }

    private async Task GrantAsync(long playerId, int currency, long amount)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<LevelService>().GrantCurrencyAsync(playerId, currency, amount, "test");
    }

    private Task<List<long>> BoxesAsync(long playerId) => factory.DbAsync(db =>
        db.GiftPackages.Where(g => g.RecipientPlayerId == playerId && !g.Consumed)
            .OrderBy(g => g.Id).Select(g => g.SourceStoreItemId).ToListAsync());

    private static async Task<List<(int Level, float Bar)>> FinishAsync(TestPlayer player, int rank, int eliminations)
    {
        var (status, answer) = await player.JsonAsync(HttpMethod.Post, "api", "api/royale/v2/matchcomplete", new
        {
            Rank = rank, NumEliminations = eliminations, SecondsAlive = 0, WalkGame = true, CustomGame = false,
            ChestsOpened = 0, ShieldPotionsConsumed = 0, HealthPotionsConsumed = 0, SecondsInAir = 0,
        });
        Assert.Equal(200, status);
        return Prop(answer, "NewProgress").EnumerateArray().Select(p => (Prop(p, "Level").GetInt32(), Bar(p))).ToList();
    }

    /// <summary>How the game fills its bar.</summary>
    private static float Bar(JsonElement p)
    {
        var from = Prop(p, "CurrentLevelXPThreshold").GetInt64();
        return (Prop(p, "TotalXP").GetInt64() - from) / (float)(Prop(p, "NextLevelXPThreshold").GetInt64() - from);
    }

    private Task<long> AcornsAsync(long playerId) => factory.DbAsync(db =>
        db.CurrencyBalances.Where(c => c.PlayerId == playerId && c.CurrencyType == 200).Select(c => c.Balance).SingleAsync());
}
