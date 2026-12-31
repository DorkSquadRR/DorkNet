// The store, from the game's own shop.
//
// The game keeps everything it sells in one list, with prices that already
// know about sales. It's read once, a bit at a time, and narrowed down and
// sorted here. Buying and giving are the calls the new page makes after its
// question; everything costs tokens. What players made comes from the models of
// the new pages, and opens in the menu for creations.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;

namespace DorkNet.ClientMod;

internal sealed class OldStoreGame : IOldStoreData
{
    private const string Trouble = "That didn't work. Try again in a moment.", NotLoaded = "This didn't load. Check your connection, then try again.",
        Unsure = "The store didn't say whether that worked. Look at your tokens before you try again.";
    private const int Shop = 3, Tokens = 2, PlayerGift = 500, FreeGift = 1300; // the game's own numbers for where, with what and what for
    private const int InventionsAtOnce = 100, MostTags = 24, MostWished = 500, BigPage = 1600;
    private const float ListSeconds = 5, ItemSeconds = 1, WornSeconds = 2, KeptSeconds = 120, Patience = 8;
    private const double SliceMilliseconds = 7; // of the time for one picture on the screen

    private const OldStoreFilter Stars = OldStoreFilter.OneStar | OldStoreFilter.TwoStars | OldStoreFilter.ThreeStars | OldStoreFilter.FourStars | OldStoreFilter.FiveStars,
        Kinds = OldStoreFilter.Film | OldStoreFilter.Potions | OldStoreFilter.Food | OldStoreFilter.Boxes | OldStoreFilter.KoIcons | OldStoreFilter.HairDyes | OldStoreFilter.More
            | OldStoreFilter.Hats | OldStoreFilter.Hair | OldStoreFilter.Accessories | OldStoreFilter.Torso | OldStoreFilter.Gloves,
        Special = OldStoreFilter.Featured | OldStoreFilter.New | OldStoreFilter.Members | OldStoreFilter.Skins;

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly HashSet<string> _told = new(), _broken = new();

    private Action<string?>? _hears; // what the game says when something can't be tried on

    private OldStoreGame(OldWatchUi ui)
    {
        _ui = ui;
        _models = new(ui, text => _hears?.Invoke(text));
    }

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register() => OldMenusInGame.Add("store", ui => new OldStoreMenu(new OldStoreGame(ui)));

    private float Now => Plex.Now(_ui);

    // ── Me ──

    private readonly OldReading<OldStoreMe> _me = new(ItemSeconds);

    public OldStoreMe Me => _me.Get(Now, () => new()
    {
        Tokens = Or<long?>("tokens", null, () => OldGame.Maybe(OldGame.Static("DCFKEFHJAGC", "CELHNIHHGLJ", Tokens, null)) as long?),
        Plus = Or("membership", false, () => OldPlus.Member),
        PlusPercent = Or("the discount for members", 0, () => OldPlus.Percent),
        Junior = Or("my age", false, () => OldPlayers.Find(OldPlayers.Me)?.Junior == true),
        SeesCreations = Or("creations", false, () => OldGame.Static("JELENGCOCLA", "BIPMIENEACF") is true),
        InDorm = InDorm,
        BigWatch = OldMenusInGame.Page is { } page && _ui.SizeOf(page).Item1 > BigPage,
    }) ?? new();

    private static bool InDorm => Or("in my dorm", false, () => OldGame.Static("RecNet.Matchmaking", "get_IsInOwnDorm") is true);

    public int GiftLevel => Or("level for gifts", 15, () => Whole(OldGame.Static("DCFKEFHJAGC", "GMNKHBCJHFP")));

    private int? _level;

    public int? Level => _level ??= Or<int?>("level", GiftLevel, () =>
    {
        // Only the level of all it can load.
        var model = _models.Need("Me", "RRUI.Data.AccountModel", it => OldGame.Call(it, "Set", (int)OldPlayers.Me, false, false, true, false, false, false, false, false, false, false, false));
        if (model.Ready && model.Get("Progression") is { } to) return Whole(OldGame.Call(to, "NCFDGELBANL"));
        return model.Late ? GiftLevel : null; // whoever can't be asked isn't kept from it
    });

    // ── Everything the game sells ──

    /// <summary>One thing for sale: what stays the same about it, and what it
    /// was the last time somebody looked.</summary>
    private sealed class Row
    {
        public object It = null!, Drop = null!;
        public long Id;
        public string Name = "", About = "", Worn = "";
        public int Stars;
        public OldStoreFilter Is;
        public bool Wearable, Members, New, Consumable, Limited;
        public object? Avatar;
        public OldStoreItem? Now;
        public float Until;
    }

    private readonly List<Row> _rows = new();
    private readonly Dictionary<long, Row> _byId = new();
    private readonly Dictionary<OldStoreAsk, (float Until, OldStoreList<OldStoreItem> List)> _asked = new();
    /// <summary>Bought just now: the game knows once the box is open.</summary>
    private readonly HashSet<long> _bought = new();
    private List<object>? _toRead;
    private OldAnswer? _refresh;
    private (int Count, IntPtr First, IntPtr Last) _which;
    private bool _complete, _looked;
    private float _sliceAt, _began;
    private object? _sorts; // the game's own way to tell hats from gloves

