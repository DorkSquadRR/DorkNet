// What the chat menu needs from the game. Lists are null while they load;
// what can fail says so in a line for the player, or null when it worked.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

internal enum OldChatLink { Player, Room, Club, Event }
internal enum OldChatShare { Photo, Room, Club, Event }
internal enum OldChatOlder { None, More, Loading, Failed }

internal sealed record OldChatPerson(long Id, string Name, string Username, string? Picture);

/// <summary>Something a message leads to. <paramref name="Detail"/> says more
/// about it, such as when an event begins.</summary>
internal sealed record OldChatCard(OldChatLink Kind, string Id, string Name, string Detail, string? Picture);

/// <summary>An invite to the sender's party, in the game's own words.</summary>
internal sealed record OldChatParty(string Text, bool CanJoin);

/// <summary>Something of the player's to share.</summary>
internal sealed record OldChatItem(string Id, string Name, string Detail, string? Picture, bool Private = false);

internal sealed class OldChatThread
{
    public long Id;
    /// <summary>Its own name, or who is in it, with "[Blocked]" where it applies.</summary>
    public string Name = "";
    /// <summary>One picture, or up to four for a group.</summary>
    public IReadOnlyList<string?> Pictures = Array.Empty<string?>();
    /// <summary>The other player, or 0 if there isn't exactly one.</summary>
    public long Person;
    public string Preview = "", Time = "";
    public int Unread;
    /// <summary>Club: the club's own chat, which one can't leave or add others to.</summary>
    public bool Club, Snoozed, Favorite;
    /// <summary>Why nothing can be written here, or null.</summary>
    public string? CantWrite;
}

internal sealed class OldChatMessage
{
    public long Id, Sender;
    public string Name = "", Time = "", Text = "";
    public string? Picture, Photo;
    /// <summary>FromGame: a line the game wrote, such as who left.</summary>
    public bool Mine, FromGame, Deleted, CanDelete, Sending;
    public IReadOnlyList<OldChatCard> Cards = Array.Empty<OldChatCard>();
    public OldChatParty? Party;
}

internal interface IOldChatData
{
    // ── The list ──

    /// <summary>Whether there are club chats at all.</summary>
    bool HasClubChats { get; }
    /// <summary>Whether this player may start chats.</summary>
    bool CanStartChats { get; }
    /// <summary>Latest message first.</summary>
    IReadOnlyList<OldChatThread>? Threads(bool clubs);
    string? ListProblem { get; }
    void RetryList();

    // ── A chat ──

    /// <summary>The chat with a player or of a club; made if there is none.</summary>
    void Find(bool club, long id, Action<long, string?> done);
    OldChatThread? Thread(long chat);
    string? Problem(long chat);
    void Retry(long chat);
    /// <summary>Oldest first, with those on their way at the end.</summary>
    IReadOnlyList<OldChatMessage>? Messages(long chat);
    OldChatOlder Older(long chat);
    void LoadOlder(long chat);
    /// <summary>Which chat is on show, 0 for none: its messages don't need a
    /// notification too.</summary>
    void Showing(long chat);
    void Read(long chat, long message);

    void Send(long chat, string text, Action<string?> done);
    void Delete(long chat, long message, Action<string?> done);
    void JoinParty(long chat, long message, Action<string?> done);

    void Rename(long chat, string name, Action<string?> done);
    void Snooze(long chat, bool on, Action<string?> done);
    void Favorite(long chat, bool on, Action<string?> done);
    void Leave(long chat, Action<string?> done);
    IReadOnlyList<OldChatPerson>? Members(long chat);

    // ── Picking players ──

    /// <summary>Friends who can be picked: those not in <paramref name="chat"/>
    /// yet, or all for 0.</summary>
    IReadOnlyList<OldChatPerson>? Friends(long chat);
    void Start(IReadOnlyList<long> players, Action<long, string?> done);
    void Add(long chat, IReadOnlyList<long> players, Action<string?> done);

    // ── Sharing ──

    /// <summary>What the game asks before a party invite is sent; null if
    /// invites are switched off.</summary>
    string? PartyQuestion { get; }
    void InviteToParty(long chat, Action<string?> done);
    /// <summary>The lists to choose from, such as "My Clubs"; the first opens.</summary>
    IReadOnlyList<string> Lists(OldChatShare kind);
    IReadOnlyList<OldChatItem>? Items(OldChatShare kind, int list, string search);
    /// <summary>Why the last list that was asked for didn't come.</summary>
    string? ItemsProblem { get; }
    void RetryItems();
    /// <summary><paramref name="text"/>: what was typed so far goes with it.</summary>
    void Share(long chat, OldChatShare kind, OldChatItem item, string text, Action<string?> done);

    bool EmojiAllowed { get; }
    /// <summary>The game's own emoji picker.</summary>
    void PickEmoji(Action<string> picked);

    /// <summary>Whether it writes down what is said; null where that's not offered.</summary>
    bool? Dictating { get; }
    void Dictate(bool on);
    /// <summary>What was said since the last time this was asked.</summary>
    string TakeDictated();

    /// <summary>The menu isn't on show any more. What is being sent goes on.</summary>
    void Close();
}
