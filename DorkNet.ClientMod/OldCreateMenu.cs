// The Create page on the old watch: pick a base room and make a copy of it,
// and find the rooms made before.
//
// The two tabs, their grids of eight and the copy page are the old ones of
// 2022. Search, sorting, who made a room, its state, and the other tabs came
// with the new watch.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DorkNet.ClientMod;

internal enum OldCreateList { Base, Mine, Learn, Tutorials, Building, Circuits }

/// <summary>What the game says about a room: who may see it, or that the
/// moderators have it.</summary>
internal enum OldCreateState { Private, Public, Unlisted, Pending, InReview, Closed, Deleting }

/// <param name="Name">Without the ^.</param>
/// <param name="Creator">Username, without the @.</param>
/// <param name="Friends">How many friends are in it right now.</param>
/// <param name="Works">False for a room this device can't open.</param>
internal sealed record OldCreateRoom(long Id, string Name, string? Picture, string Creator, OldCreateState State, DateTime Created, int Friends = 0, bool Works = true);

/// <summary>What the Create page needs from the game. A problem is a text for
/// the player, or null when all is well.</summary>
internal interface IOldCreateData
{
    /// <summary>With every drawing: looks after what is still going on. Gives
    /// what the game has to say, once.</summary>
    string? Update();
    /// <summary>The page isn't on show any more.</summary>
    void Close();

    /// <summary>The rooms in the game's own order, null while loading or when
    /// that failed.</summary>
    IReadOnlyList<OldCreateRoom>? Rooms(OldCreateList list);
    /// <summary>Why a list didn't load.</summary>
    string? Problem(OldCreateList list);
    void Refresh(OldCreateList list);

    /// <summary>Any room, for a copy asked for from another page; null while
    /// loading.</summary>
    OldCreateRoom? Room(long id);
    /// <summary>Why it didn't load.</summary>
    string? RoomProblem(long id);
    void RetryRoom(long id);
    /// <summary>Why the player can't copy this room.</summary>
    string? CantCopy(long id);
    /// <summary>A name the game makes up, or nothing if it can't.</summary>
    string SuggestName(long id);
    /// <summary>Copies a room, and takes the player there. Hears the problem,
    /// or the new room's id and the name it got.</summary>
    void Create(long from, string name, Action<string?, long, string> done);

    /// <summary>Whether there is a page for a room's settings.</summary>
    bool HasRoomSettings { get; }

    /// <summary>Whether Creator Academy is switched on.</summary>
    bool Academy { get; }
    /// <summary>Why the player can't go to the academy's own room.</summary>
    string? CantGoToAcademy { get; }
    void GoToAcademy(Action<string?> done);
}

/// <summary>Args: "" or "base", "mine", "academy", "search:words" (in My
/// Rooms), "copy:room id".</summary>
internal sealed class OldCreateMenu : OldMenu
{
    private const float TabsHeight = 70, PagingHeight = 80, PageArrow = 120, SideKey = 200, Space = 18, CardGap = 28, CardWords = 102, CardHeight = 296;
    private const int Columns = 4, MostDots = 12, LongestName = 128, OneLine = 19;

    private static readonly string[] Orders = { "Newest", "Oldest", "Name (A - Z)", "Name (Z - A)" };
    private static readonly (OldCreateList List, string Name)[] Lessons =
    {
        (OldCreateList.Learn, "Learn to Create"), (OldCreateList.Tutorials, "Creation Tutorials"),
        (OldCreateList.Building, "Building Tutorials"), (OldCreateList.Circuits, "Circuits Tutorials"),
    };

    private readonly IOldCreateData _data;
    private readonly Dictionary<string, int> _page = new();
    private readonly Dictionary<OldCreateList, int> _order = new();
    private string _words = "";
    private string? _writeWords, _writeName;
    private OldCreateList _lesson = OldCreateList.Learn;
    private OldCreateRoom? _from, _made;
    private string _asked = "", _refused = "", _refusedName = "";
    private bool _creating, _going;

    public OldCreateMenu(IOldCreateData data) => _data = data;

    protected override string Start(string arg)
    {
        _page.Clear();
        if (arg.StartsWith("copy:") && long.TryParse(arg[5..], out var id))
        {
            BeginCopy(null);
            return "copy:" + id;
        }
        if (arg.StartsWith("search:"))
        {
            _writeWords = arg[7..];
            return "mine search";
        }
        return arg is "mine" or "academy" ? arg : "base";
    }

    protected override void Closed() => _data.Close();

