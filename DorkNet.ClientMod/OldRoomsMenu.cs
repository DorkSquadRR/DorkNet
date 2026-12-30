// "Play" on the old watch: rooms to browse, as it was in 2021, with what the
// new page added since.
//
// The six tabs are the old ones. "More" holds the lists the old page didn't
// have; Hot and New keep their filters; Search got a sort order and tags.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

/// <summary>A room on a card. <paramref name="Maker"/> is an account.
/// <paramref name="Club"/>: it's the clubhouse of this club, and has its name.</summary>
internal sealed record OldRoomsRoom(long Id, string Name, long Maker, string? Picture, bool Original = false,
    int Cheers = 0, DateTime Created = default, IReadOnlyList<string>? Tags = null, long Club = 0);

/// <summary>Staff's lists of rooms: the old page's moods.</summary>
internal sealed record OldRoomsMood(long Id, string Name, string About, string? Picture, int Rooms);

/// <summary>What there is so far. Items null while it's loading; a problem
/// if it didn't load, in words for the player.</summary>
internal sealed record OldRoomsList<T>(IReadOnlyList<T>? Items, bool More = false, string? Problem = null);

/// <summary>Which rooms: a list by its name, or with <see cref="Words"/> or
/// <see cref="Tags"/> the ones that match. Tags have no "#", a space between them.</summary>
internal sealed record OldRoomsAsk(string List, string Words = "", string Tags = "", OldRoomsSort Sort = OldRoomsSort.Hot);

/// <summary>In the game's own order.</summary>
internal enum OldRoomsSort { Newest, Oldest, NameAToZ, NameZToA, Hot }

/// <summary>What the menu needs from the game. Asking for a list again costs
/// nothing: the first time loads it, after that it's what came.</summary>
internal interface IOldRoomsData
{
    /// <summary>Lists: hot, new, recommended, favorites, search, recent, friends,
    /// mine, subscriptions, clubhouses, originals, staff, event, shuffle, and
    /// "mood:" with an id.</summary>
    OldRoomsList<OldRoomsRoom> Rooms(OldRoomsAsk ask);
    /// <summary>The next part of a list that has more.</summary>
    void LoadMore(OldRoomsAsk ask);
    /// <summary>Loads a list anew: after a problem, or for other rooms to shuffle.</summary>
    void Reload(OldRoomsAsk ask);

    OldRoomsList<OldRoomsMood> Moods { get; }
    void ReloadMoods();

    /// <summary>Tags to filter by, and the ones on the rise; without "#".</summary>
    IReadOnlyList<string>? FilterTags { get; }
    IReadOnlyList<string>? TrendingTags { get; }

    /// <summary>Juniors have no rooms or clubhouses of their own.</summary>
    bool IsJunior { get; }
    bool HasShuffle { get; }
    /// <summary>Tag and picture; null while loading, empty if there are none to pick from.</summary>
    IReadOnlyList<(string Tag, string? Picture)>? Categories { get; }
    /// <summary>A category leads to one of its rooms instead of all of them.</summary>
    bool CategoryPicksRoom { get; }
    /// <summary>One of the category's rooms, or a problem.</summary>
    void PickRoom(string tag, Action<long, string?> done);

    // Only asked for rooms that are on show, not for whole lists.
    /// <summary>A username; empty while loading.</summary>
    string Creator(long maker);
    /// <summary>How many of my friends are in the room.</summary>
    int Friends(long room);
    /// <summary>For a room of the event: the item without which its keepsake can't be found, and its id. Null if I have it, or there is none.</summary>
    (string Item, string Id)? Needs(long room);

    /// <summary>The menu isn't on show any more.</summary>
    void Close();
}

internal sealed class OldRoomsMenu : OldRoomsLook
{
    private const string ClearAll = "Clear All", NothingFound = "Nada! Looks like nothing matches what you're looking for. Try some other keywords.";

    // The old page opened where one had left it.
    private static string _lastTab = "hot";

