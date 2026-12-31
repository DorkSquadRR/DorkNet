// What the events menu needs to know, and what it can ask for. The game's side
// answers; the menu never waits for it.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

internal enum OldEventsAnswer { None, Going, Interested, No, Invited }

/// <summary>In the order of the old slider.</summary>
internal enum OldEventsAccess { Public, Unlisted, Private }

/// <summary>Who may speak to all instances of an event, or ask to. For asking,
/// Fewest means nobody; for speaking it is the organizer.</summary>
internal enum OldEventsSpeakers { Fewest, RoomHosts, Everyone }

/// <summary>Mine is what I made or answered and isn't over yet; Created and
/// Past are parts of all my events, MyClubs is what my clubs hold.</summary>
internal enum OldEventsList { Live, Upcoming, Popular, Mine, Created, MyClubs, Past, Search, Room, Club }

/// <summary>Which events to list. <paramref name="About"/>: the words looked
/// for, or the id of the room or club. <paramref name="Tags"/>: with a space
/// between them.</summary>
internal sealed record OldEventsAsk(OldEventsList List, string About = "", string Tags = "", bool FarAhead = false);

internal sealed record OldEventsPerson(string Id, string Name, string? Picture);
internal sealed record OldEventsClub(string Id, string Name);
internal sealed record OldEventsRoom(string Id, string Name, string? Picture, string Creator);
internal sealed record OldEventsSubroom(string Id, string Name, int Capacity);
internal sealed record OldEventsGuest(string Id, string Name, string? Picture, OldEventsAnswer Answer, bool IsFriend);

/// <summary>A running copy of the event's room.</summary>
internal sealed record OldEventsInstance(string Id, string Name, int Players, int Capacity, TimeSpan Age, bool IsPrivate, bool IsHere);

internal sealed record OldEvent
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string? Picture { get; init; }
    /// <summary>Without the #; the main one first.</summary>
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
    /// <summary>In the player's own time zone, like the data's Clock.</summary>
    public DateTime Start { get; init; }
    public DateTime End { get; init; }
    public OldEventsRoom Room { get; init; } = new("", "", null, "");
    public string Subroom { get; init; } = "";
    public OldEventsClub? Club { get; init; }
    public OldEventsPerson Organizer { get; init; } = new("", "", null);
    public OldEventsAccess Access { get; init; }

    public int Going { get; init; }
    public int Interested { get; init; }
    /// <summary>How many are in it and fit in it; null when that isn't known.</summary>
    public int? Inside { get; init; }
    public int? Capacity { get; init; }
    /// <summary>My friends who are going, as many as are known.</summary>
    public IReadOnlyList<string> Friends { get; init; } = Array.Empty<string>();

    public OldEventsAnswer Answer { get; init; }
    /// <summary>Who invited me, while I haven't answered; empty if the game
    /// doesn't say.</summary>
    public string InvitedBy { get; init; } = "";
    public bool IsMine { get; init; }
    public bool IsHere { get; init; }

    public bool MayGo { get; init; }
    public bool MayGoPrivately { get; init; }
    public bool MayInvite { get; init; }
    /// <summary>Everything but tags, which stay open to the organizer.</summary>
    public bool MayEdit { get; init; }
    /// <summary>There can be more than one instance of it to pick from.</summary>
    public bool HasInstances { get; init; }

    public bool Overflow { get; init; }
    public bool RoomChat { get; init; }
    public OldEventsSpeakers Speak { get; init; }
    public OldEventsSpeakers AskToSpeak { get; init; }
}

/// <summary>An event that isn't made yet.</summary>
internal sealed class OldEventsDraft
{
    public string Name = "", Description = "";
    public List<string> Tags = new();
    public OldEventsRoom? Room;
    public OldEventsSubroom? Subroom;
    public DateTime Start, End;
    public OldEventsAccess Access;
    public OldEventsClub? Club;
    public bool Overflow, RoomChat;
    public OldEventsSpeakers Speak, AskToSpeak;
}

