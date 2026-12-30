// What the People, Notifications, More and Report pages show and do. The
// pages know nothing about the game: whoever makes them hands them these.
//
// A list is null while it loads. An action tells how it went when it's done:
// null if it worked, otherwise what went wrong, ready to be shown.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

// ── People ──

internal enum OldPeopleList { Friends, Favorites, Party, InRoom, Recent, BlockingMe, Found, Requests }

internal enum OldPeopleSort { Online, Friends, Name, NameBackwards, Level, Newest, Oldest }

internal enum OldPeopleFriend { None, Asked, AsksMe, Friends }

internal enum OldPeopleAct { AddFriend, Decline, GoTo, PartyUp, Favorite, Unfavorite, Mute, Unmute, Ignore, Unignore }

internal enum OldPeopleFrom { HereNow, FriendsOnline, Chats }

/// <summary>Pages of the game's own that still work as they were.</summary>
internal enum OldPeoplePage { ImportFriends, BlockList }

internal sealed class OldPeoplePerson
{
    public long Id;
    public string Name = "", Username = "";
    public string? Picture;
    public int Level;
    /// <summary>Where they are, in the game's words: "^RecCenter", "Offline".</summary>
    public string Presence = "";
    /// <summary>What a friend request says about friends in common, if any.</summary>
    public string Mutual = "";
    public bool Online, InMyRoom, InMyParty, Favorite, Muted, Ignored, BlocksMe;
    public OldPeopleFriend Friend;
    public bool CanGoTo;
    /// <summary>Why I can't go to them now.</summary>
    public string WhyNot = "";
}

/// <summary>Who can be invited to the party: a player, or everyone in a chat.</summary>
internal sealed record OldPeoplePick(string Key, string Name, string Detail, string? Picture);

/// <summary>A friend on Steam or the like who isn't in Rec Room yet.</summary>
internal sealed record OldPeopleOutsider(string Key, string Name, string? Picture, bool Invited);

internal interface IOldPeopleData
{
    /// <summary>Under 13: no chat, no subscriptions.</summary>
    bool Junior { get; }
    bool Moderator { get; }
    int WaitingRequests { get; }

    IReadOnlyList<OldPeoplePerson>? People(OldPeopleList list, OldPeopleSort sort, string search);
    /// <summary>Why a list couldn't be loaded.</summary>
    string? Problem(OldPeopleList list);
    void Refresh(OldPeopleList list);
    /// <summary>All about one of them; the lists only know their names. Ask
    /// for those on show.</summary>
    OldPeoplePerson? Person(long id);
    void Do(long id, OldPeopleAct act, Action<string?> done);
    /// <summary>Opens the game's own page for it.</summary>
    void Report(long id, Action<string?> done);

    bool InParty { get; }
    IReadOnlyList<OldPeoplePick>? ForParty(OldPeopleFrom from, OldPeopleSort sort, string search);
    void InviteToParty(IReadOnlyCollection<string> keys, Action<string?> done);
    void LeaveParty(Action<string?> done);

    /// <summary>"Steam", "Meta" and so on.</summary>
    string Platform { get; }
    /// <summary>The link that makes whoever uses it a friend; null while it's being made.</summary>
    string? InviteLink { get; }
    bool CanCopy { get; }
    bool CanShare { get; }
    void CopyLink(Action<string?> done);
    void ShareLink(Action<string?> done);
    IReadOnlyList<OldPeopleOutsider>? Outsiders(string search);
    void InviteOutsider(string key, Action<string?> done);

    void Open(OldPeoplePage page);

    /// <summary>The page isn't on show any more.</summary>
    void Close();
}

// ── The page behind "More" on the home page ──

internal interface IOldHomeData
{
    string Name { get; }
    string Username { get; }
    string? Picture { get; }
    bool Junior { get; }
    int FriendRequests { get; }
    int Notifications { get; }
    int Chats { get; }
    /// <summary>How many friends are online; null while that isn't known.</summary>
    int? FriendsOnline { get; }
    /// <summary>How many are in my party with me, or 0.</summary>
    int PartySize { get; }
    bool CanSwitchAccount { get; }
    bool CanQuit { get; }
    void SwitchAccount();
    void Quit();
    void Close();
}

// ── Notifications ──

internal enum OldNotificationsGroup { Official, Activities, ClubInvites, EventInvites, Friends }

internal sealed class OldNotification
{
    public string Id = "", Title = "", Body = "";
    public string? Picture;
    public DateTime At;
    public bool Unread;
    /// <summary>What the game calls its two actions, or nothing.</summary>
    public string Act = "", Second = "";
    /// <summary>Why the first can't be done now, such as "Max Capacity".</summary>
    public string CantAct = "";
    /// <summary>What pressing its picture leads to: "Open profile"; or nothing.</summary>
    public string Leads = "";
    /// <summary>Some stay whatever one does.</summary>
    public bool Stays;
    /// <summary>An announcement's bigger picture.</summary>
    public string? Banner;
}

internal interface IOldNotificationsData
{
    bool Junior { get; }
    int UnreadChats { get; }
    int Unread(OldNotificationsGroup group);
    IReadOnlyList<OldNotification>? List(OldNotificationsGroup group);
    string? Problem(OldNotificationsGroup group);
    void Refresh(OldNotificationsGroup group);
    /// <summary>The orders this list knows, in the game's words.</summary>
    IReadOnlyList<string> Sorts(OldNotificationsGroup group);
    int Sort { get; set; }
    void Act(IReadOnlyCollection<string> ids, bool second, Action<string?> done);
    void Dismiss(IReadOnlyCollection<string> ids, Action<string?> done);
    /// <summary>How many Clear All deletes.</summary>
    int Clearable { get; }
    void ClearAll(Action<string?> done);
    /// <summary>Opens what a notification is about.</summary>
    void Follow(string id);
    /// <summary>The page is left; what was on it counts as read.</summary>
    void Close();
}

// ── Reports, and what moderators did about me ──

internal sealed record OldReportReason(string Key, string Name);

/// <summary>What is being reported.</summary>
internal sealed record OldReportThing(string Name, string? Picture, bool Mine = false);

internal interface IOldReportData
{
    /// <summary>Opens the game's own page, which still works, for a player,
    /// room or event. Tells what is wrong, or null once it's open.</summary>
    void OpenGames(string kind, string id, Action<string?> done);

    OldReportThing? Thing(string kind, string id);
    /// <summary>Why it couldn't be loaded.</summary>
    string? Problem { get; }
    IReadOnlyList<OldReportReason> Reasons(string kind);
    /// <summary>Ready-made details for a reason.</summary>
    IReadOnlyList<string> Details(string kind, string reason);
    void Send(string kind, string id, string reason, string details, Action<string?> done);

    /// <summary>The warning I got and haven't confirmed yet.</summary>
    string? Warning { get; }
    void Acknowledge(Action<string?> done);
    string BanTitle { get; }
    string? Ban { get; }

    void Close();
}
