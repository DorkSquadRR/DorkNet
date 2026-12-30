// Events, laid out like the 2021 watch had them: the lists with their search and
// filters, the page to create one, and an event with Details, Guests and Setup.
// What events learned to do since then went where those pages had room.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed class OldEventsMenu : OldMenu
{
    private const float NoteHeight = 44, NoteGap = 10, EditWidth = 102, FilterWidth = 250, SearchHeight = 72;
    private const int CardsDown = 2, RoomsAcross = 4, RoomsDown = 2, GuestsAcross = 2, GuestsDown = 5, InstancesDown = 5, TagsAcross = 3, TagsDown = 4;
    private const int ShortestName = 3, LongestName = 64, LongestText = 512, MostTags = 5, LongestTag = 15;
    private static readonly CultureInfo Words = CultureInfo.GetCultureInfo("en-US");
    private static readonly TimeSpan Shortest = TimeSpan.FromMinutes(30), Longest = TimeSpan.FromHours(24);

    private readonly IOldEventsData _data;
    private readonly Dictionary<string, string> _fill = new();
    private readonly List<string> _filters = new(), _tags = new();
    private OldEventsDraft _new = new();
    private OldEventsRoom? _picked;
    private bool _askWhere;
    private string _about = "", _found = "", _myWords = "", _roomWords = "", _wantedRoom = "", _wantedClub = "", _note = "";
    private OldEventsList _mine = OldEventsList.Mine;
    private OldEventsAnswer? _who;
    private bool _friends, _farAhead, _busy, _fromList, _startPm, _endPm;
    private DateTime _day;
    private TimeSpan _from, _to;
    private (string Id, OldEventsAccess Access)? _access;
    private float _height;

    public OldEventsMenu(IOldEventsData data) => _data = data;

    protected override string Start(string arg)
    {
        (_about, _found, _myWords, _wantedRoom, _wantedClub) = ("", "", "", "", "");
        (_mine, _who, _friends, _farAhead, _busy, _fromList, _access) = (OldEventsList.Mine, null, false, false, false, false, null);
        _filters.Clear();
        _fill.Clear();
        _fill["search"] = "";
        BeginNew();
        var (what, about) = Split(arg);
        switch (what)
        {
            case "": return "live";
            case "mine": return "mine";
            case "search":
                _fill["search"] = _found = about.Trim();
                return _found.Length > 0 ? "search" : "live";
            case "create" or "new":
                if (Split(about) is ("club", var club)) _wantedClub = club;
                else _wantedRoom = about;
                return "create";
            case "room" or "club":
                _about = about;
                return what;
            default: return "event:" + arg;
        }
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
        var (view, id) = Split(View);
        Title(view switch
        {
            "event" or "guests" or "setup" => "Event Details",
            "about" => "About This Event",
            "instances" => "Event Instances",
            "name" => "Event Name",
            "description" => "Event Description",
            "tags" => "Event Tags",
            "date" => "Event Date",
            "time" => "Event Time",
            "place" or "subrooms" => "Choose Event Location",
            "options" => "More Options",
            "clubs" => "Event Club",
            "filters" => "Filters",
            _ => "Events",
        });
        switch (view)
        {
            case "live" or "soon" or "popular" or "mine" or "search": Lists(page); break;
            case "create": Create(EventTabs(page)); break;
            case "room" or "club": Elsewhere(page); break;
            case "filters": AllFilters(page); break;
            case "place": Place(page, id); break;
            case "subrooms": Subrooms(page, id); break;
            case "date": Date(page, id); break;
            case "time": Time(page, id); break;
            case "tags": Tags(page, id); break;
            default:
                if (id.Length > 0 && _data.Event(id) is null) { Missing(page, "event:" + id, "Loading the event…"); break; }
                One(page, view, id.Length > 0 ? _data.Event(id) : null);
                break;
        }
        if (!telling && _note.Length > 0) B.Word("note", page.Below(page.H, NoteGap) with { H = NoteHeight }, _note, 28, OldWatchUi.Align.Middle, shrink: 20, color: OldPaint.Heading);
    }

    /// <summary>The views of one event; a few of them also serve the new one,
    /// which has no id yet.</summary>
    private void One(Box page, string view, OldEvent? it)
    {
        switch (view)
        {
            case "options": Options(page, it); return;
            case "clubs": Clubs(page, it); return;
        }
        if (it is null) { Middle(page, "This event is gone."); return; }
        switch (view)
        {
            case "event": Details(DetailTabs(page, it), it); break;
            case "guests": Guests(DetailTabs(page, it), it); break;
            case "setup": Setup(DetailTabs(page, it), it); break;
            case "about": About(page, it); break;
            case "instances": Instances(page, it); break;
            case "name" or "description": Text(page, it, view); break;
        }
    }

    // ── The lists ──

    private Box EventTabs(Box page)
    {
        var row = page.Top(TabHeight);
        Tab(0, "Live!", "live");
        Tab(1, "Upcoming", "soon");
        Tab(2, "Popular", "popular");
        Tab(3, "My Events", "mine");
        Tab(4, "Create", "create");
        return page.Below(TabHeight, 20);

        void Tab(int i, string name, string view) => B.Key("tab " + view, row.Part(i, 5), name, () =>
        {
            _fromList = false;
            Go(view);
        }, View == view ? OldPaint.Main : OldPaint.Go, size: 32);
    }

    private OldEventsAsk Asked()
    {
        var tags = string.Join(' ', _filters);
        return View switch
        {
            "live" => new(OldEventsList.Live, "", tags),
            "popular" => new(OldEventsList.Popular, "", tags),
            "mine" => new(_mine, _myWords),
            "search" => new(OldEventsList.Search, _found, tags, _farAhead),
            "room" => new(OldEventsList.Room, _about),
            "club" => new(OldEventsList.Club, _about),
            _ => new(OldEventsList.Upcoming, "", tags, _farAhead),
        };
    }

    private void Lists(Box page)
    {
        var body = EventTabs(page);
        var across = 4;
        if (_data.MaySearch)
        {
            SearchRow(body.Top(SearchHeight));
            body = body.Below(SearchHeight, 20);
        }
        if (_data.MaySearch || View == "mine")
        {
            var column = body.End(FilterWidth);
            if (View == "mine") Whose(column);
            else Filters(column);
            body = body.LeftOf(FilterWidth);
            across = 3;
        }
        Cards(body, across, Asked());
    }

    private void SearchRow(Box row)
    {
        var mine = View == "mine";
        var typed = Field("search", row.LeftOf(200), mine ? "Search your events" : "Event name, ^room, #tag or @creator");
        B.Key("search now", row.End(200), "Search", () =>
        {
            if (mine) _myWords = typed;
            else if (typed.Length == 0) Say("Type what you're looking for first.");
            else
            {
                _found = typed;
                Go("search");
            }
            FirstPage("events");
        });
    }

    /// <summary>In the place of the filters: which of my events.</summary>
    private void Whose(Box column)
    {
        var rows = FilterRows(column, "Show", null);
        Pick(0, "Coming Up", OldEventsList.Mine);
        Pick(1, "Made by Me", OldEventsList.Created);
        Pick(2, "From My Clubs", OldEventsList.MyClubs);
        Pick(3, "Past Events", OldEventsList.Past);

        void Pick(int i, string name, OldEventsList list) => B.Key("mine " + i, rows.Row(i, FilterCount(rows), 18), name, () =>
        {
            _mine = list;
            FirstPage("events");
        }, _mine == list ? OldPaint.Main : OldPaint.Go, size: 28);
    }

    private static Box FilterRows(Box column) => column.Below(62, 14);
    private static int FilterCount(Box rows) => Math.Max(2, (int)((rows.H + 18) / (62 + 18)));

    private Box FilterRows(Box column, string heading, Action? clear)
    {
        var top = column.Top(62);
        B.Panel("filters panel", column.Inset(-9, -6));
        B.Word("filters say", top.LeftOf(120, 10), heading, 32, shrink: 20);
        if (clear is not null) B.Key("clear", top.End(120), "Clear", clear, size: 28);
        return FilterRows(column);
    }

    private void Filters(Box column)
    {
        var far = View is "soon" or "search";
        var any = _filters.Count > 0 || far && _farAhead;
        var rows = FilterRows(column, "Filters", any ? ClearFilters : null);
        var room = FilterCount(rows);
        if (far)
        {
            B.Key("far", rows.Row(room - 1, room, 18), "In 2+ Weeks", () => { _farAhead = !_farAhead; FirstPage("events"); }, _farAhead ? OldPaint.Main : OldPaint.Go, size: 28);
        }
        var places = far ? room - 1 : room;
        if (_data.Filters() is not { } tags) return;
        // More says how many of the picked ones are out of sight.
        var cut = tags.Count > places;
        var shown = cut ? tags.Take(places - 1).ToList() : tags;
        for (var i = 0; i < shown.Count; i++) FilterKey("filter " + i, rows.Row(i, room, 18), shown[i]);
        if (!cut) return;
        var hidden = _filters.Count(f => !shown.Contains(f));
        B.Key("filters more", rows.Row(places - 1, room, 18), hidden > 0 ? $"More ({hidden})" : "More", () => Enter("filters"), hidden > 0 ? OldPaint.Main : OldPaint.Go, size: 28);
    }

    private void FilterKey(string id, Box at, string tag) => B.Key(id, at, "#" + tag, () =>
    {
        if (!_filters.Remove(tag)) _filters.Add(tag);
        FirstPage("events");
    }, _filters.Contains(tag) ? OldPaint.Main : OldPaint.Go, size: 28);

    private void ClearFilters()
    {
        _filters.Clear();
        _farAhead = false;
        FirstPage("events");
    }

    private void AllFilters(Box page)
    {
        B.Word("filters say", page.Top(60), "Show only events with these tags:", 34, shrink: 24);
        var foot = page.Foot(ToolHeight);
        if (_data.Filters() is not { } tags) { Middle(page, "Loading the tags…"); return; }
        const int each = 4 * 6;
        var turned = Pages("tags", foot, tags.Count, each);
        for (var i = 0; i < each && turned * each + i < tags.Count; i++) FilterKey("filter " + i, page.Below(60, 14).Above(ToolHeight, 18).Cell(i, 4, 6), tags[turned * each + i]);
        B.Key("clear", foot.Left(280), "Clear All", ClearFilters, usable: _filters.Count > 0);
        B.Key("done", foot.RightOf(280).Left(280), "Show Events", Back, OldPaint.Main);
    }

    /// <summary>The events of a room or a club, opened from there.</summary>
    private void Elsewhere(Box page)
    {
        var room = View == "room";
        var name = room ? _data.Room(_about)?.Name : _data.Club(_about)?.Name;
        B.Word("whose", page.Top(60), name is null ? room ? "Events in this room" : "Events of this club" : room ? "Events in ^" + name : "Events of " + name, 38, shrink: 24);
        Cards(page.Below(60, 14), 4, Asked());
    }

    private void Cards(Box area, int across, OldEventsAsk ask)
    {
        var foot = area.Foot(ToolHeight);
        var grid = area.Above(ToolHeight, 18);
        if (View is not ("room" or "club")) B.Key("code", foot.Left(220), "Enter Code", () => OldMenus.Open("codes", ""), size: 30);
        else if (_data.WhyNotCreate.Length == 0) B.Key("make", foot.Left(280), "Create Event", MakeHere, OldPaint.Main, size: 32);
        if (_data.Events(ask) is not { } events) { Missing(grid, ask, "Loading events…"); return; }
        if (events.Count == 0) { Nothing(grid, ask); return; }
        var each = across * CardsDown;
        var turned = Pages("events", foot, events.Count, each, _data.HasMore(ask), () => _data.More(ask));
        for (var i = 0; i < each && turned * each + i < events.Count; i++) Card("card " + i, grid.Cell(i, across, CardsDown), events[turned * each + i]);
    }

    private void Nothing(Box area, OldEventsAsk ask)
    {
        var narrowed = ask.Tags.Length > 0 || ask.FarAhead;
        var why = ask switch
        {
            { List: OldEventsList.Search } => $"No events found for \"{Short(ask.About, 40)}\"." + (narrowed ? " Clear the filters to see more." : ""),
            _ when narrowed => "No events found with these filters.",
            { List: OldEventsList.Live } => "No events right now. Upcoming shows what's next.",
            { List: OldEventsList.Mine or OldEventsList.Created or OldEventsList.Past, About.Length: > 0 } => $"None of your events match \"{Short(ask.About, 40)}\".",
            { List: OldEventsList.Mine } => "Nothing planned yet. Events you make or answer show up here.",
            { List: OldEventsList.Created } => "You haven't made any events yet.",
            { List: OldEventsList.MyClubs } => "Your clubs have no events planned.",
            { List: OldEventsList.Past } => "None of your events are over yet.",
            { List: OldEventsList.Room } => "This room has no events planned.",
            { List: OldEventsList.Club } => "This club has no events planned.",
            _ => "Nothing in the next two weeks. \"In 2+ Weeks\" shows what comes after that.",
        };
        Middle(area.Above(130), why);
        if (View is "room" or "club") return;
        if (narrowed) B.Key("clear all", area.Foot(120).Inset((area.W - 360) / 2, 15), "Clear Filters", ClearFilters, OldPaint.Main);
        else if (_data.WhyNotCreate.Length == 0) B.Key("make", area.Foot(120).Inset((area.W - 360) / 2, 15), "Create Event", () => Go("create"), OldPaint.Main);
    }

    private void MakeHere()
    {
        BeginNew();
        if (View == "room") _wantedRoom = _about;
        else _wantedClub = _about;
        _fromList = true;
        Enter("create");
    }

    /// <summary>The old card: the picture leads into an event that is running,
    /// the i to its details. The other events have nothing to go to yet.</summary>
    private void Card(string id, Box at, OldEvent it)
    {
        const float name = 36, foot = 62;
        B.Panel(id + " panel", at.Inset(-9, -6));
        void Open() => Enter("event:" + it.Id);
        B.Tile(id, at.Above(name + foot + 6, 8), it.Picture, it.Name, it.MayGo ? () => GoTo(it, false) : Open);
        B.Word(id + " name", at.Foot(name + foot + 6).Top(name), it.Name, 28, shrink: 20);
        var row = at.Foot(foot);
        var words = row.LeftOf(76, 12);
        B.Word(id + " when", words.Top(31), IsOn(it) ? "Now" : When(it.Start), 24, shrink: 20, color: IsOn(it) ? OldPaint.Heading : OldPaint.White);
        B.Word(id + " who", words.Foot(29), OneLine(it), 22, shrink: 20);
        B.Key(id + " info", row.End(76), "", Open, OldPaint.Go, icon: Info);
    }

    private string OneLine(OldEvent it)
    {
        if (IsOn(it) && it.Inside is not null) return Here(it);
        if (IsOver(it)) return "It's over";
        return it.IsMine ? "Your event" : it.Answer switch
        {
            OldEventsAnswer.Going => "You're going",
            OldEventsAnswer.Interested => "You're interested",
            OldEventsAnswer.Invited => "You're invited",
            _ => $"{Count(it.Going)} going",
        };
    }

    /// <summary>With more than one instance, more can be in it than fit in one.</summary>
    private static string Here(OldEvent it) => it.Capacity is not { } most || it.Overflow && it.Inside > most ? $"{Count(it.Inside ?? 0)} here"
        : it.Inside >= most ? $"Full, {it.Inside}/{most}" : $"{it.Inside}/{most} here";

    // ── An event ──

    private Box DetailTabs(Box page, OldEvent it)
    {
        var tabs = new List<(string Name, string View)> { ("Details", "event"), ("Guests", "guests") };
        if (it.IsMine && !IsOver(it)) tabs.Add(("Setup", "setup"));
        for (var i = 0; i < tabs.Count; i++)
        {
            var to = $"{tabs[i].View}:{it.Id}";
            B.Key("tab " + tabs[i].View, page.Top(TabHeight).Part(i, tabs.Count, 50), tabs[i].Name, () => Swap(to), View == to ? OldPaint.Main : OldPaint.Go, size: 32);
        }
        return page.Below(TabHeight, 20);
    }

    private void Details(Box page, OldEvent it)
    {
        const float middleHeight = 150, bottomHeight = 152, apart = 24;
        var top = page.Above(middleHeight + bottomHeight + apart, apart);
        var bottom = page.Foot(bottomHeight);
        var middle = page.Above(bottomHeight, apart).Foot(middleHeight);

        B.Tile("picture", top.Left(300), it.Picture, "^" + it.Room.Name, OpenRoom);
        var words = top.RightOf(300, 30);
        var high = words.H - 2 * 18;
        var more = !it.MayEdit;
        Line("name", words.Top(high * .27f), it.Name, 46, 26, false, it.MayEdit, OldIcons.Edit, () => EditText(it, "name"));
        Line("description", words.Below(high * .27f, 18).Top(high * .46f), it.Description.Length > 0 ? Short(it.Description, 200) : it.MayEdit ? "Tell people what they'd want to know about your event." : "", 28, 22, true,
            it.MayEdit || more && (it.Description.Length > 0 || it.Tags.Count > 0), more ? OldIcons.More : OldIcons.Edit, more ? () => Enter("about:" + it.Id) : () => EditText(it, "description"));
        Line("tags", words.Foot(high * .27f), TagLine(it.Tags), 28, 20, false, it.IsMine, OldIcons.Edit, () => BeginTags(it.Id, it.Tags));

        WhenAndWhere(middle, it);
        Answers(middle.End(460), it);
        Bottom(bottom, it);
        _note = Tell(it);

        void OpenRoom() => OldMenus.Open("room", it.Room.Id);
        void Line(string what, Box row, string text, float size, float least, bool wrap, bool has, object icon, Action press)
        {
            if (text.Length > 0) B.Word(what, has ? row.LeftOf(EditWidth, 20) : row, text, size, wrap: wrap, shrink: least);
            if (has) B.Key("edit " + what, row.End(EditWidth), "", press, what == "description" && more ? OldPaint.Go : OldPaint.Tool, icon: icon);
        }
    }

    private void WhenAndWhere(Box middle, OldEvent it)
    {
        var when = middle.Left(330);
        B.Panel("when panel", when);
        var lines = when.Inset(16, 10);
        if (it.Club is { } club)
        {
            B.Key("club", lines.Top(60), "Club: " + club.Name, () => OldMenus.Open("clubs", club.Id), OldPaint.Go, size: 26);
            lines = lines.Below(60, 6);
        }
        // Go To only has room for the number when it is alone.
        B.Word("event day", lines.Row(0, 2, 2), IsOn(it) ? it.Inside is null ? "Happening now" : $"Now, {Here(it)}" : Day(it.Start), 28, OldWatchUi.Align.Middle, shrink: 20, color: IsOn(it) ? OldPaint.Heading : OldPaint.White);
        B.Word("event hours", lines.Row(1, 2, 2), Hours(it.Start, it.End), 28, OldWatchUi.Align.Middle, shrink: 20);

        var room = middle with { X = middle.X + 330 + 28, W = middle.W - 330 - 460 - 56 };
        B.Key("room", room.Inset(0, 14), "^" + it.Room.Name, () => OldMenus.Open("room", it.Room.Id), OldPaint.Go, size: 32, detail: it.Subroom);
    }

    /// <summary>Yes, Interested and No, with how many said so. The organizer
    /// can't answer, so for them only the numbers are there.</summary>
    private void Answers(Box at, OldEvent it)
    {
        B.Panel("answers panel", at);
        var row = at.Inset(24, 12);
        if (it.IsMine || IsOver(it))
        {
            B.Word("yes many", row.Part(0, 2).Top(60), Count(it.Going), 46, OldWatchUi.Align.Middle, shrink: 26);
            B.Word("maybe many", row.Part(1, 2).Top(60), Count(it.Interested), 46, OldWatchUi.Align.Middle, shrink: 26);
            B.Word("yes says", row.Part(0, 2).Foot(56), "Going", 28, OldWatchUi.Align.Middle, shrink: 20);
            B.Word("maybe says", row.Part(1, 2).Foot(56), "Interested", 28, OldWatchUi.Align.Middle, shrink: 20);
            return;
        }
        const float side = 100;
        Answer("yes", row.Left(side), "Yes", $"Yes: {Count(it.Going)}", OldEventsAnswer.Going);
        Answer("maybe", row with { X = row.X + side + 28, W = row.W - 2 * side - 56 }, "Interested", $"Interested: {Count(it.Interested)}", OldEventsAnswer.Interested);
        Answer("no", row.End(side), "No", "", OldEventsAnswer.No);

        void Answer(string id, Box place, string name, string many, OldEventsAnswer answer)
        {
            var on = it.Answer == answer;
            B.Key(id, place.Top(84), name, () =>
            {
                if (on) return;
                Do("", done => _data.Reply(it.Id, answer, done), answer switch
                {
                    OldEventsAnswer.Going => $"You're going to {Short(it.Name, 40)}.",
                    OldEventsAnswer.Interested => $"You're interested in {Short(it.Name, 40)}.",
                    _ => "You said no.",
                });
            }, on ? OldPaint.Main : OldPaint.Tool, size: 30);
            if (many.Length > 0) B.Word(id + " many", place.Foot(34), many, 24, OldWatchUi.Align.Middle, shrink: 20);
        }
    }

    private void Bottom(Box row, OldEvent it)
    {
        const float go = 300, invite = 240, share = 170;
        var organizer = row.LeftOf(go + invite + share + 2 * Gap);
        B.Panel("organizer panel", organizer);
        B.Tile("organizer", organizer.Left(row.H), it.Organizer.Picture, it.Organizer.Name, () => OldMenus.Open("profile", it.Organizer.Id));
        var words = organizer.RightOf(row.H, 20).Inset(0, 20);
        B.Word("organizer name", words.Row(0, 2, 0), it.Organizer.Name, 32, shrink: 20);
        B.Word("organizer says", words.Row(1, 2, 0), "Event Organizer", 26, shrink: 20);

        var tools = row with { X = organizer.Right + Gap, W = share };
        B.Key("share", tools.Row(0, 2), "Share", () => Do("", done => _data.Share(it.Id, done), "The link to this event is copied."), size: 30);
        B.Key("report", tools.Row(1, 2), "Report", () => Do("", done => _data.Report(it.Id, done), ""), OldPaint.Danger, size: 30, usable: !it.IsMine);

        var asking = tools with { X = tools.Right + Gap, W = invite };
        var choose = it.HasInstances && IsOn(it);
        B.Key("invite", choose ? asking.Row(0, 2) : asking, "Invite Players", () => Do("", done => _data.Invite(it.Id, done), ""), size: 30, usable: it.MayInvite && !IsOver(it));
        if (choose) B.Key("instances", asking.Row(1, 2), "Choose Instance", () => Enter("instances:" + it.Id), OldPaint.Go, size: 28);

        var ways = row.End(go);
        var (says, below, usable) = Way(it);
        B.Key("go", it.MayGoPrivately ? ways.Row(0, 2) : ways, says, () => GoTo(it, false), OldPaint.Main, size: it.MayGoPrivately ? 32 : 40, detail: it.MayGoPrivately ? "" : below, usable: usable && !_busy);
        if (it.MayGoPrivately) B.Key("go privately", ways.Row(1, 2), "Go Privately", () => GoTo(it, true), OldPaint.Go, size: 30, usable: !_busy);
    }

    private (string Says, string Below, bool Usable) Way(OldEvent it)
    {
        if (IsOver(it)) return ("Event Finished", "", false);
        if (it.IsHere) return ("In Event", "You're there now", false);
        if (IsOn(it)) return ("Go To", it.Inside is null ? "Happening now" : Here(it), it.MayGo);
        var left = it.Start - _data.Clock;
        var wait = left.TotalDays >= 2 ? $"Starts in {(int)left.TotalDays} days" : $"Starts in {(int)left.TotalHours:00}:{left.Minutes:00}:{left.Seconds:00}";
        return ("Go To", wait, it.MayGo);
    }

    private void GoTo(OldEvent it, bool privately) => Do($"Going to {Short(it.Name, 40)}…", done => _data.GoTo(it.Id, privately, done), "");

    private string Tell(OldEvent it)
    {
        if (IsOver(it)) return "This event is over.";
        if (it.InvitedBy.Length > 0) return $"{Short(it.InvitedBy, 30)} invited you. Will you come?";
        if (it.Answer == OldEventsAnswer.Invited) return "You're invited. Will you come?";
        if (it.Friends.Count > 0)
        {
            var others = it.Friends.Count - 1;
            return Short(it.Friends[0], 30) + others switch { 0 => " is going", 1 => " and 1 more friend are going", _ => $" and {others} more friends are going" };
        }
        return it.IsMine ? Means(it.Access) : "";
    }

    private void About(Box page, OldEvent it)
    {
        B.Word("name", page.Top(60), it.Name, 42, shrink: 24);
        var rest = page.Below(60, 14);
        if (it.Tags.Count > 0)
        {
            var row = rest.Top(ToolHeight);
            for (var i = 0; i < Math.Min(it.Tags.Count, MostTags); i++)
            {
                var tag = "#" + it.Tags[i];
                B.Key("tag " + i, row.Part(i, MostTags), tag, () =>
                {
                    _fill["search"] = _found = tag;
                    Enter("search");
                }, OldPaint.Go, size: 28, usable: _data.MaySearch);
            }
            rest = rest.Below(ToolHeight, 20);
        }
        B.Word("description", rest, it.Description, 30, OldWatchUi.Align.TopLeft, wrap: true, shrink: 22);
    }

    private void Guests(Box page, OldEvent it)
    {
        var foot = page.Foot(ToolHeight);
        B.Key("invite", foot.Left(300), "Invite Players", () => Do("", done => _data.Invite(it.Id, done), ""), size: 32, usable: it.MayInvite && !IsOver(it));
        if (_data.Guests(it.Id) is not { } guests) { Missing(page.Above(ToolHeight), "guests:" + it.Id, "Loading the guests…"); return; }
        if (guests.Count == 0) { Middle(page.Above(ToolHeight), it.MayInvite && !IsOver(it) ? "Nobody has been invited yet! Invite some friends." : "Nobody has answered yet."); return; }

        var row = page.Top(ToolHeight);
        Who(0, "Everyone", null, false);
        Who(1, "Going", OldEventsAnswer.Going, false);
        Who(2, "Interested", OldEventsAnswer.Interested, false);
        Who(3, "Invited", OldEventsAnswer.Invited, false);
        Who(4, "Friends", null, true);

        var list = page.Below(ToolHeight, 22).Above(ToolHeight, 22);
        var shown = guests.Where(g => (_who is null || g.Answer == _who) && (!_friends || g.IsFriend)).ToList();
        if (shown.Count == 0) Middle(list, _friends ? "None of your friends are on the list." : _who switch
        {
            OldEventsAnswer.Going => "Nobody is going yet.",
            OldEventsAnswer.Interested => "Nobody is interested yet.",
            _ => "Everyone who was invited has answered.",
        });
        const int each = GuestsAcross * GuestsDown;
        var turned = Pages("guests", foot, shown.Count, each);
        for (var i = 0; i < each && turned * each + i < shown.Count; i++)
        {
            var guest = shown[turned * each + i];
            PersonRow("guest " + i, list.Cell(i, GuestsAcross, GuestsDown, 24), guest.Picture, guest.Name, guest.Answer switch
            {
                OldEventsAnswer.Going => "Going",
                OldEventsAnswer.Interested => "Interested",
                OldEventsAnswer.No => "Not going",
                _ => "Invited",
            }, () => OldMenus.Open("profile", guest.Id));
        }

        void Who(int i, string name, OldEventsAnswer? answer, bool friends)
        {
            var many = guests.Count(g => (answer is null || g.Answer == answer) && (!friends || g.IsFriend));
            B.Key("who " + i, row.Part(i, 5), $"{name} ({Count(many)})", () =>
            {
                (_who, _friends) = (answer, friends);
                FirstPage("guests");
            }, (_who, _friends) == (answer, friends) ? OldPaint.Main : OldPaint.Go, size: 26);
        }
    }

    // ── Setup ──

    private void Setup(Box page, OldEvent it)
    {
        if (!it.IsMine || IsOver(it)) { Middle(page, "Only the organizer can change this event, and only until it's over."); return; }
        var access = _access is { } picked && picked.Id == it.Id ? picked.Access : it.Access;
        var changed = access != it.Access;
        Access(page.Cell(0, 2, 5, 22), access, to => _access = (it.Id, to), it.MayEdit);
        Change(1, "Change Location", "^" + it.Room.Name + (it.Subroom.Length > 0 ? "." + it.Subroom : ""), () => BeginPlace(it.Id));
        Change(2, "Change Time", Hours(it.Start, it.End), () => BeginTime(it.Id, it.Start, it.End));
        Change(3, "Change Date", Day(it.Start), () => BeginDate(it.Id, it.Start));
        Change(4, "Change Image", "", () => TakePicture(it.Id));
        B.Key("instances", page.Cell(5, 2, 5, 22), "View Instances", () => Enter("instances:" + it.Id), OldPaint.Go, detail: IsOn(it) ? "" : "None before it starts", usable: IsOn(it));
        var last = page.Cell(6, 2, 5, 22);
        if (!_data.MayOverflow) last = last with { W = page.W };
        B.Key("change 6", last, "Change Club", () => Enter("clubs:" + it.Id), detail: it.Club?.Name ?? "No club", usable: it.MayEdit && !_busy);
        if (_data.MayOverflow) Change(7, "More Options", it.Overflow ? "Overflow instances allowed" : "Single instance only", () => Enter("options:" + it.Id));
        B.Key("delete", page.Cell(8, 2, 5, 22), "Delete Event", () => Confirm("You CANNOT undo this action. Are you sure you want to delete this event?", "Delete Event",
            () => Confirm("Please confirm one more time that you wish to permanently delete this event.", "Delete Event", () => Delete(it), true), true), OldPaint.Danger);
        B.Key("save", page.Cell(9, 2, 5, 22), "Save Changes", () => Do("Saving…", done => _data.SetAccess(it.Id, access, problem =>
        {
            if (problem is null) _access = null;
            done(problem);
        }), "Saved."), OldPaint.Main, usable: changed && !_busy);
        _note = changed ? Means(access) + " Not saved yet." : Means(access);

        void Change(int cell, string name, string now, Action press) => B.Key("change " + cell, page.Cell(cell, 2, 5, 22), name, press, detail: now, usable: it.MayEdit && !_busy);
    }

    /// <summary>Takes as long as the player wants, so nothing waits for it.</summary>
    private void TakePicture(string id) => _data.ChangePicture(id, problem => Say(problem ?? "Image changed."));

    private void Delete(OldEvent it) => Do("Deleting event…", done => _data.Delete(it.Id, done), "Event deleted.", () => Go("mine"));

    /// <summary>The old slider: a title, three places, and their names below.</summary>
    private void Access(Box at, OldEventsAccess now, Action<OldEventsAccess> set, bool usable = true)
    {
        var third = at.H / 3;
        B.Word("access says", at.Top(third), "Event Accessibility", 28, OldWatchUi.Align.Middle, shrink: 20);
        B.Slider("access", at with { Y = at.Y + third + 2, H = third - 4 }, (int)now / 2f, to => set((OldEventsAccess)(int)Math.Round(to * 2)), usable);
        var names = at.Foot(third);
        B.Word("access public", names.Part(0, 3, 10), "Public", 26, shrink: 20, color: Ink(OldEventsAccess.Public));
        B.Word("access unlisted", names.Part(1, 3, 10), "Unlisted", 26, OldWatchUi.Align.Middle, shrink: 20, color: Ink(OldEventsAccess.Unlisted));
        B.Word("access private", names.Part(2, 3, 10), "Private", 26, OldWatchUi.Align.Right, shrink: 20, color: Ink(OldEventsAccess.Private));

        int Ink(OldEventsAccess of) => of == now ? OldPaint.Heading : OldPaint.White;
    }

    private static string Means(OldEventsAccess access) => access switch
    {
        OldEventsAccess.Public => "Public: everyone can find this event, and guests can invite others.",
        OldEventsAccess.Unlisted => "Unlisted: it isn't in lists or search, but guests can invite others.",
        _ => "Private: only people you invite can come.",
    };

    private void Instances(Box page, OldEvent it)
    {
        var foot = page.Foot(ToolHeight);
        var asked = "instances:" + it.Id;
        B.Key("refresh", foot.Left(260), "Refresh", () => _data.Reload(asked), icon: OldIcons.Refresh, size: 32);
        var list = page.Above(ToolHeight, 24);
        if (_data.Instances(it.Id) is not { } all) { Missing(list, asked, "Loading the instances…"); return; }
        if (all.Count == 0) { Middle(list, IsOn(it) ? "Nobody is in this event yet. Go To on its page opens the first instance." : "There are no instances. They open when the event starts."); return; }
        var turned = Pages("instances", foot, all.Count, InstancesDown);
        for (var i = 0; i < InstancesDown && turned * InstancesDown + i < all.Count; i++)
        {
            var one = all[turned * InstancesDown + i];
            var row = list.Row(i, InstancesDown, 24);
            B.Panel($"instance {i} panel", row);
            // Only the one the organizer is in can be closed off, and not opened again.
            var closes = it.IsMine && one.IsHere;
            var ends = 190 + 16 + (closes ? 260 + Gap : 0);
            var words = row.Inset(20, 8).LeftOf(ends, 20);
            B.Word($"instance {i} name", words.Top(words.H * .54f), "^" + one.Name, 32, shrink: 20);
            var says = $"{one.Players} of {one.Capacity} players, open for {Long(one.Age)}" + (one.IsPrivate ? ", private" : "");
            B.Word($"instance {i} says", words.Foot(words.H * .44f), says, 24, shrink: 20);
            var keys = row.Inset(16, (row.H - Math.Min(row.H, 72)) / 2);
            var (full, shut) = (one.Players >= one.Capacity, one.IsPrivate && !it.IsMine);
            B.Key($"instance {i} go", keys.End(190), one.IsHere ? "You're Here" : full ? "Full" : shut ? "Private" : "Go To", () => Do("Going there…", done => _data.Join(it.Id, one.Id, done), ""), OldPaint.Go, size: 30, usable: !one.IsHere && !full && !shut && !_busy);
            if (closes) B.Key($"instance {i} lock", keys.LeftOf(190).End(260), one.IsPrivate ? "Private" : "Make Private", () => Confirm("Nobody new can go to this instance after that, and you can't undo it. Are you sure?", "Make Private",
                () => Do("", done => _data.MakePrivate(it.Id, one.Id, done), "Nobody new can go to this instance.")), one.IsPrivate ? OldPaint.Main : OldPaint.Tool, size: 28, icon: OldIcons.Lock, usable: !one.IsPrivate && !_busy);
        }
    }

    // ── A new event ──

    private void BeginNew()
    {
        var start = _data.Clock.AddMinutes(20);
        start = start.Date.AddMinutes(Math.Ceiling(start.TimeOfDay.TotalMinutes / 5) * 5);
        _new = new OldEventsDraft { Start = start, End = start + Shortest };
        (_fill["new name"], _fill["new description"], _wantedRoom, _wantedClub) = ("", "", "", "");
        _data.DraftPicture = null;
    }

    private void Create(Box page)
    {
        if (_data.WhyNotCreate is { Length: > 0 } why) { Middle(page, why); return; }
        if (_wantedRoom.Length > 0 && _data.Room(_wantedRoom) is { } wanted) (_new.Room, _new.Subroom, _wantedRoom) = (wanted, null, "");
        if (_wantedClub.Length > 0 && _data.Clubs() is { } clubs) (_new.Club, _wantedClub) = (clubs.FirstOrDefault(c => c.Id == _wantedClub), "");

        const float middleHeight = 160, bottomHeight = 100, apart = 32;
        var top = page.Above(middleHeight + bottomHeight + apart, apart);
        B.Tile("new picture", top.Left(300), _data.DraftPicture, "Add a picture", () => TakePicture(""));
        var fields = top.RightOf(300, 40);
        const float line = 76, between = 20;
        _new.Name = Field("new name", fields.Top(line), "Event name", LongestName);
        _new.Description = Field("new description", fields.Below(line, between).Above(line, between), "What would players want to know about it?", LongestText, true);
        B.Key("new tags", fields.Foot(line), _new.Tags.Count == 0 ? "Set Tags" : TagLine(_new.Tags), () => BeginTags("", _new.Tags));

        var middle = page.Above(bottomHeight, apart).Foot(middleHeight);
        // The time needs the most room, a date the least.
        const float place = 240, date = 206, time = 262;
        Pick(0, middle.Left(place), "Select ^location", "Location", _wantedRoom.Length > 0 ? "Loading…" : _new.Room is { } room ? "^" + room.Name : "", () => BeginPlace(""));
        Pick(1, middle.RightOf(place).Left(date), "Set Date", "Date", _new.Start.ToString("ddd, MMM d", Words), () => BeginDate("", _new.Start));
        Pick(2, middle.RightOf(place + Gap + date).Left(time), "Set Time", "Time", Hours(_new.Start, _new.End), () => BeginTime("", _new.Start, _new.End));
        Access(middle.RightOf(place + date + time + 2 * Gap, 40), _new.Access, to => _new.Access = to);

        var bottom = page.Foot(bottomHeight);
        B.Word("new says", bottom.LeftOf(290 + 310 + Gap, 24), Means(_new.Access), 26, wrap: true, shrink: 20);
        var options = bottom.LeftOf(310).End(290);
        if (_data.MayOverflow) B.Key("new options", options, "More Options", () => Enter("options:"), size: 32, detail: _new.Club is { } club ? Short(club.Name, 24) : "");
        else B.Key("new options", options, _new.Club is { } its ? Short(its.Name, 24) : "Select Club", () => Enter("clubs:"), size: 32, detail: _new.Club is null ? "" : "Club", over: true);
        B.Key("new create", bottom.End(310), "Create", MakeIt, OldPaint.Main, size: 40, usable: !_busy);
        _note = _new.Name.Length > LongestName ? $"Name too long! {_new.Name.Length} of {LongestName} letters."
            : _new.Description.Length > LongestText ? $"Description too long! {_new.Description.Length} of {LongestText} letters." : "";

        void Pick(int i, Box at, string empty, string label, string value, Action press) =>
            B.Key("new pick " + i, at, value.Length > 0 ? value : empty, press, size: value.Length > 0 ? 30 : 27, detail: value.Length > 0 ? label : "", over: true);
    }

    private void MakeIt()
    {
        var wrong = NameProblem(_new.Name) ?? (_new.Description.Length > LongestText ? "Description too long!"
            : _new.Tags.Count == 0 ? "Please select a tag for your event!"
            : _new.Room is null ? "Please choose a location!"
            : _new.Start < _data.Clock ? "The start of your event has passed. Please choose a later time." : null);
        if (wrong is not null) { Say(wrong); return; }
        var id = "";
        Do("Creating Event…", done => _data.Create(_new, (problem, made) => { id = made; done(problem); }), "Event Created!", () =>
        {
            BeginNew();
            if (_fromList) Swap("event:" + id);
            else
            {
                Go("mine");
                Enter("event:" + id);
            }
        });
    }

    private static string? NameProblem(string name) => name.Length < ShortestName ? "Name too short!" : name.Length > LongestName ? "Name too long!" : null;

    // ── The dialogs ──

    private void EditText(OldEvent it, string what)
    {
        _fill[what == "name" ? "text" : "text lines"] = what == "name" ? it.Name : it.Description;
        Enter($"{what}:{it.Id}");
    }

    private void Text(Box page, OldEvent it, string what)
    {
        var isName = what == "name";
        var most = isName ? LongestName : LongestText;
        var at = page.Below(40, 0);
        var place = at.Below(50, 10);
        var text = isName ? Field("text", place.Top(84), "Event name", LongestName) : Field("text lines", place.Above(100, 30), "What would a player want to know about your event?", LongestText, true);
        B.Word("text says", at.Top(50).LeftOf(300), isName ? "Event Name:" : "Event Description:", 34, shrink: 24);
        B.Word("text many", at.Top(50).End(300), $"{text.Length} of {most}", 28, OldWatchUi.Align.Right, shrink: 20, color: text.Length > most ? OldPaint.Heading : OldPaint.White);
        var wrong = isName ? text.Length is > 0 and < ShortestName ? "Event name too short!" : text.Length > most ? "Event name too long!" : null : text.Length > most ? "Description too long!" : null;
        _note = wrong ?? "";
        Decide(page, wrong is null && (!isName || text.Length > 0) && text != (isName ? it.Name : it.Description), () =>
            Do("Saving…", done => { if (isName) _data.SetName(it.Id, text, done); else _data.SetDescription(it.Id, text, done); }, "Saved.", Back));
    }

    private void BeginTags(string id, IReadOnlyList<string> tags)
    {
        _tags.Clear();
        _tags.AddRange(tags.Take(1));
        _fill["more tags"] = string.Join(", ", tags.Skip(1));
        Enter("tags:" + id);
    }

    /// <summary>The old dialog, but one popular tag is a must now: it is the
    /// event's main tag. The rest can be anything.</summary>
    private void Tags(Box page, string id)
    {
        B.Word("tags more", page.Top(44), $"Add up to {MostTags - 1} #tags, separated by commas:", 30, shrink: 22);
        var more = Field("more tags", page.Below(44, 8).Top(82), "Such as: music, party").Split(new[] { ',', ' ', '#' }, StringSplitOptions.RemoveEmptyEntries);
        var popularOnes = page.Below(44 + 8 + 82, 16).Above(100, 24);
        B.Word("tags say", popularOnes.Top(ToolHeight).LeftOf(300), "Popular tags: pick the one that fits best.", 30, shrink: 22);
        var grid = popularOnes.Below(ToolHeight, 14);

        if (_data.PopularTags() is { } popular)
        {
            // The one it has may not be popular any more.
            var all = _tags.Count > 0 && !popular.Contains(_tags[0]) ? _tags.Concat(popular).ToList() : popular;
            const int each = TagsAcross * TagsDown;
            var turned = Pages("popular", popularOnes.Top(ToolHeight), all.Count, each);
            for (var i = 0; i < each && turned * each + i < all.Count; i++)
            {
                var tag = all[turned * each + i];
                B.Key("popular " + i, grid.Cell(i, TagsAcross, TagsDown, 20), "#" + tag, () => { _tags.Clear(); _tags.Add(tag); }, _tags.Contains(tag) ? OldPaint.Main : OldPaint.Go, size: 28);
            }
        }
        else Middle(grid, "Loading popular tags…");

        var wrong = more.Length >= MostTags ? $"You can only add up to {MostTags - 1} tags"
            : more.FirstOrDefault(t => t.Length > LongestTag) is { } wide ? $"Maximum {LongestTag} characters per tag: {Short(wide, 24)}"
            : more.FirstOrDefault(t => !t.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '.' or '-')) is { } odd ? $"Invalid tag: {Short(odd, 24)}"
            : more.Concat(_tags).GroupBy(t => t.ToLowerInvariant()).FirstOrDefault(g => g.Count() > 1) is { } twice ? $"All tags must be unique: {twice.Key}" : null;
        _note = wrong ?? (_tags.Count == 0 ? "Please select a popular tag for your event!" : "");
        Decide(page, wrong is null && _tags.Count > 0, () =>
        {
            var chosen = _tags.Concat(more).ToList();
            if (id.Length > 0) Do("Saving…", done => _data.SetTags(id, chosen, done), "Saved.", Back);
            else
            {
                _new.Tags = chosen;
                Back();
            }
        });
    }

    private void BeginDate(string id, DateTime start)
    {
        FillDate(start);
        Enter("date:" + id);
    }

    private void FillDate(DateTime day)
    {
        _day = day.Date;
        (_fill["month"], _fill["day"], _fill["year"]) = ($"{day.Month}", $"{day.Day}", $"{day.Year}");
    }

    /// <summary>Three fields like it always had, and arrows below them for
    /// who doesn't want to type.</summary>
    private void Date(Box page, string id)
    {
        B.Word("date says", page.Top(60), "Enter a date:", 38, shrink: 24);
        var columns = page.Below(90, 0).Top(300).Inset(60, 0);
        var month = Column(0, "Month:", "month", "MM", by => _day.AddMonths(by));
        var day = Column(1, "Day:", "day", "DD", by => _day.AddDays(by));
        var year = Column(2, "Year:", "year", "YYYY", by => _day.AddYears(by));

        string? wrong = null;
        if (month is not (>= 1 and <= 12)) wrong = "Month must be between 1 and 12";
        else if (year is not (>= 2000 and <= 2999)) wrong = "Please enter the whole year, such as " + _data.Clock.Year;
        else if (day is not >= 1 || day > DateTime.DaysInMonth(year.Value, month.Value)) wrong = $"Day must be between 1 and {DateTime.DaysInMonth(year.Value, month.Value)}";
        else if ((_day = new DateTime(year.Value, month.Value, day.Value)) < _data.Clock.Date) wrong = "That day has passed. Please choose a later one.";
        B.Word("date tells", page.Below(90 + 300, 24).Top(70), wrong ?? _day.ToString("dddd, MMMM d, yyyy", Words), 36, OldWatchUi.Align.Middle, shrink: 22, color: wrong is null ? OldPaint.White : OldPaint.Heading);

        Decide(page, wrong is null, () =>
        {
            var (start, end) = id.Length > 0 && _data.Event(id) is { } it ? (it.Start, it.End) : (_new.Start, _new.End);
            SetTimes(id, _day + start.TimeOfDay, _day + start.TimeOfDay + (end - start));
        });

        int? Column(int i, string label, string field, string hint, Func<int, DateTime> step)
        {
            var at = columns.Part(i, 3, 80);
            B.Word(field + " says", at.Top(50), label, 32, OldWatchUi.Align.Middle, shrink: 22);
            var typed = Field(field, at.Below(50, 10).Top(90), hint);
            var keys = at.Foot(100);
            B.Key(field + " less", keys.Part(0, 2), "", () => FillDate(step(-1)), icon: OldIcons.Minus);
            B.Key(field + " more", keys.Part(1, 2), "", () => FillDate(step(1)), icon: OldIcons.Plus);
            return int.TryParse(typed, out var number) ? number : null;
        }
    }

    private void BeginTime(string id, DateTime start, DateTime end)
    {
        FillTimes(start.TimeOfDay, end.TimeOfDay);
        Enter("time:" + id);
    }

    private void FillTimes(TimeSpan start, TimeSpan end)
    {
        (_fill["start hour"], _fill["start minute"], _startPm) = Fields(start);
        (_fill["end hour"], _fill["end minute"], _endPm) = Fields(end);

        static (string, string, bool) Fields(TimeSpan at) => ($"{(at.Hours + 11) % 12 + 1}", $"{at.Minutes:00}", at.Hours >= 12);
    }

    private void Time(Box page, string id)
    {
        B.Word("time now", page.Top(50), "Current time: " + Clock(_data.Clock), 30, shrink: 22);
        var rows = page.Below(50, 16).Above(100 + 90, 20);
        var start = Row(0, "Start", _startPm);
        var end = Row(1, "End", _endPm);
        if (start.Wrong is null) _from = start.At;
        if (end.Wrong is null) _to = end.At;

        string? wrong = start.Wrong ?? end.Wrong;
        var length = Between(_from, _to);
        if (wrong is null && length < Shortest) wrong = "Events have to be at least 30 minutes long.";
        var tells = wrong ?? (_to <= _from ? "It ends the next day." : "");

        var lengths = rows.Row(2, 3, 24);
        var usable = start.Wrong is null && end.Wrong is null;
        B.Word("length says", lengths.Left(230), "Length", 34, shrink: 24);
        B.Word("length value", lengths with { X = lengths.X + 258, W = 640 }, usable ? Long(length) : "", 34, shrink: 24);
        Steps("length", lengths, usable, by => Later(length + TimeSpan.FromMinutes(30 * by)));
        B.Word("time tells", page.Above(100, 24).Foot(70), tells, 32, OldWatchUi.Align.Middle, shrink: 22, color: wrong is null ? OldPaint.White : OldPaint.Heading);

        Decide(page, wrong is null, () =>
        {
            var day = (id.Length > 0 && _data.Event(id) is { } it ? it.Start : _new.Start).Date;
            SetTimes(id, day + start.At, day + start.At + length);
        });

        (TimeSpan At, string? Wrong) Row(int i, string name, bool pm)
        {
            var (row, key) = (rows.Row(i, 3, 24), name.ToLowerInvariant());
            row = row.Inset(0, Math.Max(0, (row.H - 88) / 2));
            B.Word(key + " says", row.Left(230), name + " Time", 34, shrink: 24);
            var hour = Field(key + " hour", row with { X = row.X + 258, W = 170 }, "HH");
            B.Word(key + " colon", row with { X = row.X + 428, W = 28 }, ":", 40, OldWatchUi.Align.Middle);
            var minute = Field(key + " minute", row with { X = row.X + 456, W = 170 }, "MM");
            var isStart = i == 0;
            Half("AM", 654, false, pm);
            Half("PM", 794, true, pm);

            string? bad = null;
            if (!int.TryParse(hour, out var h) || h is < 1 or > 12) bad = $"{name} hour must be between 1 and 12";
            else if (!int.TryParse(minute, out var m) || m is < 0 or > 59) bad = $"{name} minute must be between 0 and 59";
            else
            {
                var at = new TimeSpan(h % 12 + (pm ? 12 : 0), m, 0);
                Steps(key, row, true, by => Move(isStart, at, by));
                return (at, null);
            }
            Steps(key, row, false, _ => { });
            return (default, bad);

            void Half(string says, float x, bool isPm, bool now) => B.Key($"{key} {says}", row with { X = row.X + x, W = 112 }, says, () =>
            {
                if (isStart) _startPm = isPm;
                else _endPm = isPm;
            }, now == isPm ? OldPaint.Main : OldPaint.Go, size: 32);
        }

        // On the quarter hours; an earlier or later start takes the end along.
        void Move(bool isStart, TimeSpan at, int by)
        {
            var minutes = at.TotalMinutes;
            var to = InDay(TimeSpan.FromMinutes(by > 0 ? Math.Floor(minutes / 15) * 15 + 15 : Math.Ceiling(minutes / 15) * 15 - 15));
            if (isStart) FillTimes(to, InDay(to + Between(_from, _to)));
            else FillTimes(_from, to);
        }

        void Later(TimeSpan much)
        {
            much = much < Shortest ? Shortest : much > Longest ? Longest : much;
            FillTimes(_from, InDay(_from + much));
        }

        void Steps(string key, Box row, bool can, Action<int> step)
        {
            var at = row.Inset(0, Math.Max(0, (row.H - 88) / 2)).End(2 * 118 + Gap);
            B.Key(key + " less", at.Part(0, 2), "", () => step(-1), icon: OldIcons.Minus, usable: can);
            B.Key(key + " more", at.Part(1, 2), "", () => step(1), icon: OldIcons.Plus, usable: can);
        }

        static TimeSpan InDay(TimeSpan at) => TimeSpan.FromMinutes((at.TotalMinutes % 1440 + 1440) % 1440);
        static TimeSpan Between(TimeSpan from, TimeSpan to) => to > from ? to - from : to - from + Longest;
    }

    private void SetTimes(string id, DateTime start, DateTime end)
    {
        if (start < _data.Clock) { Say("That time has passed. Please choose a later one."); return; }
        if (id.Length > 0) Do("Saving…", done => _data.SetTimes(id, start, end, done), "Saved.", Back);
        else
        {
            (_new.Start, _new.End) = (start, end);
            Back();
        }
    }

    private void BeginPlace(string id)
    {
        _fill["place"] = _roomWords = _data.MyName;
        Enter("place:" + id);
    }

    private void Place(Box page, string id)
    {
        var top = page.Top(SearchHeight);
        var typed = Field("place", top.LeftOf(200), "Search by name or @creator");
        B.Key("place now", top.End(200), "Search", () => { _roomWords = typed; FirstPage("places"); });
        var foot = page.Foot(ToolHeight);
        var grid = page.Below(SearchHeight, 22).Above(ToolHeight, 18);
        if (_data.Rooms(_roomWords) is not { } rooms) { Missing(grid, "rooms:" + _roomWords, "Loading rooms…"); return; }
        if (rooms.Count == 0) Middle(grid, _roomWords == _data.MyName ? "You don't have any rooms yet. Search for one to hold your event in." : $"No rooms found for \"{Short(_roomWords, 40)}\".");
        const int each = RoomsAcross * RoomsDown;
        var words = _roomWords;
        var turned = Pages("places", foot, rooms.Count, each, _data.HasMoreRooms(words), () => _data.MoreRooms(words));
        for (var i = 0; i < each && turned * each + i < rooms.Count; i++)
        {
            var room = rooms[turned * each + i];
            RoomCard("place " + i, grid.Cell(i, RoomsAcross, RoomsDown), room.Picture, "^" + room.Name, room.Creator, () =>
            {
                (_picked, _askWhere) = (room, false);
                Enter("subrooms:" + id);
            });
        }
        B.Word("place says", foot.LeftOf(300), "Pick the room for your event.", 28, shrink: 20);
    }

    private void Subrooms(Box page, string id)
    {
        if (_picked is not { } room) { Back(); return; }
        B.Word("subrooms say", page.Top(60), $"Where in ^{room.Name}?", 38, shrink: 24);
        var foot = page.Foot(ToolHeight);
        var list = page.Below(60, 20).Above(ToolHeight, 18);
        if (_data.Subrooms(room.Id) is not { } all) { Missing(list, "subrooms:" + room.Id, "Loading the subrooms…"); return; }
        if (all.Count == 0) { Middle(list, "Events can't be held in this room. Go back and pick another one."); return; }
        // With only one there is nothing to choose; it's shown when that went wrong.
        if (!_askWhere && !_busy)
        {
            _askWhere = true;
            if (all.Count == 1 && all[0].Capacity >= 2) { Pick(all[0]); return; }
        }
        const int each = 3 * 5;
        var turned = Pages("subrooms", foot, all.Count, each);
        for (var i = 0; i < each && turned * each + i < all.Count; i++)
        {
            var one = all[turned * each + i];
            B.Key("subroom " + i, list.Cell(i, 3, 5), one.Name, () => Pick(one), OldPaint.Go, size: 30, detail: one.Capacity == 1 ? "1 player" : $"{one.Capacity} players", usable: one.Capacity >= 2 && !_busy);
        }
        if (all.Any(s => s.Capacity < 2)) _note = "Events need room for at least 2 players.";

        void Pick(OldEventsSubroom one)
        {
            if (id.Length > 0) Do("Saving…", done => _data.SetPlace(id, room, one, done), "Saved.", Done);
            else
            {
                (_new.Room, _new.Subroom) = (room, one);
                Done();
            }
        }
        void Done()
        {
            Back();
            Back();
        }
    }

    /// <summary>For a new event its club is in here too; Setup has a button
    /// for that. What needs overflow instances shows up once they're on.</summary>
    private void Options(Box page, OldEvent? it)
    {
        var rows = page.Below(20, 0).Top(5 * 100 + 4 * 24);
        var next = 0;
        if (it is null)
        {
            var row = Next();
            Says(row, "club", "Club", "Hold this event for a club you help run.", 460);
            B.Key("club pick", row.End(440).Inset(0, 12), _new.Club?.Name ?? "No Club", () => Enter("clubs:"), OldPaint.Go, size: 30);
        }

        var (overflow, chat, speak, ask) = it is null ? (_new.Overflow, _new.RoomChat, _new.Speak, _new.AskToSpeak) : (it.Overflow, it.RoomChat, it.Speak, it.AskToSpeak);
        Toggle("overflow", Next(), "Overflow Instances", overflow, on => Set(() => _new.Overflow = on, (id, done) => _data.SetOverflow(id, on, done)),
            "More copies of the room open when it's full. Otherwise there is only one.", !_busy);
        if (!overflow)
        {
            _note = "With overflow instances, you can also share room chat and broadcast to all of them.";
            return;
        }
        Toggle("chat", Next(), "Shared Room Chat", chat, on => Set(() => _new.RoomChat = on, (id, done) => _data.SetRoomChat(id, on, done)),
            "Room chat reaches everyone in the event, in every instance.", !_busy);
        Who("speak", "Who Can Broadcast", "Seen and heard in every instance.", "Organizer", speak, who => Set(() => _new.Speak = who, (id, done) => _data.SetSpeak(id, who, done)));
        if (speak != OldEventsSpeakers.Everyone)
            Who("ask", "Who Can Ask to Broadcast", "", "Nobody", ask, who => Set(() => _new.AskToSpeak = who, (id, done) => _data.SetAskToSpeak(id, who, done)));

        Box Next() => rows.Row(next++, 5, 24);
        void Set(Action draft, Action<string, Action<string?>> save)
        {
            if (it is null) draft();
            else Do("Saving…", done => save(it.Id, done), "Saved.");
        }
        void Says(Box at, string id, string name, string detail, float end)
        {
            var words = at.LeftOf(end, 20);
            B.Word(id + " name", detail.Length > 0 ? words.Top(at.H * .56f) : words, name, 32, shrink: 22);
            if (detail.Length > 0) B.Word(id + " detail", words.Foot(at.H * .44f), detail, 24, shrink: 20);
        }
        void Who(string id, string name, string detail, string fewest, OldEventsSpeakers now, Action<OldEventsSpeakers> pick)
        {
            var at = Next();
            const float keys = 3 * 240 + 2 * Gap;
            Says(at, id, name, detail, keys);
            for (var k = 0; k < 3; k++)
            {
                var who = (OldEventsSpeakers)k;
                B.Key($"{id} {k}", at.End(keys).Inset(0, 14).Part(k, 3), k == 0 ? fewest : k == 1 ? "Owners & Hosts" : "Everyone", () => { if (who != now) pick(who); }, who == now ? OldPaint.Main : OldPaint.Go, size: 27, usable: !_busy);
            }
        }
    }

    private void Clubs(Box page, OldEvent? it)
    {
        B.Word("clubs say", page.Top(60), "Which club is this event for?", 38, shrink: 24);
        var foot = page.Foot(ToolHeight);
        var list = page.Below(60, 20).Above(ToolHeight, 18);
        if (_data.Clubs() is not { } clubs) { Missing(list, "clubs", "Loading your clubs…"); return; }
        var now = it is null ? _new.Club?.Id : it.Club?.Id;
        const int each = 3 * 5;
        var turned = Pages("clubs", foot, clubs.Count + 1, each);
        for (var i = 0; i < each && turned * each + i <= clubs.Count; i++)
        {
            var club = turned * each + i is var at and > 0 ? clubs[at - 1] : null;
            B.Key("club " + i, list.Cell(i, 3, 5), club?.Name ?? "No Club", () => Pick(club), club?.Id == now ? OldPaint.Main : OldPaint.Go, size: 30, usable: !_busy);
        }
        if (clubs.Count == 0) _note = "None of your clubs let you hold events for them.";

        void Pick(OldEventsClub? club)
        {
            if (it is not null) Do("Saving…", done => _data.SetClub(it.Id, club, done), "Saved.", Back);
            else
            {
                _new.Club = club;
                Back();
            }
        }
    }

    // ── Small things ──

    /// <summary>Cancel and Save at the bottom of a dialog.</summary>
    private void Decide(Box page, bool usable, Action save)
    {
        var keys = page.Foot(100).Inset(160, 0);
        B.Key("cancel", keys.Part(0, 2), "Cancel", Back, OldPaint.Go);
        B.Key("save", keys.Part(1, 2), "Save", save, OldPaint.Main, usable: usable && !_busy);
    }

    /// <summary>Loading, or what went wrong and a way to try again.</summary>
    private void Missing(Box area, object asked, string loading)
    {
        if (_data.Problem(asked) is not { } problem) { Middle(area, loading); return; }
        Middle(area.Above(130), problem);
        B.Key("again", area.Foot(120).Inset((area.W - 360) / 2, 15), "Try Again", () => _data.Reload(asked), OldPaint.Main);
    }

    private string Field(string id, Box at, string hint, int limit = 0, bool lines = false)
    {
        var text = B.Field(id, at, hint, "", limit, lines);
        if (_fill.Remove(id, out var fill)) B.SetField(id, text = fill);
        return text.Trim();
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

    private bool IsOn(OldEvent it) => it.Start <= _data.Clock && _data.Clock < it.End;
    private bool IsOver(OldEvent it) => it.End <= _data.Clock;

    private string When(DateTime at) => (at.Date - _data.Clock.Date).Days switch
    {
        0 => "Today ",
        1 => "Tomorrow ",
        _ when at.Year == _data.Clock.Year => at.ToString("MMM d, ", Words),
        _ => at.ToString("M/d/yy ", Words),
    } + Clock(at);

    private static string Clock(DateTime at) => at.ToString("h:mm tt", Words);
    private static string Day(DateTime at) => at.ToString("dddd, MMMM d", Words);
    private static string Hours(DateTime start, DateTime end) => $"{Clock(start)} - {Clock(end)}";

    private static string Long(TimeSpan time)
    {
        var minutes = (int)time.TotalMinutes;
        var (h, m) = (minutes / 60, minutes % 60);
        var hours = h == 1 ? "1 hour" : $"{h} hours";
        var rest = m == 1 ? "1 minute" : $"{m} minutes";
        return h == 0 ? rest : m == 0 ? hours : $"{hours} {rest}";
    }

    private static string TagLine(IReadOnlyList<string> tags)
    {
        const int most = 56;
        var line = string.Join("  ", tags.Select(t => "#" + t));
        return line.Length <= most ? line : line[..most].TrimEnd() + "…";
    }

    private static (string What, string About) Split(string view) => view.IndexOf(':') is var at and >= 0 ? (view[..at], view[(at + 1)..]) : (view, "");

    private static string Short(string text, int most) => text.Length <= most ? text : text[..(most - 1)].TrimEnd() + "…";

    /// <summary>999 as it is, then 1.2k, 15k.</summary>
    private static string Count(int n) => n < 1000 ? n.ToString() : n < 10_000 ? (n / 100 / 10.0).ToString("0.#", Words) + "k" : n / 1000 + "k";

    private static object Info => OldIcons.Draw("events info", (x, y) => OldIcons.Any(OldIcons.Disc(x, y, .5, .18, .11), OldIcons.Rect(x, y, .41, .37, .59, .92, .05)));
}
