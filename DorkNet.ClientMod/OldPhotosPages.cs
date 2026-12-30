// The pages about photos that the watch and the camera both have: a grid of
// them, one with everything around it, and that one as big as it goes.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

internal abstract class OldPhotosPages : OldMenu
{
    private const float BusySeconds = 20;
    protected const float Wide = 16f / 9;

    protected readonly IOldPhotosData Photos;
    protected OldPhotosSort Sort;
    private float _busyUntil;

    protected OldPhotosPages(IOldPhotosData photos) => Photos = photos;

    protected override void Closed()
    {
        _busyUntil = 0;
        Photos.Close();
    }

    /// <summary>Something is under way; it's given up on after a while.</summary>
    protected bool Busy => Now < _busyUntil;

    /// <summary>Does something that takes a moment, and says how it went.</summary>
    protected void Do(string doing, Action<Action<string?>> act, string did, Action? after = null)
    {
        if (Busy) return;
        var from = View;
        _busyUntil = Now + BusySeconds;
        if (doing.Length > 0) Say(doing);
        act(problem =>
        {
            _busyUntil = 0;
            if (problem is not null || did.Length > 0) Say(problem ?? did);
            if (problem is null && View == from) after?.Invoke();
        });
    }

    /// <summary>Draws the view if it's one of the pages in here.</summary>
    protected bool DrawShared(Box all)
    {
        var colon = View.IndexOf(':');
        var (view, name) = colon < 0 ? (View, "") : (View[..colon], View[(colon + 1)..]);
        if (view == "sort") { Sorts(all); return true; }
        if (view is not ("photo" or "full" or "people" or "picture")) return false;
        if (Photos.Problem(name) is { } problem)
        {
            Title("Photo Details");
            Failed(all, problem, () => Photos.Retry(name));
        }
        else if (Photos.Photo(name) is not { } photo)
        {
            Title("Photo Details");
            Middle(all, "Loading the photo…");
        }
        else if (view == "photo") Details(all, photo);
        else if (view == "full") Full(all, photo.Name);
        else if (view == "people") People(all, photo);
        else ProfilePicture(all, photo);
        return true;
    }

    /// <summary>What went wrong, and a button to try again.</summary>
    protected void Failed(Box all, string problem, Action retry)
    {
        var at = all.Top(Math.Min(all.H, 420));
        B.Word("message", at.Above(90), problem, 36, OldWatchUi.Align.Middle, wrap: true, shrink: 26);
        B.Key("retry", at.Foot(90).Inset(430, 0), "Retry", retry, OldPaint.Main);
    }

    // ── Many photos ──

    protected static string Name(OldPhotosSort sort) => sort switch { OldPhotosSort.Cheers => "Most Cheers", OldPhotosSort.Oldest => "Oldest", _ => "Newest" };

    protected void SortKey(Box at) => B.Key("sort", at, Name(Sort), () => Enter("sort"), OldPaint.Go, size: 28, icon: OldIcons.Filter);

    private void Sorts(Box all)
    {
        Title("Sort By");
        var at = all.Inset(300, 40).Top(3 * 110 + 2 * Gap);
        foreach (var sort in new[] { OldPhotosSort.Newest, OldPhotosSort.Cheers, OldPhotosSort.Oldest })
            B.Key("by " + sort, at.Row((int)sort, 3), Name(sort), () => { Sort = sort; Back(); }, sort == Sort ? OldPaint.Main : OldPaint.Go, size: 38);
    }

    /// <summary>Photos to pick one from, with the arrows in <paramref name="turn"/>.</summary>
    protected void Grid(Box at, Box turn, string id, OldPhotosList<OldPhotosItem>? list, string empty, bool take)
    {
        const int across = 4, down = 3;
        if (list is null) { Middle(at, "Loading photos…"); return; }
        if (list.Problem is { } problem) { Failed(at, problem, list.Retry); return; }
        if (list.Items.Count == 0)
        {
            if (take) NoneYet(at, empty);
            else Middle(at, empty);
            return;
        }
        var first = Pages(id, turn, list.Items.Count, across * down, list.HasMore, list.More) * across * down;
        for (var i = 0; i < across * down && first + i < list.Items.Count; i++)
        {
            var photo = list.Items[first + i];
            var cell = at.Cell(i, across, down, 20);
            const float words = 34;
            var place = cell.Above(words, 12);
            var width = Math.Min(place.W, place.H * Wide);
            B.Tile("photo " + i, place.Inset((place.W - width) / 2, 0), photo.Name, "", () => Enter("photo:" + photo.Name));
            var seen = photo.Seen switch { OldPhotosSeen.Private => ", private", OldPhotosSeen.Friends => ", friends only", _ => "" };
            B.Word("cheers " + i, cell.Foot(words), OldPhotosText.Count(photo.Cheers, "cheer", "cheers") + seen, 26, OldWatchUi.Align.Middle, shrink: 20,
                color: photo.Seen == OldPhotosSeen.Public ? OldPaint.White : OldPaint.Heading);
        }
    }