    protected override void Draw(Box all)
    {
        if (_data.Update() is { } message) Say(message);
        if (View.StartsWith("copy:")) Copy(all, long.Parse(View[5..]));
        else if (View.StartsWith("sort:")) Sort(all, View == "sort:base" ? OldCreateList.Base : OldCreateList.Mine);
        else if (View == "made" && _made is { } made) Made(all, made);
        else if (View == "academy" && _data.Academy) Academy(all);
        else Rooms(all, View.StartsWith("mine") ? OldCreateList.Mine : OldCreateList.Base);
    }

    // ── The tabs ──

    private void Tabs(Box row, string open)
    {
        var tabs = new List<(string Id, string Name, float Width, Action Press)>
        {
            ("base", "Base Rooms", 1, () => Go("base")),
            ("mine", "My Rooms", 1, () => Go("mine")),
            ("events", "My Events", 1, () => OldMenus.Open("events", "mine")),
            ("clubs", "My Clubs", 1, () => OldMenus.Open("clubs", "mine")),
        };
        if (_data.Academy) tabs.Add(("academy", "Creator Academy", 1.4f, () => Go("academy")));

        var unit = (row.W - Gap * (tabs.Count - 1)) / tabs.Sum(tab => tab.Width);
        foreach (var (id, name, width, press) in tabs)
        {
            B.Key("tab " + id, row.Left(unit * width), name, press, id == open ? OldPaint.Main : OldPaint.Go, size: 32);
            row = row.RightOf(unit * width);
        }
    }

    // ── Base Rooms and My Rooms ──

    private void Rooms(Box all, OldCreateList list)
    {
        var tab = list == OldCreateList.Base ? "base" : "mine";
        var searching = View.EndsWith(" search");
        Title("Create");
        Tabs(all.Top(TabsHeight), tab);
        var body = all.Below(TabsHeight, Space).Inset(25, 0);

        if (searching)
        {
            SearchRow(body.Top(ToolHeight), list);
            body = body.Below(ToolHeight, Space);
        }

        if (_data.Rooms(list) is not { } rooms)
        {
            NotThere(body, list, list == OldCreateList.Base ? "the base rooms" : "your rooms");
            return;
        }
        if (rooms.Count == 0)
        {
            if (list == OldCreateList.Mine) NoRooms(body);
            else Middle(body, "There are no base rooms right now. Try again later.");
            return;
        }

        var shown = Sorted(list, searching && _words.Length > 0
            ? rooms.Where(room => room.Name.Contains(_words, StringComparison.OrdinalIgnoreCase)) : rooms).ToList();
        var foot = body.Foot(PagingHeight);
        var grid = body.Above(PagingHeight, Space);
        if (shown.Count == 0) Middle(grid, "Nada! Looks like nothing matches what you're looking for. Try some other keywords.");

        var page = Paging(foot.Inset(SideKey + Gap, 0), shown.Count, Columns * 2);
        if (!searching) B.Key("search", foot.Left(SideKey), "Search", () => BeginSearch(tab), icon: OldIcons.Search, size: 30);
        B.Key("sort", foot.End(SideKey), "Sort", () => Enter("sort:" + tab), size: 30,
            detail: _order.TryGetValue(list, out var order) ? Orders[order] : "");
        Cards(grid, 2, shown, page, list);
    }

    private void SearchRow(Box row, OldCreateList list)
    {
        var id = "words " + list;
        var words = B.Field(id, row.LeftOf(ArrowWidth), list == OldCreateList.Base ? "Search for rooms..." : "Search for your rooms...");
        if (_writeWords is not null)
        {
            B.SetField(id, words = _writeWords);
            _writeWords = null;
        }
        words = words.Trim().TrimStart('^');
        if (words != _words)
        {
            _words = words;
            _page.Remove(View);
        }
        B.Key("clear", row.End(ArrowWidth), "", () => _writeWords = "", icon: OldIcons.Close, usable: words.Length > 0);
    }

    private void BeginSearch(string tab)
    {
        _writeWords = "";
        _page.Remove(tab + " search");
        Enter(tab + " search");
    }

    private IEnumerable<OldCreateRoom> Sorted(OldCreateList list, IEnumerable<OldCreateRoom> rooms) => _order.GetValueOrDefault(list, -1) switch
    {
        0 => rooms.OrderByDescending(room => room.Created),
        1 => rooms.OrderBy(room => room.Created),
        2 => rooms.OrderBy(room => room.Name, StringComparer.OrdinalIgnoreCase),
        3 => rooms.OrderByDescending(room => room.Name, StringComparer.OrdinalIgnoreCase),
        _ => rooms,
    };

