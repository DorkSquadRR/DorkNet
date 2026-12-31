// What the room settings menu needs from the game. Rooms and lists are null
// while they load; an action tells what went wrong in words for the player, or
// null. Always answer an action, also when it timed out: the next one waits
// for it. Answer once the room here shows the change, not before.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

[Flags]
internal enum OldRoomSettingsWarning { None = 0, Scary = 1, Mature = 2, Flashing = 4, Motion = 8, Violence = 16, Custom = 32 }

/// <summary>What is on or off for the whole room. Each is changed at once.</summary>
internal enum OldRoomSettingsSwitch
{
    Copying, WalkVr, TeleportVr, Screens, Juniors, NoAutoMuting, NoComments, EncryptVoice, NewPlayers,
    /// <summary>These two save the room.</summary>
    Beta, CreationRoles,
    /// <summary>The player's own, for every room.</summary>
    AlwaysMakerPen,
    /// <summary>Is kept once the room is saved, and can't be turned off.</summary>
    Hierarchical,
}

/// <summary>What is on or off for one subroom.</summary>
internal enum OldRoomSettingsSubroomSwitch
{
    /// <summary>Changed at once.</summary>
    Entry,
    /// <summary>These change what's here, and are kept once the settings are applied.</summary>
    HostAreas, InvisibleWalls, ShowCircuits, DirectionalVoice, NewMaterials,
    /// <summary>Saves the room.</summary>
    NoGriefing,
}

/// <summary>Pages of the old watch that are still in the game.</summary>
internal enum OldRoomSettingsPage { Permissions, Roles, Bans, Ai }

/// <summary>What loads by itself, after the room.</summary>
internal enum OldRoomSettingsList { None, Saves, Rooms, Cloud, Photos }

/// <param name="WhyNot">Why the player can't change it, or empty.</param>
internal readonly record struct OldRoomSettingsState(bool On, string WhyNot = "");

internal sealed record OldRoomSettingsLoading(string? Picture, string Title, string Subtitle);
internal sealed record OldRoomSettingsPerson(string Id, string Name, string? Picture);
internal sealed record OldRoomSettingsRoom(string Id, string Name, string? Picture);
/// <param name="What">Who made it and what they wrote.</param>
/// <param name="Id">Empty for one that is too old to be in the list.</param>
/// <param name="Usable">False if this game can't show it to everyone.</param>
internal sealed record OldRoomSettingsSave(string Id, string When, string What, bool Usable);
/// <param name="Subrooms">Ids of the subrooms that use it; none if it isn't used.</param>
/// <param name="Saved">False until the room is saved with it.</param>
internal sealed record OldRoomSettingsVariable(string Id, string Name, string Type, bool Saved, IReadOnlyList<string> Subrooms);
/// <param name="Most">How many a room can have.</param>
internal sealed record OldRoomSettingsCloud(int Most, IReadOnlyList<OldRoomSettingsVariable> List);

internal sealed record OldRoomSettingsInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Creator { get; init; } = "";
    public bool IsHere { get; init; }
    /// <summary>A game is on, which keeps the room from being saved.</summary>
    public bool GameRunning { get; init; }
    public bool MayStopGame { get; init; }

    /// <summary>Why the settings aren't shown at all, or empty.</summary>
    public string WhyHidden { get; init; } = "";
    /// <summary>Why the player can only look at them, or empty.</summary>
    public string WhyNot { get; init; } = "";

    /// <summary>What isn't in here isn't offered in this room.</summary>
    public IReadOnlyDictionary<OldRoomSettingsSwitch, OldRoomSettingsState> Switches { get; init; } = new Dictionary<OldRoomSettingsSwitch, OldRoomSettingsState>();
    public OldRoomSettingsWarning Warnings { get; init; }
    public string WarningNote { get; init; } = "";
    /// <summary>The game listens for bad language in voice chat here.</summary>
    public bool ListensToVoice { get; init; }

    /// <summary>The room shows the capacity of its entry subroom, not of the smallest.</summary>
    public bool ShowsEntryCapacity { get; init; }
    public int SmallestCapacity { get; init; }
    public int EntryCapacity { get; init; }

    /// <summary>Null where a room has no loading screen of its own.</summary>
    public OldRoomSettingsLoading? Loading { get; init; }
    public bool MayAddSubroom { get; init; }
    public bool MayCopy { get; init; }
    public bool HasShop { get; init; }

    // Why a page or an action isn't for this player here, empty if it is, and
    // null where it isn't offered at all.
    public string? WhyNoCloud { get; init; } = "";
    public string? WhyNoPermissions { get; init; } = "";
    public string? WhyNoRoles { get; init; } = "";
    public string? WhyNoBans { get; init; } = "";
    public string? WhyNoAi { get; init; } = "";
    public string? WhyNoNewCreator { get; init; } = "";
    public string? WhyNoDelete { get; init; } = "";
}

