using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Data;

namespace DorkNet.Server.Services.Plex;

/// <summary>Who may browse the Plex library: players an admin allowed, and
/// admins. Watching what someone else picked needs neither.</summary>
public static class PlexAccess
{
    public static Task<bool> AllowedAsync(DorkNetDbContext db, long playerId, CancellationToken ct) =>
        db.Players.AnyAsync(p => p.Id == playerId && (p.CanUsePlex || p.IsAdmin), ct);
}
