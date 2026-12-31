// The new Maker Pen menu's settings in the old palette's Settings tab. The new menu describes them as a list (what each is
// called, how to read and change it, when it shows), and this reads that list.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using static DorkNet.ClientMod.OldPenShapes;

namespace DorkNet.ClientMod;

internal static class OldPenSettings
{
    private const int MiddleLeft = 513;
    // A page is seven settings high; with headings, eight lines at most fit it.
    private const int PageHeight = 532, RowHeight = 76, HeadingHeight = 44, RowsMade = 8;

    // The model's fifteen groups under five tabs, each a heading there.
    private static readonly (string Tab, string[] Groups)[] Plans =
    {
        ("General", new[] { "General", "EditMode" }),
        ("Create", new[] { "CreateTool", "CreateTube" }),
        ("Edit", new[] { "SelectTool", "SelectToolFunctions", "CloneTool", "TransformTool", "RotateTool", "ScaleTool", "RecolorTool" }),
        ("Snapping", new[] { "SnappingGrid", "SnappingSurface" }),
        ("Circuits", new[] { "Gadget", "DevOnly" }),
    };

    // Not here: the page always shows all settings, the palette has its own
    // button to delete everything, and the others open pages only the new menu has.
    private static readonly HashSet<string> LeftOut = new()
        { "Show All Settings", "Delete Everything", "Go to Swatches", "Save as New Swatch", "Error Sound Effects" };

    private enum Kind { Switch, Steps, Names, Range, Choice, Button, Text, Heading }

    private sealed class Setting
    {
        public object On = null!;
        public Kind Kind;
        public string Label = "", Note = "";
        public List<object> Within = new(); // what it is in, which may hide it
    }

    private sealed class Group
    {
        public string Name = "";
        public object? On;
        public bool Always;
        public Setting Heading = null!;
        public List<Setting> Settings = new();
    }

    private sealed class Tab
    {
        public string Name = "";
        public object? Part, Button;
        public int Place = -1;
        public bool Held;
        public List<Group> Groups = new();
    }

    private sealed class Row
    {
        public object Node = null!, Label = null!, Value = null!, Words = null!;
        public object Switch = null!, SwitchPart = null!;
        public (object Node, object Part) Less, More, Button;
        public Setting? Shows;
        public int Top = -1, Height;
        public bool On, HeldLess, HeldMore, HeldButton;
        public string Says = "";
        public bool? Usable;
    }

    private static readonly Queue<(string Name, Action Do)> Work = new();
    private static readonly List<Tab> Tabs = new();
    private static readonly List<Row> Rows = new();
    private static object? _page, _model, _title, _pageText;
    private static (object Node, object Part) _back, _next;
    private static bool _heldBack, _heldNext, _ready;
    private static IntPtr _main, _failed;
    private static Tab? _tab;
    private static int _at;
    private static long _refresh;

    public static void Forget()
    {
        if (_page is not null && Alive(_page)) Ui().Remove(_page);
        _page = null;
        _ready = false;
        _failed = IntPtr.Zero;
        Work.Clear();
    }

    /// <summary>One step of making the page, each frame once the Shapes page is done.</summary>
    public static void Prepare(object main)
    {
        var pointer = Game.Pointer(main);
        if (_failed == pointer || _ready && _main == pointer && Alive(_page)) return;
        try
        {
            if (Work.Count == 0 || _main != pointer) { Plan(main); return; }
            var (name, act) = Work.Dequeue();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            act();
            if (watch.ElapsedMilliseconds >= 10) Mod.Log.Msg($"[old-pen]   settings, {name}: {watch.ElapsedMilliseconds} ms");
        }
        catch (Exception ex) { GiveUp(main, "make", ex); }
    }

    // The old page then stays, or comes back.
    private static void GiveUp(object main, string what, Exception ex)
    {
        Forget();
        _failed = Game.Pointer(main);
        Mod.Log.Warning($"[old-pen] can't {what} the new settings, showing the old ones: {ex.InnerException ?? ex}");
        try { OldOnes(Ui(), Screen(main), true); }
        catch (Exception also) { Mod.Log.Warning($"[old-pen] nor those: {(also.InnerException ?? also).Message}"); }
    }

