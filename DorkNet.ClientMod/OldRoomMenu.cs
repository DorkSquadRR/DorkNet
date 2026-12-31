// This Room and Room Details, laid out like the 2021 watch had them: picture,
// name, description and tags on top, below them the owners, the tools and the
// ways in. What rooms learned to do since then is in two more tabs, Photos and
// More.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed class OldRoomMenu : OldMenu
{
    private const float NoteHeight = 44, NoteGap = 10, MiddleHeight = 345, EditWidth = 102;
    private const int PhotosAcross = 4, PhotosDown = 2, PeopleDown = 5, SavesDown = 4, GridAcross = 3, GridDown = 4, TagsAcross = 4, TagsDown = 3, LongText = 500;

    private readonly IOldRoomData _data;
    private string _arg = "", _note = "";
    private float _height;
    private (bool Alone, bool Choose) _way;
    private bool _comfort = true, _newest, _gallery, _onlyMe, _busy;
    private string? _fill;
    private int _save;

    public OldRoomMenu(IOldRoomData data) => _data = data;

    protected override string Start(string arg)
    {
        (_arg, _busy, _newest, _gallery, _onlyMe, _comfort) = (arg, false, false, false, false, true);
        return "room";
    }

    protected override void Closed() => _data.Close();

    protected override void Draw(Box all)
    {
        // The line at the bottom is always kept free, so nothing jumps when
        // the menu has something to say.
        var telling = Math.Abs(_height - NoteHeight - NoteGap - all.H) < 1;
        if (!telling) _height = all.H;
        var page = all with { H = _height - NoteHeight - NoteGap };
        _note = "";
        if (_data.Room(_arg) is { } room) DrawView(page, room);
        else NoRoom(page);
        if (!telling && _note.Length > 0) B.Word("note", page.Below(page.H, NoteGap) with { H = NoteHeight }, _note, 28, OldWatchUi.Align.Middle, shrink: 20, color: OldPaint.Heading);
    }

    private void DrawView(Box page, OldRoom room)
    {
        var (view, part) = View.IndexOf(':') is var at and >= 0 ? (View[..at], View[(at + 1)..]) : (View, "");
        Title(view switch
        {
            "about" => "About This Room",
            "people" => part == "inventions" ? "Inventions" : "People",
            "events" => "Events",
            "similar" => "Similar Rooms",
            "saves" => "Restore Room",
            "edit" => "Edit Room",
            "warnings" => "Room Warning",
            "version" => "Load Room Version",
            "choose" => "Choose Subroom",
            "publish" => "Save Room",
            "picture" => "Room Picture",
            "game" => "Game Options",
            _ => room.IsHere ? "This Room" : "Room Details",
        });
        switch (view)
        {
            case "settings": SettingsTab(page, room); break;
            case "game": GameOptions(page, room); break;
            case "photos": Photos(page, room); break;
            case "more": More(page, room); break;
            case "about": About(page, room); break;
            case "people": People(page, room, part); break;
            case "events": Events(page, room); break;
            case "similar": Similar(page, room); break;
            case "saves": Saves(page, room); break;
            case "edit": Edit(page, room, part); break;
            case "warnings": Warnings(page, room); break;
            case "version": Version(page, room); break;
            case "choose": WhichInstance(page, room); break;
            case "publish": SaveHow(page, room); break;
            case "picture": Picture(page, room); break;
            default: Details(page, room); break;
        }
    }

    private void NoRoom(Box page)
    {
        Title(_arg.Length == 0 ? "This Room" : "Room Details");
        if (_data.Problem(_arg) is not { } problem) { Middle(page, "Loading the room…"); return; }
        Middle(page.Above(150), problem);
        B.Key("again", page.Foot(120).Inset(420, 20), "Try Again", () => _data.Reload(_arg), OldPaint.Main);
    }

    // ── The tabs ──

    /// <summary>The old row of tabs. None is picked on the first view; a
    /// picked one leads back to it, and so does Back.</summary>
    private Box RoomTabs(Box page, OldRoom room)
    {
        var tabs = new List<(string Name, string View, Action Press, bool Usable)>();
        void Page(string name, OldRoomPage to, bool usable = true) => tabs.Add((name, "", () => _data.OpenPage(to, room.Id), usable));
        void Tab(string name, string view) => tabs.Add((name, view, () =>
        {
            if (View == view) Back();
            else if (View == "room") Enter(view);
            else Swap(view);
        }, true));

        if (room.IsHere && room.IsRecRoyale) Page("Rec Royale", OldRoomPage.RecRoyale);
        Page("Comments", OldRoomPage.Comments, room.MaySeeComments);
        if (room.IsHere) Page("Scoreboard", OldRoomPage.Scoreboard);
        // Ours, next to Settings like on the new page; Playlist used to be here.
        if (room.IsHere && _data.VideoSuggestions() is { } waiting)
            tabs.Add((waiting == 0 ? "Video" : $"Video ({waiting})", "", _data.OpenVideo, true));
        if (room.MaySeeSettings) Tab("Settings", "settings");
        else if (HasGame(room)) Tab("Game Options", "game");
        if (room.ShowsPhotos || room.Gallery.Count > 0) Tab("Photos", "photos");
        Tab("More", "more");

        var row = page.Top(TabHeight);
        for (var i = 0; i < tabs.Count; i++)
        {
            var tab = tabs[i];
            var picked = tab.View.Length > 0 && (tab.View == View || tab.View == "settings" && View == "game");
            B.Key("tab " + tab.Name.Split(" (")[0], row.Part(i, tabs.Count), tab.Name, tab.Press, picked ? OldPaint.Main : OldPaint.Go, size: 30, usable: tab.Usable);
        }
        return page.Below(TabHeight);
    }

    private bool HasGame(OldRoom room) => room.IsHere && _data.Game() is not null;

    // ── The room ──

    private void Details(Box page, OldRoom room)
    {
        var body = RoomTabs(page, room);
        const float gap = 14;
        var top = body.Above(MiddleHeight, gap);
        var middle = body.Foot(MiddleHeight);

        var picture = top.Left(top.H);
        if (room.MayEdit) B.Tile("picture", picture, room.Picture, "Add a picture", () => Enter("picture"));
        else if (room.Picture is not null) B.Picture("picture shown", picture, room.Picture);
        else
        {
            B.Panel("no picture", picture);
            B.Word("no picture says", picture.Inset(20, 0), "No picture", 28, OldWatchUi.Align.Middle, shrink: 20);
        }
        var words = top.RightOf(top.H, 24);
        const float apart = 18;
        var high = words.H - 2 * apart;
        Line("name", words.Top(high * .27f), "^" + room.Name, 50, 28, false);
        Line("description", words.Below(high * .27f, apart).Top(high * .46f), Short(room.Description, 220), 28, 22, true);
        Line("tags", words.Foot(high * .27f), TagLine(room.Tags), 28, 20, false);

        // The columns keep the shares they had: 1323, 474 and 1323.
        const float between = 24, tools = 184;
        var side = (middle.W - 2 * between - tools) / 2;
        Owners(middle.Left(side), room);
        Tools(middle with { X = middle.X + side + between, W = tools }, room);
        WaysIn(middle.End(side), room);
        _note = Note(room);

        void Line(string what, Box row, string text, float size, float least, bool wrap)
        {
            var at = room.MayEdit ? row.LeftOf(EditWidth, 20) : row;
            if (text.Length > 0) B.Word(what, at, text, size, OldWatchUi.Align.Left, wrap: wrap, shrink: least);
            if (room.MayEdit) B.Key("edit " + what, row.End(EditWidth), "", () => BeginEdit(what, room), icon: OldIcons.Edit);
        }
    }

    /// <summary>As many tags as fit on a line; all are in About This Room.</summary>
    private static string TagLine(IReadOnlyList<string> tags)
    {
        const int most = 62;
        var (line, shown) = ("", 0);
        foreach (var tag in tags)
        {
            if (shown > 0 && line.Length + tag.Length + 3 > most) break;
            line += (shown++ > 0 ? "  #" : "#") + Short(tag, most);
        }
        return shown < tags.Count ? $"{line}  and {tags.Count - shown} more" : line;
    }

    private void Owners(Box at, OldRoom room)
    {
        B.Word("visits", at.Top(40).Left(at.W * .56f), "Visits: " + Count(room.Visits), 30, shrink: 22);
        if (room.FriendsHere.Count > 0)
            B.Word("friends", at.Top(40).End(at.W * .42f), room.FriendsHere.Count == 1 ? "1 friend here" : $"{room.FriendsHere.Count} friends here", 26, OldWatchUi.Align.Right, shrink: 20, color: OldPaint.Heading);
        B.Word("owners", (at with { Y = at.Y + 48 }).Top(34), "Owners", 28, shrink: 22);

        const float big = 150;
        var row = (at with { Y = at.Y + 92 }).Top(big);
        B.Tile("creator", row.Left(big), room.Creator.Picture, room.Creator.Name, () => Link("profile", room.Creator.Id));
        var words = row.RightOf(big);
        B.Word("creator name", words.Top(40), room.Creator.Name, 32, shrink: 20);
        if (room.MaySubscribe)
            B.Key("subscribe", (words with { Y = words.Y + 46 }).Top(64), room.Subscribed ? "Unsubscribe" : "Subscribe",
                () => _data.SetSubscribed(room.Creator.Id, !room.Subscribed, Told(room.Subscribed ? "Unsubscribed." : "Subscribed. You'll hear when they make something new.")),
                room.Subscribed ? OldPaint.Main : OldPaint.Tool);
        B.Word("subscribers", words.Foot(34), "Subscribers: " + Count(room.Subscribers), 26, shrink: 20);

        var foot = at.Foot(64);
        B.Key("owners all", foot.Part(0, 2), "See All Owners", () => Enter("people:owners"), OldPaint.Go, size: 27);
        B.Key("inventors", foot.Part(1, 2), "See Inventors", () => Enter("people:inventors"), OldPaint.Go, size: 27);
    }

    /// <summary>Copy, Restore and Save. Who can't restore or save has Share
    /// and Shop in their place.</summary>
    private void Tools(Box at, OldRoom room)
    {
        var tools = new List<(string Id, string Name, Action Press, bool Usable)> { ("copy", "Copy", () => Link("create", "copy:" + room.Id), room.MayCopy) };
        if (room.MayEdit)
        {
            tools.Add(("restore", "Restore", BeginRestore, room.MayRestore && !_busy));
            tools.Add(("save", room.IsMadeInStudio ? "Send to Studio" : "Save", () => Save(room), room.MaySave && !_busy));
        }
        else
        {
            tools.Add(("share", "Share", () => Share(room), room.MayShare));
            if (room.HasShop) tools.Add(("shop", "Shop", () => Shop(room), true));
        }
        const float high = 82, step = 110;
        for (var i = 0; i < tools.Count; i++)
            B.Key(tools[i].Id, new Box(at.X, at.Y + 14 + i * step, at.W, high), tools[i].Name, tools[i].Press, size: 32, usable: tools[i].Usable);
    }

    private void WaysIn(Box at, OldRoom room)
    {
        const float likes = 128, go = 130;
        var row = (at with { Y = at.Y + 14 }).Top(likes);
        B.Key("report", row.Part(0, 3), "Report", () => Link("report", "room:" + room.Id), OldPaint.Danger, size: 32, usable: room.MayReport);
        Like(1, "favorite", "Favorite", "Favorites: ", room.Favorites, room.Favorited, room.MayFavorite, _data.SetFavorited, "Added to your favorites.", "Removed from your favorites.");
        Like(2, "cheer", "Cheer", "Cheers: ", room.Cheers, room.Cheered, room.MayCheer, _data.SetCheered, "Cheered ^" + room.Name, "Uncheered ^" + room.Name);

        var ways = at.Foot(go + 20).Top(go);
        // An unpublished room has no public instances and just one private
        // one, so that is what one came for, unless one is in it.
        var may = room.WhyNot.Length == 0;
        var alone = may && (room.IsPublished || !room.IsHere);
        B.Key("private", ways.Left(ways.W * .46f), "Create Private", () => Travel(room, true, false), alone && !room.IsPublished ? OldPaint.Main : OldPaint.Go, size: 30,
            detail: !room.IsHere || !room.IsHerePrivately ? "" : room.IsPublished ? "New instance" : "You're in it", usable: alone);
        B.Key("go", ways.RightOf(ways.W * .46f), "Go To", () => Travel(room, false, false), room.IsPublished ? OldPaint.Main : OldPaint.Go, size: 40,
            detail: !room.IsPublished ? "Not published" : room.IsHere && !room.IsHerePrivately ? "Change instance" : room.Capacity > 0 ? $"Capacity: {room.Capacity}" : "", usable: may && room.IsPublished);

        void Like(int i, string id, string name, string counts, long count, bool on, bool usable, Action<string, bool, Action<string?>> set, string did, string undid)
        {
            var place = row.Part(i, 3);
            B.Key(id, place.Top(82), name, () => set(room.Id, !on, Told(on ? undid : did)), on ? OldPaint.Main : OldPaint.Tool, size: 32, usable: usable);
            B.Word(id + " count", place.Foot(38), counts + Count(count), 24, OldWatchUi.Align.Middle, shrink: 20);
        }
    }

    /// <summary>The line the old page had at the very bottom.</summary>
    private static string Note(OldRoom room)
    {
        if (room.WhyNot.Length > 0) return room.WhyNot;
        if (room.IsHere && room.IsDorm) return "You're in your dorm room! Make yourself at home!";
        if (room.IsHere && !room.IsPublished) return room.MayEdit ? "You're in an unpublished room. There can only be one instance of it." : "You're visiting an unpublished room. You have access only until you leave.";
        var contains = Themes(room);
        var says = room.ForMembers ? "For Rec Room Plus members. " : "";
        if (contains.Count > 0) return says + "Contains: " + string.Join(", ", contains.Take(3)) + (contains.Count > 3 ? $" and {contains.Count - 3} more" : "");
        return room.Warnings != OldRoomWarning.None ? says + "This room has a warning. It's in More, About This Room." : says;
    }

    private static List<string> Themes(OldRoom room)
    {
        var all = new List<string>();
        void Add(OldRoomWarning one, string says) { if (room.Warnings.HasFlag(one)) all.Add(says); }
        Add(OldRoomWarning.Scary, "Spooky/scary themes");
        Add(OldRoomWarning.Mature, "Mature themes");
        Add(OldRoomWarning.Flashing, "Bright/flashing lights");
        Add(OldRoomWarning.Motion, "Intense motion");
        Add(OldRoomWarning.Violence, "Gore/Violence");
        return all;
    }

    // ── Going there ──

    private void Travel(OldRoom room, bool alone, bool choose)
    {
        _way = (alone, choose);
        if (room.IsHere && !choose && alone == room.IsHerePrivately)
        {
            Confirm(alone ? "This will take you to a new private instance of this room." : "This will take you to a different public instance of this room.", "Go To", () => Leave(room));
            return;
        }
        if (!room.IsHere && (room.Warnings != OldRoomWarning.None || room.SwitchesToWalking)) Enter("warnings");
        else Leave(room);
    }

    private void Leave(OldRoom room)
    {
        if (_way.Choose) _data.ChooseSubroom(room.Id, _way.Alone);
        else if (room.HasNewerSave) Enter("version");
        else Depart(room, false);
    }

    private void Depart(OldRoom room, bool latest) =>
        Do($"Going to ^{room.Name}…", done => _data.GoTo(room.Id, _way.Alone, latest, room.SwitchesToWalking && _comfort, done), "");

    private void Warnings(Box page, OldRoom room)
    {
        var y = page.Y;
        Box Next(float height, float gap = 10) { var at = page with { Y = y, H = height }; y += height + gap; return at; }

        var themes = Themes(room);
        if (themes.Count > 0)
        {
            B.Word("contains", Next(60), $"^{room.Name} contains:", 38, shrink: 24);
            var grid = Next(136);
            for (var i = 0; i < themes.Count; i++) B.Word("theme " + i, grid.Cell(i, 2, 3, 6), "• " + themes[i], 32, shrink: 24);
        }
        if (room.Warnings.HasFlag(OldRoomWarning.Custom) && room.WarningNote.Length > 0)
            B.Word("creator says", Next(108), "Creator's note: " + Short(room.WarningNote, 260), 28, wrap: true, shrink: 22);
        if (room.Warnings.HasFlag(OldRoomWarning.Reports))
            B.Word("reports", Next(48), "This room receives a high number of reports for poor behavior.", 28, wrap: true, shrink: 22, color: OldPaint.Heading);
        if (room.SwitchesToWalking)
        {
            B.Word("walking", Next(72), $"^{room.Name} requires walking locomotion. Continuing will switch you to walking locomotion.", 28, wrap: true, shrink: 20);
            Toggle("comfort", Next(64), "Use Comfort Mode (recommended)", _comfort, on => _comfort = on);
        }
        var keys = page.Foot(100);
        B.Key("cancel", keys.Part(0, 2), "Cancel", Back, OldPaint.Danger);
        B.Key("continue", keys.Part(1, 2), "Continue", () => { Back(); Leave(room); }, OldPaint.Main);
    }

    private void Version(Box page, OldRoom room) => Either(page, $"What version of ^{room.Name} do you want to load?",
        "Latest Save", "Only owners can load it", () => { Back(); Depart(room, true); },
        "Published", "What everyone else sees", () => { Back(); Depart(room, false); });

    private void WhichInstance(Box page, OldRoom room) => Either(page, $"Do you want to go to a public subroom of ^{room.Name}, or a private one?",
        "Create Private", "Then pick a subroom", () => { Back(); Travel(room, true, true); },
        "Go To", "Then pick a subroom", () => { Back(); Travel(room, false, true); });

    /// <summary>A question with two answers; the usual one is at the end.</summary>
    private void Either(Box page, string question, string other, string aboutOther, Action pickOther, string usual, string aboutUsual, Action pickUsual)
    {
        B.Word("either", page.Top(page.H * .5f), question, 40, OldWatchUi.Align.Middle, wrap: true, shrink: 28);
        var keys = page.Below(page.H * .5f).Top(120);
        B.Key("other", keys.Part(0, 2), other, pickOther, OldPaint.Go, detail: aboutOther);
        B.Key("usual", keys.Part(1, 2), usual, pickUsual, OldPaint.Main, detail: aboutUsual);
    }

    // ── Settings, and the game ──

    private readonly record struct GridKey(string Id, string Name, Action Press, bool Usable = true, string Detail = "");

    private void Shop(OldRoom room) => Link("room-shop", room.Id);

    private void Grid(Box at, IReadOnlyList<GridKey> keys)
    {
        for (var i = 0; i < keys.Count; i++)
            B.Key(keys[i].Id, at.Cell(i, GridAcross, GridDown), keys[i].Name, keys[i].Press, size: 34, detail: keys[i].Detail, usable: keys[i].Usable);
    }

    private void SettingsTab(Box page, OldRoom room)
    {
        var body = RoomTabs(page, room);
        void To(string part) => Link("room-settings", part.Length > 0 ? $"{room.Id}:{part}" : room.Id);
        var here = room.IsHere ? "" : "Go to the room first";
        Grid(body, new GridKey[]
        {
            new("publish", room.IsPublished ? "Unpublish Room" : "Publish Room", () => Publish(room), room.MayEdit && !room.IsDorm && !_busy, room.IsPublished ? "Everyone can find it" : "Only you can find it"),
            new("general", "General Setup", () => To(""), room.MayEdit),
            new("permissions", "Permissions", () => To("permissions"), room.MaySetPermissions, here),
            new("subrooms", "Subrooms", () => To("subrooms"), room.MayEdit),
            new("game options", "Game Options", () => Enter("game"), HasGame(room), here.Length > 0 ? here : HasGame(room) ? "" : "There is no game here"),
            new("roles", "Roles", () => To("roles"), room.MaySetRoles, here),
            new("bans", "Room Ban List", () => To("bans")),
            new("instances", "Room Instance Browser", () => _data.OpenPage(OldRoomPage.Instances, room.Id), room.MaySeeInstances),
            new("ai", "AI", () => To("ai"), room.MayEdit && room.IsHere, here),
            new("keys", "Keys", () => Shop(room), room.MayEdit),
        });
    }

    private void Publish(OldRoom room)
    {
        if (room.IsPublished) Confirm("Other players will not be able to join or find this room unless invited by an owner.", "Unpublish Room", () => Set(false), danger: true);
        else Confirm($"Everyone will be able to find and join ^{room.Name}.", "Publish Room", () => Set(true));
        void Set(bool on) => Do(on ? "Publishing the room…" : "Unpublishing the room…", done => _data.SetPublished(room.Id, on, done), on ? "Room published." : "Room unpublished.");
    }

    private void GameOptions(Box page, OldRoom room)
    {
        var body = RoomTabs(page, room);
        if (!HasGame(room) || _data.Game() is not { } game) { Middle(body, "There is no game in this room."); return; }

        B.Word("game says", body.Top(70), game.Running ? "A game is running." : "No game is running.", 36, OldWatchUi.Align.Middle, shrink: 24);
        var keys = new List<(string Id, string Name, string Detail, Action Press, bool Usable, int Color)>();
        if (game.Running) keys.Add(("end", "End Game", "For everyone", () => _data.EndGame(Told("Game ended.")), game.MayEnd, OldPaint.Tool));
        else keys.Add(("start", "Start Game", "For everyone", () => _data.StartGame(Told("Starting the game…")), game.MayStart, OldPaint.Main));
        if (game.Hazard is { } hazard) keys.Add(("hazard", "Hazard", "Disc back, 1 stroke", _data.Hazard, hazard, OldPaint.Tool));
        if (game.Bumpers is { } bumpers) keys.Add(("bumpers", "Bumpers", "For your turn", _data.Bumpers, bumpers, OldPaint.Tool));
        if (game.SwitchTeam is { } team) keys.Add(("team", "Switch Team", team ? "To the smaller team" : "The teams are even", _data.SwitchTeam, team, OldPaint.Tool));
        if (game.Revive is { } revive) keys.Add(("revive", "Revive", revive ? "Get back up" : "You're alive", _data.Revive, revive, OldPaint.Tool));
        var row = body.Below(70).Top(125);
        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            B.Key(key.Id, row.Part(i, Math.Max(3, keys.Count)), key.Name, key.Press, key.Color, detail: key.Detail, usable: key.Usable);
        }
        if (game.Running ? !game.MayEnd : !game.MayStart) _note = game.Running ? "You don't have permission to end this game." : "You can't start a game right now.";
    }

    // ── New since then ──

    private void More(Box page, OldRoom room)
    {
        var body = RoomTabs(page, room);
        var keys = new List<GridKey>
        {
            new("about", "About This Room", () => Enter("about"), true, room.Warnings != OldRoomWarning.None ? "With warnings" : ""),
            new("friends here", "Friends Here", () => Enter("people:friends"), room.FriendsHere.Count > 0, room.FriendsHere.Count == 0 ? "Nobody right now" : Several(room.FriendsHere)),
            new("choose", "Choose Subroom", () => { if (room.IsPublished) Enter("choose"); else Travel(room, true, true); }, room.MayChooseSubroom && room.WhyNot.Length == 0, room.MayChooseSubroom ? "" : "There is only one"),
            new("share room", "Share", () => Share(room), room.MayShare),
            new("meetup", "Create Meetup", () => Do("", _data.CreateMeetup, "Meetup created. The code is copied."), room.MayMeetUp, room.IsHere ? "" : "Go to the room first"),
            new("shop room", "Shop", () => Shop(room), room.HasShop, room.HasShop ? "" : "Nothing for sale"),
            new("events", "Events", () => Enter("events")),
            new("inventions", "Inventions", () => Enter("people:inventions")),
        };
        if (room.ShowsSimilar) keys.Add(new("similar", "Similar Rooms", () => Enter("similar")));
        if (room.Event is { } now) keys.Add(new("event", "This Event", () => Link("events", now.Id), true, Short(now.Name, 28)));
        if (room.MaySeeInstances && !room.MaySeeSettings) keys.Add(new("instances", "Room Instance Browser", () => _data.OpenPage(OldRoomPage.Instances, room.Id)));
        Grid(body, keys);
    }

    private static string Several(IReadOnlyList<OldRoomEntry> friends) => Short(friends[0].Name, 16) + (friends.Count > 1 ? $" and {friends.Count - 1} more" : "");

    private void About(Box page, OldRoom room)
    {
        var lines = new List<string>();
        if (Themes(room) is { Count: > 0 } themes) lines.Add("Contains: " + string.Join(", ", themes));
        if (room.Warnings.HasFlag(OldRoomWarning.Custom) && room.WarningNote.Length > 0) lines.Add("Creator's note: " + Short(room.WarningNote, 400));
        if (room.Warnings.HasFlag(OldRoomWarning.Reports)) lines.Add("This room receives a high number of reports for poor behavior.");
        if (room.ListensToVoice) lines.Add("Voice chat is moderated automatically.");
        if (room.ForMembers) lines.Add("This room is for Rec Room Plus members.");
        var tags = Math.Min(room.Tags.Count, TagsDown * TagsAcross);

        // What doesn't fit on one page gets the warnings on a second one.
        var isLong = lines.Count > 0 && lines.Sum(l => l.Length) + room.Description.Length + 25 * tags > 700;
        var turned = Pages("about", page.Top(ToolHeight), isLong ? 2 : 1, 1);
        B.Word("about name", page.Top(56).LeftOf(isLong ? 300 : 0), "^" + room.Name + (room.IsHere && room.Subroom.Length > 0 ? "." + room.Subroom : ""), 40, shrink: 24);
        B.Word("about counts", page.Below(56, 4).Top(40).LeftOf(isLong ? 300 : 0), $"Visits: {Count(room.Visits)}     Cheers: {Count(room.Cheers)}     Favorites: {Count(room.Favorites)}     Capacity: {room.Capacity}", 26, shrink: 20);

        var rest = page.Below(100, 14);
        if (tags > 0 && turned == 0)
        {
            const float between = 24;
            var rows = (tags + TagsAcross - 1) / TagsAcross;
            var at = rest.Top(rows * ToolHeight + (rows - 1) * between);
            for (var i = 0; i < tags; i++)
            {
                var tag = "#" + room.Tags[i];
                B.Key("tag " + i, at.Cell(i, TagsAcross, rows, between), tag, () => Link("rooms", "search:" + tag), OldPaint.Go, size: 28);
            }
            rest = rest.Below(at.H, 22);
        }
        if (lines.Count > 0 && (!isLong || turned == 1))
        {
            var high = isLong ? rest.H : lines.Sum(l => 34 * (1 + l.Length / 80));
            B.Word("about warnings", rest.Top(high), string.Join("\n", lines), 28, OldWatchUi.Align.TopLeft, wrap: true, shrink: 20, color: OldPaint.Heading);
            rest = rest.Below(high, 18);
        }
        if (turned == 0) B.Word("about text", rest, room.Description.Length > 0 ? room.Description : "The creator hasn't written anything about this room.", 30, OldWatchUi.Align.TopLeft, wrap: true, shrink: 20);
    }

    private void People(Box page, OldRoom room, string which)
    {
        var tabs = new[] { ("Owners", "owners"), ("Moderators", "moderators"), ("Inventors", "inventors"), ("Inventions", "inventions"), ("Friends Here", "friends") };
        for (var i = 0; i < tabs.Length; i++)
        {
            var (name, view) = tabs[i];
            B.Key("tab " + view, page.Top(TabHeight).Part(i, tabs.Length), name, () => Swap("people:" + view), view == which ? OldPaint.Main : OldPaint.Go, size: 30);
        }
        var body = page.Below(TabHeight);
        var list = which == "friends" ? room.FriendsHere : _data.People(room.Id, which);
        if (which != "friends" && Lost(body, room, which)) return;
        if (list is null) { Middle(body, "Loading…"); return; }
        if (list.Count == 0)
        {
            Middle(body, which switch
            {
                "moderators" => "This room has no moderators.",
                "inventors" or "inventions" => "There are no inventions in this room.",
                "friends" => "None of your friends are here right now.",
                _ => "The owners couldn't be loaded. Go back and try again.",
            });
            return;
        }
        Listed(body, list, 2, which == "inventions" ? "creations" : "profile", which == "inventions" ? "invention:" : "");
    }

    /// <summary>Rows with a picture, and pages to turn.</summary>
    private void Listed(Box body, IReadOnlyList<OldRoomEntry> list, int across, string menu, string before)
    {
        var each = across * PeopleDown;
        var foot = body.Foot(ToolHeight);
        B.Word("how many", foot.LeftOf(300), list.Count == 1 ? "1 in all" : $"{Count(list.Count)} in all", 28, shrink: 22);
        var page = Pages("list", foot, list.Count, each);
        var rows = body.Above(ToolHeight, 18);
        for (var i = 0; i < each && page * each + i < list.Count; i++)
        {
            var one = list[page * each + i];
            PersonRow("entry " + i, rows.Cell(i, across, PeopleDown, 24), one.Picture, one.Name, one.Detail, () => Link(menu, before + one.Id));
        }
    }

    private void Events(Box page, OldRoom room)
    {
        if (Lost(page, room, "events")) return;
        if (_data.Events(room.Id) is not { } events) { Middle(page, "Loading the events…"); return; }
        if (events.Count == 0) { Middle(page, "No events are planned in this room."); return; }
        Listed(page, events, 1, "events", "");
    }

    private void Similar(Box page, OldRoom room)
    {
        const int across = 3, down = 2;
        if (Lost(page, room, "similar")) return;
        if (_data.Similar(room.Id) is not { } rooms) { Middle(page, "Loading similar rooms…"); return; }
        if (rooms.Count == 0) { Middle(page, "No similar rooms were found."); return; }
        var turned = Pages("similar", page.Foot(ToolHeight), rooms.Count, across * down);
        var at = page.Above(ToolHeight, 16);
        for (var i = 0; i < across * down && turned * across * down + i < rooms.Count; i++)
        {
            var one = rooms[turned * across * down + i];
            RoomCard("similar " + i, at.Cell(i, across, down, 24), one.Picture, "^" + one.Name, one.Detail, () => Link("room", one.Id));
        }
    }

    private void Photos(Box page, OldRoom room)
    {
        var body = RoomTabs(page, room);
        var tools = body.Top(ToolHeight);
        var gallery = room.Gallery.Count > 0 && (_gallery || !room.ShowsPhotos);
        var x = tools.X;
        void Pick(string id, string name, float width, bool on, Action press, bool tool = false, object? icon = null)
        {
            B.Key(id, tools with { X = x, W = width }, name, press, on ? OldPaint.Main : tool ? OldPaint.Tool : OldPaint.Go, size: 28, icon: icon);
            x += width + Gap;
        }
        if (room.ShowsPhotos)
        {
            Pick("popular", "Popular", 170, !gallery && !_newest, () => (_newest, _gallery) = (false, false));
            Pick("new", "New", 130, !gallery && _newest, () => (_newest, _gallery) = (true, false));
        }
        if (room.Gallery.Count > 0) Pick("gallery", "Room Gallery", 230, gallery, () => _gallery = true);
        if (!gallery) Pick("only me", "Photos of Me", 230, _onlyMe, () => _onlyMe = !_onlyMe, tool: true);

        var at = body.Below(ToolHeight, 22);
        var photos = gallery ? room.Gallery.Select(name => new OldRoomPhoto(name, "", 0)).ToList() : _data.Photos(room.Id, _newest, _onlyMe);
        if (!gallery && Lost(at, room, "photos")) return;
        if (photos is null) { Middle(at, "Loading the photos…"); return; }
        if (photos.Count == 0) { Middle(at, _onlyMe ? "Looks like there's no photo of you here. It's selfie time!" : "Looks like no one took a photo here. Be the first!"); return; }

        const int each = PhotosAcross * PhotosDown;
        var turned = Pages(gallery ? "gallery" : $"photos {_newest} {_onlyMe}", tools, photos.Count, each,
            !gallery && _data.HasMorePhotos(room.Id, _newest, _onlyMe), () => _data.MorePhotos(room.Id, _newest, _onlyMe));
        for (var i = 0; i < each && turned * each + i < photos.Count; i++)
        {
            var photo = photos[turned * each + i];
            var place = at.Cell(i, PhotosAcross, PhotosDown, 20);
            if (gallery) B.Tile("photo " + i, place.ForPhoto(), photo.Name, "Loading…", () => Link("photos", photo.Name));
            else RoomCard("photo " + i, place, photo.Name, photo.Taker, photo.Cheers == 1 ? "1 cheer" : $"{Count(photo.Cheers)} cheers", () => Link("photos", photo.Name));
        }
    }

    // ── Restore, Save, Edit ──

    private void BeginEdit(string what, OldRoom room)
    {
        _fill = what switch { "name" => room.Name, "description" => room.Description, _ => string.Join(" ", room.OwnTags) };
        Enter("edit:" + what);
    }

    private void Edit(Box page, OldRoom room, string what)
    {
        var (says, hint) = what switch
        {
            "name" => ("Edit room name", "Enter a new ^name"),
            "description" => ("Edit room description", "What is there to do in your room?"),
            _ => ("Edit room tags. Put a space between them.", "Such as: pvp quest art"),
        };
        B.Word("edit says", page.Top(130), says, 34, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
        var text = OneField(page.Below(130), hint, "field " + what, lines: what == "description");
        Decide(page, "Save Changes", text.Length > 0 || what != "name", () => Do("Saving…", done =>
        {
            if (what == "name") _data.SetName(room.Id, text.TrimStart('^'), done);
            else if (what == "description") _data.SetDescription(room.Id, text, done);
            else _data.SetTags(room.Id, text.Split(new[] { ' ', ',', '#' }, StringSplitOptions.RemoveEmptyEntries), done);
        }, "Saved.", Back));
    }

    private string OneField(Box at, string label, string id, bool lines)
    {
        B.Word(id + " label", at.Top(44), label, 30, shrink: 22);
        var text = B.Field(id, at.Below(44, 8).Top(lines ? 220 : 80), label, _fill ?? "", lines ? LongText : 0, lines);
        if (_fill is { } start) B.SetField(id, text = start);
        _fill = null;
        return text.Trim();
    }

    /// <summary>Cancel and what one came for, at the bottom of a dialog.</summary>
    private void Decide(Box page, string yes, bool usable, Action act)
    {
        var keys = page.Foot(100).Inset(160, 0);
        B.Key("cancel", keys.Part(0, 2), "Cancel", Back, OldPaint.Danger);
        B.Key("yes", keys.Part(1, 2), yes, act, OldPaint.Main, usable: usable && !_busy);
    }

    private void Save(OldRoom room)
    {
        // The game asks this too; a room nobody else can load needs no answer.
        if (room.IsPublished && !room.IsMadeInStudio) Enter("publish");
        else Save(!room.IsMadeInStudio);
    }

    private void SaveHow(Box page, OldRoom room) => Either(page, $"Should everyone get this version of ^{room.Name} right away?",
        "Save and Publish", "Everyone gets it", () => { Back(); Save(true); },
        "Save Only", "Only owners can load it", () => { Back(); Save(false); });

    private void Save(bool publish)
    {
        if (_data.Game()?.Running == true)
            Confirm("You cannot save the room while the game is running. Would you like to stop the game and save?", "Save", () => Now(true));
        else Now(false);
        void Now(bool stop) => Do(stop ? "Waiting for the game to finish…" : "Saving the room…", done => _data.SaveRoom(stop, publish, done), "Room saved!");
    }

    private void BeginRestore()
    {
        _save = -1;
        Enter("saves");
    }

    private void Saves(Box page, OldRoom room)
    {
        if (Lost(page, room, "saves")) return;
        if (_data.Saves(room.Id) is not { } saves) { Middle(page, "Loading the saves…"); return; }
        var name = "^" + room.Name + (room.Subroom.Length > 0 ? "." + room.Subroom : "");
        B.Word("saves says", page.Top(84), saves.LastSaved.Length > 0 ? $"{name} was last saved at {saves.LastSaved}. Careful! Restoring will discard all unsaved changes." : $"{name} was never saved.", 28, OldWatchUi.Align.Middle, wrap: true, shrink: 20);

        const int each = 2 * SavesDown;
        var body = page.Below(84, 14).Above(90, 24);
        var foot = body.Foot(ToolHeight);
        var list = body.Above(ToolHeight, 18);
        if (saves.List.Count == 0) Middle(list, "This room has no saves yet.");
        var turned = Pages("saves", foot, saves.List.Count, each);
        if (_save < 0) _save = saves.List.ToList().FindIndex(s => s.Usable);
        for (var i = 0; i < each && turned * each + i < saves.List.Count; i++)
        {
            var index = turned * each + i;
            var save = saves.List[index];
            var about = (save.Published ? "Published, by " : save.Loaded ? "Loaded now, by " : "By ") + Short(save.By, 40);
            B.Key("save " + i, list.Cell(i, 2, SavesDown, 18), $"{save.Name} at {save.When}", () => _save = index, index == _save ? OldPaint.Main : OldPaint.Go, size: 28, detail: about, usable: save.Usable);
        }
        if (saves.List.Any(s => s.Published)) B.Word("saves hint", foot.LeftOf(300), "To change which version is public, go to Subrooms in Settings.", 24, shrink: 20);

        var keys = page.Foot(90);
        B.Key("cancel", keys.Part(0, 3), "Cancel", Back, OldPaint.Danger);
        B.Key("auto", keys.Part(1, 3), "Recover Auto Save", () => Restore(room, -1), detail: saves.AutoSaved.Length > 0 ? "From " + saves.AutoSaved : "There is none", usable: saves.AutoSaved.Length > 0 && !_busy, size: 30);
        B.Key("restore now", keys.Part(2, 3), "Restore", () => Restore(room, _save), OldPaint.Main, usable: _save >= 0 && _save < saves.List.Count && !_busy);
    }

    private void Restore(OldRoom room, int save)
    {
        if (_data.Game()?.Running == true)
            Confirm("You cannot restore the room while the game is running. Would you like to stop the game and restore?", "Restore", () => Now(true));
        else Now(false);
        void Now(bool stop) => Do(stop ? "Waiting for the game to finish…" : "Restoring the room…", done => _data.Restore(room.Id, save, stop, done), "Room restored.", Back);
    }

    private void Share(OldRoom room) => Do("", done => _data.Share(room.Id, done), "The link to this room is copied.");

    /// <summary>The room's picture is one of the photos taken in it.</summary>
    private void Picture(Box page, OldRoom room)
    {
        const int down = 3, each = PhotosAcross * down;
        B.Word("picture says", page.Top(ToolHeight).LeftOf(300), "Pick a photo that was taken in this room.", 30, shrink: 22);
        var at = page.Below(ToolHeight, 22);
        if (Lost(at, room, "photos")) return;
        if (_data.Photos(room.Id, true, false) is not { } photos) { Middle(at, "Loading the photos…"); return; }
        if (photos.Count == 0) { Middle(at, "There are no public photos of this room yet. Take one with the share camera, and make it public."); return; }
        var turned = Pages("picture", page.Top(ToolHeight), photos.Count, each, _data.HasMorePhotos(room.Id, true, false), () => _data.MorePhotos(room.Id, true, false));
        for (var i = 0; i < each && turned * each + i < photos.Count; i++)
        {
            var photo = photos[turned * each + i];
            B.Tile("photo " + i, at.Cell(i, PhotosAcross, down, 20).ForPhoto(), photo.Name, "Loading…",
                () => Do("Changing the picture…", done => _data.SetPicture(room.Id, photo.Name, done), "Picture changed.", Back));
        }
    }

    // ── Small things ──

    /// <summary>To another menu, if there is one to go to.</summary>
    private void Link(string menu, string arg)
    {
        if (_data.Leads(menu)) OldMenus.Open(menu, arg);
        else Say("This page isn't ready yet.");
    }

    /// <summary>In place of a list that can't be loaded.</summary>
    private bool Lost(Box at, OldRoom room, string list)
    {
        if (!_data.Failed(room.Id, list)) return false;
        Middle(at.Above(150), "This couldn't be loaded. Check your connection and try again.");
        B.Key("again", at.Foot(120).Inset(420, 20), "Try Again", () => _data.Retry(room.Id, list), OldPaint.Main);
        return true;
    }

    /// <summary>Starts something that takes a while; one at a time.</summary>
    private void Do(string during, Action<Action<string?>> start, string after, Action? then = null)
    {
        if (_busy) { Say("One moment. The last thing isn't done yet."); return; }
        _busy = true;
        if (during.Length > 0) Say(during);
        var from = View;
        start(problem =>
        {
            _busy = false;
            if (problem is null && then is not null && View == from) then();
            if ((problem ?? after) is { Length: > 0 } says) Say(says);
        });
    }

    private Action<string?> Told(string after) => problem => Say(problem ?? after);

    private static string Short(string text, int most) => text.Length <= most ? text : text[..(most - 1)].TrimEnd() + "…";

    /// <summary>999 as it is, then 1.2k, 15k, 3.4M.</summary>
    private static string Count(long n) => n switch
    {
        < 1000 => n.ToString(),
        < 10_000 => (n / 100 / 10.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "k",
        < 1_000_000 => n / 1000 + "k",
        < 10_000_000 => (n / 100_000 / 10.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "M",
        _ => n / 1_000_000 + "M",
    };
}