internal sealed record OldRoomSettingsSubroom
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsHere { get; init; }
    public bool MayGoTo { get; init; } = true;
    public int Capacity { get; init; }
    /// <summary>As many as its scene can hold.</summary>
    public int MostPlayers { get; init; } = 40;
    /// <summary>What isn't in here isn't offered for this subroom.</summary>
    public IReadOnlyDictionary<OldRoomSettingsSubroomSwitch, OldRoomSettingsState> Switches { get; init; } = new Dictionary<OldRoomSettingsSubroomSwitch, OldRoomSettingsState>();
    /// <summary>Something was changed here that has to be applied.</summary>
    public bool Changed { get; init; }

    /// <summary>The save everyone gets, or null if there is none yet. Only
    /// known for the subroom that <see cref="IOldRoomSettingsData.Look"/> named.</summary>
    public OldRoomSettingsSave? PublicSave { get; init; }
    public bool PublicSaveLoading { get; init; }
    public string WhyNoPublicSave { get; init; } = "";
    /// <summary>Names of the skies to choose from; empty where there are none.</summary>
    public IReadOnlyList<string> Moods { get; init; } = Array.Empty<string>();
    /// <summary>Its place in the list, or -1.</summary>
    public int Mood { get; init; } = -1;
    public string WhyNoMood { get; init; } = "";
    public string WhyNoMove { get; init; } = "";
    public string WhyNoDelete { get; init; } = "";
}

/// <summary>What was changed about a subroom; null stays as it is.</summary>
internal sealed record OldRoomSettingsChanges(string? Name, int? Capacity, string? PublicSave);

internal interface IOldRoomSettingsData
{
    /// <summary>The room, or the one the player is in for "".</summary>
    OldRoomSettingsInfo? Room(string id);
    IReadOnlyList<OldRoomSettingsSubroom>? Subrooms(string id);
    /// <summary>Why there is no room or list to show, or null.</summary>
    string? Problem(string id, OldRoomSettingsList list = OldRoomSettingsList.None);
    void Reload(string id);
    /// <summary>The menu isn't on show any more.</summary>
    void Close();
    /// <summary>Tells what went wrong, or null.</summary>
    string? OpenPage(OldRoomSettingsPage page, string id);
    /// <summary>Opens it without waiting for the room, where that's possible.</summary>
    bool OpenAtOnce(OldRoomSettingsPage page, string id);

    /// <param name="stopGame">End the game first; only asked for where saving needs it.</param>
    void Set(string id, OldRoomSettingsSwitch what, bool on, bool stopGame, Action<string?> done);
    void SetWarnings(string id, OldRoomSettingsWarning warnings, string note, Action<string?> done);
    void SetShowsEntryCapacity(string id, bool entry, Action<string?> done);

    /// <summary>Photos taken in the room, newest first, by their picture's
    /// name; more come after <see cref="MorePhotos"/>.</summary>
    IReadOnlyList<string>? Photos(string id);
    bool HasMorePhotos(string id);
    void MorePhotos(string id);
    void SetLoading(string id, OldRoomSettingsLoading screen, Action<string?> done);

    IReadOnlyList<OldRoomSettingsPerson>? CoOwners(string id);
    void SetCreator(string id, string person, Action<string?> done);
    void Delete(string id, Action<string?> done);

    void GoTo(string id, string subroom, Action<string?> done);
    void AddSubroom(string id, string name, Action<string?> done);
    void CopySubroom(string id, string subroom, Action<string?> done);
    void DeleteSubroom(string id, string subroom, Action<string?> done);
    /// <summary>Rooms of the player that a subroom can move to.</summary>
    IReadOnlyList<OldRoomSettingsRoom>? RoomsToMoveTo(string id);
    void MoveSubroom(string id, string subroom, string toRoom, Action<string?> done);

    /// <summary>The subroom whose settings are on show.</summary>
    void Look(string id, string subroom);
    void SetSubroom(string id, string subroom, OldRoomSettingsSubroomSwitch what, bool on, bool stopGame, Action<string?> done);
    void SetMood(string id, string subroom, int mood);
    void Apply(string id, string subroom, OldRoomSettingsChanges changes, bool stopGame, Action<string?> done);
    /// <summary>The latest ones, newest first.</summary>
    IReadOnlyList<OldRoomSettingsSave>? Saves(string id, string subroom);

    OldRoomSettingsCloud? Cloud(string id);
    void ResetVariable(string id, string variable, Action<string?> done);
    void DeleteVariable(string id, string variable, Action<string?> done);
    void SaveRoom(string id, bool stopGame, Action<string?> done);
}