    private static readonly (string View, string Name, float Wide)[] TabRow =
    {
        ("hot", "Hot", 300), ("moods", "Moods", 300), ("recommended", "Recommended", 400), ("favorites", "Favorites", 300),
        ("new", "New", 300), ("search", "", 130), ("more", "More", 200),
    };

    private static readonly (OldRoomsSort Sort, string Name)[] Sorts =
    {
        (OldRoomsSort.Hot, "Hot"), (OldRoomsSort.Newest, "Newest"), (OldRoomsSort.Oldest, "Oldest"),
        (OldRoomsSort.NameAToZ, "Name (A - Z)"), (OldRoomsSort.NameZToA, "Name (Z - A)"),
    };

    private readonly IOldRoomsData _data;
    private readonly HashSet<string> _filters = new(), _searchTags = new();
    private string _searched = "", _picked = "";
    private OldRoomsSort _searchSort = OldRoomsSort.Hot, _mySort = OldRoomsSort.Hot;
    private (OldRoomsRoom Room, string Item, string Id)? _needs;
    private bool _picking;
    private int _picks;

    public OldRoomsMenu(IOldRoomsData data) => _data = data;

    /// <param name="arg">A tab or list by name, "mood:" and its id, "search:"
    /// and words, or nothing for the tab that was open last.</param>
    protected override string Start(string arg)
    {
        FirstPages();
        (_picking, _searched, _picked) = (false, "", "");
        _picks++;
        _searchTags.Clear();
        if (arg.StartsWith("search:", StringComparison.Ordinal))
        {
            _searched = Clean(arg[7..]);
            B.SetField("search", _searched);
            return "search";
        }
        B.SetField("search", "");
        B.SetField("find in " + arg, "");
        if (TabRow.Any(t => t.View == arg)) return arg;
        return arg.StartsWith("mood:", StringComparison.Ordinal) || arg is "shuffle" or "categories" || Label(arg).Length > 0 ? arg : _lastTab;
    }

    protected override void Closed()
    {
        _picks++;
        _picking = false;
        _data.Close();
    }

    protected override void Draw(Box all)
    {
        if (TabRow.Any(t => t.View == View))
        {
            Title("Play");
            _lastTab = View;
            Tabs(all.Top(TabTall));
            var body = Body(all);
            switch (View)
            {
                case "hot": case "new": Filtered(body); break;
                case "moods": Moods(body); break;
                case "search": Search(body); break;
                case "more": More(body); break;
                default: Cards(body, new(View), columns: 4, rows: 2); break;
            }
        }
        else if (View == "shuffle") Shuffle(all);
        else if (View == "categories") Categories(all);
        else if (View.StartsWith("sort:", StringComparison.Ordinal)) SortBy(all, View[5..]);
        else if (View == "needs" && _needs is { } needs) Needs(all, needs.Room, needs.Item, needs.Id);
        else List(all, View);
    }

    private void Tabs(Box row)
    {
        var scale = (row.W - Gap * (TabRow.Length - 1)) / TabRow.Sum(t => t.Wide);
        var x = row.X;
        foreach (var (view, name, wide) in TabRow)
        {
            var at = new Box(x, row.Y, wide * scale, row.H);
            B.Key("tab " + view, at, name, () => Go(view), view == View ? OldPaint.Main : OldPaint.Go, size: 34, icon: name.Length == 0 ? OldIcons.Search : null);
            x = at.Right + Gap;
        }
    }

    // ── Hot and New, with the filters ──

