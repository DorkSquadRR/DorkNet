// The Shapes page the old Maker Pen palette lost,
// put together from parts of the pages it still has. Laid out like it was in 2022:
// shapes on the left, materials and colors on the right.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;

namespace DorkNet.ClientMod;

internal static class OldPenShapes
{
    private const string PageName = "ShapesAndColorsSubscreen";
    private const string Shapes = "Shapes", Materials = "Materials", Colors = "Colors"; // the game's own names for them
    private const int PerPage = 15, Center = 514;

    // What came first in 2022; anything newer follows.
    private static readonly string[] Order =
        { "Tube", "Ribbon", "Cube", "Sphere", "Cylinder", "Wedge", "Pyramid", "Hemisphere", "Cone", "Pipe", "Donut", "HalfPipe", "Diamond" };

    // Shapes the palette has no picture for; the game does have their meshes.
    private static readonly string[] Missing = { "Hemisphere", "Cone", "Pipe", "Donut", "HalfPipe", "Diamond" };
    private static readonly Dictionary<string, object> Meshes = new();

    private sealed class Group
    {
        public object Node = null!, Grid = null!, Buttons = null!;
        public object? Tab;
        public bool Filled, Held;
        public int Page = -1;
        public float Picture;
        public List<(object Item, string Name)>? Items;
    }

    // What is left to do for the page. All at once stops the game for a moment.
    private static readonly Queue<(string Name, Action Do)> Work = new();
    private static object? _making;
    private static IntPtr _failed;

    private static readonly Dictionary<string, Group> Groups = new();
    private static WatchUi? _ui;
    private static object? _page;
    private static IntPtr _main;
    private static object? _marks;
    private static int _letters;
    private static string _layout = "";
    private static Dictionary<string, float> _sizes = new();

    internal static WatchUi Ui()
    {
        if (_ui is not null) return _ui;
        var ui = new WatchUi(Mod.ResolveType);
        if (ui.Missing.Count > 0) throw new MissingMemberException(string.Join(", ", ui.Missing));
        return _ui = ui;
    }

    public static bool Alive(object? o) => Ui().Alive(o);

    /// <summary>Whether this tab is ours; the palette's own list doesn't have it.</summary>
    public static bool Is(object tab) => _page is not null && Alive(_page) && Game.Pointer(OldPen.Get(tab, "gameObject")!) == Game.Pointer(Ui().Go(_page));

    public static void HideUnless(object shown)
    {
        if (_page is not null && Alive(_page) && !Is(shown)) Ui().Show(_page, false);
    }

    /// <summary>Opens the page, making it first if this palette has none yet.</summary>
    public static void Open(object main, object tabs)
    {
        var ui = Ui();
        if (!Ready(main))
        {
            if (Work.Count == 0 || _main != Game.Pointer(main)) Plan(ui, main);
            Mod.Log.Msg($"[old-pen] clicked before the page was done, {Work.Count} steps to go");
            while (Work.Count > 0) Step(ui);
        }
        var tab = ui.Part(_page!, Type("Subscreen")) ?? throw new MissingMemberException("the page has no Subscreen");
        OldPen.Method(tabs, "ShowSubscreen").Invoke(tabs, new[] { tab });
        Fill(ui, main, Shapes);
        Choose(ui, main, Groups[Colors].Tab is not null && Groups[Colors].Filled && IsOn(ui, Groups[Colors]) ? Colors : Materials);
    }

    public static bool Ready(object main) => _page is not null && Ui().Alive(_page) && _main == Game.Pointer(main);

    /// <summary>Whether there is nothing left to make, or no way to.</summary>
    public static bool Done(object main) => Ready(main) || _failed == Game.Pointer(main);

    /// <summary>One step of making the page, each frame from when the palette opens.</summary>
    public static void Prepare(object main)
    {
        if (Ready(main) || _failed == Game.Pointer(main)) return;
        var ui = Ui();
        try
        {
            if (Work.Count == 0 || _main != Game.Pointer(main)) Plan(ui, main);
            else Step(ui);
        }
        catch (Exception ex)
        {
            _failed = Game.Pointer(main); // clicking Shapes tries once more
            Mod.Log.Warning($"[old-pen] can't make the Shapes page: {(ex.InnerException ?? ex).Message}");
        }
    }

