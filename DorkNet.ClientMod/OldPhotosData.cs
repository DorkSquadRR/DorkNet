// What the photo pages need from the game.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

internal enum OldPhotosFrom { Mine, Player, Room }
internal enum OldPhotosSort { Newest, Cheers, Oldest }
/// <summary>Who can see a photo. A player can only choose between the first two.</summary>
internal enum OldPhotosSeen { Private, Public, Friends }

/// <summary>A list as far as it's loaded. <see cref="Problem"/> says in a
/// sentence why it couldn't be, and then there is nothing in it.</summary>
internal sealed class OldPhotosList<T>
{
    public IReadOnlyList<T> Items = Array.Empty<T>();
    public bool HasMore;
    public Action More = () => { };
    public string? Problem;
    public Action Retry = () => { };
}

internal sealed record OldPhotosPerson(long Id, string Name, string Username, string? Picture);

internal sealed record OldPhotosItem(string Name, int Cheers, OldPhotosSeen Seen);

/// <summary>A photo with everything around it. Room, event and club are only
/// filled in if everyone may know them.</summary>
internal sealed class OldPhotosPhoto
{
    public string Name = "";
    public OldPhotosPerson? Taker;
    public string When = "";
    public bool Mine, Cheered;
    public int Cheers;
    public OldPhotosSeen Seen;
    public string? Room, Event, Club;
    /// <summary>It was taken in a room not everyone may know about.</summary>
    public bool SomewherePrivate;
    public string RoomId = "", EventId = "", ClubId = "";
    public List<OldPhotosPerson> People = new();
    public bool MayShare, MayUseAsPicture;
    /// <summary>Why it can't be printed here, or null if it can.</summary>
    public string? NoPrint;
}

/// <summary>A photo in the feed. Its picture has no name while it loads, or
/// if it's <see cref="Gone"/>.</summary>
internal sealed class OldPhotosPost
{
    public bool Gone;
    public string Photo = "", When = "";
    /// <summary>Null for a private room.</summary>
    public string? Room;
    public string RoomId = "";
    public int Cheers;
    public bool Cheered, MayGoTo, MayShare;
}

/// <summary>Lists and photos are null while they load. An action ends with
/// what went wrong, or null.</summary>
internal interface IOldPhotosData
{
    /// <param name="id">The player or the room; nothing for one's own.</param>
    /// <param name="ofMe">Only photos the player is in; for a room.</param>
    OldPhotosList<OldPhotosItem>? Photos(OldPhotosFrom from, string id, OldPhotosSort sort, bool ofMe);
    /// <summary>The name of the player or room, null as long as it isn't known.</summary>
    string? NameOf(OldPhotosFrom from, string id);
    /// <summary>The id of the room the player is in, if its photos may be shown.</summary>
    string? RoomHere { get; }

    OldPhotosPhoto? Photo(string name);
    /// <summary>Why the photo can't be shown, or null.</summary>
    string? Problem(string name);
    void Retry(string name);

    void SetCheered(string photo, bool on, Action<string?> done);
    void SetPublic(string photo, bool on, Action<string?> done);
    void Delete(string photo, Action<string?> done);
    /// <summary>Takes out the camera and prints; closes the watch.</summary>
    void Print(string photo, Action<string?> done);
    void Share(string photo, Action<string?> done);
    void UseAsPicture(string photo, Action<string?> done);

    OldPhotosList<OldPhotosPost>? Feed { get; }
    void RefreshFeed();
    /// <summary>Leaves for the post's room.</summary>
    void GoTo(OldPhotosPost post, Action<string?> done);

    /// <summary>Why the camera can't be used here, or null if it can.</summary>
    string? NoCamera { get; }
    /// <summary>Puts the camera in the player's hand and closes the watch.</summary>
    void TakeOutCamera(Action<string?> done);

    /// <summary>The menu isn't on show any more.</summary>
    void Close();
}
