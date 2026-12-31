using DorkNet.Server.Services;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Tests;

public sealed class Playlists2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    /// <summary>The home page keeps grey boxes in this row until it gets rooms.</summary>
    [Fact]
    public async Task The_best_rooms_are_the_public_ones_with_the_most_cheers()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        await factory.DbAsync(async db =>
        {
            var room = await db.Rooms.FirstAsync(r => r.Name == "Paddleball");
            room.CheerCount = 1_000_000;
            return await db.SaveChangesAsync();
        });
        // A player's own list doesn't get in between.
        await player.FormAsync(HttpMethod.Post, "rooms", "playlists", ("name", "bestofrecroom"));

        var (_, list) = await player.GetAsync("rooms", $"playlists?name={PlaylistService.BestRooms}&include=1");

        var names = list.GetProperty("Rooms").EnumerateArray().Select(r => r.GetProperty("Name").GetString()).ToList();
        Assert.Equal("Paddleball", names[0]);
        Assert.True(names.Count > 5);
        Assert.DoesNotContain("MakerRoom", names);

        var (_, curated) = await player.GetAsync("rooms", "rooms/curated_playlists");
        Assert.DoesNotContain(list.GetProperty("PlaylistId").GetInt64(), curated.EnumerateArray().Select(i => i.GetInt64()));
    }
}
