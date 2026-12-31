using DorkNet.Models.Players;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Services;

/// <summary>Cheers a player got and still has to give, their badge and their
/// subscriber numbers.</summary>
public class ReputationService(DorkNetDbContext db, NotificationService notifications)
{
    /// <summary>The client's cheer categories (EMMEFMPHFFA.HBCGIECNFHM).</summary>
    public const int General = 0, Helpful = 10, Sportsmanship = 20, GreatHost = 30, Creative = 40;

    public static readonly int[] Categories = [General, Helpful, Sportsmanship, GreatHost, Creative];

    /// <summary>How many players one can cheer within a day. The client shows
    /// what is left and closes the page at 0.</summary>
    public const int CheersPerDay = 20;

    /// <summary>How long after an admin's ban ended a player still can't make
    /// clubs or comment on rooms.</summary>
    public static readonly TimeSpan BanAftermath = TimeSpan.FromDays(30);

    public async Task<Reputation> OfAsync(long accountId)
    {
        var rows = await db.Cheers
            .Where(c => c.TargetPlayerId == accountId)
            .GroupBy(c => c.Type)
            .Select(g => new { Type = g.Key, Count = g.Count() })
            .ToListAsync();
        int Count(int type) => rows.FirstOrDefault(r => r.Type == type)?.Count ?? 0;

        // The badge: a category picked by SetSelectedCheer, none without a row.
        var selected = await db.PlayerSettings
            .Where(s => s.PlayerId == accountId && s.Key == "SelectedCheer")
            .Select(s => s.Value)
            .FirstOrDefaultAsync();

        var bannedSince = DateTime.UtcNow - BanAftermath;

        return new Reputation
        {
            AccountId = (int)accountId,
            IsCheerful = !await db.Players.AnyAsync(p => p.Id == accountId && p.BannedUntil > bannedSince),
            Notoriety = rows.Sum(r => r.Count),
            CheerGeneral = Count(General),
            CheerHelpful = Count(Helpful),
            CheerGreatHost = Count(GreatHost),
            CheerSportsman = Count(Sportsmanship),
            CheerCreative = Count(Creative),
            CheerCredit = await CreditAsync(accountId),
            SelectedCheer = int.TryParse(selected, out var category) ? category : null,
            SubscriberCount = await db.Subscriptions.CountAsync(s => s.TargetPlayerId == accountId),
            SubscribedCount = await db.Subscriptions.CountAsync(s => s.SubscriberPlayerId == accountId),
        };
    }

    /// <summary>Cheers the player can still give now.</summary>
    public async Task<int> CreditAsync(long accountId)
    {
        var since = DateTime.UtcNow.AddDays(-1);
        var given = await db.Cheers.CountAsync(c =>
            c.FromPlayerId == accountId && c.TargetPlayerId != 0 && c.CheeredAt > since);
        return Math.Max(0, CheersPerDay - given);
    }

    /// <summary>Tell a player their numbers changed; the client asks only once.</summary>
    public async Task PushAsync(long accountId) =>
        await notifications.NotifyTypedAsync(accountId, "ReputationUpdate", await OfAsync(accountId));

    /// <summary>The admin panel used to hand out badges under the numbers 1 to
    /// 5, which the client doesn't have.</summary>
    public async Task RepairCategoriesAsync()
    {
        foreach (var (old, category) in new[] { (1, Helpful), (2, GreatHost), (3, Sportsmanship), (4, Creative), (5, -1) })
        {
            var wrong = db.Cheers.Where(c => c.TargetPlayerId != 0 && c.Type == old);
            // Without the ones that exist under the right number already.
            await wrong.Where(c => category < 0 || db.Cheers.Any(o => o.Type == category
                    && o.FromPlayerId == c.FromPlayerId && o.TargetPlayerId == c.TargetPlayerId
                    && o.TargetRoomId == c.TargetRoomId && o.TargetPhotoId == c.TargetPhotoId))
                .ExecuteDeleteAsync();
            if (category >= 0) await wrong.ExecuteUpdateAsync(s => s.SetProperty(c => c.Type, category));
        }
    }
}