    private void NoRooms(Box body)
    {
        var at = body.Inset(120, 0);
        B.Word("none", at with { H = at.H * 0.5f }, "You haven't made any rooms yet. Pick a base room, and your own copy of it shows up here.", 36,
            OldWatchUi.Align.Middle, wrap: true, shrink: 26);
        B.Key("create first", (at with { Y = at.Y + at.H * 0.55f }).Inset(280, 0).Top(90), "Create New Room", () => Go("base"), OldPaint.Main);
    }

    private void NotThere(Box body, OldCreateList list, string what) =>
        NotThere(body, what, _data.Problem(list), () => _data.Refresh(list));

    private void NotThere(Box body, string what, string? problem, Action again)
    {
        if (problem is null)
        {
            Middle(body, $"Getting {what}...");
            return;
        }
        var at = body.Inset(120, 0);
        B.Word("failed", at with { H = at.H * 0.5f }, $"{char.ToUpper(what[0])}{what[1..]} didn't load. {problem}", 36, OldWatchUi.Align.Middle, wrap: true, shrink: 26);
        B.Key("again", (at with { Y = at.Y + at.H * 0.55f }).Inset(330, 0).Top(90), "Try Again", again, icon: OldIcons.Refresh);
    }

    private void Cards(Box grid, int rows, IReadOnlyList<OldCreateRoom> rooms, int page, OldCreateList list)
    {
        for (var i = 0; i < Columns * rows && page * Columns * rows + i < rooms.Count; i++)
        {
            var room = rooms[page * Columns * rows + i];
            var row = grid.Row(i / Columns, rows, CardGap);
            Card($"card {i}", row.Part(i % Columns, Columns, 50), room, list);
        }
    }

    /// <summary>The old card: a plate, the picture to press, the name. Who
    /// made it and its state are new, in the place the name had left.</summary>
    private void Card(string id, Box at, OldCreateRoom room, OldCreateList list)
    {
        B.Panel(id + " plate", at);
        var inside = at.Inset(10, 0).Above(6, 0);
        var picture = inside.Above(CardWords, 8);
        var words = inside.Foot(CardWords);
        var usable = list != OldCreateList.Base || room.Works;
        B.Tile(id, picture, room.Picture, "^" + room.Name, () => Pick(room, list), usable);

        var last = list == OldCreateList.Mine ? State(room) : usable ? "" : "Not on this device yet";
        var name = words.Top(last.Length > 0 ? 50 : 66);
        B.Word(id + " name", name, InTwo("^" + room.Name), 27, OldWatchUi.Align.Middle, wrap: true, shrink: 20);
        B.Word(id + " creator", (words with { Y = name.Bottom }).Top(26), room.Creator.Length > 0 ? "@" + room.Creator : "", 22, OldWatchUi.Align.Middle, shrink: 20);
        if (last.Length > 0)
            B.Word(id + " state", (words with { Y = name.Bottom + 26 }).Top(26), last, 22, OldWatchUi.Align.Middle, shrink: 20,
                color: room.State >= OldCreateState.Pending || !usable ? OldPaint.Heading : OldPaint.White);
    }

    /// <summary>A long name on two lines, parted before a capital like the new
    /// watch does; it has no spaces to part it at.</summary>
    private static string InTwo(string name)
    {
        if (name.Length <= OneLine) return name;
        var best = 0;
        for (var i = 2; i < name.Length - 1; i++)
        {
            var parts = char.IsUpper(name[i]) && !char.IsUpper(name[i - 1]) || name[i - 1] is '_' or '-' or '.';
            if (parts && Math.Abs(i - name.Length / 2) < Math.Abs(best - name.Length / 2)) best = i;
        }
        return best == 0 ? name : name[..best] + "\n" + name[best..];
    }

    private static string State(OldCreateRoom room)
    {
        var state = room.State switch
        {
            OldCreateState.Public => "Public",
            OldCreateState.Unlisted => "Unlisted",
            OldCreateState.Pending => "Waiting for approval",
            OldCreateState.InReview => "Under review",
            OldCreateState.Closed => "Closed by moderators",
            OldCreateState.Deleting => "Being deleted",
            _ => "Private",
        };
        return room.Friends == 0 || room.State >= OldCreateState.Pending ? state : $"{state}, {room.Friends} {(room.Friends == 1 ? "friend" : "friends")} in";
    }

