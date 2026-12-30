using DorkNet.Server.Controllers.Match;
using DorkNet.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Services;

/// <summary>Who may enter a room, whichever way they come: from the menu, a
/// portal, an invite, an event, a club or by following a friend. The game asks
/// the same question before it lights up a Join button (IPNCAIGNFHM.EMJHMLDGIJJ
/// for Rooms) but only there, so the server has to ask it as well.</summary>
public sealed class RoomEntryService(DorkNetDbContext db)
{
    public async Task<MatchmakingError> CheckAsync(long roomId, long playerId)
    {
        var now = DateTime.UtcNow;
        var banned = await db.RoomBans.AnyAsync(b => b.RoomId == roomId && b.BannedPlayerId == playerId
            && (b.Until == null || b.Until > now)
            && db.Rooms.Any(r => r.Id == roomId && r.CreatorPlayerId != playerId));
        return banned ? MatchmakingError.BannedFromRoom : MatchmakingError.Success;
    }
}
