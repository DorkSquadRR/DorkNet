using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Auth;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;

namespace DorkNet.Server.Controllers.API.Leaderboard;

/// <summary>
/// leaderboard.{rec.net,localhost}/leaderboard/* — per-stat-channel
/// leaderboard reads + writes. URLs verified against
/// <c>Cpp2IL_ISIL/.../RecNet/Leaderboards.txt:1934, 2416, 2700</c>:
///
///   POST leaderboard/SetStat        body: SetStatRequestDTO
///       <c>{StatChannel(int), RoomId(long), StatValue(int)}</c>
///   POST leaderboard/GetPlayerRank  body: GetPlayerRankData
///       <c>{PlayerId(int), StatChannel(int), RoomId(long)}</c>
///
/// **Subdomain matters**: the client uses
/// <c>Core.SendRequest(method, Service.Leaderboard, requestUri)</c>
/// where <c>Service.Leaderboard = 9</c> resolves via the
/// <c>RecRoomConfig.ServiceUrls</c> map (we serve via
/// <c>api/config/v2</c>) to <c>https://leaderboard.{apex}</c>. So
/// the actual outbound URL is <c>leaderboard.localhost/leaderboard/SetStat</c>
/// — not <c>api.localhost/api/leaderboard/...</c>.
///
/// Response shapes:
///   SetStat → RequestResult ack <c>{success:true,error:""}</c>
///   CheckAndSetStat → a bare number, <see cref="SetStatResult"/>
///   GetPlayerRank → <c>{playerId, score, rank}</c>, or 404 when the player has
///   no score yet
///   GetNearbyScores / GetRanks → <c>{rows:[{playerId, score, rank}]}</c>
///
/// Ranks count from 0 in questions and answers: the 2023 game takes one off
/// before it asks (GMHDPPLGMDP.KBOLLGPDMPC) and adds one to what it shows.
///
/// Without explicit subdomain routing the request fell through to
/// <see cref="GlobalCatchAllController"/> which returns <c>[]</c>;
/// the client's <c>Util.Deserialize&lt;Entry&gt;</c> tried to cast
/// list-as-dictionary →
/// <c>InvalidCastException: Unable to cast 'List' to 'Dictionary'</c>
/// → "Failed to retrieve leaderboard: Malformed Response".
///
/// We bind both the leaderboard subdomain (canonical) AND the api
/// host (defensive — some 2020 builds may proxy via api/) so either
/// path lands here.
/// </summary>
[ApiController]
public class LeaderboardController(
    DorkNetDbContext db,
    ServerSettingsService settings,
    PlayerPresenceService playerPresence) : ControllerBase
{
    public sealed class SetStatRequest
    {
        public int StatChannel { get; set; }
        public long RoomId { get; set; }
        public int StatValue { get; set; }
    }

    /// <summary>POST <c>/leaderboard/SetStat</c> on the leaderboard
    /// subdomain (canonical client path) AND <c>/api/leaderboard/SetStat</c>
    /// on the api host (legacy / proxy fallback).
    ///
    /// **Wire semantics**: the watch's
    /// <c>Leaderboards.ConditionalSetStat_ReturningNewValue</c>
    /// (Cpp2IL_ISIL/.../RecNet/Leaderboards.txt:645) handles the
    /// per-channel direction (high-score vs low-time-better) LOCALLY
    /// via a SetMode enum and only POSTs to <c>SetStat</c> when the
    /// new value should replace the cached one. The wire request
    /// itself carries no direction hint — it's just
    /// <c>{StatChannel, RoomId, StatValue}</c>. So the server must
    /// trust the client and assign unconditionally; an earlier
    /// <c>Math.Max</c> here silently kept the LARGEST value, which
    /// broke channels like StuntRunner (channel 7, low elapsed time
    /// wins) where the watch posts the new best and we'd discard it
    /// for any prior worse value.</summary>
    [HttpPost("/leaderboard/SetStat")]
    [HttpPost("/api/leaderboard/SetStat")]
    [Authorize]
    public async Task<IActionResult> SetStat([FromBody] SetStatRequest req)
    {
        var pid = this.RequireCurrentPlayerId();
        var roomId = ResolveRoomId(req.RoomId, pid);
        var row = await db.LeaderboardStats.FirstOrDefaultAsync(s =>
            s.RoomId == roomId && s.PlayerId == pid && s.StatChannel == req.StatChannel);
        if (row is null)
        {
            row = new LeaderboardStatEntity
            {
                PlayerId = pid,
                RoomId = roomId,
                StatChannel = req.StatChannel,
                Value = req.StatValue,
            };
            db.LeaderboardStats.Add(row);
        }
        else
        {
            row.Value = req.StatValue;
            row.UpdatedAt = DateTime.UtcNow;
        }

        // Auto-attach the channel to whichever room the score came
        // from so every room implicitly gets its own leaderboards.
        // The watch's <c>SetStatRequestDTO</c> carries
        // <c>RoomId</c> (see Cpp2IL_ISIL .../SetStatRequestDTO);
        // when it's zero (rare — direct stat report outside a room
        // context) fall back to the player's current presence so a
        // stray score still gets bucketed somewhere visible.
        if (roomId > 0)
        {
            var meta = await db.LeaderboardChannelMeta
                .FirstOrDefaultAsync(c => c.RoomId == roomId && c.Channel == req.StatChannel);
            if (meta is null)
            {
                // First time this channel reports. Stamp a meta row so
                // the admin SPA's per-room Leaderboards tab surfaces it
                // immediately, with a placeholder name the admin can
                // rename later. Direction defaults to higher-is-better;
                // admin flips the toggle for time-trial channels.
                db.LeaderboardChannelMeta.Add(new LeaderboardChannelMetaEntity
                {
                    Channel = req.StatChannel,
                    RoomId = roomId,
                    Name = PlaceholderName(req.StatChannel),
                    LowerIsBetter = false,
                    ValueFormat = "count",
                });
            }
        }

        await db.SaveChangesAsync();
        return Ok(new { success = true, error = "" });
    }

    /// <summary>What <c>CheckAndSetStat</c> answers, as a bare number (the
    /// game's <c>GMHDPPLGMDP.KLLFFIDADCN</c>). Anything but
    /// <see cref="Success"/> makes the game forget the score it remembered and
    /// ask again before the next one.</summary>
    public enum SetStatResult
    {
        Success = 0,
        InvalidStat = 1,
        RedisConnectionError = 2,
    }

    /// <summary>POST <c>/leaderboard/CheckAndSetStat</c>: the only way the 2023
    /// game saves a score. The game has already decided that the new value is
    /// the better one, so the server doesn't judge that again.
    ///
    /// <c>CurrentStatValue</c> is the score the game believes is stored (null
    /// when it knows of none). If another score is stored by now, the new one
    /// is refused, so an old session can't replace a better score.</summary>
    [HttpPost("/leaderboard/CheckAndSetStat")]
    [HttpPost("/api/leaderboard/CheckAndSetStat")]
    [Authorize]
    public async Task<IActionResult> CheckAndSetStat([FromBody] CheckAndSetStatRequest req)
    {
        var pid = this.RequireCurrentPlayerId();
        var roomId = ResolveRoomId(req.RoomId, pid);
        var row = await db.LeaderboardStats.FirstOrDefaultAsync(s =>
            s.RoomId == roomId && s.PlayerId == pid && s.StatChannel == req.StatChannel);

        if (req.CurrentStatValue is int expected && row is not null && row.Value != expected)
            return Ok((int)SetStatResult.InvalidStat);

        if (row is null)
        {
            row = new LeaderboardStatEntity
            {
                PlayerId = pid,
                RoomId = roomId,
                StatChannel = req.StatChannel,
                Value = req.StatValue,
            };
            db.LeaderboardStats.Add(row);
        }
        else
        {
            row.Value = req.StatValue;
            row.UpdatedAt = DateTime.UtcNow;
        }

        await EnsureChannelMetaAsync(roomId, req.StatChannel);
        await db.SaveChangesAsync();
        return Ok((int)SetStatResult.Success);
    }

    public sealed class CheckAndSetStatRequest
    {
        public int StatChannel { get; set; }
        public long RoomId { get; set; }
        public int StatValue { get; set; }

        /// <summary>The value the client believes is stored. Null = write
        /// unconditionally.</summary>
        public int? CurrentStatValue { get; set; }
    }

    /// <summary>Stamp a placeholder channel-meta row the first time a channel
    /// reports, so the admin SPA's per-room Leaderboards tab surfaces it.</summary>
    private async Task EnsureChannelMetaAsync(long roomId, int statChannel)
    {
        if (roomId <= 0) return;
        var meta = await db.LeaderboardChannelMeta
            .FirstOrDefaultAsync(c => c.RoomId == roomId && c.Channel == statChannel);
        if (meta is not null) return;
        db.LeaderboardChannelMeta.Add(new LeaderboardChannelMetaEntity
        {
            Channel = statChannel,
            RoomId = roomId,
            Name = PlaceholderName(statChannel),
            LowerIsBetter = false,
            ValueFormat = "count",
        });
    }

    /// <summary>The fields every leaderboard question of the 2023 game has
    /// (<c>RecNet.GetRankRequestDTO</c>).</summary>
    public class GetPlayerRankRequest
    {
        public int PlayerId { get; set; }
        public int StatChannel { get; set; }
        public long RoomId { get; set; }

        /// <summary>0 = everybody, 1 = the player and their friends.</summary>
        public int FilterType { get; set; }

        /// <summary>True when the lowest value is the best one, as with the
        /// times of Stunt Runner.</summary>
        public bool SortAscending { get; set; }
    }

    private const int FriendsOnly = 1;

    /// <summary>POST <c>/leaderboard/GetPlayerRank</c>. A player without a
    /// score gets 404, which the game reads as "none yet" (it sends this with
    /// <c>SendWithNullableResponseAsync</c>; an empty answer or <c>null</c>
    /// counts as a failure there). The game keeps a new score only if it beats
    /// the one from here, so a made-up 0 would mean that no time is ever good
    /// enough on a board where the lowest value wins.</summary>
    [HttpPost("/leaderboard/GetPlayerRank")]
    [HttpPost("/api/leaderboard/GetPlayerRank")]
    public async Task<IActionResult> GetPlayerRank([FromBody] GetPlayerRankRequest req)
    {
        var pid = PlayerOf(req);
        var board = await BoardAsync(req, pid);
        var mine = await board.FirstOrDefaultAsync(s => s.PlayerId == pid);
        if (mine is null) return NotFound();
        return Ok(Entry(mine, await RankAsync(board, mine, req.SortAscending)));
    }

    public sealed class GetNearbyScoresRequest : GetPlayerRankRequest
    {
        /// <summary>How many rows the board shows.</summary>
        public int WindowSize { get; set; }
    }

    /// <summary>POST <c>/leaderboard/GetNearbyScores</c>: the part of the board
    /// around the player, <c>WindowSize</c> rows in all. A player who isn't on
    /// the board sees its top.</summary>
    [HttpPost("/leaderboard/GetNearbyScores")]
    [HttpPost("/api/leaderboard/GetNearbyScores")]
    public async Task<IActionResult> GetNearbyScores([FromBody] GetNearbyScoresRequest req)
    {
        var pid = PlayerOf(req);
        var window = Math.Clamp(req.WindowSize, 1, 100);
        var board = await BoardAsync(req, pid);
        var mine = await board.FirstOrDefaultAsync(s => s.PlayerId == pid);
        var first = 0;
        if (mine is not null)
        {
            var rank = await RankAsync(board, mine, req.SortAscending);
            var last = await board.CountAsync();
            first = Math.Max(0, Math.Min(rank - window / 2, last - window));
        }
        return Ok(await RowsAsync(board, req.SortAscending, first, window));
    }

    public sealed class GetRanksRequest : GetPlayerRankRequest
    {
        public int RankStart { get; set; }
        public int RankEnd { get; set; }
    }

    /// <summary>POST <c>/leaderboard/GetRanks</c>: the rows from
    /// <c>RankStart</c> to <c>RankEnd</c>, both included.</summary>
    [HttpPost("/leaderboard/GetRanks")]
    [HttpPost("/api/leaderboard/GetRanks")]
    public async Task<IActionResult> GetRanks([FromBody] GetRanksRequest req)
    {
        var first = Math.Max(0, req.RankStart);
        var count = Math.Clamp(Math.Max(first, req.RankEnd) - first + 1, 1, 200);
        var board = await BoardAsync(req, PlayerOf(req));
        return Ok(await RowsAsync(board, req.SortAscending, first, count));
    }

    private long PlayerOf(GetPlayerRankRequest req) =>
        req.PlayerId > 0 ? req.PlayerId : this.CurrentPlayerId() ?? 0;

    /// <summary>The scores one question is about.</summary>
    private async Task<IQueryable<LeaderboardStatEntity>> BoardAsync(GetPlayerRankRequest req, long playerId)
    {
        var roomId = ResolveRoomId(req.RoomId, playerId);
        await RememberDirectionAsync(roomId, req.StatChannel, req.SortAscending);
        var board = db.LeaderboardStats.AsNoTracking()
            .Where(s => s.RoomId == roomId && s.StatChannel == req.StatChannel);
        if (req.FilterType != FriendsOnly) return board;
        var people = await RelationshipQueries.EffectiveFriendIdsAsync(db, settings, playerId);
        people.Add(playerId);
        return board.Where(s => people.Contains(s.PlayerId));
    }

    /// <summary>Best first. Of two equal scores the older one is ahead.</summary>
    private static IOrderedQueryable<LeaderboardStatEntity> Sorted(
        IQueryable<LeaderboardStatEntity> board, bool lowestFirst) =>
        (lowestFirst ? board.OrderBy(s => s.Value) : board.OrderByDescending(s => s.Value))
        .ThenBy(s => s.UpdatedAt).ThenBy(s => s.PlayerId);

    private static async Task<int> RankAsync(
        IQueryable<LeaderboardStatEntity> board, LeaderboardStatEntity mine, bool lowestFirst) =>
        await board.CountAsync(s =>
            (lowestFirst ? s.Value < mine.Value : s.Value > mine.Value) ||
            (s.Value == mine.Value &&
             (s.UpdatedAt < mine.UpdatedAt ||
              (s.UpdatedAt == mine.UpdatedAt && s.PlayerId < mine.PlayerId))));

    private static async Task<object> RowsAsync(
        IQueryable<LeaderboardStatEntity> board, bool lowestFirst, int first, int count)
    {
        var rows = await Sorted(board, lowestFirst).Skip(first).Take(count).ToListAsync();
        // The game reads an object with "rows"; a bare list is an error there.
        return new { rows = rows.Select((s, i) => Entry(s, first + i)).ToArray() };
    }

    private static object Entry(LeaderboardStatEntity s, int rank) =>
        new { playerId = (int)s.PlayerId, score = s.Value, rank };

    /// <summary>The game says with every question which end of a board is the
    /// best one. Keep that for the admin panel, unless somebody there has given
    /// the board a name and with it their own settings.</summary>
    private async Task RememberDirectionAsync(long roomId, int channel, bool lowestFirst)
    {
        var unnamed = PlaceholderName(channel);
        await db.LeaderboardChannelMeta
            .Where(c => c.RoomId == roomId && c.Channel == channel
                && c.Name == unnamed && c.LowerIsBetter != lowestFirst)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.LowerIsBetter, lowestFirst));
    }

    private static string PlaceholderName(int channel) => $"Channel {channel}";

    /// <summary>Top-N for a channel. Used by the admin tooling and
    /// by the watch's full-leaderboard scoreboard view.</summary>
    [HttpGet("/leaderboard/Top")]
    [HttpGet("/api/leaderboard/Top")]
    public async Task<IActionResult> Top([FromQuery] int channel, [FromQuery] long roomId = 0, [FromQuery] int take = 50)
    {
        take = Math.Clamp(take, 1, 200);
        var resolvedRoomId = ResolveRoomId(roomId, this.CurrentPlayerId() ?? 0);
        var lowerIsBetter = await IsLowerIsBetterAsync(resolvedRoomId, channel);
        var query = db.LeaderboardStats
            .Where(s => s.RoomId == resolvedRoomId && s.StatChannel == channel);
        query = lowerIsBetter ? query.OrderBy(s => s.Value) : query.OrderByDescending(s => s.Value);
        var rows = await query.Take(take).ToListAsync();
        // FullLeaderboard wire shape: GlobalOverall / GlobalPeriodic /
        // FriendsOverall / FriendsPeriodic + NextResetUTC. Use the
        // same Entry list for all four buckets — friends-vs-global
        // can come later.
        var entries = rows.Select((s, i) => new
        {
            playerId = (int)s.PlayerId,
            score = s.Value,
            rank = i + 1,
        }).ToArray();
        return Ok(new
        {
            GlobalOverall = entries,
            GlobalPeriodic = entries,
            FriendsOverall = Array.Empty<object>(),
            FriendsPeriodic = Array.Empty<object>(),
            NextResetUTC = DateTime.UtcNow.AddDays(7),
        });
    }

    private long ResolveRoomId(long requestedRoomId, long playerId)
    {
        if (requestedRoomId > 0) return requestedRoomId;
        if (playerId > 0) return playerPresence.GetRoom(playerId)?.RoomId ?? 0;
        return 0;
    }

    private async Task<bool> IsLowerIsBetterAsync(long roomId, int channel)
    {
        var live = await db.LeaderboardChannelMeta
            .Where(c => c.RoomId == roomId && c.Channel == channel)
            .Select(c => (bool?)c.LowerIsBetter)
            .FirstOrDefaultAsync();
        return live ?? false;
    }
}
