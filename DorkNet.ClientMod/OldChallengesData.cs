// What the challenges menu needs from the game. Lists are null while they
// load; what is done reports a problem as text, or null when it worked.
// A picture is the name of an image, or something only the game can draw.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

internal enum OldChallengesPhase { Running, Collecting, Completed, Ended }
internal enum OldChallengesClaim { Locked, Ready, Claimed }
/// <summary>What the player has to add to the account before claiming.</summary>
internal enum OldChallengesVerify { Nothing, Phone, Email }
internal enum OldChallengesBoostState { Ready, Coming, Resting }

/// <summary>Where a challenge can be done: another menu, and what its button says.</summary>
internal sealed record OldChallengesPlace(string Name, string Menu, string Arg);

/// <summary>One thing for a new player to do. They come in sets, one after the other.</summary>
internal sealed record OldChallengesTask(int Id, string Set, string Text, int Part, int Parts, bool Done, bool CanSkip)
{
    public string Help { get; init; } = "";
    public string? Tip { get; init; }
    public string? Reward { get; init; }
    public string? SetReward { get; init; }
    public OldChallengesPlace? Place { get; init; }
    /// <summary>Every step of the set in turn, as far as the game tells.</summary>
    public IReadOnlyList<(string Text, bool Done)> Steps { get; init; } = Array.Empty<(string, bool)>();
}

/// <summary>Something to earn. <paramref name="Have"/> and <paramref name="Need"/> count XP or friends.</summary>
internal sealed record OldChallengesReward(int Index, string Name, string? Picture, int Have, int Need, OldChallengesClaim State, bool Main = false, bool Again = false);

internal sealed record OldChallengesRoom(string Id, string Name, string? Picture, int Found, int Hidden)
{
    /// <summary>The event's own words for this room, or empty.</summary>
    public string Note { get; init; } = "";
}

/// <summary>Rooms that belong together. <paramref name="Item"/>: what unlocks them, while they are locked.</summary>
internal sealed record OldChallengesRooms(string Name, bool Bonus, IReadOnlyList<OldChallengesRoom> Rooms, OldChallengesItem? Item = null)
{
    /// <summary>The room that counts most today, and when the next one opens.</summary>
    public OldChallengesRoom? Today { get; init; }
    public double NextRoomIn { get; init; }
}

/// <summary>An item that helps in the event. Sold for <paramref name="Price"/> tokens, or found in a room.</summary>
internal sealed record OldChallengesItem(string Id, string Name, string? Picture, int Price, bool Owned, string RoomId = "", string RoomName = "");

internal sealed record OldChallengesBoost(OldChallengesBoostState State, int Xp, float Times, string Past, int UpTo, int Price, int FullPrice, bool Plus, string Every, double ReadyIn);

/// <summary>A limited-time event. <paramref name="TimeShare"/>: how much of its time is left, 0 to 1.</summary>
internal sealed record OldChallengesEvent(string Name, OldChallengesPhase Phase, double SecondsLeft, float TimeShare, int Xp)
{
    public IReadOnlyList<OldChallengesReward>? Rewards { get; init; }
    /// <summary>"Keepsakes" are hidden in the rooms of some events; what they are called there, or empty.</summary>
    public string Keepsakes { get; init; } = "";
    public string? Picture { get; init; }
    public IReadOnlyList<(string Title, string Text)> Info { get; init; } = Array.Empty<(string, string)>();
    public string More { get; init; } = "";
    public bool Beta { get; init; }
    /// <summary>More XP in the first minutes of each day.</summary>
    public (float Times, int Minutes, int Used)? Daily { get; init; }
    /// <summary>Where the event's credits are spent, or empty.</summary>
    public (string Id, string Name) Shop { get; init; } = ("", "");
    public string RoomsText { get; init; } = "";
    public string BonusText { get; init; } = "";
    public IReadOnlyList<OldChallengesRooms>? Rooms { get; init; }
    public IReadOnlyList<OldChallengesItem> Items { get; init; } = Array.Empty<OldChallengesItem>();
    public OldChallengesBoost? Boost { get; init; }
}

/// <summary>Several rewards of which one may be kept.</summary>
internal sealed record OldChallengesPick(string Reason, double SecondsLeft, IReadOnlyList<OldChallengesChoice> Choices, string Double = "", string DoubleText = "");
internal sealed record OldChallengesChoice(string Name, string? Picture, int Stars, int Value);

internal sealed record OldChallengesReferrals(int Verified, int Claimed, IReadOnlyList<OldChallengesReward> Rewards, OldChallengesVerify MustVerify = OldChallengesVerify.Nothing);
internal sealed record OldChallengesFriend(string AccountId, string Name, string Username, string? Picture, string VerifiedOn);

internal interface IOldChallengesData
{
    /// <summary>False once the player is no longer new.</summary>
    bool HasNewPlayer { get; }
    IReadOnlyList<OldChallengesTask>? NewPlayer { get; }
    void Skip(int task, Action<string?> done);

    /// <summary>The game's own old page, which still has these.</summary>
    void OpenDaily();
    void OpenWeekly();

    /// <summary>False until the game knows whether an event is on.</summary>
    bool EventKnown { get; }
    OldChallengesEvent? Event { get; }
    void Claim(int reward, bool again, Action<string?> done);
    void BuyBoost(Action<string?> done);

    /// <summary>The choice that waits, or null if there is none.</summary>
    OldChallengesPick? Pick { get; }
    bool PickKnown { get; }
    void Take(int choice, Action<string?> done);
    /// <summary>The player left without choosing.</summary>
    void TakeAny();

    OldChallengesReferrals? Referrals { get; }
    /// <summary>A promotion for inviting friends: its name and all about it, or empty.</summary>
    (string Name, string Text) Promotion { get; }
    void ClaimReferral(int reward, Action<string?> done);
    IReadOnlyList<OldChallengesFriend>? Friends(string search);

    /// <summary>What went wrong with loading "new-player", "event", "reward", "referral" or "friends", or null.</summary>
    string? Problem(string what);
    void Reload(string what);

    /// <summary>Shows one of the game's own pictures, whose name begins with
    /// <see cref="OldChallengesMenu.Drawn"/>, in this empty node.</summary>
    void Paint(object place, string picture);
    /// <summary>The menu is no longer on show.</summary>
    void Close();
}