    private void Pick(OldCreateRoom room, OldCreateList list)
    {
        if (list != OldCreateList.Base)
        {
            OldMenus.Open("room", room.Id.ToString());
            return;
        }
        BeginCopy(room);
        Enter("copy:" + room.Id);
    }

    /// <summary>The old way to turn pages: wide arrows and a dot for each
    /// page. Too many pages for dots are counted.</summary>
    private int Paging(Box row, int count, int perPage)
    {
        var view = View;
        var pages = Math.Max(1, (count + perPage - 1) / perPage);
        var page = Math.Clamp(_page.GetValueOrDefault(view), 0, pages - 1);
        if (pages == 1) return page;
        B.Key("page back", row.Left(PageArrow), "", () => _page[view] = page - 1, icon: OldIcons.Left, usable: page > 0);
        B.Key("page next", row.End(PageArrow), "", () => _page[view] = page + 1, icon: OldIcons.Right, usable: page < pages - 1);
        if (pages > MostDots)
        {
            B.Word("page", row.Inset(PageArrow + 10, 0), $"{page + 1} / {pages}", 32, OldWatchUi.Align.Middle);
            return page;
        }
        const float dot = 16, step = 34;
        var x = row.X + (row.W - step * (pages - 1) - dot) / 2;
        for (var i = 0; i < pages; i++)
            B.Panel("dot " + i, new(x + i * step, row.Y + (row.H - dot) / 2, dot, dot), OldPaint.White, i == page ? 1 : 0.3f);
        return page;
    }

    private void Sort(Box all, OldCreateList list)
    {
        Title("Sort By");
        var at = all.Inset(330, 0) with { Y = all.Y + 110, H = 4 * 96 + 3 * Gap };
        for (var i = 0; i < Orders.Length; i++)
        {
            var order = i;
            B.Key("order " + i, at.Row(i, Orders.Length), Orders[i], () =>
            {
                _order[list] = order;
                _page.Clear();
                Back();
            }, _order.GetValueOrDefault(list, -1) == i ? OldPaint.Main : OldPaint.Go);
        }
    }

    // ── A copy of a room ──

    private void BeginCopy(OldCreateRoom? room)
    {
        _from = room;
        _writeName = room is null ? null : _data.SuggestName(room.Id);
        (_refused, _refusedName) = ("", "");
    }

    private void Copy(Box all, long id)
    {
        Title("Create New Room");
        if (_from?.Id != id)
        {
            if (_data.Room(id) is not { } room)
            {
                NotThere(all, "the room", _data.RoomProblem(id), () => _data.RetryRoom(id));
                return;
            }
            BeginCopy(room);
        }
        var source = _from!;
        var at = all.Inset(30, 0);
        B.Word("about", at.Inset(60, 0).Top(at.H * 0.36f), $"This will create a new, private copy of ^{source.Name} with you as the owner.", 40,
            OldWatchUi.Align.Middle, wrap: true, shrink: 30);

        var form = at with { Y = at.Y + at.H * 0.38f };
        B.Word("ask", form.Top(50), "Enter a new ^name", 34, OldWatchUi.Align.Middle);
        var name = B.Field("name", (form with { Y = form.Y + 62 }).Top(84), "^name");
        if (_writeName is not null)
        {
            B.SetField("name", name = _writeName);
            _writeName = null;
        }
        name = name.Trim().TrimStart('^');

        var cant = _data.CantCopy(id);
        var wrong = cant ?? NameProblem(name) ?? (name == _refusedName && _refused.Length > 0 ? _refused : null);
        var info = _creating ? $"Creating ^{_asked}..." : name.Length == 0 && cant is null ? "" : wrong ?? "";
        B.Word("info", (form with { Y = form.Y + 160 }).Top(84), info, 30, OldWatchUi.Align.Middle, wrap: true, shrink: 22,
            color: _creating ? OldPaint.White : OldPaint.Heading);

        var keys = at.Foot(100).Inset(310, 0);
        B.Key("cancel", keys.Left(200), "Cancel", Leave, OldPaint.Go);
        B.Key("create", keys.End(200), "Create", () => Create(source, name), OldPaint.Main,
            usable: !_creating && cant is null && NameProblem(name) is null);
    }

    private void Leave()
    {
        var view = View;
        Back();
        if (View == view) Go("base"); // opened straight from another page
    }

