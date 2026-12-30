// What the announcement pages need from the game.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

internal enum OldAnnouncementsFrom { Subscriptions, Clubs, Mine }
internal enum OldAnnouncementsSort { Newest, Oldest, TitleUp, TitleDown }
/// <summary>What an announcement's button leads to; numbered as in the game.</summary>
internal enum OldAnnouncementsLink { None, Room, Invention, Event, Club, Player, Code, Photo }

internal sealed class OldAnnouncementsList
{
    public IReadOnlyList<OldAnnouncement> Items = Array.Empty<OldAnnouncement>();
    /// <summary>Why there is nothing to show, in a sentence.</summary>
    public string? Problem;
}

/// <summary>Always one of a club; what a player says to their subscribers
/// belongs to the club those are in.</summary>
internal sealed record OldAnnouncement(long Club, long Id)
{
    public string Title = "", Body = "", When = "";
    public string? Picture;
    /// <summary>The club it's from; empty for one to subscribers.</summary>
    public string From = "";
    public long Writer;
    public string WriterName = "";
    public OldAnnouncementsLink Link;
    public string Target = "", TargetName = "";
    /// <summary>For a photo: already cheered by the player.</summary>
    public bool Cheered;
    public bool Unread, MayEdit, MayDelete;
}

/// <summary>Who an announcement can go to.</summary>
internal sealed record OldAnnouncementsAudience(long Club, string Name, string Detail, string? Picture);

/// <summary>Something an announcement can lead to.</summary>
internal sealed record OldAnnouncementsThing(string Id, string Name, string Detail, string? Picture);

/// <summary>Things to pick from.</summary>
internal sealed class OldAnnouncementsThings
{
    public IReadOnlyList<OldAnnouncementsThing> Items = Array.Empty<OldAnnouncementsThing>();
    public string? Problem;
    public Action Retry = () => { };
}

/// <summary>Lists are null while they load. An action ends with what went
/// wrong, or null.</summary>
internal interface IOldAnnouncementsData
{
    OldAnnouncementsList? List(OldAnnouncementsFrom from, string search, OldAnnouncementsSort sort);
    void RetryList(OldAnnouncementsFrom from);
    int Unread(OldAnnouncementsFrom from);
    /// <param name="club">0 if only the announcement is known.</param>
    OldAnnouncement? Find(long club, long id);
    /// <summary>The announcement the game has prepared, once: publishing an
    /// invention offers one that leads to it.</summary>
    OldAnnouncement? Prepared();
    /// <summary>What one leads to, by name; null while loading.</summary>
    string? TargetName(OldAnnouncementsLink link, string target);
    /// <summary>Why it can't be shown, or null.</summary>
    string? Problem(long club, long id);
    void Retry(long club, long id);
    void MarkRead(OldAnnouncement news);

    /// <summary>The club one's subscribers are in, 0 without one.</summary>
    long MySubscribers { get; }
    /// <summary>One's subscribers first, then the clubs one may announce in.</summary>
    IReadOnlyList<OldAnnouncementsAudience>? Audiences { get; }
    /// <summary>Why the player can't write any, or null if they can.</summary>
    string? NoWriting { get; }
    OldAnnouncementsThings? Things(OldAnnouncementsLink kind, string search);
    /// <summary>Has the player take a photo for the announcement; its name, or
    /// what went wrong. The watch closes meanwhile.</summary>
    void TakePhoto(Action<string?, string?> done);

    /// <summary>A new one if its id is 0; otherwise title, message and picture
    /// change. The second value is something to know although it worked.</summary>
    void Publish(OldAnnouncement news, Action<string?, string?> done);
    void Delete(OldAnnouncement news, Action<string?> done);
    void CheerPhoto(string photo, Action<string?> done);

    /// <summary>The menu isn't on show any more.</summary>
    void Close();
}