    private static object Screen(object main) => OldPen.Get(OldPen.Get(main, "settingsSubscreen"), "transform") ?? throw new MissingMemberException("settingsSubscreen");

    private static void OldOnes(WatchUi ui, object screen, bool show)
    {
        foreach (var name in new[] { "PagedGrid", "PagingControls" }) ui.Show(Child(ui, screen, name), show);
        Set(ui.Part(screen, Type("UnityEngine.UI.VerticalLayoutGroup"))!, "enabled", show);
    }

    // ── Making it ─────────────────────────────────────────────────────────

    private static void Plan(object main)
    {
        var ui = Ui();
        Forget();
        Tabs.Clear();
        Rows.Clear();
        _tab = null;
        _main = Game.Pointer(main);
        object tools = null!, search = null!, screen = null!, left = null!, right = null!, holder = null!;
        void Do(string name, Action act) => Work.Enqueue((name, act));

        Do("page", () =>
        {
            var body = ui.Find(OldPen.Get(main, "transform")!, "Body");
            tools = ui.Find(body, "SpawnableToolsSubscreen");
            search = ui.Find(body, "SearchSubscreen/SearchWithFilters/Search");
            screen = Screen(main);
            _page = ui.NewNode(screen, "NewSettings");
            ui.Show(_page, false);
            ui.Fill(_page);
        });
        // One of our own, never switched on: the new menu's follows the tool in
        // use, and showing everything here must not change that.
        Do("model", () =>
        {
            holder = ui.NewNode(_page!, "Model");
            ui.Show(holder, false);
            var type = Type("RRUI.Data.MakerPenHomeScreenMenuModel");
            var go = ui.Go(holder);
            var add = go.GetType().GetMethods().First(m => m.Name == "AddComponent" && !m.IsGenericMethodDefinition && m.GetParameters() is { Length: 1 } ps && ps[0].ParameterType.Name == "Type");
            _model = Game.As(add.Invoke(go, new[] { Game.TypeOf(type) }) ?? throw new InvalidOperationException("the game makes no settings model"), type);
            OldPen.Method(_model, "FDPJMHPIKHN").Invoke(_model, new object[] { true }); // Show All Settings
        });
        foreach (var (tab, names) in Plans)
            foreach (var name in names)
                Do("reading " + name, () =>
                {
                    try
                    {
                        if (Read(name) is not { Settings.Count: > 0 } group) return;
                        if (Tabs.Find(t => t.Name == tab) is not { } on) Tabs.Add(on = new Tab { Name = tab });
                        on.Groups.Add(group);
                    }
                    catch (Exception ex) { Mod.Log.Warning($"[old-pen] settings, {name}: {(ex.InnerException ?? ex).Message}"); }
                });
        Do("panels", () =>
        {
            if (Tabs.Count == 0) throw new InvalidOperationException("no group could be read");
            left = Panel(ui, tools, _page!, "Tabs", 20, 330);
            right = Panel(ui, tools, _page!, "Settings", 365, 895);
            foreach (var (panel, text) in new[] { (left, "Settings"), (right, "") })
            {
                var title = Words(ui, tools, panel, "Title", 34, Center);
                ui.Place(title, new(0, 1), new(1, 1), new(0.5f, 1), new(0, -15), new(-60, 48));
                ui.Text(title, text);
                ui.Show(title, true);
                _title = title;
            }
        });
        for (var i = 0; i < Plans.Length; i++)
        {
            var n = i;
            Do("tab " + i, () =>
            {
                if (n >= Tabs.Count) return;
                var button = Tabs[n].Button = TabButton(ui, search, left, Tabs[n].Name, 24, -78, 282, 62, 28);
                Tabs[n].Part = ui.Part(button, Type("AGUI.StackedUI.RadioButton3D")) ?? throw new MissingMemberException("RadioButton3D");
            });
        }
        for (var i = 0; i < RowsMade; i++)
        {
            var n = i;
            Do("row " + i, () => Rows.Add(NewRow(ui, tools, screen, right, n)));
        }
        Do("paging", () =>
        {
            _back = Arrow(ui, screen, right, "PreviousButton");
            _next = Arrow(ui, screen, right, "NextButton");
            ui.Place(_back.Node, new(0.5f, 0), new(0.5f, 0), new(0.5f, 0), new(-130, 18), new(90, 66));
            ui.Place(_next.Node, new(0.5f, 0), new(0.5f, 0), new(0.5f, 0), new(130, 18), new(90, 66));
            _pageText = Words(ui, tools, right, "Page", 28, Center);
            ui.Place(_pageText, new(0.5f, 0), new(0.5f, 0), new(0.5f, 0), new(0, 18), new(150, 66));
        });
        Do("showing it", () =>
        {
            OldOnes(ui, screen, false);
            // Its own three buttons, now below the tabs.
            var kept = Child(ui, screen, "StaticGrid");
            ui.Place(kept, new(0, 0), new(0, 0), new(0, 0), new(44, 28), new(282, 186));
            var grid = ui.Part(kept, Type("UnityEngine.UI.GridLayoutGroup"))!;
            Set(grid, "cellSize", V2(new(282, 56)));
            Set(grid, "spacing", V2(new(9, 9)));
            Set(grid, "constraint", 1); // so many columns:
            Set(grid, "constraintCount", 1);
            foreach (var button in ui.Children(kept)) Label(ui, ui.Find(button, "2DPlane/BG/Text"), 22);
            ui.Show(left, true);
            ui.Show(right, true);
            ui.Show(_page!, true);
            ui.ToFront(kept);
            Choose(ui, Tabs[0]);
            _ready = true;
            Mod.Log.Msg($"[old-pen] Settings page made: {string.Join("; ", Tabs.Select(t => $"{t.Name}: {string.Join(", ", t.Groups.Select(g => $"{g.Name} {g.Settings.Count}"))}"))}");
        });
    }

