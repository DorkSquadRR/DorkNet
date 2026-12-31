using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Auth;
using DorkNet.Server.Binding;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;

namespace DorkNet.Server.Controllers.API.Subscriptions;

/// <summary>
/// The creator-subscription mutation pair the 2023-03-21 client hits from a
/// profile card's Subscribe button. Both live at the bare two-segment route
/// <c>subscription/{accountId}</c> on the Clubs host (enum value 13); the
/// route literal is <c>"subscription/{0}"</c> formatted with a boxed
/// <c>System.Int32</c> account id at
/// <c>RecNet.Runtime/IKMMOCKDKAF.txt:6551 (POST, verb rdx=2)</c> and
/// <c>:6862 (DELETE, verb rdx=4)</c>. Callers are the account-model wrappers
/// <c>OBEEEEAMLJI.BDJCLAGIHBN/LPFOPPHGDHG(Int32 accountId, …)</c>
/// (<c>Assembly-CSharp/OBEEEEAMLJI.txt:644,793</c>) behind
/// <c>AGUI/StackedUI/SubscribeConditionalButton</c>, so the path segment is
/// always a player account id — never a club id.
///
/// The GET side of this surface already exists but lives with the club reads
/// (<c>ClubsController</c>: <c>subscription/details/{id}</c>,
/// <c>subscription/subscriberCount/{id}</c>, <c>subscription/mine/member</c>)
/// and <c>PlayerSubscriptionsController</c>
/// (<c>subscription/top/creators/today</c>). Only the two writes were missing,
/// which made every subscribe/unsubscribe 404 and surface the client's
/// <c>"Failed to subscribe to {0}"</c> / <c>"Failed to unsubscribe from {0}"</c>
/// toast (format literals at <c>IKMMOCKDKAF.txt:6663</c> and the DELETE's
/// matching continuation).
///
/// Both answers are read: subscribing as <c>IPCJLCNIBEG&lt;Int64&gt;</c>, a
/// wrapped number (<c>IKMMOCKDKAF.txt</c> BDJCLAGIHBN, instr 134-152, the same
/// reader as the new announcement's id), unsubscribing as a plain RecNetResult.
/// An empty 200 is "Response was empty" and the player sees that it failed,
/// though they are subscribed. Then the client re-reads
/// <c>subscription/mine/member</c> and <c>subscription/details</c>, which must
/// reflect the write; so both subscription tables are touched.
/// </summary>
[ApiController]
[Authorize]
public class SubscriptionsController(
    DorkNetDbContext db,
    ClubService clubs,
    ILogger<SubscriptionsController> logger) : ControllerBase
{
    private long Me => this.RequireCurrentPlayerId();

    /// <summary>
    /// Body of the subscribe POST. The client appends exactly one
    /// form-urlencoded field via <c>BNDIAONDFFF.AFGEDDANEKP("roomId", …)</c>
    /// (<c>IKMMOCKDKAF.txt:6726 — Move rdx, "roomId"</c>), boxed from an
    /// <c>ObscuredLong</c> holding the room the player is standing in. The
    /// preceding compare against <c>-1</c> (<c>:6713</c>,
    /// <c>Compare rax, 18446744073709551615</c> → jump past the append) means
    /// the field is OMITTED entirely when the player is not in a room, so it
    /// must be optional. Unsubscribe sends no body at all.
    /// </summary>
    public sealed class SubscribeRequest
    {
        public long RoomId { get; set; } = -1;
    }

    /// <summary>
    /// POST <c>/subscription/{accountId}</c> — subscribe to a creator.
    ///
    /// The post-subscribe refresh reads the subscription and the creator's club;
    /// <see cref="ClubService.SubscribeToCreatorAsync"/> writes both.
    ///
    /// Idempotent: re-subscribing is a 200 no-op rather than a unique-index
    /// violation (both tables carry a unique pair index).
    /// </summary>
    [HttpPost("/subscription/{accountId:long}")]
    public async Task<IActionResult> Subscribe(
        long accountId,
        [ModelBinder(typeof(FormOrJsonModelBinder))] SubscribeRequest req)
    {
        var me = Me;
        if (accountId == me) return BadRequest(new { Error = "cannot_subscribe_to_self" });

        var targetExists = await db.Players.AnyAsync(p => p.Id == accountId);
        if (!targetExists) return NotFound(new { Error = "account_not_found" });

        var clubId = await clubs.SubscribeToCreatorAsync(me, accountId);

        // roomId is pure attribution — "which room was this creator discovered
        // in". There is no column for it on SubscriptionEntity and this pass
        // adds no schema, so it is recorded in the log rather than silently
        // dropped; the subscription itself is fully persisted above.
        if (req.RoomId > 0)
        {
            logger.LogInformation(
                "Player {SubscriberId} subscribed to creator {AccountId} from room {RoomId}.",
                me, accountId, req.RoomId);
        }

        return RecNetResults.Value(clubId);
    }

    /// <summary>
    /// DELETE <c>/subscription/{accountId}</c> — unsubscribe. Same route
    /// literal, verb register <c>rdx=4</c> at
    /// <c>IKMMOCKDKAF.txt:6864</c>; the request carries no parameters
    /// (<c>AFGEDDANEKP</c> is never called on the builder before the send),
    /// so there is nothing to bind.
    ///
    /// Removes both rows written by <see cref="Subscribe"/> so the canonical
    /// counts and the <c>subscription/mine/member</c> list drop the creator
    /// together. Unsubscribing when not subscribed is a 200 no-op — the client
    /// treats any non-2xx as the "Failed to unsubscribe from {0}" toast, and a
    /// double-tap of an already-removed subscription is not a failure the
    /// player should see.
    /// </summary>
    [HttpDelete("/subscription/{accountId:long}")]
    public async Task<IActionResult> Unsubscribe(long accountId)
    {
        await clubs.UnsubscribeFromCreatorAsync(Me, accountId);
        // The client reads this body as DJMHAFPGLLN, the {success,error}
        // RecNetResult (FGLDKEJLAKB<DJMHAFPGLLN> at IKMMOCKDKAF.txt LPFOPPHGDHG,
        // instr 098) — answer in that shape rather than an empty 200.
        return RecNetResults.Ok();
    }
}