    private void Filtered(Box body)
    {
        const float column = 250;
        var grid = body with { W = GridSide + 3 * CardWide + 2 * CardGapX };
        var tags = Joined(_filters);
        Cards(grid with { X = grid.X, W = grid.W + GridSide }, new(View, Tags: tags), columns: 3, rows: 2);

        var at = body.End(column + GridSide).Left(column).Inset((column - FilterWide) / 2, 0);
        if (_filters.Count == 0) B.Word("filters", (at with { Y = at.Y + 12 }).Top(50), "Filters", 40, shrink: 28);
        else B.Key("clear filters", (at with { Y = at.Y + 2 }).Top(FilterTall), ClearAll, () => Filter(_filters.Clear), size: 30);
        if (_data.FilterTags is not { Count: > 0 } all) return;

        const int places = 8;
        at = at with { Y = at.Y + 90, H = at.H - 90 };
        var gap = Math.Min(FilterGap, (at.H - places * FilterTall) / (places - 1));
        var fits = all.Count <= places ? places : places - 1;
        var page = TagPage("filters", all.Count, fits);
        for (var i = 0; i < fits && page * fits + i < all.Count; i++) Tag(at.Top(places * FilterTall + (places - 1) * gap).Row(i, places, gap), all[page * fits + i], _filters);
        if (fits == places) return;
        var foot = at.Top(places * FilterTall + (places - 1) * gap).Foot(FilterTall);
        TurnTags(foot.Part(0, 2), foot.Part(1, 2), "filters", page, (all.Count + fits - 1) / fits);
    }

    private readonly Dictionary<string, int> _tagPages = new();
    private int TagPage(string id, int count, int fits) => Math.Clamp(_tagPages.GetValueOrDefault(id), 0, Math.Max(0, (count - 1) / fits));

    private void TurnTags(Box back, Box next, string id, int page, int pages)
    {
        B.Key(id + " back", back, "", () => _tagPages[id] = page - 1, icon: OldIcons.Left, usable: page > 0);
        B.Key(id + " next", next, "", () => _tagPages[id] = page + 1, icon: OldIcons.Right, usable: page < pages - 1);
    }

    private void Tag(Box at, string tag, HashSet<string> on) =>
        B.Key("tag " + tag, at, "#" + tag, () => Filter(() => { if (!on.Remove(tag)) on.Add(tag); }), on.Contains(tag) ? OldPaint.Main : OldPaint.Tool, size: 28);

    /// <summary>Other tags are other rooms, so the pages start over.</summary>
    private void Filter(Action change)
    {
        change();
        FirstPages();
    }

    // ── Moods ──

    private void Moods(Box body)
    {
        var moods = _data.Moods;
        if (Wait(body, moods, "moods", _data.ReloadMoods, "There are no moods right now. Hot has what everyone is playing.") is not { } all) return;
        var page = Turn("moods", body.Foot(Turning), all.Count, 6);
        for (var i = 0; i < 6 && page * 6 + i < all.Count; i++)
        {
            var mood = all[page * 6 + i];
            Mood("mood " + i, MoodAt(body.Below(8, 0).Above(Turning, 18), i), mood.Picture, mood.Name, Many(mood.Rooms, "room"), () => EnterList("mood:" + mood.Id));
        }
    }

    // ── Search ──

    private void Search(Box body)
    {
        var row = (body with { Y = body.Y + 62 }).Top(100);
        var typed = Clean(B.Field("search", row.LeftOf(500, 0), "^roomname, #tag, @creator", _searched));
        var asks = _searched.Length > 0 || _searchTags.Count > 0;
        if (typed.Length > 0 || asks)
            B.Key("clear search", row.End(500).Left(200).Inset(28, 0), ClearAll, () =>
            {
                B.SetField("search", "");
                Filter(() => { _searched = _picked = ""; _searchTags.Clear(); });
            }, size: 30);
        B.Key("search now", row.End(300), "Search", () =>
        {
            if (typed.Length == 0) Say("Type a room's name, a #tag or its @creator first.");
            else Filter(() => _searched = typed);
        }, size: 45);

        var rest = body.Below(62 + 100, 32);
        if (!asks) { Trending(rest); return; }
        SearchTags(rest.Top(FilterTall));
        var grid = rest.Below(FilterTall, 34);
        Cards(grid, new("search", _searched, Joined(_searchTags), _searchSort), columns: 4, rows: 1);
    }

