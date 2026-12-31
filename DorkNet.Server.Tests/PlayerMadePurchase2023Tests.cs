using System.Text.Json;
using DorkNet.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Tests;

/// <summary>Buying what other players made, and cheering it.</summary>
public sealed class PlayerMadePurchase2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    [Fact]
    public async Task A_bought_invention_is_kept_and_paid_for_once()
    {
        using var maker = await TestPlayer.SignInAsync(factory);
        using var buyer = await TestPlayer.SignInAsync(factory);
        var id = await MadeAsync(maker.Id, price: 40);
        await SetTokensAsync(buyer, 100);
        Assert.DoesNotContain(id, await MineAsync(buyer));

        Assert.Equal(0, await BuyAsync(40));
        Assert.Contains(id, await MineAsync(buyer));
        Assert.Contains(id, await MineAsync(maker));

        // The Maker Pen asks again for everything it puts down, also when the
        // price has changed or it isn't sold any more.
        Assert.Equal(0, await BuyAsync(40));
        await factory.DbAsync(db => db.Inventions.Where(i => i.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.IsPublished, false).SetProperty(i => i.Price, 70)));
        Assert.Equal(0, await BuyAsync(40));
        Assert.Contains(id, await MineAsync(buyer));
        Assert.Equal(200, (await buyer.GetAsync("api", $"api/inventions/v1/details?inventionId={id}")).Status);
        Assert.Equal(60, await TokensAsync(buyer));

        using var other = await TestPlayer.SignInAsync(factory);
        Assert.Equal(403, (await other.GetAsync("api", $"api/inventions/v1/details?inventionId={id}")).Status);

        async Task<int> BuyAsync(int price)
        {
            var (status, body) = await buyer.GetAsync("api", $"api/storefronts/v2/buyInvention?inventionId={id}&requestedPrice={price}&currencyType=2");
            Assert.Equal(200, status);
            return body.GetProperty("InventionResponse").GetProperty("Status").GetInt32();
        }
    }

    [Fact]
    public async Task Everyone_can_cheer_more_than_one_invention()
    {
        using var maker = await TestPlayer.SignInAsync(factory);
        using var fan = await TestPlayer.SignInAsync(factory);
        foreach (var id in new[] { await MadeAsync(maker.Id), await MadeAsync(maker.Id) })
        {
            Assert.Equal(200, (await fan.JsonAsync(HttpMethod.Post, "api", "api/inventions/v1/cheer", new { InventionId = id, Cheer = true })).Status);
            Assert.Equal(1, await factory.DbAsync(db => db.Inventions.Where(i => i.Id == id).Select(i => i.CheerCount).SingleAsync()));
        }
    }

    [Fact]
    public async Task A_bought_shirt_comes_with_the_answer_and_pays_its_creator()
    {
        using var maker = await TestPlayer.SignInAsync(factory);
        using var buyer = await TestPlayer.SignInAsync(factory);
        await SetTokensAsync(maker, 5);
        await SetTokensAsync(buyer, 100);
        var shirt = new CustomAvatarItemEntity { Name = "Shirt", IsPublic = true, Price = 40, CreatorPlayerId = maker.Id };
        await factory.AddAsync(shirt);

        for (var click = 0; click < 2; click++)
        {
            var (status, body) = await buyer.FormAsync(HttpMethod.Post, "econ", $"econ/customAvatarItems/v1/{shirt.PublicId}/purchase/?requestedPrice=40");
            Assert.Equal(200, status);
            Assert.True(body.GetProperty("success").GetBoolean());
            Assert.Equal(60, body.GetProperty("value").GetProperty("Balance").GetInt32());
            Assert.Equal(shirt.PublicId, body.GetProperty("value").GetProperty("Data").GetProperty("CustomAvatarItemId").GetGuid());
        }
        Assert.Equal(60, await TokensAsync(buyer));
        Assert.Equal(45, await TokensAsync(maker));
    }

    private Task<int> SetTokensAsync(TestPlayer player, long tokens) => factory.DbAsync(async db =>
    {
        await db.CurrencyBalances.Where(c => c.PlayerId == player.Id && c.CurrencyType == 2).ExecuteDeleteAsync();
        db.CurrencyBalances.Add(new() { PlayerId = player.Id, CurrencyType = 2, Balance = tokens });
        return await db.SaveChangesAsync();
    });

    private Task<long> TokensAsync(TestPlayer player) => factory.DbAsync(db => db.CurrencyBalances
        .Where(c => c.PlayerId == player.Id && c.CurrencyType == 2).Select(c => c.Balance).SingleAsync());

    private static async Task<long[]> MineAsync(TestPlayer player) =>
        [.. (await player.GetAsync("api", "api/inventions/v2/mine")).Body.EnumerateArray().Select(one => one.GetProperty("InventionId").GetInt64())];

    private Task<long> MadeAsync(long creator, int price = 0) => factory.DbAsync(async db =>
    {
        var made = new InventionEntity { Name = "Cubes", IsPublished = true, Accessibility = 1, CreatorPlayerId = creator, Price = price };
        db.Inventions.Add(made);
        await db.SaveChangesAsync();
        return made.Id;
    });
}
