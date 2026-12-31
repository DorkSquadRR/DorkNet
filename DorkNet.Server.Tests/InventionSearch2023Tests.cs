using System.Text.Json;
using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Tests;

/// <summary>
/// <c>GET api/inventions/v2/search</c> as the 2023 client asks it
/// (<c>InventionListModel.BNPOKIGDCDI</c>): the typed words, a space, and the
/// picked filters as "#tag". "Trending" and the Maker Pen's store row send no
/// words at all, and mean everything.
/// </summary>
public sealed class InventionSearch2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    [Theory]
    [InlineData("", "Cube of Art,Big Cube,Party Hat")]
    [InlineData("&value=%20", "Cube of Art,Big Cube,Party Hat")]
    [InlineData("&value=%23all%20", "Cube of Art,Big Cube,Party Hat")]
    [InlineData("&value=cube", "Cube of Art,Big Cube")]
    [InlineData("&value=cube%20big", "Big Cube")]
    [InlineData("&value=%20%23art", "Cube of Art")]
    [InlineData("&value=cube%20%23art%23small", "Cube of Art")]
    [InlineData("&value=hat%20%23art", "")]
    public async Task Finds_what_the_store_asks_for(string value, string names)
    {
        using var player = await TestPlayer.SignInAsync(factory);
        await factory.DbAsync(async db =>
        {
            db.Inventions.RemoveRange(db.Inventions);
            db.Inventions.AddRange(
                Made("Cube of Art", "small,art", 3), Made("Big Cube", "decor", 2), Made("Party Hat", "party", 1),
                Made("Cube of Nobody", "art", 9, published: false), Made("Cube by Link", "art", 9, access: 2));
            return await db.SaveChangesAsync();

            InventionEntity Made(string name, string tags, int cheers, bool published = true, int access = 1) => new()
            {
                Name = name, TagsCsv = tags, CheerCount = cheers, IsPublished = published, Accessibility = access, CreatorPlayerId = player.Id,
            };
        });

        var (status, body) = await player.GetAsync("api", "api/inventions/v2/search?skip=0&take=100" + value);
        Assert.Equal(200, status);
        Assert.Equal(names, string.Join(',', body.EnumerateArray().Select(one => one.GetProperty("Name").GetString())));
    }
}