    private void SearchTags(Box row)
    {
        row = row.Inset(GridSide, 0);
        B.Key("sort", row.End(290), "Sort: " + Name(_searchSort), () => Enter("sort:search"), size: 28);
        // The tag one came with stays in front: it may not be among the filters.
        var all = new[] { _picked }.Where(t => t.Length > 0).Concat(_data.FilterTags ?? Array.Empty<string>()).Distinct().ToList();
        const int fits = 3;
        for (int i = 0, page = TagPage("search tags", all.Count, fits); i < fits && page * fits + i < all.Count; i++)
            Tag((row with { X = row.X + i * (FilterWide + FilterGap) }).Left(FilterWide), all[page * fits + i], _searchTags);
        if (all.Count <= fits) return;
        // One button is enough here: after the last tags come the first.
        B.Key("search tags next", (row with { X = row.X + fits * (FilterWide + FilterGap) }).Left(60), "", () => _tagPages["search tags"] = (TagPage("search tags", all.Count, fits) + 1) % ((all.Count + fits - 1) / fits), icon: OldIcons.Right);
    }

    private void Trending(Box rest)
    {
        var tags = (_data.TrendingTags ?? Array.Empty<string>()).Concat(_data.FilterTags ?? Array.Empty<string>()).Distinct().Take(15).ToList();
        if (tags.Count == 0) { Middle(rest, "Find any room by its name, a #tag or its @creator."); return; }
        rest = rest.Inset(GridSide, 0);
        B.Word("trending", rest.Top(50), "Or pick a tag", 40);
        for (var i = 0; i < tags.Count; i++)
        {
            var tag = tags[i];
            B.Key("find " + tag, rest.Below(50, 20).Top(3 * 76 + 2 * Gap).Cell(i, 5, 3), "#" + tag, () => Filter(() => PickTag(tag)), OldPaint.Go, size: 30);
        }
    }

    private void PickTag(string tag)
    {
        _searchTags.Clear();
        _searchTags.Add(_picked = tag);
        _tagPages.Remove("search tags");
    }

    // ── More: what the old page didn't have ──

    private void More(Box body)
    {
        const int rows = 5;
        var lists = body.Below(56, 6);
        void Column(int column, string heading, params (string Name, string Detail, object Icon, Action Press, bool There)[] keys)
        {
            B.Word("heading " + column, body.Top(56).Part(column, 3), heading, 34, shrink: 24, color: OldPaint.Heading);
            var i = 0;
            foreach (var key in keys.Where(k => k.There))
                B.Key("more " + key.Name, lists.Top(Math.Min(lists.H, 610)).Part(column, 3).Row(i++, rows, 26), key.Name, key.Press, OldPaint.Go, size: 32, detail: key.Detail, icon: key.Icon);
        }
        (string, string, object, Action, bool) Rooms(string list, object icon, bool there = true)
        {
            var got = there ? _data.Rooms(AskFor(list)) : null;
            var detail = got?.Items is { } items ? items.Count == 0 ? "None right now" : Many(items.Count, list == "clubhouses" ? "club" : "room", got.More) : "";
            return (Label(list), detail, icon, () => EnterList(list), there);
        }
        var grown = !_data.IsJunior;
        Column(0, "Your rooms", Rooms("recent", OldIcons.Clock), Rooms("friends", OldIcons.People), Rooms("mine", OldIcons.Home, grown),
            Rooms("subscriptions", OldIcons.Bell), Rooms("clubhouses", OldIcons.Club, grown));
        Column(1, "Picked by Rec Room", Rooms("originals", OldIcons.Star), Rooms("staff", OldIcons.Check),
            Rooms("event", OldIcons.Token, _data.Rooms(AskFor("event")).Items is { Count: > 0 }));
        Column(2, "Something else", ("Shuffle", "", OldIcons.Refresh, () => Enter("shuffle"), _data.HasShuffle),
            ("Categories", "", Squares, () => Enter("categories"), _data.Categories is { Count: > 0 }),
            ("Use a code", "", Hash, () => OldMenus.Open("codes", ""), true),
            ("Create new room", "", OldIcons.Plus, () => OldMenus.Open("create", ""), grown));
    }

