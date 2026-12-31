// The wardrobe, from the game's own model of its "Customize" page.
//
// AvatarCustomizationModel makes every change: it dresses the player, keeps
// the steps for Undo, and the game saves by itself after each. What needs more
// than one call (a hat that has to know where it may sit, moving the eyes)
// has a model of its own that looks for that one above it, so those are put
// below it. The lists come from OutfitManager, one line for each color of a
// thing; here a thing with all its colors is one card.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed class OldWardrobeGame : IOldWardrobeData
{
    private const string Trouble = "That didn't work. Try again in a moment.", NotLoaded = "This didn't load. Check your connection, then try again.",
        OnlyInDorm = "You can only try things on in your dorm.", StillLoading = "Your avatar is still loading. Try again in a moment.";
    private const string Avatars = "NIHBBNBICPH", Manager = "RecRoom.Avatars.Outfit.OutfitManager", AvatarItem = "RecRoom.Avatars.Data.Runtime.AvatarItem",
        CustomId = "customAvatarItemId=";
    private const int Tokens = 2, Owned = 2, All = 3, CustomShirts = 105, LeftHand = 2, RightHand = 3; // the game's own numbers
    private const float ItemSeconds = 1, ListSeconds = 60, Patience = 10, Rests = 1.5f;

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly OldWardrobeFigure _figure;
    private readonly OldWardrobeDrawings _drawings;

    public Action<string>? Says { get; set; }

    public OldWardrobeGame(OldWatchUi ui)
    {
        _ui = ui;
        _models = new(ui, text => Says?.Invoke(text));
        (_figure, _drawings) = (new(ui), new(ui));
    }

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register() => OldMenusInGame.Add("wardrobe", ui => new OldWardrobeMenu(new OldWardrobeGame(ui)));

    private float Now => Plex.Now(_ui);

    // ── The player ──

    private readonly OldReading<OldWardrobeMe> _me = new(ItemSeconds);
    private object? _manager;
    private float _managerAt;

    private static object? Avatar => OldGame.Static(Avatars, "DIENBCLOAIH");
    private static bool InDorm => Or("in my dorm", false, () => OldGame.Static("RecNet.Matchmaking", "get_IsInOwnDorm") is true);

    private object? Outfits()
    {
        if (_ui.Alive(_manager)) return _manager;
        if (Now < _managerAt) return null;
        _managerAt = Now + 1;
        return _manager = OldGame.Static("UnityEngine.Object", "FindObjectOfType", Game.TypeOf(OldGame.Type(Manager))) is { } found ? OldGame.As(found, Manager) : null;
    }

    public string? Problem => Or<string?>("my avatar", NotLoaded, () => Avatar is null || Outfits() is null ? "Your avatar isn't here yet. Wait a moment, then try again." : null);

    public OldWardrobeMe Me => _me.Get(Now, () => new()
    {
        Tokens = Or<long?>("tokens", null, () => OldGame.Maybe(OldGame.Static("DCFKEFHJAGC", "CELHNIHHGLJ", Tokens, null)) as long?),
        Plus = Or("membership", false, () => OldPlus.Member),
        SeesCreations = Or("creations", false, () => OldGame.Static("JELENGCOCLA", "BIPMIENEACF") is true),
        InDorm = InDorm,
        CustomizerIsOut = Or("the customizer", false, () => CustomizerIsOut),
        Trying = Or<OldWardrobeTrying?>("what is tried on", null, Trying),
    }) ?? new();

    private static OldWardrobeTrying? Trying()
    {
        if (Avatar is not { } me || OldGame.Call(me, "ODPJFMEMAPP") is not true) return null;
        var entries = OldGame.Items(OldGame.Call(me, "ANODKPHFCFH")).ToList();
        var (now, was) = (entries.Sum(e => Price(e) ?? 0), entries.Sum(e => Was(e) ?? 0));
        return new(Math.Max(1, entries.Count), now) { Was = was > now ? was : null };
    }

    public string? NameOf(string account) => long.TryParse(account, out var id) ? Or("a player", null, () => OldPlayers.Find(id)?.Name) : null;

    // ── The model that changes things, and those below it ──

    /// <summary>A model below another one. The kit gives each a node next to
    /// the others, but these look for theirs in what they are in.</summary>
    private sealed record Part(OldModel Model, object Node)
    {
        public object It => Model.It;
        public bool Ready => Model.Alive && Model.Age > 0.3f && Model.Ready && OldGame.Get(It, "IsRefreshing") is not true;
    }

    private float _lookedAt;

    /// <summary>Null until it has the player's avatar.</summary>
    private object? Look()
    {
        var look = _models.Need("Look", "RRUI.Data.AvatarCustomizationModel", _ => { }).It;
        var has = OldGame.Get(look, "Avatar");
        if (Now < _lookedAt) return has is null ? null : look;
        _lookedAt = Now + 1;
        if (Avatar is not { } mine) return null;
        if (has is null || Game.Pointer(has) != Game.Pointer(mine)) OldGame.Call(look, "SetAvatarReference", mine);
        return look;
    }

    private Part Below(object look, string name, string type, Action<object> set)
    {
        var node = _ui.NewNode(OldGame.Get(look, "transform")!, name);
        try
        {
            var it = OldGame.Add(_ui.Go(node), type);
            set(it);
            return new(new(_ui, it), node);
        }
        catch
        {
            _ui.Remove(node);
            throw;
        }
    }

    private void Remove(ref Part? part)
    {
        if (part is not null && _ui.Alive(part.Node)) _ui.Remove(part.Node);
        part = null;
    }

    private static Action<object> Pointed(string id, int kind, int side) => it => OldGame.Call(it, "Set", id, kind, side, 0);

    /// <summary>Changes something about the player. It's saved by the game,
    /// and that is looked after.</summary>
    private void Change(Action<string?> done, Func<object, string?> act) => Attempt(done, () =>
    {
        if (Look() is not { } look) { done(StillLoading); return; }
        OldWardrobeSaving.Before();
        var problem = act(look);
        if (problem is null) OldWardrobeSaving.After(_ui, text => Says?.Invoke(text));
        Again();
        done(problem);
    });

    private void Change(Action<object> act) => Change(problem => { if (problem is not null) Says?.Invoke(problem); }, look => { act(look); return null; });

    /// <summary>So that a change shows at once.</summary>
    private void Again()
    {
        _me.Again();
        _wornNow.Again();
        _settings.Again();
        _moves.Clear();
        foreach (var row in _rows.Values) row.Until = 0;
    }

    // ── Things to wear ──

    /// <summary>One thing in one color.</summary>
    private sealed class Row
    {
        public string Id = "", Name = "", Creation = "";
        public object? Entry, Avatar; // the game's line about it, and the thing itself
        public OldWardrobeSlot? Slot;
        public int Stars;
        public string? Picture;
        public OldWardrobeItem? Now;
        public float Until;
    }

    /// <summary>A thing with all its colors.</summary>
    private sealed class Group
    {
        public readonly List<string> Ids = new();
        public string Shown = "";
        public float Until;
        public Dictionary<string, (string Name, string Color)>? Names;
    }

    private sealed class Listing
    {
        public OldAnswer? Asked;
        public float Since;
        public IReadOnlyList<Group>? Groups;
        public string? Problem;
    }

    private readonly Dictionary<string, Row> _rows = new();
    private readonly Dictionary<string, Group> _groups = new(); // with all colors, whoever owns them
    private readonly Dictionary<(OldWardrobeSlot Slot, OldWardrobeSort Sort, bool OwnedOnly, string Words), Listing> _lists = new();

    private static OldWardrobeSlot? SlotOf(object data) => OldGame.Get(data, "IsUGCItem") is true ? OldWardrobeSlot.CustomShirt : Whole(OldGame.Get(data, "OutfitType")) switch
    {
        0 => OldWardrobeSlot.Hat,
        2 => OldWardrobeSlot.Hair,
        3 => OldWardrobeSlot.Earrings,
        10 => OldWardrobeSlot.Glasses,
        20 => OldWardrobeSlot.Beard,
        100 => OldWardrobeSlot.Shoulder,
        101 => OldWardrobeSlot.Shirt,
        102 => OldWardrobeSlot.Belt,
        103 => OldWardrobeSlot.Neck,
        CustomShirts => OldWardrobeSlot.CustomShirt,
        200 => OldWardrobeSlot.BothHands,
        _ => null, // legs and feet: the new page has no place for them either
    };

    private static int KindOf(OldWardrobeSlot slot) => slot switch
    {
        OldWardrobeSlot.Hat => 0,
        OldWardrobeSlot.Hair => 2,
        OldWardrobeSlot.Earrings => 3,
        OldWardrobeSlot.Glasses => 10,
        OldWardrobeSlot.Beard => 20,
        OldWardrobeSlot.Shoulder => 100,
        OldWardrobeSlot.Shirt => 101,
        OldWardrobeSlot.Belt => 102,
        OldWardrobeSlot.Neck => 103,
        OldWardrobeSlot.CustomShirt => CustomShirts,
        _ => 200,
    };

    private static readonly OldWardrobeSlot[] Places =
    {
        OldWardrobeSlot.Hat, OldWardrobeSlot.Glasses, OldWardrobeSlot.Earrings, OldWardrobeSlot.Hair, OldWardrobeSlot.Beard, OldWardrobeSlot.Shirt,
        OldWardrobeSlot.CustomShirt, OldWardrobeSlot.Shoulder, OldWardrobeSlot.Neck, OldWardrobeSlot.Belt, OldWardrobeSlot.BothHands,
    };

    /// <summary>The same for all colors of a thing: what stands before the
    /// first comma, or a custom shirt's own number.</summary>
    private static string KeyOf(string id)
    {
        var custom = id.IndexOf(CustomId, StringComparison.Ordinal);
        if (custom >= 0) return id[custom..].Split('&')[0];
        var comma = id.IndexOf(',');
        return comma < 0 ? id : id[..comma];
    }

    private Row RowOf(string id)
    {
        if (!_rows.TryGetValue(id, out var row)) _rows[id] = row = new() { Id = id };
        if (row.Entry is not null || Outfits() is not { } outfits) return row;
        // What somebody else wears may not be in the game's lists.
        var entry = OldGame.Call(outfits, "GetBrowsableAvatarItemByDesc", id);
        if (entry is null && row.Avatar is not null) return row;
        row.Entry = entry;
        row.Avatar = entry is not null ? OldGame.Call(entry, "EMMCFCIBEPG") : OldGame.Static(AvatarItem, "GIJPCPDKHPO", id);
        var about = entry is null ? null : OldGame.Call(entry, "CKAJNPHNEBK");
        if (row.Avatar is null || OldGame.Get(row.Avatar, "AvatarItemData") is not { } data) return row;
        row.Slot = SlotOf(data);
        row.Name = about is not null && OldGame.Get(about, "FriendlyName") is string { Length: > 0 } name ? name : (OldGame.Get(data, "Name") as string ?? "").Replace('_', ' ').Trim();
        row.Stars = about is null || row.Slot == OldWardrobeSlot.CustomShirt ? 0 : Whole(OldGame.Get(about, "Rarity")) switch { 0 => 1, 10 => 2, 20 => 3, 30 => 4, 50 => 5, _ => 0 };
        if (row.Slot != OldWardrobeSlot.CustomShirt) return row;
        // Only what players made has a picture of its own.
        row.Picture = about is not null && OldGame.Get(about, "ThumbnailFilename") is string { Length: > 0 } picture ? picture : null;
        row.Creation = KeyOf(id) is var key && key.StartsWith(CustomId, StringComparison.Ordinal) ? key[CustomId.Length..] : "";
        return row;
    }

    /// <summary>A thing as it is now. Null if the game doesn't know it.</summary>
    private OldWardrobeItem? State(string id)
    {
        var row = RowOf(id);
        if (row.Slot is not { } slot) return null;
        if (row.Now is { } known && Now < row.Until) return known;
        row.Until = Now + ItemSeconds;
        var group = _groups.GetValueOrDefault(KeyOf(id));
        var (name, color) = group is { Ids.Count: > 1 } ? Named(group).GetValueOrDefault(id, (row.Name, "")) : (row.Name, "");
        var entry = row.Entry is null ? null : OldGame.Call(row.Entry, "KNJIKPNDEMK");
        var worn = WornNow().Any(w => w.Id == id);
        var (owned, price, was) = (Owns(row), entry is null ? null : Price(entry), entry is null ? null : Was(entry));
        return row.Now = new(id, name, slot, row.Picture)
        {
            Color = color,
            Colors = group?.Ids.Count ?? 1,
            Stars = row.Stars,
            Owned = owned,
            Worn = worn,
            Price = price,
            PercentOff = was > price && price is { } now ? (int)Math.Round(100.0 * (was.Value - now) / was.Value) : 0,
            MembersOnly = entry is not null && OldGame.Call(entry, "HPCBLBNCIGO") is { } drop && OldGame.Call(drop, "EBFMNHDGDDF") is true,
            StoreId = entry is null ? 0 : Whole(OldGame.Call(entry, "BMCGEAEHOPD")),
            CanAdjust = worn && slot == OldWardrobeSlot.Hat && HatMoves,
            Creation = row.Creation,
        };
    }

    private static bool Owns(Row row) => row.Entry is not null && OldGame.Call(row.Entry, "ELMPCNEKHHN") is true;

    private static int? Price(object entry) => OldGame.Plain(OldGame.Call(entry, "GCMHCGHIJPN", Tokens)) is { } price && Convert.ToInt64(price) is >= 0 and var tokens ? (int)tokens : null;
    /// <summary>Before a sale and what members save; as much as now without either.</summary>
    private static int? Was(object entry) => OldGame.Plain(OldGame.Call(entry, "INPCAEIDNCP", Tokens)) is { } was && Convert.ToInt64(was) is >= 0 and var tokens ? (int)tokens : Price(entry);

    /// <summary>The game has one name for thing and color, such as "Top Hat
    /// (Red)". What all colors begin with is the thing.</summary>
    private Dictionary<string, (string Name, string Color)> Named(Group group)
    {
        if (group.Names is { } known) return known;
        var words = group.Ids.ToDictionary(id => id, id => RowOf(id).Name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var first = words.Values.First();
        var same = 0;
        while (same < first.Length && words.Values.All(w => w.Length > same && string.Equals(w[same], first[same], StringComparison.OrdinalIgnoreCase))) same++;
        var name = string.Join(' ', first.Take(same)).TrimEnd(' ', '-', ':', ',', '(');
        return group.Names = words.ToDictionary(w => w.Key, w => name.Length == 0 ? (string.Join(' ', w.Value), "") : (name, string.Join(' ', w.Value.Skip(same)).Trim(' ', '(', ')', '-', ':', ',')));
    }

    private sealed class Shelf : IReadOnlyList<OldWardrobeItem>
    {
        private readonly IReadOnlyList<object> _on;
        private readonly Func<object, OldWardrobeItem> _state;
        public Shelf(IReadOnlyList<object> on, Func<object, OldWardrobeItem> state) => (_on, _state) = (on, state);
        public int Count => _on.Count;
        public OldWardrobeItem this[int i] => _state(_on[i]);
        public IEnumerator<OldWardrobeItem> GetEnumerator() => _on.Select(_state).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static OldWardrobeItem Unknown(string id) => new(id, "Something", OldWardrobeSlot.Everything, null) { Owned = false };

    /// <summary>The color that stands for a thing: the one that's worn, else one that's owned.</summary>
    private OldWardrobeItem Shown(Group group)
    {
        if (group.Ids.Count > 1 && (group.Shown.Length == 0 || Now >= group.Until))
        {
            group.Until = Now + ItemSeconds;
            var worn = WornNow();
            group.Shown = group.Ids.Find(id => worn.Any(w => w.Id == id)) ?? group.Ids.Find(id => Owns(RowOf(id))) ?? group.Ids[0];
        }
        var shown = group.Shown.Length > 0 ? group.Shown : group.Ids[0];
        return State(shown) ?? Unknown(shown);
    }

    public OldWardrobeList<OldWardrobeItem> Items(OldWardrobeAsk ask)
    {
        if (ask.Of.Length > 0) return Of(ask.Of);
        if (ask.Slot is OldWardrobeSlot.LeftHand or OldWardrobeSlot.RightHand) ask = ask with { Slot = OldWardrobeSlot.BothHands };
        var list = List(ask.Slot, ask.Sort, ask.OwnedOnly, ask.Words);
        // How many colors there are, not how many are owned.
        if (list.Groups is not null && ask.OwnedOnly && ask.Slot != OldWardrobeSlot.Everything) List(ask.Slot, OldWardrobeSort.Featured, false, "");
        return new(list.Groups is { } groups ? new Shelf(groups, group => Shown((Group)group)) : null, Problem: list.Problem);
    }

    public void LoadMore(OldWardrobeAsk ask) { } // the game hands over the whole list

    private Listing List(OldWardrobeSlot slot, OldWardrobeSort sort, bool ownedOnly, string words)
    {
        var key = (slot, sort, ownedOnly, words);
        if (_lists.TryGetValue(key, out var list) && (list.Groups is null || Now - list.Since < ListSeconds)) { if (list.Asked is null) return list; }
        else
        {
            if (_lists.Count > 40) _lists.Clear();
            _lists[key] = list = new() { Since = Now, Groups = list?.Groups };
        }
        try
        {
            if (list.Asked is null)
            {
                if (Outfits() is not { } outfits) { list.Problem = NotLoaded; return list; }
                var filter = ownedOnly ? Owned : All;
                foreach (var place in slot == OldWardrobeSlot.Everything ? Places : new[] { slot })
                    if (place != OldWardrobeSlot.CustomShirt || slot == place || Me.SeesCreations) filter |= Whole(OldGame.Static("LFHFFCPAAHB", "BHDEFHHNMJF", KindOf(place)));
                var order = sort switch
                {
                    OldWardrobeSort.NameAToZ => 1,
                    OldWardrobeSort.NameZToA => 11,
                    OldWardrobeSort.StarsHigh => 13,
                    OldWardrobeSort.StarsLow => 3,
                    OldWardrobeSort.PriceLow => 4,
                    OldWardrobeSort.PriceHigh => 14,
                    _ => 2,
                };
                // The game looks for one piece of text; the other words are looked for below.
                var longest = Split(words).OrderByDescending(w => w.Length).FirstOrDefault() ?? "";
                list.Asked = new OldAnswer(OldGame.Call(outfits, "GetFilteredAvatarItemDescs", longest, true, order, filter)!);
            }
            if (!list.Asked.Done && Now - list.Since < Patience) return list;
            var answer = list.Asked;
            list.Asked = null;
            if (answer.As(OldGame.ListOf(typeof(string), "IReadOnlyList")) is not { } came) { if (list.Groups is null) list.Problem = NotLoaded; return list; }
            var ids = OldGame.Items(came).OfType<string>();
            if (Split(words) is { Length: > 1 } all) ids = ids.Where(id => RowOf(id).Name is var name && all.All(w => name.Contains(w, StringComparison.OrdinalIgnoreCase)));
            var groups = new Dictionary<string, Group>();
            var ordered = new List<Group>();
            foreach (var id in ids)
            {
                var of = KeyOf(id);
                if (!groups.TryGetValue(of, out var group)) { groups[of] = group = new(); ordered.Add(group); }
                group.Ids.Add(id);
            }
            if (!ownedOnly && words.Length == 0)
                foreach (var (of, group) in groups) _groups[of] = group;
            foreach (var row in _rows.Values) row.Until = 0;
            list.Groups = ordered;
            Tell($"{slot}{(ownedOnly ? ", mine" : "")}", $"{ordered.Count} things in {groups.Values.Sum(g => g.Ids.Count)} colors");
        }
        catch (Exception ex)
        {
            list.Asked = null;
            list.Problem = NotLoaded;
            Tripped("a list of clothes", ex);
        }
        return list;
    }

    private static string[] Split(string words) => words.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public OldWardrobeList<OldWardrobeItem> ColorsOf(string id)
    {
        if (RowOf(id).Slot is not { } slot) return new(null, Problem: "This couldn't be found any more.");
        var list = List(slot, OldWardrobeSort.Featured, false, "");
        if (list.Groups is null) return new(null, Problem: list.Problem);
        var ids = _groups.TryGetValue(KeyOf(id), out var group) ? group.Ids : new List<string> { id };
        return new(new Shelf(ids, one => State((string)one) ?? Unknown((string)one)));
    }

    public OldWardrobeItem? Item(string id) => Or("a thing", null, () => State(id));

    private readonly Dictionary<string, OldReading<List<string>>> _others = new();

    /// <summary>What another player wears, while they're in the same room.</summary>
    private OldWardrobeList<OldWardrobeItem> Of(string account)
    {
        if (!int.TryParse(account, out var id)) return new(Array.Empty<OldWardrobeItem>());
        var name = "outfit " + account;
        if (!_others.TryGetValue(account, out var reading)) _others[account] = reading = new(ItemSeconds * 2);
        return Or<OldWardrobeList<OldWardrobeItem>>("somebody's outfit", new(null, Problem: NotLoaded), () =>
        {
            var ids = reading.Get(Now, () => _models.Need(name, "RRUI.Data.BrowsableAvatarItemListModel", it => OldGame.Call(it, "Set", id)).Shown()?
                .Select(entry => OldGame.Call(OldGame.Call(entry, "EMMCFCIBEPG")!, "BNOFKOHJFEJ") as string ?? "").Where(one => one.Length > 0 && RowOf(one).Slot is not null).Distinct().ToList());
            if (ids is null) return new(null, Problem: _models.Known(name)?.Failed == true ? NotLoaded : null);
            return new(new Shelf(ids, one => State((string)one) ?? Unknown((string)one)));
        });
    }

    // ── What is worn ──

    private sealed record Wearing(string Id, OldWardrobeSlot Slot, int BodyPart, object Item);

    private readonly OldReading<List<Wearing>> _wornNow = new();

    private List<Wearing> WornNow() => _wornNow.Get(Now, () => Or("what I wear", new List<Wearing>(), () =>
    {
        var worn = new List<Wearing>();
        if (Avatar is not { } me) return worn;
        foreach (var one in OldGame.Items(OldGame.Call(me, "NLGCNDMLACA")))
        {
            if (OldGame.Get(one, "IsDefaultUnknownAvatarItem") is true || OldGame.Get(one, "IsTeamItem") is true) continue;
            if (OldGame.Get(one, "AvatarItem") is not { } item || OldGame.Get(item, "AvatarItemData") is not { } data || SlotOf(data) is not { } slot) continue;
            var part = Whole(OldGame.Get(one, "BodyPart"));
            if (slot == OldWardrobeSlot.BothHands) slot = part == LeftHand ? OldWardrobeSlot.LeftHand : OldWardrobeSlot.RightHand;
            if (OldGame.Call(item, "BNOFKOHJFEJ") is string { Length: > 0 } id) worn.Add(new(id, slot, part, item));
        }
        return worn;
    })) ?? new();

    public OldWardrobeItem? Worn(OldWardrobeSlot slot)
    {
        if (slot == OldWardrobeSlot.BothHands)
        {
            var (left, right) = (In(OldWardrobeSlot.LeftHand), In(OldWardrobeSlot.RightHand));
            return left == right && left is not null ? Item(left) : null;
        }
        return In(slot) is { } id ? Item(id) : null;

        string? In(OldWardrobeSlot at) => WornNow().Find(w => w.Slot == at)?.Id;
    }

    /// <summary>Something on its way onto the player: the game first loads
    /// it, to know where it sits.</summary>
    private sealed record Putting(Part Part, string Id, Action<string?> Done);

    private Putting? _putting;

    public void Wear(string id, OldWardrobeSlot slot, Action<string?> done) => Attempt(done, () =>
    {
        var row = RowOf(id);
        if (row.Entry is not null && !Owns(row) && !InDorm) { done(OnlyInDorm); return; }
        if (Look() is not { } look) { done(StillLoading); return; }
        StopPutting();
        var place = slot is OldWardrobeSlot.Everything ? row.Slot ?? slot : slot;
        var side = place switch { OldWardrobeSlot.LeftHand => 0, OldWardrobeSlot.RightHand => 2, _ => 1 };
        _putting = new(Below(look, "Putting on", "RRUI.Data.OutfitItemModel", Pointed(id, KindOf(place), side)), id, done);
    });

    private void PutOn()
    {
        if (_putting is not { } putting) return;
        var it = putting.Part.It;
        if (!putting.Part.Model.Alive) { StopPutting(); return; }
        if (!putting.Part.Ready)
        {
            if (putting.Part.Model.Age > Patience) { StopPutting(); putting.Done("It didn't load. Try again in a moment."); }
            return;
        }
        Change(putting.Done, _ =>
        {
            if (OldGame.Get(it, "BrowsableAvatarItem") is not { } entry) return "This couldn't be found any more.";
            if (OldGame.Call(entry, "ELMPCNEKHHN") is not true && !InDorm) return OnlyInDorm;
            OldGame.Call(it, "EquipItem");
            return null;
        });
        StopPutting();
    }

    private void StopPutting()
    {
        var part = _putting?.Part;
        _putting = null;
        Remove(ref part);
    }

    private (string Id, float Since, Action<string?> Done)? _creation;

    public void WearCreation(string id, Action<string?> done)
    {
        if (!Guid.TryParse(id, out _)) { done("This link doesn't lead to a piece of clothing."); return; }
        _creation = (id, Now, done);
    }

    /// <summary>A custom shirt is known by its number elsewhere; what the
    /// wardrobe calls it has its color in it too.</summary>
    private void LookForCreation()
    {
        if (_creation is not { } wanted) return;
        Attempt(problem => { _creation = null; wanted.Done(problem); }, () =>
        {
            var name = "shirt " + wanted.Id;
            var model = _models.Need(name, "RRUI.Data.CustomAvatarItemStoreModel", it => OldGame.Call(it, "Set", OldGame.Static("Il2CppSystem.Guid", "Parse", wanted.Id), true, 0, null, Nothing(typeof(int))));
            if (model.Ready && model.Get("CustomAvatarItem") is { } made)
            {
                _creation = null;
                var item = OldGame.Static(AvatarItem, "ABBNFDLHFLH", made);
                if (item is not null && OldGame.Call(item, "BNOFKOHJFEJ") is string { Length: > 0 } id) Wear(id, OldWardrobeSlot.CustomShirt, wanted.Done);
                else wanted.Done("This couldn't be found any more.");
            }
            else if (model.Failed || model.Late)
            {
                _creation = null;
                wanted.Done("This piece of clothing couldn't be loaded. It may be gone, or its creator keeps it private.");
            }
        });
    }

    public void TakeOff(string id, OldWardrobeSlot slot, Action<string?> done) => Change(done, look =>
    {
        var off = WornNow().Where(w => w.Id == id && (slot is not (OldWardrobeSlot.LeftHand or OldWardrobeSlot.RightHand) || w.Slot == slot)).ToList();
        var me = Avatar!;
        var went = false;
        foreach (var one in off) went |= OldGame.Call(me, "CPAMCJOOLDP", one.Item, one.BodyPart, false) is true;
        if (went) OldGame.Call(look, "AddUndoStack");
        return went || off.Count == 0 ? null : "This can't be taken off right now.";
    });

    // ── Colors ──

    private sealed record Paint(object It, string Id, int Rgb, bool Owned, int? Price, long StoreId);

    private readonly Dictionary<string, (float Until, List<Paint> All)> _paints = new();
    private readonly Dictionary<OldWardrobeDye, (List<Paint> From, string Worn, List<OldWardrobeColor> List)> _colors = new();

    public OldWardrobeList<OldWardrobeColor> Colors(OldWardrobeDye dye) => Or<OldWardrobeList<OldWardrobeColor>>("colors", new(null, Problem: NotLoaded), () =>
    {
        if (Outfits() is not { } outfits || Avatar is not { } me) return new(null);
        var vault = dye == OldWardrobeDye.Skin ? "SkinColorVault" : "HairColorVault";
        if (!_paints.TryGetValue(vault, out var paints) || Now >= paints.Until)
            _paints[vault] = paints = (Now + ListSeconds / 4, OldGame.Items(OldGame.Get(OldGame.Get(outfits, vault)!, "Colors")).Select(PaintOf).OfType<Paint>().ToList());
        var on = OldGame.Call(me, dye switch
        {
            OldWardrobeDye.Skin => "LLKDPNDHJPG",
            OldWardrobeDye.Hair => "IJBONCJGBJK",
            OldWardrobeDye.HairHighlight => "BDCGOCNMAHB",
            OldWardrobeDye.Beard => "PLCFNLGEKKL",
            _ => "BECBGLAIFBL",
        });
        var worn = on is not null && OldGame.Get(on, "CAFBEHICDEB") is { } color ? OldGame.Get(color, "GuidString") as string ?? "" : "";
        if (!_colors.TryGetValue(dye, out var list) || !ReferenceEquals(list.From, paints.All) || list.Worn != worn)
            _colors[dye] = list = (paints.All, worn, paints.All.Select(p => new OldWardrobeColor(p.Id, p.Rgb) { Owned = p.Owned, Worn = p.Id == worn, Price = p.Price, StoreId = p.StoreId }).ToList());
        return new(list.List);
    });

    private static Paint? PaintOf(object it)
    {
        if (OldGame.Get(it, "CAFBEHICDEB") is not { } color || OldGame.Get(color, "GuidString") is not string { Length: > 0 } id) return null;
        var rgb = OldGame.Get(color, "Color")!;
        int Of(string part) => (int)Math.Clamp(Number(rgb, part) * 255 + 0.5f, 0, 255);
        var entry = OldGame.Call(it, "KNJIKPNDEMK");
        return new(it, id, Of("r") << 16 | Of("g") << 8 | Of("b"), OldGame.Call(it, "MPCPEINLJIN") is true, entry is null ? null : Price(entry), entry is null ? 0 : Whole(OldGame.Call(entry, "BMCGEAEHOPD")));
    }

    public void Pick(OldWardrobeDye dye, string id, Action<string?> done) => Change(done, look =>
    {
        if (!_colors.TryGetValue(dye, out var list) || list.From.Find(p => p.Id == id) is not { } paint) return "This color couldn't be found any more.";
        if (!paint.Owned && !InDorm) return OnlyInDorm;
        OldGame.Call(look, dye switch
        {
            OldWardrobeDye.Skin => "SetSkinColor",
            OldWardrobeDye.Hair => "SetHairPrimaryColor",
            OldWardrobeDye.HairHighlight => "SetHairSecondaryColor",
            OldWardrobeDye.Beard => "SetBeardPrimaryColor",
            _ => "SetBeardSecondaryColor",
        }, paint.It);
        return null;
    });

    // ── Shapes ──

    private sealed record Form(object It, string Id, object? Sprite);

    private readonly Dictionary<OldWardrobeShaped, List<Form>> _forms = new();
    private readonly Dictionary<OldWardrobeShaped, (string Worn, List<OldWardrobeShape> List)> _shapes = new();
    /// <summary>The face, the hat's place and so on; the game keeps them in one.</summary>
    private readonly OldReading<object> _settings = new();

    private object? Settings => _settings.Get(Now, () => Avatar is { } me ? OldGame.Call(me, "FAJIOBFIALD") : null);

    public OldWardrobeList<OldWardrobeShape> Shapes(OldWardrobeShaped shaped) => Or<OldWardrobeList<OldWardrobeShape>>("shapes", new(null, Problem: NotLoaded), () =>
    {
        if (Outfits() is not { } outfits || Settings is not { } settings) return new(null);
        if (!_forms.TryGetValue(shaped, out var forms))
        {
            forms = Forms(outfits, shaped).ToList();
            if (forms.Count > 0) _forms[shaped] = forms;
        }
        var worn = shaped switch
        {
            OldWardrobeShaped.Face => OldGame.Get(settings, "FaceShapeGuid") as string,
            OldWardrobeShaped.Body => OldGame.Get(settings, "BodyShapeGuid") as string,
            OldWardrobeShaped.Eyes => OldGame.Get(settings, "EyeGuid") as string,
            OldWardrobeShaped.Mouth => OldGame.Get(settings, "MouthGuid") as string,
            _ => Avatar is { } me && OldGame.Call(me, shaped == OldWardrobeShaped.HairPattern ? "BIGEOKPLDKF" : "IMIOIBGFJAN") is { } pattern ? OldGame.Get(pattern, "guidString") as string : "",
        } ?? "";
        if (IsPattern(shaped) && forms.Count > 0 && worn == Guid1(forms[0])) worn = "";
        if (!_shapes.TryGetValue(shaped, out var list) || list.Worn != worn || list.List.Count != forms.Count)
            _shapes[shaped] = list = (worn, forms.Select(f => new OldWardrobeShape(f.Id, null, f.Id == worn) { Drawn = f.Sprite is not null }).ToList());
        return new(list.List);
    });

    private static bool IsPattern(OldWardrobeShaped shaped) => shaped is OldWardrobeShaped.HairPattern or OldWardrobeShaped.BeardPattern;
    private static string Guid1(Form form) => OldGame.Get(form.It, "guidString") as string ?? "";

    private static IEnumerable<Form> Forms(object outfits, OldWardrobeShaped shaped)
    {
        if (IsPattern(shaped))
        {
            // "None" is a pattern too, and comes first.
            var vault = OldGame.Get(outfits, shaped == OldWardrobeShaped.HairPattern ? "HairPatternVault" : "BeardPatternVault")!;
            var none = OldGame.Get(vault, "Default");
            if (none is not null) yield return new(none, "", null);
            foreach (var pattern in OldGame.Items(OldGame.Get(vault, "Patterns")))
                if (OldGame.Get(pattern, "Unlocked") is true && (none is null || Game.Pointer(pattern) != Game.Pointer(none)))
                    yield return new(pattern, OldGame.Get(pattern, "guidString") as string ?? "", OldGame.Get(pattern, "MenuButtonSprite"));
            yield break;
        }
        var all = shaped switch
        {
            OldWardrobeShaped.Face => OldGame.Get(OldGame.Get(outfits, "FaceShapeVault")!, "AvatarFaceShapes"),
            OldWardrobeShaped.Body => OldGame.Get(OldGame.Get(outfits, "BodyShapeVault")!, "AvatarBodyShapes"),
            OldWardrobeShaped.Eyes => OldGame.Get(OldGame.Get(outfits, "FaceStyleSet")!, "Eyes"),
            _ => OldGame.Get(OldGame.Get(outfits, "FaceStyleSet")!, "Mouths"),
        };
        foreach (var one in OldGame.Items(all))
            if (OldGame.Get(one, "Guid") is string { Length: > 0 } id) yield return new(one, id, OldGame.Get(one, "MenuButtonSprite"));
    }

    public void Pick(OldWardrobeShaped shaped, string id, Action<string?> done) => Change(done, look =>
    {
        if (!_forms.TryGetValue(shaped, out var forms) || forms.Find(f => f.Id == id) is not { } form) return "This couldn't be found any more.";
        switch (shaped)
        {
            case OldWardrobeShaped.Face: OldGame.Call(look, "SetFaceShape", id); break;
            case OldWardrobeShaped.Body: OldGame.Call(look, "SetBodyShape", id); break;
            case OldWardrobeShaped.Eyes: OldGame.Call(look, "SetFaceFeatureStyle", 0, id); break;
            case OldWardrobeShaped.Mouth: OldGame.Call(look, "SetFaceFeatureStyle", 1, id); break;
            case OldWardrobeShaped.HairPattern: OldGame.Call(look, "SetHairPattern", form.It); break;
            default: OldGame.Call(look, "SetBeardPattern", form.It); break;
        }
        return null;
    });

    public bool Ears
    {
        get => Or("ears", true, () => Settings is not { } settings || OldGame.Get(settings, "HideEars") is not true);
        set => Change(look =>
        {
            OldGame.Call(Avatar!, "ECKBGDFMAEL", !value); // takes hidden ears' earrings off too
            OldGame.Call(look, "AddUndoStack");
        });
    }

    public void Random(OldWardrobeRandom what) => Change(look => OldGame.Call(look, what switch
    {
        OldWardrobeRandom.Hair => "RandomizeHair",
        OldWardrobeRandom.Beard => "RandomizeBeard",
        _ => "Randomize",
    }));

    // ── Moving eyes, mouth and hat ──

    /// <summary>The model for what is being moved. It has steps of its own for
    /// Undo and hands them on as one when it goes, so it's only there while
    /// its page is.</summary>
    private Part? _mover;
    private OldWardrobeSteps _moving;
    private float _movedAt;
    private readonly Dictionary<OldWardrobeMove, (float Until, float Value)> _moves = new();

    private object? Mover(OldWardrobeSteps steps)
    {
        _movedAt = Now;
        if (_moving == steps && _mover is { Model.Alive: true } mover) return mover.It;
        Remove(ref _mover);
        _moves.Clear();
        if (Look() is not { } look) return null;
        if (steps == OldWardrobeSteps.Hat)
        {
            if (!HatMoves) return null;
            _mover = Below(look, "Moving", "RRUI.Data.HatCustomizationModel", _ => { });
        }
        else _mover = Below(look, "Moving", "RRUI.Data.FaceTransformationModel", it => OldGame.Set(it, "faceFeature", steps == OldWardrobeSteps.Eyes ? 0 : 1));
        _moving = steps;
        return _mover.It;
    }

    private Part? _hat;
    private string _hatIs = "";
    private bool _hatMoves;

    /// <summary>Whether the hat that's worn can be moved. Its model loads it,
    /// and knows how far it goes.</summary>
    private bool HatMoves => _hatMoves && _hat is { Model.Alive: true };

    private void LookAtHat()
    {
        var hat = WornNow().Find(w => w.Slot == OldWardrobeSlot.Hat)?.Id ?? "";
        if (hat != _hatIs || _hat is { Model.Alive: false })
        {
            Remove(ref _hat);
            (_hatIs, _hatMoves) = (hat, false);
            if (_moving == OldWardrobeSteps.Hat) Remove(ref _mover);
            Again();
        }
        if (hat.Length == 0 || _hatMoves || Look() is not { } look) return;
        _hat ??= Below(look, "Hat", "RRUI.Data.OutfitItemModel", Pointed(hat, 0, 1));
        if (!_hat.Ready || OldGame.Get(_hat.It, "IsAdjustableHat") is not true || OldGame.Call(_hat.It, "BKFPJNFMANH") is not { } limits) return;
        // What the game's page is told when it opens.
        OldGame.Call(look, "KBCCFBPLHJL", limits);
        OldGame.Call(look, "MFFONFIHOEI", OldGame.Call(_hat.It, "CDCOCOJBCDH"));
        OldGame.Call(look, "DKJHFJNMCHG", true);
        _hatMoves = true;
        Again();
    }

    private static OldWardrobeSteps StepsOf(OldWardrobeMove move) => move switch
    {
        OldWardrobeMove.EyesHeight or OldWardrobeMove.EyesSpacing or OldWardrobeMove.EyesSize => OldWardrobeSteps.Eyes,
        OldWardrobeMove.MouthHeight or OldWardrobeMove.MouthSide or OldWardrobeMove.MouthSize => OldWardrobeSteps.Mouth,
        _ => OldWardrobeSteps.Hat,
    };

    /// <summary>How the game's hat model calls it, and the axis.</summary>
    private static (string Get, string Set, int Axis) HatMove(OldWardrobeMove move) => move switch
    {
        OldWardrobeMove.HatAroundSide => ("GetCurrentHatUVPositionNormalized", "SetHatUVPosition", 0),
        OldWardrobeMove.HatAroundUp => ("GetCurrentHatUVPositionNormalized", "SetHatUVPosition", 1),
        OldWardrobeMove.HatSide => ("GetHatPositionOffsetNormalizedZeroToOne", "SetHatPositionOffset", 0),
        OldWardrobeMove.HatUp => ("GetHatPositionOffsetNormalizedZeroToOne", "SetHatPositionOffset", 1),
        OldWardrobeMove.HatDepth => ("GetHatPositionOffsetNormalizedZeroToOne", "SetHatPositionOffset", 2),
        OldWardrobeMove.HatTilt => ("GetHatRotationOffsetNormalizedZeroToOne", "SetHatRotationOffset", 0),
        OldWardrobeMove.HatTurn => ("GetHatRotationOffsetNormalizedZeroToOne", "SetHatRotationOffset", 1),
        _ => ("GetHatRotationOffsetNormalizedZeroToOne", "SetHatRotationOffset", 2),
    };

    public float Moved(OldWardrobeMove move)
    {
        if (_moves.TryGetValue(move, out var known) && Now < known.Until) return known.Value;
        var value = Or("where something sits", 0.5f, () =>
        {
            var steps = StepsOf(move);
            if (Mover(steps) is not { } mover) return 0.5f;
            if (steps == OldWardrobeSteps.Hat) return (float)OldGame.Call(mover, HatMove(move).Get, HatMove(move).Axis)!;
            if (move is OldWardrobeMove.EyesSize or OldWardrobeMove.MouthSize) return (float)OldGame.Call(mover, "GetNormalizedFaceFeatureScale", true)!;
            return Number(OldGame.Call(mover, "GetNormalizedFaceFeaturePosition", true)!, move is OldWardrobeMove.EyesSpacing or OldWardrobeMove.MouthSide ? "x" : "y");
        });
        value = float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0.5f;
        _moves[move] = (Now + 0.5f, value);
        return value;
    }

    public bool CanMove(OldWardrobeMove move) => StepsOf(move) != OldWardrobeSteps.Hat || HatMoves && Or("how far a hat goes", false, () =>
    {
        if (Look() is not { } look || OldGame.Get(look, "CurrentHatAnchorRestrictions") is not { } limits) return false;
        bool Differ(string most, string least) => Math.Abs((float)OldGame.Call(limits, most)! - (float)OldGame.Call(limits, least)!) > 0.0001f;
        return move switch
        {
            OldWardrobeMove.HatAroundSide => Differ("get_GetMaxUCoordinate", "get_GetMinUCoordinate"),
            OldWardrobeMove.HatAroundUp => Differ("JBLHLAPDJMJ", "PDDLNBBEFLN"),
            OldWardrobeMove.HatSide => OldGame.Get(limits, "GetAllowTranslationX") is true,
            OldWardrobeMove.HatUp => OldGame.Get(limits, "GetAllowTranslationY") is true,
            OldWardrobeMove.HatDepth => OldGame.Get(limits, "GetAllowTranslationZ") is true,
            OldWardrobeMove.HatTilt => OldGame.Get(limits, "GetAllowRotationX") is true,
            OldWardrobeMove.HatTurn => OldGame.Get(limits, "GetAllowRotationY") is true,
            _ => OldGame.Get(limits, "GetAllowRotationZ") is true,
        };
    });

    public void Move(OldWardrobeMove move, float to) => Change(_ =>
    {
        var steps = StepsOf(move);
        if (Mover(steps) is not { } mover) return;
        if (steps == OldWardrobeSteps.Hat) OldGame.Call(mover, HatMove(move).Set, HatMove(move).Axis, to);
        else if (move is OldWardrobeMove.EyesSize or OldWardrobeMove.MouthSize) OldGame.Call(mover, "SetNormalizedFaceFeatureScale", to, true);
        else
        {
            var at = OldGame.Call(mover, "GetNormalizedFaceFeaturePosition", true)!;
            var across = move is OldWardrobeMove.EyesSpacing or OldWardrobeMove.MouthSide;
            var place = Activator.CreateInstance(OldGame.Type("UnityEngine.Vector2"), across ? to : Number(at, "x"), across ? Number(at, "y") : to)!;
            OldGame.Call(mover, "SetNormalizedFaceFeaturePosition", place, true);
        }
        OldGame.Call(mover, "AddUndoStack");
    });

    private object? Stepped(OldWardrobeSteps steps) => steps == OldWardrobeSteps.Look ? Look() : Mover(steps);

    public bool CanUndo(OldWardrobeSteps steps) => Or("undo", false, () => Stepped(steps) is { } model && OldGame.Get(model, "CanUndo") is true);
    public bool CanRedo(OldWardrobeSteps steps) => Or("redo", false, () => Stepped(steps) is { } model && OldGame.Get(model, "CanRedo") is true);
    public void Undo(OldWardrobeSteps steps) => Change(_ => { if (Stepped(steps) is { } model) OldGame.Call(model, "Undo"); });
    public void Redo(OldWardrobeSteps steps) => Change(_ => { if (Stepped(steps) is { } model) OldGame.Call(model, "Redo"); });

    public void Reset(OldWardrobeSteps steps) => Change(_ =>
    {
        if (steps == OldWardrobeSteps.Look || Mover(steps) is not { } mover) return;
        if (steps == OldWardrobeSteps.Hat) OldGame.Call(mover, "ResetToDefault", true); // the hat's place from today
        else OldGame.Call(mover, "ResetValues");
    });

    public bool LegacyHat => Or("the hat's old place", false, () => Settings is { } settings && OldGame.Get(settings, "UseHatAnchorParams") is not true);

    public void SetLegacyHat() => Change(_ => { if (Mover(OldWardrobeSteps.Hat) is { } mover) OldGame.Call(mover, "ResetToDefault", false); });

    public bool? HelmetHair => Or<bool?>("helmet hair", null, () =>
        Mover(OldWardrobeSteps.Hat) is { } mover && OldGame.Get(mover, "WearingHelmet") is true ? OldGame.Get(mover, "UsingHelmetHair") is true : null);

    public void SetHelmetHair(bool on) => Change(_ =>
    {
        if (Mover(OldWardrobeSteps.Hat) is not { } mover) return;
        OldGame.Call(mover, "UpdateHelmetHair", on);
        OldGame.Call(mover, "AddUndoStack");
    });

    // ── The figure and pictures ──

    public string? Figure(object place)
    {
        Tick();
        return Avatar is { } me ? _figure.Show(place, me) : "Loading...";
    }

    public void TurnFigure(float degrees) => Or("turning the figure", 0, () => { _figure.Turn(degrees); return 0; });

    public bool ZoomedIn
    {
        get => _figure.Near;
        set => Or("the figure from close", 0, () => { _figure.Near = value; return 0; });
    }

    public bool DrawsItems => _drawings.Works;
    public void DrawItem(object place, string id) => _drawings.Item(place, id, () => RowOf(id).Avatar);

    public void DrawShape(object place, OldWardrobeShaped shaped, string id)
    {
        if (_forms.TryGetValue(shaped, out var forms) && forms.Find(f => f.Id == id)?.Sprite is { } sprite) _drawings.Sprite(place, sprite);
    }

    /// <summary>What goes on while the menu is on show. The figure is on every
    /// page, so it's drawn as often as the page.</summary>
    private void Tick()
    {
        Or("putting something on", 0, () => { PutOn(); return 0; });
        LookForCreation();
        Or("the hat", 0, () => { LookAtHat(); return 0; });
        // Done with moving things: they become one step for Undo.
        if (_mover is not null && Now - _movedAt > Rests) Remove(ref _mover);
    }

    // ── Elsewhere ──

    public void OpenSavedOutfits(Action<string?> done) => Attempt(done, () =>
    {
        if (_ui.AnyWatch() is null) { done(Trouble); return; }
        // Not while this page itself is still on its way onto the watch.
        Plex.Later(() => Or("saved outfits", 0, () => { if (_ui.AnyWatch() is { } watch) OldGame.Call(watch, "ShowSavedOutfitsPage"); return 0; }));
        done(null);
    });

    private static bool CustomizerIsOut => OldMenusInGame.Backpack is { } backpack && OldGame.Call(backpack, "IsInUse", OldMenusInGame.Customizer) is true;

    public void TakeOutCustomizer(Action<string?> done) => Attempt(done, () =>
    {
        var was = CustomizerIsOut;
        if (was) OldMenusInGame.PutToolAway(OldMenusInGame.Customizer);
        else if (!OldMenusInGame.TakeTool(OldMenusInGame.Customizer)) { done("You can't make clothing in this room."); return; }
        _me.Again();
        done(null);
        if (!was) CloseWatch(); // to have the hands free for it
    });

    public void CloseWatch() => Or("closing the watch", 0, () =>
    {
        if (_ui.AnyWatch() is { } watch) OldGame.Call(OldGame.Get(watch, "WatchMenuProjector")!, "AuthorityCloseMenu");
        return 0;
    });

    // ── Housekeeping ──

    public void Reload()
    {
        _lists.Clear();
        _groups.Clear();
        _paints.Clear();
        _forms.Clear();
        foreach (var account in _others.Keys) _models.Forget("outfit " + account);
        _others.Clear();
        _managerAt = 0;
        Again();
    }

    public void Close()
    {
        // Those that hand on their steps go before the one they hand them to.
        Or("letting go of the models", 0, () =>
        {
            StopPutting();
            Remove(ref _mover);
            Remove(ref _hat);
            return 0;
        });
        Or("letting go of the figure", 0, () => { _figure.Close(); return 0; });
        _drawings.Close();
        _models.Drop();
        // Things may be bought before the page is back.
        Reload();
        _rows.Clear();
        _colors.Clear();
        _shapes.Clear();
        (_creation, _hatIs, _hatMoves, _lookedAt) = (null, "", false, 0);
    }

    private static object Nothing(Type of) => OldGame.Nothing(of);
    private static int Whole(object? number) => Convert.ToInt32(OldGame.Plain(number) ?? 0);
    /// <summary>A part of one of the game's small values: a color's r, a place's x.</summary>
    private static float Number(object of, string part) => (float)(of.GetType().GetField(part)?.GetValue(of) ?? throw new MissingFieldException(of.GetType().Name, part));

    /// <summary>For what a page can do without.</summary>
    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("wardrobe: " + what, otherwise, read);

    private readonly HashSet<string> _told = new();

    private void Tell(string what, string says)
    {
        if (_told.Add(what)) Mod.Log.Msg($"[menus] wardrobe: {what}: {says}");
    }

    private void Tripped(string what, Exception ex)
    {
        while (ex is System.Reflection.TargetInvocationException { InnerException: { } inner }) ex = inner;
        if (_told.Add("tripped over " + what)) Mod.Log.Warning($"[menus] wardrobe: {what}: {ex.GetType().Name}: {ex.Message}");
    }

    /// <summary>A button that fails says so, and the page stays as it is.</summary>
    private static void Attempt(Action<string?> done, Action act)
    {
        try { act(); }
        catch (Exception ex)
        {
            while (ex is System.Reflection.TargetInvocationException { InnerException: { } inner }) ex = inner;
            Mod.Log.Warning($"[menus] wardrobe: a button failed: {ex.GetType().Name}: {ex.Message}");
            done(Trouble);
        }
    }
}
