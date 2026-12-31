// What the other player's page needs from the game. The stand-in has its own.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

internal enum OldProfileFriend { None, Asked, AsksMe, Friends }

/// <summary>What can be done to the player; each is one call in the game.</summary>
internal enum OldProfileAct
{
    Ignore, Unignore, Mute, Unmute, AddFriend, RemoveFriend, Favorite, Unfavorite, PartyUp, Invite, GoTo,
    Subscribe, Unsubscribe, Support, Unsupport, Ban, Unban,
}

/// <summary>Pages of the game itself that this one leads to.</summary>
internal enum OldProfilePage { Report, Chat, Cheer, Gift, PlatformAccount }

internal enum OldProfileList
{
    Rooms, Showcase, CreatedRooms, CoOwnedRooms, Inventions, Clothing, Photos, Clubs, Announcements,
    RecentRooms, Memberships, Events, Outfit, Wishlist,
}

internal enum OldProfileSort { Newest, MostCheers, Oldest }

internal sealed record OldProfilePerson(long Id, string Name, string Username, string? Picture);

/// <summary>One of the player's things. <paramref name="Number"/> is cheers
/// for a room, a photo and an invention, and members for a club.
/// <paramref name="Badge"/>: "Now", "Today" or empty.</summary>
internal sealed record OldProfileThing(string Id, string Name, string By, string? Picture, int Number = 0, int? Price = null,
    DateTime? When = null, string Badge = "");

/// <summary>Clothing they wear or wish for. The game has no pictures of it,
/// only 3D models. <paramref name="Price"/> is null if it can't be bought.</summary>
internal sealed record OldProfileItem(string Id, string Name, int Stars, int? Price, int PercentOff = 0, bool Owned = false, bool Trying = false);

internal sealed class OldProfilePlayer
{
    public string Name = "", Username = "", Pronouns = "", Presence = "", Platform = "", PlatformName = "", Pride = "";
    /// <summary>Why I can't go to them or invite them, if the game has a reason.</summary>
    public string WhyNot = "";
    public string? Picture, Banner;
    public int Level, Subscribers;
    /// <summary>How far to the next level, from 0 to 1.</summary>
    public float Progress;
    public bool Influencer, Coach, IsMe;
    /// <summary>An account under 13, theirs or mine: no chat, bio or portfolio.</summary>
    public bool Restricted;
    public bool OtherVersion, InMyRoom, InMyParty, CanGoTo, CanInvite;
    public bool Ignored, IgnoresMe, Muted, Favorite, Subscribed, Supported;
    public bool MayRoomBan, RoomBanned, MayReport = true;
    /// <summary>Their recent rooms, clubs and events may be seen.</summary>
    public bool RecentVisible;
    /// <summary>My account may not see what players made.</summary>
    public bool CreationsHidden;
    public bool PlatformLeads;
    public OldProfileFriend Friend;
    /// <summary>The club of their subscribers, if it may be opened.</summary>
    public long? CreatorClub;
    public OldProfilePerson? Supports;
    /// <summary>The cheer badges they earned, by name.</summary>
    public IReadOnlyList<string> CheerBadges = Array.Empty<string>();
}

/// <summary>Lists and texts are null while loading; asking again costs
/// nothing.</summary>
internal interface IOldProfileData
{
    OldProfilePlayer? Player(long id);
    /// <summary>Why the player can't be shown, or null.</summary>
    string? Problem(long id);
    void Retry(long id);

    string? Bio(long id);
    IReadOnlyList<OldProfilePerson>? MutualFriends(long id);
    IReadOnlyList<OldProfileItem>? Outfit(long id);
    IReadOnlyList<OldProfileItem>? Wishlist(long id);
    IReadOnlyList<OldProfileThing>? Things(long id, OldProfileList list, string search, OldProfileSort sort);
    int? Count(long id, OldProfileList list);
    /// <summary>That list won't come, unless everything is asked for again
    /// with Retry.</summary>
    bool Failed(long id, OldProfileList list);

    /// <summary>What to ask before supporting them.</summary>
    string SupportQuestion(long id);
    /// <summary>Tells the problem, null when it's done, or the game's own
    /// words for it. May tell more than once.</summary>
    void Do(long id, OldProfileAct act, Action<string?> done);
    void TryOn(long id, OldProfileItem item, Action<string?> done);
    void Open(long id, OldProfilePage page, Action<string?> done);

    /// <summary>The page isn't on show any more; let go of the player.</summary>
    void Close();
}