    /// <summary>Reads on for a few milliseconds. True when all of it is there.</summary>
    private bool Catalog()
    {
        if (_sliceAt == Now || _broken.Contains("catalog")) return _complete;
        _sliceAt = Now;
        try
        {
            if (_refresh is null)
            {
                _refresh = new OldAnswer(OldGame.Static("DCFKEFHJAGC", "NBDOOIIIFDF", Shop)!);
                (_looked, _began) = (false, Now);
                if (!_complete && _toRead is null) Look(soon: true); // often it's there from before
            }
            if (!_looked && (_refresh.Done || Now - _began > Patience))
            {
                _looked = true;
                Look();
            }
            if (_toRead is null) return _complete;
            var clock = Stopwatch.StartNew();
            while (_rows.Count < _toRead.Count && clock.Elapsed.TotalMilliseconds < SliceMilliseconds) _rows.Add(Read(_toRead[_rows.Count]));
            if (_rows.Count < _toRead.Count) return false;
            _toRead = null;
            _byId.Clear();
            foreach (var row in _rows) _byId[row.Id] = row;
            _asked.Clear();
            _complete = true;
            Mod.Log.Msg($"[menus] store: {_rows.Count} items ({_rows.Count(r => r.Wearable)} to wear, {_rows.Count(r => r.Members)} for members), read in {Now - _began:0.0} s");
        }
        catch (Exception ex)
        {
            _broken.Add("catalog");
            Tripped("what's for sale", ex);
        }
        return _complete;
    }

    /// <summary>Whether what the game sells is something else than what we have.</summary>
    private void Look(bool soon = false)
    {
        var all = OldGame.Items(OldGame.Static("DCFKEFHJAGC", "LDJCLLKHBFN")).ToList();
        var which = all.Count == 0 ? default : (all.Count, Game.Pointer(all[0]), Game.Pointer(all[^1]));
        if (all.Count == 0 && soon) return;
        if (all.Count == 0 && _refresh is { Done: true, Failed: false }) { _complete = true; Mod.Log.Msg("[menus] store: the game sells nothing"); return; }
        if (all.Count == 0) { _broken.Add("catalog"); return; }
        if (_complete && which == _which) return;
        (_which, _complete, _toRead) = (which, false, all);
        _rows.Clear();
    }

    private Row Read(object it)
    {
        var drop = OldGame.Call(it, "HPCBLBNCIGO")!;
        var (worn, eaten) = (Words(drop, "IMGOJBPKHCP"), Words(drop, "EIOIGOKMJAP"));
        var kind = Whole(OldGame.Call(drop, "AEKKHPFBGOO"));
        var row = new Row
        {
            It = it,
            Drop = drop,
            Id = Whole(OldGame.Call(it, "BMCGEAEHOPD")),
            Name = Words(drop, "PAOFGLNLIOD"),
            About = Words(drop, "LOBHKLBAEAO"),
            Worn = worn,
            Stars = Whole(OldGame.Call(drop, "HLACMCFEFOH")) switch { 0 => 1, 10 => 2, 20 => 3, 30 => 4, 50 => 5, _ => 0 },
            Members = OldGame.Call(drop, "EBFMNHDGDDF") is true,
            Wearable = worn.Length > 0 && kind != 6,
            Consumable = eaten.Length > 0,
            Limited = OldGame.Call(it, "GPJDKONAAJP") is true,
        };
        row.New = Or("new items", false, () => OldGame.Call(Sorts, "FOGBGGODODE", (int)OldStoreFilter.New, it) is true);
        if (row.Stars > 0) row.Is |= (OldStoreFilter)((int)OldStoreFilter.OneStar << (row.Stars - 1));
        if (row.Members) row.Is |= OldStoreFilter.Members;
        if (OldGame.Call(it, "LIEOFALCEOE") is true) row.Is |= OldStoreFilter.Featured;
        if (row.New) row.Is |= OldStoreFilter.New;
        if (kind == 2) row.Is |= OldStoreFilter.Skins;
        if (kind == 6) row.Is |= OldStoreFilter.HairDyes;
        if (OldGame.Call(drop, "AIHENLFDBFH") is true) row.Is |= OldStoreFilter.Boxes;
        if (eaten.Length > 0) row.Is |= Or("kinds of consumables", OldStoreFilter.None, () => Whole(OldGame.Call(Sorts, "AKJJMMLADEM", drop)) switch
        {
            0 => OldStoreFilter.Film,
            2 or 3 => OldStoreFilter.Potions,
            4 => OldStoreFilter.Food,
            5 => OldStoreFilter.KoIcons,
            6 => OldStoreFilter.HairDyes,
            8 => OldStoreFilter.More,
            _ => OldStoreFilter.None,
        });
        if (row.Wearable) row.Is |= Or("kinds of clothing", OldStoreFilter.None, () => Whole(OldGame.Call(Sorts, "CJGGKEOKKGC", drop)) switch
        {
            0 => OldStoreFilter.Hats,
            2 or 20 => OldStoreFilter.Hair,
            3 or 10 or 100 or 102 or 103 => OldStoreFilter.Accessories,
            101 or 105 => OldStoreFilter.Torso,
            200 => OldStoreFilter.Gloves,
            _ => OldStoreFilter.None,
        });
        return row;
    }

    /// <summary>The model of the new page's lists, which never gets to load
    /// anything: it's only asked what is what.</summary>
    private object Sorts
    {
        get
        {
            if (_ui.Alive(_sorts)) return _sorts!;
            var node = _ui.NewNode(OldMenusInGame.Page ?? throw new InvalidOperationException("no menu is on show"), "Store kinds");
            _ui.Show(node, false);
            return _sorts = OldGame.Add(_ui.Go(node), "RRUI.Data.StoreItemListModel");
        }
    }

    /// <summary>What an item is right now: its price, whose it is, whether
    /// it's worn.</summary>
    private OldStoreItem State(Row row)
    {
        if (row.Now is { } known && Now < row.Until) return known;
        row.Until = Now + ItemSeconds;
        var (it, price) = (row.It, Price(row));
        var (owned, boxed) = (Owns(row), InBox(row));
        var sale = price is not null && OldGame.Call(it, "FFOCMDHBGCA", Tokens) is true;
        var was = price is null ? 0 : Convert.ToInt64(OldGame.Plain(OldGame.Call(it, "INPCAEIDNCP", Tokens)));
        return row.Now = new(row.Id, row.Name, row.Stars, price, null)
        {
            About = row.About,
            Was = was > price ? (int)was : null,
            // The game takes off both, first what members save.
            Discount = (sale, was > price && Me.Plus && Me.PlusPercent > 0) switch { (true, true) => "Rec Room Plus and sale", (true, _) => "Sale", (_, true) => "Rec Room Plus", _ => "" },
            SaleLeft = sale ? Or("end of a sale", null, () => Left(OldGame.Call(it, "KBKOECPGHGB", Tokens))) : null,
            Left = TimeLeft(row),
            MembersOnly = row.Members,
            Owned = owned && !boxed,
            InBox = boxed,
            Wearable = row.Wearable,
            Wished = _wished?.Contains(row.Id) == true,
            Trying = row.Wearable && !owned && !boxed && Me.InDorm && Wears(row),
        };
    }

