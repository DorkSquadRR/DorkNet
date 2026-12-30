// The Maker Pen's menus of 2022: F7 opens and closes the old palette, F6 swaps
// the small menu on the pen for the old one, both with the functions the game
// itself still has for them. Repairs what broke in them since the game stopped
// using them. Off with "OldMakerPen": false.
using System;
using System.Reflection;

namespace DorkNet.ClientMod;

internal static class OldPen
{
    private const int Gadgets = 3; // MakerPenPaletteMainScreen's tabs

    private static bool _ready, _off;
    private static object? _key, _smallKey;
    private static bool _small, _smallShown;
    private static long _smallLook;
    private static MethodInfo? _pressed, _pen;
    private static long _look;
    private static string? _last;

    public static void Tick()
    {
        if (_off) return;
        try
        {
            if (!_ready)
            {
                var keys = Mod.ResolveType("UnityEngine.KeyCode");
                var input = Mod.ResolveType("UnityEngine.Input");
                if (keys is null || input is null) return;
                _ready = true;
                _key = Enum.Parse(keys, "F7");
                _smallKey = Enum.Parse(keys, "F6");
                _pressed = input.GetMethod("GetKeyDown", new[] { keys });
                _pen = Mod.ResolveType("RRUI.Data.MakerPenHomeScreenModelController")?.GetMethod("ALLIJJAGDDC", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                Mod.Log.Msg($"[old-pen] {(_pressed is null || _pen is null ? $"can't work: key={_pressed is not null} pen={_pen is not null}" : "ready: hold a Maker Pen and press F7 for the palette, F6 for the small menu")}");
                _off = _pressed is null || _pen is null;
                return;
            }
            if (_pressed!.Invoke(null, new[] { _key }) is true) Toggle();
            if (_pressed.Invoke(null, new[] { _smallKey }) is true) ToggleSmall();
            if (_small) WatchSmall();
            if (_look != 0) Watch();
        }
        catch (Exception ex) { _look = 0; Say("failed", ex); }
    }

    private static object? Pen() => _pen!.Invoke(null, null);
    private static bool Open(object pen) => Get(Get(pen, "paletteMenu"), "IsMenuVisible") is true;

    private static void Toggle()
    {
        if (Pen() is not { } pen) { Mod.Log.Msg("[old-pen] no Maker Pen of yours found"); return; }
        var open = Open(pen);
        Mod.Log.Msg($"[old-pen] F7: the old palette is {(open ? "open, closing" : "closed, opening")}");
        Call(pen, open ? "AuthorityHidePaletteMenu" : "AuthorityShowPaletteMenu");
        if (open) { _last = null; _look = 0; } else Begin();
    }

    private static void Begin()
    {
        _last = null;
        OldPenShapes.Reload();
        _look = Environment.TickCount64 + 500;
    }

    // ── The small menu on the pen ─────────────────────────────────────────
    // The game still makes it for every pen. When the pen's menu opens, though,
    // it calls a function the pen left there, which shows the new menu; with no
    // such function it shows its own page, the old one. So F6 takes that away,
    // and gives it back.

    private static object? _smallPen, _shows;
    private static readonly System.Collections.Generic.List<object> TurnedOn = new();

    private static object? Projector(object? pen) => Get(Get(pen, "Tool"), "MenuProjector");
    private static bool On(object? node) => Get(Get(node, "gameObject"), "activeInHierarchy") is true;

    private static void ToggleSmall()
    {
        if (_small) { NewSmall(); return; }
        if (Pen() is not { } pen || Projector(pen) is null) { Mod.Log.Msg("[old-pen] F6: no Maker Pen of yours with a menu found"); return; }
        _small = true;
        OldSmall(pen, true);
    }

    private static void OldSmall(object pen, bool open)
    {
        var projector = Projector(pen)!;
        Mod.Log.Msg($"[old-pen] the old small menu for this pen; its page: {Name(Get(pen, "MainScreen"))}");
        if (Get(projector, "IsMenuVisible") is true) Call(projector, "CloseMenu"); // still as the new one
        Roots.Clear();
        foreach (var name in new[] { "animationRoot", "localMenuRoot" })
            if (Get(Get(projector, name), "gameObject") is { } root) Roots.Add((root, Get(root, "activeSelf") is true));
        Method(pen, "AuthorityHideTetheredMenus").Invoke(pen, new object[] { false, false });
        _smallPen = pen;
        _shows = Get(projector, "GFLKLAFNEEM");
        Method(projector, "SetCustomSetChildrenActiveBehaviour").Invoke(projector, new object?[] { null });
        if (_shows is null) Mod.Log.Msg("[old-pen] the pen had left no function there");
        if (open) Call(projector, "OpenMenu");
        _smallLook = open ? Environment.TickCount64 + 400 : 0;
    }

    private static void NewSmall()
    {
        _small = false;
        _smallLook = 0;
        if (OldPenShapes.Alive(_smallPen) && Projector(_smallPen) is { } projector)
        {
            if (Get(projector, "IsMenuVisible") is true) Call(projector, "CloseMenu");
            foreach (var go in TurnedOn) if (OldPenShapes.Alive(go)) Activate(go, false);
            if (_shows is not null) Method(projector, "SetCustomSetChildrenActiveBehaviour").Invoke(projector, new[] { _shows });
            // Closing the old menu turned these off, and the new one never turns them on.
            foreach (var (root, on) in Roots)
                Activate(root, on);
        }
        Roots.Clear();
        TurnedOn.Clear();
        foreach (var (node, size) in Shrunk) if (OldPenShapes.Alive(node)) Resize(node, size);
        Shrunk.Clear();
        if (OldPenShapes.Alive(_smallPen)) Call(_smallPen!, "AuthorityRestoreTetheredMenus");
        _smallPen = _shows = null;
        Mod.Log.Msg("[old-pen] F6: back to the new small menu");
    }

    // What the pen's menu hangs under, and whether that was on for the new menu.
    private static readonly System.Collections.Generic.List<(object Root, bool On)> Roots = new();
    private static void Activate(object go, bool on) => go.GetType().GetMethod("SetActive")!.Invoke(go, new object[] { on });

    // The new menu is no part of the pen: it is a screen of its own that appears whenever the
    // pen's menu is open. What is on it gets no size while the old menu takes its place.
    private static readonly System.Collections.Generic.List<(object Node, object Size)> Shrunk = new();

    private static void Resize(object node, object size) => node.GetType().GetProperty("localScale")!.SetValue(node, size);

    private static void ShrinkNew(object pen)
    {
        var model = Get(pen, "MakerPenMenuModel");
        var root = OldPenShapes.Alive(model) ? Get(model, "transform") : null;
        while (root is not null && !Name(root).Contains("RRUIRoot")) root = Get(root, "parent");
        if (root is null || Get(root, "childCount") is not int count) return; // not made yet
        for (var i = 0; i < count; i++)
        {
            var node = root.GetType().GetMethod("GetChild")!.Invoke(root, new object[] { i })!;
            var size = Get(node, "localScale")!;
            if (Get(size, "sqrMagnitude") is 0f) continue;
            if (!Shrunk.Exists(s => Game.Pointer(s.Node) == Game.Pointer(node)))
            {
                Shrunk.Add((node, size));
                Mod.Log.Msg($"[old-pen] the new small menu's {Name(root)}/{Name(node)} is hidden");
            }
            Resize(node, Activator.CreateInstance(size.GetType())!);
        }
    }

    private static void WatchSmall()
    {
        if (Pen() is not { } pen || Projector(pen) is not { } projector) return; // put away: once there is one again
        if (!OldPenShapes.Alive(_smallPen) || Game.Pointer(_smallPen!) != Game.Pointer(pen)) { TurnedOn.Clear(); OldSmall(pen, false); }
        ShrinkNew(pen);
        var visible = Get(projector, "IsMenuVisible") is true;
        if (visible != _smallShown)
        {
            _smallShown = visible;
            _smallLook = visible ? Environment.TickCount64 + 400 : 0;
            Mod.Log.Msg($"[old-pen] the small menu {(visible ? "opened" : "closed")}");
        }
        if (_smallLook != 0 && Environment.TickCount64 >= _smallLook)
        {
            _smallLook = 0;
            var page = Get(pen, "MainScreen");
            var menu = Get(Get(pen, "Tool"), "Menu");
            // What of it, from the page up to the menu, is still off?
            var off = new System.Collections.Generic.List<string>();
            if (page is not null && !On(page))
                for (var node = Get(page, "transform"); node is not null && menu is not null; node = Get(node, "parent"))
                {
                    var go = Get(node, "gameObject")!;
                    if (Get(go, "activeSelf") is not true) { off.Add(Name(go)); Activate(go, true); TurnedOn.Add(go); }
                    if (Game.Pointer(node) == Game.Pointer(Get(menu, "transform")!)) break;
                }
            Mod.Log.Msg($"[old-pen] the small menu now: menu on {On(menu)}, on the pen {Get(projector, "IsAttachedToTool")}, page on {On(page)}"
                + $"{(off.Count == 0 ? "" : ", after turning on " + string.Join(", ", off))}; at {(menu is null ? "-" : Get(Get(menu, "transform"), "position"))}, pen at {Get(Get(pen, "transform"), "position")}");
        }
        // Its own button opens the palette without F7.
        if (_look == 0 && Open(pen)) { Mod.Log.Msg("[old-pen] the palette was opened from the small menu"); Begin(); }
    }

    private static void Prepare(object main)
    {
        OldPenShapes.Prepare(main);
        if (OldPenShapes.Done(main)) OldPenSettings.Prepare(main);
    }

    /// <summary>After all scripts of a frame, before it is drawn.</summary>
    public static void Late()
    {
        if (_look == 0) return;
        try { Tidy(); }
        catch (Exception ex) { _look = 0; Say("tidying the tabs", ex); }
    }

    // While it is open: some tab must be chosen, and only that one on.
    private static void Watch()
    {
        var opening = Environment.TickCount64 < _look;
        if (Pen() is not { } pen || !Open(pen))
        {
            if (opening) return;
            _look = 0;
            Mod.Log.Msg("[old-pen] closed");
            return;
        }
        if (Get(pen, "PaletteMainScreen") is not { } main || Get(main, "subscreenControl") is not { } tabs)
        {
            if (opening) return;
            _look = 0;
            Mod.Log.Msg("[old-pen] open, but it has no main screen");
            return;
        }
        Prepare(main);
        var shown = Get(tabs, "ActiveSubscreen");
        if (!OldPenShapes.Alive(shown)) shown = null; // also our page, once taken away
        if (shown is null && _last is null)
        {
            if (Get(Get(main, "gameObject"), "activeInHierarchy") is not true) return;
            _last = "";
            Mod.Log.Msg("[old-pen] no tab chosen yet: Gadgets");
            ShowGadgets(main);
            return;
        }
        if (shown is null) return;
        var name = Name(shown);
        if (name != _last) Mod.Log.Msg($"[old-pen] tab: {name}");
        if (name != _last && name == "SearchSubscreen") OldPenShapes.FixSearchBack(main);
        if (name != _last && OldPenShapes.Is(shown)) OldPenShapes.Restyle();
        _last = name;
        if (name == "SettingsSubscreen") OldPenSettings.Tick(main);
        if (OldPenShapes.Is(shown)) OldPenShapes.Tick(main); else OldPenShapes.HideUnless(shown);
    }

    // Before the frame is drawn, so none of it is ever seen.
    private static void Tidy()
    {
        if (Pen() is not { } pen || Get(pen, "PaletteMainScreen") is not { } main || Get(main, "subscreenControl") is not { } tabs) return;
        var shown = Get(tabs, "ActiveSubscreen");
        if (!OldPenShapes.Alive(shown)) shown = null; // none chosen yet: then none shows
        // A tab for accounts that may use it turns itself on whenever the game
        // hears about the account, chosen or not.
        if (Get(tabs, "CCGAFGJPDJO") is not { } all) return;
        var count = Get(all, "Count") as int? ?? 0;
        for (var i = 0; i < count; i++)
        {
            if (Game.Item(all, i) is not { } tab || shown is not null && Game.Pointer(tab) == Game.Pointer(shown)) continue;
            if (Get(tab, "gameObject") is not { } go || Get(go, "activeSelf") is not true) continue;
            go.GetType().GetMethod("SetActive")!.Invoke(go, new object[] { false });
            Mod.Log.Msg($"[old-pen] {Name(tab)} had turned itself on: off again");
        }
    }

    /// <summary>
    /// Harmony prefix on SubscreenControl.ShowSubscreen. The old Shapes and Search
    /// buttons ask for a tab that is no longer there, which hides the open one and
    /// then crashes; Search has a second handler that opens the right one.
    /// </summary>
    public static bool OldPenShowSubscreen_Prefix(object? __0)
    {
        if (__0 is not null) return true;
        Mod.Log.Msg("[old-pen] a button asked for a tab that is gone: ignored");
        return false;
    }

    /// <summary>Harmony postfix on MakerPenPaletteMainScreen.Button_ShapesAndColors: its page is gone, so open ours, or else the new palette.</summary>
    public static void OldPenShapes_Postfix()
    {
        if (Pen() is not { } pen || Get(pen, "PaletteMainScreen") is not { } main) return;
        try { OldPenShapes.Open(main, Get(main, "subscreenControl")!); return; }
        catch (Exception ex) { Say("the Shapes page, opening the new palette instead", ex); Mod.Log.Warning((ex.InnerException ?? ex).StackTrace); }
        try
        {
            ShowGadgets(main); // not an empty page next time
            Call(pen, "AuthorityHidePaletteMenu");
            Method(pen, "ShowSearchFlow").Invoke(pen, new object[] { true });
        }
        catch (Exception ex) { Say("the new palette", ex); }
    }

    private static void ShowGadgets(object main)
    {
        var show = Method(main, "ShowTab");
        show.Invoke(main, new[] { Enum.ToObject(show.GetParameters()[0].ParameterType, Gadgets) });
    }

    public static MethodInfo Method(object on, string name) => on.GetType().GetMethod(name) ?? throw new MissingMethodException(on.GetType().Name, name);

    public static void Call(object on, string name) =>
        (on.GetType().GetMethod(name, Type.EmptyTypes) ?? throw new MissingMethodException(on.GetType().Name, name)).Invoke(on, null);

    // By its getter: the properties themselves have scrambled names.
    public static object? Get(object? on, string name) => on is null ? null :
        (on.GetType().GetMethod("get_" + name, Type.EmptyTypes) ?? throw new MissingMethodException(on.GetType().Name, "get_" + name)).Invoke(on, null);

    private static string Name(object? o) => o is null ? "none" : Get(o, "name") as string ?? o.GetType().Name;

    private static void Say(string what, Exception ex)
    {
        var cause = ex.InnerException ?? ex;
        Mod.Log.Warning($"[old-pen] {what}: {cause.GetType().Name}: {cause.Message}");
    }
}
