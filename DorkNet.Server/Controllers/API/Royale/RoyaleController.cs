using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Auth;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;

namespace DorkNet.Server.Controllers.API.Royale;

/// <summary>
/// api.rec.net/api/royale/* — Rec Royale battle-royale stats.
///
/// Per <c>RecNet.RecNetRecRoyaleStats</c> (decompiled at
/// <c>Cpp2IL_CS/.../RecNet/RecNetRecRoyaleStats.cs</c>) the client
/// only calls TWO endpoints:
///
/// • <c>GET api/royale/v1/current</c> → <c>RecRoyalePlayerProgress</c>:
///   <c>TotalXP, Level, RankIdx, RankName, CurrentLevelXPThreshold,
///   NextLevelXPThreshold, NextLevelAcornReward</c>.
/// • <c>POST api/royale/v2/matchcomplete</c> with body
///   <c>MatchCompleteStats</c>: <c>Rank, NumEliminations, SecondsAlive,
///   WalkGame, CustomGame, ChestsOpened, ShieldPotionsConsumed,
///   HealthPotionsConsumed, SecondsInAir</c>; returns <c>StatUpdates</c>:
///   <c>XPAwardStrings, TotalXPAwarded, NewProgress</c>.
///
/// We persist match rows to <see cref="RoyaleMatchEntity"/> +
/// <see cref="RoyaleMatchPlayerEntity"/> for server-side audit, and
/// roll the per-player <see cref="RoyalePlayerProgressEntity"/>.
/// </summary>
[ApiController]
public class RoyaleController(DorkNetDbContext db, LevelService level, GameRewardLimit limit) : ControllerBase
{
    /// <summary>The names of the seven rank badges the game has
    /// (<c>RecRoyaleUI</c>); RankIdx picks the badge, so there can't be an
    /// eighth.</summary>
    private static readonly string[] RankNames =
        ["Recruit", "Camper", "Tracker", "Hunter", "Survivalist", "Ranger", "Beekeeper"];

    /// <summary>The XP a level starts at: 0, 100, 400, 900 and so on. The
    /// game's bar is (TotalXP - CurrentLevelXPThreshold) / (next - current), so
    /// level 1 has to start at 0.</summary>
    private static long XpForLevel(int level) => 100L * (level - 1) * (level - 1);

    private static int LevelFor(long totalXp)
    {
        var level = 1;
        while (XpForLevel(level + 1) <= totalXp) level++;
        return level;
    }

    private static int RankFor(int level) => Math.Min(RankNames.Length - 1, level / 5);

    /// <summary>A tier of the season costs ten: two levels for the first one,
    /// later about one each.</summary>
    private static int AcornsFor(int level) =>
        Math.Min(SeasonPassService.TierAcorns, 5 + level);

    [HttpGet("api/royale/v1/current")]
    public async Task<IActionResult> Current()
    {
        var pid = this.CurrentPlayerId();
        var totalXp = pid is not { } me ? 0
            : await db.RoyalePlayerProgress.Where(p => p.PlayerId == me).Select(p => p.TotalXP).FirstOrDefaultAsync();
        return Ok(Progress(totalXp, LevelFor(totalXp)));
    }

    public sealed class MatchCompleteStats
    {
        public int Rank { get; set; }
        public int NumEliminations { get; set; }
        public int SecondsAlive { get; set; }
        public bool WalkGame { get; set; }
        public bool CustomGame { get; set; }
        public int ChestsOpened { get; set; }
        public int ShieldPotionsConsumed { get; set; }
        public int HealthPotionsConsumed { get; set; }
        public int SecondsInAir { get; set; }
    }

    private const int MostPlayers = 100;
    private const int LongestMatch = 60 * 60;

