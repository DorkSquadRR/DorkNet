using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Auth;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;

namespace DorkNet.Server.Controllers.API.Moderation;

/// <summary>
/// In-game moderation endpoints invoked by the watch's player-action
/// dialogs. URLs / form-fields verified against the Cpp2IL ISIL dump:
///
///   POST api/PlayerReporting/v3/create
///     PlayerReporting.txt:1696 + 1712-1822
///     Form: PlayerIdReported (int), ReportCategory (int), Details (string),
///           HeightReporter (float "F2"), HeightReported (float "F2"),
///           RoomId (long).
///
///   POST api/PlayerReporting/v3/voteToKick
///     PlayerReporting.txt:3175 + 3215-3237
///     Form: PlayerId (long), Response (bool), GameSessionId (long).
///
///   POST api/PlayerReporting/v1/instantKick
///     PlayerReporting.txt:3417 (single) + 3590 (bulk)
///     Body: PlayerId(s) — one or many. Staff and room moderators.
///
///   POST api/PlayerReporting/v1/deviceId
///     PlayerReporting.txt:3736 + 3749
///     Form: oldDeviceId (string).
///
///   POST api/PlayersBanned/v2/ban
///     Moderation.txt:623-702
///     Form: PlayerId (long), Reason (int), BanType (int),
///           DisplayReason (string), BannedUntil (string MM/dd/yyyy HH:mm).
///     Admin only.
///
/// Without these handlers the watch fell through to the JSON catch-all
/// returning <c>{}</c>, which the OkResponse parser tolerates but the
/// admin-action then has no observable effect — i.e. "the admin
/// system doesn't work at all".
/// </summary>
[ApiController]
[Authorize]
public class InGameModerationController(
    DorkNetDbContext db,
    NotificationService notifications,
    VoteKickService voteKicks,
    ILogger<InGameModerationController> logger) : ControllerBase
{
    // ── /v3/create — file a player report ────────────────────────────
    [HttpPost("api/PlayerReporting/v3/create")]
    [Consumes("application/x-www-form-urlencoded", "multipart/form-data", "application/json")]
    public async Task<IActionResult> CreateReport(
        [FromForm(Name = "PlayerIdReported")] long? playerIdReported,
        [FromForm(Name = "ReportCategory")] int reportCategory = 0,
        [FromForm(Name = "Details")] string? details = null,
        [FromForm(Name = "HeightReporter")] float? heightReporter = null,
        [FromForm(Name = "HeightReported")] float? heightReported = null,
        [FromForm(Name = "RoomId")] long roomId = 0,
        [FromForm(Name = "RoomInstanceType")] string? roomInstanceType = null)
    {
        if (playerIdReported is not long target || target <= 0)
            return RecNetResults.Message(false, "No player to report.");

        var reporter = this.RequireCurrentPlayerId();
        if (reporter == target)
            return RecNetResults.Message(false, "You can't report yourself.");

        var trimmed = (details ?? string.Empty).Trim();
        if (trimmed.Length > 1000) trimmed = trimmed[..1000];

        db.Reports.Add(new ReportEntity
        {
            ReporterPlayerId = reporter,
            TargetPlayerId   = target,
            Category         = reportCategory,
            Message          = trimmed,
            RoomId           = roomId,
        });
        await db.SaveChangesAsync();
        logger.LogInformation(
            "[mod] report filed: reporter={Reporter} target={Target} category={Cat} room={Room} instanceType={InstanceType}",
            reporter, target, reportCategory, roomId, LogText.OneLine(roomInstanceType));
        return RecNetResults.Message();
    }

    // ── /v3/voteToKick — room-vote kick ──────────────────────────────
    /// <summary>Opens a vote on <c>PlayerId</c> or answers the running one;
    /// see <see cref="VoteKickService"/>. <c>GameSessionId</c> is not
    /// trusted: the vote runs in the instance both players are really
    /// in.</summary>
    [HttpPost("api/PlayerReporting/v3/voteToKick")]
    [Consumes("application/x-www-form-urlencoded", "multipart/form-data", "application/json")]
    public async Task<IActionResult> VoteToKick(
        [FromForm(Name = "PlayerId")] long? playerId,
        [FromForm(Name = "Response")] bool? response,
        [FromForm(Name = "Reason")] string? reason = null,
        [FromForm(Name = "GameSessionId")] long gameSessionId = 0)
    {
        var caller = this.RequireCurrentPlayerId();
        var outcome = await voteKicks.VoteAsync(caller, playerId ?? 0, response ?? false, reason);
        logger.LogInformation(
            "[mod] vote-to-kick by {Caller}: target={Target} yes={Yes} session={Session} accepted={Accepted}",
            caller, playerId, response, gameSessionId, outcome.Success);
        return RecNetResults.Message(outcome.Success, outcome.Message);
    }

    // ── /v1/instantKick — staff and room moderators ─────────────────────────────
    /// <summary>
    /// Admin/dev one-shot kick. The 2020.12 watch posts either
    /// <c>?playerId=N</c> for a single target (PlayerReporting.txt:3417)
    /// or a list body for bulk kicks (3590).
    ///
    /// The 2023-03-21 client posts neither: it serialises a
    /// <c>RecNet.KickPlayerDTO</c> with <c>JsonUtility.ToJson</c> and sends it
    /// as a RAW JSON body (RecNet.Runtime/FPIBGPIAOBI.txt:5012 JsonUtility.ToJson,
    /// :5018 BNDIAONDFFF.FJLLPHFOOJJ raw-body setter, :5034 verb rdx=2).
    /// KickPlayerDTO's fields are not obfuscated — <c>public long GameSessionId</c>
    /// and <c>public List&lt;int&gt; PlayerIds</c> — so the body is exactly
    /// <c>{"GameSessionId":123,"PlayerIds":[456]}</c>. Unity's JsonUtility emits
    /// field names verbatim.
    ///
    /// None of the query/form parameters bound against that body, so the target
    /// list came back empty and every 2023 instant-kick returned
    /// "missing_target" and kicked nobody.
    ///
    /// Open to staff and to the people running the room (see
    /// <see cref="VoteKickService.InstantKickAsync"/>): the client offers it
    /// to every role whose kick permission is "Instant".
    /// </summary>
    [HttpPost("api/PlayerReporting/v1/instantKick")]
    [Consumes("application/x-www-form-urlencoded", "multipart/form-data", "application/json")]
    public async Task<IActionResult> InstantKick(
        [FromQuery(Name = "playerId")] long? singleId,
        [FromForm(Name = "PlayerId")] long? formId,
        [FromForm(Name = "PlayerIds")] string? formIds)
    {
        var caller = this.RequireCurrentPlayerId();
        var isStaff = await IsCallerAdminOrDevAsync(caller);

        var ids = new List<long>();
        if (singleId is long s && s > 0) ids.Add(s);
        if (formId  is long f && f > 0) ids.Add(f);
        if (!string.IsNullOrEmpty(formIds))
        {
            foreach (var part in formIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (long.TryParse(part, out var v) && v > 0) ids.Add(v);
        }
        ids.AddRange(await ReadKickPlayerDtoIdsAsync());
        ids = ids.Distinct().ToList();
        if (ids.Count == 0) return RecNetResults.Message(false, "No player to kick.");

        var refused = string.Empty;
        foreach (var target in ids)
        {
            var outcome = await voteKicks.InstantKickAsync(caller, isStaff, target);
            if (!outcome.Success) refused = outcome.Message;
            logger.LogInformation("[mod] instant-kick by {Caller}: target={Target} done={Done}",
                caller, target, outcome.Success);
        }
        return RecNetResults.Message(refused.Length == 0, refused);
    }

    /// <summary>Read the 2023 client's raw <c>KickPlayerDTO</c> JSON body.
    /// Returns an empty list for a form post or an unparseable body so the
    /// older query/form paths are unaffected.</summary>
    private async Task<List<long>> ReadKickPlayerDtoIdsAsync()
    {
        var ids = new List<long>();
        if (Request.HasFormContentType) return ids;

        try
        {
            Request.EnableBuffering();
            Request.Body.Position = 0;
            using var doc = await JsonDocument.ParseAsync(Request.Body);
            Request.Body.Position = 0;
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return ids;

            foreach (var name in new[] { "PlayerIds", "playerIds" })
            {
                if (!doc.RootElement.TryGetProperty(name, out var arr) ||
                    arr.ValueKind != JsonValueKind.Array) continue;
                foreach (var el in arr.EnumerateArray())
                    if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var v) && v > 0)
                        ids.Add(v);
                break;
            }

            foreach (var name in new[] { "PlayerId", "playerId" })
            {
                if (doc.RootElement.TryGetProperty(name, out var one) &&
                    one.ValueKind == JsonValueKind.Number &&
                    one.TryGetInt64(out var v) && v > 0)
                {
                    ids.Add(v);
                    break;
                }
            }
        }
        catch (JsonException) { /* not a JSON body */ }
        return ids;
    }

    // ── /v1/deviceId — log mismatched device id ──────────────────────
    [HttpPost("api/PlayerReporting/v1/deviceId")]
    [Consumes("application/x-www-form-urlencoded", "multipart/form-data", "application/json")]
    public IActionResult MismatchedDeviceWarning(
        [FromForm(Name = "oldDeviceId")] string? oldDeviceId,
        [FromForm(Name = "newDeviceId")] string? newDeviceId = null,
        [FromForm(Name = "platform")] int? platform = null)
    {
        logger.LogInformation(
            "[mod] mismatched device id reported: caller={Caller} old={Old} new={New} platform={Platform}",
            this.CurrentPlayerId(), LogText.OneLine(oldDeviceId), LogText.OneLine(newDeviceId), platform);
        return Ok(new { success = true, error = "" });
    }

    // ── /api/PlayersBanned/v2/ban — admin ban ────────────────────────
    [HttpPost("api/PlayersBanned/v2/ban")]
    [Consumes("application/x-www-form-urlencoded", "multipart/form-data", "application/json")]
    public async Task<IActionResult> Ban(
        [FromForm(Name = "PlayerId")] long? playerId,
        [FromForm(Name = "Reason")] int reason = 0,
        [FromForm(Name = "BanType")] int banType = 0,
        [FromForm(Name = "DisplayReason")] string? displayReason = null,
        [FromForm(Name = "BannedUntil")] string? bannedUntil = null)
    {
        var caller = this.RequireCurrentPlayerId();
        if (!await IsCallerAdminOrDevAsync(caller))
            return Forbid();

        if (playerId is not long target || target <= 0)
            return Ok(new { success = false, error = "missing_target" });

        // BannedUntil arrives as "MM/dd/yyyy HH:mm" per Moderation.txt:696.
        DateTime? until = null;
        if (!string.IsNullOrEmpty(bannedUntil) &&
            DateTime.TryParseExact(bannedUntil, "MM/dd/yyyy HH:mm",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            until = parsed;
        }

        var p = await db.Players.FirstOrDefaultAsync(x => x.Id == target);
        if (p is null) return Ok(new { success = false, error = "no_such_player" });
        p.BannedUntil = until ?? DateTime.UtcNow.AddYears(99);
        p.BannedAt = DateTime.UtcNow;
        p.BanCategory = reason;
        p.BanReason = displayReason?.Trim() is { Length: > 0 } text ? ModerationBlocks.Short(text) : null;
        await db.SaveChangesAsync();

        logger.LogInformation(
            "[mod] ban by {Caller}: target={Target} reason={Reason} until={Until} display={Display}",
            caller, target, reason, p.BannedUntil, displayReason);

        // Sign the banned player out with Logout "6" (Reason Banned). Not
        // ModerationRoomBan (24): the 2023-03-21 client registers no handler
        // for it (RecNet.Runtime/FPIBGPIAOBI.txt:310, :323, :335 register only
        // 22, "ModerationUnkick" and 23), so that push landed nowhere. Not a
        // ModerationKick either: a kick only sends the player to their dorm
        // and they kept playing until their next login. Coming back only gets
        // them into the dorm, with the ban screen (ModerationBlocks).
        await notifications.LogoutAsync(target, NotificationService.LogoutReason.Banned);
        return Ok(new { success = true, error = "" });
    }

    private async Task<bool> IsCallerAdminOrDevAsync(long callerId) =>
        await db.Players
            .Where(p => p.Id == callerId)
            .Select(p => p.IsAdmin || p.IsDeveloper)
            .FirstOrDefaultAsync();
}
