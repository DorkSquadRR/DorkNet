using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Binding;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Services;

/// <summary>
/// Backs the <c>clubs.localhost/*</c> surface used by the 2020.12 watch:
///   * <c>GET /club/home/me</c>           — composite home tab payload
///   * <c>GET /club/mine/member</c>       — clubs the player is in
///   * <c>GET /club/mine/created</c>      — clubs the player created
///   * <c>GET /club/categoryTags</c>      — admin-curated tag list
///   * <c>GET /announcements/v2/mine/unread</c>           — direct feed
///   * <c>GET /announcements/v2/subscription/mine/unread</c> — subs feed
///
/// Owns no in-memory state — every method round-trips the DbContext so
/// reads stay consistent across replicas. The legacy
/// <c>GroupsController</c> reads + writes the same <see cref="ClubEntity"/>
/// table, so club rows created via <c>api/groups/v1/</c> show up here
/// automatically without backfill.
/// </summary>
public class ClubService(DorkNetDbContext db, NotificationService notifications)
{
    /// <summary>Clubs the player is a real member of. A row alone is not
    /// enough: invites, join requests and bans are rows too.</summary>
    public Task<List<ClubEntity>> MyClubsAsync(long playerId) =>
        (from m in db.ClubMemberships
         join c in db.Clubs on m.ClubId equals c.Id
         where m.PlayerId == playerId && (m.Permissions & NotAMember) == 0 && c.State == 0
         orderby c.Name
         select c).ToListAsync();

    /// <summary>Clubs whose <see cref="ClubEntity.CreatorPlayerId"/>
    /// equals the player, without their creator club. The owner usually also has a membership row,
    /// so <see cref="MyClubsAsync"/> + this overlap — the watch's
    /// "Mine" tab renders the union and de-dupes by ClubId.</summary>
    public Task<List<ClubEntity>> CreatedByAsync(long playerId) =>
        db.Clubs
            .Where(c => c.CreatorPlayerId == playerId && c.State == 0 && c.ClubType != ClubEntity.TypeCreator)
            .OrderBy(c => c.Name)
            .ToListAsync();

    /// <summary>The player's creator club, or 0 while they have none.</summary>
    public Task<long> CreatorClubIdAsync(long accountId) =>
        db.Clubs.AsNoTracking()
            .Where(c => c.CreatorPlayerId == accountId && c.State == 0 && c.ClubType == ClubEntity.TypeCreator)
            .OrderBy(c => c.Id)
            .Select(c => c.Id)
            .FirstOrDefaultAsync();

