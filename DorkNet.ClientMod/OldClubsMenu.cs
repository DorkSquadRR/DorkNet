// Clubs. The old watch lost its page before clubs came to it, so this one is
// built like its neighbors from 2021: finding clubs works like the rooms
// pages, a club looks like Room Details, and its members and settings follow
// the people list and the room settings.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldClubsMenu : OldMenu
{
    private const float NoteHeight = 44, NoteGap = 10, FilterWide = 196, CardWords = 92;
    private const int FullWithChat = 50;

    private readonly IOldClubsData _data;
    private string _note = "";
    private float _height;
    private bool _busy;

    // What is typed, and when it last changed: a search waits for the player
    // to finish.
    private readonly Dictionary<string, string> _fill = new();
    private readonly Dictionary<string, (string Text, float At, string Settled)> _typed = new();

    private string _category = "";
    private OldClubsSort _sort, _createdSort = OldClubsSort.Newest;
    private bool _onlyCreated;

    public OldClubsMenu(IOldClubsData data) => _data = data;

    protected override void Closed() => _data.Close();

    protected override string Start(string arg)
    {
        _busy = false;
        _fill.Clear();
        _typed.Clear();
        _category = "";
        (_sort, _createdSort, _onlyCreated) = (OldClubsSort.Members, OldClubsSort.Newest, false);
        Forget();
        Fill("find", "");
        Fill("find mine", "");
        if (arg.StartsWith("search:", StringComparison.Ordinal)) Fill("find", Clean(arg[7..]));
        if (arg == "create") BeginCreate();
        if (arg is "mine" or "events" or "create" or "invites") return arg;
        var parts = arg.Split(':');
        if (!long.TryParse(parts[0], out var id) || id <= 0) return "browse";
        return parts.Length > 1 && parts[1] is "settings" or "members" or "requests" or "announcements" or "events" ? $"club:{id}:{parts[1]}" : $"club:{id}";
    }

    protected override void Draw(Box all)
    {
        // The line at the bottom is always kept free, so nothing jumps when
        // the menu has something to say.
        var telling = Math.Abs(_height - NoteHeight - NoteGap - all.H) < 1;
        if (!telling) _height = all.H;
        var page = all with { H = _height - NoteHeight - NoteGap };
        _note = "";
        var parts = View.Split(':');
        switch (parts[0])
        {
            case "club": AClub(page, long.Parse(parts[1]), parts.Length > 2 ? parts[2] : "", parts.Length > 3 ? parts[3] : ""); break;
            case "sort": SortClubs(page, parts[1] == "created"); break;
            case "invites": Invites(page); break;
            case "create": Create(page, parts.Length > 1 ? parts[1] : ""); break;
            case "mine": Mine(page); break;
            case "events": Upcoming(page); break;
            default: Browse(page); break;
        }
        if (!telling && _note.Length > 0) B.Word("note", page.Below(page.H, NoteGap) with { H = NoteHeight }, _note, 28, OldWatchUi.Align.Middle, shrink: 20, color: OldPaint.Heading);
    }

    // ── Finding clubs ──

    private Box MainTabs(Box page)
    {
        Title("Clubs");
        var row = page.Top(TabHeight);
        Tab(0, "Browse", "browse");
        Tab(1, "My Clubs", "mine");
        Tab(2, "Events", "events");
        B.Key("codes", row.Part(3, 4), "Use Code", () => OldMenus.Open("codes", ""), OldPaint.Go, size: 32);
        return page.Below(TabHeight, 22);

        void Tab(int i, string name, string view) => B.Key("tab " + view, row.Part(i, 4), name, () => Go(view), View == view ? OldPaint.Main : OldPaint.Go, size: 32);
    }

    private void Browse(Box page)
    {
        var body = MainTabs(page);
        Categories(body.End(FilterWide));
        var left = body.LeftOf(FilterWide);
        var tools = left.Top(ToolHeight);
        const float sort = 330;
        var words = Look("find", tools.LeftOf(sort), "Search for clubs…");
        B.Key("sort", tools.End(sort), "Sort: " + Name(_sort), () => Enter("sort:all"), OldPaint.Go, size: 28);
        var looking = words.Length > 0 || _category.Length > 0;
        Clubs(left.Below(ToolHeight, 20), _data.Search(words, _category, _sort), 4, false,
            looking ? "Nada! Looks like nothing matches what you're looking for. Try some other keywords." : "There are no public clubs yet. Create the first one in My Clubs.");
    }

    /// <summary>The categories, next to the clubs like the filters next to the
    /// rooms. The game looks in one at a time, or in all.</summary>
    private void Categories(Box at)
    {
        if (_data.Categories() is not { } all) return;
        One(0, "", "All");
        for (var i = 0; i < all.Count && i < 7; i++) One(i + 1, all[i], "#" + all[i].ToLowerInvariant());

        void One(int i, string category, string name) => B.Key("in category " + category, at.Row(i, 8, 14), name, () =>
        {
            _category = category;
            FirstPage("clubs");
        }, category == _category ? OldPaint.Main : OldPaint.Tool, size: 26);
    }

    private void Mine(Box page)
    {
        var body = MainTabs(page);
        var tools = body.Top(ToolHeight);
        var (whose, make) = (300f, 290f);
        var words = Look("find mine", tools.LeftOf(whose + make + Gap), "Search for your clubs…");
        B.Key("whose", tools.End(whose + make + Gap).Left(whose), "Created by Me", () => { _onlyCreated = !_onlyCreated; FirstPage("clubs"); },
            _onlyCreated ? OldPaint.Main : OldPaint.Tool, size: 28);
        B.Key("create", tools.End(make), "Create Club", () => { BeginCreate(); Enter("create"); }, OldPaint.Go, size: 30, icon: OldIcons.Plus);

        var rest = body.Below(ToolHeight, 20);
        if (_onlyCreated)
        {
            B.Key("sort", rest.Foot(ToolHeight).Left(330), "Sort: " + Name(_createdSort), () => Enter("sort:created"), OldPaint.Go, size: 28);
            Clubs(rest, _data.Created(words, _createdSort), 4, true, words.Length > 0 ? NoMatch : "Looks like you haven't created any clubs yet.");
            return;
        }
        var mine = _data.Mine();
        if (mine is { Problem: null })
        {
            // Invites and requests have a page of their own; a club is only
            // "mine" once one is in it.
            var invites = mine.Items.Count(c => c.Me == OldClubsRank.Invited);
            if (invites > 0) B.Key("invites", rest.Foot(ToolHeight).Left(330), invites == 1 ? "1 Invite" : $"{invites} Invites", () => Enter("invites"), OldPaint.Go, size: 28, icon: OldIcons.Bell);
            mine = mine with { Items = mine.Items.Where(c => c.Me >= OldClubsRank.Asked && c.Me is not (OldClubsRank.Invited or OldClubsRank.Denied) && c.Name.Contains(words, StringComparison.OrdinalIgnoreCase)).OrderBy(c => c.Home ? 0 : c.Me == OldClubsRank.Asked ? 2 : 1).ToList() };
        }
        Clubs(rest, mine, 4, true, words.Length > 0 ? NoMatch : "You aren't in any clubs yet. Find one in Browse, or create your own.");
    }

    private const string NoMatch = "None of your clubs is called that. Try some other keywords.";

    /// <summary>Cards in two rows, and the arrows below them.</summary>
    private void Clubs(Box at, OldClubsList<OldClubsCard>? list, int across, bool mine, string empty)
    {
        var grid = at.Above(ToolHeight, 20);
        if (!Ready(grid, list, empty, "Loading clubs…")) return;
        var each = across * 2;
        var page = Pages("clubs", at.Foot(ToolHeight), list!.Items.Count, each, list.HasMore, list.More);
        for (var i = 0; i < each && page * each + i < list.Items.Count; i++)
        {
            var club = list.Items[page * each + i];
            var place = grid.Cell(i, across, 2, 24);
            var id = "club " + i;
            B.Tile(id, place.Above(CardWords, 12), club.Picture, club.Picture is null ? "No picture" : "", () => OpenClub(club.Id));
            var mark = Mark(club, mine);
            var line = CardName(id, place.Foot(CardWords), club.Name).Top(30);
            var share = mine ? .42f : .34f;
            B.Word(id + " members", mark.Length > 0 ? line.LeftOf(line.W * share, 0) : line, club.Members == 1 ? "1 member" : Count(club.Members) + " members", 23, shrink: 18);
            if (mark.Length > 0) B.Word(id + " mark", line.End(line.W * share), mark, 23, OldWatchUi.Align.Right, shrink: 18, color: OldPaint.Heading);
        }
    }

    /// <summary>A name under a picture, on two lines if it needs them; and
    /// what's left below it.</summary>
    private Box CardName(string id, Box at, string name)
    {
        const float letter = 12.8f, line = 31;
        var high = name.Length * letter > at.W ? 2 * line : line;
        B.Word(id + " name", at.Top(high), name, 26, OldWatchUi.Align.TopLeft, wrap: high > line, shrink: 20);
        return at.Below(high, 0);
    }

    /// <summary>The one thing worth knowing about a club in a list.</summary>
    private static string Mark(OldClubsCard club, bool mine) => club switch
    {
        { Me: OldClubsRank.Invited } => "Invited",
        { Me: OldClubsRank.Asked } => "Asked",
        { Me: OldClubsRank.Banned } => "Banned",
        { News: true } => "News",
        { Home: true } => "Home",
        { Me: > OldClubsRank.Member } when mine => Name(club.Me),
        { Me: >= OldClubsRank.Member } when !mine => "Joined",
        { Official: true } => "Official",
        _ => "",
    };

    private void OpenClub(long id)
    {
        _photo = 0;
        Enter("club:" + id);
    }

    private void SortClubs(Box page, bool created)
    {
        Title("Sort By");
        Options(page, new[] { OldClubsSort.Members, OldClubsSort.Newest, OldClubsSort.Oldest }, created ? _createdSort : _sort, Name, sort =>
        {
            if (created) _createdSort = sort;
            else _sort = sort;
        });
    }

    private static string Name(OldClubsSort sort) => sort switch { OldClubsSort.Members => "Member Count", OldClubsSort.Newest => "Most Recent", _ => "Oldest" };

    private void Invites(Box page)
    {
        Title("Club Invites");
        var list = _data.Mine();
        if (list is { Problem: null }) list = list with { Items = list.Items.Where(c => c.Me == OldClubsRank.Invited).ToList() };
        var at = page.Above(ToolHeight, 20);
        if (!Ready(at, list, "No club is waiting for your answer.", "Loading invites…")) return;
        const float accept = 260, decline = 190;
        var (rows, _) = Fit(at.H, 104, 16);
        var first = Pages("invites", page.Foot(ToolHeight), list!.Items.Count, rows, list.HasMore, list.More) * rows;
        for (var i = 0; i < rows && first + i < list.Items.Count; i++)
        {
            var club = list.Items[first + i];
            var row = new Box(at.X, at.Y + i * 120, at.W, 104);
            PersonRow("invite " + i, row, club.Picture, club.Name, club.Members == 1 ? "1 member" : Count(club.Members) + " members", () => OpenClub(club.Id), accept + decline + 2 * Gap);
            var keys = row.End(accept + decline + Gap).Inset(0, 18);
            B.Key("decline " + i, keys.Left(decline), "Decline", () => Confirm($"Decline the invite to {club.Name}?", "Decline", () => Do("Declining…", done => _data.Decline(club.Id, done), $"You declined the invite to {club.Name}.")), size: 30, usable: !_busy);
            B.Key("accept " + i, keys.End(accept), "Accept Invite", () => Confirm($"Accept the invite and join {club.Name}?", "Join", () => Do("Joining…", done => _data.Join(club.Id, done), $"Successfully joined {club.Name}!")), OldPaint.Main, size: 30, usable: !_busy);
        }
    }

    private void Upcoming(Box page)
    {
        var body = MainTabs(page);
        var at = body.Above(ToolHeight, 20);
        B.Key("all events", body.Foot(ToolHeight).Left(330), "All Events", () => OldMenus.Open("events", ""), OldPaint.Go, size: 28);
        if (!Ready(at, _data.Upcoming() is var list ? list : null, "Nothing is coming up in your clubs. What everyone else is doing is in All Events.", "Loading events…")) return;
        var first = Pages("events", body.Foot(ToolHeight), list!.Items.Count, 8, list.HasMore, list.More) * 8;
        for (var i = 0; i < 8 && first + i < list.Items.Count; i++)
        {
            var one = list.Items[first + i];
            var place = at.Cell(i, 4, 2, 24);
            B.Tile("event " + i, place.Above(124, 12), one.Picture, "No picture", () => OldMenus.Open("events", one.Id));
            var text = CardName("event " + i, place.Foot(124), one.Name);
            B.Word($"event {i} when", text.Top(30), one.When, 23, shrink: 20, color: OldPaint.Heading);
            var club = text.Below(30, 0);
            if (club.H >= 62) CardName($"event {i} club", club, one.Club);
            else B.Word($"event {i} club name", club.Top(30), one.Club, 26, OldWatchUi.Align.TopLeft, shrink: 20);
        }
    }

    // ── What most views need ──

    /// <summary>Tells what is going on in place of a list; true when there is
    /// something to show.</summary>
    private bool Ready<T>(Box at, OldClubsList<T>? list, string empty, string loading)
    {
        if (list is null) Middle(at, loading);
        else if (list.Problem is { } problem)
        {
            Middle(at.Above(110), problem);
            B.Key("again", at.Foot(90).Inset(at.W / 2 - 170, 0), "Try Again", list.Again, OldPaint.Main);
        }
        else if (list.Items.Count == 0 && !list.HasMore) Middle(at, empty);
        else if (list.Items.Count == 0) { list.More(); Middle(at, loading); }
        else return true;
        return false;
    }

    /// <summary>A view to pick one thing: each with a button of its own.</summary>
    private void Options<T>(Box page, IReadOnlyList<T> all, T now, Func<T, string> name, Action<T> pick) where T : struct, Enum
    {
        const float high = 92, gap = 24;
        var at = page.Inset(250, 0);
        var top = Math.Max(0, (page.H - all.Count * (high + gap)) / 3);
        for (var i = 0; i < all.Count; i++)
        {
            var one = all[i];
            B.Key("option " + one, new Box(at.X, at.Y + top + i * (high + gap), at.W, high), name(one), () => { pick(one); Back(); },
                one.Equals(now) ? OldPaint.Main : OldPaint.Go);
        }
    }

    /// <summary>How many rows go into a height, and what's left between them.</summary>
    private static (int Rows, float Gap) Fit(float height, float row, float least)
    {
        var rows = Math.Max(1, (int)((height + least) / (row + least)));
        return (rows, rows == 1 ? least : Math.Min(least * 1.6f, (height - rows * row) / (rows - 1)));
    }

    /// <summary>Puts a text into a field the next time it is drawn.</summary>
    private void Fill(string id, string text) => _fill[id] = text;

    private string Write(string id, Box at, string hint, int limit = 0, bool lines = false)
    {
        var fill = _fill.Remove(id, out var text) ? text : null;
        // Fields have their names to themselves: a part can't turn into another kind.
        var now = B.Field("in " + id, at, hint, fill ?? "", limit, lines);
        if (fill is null) return now;
        B.SetField("in " + id, fill);
        return fill;
    }

    /// <summary>A field to search with; what's in it once the player paused.</summary>
    private string Look(string id, Box at, string hint)
    {
        const float pause = .6f;
        var text = Clean(Write(id, at, hint));
        if (!_typed.TryGetValue(id, out var was)) was = (text, Now - pause, text);
        if (text != was.Text) was = (text, Now, was.Settled);
        if (was.Settled != was.Text && Now - was.At >= pause)
        {
            was.Settled = was.Text;
            foreach (var list in new[] { "clubs", "people", "news", "things" }) FirstPage(list);
        }
        _typed[id] = was;
        return was.Settled;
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
            Say(problem ?? after);
        });
    }

    private static string Clean(string text) => Short(string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), 100);

    private static string Short(string text, int most) => text.Length <= most ? text : text[..(most - 1)].TrimEnd() + "…";

    /// <summary>999 as it is, then 1.2k, 15k, 3.4M.</summary>
    private static string Count(long n)
    {
        static string Part(double d) => d.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        return n switch
        {
            < 1000 => n.ToString(),
            < 10_000 => Part(n / 100 / 10.0) + "k",
            < 1_000_000 => n / 1000 + "k",
            < 10_000_000 => Part(n / 100_000 / 10.0) + "M",
            _ => n / 1_000_000 + "M",
        };
    }

    private static string Name(OldClubsRank rank) => rank switch
    {
        OldClubsRank.Creator => "Creator",
        OldClubsRank.CoOwner => "Co-owner",
        OldClubsRank.Moderator => "Moderator",
        OldClubsRank.Member => "Member",
        OldClubsRank.Banned => "Banned",
        OldClubsRank.Asked => "Asked to join",
        OldClubsRank.Invited => "Invited",
        _ => "",
    };
}
