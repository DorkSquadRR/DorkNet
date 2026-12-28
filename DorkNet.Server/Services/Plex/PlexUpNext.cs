using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Data;

namespace DorkNet.Server.Services.Plex;

/// <summary>
/// What a room watches after this: the first title of its queue, else the
/// next episode of the show that's on.
///
/// Every owner's mod asks when a video ends, and exactly one of them gets the
/// new link (<see cref="PlexRooms.TakeTurn"/>), so it doesn't matter who is
/// there or who leaves.
/// </summary>
public sealed class PlexUpNext(PlexService plex, PlexLinks links, PlexRooms rooms, ServerSettingsService settings, DorkNetDbContext db)
{
    /// <param name="Item">The Plex title; null for a YouTube video.</param>
    /// <param name="Queued">Its entry in the queue; null for a next episode.</param>
    public sealed record Upcoming(PlexItem? Item, string Title, PlexQueued? Queued);

    /// <summary>The queue without what can't play now: YouTube videos while an
    /// admin has that off, titles while there is no Plex server.</summary>
    public async Task<IReadOnlyList<PlexQueued>> QueueAsync(string instance)
    {
        var queue = rooms.Queue(instance);
        var youTube = queue.Any(q => q.Video is not null) && !await settings.IsYouTubeDisabledAsync();
        return queue.Where(q => q.Video is null ? plex.IsConfigured : youTube).ToList();
    }

    /// <summary>Titles that are gone from the library leave the queue here.</summary>
    public async Task<Upcoming?> FindAsync(string instance, PlexLink? link, CancellationToken ct)
    {
        foreach (var entry in (await QueueAsync(instance)).Where(q => !q.Suggested))
        {
            if (entry.Video is not null) return new(null, entry.Name ?? "", entry);
            if (await plex.GetItemAsync(entry.Title, ct) is { } item && plex.CanPlay(item)) return new(item, item.FullTitle, entry);
            rooms.EditQueue(instance, q => q.Where(e => e.Id != entry.Id).ToList());
        }
        return link is { Video: null } on && await plex.GetItemAsync(on.Title, ct) is { } current
               && await plex.NextEpisodeAsync(current, ct) is { } next && plex.CanPlay(next)
            ? new(next, next.FullTitle, null) : null;
    }

    /// <summary>What everyone may be told comes next: only when it will.
    /// That takes an owner whose game reports, as theirs starts it.</summary>
    public async Task<Upcoming?> AnnounceAsync(string instance, long roomId, PlexLink link, CancellationToken ct)
    {
        if (!rooms.Autoplay(instance, link)) return null;
        var watching = rooms.Viewers(instance, roomId, link.Title).Where(v => v.Value is not null).Select(v => v.Key).ToList();
        if (await db.Rooms.AsNoTracking().FirstOrDefaultAsync(r => r.Id == roomId, ct) is not { } room) return null;
        var roles = await db.RoomRoles.AsNoTracking().Where(r => r.RoomId == roomId && watching.Contains(r.PlayerId)).ToListAsync(ct);
        return watching.Any(id => RoomRoleRules.CanEditRoom(room, roles.Where(r => r.PlayerId == id), id))
            ? await FindAsync(instance, link, ct) : null;
    }

    /// <summary>The link that follows, or null when there is none or someone
    /// else in the room just got it. The caller is an owner of the room.</summary>
    /// <param name="link">What's on; null to start the queue.</param>
    /// <param name="live">Whether that link still opens its title.</param>
    /// <param name="asked">A press rather than the end of the video.</param>
    public async Task<PlexPlay?> TakeAsync(string instance, long playerId, PlexLink? link, bool live, bool asked, CancellationToken ct)
    {
        if (!asked && (link is not { } ending || !rooms.Autoplay(instance, ending))) return null;
        Upcoming? next = null;
        string after;
        if (link is { } on) after = $"{on.Title}:{on.Kbps}:{on.Expires}";
        else if ((next = await FindAsync(instance, null, ct)) is { Queued: { } entry }) after = entry.Id;
        else return null;

        // Again after a while: whoever got it may have left before using it.
        if (rooms.Turn(instance, after) is { } given)
            return rooms.TakeTurn(instance, after, given.Play) ? given.Play : null;

        next ??= await FindAsync(instance, link, ct);
        if (next is null) return null;
        string url;
        if (next.Item is not { } item)
        {
            if (links.CreateVideo(next.Queued!.Video) is not { } video) return null;
            rooms.SetName(instance, next.Queued.Title, next.Title);
            url = video;
        }
        else if (next.Queued is not null || link is not { } from) url = links.Create(item.Id);
        else
        {
            // Someone with library access picked the show. The room may go on
            // without them for as long as the link they made lasts.
            var allowed = await PlexAccess.AllowedAsync(db, playerId, ct);
            if (!allowed && !live) return null;
            var kbps = plex.Qualities(item).Any(q => q.Kbps == from.Kbps) ? from.Kbps : 0;
            url = allowed ? links.Create(item.Id, kbps) : links.Create(new PlexLink(item.Id, kbps, from.Expires));
            await KeepTracksAsync(instance, from, links.Open(url)!.Value, item, ct);
        }
        var play = new PlexPlay(url, next.Title);
        if (!rooms.TakeTurn(instance, after, play)) return null;
        if (next.Queued is { } used) rooms.EditQueue(instance, q => q.Where(e => e.Id != used.Id).ToList());
        return play;
    }

    /// <summary>The same subtitles and sound for the next episode, where it
    /// has tracks by the same name.</summary>
    private async Task KeepTracksAsync(string instance, PlexLink from, PlexLink to, PlexItem next, CancellationToken ct)
    {
        var choice = rooms.Choice(instance, from);
        if (choice is { Subtitles: null, Sound: null } || await plex.GetItemAsync(from.Title, ct) is not { } current) return;
        var (had, has) = (plex.Tracks(current, converted: from.Kbps > 0), plex.Tracks(next, converted: to.Kbps > 0));
        PlexTrack? Same(PlexTrack? picked) =>
            picked is not null && had.FirstOrDefault(t => t.Id == picked.Id) is { } old
            && has.FirstOrDefault(t => t.IsSubtitles == old.IsSubtitles && t.Title == old.Title) is { } match
                ? new PlexTrack(match.Id, match.Index) : null;
        rooms.Choose(instance, to, new PlexChoice(Same(choice.Subtitles), Same(choice.Sound)));
    }
}
