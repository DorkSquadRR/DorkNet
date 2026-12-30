using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Services;

/// <summary>Who takes part in a chat. A thread's key says what it is:
/// <c>dm:{low}:{high}</c> for two players, <c>club:{id}</c> for a club's chat,
/// anything else is a group with its rows in ChatThreadMembers.</summary>
public static class ChatMembers
{
    /// <summary>How long a party invite in a chat works, as the game asks in
    /// <c>GET settings/partyinvite</c>. Its window for sending one says
    /// "This invite will last for 30 minutes", whatever we answer.</summary>
    public static readonly TimeSpan PartyInviteLifetime = TimeSpan.FromMinutes(30);

    /// <summary><c>Permissions</c> of a club membership: 128 waits for an
    /// answer, 256 is banned. Neither is a member.</summary>
    private const int NotOnRoster = 128 | 256;

    /// <summary>Who may read and write in which club's chat: the members of
    /// a club that exists and has its chat turned on.</summary>
    public static IQueryable<ClubMembershipEntity> InClubChats(this DorkNetDbContext db) => db.ClubMemberships.Where(m =>
        (m.Permissions & NotOnRoster) == 0
        && db.Clubs.Any(c => c.Id == m.ClubId && c.State == 0 && c.ClubChatEnabled));

    public static async Task<bool> IsInChatAsync(this DorkNetDbContext db, string key, long playerId)
    {
        if (key.StartsWith("dm:")) return IsDmParticipant(key, playerId);
        if (ClubIdFromKey(key) is var clubId and not 0)
            return await db.InClubChats().AnyAsync(m => m.ClubId == clubId && m.PlayerId == playerId);
        return await db.ChatThreadMembers.AnyAsync(m => m.ThreadKey == key && m.PlayerId == playerId);
    }

    /// <summary>0 for chats that aren't a club's.</summary>
    public static long ClubIdFromKey(string key) =>
        key.StartsWith("club:") && long.TryParse(key.AsSpan(5), out var id) ? id : 0;

    public static bool TryParseDmKey(string key, out long a, out long b)
    {
        a = 0; b = 0;
        var parts = key.Split(':');
        return parts.Length == 3 && parts[0] == "dm" &&
               long.TryParse(parts[1], out a) &&
               long.TryParse(parts[2], out b);
    }

    public static bool IsDmParticipant(string key, long playerId) =>
        TryParseDmKey(key, out var a, out var b) && (a == playerId || b == playerId);
}