    private static void Step(WatchUi ui)
    {
        var (name, act) = Work.Dequeue();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try { act(); }
        catch
        {
            Work.Clear();
            if (ui.Alive(_making)) ui.Remove(_making!);
            _making = null;
            throw;
        }
        if (watch.ElapsedMilliseconds >= 10) Mod.Log.Msg($"[old-pen]   {name}: {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>Each frame while the page is the one on show.</summary>
    public static void Tick(object main)
    {
        var ui = Ui();
        foreach (var (name, group) in Groups)
        {
            if (group.Tab is not null)
            {
                var held = OldPen.Get(group.Tab, "ButtonPressed") is true;
                if (held && !group.Held) Choose(ui, main, name);
                group.Held = held;
            }
            // The game sets each button's text up anew when it turns the page.
            if (!group.Filled || !IsOn(ui, group)) continue;
            var page = OldPen.Get(group.Grid, "CurrentPage") as int? ?? 0;
            if (page == group.Page) continue;
            group.Page = page;
            Style(ui, group);
        }
    }

    /// <summary>Reads the sizes again, and forgets the page if they changed.</summary>
    public static void Reload()
    {
        var file = Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "old-pen-layout.txt");
        var text = File.Exists(file) ? File.ReadAllText(file) : "";
        if (text == _layout) return;
        _layout = text;
        _sizes = text.Split('\n').Select(l => l.Split('#')[0].Split('=')).Where(p => p.Length == 2)
            .ToDictionary(p => p[0].Trim(), p => float.Parse(p[1].Trim(), System.Globalization.CultureInfo.InvariantCulture));
        if (_page is not null && Alive(_page)) Ui().Remove(_page);
        _page = null;
        Work.Clear();
        if (Alive(_making)) Ui().Remove(_making!);
        _making = null;
        _failed = IntPtr.Zero;
        OldPenSettings.Forget();
        Mod.Log.Msg($"[old-pen] layout file read: {_sizes.Count} sizes");
    }

    internal static float Size(string name, float normal) => _sizes.TryGetValue(name, out var s) ? s : normal;

    // ── Making it ─────────────────────────────────────────────────────────

    private static void Plan(WatchUi ui, object main)
    {
        Work.Clear();
        Groups.Clear();
        if (ui.Alive(_making)) ui.Remove(_making!);
        _making = _page = null;
        _main = Game.Pointer(main);
        object body = null!, tools = null!, search = null!, page = null!, left = null!, right = null!;
        void Do(string name, Action act) => Work.Enqueue((name, act));

        foreach (var type in new[] { "Subscreen", "GDAPHDMPDPO", "AGUI.StackedUI.RadioButton3D", "UnityEngine.UI.GridLayoutGroup", "UnityEngine.UI.HorizontalLayoutGroup",
                     "RecRoom.AGUI.ToolUIs.PaletteSearch.MakerPenPaletteSearchPagedGrid", "TMPro.TMP_Text", "UnityEngine.Vector2", "UnityEngine.Vector3", "Il2CppSystem.Collections.Generic.List`1" })
            Do("type " + type, () => Type(type));
        Do("finding the parts", () =>
        {
            body = ui.Find(OldPen.Get(main, "transform")!, "Body");
            tools = ui.Find(body, "SpawnableToolsSubscreen");
            search = ui.Find(body, "SearchSubscreen/SearchWithFilters/Search");
        });
        // The Gadgets page without its contents: a tab the palette can switch to.
        Do("page", () =>
        {
            _making = page = ui.Copy(tools, body, PageName, null, "HorizontalLayoutGroup");
            Empty(ui, page);
            ui.Fill(page);
        });
        Do("left panel", () =>
        {
            left = Panel(ui, tools, page, "ShapesGroup", 20, Size("left.width", 755));
            var title = ui.Copy(ui.Find(tools, "FilterContainer/FiltersText"), left, "ShapesText");
            ui.Text(title, "Shapes");
            ui.Place(title, new(0, 1), new(1, 1), new(0.5f, 1), new(0, -Size("title.top", 15)), new(-60, 48));
            ui.Show(title, true);
        });
        Do("shapes grid", () => Groups[Shapes] = Grid(ui, search, left, Shapes, Size("shapes.top", 75), (int)Size("shapes.columns", 5),
            new(Size("shapes.width", 125), Size("shapes.height", 155)), new(Size("shapes.gapx", 10), Size("shapes.gapy", 15)), Size("shapes.picture", 1.1f), Size("shapes.margin", 45)));
        Do("right panel", () => right = Panel(ui, tools, page, "MaterialsColorsGroup", 40 + Size("left.width", 755), Size("right.width", 465)));
        var at = 30f;
        foreach (var name in new[] { Materials, Colors })
        {
            var x = at;
            at += 210;
            Do(name + " grid", () => Groups[name] = Grid(ui, search, right, name, Size("colors.top", 90), (int)Size("colors.columns", 3),
                new(Size("colors.width", 122), Size("colors.height", 86)), new(Size("colors.gapx", 9), Size("colors.gapy", 14)), Size("colors.picture", 0.56f), Size("colors.margin", 40)));
            Do(name + " button", () =>
            {
                var button = TabButton(ui, search, right, name, x, -20, 195, 55, 28);
                Groups[name].Tab = ui.Part(button, Type("AGUI.StackedUI.RadioButton3D")) ?? throw new MissingMemberException("RadioButton3D");
            });
        }
        Do("Search's list", () => MakeList(main));
        foreach (var name in new[] { Shapes, Materials, Colors }) Do("reading " + name, () => Groups[name].Items = Items(main, name));
        foreach (var name in new[] { Shapes, Materials, Colors }) Do("styling " + name, () => Style(ui, Groups[name]));
        object meshes = null!;
        Do("all meshes", () =>
        {
            if (Meshes.Count == Missing.Length && Meshes.Values.All(ui.Alive)) return;
            Meshes.Clear();
            var find = Type("UnityEngine.Resources").GetMethods().First(m => m.Name == "FindObjectsOfTypeAll" && !m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
            meshes = find.Invoke(null, new[] { Game.TypeOf(Type("UnityEngine.Mesh")) })!;
        });
        const int parts = 10;
        for (var part = 0; part < parts; part++)
        {
            var first = part;
            Do("meshes " + part, () =>
            {
                for (int i = first, all = meshes is null ? 0 : Game.Count(meshes); i < all && Meshes.Count < Missing.Length; i += parts)
                    if (Game.Item(meshes!, i) is { } mesh && ui.Name(mesh) is var n && n.StartsWith("ExtrusionShape_", StringComparison.Ordinal) && Missing.Contains(n[15..]))
                        Meshes[n[15..]] = Game.As(mesh, Type("UnityEngine.Mesh"));
            });
        }
        Do("marks", () => Marks(Groups.Values.SelectMany(g => g.Items!)));
        Do("showing the parts", () =>
        {
            ui.Show(left, true);
            ui.Show(right, true);
            ui.Show(Groups[Shapes].Node, true);
            (_page, _making) = (page, null);
            Mod.Log.Msg($"[old-pen] Shapes page made, pictures for {string.Join(", ", Meshes.Keys)}");
        });
    }

    // One of a few buttons of which one is chosen, like those of the Search page's filters.
    internal static object TabButton(WatchUi ui, object search, object panel, string name, float x, float y, float width, float height, float size)
    {
        var button = ui.Copy(ui.Children(ui.Find(search, "ButtonGrid")).First(), panel, name + "Button", null, "MakerPenPaletteSearchButton", "Tooltip");
        ui.Place(button, new(0, 1), new(0, 1), new(0, 1), new(x, y), new(width, height));
        var content = ui.Find(button, "2DPlane/Content");
        Off(ui, content);
        ui.Show(Child(ui, content, "Item Preview"), false);
        var text = Child(ui, content, "Text");
        ui.Fill(text, 10, 10, 5, 5);
        Label(ui, text, size);
        ui.Text(text, name);
        ui.Show(button, true);
        return button;
    }

    // The dark panel the Gadgets page has its filters on.
    internal static object Panel(WatchUi ui, object tools, object page, string name, float x, float width)
    {
        var panel = ui.Copy(ui.Find(tools, "FilterContainer"), page, name, null, "VerticalLayoutGroup", "CustomUIMask");
        Empty(ui, panel);
        ui.Place(panel, new(0, 0), new(0, 1), new(0, 0.5f), new(x, 0), new(width, -20));
        return panel;
    }

    // The Search page's results with their page buttons.
    private static Group Grid(WatchUi ui, object search, object panel, string name, float top, int columns, Vector2 cell, Vector2 gap, float picture, float margin)
    {
        var node = ui.Copy(search, panel, name);
        ui.Fill(node, margin, margin, top, 15);
        ui.Column(node, 5);
        var paged = ui.Find(node, "PagedGrid");
        var paging = ui.Find(node, "PagingControls");
        ui.Wants(paged, stretchX: 1, stretchY: 1);
        ui.Wants(paging, height: 100, stretchX: 1);
        ui.Pad(paging, 0, 0, 0, 0);
        var buttons = ui.Find(paged, "ButtonGrid");
        var layout = ui.Part(buttons, Type("UnityEngine.UI.GridLayoutGroup")) ?? throw new MissingMemberException("GridLayoutGroup");
        Set(layout, "cellSize", V2(cell));
        Set(layout, "spacing", V2(gap));
        Set(layout, "constraintCount", columns);
        // Search may have been used already: no pictures of what it found.
        foreach (var button in ui.Children(buttons))
            foreach (var shown in ui.Children(Preview(ui, button))) ui.Show(shown, false);
        return new Group
        {
            Node = node, Buttons = buttons, Picture = picture,
            Grid = ui.Part(paged, Type("RecRoom.AGUI.ToolUIs.PaletteSearch.MakerPenPaletteSearchPagedGrid")) ?? throw new MissingMemberException("MakerPenPaletteSearchPagedGrid"),
        };
    }

    // A picture with its name below, not beside.
    private static void Style(WatchUi ui, Group group)
    {
        var at = Math.Max(group.Page, 0) * PerPage;
        foreach (var button in ui.Children(group.Buttons))
        {
            if (group.Filled && group == Groups[Shapes]) Picture(ui, button, at < group.Items!.Count ? group.Items[at].Name.Replace(" ", "") : "");
            at++;
            var content = ui.Find(button, "2DPlane/Content");
            Off(ui, content);
            var preview = Child(ui, content, "Item Preview");
            ui.Place(preview, new(0.5f, 1), new(0.5f, 1), new(0.5f, 1), new(0, -4), new(92, 100));
            Set(preview, "localScale", Activator.CreateInstance(Type("UnityEngine.Vector3"), group.Picture, group.Picture, group.Picture)!);
            var text = Child(ui, content, "Text");
            ui.Place(text, new(0, 0), new(1, 0), new(0.5f, 0), new(0, 4), new(-10, group.Picture > 1 ? 34 : 24));
            Label(ui, text, group.Picture > 1 ? 24 : 18);
        }
    }

    // The picture of a box with another shape's mesh.
    private static void Picture(WatchUi ui, object button, string shape)
    {
        const string name = "[DorkNet Preview]", box = "[BoxSubExtrusion]";
        var preview = Preview(ui, button);
        var ours = ui.TryFind(preview, name);
        if (!Meshes.TryGetValue(shape, out var mesh)) { if (ours is not null) ui.Show(ours, false); return; }
        if (ui.TryFind(preview, box) is not { } from) return;
        if (ours is null)
        {
            ours = ui.Duplicate(from, ui.Parent(from));
            ui.Rename(ours, name);
        }
        Set(ui.Part(ours, Type("UnityEngine.MeshFilter"))!, "sharedMesh", mesh);
        if (OldPen.Get(ui.Part(from, Type("UnityEngine.Renderer")), "sharedMaterial") is { } material) Set(ui.Part(ours, Type("UnityEngine.Renderer"))!, "sharedMaterial", material);
        ui.Show(ours, true);
    }

    // ── Filling it ────────────────────────────────────────────────────────

    private static bool IsOn(WatchUi ui, Group group) => OldPen.Get(ui.Go(group.Node), "activeSelf") is true;

    private static void Choose(WatchUi ui, object main, string name)
    {
        foreach (var other in new[] { Materials, Colors })
        {
            ui.Show(Groups[other].Node, other == name);
            Set(Groups[other].Tab!, "IsCurrent", other == name);
        }
        Fill(ui, main, name);
        Restyle();
    }

    /// <summary>The game sets up the texts of its grids anew each time they show.</summary>
    public static void Restyle() { foreach (var group in Groups.Values) group.Page = -1; }

    /// <summary>The page, with its materials or its colors.</summary>
    public static void Open(object main, bool colors)
    {
        OldPen.Call(main, "Button_ShapesAndColors"); // opens it, by the patch
        if (Ready(main)) Choose(Ui(), main, colors ? Colors : Materials);
    }

    // Only once it shows: the grid sets itself up when it first does.
    private static void Fill(WatchUi ui, object main, string name)
    {
        var group = Groups[name];
        if (group.Filled) { OldPen.Call(group.Grid, "PNMPMKKOEOP"); return; } // marks what is selected now
        var items = group.Items!;
        Mod.Log.Msg($"[old-pen] {name}: {items.Count}: {string.Join(", ", items.Take(20).Select(i => i.Name))}");
        if (items.Count == 0) throw new InvalidOperationException($"the game lists no {name}");

        OldPen.Method(group.Grid, "SetShapePreviewMaterial").Invoke(group.Grid, new[] { OldPen.Get(main, "UIShapeMaterialInstance") });
        var set = OldPen.Method(group.Grid, "Set");
        var ps = set.GetParameters();
        var list = ListOf(ps[0].ParameterType, items.Select(i => i.Item));
        set.Invoke(group.Grid, new[] { list, Game.As(_marks!, ps[1].ParameterType) });
        group.Filled = true;
        group.Page = OldPen.Get(group.Grid, "CurrentPage") as int? ?? 0;
        Style(ui, group);
        var pages = OldPen.Get(group.Grid, "TotalPages");
        Mod.Log.Msg($"[old-pen] {name}: {pages} pages of {OldPen.Get(group.Grid, "PageSize")} (made for {PerPage}), {_letters} letters");
    }

    // Which letters to mark as found: none. The game counts them through all
    // names of its list, so an item late in it looks far along.
    private static void Marks(IEnumerable<(object Item, string Name)> items)
    {
        var letters = items.Max(i => (int)OldPen.Method(i.Item, "BPHCDKCAOKL").Invoke(i.Item, null)! + i.Name.Length) + 1;
        if (letters <= _letters) return;
        var type = Type("Il2CppSystem.Collections.Generic.List`1").MakeGenericType(typeof(bool));
        var list = Activator.CreateInstance(type)!;
        var add = (Action<bool>)type.GetMethod("Add")!.CreateDelegate(typeof(Action<bool>), list);
        for (var i = 0; i < letters; i++) add(false);
        (_marks, _letters) = (list, letters);
    }

    private static object MakeList(object main)
    {
        var screen = OldPen.Get(main, "searchSubscreen") ?? throw new MissingMemberException("searchSubscreen");
        if (OldPen.Get(screen, "GIGBCNOMMID") is null)
        {
            // Not made until Search is opened, or before your inventions are in;
            // the game makes it again when those come.
            if (OldPen.Get(screen, "AEHFOEIBMEA") is null)
            {
                var pending = OldPen.Method(screen, "set_AEHFOEIBMEA");
                pending.Invoke(screen, new[] { ListOf(pending.GetParameters()[0].ParameterType, Array.Empty<object>()) });
            }
            OldPen.Call(screen, "KFIOAJHDIIM");
            Mod.Log.Msg("[old-pen] made the list Search looks in");
        }
        return screen;
    }

    // What the Search page can find. Each one knows its picture, whether it is
    // selected, and how to select itself.
    private static List<(object Item, string Name)> Items(object main, string name)
    {
        var screen = MakeList(main);
        var index = OldPen.Get(screen, "GIGBCNOMMID") ?? throw new InvalidOperationException("the game made no list");
        var all = OldPen.Get(index, "COFKFNBJGGD") ?? throw new InvalidOperationException("the game's list is empty");
        var type = Type("GDAPHDMPDPO");
        var found = new List<(object Item, string Name)>();
        foreach (var pointer in Elements(Game.Pointer(all)))
        {
            var item = Activator.CreateInstance(type, pointer)!;
            var filters = type.GetMethod("MEAGJKBLNNI")!.Invoke(item, null);
            if (filters is null || !Elements(Game.Pointer(filters)).Any(f => Elements(f).Take(1).Any(s => IL2CPP.Il2CppStringToManaged(s) == name))) continue;
            found.Add((item, type.GetMethod("ALBDLAJDLHM")!.Invoke(item, null) as string ?? ""));
        }
        if (name != Shapes) return found;
        int Place(string n) { var i = Array.IndexOf(Order, n.Replace(" ", "")); return i < 0 ? Order.Length : i; }
        return found.OrderBy(i => Place(i.Name)).ToList();
    }

    // The game hands out arrays and lists as "something to read"; which one is
    // only known by looking.
    internal static IEnumerable<IntPtr> Elements(IntPtr from)
    {
        var kind = Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(IL2CPP.il2cpp_object_get_class(from))) ?? "";
        int count;
        if (kind == "List`1")
        {
            count = Marshal.ReadInt32(from, 0x18);
            from = Marshal.ReadIntPtr(from, 0x10);
        }
        else if (kind.EndsWith("[]", StringComparison.Ordinal)) count = (int)IL2CPP.il2cpp_array_length(from);
        else throw new InvalidOperationException($"can't read a {kind}");
        for (var i = 0; i < count; i++)
            if (Marshal.ReadIntPtr(from, 0x20 + i * IntPtr.Size) is var item && item != IntPtr.Zero) yield return item;
    }

    private static object ListOf(Type wanted, IEnumerable<object> items)
    {
        var type = Type("Il2CppSystem.Collections.Generic.List`1").MakeGenericType(wanted.GetGenericArguments()[0]);
        var list = Activator.CreateInstance(type)!;
        var add = type.GetMethod("Add")!;
        foreach (var item in items) add.Invoke(list, new[] { item });
        return Game.As(list, wanted);
    }

    // ── Small things ──────────────────────────────────────────────────────

    /// <summary>The Search page's Back button has a picture this version of the game lost: a white box.</summary>
    public static void FixSearchBack(object main)
    {
        var ui = Ui();
        var face = ui.TryFind(OldPen.Get(main, "transform")!, "Body/SearchSubscreen/BackButton/BG");
        if (face is null) { Mod.Log.Msg("[old-pen] Search has no Back button"); return; }
        var text = Child(ui, face, "Text");
        ui.Show(Child(ui, face, "Icon"), false);
        ui.Text(text, "Back");
        ui.Show(text, true);
    }

    internal static Type Type(string name) => Mod.ResolveType(name) ?? throw new TypeLoadException(name);
    internal static object V2(Vector2 v) => Activator.CreateInstance(Type("UnityEngine.Vector2"), v.X, v.Y)!;

    internal static void Set(object on, string name, object value)
    {
        var set = OldPen.Method(on, "set_" + name);
        var type = set.GetParameters()[0].ParameterType;
        set.Invoke(on, new[] { type.IsEnum ? Enum.ToObject(type, value) : value });
    }

    internal static object Child(WatchUi ui, object node, string name) =>
        ui.Children(node).FirstOrDefault(c => ui.Name(c) == name) ?? throw new MissingMemberException($"'{name}' isn't in '{ui.Name(node)}'");

    private static object Preview(WatchUi ui, object button) => Child(ui, ui.Find(button, "2DPlane/Content"), "Item Preview");

    private static void Empty(WatchUi ui, object node)
    {
        foreach (var child in ui.Children(node).ToList()) { ui.Show(child, false); ui.Remove(child); }
    }

    internal static void Off(WatchUi ui, object content) =>
        Set(ui.Part(content, Type("UnityEngine.UI.HorizontalLayoutGroup")) ?? throw new MissingMemberException("HorizontalLayoutGroup"), "enabled", false);

    internal static void Label(WatchUi ui, object node, float size, int alignment = Center)
    {
        var text = ui.Part(node, Type("TMPro.TMP_Text")) ?? throw new MissingMemberException("TMP_Text");
        Set(text, "enableAutoSizing", true);
        Set(text, "fontSizeMin", 10f);
        Set(text, "fontSizeMax", size);
        Set(text, "alignment", alignment);
    }
}
