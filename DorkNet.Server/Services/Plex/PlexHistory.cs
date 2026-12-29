using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Services.Plex;

/// <summary>Where each player is in what they watched: the place to go on
/// from, and what "Continue watching" and "History" list.</summary>
public sealed class PlexHistory(DorkNetDbContext db, PlexService plex)
{
    /// <summary>Less than this is a look inside, not worth going on from.</summary>
    public const int LeastSeconds = 30;

    private const int MaxListed = 20;
    private const int MaxHistory = 60;
    private const int MaxRead = 200; // rows; a show has one per episode
    private static readonly TimeSpan Listed = TimeSpan.FromDays(90);

    /// <summary>What's left at the end is credits.</summary>
    internal static bool IsWatched(TimeSpan duration, double position) =>
        position >= duration.TotalSeconds * 0.95;

    /// <param name="library">The Plex server <paramref name="item"/> is on.</param>
    /// <returns>Whether that counts as seen.</returns>
    public async Task<bool> SaveAsync(long playerId, string library, PlexItem item, double position, CancellationToken ct)
    {
        var (at, now) = ((int)position, DateTime.UtcNow);
        var watched = item.Duration is TimeSpan length && IsWatched(length, position);
        if (await Update() > 0) return watched;
        var row = new PlexProgressEntity
        {
            PlayerId = playerId, Library = library, Title = item.Id, Show = item.Type == "episode" ? item.ShowId : null,
            Position = at, Watched = watched, UpdatedAt = now,
        };
        db.PlexProgress.Add(row);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            // The same player's other report was first.
            db.Entry(row).State = EntityState.Detached;
            await Update();
        }
        return watched;

        Task<int> Update() => db.PlexProgress.Where(p => p.PlayerId == playerId && p.Library == library && p.Title == item.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Position, at).SetProperty(p => p.Watched, watched).SetProperty(p => p.UpdatedAt, now), ct);
    }

    /// <summary>Seconds to go on from; 0 for a title not begun, or seen.</summary>
    public async Task<int> PositionAsync(long playerId, long title, CancellationToken ct)
    {
        var library = plex.Library;
        return await db.PlexProgress.Where(p => p.PlayerId == playerId && p.Library == library && p.Title == title && !p.Watched)
            .Select(p => p.Position).FirstOrDefaultAsync(ct);
    }

    /// <summary>Everything a player watched, last watched first, each episode
    /// by itself.</summary>
    /// <returns>Seconds left, or null for a title seen to the end.</returns>
    public async Task<IReadOnlyList<(PlexItem Item, TimeSpan? Left)>> WatchedAsync(long playerId, CancellationToken ct)
    {
        var library = plex.Library;
        var rows = await db.PlexProgress.AsNoTracking().Where(p => p.PlayerId == playerId && p.Library == library)
            .OrderByDescending(p => p.UpdatedAt).Take(MaxHistory).ToListAsync(ct);
        var items = (await plex.GetItemsAsync(rows.Select(r => r.Title).ToList(), ct)).ToDictionary(i => i.Id);
        return rows.Where(r => items.ContainsKey(r.Title))
            .Select(r => (items[r.Title], r.Watched ? (TimeSpan?)null : Left(items[r.Title], r.Position))).ToList();
    }

    private static TimeSpan Left(PlexItem item, int position)
    {
        var left = (item.Duration ?? TimeSpan.Zero) - TimeSpan.FromSeconds(position);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>The titles a player left part-way, and the next episode of
    /// shows where they finished one, last watched first. One per show.</summary>
    /// <returns>Seconds left, or null for an episode not begun.</returns>
    public async Task<IReadOnlyList<(PlexItem Item, TimeSpan? Left)>> ContinueAsync(long playerId, CancellationToken ct)
    {
        var (since, library) = (DateTime.UtcNow - Listed, plex.Library);
        var rows = (await db.PlexProgress.AsNoTracking().Where(p => p.PlayerId == playerId && p.Library == library && p.UpdatedAt >= since)
                .OrderByDescending(p => p.UpdatedAt).Take(MaxRead).ToListAsync(ct))
            .DistinctBy(p => p.Show ?? p.Title)
            .Where(p => !p.Watched || p.Show is not null).Take(MaxListed).ToList();
        var items = (await plex.GetItemsAsync(rows.Select(r => r.Title).ToList(), ct)).ToDictionary(i => i.Id);
        var found = await Task.WhenAll(rows.Select(Find));
        return found.Where(f => f.Item is not null && plex.CanPlay(f.Item)).Select(f => (f.Item!, f.Left)).ToList();

        async Task<(PlexItem? Item, TimeSpan? Left)> Find(PlexProgressEntity row)
        {
            if (!items.TryGetValue(row.Title, out var item)) return default;
            if (row.Watched) return (await plex.NextEpisodeAsync(item, ct), null);
            return (item, Left(item, row.Position));
        }
    }
}