    private static object Squares => OldIcons.Draw("rooms squares", (x, y) => OldIcons.Any(OldIcons.Rect(x, y, .1, .1, .44, .44, .06), OldIcons.Rect(x, y, .56, .1, .9, .44, .06),
        OldIcons.Rect(x, y, .1, .56, .44, .9, .06), OldIcons.Rect(x, y, .56, .56, .9, .9, .06)));
    private static object Hash => OldIcons.Draw("rooms hash", (x, y) => OldIcons.Any(OldIcons.Line(x, y, .4, .12, .28, .88, .11), OldIcons.Line(x, y, .72, .12, .6, .88, .11),
        OldIcons.Line(x, y, .16, .35, .88, .35, .11), OldIcons.Line(x, y, .12, .65, .84, .65, .11)));

    /// <summary>The game's own names for its lists.</summary>
    private static string Label(string list) => list switch
    {
        "recent" => "Continue Playing",
        "friends" => "Friends Are Playing",
        "mine" => "My Rooms",
        "subscriptions" => "My Subscriptions",
        "clubhouses" => "My Clubhouses",
        "originals" => "Rec Room Originals",
        "staff" => "Staff Picks",
        "event" => "Limited Time Event",
        _ => "",
    };

    private void EnterList(string list)
    {
        B.SetField("find in " + list, "");
        Enter(list);
    }

    private OldRoomsAsk AskFor(string list) => new(list, Sort: list == "mine" ? _mySort : OldRoomsSort.Hot);

    /// <summary>A list by itself, like the old page showed the rooms of a mood,
    /// with a field to find one in it.</summary>
    private void List(Box all, string list)
    {
        var mood = list.StartsWith("mood:", StringComparison.Ordinal) ? _data.Moods.Items?.FirstOrDefault(m => "mood:" + m.Id == list) : null;
        Title(mood?.Name ?? (Label(list) is { Length: > 0 } label ? label : "Moods"));
        var tools = all.Top(ToolHeight);
        var rest = all.Below(ToolHeight, 24);
        var words = B.Field("find in " + list, list == "mine" ? tools.LeftOf(620) : tools.Left(560), "Find in this list").Trim();
        if (list == "mine")
        {
            B.Key("sort", tools.End(620).Left(270), "Sort: " + Name(_mySort), () => Enter("sort:mine"), size: 28);
            B.Key("create", tools.End(322), "Create new room", () => OldMenus.Open("create", ""), OldPaint.Main, size: 30, icon: OldIcons.Plus);
        }
        else if (mood?.About is { Length: > 0 } about) B.Word("about", tools.RightOf(560, 40), about, 26, wrap: true, shrink: 20);
        Cards(rest, AskFor(list), columns: 4, rows: 2, words);
    }

    // ── Shuffle and categories ──

    private void Shuffle(Box all)
    {
        Title("Shuffle");
        var ask = AskFor("shuffle");
        var keys = all.Foot(84).Inset(180, 0);
        B.Key("all rooms", keys.Part(0, 2), "Show Me All Rooms!", () => Go("hot"), OldPaint.Go);
        var got = _data.Rooms(ask);
        B.Key("shuffle", keys.Part(1, 2), "Get more rooms", () => _data.Reload(ask), OldPaint.Main, icon: OldIcons.Refresh, usable: got.Items is not null || got.Problem is not null);
        var rest = all.Above(84, 24);
        B.Word("heading", rest.Top(60), "Try One of These Popular Rooms!", 40, OldWatchUi.Align.Middle, shrink: 28);
        rest = rest.Below(60, 20);
        if (got.Items is null && got.Problem is null) { Middle(rest, "Getting New Rooms..."); return; }
        if (got.Problem is { } problem) { Middle(rest, problem); return; }
        if (got.Items!.Count == 0) { Middle(rest, "No rooms came up. Press Get more rooms to try again."); return; }
        const float words = 178;
        for (var i = 0; i < Math.Min(3, got.Items.Count); i++)
        {
            var room = got.Items[i];
            var at = rest.Top(Math.Min(rest.H, 560)).Part(i, 3, 50);
            B.Tile("room " + i, at.Above(words, 14), room.Picture, "No picture", () => Open(room));
            var text = at.Foot(words);
            B.Word($"room {i} name", text.Top(48), "^" + room.Name, 36, shrink: 22);
            B.Word($"room {i} by", (text with { Y = text.Y + 50 }).Top(38), By(room), 28, shrink: 20);
            B.Word($"room {i} cheers", (text with { Y = text.Y + 90 }).Top(38), Many(room.Cheers, "cheer"), 28, shrink: 20);
            if (room.Tags is { Count: > 0 } tags) B.Word($"room {i} tags", (text with { Y = text.Y + 130 }).Top(38), string.Join("  ", tags.Take(2).Select(t => "#" + t)), 28, shrink: 20, color: OldPaint.Heading);
        }
    }

