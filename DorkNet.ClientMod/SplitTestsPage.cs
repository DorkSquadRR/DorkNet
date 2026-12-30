// "A/B tests" in the watch's settings: a player's own choice for each of the
// game's A/B tests (see SplitTests), on top of what the server's admins chose.
//
// The settings pages share a row of tabs. Ours is a copy of one of those, on
// every such page, and opens a page of our own in the same browser, so Back
// returns to the settings. The page is made the way VideoWatchPage makes its
// one, from the same page of the game: its bar, tabs, search field and list.
//
// Both put their own body in the page's contents, which the game pools. If
// contents of ours come back for another page, the original body has to be back
// before a postfix looks at them; hence TestsPageLeft_Prefix.
//
// The list of tests is the server's, built into the mod. Left out are the ones
// that change signing in, because a player who can't sign in can't come here
// to undo it, and the few that take text or a list, which only admins can set.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DorkNet.ClientMod;

internal static class SplitTestsPage
{
    private const string PagePrefab = "951b161665112754bb590c8a4e3e190c"; // as VideoWatchPage
    private static readonly Guid RouteId = new("b2f7a9d4-53c8-4e06-8d1a-7c40e95b6a21");
    private const string ViewKey = "DorkNetTests", Changed = "changed";
    private const string WatchTitle = "Old or new watch";
    private const string SettingsPages = "(Watch_Settings_Page_";

    private const float PageWidth = 1920, Side = 90, RowHeight = 84, ChipHeight = 70, NumberWidth = 150;
    private const float TypingSeconds = 0.4f, LookSeconds = 0.25f;
    private const int LinesPerFrame = 2; // a dropped frame shows in VR

    private static WatchUi? _ui;
    private static object? _route;
    private static bool _off;
    private static readonly List<Page> Pages = new();
    private static readonly List<Tab> SettingsTabs = new();

    // ── The tests ─────────────────────────────────────────────────────────

    private sealed record Setting(string Name, string Type, string? Default, string[]? Options, int? Min, int? Max)
    {
        public bool Offered => Type is "bool" or "int" or "float" || Options is not null && Type == "string";
    }

    private sealed record Test(string Name, string Area, string Title, bool IsGate, string? Note, bool AdminOnly, Setting[] Parameters);

    private static readonly List<Test> Tests = new();