    private const int Center = 514;

    private static object Words(WatchUi ui, object tools, object parent, string name, float size, int alignment)
    {
        var text = ui.Copy(ui.Find(tools, "FilterContainer/FiltersText"), parent, name);
        Label(ui, text, size, alignment);
        ui.TextFit(text, true);
        return text;
    }

    private static (object, object) Arrow(WatchUi ui, object screen, object parent, string name)
    {
        var node = ui.Copy(ui.Find(screen, "PagingControls/" + name), parent, name, null, "Tooltip");
        return (node, Quiet(ui, node, "AGUI.StackedUI.Button3D"));
    }

    // A button without what the page it's from does with it.
    private static object Quiet(WatchUi ui, object node, string type)
    {
        var part = ui.Part(node, Type(type)) ?? throw new MissingMemberException(type);
        var set = OldPen.Method(part, "set_OnClick");
        set.Invoke(part, new[] { Activator.CreateInstance(set.GetParameters()[0].ParameterType) });
        return part;
    }

    private static Row NewRow(WatchUi ui, object tools, object screen, object panel, int n)
    {
        var row = new Row { Node = ui.NewNode(panel, "Row " + n) };
        ui.Show(row.Node, false);
        row.Label = Words(ui, tools, row.Node, "Label", 27, MiddleLeft);
        ui.Fill(row.Label, 0, 280);
        row.Value = Words(ui, tools, row.Node, "Value", 25, Center);
        ui.Place(row.Value, new(1, 0.5f), new(1, 0.5f), new(1, 0.5f), new(-64, 0), new(142, 64));

        row.Switch = ui.Copy(ui.Find(screen, "AdaptiveCreationSize/ToggleContainer/AdaptiveCreation_Toggle"), row.Node, "Switch", null, "Tooltip", "AspectRatioFitter", "UnityEngine.UI.AspectRatioFitter");
        ui.Place(row.Switch, new(1, 0.5f), new(1, 0.5f), new(1, 0.5f), new(0, 0), new(62, 62));
        row.SwitchPart = Quiet(ui, row.Switch, "AGUI.StackedUI.ToggleButton3D");

        row.Less = Arrow(ui, screen, row.Node, "PreviousButton");
        row.More = Arrow(ui, screen, row.Node, "NextButton");
        ui.Place(row.Less.Node, new(1, 0.5f), new(1, 0.5f), new(1, 0.5f), new(-210, 0), new(60, 60));
        ui.Place(row.More.Node, new(1, 0.5f), new(1, 0.5f), new(1, 0.5f), new(0, 0), new(60, 60));

        // An arrow with words for its picture: as purple as the rest, since
        // orange means chosen or on here.
        row.Button = Arrow(ui, screen, row.Node, "NextButton");
        ui.Place(row.Button.Node, new(0, 0.5f), new(0, 0.5f), new(0, 0.5f), new(0, 0), new(340, 58));
        ui.Show(ui.Find(row.Button.Node, "2DPlane/ImageContainer"), false);
        row.Words = Words(ui, tools, ui.Find(row.Button.Node, "2DPlane"), "Words", 25, Center);
        ui.Fill(row.Words, 14, 14, 4, 4);
        // In front of the button, as far as the game puts its own words: level
        // with its face, the button hides half of them.
        var rect = ui.Part(row.Words, Type("UnityEngine.RectTransform"))!;
        Set(rect, "anchoredPosition3D", Activator.CreateInstance(Type("UnityEngine.Vector3"), 0f, 0f, -5f)!);
        ui.Show(row.Words, true);
        return row;
    }