    private void Categories(Box all)
    {
        Title("Categories");
        var says = _data.CategoryPicksRoom;
        B.Word("heading", all.Top(56), "Try One of These Popular Categories!", 40, OldWatchUi.Align.Middle, shrink: 28);
        if (says) B.Word("detail", (all with { Y = all.Y + 58 }).Top(38), "A random room will be selected from the category you pick", 28, OldWatchUi.Align.Middle, shrink: 20);
        var foot = all.Foot(Turning);
        B.Key("all rooms", foot.Inset(400, 0), "Show Me All Rooms!", () => Go("hot"), OldPaint.Go);
        var rest = all.Below(says ? 96 : 56, 18).Above(Turning, 26);
        if (_picking) { Middle(rest, "Picking a room for you…"); return; }
        if (_data.Categories is not { } tags) { Middle(rest, "Loading…"); return; }
        if (tags.Count == 0) { Middle(rest, "There are no categories right now. Search finds rooms by #tag."); return; }
        var page = TagPage("categories", tags.Count, 6);
        if (tags.Count > 6) TurnTags(foot.Left(120), foot.End(120), "categories", page, (tags.Count + 5) / 6);
        for (var i = 0; i < 6 && page * 6 + i < tags.Count; i++)
        {
            var (tag, picture) = tags[page * 6 + i];
            Mood("category " + i, MoodAt(rest, i), picture, "#" + tag, "", () => Pick(tag));
        }
    }

    private void Pick(string tag)
    {
        if (!_data.CategoryPicksRoom)
        {
            B.SetField("search", "");
            Filter(() => { _searched = ""; PickTag(tag); });
            Go("search");
            return;
        }
        var pick = ++_picks;
        _picking = true;
        _data.PickRoom(tag, (room, problem) =>
        {
            if (pick != _picks) return; // went elsewhere in the meantime
            _picking = false;
            if (View != "categories") return;
            if (problem is null) OldMenus.Open("room", room.ToString());
            else Say(problem);
        });
    }

    // ── Sort order, and what a room of the event needs ──

    private void SortBy(Box all, string list)
    {
        Title("Sort By");
        var now = list == "mine" ? _mySort : _searchSort;
        for (var i = 0; i < Sorts.Length; i++)
        {
            var (sort, name) = Sorts[i];
            B.Key("sort by " + sort, all.Inset(330, 20).Top(5 * 92 + 4 * Gap).Row(i, 5), name, () => Filter(() =>
            {
                if (list == "mine") _mySort = sort;
                else _searchSort = sort;
                Back();
            }), sort == now ? OldPaint.Main : OldPaint.Go, size: 38);
        }
    }

    private void Needs(Box all, OldRoomsRoom room, string item, string id)
    {
        Title("^" + room.Name);
        var words = all.Inset(120, 0);
        B.Word("needs", words with { Y = all.Y + 90, H = 70 }, item + " Needed for Extra XP", 44, OldWatchUi.Align.Middle, shrink: 28);
        B.Word("why", words with { Y = all.Y + 190, H = 180 }, $"You'll need {item} to find the keepsake in this room.", 36, OldWatchUi.Align.Middle, wrap: true, shrink: 26);
        var row = (all.Inset(200, 0) with { Y = all.Y + 430 }).Top(90);
        B.Key("item", row.Part(0, 2), "View Item", () => OldMenus.Open("store", "item:" + id), OldPaint.Go);
        B.Key("room", row.Part(1, 2), "View Room", () => OldMenus.Open("room", room.Id.ToString()), OldPaint.Main);
    }

    // ── What the lists have in common ──

