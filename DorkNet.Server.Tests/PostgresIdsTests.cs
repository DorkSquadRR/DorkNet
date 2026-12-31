using Microsoft.EntityFrameworkCore;
using static DorkNet.Server.Tests.TestHelpers;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using DorkNet.Server.Startup;

namespace DorkNet.Server.Tests;

public sealed class PostgresIdsTests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    [Fact]
    public async Task A_subroom_can_be_added_after_a_room_was_copied()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var room = await factory.AddAsync(new RoomEntity { Name = "CopySource", CreatorPlayerId = player.Id, CloningAllowed = true, Accessibility = 1 });
        var copy = await player.FormAsync(HttpMethod.Post, "rooms", $"rooms/{room.Id}/clone", ("name", "CopyResult"));
        Assert.True(Prop(copy.Body, "success").GetBoolean(), copy.Body.GetRawText());
        var id = Prop(Prop(copy.Body, "value"), "RoomId").GetInt64();
        var added = await player.FormAsync(HttpMethod.Post, "rooms", $"rooms/{id}/subrooms", ("name", "Second"));
        Assert.True(Prop(added.Body, "success").GetBoolean(), added.Body.GetRawText());
    }

    [Fact]
    public async Task A_playlist_can_be_made_next_to_the_built_in_ones()
    {
        using var player = await TestPlayer.SignInAsync(factory);
        var made = await player.FormAsync(HttpMethod.Post, "rooms", "playlists", ("name", "Mine"));
        Assert.True(Prop(made.Body, "success").GetBoolean(), made.Body.GetRawText());
    }

    /// <summary>The built-in rooms are 100 and up; on Postgres the counter came
    /// to them from 1, and then no room (or new player's dorm) could be made.</summary>
    [Fact]
    public async Task Rooms_can_be_made_past_the_built_in_ones()
    {
        await factory.DbAsync(async db =>
        {
            for (var i = 0; i < 150; i++) db.Rooms.Add(new RoomEntity { Name = $"Many{i}", CreatorPlayerId = 1 });
            return await db.SaveChangesAsync();
        });
    }

    /// <summary>Older versions left the counters behind the rows they wrote,
    /// and a start adds rows of its own.</summary>
    [Fact]
    public async Task A_server_starts_on_a_database_whose_counters_are_behind()
    {
        using var other = await TestPlayer.SignInAsync(factory);
        using var player = await TestPlayer.SignInAsync(factory);
        await factory.DbAsync(async db =>
        {
            await db.CurrencyBalances.Where(b => b.PlayerId == player.Id).ExecuteDeleteAsync();
            return db.Database.IsNpgsql() ? await db.Database.ExecuteSqlRawAsync(
                "SELECT setval(pg_get_serial_sequence('\"CurrencyBalances\"', 'Id'), (SELECT MIN(\"Id\") FROM \"CurrencyBalances\"), false)") : 0;
        });
        using var next = factory.WithWebHostBuilder(_ => { });
        using var client = next.CreateClient();
        Assert.True(await factory.DbAsync(db => db.CurrencyBalances.AnyAsync(b => b.PlayerId == player.Id)));
    }

    /// <summary>During an update one server imports a room while the next one
    /// starts and moves the counters.</summary>
    [Fact]
    public async Task Moving_the_counters_waits_for_numbers_just_handed_out()
    {
        await factory.DbAsync(async db =>
        {
            if (!db.Database.IsNpgsql()) return 0;
            await using var importing = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync("""SELECT setval(pg_get_serial_sequence('"Rooms"', 'Id'), 1, false)""");
            var taken = await RoomService.TakeRoomIdAsync(db);
            var moving = factory.DbAsync(async other => { await DatabaseBootstrap.SyncIdCountersAsync(other); return 0; });
            Assert.NotSame(moving, await Task.WhenAny(moving, Task.Delay(1500)));
            await importing.CommitAsync();
            await moving;
            var next = await RoomService.TakeRoomIdAsync(db);
            Assert.True(next > Math.Max(taken, await db.Rooms.MaxAsync(r => r.Id)), $"got {next}");
            return 0;
        });
    }

    /// <summary>What lies below 1000 is made a built-in room at the next start.</summary>
    [Fact]
    public async Task A_player_s_room_never_gets_a_built_in_number()
    {
        var room = await factory.AddAsync(new RoomEntity { Name = "Numbered", CreatorPlayerId = 1 });
        Assert.True(room.Id > 1000, $"got {room.Id}");
    }
}
