// What the clubs menu needs from the game. A list or a club is null while it
// loads. An action tells what went wrong in words for the player, null when
// it worked, or "" when the player changed their mind in a dialog of the
// game's. Always answer an action, also when it timed out: the next one waits
// for it.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

/// <summary>What someone is in a club, with the game's own numbers: a higher
/// one can do things to a lower one.</summary>
internal enum OldClubsRank { Banned = -1, None = 0, Asked = 1, Invited = 2, Denied = 3, Member = 10, Moderator = 20, CoOwner = 30, Creator = 100 }

[Flags]
internal enum OldClubsMay { Nothing = 0, EditDetails = 1, SetPermissions = 2, Invite = 4, Ban = 8, Announce = 16, CreateEvents = 32, Everything = 63 }

internal enum OldClubsJoining { Anyone, InviteOnly, Ask }
internal enum OldClubsSort { Members, Newest, Oldest }
internal enum OldClubsNewsSort { Newest, Oldest, TitleUp, TitleDown }
internal enum OldClubsPeopleSort { Default, Newest, Oldest, NameUp, NameDown }
/// <summary>What an announcement leads to, with the game's own numbers.</summary>
internal enum OldClubsLink { None, Room, Invention, Event, Club, Player, Code, Photo }
/// <summary>Where to look for people to invite or ban.</summary>
internal enum OldClubsFrom { Search, Friends, Recent, Nearby, Blocked }

/// <summary>A list, or what is there of it.</summary>
/// <param name="Problem">Why it couldn't be loaded; the items don't count then.</param>
internal sealed record OldClubsList<T>(IReadOnlyList<T> Items, bool HasMore = false, string? Problem = null)
{
    public Action More { get; init; } = () => { };
    public Action Again { get; init; } = () => { };
}

/// <param name="News">It has announcements the player hasn't read.</param>
/// <param name="Home">The player spawns in its clubhouse.</param>
/// <param name="Official">Made by Rec Room.</param>
internal sealed record OldClubsCard(long Id, string Name, string? Picture, int Members, OldClubsRank Me, bool News = false, bool Home = false, bool Official = false);

/// <param name="Name">The display name.</param>
/// <param name="User">The username, without the @.</param>
/// <param name="Since">When they joined, asked or were banned, such as "3/4/2023".</param>
internal sealed record OldClubsPerson(long Id, string Name, string User, string? Picture, OldClubsRank Rank, string Since = "");

/// <summary>Something to pick: a room, an event, a player, a photo.</summary>
internal sealed record OldClubsThing(string Id, string Name, string? Picture, string Detail = "");

/// <param name="MayRemove">Whoever made it, and everyone with a higher rank.</param>
internal sealed record OldClubsEvent(string Id, string Name, string? Picture, string By, string When, string Club, bool MayRemove = false);

internal sealed record OldClubsNews(long Id, string Title, string Body, string? Picture, string By, long Writer, string When)
{
    public bool Unread { get; init; }
    public OldClubsLink Link { get; init; }
    public string Target { get; init; } = "";
    public string TargetName { get; init; } = "";
    /// <summary>For a photo to cheer.</summary>
    public bool Cheered { get; init; }
    public bool MayEdit { get; init; }
    public bool MayDelete { get; init; }
}

internal sealed record OldClub
{
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string? Picture { get; init; }
    /// <summary>Always three places; null where there is no photo.</summary>
    public IReadOnlyList<string?> Photos { get; init; } = new string?[3];
    public string Category { get; init; } = "";
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
    public int Members { get; init; }
    public bool Public { get; init; }
    public OldClubsJoining Joining { get; init; }
    public int MinLevel { get; init; }
    public bool Official { get; init; }
    /// <summary>The club behind a creator's portfolio: one subscribes to it
    /// in place of joining.</summary>
    public bool ForCreator { get; init; }

    public OldClubsRank Me { get; init; }
    /// <summary>What the player may do in it.</summary>
    public OldClubsMay May { get; init; }
    /// <summary>What each rank may do.</summary>
    public IReadOnlyDictionary<OldClubsRank, OldClubsMay> Permissions { get; init; } = new Dictionary<OldClubsRank, OldClubsMay>();

    /// <summary>The room members meet in, or null.</summary>
    public OldClubsThing? Clubhouse { get; init; }
    /// <summary>The player spawns in the clubhouse.</summary>
    public bool Home { get; init; }
    public bool Chat { get; init; }
    public int Unread { get; init; }
    public bool MayShare { get; init; } = true;
    public bool MayReport { get; init; } = true;

    /// <summary>The creator, then co-owners and moderators.</summary>
    public IReadOnlyList<OldClubsPerson> Leaders { get; init; } = Array.Empty<OldClubsPerson>();
    public IReadOnlyList<OldClubsPerson> NewMembers { get; init; } = Array.Empty<OldClubsPerson>();
}