    /// <summary>A grid of cards with arrows below it.</summary>
    /// <param name="words">Only rooms with this in their name or creator.</param>
    private void Cards(Box body, OldRoomsAsk ask, int columns, int rows, string words = "")
    {
        var got = _data.Rooms(ask);
        if (Wait(body, got, ask.List, () => _data.Reload(ask), Empty(ask)) is not { } rooms) return;
        if (words.Length > 0)
        {
            var bare = words.TrimStart('^', '@');
            rooms = rooms.Where(r => r.Name.Contains(bare, StringComparison.OrdinalIgnoreCase) || _data.Creator(r.Maker).Contains(bare, StringComparison.OrdinalIgnoreCase)).ToList();
            if (rooms.Count == 0) { Middle(body.Above(Turning), NothingFound); return; }
        }
        var perPage = columns * rows;
        var page = Turn($"{ask} {words}", body.Foot(Turning).Inset(GridSide + TurnSide, 0), rooms.Count, perPage, got.More, () => _data.LoadMore(ask));
        for (var i = 0; i < perPage && page * perPage + i < rooms.Count; i++)
        {
            var room = rooms[page * perPage + i];
            var name = room.Club > 0 ? room.Name : "^" + room.Name;
            Card("room " + i, CardAt(body.Above(Turning, 16), i, columns, rows), room.Picture, name, ask.Sort is OldRoomsSort.Newest or OldRoomsSort.Oldest && room.Created != default ? room.Created.ToString("d") : By(room), room.Club > 0 ? 0 : _data.Friends(room.Id), () => Open(room));
        }
    }

    /// <summary>The items, or null after saying why there are none to show.</summary>
    private IReadOnlyList<T>? Wait<T>(Box at, OldRoomsList<T> got, string id, Action again, string empty)
    {
        if (got.Problem is { } problem)
        {
            Middle(at.Top(at.H * 0.5f), problem);
            B.Key("again " + id, (at with { Y = at.Y + at.H * 0.55f, X = at.X + (at.W - 340) / 2, W = 340 }).Top(84), "Try again", again, icon: OldIcons.Refresh);
            return null;
        }
        if (got.Items is null) Middle(at, "Loading…");
        else if (got.Items.Count == 0) Middle(at, empty);
        return got.Items is { Count: > 0 } ? got.Items : null;
    }

    /// <summary>The old page's own words first, where it had any.</summary>
    private static string Empty(OldRoomsAsk ask) => ask.List switch
    {
        "search" => NothingFound,
        _ when ask.Tags.Length > 0 => "No results [|=(] Take off a filter to see more rooms.",
        "recommended" => "No results [|=(] You may need to visit more rooms so we can give you recommendations!",
        "favorites" => "No results [|=(] To favorite a room, open the room details, then tap Favorite.",
        "recent" => "No results [|=(] Rooms you've been in show up here.",
        "friends" => "None of your friends are in a room you can join right now.",
        "mine" => "You haven't made a room yet. Press Create new room to start one.",
        "subscriptions" => "No results [|=(] Subscribe to creators and their rooms show up here.",
        "clubhouses" => "None of your clubs has a clubhouse yet.",
        _ => "No results [|=(]",
    };

    private void Open(OldRoomsRoom room)
    {
        if (room.Club > 0) OldMenus.Open("clubs", room.Club.ToString());
        else if (View == "event" && _data.Needs(room.Id) is var (item, id)) { _needs = (room, item, id); Enter("needs"); }
        else OldMenus.Open("room", room.Id.ToString());
    }

    private string By(OldRoomsRoom room) => room.Original ? "Rec Room Original" : _data.Creator(room.Maker) is { Length: > 0 } maker ? "@" + maker : "";

    private static string Name(OldRoomsSort sort) => Sorts.First(s => s.Sort == sort).Name;
    private static string Many(int count, string what, bool more = false) => $"{count:N0}{(more ? "+" : "")} {what}{(count == 1 && !more ? "" : "s")}";
    private static string Joined(IEnumerable<string> tags) => string.Join(" ", tags.OrderBy(t => t, StringComparer.Ordinal));
    private static string Clean(string words) => string.Join(" ", words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