    private static int? Price(Row row) => Convert.ToInt64(OldGame.Plain(OldGame.Call(row.It, "GCMHCGHIJPN", Tokens))) is >= 0 and var price ? (int)price : null;
    private bool Owns(Row row) => _bought.Contains(row.Id) || OldGame.Static("CENNKDPAAOA", "EEJKFKPAPAH", row.Drop) is true;

    private static bool InBox(Row row) => Or("what is in a gift box", false, () => OldGiftBoxes.Has(row.Drop));

    private static TimeSpan? TimeLeft(Row row) => row.Limited && OldGame.Call(row.It, "GEAKEKNOIHN") is { } left
        ? TimeSpan.FromTicks(Convert.ToInt64(OldGame.Call(left, "get_Ticks"))) : null;

    /// <summary>How long, from a Nullable of the game's. It arrives as a box
    /// around the time itself.</summary>
    private static TimeSpan? Left(object? time)
    {
        if (time is null) return null;
        var box = Game.Pointer(time);
        return Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(IL2CPP.il2cpp_object_get_class(box))) == "TimeSpan" ? TimeSpan.FromTicks(Marshal.ReadInt64(IL2CPP.il2cpp_object_unbox(box))) : null;
    }

    // ── Lists of items ──

    /// <summary>Items whose state is only looked at when they are shown.</summary>
    private sealed class Shelf : IReadOnlyList<OldStoreItem>
    {
        private readonly OldStoreGame _store;
        private readonly IReadOnlyList<Row> _on;
        public Shelf(OldStoreGame store, IReadOnlyList<Row> on) => (_store, _on) = (store, on);
        public int Count => _on.Count;
        public OldStoreItem this[int i] => _store.State(_on[i]);
        public IEnumerator<OldStoreItem> GetEnumerator() => _on.Select(_store.State).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public OldStoreList<OldStoreItem> Items(OldStoreAsk ask)
    {
        var complete = Catalog();
        if (_broken.Contains("catalog")) return new(null, Problem: "The store didn't load. Check your connection, then try again.");
        if (!complete) return new(null);
        if (ask.List == "worn") return new(Worn());
        if (ask.List.StartsWith("wishlist:", StringComparison.Ordinal)) return Wishlist(ask.List["wishlist:".Length..]);
        if (_asked.TryGetValue(ask, out var known) && Now < known.Until) return known.List;
        if (_asked.Count > 40) _asked.Clear();
        OldStoreList<OldStoreItem> list;
        try { list = new(new Shelf(this, Narrow(ask))); }
        catch (Exception ex)
        {
            Tripped("a list", ex);
            list = new(null, Problem: NotLoaded);
        }
        _asked[ask] = (Now + KeptSeconds, list);
        return list;
    }

    private IReadOnlyList<Row> Narrow(OldStoreAsk ask)
    {
        var (on, words) = (ask.Filters, ask.Words.Trim());
        IEnumerable<Row> rows = _rows.Where(row => InList(row, ask.List) && Fits(row, on));
        if (words.Length > 0) rows = rows.Where(row => row.Name.Contains(words, StringComparison.OrdinalIgnoreCase));
        rows = rows.Where(row => TimeLeft(row) is not { } left || left > TimeSpan.Zero);
        if ((on & OldStoreFilter.ForSale) != 0 != ((on & OldStoreFilter.Owned) != 0)) rows = rows.Where(row => Owns(row) == ((on & OldStoreFilter.Owned) != 0));
        var byName = StringComparer.CurrentCultureIgnoreCase;
        return (ask.Sort switch
        {
            OldStoreSort.NameAToZ => rows.OrderBy(row => row.Name, byName),
            OldStoreSort.NameZToA => rows.OrderByDescending(row => row.Name, byName),
            OldStoreSort.StarsHigh => rows.OrderByDescending(row => row.Stars).ThenBy(row => row.Name, byName),
            OldStoreSort.StarsLow => rows.OrderBy(row => row.Stars).ThenBy(row => row.Name, byName),
            OldStoreSort.CostHigh => rows.OrderByDescending(row => Price(row) ?? -1).ThenBy(row => row.Name, byName),
            OldStoreSort.CostLow => rows.OrderBy(row => Price(row) ?? int.MaxValue).ThenBy(row => row.Name, byName),
            _ => rows.OrderByDescending(row => row.New).ThenBy(row => row.Name, byName),
        }).ToList();
    }

    private static bool InList(Row row, string list) => list switch
    {
        "clothing" => row.Wearable,
        "other" => !row.Wearable,
        "featured" => (row.Is & OldStoreFilter.Featured) != 0 && !row.Members,
        "members" => row.Members,
        "new" => row.New,
        "fivestar" => row.Wearable && row.Stars == 5,
        "skins" => (row.Is & OldStoreFilter.Skins) != 0,
        "ko" => (row.Is & OldStoreFilter.KoIcons) != 0,
        "dyes" => (row.Is & OldStoreFilter.HairDyes) != 0,
        _ => true,
    };

    /// <summary>As the new page narrows it down: any of a group, but
    /// something of each group.</summary>
    private static bool Fits(Row row, OldStoreFilter on)
    {
        foreach (var group in new[] { Stars, Kinds, Special })
            if ((on & group) != 0 && (row.Is & on & group) == 0) return false;
        return true;
    }

    public OldStoreOne<OldStoreItem> Item(long id)
    {
        Wished();
        _ = Level; // giving it to someone needs that
        var complete = Catalog();
        if (_broken.Contains("catalog")) return new(null, NotLoaded);
        if (!complete) return new(null);
        if (!_byId.TryGetValue(id, out var row)) return new(null, "The store doesn't have this item any more.");
        try { return new(State(row)); }
        catch (Exception ex)
        {
            Tripped("an item", ex);
            return new(null, NotLoaded);
        }
    }

    // ── Wishlists ──

    private List<long>? _wished; // the newest first
    private OldAnswer? _wishes;
    private (string Whose, OldAnswer Asked, OldStoreList<OldStoreItem>? List)? _theirs;

    /// <summary>What is on my own wishlist, for the heart on an item's page.</summary>
    private void Wished()
    {
        if (_wished is not null || _broken.Contains("my wishlist")) return;
        try
        {
            _wishes ??= new OldAnswer(OldGame.Static("BPAIBFBKKCN", "ELPBIBPOBJF", (int)OldPlayers.Me)!);
            if (!_wishes.Done) return;
            if (Wishes(_wishes) is not { } list) { _broken.Add("my wishlist"); return; }
            _wished = list;
            foreach (var id in _wished) Again(id);
        }
        catch (Exception ex)
        {
            _broken.Add("my wishlist");
            Tripped("my wishlist", ex);
        }
    }

    /// <summary>The items on a wishlist the server sent; null if it didn't.</summary>
    private static List<long>? Wishes(OldAnswer from) => from.As(OldGame.ListOf(OldGame.Type("BFJNGMGONED"))) is { } list
        ? OldGame.Items(list).Select(wish => (long)Whole(OldGame.Call(wish, "BMCGEAEHOPD"))).Distinct().ToList() : null;

    public void Wish(long id, bool on, Action<string?> done) => Attempt(done, () =>
    {
        if (_wished is null) { done(_broken.Contains("my wishlist") ? "Your wishlist didn't load. Close the store and open it again." : "Your wishlist is still loading. Try again in a moment."); return; }
        if (on && _wished.Count >= MostWished) { done("Your wishlist is full. Take something off it first."); return; }
        Then(OldGame.Static("BPAIBFBKKCN", on ? "OOPPFFPOAFH" : "IBLKDCAIODF", (int)id)!, problem =>
        {
            if (problem is null)
            {
                _wished.Remove(id);
                if (on) _wished.Insert(0, id);
                Again(id);
            }
            done(problem);
        });
    });

    /// <summary>A wishlist as a page. The game's own model of it loads once
    /// and doesn't hear of changes, so this goes by the lists themselves.</summary>
    private OldStoreList<OldStoreItem> Wishlist(string whose)
    {
        if (whose == "me")
        {
            Wished();
            return _broken.Contains("my wishlist") ? new(null, Problem: NotLoaded) : _wished is null ? new(null) : new(OnShelf(_wished));
        }
        if (_broken.Contains("wishlist:" + whose)) return new(null, Problem: NotLoaded);
        try
        {
            if (_theirs?.Whose != whose) _theirs = (whose, new OldAnswer(OldGame.Static("BPAIBFBKKCN", "ELPBIBPOBJF", int.Parse(whose))!), null);
            var (_, asked, list) = _theirs!.Value;
            if (list is not null) return list;
            if (!asked.Done) return new(null);
            if (Wishes(asked) is { } wishes)
            {
                list = new(OnShelf(wishes));
                _theirs = (whose, asked, list);
                return list;
            }
        }
        catch (Exception ex) { Tripped("a wishlist", ex); }
        _broken.Add("wishlist:" + whose);
        _theirs = null;
        return new(null, Problem: NotLoaded);
    }

    /// <summary>Those the store still sells.</summary>
    private Shelf OnShelf(IEnumerable<long> ids) => new(this, ids.Select(id => _byId.GetValueOrDefault(id)).OfType<Row>().ToList());

    // ── What players made ──

    private readonly Dictionary<string, OldReading<object>> _lists = new();

    /// <summary>A list from one of the new page's models. A mistake in one
    /// costs only that list.</summary>
    private OldStoreList<TShown> Made<T, TShown>(string list, string type, Action<object> set, Func<object, T> read, Func<IReadOnlyList<T>, IReadOnlyList<TShown>> shown) where T : class
    {
        if (_broken.Contains(list)) return new(null, Problem: NotLoaded);
        if (!_lists.TryGetValue(list, out var reading)) _lists[list] = reading = new(ListSeconds);
        try
        {
            var there = reading.Get(Now, () =>
            {
                var model = _models.Need(list, type, set);
                if (model.Shown() is not { } items) return null;
                Tell(list, items.Count, model.Age);
                return shown(items.Select(read).ToList());
            });
            return there is IReadOnlyList<TShown> made ? new(made) : new(null, Problem: _models.Known(list)?.Failed == true ? NotLoaded : null);
        }
        catch (Exception ex)
        {
            _broken.Add(list);
            Tripped(list, ex);
            return new(null, Problem: NotLoaded);
        }
    }

    public OldStoreList<OldStoreInvention> Inventions(OldStoreAsk ask)
    {
        if (ask.List == "trial") return Trials();
        // Trending is a search for everything, which the game's model can't do without a search field.
        if (ask.List == "trending" || ask.List == "all" && (ask.Words.Length > 0 || ask.Tag.Length > 0)) return Found(ask);
        var source = ask.List switch { "subscriptions" => 4, "popular" => 5, "skins-featured" => 7, "skins-subscriptions" => 8, "skins-owned" => 9, _ => 6 };
        return Made("inventions " + source, "RRUI.Data.InventionListModel", it => OldGame.Set(it, "source", source), Invention, all => all);
    }

    private static OldStoreInvention Invention(object it) => new(Convert.ToInt64(OldGame.Plain(OldGame.Call(it, "FDANFCJIOOC"))), Words(it, "PBPGPHMFGHP"),
        (int)(OldGame.Maybe(OldGame.Call(it, "KIMEHCNCKDP")) as long? ?? 0), Image(it, "LBODOGDPCIG"), Maker(OldGame.Call(it, "DBPMOJHBJJO")), Whole(OldGame.Call(it, "DIOBGJLKJKI")));

    private static string Maker(object? id) => Or("makers", "", () => OldPlayers.Find(Whole(id))?.Name ?? "");

    public OldStoreList<OldStoreClothing> Clothing(OldStoreAsk ask)
    {
        var source = ask.List switch { "trending" => 3, "all" => 2, _ => 1 };
        var list = Made("clothing " + source, "RRUI.Data.CustomAvatarItemListModel", it => OldGame.Set(it, "source", source), it => new OldStoreClothing(
            OldGame.Call(OldGame.Call(it, "JNDOKABABBB")!, "ToString") as string ?? "", Words(it, "PBPGPHMFGHP"), Whole(OldGame.Call(it, "KIMEHCNCKDP")),
            Image(it, "BFMACPKMHKG"), Maker(OldGame.Call(it, "DPJMMBLGKGF"))), all => all);
        return ask.Words.Length == 0 || list.Items is null ? list : new(list.Items.Where(c => c.Name.Contains(ask.Words, StringComparison.OrdinalIgnoreCase)).ToList());
    }

    /// <summary>A search among all inventions, a page at a time.</summary>
    private sealed class Search
    {
        public OldStoreAsk For = null!;
        public readonly List<OldStoreInvention> Found = new();
        public List<object> Raw = new();
        public OldAnswer? Asked;
        public int Skip;
        public bool More = true, Failed, First = true;
        public float Since, NamesUntil;
    }

    private Search? _search;

    private OldStoreList<OldStoreInvention> Found(OldStoreAsk ask)
    {
        if (_search is not { } search || search.For != ask) { _search = search = new() { For = ask, Since = Now }; Next(search); }
        try
        {
            if (search.Asked is { Done: true } answer)
            {
                search.Asked = null;
                if (answer.As(OldGame.ListOf(OldGame.Type("IFJONDCAKKM"))) is { } came)
                {
                    var all = OldGame.Items(came).ToList();
                    search.More = all.Count >= InventionsAtOnce;
                    search.Skip += all.Count;
                    search.First = false;
                    // The server looks for one thing: the tag. The words go over what came.
                    search.Raw.AddRange(ask.Tag.Length == 0 || ask.Words.Length == 0 ? all : all.Where(it => Words(it, "PBPGPHMFGHP").Contains(ask.Words, StringComparison.OrdinalIgnoreCase)));
                    search.NamesUntil = 0;
                    Tell("invention search", all.Count, Now - search.Since);
                }
                else (search.Failed, search.More) = (true, false);
            }
            if (search.First) return new(null, Problem: search.Failed ? NotLoaded : null);
            if (Now >= search.NamesUntil) // the makers' names come later
            {
                search.NamesUntil = Now + ListSeconds;
                search.Found.Clear();
                search.Found.AddRange(search.Raw.Select(Invention));
            }
            return new(search.Found, search.More);
        }
        catch (Exception ex)
        {
            Tripped("the invention search", ex);
            search.Failed = search.First = true;
            return new(null, Problem: NotLoaded);
        }
    }

    private static void Next(Search search)
    {
        if (search.Asked is not null || !search.More) return;
        search.Failed = !Or("searching inventions", false, () =>
        {
            search.Asked = new OldAnswer(OldGame.Static("OEGFNFEAAGO", "CLLFIPCIKCB", search.For.Tag.Length > 0 ? search.For.Tag : search.For.Words, search.Skip, InventionsAtOnce)!);
            return true;
        });
        if (search.Failed) search.More = false;
    }

    public void LoadMore(string kind, OldStoreAsk ask)
    {
        if (kind == "inventions" && _search is { } search && search.For == ask) Next(search);
    }

    private readonly OldReading<IReadOnlyList<string>> _tags = new(600);
    private OldAnswer? _tagNames;

    public IReadOnlyList<string>? InventionTags => _tags.Get(Now, () => Or<IReadOnlyList<string>?>("invention tags", Array.Empty<string>(), () =>
    {
        _tagNames ??= new OldAnswer(OldGame.Static("OEGFNFEAAGO", "BIKFODODNPD")!);
        if (_tagNames.As(OldGame.ListOf(typeof(string))) is { } names)
            return OldGame.Items(names).OfType<string>().Select(name => name.TrimStart('#')).Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(MostTags).ToList();
        return _tagNames.Done ? Array.Empty<string>() : null;
    }));

    // ── Inventions on trial in this room ──

    private readonly OldReading<object> _trials = new(ItemSeconds);
    private readonly Dictionary<long, string> _trialKeys = new();

    private static object? TrialManager => OldGame.Static("RecRoom.Core.Creation.TrialInventionManager", "get_Instance");

    private OldStoreList<OldStoreInvention> Trials() => _trials.Get(Now, () => Or<object?>("inventions on trial", new OldStoreList<OldStoreInvention>(null, Problem: NotLoaded), () =>
    {
        _trialKeys.Clear();
        var found = new List<OldStoreInvention>();
        if (TrialManager is not { } manager || OldGame.Call(manager, "DoTrialsExist") is not true) return new OldStoreList<OldStoreInvention>(found);
        var type = OldGame.Type("RecRoom.Core.Creation.TrialInventionManager+IEOCDFOJMMH");
        var values = OldGame.Get(OldGame.Call(manager, "GetTrialInventionsRegistry")!, "Values")!;
        var all = Activator.CreateInstance(OldGame.ListOf(type), Game.As(values, OldGame.ListOf(type, "IEnumerable")))!;
        foreach (var record in OldGame.Items(all))
        {
            if (OldGame.Call(record, "BHBBIOHBBNF") is not { } it) continue;
            var invention = Invention(it);
            if (_trialKeys.TryAdd(invention.Id, OldGame.Call(record, "AFBICGIIBOG") as string ?? "")) found.Add(invention);
        }
        return new OldStoreList<OldStoreInvention>(found);
    })) as OldStoreList<OldStoreInvention> ?? new(null);

    public void RemoveTrial(long id, Action<string?> done) => Attempt(done, () =>
    {
        if (!_trialKeys.TryGetValue(id, out var key) || TrialManager is not { } manager) { done("It's gone from the room already."); return; }
        OldGame.Call(manager, "RequestDeleteTrialRecord", key);
        _trials.Again();
        done(null);
    });

    // ── Trying on ──

    private readonly List<Row> _worn = new(), _seenWorn = new();
    private int _wornAt;
    private float _wornUntil, _wornSlice;
    private bool _wornKnown;

    /// <summary>What I wear and don't own. All clothing has to be asked, so
    /// that goes a few at a time too.</summary>
    private IReadOnlyList<OldStoreItem>? Worn()
    {
        if (!InDorm) { _worn.Clear(); return Array.Empty<OldStoreItem>(); }
        if (Now >= _wornUntil && _wornSlice != Now)
        {
            _wornSlice = Now;
            var clock = Stopwatch.StartNew();
            for (; _wornAt < _rows.Count && clock.Elapsed.TotalMilliseconds < SliceMilliseconds / 2; _wornAt++)
                if (_rows[_wornAt] is { Wearable: true } row && Wears(row) && !Owns(row)) _seenWorn.Add(row);
            if (_wornAt >= _rows.Count)
            {
                _worn.Clear();
                _worn.AddRange(_seenWorn);
                _seenWorn.Clear();
                (_wornAt, _wornUntil, _wornKnown) = (0, Now + WornSeconds, true);
            }
        }
        return _wornKnown ? new Shelf(this, _worn.ToList()) : null;
    }

    private static bool Wears(Row row) => Or("what I wear", false, () =>
    {
        if (OldGame.Static("Player", "get_LocalPlayerExists") is not true || OldGame.Static("Player", "get_LocalPlayer") is not { } me || OldGame.Get(me, "PlayerAvatar") is not { } avatar) return false;
        row.Avatar ??= OldGame.Static("RecRoom.Avatars.Data.Runtime.AvatarItem", "GIJPCPDKHPO", row.Worn);
        return row.Avatar is not null && OldGame.Call(avatar, "IsWearing", row.Avatar, Nothing(OldGame.Type("Player+MFAHKHPOFOC"))) is true;
    });

    public void TryItem(long id, Action<string?> done) => Attempt(done, () =>
    {
        if (!_byId.TryGetValue(id, out var row)) { done(Trouble); return; }
        if (!InDorm) { done("You can only try on items in your dorm."); return; }
        _hears = done;
        _models.Forget("Try");
        var model = _models.Need("Try", "RRUI.Data.StoreItemModel", it => OldGame.Call(it, "Set", row.It));
        OldGame.Call(model.It, "TryStoreItem"); // on a computer screen it closes the watch, to show the player
        Again(id);
        (_wornAt, _wornUntil) = (0, 0);
        _seenWorn.Clear();
        done(null);
    });

    // ── Buying and giving ──

    /// <summary>One purchase at a time, whatever is pressed.</summary>
    private bool _buying;

    public bool Boxed { get; private set; }

    public void BuyItem(long id, int price, Action<string?> done) => Purchase(id, price, done, null,
        () => OldGame.Static("DCFKEFHJAGC", "GDBBAEKLOOP", Shop, Tokens, (int)id, (long)price, Nothing(typeof(long)))!);

    public void GiveItem(long id, int price, string to, string message, Action<string?> done) => Purchase(id, price, done, to,
        () => OldGame.Static("DCFKEFHJAGC", "MPPHLDFJNHI", Shop, Tokens, (int)id, (long)price, Nothing(typeof(long)), int.Parse(to), message, false, PlayerGift)!);

    private void Purchase(long id, int shown, Action<string?> done, string? to, Func<object> ask) => Attempt(done, () =>
    {
        if (_buying) { done("Another purchase isn't finished yet. Wait a moment."); return; }
        if (!_byId.TryGetValue(id, out var row)) { done("The store doesn't have this item any more."); return; }
        if (TimeLeft(row) is { } left && left <= TimeSpan.Zero || Price(row) is not { } price) { Again(id); done("This item is no longer for sale."); return; }
        // Never more or less than what the page said.
        if (price != shown) { Again(id); done($"The price is {price:N0} tokens now. If that's all right, try again."); return; }
        if (to is null && InBox(row)) { Again(id); done(OldStoreMenu.StillInBox); return; }
        if (to is null && Owns(row) && !row.Consumable) { Again(id); done("You own this already."); return; }
        var answer = new OldAnswer(ask());
        _buying = true;
        OldWaiting.Then(_ui, answer, end =>
        {
            _buying = false;
            string? problem;
            try { problem = Result(end, row, to is null); }
            catch (Exception ex)
            {
                Tripped("the answer to a purchase", ex);
                problem = Unsure;
            }
            Mod.Log.Msg($"[menus] store: {(to is null ? "bought" : "gave away")} an item for {price} tokens: {(problem is null ? "done" : "refused or unclear")}");
            Again(id);
            _asked.Clear();
            _me.Again();
            done(problem);
        });
    });

    /// <summary>What the store said. Null: it worked.</summary>
    private string? Result(OldAnswer? answer, Row row, bool forMe)
    {
        if (answer is null) return Unsure;
        if (answer.Failed) return Why(answer.Problem);
        var type = OldGame.Type("DCFKEFHJAGC+PurchaseBalanceUpdateResponseDTO`1").MakeGenericType(OldGame.Type("FFFIMAGLKEG+FHMABOHAEED"));
        if (answer.As(type) is not { } came || OldGame.Items(OldGame.Get(came, "BalanceUpdates")).FirstOrDefault() is not { } update) return Unsure;
        var code = Whole(OldGame.Call(update, "NLNMKGBFNFD"));
        if (code == 3) return forMe ? "You own this already, or it's in a gift box you haven't opened." : "They own this already, or it's in a gift box they haven't opened.";
        if (code != 0) return OldGame.Static("DCFKEFHJAGC", "PCILDBKAFPK", code, "item", "tokens") as string is { Length: > 0 } why ? why : Trouble;
        Or("the balance after a purchase", 0, () => { OldGame.Static("DCFKEFHJAGC", "GIGLEDAPAFD", Tokens); return 0; });
        if (!forMe) return null;
        if (!row.Consumable) _bought.Add(row.Id);
        // It's bought by now: without the box in the room it is still theirs.
        Boxed = Or("the gift box", false, () => OldGame.Items(OldGame.Call(update, "JJCGAFHHJGA")).FirstOrDefault() is { } box && OldGiftBoxes.Bring(box));
        if (!Boxed) Mod.Log.Warning("[menus] store: a purchase without a gift box");
        return null;
    }

    /// <summary>An empty Nullable. The game's wrappers don't take null for one.</summary>
    private static object Nothing(Type of) => OldGame.Nothing(of);

    // ── Friendotron ──

    private static DateTime _sentFree; // the server gives one gift a day to each player too
    private readonly OldReading<OldStoreFriendotron> _friendotron = new(ItemSeconds);

    public OldStoreOne<OldStoreFriendotron> Friendotron => new(_friendotron.Get(Now, () => Or<OldStoreFriendotron?>("Friendotron", new(_sentFree == DateTime.Today), () =>
    {
        var model = _models.Need("Friendotron", "RRUI.Data.FriendotronModel", _ => { });
        return new(_sentFree == DateTime.Today || OldGame.Get(model.It, "IsFriendotronUsable") is not true, Math.Max(1, Whole(OldGame.Call(model.It, "NICCNLIDCJL"))));
    })));

    public void SendFree(IReadOnlyList<string> to, string message, Action<string?> done) => Attempt(done, () =>
    {
        if (_buying) { done("Another gift isn't finished yet. Wait a moment."); return; }
        var answer = new OldAnswer(OldGame.Static("IMFFJDBAMJA", "IAFNBHLCCNI", OldGame.List(to.Select(int.Parse).ToArray()), message, FreeGift)!);
        _buying = true;
        OldWaiting.Then(_ui, answer, end =>
        {
            _buying = false;
            var problem = end is null ? "No answer came. Try again in a moment." : end.Failed ? Why(end.Problem) : null;
            if (problem is null) _sentFree = DateTime.Today;
            _friendotron.Again();
            done(problem);
        });
    });

    // ── People to give to ──

    public OldStoreList<OldStorePerson> People(string group)
    {
        var (list, source) = group == "nearby" ? ("people here", 3) : ("friends", 1);
        var all = Made(list, "RRUI.Data.AccountListModel", it =>
        {
            OldGame.Set(it, "includeJuniors", true);
            OldGame.Set(it, "includeOffline", true);
            OldGame.Set(it, "includeLocalPlayerPartyMembers", true);
            OldGame.Set(it, "sortCriteria", 8); // by name
            OldGame.Set(it, "Source", source); // starts it
        }, account => Person(OldPlayers.From(account)), people => people.Where(p => p.Id != $"{OldPlayers.Me}").ToList());
        return group != "close" || all.Items is null ? all : new(all.Items.Where(Close).ToList());
    }

    private static OldStorePerson Person(OldPlayer player) => new($"{player.Id}", player.Name, player.Picture, "@" + player.Username);

    private static bool Close(OldStorePerson person) => Or("close friends", false, () =>
        OldGame.Static("EEGNOHOELBG", "HEJAGBNBHFE", int.Parse(person.Id)) is { } relationship && OldGame.Call(relationship, "GCGMNABFLGL") is true);

    public OldStorePerson? Person(string id) => long.TryParse(id, out var number) && Or("a player", null, () => OldPlayers.Find(number)) is { } player ? Person(player) : null;

    // ── Pictures: the game has none, it draws its things in 3D ──

    private const int PictureSize = 256;

    private sealed class Drawing
    {
        public object Node = null!, Raw = null!, Imposter = null!;
        public long Id = -1;
        public bool Shown;
    }

    private readonly Dictionary<IntPtr, Drawing> _drawings = new();
    private float _drewAt;
    private object? _light;

    public bool DrawsItems => !_broken.Contains("pictures");

    public void DrawItem(object place, long id)
    {
        if (!DrawsItems) return;
        try
        {
            var key = Game.Pointer(place);
            if (!_drawings.TryGetValue(key, out var drawing) || !_ui.Alive(drawing.Node)) _drawings[key] = drawing = NewDrawing(place);
            if (drawing.Id == id)
            {
                if (!drawing.Shown && OldGame.Get(drawing.Raw, "texture") is { } texture && _ui.Alive(texture)) Show(drawing, true);
                return;
            }
            if (drawing.Shown) Show(drawing, false);
            // One begins at a time, so nothing stutters. On a page that isn't
            // on show yet it would never begin.
            if (_drewAt == Now || _ui.ActiveInScene.Invoke(_ui.Go(drawing.Node), null) is not true || !_byId.TryGetValue(id, out var row)) return;
            _drewAt = Now;
            drawing.Id = id;
            OldGame.Set(drawing.Raw, "texture", null); // the one before; a tile without a picture is better than with a wrong one
            OldGame.Call(drawing.Imposter, "Set", OldGame.As(OldGame.Static("OBEPOPBILKB", "EAKICDKABHM", row.Drop)!, "AOJLHHPJHEL"));
        }
        catch (Exception ex)
        {
            _broken.Add("pictures");
            Tripped("pictures of items", ex);
            foreach (var drawing in _drawings.Values.Where(d => _ui.Alive(d.Node))) _ui.Show(drawing.Node, false);
        }
    }

    private static void Show(Drawing drawing, bool on) => OldGame.Set(drawing.Raw, "enabled", drawing.Shown = on);

    private Drawing NewDrawing(object place)
    {
        // The game's part looks for its picture when it wakes up.
        var node = _ui.NewNode(place, "Item");
        _ui.Show(node, false);
        _ui.Fill(node);
        _ui.InFront(node); // on a tile it would be behind the button's face
        var raw = OldGame.Add(_ui.Go(node), "UnityEngine.UI.RawImage");
        OldGame.Set(raw, "raycastTarget", false); // presses go to the button below
        OldGame.Set(raw, "enabled", false);
        var imposter = OldGame.Add(_ui.Go(node), "ImposterRawImage");
        OldGame.Set(imposter, "rawImage", raw);
        OldGame.Set(imposter, "size", PictureSize);
        if (Light() is { } light) OldGame.Set(imposter, "imposterRenderConfig", light);
        _ui.Show(node, true);
        return new() { Node = node, Raw = raw, Imposter = imposter };
    }

    /// <summary>How the game lights such pictures, from one of its own pages.</summary>
    private object? Light()
    {
        if (_ui.Alive(_light)) return _light;
        return _light = Or<object?>("light for pictures", null, () =>
        {
            foreach (var one in OldGame.Items(OldGame.Static("UnityEngine.Resources", "FindObjectsOfTypeAll", Game.TypeOf(OldGame.Type("ImposterRawImage")))))
                if (OldGame.Get(OldGame.As(one, "ImposterRawImage"), "imposterRenderConfig") is { } light && _ui.Alive(light)) return light;
            Mod.Log.Msg("[menus] store: none of the game's pages says how to light its pictures");
            return null;
        });
    }

    // ── Housekeeping ──

    public void Reload(string kind)
    {
        _broken.Clear();
        _asked.Clear();
        if (kind is "items" or "item")
        {
            (_refresh, _sliceAt) = (null, 0);
            _theirs = null;
            if (_wished is null) _wishes = null;
        }
        if (kind == "inventions") _search = null;
        if (kind is "inventions" or "clothing") Forget(_lists.Keys.Where(list => list.StartsWith(kind, StringComparison.Ordinal)).ToArray());
        if (kind == "people") Forget("friends", "people here");
        if (kind == "friendotron") _models.Forget("Friendotron");
        _trials.Again();
        _friendotron.Again();
    }

    private void Forget(params string[] lists)
    {
        foreach (var list in lists)
        {
            _models.Forget(list);
            _lists.Remove(list);
        }
    }

    public void Close()
    {
        _models.Drop();
        foreach (var drawing in _drawings.Values.Where(d => _ui.Alive(d.Node))) Or("letting go of pictures", 0, () => { _ui.Remove(drawing.Node); return 0; });
        _drawings.Clear();
        _lists.Clear();
        _asked.Clear();
        _broken.Clear();
        // What the store sells stays; whether it changed is asked anew.
        (_refresh, _search, _wished, _wishes, _theirs, _hears) = (null, null, null, null, null, null);
        (_wornAt, _wornUntil, _wornKnown) = (0, 0, false);
        _seenWorn.Clear();
        _bought.RemoveWhere(id => _byId.TryGetValue(id, out var row) && Or("what I own", false, () => OldGame.Static("CENNKDPAAOA", "EEJKFKPAPAH", row.Drop) is true));
        foreach (var row in _rows) row.Until = 0;
        _me.Again();
        _friendotron.Again();
        _trials.Again();
    }

    /// <summary>So that a change shows at once.</summary>
    private void Again(long id)
    {
        if (_byId.TryGetValue(id, out var row)) row.Until = 0;
    }

    private static int Whole(object? number) => Convert.ToInt32(OldGame.Plain(number) ?? 0);
    private static string Words(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) as string ?? "";
    private static string? Image(object it, string getter) => Words(it, getter) is { Length: > 0 } name ? name : null;

    /// <summary>For what a page can do without.</summary>
    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("store: " + what, otherwise, read);

    /// <summary>Once per list, for the log. No names in there.</summary>
    private void Tell(string what, int count, float seconds)
    {
        if (_told.Add(what)) Mod.Log.Msg($"[menus] store: {what}: {count}, {seconds:0.0} s after asking");
    }

    private void Tripped(string what, Exception ex)
    {
        while (ex is System.Reflection.TargetInvocationException { InnerException: { } inner }) ex = inner;
        if (_told.Add("tripped over " + what)) Mod.Log.Warning($"[menus] store: {what}: {ex.GetType().Name}: {ex.Message}");
    }

    /// <summary>The server's words if they are meant for people.</summary>
    private static string Why(string problem) => problem.Length is > 0 and < 160 && problem.Contains(' ') && !problem.Contains("Exception") && !problem.Contains('{') ? problem : Trouble;

    /// <summary>Tells the page how a request of the game's ended.</summary>
    private void Then(object promise, Action<string?> done) =>
        OldWaiting.Then(_ui, new OldAnswer(promise), end => done(end is null ? "No answer came. Try again in a moment." : end.Failed ? Why(end.Problem) : null));

    /// <summary>A button that fails says so, and the page stays as it is.</summary>
    private static void Attempt(Action<string?> done, Action act)
    {
        try { act(); }
        catch (Exception ex)
        {
            while (ex is System.Reflection.TargetInvocationException { InnerException: { } inner }) ex = inner;
            Mod.Log.Warning($"[menus] store: a button failed: {ex.GetType().Name}: {ex.Message}");
            done(Trouble);
        }
    }
}
