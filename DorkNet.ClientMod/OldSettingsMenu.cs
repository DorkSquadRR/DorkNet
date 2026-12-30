// Settings on the old watch: the page of 2022 with its five tabs, and what
// the game got since on further pages of them. What there is to set, and who
// sees it, is in OldSettingsTable.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldSettingsMenu : OldMenu
{
    private const float CellHeight = 160, Heading = 40, Knob = 80, PagerHeight = 88, PagerArrow = 120, AboutWidth = 330, HeadingRow = 62;
    private const OldWatchUi.Align Middle_ = OldWatchUi.Align.Middle;

    private readonly IOldSettingsData _data;
    private readonly Dictionary<string, int> _page = new();
    /// <summary>What "What do these do?" was pressed next to.</summary>
    private IReadOnlyList<OldSetting> _asked = Array.Empty<OldSetting>();
    private bool _authorizing, _measuring;
    /// <summary>What a slider is dragged to right now. It's saved when the
    /// player lets go, not at every step on the way.</summary>
    private (OldSettingsKey Key, float Value)? _dragged;

    public OldSettingsMenu(IOldSettingsData data) => _data = data;

    /// <summary>Shows only what the page of 2022 had, to compare with.</summary>
    internal bool AsItWas { get; init; }

    private static readonly (string Name, string View)[] TabNames =
    {
        ("Help", OldSettingsTable.Help), ("Audio", OldSettingsTable.Audio), ("Experience", OldSettingsTable.Experience),
        ("Gameplay", OldSettingsTable.Gameplay), ("Advanced", OldSettingsTable.Advanced),
    };

    private bool Vr => (_data.Has & OldSettingsHas.Vr) != 0;
    private bool Junior => (_data.Has & OldSettingsHas.Junior) != 0;

    protected override string Start(string arg)
    {
        _page.Clear();
        _authorizing = false;
        return arg.ToLowerInvariant() switch
        {
            "help" => OldSettingsTable.Help,
            "experience" => OldSettingsTable.Experience,
            "gameplay" or "controls" => OldSettingsTable.Gameplay,
            "advanced" or "visuals" or "misc" => OldSettingsTable.Advanced,
            "notifications" => OldSettingsTable.Watch,
            "comfort" when Vr => OldSettingsTable.Comfort,
            "height" when (_data.Has & OldSettingsHas.Height) != 0 => "height",
            "language" => "pick:Language",
            "tests" => Testable ? OldSettingsTable.Tests : OldSettingsTable.Advanced,
            "first" => "first",
            _ => OldSettingsTable.Audio,
        };
    }

    protected override void Closed()
    {
        LetGo();
        if (_measuring) _data.LeaveHeight();
        _measuring = false;
        _data.Close();
    }

    /// <summary>A setting as the page shows it.</summary>
    private float Value(OldSettingsKey key) => _dragged is { } dragged && dragged.Key == key ? dragged.Value : _data.Get(key);

    private void Drag(OldSettingsKey key, float value)
    {
        if (_dragged is { } other && other.Key != key) LetGo(); // the other hand
        _dragged = (key, value);
    }

    private void LetGo()
    {
        if (_dragged is not { } dragged) return;
        _dragged = null;
        if (dragged.Value != _data.Get(dragged.Key)) _data.Set(dragged.Key, dragged.Value, Say);
    }

    protected override void Draw(Box all)
    {
        Title("Settings");
        // However one left: with Back, Done or a tab.
        if (_measuring && View != "height") _data.LeaveHeight();
        _measuring = View == "height";
        if (View == "first") { First(all); return; }
        if (View != OldSettingsTable.Tests) ForgetSearch();
        var open = TabOf(View);
        for (var i = 0; i < TabNames.Length; i++)
        {
            var (name, view) = TabNames[i];
            B.Key("tab " + view, all.Top(TabHeight).Part(i, TabNames.Length), name, () => Go(view), view == open ? OldPaint.Main : OldPaint.Go, size: 32);
        }
        var rest = all.Below(TabHeight, 24);
        switch (View.Split(':')[0])
        {
            case OldSettingsTable.Help: Help(rest); break;
            case OldSettingsTable.Audio: Audio(rest); break;
            case OldSettingsTable.Experience: Paged(rest, View, 2, 3); break;
            case OldSettingsTable.Gameplay: Paged(rest, View, 3, Vr ? 3 : 4); break;
            case OldSettingsTable.Advanced: Paged(rest, View, 2, 3); break;
            case OldSettingsTable.Watch: WatchNotifications(rest); break;
            case OldSettingsTable.Comfort: Comfort(rest); break;
            case OldSettingsTable.ComfortMode: ComfortMode(rest); break;
            case "phone": PhoneNotifications(rest); break;
            case "height": Height(rest); break;
            case "device": Device(rest); break;
            case "pick": Pick(rest, Enum.Parse<OldSettingsKey>(View[5..])); break;
            case "about": About(rest); break;
            case OldSettingsTable.Tests: Tests(rest); break;
        }
    }

    private static string TabOf(string view) => view switch
    {
        OldSettingsTable.Watch or "phone" or "pick:Language" => OldSettingsTable.Experience,
        OldSettingsTable.Comfort or OldSettingsTable.ComfortMode or "height" => OldSettingsTable.Gameplay,
        "device" => OldSettingsTable.Advanced,
        _ when view.StartsWith(OldSettingsTable.Tests, StringComparison.Ordinal) => OldSettingsTable.Advanced,
        "pick:ControlScheme" => OldSettingsTable.Help,
        _ when view.StartsWith("about:", StringComparison.Ordinal) => TabOf(view.Split(':')[1]),
        _ => view,
    };

    // ── The tabs ──

    private void Help(Box at)
    {
        var schemes = !AsItWas && (_data.Has & OldSettingsHas.ControlSchemes) != 0;
        if (_data.Controls is not { } controls) { Middle(at, "Loading…"); return; }
        if (Vr && controls.Picture is null && controls.Bindings.Count == 0)
        {
            Middle(at.Top(at.H * 0.6f), "The pictures of your headset's controllers are on the game's new settings page, under Controls.");
            B.Key("game's own", Center(at.Foot(at.H * 0.4f).Top(96), 520), "Open the new settings page", () => _data.Do(OldSettingsAct.GamesOwnPage, Say), OldPaint.Go);
            return;
        }
        var top = at.Top(HeadingRow);
        var scheme = schemes ? OldSettingsTable.NameOf(_data, OldSettingsKey.ControlScheme) : "";
        B.Word("controls", schemes ? top.LeftOf(440) : top, scheme.Length > 0 ? $"{controls.Title}: {scheme}" : controls.Title, 36, color: OldPaint.Heading, shrink: 24);
        if (schemes)
            B.Key("scheme", top.End(440), "Change Control Scheme", () => Enter("pick:ControlScheme"), OldPaint.Go, size: 28);
        at = at.Below(HeadingRow, 14);
        if (controls.Picture is null) Bindings(at, controls.Bindings);
        else Around(at, controls);
    }

    /// <summary>The controller, with what its buttons do on the side they are.</summary>
    private void Around(Box at, OldSettingsControls controls)
    {
        const float side = 400, gap = 10;
        IReadOnlyList<OldSettingsBinding> On(OldSettingsSide which) => controls.Bindings.Where(b => b.Side == which).ToList();
        var (left, right) = (On(OldSettingsSide.Left), On(OldSettingsSide.Right));
        var rows = Math.Max(left.Count, right.Count);
        for (var i = 0; i < left.Count; i++) Binding("left " + i, at.Left(side).Row(i, rows, gap), left[i]);
        for (var i = 0; i < right.Count; i++) Binding("right " + i, at.End(side).Row(i, rows, gap), right[i]);
        var middle = rows == 0 ? at : at.RightOf(side, 16).LeftOf(side, 16);
        void Across(string id, Box row, IReadOnlyList<OldSettingsBinding> list)
        {
            for (var i = 0; i < list.Count; i++) Binding(id + i, row.Row(i, list.Count, gap), list[i]);
        }
        var (above, below) = (On(OldSettingsSide.Above), On(OldSettingsSide.Below));
        const float each = 74;
        Across("above ", middle.Top(above.Count * each - gap), above);
        Across("below ", middle.Foot(below.Count * each - gap), below);
        var free = middle.Below(above.Count * each, 0).Above(below.Count * each, 0);
        var size = Math.Min(free.W, free.H);
        B.Picture("controller", new(free.X + (free.W - size) / 2, free.Y + (free.H - size) / 2, size, size), controls.Picture);
    }

    /// <summary>All keys in columns, where there is no picture to go with.</summary>
    private void Bindings(Box at, IReadOnlyList<OldSettingsBinding> bindings)
    {
        const int columns = 3, rows = 8;
        if (bindings.Count == 0) { Middle(at, "This control scheme has no buttons to show. Pick another one with Change Control Scheme."); return; }
        var pages = (bindings.Count + columns * rows - 1) / (columns * rows);
        var page = pages > 1 ? Pager(at, "help", pages) : 0;
        if (pages > 1) at = at.Above(PagerHeight, 20);
        // Down the first column, then the next: they come sorted by hand.
        for (var i = 0; i < columns * rows && page * columns * rows + i < bindings.Count; i++)
            Binding("binding " + i, at.Part(i / rows, columns, 16).Row(i % rows, rows, 10), bindings[page * columns * rows + i]);
    }

    private void Binding(string id, Box at, OldSettingsBinding binding)
    {
        B.Panel(id, at);
        var inner = at.Inset(12, 1);
        B.Word(id + " button", inner.Left(inner.W * 0.27f), binding.Button, 24, wrap: true, shrink: 20, color: OldPaint.Heading);
        B.Word(id + " does", inner.RightOf(inner.W * 0.27f, 8), binding.Does, 24, wrap: true, shrink: 20);
    }

    private void Audio(Box at)
    {
        const float foot = 116, end = 300;
        var grid = at.Above(foot, 18);
        var settings = OldSettingsTable.In(OldSettingsTable.Audio, _data, AsItWas);
        // The line for juniors keeps its row; what the page got since is below.
        foreach (var (setting, box) in Flow(settings, grid, 3, 3)[0]) Cell(Junior && box.Y > grid.Y + grid.H / 4 ? box with { Y = box.Y + (grid.H + 18) / 3 } : box, setting);
        if (Junior)
        {
            var row = Slot(grid, 1, 3);
            B.Word("junior", row.LeftOf(end, 40), "This is a junior account. Junior accounts are unable to hear or use voice chat.", 34, wrap: true, shrink: 26);
            B.Key("junior help", row.End(end), "Help Page", () => _data.Do(OldSettingsAct.JuniorHelp, Say), OldPaint.Go, detail: "opens in browser");
        }

        var bottom = at.Foot(foot);
        if (!AsItWas)
        {
            AboutKey(bottom.End(end) with { Y = bottom.Y + (foot - 76) / 2, H = 76 }, OldSettingsTable.Audio, settings.Concat(OldSettingsTable.In("audio-foot", _data, AsItWas)));
            bottom = bottom.LeftOf(end);
        }
        if (OldSettingsTable.In("audio-foot", _data, AsItWas).FirstOrDefault() is { } gesture)
        {
            Cell(bottom.End(end), gesture);
            bottom = bottom.LeftOf(end);
        }
        if (!Junior) Microphone(bottom);
    }

    /// <summary>How loud one is, or why nobody can hear one.</summary>
    private void Microphone(Box at)
    {
        var problem = _data.Voice switch
        {
            OldSettingsVoice.NoPermission => "Rec Room needs permission to access your microphone.",
            OldSettingsVoice.MutedByRole => "You are muted by your current role in this room.",
            OldSettingsVoice.AccountRestricted => "An issue with an associated account is restricting you from using voice chat.",
            OldSettingsVoice.Banned => "Your account is currently restricted from using voice chat due to a violation of the Code of Conduct.",
            _ => "",
        };
        if (problem.Length > 0)
        {
            var asks = _data.Voice == OldSettingsVoice.NoPermission && !AsItWas;
            B.Word("voice problem", asks ? at.LeftOf(170) : at, problem, 28, wrap: true, shrink: 22, color: OldPaint.Heading);
            if (asks) B.Key("allow", at.End(170) with { Y = at.Y + (at.H - 76) / 2, H = 76 }, "Allow", () => _data.Do(OldSettingsAct.AllowMicrophone, Say), OldPaint.Main);
            return;
        }
        const int lights = 10;
        B.Word("loudness", at.Left(120), "Mic level", 26, shrink: 20);
        var row = at.RightOf(120, 16) with { Y = at.Y + (at.H - 40) / 2, H = 40 };
        for (var i = 0; i < lights; i++)
            B.Panel("light " + i, row.Part(i, lights, 12), OldPaint.White, _data.Loudness * lights > i + 0.5f ? 0.95f : 0.2f);
    }

    /// <summary>A tab whose settings turn over.</summary>
    private void Paged(Box at, string tab, int columns, int rows)
    {
        var pages = Flow(OldSettingsTable.In(tab, _data, AsItWas), at.Above(PagerHeight, 18), columns, rows);
        var page = Pager(at, tab, pages.Count);
        if (!AsItWas) AboutKey((pages.Count > 1 ? at.Foot(PagerHeight).LeftOf(PagerArrow) : at.Foot(PagerHeight)).End(AboutWidth), tab, pages[page].Select(p => p.Setting));
        foreach (var (setting, box) in pages[page]) Cell(box, setting);
        if (OldSettingsTable.In(tab + "-foot", _data, AsItWas).FirstOrDefault() is { } always)
            Cell((pages.Count > 1 ? at.Foot(PagerHeight).RightOf(PagerArrow) : at.Foot(PagerHeight)).Left(300), always);
    }

    // ── Sub-pages ──

    private void WatchNotifications(Box at)
    {
        var on = _data.Get(OldSettingsKey.WatchNotifications) > 0.5f;
        Head(at, on || AsItWas ? "Watch notifications you wish to view:" : "Watch notifications are switched off, so none of these show up.", OldSettingsTable.Watch);
        foreach (var (setting, box) in Flow(OldSettingsTable.In(OldSettingsTable.Watch, _data, AsItWas), at.Below(HeadingRow, 14).Above(77, 14), 3, 4)[0]) Cell(box, setting);
        Done(at.Foot(77), 200);
    }

    private void PhoneNotifications(Box at)
    {
        Head(at, "Mobile notifications you wish to receive:", "");
        Done(at.Foot(77), 200);
        var grid = at.Below(HeadingRow, 14).Above(77, 14);
        var list = _data.PhoneNotifications(out var problem);
        if (problem is not null)
        {
            Middle(grid.Top(grid.H * 0.6f), problem);
            B.Key("again", Center(grid.Foot(grid.H * 0.4f).Top(84), 320), "Try again", _data.LoadPhoneNotifications, icon: OldIcons.Refresh);
            return;
        }
        if (list is null) { Middle(grid, "Loading…"); return; }
        if (list.Count == 0) { Middle(grid, "There are no notifications to pick from on this device."); return; }
        const int each = 12;
        var page = Pages("phone", at.Foot(77), list.Count, each);
        for (var i = 0; i < each && page * each + i < list.Count; i++)
        {
            var which = page * each + i;
            Tick("phone " + i, Slot(grid, i / 3, 4).Part(i % 3, 3), list[which].Name, "", list[which].On, true, on => _data.SetPhoneNotification(which, on, Say));
        }
    }

    private void Comfort(Box at)
    {
        Head(at, "Narrow the field of view during these actions:", OldSettingsTable.Comfort);
        var grid = at.Below(HeadingRow, 14);
        foreach (var (setting, box) in Flow(OldSettingsTable.In(OldSettingsTable.Comfort, _data, AsItWas), grid, 3, 4)[0]) Cell(box, setting);

        var last = Slot(grid, 3, 4);
        var mode = OldSettingsTable.Get(OldSettingsKey.ComfortMode, _data);
        var cell = last.Part(0, 3);
        var value = At(mode);
        B.Word("comfort mode name", cell.Top(Heading), mode.Name, 30, Middle_, shrink: 22);
        var keys = cell.Below(Heading, 8);
        B.Key("comfort mode", keys.LeftOf(100, 24), mode.Names[value], () => _data.Set(mode.Key, (value + 1) % mode.Names.Length, Say), size: 30);
        B.Key("comfort mode settings", keys.End(100), "", () => Enter(OldSettingsTable.ComfortMode), OldPaint.Go, icon: OldIcons.Gear);
        var done = last.Part(1, 3);
        B.Key("done", done.Inset(0, Math.Max(0, (done.H - 100) / 2)), "Done", Back1, OldPaint.Go);
        if (!AsItWas) Cell(last.Part(2, 3), OldSettingsTable.Get(OldSettingsKey.Vignette, _data));
    }

    private void ComfortMode(Box at)
    {
        B.Word("heading", at.Top(100), "Comfort Mode Settings", 40, Middle_);
        var mode = OldSettingsTable.Get(OldSettingsKey.ComfortTechnique, _data);
        var value = At(mode);
        var row = Center(at.Below(100, 30).Top(100), 500);
        B.Word("technique name", row.Left(200), mode.Name, 34, OldWatchUi.Align.Right);
        B.Key("technique", row.End(240), mode.Names[value], () => _data.Set(mode.Key, 1 - value, Say));
        Cell(Center(at.Below(100, 30).Below(100, 36).Top(CellHeight), 560), OldSettingsTable.Get(OldSettingsKey.ComfortSize, _data));
        Done(at.Foot(77), 200);
    }

    private void Height(Box at)
    {
        var height = _data.Height;
        B.Word("heading", at.Top(60), "Measure Your Height", 44, Middle_);
        B.Word("why", at.Below(60, 6).Top(44), "This helps us ensure that items and costumes fit you great in VR!", 30, Middle_, shrink: 22);
        var middle = at.Below(130, 20).Above(100, 30).Inset(100, 0);
        var row = Center(at.Foot(100), 760);
        switch (height.Stage)
        {
            case OldSettingsStage.Before:
                B.Word("how", height.Says.Length > 0 ? middle.Top(middle.H * 0.62f) : middle, "Press Measure, and then stretch your arms out to your sides.", 40, Middle_, wrap: true);
                if (height.Says.Length > 0) B.Word("height now", middle.Foot(middle.H * 0.3f), "Current Height: " + height.Says, 32, Middle_, shrink: 22, color: OldPaint.Heading);
                B.Key("measure", Center(row, 366), "Measure", _data.MeasureHeight, OldPaint.Main, size: 40);
                break;
            case OldSettingsStage.Measuring:
                B.Word("how", middle.Top(middle.H * 0.5f), "Stretch your arms out and hold that pose!", 40, Middle_, wrap: true);
                var bar = Center(middle.Below(middle.H * 0.5f, 20).Top(44), 700);
                B.Panel("bar", bar, OldPaint.White, 0.2f);
                B.Panel("bar done", bar.Left(Math.Max(1, bar.W * Math.Clamp(height.Progress, 0, 1))), OldPaint.Main, 1);
                B.Word("measuring", bar with { Y = bar.Bottom + 12 }, "measuring...", 30, Middle_);
                break;
            default:
                B.Word("how", middle.Top(50), "It looks like your height is:", 34, Middle_);
                B.Word("height", middle.Below(50, 10).Top(90), height.Says, 48, Middle_, shrink: 30, color: OldPaint.Heading);
                B.Word("later", middle.Below(160, 20).Top(44), "You can re-measure your height any time.", 30, Middle_);
                B.Key("measure", row.Part(0, 2), "Measure", _data.MeasureHeight);
                B.Key("keep", row.Part(1, 2), "Looks Good!", () => { _data.KeepHeight(); Back1(); Say("Your height is saved."); }, OldPaint.Main);
                break;
        }
    }

    private void Device(Box at)
    {
        B.Word("heading", at.Top(60), "Authorize Device", 44, Middle_);
        B.Word("how", Center(at.Below(60, 20).Top(120), 900), "Enter the code generated during login on another device to authorize that device.", 34, Middle_, wrap: true);
        var code = B.Field("code", Center(at.Below(200, 30).Top(76), 560), "Enter Code...").Trim();
        B.Word("warning", Center(at.Below(306, 30).Top(80), 900), "Only do this for a device that is yours.", 28, Middle_, color: OldPaint.Heading);
        B.Key("authorize", Center(at.Below(416, 30).Top(96), 400), _authorizing ? "Authorizing..." : "Authorize", () =>
        {
            _authorizing = true;
            _data.AuthorizeDevice(code, problem =>
            {
                _authorizing = false;
                Say(problem ?? "The other device is signed in.");
                if (problem is not null || View != "device") return;
                B.SetField("code", "");
                Back1();
            });
        }, OldPaint.Main, usable: code.Length > 0 && !_authorizing);
    }

    private void Pick(Box at, OldSettingsKey key)
    {
        var language = key == OldSettingsKey.Language;
        B.Word("heading", at.Top(HeadingRow).LeftOf(300), language ? "Language" : "Control Scheme", 36, color: OldPaint.Heading);
        var grid = at.Below(HeadingRow, 20);
        if (_data.Choices(key) is not { } choices) { Middle(grid, "Loading…"); return; }
        if (choices.Count == 0) { Middle(grid, language ? "There are no other languages in this version of the game." : "There are no control schemes for this controller."); return; }
        const int rows = 6;
        var columns = language ? 3 : 2;
        var page = Pages("pick", at.Top(HeadingRow), choices.Count, columns * rows);
        var picked = _data.Picked(key);
        for (var i = 0; i < columns * rows && page * columns * rows + i < choices.Count; i++)
        {
            var (id, name) = choices[page * columns * rows + i];
            void Take() { _data.Pick(key, id, Say); Back1(); }
            var cell = Slot(grid, i / columns, rows).Part(i % columns, columns);
            B.Key("choice " + i, cell.Top(Math.Min(cell.H, 84)), name, () =>
            {
                if (id == _data.Picked(key)) Back1();
                else if (language) Confirm($"Change the language to {name}? You'll see it after restarting the game.", "Change", Take);
                else Take();
            }, id == picked ? OldPaint.Main : OldPaint.Go, icon: id == picked ? OldIcons.Check : null, wrap: true);
        }
    }

    /// <summary>What the settings one just saw do: the old page told when one
    /// pointed at them, which the watch can't do anymore.</summary>
    private void About(Box at)
    {
        const float name = 330, size = 26, line = 32, letters = 64, space = 18;
        var pages = new List<List<(OldSetting Setting, float Y, float H)>> { new() };
        var free = at.Below(HeadingRow, 14).Above(PagerHeight, 18);
        var y = 0f;
        foreach (var setting in _asked)
        {
            var height = Math.Max(1, MathF.Ceiling(Text(setting).Length / letters)) * line;
            if (setting.Name.Length > 20) height = Math.Max(height, 2 * line);
            if (y + height > free.H) { pages.Add(new()); y = 0; }
            pages[^1].Add((setting, y, height));
            y += height + space;
        }
        B.Word("heading", at.Top(HeadingRow), "What these do", 36, color: OldPaint.White);
        var page = pages.Count > 1 ? Pager(at, View, pages.Count) : 0;
        for (var i = 0; i < pages[page].Count; i++)
        {
            var (setting, top, height) = pages[page][i];
            var row = (free with { Y = free.Y + top }).Top(height);
            B.Word("about name " + i, row.Left(name), setting.Name.TrimEnd(':', '.'), 28, OldWatchUi.Align.TopLeft, wrap: true, shrink: 22, color: OldPaint.Heading);
            B.Word("about " + i, row.RightOf(name, 30), Text(setting), size, OldWatchUi.Align.TopLeft, wrap: true, shrink: 22);
        }
    }

    /// <summary>The few settings a new player gets before the first game.</summary>
    private void First(Box at)
    {
        var rows = at.Above(100, 20);
        Box Place(int row, int column) => Slot(rows, row, 4).Part(column, 2);
        void Put(int row, int column, OldSettingsKey key) => Cell(Place(row, column), OldSettingsTable.Get(key, _data) is { } s && key == OldSettingsKey.SwipeMode ? s with { Name = "Rotation Mode", Locked = _ => "" } : OldSettingsTable.Get(key, _data));
        void Tell(int row, string text) => B.Word("first " + row, Place(row, 1), text, 26, wrap: true, shrink: 22);
        var graphics = (_data.Has & OldSettingsHas.Graphics) != 0 && _data.GraphicsNames.Count > 1;
        if (Vr)
        {
            Put(0, 0, OldSettingsKey.Walking);
            Tell(0, "How you move around in game. Most players choose Walk. Try Teleport if you experience motion discomfort.");
            Put(1, 0, OldSettingsKey.SwipeMode);
            Tell(1, "How you turn in game. Most players choose Snap rotation at first. Try Smooth if you are already comfortable in VR.");
            Put(2, 0, OldSettingsKey.Seated);
            if (graphics) Put(2, 1, OldSettingsKey.Graphics);
            Put(3, 0, OldSettingsKey.TutorialSubtitles);
        }
        else
        {
            if (_data.Input == OldSettingsInput.Mouse) Put(0, 0, OldSettingsKey.Sensitivity);
            else { Put(0, 0, OldSettingsKey.SensitivityAcross); Put(0, 1, OldSettingsKey.SensitivityUp); }
            Put(1, 0, OldSettingsKey.InvertUp);
            Put(1, 1, OldSettingsKey.InvertAcross);
            if (graphics) Put(2, 0, OldSettingsKey.Graphics);
            if (!AsItWas && _data.Input == OldSettingsInput.Gamepad) Put(2, 1, OldSettingsKey.LookAcceleration);
        }
        if (!AsItWas)
        {
            var keys = Vr ? Place(3, 1) : Slot(rows, 3, 4);
            keys = keys with { Y = keys.Y + (keys.H - 84) / 2, H = 84 };
            var schemes = (_data.Has & OldSettingsHas.ControlSchemes) != 0;
            B.Key("view controls", schemes ? keys.Part(0, 2) : Center(keys, Math.Min(keys.W, 560)), "View Controls", () => Enter(OldSettingsTable.Help), OldPaint.Go);
            if (schemes) B.Key("scheme", keys.Part(1, 2), "Change Control Scheme", () => Enter("pick:ControlScheme"), OldPaint.Go);
        }
        B.Key("okay", Center(at.Foot(100), 400), "Okay!", () => _data.Do(OldSettingsAct.CloseFirstSettings, Say), OldPaint.Main, size: 40);
    }

    // ── What the views share ──

    private void Back1()
    {
        if (View == TabOf(View)) return;
        var before = View;
        Back();
        // It was opened from another menu: there is only its tab to go to.
        if (View == before) Go(TabOf(before));
    }

    private void Head(Box at, string text, string about)
    {
        var row = at.Top(HeadingRow);
        var explains = about.Length > 0 && !AsItWas;
        B.Word("heading", explains ? row.LeftOf(AboutWidth) : row, text, 34, explains ? OldWatchUi.Align.Left : Middle_, shrink: 24);
        if (explains) AboutKey(row.End(AboutWidth), about, OldSettingsTable.In(about, _data, false).Concat(OldSettingsTable.In(about + "-foot", _data, false)));
    }

    private void Done(Box row, float width) => B.Key("done", Center(row, width), "Done", Back1, OldPaint.Go);

    /// <summary>Explains the settings next to it, if any needs it.</summary>
    private void AboutKey(Box at, string tab, IEnumerable<OldSetting> settings)
    {
        var explained = settings.Where(s => s.About.Length > 0).ToList();
        if (explained.Count == 0) return;
        B.Key("about", at, "What do these do?", () =>
        {
            _asked = explained;
            _page.Remove("about:" + tab);
            Enter("about:" + tab);
        }, OldPaint.Go, size: 28);
    }

    private string Text(OldSetting setting) =>
        setting.PlayStationAbout.Length > 0 && (_data.Has & OldSettingsHas.PlayStation) != 0 ? setting.PlayStationAbout : setting.About;

    private static Box Center(Box row, float width) => row with { X = row.X + (row.W - width) / 2, W = width };

    /// <summary>One of the rows of a page, no higher than on the old one.</summary>
    private static Box Slot(Box grid, int row, int rows)
    {
        var pitch = (grid.H + 18) / rows;
        var height = Math.Min(CellHeight, pitch - 18);
        return new(grid.X, grid.Y + row * pitch + (pitch - 18 - height) / 2, grid.W, height);
    }

    /// <summary>Puts settings next to and below each other, page by page.</summary>
    private static List<List<(OldSetting Setting, Box Box)>> Flow(IReadOnlyList<OldSetting> settings, Box grid, int columns, int rows)
    {
        const int parts = 6;
        var pages = new List<List<(OldSetting Setting, Box Box)>> { new() };
        var (row, used) = (0, 0);
        var part = (grid.W + Gap) / parts;
        OldSetting? last = null;
        foreach (var setting in settings)
        {
            var width = setting.Width > 0 ? setting.Width : parts / columns;
            // Numbers have rows to themselves, above the rest.
            var apart = last is not null && used > 0 && (last.Kind == OldSettingsKind.Number) != (setting.Kind == OldSettingsKind.Number);
            if (used + width > parts || apart) (row, used) = (row + 1, 0);
            if (row == rows) { pages.Add(new()); row = 0; }
            pages[^1].Add((setting, Slot(grid, row, rows) with { X = grid.X + used * part, W = width * part - Gap }));
            used += width;
            last = setting;
        }
        return pages;
    }

    /// <summary>The row below a page: back, where one is, on. Returns
    /// the page, from 0.</summary>
    private int Pager(Box at, string id, int pages)
    {
        var row = at.Foot(PagerHeight);
        var page = Math.Clamp(_page.GetValueOrDefault(id), 0, pages - 1);
        if (pages > 1)
        {
            B.Key("page back", row.Left(PagerArrow), "", () => _page[id] = page - 1, OldPaint.Go, icon: OldIcons.Left, usable: page > 0);
            B.Key("page on", row.End(PagerArrow), "", () => _page[id] = page + 1, OldPaint.Go, icon: OldIcons.Right, usable: page < pages - 1);
            B.Word("page", Center(row, 240), $"{page + 1} of {pages}", 32, Middle_);
        }
        return page;
    }

    // ── One setting ──

    private void Cell(Box at, OldSetting setting)
    {
        if (setting.Beside is { } beside && beside.When(_data))
        {
            var width = setting.Kind == OldSettingsKind.Stops ? 180 : (at.W - Gap) / 2;
            Cell(at.End(width), beside);
            at = at.LeftOf(width);
        }
        var known = setting.Key == OldSettingsKey.None || !float.IsNaN(_data.Get(setting.Key));
        var locked = known ? setting.Locked(_data) : "Loading…";
        switch (setting.Kind)
        {
            case OldSettingsKind.Switch:
                Tick(setting.Id, at, setting.Name, locked, known && setting.Key != OldSettingsKey.None && _data.Get(setting.Key) > 0.5f, locked.Length == 0, on =>
                {
                    if (on && setting.Ask.Length > 0) Confirm(setting.Ask, "Turn on", () => _data.Set(setting.Key, 1, Say));
                    else _data.Set(setting.Key, on ? 1 : 0, Say);
                });
                break;
            case OldSettingsKind.Stops: StopsCell(at, setting, locked); break;
            case OldSettingsKind.Level: LevelCell(at, setting, locked); break;
            case OldSettingsKind.Number: NumberCell(at, setting); break;
            case OldSettingsKind.Link: B.Key(setting.Id, at, setting.Name, () => Enter(setting.View), OldPaint.Go, detail: setting.Detail(_data)); break;
            case OldSettingsKind.Act: B.Key(setting.Id, at, setting.Name, () => _data.Do(setting.Act, Say), Stays(setting.Act) ? OldPaint.Tool : OldPaint.Go, detail: setting.Detail(_data)); break;
            case OldSettingsKind.Text: B.Word(setting.Id, at, setting.Name, 30, wrap: true, shrink: 24); break;
        }
    }

    /// <summary>Whether it's done right here, or opens something.</summary>
    private static bool Stays(OldSettingsAct act) => act is OldSettingsAct.RecalibrateRoom or OldSettingsAct.RecalibrateArFloor or OldSettingsAct.RestorePurchases;

    /// <summary>A name, and a big box to tick next to it.</summary>
    private void Tick(string id, Box at, string name, string why, bool on, bool usable, Action<bool> set)
    {
        var size = Math.Min(100, at.H);
        var words = at.LeftOf(size, 18);
        B.Word(id + " name", why.Length > 0 ? words.Top(at.H * 0.52f) : words, name, 32, OldWatchUi.Align.Right, wrap: true, shrink: 24);
        if (why.Length > 0) B.Word(id + " why", words.Foot(at.H * 0.46f), why, 23, OldWatchUi.Align.Right, wrap: true, shrink: 20, color: OldPaint.Heading);
        B.Key(id, at.End(size) with { Y = at.Y + (at.H - size) / 2, H = size }, "", () => set(!on), on ? OldPaint.Main : OldPaint.Tool, icon: on ? OldIcons.Check : Unticked, usable: usable);
    }

    private static object Unticked => OldIcons.Draw("settings unticked", (x, y) => OldIcons.Less(OldIcons.Rect(x, y, .1, .1, .9, .9, .12), OldIcons.Rect(x, y, .2, .2, .8, .8, .06)));

    private string[] NamesOf(OldSetting setting) => setting.Key == OldSettingsKey.Graphics ? _data.GraphicsNames.ToArray() : setting.Names;

    /// <summary>Which of its names a setting is at.</summary>
    private int At(OldSetting setting)
    {
        var value = setting.Key == OldSettingsKey.None ? 0 : Value(setting.Key);
        if (float.IsNaN(value)) return 0;
        var count = NamesOf(setting).Length;
        if (setting.Values is not { } values) return Math.Clamp((int)MathF.Round(value), 0, count - 1);
        var nearest = 0;
        for (var i = 1; i < values.Length; i++)
            if (Math.Abs(values[i] - value) < Math.Abs(values[nearest] - value)) nearest = i;
        return nearest;
    }

    private void StopsCell(Box at, OldSetting setting, string locked)
    {
        var names = NamesOf(setting);
        var now = At(setting);
        var inset = at.W > 500 ? names.Length > 3 ? 40 : 90 : names.Length > 3 || at.W < 340 ? 0 : 30;
        var slider = SliderIn(at, inset);
        Name(at, setting.Id, locked.Length > 0 ? $"{setting.Name.TrimEnd(':')}: {names[now]}" : setting.Name);
        var track = slider.W - Knob;
        for (var i = 0; i < names.Length; i++)
            B.Panel($"{setting.Id} stop {i}", new(slider.X + track * i / (names.Length - 1) + Knob / 2 - 5, slider.Y, 10, slider.H), OldPaint.White, 0.35f);
        B.Slider(setting.Id + " slider", slider, (float)now / (names.Length - 1), to =>
        {
            var next = (int)MathF.Round(to * (names.Length - 1));
            if (next != At(setting)) Drag(setting.Key, setting.Values?[next] ?? next);
        }, locked.Length == 0, LetGo);
        if (Why(at, setting.Id, locked)) return;
        var step = track / (names.Length - 1);
        var width = Math.Min(step - (names.Length > 4 ? 0 : 4), 2 * inset + Knob);
        for (var i = 0; i < names.Length; i++)
            B.Word($"{setting.Id} label {i}", new(slider.X + Knob / 2 + step * i - width / 2, slider.Bottom + 6, width, at.Bottom - slider.Bottom - 6), names[i], 26, OldWatchUi.Align.Top,
                wrap: names[i].Contains(' ') && width < 160, shrink: 20, color: i == now ? OldPaint.Heading : OldPaint.White);
    }

    private void LevelCell(Box at, OldSetting setting, string locked)
    {
        var value = Value(setting.Key);
        if (float.IsNaN(value)) value = 0;
        void Put(float to)
        {
            to = MathF.Round(to * 100) / 100;
            // The mod saves this one by itself later on, so one hears it at once.
            if (setting.Key == OldSettingsKey.Videos) _data.Set(setting.Key, to, Say);
            else Drag(setting.Key, to);
        }
        var inset = at.W > 500 ? 90 : AsItWas ? 60 : 30;
        var slider = SliderIn(at, inset);
        Name(at, setting.Id, AsItWas ? setting.Name : $"{setting.Name}: {MathF.Round(value * 100).ToString("0", CultureInfo.InvariantCulture)}");
        B.Slider(setting.Id + " slider", slider, value, Put, locked.Length == 0, LetGo);
        if (Why(at, setting.Id, locked) || setting.Names.Length < 2) return;
        var width = 2 * inset + Knob;
        for (var i = 0; i < 2; i++)
            B.Word($"{setting.Id} label {i}", new(slider.X + Knob / 2 + (slider.W - Knob) * i - width / 2, slider.Bottom + 6, width, at.Bottom - slider.Bottom - 6), setting.Names[i], 26, OldWatchUi.Align.Top, shrink: 20);
    }

    /// <summary>Less and more, as on the old page, and a slider between them:
    /// it goes to 100 now, too far for a press at a time.</summary>
    private void NumberCell(Box at, OldSetting setting)
    {
        const float least = 1, most = 100;
        var value = Value(setting.Key);
        var known = !float.IsNaN(value);
        if (!known) value = least;
        float Whole(float to) => Math.Clamp(MathF.Round(to), least, most);
        void Put(float to) => _data.Set(setting.Key, Whole(to), Say);
        var says = known ? value.ToString("0", CultureInfo.InvariantCulture) : "…";
        Name(at, setting.Id, AsItWas ? setting.Name : $"{setting.Name}: {says}");
        var row = Center(at.Below(Heading, 12), Math.Min(at.W, 470));
        row = row.Top(Math.Min(row.H, 80));
        B.Key(setting.Id + " less", row.Left(80), "", () => Put(value - 1), icon: OldIcons.Minus, usable: known && value > least);
        B.Key(setting.Id + " more", row.End(80), "", () => Put(value + 1), icon: OldIcons.Plus, usable: known && value < most);
        var between = row.RightOf(80, 26).LeftOf(80, 20);
        if (AsItWas) B.Word(setting.Id + " value", between, says, 40, Middle_);
        else B.Slider(setting.Id + " slider", between.Inset(0, 8), (value - least) / (most - least), to => Drag(setting.Key, Whole(least + to * (most - least))), known, LetGo);
    }

    private void Name(Box at, string id, string text) => B.Word(id + " name", at.Top(Heading), text, 32, Middle_, shrink: 22);

    private static Box SliderIn(Box at, float inset)
    {
        var height = Math.Clamp(at.H - Heading - 52, 50, 62);
        return new(at.X + inset, at.Y + Heading + 4, at.W - 2 * inset, height);
    }

    private bool Why(Box at, string id, string locked)
    {
        if (locked.Length == 0) return false;
        var slider = SliderIn(at, 0);
        B.Word(id + " why", new(at.X, slider.Bottom + 2, at.W, at.Bottom - slider.Bottom - 2), locked, 22, OldWatchUi.Align.Top, wrap: true, shrink: 20, color: OldPaint.Heading);
        return true;
    }
}