    // ── Reading the game's list ───────────────────────────────────────────

    private static Group? Read(string name)
    {
        var getter = name switch
        {
            "SnappingGrid" => "SnappingSettingsGrid", "SnappingSurface" => "SnappingSettingsSurface", "SelectToolFunctions" => name, _ => name + "Settings",
        };
        if (OldPen.Get(_model, getter + "DynamicUI") is not { } on) return null;
        var title = OldPen.Get(on, "BKKCBEEMPGJ") as string ?? name;
        // The new menu shows those of the Select tool only while that is in use.
        var group = new Group { On = on, Always = name == "SelectTool", Name = title.Replace(" Tool Settings", " Tool").Replace(" Settings", "").Replace("Select Tool Functions", "Select Functions") };
        // Colours and sizes only work in the labels, which read such marks.
        group.Heading = new Setting { Kind = Kind.Heading, Label = $"<color=#FFC27A>{group.Name}</color>" };
        Collect(on, new List<object>(), group.Settings);
        return group;
    }

    private static void Collect(object from, List<object> within, List<Setting> into)
    {
        if (OldPen.Method(from, "BHBBDFDFCKK").Invoke(from, null) is not { } list) return;
        foreach (var pointer in Elements(Game.Pointer(list)).ToList())
        {
            var kind = Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(IL2CPP.il2cpp_object_get_class(pointer))) ?? "";
            var on = Activator.CreateInstance(Type(kind), pointer)!;
            bool Is(string type) => Type(type).IsInstanceOfType(on);
            if (Is("INDCGAOJPOK")) { Collect(on, within.Append(on).ToList(), into); continue; }
            Kind? what = Is("JPBLAFECPDG") ? Kind.Switch : Is("EGCJCOJPKAM") ? Kind.Steps : Is("GNCIBFKMACC") ? Kind.Names : Is("LAJPFOCFEEA") ? Kind.Range
                : Is("JJBJJEKCAHP") ? Kind.Choice : Is("DBJPACJPGBB") ? Kind.Button : Is("FLJKCNAKNPD") ? Kind.Text : null;
            if (what is null) { Mod.Log.Msg($"[old-pen] settings: no way to show a {kind}"); continue; }
            var setting = new Setting { On = on, Kind = what.Value, Within = within };
            setting.Label = OldPen.Get(on, what == Kind.Text ? "_OHOCBOIKHJG_k__BackingField" : "BKKCBEEMPGJ") as string ?? "";
            setting.Note = what switch
            {
                Kind.Switch or Kind.Steps or Kind.Names or Kind.Range => OldPen.Get(on, "GKLONDDOION"),
                Kind.Choice => OldPen.Method(on, "LGFPDKLKFIH").Invoke(on, null),
                _ => null,
            } as string ?? "";
            if (LeftOut.Contains(setting.Label)) continue;
            if (setting.Label is "All On" or "All Off") setting.Label = "Error Sounds: " + setting.Label;
            into.Add(setting);
        }
    }

    private static bool Shown(object element) => OldPen.Method(element, "BAOBIKNFNGF").Invoke(element, null) is not false;
    private static bool Shown(Setting s) => s.Within.All(Shown) && Shown(s.On);

    // ── Showing it ────────────────────────────────────────────────────────

    private static void Choose(WatchUi ui, Tab tab)
    {
        if (_tab != tab) _at = 0;
        _tab = tab;
        foreach (var other in Tabs) if (other.Part is not null) Set(other.Part, "IsCurrent", other == tab);
        ui.Text(_title!, tab.Name);
        _refresh = 0;
    }

    // Some groups only count while something is selected.
    private static bool Shown(Group group) => group.Always || Shown(group.On!);

    // The tab's settings under their headings. A heading never ends a page, and
    // comes again on the next where its settings go on.
    private static List<List<(Setting Shows, int Top)>> Pages(Tab tab)
    {
        var pages = new List<List<(Setting, int)>> { new() };
        var top = 0;
        foreach (var group in tab.Groups.Where(Shown))
        {
            var headed = group.Name == tab.Name; // the title says it already
            var named = !headed;
            foreach (var setting in group.Settings.Where(Shown))
            {
                if (top + (headed ? 0 : HeadingHeight) + RowHeight > PageHeight)
                {
                    pages.Add(new());
                    top = 0;
                    headed = !named;
                }
                if (!headed) { pages[^1].Add((group.Heading, top)); top += HeadingHeight; headed = true; }
                pages[^1].Add((setting, top));
                top += RowHeight;
            }
        }
        return pages;
    }

    /// <summary>Each frame while the tab is on show.</summary>
    public static void Tick(object main)
    {
        if (!_ready || _main != Game.Pointer(main) || !Alive(_page)) return;
        try { Look(main); }
        catch (Exception ex) { GiveUp(main, "show", ex); }
    }

    private static bool Pressed(object part, ref bool held)
    {
        var now = OldPen.Get(part, "ButtonPressed") is true;
        var pressed = now && !held;
        held = now;
        return pressed;
    }

    private static void Look(object main)
    {
        var ui = Ui();
        foreach (var tab in Tabs)
            if (tab.Part is not null && Pressed(tab.Part, ref tab.Held)) Choose(ui, tab);
        if (Pressed(_back.Part, ref _heldBack)) { _at--; _refresh = 0; }
        if (Pressed(_next.Part, ref _heldNext)) { _at++; _refresh = 0; }

        foreach (var row in Rows)
        {
            if (row.Shows is not { } setting) continue;
            try { if (Use(main, row, setting)) _refresh = 0; }
            catch (Exception ex) { Mod.Log.Warning($"[old-pen] setting '{setting.Label}': {(ex.InnerException ?? ex).Message}"); _refresh = 0; }
        }

        if (Environment.TickCount64 < _refresh) return;
        _refresh = Environment.TickCount64 + 250;
        var place = 0;
        foreach (var tab in Tabs)
        {
            var show = tab.Groups.Any(Shown);
            ui.Show(tab.Button!, show);
            if (show && tab.Place != place) ui.MoveTo(tab.Button!, new(24, -78 - place * 74));
            tab.Place = show ? place++ : -1;
        }
        if (_tab!.Place < 0 && Tabs.Find(t => t.Place == 0) is { } first) Choose(ui, first);
        OldOnes(ui, Screen(main), false); // its own script may show them again
        var pages = Pages(_tab!);
        _at = Math.Clamp(_at, 0, pages.Count - 1);
        var page = pages[_at];
        for (var i = 0; i < Rows.Count; i++)
        {
            var row = Rows[i];
            if (i >= page.Count) { Bind(ui, row, null); continue; }
            var (shows, top) = page[i];
            var height = shows.Kind == Kind.Heading ? HeadingHeight : RowHeight;
            if (row.Top != top || row.Height != height)
                ui.Place(row.Node, new(0, 1), new(1, 1), new(0.5f, 1), new(0, -78 - (row.Top = top)), new(-56, (row.Height = height) - 8));
            Bind(ui, row, shows);
        }
        foreach (var part in new[] { _back.Node, _next.Node, _pageText! }) ui.Show(part, pages.Count > 1);
        ui.Text(_pageText!, $"{_at + 1} / {pages.Count}");
        // They come switched off, from a page that had no second one.
        Set(_back.Part, "Interactable", _at > 0);
        Set(_next.Part, "Interactable", _at < pages.Count - 1);
    }

    private static void Bind(WatchUi ui, Row row, Setting? setting)
    {
        var fresh = row.Shows != setting;
        if (fresh)
        {
            row.Shows = setting;
            ui.Show(row.Node, setting is not null);
            if (setting is null) return;
            var steps = setting.Kind is Kind.Steps or Kind.Names or Kind.Range or Kind.Choice;
            ui.Show(row.Label, setting.Kind != Kind.Button);
            // Only once it shows: waking up, a text takes its old alignment again.
            var text = ui.Part(row.Label, Type("TMPro.TMP_Text"))!;
            Set(text, "alignment", MiddleLeft);
            Set(text, "richText", true); // the note is smaller
            ui.Show(row.Switch, setting.Kind == Kind.Switch);
            ui.Show(row.Value, steps);
            ui.Show(row.Less.Node, steps);
            ui.Show(row.More.Node, steps);
            ui.Show(row.Button.Node, setting.Kind == Kind.Button);
            if (setting.Kind == Kind.Button) ui.Text(row.Words, setting.Label);
            else ui.Text(row.Label, setting.Note == "" ? setting.Label : $"{setting.Label}\n<size=65%>{setting.Note}</size>");
            row.Says = "";
            row.Usable = null;
            // A button still held from the last page is not a click on this one.
            row.HeldLess = row.HeldMore = row.HeldButton = true;
        }
        if (setting is null) return;
        try
        {
            if (setting.Kind == Kind.Switch)
            {
                var on = OldPen.Method(setting.On, "EMOPJAPHGPM").Invoke(setting.On, null) is true;
                if (fresh || on != row.On) Set(row.SwitchPart, "IsOn", on);
                row.On = on;
            }
            else if (setting.Kind is not (Kind.Button or Kind.Text or Kind.Heading) && Value(setting) is var says && says != row.Says) ui.Text(row.Value, row.Says = says);
            if (setting.Kind is Kind.Text or Kind.Heading) return;
            var usable = OldPen.Method(setting.On, "BHBIGIFGOEO").Invoke(setting.On, null) is not false;
            if (usable == row.Usable) return;
            row.Usable = usable;
            foreach (var part in new[] { row.SwitchPart, row.Less.Part, row.More.Part, row.Button.Part }) Set(part, "Interactable", usable);
        }
        catch (Exception ex) when (fresh) { Mod.Log.Warning($"[old-pen] reading '{setting.Label}': {(ex.InnerException ?? ex).Message}"); }
        catch { } // said so when it first showed
    }

    // True if something was clicked.
    private static bool Use(object main, Row row, Setting setting)
    {
        switch (setting.Kind)
        {
            case Kind.Switch:
                var on = OldPen.Get(row.SwitchPart, "IsOn") is true;
                if (on == row.On) return false;
                row.On = on;
                OldPen.Method(setting.On, "AOELCKAAAPL").Invoke(setting.On, new object[] { on });
                Mod.Log.Msg($"[old-pen] {setting.Label}: {(on ? "on" : "off")}");
                return true;
            case Kind.Button:
                if (!Pressed(row.Button.Part, ref row.HeldButton) || row.Usable == false) return false;
                Mod.Log.Msg($"[old-pen] {setting.Label}: clicked");
                Click(main, setting);
                return true;
            case Kind.Text: case Kind.Heading:
                return false;
        }
        var less = Pressed(row.Less.Part, ref row.HeldLess);
        var more = Pressed(row.More.Part, ref row.HeldMore);
        if (!less && !more || row.Usable == false) return false;
        Step(setting, more ? 1 : -1);
        Mod.Log.Msg($"[old-pen] {setting.Label}: {Value(setting)}");
        return true;
    }

    // Where the new menu goes to a page of its own, the palette's own one.
    private static void Click(object main, Setting setting)
    {
        switch (setting.Label)
        {
            case "Go to Shapes": case "Material": Open(main, false); return;
            case "Color": Open(main, true); return;
            case "Clipboard": OldPen.Call(main, "Button_Clipboard"); return;
        }
        if (OldPen.Get(setting.On, "GNPBNPAGOLL") is { } action) OldPen.Call(action, "Invoke");
    }

    // ── Values ────────────────────────────────────────────────────────────

    private static float Number(object on) => (float)OldPen.Method(on, "DIMCDBOHOHC").Invoke(on, null)!;
    private static void Number(object on, float value) => OldPen.Method(on, "CLOHECIGECH").Invoke(on, new object[] { value });
    private static float Lowest(object on) => (float)OldPen.Get(on, "LGPKOOIEBHE")!;
    private static float Highest(object on) => (float)OldPen.Get(on, "ABCJIBIPLAO")!;

    private static float[] Steps(object on)
    {
        if (OldPen.Method(on, "MJCLMFBMACC").Invoke(on, null) is not { } array) return Array.Empty<float>();
        var values = new float[Game.Count(array)];
        if (values.Length > 0) Marshal.Copy(Game.Pointer(array) + 0x20, values, 0, values.Length);
        Array.Sort(values);
        return values;
    }

    private static List<string> Names(object on) =>
        OldPen.Method(on, "MJCLMFBMACC").Invoke(on, null) is { } list
            ? Elements(Game.Pointer(list)).Select(p => IL2CPP.Il2CppStringToManaged(p) ?? "").ToList() : new();

    private static (List<object> Options, Func<object, string> Say) Choices(object on)
    {
        var anything = Type("Il2CppSystem.Object");
        var options = OldPen.Method(on, "PEDCIMGMMOL").Invoke(on, null) is { } list
            ? Elements(Game.Pointer(list)).Select(p => Activator.CreateInstance(anything, p)!).ToList() : new();
        var name = OldPen.Method(on, "JHINMEHIKIB").Invoke(on, null);
        return (options, o => name is null ? o.ToString() ?? "" : NameOf(name, o));
    }

    // Not with the wrapper's own Invoke: that hands over a number in an object
    // as the bare number, and the game then takes it for an address and crashes.
    private static unsafe string NameOf(object name, object option)
    {
        var function = Game.Pointer(name);
        var invoke = IL2CPP.il2cpp_class_get_method_from_name(IL2CPP.il2cpp_object_get_class(function), "Invoke", 1);
        if (invoke == IntPtr.Zero) throw new MissingMethodException("Func", "Invoke");
        var arguments = stackalloc void*[1];
        arguments[0] = (void*)Game.Pointer(option);
        var error = IntPtr.Zero;
        var text = IL2CPP.il2cpp_runtime_invoke(invoke, function, arguments, ref error);
        GC.KeepAlive(name);
        GC.KeepAlive(option);
        if (error != IntPtr.Zero) throw new InvalidOperationException("the game has no name for this choice");
        return text == IntPtr.Zero ? "" : IL2CPP.Il2CppStringToManaged(text) ?? "";
    }

    private static string Value(Setting setting)
    {
        var on = setting.On;
        switch (setting.Kind)
        {
            case Kind.Names:
                var names = Names(on);
                var at = (int)Math.Round(Number(on) - Lowest(on));
                return at >= 0 && at < names.Count ? names[at] : "";
            case Kind.Choice:
                return OldPen.Method(on, "HMGPLFNHPAO").Invoke(on, null) is { } now ? Choices(on).Say(now) : "";
            default:
                return OldPen.Method(on, "CILFIJOLLDF").Invoke(on, null) as string ?? "";
        }
    }

    private static void Step(Setting setting, int by)
    {
        var on = setting.On;
        switch (setting.Kind)
        {
            case Kind.Choice:
                var (options, say) = Choices(on);
                if (options.Count == 0) return;
                var says = Value(setting);
                var at = options.FindIndex(o => say(o) == says);
                OldPen.Method(on, "NHDJCACELIC").Invoke(on, new[] { options[((at < 0 ? 0 : at + by) + options.Count) % options.Count] });
                return;
            case Kind.Steps when Steps(on) is { Length: > 0 } steps:
                const float same = 0.0001f;
                var now = Number(on);
                var next = by > 0 ? steps.Where(s => s > now + same).DefaultIfEmpty(now).First() : steps.Where(s => s < now - same).DefaultIfEmpty(now).Last();
                if (next != now) Number(on, next);
                return;
            case Kind.Names:
                Number(on, Math.Clamp((float)Math.Round(Number(on)) + by, Lowest(on), Highest(on)));
                return;
            default:
                float low = Lowest(on), high = Highest(on);
                Number(on, Math.Clamp(Number(on) + by * (high - low) / 20, low, high));
                return;
        }
    }
}
