using DorkNet.Server.Controllers.Match;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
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
        var banned = await ActiveBans(roomId).AnyAsync(b => b.BannedPlayerId == playerId);
        return banned ? MatchmakingError.BannedFromRoom : MatchmakingError.Success;
    }

    /// <summary>The same for the session requests of older builds, which name
    /// the room in text. A session need not belong to a room.</summary>
    public async Task<bool> IsBannedAsync(string? roomId, long playerId) =>
        long.TryParse(roomId, out var id) && await CheckAsync(id, playerId) == MatchmakingError.BannedFromRoom;

    /// <summary>The bans that count now. Every row is one, whatever its
    /// <c>BanType</c>: the server used to store the window's tick boxes there,
    /// so lasting bans can carry the number of a kick. Whoever owns the room
    /// can't be kept out of it, also when the ban is from before.</summary>
    public IQueryable<RoomBanEntity> ActiveBans(long roomId)
    {
        var now = DateTime.UtcNow;
        return db.RoomBans.Where(b => b.RoomId == roomId && (b.Until == null || b.Until > now)
            && db.Rooms.Any(r => r.Id == roomId && r.CreatorPlayerId != b.BannedPlayerId));
    }
}