    private void NoneYet(Box all, string says)
    {
        var at = all.Top(Math.Min(all.H, 420));
        B.Word("message", at.Above(90), says, 36, OldWatchUi.Align.Middle, wrap: true, shrink: 26);
        TakeKey(at.Foot(90).Inset(350, 0));
    }

    protected virtual void TakeKey(Box at) => B.Key("take", at, "Take a photo", () =>
    {
        if (Photos.NoCamera is { } why) Say(why);
        else Do("", Photos.TakeOutCamera, "");
    }, OldPaint.Main, size: at.H > 70 ? 34 : 28, detail: at.H > 70 ? Photos.NoCamera ?? "" : "", icon: OldIcons.Camera);

    // ── One photo ──

    private void Details(Box all, OldPhotosPhoto photo)
    {
        Title("Photo Details");
        const float width = 736, height = width / Wide;
        var top = all.Top(height);
        B.Tile("photo", top.Left(width), photo.Name, "", () => Enter("full:" + photo.Name));
        Around(top.RightOf(width, 36), photo);

        var line = all.Below(height, 18).Top(42);
        B.Word("cheers", line.Left(560), Cheers(photo), 28, shrink: 20);
        B.Word("seen", line.RightOf(560), Seen(photo), 28, OldWatchUi.Align.Right, shrink: 20, color: OldPaint.Heading);

        var name = photo.Name;
        var keys = all.Below(height + 60, 16);
        if (keys.H > 248) keys = keys.Top(248);
        var i = 0;
        Box Next() => keys.Cell(i++, 4, 2);
        var last = keys.Cell(7, 4, 2);
        const float size = 32;
        B.Key("cheer", Next(), "Cheer", () => Do("", done => Photos.SetCheered(name, !photo.Cheered, done), photo.Cheered ? "Uncheered photo!" : "Cheered photo!"),
            photo.Cheered ? OldPaint.Main : OldPaint.Tool, size);
        B.Key("print", Next(), "Print Photo", () =>
        {
            if (photo.NoPrint is { } why) Say(why);
            else Do("Printing…", done => Photos.Print(name, done), "Printed!");
        }, OldPaint.Tool, size);
        if (photo.MayUseAsPicture) B.Key("use", Next(), "Set Profile", () => Enter("picture:" + name), OldPaint.Go, size, detail: "Your profile picture");
        if (photo.MayShare) B.Key("share", Next(), "Share Photo", () => Do("", done => Photos.Share(name, done), ""), OldPaint.Tool, size);
        if (photo.People.Count > 0) B.Key("people", Next(), "In This Photo", () => Enter("people:" + name), OldPaint.Go, size, detail: OldPhotosText.Count(photo.People.Count, "player", "players"));
        if (photo.Mine)
        {
            var hide = photo.Seen != OldPhotosSeen.Private;
            void Change() => Do("", done => Photos.SetPublic(name, !hide, done), hide ? "Changed photo to private" : "Changed photo to public");
            B.Key("seen by", Next(), hide ? "Make Private" : "Make Public", () =>
            {
                if (!hide) Confirm("Are you sure you want to make this photo public?\nEveryone can see it then, on your profile, in the feed and in the room it's from.", "Make Public", Change);
                else Change();
            }, OldPaint.Tool, size, detail: hide ? "So only you can see it" : "So everyone can see it");
            B.Key("delete", last, "Delete", () => Confirm("Are you sure you want to delete this photo?", "Delete",
                () => Do("Deleting…", done => Photos.Delete(name, done), "Photo deleted", Leave), danger: true), OldPaint.Danger, size);
        }
        else B.Key("report", last, "Report", () => OldMenus.Open("report", "photo:" + name), OldPaint.Danger, size);
    }

    /// <summary>Back to where the photo was opened, or to the photos if that
    /// was another menu.</summary>
    private void Leave()
    {
        var from = View;
        Back();
        if (View == from) Go("mine");
    }

