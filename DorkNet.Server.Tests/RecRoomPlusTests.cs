using System.Text.Json;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static DorkNet.Server.Tests.TestHelpers;

namespace DorkNet.Server.Tests;

/// <summary>Everyone is a Rec Room Plus member. The client works the lower
/// price out itself from the storefront's percentage, so the server has to
/// charge exactly that.</summary>
public sealed class RecRoomPlusTests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    [Theory]
    [InlineData(100, 2, 90)]
    [InlineData(125, 2, 112)] // the client drops the fraction
    [InlineData(1, 2, 0)]
    [InlineData(0, 2, 0)]
    [InlineData(100, 1, 100)] // only tokens are discounted
    public void A_member_pays_less_tokens(long price, int currency, long expected) =>
        Assert.Equal(expected, RecRoomPlus.PriceFor(price, currency));

    [Fact]
    public async Task The_membership_has_everything_the_client_reads()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var (status, body) = await player.FormAsync(HttpMethod.Post, "api",
            "api/CampusCard/v1/UpdateAndGetSubscription", ("accessToken", ""));
        Assert.Equal(200, status);
        var mine = body.GetProperty("Subscription");
        Assert.Equal(player.Id, mine.GetProperty("RecNetPlayerId").GetInt64());
        Assert.Equal(0, mine.GetProperty("Level").GetInt32()); // Gold; the new menus refuse Platinum
        Assert.True(mine.GetProperty("ExpirationDate").GetDateTime() > DateTime.UtcNow.AddYears(1));
        foreach (var key in new[] { "SubscriptionId", "PlatformType", "PlatformId", "PlatformPurchaseId", "Period", "IsAutoRenewing", "CreatedAt", "ModifiedAt" })
            Assert.True(mine.TryGetProperty(key, out _), key);
        Assert.Equal(player.Id, body.GetProperty("PlatformAccountSubscribedPlayerId").GetInt64());
    }

    [Fact]
    public async Task A_storefront_carries_the_discount()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var (_, shop) = await player.GetAsync("api", "api/storefronts/v3/giftdropstore/3");
        Assert.Equal(RecRoomPlus.DiscountPercent, shop.GetProperty("SubscriberDiscountPercent").GetInt32());
    }

    /// <summary>The way older games buy.</summary>
    [Fact]
    public async Task An_item_costs_the_member_price_there_too()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var item = await factory.DbAsync(db => db.StoreItems.AsNoTracking()
            .Where(i => i.IsActive && i.CurrencyType == 2 && i.Price >= 100 && i.AvailableUntil == null).OrderBy(i => i.Id).FirstAsync());
        await using var scope = factory.Services.CreateAsyncScope();
        var level = scope.ServiceProvider.GetRequiredService<LevelService>();
        var price = RecRoomPlus.PriceFor(item.Price, 2);
        var before = await level.GetBalanceAsync(player.Id, 2);
        await level.GrantCurrencyAsync(player.Id, 2, price - before - 1, "test");
        Assert.Equal("insufficient_funds", await BuyAsync());
        await level.GrantCurrencyAsync(player.Id, 2, 1, "test");
        Assert.Equal("", await BuyAsync());
        Assert.Equal(0, await level.GetBalanceAsync(player.Id, 2));

        async Task<string?> BuyAsync() => Prop((await player.FormAsync(HttpMethod.Post, "api", "api/purchase/v1/processpurchase",
            ("ItemId", item.Id))).Body, "error").GetString();
    }

    [Fact]
    public async Task An_xp_boost_costs_the_member_price()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var level = scope.ServiceProvider.GetRequiredService<LevelService>();
        await level.GrantCurrencyAsync(player.Id, 2, 10_000, "test");
        var before = await level.GetBalanceAsync(player.Id, 2);
        var eventId = (await player.GetAsync("api", "api/progressionEvents/active")).Body.GetInt64();
        var offer = (await player.GetAsync("api", $"api/progressionEvents/{eventId}/xpboosts")).Body[0];
        var price = (int)RecRoomPlus.PriceFor(Prop(offer, "Cost").GetInt32(), 2);

        Assert.Equal(409, (await BuyAsync(price - 1)).Status);
        // Not the balance afterwards: a level gained by the boost pays tokens.
        var (status, body) = await BuyAsync(price);
        Assert.Equal((200, before - price), (status, body.GetProperty("Balance").GetInt64()));

        Task<(int Status, JsonElement Body)> BuyAsync(int shown) => player.FormAsync(HttpMethod.Post, "api",
            "api/storefronts/v1/buyProgressionEventXpBoost", ("progressionEventId", eventId),
            ("purchasableXpBoostId", Prop(offer, "ProgressionEventPurchasableXpBoostId").GetString()),
            ("requestedPrice", shown), ("expectedXp", Prop(offer, "XpCap").GetInt32()));
    }

    [Fact]
    public async Task News_keep_their_id_until_they_change_and_carry_a_picture()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        // The text a new server starts with doesn't get younger.
        Assert.Equal((await NewsAsync()).GetProperty("CreatedAt").GetDateTime(), (await NewsAsync()).GetProperty("CreatedAt").GetDateTime());

        await SaveAsync("First", "");
        var first = await NewsAsync();
        await SaveAsync("First", "");
        Assert.Equal(first.GetProperty("AnnouncementId").GetInt64(), (await NewsAsync()).GetProperty("AnnouncementId").GetInt64());

        await Task.Delay(1100); // the id is the second it changed
        await SaveAsync("First", "news.png");
        var changed = await NewsAsync();
        Assert.NotEqual(first.GetProperty("AnnouncementId").GetInt64(), changed.GetProperty("AnnouncementId").GetInt64());
        Assert.Equal("news.png", changed.GetProperty("ImageName").GetString());

        async Task<JsonElement> NewsAsync() => (await player.GetAsync("api", "api/announcement/v1/get")).Body[0];
        async Task SaveAsync(string message, string picture)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CommunityBoardService>().UpdateAsync(new CommunityBoardState
            {
                CurrentAnnouncement = new AnnouncementState { Message = message, ImageName = picture },
            });
        }
    }
}