    private static void ReadTests()
    {
        using var file = typeof(SplitTestsPage).Assembly.GetManifestResourceStream("split-tests.json")
            ?? throw new FileNotFoundException("split-tests.json is not in the mod");
        using var reader = new StreamReader(file);
        var all = JsonSerializer.Deserialize<Test[]>(reader.ReadToEnd(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        foreach (var test in all.Where(t => !t.AdminOnly))
            if (test.Parameters.Where(p => p.Offered).ToArray() is { Length: > 0 } offered)
                Tests.Add(test with { Parameters = offered });
    }

    /// <summary>"new_home_icons_enabled" and "ShowCategoriesTab" for people.</summary>
    private static string Words(string name)
    {
        if (name.Length == 0) return "Enabled";
        var words = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            var next = name[i] == '_' ? ' ' : name[i];
            if (i > 0 && char.IsUpper(next) && char.IsLower(name[i - 1])) words.Append(' ');
            words.Append(i == 0 ? char.ToUpperInvariant(next) : char.ToLowerInvariant(next));
        }
        return words.ToString();
    }

    private static string Shown(string? value) => value switch
    {
        null => "set by the game", "" => "none", "true" => "On", "false" => "Off", _ => value,
    };

    private static string? Text(JsonNode? value) => value switch
    {
        null => null,
        JsonValue v when v.TryGetValue(out string? text) => text,
        _ => value.ToJsonString(),
    };

    // ── Hooks ─────────────────────────────────────────────────────────────

    /// <summary>Harmony prefix on RRUI.PageWrapper.Initialize(contents,
    /// parent, route).</summary>
    public static void TestsPageLeft_Prefix(object __0, object __2)
    {
        // Also when the page is off after an error: the game uses these contents
        // again for its next page.
        if (_ui is not { } ui || __0 is null || Pages.Count == 0) return;
        try
        {
            var contents = ui.GameObjectTransform.Invoke(__0, null)!;
            if (Pages.FirstOrDefault(p => WatchUi.Same(p.Contents, contents)) is not { } ours || ui.SameRoute(__2, _route)) return;
            Pages.Remove(ours);
            ours.Restore();
        }
        catch (Exception ex) { TurnOff("leaving the page", ex); }
    }

    /// <summary>Harmony postfix on the same.</summary>
    public static void TestsPageOpened_Postfix(object __0, object __2)
    {
        if (_off || __0 is null) return;
        try
        {
            if (Ui() is not { } ui) return;
            var contents = ui.GameObjectTransform.Invoke(__0, null)!;
            if (ui.SameRoute(__2, _route))
            {
                if (!Pages.Any(p => WatchUi.Same(p.Contents, contents))) Pages.Add(new Page(ui, contents));
            }
            else if (ui.Name(contents).StartsWith(SettingsPages, StringComparison.Ordinal)
                     && !SettingsTabs.Any(t => WatchUi.Same(t.Contents, contents)))
                SettingsTabs.Add(new Tab(contents));
        }
        catch (Exception ex) { TurnOff("opening a page", ex); }
    }

    public static void Tick()
    {
        if (_off || _ui is not { } ui || Pages.Count == 0 && SettingsTabs.Count == 0) return;
        try
        {
            Pages.RemoveAll(p => !ui.Alive(p.Contents));
            SettingsTabs.RemoveAll(t => !ui.Alive(t.Contents));
            var now = Plex.Now(ui);
            foreach (var tab in SettingsTabs) tab.Update(ui, now);
            Pages.FirstOrDefault(p => ui.Showing(p.Contents))?.Update(now);
        }
        catch (Exception ex) { TurnOff("updating the page", ex); }
    }

    private static WatchUi? Ui()
    {
        if (_ui is not null) return _ui;
        var ui = new WatchUi(Mod.ResolveType);
        if (ui.Missing.Count > 0)
        {
            _off = true;
            Mod.Log.Warning($"[tests] no page in the watch: this game version lacks {string.Join(", ", ui.Missing)}");
            return null;
        }
        ReadTests();
        _route = ui.NewRoute(RouteId);
        return _ui = ui;
    }

    private static void TurnOff(string doing, Exception ex)
    {
        _off = true;
        var cause = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
        Mod.Log.Warning($"[tests] the page in the watch is off after an error {doing}: {cause.GetType().Name}: {cause.Message}");
        Mod.Log.Warning($"[tests] {ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains(nameof(SplitTestsPage)))?.Trim()}");
        foreach (var tab in SettingsTabs)
            try { tab.Hide(_ui!); }
            catch { /* the page is gone, and the tab with it */ }
    }

    /// <summary>What the game calls back must not throw into it.</summary>
    private static Action Safe(Action what) => () =>
    {
        if (_off) return;
        try { what(); }
        catch (Exception ex) { TurnOff("handling a press", ex); }
    };

    // ── The tab in the settings ───────────────────────────────────────────

    private sealed class Tab
    {
        public readonly object Contents;
        private object? _tab;
        private float _look;

        public Tab(object contents) => Contents = contents;

        public void Update(WatchUi ui, float now)
        {
            if (now < _look || ui.Alive(_tab)) return;
            _look = now + LookSeconds;
            if (ui.TryFind(Contents, "[ChipTabBar] Settings Variant/Content - Put Chips Here") is not { } tabs
                || ui.TryFind(tabs, "[Misc]") is not { } like) return;
            var tab = _tab = ui.Copy(like, tabs, "[A/B tests]");
            ui.Text(tab, "A/B tests");
            ui.Selected(tab, false);
            ui.Click(tab, Safe(() =>
            {
                ui.Register(RouteId, "A/B tests", PagePrefab);
                ui.Open(tab, _route!, ViewKey, "");
            }));
            // Last of the ones players see.
            if (ui.TryFind(tabs, "[Dev Only]") is { } developers) ui.PlaceBefore(tab, developers);
            ui.Show(tab, true);
            Mod.Log.Msg("[tests] tab added to the settings");
        }

        public void Hide(WatchUi ui)
        {
            if (ui.Alive(_tab)) ui.Show(_tab!, false);
        }
    }

    // ── The page ──────────────────────────────────────────────────────────

    private sealed class Page
    {
        public readonly object Contents;
        private readonly WatchUi _ui;
        private readonly string _name;
        private readonly object _original, _root, _chip, _word, _content, _message, _field;
        private readonly List<(object Node, string View)> _tabs = new();

        private object? _rows, _intro;
        private readonly List<(object Chip, WatchStyle.Style Style)> _watches = new();
        private readonly Queue<Action> _toBuild = new();
        private readonly List<Line> _lines = new();
        private string? _view; // an area, "changed", or "search:" and words
        private string _typed = "", _words = "", _selected = "", _said = "";
        private float _typedAt, _height = -1;
        private int _version;

        public Page(WatchUi ui, object contents)
        {
            (_ui, Contents, _name) = (ui, contents, ui.Name(contents));
            _original = ui.Find(contents, "Root");
            _root = ui.Copy(_original, contents, "DorkNet tests", "[Bar_BackButton]", "RecyclingListTheme", "RecyclingListScrollRect");
            ui.Rename(contents, "DorkNet tests page");
            ui.Text(ui.Find(_root, "[PageBar]/[Text] Title"), "A/B tests");

            var tabs = ui.Find(_root, "[ChipTabBarNonScrollable] DevDebugTools");
            var chips = ui.Find(tabs, "Content - Put Chips Here");
            _chip = ui.Children(chips).First();
            foreach (var chip in ui.Children(chips).ToList()) ui.Show(chip, false);
            // Centred while they fit, scrolled when there are more.
            ui.AtLeast(chips, PageWidth - 4);
            ui.Place(chips, new(0, 0), new(0, 1), new(0, 1), new(0), new(PageWidth - 4, 0));
            ui.Fit(chips, width: true);
            ui.Scroll(tabs, ui.Find(tabs, "Viewport"), chips, horizontal: true);
            foreach (var area in Tests.Select(t => t.Area).Distinct()) AddTab(area, area);
            AddTab("Changed by you", Changed);

            void AddTab(string text, string view)
            {
                var tab = Button(chips, text, () => Turn(view));
                _tabs.Add((tab, view));
            }

            var body = ui.Find(_root, "Content");
            var list = ui.Find(body, "[VerticalList]");
            ui.Fill(list);
            var scroll = ui.Find(list, "RecyclingListScrollRect - Put Spawner Controller Here");
            var viewport = ui.Find(scroll, "Viewport");
            // The debug page's own rows, if someone filled them in.
            foreach (var old in ui.Children(viewport).ToList()) ui.Show(old, false);
            _content = ui.NewNode(viewport, "DorkNet tests content");
            ui.Place(_content, new(0, 1), new(1, 1), new(0.5f, 1), new(0), new(0));
            ui.Scroll(scroll, viewport, _content, horizontal: false);
            _word = ui.Find(list, "[SectionHeader]/[Text] Secondary");

            _message = ui.Find(body, "[SectionNoResult]");
            ui.Show(ui.Find(_message, "[Icon]"), false);
            ui.Show(_message, false);
            var search = ui.Find(body, "Floating Bar");
            ui.Show(ui.Find(search, "Run Command Input"), false);
            ui.Show(ui.Find(search, "Run Command Button"), false);
            _field = ui.Field(ui.Find(search, "SearchBar/[InputField]"));
            ui.FieldHint(_field, "Search tests");

            ui.Show(_original, false);
            ui.Show(_root, true);
        }

        /// <summary>Gives the contents back as they were.</summary>
        public void Restore()
        {
            _ui.Remove(_root);
            _ui.Show(_original, true);
            _ui.Rename(Contents, _name);
        }

        /// <summary>To another tab of this same page. Back leaves the page,
        /// like in the game's own menus.</summary>
        private void Turn(string view)
        {
            _ui.SetFieldText(_field, "");
            (_typed, _words) = ("", "");
            if (view == Changed) _view = null; // what was reset goes
            if (!_ui.Readdress(Contents, _route!, ViewKey, view)) _ui.Open(Contents, _route!, ViewKey, view);
        }

        public void Update(float now)
        {
            if (_ui.OpenedWith(Contents, _route!, ViewKey) is not { } tab) return;
            if (tab.Length == 0) tab = Tests[0].Area;

            var typed = _ui.FieldText(_field).Trim();
            if (typed != _typed) (_typed, _typedAt) = (typed, now);
            if (now - _typedAt >= TypingSeconds) _words = _typed.Length >= 2 ? _typed : "";
            var view = _words.Length > 0 ? "search:" + _words : tab;
            if (view != _view) Fill(_view = view, tab);

            for (var i = 0; i < LinesPerFrame && _toBuild.Count > 0; i++) _toBuild.Dequeue()();
            if (_version != SplitTests.Version)
            {
                _version = SplitTests.Version;
                foreach (var line in _lines) line.Refresh();
                foreach (var (chip, style) in _watches) _ui.Selected(chip, style == SplitTests.Watch);
                if (_intro is not null) _ui.Text(_intro, Intro);
            }

            var selected = _words.Length > 0 ? "search" : tab;
            if (selected != _selected)
            {
                _selected = selected;
                foreach (var (node, at) in _tabs) _ui.Selected(node, at == selected);
            }
            var height = _ui.SizeOf(_rows!).Height;
            if (Math.Abs(height - _height) >= 1) _ui.Resize(_content, new(0, _height = height));
            Say(_lines.Count > 0 || _toBuild.Count > 0 ? "" : _words.Length > 0 ? "Nothing found." : "You haven't changed anything.");
        }

        private void Say(string text)
        {
            if (text == _said) return;
            _said = text;
            if (text.Length > 0) _ui.Text(_message, text);
            _ui.Show(_message, text.Length > 0);
        }

        private void Fill(string view, string tab)
        {
            if (_rows is not null)
            {
                _ui.Show(_rows, false); // it's gone only at the end of the frame
                _ui.Remove(_rows);
            }
            _toBuild.Clear();
            _lines.Clear();
            _watches.Clear();
            _intro = null;
            _rows = _ui.NewNode(_content, "Rows");
            _ui.Place(_rows, new(0, 1), new(1, 1), new(0.5f, 1), new(0), new(0));
            _ui.Column(_rows, 10);
            _ui.Pad(_rows, (int)Side, (int)Side, 40, 160); // the search field covers the bottom
            _ui.Fit(_rows, width: false);
            _ui.MoveTo(_content, new(0));

            List<(Test Test, Setting[] Settings)> shown = new();
            foreach (var test in Tests)
            {
                var settings = test.Parameters.Where(p => _words.Length > 0 ? Matches(test, p)
                    : tab == Changed ? SplitTests.Own(test.Name, p.Name) is not null
                    : test.Area == tab).ToArray();
                if (settings.Length > 0) shown.Add((test, settings));
            }
            if (shown.Count == 0 && (tab != Changed || !SplitTests.AnyOwn)) return;

            _toBuild.Enqueue(() => Introduce(tab == Changed && _words.Length == 0));
            foreach (var (test, settings) in shown)
            {
                if (test.Name == WatchStyle.Test && tab != Changed) _toBuild.Enqueue(PickWatch);
                _toBuild.Enqueue(() => Head(test));
                foreach (var setting in settings) _toBuild.Enqueue(() => _lines.Add(new Line(this, test, setting)));
            }
        }

        private bool Matches(Test test, Setting setting) =>
            new[] { test.Title, test.Name, setting.Name, Words(setting.Name) }.Any(t => t.Contains(_words, StringComparison.OrdinalIgnoreCase));

        private void Introduce(bool changes)
        {
            _intro = Note(_rows!, Intro);
            if (!changes) return;
            var row = Row("Reset");
            _ui.Show(Button(row, "Reset all", () =>
            {
                SplitTests.Reset();
                _view = null;
            }), true);
        }

        private static string Intro =>
            !SplitTests.Running ? "The tests aren't running, so nothing here has an effect: the game couldn't get them from this server."
            : SplitTests.NeedsRestart ? "Saved. Restart the game to see all of it: some changes show when you open a page again, but others, like the watch's layout, only after a restart."
            : "Only for you, on this PC. Rec Room never finished many of these. Some changes need a restart of the game.";

        private void Head(Test test)
        {
            Title(test.Title);
            if (test.Note is { } note) Note(_rows!, note);
        }

        private void Title(string text) => _ui.Wants(Word(_rows!, text, WatchUi.Size.L), height: 90, stretchX: 1);

        private void PickWatch()
        {
            Title(WatchTitle);
            Note(_rows!, "Restart the game after changing this. With the old watch, Home, People, Events, Notifications and Backpack are the old pages. "
                + "Play, Store, Chat, Settings, profiles and room pages stay new: the game no longer has old ones.");
            var row = Row("Watch");
            foreach (var (text, style) in new[] { ("Default", WatchStyle.Style.Default), ("Old watch", WatchStyle.Style.Old), ("New watch", WatchStyle.Style.New) })
            {
                var chip = Button(row, text, () => SplitTests.Set(WatchStyle.Test, WatchStyle.Settings(style)));
                _ui.Selected(chip, style == SplitTests.Watch);
                _watches.Add((chip, style));
            }
        }

        private object Note(object parent, string text)
        {
            var note = Word(parent, text, WatchUi.Size.XS);
            _ui.TextFit(note, wrap: true);
            _ui.Wants(note, stretchX: 1);
            return note;
        }

        public object Row(string name)
        {
            var row = _ui.NewNode(_rows!, name);
            _ui.Row(row, 16);
            _ui.Wants(row, height: RowHeight, stretchX: 1);
            return row;
        }

        public object Word(object parent, string text, WatchUi.Size size)
        {
            var made = _ui.Duplicate(_word, parent);
            _ui.Rename(made, "[Text] DorkNet");
            _ui.TextSize(made, size);
            _ui.TextFit(made, wrap: false);
            _ui.Text(made, text);
            _ui.Show(made, true);
            return made;
        }

        /// <summary>One of the page's tabs, copied to be a button.</summary>
        public object Button(object parent, string text, Action press)
        {
            var made = _ui.Duplicate(_chip, parent);
            _ui.Rename(made, "[ToggleChip] " + text);
            _ui.Wants(made, height: ChipHeight, stretchX: 0, stretchY: 0);
            _ui.Text(made, text);
            _ui.Selected(made, false);
            _ui.Click(made, Safe(press));
            _ui.Show(made, true);
            return made;
        }

        public WatchUi Ui => _ui;
    }

    /// <summary>One setting: its name, the default, and what else it can be.</summary>
    private sealed class Line
    {
        private readonly WatchUi _ui;
        private readonly Test _test;
        private readonly Setting _setting;
        private readonly object _default;
        private readonly List<(object Chip, string Value)> _choices = new();
        private readonly object? _number;

        public Line(Page page, Test test, Setting setting)
        {
            (_ui, _test, _setting) = (page.Ui, test, setting);
            var row = page.Row(setting.Name);
            var name = page.Word(row, Words(setting.Name), WatchUi.Size.S);
            _ui.Wants(name, width: 0, height: ChipHeight, stretchX: 1);
            _default = page.Button(row, "Default", () => Set(null));
            if (setting.Type is "int" or "float")
            {
                page.Button(row, "-", () => Step(-1));
                _number = page.Word(row, "", WatchUi.Size.S);
                _ui.Wants(_number, width: NumberWidth, height: ChipHeight);
                page.Button(row, "+", () => Step(1));
            }
            else
                foreach (var option in setting.Options ?? new[] { "true", "false" })
                    _choices.Add((page.Button(row, Shown(option), () => Set(setting.Type == "bool" ? option == "true" : option)), option));
            Refresh();
        }

        private void Set(JsonNode? value) => SplitTests.Set(_test.Name, _setting.Name, value);

        private void Step(int by)
        {
            var from = Number(Text(SplitTests.Own(_test.Name, _setting.Name)))
                ?? Number(Text(SplitTests.FromServer(_test.Name, _setting.Name))) ?? Number(_setting.Default) ?? 0;
            var to = from + by * (_setting.Type == "int" ? 1 : 0.1);
            to = Math.Clamp(to, _setting.Min ?? int.MinValue, _setting.Max ?? int.MaxValue);
            Set(_setting.Type == "int" ? JsonValue.Create((int)to) : JsonValue.Create(Math.Round(to, 2)));
        }

        private static double? Number(string? text) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

        public void Refresh()
        {
            var own = Text(SplitTests.Own(_test.Name, _setting.Name));
            var server = Text(SplitTests.FromServer(_test.Name, _setting.Name));
            _ui.Text(_default, server is null ? $"Default: {Shown(_setting.Default)}" : $"Server: {Shown(server)}");
            _ui.Selected(_default, own is null);
            foreach (var (chip, value) in _choices) _ui.Selected(chip, own == value);
            if (_number is not null) _ui.Text(_number, own ?? "");
        }
    }
}
