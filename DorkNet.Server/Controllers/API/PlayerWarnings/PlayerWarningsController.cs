using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Auth;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;

namespace DorkNet.Server.Controllers.API.PlayerWarnings;

[ApiController]
[Authorize]
public class PlayerWarningsController(DorkNetDbContext db, NotificationService notifications) : ControllerBase
{
    [HttpGet("api/playerwarnings")]
    public async Task<IActionResult> Warnings() =>
        Ok((await ModerationBlocks.Unconfirmed(db, this.RequireCurrentPlayerId()).AsNoTracking().ToListAsync())
            .Select(w => new
            {
                WarningId = w.Id,
                Message = w.DisplayReason,
                Category = w.ReportCategory,
                CreatedAt = DateTime.SpecifyKind(w.CreatedAt, DateTimeKind.Utc),
                Acknowledged = false,
            }));

    /// <summary>A moderator warns a player. Form keys and verb from the
    /// issuing method <c>OEJIMKKDMBI</c> (RecNet.Runtime/FPIBGPIAOBI.txt:3102,
    /// 3455-3520). The player reads <c>DisplayReason</c> on the game's warning
    /// screen at their next start (<see cref="ModerationBlocks"/>); the note
    /// stays with the moderators.</summary>
    [HttpPost("api/playerwarnings")]
    [Consumes("application/json", "application/x-www-form-urlencoded", "multipart/form-data")]
    public async Task<IActionResult> CreateWarning(
        [FromForm(Name = "WarnedPlayerId")] long? warnedPlayerId,
        [FromForm(Name = "ReportCategory")] int? reportCategory,
        [FromForm(Name = "DisplayReason")] string? displayReason,
        [FromForm(Name = "ModeratorNote")] string? moderatorNote)
    {
        var me = this.RequireCurrentPlayerId();

        // Both calls are read as DJMHAFPGLLN = {Success, Error} (the formatter,
        // RecNet.Runtime/LMCCNLLHLCJ.txt:191-218). A failure without Error
        // reached Promise.Rejected(null) and threw "Error message cannot be
        // null" instead of showing the reason.
        if (!await db.Players.AnyAsync(p => p.Id == me && (p.IsAdmin || p.IsDeveloper || p.IsCommunityTeam)))
            return RecNetResults.Fail("not_authorized");

        var target = warnedPlayerId
                     ?? (long.TryParse(Request.Query["WarnedPlayerId"].FirstOrDefault(), out var q) ? q : 0);
        if (target <= 0) return RecNetResults.Fail("missing_player");
        if (!await db.Players.AnyAsync(p => p.Id == target))
            return RecNetResults.Fail("player_not_found");

        db.PlayerWarnings.Add(new PlayerWarningEntity
        {
            PlayerId = target,
            ModeratorId = me,
            ReportCategory = reportCategory ?? 0,
            DisplayReason = ModerationBlocks.Short(displayReason),
            ModeratorNote = ModerationBlocks.Short(moderatorNote),
        });
        await db.SaveChangesAsync();
        return RecNetResults.Ok();
    }

    /// <summary>"I understand" on the warning screen. The call names no
    /// warning (<c>DOFADJPFBMK()</c>, FPIBGPIAOBI.txt:3524), so it means the
    /// one that is showing: the oldest. The game itself only closes the screen
    /// and keeps the watch locked; the push is what frees the player.</summary>
    [HttpPost("api/playerwarnings/acknowledge")]
    public async Task<IActionResult> Acknowledge()
    {
        var me = this.RequireCurrentPlayerId();
        if (await ModerationBlocks.Unconfirmed(db, me).FirstOrDefaultAsync() is { } warning)
        {
            warning.AcknowledgedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        await notifications.ModerationBlockChangedAsync(me, await ModerationBlocks.OfAsync(db, me));
        return RecNetResults.Ok();
    }
}
