using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Data;
using DorkNet.Server.Services;
using System.Text.Json;

namespace DorkNet.Server.Auth;

/// <summary>
/// Keeps a player whose <c>BannedUntil</c> is in the future in their own
/// dorm. The game has its own ban screen with the reason, the time left and a
/// button to appeal, but it can only show it to somebody who is signed in and
/// standing in their dorm. So a banned player may read, sign in, stay
/// connected and enter that one room; everything else is refused with 403.
///
/// Sits AFTER <c>UseAuthentication</c>/<c>UseAuthorization</c> so the claims
/// principal is there. Anonymous requests pass through: whether those are
/// allowed is each endpoint's <c>[Authorize]</c> decision.
/// </summary>
public class BanCheckMiddleware(RequestDelegate next)
{
    /// <summary>What the game sends on its own while signing in and sitting
    /// in the dorm, plus the two buttons of the ban and warning screens.</summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "/player/login", "/player/exclusivelogin", "/player/logout", "/player/heartbeat",
        "/player/notifydisconnect", "/player/photonregionpings", "/player/statusvisibility",
        "/player/vrmovementmode", "/player/avoidjuniors",
        "/matchmake/dorm", "/matchmake/none", "/goto/none",
        "/playersettings", "/photon/customauth", "/eac/challenge", "/data/heartbeat",
        "/api/gamesight/event", "/api/PlayerReporting/v1/hile", "/api/PlayerReporting/v1/deviceId",
        "/api/CampusCard/v1/UpdateAndGetSubscription",
        "/api/playerwarnings/acknowledge", "/api/banappeal/generateCode",
        // Lists that are asked for with POST because of their length.
        "/account/bulk", "/account/v1/bulk", "/members/bulk", "/playlists/bulk",
        "/rooms/bulk", "/roomserver/rooms/bulk",
        "/api/images/v4/cheered/bulk", "/api/images/v5/bulk", "/api/images/v5/cheered/bulk",
        "/api/playerReputation/v1/bulk", "/api/playerReputation/v2/bulk", "/api/playerevents/v1/bulk",
        "/api/players/v1/progression/bulk", "/api/players/v2/progression/bulk",
        "/api/roomkeys/v1/owns/bulk", "/api/ugcPurchasables/v1/items/bulk",
    };

    /// <summary>Whole areas: signing in, the live connection, and the
    /// website, which looks after bans itself.</summary>
    private static readonly PathString[] AllowedAreas =
        ["/connect", "/cachedlogin", "/hub/v1", "/api/site/v1", "/api/auth"];

    /// <summary>These lead into rooms, with any verb.</summary>
    private static readonly PathString[] Rooms = ["/matchmake", "/goto"];

    /// <summary>The game changes a few things with GET. Those aren't reading.</summary>
    private static readonly PathString[] ChangingGets =
    [
        "/api/relationships/v1", "/api/relationships/v2/sendfriendrequest", "/api/relationships/v2/acceptfriendrequest",
        "/api/relationships/v2/removefriend", "/api/relationships/v2/addfriend",
        "/api/inventions/v1/update", "/api/inventions/v1/delete", "/api/inventions/v1/unpublish", "/api/inventions/v3/publish",
        "/api/roomCurrencies/v2/purchase", "/api/storefronts/v1/buyRoomKey", "/api/storefronts/v2/buyInvention",
        "/api/storefronts/v1/buyForFreeGiftButton", "/api/storefronts/v1/buyProgressionEventXpBoost",
        "/api/storefronts/v1/buyPurchaseReminder",
    ];

    public async Task InvokeAsync(HttpContext ctx, DorkNetDbContext db)
    {
        if (ControllerBaseExtensions.CurrentPlayerId(ctx.User) is not long playerId)
        {
            await next(ctx);
            return;
        }

        var bannedUntil = await db.Players
            .Where(p => p.Id == playerId)
            .Select(p => p.BannedUntil)
            .FirstOrDefaultAsync();

        // Nobody signs in as Coach, so a token for that account is forged.
        if (bannedUntil is not DateTime until || until <= DateTime.UtcNow
            || (playerId != PlayerService.SystemAccountId && IsAllowed(ctx.Request)))
        {
            await next(ctx);
            return;
        }

        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(new
        {
            Error = "banned",
            Until = until.ToString("o"),
        }));
    }

    private static bool IsAllowed(HttpRequest request)
    {
        var path = request.Path;
        var value = path.Value?.TrimEnd('/') ?? string.Empty;
        if (Allowed.Contains(value) || AllowedAreas.Any(area => path.StartsWithSegments(area))) return true;
        if (path.StartsWithSegments("/roominstance") && value.EndsWith("/reportjoinresult", StringComparison.OrdinalIgnoreCase))
            return true;
        return (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method))
               && !Rooms.Concat(ChangingGets).Any(area => path.StartsWithSegments(area));
    }
}