    [HttpPost("api/royale/v2/matchcomplete")]
    [Authorize]
    public async Task<IActionResult> MatchComplete([FromBody] MatchCompleteStats body)
    {
        var pid = this.RequireCurrentPlayerId();
        if (body is null) return BadRequest("missing body");
        // XP turns into acorns, and those into items: no more than a match can give.
        body.Rank = Math.Clamp(body.Rank, 0, MostPlayers);
        body.NumEliminations = Math.Clamp(body.NumEliminations, 0, MostPlayers);
        body.SecondsAlive = Math.Clamp(body.SecondsAlive, 0, LongestMatch);

        // Nor for more matches than anybody can play.
        var counts = !body.CustomGame && limit.Allows(pid, "royale");

        await using var tx = await db.BeginForPlayerAsync(pid);
        var match = new RoyaleMatchEntity
        {
            CompletedAt = DateTime.UtcNow,
            Rank = body.Rank,
            NumEliminations = body.NumEliminations,
            SecondsAlive = body.SecondsAlive,
            WalkGame = body.WalkGame,
            CustomGame = body.CustomGame,
            ChestsOpened = body.ChestsOpened,
            ShieldPotionsConsumed = body.ShieldPotionsConsumed,
            HealthPotionsConsumed = body.HealthPotionsConsumed,
            SecondsInAir = body.SecondsInAir,
        };
        db.RoyaleMatches.Add(match);
        await db.SaveChangesAsync();

        db.RoyaleMatchPlayers.Add(new RoyaleMatchPlayerEntity
        {
            MatchId = match.Id,
            PlayerId = pid,
            Rank = body.Rank,
            NumEliminations = body.NumEliminations,
            SecondsAlive = body.SecondsAlive,
        });

        // Compute XP awards. Match the watch's pattern:
        //  • Survival: 1 XP per 10 seconds alive
        //  • Eliminations: 25 XP each
        //  • Placement: bonus inversely proportional to rank
        //  • Custom games don't award XP
        var awards = new List<(string label, int xp)>();
        if (counts)
        {
            var survivalXp = body.SecondsAlive / 10;
            var killXp = body.NumEliminations * 25;
            var rankXp = Math.Max(0, 200 - body.Rank * 5);
            if (survivalXp > 0) awards.Add(($"Time Alive: {body.SecondsAlive}s", survivalXp));
            if (killXp > 0) awards.Add(($"Eliminations: {body.NumEliminations}", killXp));
            if (rankXp > 0) awards.Add(($"Rank #{body.Rank}", rankXp));
            if (body.Rank == 1) awards.Add(("Victory Royale!", 500));
        }
        var totalAward = awards.Sum(a => a.xp);

        // Update progress.
        var row = await db.RoyalePlayerProgress.FirstOrDefaultAsync(p => p.PlayerId == pid);
        if (row is null)
        {
            row = new RoyalePlayerProgressEntity { PlayerId = pid };
            db.RoyalePlayerProgress.Add(row);
        }
        var oldLevel = LevelFor(row.TotalXP);
        row.TotalXP += totalAward;
        row.Level = LevelFor(row.TotalXP);
        row.RankIdx = RankFor(row.Level);
        row.RankName = RankNames[row.RankIdx];
        row.CurrentLevelXPThreshold = XpForLevel(row.Level);
        row.NextLevelXPThreshold = XpForLevel(row.Level + 1);
        row.NextLevelAcornReward = AcornsFor(row.Level);
        row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();

        // The game plays these one after the other: a full bar for each level
        // that is done, with its acorns, and then where the player is now.
        var steps = Enumerable.Range(oldLevel, row.Level - oldLevel)
            .Select(done => Progress(XpForLevel(done + 1), done))
            .Append(Progress(row.TotalXP, row.Level)).ToList();
        await level.GrantCurrencyAsync(pid, SeasonPassService.Acorns,
            Enumerable.Range(oldLevel, row.Level - oldLevel).Sum(AcornsFor), $"royale_level:{row.Level}");
        await tx.CommitAsync();

        return Ok(new
        {
            XPAwardStrings = awards.Select(a => $"+{a.xp} XP — {a.label}").ToList(),
            TotalXPAwarded = (long)totalAward,
            NewProgress = steps,
        });
    }

    private static object Progress(long totalXp, int level) => new
    {
        TotalXP = totalXp,
        Level = level,
        RankIdx = RankFor(level),
        RankName = RankNames[RankFor(level)],
        CurrentLevelXPThreshold = XpForLevel(level),
        NextLevelXPThreshold = XpForLevel(level + 1),
        NextLevelAcornReward = AcornsFor(level),
    };
}