/// <param name="Most">How many one can create.</param>
internal sealed record OldClubsLimit(int Created, int Most);

internal interface IOldClubsData
{
    /// <summary>The menu isn't on show any more. It may come back.</summary>
    void Close();

    // ── Finding clubs ──

    IReadOnlyList<string>? Categories();
    /// <param name="category">One of them, or "" for all.</param>
    OldClubsList<OldClubsCard>? Search(string words, string category, OldClubsSort sort);
    /// <summary>The player's clubs, with those they are invited to and those
    /// they asked to join.</summary>
    OldClubsList<OldClubsCard>? Mine();
    /// <summary>The clubs the player created.</summary>
    OldClubsList<OldClubsCard>? Created(string words, OldClubsSort sort);
    /// <summary>What's coming up in all of the player's clubs.</summary>
    OldClubsList<OldClubsEvent>? Upcoming();

    // ── A club ──

    OldClub? Club(long id);
    /// <summary>Why there is no club to show, or null.</summary>
    string? Problem(long id);
    void Reload(long id);

    /// <summary>Joins, asks to join, or accepts an invite, whichever fits.</summary>
    void Join(long id, Action<string?> done);
    void Decline(long id, Action<string?> done);
    void Leave(long id, Action<string?> done);
    void Visit(long id, Action<string?> done);
    void Share(long id, Action<string?> done);
    void SetHome(long id, bool on, Action<string?> done);

    // ── Its people ──

    /// <param name="rank">Only these, or None for everyone.</param>
    OldClubsList<OldClubsPerson>? Members(long id, string words, OldClubsRank rank, OldClubsPeopleSort sort);
    OldClubsList<OldClubsPerson>? Requests(long id, string words, OldClubsPeopleSort sort);
    OldClubsList<OldClubsPerson>? Bans(long id, string words, OldClubsPeopleSort sort);
    /// <summary>Players to invite or ban.</summary>
    OldClubsList<OldClubsPerson>? Players(long id, OldClubsFrom from, string words);
    /// <summary>What a player is in a club; null while loading. Only for those
    /// on show: each is a request of its own.</summary>
    OldClubsRank? RankOf(long id, long player);

    void Invite(long id, long player, Action<string?> done);
    void InviteFriends(long id, Action<string?> done);
    void InviteNearby(long id, Action<string?> done);
    void Answer(long id, long player, bool accept, Action<string?> done);
    void AnswerAll(long id, bool accept, Action<string?> done);
    /// <summary>A co-owner is asked first; every other rank counts at once.</summary>
    void SetRank(long id, long player, OldClubsRank rank, Action<string?> done);
    void Remove(long id, long player, Action<string?> done);
    void SetBanned(long id, long player, bool on, Action<string?> done);

    // ── Announcements and events ──

    OldClubsList<OldClubsNews>? News(long id, string words, OldClubsNewsSort sort);
    OldClubsNews? Announcement(long id, long news);
    void MarkRead(long id, long news);
    /// <summary>Id 0 for a new one.</summary>
    void Publish(long id, OldClubsNews news, Action<string?> done);
    void Delete(long id, long news, Action<string?> done);
    void CheerPhoto(string photo, Action<string?> done);
    /// <summary>What an announcement can lead to.</summary>
    OldClubsList<OldClubsThing>? Things(OldClubsLink link, string words);
    /// <summary>The player's own photos, newest first.</summary>
    OldClubsList<OldClubsThing>? Photos();
    OldClubsList<OldClubsEvent>? Events(long id, string words);
    void RemoveEvent(long id, string happening, Action<string?> done);

    // ── Settings ──

    void SetName(long id, string name, Action<string?> done);
    void SetDescription(long id, string text, Action<string?> done);
    void SetCategory(long id, string category, Action<string?> done);
    void SetTags(long id, IReadOnlyList<string> tags, Action<string?> done);
    /// <param name="place">0 for the club's picture, 1 to 3 for its photos.</param>
    void ChangePicture(long id, int place, string photo, Action<string?> done);
    void ClearPicture(long id, int place, Action<string?> done);
    /// <summary>A private club becomes invite only with it.</summary>
    void SetPublic(long id, bool on, Action<string?> done);
    void SetJoining(long id, OldClubsJoining who, Action<string?> done);
    void SetMinLevel(long id, int level, Action<string?> done);
    void SetChat(long id, bool on, Action<string?> done);
    void SetPermissions(long id, OldClubsRank rank, OldClubsMay may, Action<string?> done);
    /// <summary>The creator's rooms.</summary>
    OldClubsList<OldClubsThing>? Clubhouses(long id, string words);
    void SetClubhouse(long id, string? room, Action<string?> done);
    void DeleteClub(long id, Action<string?> done);
    /// <summary>Opens the web page with all the rules.</summary>
    void ShowRules();

    // ── Creating ──

    OldClubsLimit? Limit();
    void Create(string name, string description, string category, Action<long, string?> done);
}