    /// <summary>
    /// The player's creator club, made when it isn't there yet. 0 for an
    /// unknown account.
    ///
    /// The creator has no membership row, so the club stays out of their own
    /// club lists; <see cref="MembershipTypeAsync"/> knows them as its owner
    /// without one. Subscribers have a <see cref="ClubSubscriptionEntity"/>.
    ///
    /// Its name is the @username, which the unique index on names allows once:
    /// when two requests make it at the same time, the second one finds the
    /// first one's.
    /// </summary>
    public async Task<long> EnsureCreatorClubAsync(long accountId)
    {
        var username = await db.Players.AsNoTracking()
            .Where(p => p.Id == accountId).Select(p => p.Username).FirstOrDefaultAsync();
        if (username is null) return 0;
        // The second name is for when somebody named a club of theirs like that.
        string[] names = [$"@{username}", $"@{username} ({accountId})"];

        var known = await CreatorClubIdAsync(accountId);
        if (known != 0)
        {
            // The player may have a new username since.
            foreach (var name in names)
            {
                if (await db.Clubs.AnyAsync(c => c.Id == known && names.Contains(c.Name))) break;
                try
                {
                    await db.Clubs.Where(c => c.Id == known)
                        .ExecuteUpdateAsync(s => s.SetProperty(c => c.Name, name));
                }
                catch (DbException) { /* taken: the other name */ }
            }
            return known;
        }

        foreach (var name in names)
        {
            var club = new ClubEntity
            {
                Name = name,
                CreatorPlayerId = accountId,
                ClubType = ClubEntity.TypeCreator,
                Joinability = 1, // InviteOnly: subscribing is the way in
            };
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.Clubs.Add(club);
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                db.Entry(club).State = EntityState.Detached;
                await tx.RollbackAsync();
                known = await CreatorClubIdAsync(accountId);
                if (known != 0) return known;
                continue;
            }

            // Subscriptions used to hang on the creator's oldest ordinary club.
            var subscribers = db.Subscriptions.Where(s => s.TargetPlayerId == accountId).Select(s => s.SubscriberPlayerId);
            await db.ClubSubscriptions
                .Where(s => subscribers.Contains(s.PlayerId)
                    && db.Clubs.Any(c => c.Id == s.ClubId && c.CreatorPlayerId == accountId && c.ClubType != ClubEntity.TypeCreator))
                .ExecuteDeleteAsync();
            foreach (var subscriber in await subscribers.Distinct().ToListAsync())
                db.ClubSubscriptions.Add(new ClubSubscriptionEntity { ClubId = club.Id, PlayerId = subscriber });
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return club.Id;
        }
        return 0;
    }

    /// <summary>Subscribes a player to a creator: the subscription itself, and
    /// their place in the creator's club, which is what brings them the
    /// creator's announcements. Answers that club's id; once more changes nothing.</summary>
    public async Task<long> SubscribeToCreatorAsync(long playerId, long creatorId)
    {
        var clubId = await EnsureCreatorClubAsync(creatorId);
        if (!await IsSubscribedToPlayerAsync(playerId, creatorId))
            db.Subscriptions.Add(new SubscriptionEntity { SubscriberPlayerId = playerId, TargetPlayerId = creatorId });
        if (clubId != 0 && !await db.ClubSubscriptions.AnyAsync(s => s.PlayerId == playerId && s.ClubId == clubId))
            db.ClubSubscriptions.Add(new ClubSubscriptionEntity { ClubId = clubId, PlayerId = playerId });
        await db.SaveChangesAsync();
        await SubscriptionChangedAsync(playerId, creatorId, clubId, MembershipTypeMember);
        return clubId;
    }

    /// <summary>Takes back <see cref="SubscribeToCreatorAsync"/>. False when
    /// they weren't subscribed.</summary>
    public async Task<bool> UnsubscribeFromCreatorAsync(long playerId, long creatorId)
    {
        await db.ClubSubscriptions
            .Where(s => s.PlayerId == playerId && db.Clubs.Any(c =>
                c.Id == s.ClubId && c.CreatorPlayerId == creatorId && c.ClubType == ClubEntity.TypeCreator))
            .ExecuteDeleteAsync();
        var was = await db.Subscriptions
            .Where(s => s.SubscriberPlayerId == playerId && s.TargetPlayerId == creatorId)
            .ExecuteDeleteAsync() > 0;
        await SubscriptionChangedAsync(playerId, creatorId, await CreatorClubIdAsync(creatorId), MembershipTypeNotMember);
        return was;
    }

    /// <summary>The client changes its Subscribe button and its list only when
    /// it hears this (IKMMOCKDKAF.ODGJJHFNDHJ), not when its request is done.</summary>
    private Task SubscriptionChangedAsync(long playerId, long creatorId, long clubId, int membershipType) =>
        notifications.NotifyTypedAsync(playerId, "CreatorClubSubscriptionUpdate",
            new { CreatorAccountId = (int)creatorId, ClubId = clubId, MembershipType = membershipType });

    /// <summary>Tells a player what they are in a club now, whoever changed it.</summary>
    private Task MembershipChangedAsync(long clubId, long playerId, int membershipType) =>
        notifications.NotifyTypedAsync(playerId, "ClubMembershipUpdate",
            new { ClubId = clubId, MembershipType = membershipType });

    /// <summary>A private club that anyone can join or ask to join cannot be made
    /// in the game. Those rows are from when every club counted as public
    /// whatever it said, so public is what they are.</summary>
    public Task RepairVisibilityAsync() =>
        db.Clubs.Where(c => c.Visibility != ClubEntity.VisibilityPublic
                && c.Joinability != ClubEntity.JoinabilityInviteOnly && c.ClubType != ClubEntity.TypeCreator)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Visibility, ClubEntity.VisibilityPublic));

    /// <summary>Whether the player may see who is in the club.</summary>
    public async Task<bool> MaySeeMembersAsync(ClubEntity club, long playerId) =>
        // A creator club has nobody to hide, and the game opens it as the
        // creator's portfolio page, which closes when this is refused.
        club.IsPublic || club.ClubType == ClubEntity.TypeCreator || club.CreatorPlayerId == playerId
        || await db.ClubMemberships.AnyAsync(m =>
            m.ClubId == club.Id && m.PlayerId == playerId && (m.Permissions & NotAMember) == 0);

    /// <summary>Those of the clubs that the player may know about: the public
    /// ones and their own.</summary>
    public async Task<List<ClubEntity>> VisibleToAsync(List<ClubEntity> found, long playerId)
    {
        var hidden = found.Where(c => !c.IsPublic).Select(c => c.Id).ToList();
        if (hidden.Count == 0) return found;
        var mine = await db.ClubMemberships
            .Where(m => hidden.Contains(m.ClubId) && m.PlayerId == playerId && (m.Permissions & NotAMember) == 0)
            .Select(m => m.ClubId).ToListAsync();
        return found.Where(c => c.IsPublic || c.CreatorPlayerId == playerId || mine.Contains(c.Id)).ToList();
    }

    /// <summary>Creator clubs for everyone who had subscribers before there
    /// were creator clubs.</summary>
    public async Task EnsureCreatorClubsAsync()
    {
        var without = await db.Subscriptions.AsNoTracking()
            .Select(s => s.TargetPlayerId).Distinct()
            .Where(id => !db.Clubs.Any(c => c.CreatorPlayerId == id && c.State == 0 && c.ClubType == ClubEntity.TypeCreator))
            .ToListAsync();
        foreach (var id in without) await EnsureCreatorClubAsync(id);
    }

    /// <summary>
    /// Unread announcements for clubs the player is a MEMBER of. Drives
    /// <c>announcements/v2/mine/unread</c>. The "unread" filter is
    /// LEFT JOIN against <see cref="ClubAnnouncementReadEntity"/> for
    /// the calling player — rows with no read-marker count as unread.
    /// </summary>
    public async Task<List<ClubAnnouncementEntity>> UnreadDirectAsync(long playerId)
    {
        var memberClubIds = await db.ClubMemberships
            .Where(m => m.PlayerId == playerId && (m.Permissions & NotAMember) == 0)
            .Select(m => m.ClubId)
            .ToListAsync();
        if (memberClubIds.Count == 0) return new();
        return await UnreadForClubsAsync(playerId, memberClubIds);
    }

    /// <summary>
    /// Unread announcements for clubs the player SUBSCRIBES to (rows
    /// in <see cref="ClubSubscriptionEntity"/>). Drives
    /// <c>announcements/v2/subscription/mine/unread</c>. Same unread
    /// semantics as the direct feed.
    /// </summary>
    public async Task<List<ClubAnnouncementEntity>> UnreadSubscriptionAsync(long playerId)
    {
        var subClubIds = await db.ClubSubscriptions
            .Where(s => s.PlayerId == playerId)
            .Select(s => s.ClubId)
            .ToListAsync();
        if (subClubIds.Count == 0) return new();
        return await UnreadForClubsAsync(playerId, subClubIds);
    }

    private async Task<List<ClubAnnouncementEntity>> UnreadForClubsAsync(
        long playerId, List<long> clubIds)
    {
        // Pull all candidate announcements + the player's read-markers
        // for them in one pass each. EF Core's LEFT-JOIN over a
        // subquery generates pathological SQL on SQLite, so the
        // anti-join is done in memory after two index-supported reads.
        var candidates = await db.ClubAnnouncements
            .Where(a => clubIds.Contains(a.ClubId))
            .OrderByDescending(a => a.CreatedAt)
            .ToListAsync();
        if (candidates.Count == 0) return candidates;
        var candidateIds = candidates.Select(a => a.Id).ToList();
        var readIds = await db.ClubAnnouncementReads
            .Where(r => r.PlayerId == playerId && candidateIds.Contains(r.AnnouncementId))
            .Select(r => r.AnnouncementId)
            .ToListAsync();
        var readSet = new HashSet<long>(readIds);
        return candidates.Where(a => !readSet.Contains(a.Id)).ToList();
    }

    /// <summary>
    /// Active category tags in display order. The 2020.12 watch
    /// deserialises the response as <c>List&lt;String&gt;</c>, so the
    /// controller projects <see cref="ClubCategoryTagEntity.Name"/>
    /// out — the Id/OrderIndex/Active columns are admin-facing only.
    /// </summary>
    public Task<List<ClubCategoryTagEntity>> CategoryTagsAsync() =>
        db.ClubCategoryTags
            .Where(t => t.Active)
            .OrderBy(t => t.OrderIndex)
            .ThenBy(t => t.Name)
            .ToListAsync();

    /// <summary>
    /// Discover-tab search for <c>GET /club/search</c>. The 2020.12
    /// watch can send either a category-only browse request or a text
    /// search; the rows are projected by the controller into the
    /// <c>CAJHIEENJJD</c> search envelope. Private clubs are never in it.
    /// <paramref name="sort"/> is MJLECOMCJCN: most members, newest, oldest,
    /// most recently updated.
    /// </summary>
    public async Task<(List<ClubEntity> Clubs, int TotalClubs)> SearchAsync(
        string? query, string? category, int sort, int count, int skip = 0)
    {
        var take = Math.Clamp(count <= 0 ? 30 : count, 1, 100);
        var q = db.Clubs.Where(c => c.State == 0 && c.ClubType != ClubEntity.TypeCreator
            && c.Visibility == ClubEntity.VisibilityPublic);

        if (!string.IsNullOrWhiteSpace(category))
        {
            var categoryLower = category.Trim().ToLower();
            q = q.Where(c => c.Category.ToLower() == categoryLower);
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            var queryLower = query.Trim().ToLower();
            q = q.Where(c =>
                c.Name.ToLower().Contains(queryLower) ||
                c.Description.ToLower().Contains(queryLower));
        }

        var total = await q.CountAsync();

        var ordered = sort switch
        {
            0 => q.OrderByDescending(c => db.ClubMemberships.Count(m => m.ClubId == c.Id && (m.Permissions & NotAMember) == 0)),
            1 => q.OrderByDescending(c => c.CreatedAt),
            2 => q.OrderBy(c => c.CreatedAt),
            _ => q.OrderByDescending(c => c.UpdatedAt),
        };

        var clubs = await ordered.ThenBy(c => c.Name).ThenBy(c => c.Id).Skip(Math.Max(skip, 0)).Take(take).ToListAsync();
        return (clubs, total);
    }

    /// <summary>
    /// The creators the player is subscribed to, as
    /// <c>{accountId, clubId, subscriberCount}</c>: the same three keys, with the
    /// same meaning, as <c>subscription/details/{accountId}</c>. The account is
    /// the CREATOR, not the subscriber. Keys stay lowercase because the 2020
    /// watch matches them exactly.
    ///
    /// Read from the player-to-player rows; the club is the creator's creator
    /// club.
    /// </summary>
    public async Task<List<object>> MySubscriptionsAsync(
        long playerId, WireSubscriptionSort sort, int skip, int take)
    {
        var mine = await db.Subscriptions.AsNoTracking()
            .Where(s => s.SubscriberPlayerId == playerId)
            .Select(s => new { s.TargetPlayerId, s.CreatedAt, s.Id })
            .ToListAsync();
        if (mine.Count == 0) return [];

        var creators = mine.Select(s => s.TargetPlayerId).ToList();
        var counts = await db.Subscriptions.AsNoTracking()
            .Where(s => creators.Contains(s.TargetPlayerId))
            .GroupBy(s => s.TargetPlayerId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count);
        var creatorClubs = await db.Clubs.AsNoTracking()
            .Where(c => creators.Contains(c.CreatorPlayerId) && c.State == 0 && c.ClubType == ClubEntity.TypeCreator)
            .GroupBy(c => c.CreatorPlayerId)
            .Select(g => new { g.Key, Id = g.Min(c => c.Id) })
            .ToDictionaryAsync(g => g.Key, g => g.Id);

        var updated = sort switch
        {
            WireSubscriptionSort.MostRecentlyUpdatedRoom => await db.Rooms.AsNoTracking()
                .Where(r => creators.Contains(r.CreatorPlayerId))
                .GroupBy(r => r.CreatorPlayerId)
                .Select(g => new { g.Key, At = g.Max(r => r.UpdatedAt) })
                .ToDictionaryAsync(g => g.Key, g => g.At),
            WireSubscriptionSort.MostRecentlyUpdatedInvention => await db.Inventions.AsNoTracking()
                .Where(i => creators.Contains(i.CreatorPlayerId))
                .GroupBy(i => i.CreatorPlayerId)
                .Select(g => new { g.Key, At = g.Max(i => i.UpdatedAt) })
                .ToDictionaryAsync(g => g.Key, g => g.At),
            _ => new Dictionary<long, DateTime>(),
        };

        var ordered = sort switch
        {
            WireSubscriptionSort.MemberCount_Desc =>
                mine.OrderByDescending(s => counts.GetValueOrDefault(s.TargetPlayerId)),
            WireSubscriptionSort.OldestFirst => mine.OrderBy(s => s.CreatedAt),
            WireSubscriptionSort.NewestFirst => mine.OrderByDescending(s => s.CreatedAt),
            _ => mine.OrderByDescending(s => updated.GetValueOrDefault(s.TargetPlayerId)),
        };
        return ordered.ThenBy(s => s.Id)
            .Skip(Math.Max(skip, 0))
            .Take(take <= 0 ? 100 : Math.Min(take, 500))
            .Select(s => (object)new
            {
                accountId = s.TargetPlayerId,
                clubId = creatorClubs.GetValueOrDefault(s.TargetPlayerId),
                subscriberCount = counts.GetValueOrDefault(s.TargetPlayerId),
            })
            .ToList();
    }

    /// <summary>
    /// Per-player settings key holding the explicitly chosen home club.
    /// <see cref="PlayerSettingEntity"/> is the server's general-purpose
    /// per-player key/value bag (the same store <c>MatchPlayerController</c>
    /// and <c>RoomsController</c> use for stateful scalars), so the 2023
    /// client's PUT/DELETE <c>club/home/me</c> pair persists here rather
    /// than needing a new column on <see cref="PlayerEntity"/>.
    /// </summary>
    public const string HomeClubSettingKey = "club.home";

    /// <summary>The club the player chose as their home club
    /// (<see cref="SetHomeClubAsync"/>), as long as they are in it; otherwise
    /// null. Never a guess: the 2023 client starts in the clubhouse of its home
    /// club instead of the dorm (BootSequence, LoadInitialScene b__8), so
    /// joining a club must not make it one.</summary>
    public async Task<ClubEntity?> HomeClubAsync(long playerId)
    {
        var stored = await db.PlayerSettings.AsNoTracking()
            .Where(s => s.PlayerId == playerId && s.Key == HomeClubSettingKey)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();
        if (!long.TryParse(stored, out var id) || id <= 0) return null;
        return await db.Clubs.FirstOrDefaultAsync(c => c.Id == id && c.State == 0
            && (c.CreatorPlayerId == playerId || db.ClubMemberships.Any(m =>
                m.ClubId == c.Id && m.PlayerId == playerId && (m.Permissions & NotAMember) == 0)));
    }

    /// <summary>Persist the player's explicit home-club pick. Returns false
    /// when the club id doesn't resolve to a live club so the caller can 404
    /// instead of storing a dangling id.</summary>
    public async Task<bool> SetHomeClubAsync(long playerId, long clubId)
    {
        if (!await db.Clubs.AnyAsync(c => c.Id == clubId && c.State == 0 && c.ClubType != ClubEntity.TypeCreator)) return false;
        var row = await db.PlayerSettings
            .FirstOrDefaultAsync(s => s.PlayerId == playerId && s.Key == HomeClubSettingKey);
        if (row is null)
        {
            db.PlayerSettings.Add(new PlayerSettingEntity
            {
                PlayerId = playerId,
                Key = HomeClubSettingKey,
                Value = clubId.ToString(),
            });
        }
        else
        {
            row.Value = clubId.ToString();
        }
        await db.SaveChangesAsync();
        return true;
    }

    /// <summary>Drop the player's explicit home-club pick. Idempotent —
    /// missing row is a no-op, matching the client's fire-and-forget
    /// "Remove Home Clubhouse Room" call.</summary>
    public async Task ClearHomeClubAsync(long playerId)
    {
        var row = await db.PlayerSettings
            .FirstOrDefaultAsync(s => s.PlayerId == playerId && s.Key == HomeClubSettingKey);
        if (row is null) return;
        db.PlayerSettings.Remove(row);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Disband a club — the client's "Delete Club" action. Owner-only
    /// (unlike <see cref="ModifyAsync"/>, which co-owners and moderators
    /// can drive), and a soft delete: State is stamped with the client's
    /// <c>IACDINKNHKB.MarkedForDelete</c> = 1000 so every read path here
    /// (all of which filter <c>State == 0</c>) stops surfacing it while
    /// announcements / memberships stay intact for moderation review.
    /// Returns null when the club doesn't exist; throws
    /// <see cref="UnauthorizedAccessException"/> when the caller isn't the
    /// creator.
    /// </summary>
    public async Task<ClubEntity?> DisbandAsync(long clubId, long callerId)
    {
        var club = await db.Clubs.FirstOrDefaultAsync(c => c.Id == clubId && c.State == 0);
        if (club is null) return null;
        if (club.CreatorPlayerId != callerId || club.ClubType == ClubEntity.TypeCreator) throw new UnauthorizedAccessException();
        club.State = MarkedForDelete;
        club.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return club;
    }

    /// <summary>Every announcement across the clubs the player is a real
    /// member of (pending invites/requests = 128 and ban markers = 256 are
    /// excluded — they must not leak a club's board). Backs the flat
    /// <c>GET /announcements/mine</c> list, which is a different wire shape
    /// from the per-club unread rollup.</summary>
    public async Task<List<ClubAnnouncementEntity>> AnnouncementsForMemberClubsAsync(
        long playerId, int take = 100)
    {
        var clubIds = await db.ClubMemberships
            .Where(m => m.PlayerId == playerId && (m.Permissions & NotAMember) == 0)
            .Select(m => m.ClubId)
            .ToListAsync();
        return await AnnouncementsAcrossClubsAsync(clubIds, take);
    }

    /// <summary>Every announcement across the clubs the player subscribes
    /// to. Backs the flat <c>GET /announcements/subscription/mine</c>
    /// list.</summary>
    public async Task<List<ClubAnnouncementEntity>> AnnouncementsForSubscribedClubsAsync(
        long playerId, int take = 100)
    {
        var clubIds = await db.ClubSubscriptions
            .Where(s => s.PlayerId == playerId)
            .Select(s => s.ClubId)
            .ToListAsync();
        return await AnnouncementsAcrossClubsAsync(clubIds, take);
    }

    private async Task<List<ClubAnnouncementEntity>> AnnouncementsAcrossClubsAsync(
        List<long> clubIds, int take)
    {
        if (clubIds.Count == 0) return new List<ClubAnnouncementEntity>();
        // Disbanded clubs keep their rows but must not surface on the
        // aggregated feed, so the club set is re-filtered on State.
        var live = await db.Clubs
            .Where(c => clubIds.Contains(c.Id) && c.State == 0)
            .Select(c => c.Id)
            .ToListAsync();
        if (live.Count == 0) return new List<ClubAnnouncementEntity>();
        return await db.ClubAnnouncements
            .Where(a => live.Contains(a.ClubId))
            .OrderByDescending(a => a.CreatedAt)
            .ThenByDescending(a => a.Id)
            .Take(Math.Clamp(take, 1, 500))
            .ToListAsync();
    }

    /// <summary>
    /// Upserts a read-marker so subsequent <see cref="UnreadDirectAsync"/>
    /// / <see cref="UnreadSubscriptionAsync"/> calls skip the
    /// announcement. Idempotent — calling twice is a no-op (the unique
    /// index on <c>(AnnouncementId, PlayerId)</c> guarantees one row).
    /// </summary>
    public async Task MarkAnnouncementReadAsync(long playerId, long announcementId)
    {
        var existing = await db.ClubAnnouncementReads
            .FirstOrDefaultAsync(r => r.PlayerId == playerId
                                   && r.AnnouncementId == announcementId);
        if (existing is not null) return;
        db.ClubAnnouncementReads.Add(new ClubAnnouncementReadEntity
        {
            AnnouncementId = announcementId,
            PlayerId = playerId,
            ReadAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Live count of approved members for a club (used by the wire
    /// <c>MemberCount</c> int — see <see cref="ClubEntity"/> doc). A creator
    /// club has subscribers instead.
    /// </summary>
    public async Task<int> MemberCountAsync(long clubId) =>
        (await MemberCountsAsync([clubId])).GetValueOrDefault(clubId);

    /// <summary>Subscribers TO a player (everyone who hit subscribe on
    /// the player's profile — the pre-club subscription model in
    /// <see cref="DorkNetDbContext.Subscriptions"/>). Backs
    /// <c>/subscription/subscriberCount/{id}</c> when the id resolves
    /// to a player account.</summary>
    public Task<int> PlayerSubscriberCountAsync(long playerId) =>
        db.Subscriptions.CountAsync(s => s.TargetPlayerId == playerId);

    /// <summary>How many player/profile subscriptions this account has
    /// made.</summary>
    public Task<int> PlayerSubscribedCountAsync(long playerId) =>
        db.Subscriptions.CountAsync(s => s.SubscriberPlayerId == playerId);

    public Task<bool> IsSubscribedToPlayerAsync(long subscriberId, long targetPlayerId) =>
        db.Subscriptions.AnyAsync(s => s.SubscriberPlayerId == subscriberId
                                    && s.TargetPlayerId == targetPlayerId);

    /// <summary>
    /// Bulk member-count lookup so the controller can project a list
    /// of clubs in one round-trip. Returns a dict keyed by ClubId; any
    /// club without members maps to 0 in the caller's projection.
    /// </summary>
    public async Task<Dictionary<long, int>> MemberCountsAsync(IEnumerable<long> clubIds)
    {
        var ids = clubIds.Distinct().ToList();
        if (ids.Count == 0) return new();
        var rows = await db.ClubMemberships
            .Where(m => ids.Contains(m.ClubId) && (m.Permissions & NotAMember) == 0)
            .GroupBy(m => m.ClubId)
            .Select(g => new { ClubId = g.Key, Count = g.Count() })
            .ToListAsync();
        var subscribers = await db.ClubSubscriptions
            .Where(s => ids.Contains(s.ClubId)
                && db.Clubs.Any(c => c.Id == s.ClubId && c.ClubType == ClubEntity.TypeCreator))
            .GroupBy(s => s.ClubId)
            .Select(g => new { ClubId = g.Key, Count = g.Count() })
            .ToListAsync();
        return rows.Concat(subscribers).GroupBy(r => r.ClubId).ToDictionary(g => g.Key, g => g.Sum(r => r.Count));
    }

    /// <summary>Single club lookup by id. Returns null for missing
    /// or disbanded (State != 0) clubs so the controller surfaces 404
    /// before any wire-shape projection runs.</summary>
    public Task<ClubEntity?> GetByIdAsync(long clubId) =>
        db.Clubs.FirstOrDefaultAsync(c => c.Id == clubId && c.State == 0);

    /// <summary>A club for its page in the game. After "Successfully deleted"
    /// the game loads the club it is still showing once more, and an answer
    /// without a club is an error window, so whoever deleted it can still read
    /// it for a moment.</summary>
    public Task<ClubEntity?> GetForPageAsync(long clubId, long? readerId)
    {
        var justNow = DateTime.UtcNow.AddMinutes(-1);
        return db.Clubs.FirstOrDefaultAsync(c => c.Id == clubId && (c.State == 0
            || c.State == MarkedForDelete && c.CreatorPlayerId == readerId && c.UpdatedAt > justNow));
    }

    /// <summary>The client's <c>IACDINKNHKB.MarkedForDelete</c>.</summary>
    private const int MarkedForDelete = 1000;

    /// <summary>Single club lookup by exact display name. Used by
    /// <c>GET /club?name=...</c>; case-insensitive matching keeps the
    /// browse/name-resolve path stable across SQLite and Postgres
    /// collations.</summary>
    public Task<ClubEntity?> GetByNameAsync(string name)
    {
        var trimmed = name.Trim().ToLower();
        return db.Clubs.FirstOrDefaultAsync(c =>
            c.State == 0 && c.ClubType != ClubEntity.TypeCreator && c.Name.ToLower() == trimmed);
    }

    /// <summary>Single membership row lookup. Used by both the
    /// /club/{id}/members/{playerId} read and every member-mutation
    /// endpoint to verify the target row exists before acting.</summary>
    public Task<ClubMembershipEntity?> MembershipForAsync(long clubId, long playerId) =>
        db.ClubMemberships.FirstOrDefaultAsync(m => m.ClubId == clubId && m.PlayerId == playerId);

    /// <summary>Bulk member-row lookup for <c>members/bulk</c>. Returns
    /// only rows that exist; missing playerIds are silently dropped (the
    /// watch handles a shorter list fine — it just renders no row).</summary>
    public Task<List<ClubMembershipEntity>> MembershipsBulkAsync(long clubId, IEnumerable<long> playerIds)
    {
        var ids = playerIds.Distinct().ToList();
        if (ids.Count == 0) return Task.FromResult(new List<ClubMembershipEntity>());
        return db.ClubMemberships
            .Where(m => m.ClubId == clubId && ids.Contains(m.PlayerId))
            .ToListAsync();
    }

    /// <summary>List clubs an arbitrary player is a MEMBER of. Drives
    /// <c>account/{playerId}/clubs</c> on a profile card; uses the same
    /// State=0 filter as the my-clubs read so disbanded clubs stay
    /// hidden.</summary>
    public Task<List<ClubEntity>> ClubsForPlayerAsync(long playerId) =>
        (from m in db.ClubMemberships
         join c in db.Clubs on m.ClubId equals c.Id
         where m.PlayerId == playerId && (m.Permissions & NotAMember) == 0 && c.State == 0
         orderby c.Name
         select c).ToListAsync();

    /// <summary>
    /// 2020.12 <c>PPGPAHNMGEC MembershipType</c> wire enum verified
    /// against <c>dist\RecRoom-2020.12.18-dump\DiffableCs\Assembly-CSharp\PPGPAHNMGEC.cs</c>.
    /// These ARE the values the watch decodes — earlier 0..N guesses
    /// were wrong: <c>MyMembershipType=4</c> would have rendered as
    /// "Pending_Denied" instead of "Creator" and disabled every owner
    /// affordance in the watch UI.
    /// </summary>
    public const int MembershipTypeBanned = -1;
    public const int MembershipTypeNotMember = 0;
    public const int MembershipTypeRequested = 1;   // Pending_Requested
    public const int MembershipTypeInvited = 2;     // Pending_Invited
    public const int MembershipTypeDenied = 3;      // Pending_Denied
    public const int MembershipTypeMember = 10;
    public const int MembershipTypeModerator = 20;
    public const int MembershipTypeCoOwner = 30;
    public const int MembershipTypeOwner = 100;     // Creator on the wire

    // Server-side markers on ClubMembershipEntity.Permissions. The low bits are
    // the role; on a pending row they are the role the player will get.
    public const int PermsPending = 128;
    public const int PermsBanned = 256;
    public const int PermsInvited = 512;
    public const int NotAMember = PermsPending | PermsBanned;
    private const int RoleBits = 127;

    public static bool IsInvite(int perms) =>
        (perms & (NotAMember | PermsInvited)) == (PermsPending | PermsInvited);

    public static bool IsJoinRequest(int perms) =>
        (perms & (NotAMember | PermsInvited)) == PermsPending;

    public static int MembershipTypeFromPerms(int perms)
    {
        if ((perms & PermsBanned) != 0) return MembershipTypeBanned;
        if ((perms & PermsPending) != 0)
            return IsInvite(perms) ? MembershipTypeInvited : MembershipTypeRequested;
        if (perms >= 127) return MembershipTypeOwner;
        if (perms >= 124) return MembershipTypeCoOwner;
        if (perms >= 24) return MembershipTypeModerator;
        return MembershipTypeMember;
    }

    /// <summary>Inverse of <see cref="MembershipTypeFromPerms"/> for
    /// <c>changetype</c>. Returns the canonical perms int to assign
    /// when the caller sets a new role. Owner (Creator=100 on the wire)
    /// is intentionally excluded — promotion to Owner is a
    /// transfer-ownership flow, not a changetype call.</summary>
    public static int PermsFromMembershipType(int membershipType) => membershipType switch
    {
        MembershipTypeCoOwner => 124,
        MembershipTypeModerator => 24,
        MembershipTypeMember => 0,
        _ => 0,
    };

    /// <summary>
    /// Persist a club-targeted moderation report. Stores into the same
    /// <see cref="ReportEntity"/> table the admin queue reads from, with
    /// <see cref="ReportEntity.TargetRoomId"/> carrying the clubId (we
    /// don't have a separate TargetClubId column yet — the admin SPA
    /// renders any non-zero target field on the report card, so this
    /// surfaces as a club report there too via the Message prefix).
    /// </summary>
    public async Task AddClubReportAsync(long clubId, long reporterId, int category, string message)
    {
        db.Reports.Add(new ReportEntity
        {
            ReporterPlayerId = reporterId,
            TargetPlayerId = 0,
            TargetRoomId = clubId,
            Category = category,
            Message = $"[club {clubId}] {message ?? string.Empty}",
        });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Create a new club + the owner's membership row in one go. Per
    /// the 2020.12 wire <c>club/create</c> response shape, the caller
    /// projects the resulting <see cref="ClubEntity"/> into the
    /// <c>PIHMJGCGNLP</c> envelope via the controller's wire mappers.
    /// Returns null when the name collides with an existing club so
    /// the caller can surface a 409.
    /// </summary>
    public async Task<ClubEntity?> CreateAsync(long creatorId, string name, string? description, string? imageName, string? category)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0) return null;
        if (await db.Clubs.AnyAsync(c => c.Name == trimmed)) return null;
        var club = new ClubEntity
        {
            Name = trimmed,
            Description = description ?? string.Empty,
            ImageName = imageName ?? string.Empty,
            Category = category ?? string.Empty,
            CreatorPlayerId = creatorId,
            // The page after "Create" shows "Public" whatever we answer, until
            // something else on it changes. Nobody joins uninvited.
            Visibility = ClubEntity.VisibilityPublic,
            Joinability = ClubEntity.JoinabilityInviteOnly,
        };
        db.Clubs.Add(club);
        await db.SaveChangesAsync();
        db.ClubMemberships.Add(new ClubMembershipEntity
        {
            ClubId = club.Id,
            PlayerId = creatorId,
            Permissions = 127, // Owner
        });
        await db.SaveChangesAsync();
        return club;
    }

    /// <summary>Apply a free-form mutation to a club row after
    /// verifying the caller's role may edit club details. Returns the updated
    /// entity on success, null on missing club, or throws
    /// <see cref="UnauthorizedAccessException"/> when the caller can't
    /// modify. Used by every <c>club/{id}/modify*</c> endpoint variant.</summary>
    public async Task<ClubEntity?> ModifyAsync(long clubId, long callerId, Action<ClubEntity> mutator)
    {
        var club = await db.Clubs.FirstOrDefaultAsync(c => c.Id == clubId && c.State == 0);
        if (club is null) return null;
        if (!await CanAsync(club, callerId, p => p.EditDetails))
            throw new UnauthorizedAccessException();
        var hadChat = club.ClubChatEnabled;
        mutator(club);
        club.UpdatedAt = DateTime.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.SaveChangesAsync();
        if (hadChat && !club.ClubChatEnabled) await EraseChatAsync(clubId);
        await tx.CommitAsync();
        return club;
    }

    /// <summary>The key of the one chat a club has.</summary>
    public static string ChatKey(long clubId) => $"club:{clubId}";

    /// <summary>"If you turn off club chat all messages will be erased", the
    /// game warns before it turns a club's chat off.</summary>
    private async Task EraseChatAsync(long clubId)
    {
        var key = ChatKey(clubId);
        await db.ChatMessages.Where(m => m.ThreadKey == key).ExecuteDeleteAsync();
        // How far each member had read.
        await db.ChatThreadMembers.Where(m => m.ThreadKey == key).ExecuteDeleteAsync();
    }

    /// <summary>Whether this room can be the club's clubhouse: "Only rooms
    /// created by the club's creator can be selected", says the client. Members
    /// may enter the clubhouse even when it is private, so any other room would
    /// open somebody else's private room to them.</summary>
    public Task<bool> CanBeClubhouseAsync(long clubId, long roomId) =>
        db.Rooms.AnyAsync(r => r.Id == roomId && r.State == 0
            && db.Clubs.Any(c => c.Id == clubId && c.CreatorPlayerId == r.CreatorPlayerId));

    /// <summary>Whether the room is the clubhouse of a club this player is in.</summary>
    public Task<bool> IsClubhouseForAsync(long roomId, long playerId) => (
        from c in db.Clubs
        join r in db.Rooms on c.ClubhouseRoomId equals r.Id
        join m in db.ClubMemberships on c.Id equals m.ClubId
        where r.Id == roomId && c.State == 0 && c.CreatorPlayerId == r.CreatorPlayerId
              && m.PlayerId == playerId && (m.Permissions & NotAMember) == 0
        select c.Id).AnyAsync();

    /// <summary>What one role may do on one club. The same six switches the
    /// client shows on the club's permission screen.</summary>
    public readonly record struct RolePermissions(
        bool EditDetails, bool ApproveMember, bool CreateEvent,
        bool PostAnnouncement, bool EditPermissionSettings, bool BanUnban);

    /// <summary>The stored permission row for a role, or the default when the
    /// club never changed it: owner and co-owner do everything, a moderator
    /// moderates but cannot edit the club or its permissions, a member only
    /// reads.</summary>
    public async Task<RolePermissions> RolePermissionsAsync(long clubId, int membershipType)
    {
        var stored = await db.ClubRolePermissions.AsNoTracking()
            .FirstOrDefaultAsync(p => p.ClubId == clubId && p.MembershipType == membershipType);
        if (stored is not null)
            return new RolePermissions(
                stored.EditDetails, stored.ApproveMember, stored.CreateEvent,
                stored.PostAnnouncement, stored.EditPermissionSettings, stored.BanUnban);

        var admin = membershipType is MembershipTypeOwner or MembershipTypeCoOwner;
        var moderator = admin || membershipType == MembershipTypeModerator;
        return new RolePermissions(admin, moderator, moderator, moderator, admin, moderator);
    }

    /// <summary>The player's MembershipType on this club. The creator is always
    /// the owner, even on an old club with no row for them.</summary>
    public async Task<int> MembershipTypeAsync(ClubEntity club, long playerId)
    {
        if (club.CreatorPlayerId == playerId) return MembershipTypeOwner;
        var perms = await db.ClubMemberships.AsNoTracking()
            .Where(m => m.ClubId == club.Id && m.PlayerId == playerId)
            .Select(m => (int?)m.Permissions)
            .FirstOrDefaultAsync();
        return perms is int p ? MembershipTypeFromPerms(p) : MembershipTypeNotMember;
    }

    /// <summary>Whether the player's role on this club has a permission. Invited,
    /// requested and banned players have none.</summary>
    public async Task<bool> CanAsync(ClubEntity club, long playerId, Func<RolePermissions, bool> permission)
    {
        var type = await MembershipTypeAsync(club, playerId);
        // A creator club only carries announcements.
        if (club.ClubType == ClubEntity.TypeCreator)
            return type == MembershipTypeOwner && permission(new RolePermissions { PostAnnouncement = true });
        if (type == MembershipTypeOwner) return true;
        return type >= MembershipTypeMember && permission(await RolePermissionsAsync(club.Id, type));
    }

    public enum JoinOutcome { Joined, Requested, Banned, InviteOnly, InviterCannotInvite, LevelTooLow, NoJuniors }

    /// <summary>
    /// The one way into a club for a player acting for themself: "request to
    /// join" and joining with a scanned club code
    /// (<paramref name="inviterId"/> is the player the code came from).
    ///
    /// An inviter only helps when their own role may approve members, which is
    /// the rule behind the client's message "This club is private and the sender
    /// doesn't have permissions to invite you.". The id comes from the code the
    /// joining player holds, so it cannot be proved; codes are readable by
    /// design.
    /// </summary>
    public async Task<JoinOutcome> JoinAsync(ClubEntity club, long playerId, long? inviterId = null)
    {
        var row = await MembershipForAsync(club.Id, playerId);
        if (club.CreatorPlayerId == playerId) return JoinOutcome.Joined;
        if (club.ClubType == ClubEntity.TypeCreator) return JoinOutcome.InviteOnly;
        if (row is not null)
        {
            if ((row.Permissions & PermsBanned) != 0) return JoinOutcome.Banned;
            if ((row.Permissions & PermsPending) == 0) return JoinOutcome.Joined;
            if (IsInvite(row.Permissions))
            {
                await ActivateAsync(row);
                return JoinOutcome.Joined;
            }
        }

        var player = await db.Players.AsNoTracking()
            .Where(p => p.Id == playerId)
            .Select(p => new { p.Level, p.IsJunior })
            .FirstOrDefaultAsync();
        if (player is null || player.Level < club.MinLevel) return JoinOutcome.LevelTooLow;
        if (player.IsJunior && !club.AllowJuniors) return JoinOutcome.NoJuniors;

        // Joinability (enum FEHIHCMDOLN): Open = 0, InviteOnly = 1, AskToJoin = 2.
        var vouched = inviterId is long inviter && inviter != playerId
            && await CanAsync(club, inviter, p => p.ApproveMember);
        if (club.Joinability == 0 || vouched)
        {
            row ??= Track(new ClubMembershipEntity { ClubId = club.Id, PlayerId = playerId });
            row.InvitedByPlayerId = vouched ? inviterId : null;
            await ActivateAsync(row);
            return JoinOutcome.Joined;
        }
        if (club.Joinability != 2)
            return inviterId is null ? JoinOutcome.InviteOnly : JoinOutcome.InviterCannotInvite;

        if (row is null)
        {
            Track(new ClubMembershipEntity
            {
                ClubId = club.Id, PlayerId = playerId, Permissions = PermsPending,
            });
            await db.SaveChangesAsync();
            await MembershipChangedAsync(club.Id, playerId, MembershipTypeRequested);
        }
        return JoinOutcome.Requested;
    }

    /// <summary>Invite a player at a role. Returns false when there is nothing
    /// to send: they are unknown, banned, already a member, or already hold this
    /// invite. A join request becomes an invite they can accept.</summary>
    public async Task<bool> InviteAsync(ClubEntity club, long inviterId, long targetId, int membershipType)
    {
        if (targetId == club.CreatorPlayerId || club.ClubType == ClubEntity.TypeCreator || !await db.Players.AnyAsync(p => p.Id == targetId)) return false;
        var perms = PermsPending | PermsInvited | PermsFromMembershipType(membershipType);
        var row = await MembershipForAsync(club.Id, targetId);
        if (row is not null && ((row.Permissions & NotAMember) != PermsPending || row.Permissions == perms))
            return false;
        row ??= Track(new ClubMembershipEntity { ClubId = club.Id, PlayerId = targetId });
        row.Permissions = perms;
        row.InvitedByPlayerId = inviterId;
        row.JoinedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await MembershipChangedAsync(club.Id, targetId, MembershipTypeInvited);
        return true;
    }

    /// <summary>Turn the player's invite or join request (whichever
    /// <paramref name="kind"/> matches) into a membership. False when there is
    /// none.</summary>
    public async Task<bool> AcceptPendingAsync(long clubId, long playerId, Func<int, bool> kind)
    {
        var row = await MembershipForAsync(clubId, playerId);
        if (row is null || !kind(row.Permissions)) return false;
        await ActivateAsync(row);
        return true;
    }

    /// <summary>Remove the player's row when <paramref name="kind"/> matches it,
    /// and only then: answering an invite must not drop a ban, and denying a
    /// request must not drop a member.</summary>
    public async Task<bool> RemoveRowAsync(long clubId, long playerId, Func<int, bool> kind)
    {
        var row = await MembershipForAsync(clubId, playerId);
        if (row is null || !kind(row.Permissions)) return false;
        db.ClubMemberships.Remove(row);
        await db.SaveChangesAsync();
        await MarkInviteMessagesReadAsync(clubId, playerId);
        await MembershipChangedAsync(clubId, playerId, MembershipTypeNotMember);
        return true;
    }

    public async Task BanAsync(long clubId, long playerId)
    {
        var row = await MembershipForAsync(clubId, playerId)
            ?? Track(new ClubMembershipEntity { ClubId = clubId, PlayerId = playerId });
        row.Permissions = PermsBanned;
        await db.SaveChangesAsync();
        await MarkInviteMessagesReadAsync(clubId, playerId);
        await MembershipChangedAsync(clubId, playerId, MembershipTypeBanned);
    }

    /// <summary>Change the role of an existing member. False when the player is
    /// not one.</summary>
    public async Task<bool> ChangeRoleAsync(long clubId, long playerId, int membershipType)
    {
        var row = await MembershipForAsync(clubId, playerId);
        if (row is null || (row.Permissions & NotAMember) != 0) return false;
        row.Permissions = PermsFromMembershipType(membershipType);
        await db.SaveChangesAsync();
        await MembershipChangedAsync(clubId, playerId, MembershipTypeFromPerms(row.Permissions));
        return true;
    }

    private ClubMembershipEntity Track(ClubMembershipEntity row)
    {
        db.ClubMemberships.Add(row);
        return row;
    }

    private async Task ActivateAsync(ClubMembershipEntity row)
    {
        // An invite carries the offered role in the role bits; a request
        // carries none, which is a plain member.
        row.Permissions &= RoleBits;
        row.JoinedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await MarkInviteMessagesReadAsync(row.ClubId, row.PlayerId);
        await MembershipChangedAsync(row.ClubId, row.PlayerId, MembershipTypeFromPerms(row.Permissions));
    }

    /// <summary>Once an invite is answered or withdrawn, its message must stop
    /// offering Accept and Decline.</summary>
    private async Task MarkInviteMessagesReadAsync(long clubId, long playerId)
    {
        var data = clubId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var stale = await db.Messages
            .Where(m => m.RecipientPlayerId == playerId && m.ReadAt == null && m.Body == data
                        && m.Type >= SystemNotificationService.MessageType.ClubMemberInvited
                        && m.Type <= SystemNotificationService.MessageType.ClubCoOwnerInvited)
            .ToListAsync();
        if (stale.Count == 0) return;
        foreach (var m in stale) m.ReadAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    /// <summary>List the announcements for a single club in newest-first
    /// order. Drives <c>announcements/club/{cid}</c> when the watch
    /// renders the club's full announcement feed (not just the unread
    /// rollup the home tab uses).</summary>
    public Task<List<ClubAnnouncementEntity>> AnnouncementsForClubAsync(long clubId, int take = 50) =>
        db.ClubAnnouncements
            .Where(a => a.ClubId == clubId)
            .OrderByDescending(a => a.CreatedAt)
            .Take(take)
            .ToListAsync();

    /// <summary>Single announcement lookup by (clubId, announcementId).
    /// Returns null when either id is unknown so the controller can
    /// 404 cleanly.</summary>
    public Task<ClubAnnouncementEntity?> AnnouncementAsync(long clubId, long announcementId) =>
        db.ClubAnnouncements.FirstOrDefaultAsync(a => a.Id == announcementId && a.ClubId == clubId);

    private async Task<bool> CanPostAsync(long clubId, long callerId) =>
        await GetByIdAsync(clubId) is { } club && await CanAsync(club, callerId, p => p.PostAnnouncement);

    /// <summary>Create a club announcement. Returns the new row's id, or null
    /// when the caller may not manage the club.</summary>
    public async Task<long?> CreateAnnouncementAsync(
        long clubId, long callerId, string title, string body, string imageName, string meta = "")
    {
        if (!await CanPostAsync(clubId, callerId)) return null;
        var row = new ClubAnnouncementEntity
        {
            ClubId = clubId,
            AuthorPlayerId = callerId,
            Title = Truncate(title, 200),
            Body = Truncate(body, 4000),
            ImageName = Truncate(imageName, 256),
            // Half of a JSON text is no use to anyone.
            Meta = meta.Length <= ClubAnnouncementEntity.MetaMax ? meta : string.Empty,
        };
        db.ClubAnnouncements.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    /// <summary>Edit an existing announcement in place. Null arguments leave
    /// the corresponding field untouched. Returns false when the caller may
    /// not manage the club or the row is unknown.</summary>
    public async Task<bool> UpdateAnnouncementAsync(
        long clubId, long announcementId, long callerId,
        string? title, string? body, string? imageName)
    {
        if (!await CanPostAsync(clubId, callerId)) return false;
        var row = await db.ClubAnnouncements
            .FirstOrDefaultAsync(a => a.Id == announcementId && a.ClubId == clubId);
        if (row is null) return false;
        if (title is not null) row.Title = Truncate(title, 200);
        if (body is not null) row.Body = Truncate(body, 4000);
        if (imageName is not null) row.ImageName = Truncate(imageName, 256);
        row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return true;
    }

    private static string Truncate(string? value, int max)
    {
        value = (value ?? string.Empty).Trim();
        return value.Length <= max ? value : value[..max];
    }

    /// <summary>Delete an announcement after verifying the caller can
    /// manage the club. Idempotent: missing row → no-op.</summary>
    public async Task<bool> DeleteAnnouncementAsync(long clubId, long announcementId, long callerId)
    {
        if (!await CanPostAsync(clubId, callerId)) return false;
        var row = await db.ClubAnnouncements
            .FirstOrDefaultAsync(a => a.Id == announcementId && a.ClubId == clubId);
        if (row is null) return true; // idempotent — caller treats as success
        db.ClubAnnouncements.Remove(row);
        await db.SaveChangesAsync();
        return true;
    }

    /// <summary>
    /// Idempotent seed of the default category tags. Inserts the
    /// canonical Sports / Creative / Roleplay / Hangout / Education
    /// tags on first launch; re-running on a populated table bails
    /// without touching existing rows so admin edits are never
    /// clobbered.
    /// </summary>
    public async Task SeedDefaultsAsync()
    {
        if (await db.ClubCategoryTags.AnyAsync()) return;

        var defaults = new (string Name, int Order)[]
        {
            ("Sports", 0),
            ("Creative", 1),
            ("Roleplay", 2),
            ("Hangout", 3),
            ("Education", 4),
        };
        foreach (var (name, order) in defaults)
        {
            db.ClubCategoryTags.Add(new ClubCategoryTagEntity
            {
                Name = name,
                OrderIndex = order,
                Active = true,
            });
        }
        await db.SaveChangesAsync();
    }
}
