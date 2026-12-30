// The store on the old watch as it was in January 2022, with what the new
// page added since: more lists, a wishlist, dorm skins, clothing by players,
// sorting, and Friendotron. Everything costs tokens; nothing here takes money.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldStoreMenu : OldStoreLook
{
    private const string NothingFound = "No items found. Try clearing some of the filters!",
        NoMatch = "Nada! Looks like nothing matches what you're looking for. Try some other keywords.", ClearAll = "Clear All";

    private const OldStoreFilter AnyStars = OldStoreFilter.OneStar | OldStoreFilter.TwoStars | OldStoreFilter.ThreeStars | OldStoreFilter.FourStars | OldStoreFilter.FiveStars;

    private static readonly (OldStoreSort Sort, string Name)[] Sorts =
    {
        (OldStoreSort.New, "New"), (OldStoreSort.NameAToZ, "Name (A - Z)"), (OldStoreSort.NameZToA, "Name (Z - A)"), (OldStoreSort.StarsHigh, "Stars (5 - 1)"),
        (OldStoreSort.StarsLow, "Stars (1 - 5)"), (OldStoreSort.CostHigh, "Cost (High to Low)"), (OldStoreSort.CostLow, "Cost (Low to High)"),
    };

    /// <summary>Lists of items, by what the new page calls them.</summary>
    private static readonly (string List, string Name)[] ItemLists =
    {
        ("featured", "Featured Items"), ("new", "New Items"), ("fivestar", "Five-Star Clothing"), ("skins", "Skins"), ("ko", "KO Skins"), ("dyes", "Permanent Hair Dyes"),
    };

    private static readonly (string List, string Name)[] InventionLists =
    {
        ("featured", "Featured"), ("trending", "Trending"), ("popular", "Yesterday's Most Popular"), ("subscriptions", "New from My Subscriptions"),
    };

    private static readonly (string List, string Name)[] SkinLists =
        { ("skins-featured", "Featured"), ("skins-owned", "Owned"), ("skins-subscriptions", "My Subscriptions") };

    // The old store opened where one had left it.
    private static string _lastTab = "featured";

    private readonly IOldStoreData _data;
    private readonly Dictionary<string, (OldStoreFilter On, OldStoreSort Sort)> _narrowed = new();
    private string _searched = "", _kind = "items", _tag = "";
    private OldStorePerson? _gifted;

    /// <summary>Who gets a gift. Their name can come a moment later.</summary>
    private OldStorePerson? _giftTo
    {
        get => _gifted is { Detail: "" } unnamed && _data.Person(unnamed.Id) is { } person ? _gifted = person : _gifted;
        set => _gifted = value;
    }


    public OldStoreMenu(IOldStoreData data) => _data = data;

    protected override bool DrawsItems => _data.DrawsItems;
    protected override void DrawItem(object place, long id) => _data.DrawItem(place, id);
    private OldStoreMe Me => _data.Me;

    /// <param name="arg">A tab (featured, inventions, clothing, other, members),
    /// tokens, wishlist, "wishlist:" and an account, plus, skins, community,
    /// friendotron, "search:" and words, "item:" and an id, "gift:" and an
    /// account, worn, trials; or nothing for the front page.</param>
    protected override string Start(string arg)
    {
        FirstPages();
        Forget();
        (_searched, _kind, _giftTo) = ("", "items", null);
        _narrowed.Clear();
        _tag = "";
        B.SetField("search", "");
        var at = arg.IndexOf(':');
        var (what, id) = at < 0 ? (arg, "") : (arg[..at], arg[(at + 1)..]);
        switch (what)
        {
            case "item" when long.TryParse(id, out _):
                return arg;
            case "search":
                _searched = id.Trim();
                B.SetField("search", _searched);
                return "search";
            case "search inventions" or "search clothing" when Me.SeesCreations:
                _kind = what[7..];
                _searched = id.Trim();
                B.SetField("search", _searched);
                return "search";
            case "tag" when id.Length > 0 && Me.SeesCreations:
                (_kind, _tag) = ("inventions", id);
                return "search";
            case "gift" when id.Length > 0:
                _giftTo = _data.Person(id) ?? new(id, "this player", null);
                return "clothing";
            case "wishlist" when id.Length > 0:
                _giftTo = _data.Person(id) ?? new(id, "this player", null);
                return "wishlist";
            case "featured": case "clothing": case "other": case "members": case "tokens": case "wishlist": case "plus": case "friendotron":
            case "worn": case "trials":
                return what;
            case "inventions": return Me.SeesCreations ? "inventions" : "featured";
            case "skins": return Me.SeesCreations ? "skins:skins-featured" : "featured";
            case "community": return Me.SeesCreations ? "community:featured" : "featured";
            default: return Me.BigWatch ? LastTab : "front";
        }
    }

    private string LastTab => _lastTab == "inventions" && !Me.SeesCreations ? "featured" : _giftTo is not null && _lastTab != "other" ? "clothing" : _lastTab;

    protected override void Closed()
    {
        if (View == "done") Go(LastTab); // what it told is gone
        Forget();
        _data.Close();
    }

    protected override void Draw(Box all)
    {
        if (_doing is { } doing && doing.View == View) { Middle(all.Inset(100, 0), doing.Says); return; }
        var (view, id) = View.IndexOf(':') is >= 0 and var at ? (View[..at], View[(at + 1)..]) : (View, "");
        switch (view)
        {
            case "front": Front(all); break;
            case "featured": Featured(Store(all)); break;
            case "inventions": Inventions(Store(all)); break;
            case "clothing": case "other": Shelves(Store(all), View); break;
            case "members": Members(Store(all)); break;
            case "tokens": Tokens(Store(all)); break;
            case "search": Search(Store(all)); break;
            case "lists": Lists(all); break;
            case "invention lists": MoreInventions(all); break;
            case "list": ItemList(all, id); break;
            case "inventions of": Title("Inventions"); InventionGrid(ListOf(all, InventionLists.First(l => l.List == id).Name), new(id), 3); break;
            case "skins": Skins(all, id); break;
            case "community": Community(all, id); break;
            case "wishlist": Wishlist(all); break;
            case "filters": Filters(all); break;
            case "tags": Tags(all); break;
            case "sort": SortBy(all, id); break;
            default: DrawBuying(all, view, id); break;
        }
    }

    // ── What the old small watch opened with ──

    private void Front(Box all)
    {
        Title("Store");
        var foot = all.Foot(RowHeight);
        var tiles = all.Above(RowHeight, 22);
        QuickList("quick fivestar", tiles.Cell(0, 2, 2, 24), "fivestar", OldStoreFilter.FourStars, "Four-Star Clothing");
        QuickList("quick ko", tiles.Cell(1, 2, 2, 24), "ko", OldStoreFilter.Hats, "Hats");
        QuickList("quick dyes", tiles.Cell(2, 2, 2, 24), "dyes");
        var enter = tiles.Cell(3, 2, 2, 24);
        Pictures("enter", enter.Above(66, 16), _data.Items(new("featured")).Items, "Store", () => Enter(LastTab));
        B.Key("enter", enter.Foot(66), "Enter Store >>", () => Enter(LastTab), OldPaint.Main, size: 36);

        var more = new List<(string Name, string View)> { ("Wishlist", "wishlist"), ("Free Daily Gift", "friendotron") };
        if (Me.SeesCreations) more.AddRange(new[] { ("Dorm Skins", "skins:skins-featured"), ("Custom Clothing", "community:featured") });
        for (var i = 0; i < more.Count; i++)
        {
            var view = more[i].View;
            B.Key("to " + view, foot.Part(i, more.Count, 20), more[i].Name, () => Enter(view), OldPaint.Go, size: 28);
        }
    }

    /// <summary>A list, or clothing by its stars if nothing is in the list.</summary>
    private void QuickList(string id, Box at, string list, OldStoreFilter instead = 0, string insteadName = "")
    {
        var items = _data.Items(new(list)).Items;
        if (items is { Count: 0 } && instead != 0 && _data.Items(new("clothing", instead)).Items is { Count: > 0 } others)
        {
            Quick(id, at, insteadName, others, () => { Narrow("clothing", instead, OldStoreSort.New); Enter("clothing"); });
            return;
        }
        Quick(id, at, ItemLists.First(l => l.List == list).Name, items, () => Enter("list:" + list));
    }

    // ── The rows every tab has ──

    /// <summary>The tabs, and the row with search and tokens. What's left.</summary>
    private Box Store(Box all)
    {
        var tabs = all.Top(TabTall);
        if (_giftTo is { } to)
        {
            Title("Gift for " + to.Name);
            Tab(tabs.Part(0, 5), "Clothing", "clothing");
            Tab(tabs.Part(1, 5), "Other", "other");
            B.Word("gift for", tabs.RightOf(tabs.Part(1, 5).Right - tabs.X).LeftOf(230), "Choose a gift for " + to.Name, 30, OldWatchUi.Align.Middle, shrink: 20);
            B.Key("stop gifting", tabs.Part(4, 5), "Stop Gifting", () => { _giftTo = null; Go("featured"); }, size: 30);
        }
        else
        {
            Title("Store");
            var names = new List<(string Name, string View)> { ("Featured", "featured"), ("Clothing", "clothing"), ("Other", "other") };
            if (HasMembersItems || View == "members") names.Add(("RR+ Items", "members"));
            if (Me.SeesCreations) names.Insert(1, ("Inventions", "inventions"));
            for (var i = 0; i < names.Count; i++) Tab(tabs.Part(i, names.Count), names[i].Name, names[i].View);
        }
        if (View is "featured" or "inventions" or "clothing" or "other" or "members") _lastTab = View;

        var row = all.Below(TabTall, Between).Top(ToolTall);
        var kind = View == "search" ? _kind : View == "inventions" ? "inventions" : "items";
        var typed = B.Field("search", row.Left(540), kind == "items" ? "Search Items" : kind == "inventions" ? "Search Inventions" : "Search Custom Clothing", _searched).Trim();
        B.Key("search now", (row with { X = row.X + 560 }).Left(130), "Search", () => Find(typed, kind), OldPaint.Go, size: 32);

        var money = row.End(480);
        Price("balance", money.Left(200).Inset(0, 10), Me.Tokens is { } n ? Number(n) : "...", tokens: true, 32);
        B.Key("plus", (money with { X = money.X + 204 }).Left(92), "RR+", () => To("plus"), OldPaint.Go, size: 32);
        B.Key("get tokens", money.End(164), "Get Tokens", () => To("tokens"), View == "tokens" ? OldPaint.Main : OldPaint.Go, size: 28);
        return all.Below(TabTall + Between + ToolTall, 18);
    }

    /// <summary>The shop may sell nothing only for members; then there is no
    /// tab for it either.</summary>
    private bool HasMembersItems => _data.Items(new("members")).Items is { Count: > 0 };

    private void Tab(Box at, string name, string view) => B.Key("tab " + view, at, name, () => Go(view), View == view ? OldPaint.Main : OldPaint.Go, size: 32);

    private void To(string view)
    {
        if (View != view) Enter(view);
    }

    private void Find(string words, string kind)
    {
        if (words.Length == 0) { Say("Type what you're looking for first."); return; }
        (_searched, _kind) = (words, kind);
        FirstPages();
        To("search");
    }

    // ── Featured ──

    private void Featured(Box body)
    {
        ItemGrid(body.Left(GridWide), new("featured"), 2, "There are no featured items right now. Clothing and Other have everything that's for sale.");
        var end = body.End(EndWide);
        var parts = end.Above(Turning, Between);
        if (HasMembersItems) MembersItem(parts.Row(0, 3, CardGap));
        else QuickList("quick new", parts.Row(0, 3, CardGap), "new");
        QuickList("quick fivestar", parts.Row(1, 3, CardGap), "fivestar", OldStoreFilter.FourStars, "Four-Star Clothing");
        QuickList("quick dyes", parts.Row(2, 3, CardGap), "dyes");
        B.Key("lists", end.Foot(Turning).Part(0, 2, 22), "More Lists", () => Enter("lists"), OldPaint.Go, size: 30);
        B.Key("wishlist", end.Foot(Turning).Part(1, 2, 22), "Wishlist", () => Enter("wishlist"), OldPaint.Go, size: 30, icon: OldIcons.Heart);
    }

    private void MembersItem(Box at)
    {
        B.Panel("members back", at);
        at = at.Inset(8, 8);
        B.Word("member title", at.Top(34).Inset(6, 0), "Rec Room Plus Members Item", 26, OldWatchUi.Align.Middle, shrink: 20, color: OldPaint.Heading);
        var rest = at.Below(34, 6);
        if (_data.Items(new("members", OldStoreFilter.Featured)).Items is { Count: > 0 } some) ItemCard("member", rest, some[0]);
        else B.Word("member none", rest, "Coming Soon", 32, OldWatchUi.Align.Middle);
    }

    private void Lists(Box all)
    {
        Title("More Lists");
        var keys = ItemLists.Select(l => (l.Name, "list:" + l.List)).ToList();
        if (HasMembersItems) keys.Add(("RR+ Exclusive", "members"));
        keys.Add(("Free Daily Gift", "friendotron"));
        B.Word("from us", all.Top(50), "Items", 34, color: OldPaint.Heading);
        ListKeys(all.Below(50, 8).Top(Lists3(keys.Count)), keys);
        if (!Me.SeesCreations) return;
        var below = all.Below(50 + 8 + Lists3(keys.Count), 26);
        B.Word("from players", below.Top(50), "Made by players", 34, color: OldPaint.Heading);
        ListKeys(below.Below(50, 8).Top(Lists3(6)), new List<(string, string)>
        {
            ("Featured Clothing", "community:featured"), ("Trending Clothing", "community:trending"), ("Dorm Skins", "skins:skins-featured"),
            ("Featured Inventions", "inventions of:featured"), ("New from My Subscriptions", "inventions of:subscriptions"), ("More Inventions", "invention lists"),
        });
    }

    private static float Lists3(int count) => (count + 2) / 3 * (84 + 20) - 20;

    private void ListKeys(Box at, IReadOnlyList<(string Name, string View)> keys, int columns = 3)
    {
        for (var i = 0; i < keys.Count; i++)
        {
            var view = keys[i].View;
            B.Key("to " + view, at.Cell(i, columns, (keys.Count + columns - 1) / columns, 20), keys[i].Name, () => Enter(view), OldPaint.Go, size: 30);
        }
    }

    private void ItemList(Box all, string list)
    {
        var (_, name) = ItemLists.First(l => l.List == list);
        Title("Store");
        ItemGrid(ListOf(all, name), new(list), 3, "There's nothing in this list right now.");
    }

    /// <summary>The name of a list above it.</summary>
    private Box ListOf(Box all, string name)
    {
        B.Word("list name", all.Top(54), name, 38, OldWatchUi.Align.Middle, shrink: 26);
        return all.Below(54, 14);
    }

    // ── Clothing, Other and RR+ Items: a grid with its filters ──

    private void Shelves(Box body, string tab)
    {
        ItemGrid(body.Left(GridWide), Narrowed(tab), 2, NothingFound);
        var end = body.End(EndWide);
        var cells = end.Above(Turning, Between);
        var first = new List<(OldStoreFilter, string, object?)>
        {
            (OldStoreFilter.ForSale, "For Sale", OldIcons.Cart), (OldStoreFilter.Owned, "Owned", OldIcons.Check),
            (OldStoreFilter.New, "New", OldStoreIcons.New), (OldStoreFilter.Featured, "Featured", OldIcons.Heart),
        };
        var second = tab != "other" ? new (OldStoreFilter, string, object?)[]
        {
            (OldStoreFilter.Hats, "Hats", OldStoreIcons.Hat), (OldStoreFilter.Hair, "Hair", OldStoreIcons.Hair), (OldStoreFilter.Accessories, "Accessories", OldStoreIcons.Glasses),
            (OldStoreFilter.Torso, "Torso", OldIcons.Shirt), (OldStoreFilter.Gloves, "Gloves", OldStoreIcons.Glove),
        } : new (OldStoreFilter, string, object?)[]
        {
            (OldStoreFilter.Film, "Film", OldStoreIcons.Film), (OldStoreFilter.Potions, "Potions", OldStoreIcons.Potion), (OldStoreFilter.Food, "Food", OldStoreIcons.Food),
            (OldStoreFilter.Boxes, "Boxes", OldStoreIcons.Box), (OldStoreFilter.HairDyes, "Hair Dyes", OldStoreIcons.Dye), (OldStoreFilter.More, "More...", OldIcons.More),
        };
        if (tab == "other")
        {
            first.Add((OldStoreFilter.KoIcons, "KO Icons", OldStoreIcons.Ko));
            first.Add((OldStoreFilter.Skins, "Skins", OldStoreIcons.Brush));
        }
        for (var i = 0; i < first.Count; i++) FilterCell(cells.Cell(i * 3, 3, 6, 20), tab, first[i]);
        for (var i = 0; i < second.Length; i++) FilterCell(cells.Cell(i * 3 + 1, 3, 6, 20), tab, second[i]);
        for (var i = 0; i < 5; i++) FilterCell(cells.Cell(i * 3 + 2, 3, 6, 20), tab, ((OldStoreFilter)((int)OldStoreFilter.OneStar << i), $"{i + 1}-Star", OldIcons.Stars(i + 1)));
        if (tab == "clothing" && _giftTo is null)
        {
            var low = cells.Row(5, 6, 20);
            var tried = Me.InDorm && _data.Items(new("worn")).Items is { Count: > 0 } worn ? worn.Count : 0;
            var both = tried > 0 && Me.SeesCreations;
            if (Me.SeesCreations) B.Key("community", both ? low.Part(0, 2, 20) : low, "Custom Clothing", () => Enter("community:featured"), OldPaint.Go, size: both ? 24 : 28);
            if (tried > 0) B.Key("trying on", both ? low.Part(1, 2, 20) : low, $"Trying On ({tried})", () => Enter("worn"), OldPaint.Go, size: both ? 24 : 28);
        }
        SortAndClear(end.Foot(Turning), tab);
    }

    private void FilterCell(Box at, string tab, (OldStoreFilter What, string Name, object? Icon) f)
    {
        var (on, sort) = _narrowed.GetValueOrDefault(tab);
        Filter("filter " + f.What, at, f.Name, f.Icon, (on & f.What) != 0, () => Narrow(tab, on ^ f.What, sort));
    }

    private void SortAndClear(Box row, string tab)
    {
        var (on, sort) = _narrowed.GetValueOrDefault(tab);
        B.Key("sort", on == 0 ? row : row.LeftOf(150, 22), "Sort: " + Sorts.First(s => s.Sort == sort).Name, () => Enter("sort:" + tab), OldPaint.Go, size: 28);
        if (on != 0) B.Key("clear", row.End(150), ClearAll, () => Narrow(tab, 0, sort), size: 28);
    }

    private OldStoreAsk Narrowed(string tab) => _narrowed.TryGetValue(tab, out var by) ? new(tab, by.On, by.Sort) : new(tab);

    /// <summary>Other filters are other items, so the pages start over.</summary>
    private void Narrow(string tab, OldStoreFilter on, OldStoreSort sort)
    {
        _narrowed[tab] = (on, sort);
        FirstPages();
    }

    private void SortBy(Box all, string tab)
    {
        Title("Sort By");
        var (on, now) = _narrowed.GetValueOrDefault(tab);
        var at = all.Inset(100, 30).Top(4 * 100 + 3 * Gap);
        for (var i = 0; i < Sorts.Length; i++)
        {
            var sort = Sorts[i].Sort;
            B.Key("sort " + sort, at.Cell(i, 2, 4), Sorts[i].Name, () => { Narrow(tab, on, sort); Back(); }, sort == now ? OldPaint.Main : OldPaint.Go);
        }
    }

    private void Members(Box body)
    {
        if (Me.Plus) { Shelves(body, "members"); return; }
        ItemGrid(body.Left(GridWide), new("members"), 2, "There are no items for members right now.");
        var end = body.End(EndWide);
        B.Panel("join plate", end);
        end = end.Inset(20, 20);
        B.Word("join words", end.Above(80, 16), "Only members of Rec Room Plus can buy these items.", 34, OldWatchUi.Align.Middle, wrap: true, shrink: 26);
        B.Key("join", end.Foot(80), "About RR+", () => Enter("plus"), OldPaint.Go, size: 34);
    }

    // ── Grids ──

    private void ItemGrid(Box at, OldStoreAsk ask, int columns, string empty, int rows = 0)
    {
        var list = _data.Items(ask);
        if (Waits(at, list.Items is not null, list.Problem, () => _data.Reload("items"))) return;
        Grid(at, ask, "items", list.Items!, list.More, columns, empty, ItemCard, rows);
    }

    private void InventionGrid(Box at, OldStoreAsk ask, int columns, string empty = "There's nothing in this list right now.")
    {
        var list = _data.Inventions(ask);
        if (Waits(at, list.Items is not null, list.Problem, () => _data.Reload("inventions"))) return;
        Grid(at, ask, "inventions", list.Items!, list.More, columns, empty, InventionCard);
    }

    private void ClothingGrid(Box at, OldStoreAsk ask, int columns, string empty)
    {
        var list = _data.Clothing(ask);
        if (Waits(at, list.Items is not null, list.Problem, () => _data.Reload("clothing"))) return;
        Grid(at, ask, "clothing", list.Items!, list.More, columns, empty, (id, box, c) => Card(id, box, c.Picture, null, c.Name, "by " + c.By, false,
            c.Price == 0 ? "Free" : Number(c.Price), c.Price > 0, () => OldMenus.Open("creations", "clothing:" + c.Id)));
    }

    private void Grid<T>(Box at, OldStoreAsk ask, string kind, IReadOnlyList<T> items, bool more, int columns, string empty, Action<string, Box, T> card, int rows = 0)
    {
        if (items.Count == 0) { Middle(at.Above(Turning, 0), empty); return; }
        var cards = at.Above(Turning, Between);
        if (rows == 0) rows = columns == 2 ? 4 : 5; // a line at the bottom mustn't change what's on the page
        var page = Turn(kind + ask, at.Foot(Turning), items.Count, columns * rows, more, () => _data.LoadMore(kind, ask));
        for (var i = 0; i < columns * rows && page * columns * rows + i < items.Count; i++) card("card " + i, CardAt(cards, i, columns, rows), items[page * columns * rows + i]);
    }

    private void ItemCard(string id, Box at, OldStoreItem item)
    {
        var gone = item.Left is { } left && left <= TimeSpan.Zero;
        var (mark, special) = item.Left is { } l && l > TimeSpan.Zero ? (Time(l) + " left", true)
            : !item.Owned && !item.InBox && item.Was is { } was && item.Price is { } now ? ($"{Percent(was, now)}% off", true)
            : item.MembersOnly ? ("RR+", true) : (item.Stars > 0 ? item.Stars + "-Star" : "", false);
        var price = item.InBox && _giftTo is null ? "In gift box" : item.Owned ? "Owned" : gone ? "Gone" : item.Price is { } p ? p == 0 ? "Free" : Number(p) : "Not for sale";
        var tries = item.Wearable && !item.Owned && !item.InBox && _giftTo is null;
        Card(id, at, item.Picture, item.Id, item.Name, mark, special, price, !item.Owned && !item.InBox && !gone && item.Price > 0, () => Enter("item:" + item.Id),
            item.Trying ? "Off" : "Try", tries ? () => TryOn(item) : null, item.Trying);
    }

    private static int Percent(int was, int now) => was <= 0 ? 0 : (int)Math.Round(100.0 * (was - now) / was);

    private void InventionCard(string id, Box at, OldStoreInvention i) =>
        Card(id, at, i.Picture, null, i.Name, i.Cheers > 0 ? Short(i.Cheers) + (i.Cheers == 1 ? " cheer" : " cheers") : i.By.Length > 0 ? "by " + i.By : "", false,
            i.Price == 0 ? "Free" : Number(i.Price), i.Price > 0, () => OldMenus.Open("creations", "invention:" + i.Id));

    private void TryOn(OldStoreItem item)
    {
        if (!Me.InDorm) { Say("You can only try on items in your dorm."); return; }
        _data.TryItem(item.Id, problem => Say(problem ?? (item.Trying ? "Removing " : "Trying ") + item.Name));
    }

    // ── Inventions ──

    private void Inventions(Box body)
    {
        InventionGrid(body.Left(GridWide), new("all", Tag: _tag), 2, NothingFound);
        var end = body.End(EndWide);
        B.Word("filters title", end.Top(44), "Filters", 36, OldWatchUi.Align.Middle);
        TagCells(end.Below(44, 8).Above(Turning, Between), 3, 6);
        var foot = end.Foot(Turning);
        B.Key("invention lists", _tag.Length == 0 ? foot : foot.LeftOf(150, 22), "More Lists", () => Enter("invention lists"), OldPaint.Go, size: 30);
        if (_tag.Length > 0) B.Key("clear", foot.End(150), "Clear", () => { _tag = ""; FirstPages(); }, size: 28);
    }

    private void TagCells(Box at, int columns, int rows)
    {
        if (_data.InventionTags is not { } tags) return;
        // One at a time: the server looks for one tag only.
        for (var i = 0; i < tags.Count && i < columns * rows; i++)
        {
            var tag = tags[i];
            Filter("tag " + tag, at.Cell(i, columns, rows, 20), tag, null, _tag == tag, () => { _tag = _tag == tag ? "" : tag; FirstPages(); });
        }
    }

    private void Tags(Box all)
    {
        Title("Invention Filters");
        TagCells(all.Above(90, 28), 4, 6);
        FilterFoot(all.Foot(90), _tag.Length > 0, () => { _tag = ""; FirstPages(); });
    }

    private void FilterFoot(Box row, bool any, Action clear)
    {
        B.Key("clear", row.Part(0, 2), ClearAll, clear, usable: any);
        B.Key("done", row.Part(1, 2), "Show Results", Back, OldPaint.Main);
    }

    private void MoreInventions(Box all)
    {
        Title("Inventions");
        B.Word("inventions", all.Top(50), "Inventions", 34, color: OldPaint.Heading);
        ListKeys(all.Below(50, 8).Top(Lists3(InventionLists.Length)), InventionLists.Select(l => (l.Name, "inventions of:" + l.List)).ToList());
        var below = all.Below(58 + Lists3(InventionLists.Length), 26);
        B.Word("dorm skins", below.Top(50), "Dorm Skins", 34, color: OldPaint.Heading);
        ListKeys(below.Below(50, 8).Top(84), SkinLists.Select(l => (l.Name, "skins:" + l.List)).ToList());
    }

    private void Skins(Box all, string list)
    {
        Title("Dorm Skins");
        Switch(all.Top(TabTall), "skins:", list, SkinLists);
        InventionGrid(all.Below(TabTall, 22), new(list), 3, list switch
        {
            "skins-owned" => "You don't own any dorm skins yet. Featured has some to start with.",
            "skins-subscriptions" => "Nothing new from players you subscribe to.",
            _ => "There are no dorm skins here right now.",
        });
    }

    /// <summary>Lists next to each other within a page; Back leads out of it.</summary>
    private void Switch(Box row, string view, string now, IReadOnlyList<(string List, string Name)> lists)
    {
        for (var i = 0; i < lists.Count; i++)
        {
            var list = lists[i].List;
            B.Key("switch " + list, row.Part(i, lists.Count), lists[i].Name, () => Swap(view + list), list == now ? OldPaint.Main : OldPaint.Go, size: 32);
        }
    }

    private void Community(Box all, string list)
    {
        Title("Custom Clothing");
        var row = all.Top(TabTall);
        Switch(row.LeftOf(300), "community:", list, new[] { ("featured", "Featured"), ("trending", "Trending") });
        B.Key("find clothing", row.End(300), "Search", () => { _kind = "clothing"; Enter("search"); }, OldPaint.Go, size: 32, icon: OldIcons.Search);
        ClothingGrid(all.Below(TabTall, 22), new(list), 3, "There's no custom clothing here right now.");
    }

    // ── Search ──

    private void Search(Box body)
    {
        var grid = body.Left(GridWide);
        if (!Me.SeesCreations) _kind = "items";
        var by = Narrowed("search");
        if (_searched.Length == 0 && by.Filters == 0 && !(_kind == "inventions" && _tag.Length > 0)) Middle(grid, "Type what you're looking for, then press Search.");
        else if (_kind == "items") ItemGrid(grid, by with { List = "all", Words = _searched }, 2, NoMatch);
        else if (_kind == "inventions") InventionGrid(grid, new("all", Words: _searched, Tag: _tag), 2, NoMatch);
        else ClothingGrid(grid, new("all", Words: _searched), 2, NoMatch);

        var end = body.End(EndWide);
        B.Panel("search plate", end);
        end = end.Inset(20, 16);
        var row = 0;
        Box Next() => end.Row(row++, 7, 14);
        B.Word("search in", Next(), "Search in", 32, OldWatchUi.Align.Middle, color: OldPaint.Heading);
        Kind(Next(), "items", "Rec Room Items");
        if (Me.SeesCreations && _giftTo is null)
        {
            Kind(Next(), "inventions", "Inventions");
            Kind(Next(), "clothing", "Custom Clothing");
        }
        if (_kind == "items")
        {
            var count = Enum.GetValues<OldStoreFilter>().Count(f => f != 0 && (by.Filters & f) != 0);
            B.Key("filters", Next(), count == 0 ? "Filters" : $"Filters ({count})", () => Enter("filters"), OldPaint.Go, size: 30, icon: OldIcons.Filter);
            B.Key("sort", Next(), "Sort: " + Sorts.First(s => s.Sort == by.Sort).Name, () => Enter("sort:search"), OldPaint.Go, size: 28, icon: OldStoreIcons.Sort);
        }
        else if (_kind == "inventions") B.Key("filters", Next(), _tag.Length == 0 ? "Filters" : "Filter: " + _tag, () => Enter("tags"), OldPaint.Go, size: 30, icon: OldIcons.Filter);
        B.Key("clear", end.Row(6, 7, 14), ClearAll, () =>
        {
            _searched = "";
            B.SetField("search", "");
            _tag = "";
            Narrow("search", 0, OldStoreSort.New);
        }, size: 30, usable: _searched.Length > 0 || by.Filters != 0 || _tag.Length > 0);
    }

    private void Kind(Box at, string kind, string name) =>
        B.Key("in " + kind, at, name, () => { _kind = kind; FirstPages(); }, _kind == kind ? OldPaint.Main : OldPaint.Go, size: 30);

    private void Filters(Box all)
    {
        Title("Store Item Filters");
        var rows = all.Above(90, 26);
        Group(rows.Row(0, 5, 20), "Ownership", (OldStoreFilter.ForSale, "For Sale", OldIcons.Cart), (OldStoreFilter.Owned, "Owned", OldIcons.Check));
        Group(rows.Row(1, 5, 20), "Special", (OldStoreFilter.Featured, "Featured", OldIcons.Heart), (OldStoreFilter.New, "New", OldStoreIcons.New), (OldStoreFilter.Members, "RR+ Items", OldIcons.Plus), (OldStoreFilter.Skins, "Skins", OldStoreIcons.Brush));
        Group(rows.Row(2, 5, 20), "Stars", Enumerable.Range(0, 5).Select(i => ((OldStoreFilter)((int)OldStoreFilter.OneStar << i), $"{i + 1}-Star", (object?)OldIcons.Stars(i + 1))).ToArray());
        Group(rows.Row(3, 5, 20), "Other", (OldStoreFilter.Film, "Film", OldStoreIcons.Film), (OldStoreFilter.Potions, "Potions", OldStoreIcons.Potion), (OldStoreFilter.Food, "Food", OldStoreIcons.Food),
            (OldStoreFilter.Boxes, "Boxes", OldStoreIcons.Box), (OldStoreFilter.KoIcons, "KO Icons", OldStoreIcons.Ko), (OldStoreFilter.HairDyes, "Hair Dyes", OldStoreIcons.Dye), (OldStoreFilter.More, "More...", OldIcons.More));
        Group(rows.Row(4, 5, 20), "Clothing", (OldStoreFilter.Hats, "Hats", OldStoreIcons.Hat), (OldStoreFilter.Hair, "Hair", OldStoreIcons.Hair), (OldStoreFilter.Accessories, "Accessories", OldStoreIcons.Glasses),
            (OldStoreFilter.Torso, "Torso", OldIcons.Shirt), (OldStoreFilter.Gloves, "Gloves", OldStoreIcons.Glove));
        var (on, sort) = _narrowed.GetValueOrDefault("search");
        FilterFoot(all.Foot(90), on != 0, () => Narrow("search", 0, sort));
    }

    private void Group(Box row, string name, params (OldStoreFilter, string, object?)[] filters)
    {
        B.Word("group " + name, row.Left(145), name, 28, color: OldPaint.Heading, shrink: 24);
        for (var i = 0; i < filters.Length; i++) FilterCell(row.RightOf(145, 10).Part(i, 7, 15), "search", filters[i]);
    }

    // ── Wishlist ──

    private void Wishlist(Box all)
    {
        var mine = _giftTo is null;
        Title(mine ? "Wishlist" : _giftTo!.Name + "'s Wishlist");
        var ask = new OldStoreAsk("wishlist:" + (mine ? "me" : _giftTo!.Id));
        if (_data.Items(ask).Items is { Count: 0 })
        {
            Middle(all.Above(240, 0), mine ? "Your wishlist is empty. Add items to your wishlist from the store." : "Ask this player to add items to their wishlist so you know what to gift them.");
            B.Key("visit", all.Foot(230).Top(90) with { X = all.X + all.W / 2 - 200, W = 400 }, "Visit Store", () => Go(LastTab), OldPaint.Main);
            return;
        }
        var top = all.Top(TabTall);
        B.Word("wishlist about", top.LeftOf(300), mine ? "Others can look here to know what to gift you." : "Pick what you'd like to give.", 30, shrink: 20);
        B.Key("visit", top.End(300), mine ? "Visit Store" : "Other Gifts", () => Go(LastTab), OldPaint.Go, size: 30);
        ItemGrid(all.Below(TabTall, 20), ask, 3, "");
    }
}