/// <summary>Lists are null while they load; then <see cref="Problem"/> tells
/// why if they never came. What an action reports is the problem in plain
/// words, or null when it worked.</summary>
internal interface IOldEventsData
{
    /// <summary>The time, in the player's own time zone.</summary>
    DateTime Clock { get; }
    /// <summary>With an @; whose rooms are offered first.</summary>
    string MyName { get; }
    /// <summary>Junior accounts have no search and no filters.</summary>
    bool MaySearch { get; }
    /// <summary>Why this player can't make events; empty when they can.</summary>
    string WhyNotCreate { get; }
    /// <summary>Whether this account may open an event to more than one instance.</summary>
    bool MayOverflow { get; }

    IReadOnlyList<OldEvent>? Events(OldEventsAsk ask);
    bool HasMore(OldEventsAsk ask);
    void More(OldEventsAsk ask);
    /// <summary>What went wrong, or null. Asked is the OldEventsAsk of a list,
    /// or "event:id", "guests:id", "instances:id", "rooms:words",
    /// "subrooms:room id" or "clubs".</summary>
    string? Problem(object asked);
    void Reload(object asked);

    /// <summary>Tags to filter a list by, and the popular ones for one's own
    /// events, one of which has to be the main tag.</summary>
    IReadOnlyList<string>? Filters();
    IReadOnlyList<string>? PopularTags();

    OldEvent? Event(string id);
    IReadOnlyList<OldEventsGuest>? Guests(string id);
    IReadOnlyList<OldEventsInstance>? Instances(string id);

    /// <summary>Rooms to hold an event in; words are "@creator" or a name.</summary>
    IReadOnlyList<OldEventsRoom>? Rooms(string words);
    bool HasMoreRooms(string words);
    void MoreRooms(string words);
    OldEventsRoom? Room(string id);
    IReadOnlyList<OldEventsSubroom>? Subrooms(string room);
    /// <summary>Clubs I may hold events for.</summary>
    IReadOnlyList<OldEventsClub>? Clubs();
    OldEventsClub? Club(string id);

    void GoTo(string id, bool privately, Action<string?> done);
    void Join(string id, string instance, Action<string?> done);
    /// <summary>Nobody new gets in after that; there is no way back.</summary>
    void MakePrivate(string id, string instance, Action<string?> done);
    void Reply(string id, OldEventsAnswer answer, Action<string?> done);
    void Share(string id, Action<string?> done);
    /// <summary>The game's own dialog to pick friends and clubs.</summary>
    void Invite(string id, Action<string?> done);
    void Report(string id, Action<string?> done);

    /// <summary>The picture the new event will have.</summary>
    string? DraftPicture { get; set; }
    /// <summary>Hands the player the camera, which closes the watch for as
    /// long; an empty id is the new event.</summary>
    void ChangePicture(string id, Action<string?> done);
    /// <summary>Reports a problem, or the id of the new event.</summary>
    void Create(OldEventsDraft draft, Action<string?, string> done);
    void SetName(string id, string name, Action<string?> done);
    void SetDescription(string id, string text, Action<string?> done);
    void SetTags(string id, IReadOnlyList<string> tags, Action<string?> done);
    void SetTimes(string id, DateTime start, DateTime end, Action<string?> done);
    void SetPlace(string id, OldEventsRoom room, OldEventsSubroom? subroom, Action<string?> done);
    void SetAccess(string id, OldEventsAccess access, Action<string?> done);
    void SetClub(string id, OldEventsClub? club, Action<string?> done);
    void SetOverflow(string id, bool on, Action<string?> done);
    void SetRoomChat(string id, bool on, Action<string?> done);
    void SetSpeak(string id, OldEventsSpeakers who, Action<string?> done);
    void SetAskToSpeak(string id, OldEventsSpeakers who, Action<string?> done);
    void Delete(string id, Action<string?> done);

    /// <summary>The menu isn't on show any more.</summary>
    void Close();
}