    /// <summary>The game's own rules and words, and what to do about it.</summary>
    internal static string? NameProblem(string name)
    {
        if (name.Length < 2) return "^name too short! Use at least 2 characters.";
        if (name.Length > LongestName) return $"^name too long! Use at most {LongestName} characters.";
        if (Regex.IsMatch(name, @"[^a-zA-Z0-9_\.\-]")) return "^name contains invalid characters. Use letters, numbers, _ . and - only.";
        if (!char.IsLetterOrDigit(name[0]) || !char.IsLetterOrDigit(name[^1])) return "^name must start and end with a letter or number.";
        return null;
    }

    private void Create(OldCreateRoom source, string name)
    {
        if (_creating) return;
        (_creating, _asked, _refused, _refusedName) = (true, name, "", name);
        var view = View;
        _data.Create(source.Id, name, (problem, id, got) =>
        {
            _creating = false;
            if (problem is not null)
            {
                _refused = problem;
                if (View != view) Say(problem);
                return;
            }
            _made = source with { Id = id, Name = got, State = OldCreateState.Private };
            if (View == view) Swap("made");
            else Say($"^{got} is ready!"); // maybe long ago
        });
    }

    private void Made(Box all, OldCreateRoom room)
    {
        Title("Create New Room");
        var at = all.Inset(60, 0);
        var top = at.Top(at.H * 0.55f) with { Y = at.Y + 60 };
        B.Picture("made picture", top.Left(top.H * 1.278f), room.Picture);
        var words = top.RightOf(top.H * 1.278f, 50);
        B.Word("made name", words.Top(words.H * 0.4f), $"^{room.Name} is ready!", 44, wrap: true, shrink: 28);
        B.Word("made about", words.Below(words.H * 0.4f, 10), (room.Name == _asked ? "" : $"^{_asked} was taken, so it got this name. ")
            + "You're on your way there. It's private for now; you can change that in Room Settings.", 32, OldWatchUi.Align.TopLeft, wrap: true, shrink: 26);

        var (keys, settings) = (at.Foot(100), room.Id > 0 && _data.HasRoomSettings);
        var count = settings ? 3 : room.Id > 0 ? 2 : 1;
        B.Key("my rooms", keys.Part(0, count), "My Rooms", () => Go("mine"), OldPaint.Go);
        if (settings) B.Key("made settings", keys.Part(1, count), "Room Settings", () => OldMenus.Open("room-settings", room.Id.ToString()), OldPaint.Go);
        if (count > 1) B.Key("made room", keys.Part(count - 1, count), "Room Details", () => OldMenus.Open("room", room.Id.ToString()), OldPaint.Main);
    }

    // ── Creator Academy ──

    private void Academy(Box all)
    {
        Title("Create");
        Tabs(all.Top(TabsHeight), "academy");
        var body = all.Below(TabsHeight, Space).Inset(25, 0);

        var banner = body.Top(90);
        var cant = _data.CantGoToAcademy;
        B.Word("academy", banner.LeftOf(300).Top(50), "Learn to create your own experiences!", 34, shrink: 26);
        B.Word("academy more", banner.LeftOf(300).Foot(38), cant ?? "Visit the Creator Academy, or start with one of these rooms.", 26, shrink: 20,
            color: cant is null ? OldPaint.White : OldPaint.Heading);
        B.Key("academy go", banner.End(300), _going ? "Going..." : "Check It Out!", () =>
        {
            _going = true;
            _data.GoToAcademy(problem =>
            {
                _going = false;
                if (problem is not null) Say(problem);
            });
        }, OldPaint.Main, usable: cant is null && !_going);
        body = body.Below(90, Space);

        for (var i = 0; i < Lessons.Length; i++)
        {
            var list = Lessons[i].List;
            B.Key("lesson " + i, body.Top(ToolHeight).Part(i, Lessons.Length), Lessons[i].Name, () =>
            {
                _lesson = list;
                _page.Remove("academy");
            }, list == _lesson ? OldPaint.Main : OldPaint.Go, size: 28);
        }
        body = body.Below(ToolHeight, Space);

        if (_data.Rooms(_lesson) is not { } rooms) NotThere(body, _lesson, "the rooms");
        else if (rooms.Count == 0) Middle(body, "There are no rooms here yet.");
        else
        {
            // Two rows, or one with room for the arrows.
            var turns = rooms.Count > Columns * 2;
            var page = turns ? Paging(body.Foot(PagingHeight).Inset(SideKey + Gap, 0), rooms.Count, Columns) : 0;
            var grid = turns ? body.Above(PagingHeight, Space) : body;
            Cards(turns ? grid.Top(Math.Min(grid.H, CardHeight)) : grid, turns ? 1 : 2, rooms, page, _lesson);
        }
    }
}
