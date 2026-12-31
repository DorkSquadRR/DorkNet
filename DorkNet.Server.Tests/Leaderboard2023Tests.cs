using System.Text.Json;
using DorkNet.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;
using static DorkNet.Server.Tests.TestHelpers;

namespace DorkNet.Server.Tests;

/// <summary>The boards of Stunt Runner and of maker rooms, asked for the way
/// the 2023 game does.</summary>
public sealed class Leaderboard2023Tests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    /// <summary>Stunt Runner's whole course; the lowest time wins.</summary>
    private const int TotalTime = 7;

    private const int Everybody = 0, Friends = 1;
    private const int Success = 0, Refused = 1;

    [Fact]
    public async Task A_first_time_is_saved_and_an_old_session_cannot_replace_it()
    {
        const long room = 910001;
        using var player = await TestPlayer.SignInAsync(factory, factory.ApexDomain);

        // The game keeps a score only if it beats the stored one. A 0 here
        // would mean that no time ever does.
        Assert.Equal(404, (await AskRankAsync(player, room)).Status);

        Assert.Equal(Success, await SaveAsync(player, room, 90_000, null));
        var first = await RankAsync(player, room);
        Assert.Equal((90_000, 0), (Prop(first, "score").GetInt32(), Prop(first, "rank").GetInt32()));

        Assert.Equal(Success, await SaveAsync(player, room, 80_000, 90_000));
        Assert.Equal(Refused, await SaveAsync(player, room, 85_000, 90_000));
        Assert.Equal(80_000, Prop(await RankAsync(player, room), "score").GetInt32());
    }

    [Fact]
    public async Task The_lowest_time_leads_where_the_game_says_so()
    {
        const long room = 910002;
        var players = await PlayersAsync(3);
        for (var i = 0; i < players.Count; i++)
            await SaveAsync(players[i], room, 30_000 + i * 10_000, null);

        var fastestFirst = players.Select(p => p.Id).ToArray();
        Assert.Equal(fastestFirst, Ids(await TopAsync(players[0], room, lowestFirst: true)));
        Assert.Equal(fastestFirst.Reverse(), Ids(await TopAsync(players[0], room, lowestFirst: false)));
        Assert.Equal(2, Prop(await RankAsync(players[2], room), "rank").GetInt32());

        // The admin panel shows the board the same way round, until somebody
        // there names it.
        await TopAsync(players[0], room, lowestFirst: true);
        Assert.True((await MetaAsync(room)).LowerIsBetter);
        await factory.DbAsync(db => db.LeaderboardChannelMeta.Where(c => c.RoomId == room)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.Name, "Races")));
        await TopAsync(players[0], room, lowestFirst: false);
        Assert.True((await MetaAsync(room)).LowerIsBetter);
        players.ForEach(p => p.Dispose());
    }

    [Fact]
    public async Task The_friends_board_has_only_friends_and_the_player()
    {
        const long room = 910003;
        var players = await PlayersAsync(3);
        await factory.DbAsync(async db =>
        {
            db.Relationships.Add(new RelationshipEntity
            {
                RequesterId = players[1].Id, TargetId = players[0].Id, Status = RelationshipStatus.Friend,
            });
            return await db.SaveChangesAsync();
        });
        await SaveAsync(players[0], room, 50_000, null);
        await SaveAsync(players[1], room, 60_000, null);
        await SaveAsync(players[2], room, 40_000, null);

        Assert.Equal([players[2].Id, players[0].Id, players[1].Id], Ids(await NearbyAsync(players[0], room, 8, Everybody)));
        Assert.Equal([players[0].Id, players[1].Id], Ids(await NearbyAsync(players[0], room, 8, Friends)));
        players.ForEach(p => p.Dispose());
    }

    [Fact]
    public async Task The_board_around_a_player_is_as_long_as_the_game_asked()
    {
        const long room = 910004;
        var players = await PlayersAsync(6);
        for (var i = 0; i < players.Count; i++)
            await SaveAsync(players[i], room, 10_000 + i, null);
        using var newcomer = await TestPlayer.SignInAsync(factory, factory.ApexDomain);

        // The best one is 0; the game shows it as 1.
        await SeesAsync(players[0], 0, 1, 2, 3);
        await SeesAsync(players[3], 1, 2, 3, 4);
        await SeesAsync(players[5], 2, 3, 4, 5);
        await SeesAsync(newcomer, 0, 1, 2, 3);
        players.ForEach(p => p.Dispose());

        async Task SeesAsync(TestPlayer player, params int[] ranks) =>
            Assert.Equal(ranks, Ranks(await NearbyAsync(player, room, ranks.Length, Everybody)));
    }

    private async Task<List<TestPlayer>> PlayersAsync(int count)
    {
        var players = new List<TestPlayer>();
        for (var i = 0; i < count; i++)
            players.Add(await TestPlayer.SignInAsync(factory, factory.ApexDomain));
        return players;
    }

    private Task<LeaderboardChannelMetaEntity> MetaAsync(long room) =>
        factory.DbAsync(db => db.LeaderboardChannelMeta.AsNoTracking().SingleAsync(c => c.RoomId == room));

    private static async Task<int> SaveAsync(TestPlayer player, long room, int value, int? current) =>
        (await AskAsync(player, "CheckAndSetStat", new
        {
            StatChannel = TotalTime, RoomId = room, StatValue = value, CurrentStatValue = current,
        })).GetInt32();

    private static async Task<JsonElement> RankAsync(TestPlayer player, long room)
    {
        var (status, rank) = await AskRankAsync(player, room);
        Assert.Equal(200, status);
        return rank;
    }

    private static Task<(int Status, JsonElement Body)> AskRankAsync(TestPlayer player, long room) =>
        player.JsonAsync(HttpMethod.Post, "leaderboard", "leaderboard/GetPlayerRank", new
        {
            PlayerId = player.Id, StatChannel = TotalTime, RoomId = room, FilterType = Everybody, SortAscending = true,
        });

    private static Task<JsonElement> TopAsync(TestPlayer player, long room, bool lowestFirst) =>
        AskAsync(player, "GetRanks", new
        {
            PlayerId = player.Id, StatChannel = TotalTime, RoomId = room, FilterType = Everybody,
            SortAscending = lowestFirst, RankStart = 0, RankEnd = 7,
        });

    private static Task<JsonElement> NearbyAsync(TestPlayer player, long room, int rows, int filter) =>
        AskAsync(player, "GetNearbyScores", new
        {
            PlayerId = player.Id, StatChannel = TotalTime, RoomId = room, FilterType = filter,
            SortAscending = true, WindowSize = rows,
        });

    private static long[] Ids(JsonElement board) =>
        Prop(board, "rows").EnumerateArray().Select(r => Prop(r, "playerId").GetInt64()).ToArray();

    private static int[] Ranks(JsonElement board) =>
        Prop(board, "rows").EnumerateArray().Select(r => Prop(r, "rank").GetInt32()).ToArray();

    private static async Task<JsonElement> AskAsync(TestPlayer player, string question, object body)
    {
        var (status, answer) = await player.JsonAsync(HttpMethod.Post, "leaderboard", $"leaderboard/{question}", body);
        Assert.Equal(200, status);
        return answer;
    }
}
