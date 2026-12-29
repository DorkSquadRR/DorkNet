using System.Text.Json;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;
using static DorkNet.Server.Tests.TestHelpers;

namespace DorkNet.Server.Tests;

/// <summary>Answers the client reads through <c>ExpandRecNetResult&lt;T&gt;</c>,
/// where the shape check in <see cref="ClientWireContractTests"/> is not enough.</summary>
public sealed class WrappedAnswers2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    [Fact]
    public async Task Announcement_lists_are_one_board_per_club()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var (first, second) = (await ClubAsync(player), await ClubAsync(player));
        var older = await factory.AddAsync(Post(first, "One"), Post(first, "Two"), Post(second, "Three"));
        await player.FormAsync(HttpMethod.Post, "clubs", $"announcements/club/{first}/{older.Id}/read");

        var boards = Value(await player.GetAsync("clubs", "announcements/mine")).EnumerateArray()
            .ToDictionary(b => Prop(b, "ClubId").GetInt64());
        Assert.Equal([first, second], boards.Keys.Order());
        Assert.Equal(2, Prop(boards[first], "Announcements").GetArrayLength());
        Assert.Equal(older.Id, Prop(boards[first], "LastReadAnnouncementId").GetInt64());
        Assert.Equal("Three", Prop(Assert.Single(Prop(boards[second], "Announcements").EnumerateArray()), "Title").GetString());

        // No clubs, no boards, and still an answer the client can read.
        using var loner = await TestPlayer.SignInAsync(factory);
        Assert.Equal(0, Value(await loner.GetAsync("clubs", "announcements/mine")).GetArrayLength());
        Assert.Equal(0, Value(await loner.GetAsync("clubs", "announcements/subscription/mine")).GetArrayLength());

        ClubAnnouncementEntity Post(long club, string title) => new() { ClubId = club, AuthorPlayerId = player.Id, Title = title, Body = "Hi" };
    }

    [Fact]
    public async Task Wishlist_changes_answer_in_the_envelope()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var added = Value(await player.FormAsync(HttpMethod.Put, "api", "api/itemWishlists/v1/wishlist/me/42"));
        Assert.Equal(42, Prop(added, "PurchasableItemId").GetInt32());
        Assert.Equal(JsonValueKind.Null, Value(await player.FormAsync(HttpMethod.Delete, "api", "api/itemWishlists/v1/wishlist/me/42")).ValueKind);
        Assert.Equal(0, (await player.GetAsync("api", "api/itemWishlists/v1/wishlist/me")).Body.GetArrayLength());
    }

    [Fact]
    public async Task A_refused_purchase_says_why_and_takes_nothing()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var item = await factory.DbAsync(db => db.StoreItems.FirstAsync(i => i.IsActive && i.CurrencyType == 2 && i.Price > 0));
        await factory.DbAsync(db => db.CurrencyBalances.Where(b => b.PlayerId == player.Id).ExecuteUpdateAsync(s => s.SetProperty(b => b.Balance, 0)));

        Assert.Equal("Insufficient funds.", await RefusedAsync("buyPurchaseReminder", new { PurchaseReminderId = item.Id, RequestedPrice = item.Price }));
        Assert.Equal("Price changed.", await RefusedAsync("buyPurchaseReminder", new { PurchaseReminderId = item.Id, RequestedPrice = item.Price + 1 }));
        Assert.Equal("Insufficient funds.", await RefusedAsync("buyForFreeGiftButton", new { PurchasableItemId = item.Id, RequestedPrice = 5, Count = 1 }));
        Assert.Equal("That item doesn't exist.", await RefusedAsync("buyForFreeGiftButton", new { PurchasableItemId = int.MaxValue, RequestedPrice = 0, Count = 1 }));
        Assert.False(await factory.DbAsync(db => db.PlayerInventory.AnyAsync(i => i.PlayerId == player.Id && i.ItemSlug == item.Slug)));

        async Task<string?> RefusedAsync(string route, object body)
        {
            var (status, answer) = await player.JsonAsync(HttpMethod.Post, "api", $"api/storefronts/v1/{route}", body);
            Assert.Equal(200, status);
            Assert.False(Prop(answer, "success").GetBoolean());
            return Prop(answer, "error").GetString();
        }
    }

    [Fact]
    public async Task A_stranger_cannot_change_a_club_and_is_told_so()
    {
        using var owner = await TestPlayer.SignInAsync(factory);
        using var stranger = await TestPlayer.SignInAsync(factory);
        var club = await ClubAsync(owner);
        var (status, body) = await stranger.FormAsync(HttpMethod.Put, "clubs", $"club/{club}/modify", ("name", "Mine now"));
        Assert.Equal(200, status);
        Assert.False(Prop(body, "success").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(Prop(body, "error").GetString()));
        Assert.NotEqual("Mine now", await factory.DbAsync(db => db.Clubs.Where(c => c.Id == club).Select(c => c.Name).SingleAsync()));
    }

    /// <summary>The value of an answer that must be a success.</summary>
    private static JsonElement Value((int Status, JsonElement Body) answer)
    {
        Assert.Equal(200, answer.Status);
        Assert.True(Prop(answer.Body, "success").GetBoolean(), answer.Body.ToString());
        return Prop(answer.Body, "value");
    }

    private async Task<long> ClubAsync(TestPlayer owner)
    {
        var club = await factory.AddAsync(new ClubEntity { Name = $"Club{Guid.NewGuid():N}"[..20], CreatorPlayerId = owner.Id });
        await factory.AddAsync(new ClubMembershipEntity { ClubId = club.Id, PlayerId = owner.Id, Permissions = ClubService.MembershipTypeOwner });
        return club.Id;
    }
}
