// The wardrobe on the old watch. The game had none there, only the mirror in
// the dorm; this one is made like its store: the player at the start of every
// page, as in a mirror, and what there is to wear next to it.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldWardrobeMenu : OldMenu
{
    private const float MirrorWide = 300, Between = 14, BarHeight = 100, TileGap = 20;
    private const string Loading = "Loading...";

    private readonly IOldWardrobeData _data;
    private readonly Dictionary<string, int> _turned = new();
    private OldWardrobeSort _sort;
    private bool _ownedOnly = true;
    private string _words = "", _picked = "", _pickedDye = "";
    private string _note = "";
    private float _noteUntil;
    /// <summary>Which hand the last page was about; the same things fit on both.</summary>
    private OldWardrobeSlot _hand = OldWardrobeSlot.BothHands;

    public OldWardrobeMenu(IOldWardrobeData data)
    {
        _data = data;
        data.Says = Problem;
    }

    /// <param name="arg">A page such as "hats" or "eyes", "search:words",
    /// "outfit:account id", "clothing:custom shirt", or "outfits" for the saved ones.</param>
    protected override string Start(string arg)
    {
        _turned.Clear();
        _slid = null;
        (_words, _picked, _pickedDye, _note) = ("", "", "", "");
        B.SetField("search", "");
        Go("home");
        var at = arg.IndexOf(':');
        var (what, id) = at < 0 ? (arg, "") : (arg[..at], arg[(at + 1)..].Trim());
        if (what == "outfits") OpenOutfits();
        else if (what == "search") { B.SetField("search", _words = id); Enter("search"); }
        else if (what == "outfit" && id.Length > 0) Enter(arg);
        else if (what == "clothing" && id.Length > 0 && _data.Me.SeesCreations)
        {
            Enter("custom");
            _data.WearCreation(id, Problem);
        }
        else if (OldWardrobePages.Find(arg) is { } page && Sees(page)) Enter(page.View);
        return View;
    }

    protected override void Closed() => _data.Close();

    private bool Sees(OldWardrobePage page) => page.Slot != OldWardrobeSlot.CustomShirt || _data.Me.SeesCreations;

    protected override void Draw(Box all)
    {
        if (_data.Problem is { } problem)
        {
            Title("Wardrobe");
            Failed(all, problem);
            return;
        }
        Mirror(all.Left(MirrorWide));
        var side = all.RightOf(MirrorWide);
        var (view, id) = View.IndexOf(':') is >= 0 and var at ? (View[..at], View[(at + 1)..]) : (View, "");
        switch (view)
        {
            case "home": Home(side); break;
            case "search": Search(side); break;
            case "sort": Sort(side); break;
            case "colors": ColorsOf(side, id); break;
            case "outfit": Theirs(side, id); break;
            case "adjust eyes": Adjust(side, "Adjust Eyes", EyeMoves); break;
            case "adjust mouth": Adjust(side, "Adjust Mouth", MouthMoves); break;
            case "adjust hat": AdjustHat(side, turning: false); break;
            case "turn hat": AdjustHat(side, turning: true); break;
            default: Choose(side, OldWardrobePages.Find(view)!); break;
        }
    }

    // ── The player, at the start of every page ──

    private OldWardrobeSteps Steps => View switch
    {
        "adjust eyes" => OldWardrobeSteps.Eyes,
        "adjust mouth" => OldWardrobeSteps.Mouth,
        "adjust hat" or "turn hat" => OldWardrobeSteps.Hat,
        _ => OldWardrobeSteps.Look,
    };

    private void Mirror(Box at)
    {
        const float key = 62, main = 84;
        var plate = at.Above(main + 2 * key, 3 * 18);
        B.Panel("mirror", plate);
        var figure = plate.Above(key, 24).Inset(10, 10);
        if (_data.Figure(B.Place("figure", figure)) is { } instead) B.Word("no figure", figure.Inset(10, 0), instead, 28, OldWatchUi.Align.Middle, wrap: true, shrink: 20);
        var turns = plate.Foot(key + 14).Top(key).Inset(14, 0);
        B.Key("turn left", turns.Part(0, 3, 22), "", () => _data.TurnFigure(-45), icon: OldIcons.Left);
        B.Key("zoom", turns.Part(1, 3, 22), "", () => _data.ZoomedIn = !_data.ZoomedIn, icon: _data.ZoomedIn ? OldWardrobeIcons.ZoomOut : OldWardrobeIcons.ZoomIn);
        B.Key("turn right", turns.Part(2, 3, 22), "", () => _data.TurnFigure(45), icon: OldIcons.Right);

        var steps = Steps;
        var row = at with { Y = plate.Bottom + 18, H = key };
        // Not there rather than grey: two grey buttons side by side can't be told apart in the game.
        if (_data.CanUndo(steps)) B.Key("undo", row.Part(0, 2, 22), "Undo", () => _data.Undo(steps), size: 28, icon: OldWardrobeIcons.Undo);
        if (_data.CanRedo(steps)) B.Key("redo", row.Part(1, 2, 22), "Redo", () => _data.Redo(steps), size: 28, icon: OldWardrobeIcons.Redo);
        row = row with { Y = row.Bottom + 18 };
        if (steps != OldWardrobeSteps.Look) B.Key("random", row, "Reset", () => _data.Reset(steps), size: 28, icon: OldIcons.Refresh);
        else
        {
            var what = OldWardrobePages.Find(View)?.Group switch { "hair" => OldWardrobeRandom.Hair, "beard" => OldWardrobeRandom.Beard, _ => OldWardrobeRandom.Outfit };
            B.Key("random", row, "Random " + what, () => _data.Random(what), size: 28, icon: OldWardrobeIcons.Dice);
        }
        Finish(at.Foot(main), steps);
    }

    /// <summary>The way out: done, or paying for what was tried on.</summary>
    private void Finish(Box at, OldWardrobeSteps steps)
    {
        if (steps != OldWardrobeSteps.Look) B.Key("done", at, "Done", Back, OldPaint.Main, 38);
        else if (_data.Me.Trying is not { Count: > 0 } trying) B.Key("done", at, "Done", _data.CloseWatch, OldPaint.Main, 38);
        else if (trying.Bundle.Length > 0) B.Key("done", at, "Go to Store", () => OldMenus.Open("store", "pack:" + trying.Bundle), OldPaint.Main, 34, "You're trying a bundle");
        else
        {
            var things = trying.Count == 1 ? "1 thing" : $"{trying.Count} things";
            B.Key("done", at, trying.Price > 0 ? $"Buy for {Number(trying.Price)} tokens" : "Check Out", () => OldMenus.Open("store", "worn"), OldPaint.Main, 30, trying.Was is { } was ? $"{things}, was {Number(was)}" : $"{things} you're trying");
        }
    }

    // ── The first page: what is worn where ──

    private void Home(Box at)
    {
        Title("Wardrobe");
        SearchRow(at.Top(TabHeight), () => Enter("search"));
        var links = at.Foot(76);
        B.Key("saved outfits", links.Left(290), "Saved Outfits", OpenOutfits, OldPaint.Go, 30, icon: OldWardrobeIcons.Hanger);
        var rest = links.RightOf(290, TileGap);
        B.Key("store", rest.Part(0, 3, TileGap), "Store", () => OldMenus.Open("store", ""), OldPaint.Go, 30, icon: OldIcons.Cart);
        B.Key("plus", rest.Part(1, 3, TileGap), "RR+", () => OldMenus.Open("store", "plus"), OldPaint.Go, 30, _data.Me.Plus ? "Member" : "Join");
        B.Key("tokens", rest.Part(2, 3, TileGap), _data.Me.Tokens is { } tokens ? Number(tokens) : "...", () => OldMenus.Open("store", "tokens"), OldPaint.Go, 30, "Get tokens");

        var grid = at.Below(TabHeight, 22).Above(76, 22);
        for (var row = 0; row < 3; row++)
        {
            var column = 0; // what one doesn't see leaves its place at the end of the row
            foreach (var (name, view) in OldWardrobePages.Home.Skip(6 * row).Take(6))
                if (OldWardrobePages.Find(view) is { } page && Sees(page)) Place(grid.Cell(6 * row + column++, 6, 3, TileGap), name, page);
        }
    }

    /// <summary>One place to wear something, and what's there now.</summary>
    private void Place(Box at, string name, OldWardrobePage page)
    {
        const float words = 36;
        var tile = at.Above(words, 12);
        void Open() => Enter(page.View);
        if (page.Dye is { } dye)
        {
            var list = _data.Colors(dye).Items;
            B.Key(name, tile, list is null ? "..." : list.Any(c => c.Worn) ? "" : "None", Open, list?.FirstOrDefault(c => c.Worn)?.Rgb ?? OldPaint.Go, 28);
        }
        else if (page.Shaped is { } shaped)
        {
            var list = _data.Shapes(shaped).Items;
            Shape(name, tile, shaped, list?.FirstOrDefault(s => s.Worn), list is null ? "..." : "Pick one", Open);
        }
        else if (page.Slot is { } slot)
        {
            var worn = _data.Worn(slot);
            Thing(name, tile, worn, worn?.Name ?? "None", Open);
        }
        else B.Key(name, tile, _data.Ears ? "Shown" : "Hidden", Open, OldPaint.Go, 28);
        B.Word(name + " name", at.Foot(words), name, 26, OldWatchUi.Align.Middle, shrink: 20);
    }

    /// <summary>A button with a thing to wear on it.</summary>
    /// <param name="name">For when there is no picture of it.</param>
    private void Thing(string id, Box at, OldWardrobeItem? item, string name, Action press)
    {
        var draws = item is { Picture: null } && _data.DrawsItems;
        B.Tile(id, at, item?.Picture, draws ? "" : name, press);
        if (draws) _data.DrawItem(B.PlaceOn(id, "item", Square(at)), item!.Id);
    }

    private void Shape(string id, Box at, OldWardrobeShaped shaped, OldWardrobeShape? shape, string name, Action press, bool on = false)
    {
        B.Tile(id, at, shape?.Picture, shape is { Drawn: true } ? "" : name, press, color: on ? OldPaint.Main : OldPaint.Go);
        if (shape is { Drawn: true }) _data.DrawShape(B.PlaceOn(id, "shape", Square(at)), shaped, shape.Id);
    }

    private static Box Square(Box at)
    {
        var side = Math.Min(at.W, at.H) - 12;
        return new(at.X + (at.W - side) / 2, at.Y + (at.H - side) / 2, side, side);
    }

    private void OpenOutfits() => _data.OpenSavedOutfits(Problem);

    private string Note => Now < _noteUntil ? _note : "";

    /// <summary>In the bar where there is one: a line at the bottom would
    /// move all cards under one's hand.</summary>
    private void Problem(string? problem)
    {
        if (problem is null) _note = "";
        else if (View.StartsWith("colors:", StringComparison.Ordinal) || View.StartsWith("outfit:", StringComparison.Ordinal) || View == "search" || OldWardrobePages.Find(View) is { Slot: not null } or { Dye: not null } and not { Dye: OldWardrobeDye.Skin }) (_note, _noteUntil) = (problem, Now + 6);
        else Say(problem);
    }

    // ── Lists of clothes ──

    private void Choose(Box at, OldWardrobePage page)
    {
        Title(page.Title);
        var group = OldWardrobePages.All.Where(p => p.Group == page.Group && Sees(p)).ToArray();
        var tabs = at.Top(TabHeight);
        for (var i = 0; i < group.Length; i++)
        {
            var other = group[i];
            B.Key("tab " + other.View, tabs.Part(i, group.Length, 24), other.Tab, () => { if (View != other.View) { (_picked, _pickedDye) = ("", ""); Swap(other.View); } }, other == page ? OldPaint.Main : OldPaint.Go, 30);
        }
        var rest = at.Below(TabHeight, 16);
        if (page.Group == "hands") _hand = page.Slot!.Value;
        if (page.Dye is { } dye) Dyes(rest.Below(0, 10), dye);
        else if (page.Shaped is { } shaped) Shapes(rest.Below(0, 10), shaped);
        else if (page.Slot is { } slot) Clothes(rest, new(slot, _sort, _ownedOnly), page.Many, page.Bare);
        else Ears(rest.Below(0, 10));
    }

    private void Search(Box at)
    {
        Title("Search");
        _hand = OldWardrobeSlot.BothHands;
        SearchRow(at.Top(TabHeight), () => { });
        var rest = at.Below(TabHeight, 16);
        if (_words.Length == 0) Middle(rest, "Type a part of its name, such as \"top hat\".");
        else Clothes(rest, new(OldWardrobeSlot.Everything, _sort, _ownedOnly, _words), "", "Press something to put it on.");
    }

    /// <summary>The field, the same one on the first page and among the
    /// results, so what was typed stays.</summary>
    private void SearchRow(Box row, Action search)
    {
        var words = B.Field("search", row.LeftOf(150, 14), "Search your wardrobe", _words).Trim();
        if (words != _words) { _words = words; _turned.Remove("search"); }
        if (View == "search")
        {
            if (_words.Length > 0) B.Key("search clear", row.End(150), "Clear", () => { B.SetField("search", ""); _picked = ""; }, size: 30);
        }
        else B.Key("search go", row.End(150), "Search", search, OldPaint.Go, 30);
    }

    private void Theirs(Box at, string account)
    {
        _hand = OldWardrobeSlot.BothHands;
        Title(_data.NameOf(account) is { } name ? $"{name}'s Outfit" : "Outfit");
        Clothes(at, new(OldWardrobeSlot.Everything, _sort, false, "", account), "", "Press something to put it on.");
    }

    private void ColorsOf(Box at, string id)
    {
        Title(_data.Item(id) is { } item ? $"{item.Name} Colors" : "Colors");
        Grid(at.Above(BarHeight, 16), _data.ColorsOf(id), "", c => c.Color.Length > 0 ? c.Color : c.Name, "There are no other colors.");
        Bar(at.Foot(BarHeight), _data.Item(_picked.Length > 0 ? _picked : id), "", colors: false);
    }

    private void Clothes(Box at, OldWardrobeAsk ask, string many, string bare)
    {
        var tools = at.Top(ToolHeight);
        var x = 0f;
        Box Next(float width) { var place = tools with { X = tools.X + x, W = width }; x += width + 18; return place; }
        if (ask.Words.Length == 0 && ask.Of.Length == 0) B.Key("to search", Next(ArrowWidth), "", () => Enter("search"), OldPaint.Go, icon: OldIcons.Search);
        if (ask.Of.Length == 0)
        {
            B.Key("sort", Next(236), OldWardrobePages.Sorts.First(s => s.Sort == _sort).Name, () => Enter("sort"), OldPaint.Go, 28, "Sorted by", over: true);
            B.Key("owned", Next(186), _ownedOnly ? "What I own" : "Everything", () => { _ownedOnly = !_ownedOnly; _turned.Clear(); }, size: 28, detail: "Showing", over: true);
        }
        var body = (ask.Of.Length > 0 ? at : at.Below(ToolHeight, 18)).Above(BarHeight, 16);
        if (ask.Slot == OldWardrobeSlot.CustomShirt)
        {
            CustomRow(body.Foot(ToolHeight));
            body = body.Above(ToolHeight, 18);
        }

        var list = _data.Items(ask);
        var nothing = ask.Of.Length > 0 ? "You only see what somebody wears while you're in the same room."
            : ask.Words.Length > 0 ? "Nada! Looks like nothing matches what you're looking for. Try some other keywords."
            : ask.Slot == OldWardrobeSlot.CustomShirt && _ownedOnly ? "Uh oh, it's a ghost town here! You don't have any custom shirts."
            : _ownedOnly ? $"You don't own any {many} yet." : $"There are no {many} right now.";
        if (list.Items is { Count: 0 } && !list.More && _ownedOnly && ask.Of.Length == 0 && ask.Slot != OldWardrobeSlot.CustomShirt)
        {
            Middle(body.Top(body.H * 0.6f), nothing);
            B.Key("everything", (body with { X = body.X + body.W / 2 - 180, Y = body.Y + body.H * 0.6f, W = 360, H = 84 }), "Show Everything", () => { _ownedOnly = false; _turned.Clear(); }, size: 32);
        }
        else Grid(body, list, View, c => c.Name, nothing, ask.Of.Length > 0 ? null : tools, () => _data.LoadMore(ask));
        var single = ask.Slot != OldWardrobeSlot.Everything;
        var item = _picked.Length > 0 ? _data.Item(_picked) : null;
        if (single && (item is not { Owned: false, Worn: false } || SlotFor(item) != ask.Slot)) item = _data.Worn(ask.Slot);
        if (ask.Slot == OldWardrobeSlot.BothHands && item is null && (_data.Worn(OldWardrobeSlot.LeftHand) ?? _data.Worn(OldWardrobeSlot.RightHand)) is not null)
            bare = "Your hands wear different things. What you pick goes on both.";
        Bar(at.Foot(BarHeight), item, bare);
    }

    /// <summary>Twelve or so at a time, with the arrows in <paramref name="tools"/>.</summary>
    private void Grid(Box at, OldWardrobeList<OldWardrobeItem> list, string turner, Func<OldWardrobeItem, string> name, string nothing, Box? tools = null, Action? more = null)
    {
        var columns = 3;
        if (list.Items is not { } items) { if (list.Problem is { } problem) Failed(at, problem); else Middle(at, Loading); return; }
        if (items.Count == 0)
        {
            if (list.More) more?.Invoke();
            Middle(at, list.More ? Loading : nothing);
            return;
        }
        if (tools is null && items.Count > columns * 4) { tools = at.Top(ToolHeight); at = at.Below(ToolHeight, 18); }
        var rows = Math.Max(1, (int)((at.H + Between) / (112 + Between)));
        if (items.Count <= 6 && !list.More)
        {
            // Few things get big cards.
            (columns, rows) = (2, 3);
            at = at.Top(Math.Min(at.H, 3 * 172 + 2 * Between));
        }
        var page = tools is { } row ? Turn(turner, row, items.Count, columns * rows, list.More, more) : 0;
        for (var i = 0; i < columns * rows && page * columns * rows + i < items.Count; i++)
        {
            var item = items[page * columns * rows + i];
            Card("item " + i, at.Cell(i, columns, rows, Between), item, name(item));
        }
    }

    private void Card(string id, Box at, OldWardrobeItem item, string name)
    {
        var big = at.W > 400;
        var (words, size) = big ? (34f, 30f) : (26f, 23f);
        B.Panel(id + " plate", at, item.Worn ? OldPaint.Main : OldPaint.Panel, item.Worn ? 0.9f : 0.45f);
        var inside = at.Inset(9, 9);
        var side = Math.Min(inside.H, at.W * 0.37f); // the words need the rest
        Thing(id, new(inside.X, inside.Y + (inside.H - side) / 2, side, side), item, "No image", () => Press(item));
        var text = inside.RightOf(side, 14) with { Y = at.Y + (big ? 12 : 4), H = at.H - (big ? 24 : 9) };
        B.Word(id + " name", text.Above(2 * words, 0), name, size, wrap: true, shrink: 20);
        var stars = item.Stars > 0 ? item.Stars == 1 ? "1 star" : $"{item.Stars} stars" : "";
        var colors = item.Colors > 1 && View != "colors" && !View.StartsWith("colors:", StringComparison.Ordinal) ? $"{item.Colors} colors" : "";
        // What it costs matters more than how many colors there are.
        var low = item.Worn ? item.Owned ? "Wearing" : "Trying" : !item.Owned ? Price(item) : colors.Length > 0 ? colors : "";
        var high = stars.Length > 0 ? stars : low == colors ? "" : colors;
        if (high.Length > 0) B.Word(id + " stars", text.Foot(2 * words).Top(words), high, size - 1, shrink: 20);
        if (low.Length > 0) B.Word(id + " state", text.Foot(words), low, size - 1, shrink: 20, color: !item.Owned && !item.Worn ? OldPaint.Heading : OldPaint.White);
    }

    private static string Price(OldWardrobeItem item) => item.Price is { } price ? item.MembersOnly ? $"RR+, {Number(price)}" : price == 0 ? "Free" : $"{Number(price)} tokens" : item.MembersOnly ? "RR+ only" : "Not for sale";

    /// <summary>Puts it on, or takes it off again.</summary>
    private void Press(OldWardrobeItem item)
    {
        var slot = SlotFor(item);
        if (item.Worn && slot != OldWardrobeSlot.Shirt) { _picked = ""; _data.TakeOff(item.Id, slot, Problem); }
        else Wear(item.Id, slot);
    }

    private OldWardrobeSlot SlotFor(OldWardrobeItem item) => item.Slot is OldWardrobeSlot.BothHands or OldWardrobeSlot.LeftHand or OldWardrobeSlot.RightHand ? _hand : item.Slot;

    private void Wear(string id, OldWardrobeSlot slot)
    {
        _picked = id;
        _data.Wear(id, slot, Problem);
    }

    /// <summary>About the thing one is dealing with, and what else to do with it.</summary>
    private void Bar(Box at, OldWardrobeItem? item, string nothing, bool colors = true)
    {
        B.Panel("bar", at);
        var inside = at.Inset(12, 10);
        var note = Note;
        if (item is null) { B.Word("bar nothing", inside.Inset(12, 0), note.Length > 0 ? note : nothing, 28, shrink: 22, color: note.Length > 0 ? OldPaint.Heading : OldPaint.White); return; }

        var keys = new List<(string Id, string Name, object Icon, Action Press, int Color)>();
        if (colors && item.Colors > 1) keys.Add(("colors", "Colors", OldWardrobeIcons.Palette, () => { _picked = item.Id; Enter("colors:" + item.Id); }, OldPaint.Go));
        if (item.CanAdjust && item.Worn) keys.Add(("adjust", "Adjust", OldWardrobeIcons.Sliders, () => Enter("adjust hat"), OldPaint.Go));
        if (item.Creation.Length > 0) keys.Add(("details", "Details", OldIcons.Shirt, () => OldMenus.Open("creations", "clothing:" + item.Creation), OldPaint.Go));
        if (!item.Owned && item.Price is not null && item.Slot != OldWardrobeSlot.CustomShirt) keys.Add(("buy", "Buy", OldIcons.Cart, () => OldMenus.Open("store", "item:" + item.StoreId), OldPaint.Go));
        if (item.Worn && item.Slot != OldWardrobeSlot.Shirt) keys.Add(("take off", "Take Off", OldIcons.Close, () => { _picked = ""; _data.TakeOff(item.Id, SlotFor(item), Problem); }, OldPaint.Tool));
        const float wide = 106, gap = 18;
        var end = inside.End(keys.Count * (wide + gap) - gap);
        for (var i = 0; i < keys.Count; i++)
            B.Key("bar " + keys[i].Id, end with { X = end.X + i * (wide + gap), W = wide }, keys[i].Name, keys[i].Press, keys[i].Color, 24, icon: keys[i].Icon, stacked: true);

        Thing("bar picture", inside.Left(inside.H), item, "", () => Press(item));
        var words = inside.RightOf(inside.H, 20).LeftOf(keys.Count * (wide + gap), 0);
        if (note.Length > 0) { B.Word("bar note", words, note, 26, wrap: true, shrink: 20, color: OldPaint.Heading); return; }
        B.Word("bar name", words.Top(46), item.Color.Length > 0 ? $"{item.Name} ({item.Color})" : item.Name, 30, shrink: 20);
        var says = !item.Owned ? item.PercentOff > 0 ? $"{Price(item)}, {item.PercentOff}% off" : Price(item) : item.Worn ? "Wearing" : "Yours";
        B.Word("bar says", words.Foot(34), says, 25, shrink: 20, color: item.Owned ? OldPaint.White : OldPaint.Heading);
    }

    /// <summary>Where custom shirts come from.</summary>
    private void CustomRow(Box row)
    {
        B.Key("featured", row.Part(0, 2, 24), "Find Custom Shirts", () => OldMenus.Open("store", "community"), OldPaint.Go, 28, icon: OldIcons.Search);
        B.Key("customizer", row.Part(1, 2, 24), _data.Me.CustomizerIsOut ? "Put Customizer Away" : "Make Your Own", () => _data.TakeOutCustomizer(Problem), size: 28, icon: OldIcons.Edit);
    }

    private void Sort(Box at)
    {
        Title("Sort");
        var sorts = OldWardrobePages.Sorts;
        for (var i = 0; i < sorts.Length; i++)
        {
            var (sort, name) = sorts[i];
            // Featured has no opposite, so it gets a row for itself.
            var place = i == 0 ? at.Top(90) : at.Below(90, 24).Top(3 * 90 + 2 * 24).Cell(i - 1, 2, 3, 24);
            B.Key("sort " + sort, place, name, () => { _sort = sort; _turned.Clear(); Back(); }, sort == _sort ? OldPaint.Main : OldPaint.Go, 32);
        }
    }

    // ── For all pages ──

    private static string Number(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    private void Failed(Box at, string problem)
    {
        var mid = at with { Y = at.Y + at.H * 0.2f, H = 260 };
        Middle(mid.Top(150), problem);
        B.Key("again", mid.Foot(84) with { X = mid.X + mid.W / 2 - 140, W = 280 }, "Try Again", _data.Reload, OldPaint.Go, 32, icon: OldIcons.Refresh);
    }

    /// <summary>The arrows at the end of a row. They go around: from the first
    /// page back to the last, as there can be dozens.</summary>
    private int Turn(string list, Box row, int count, int perPage, bool more = false, Action? last = null)
    {
        var pages = Math.Max(1, (count + perPage - 1) / perPage);
        var page = Math.Clamp(_turned.GetValueOrDefault(list), 0, pages - 1);
        if (more && page >= pages - 2) last?.Invoke();
        if (pages == 1) return page;
        var at = row.End(300);
        B.Key("page back", at.Left(ArrowWidth), "", () => _turned[list] = (page + pages - 1) % pages, icon: OldIcons.Left);
        B.Word("page", at.Inset(ArrowWidth + 10, 0), $"{page + 1} of {pages}{(more ? "+" : "")}", 28, OldWatchUi.Align.Middle, shrink: 20);
        B.Key("page next", at.End(ArrowWidth), "", () => _turned[list] = (page + 1) % pages, icon: OldIcons.Right);
        return page;
    }
}
