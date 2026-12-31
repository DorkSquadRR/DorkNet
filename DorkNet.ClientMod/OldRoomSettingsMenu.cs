// Room Settings, laid out like the 2021 watch had it: a tab for the room and
// one for the subroom, both a grid of switches that turns over with wide
// arrows. What came since then is in the free places of that grid and in two
// more tabs, Subrooms and More.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed class OldRoomSettingsMenu : OldMenu
{
    private const float NoteHeight = 44, FootHeight = 90, PagingHeight = 90, PagingGap = 24, PageArrow = 120, Small = 8, TickSide = 100;
    private const int Across = 2, Down = 3, RowsDown = 4, MostDots = 10, RoomsAcross = 4, RoomsDown = 2, PhotosAcross = 4, PhotosDown = 3, UsesDown = 3;
    private const int LongestNote = 140, LongestTitle = 24, LongestSubtitle = 150, LongestName = 128, LongestSaid = 24;

    private readonly IOldRoomSettingsData _data;
    private readonly Dictionary<string, int> _page = new();
    private readonly Dictionary<string, string> _filled = new();
    private string _arg = "", _told = "", _busy = "", _search = "";
    private float _toldUntil;
    private int _run;
    private OldRoomSettingsPage? _opens;

    // What was changed and isn't saved yet.
    private string _editing = "", _name = "";
    private int? _capacity;
    private OldRoomSettingsSave? _publicSave;
    private OldRoomSettingsWarning _warnings;
    private OldRoomSettingsLoading _loading = new(null, "", "");

    public OldRoomSettingsMenu(IOldRoomSettingsData data) => _data = data;

    protected override void Closed() => _data.Close();

    /// <summary>The page that a link such as "12:permissions" means, if it is
    /// one the old watch still has.</summary>
    public static (string Room, OldRoomSettingsPage? Page) Direct(string arg)
    {
        var (room, part) = Parts(arg);
        return (room, part switch
        {
            "permissions" => OldRoomSettingsPage.Permissions,
            "roles" => OldRoomSettingsPage.Roles,
            "bans" => OldRoomSettingsPage.Bans,
            "ai" => OldRoomSettingsPage.Ai,
            _ => null,
        });
    }

    private static (string Name, string Of) Parts(string text) => text.IndexOf(':') is var at and >= 0 ? (text[..at], text[(at + 1)..]) : (text, "");

    protected override string Start(string arg)
    {
        (_arg, _opens) = Direct(arg);
        (_told, _busy, _search, _editing) = ("", "", "", "");
        _run++;
        _page.Clear();
        _filled.Clear();
        return _opens is not null ? "more" : Parts(arg).Of == "subrooms" ? "subrooms" : "room";
    }

    protected override void Draw(Box all)
    {
        var (view, of) = Parts(View);
        Title(view switch
        {
            "warnings" => "Content Warnings",
            "add" => "Create Subroom",
            "move" => "Move Subroom",
            "saves" => "Select Save Version",
            "loading" or "preview" => "Loading Screen",
            "photo" => "Choose Photo",
            "cloud" or "variable" => "Cloud Data",
            "creator" => "Select Room Creator",
            "delete" or "deleted" => "Delete Room",
            _ => "Room Settings",
        });
        if (view == "deleted") { Middle(all, "The room is deleted."); return; }
        if (_opens is { } page && _data.OpenAtOnce(page, _arg)) _opens = null;
        if (_data.Room(_arg) is not { } room) { Waiting(all, "Loading the room…"); return; }
        if (room.WhyHidden.Length > 0) { Middle(all, room.WhyHidden); return; }
        OpenLinked(room);
        switch (view)
        {
            case "here": SubroomTab(TabRow(all), room); break;
            case "subrooms": Subrooms(TabRow(all), room); break;
            case "more": More(TabRow(all), room); break;
            case "warnings": Warnings(all, room); break;
            case "subroom": OneSubroom(all, room, of); break;
            case "add": Add(all, room); break;
            case "move": Move(all, room, of); break;
            case "saves": PublicSaves(all, room, of); break;
            case "loading": LoadingScreen(all, room); break;
            case "photo": ChoosePhoto(all); break;
            case "preview": Preview(all, room); break;
            case "cloud": Cloud(all, room); break;
            case "variable": Variable(all, room, of); break;
            case "creator": NewCreator(all, room); break;
            case "delete": Delete(all, room); break;
            default: RoomTab(TabRow(all), room); break;
        }
    }

    private Box TabRow(Box all)
    {
        Tabs(all.Top(TabHeight), ("Room Settings", "room"), ("Subroom Settings", "here"), ("Subrooms", "subrooms"), ("More", "more"));
        return all.Below(TabHeight, 24);
    }

    /// <summary>The menu was opened for a page that is still in the game.</summary>
    private void OpenLinked(OldRoomSettingsInfo room)
    {
        if (_opens is not { } page) return;
        _opens = null;
        var why = page switch
        {
            OldRoomSettingsPage.Permissions => room.WhyNoPermissions,
            OldRoomSettingsPage.Roles => room.WhyNoRoles,
            OldRoomSettingsPage.Bans => room.WhyNoBans,
            _ => room.WhyNoAi,
        };
        if (why is "") OpenPage(page, room);
        else Tell(why ?? "You can't open that page in this room.");
    }

    private void OpenPage(OldRoomSettingsPage page, OldRoomSettingsInfo room)
    {
        if (_data.OpenPage(page, room.Id) is { } problem) Tell(problem);
    }

    // ── What the views share ──

    /// <summary>The page's own line for what was done or went wrong, where
    /// the old page had it: above the button at the bottom.</summary>
    private void Tell(string text) => (_told, _toldUntil) = (text, Now + 6);

    private void Note(Box at, string otherwise = "")
    {
        var text = _busy.Length > 0 ? _busy : Now < _toldUntil && _told.Length > 0 ? _told : otherwise;
        if (text.Length > 0) B.Word("note", at, text, 28, OldWatchUi.Align.Middle, shrink: 20, color: OldPaint.Heading);
    }

    /// <summary>The page without its line and, below that, the row for the
    /// main button.</summary>
    private Box WithFoot(Box all, out Box foot, string note = "")
    {
        foot = all.Foot(FootHeight);
        Note(all.Above(FootHeight, Small).Foot(NoteHeight), note);
        return all.Above(FootHeight + NoteHeight, 2 * Small);
    }

    private Box WithNote(Box all, string note = "")
    {
        Note(all.Foot(NoteHeight), note);
        return all.Above(NoteHeight, Small);
    }

    private static Box Center(Box row, float width) => row with { X = row.X + (row.W - width) / 2, W = width };

    private void Waiting(Box at, string text, OldRoomSettingsList list = OldRoomSettingsList.None)
    {
        if (_data.Problem(_arg, list) is not { } problem) { Middle(at, text); return; }
        Middle(at.Above(150), problem);
        B.Key("again", Center(at.Foot(120).Top(100), 360), "Try Again", () => _data.Reload(_arg), OldPaint.Main);
    }

    /// <summary>One at a time, and an answer that comes after the menu was
    /// opened for something else is dropped.</summary>
    private void Do(string doing, Action<Action<string?>> act, string done = "Saved.", Action? then = null)
    {
        if (_busy.Length > 0) return;
        _busy = doing;
        var (run, view) = (++_run, View);
        act(problem =>
        {
            if (run != _run) return;
            _busy = "";
            Tell(problem ?? done);
            if (problem is null && View == view) then?.Invoke();
        });
    }

    /// <summary>What saves the room can't be done during a game.</summary>
    private void Saving(OldRoomSettingsInfo room, Action<bool> save)
    {
        if (!room.GameRunning) save(false);
        else if (room.MayStopGame) Confirm("You can't save the room while the game is running. Stop the game and save?", "Stop and Save", () => save(true));
        else Tell("You can't save the room while the game is running. Wait until it's over.");
    }

    /// <summary>The old way to turn pages: wide arrows, and a dot for each
    /// page. Too many pages for dots are counted.</summary>
    private int Turn(Box row, int count, int perPage, Action? last = null)
    {
        var view = View;
        var pages = Math.Max(1, (count + perPage - 1) / perPage);
        var page = Math.Clamp(_page.GetValueOrDefault(view), 0, pages - 1);
        if (page == pages - 1) last?.Invoke();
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

    /// <summary>A field that starts with <paramref name="start"/>, and again
    /// whenever that changes.</summary>
    /// <param name="limit">Letters it takes, for one with several lines.</param>
    private string Typed(string id, Box at, string hint, string start, int limit = 0)
    {
        if (_filled.TryGetValue(id, out var filled) && filled == start) return B.Field(id, at, hint, limit: limit, lines: limit > 0);
        _filled[id] = start;
        B.Field(id, at, hint, start, limit, limit > 0);
        B.SetField(id, start);
        return start;
    }

    private static object Unticked => OldIcons.Draw("unticked", (x, y) => OldIcons.Less(OldIcons.Rect(x, y, .1, .1, .9, .9, .12), OldIcons.Rect(x, y, .2, .2, .8, .8, .06)));

    /// <summary>A switch as this page had them: the box on the left, and what
    /// used to be hover text below the name.</summary>
    private void Tick(string id, Box at, string name, string about, bool on, Action press, bool usable, int color = OldPaint.White)
    {
        var high = Math.Min(TickSide, at.H - 16);
        B.Key(id, at.Left(TickSide) with { Y = at.Y + (at.H - high) / 2, H = high }, "", press, on ? OldPaint.Main : OldPaint.Tool, icon: on ? OldIcons.Check : Unticked, usable: usable);
        var words = at.RightOf(TickSide, 22);
        if (about.Length == 0) { B.Word(id + " name", words, name, 32, shrink: 24); return; }
        const float nameHeight = 42, aboutHeight = 62;
        words = words with { Y = at.Y + Math.Max(0, (at.H - nameHeight - aboutHeight) / 2) };
        B.Word(id + " name", words.Top(nameHeight), name, 32, shrink: 24);
        B.Word(id + " about", words.Below(nameHeight, 0).Top(aboutHeight), about, 24, OldWatchUi.Align.TopLeft, wrap: true, shrink: 20, color: color);
    }

    private static Box Cell(Box grid, int i) => grid.Row(i / Across, Down, 14).Part(i % Across, Across, 30);

    /// <summary>In the middle of a cell that is higher.</summary>
    private static Box Lower(Box at, float height) => at.H <= height ? at : at with { Y = at.Y + (at.H - height) / 2, H = height };

    /// <summary>For the small line of a button.</summary>
    private static string Short(string text) => text.Length > LongestSaid ? text[..(LongestSaid - 1)] + "…" : text;

    private static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    // ── Room Settings ──

    private static readonly (OldRoomSettingsSwitch What, string Name, string About)[] FirstSwitches =
    {
        (OldRoomSettingsSwitch.Copying, "Others can copy", "Other players can make their own copy of this room."),
        (OldRoomSettingsSwitch.WalkVr, "Support Walk VR", "Players who walk around in VR can join."),
        (OldRoomSettingsSwitch.TeleportVr, "Support Teleport VR", "Players who teleport in VR can join."),
        (OldRoomSettingsSwitch.Screens, "Support Screens", "Players without a headset can join."),
        (OldRoomSettingsSwitch.Juniors, "Allow Juniors", "Junior players can join, but can't use voice or text chat."),
        (OldRoomSettingsSwitch.NoAutoMuting, "Disable Mic Auto Muting", "Players can be loud here without being muted."),
        (OldRoomSettingsSwitch.NoComments, "Disable Room Comments", "Players can't leave comments on this room."),
    };

    private static readonly (OldRoomSettingsSwitch What, string Name, string About)[] MoreSwitches =
    {
        (OldRoomSettingsSwitch.EncryptVoice, "Encrypt Voice Chat", "Leave the room and come back for this to work."),
        (OldRoomSettingsSwitch.Beta, "Allow Creative Tools Beta Content", "Tools that aren't finished. They could be unstable."),
        (OldRoomSettingsSwitch.NewPlayers, "Allow New Users", "Players who just started playing can join."),
    };

    private static readonly (OldRoomSettingsSwitch What, string Name, string About)[] BetaSwitches =
    {
        (OldRoomSettingsSwitch.CreationRoles, "Creation Restrictions in Roles", "Roles can limit what players create. Loading may take longer."),
        (OldRoomSettingsSwitch.AlwaysMakerPen, "Always Have a Maker Pen", "For you, in every room you created or co-own, whatever your role."),
        (OldRoomSettingsSwitch.Hierarchical, "Hierarchical Building (Alpha)", "An experiment that may break this room. It can't be turned off again."),
    };

    private void RoomTab(Box all, OldRoomSettingsInfo room)
    {
        var body = WithFoot(all, out var foot, room.WhyNot.Length > 0 ? room.WhyNot : "Changes here are saved right away.");
        var cells = new List<Action<Box>>();
        void Switches((OldRoomSettingsSwitch What, string Name, string About)[] switches)
        {
            foreach (var one in switches)
                if (room.Switches.TryGetValue(one.What, out var state)) cells.Add(at => RoomSwitch(at, room, one.What, one.Name, one.About, state));
        }
        Switches(FirstSwitches);
        cells.Add(at => B.Key("warnings", Center(at, 460).Inset(0, (at.H - 100) / 2), "Content Warnings...", () => EditWarnings(room), OldPaint.Go, detail: WarningsInShort(room)));
        Switches(MoreSwitches);
        // The old grid had one place left.
        if (room.SmallestCapacity > 0) cells.Add(at => ShownCapacity(at, room));
        Switches(BetaSwitches);

        const int perPage = Across * Down;
        var grid = body.Above(PagingHeight, PagingGap);
        var page = Turn(body.Foot(PagingHeight), cells.Count, perPage);
        for (var i = 0; i < perPage && page * perPage + i < cells.Count; i++) cells[page * perPage + i](Cell(grid, i));
        B.Key("room page", Center(foot, 560), "Name, Picture and Tags", () => OldMenus.Open("room", room.Id), OldPaint.Go, detail: "On the room's own page");
    }

    private void RoomSwitch(Box at, OldRoomSettingsInfo room, OldRoomSettingsSwitch what, string name, string about, OldRoomSettingsState state)
    {
        var why = what == OldRoomSettingsSwitch.Hierarchical && state.On ? "This can't be turned off again." : state.WhyNot;
        Tick("switch " + what, at, name, why.Length > 0 ? why : about, state.On, () => Change(room, what, !state.On), why.Length == 0 && room.WhyNot.Length == 0, why.Length > 0 ? OldPaint.Heading : OldPaint.White);
    }

    private void Change(OldRoomSettingsInfo room, OldRoomSettingsSwitch what, bool on)
    {
        void Set(bool stop) => Do(stop ? "Stopping the game and saving…" : "Saving…", done => _data.Set(room.Id, what, on, stop, done),
            what == OldRoomSettingsSwitch.Hierarchical ? "Hierarchical Building is on. Save the room to keep it." : "Saved.");
        void Ask(string question, string yes, bool danger = false) => Confirm(question, yes, () => Saving(room, Set), danger);
        switch (what)
        {
            case OldRoomSettingsSwitch.Beta when on:
                Ask("Enable the Creative Tools Beta? Its tools only work in this room, can't be used in inventions, and may break later. "
                    + "The room gets a beta icon and the tag #beta, and can't enter official contests. This saves the room.", "Enable");
                break;
            case OldRoomSettingsSwitch.Beta:
                Ask("Disable the Creative Tools Beta? This saves the room.", "Disable");
                break;
            case OldRoomSettingsSwitch.CreationRoles when on:
                Ask("Enable Creation Restriction Settings in Roles? Roles get a new Maker Pen setting, \"Creation Restrictions Apply\". This saves the room.", "Enable");
                break;
            case OldRoomSettingsSwitch.CreationRoles:
                Ask("Disable Creation Restriction Settings in Roles? The roles stored on objects are removed, and that can't be undone. This saves the room.", "Disable", danger: true);
                break;
            case OldRoomSettingsSwitch.Hierarchical:
                Confirm("Enable Hierarchical Building? It may break what's already in the room, the room can't be published with it, and it can't be turned off again. Copy your subroom first.", "Enable", () => Set(false), danger: true);
                break;
            default:
                Set(false);
                break;
        }
    }

    /// <summary>Which subroom's capacity counts as the room's.</summary>
    private void ShownCapacity(Box at, OldRoomSettingsInfo room)
    {
        at = Lower(at, 134);
        B.Word("capacity name", at.Top(42), "Room capacity to show", 32, shrink: 24);
        var keys = at.Below(42, 8).Top(Math.Min(84, at.H - 50));
        void One(int i, string name, int capacity, bool entry) => B.Key("capacity " + (entry ? "entry" : "smallest"), keys.Part(i, 2), name,
            () => { if (room.ShowsEntryCapacity != entry) Do("Saving…", done => _data.SetShowsEntryCapacity(room.Id, entry, done)); },
            room.ShowsEntryCapacity == entry ? OldPaint.Main : OldPaint.Go, size: 28, detail: Count(capacity, "player", "players"), usable: room.WhyNot.Length == 0);
        One(0, "Smallest subroom", room.SmallestCapacity, false);
        One(1, "Entry subroom", room.EntryCapacity, true);
    }

    // ── Content Warnings ──

    private static readonly (OldRoomSettingsWarning What, string Name)[] Themes =
    {
        (OldRoomSettingsWarning.Scary, "Spooky/scary themes"),
        (OldRoomSettingsWarning.Mature, "Mature themes"),
        (OldRoomSettingsWarning.Flashing, "Bright/flashing lights"),
        (OldRoomSettingsWarning.Motion, "Intense motion"),
        (OldRoomSettingsWarning.Violence, "Gore/violence"),
    };

    private static string WarningsInShort(OldRoomSettingsInfo room)
    {
        var set = Themes.Count(theme => room.Warnings.HasFlag(theme.What)) + (room.Warnings.HasFlag(OldRoomSettingsWarning.Custom) ? 1 : 0);
        return set == 0 ? "None set" : Count(set, "warning", "warnings") + " set";
    }

    private void EditWarnings(OldRoomSettingsInfo room)
    {
        _warnings = room.Warnings;
        _filled.Remove("warning text");
        Enter("warnings");
    }

    private void Warnings(Box all, OldRoomSettingsInfo room)
    {
        var usable = room.WhyNot.Length == 0;
        B.Word("warnings title", all.Top(56), "This room contains:", 38);
        var grid = all.Below(56, 10).Top(330);
        for (var i = 0; i < Themes.Length; i++)
        {
            var theme = Themes[i];
            var on = _warnings.HasFlag(theme.What);
            Tick("theme " + theme.What, Cell(grid, i), theme.Name, "", on, () => _warnings ^= theme.What, usable);
        }
        if (room.ListensToVoice) B.Word("voice", Cell(grid, 5), "Voice Moderation is on in this room.", 28, wrap: true, shrink: 22, color: OldPaint.Heading);

        var row = all.Below(56 + 10 + 330, 24).Top(150);
        var custom = _warnings.HasFlag(OldRoomSettingsWarning.Custom);
        B.Key("theme custom", row.Left(TickSide).Top(TickSide), "", () => _warnings ^= OldRoomSettingsWarning.Custom, custom ? OldPaint.Main : OldPaint.Tool, icon: custom ? OldIcons.Check : Unticked, usable: usable);
        string text;
        if (usable) text = Typed("warning text", row.RightOf(TickSide, 20), "Custom warning text", room.WarningNote, LongestNote).Trim();
        else B.Word("warning text shown", row.RightOf(TickSide, 22), text = room.WarningNote.Length > 0 ? room.WarningNote : "No custom warning", 28, wrap: true, shrink: 20);

        var changed = _warnings != room.Warnings || custom && text != room.WarningNote;
        var note = !usable ? room.WhyNot
            : custom && text.Length == 0 ? "Write your own warning, or turn it off."
            : text.Length > LongestNote ? $"That's too long. Use at most {LongestNote} characters."
            : !custom && text.Length > 0 && text != room.WarningNote ? "Tick the box to show your own warning."
            : "Players see these before they join.";
        if (usable) B.Word("count", row.Below(150, 6).Top(36).End(200), $"{text.Length} / {LongestNote}", 28, OldWatchUi.Align.Right, color: text.Length > LongestNote ? OldPaint.Heading : OldPaint.White);
        WithFoot(all, out var foot, note);
        if (usable) B.Key("save warnings", Center(foot, 400), "Save", () => Do("Saving…", done => _data.SetWarnings(room.Id, _warnings, custom ? text : room.WarningNote, done), "Content warnings saved.", Back),
            OldPaint.Main, usable: changed && !(custom && text.Length is 0 or > LongestNote));
    }

    // ── Subroom Settings ──

    private static readonly (OldRoomSettingsSubroomSwitch What, string Name, string About)[] SubroomSwitches =
    {
        (OldRoomSettingsSubroomSwitch.Entry, "Entry subroom", "Players start here when they visit the room. It can have several."),
        (OldRoomSettingsSubroomSwitch.HostAreas, "Enforce host-only areas", "Only hosts can enter the areas made for them."),
        (OldRoomSettingsSubroomSwitch.InvisibleWalls, "Enable invisible walls", "They keep players out of areas they shouldn't be in."),
        (OldRoomSettingsSubroomSwitch.ShowCircuits, "Show Gadgets to Everyone", "Visitors see circuits and gadgets. Every circuit costs more ink."),
        (OldRoomSettingsSubroomSwitch.DirectionalVoice, "Use Directional Voice Chat", "Voices get quieter with distance and come from where players are."),
        (OldRoomSettingsSubroomSwitch.NewMaterials, "Use New Materials", "Off brings back the old style of materials."),
        (OldRoomSettingsSubroomSwitch.NoGriefing, "Remove Griefable Chips", "No circuit chips that are often used to bother players."),
    };

    /// <summary>The subroom the player is in, or the first one players get to.</summary>
    private void SubroomTab(Box all, OldRoomSettingsInfo room)
    {
        if (_data.Subrooms(_arg) is not { } subrooms) { Waiting(all, "Loading the subrooms…"); return; }
        var one = subrooms.FirstOrDefault(s => s.IsHere)
            ?? subrooms.FirstOrDefault(s => s.Switches.TryGetValue(OldRoomSettingsSubroomSwitch.Entry, out var entry) && entry.On)
            ?? subrooms.FirstOrDefault();
        if (one is null) Middle(all, "This room has no subrooms.");
        else SubroomSettings(all, room, subrooms, one);
    }

    private void OneSubroom(Box all, OldRoomSettingsInfo room, string id)
    {
        if (Known(all, id, out var subrooms) is not { } one) return;
        Title("Settings: " + one.Name);
        SubroomSettings(all, room, subrooms, one);
    }

    private OldRoomSettingsSubroom? Known(Box all, string id, out IReadOnlyList<OldRoomSettingsSubroom> subrooms)
    {
        subrooms = Array.Empty<OldRoomSettingsSubroom>();
        if (_data.Subrooms(_arg) is not { } list) { Waiting(all, "Loading the subrooms…"); return null; }
        subrooms = list;
        var one = list.FirstOrDefault(s => s.Id == id);
        if (one is null) Middle(all, "This subroom isn't in the room any more.");
        return one;
    }

    private void SubroomSettings(Box all, OldRoomSettingsInfo room, IReadOnlyList<OldRoomSettingsSubroom> subrooms, OldRoomSettingsSubroom one)
    {
        if (_editing != one.Id)
        {
            (_editing, _name, _capacity, _publicSave) = (one.Id, one.Name, null, null);
            _filled.Remove("subroom name");
        }
        _data.Look(room.Id, one.Id);
        var usable = room.WhyNot.Length == 0;
        var named = _name.Trim();
        var wrong = named == one.Name ? "" : NameProblem(named);
        var changed = usable && (named != one.Name || _capacity is not null || _publicSave is not null || one.Changed);
        var note = !usable ? room.WhyNot
            : wrong.Length > 0 ? wrong
            : changed ? "Not saved yet. Press Apply Settings to keep your changes."
            : one.IsHere ? $"You are in {one.Name}."
            : $"You aren't in {one.Name}. Some settings only work from inside.";
        var body = WithFoot(all, out var foot, note);

        var cells = new List<Action<Box>>
        {
            at => SubroomName(at, one, usable),
            at => SubroomOf(at, room, one, usable),
        };
        void Switch(OldRoomSettingsSubroomSwitch what)
        {
            if (!one.Switches.TryGetValue(what, out var state)) return;
            var (_, name, about) = SubroomSwitches.First(s => s.What == what);
            cells.Add(at => Tick("subroom " + what, at, name, state.WhyNot.Length > 0 ? state.WhyNot : about, state.On, () => Change(room, one, what, !state.On),
                usable && state.WhyNot.Length == 0, state.WhyNot.Length > 0 ? OldPaint.Heading : OldPaint.White));
        }
        for (var what = OldRoomSettingsSubroomSwitch.Entry; what <= OldRoomSettingsSubroomSwitch.DirectionalVoice; what++) Switch(what);
        cells.Add(at => MaximumPlayers(at, one, usable));
        if (one.Moods.Count > 0 || one.WhyNoMood.Length > 0) cells.Add(at => CurrentMood(at, room, one, usable));
        cells.Add(at => PublicSave(at, one, usable));
        Switch(OldRoomSettingsSubroomSwitch.NewMaterials);
        Switch(OldRoomSettingsSubroomSwitch.NoGriefing);

        const int perPage = Across * Down;
        var grid = body.Above(PagingHeight, PagingGap);
        var page = Turn(body.Foot(PagingHeight), cells.Count, perPage);
        for (var i = 0; i < perPage && page * perPage + i < cells.Count; i++) cells[page * perPage + i](Cell(grid, i));

        if (!one.IsHere) B.Key("go to", foot.Left(370), "Go To", () => GoTo(room, one), OldPaint.Go, usable: one.MayGoTo);
        if (usable) B.Key("apply", Center(foot, 400), "Apply Settings", () =>
        {
            // Only what was changed in here needs the room to be saved.
            if (one.Changed) Saving(room, stop => Apply(room, one, stop));
            else Apply(room, one, false);
        }, OldPaint.Main, usable: changed && wrong.Length == 0);
    }

    private void Apply(OldRoomSettingsInfo room, OldRoomSettingsSubroom one, bool stopGame)
    {
        var changes = new OldRoomSettingsChanges(_name.Trim() == one.Name ? null : _name.Trim(), _capacity, _publicSave?.Id);
        Do(stopGame ? "Stopping the game and saving…" : "Saving changes…", done => _data.Apply(room.Id, one.Id, changes, stopGame, problem =>
        {
            if (problem is null && _editing == one.Id) _editing = "";
            done(problem);
        }), "Subroom settings saved.");
    }

    private void Change(OldRoomSettingsInfo room, OldRoomSettingsSubroom one, OldRoomSettingsSubroomSwitch what, bool on)
    {
        void Set(bool stop) => Do("Saving…", done => _data.SetSubroom(room.Id, one.Id, what, on, stop, done), what switch
        {
            OldRoomSettingsSubroomSwitch.Entry => on ? $"Players can now start in {one.Name}." : $"Players no longer start in {one.Name}.",
            OldRoomSettingsSubroomSwitch.NoGriefing => "Saved.",
            _ => "",
        });
        if (what != OldRoomSettingsSubroomSwitch.NoGriefing) Set(false);
        else if (on) Confirm("Remove griefable chips? The ones already in your circuits are taken out, which can break them and some inventions. This saves the room.", "Remove", () => Saving(room, Set), danger: true);
        else Confirm("Allow griefable chips again? This saves the room.", "Allow", () => Saving(room, Set));
    }

    private void SubroomName(Box at, OldRoomSettingsSubroom one, bool usable)
    {
        at = Lower(at, 134);
        B.Word("subroom name label", at.Top(44), "Subroom Name:", 32);
        var field = at.Below(44, 6).Top(Math.Min(84, at.H - 50));
        if (usable) _name = Typed("subroom name", field, "Subroom name", one.Name);
        else B.Word("subroom name shown", field, one.Name, 36, shrink: 22);
    }

    private void SubroomOf(Box at, OldRoomSettingsInfo room, OldRoomSettingsSubroom one, bool usable)
    {
        B.Word("subroom of label", at.Left(190), "Subroom of", 32);
        usable &= one.WhyNoMove.Length == 0;
        B.Key("subroom of", at.RightOf(190, 10).Inset(0, (at.H - 100) / 2), "^" + room.Name, () => Enter("move:" + one.Id), OldPaint.Go,
            detail: one.WhyNoMove.Length > 0 ? one.WhyNoMove : "Move to another room", usable: usable);
    }

    private void MaximumPlayers(Box at, OldRoomSettingsSubroom one, bool usable)
    {
        var most = Math.Max(1, one.MostPlayers);
        var now = _capacity ?? one.Capacity;
        void To(int players)
        {
            players = Math.Clamp(players, 1, most);
            _capacity = players == one.Capacity ? null : players;
        }
        const float key = 62, value = 70;
        at = Lower(at, key + 6 + 58);
        B.Word("players name", at.Top(key).LeftOf(2 * key + value, 20), "Maximum players", 32, shrink: 24);
        var exact = at.Top(key).End(2 * key + value);
        B.Key("players less", exact.Left(key), "", () => To(now - 1), icon: OldIcons.Minus, usable: usable && now > 1);
        B.Word("players", exact.Inset(key, 0), now.ToString(), 34, OldWatchUi.Align.Middle);
        B.Key("players more", exact.End(key), "", () => To(now + 1), icon: OldIcons.Plus, usable: usable && now < most);
        var row = at.Below(key, 6).Top(58);
        B.Word("players least", row.Left(40), "1", 28, OldWatchUi.Align.Middle);
        B.Slider("players slider", row.Inset(54, 0), most == 1 ? 1 : (now - 1f) / (most - 1), to => To(1 + (int)Math.Round(to * (most - 1))), usable && most > 1);
        B.Word("players most", row.End(48), most.ToString(), 28, OldWatchUi.Align.Middle);
    }

    private void CurrentMood(Box at, OldRoomSettingsInfo room, OldRoomSettingsSubroom one, bool usable)
    {
        var arrows = at.Inset(0, (at.H - 110) / 2);
        var words = arrows.Inset(PageArrow + 14, 0);
        usable &= one.WhyNoMood.Length == 0 && one.Moods.Count > 0;
        void Step(int by) => _data.SetMood(room.Id, one.Id, one.Mood < 0 ? (by > 0 ? 0 : one.Moods.Count - 1) : (one.Mood + by + one.Moods.Count) % one.Moods.Count);
        B.Key("mood back", arrows.Left(PageArrow), "", () => Step(-1), icon: OldIcons.Left, usable: usable);
        B.Word("mood name", words.Top(44), "Current Mood", 32, OldWatchUi.Align.Middle, shrink: 24);
        var known = one.Mood >= 0 && one.Mood < one.Moods.Count;
        B.Word("mood", words.Below(44, 0), one.WhyNoMood.Length > 0 ? one.WhyNoMood : known ? one.Moods[one.Mood] : "Not chosen", one.WhyNoMood.Length > 0 ? 24 : 30,
            OldWatchUi.Align.Middle, wrap: true, shrink: 20, color: OldPaint.Heading);
        B.Key("mood next", arrows.End(PageArrow), "", () => Step(1), icon: OldIcons.Right, usable: usable);
    }

    private void PublicSave(Box at, OldRoomSettingsSubroom one, bool usable)
    {
        at = Lower(at, 138);
        B.Word("public label", at.Top(44), "Public Save Version", 32, shrink: 24);
        var save = _publicSave ?? one.PublicSave;
        B.Key("public", at.Below(44, 6).Top(Math.Min(88, at.H - 50)), save is not null ? SaveName(save) : one.PublicSaveLoading ? "Loading…" : "Choose a save", () => Enter("saves:" + one.Id), OldPaint.Go, size: 28,
            detail: one.WhyNoPublicSave.Length > 0 ? one.WhyNoPublicSave : "The save that other players get", usable: usable && one.WhyNoPublicSave.Length == 0);
    }

    private static string SaveName(OldRoomSettingsSave save) => save.Id.Length > 0 ? $"#{save.Id} - {save.When}" : "An older save";

    /// <summary>What the game asks of a name, or empty if this one is fine.</summary>
    private static string NameProblem(string name) =>
        name.Length < 2 ? "That name is too short. Use at least 2 characters."
        : name.Length > LongestName ? $"That name is too long. Use at most {LongestName} characters."
        : !name.All(c => c < 128 && (char.IsLetterOrDigit(c) || c is '_' or '.' or '-')) ? "Use only letters, numbers, and _ . - in the name."
        : !char.IsLetterOrDigit(name[0]) || !char.IsLetterOrDigit(name[^1]) ? "The name must start and end with a letter or number."
        : "";

    // ── Subrooms ──

    private void Subrooms(Box all, OldRoomSettingsInfo room)
    {
        if (_data.Subrooms(_arg) is not { } subrooms) { Waiting(all, "Loading the subrooms…"); return; }
        var usable = room.WhyNot.Length == 0;
        var body = WithFoot(all, out var foot, !usable ? room.WhyNot : subrooms.Count == 1 ? "A room needs at least one subroom, so this one can't be deleted." : "");
        var page = Turn(body.Foot(PagingHeight), subrooms.Count, RowsDown);
        var rows = body.Above(PagingHeight, PagingGap);
        for (var i = 0; i < RowsDown && page * RowsDown + i < subrooms.Count; i++) SubroomRow(rows.Row(i, RowsDown), room, subrooms[page * RowsDown + i], usable);
        if (usable) B.Key("add", Center(foot, 400), "Add Subroom", () => { _filled.Remove("new name"); Enter("add"); }, OldPaint.Main, usable: room.MayAddSubroom);
    }

    private void SubroomRow(Box row, OldRoomSettingsInfo room, OldRoomSettingsSubroom one, bool usable)
    {
        const float key = 158, buttons = 4 * key + 3 * Gap;
        var id = one.Id;
        var words = usable ? row.LeftOf(buttons, 20) : row.LeftOf(2 * key + Gap, 20);
        var entry = one.Switches.TryGetValue(OldRoomSettingsSubroomSwitch.Entry, out var state) && state.On;
        B.Word("name " + id, words.Top(row.H * 0.56f), one.Name, 34, shrink: 22);
        B.Word("about " + id, words with { Y = row.Y + row.H * 0.56f, H = row.H * 0.44f }, $"Capacity: {one.Capacity}{(entry ? ", entry subroom" : "")}", 26, shrink: 20);
        var keys = row.End(usable ? buttons : 2 * key + Gap);
        Box At(int i) => keys with { X = keys.X + i * (key + Gap), W = key };
        if (one.IsHere) B.Word("here " + id, At(0), "You are here", 26, OldWatchUi.Align.Middle, shrink: 20, color: OldPaint.Heading);
        else B.Key("go " + id, At(0), "Go To", () => GoTo(room, one), OldPaint.Go, 30, usable: one.MayGoTo);
        B.Key("settings " + id, At(1), "Settings", () => Enter("subroom:" + id), OldPaint.Go, 30);
        if (!usable) return;
        B.Key("copy " + id, At(2), "Copy", () => Do($"Copying {one.Name}…", done => _data.CopySubroom(room.Id, id, done), $"{one.Name} is copied."), OldPaint.Tool, 30, usable: room.MayAddSubroom);
        B.Key("delete " + id, At(3), "Delete", () => Confirm($"Delete the subroom {one.Name}? This can't be undone.", "Delete",
            () => Do($"Deleting {one.Name}…", done => _data.DeleteSubroom(room.Id, id, done), $"{one.Name} is deleted."), danger: true), OldPaint.Danger, 30, usable: one.WhyNoDelete.Length == 0);
    }

    private void GoTo(OldRoomSettingsInfo room, OldRoomSettingsSubroom one) => Do($"Going to {one.Name}…", done => _data.GoTo(room.Id, one.Id, done), "");

    private void Add(Box all, OldRoomSettingsInfo room)
    {
        WithFoot(all, out var foot);
        var at = Center(all, 900) with { Y = all.Y + 130 };
        B.Word("new name label", at.Top(48), "Enter a name for this subroom", 36);
        var name = Typed("new name", at.Below(48, 12).Top(90), "Subroom name", "").Trim();
        var wrong = NameProblem(name);
        B.Word("new name rule", at.Below(150, 16).Top(44), name.Length == 0 ? "Letters, numbers, and _ . - are fine." : wrong, 28, shrink: 20, color: name.Length == 0 ? OldPaint.White : OldPaint.Heading);
        var keys = Center(foot, 2 * 400 + Gap);
        B.Key("cancel", keys.Part(0, 2), "Cancel", Back, OldPaint.Go);
        B.Key("create", keys.Part(1, 2), "Add Subroom", () => Do("Adding the subroom…", done => _data.AddSubroom(room.Id, name, done), $"{name} is added.", Back), OldPaint.Main, usable: wrong.Length == 0);
    }

    private void Move(Box all, OldRoomSettingsInfo room, string id)
    {
        if (Known(all, id, out var subrooms) is not { } one) return;
        var body = WithNote(all);
        if (_data.RoomsToMoveTo(_arg) is not { } rooms) { Waiting(body, "Loading your rooms…", OldRoomSettingsList.Rooms); return; }
        if (rooms.Count == 0) { Middle(body, "You have no other room to move this subroom to. Create one first."); return; }
        B.Word("move title", body.Top(50), $"Which room should {one.Name} move to?", 34, shrink: 24);
        body = body.Below(50, 14);
        const int perPage = RoomsAcross * RoomsDown;
        var page = Turn(body.Foot(PagingHeight), rooms.Count, perPage);
        var cards = body.Above(PagingHeight, PagingGap);
        for (var i = 0; i < perPage && page * perPage + i < rooms.Count; i++)
        {
            var to = rooms[page * perPage + i];
            var at = cards.Cell(i, RoomsAcross, RoomsDown);
            B.Tile("to " + i, at.Above(40, 10), to.Picture, to.Name, () => Confirm(subrooms.Count == 1
                    ? $"This is the only subroom of ^{room.Name}. Moving it to ^{to.Name} deletes the room. Are you sure?"
                    : $"Move {one.Name} to ^{to.Name}?", "Move", () => Do("Moving the subroom…", done => _data.MoveSubroom(room.Id, one.Id, to.Id, done),
                    $"{one.Name} is moved to ^{to.Name}.", () => Go(subrooms.Count == 1 ? "deleted" : "subrooms")), danger: subrooms.Count == 1));
            B.Word($"to {i} name", at.Foot(40), "^" + to.Name, 28, OldWatchUi.Align.Middle, shrink: 20);
        }
    }

    private void PublicSaves(Box all, OldRoomSettingsInfo room, string id)
    {
        if (Known(all, id, out _) is not { } one) return;
        _data.Look(room.Id, id);
        var saves = _data.Saves(_arg, id);
        var body = WithNote(all, saves is not { Count: > 0 } ? "" : one.PublicSave is { } now ? $"Everyone gets {(now.Id.Length > 0 ? "#" + now.Id : "an older save")} now. Press another save, then Apply Settings." : "Press a save, then Apply Settings.");
        if (saves is null) { Waiting(body, "Loading the saves…", OldRoomSettingsList.Saves); return; }
        if (saves.Count == 0) { Middle(body, "This subroom hasn't been saved yet. Save the room first."); return; }
        var page = Turn(body.Foot(PagingHeight), saves.Count, RowsDown);
        var rows = body.Above(PagingHeight, PagingGap);
        var picked = (_publicSave ?? one.PublicSave)?.Id;
        for (var i = 0; i < RowsDown && page * RowsDown + i < saves.Count; i++)
        {
            var save = saves[page * RowsDown + i];
            B.Key("save " + i, rows.Row(i, RowsDown), SaveName(save), () =>
            {
                _publicSave = save.Id == one.PublicSave?.Id ? null : save;
                Back();
            }, save.Id == picked ? OldPaint.Main : OldPaint.Go, detail: (save.Id == one.PublicSave?.Id ? "Everyone gets this one now. " : "") + save.What, usable: save.Usable);
        }
    }

    // ── More ──

    private void More(Box all, OldRoomSettingsInfo room)
    {
        const int across = 3, down = 4;
        var body = WithNote(all, room.WhyNot);
        var keys = new List<(string Id, string Name, string Detail, string? WhyNot, Action Press)>
        {
            ("permissions", "Permissions", "Who may do what", room.WhyNoPermissions, () => OpenPage(OldRoomSettingsPage.Permissions, room)),
            ("roles", "Roles", "For your game", room.WhyNoRoles, () => OpenPage(OldRoomSettingsPage.Roles, room)),
            ("bans", "Room Ban List", "Unban, or import bans", room.WhyNoBans, () => OpenPage(OldRoomSettingsPage.Bans, room)),
            ("ai", "AI", "Enemies and NavMesh", room.WhyNoAi, () => OpenPage(OldRoomSettingsPage.Ai, room)),
            ("cloud", "Cloud Data", "Variables that are kept", room.WhyNoCloud, () => { _search = ""; _filled.Remove("cloud search"); Enter("cloud"); }),
            ("shop", "Keys and Currencies", "Consumables and earnings", room.HasShop ? "" : null, () => OldMenus.Open("room-shop", room.Id)),
            ("loading", "Loading Screen", "Picture and words", room.Loading is null ? null : "", () => EditLoading(room)),
            ("creator", "Room Creator", "@" + Short(room.Creator), room.WhyNoNewCreator, () => Enter("creator")),
            ("copy", "Copy Room", "A new room like this one", room.MayCopy ? "" : null, () => OldMenus.Open("create", "copy:" + room.Id)),
        };
        keys.RemoveAll(key => key.WhyNot is null);
        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            B.Key(key.Id, body.Cell(i, across, down), key.Name, key.Press, OldPaint.Go, detail: key.WhyNot is { Length: > 0 } why ? why : key.Detail, usable: key.WhyNot is "");
        }
        if (room.WhyNoDelete is { } not)
            B.Key("delete room", body.Cell(across * down - 1, across, down), "Delete Room", () => { _filled.Remove("delete check"); Enter("delete"); }, OldPaint.Danger, detail: not.Length > 0 ? not : "This can't be undone", usable: not.Length == 0);
    }

    // ── The loading screen ──

    private void EditLoading(OldRoomSettingsInfo room)
    {
        _loading = room.Loading!;
        _filled.Remove("loading title");
        _filled.Remove("loading subtitle");
        Enter(room.WhyNot.Length == 0 ? "loading" : "preview");
    }

    private void LoadingScreen(Box all, OldRoomSettingsInfo room)
    {
        const float wide = 520;
        var left = all.Left(wide).Top(wide * 9 / 16);
        if (_loading.Picture is null) B.Panel("loading none", left);
        else B.Picture("loading picture", left, _loading.Picture);
        if (_loading.Picture is null) B.Word("loading none text", left, "No picture yet", 30, OldWatchUi.Align.Middle);
        B.Key("choose photo", left.Below(left.H, 0) with { Y = left.Bottom + 24, H = 80 }, "Choose Photo", () => Enter("photo"));

        var right = all.RightOf(wide, 40);
        string Line(string id, float y, float high, string label, string start, int most, bool lines)
        {
            var at = right with { Y = right.Y + y, H = 50 + high };
            B.Word(id + " label", at.Top(42).LeftOf(140, 10), label, 32);
            var text = Typed(id, at.Below(42, 8), label, start, lines ? most : 0).Trim();
            B.Word(id + " count", at.Top(42).End(140), $"{text.Length} / {most}", 26, OldWatchUi.Align.Right, color: text.Length > most ? OldPaint.Heading : OldPaint.White);
            return text;
        }
        var was = room.Loading ?? new(null, "", "");
        var title = Line("loading title", 0, 86, "Title", was.Title, LongestTitle, false);
        var subtitle = Line("loading subtitle", 160, 190, "Sub Title", was.Subtitle, LongestSubtitle, true);
        _loading = _loading with { Title = title, Subtitle = subtitle };

        var tooLong = title.Length > LongestTitle || subtitle.Length > LongestSubtitle;
        WithFoot(all, out var foot, tooLong ? "That's too long. Make it fit the count above." : _loading.Picture is null ? "Choose a photo first. A loading screen needs one." : "Players see this while the room loads.");
        var keys = Center(foot, 2 * 400 + Gap);
        B.Key("preview", keys.Part(0, 2), "Preview", () => Enter("preview"), OldPaint.Go);
        B.Key("save loading", keys.Part(1, 2), "Save", () => Do("Saving…", done => _data.SetLoading(room.Id, _loading, done), "Loading screen saved."), OldPaint.Main, usable: !tooLong && _loading.Picture is not null && _loading != was);
    }

    /// <summary>One of the photos taken in the room, as the game has it.</summary>
    private void ChoosePhoto(Box all)
    {
        if (_data.Photos(_arg) is not { } photos) { Waiting(all, "Loading the photos…", OldRoomSettingsList.Photos); return; }
        if (photos.Count == 0) { Middle(all, "There are no photos of this room yet. Take one here with the Share Camera, and share it."); return; }
        const int perPage = PhotosAcross * PhotosDown;
        var more = _data.HasMorePhotos(_arg);
        var page = Turn(all.Foot(PagingHeight), photos.Count + (more ? 1 : 0), perPage, more ? () => _data.MorePhotos(_arg) : null);
        var grid = all.Above(PagingHeight, PagingGap);
        for (var i = 0; i < perPage && page * perPage + i < photos.Count; i++)
        {
            var photo = photos[page * perPage + i];
            B.Tile("photo " + i, grid.Cell(i, PhotosAcross, PhotosDown).ForPhoto(), photo, "Loading…", () =>
            {
                _loading = _loading with { Picture = photo };
                Back();
            });
        }
        if (page * perPage >= photos.Count) Middle(grid, "Loading more photos…");
    }

    /// <summary>What players see while they wait for the room.</summary>
    private void Preview(Box all, OldRoomSettingsInfo room)
    {
        const float words = 210;
        var body = WithNote(all, room.WhyNot);
        var picture = body.Above(words, 16);
        picture = Center(picture, Math.Min(picture.W, picture.H * 16 / 9));
        if (_loading.Picture is null) { B.Panel("preview none", picture); B.Word("preview none text", picture, "No picture yet", 32, OldWatchUi.Align.Middle); }
        else B.Picture("preview picture", picture, _loading.Picture);
        var at = body.Foot(words);
        B.Word("preview room", at.Top(40), $"^{room.Name} by @{room.Creator}", 28, OldWatchUi.Align.Middle, shrink: 20);
        B.Word("preview title", at.Below(40, 0).Top(56), _loading.Title, 42, OldWatchUi.Align.Middle, shrink: 24);
        B.Word("preview subtitle", at.Below(96, 0).Top(74), _loading.Subtitle, 26, OldWatchUi.Align.Middle, wrap: true, shrink: 20);
        B.Word("preview loading", at.Foot(38), "Loading...", 26, OldWatchUi.Align.Middle);
    }

    // ── Cloud Data ──

    private void Cloud(Box all, OldRoomSettingsInfo room)
    {
        var body = WithNote(all);
        if (_data.Cloud(_arg) is not { } cloud) { Waiting(body, "Loading the variables…", OldRoomSettingsList.Cloud); return; }
        if (cloud.List.Count == 0)
        {
            Middle(body.Inset(100, 0), "There are no Cloud variables in this room. Make one with the Maker Pen: add a variable and set its type to Cloud.");
            return;
        }
        var search = Typed("cloud search", body.Top(80).LeftOf(400, 20), "Search for variable name...", "").Trim();
        if (search != _search) (_search, _page[View]) = (search, 0);
        B.Word("cloud count", body.Top(80).End(400), $"{cloud.List.Count} / {cloud.Most} Cloud Variables", 30, OldWatchUi.Align.Right, shrink: 22);
        body = body.Below(80, 20);
        var found = cloud.List.Where(v => v.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count == 0) { Middle(body, "Nothing matches what you're looking for. Try other words."); return; }
        const int down = 4, perPage = Across * down;
        var page = Turn(body.Foot(PagingHeight), found.Count, perPage);
        var grid = body.Above(PagingHeight, PagingGap);
        for (var i = 0; i < perPage && page * perPage + i < found.Count; i++)
        {
            var one = found[page * perPage + i];
            B.Key("variable " + i, grid.Cell(i, Across, down), one.Name, () => Enter("variable:" + one.Id), OldPaint.Go, detail: $"{one.Type}, {Uses(one)}");
        }
    }

    private static string Uses(OldRoomSettingsVariable one) => !one.Saved ? "not saved yet" : one.Subrooms.Count == 0 ? "not used" : "used in " + Count(one.Subrooms.Count, "subroom", "subrooms");

    private void Variable(Box all, OldRoomSettingsInfo room, string id)
    {
        if (_data.Cloud(_arg)?.List.FirstOrDefault(v => v.Id == id) is not { } one)
        {
            if (_data.Cloud(_arg) is null) Waiting(all, "Loading the variables…", OldRoomSettingsList.Cloud);
            else Middle(all, "This variable is gone.");
            return;
        }
        var used = one.Subrooms.Count > 0;
        var body = WithFoot(all, out var foot, !one.Saved ? "Save the room to keep this variable." : used ? "To delete it, first remove it from the subrooms that use it." : "");
        B.Word("variable name", body.Top(56), one.Name, 42, shrink: 24);
        B.Word("variable about", body.Below(56, 4).Top(40), $"{one.Type}, {Uses(one)}", 28);
        var keys = foot;
        B.Key("reset", keys.Part(0, 3), "Reset Variable", () => Confirm($"Reset {one.Name}? Its value goes back to the start for every player and in every subroom, once you save the room. This can't be undone.", "Reset",
            () => Do("Resetting…", done => _data.ResetVariable(room.Id, id, done), "It's reset once you save the room."), danger: true), OldPaint.Danger, usable: one.Saved && used);
        B.Key("delete variable", keys.Part(1, 3), "Delete Variable", () => Confirm($"Delete {one.Name}? It is removed from the room for good, once you save the room.", "Delete",
            () => Do("Deleting…", done => _data.DeleteVariable(room.Id, id, done), "It's gone once you save the room."), danger: true), OldPaint.Danger, usable: one.Saved && !used);
        B.Key("save room", keys.Part(2, 3), "Save Room", () => Saving(room, stop => Do(stop ? "Stopping the game and saving…" : "Saving the room…", done => _data.SaveRoom(room.Id, stop, done), "Room saved!")), OldPaint.Main);

        if (!used) { Middle(body.Below(100, 24), "No subroom uses this variable."); return; }
        var list = body.Below(100, 24);
        var page = Turn(list.Foot(PagingHeight), one.Subrooms.Count, UsesDown);
        var rows = list.Above(PagingHeight, PagingGap);
        var height = Math.Min(84, (rows.H - (UsesDown - 1) * Gap) / UsesDown);
        var subrooms = _data.Subrooms(_arg);
        for (var i = 0; i < UsesDown && page * UsesDown + i < one.Subrooms.Count; i++)
        {
            var row = rows with { Y = rows.Y + i * (height + Gap), H = height };
            var sub = subrooms?.FirstOrDefault(s => s.Id == one.Subrooms[page * UsesDown + i]);
            B.Word("use " + i, row.LeftOf(200, 20), subrooms is null ? "Loading…" : sub?.Name ?? "A subroom that was deleted", 34, shrink: 22);
            if (sub is { IsHere: true }) B.Word("use here " + i, row.End(200), "You are here", 28, OldWatchUi.Align.Right, color: OldPaint.Heading);
            else if (sub is not null) B.Key("use go " + i, row.End(200), "Go To", () => GoTo(room, sub), OldPaint.Go, usable: sub.MayGoTo);
        }
    }

    // ── The creator, and the end of the room ──

    private void NewCreator(Box all, OldRoomSettingsInfo room)
    {
        var body = WithNote(all);
        B.Word("creator now", body.Top(50), $"@{room.Creator} is the creator of ^{room.Name}. A co-owner can take over.", 32, shrink: 22);
        body = body.Below(50, 20);
        if (_data.CoOwners(_arg) is not { } people) { Waiting(body, "Loading the co-owners…"); return; }
        if (people.Count == 0)
        {
            Middle(body.Above(150), "Add co-owners to this room to choose a new creator.");
            if (room.WhyNoPermissions is "") B.Key("add co-owners", Center(body.Foot(120).Top(100), 400), "Permissions", () => OpenPage(OldRoomSettingsPage.Permissions, room), OldPaint.Main);
            return;
        }
        var page = Turn(body.Foot(PagingHeight), people.Count, RowsDown);
        var rows = body.Above(PagingHeight, PagingGap);
        for (var i = 0; i < RowsDown && page * RowsDown + i < people.Count; i++)
        {
            var one = people[page * RowsDown + i];
            var row = rows.Row(i, RowsDown);
            PersonRow("person " + i, row, one.Picture, one.Name, "Co-owner", () => OldMenus.Open("profile", one.Id), end: 320);
            B.Key("make " + i, row.End(290), "Make Creator", () => Confirm($"Make @{one.Name} the creator of ^{room.Name}? Only they can change it back.", "Make Creator",
                () => Do("Changing the creator…", done => _data.SetCreator(room.Id, one.Id, done), $"@{one.Name} is now the creator.", () => Go("more")), danger: true), size: 32);
        }
    }

    private void Delete(Box all, OldRoomSettingsInfo room)
    {
        WithFoot(all, out var foot);
        var at = Center(all, 900) with { Y = all.Y + 90 };
        B.Word("delete question", at.Top(150), $"Delete ^{room.Name} and all its subrooms? This can't be undone.", 38, OldWatchUi.Align.Middle, wrap: true, shrink: 26);
        B.Word("delete how", at.Below(150, 40).Top(44), "To go on, type X in the box.", 30, OldWatchUi.Align.Middle);
        var sure = Typed("delete check", Center(at.Below(234, 10).Top(90), 400), "Type X here", "").Trim().Equals("X", StringComparison.OrdinalIgnoreCase);
        var keys = Center(foot, 2 * 400 + Gap);
        B.Key("cancel", keys.Part(0, 2), "Cancel", Back, OldPaint.Go);
        B.Key("delete now", keys.Part(1, 2), "Delete Room", () => Do("Deleting the room…", done => _data.Delete(room.Id, done), "", () => Go("deleted")), OldPaint.Danger, usable: sure);
    }
}
