// What the room menu needs from the game. Lists and rooms are null while they
// load; an action tells what went wrong in words for the player, or null.
// Always answer an action, also when it timed out: the next one waits for it.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

[Flags]
internal enum OldRoomWarning { None = 0, Scary = 1, Mature = 2, Flashing = 4, Motion = 8, Violence = 16, Custom = 32, Reports = 64 }

/// <summary>Pages of the old watch that are still in the game.</summary>
internal enum OldRoomPage { Comments, Scoreboard, RecRoyale, Instances }

/// <summary>Someone, an invention or a room in a list.</summary>
internal sealed record OldRoomEntry(string Id, string Name, string? Picture, string Detail = "");
internal sealed record OldRoomPhoto(string Name, string Taker, int Cheers);
/// <param name="Usable">False if it can't be loaded here, such as one of another subroom.</param>
internal sealed record OldRoomSave(string Name, string When, string By, bool Loaded, bool Published, bool Usable);
/// <param name="LastSaved">Such as "10:32 on 3/4/2023"; empty if it never was.</param>
/// <param name="AutoSaved">When the game last saved by itself; empty if there is nothing to recover.</param>
internal sealed record OldRoomSaves(string LastSaved, string AutoSaved, IReadOnlyList<OldRoomSave> List);

/// <summary>The game in the room; what doesn't exist in it is null.</summary>
internal sealed record OldRoomPlay(bool Running, bool MayStart, bool MayEnd, bool? SwitchTeam, bool? Revive, bool? Hazard, bool? Bumpers);

internal sealed record OldRoom
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Subroom { get; init; } = "";
    public string? Picture { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
    /// <summary>Those the creator picked, and can change.</summary>
    public IReadOnlyList<string> OwnTags { get; init; } = Array.Empty<string>();
    public long Visits { get; init; }
    public long Cheers { get; init; }
    public long Favorites { get; init; }
    public int Capacity { get; init; }

    public OldRoomEntry Creator { get; init; } = new("", "", null);
    public long Subscribers { get; init; }
    public bool Subscribed { get; init; }
    /// <summary>False for the player's own room, and where it isn't allowed.</summary>
    public bool MaySubscribe { get; init; }

    public bool IsHere { get; init; }
    /// <summary>The player is in a private instance of it.</summary>
    public bool IsHerePrivately { get; init; }
    public bool IsDorm { get; init; }
    public bool IsRecRoyale { get; init; }
    public bool IsPublished { get; init; }
    public bool IsMadeInStudio { get; init; }

    public OldRoomWarning Warnings { get; init; }
    public string WarningNote { get; init; } = "";
    public bool ListensToVoice { get; init; }
    /// <summary>Going there switches the player to walking.</summary>
    public bool SwitchesToWalking { get; init; }
    /// <summary>Why the player can't go there, or empty.</summary>
    public string WhyNot { get; init; } = "";
    public bool ForMembers { get; init; }

    public bool Cheered { get; init; }
    public bool Favorited { get; init; }
    public bool MayCheer { get; init; } = true;
    public bool MayFavorite { get; init; } = true;
    public bool MayReport { get; init; } = true;
    public bool MayCopy { get; init; }
    /// <summary>Creator or co-owner: name, description, tags, picture.</summary>
    public bool MayEdit { get; init; }
    public bool MaySave { get; init; }
    public bool MayRestore { get; init; }
    /// <summary>Host and up, and developers.</summary>
    public bool MaySeeSettings { get; init; }
    public bool MaySetPermissions { get; init; }
    public bool MaySetRoles { get; init; }
    public bool MaySeeInstances { get; init; }
    public bool MaySeeComments { get; init; } = true;
    public bool MayChooseSubroom { get; init; }
    /// <summary>An owner whose published version isn't the latest save.</summary>
    public bool HasNewerSave { get; init; }
    public bool MayShare { get; init; }
    public bool MayMeetUp { get; init; }
    public bool HasShop { get; init; }
    public bool ShowsPhotos { get; init; } = true;
    public bool ShowsSimilar { get; init; }
    /// <summary>Pictures the creator put in the room's gallery.</summary>
    public IReadOnlyList<string> Gallery { get; init; } = Array.Empty<string>();
    public IReadOnlyList<OldRoomEntry> FriendsHere { get; init; } = Array.Empty<OldRoomEntry>();
    /// <summary>The event going on in this instance.</summary>
    public OldRoomEntry? Event { get; init; }
}

internal interface IOldRoomData
{
    /// <summary>The room, or the one the player is in for "".</summary>
    OldRoom? Room(string id);
    /// <summary>Why there is no room to show, or null.</summary>
    string? Problem(string id);
    void Reload(string id);
    /// <summary>The menu isn't on show any more.</summary>
    void Close();
    /// <summary>Whether a link to this menu leads anywhere.</summary>
    bool Leads(string menu);
    /// <summary>A list that can't be loaded: owners, moderators, inventors,
    /// inventions, events, similar, photos or saves.</summary>
    bool Failed(string id, string list);
    void Retry(string id, string list);

    /// <param name="latest">An owner's latest save in place of the published version.</param>
    void GoTo(string id, bool alone, bool latest, bool comfort, Action<string?> done);
    /// <summary>The game's own dialog to pick a subroom, which then goes there.</summary>
    void ChooseSubroom(string id, bool alone);
    void OpenPage(OldRoomPage page, string id);

    void SetCheered(string id, bool on, Action<string?> done);
    void SetFavorited(string id, bool on, Action<string?> done);
    void SetSubscribed(string account, bool on, Action<string?> done);
    void Share(string id, Action<string?> done);
    void CreateMeetup(Action<string?> done);

    /// <param name="publish">Everyone gets this version, not only owners.</param>
    void SaveRoom(bool stopGame, bool publish, Action<string?> done);
    OldRoomSaves? Saves(string id);
    /// <param name="save">Its place in the list, or -1 for what the game saved by itself.</param>
    void Restore(string id, int save, bool stopGame, Action<string?> done);

    void SetName(string id, string name, Action<string?> done);
    void SetDescription(string id, string text, Action<string?> done);
    void SetTags(string id, IReadOnlyList<string> tags, Action<string?> done);
    /// <param name="photo">The name of a photo taken in the room.</param>
    void SetPicture(string id, string photo, Action<string?> done);
    void SetPublished(string id, bool on, Action<string?> done);

    /// <summary>Which: owners, moderators, inventors or inventions.</summary>
    IReadOnlyList<OldRoomEntry>? People(string id, string which);
    /// <summary>Null while loading; more come after <see cref="MorePhotos"/>.</summary>
    IReadOnlyList<OldRoomPhoto>? Photos(string id, bool newest, bool onlyMe);
    bool HasMorePhotos(string id, bool newest, bool onlyMe);
    void MorePhotos(string id, bool newest, bool onlyMe);
    IReadOnlyList<OldRoomEntry>? Events(string id);
    IReadOnlyList<OldRoomEntry>? Similar(string id);

    /// <summary>How many suggestions wait for the owner's answer, or null when
    /// there is no video player here or nothing on it for this player.</summary>
    int? VideoSuggestions();
    /// <summary>The videos page, on what's playing if something is.</summary>
    void OpenVideo();

    /// <summary>Null when the room has no game.</summary>
    OldRoomPlay? Game();
    void StartGame(Action<string?> done);
    void EndGame(Action<string?> done);
    void SwitchTeam();
    void Revive();
    void Hazard();
    void Bumpers();
}