    /// <summary>Who took it, when, and where.</summary>
    private void Around(Box at, OldPhotosPhoto photo)
    {
        const float face = 84;
        if (photo.Taker is { } taker)
        {
            B.Tile("taker", at.Top(face).Left(face), taker.Picture, "", () => OldMenus.Open("profile", taker.Id.ToString()));
            var words = at.Top(face).RightOf(face, 20);
            B.Word("taker name", words.Top(46), taker.Name, 32, shrink: 20);
            B.Word("taker username", words.Foot(36), "@" + taker.Username, 24, shrink: 20);
        }
        B.Word("when", at.Below(face, 10).Top(36), photo.When, 26, shrink: 20);
        var keys = at.Below(face + 46, 18);
        var i = 0;
        void Lead(string id, string over, string? name, string menu, string arg)
        {
            if (name is not null) B.Key(id, keys.Row(i++, 3, 24), name, () => OldMenus.Open(menu, arg), OldPaint.Go, 28, detail: over, over: true);
        }
        Lead("room", "Taken in", photo.Room is null ? null : "^" + photo.Room, "room", photo.RoomId);
        Lead("event", "At the event", photo.Event, "events", photo.EventId);
        Lead("club", "With the club", photo.Club, "clubs", photo.ClubId);
        if (i == 0 && photo.SomewherePrivate) B.Word("somewhere", keys.Top(70), "Taken in a private room", 26, wrap: true, shrink: 20);
    }

    private static string Cheers(OldPhotosPhoto photo)
    {
        var others = photo.Cheers - 1;
        if (photo.Cheers <= 0) return "No cheers yet";
        if (!photo.Cheered) return $"{OldPhotosText.Short(photo.Cheers)} cheered";
        return others <= 0 ? "You cheered" : $"You and {OldPhotosText.Short(others)} {(others == 1 ? "other" : "others")} cheered";
    }

    private static string Seen(OldPhotosPhoto photo) => photo.Seen switch
    {
        OldPhotosSeen.Private => photo.Mine ? "Only you can view this photo" : "This photo is private",
        OldPhotosSeen.Friends => "Only friends can view this photo",
        _ => "Everyone can view this photo",
    };

    /// <summary>As on the old photo page: nothing but the photo.</summary>
    protected void Full(Box all, string picture)
    {
        Title("Photo");
        var width = Math.Min(1152, all.H * Wide);
        B.Picture("full", new(all.X + (all.W - width) / 2, all.Y + (all.H - width / Wide) / 2, width, width / Wide), picture);
    }

    private void People(Box all, OldPhotosPhoto photo)
    {
        Title("Players in This Photo");
        const float high = 100;
        var list = all.Above(ToolHeight, 20);
        var down = (int)((list.H + 22) / (high + 22));
        var first = Pages("people", all.Foot(ToolHeight), photo.People.Count, 2 * down) * 2 * down;
        for (var i = 0; i < 2 * down && first + i < photo.People.Count; i++)
        {
            var person = photo.People[first + i];
            PersonRow("person " + i, (list with { H = down * (high + 22) - 22 }).Cell(i, 2, down, 22), person.Picture, person.Name, "@" + person.Username, () => OldMenus.Open("profile", person.Id.ToString()));
        }
        if (photo.People.Count == 0) Middle(list, "No one is in this photo.");
    }

    private void ProfilePicture(Box all, OldPhotosPhoto photo)
    {
        Title("Profile Picture");
        Decide(all, photo.Name, "The middle of the photo becomes your profile picture.", Back,
            () => Do("Saving…", done => Photos.UseAsPicture(photo.Name, done), "Profile updated!", Back));
    }

    /// <summary>A photo, with Cancel and Confirm below, as the camera has it.</summary>
    protected void Decide(Box all, string picture, string says, Action cancel, Action confirm)
    {
        var at = all.Above(90, 24);
        if (says.Length > 0)
        {
            B.Word("says", at.Foot(44), says, 30, OldWatchUi.Align.Middle, shrink: 22);
            at = at.Above(44, 14);
        }
        var width = Math.Min(at.W, at.H * Wide);
        B.Picture("chosen", at.Inset((at.W - width) / 2, (at.H - width / Wide) / 2), picture);
        var keys = all.Foot(90).Inset(300, 0);
        B.Key("cancel", keys.Part(0, 2, 50), "Cancel", cancel, OldPaint.Go);
        B.Key("confirm", keys.Part(1, 2, 50), "Confirm", confirm, OldPaint.Main);
    }
}
