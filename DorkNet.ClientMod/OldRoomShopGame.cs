// A room's shop, from the game. In the room one is in, keys and consumables
// come from the game's own list models, which follow what others change. For
// another room the same requests are made without the game's managers where
// those would take the answer for this room's.
//
// Buying is in OldRoomShopGameBuying, the co-owners' side in OldRoomShopGameMaking.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;

namespace DorkNet.ClientMod;

internal sealed partial class OldRoomShopGame : IOldRoomShopData
{
    private const string KeyKeeper = "RecRoom.RoomKeysManager", GoodsKeeper = "RecRoom.Systems.RoomConsumablesManager", Mint = "RoomCurrencyManager",
        KeyServer = "AHMBBJNANBP", GoodsServer = "LPNHMEFDAAG", MoneyServer = "MIHKAJFMIPE", Till = "DCFKEFHJAGC", RoomServer = "IBEOONPEELF",
        KeyType = "JBOBOABIEBN", GoodsType = "MOONCMIECPL", MoneyType = "KDEOPJCNKMC", PackType = "CJPPFBEAAHD", RoomType = "FGCPNAACHIK", Front = "RecRoom.Core.Storefronts.UGCStorefront";
    private const string KeyModel = "Keys", GoodsModel = "Consumables", ThingsModel = "My things";
    private const int TokenKind = 2, CoOwner = 30, Creator = 255, Pending = 1, Active = 2;
    private const float Patience = 20, SharesPatience = 8, ListSeconds = 60, BalanceSeconds = 30, RetrySeconds = 30, FrontSeconds = 10, PlusSeconds = 5, ReadSeconds = 1, EmptySeconds = 1.5f;
    private const string GameRunning = "You cannot change the shop while the game is running. You can stop the game from This Room -> Scoreboard.";

    /// <summary>The room one is in.</summary>
    private sealed record Place(object Details, long Id, bool Running);

    /// <summary>A request to the server, and what came of it.</summary>
    private sealed class Asked
    {
        public OldAnswer? Answer;
        public object? Promise, Value;
        public float Since, Until;
        public bool Failed, Anew;
    }

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly Dictionary<string, Asked> _asked = new();
    private readonly Dictionary<OldRoomShopKind, bool> _explains = new();
    private readonly HashSet<string> _told = new();
    private readonly HashSet<OldRoomShopPart> _broken = new();
    private readonly OldReading<Place> _here = new();
    private readonly OldReading<string> _plus = new(PlusSeconds);
    private OldReading<OldRoomShopRoom> _room = new();
    private OldReading<IReadOnlyList<OldRoomShopItem>> _keys = new(ReadSeconds), _goods = new(ReadSeconds);
    private OldReading<IReadOnlyList<OldRoomShopCurrency>> _money = new(ReadSeconds);
    private OldReading<OldRoomShopEarnings> _earnings = new(ReadSeconds);
    private (long Id, bool Here) _at;
    private bool _refreshed;
    private long? _tokens;
    private float _tokensUntil;

    private OldRoomShopGame(OldWatchUi ui) => (_ui, _models) = (ui, new(ui, _ => { }));

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register()
    {
        OldMenusInGame.Add("room-shop", ui => new OldRoomShopMenu(new OldRoomShopGame(ui)));
        OldMenusInGame.Lead("ShowScreenAndGoToRoomCurrencyStore", "room-shop", a => $":currency:{a[0]}");
        OldMenusInGame.Lead("ShowScreenAndGoToUGCStorefrontBrowser", "room-shop", a => Link(a[0]));
        OldMenusInGame.Lead("ShowScreenAndGoToRoomEarningsDistribution", "room-shop", a => $"{a[0]}:earnings");
        OldMenusInGame.Lead("TryShowScreenAndGoToRoomKeyStore", "room-shop", a => $":key:{a[0]}");
        OldMenusInGame.Lead("TryShowScreenAndGoToRoomConsumableStore", "room-shop", a => $":consumable:{a[0]}");
        // They are for a room by its id, or -1 for the one I'm in.
        foreach (var (what, tab) in new[] { ("Keys", ""), ("Currencies", ":currency"), ("Consumables", ":consumables") })
            OldMenusInGame.Lead($"ShowScreenAndGoToRoom{what}Create", "room-shop", a => (a[0] is long and > 0 and var room ? $"{room}" : "") + tab);
    }

    private float Now => Plex.Now(_ui);

    /// <summary>For what the page can do without.</summary>
    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("room shop: " + what, otherwise, read);

    /// <summary>The same for a whole part of the page, which says so and can be tried again.</summary>
    private T? Part<T>(OldRoomShopPart part, string what, Func<T?> read) where T : class
    {
        var failed = true;
        var value = Or<T?>(what, null, () =>
        {
            var it = read();
            failed = false;
            return it;
        });
        if (failed) _broken.Add(part);
        else _broken.Remove(part);
        return value;
    }

    private void Tell(string about, string text)
    {
        if (_told.Add(about)) Mod.Log.Msg($"[menus] room shop: {text}");
    }

    // ── What the game says ──

    private static long Long(object? number) => Convert.ToInt64(OldGame.Plain(number) ?? 0L);
    private static int Whole(object? number) => Convert.ToInt32(OldGame.Plain(number) ?? 0);
    private static string Words(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) as string is { } text && text != "None" ? text : "";
    private static string? Image(object it) => Words(it, "LBODOGDPCIG") is { Length: > 0 } name ? name : null;
    private static string Name(object it) => Words(it, "PBPGPHMFGHP");
    private static string About(object it) => Words(it, "MNALFFFBMOP");
    private static string GuidIn(object it, string getter) => $"{OldGame.Call(it, getter)}";
    private static Type ListOf(string item, string kind = "List") => OldGame.ListOf(OldGame.Type(item), kind);
    private static object? Keeper(string type) => OldGame.Static(type, "get_Instance");
    private static object TheGuid(string id) => OldGame.Static("Il2CppSystem.Guid", "Parse", id)!;

    /// <summary>A Nullable of the game's to hand over, empty for null.</summary>
    private static object Maybe(Type of, object? value = null) => value is null ? OldGame.Nothing(of) : OldGame.Some(of, value);

    private static object MaybeGuid(string? id) => Maybe(OldGame.Type("Il2CppSystem.Guid"), id is null ? null : TheGuid(id));

    /// <summary>The id in a Nullable the game handed over, which arrives as a
    /// box around it. All zero is none as well.</summary>
    private static string? GuidOrNone(object it, string getter)
    {
        if (OldGame.Call(it, getter) is not { } nullable) return null;
        var box = Game.Pointer(nullable);
        var name = Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(IL2CPP.il2cpp_object_get_class(box)));
        if (name != "Guid") throw new InvalidCastException($"a {name} is no id");
        var bytes = new byte[16];
        Marshal.Copy(IL2CPP.il2cpp_object_unbox(box), bytes, 0, bytes.Length);
        return new Guid(bytes) is var id && id != Guid.Empty ? id.ToString() : null;
    }

    // ── Asking the server ──

    /// <summary>What the server answers, asked for again when it is old. What
    /// there was stays until then.</summary>
    /// <param name="ask">Gets whether the game's own copy is too old too.</param>
    /// <param name="patience">After so long without an answer it counts as failed: the
    /// game's promise never ends if it can't make sense of what the server sent.</param>
    private object? Fetch(string what, float keeps, Func<bool, object?> ask, Func<OldAnswer, object, object?> read, float patience = Patience)
    {
        if (!_asked.TryGetValue(what, out var it)) _asked[what] = it = new();
        if (it.Answer is { } answer)
        {
            var done = answer.Done;
            if (!done && Now - it.Since < patience) return it.Value;
            var value = done && !answer.Failed ? Or(what, null, () => read(answer, it.Promise!)) : null;
            (it.Answer, it.Promise) = (null, null);
            if (value is null)
            {
                (it.Failed, it.Until) = (it.Value is null, Now + RetrySeconds);
                Tell("no " + what, $"{what}: {(!done ? "no answer" : answer.Failed ? "refused" : "nothing in the answer")} after {Now - it.Since:0.0} s");
            }
            else
            {
                (it.Value, it.Failed, it.Until) = (value, false, Now + keeps);
                Tell(what, $"{what}{(value is List<object> list ? $": {list.Count}" : "")}, {Now - it.Since:0.0} s after asking");
            }
        }
        else if (Now >= it.Until)
        {
            var anew = it.Anew;
            it.Promise = Or("asking for " + what, null, () => ask(anew));
            it.Anew = false;
            if (it.Promise is null) (it.Failed, it.Until) = (it.Value is null, Now + RetrySeconds);
            else (it.Answer, it.Since) = (new(it.Promise), Now);
        }
        return it.Value;
    }

    /// <summary>A list from the server, as the kind of list it says it is.</summary>
    private List<object>? FetchList(string what, float keeps, string item, string kind, Func<bool, object?> ask) =>
        Fetch(what, keeps, ask, (answer, _) => answer.As(ListOf(item, kind)) is { } list ? OldGame.Items(list).ToList() : null) as List<object>;

    private void Again(string what)
    {
        if (_asked.TryGetValue(what, out var it)) (it.Answer, it.Promise, it.Failed, it.Anew, it.Until) = (null, null, false, true, 0);
    }

    private bool Broken(string what) => _asked.TryGetValue(what, out var it) && it.Failed;

    // ── The room ──

    private Place? Here => _here.Get(Now, () => Or<Place?>("where I am", null, () => OldGame.Static("RecNet.Matchmaking", "PLJAKMDEAEG") is { } room
        ? new(room, Long(OldGame.Call(room, "JDMFAGDAABC")), OldGame.Static("GameManager", "get_Instance") is { } games && OldGame.Get(games, "IsGameRunning") is true) : null));

    private bool Plus => _plus.Get(Now, () => Or("membership", "", () => OldGame.Static("EAIGBBHMIKM", "JDKLOJAKAMC") is { } member && OldGame.Call(member, "ONIKEPGMKHJ") is true ? "yes" : "")) == "yes";

    /// <summary>What was read belongs to one room, and to being there or not.</summary>
    private (long Id, bool Here) At(string room)
    {
        var id = long.TryParse(room, out var number) ? number : 0;
        var at = (id, Here?.Id == id);
        if (_at == at) return at;
        _at = at;
        (_room, _keys, _goods, _money, _earnings) = (new(), new(ReadSeconds), new(ReadSeconds), new(ReadSeconds), new(ReadSeconds));
        (_fronts, _refreshed) = (new(FrontSeconds), false);
        _shelves.Clear();
        return at;
    }

    private static string RoomOf(long id) => $"room {id}";

    /// <summary>All about a room, also one that is elsewhere.</summary>
    private object? Details((long Id, bool Here) at) => at.Here ? Here!.Details
        : Fetch(RoomOf(at.Id), ListSeconds, _ => OldGame.Static(RoomServer, "LODINMOIMEC", at.Id, false), (answer, _) => answer.As(OldGame.Type(RoomType)));

    public OldRoomShopRoom? Room(string id)
    {
        Settle();
        if (!long.TryParse(id, out _))
        {
            if (Here is not { } here) return null;
            id = $"{here.Id}";
        }
        var at = At(id);
        return _room.Get(Now, () => Part(OldRoomShopPart.Room, "the room", () =>
        {
            if (Details(at) is not { } details) return null;
            var role = Whole(OldGame.Call(details, "BIBIBNPPPFN"));
            return new OldRoomShopRoom
            {
                Id = id, Name = Name(details), IsHere = at.Here, CoOwner = role >= CoOwner, Creator = role == Creator, Plus = Plus,
                WhyNoChanges = at.Here && Here!.Running ? GameRunning : "", MakesCurrencies = at.Here && role >= CoOwner, HasStorefronts = at.Here && Fronts().Count > 0,
            };
        }));
    }

    public string? Problem(OldRoomShopPart part, string room)
    {
        const string again = " Check your connection and try again.";
        var at = At(room);
        bool Dead(string model) => _models.Known(model) is { } known && (known.Failed || !known.Ready && known.Age > Patience);
        return part switch
        {
            OldRoomShopPart.Room when _broken.Contains(part) || Broken(RoomOf(at.Id)) => "This room couldn't be loaded. It may be private, or you're offline.",
            OldRoomShopPart.Keys when _broken.Contains(part) || (at.Here ? Dead(KeyModel) : Broken(KeysOf(at.Id))) => "The keys couldn't be loaded." + again,
            OldRoomShopPart.Consumables when _broken.Contains(part) || (at.Here ? Dead(GoodsModel) : Broken(GoodsOf(at.Id)) || Broken(ThingsOf(at.Id))) => "The consumables couldn't be loaded." + again,
            OldRoomShopPart.Currencies when _broken.Contains(part) || Broken(MoneyOf(at.Id)) || Broken(BalancesOf(at.Id)) || _asked.Any(one => one.Value.Failed && one.Key.StartsWith(PacksOf(""), StringComparison.Ordinal)) => "The currencies couldn't be loaded." + again,
            OldRoomShopPart.Storefronts when _broken.Contains(part) || _dark => "This storefront couldn't be loaded." + again,
            OldRoomShopPart.Earnings when _broken.Contains(part) || Broken(SharesOf(at.Id)) => "Unable to retrieve Earnings Distribution, please try again later.",
            OldRoomShopPart.Pictures when Broken(PhotosOf(at.Id)) => "The photos couldn't be loaded." + again,
            _ => null,
        };
    }

    public void Reload(OldRoomShopPart part, string room)
    {
        var id = At(room).Id;
        _broken.Remove(part);
        switch (part)
        {
            case OldRoomShopPart.Room: Again(RoomOf(id)); _room.Again(); break;
            case OldRoomShopPart.Keys: _models.Forget(KeyModel); Again(KeysOf(id)); _keys.Again(); break;
            case OldRoomShopPart.Consumables: _models.Forget(GoodsModel); _models.Forget(ThingsModel); _refreshed = false; Again(GoodsOf(id)); Again(ThingsOf(id)); _goods.Again(); break;
            case OldRoomShopPart.Currencies: MoneyAgain(id); break;
            case OldRoomShopPart.Storefronts: DropFronts(); break;
            case OldRoomShopPart.Earnings: Again(SharesOf(id)); _earnings.Again(); break;
            case OldRoomShopPart.Pictures: Again(PhotosOf(id)); break;
        }
    }

    public void Close()
    {
        _models.Drop();
        _asked.Clear();
        _shelves.Clear();
        _refreshed = false;
        foreach (var again in new Action[] { _here.Again, _room.Again, _keys.Again, _goods.Again, _money.Again, _earnings.Again, _fronts.Again }) again();
    }

    // ── Keys ──

    private static string KeysOf(long room) => $"keys of room {room}";

    private static bool Owns(string id) => Keeper(KeyKeeper) is { } keeper && OldGame.Call(keeper, "DoesLocalPlayerOwnKey", long.Parse(id)) is true;

    private List<object>? KeysNow((long Id, bool Here) at)
    {
        if (!at.Here) return FetchList(KeysOf(at.Id), ListSeconds, KeyType, "List", _ => Keeper(KeyKeeper) is { } keeper ? OldGame.Call(keeper, "GetRoomKeysForRoom", at.Id) : null);
        var model = _models.Need(KeyModel, "RRUI.Data.RoomKeyListModel", _ => { });
        if (model.Shown() is not { } shown) return null;
        Tell(KeysOf(at.Id), $"{shown.Count} keys in this room, after {model.Age:0.0} s");
        return shown;
    }

    public IReadOnlyList<OldRoomShopItem>? Keys(string room)
    {
        var at = At(room);
        return _keys.Get(Now, () => Part<IReadOnlyList<OldRoomShopItem>>(OldRoomShopPart.Keys, "the keys", () => KeysNow(at)?.Select(key =>
        {
            var id = $"{Long(OldGame.Call(key, "GDAAOLDBDKE"))}";
            return new OldRoomShopItem
            {
                Id = id, Alias = GuidIn(key, "KJIOKDPKELL"), Name = Name(key), About = About(key), Picture = Image(key),
                Price = Long(OldGame.Call(key, "KIMEHCNCKDP")), Currency = GuidOrNone(key, "LOEEMGEIJJI"), Owned = Owns(id) ? 1 : 0,
            };
        }).ToList()));
    }

    // ── Consumables ──

    private static string GoodsOf(long room) => $"consumables of room {room}";
    private static string ThingsOf(long room) => $"my consumables of room {room}";

    public IReadOnlyList<OldRoomShopItem>? Consumables(string room)
    {
        var at = At(room);
        return _goods.Get(Now, () => Part<IReadOnlyList<OldRoomShopItem>>(OldRoomShopPart.Consumables, "the consumables", () =>
        {
            var (all, mine) = at.Here ? GoodsHere(at.Id) : (GoodsElsewhere(at.Id), Things(at.Id));
            if (all is null || mine is null) return null;
            var have = mine.GroupBy(thing => GuidIn(thing, "BHIFFGMGNMB")).ToDictionary(same => same.Key, same => same.First());
            return all.Select(one =>
            {
                var id = GuidIn(one, "BHIFFGMGNMB");
                var item = new OldRoomShopItem
                {
                    Id = id, Name = Name(one), About = About(one), Picture = Image(one), Price = Long(OldGame.Call(one, "KIMEHCNCKDP")), Currency = GuidOrNone(one, "LOEEMGEIJJI"),
                };
                if (!have.TryGetValue(id, out var thing)) return item;
                item = item with { Owned = Whole(OldGame.Call(thing, "BBAMNLKOLIE")) };
                return !at.Here ? item : item with
                {
                    Use = Whole(OldGame.Call(thing, "OMKACDDIFKH")) switch { Pending => OldRoomShopUse.Waiting, Active => OldRoomShopUse.Active, _ => OldRoomShopUse.Ready },
                    UseFailed = OldGame.Call(thing, "MFBJPOCPGFJ") is true, MayRetry = OldGame.Call(thing, "PEFMPDMDDMK") is true,
                };
            }).ToList();
        }));
    }

    private (List<object>? All, List<object>? Mine) GoodsHere(long room)
    {
        if (!_refreshed && Keeper(GoodsKeeper) is { } keeper)
        {
            // It has them since one came into the room; this is for what was sold and bought since.
            _refreshed = true;
            Or("asking for the consumables", 0, () =>
            {
                OldGame.Call(keeper, "RefreshRoomConsumablesForCurrentRoom", false);
                OldGame.Call(keeper, "RefreshConsumableInventoryForCurrentRoom", false);
                return 0;
            });
        }
        var goods = _models.Need(GoodsModel, "RRUI.Data.RoomConsumableListModel", _ => { });
        var things = _models.Need(ThingsModel, "RRUI.Data.RoomConsumableInventoryItemListModel", _ => { });
        var (all, mine) = (goods.Shown(), things.Shown());
        if (mine is null && things.Late) mine = new(); // the shop works without it
        if (all is not null && mine is not null) Tell(GoodsOf(room), $"{all.Count} consumables in this room, {mine.Count} of them mine, after {goods.Age:0.0} s");
        return (all, mine);
    }

    /// <summary>Not through the game's manager: that takes any answer for the
    /// shop of the room one is in.</summary>
    private List<object>? GoodsElsewhere(long room) => FetchList(GoodsOf(room), ListSeconds, GoodsType, "IReadOnlyList", _ => OldGame.Static(GoodsServer, "FIBFKBCHCDM", room));
    private List<object>? Things(long room) => FetchList(ThingsOf(room), ListSeconds, "HOMJKAOHGDG", "IReadOnlyList", _ => OldGame.Static(GoodsServer, "MFPNMOFNCCM", room));

    // ── Currencies ──

    private static string MoneyOf(long room) => $"currencies of room {room}";
    private static string BalancesOf(long room) => $"balances in room {room}";
    private static string PacksOf(string currency) => $"packages of {currency}";

    private void MoneyAgain(long room)
    {
        Again(MoneyOf(room));
        Again(BalancesOf(room));
        foreach (var packs in _asked.Keys.Where(what => what.StartsWith(PacksOf(""), StringComparison.Ordinal)).ToList()) Again(packs);
        _money.Again();
    }

    public IReadOnlyList<OldRoomShopCurrency>? Currencies(string room)
    {
        var at = At(room);
        return _money.Get(Now, () => Part<IReadOnlyList<OldRoomShopCurrency>>(OldRoomShopPart.Currencies, "the currencies", () =>
        {
            // Like the consumables: elsewhere, the manager would mix them up with this room's.
            var mint = at.Here ? Keeper(Mint) : null;
            var all = FetchList(MoneyOf(at.Id), ListSeconds, MoneyType, "List", anew => mint is null ? OldGame.Static(MoneyServer, "PPFGPBEGAMP", at.Id, anew) : OldGame.Call(mint, "GetCurrenciesForRoomAsync", at.Id, anew));
            var balances = FetchList(BalancesOf(at.Id), BalanceSeconds, "LGAMPMJNGFH", "List", anew => mint is null ? OldGame.Static(MoneyServer, "ECJLHLIINNC", at.Id, anew) : OldGame.Call(mint, "GetBalancesForRoomAsync", at.Id, anew));
            return all?.Select(one =>
            {
                var id = GuidIn(one, "FNJBACBBECE");
                var guid = TheGuid(id);
                var has = balances is null ? (long?)null : Long(balances.Where(b => GuidIn(b, "FNJBACBBECE") == id).Select(b => OldGame.Call(b, "OKMGAHKBLGJ")).FirstOrDefault());
                // The manager hears of what is earned and spent while one plays.
                if (mint is not null) has = Or("a balance", null, () => OldGame.Maybe(OldGame.Call(mint, "GetBalanceForLocalPlayer", guid)) as long?) ?? has;
                return new OldRoomShopCurrency
                {
                    Id = id, Name = Name(one), About = About(one), Picture = Image(one), DailyLimit = Long(OldGame.Call(one, "ENFJFPCDMLB")), Balance = has,
                    Packs = FetchList(PacksOf(id), ListSeconds, PackType, "List", anew => OldGame.Static(MoneyServer, "KMBCBIIHBGC", guid, anew))?
                        .OrderBy(pack => Whole(OldGame.Call(pack, "ILLMAOKOLAM"))).Select(Pack).ToList(),
                };
            }).ToList();
        }));
    }

    private static OldRoomShopPack Pack(object pack) => new(GuidIn(pack, "ABCHAIJMIOD"), Long(OldGame.Call(pack, "JLHEFOBPHCB")), Long(OldGame.Call(pack, "KIMEHCNCKDP")));

    // ── Storefronts in the room ──

    private OldReading<Dictionary<string, object>> _fronts = new(FrontSeconds);
    private readonly Dictionary<string, OldReading<IReadOnlyList<OldRoomShopShelf>>> _shelves = new();
    private bool _dark;

    /// <summary>What a link to one storefront says, for OldMenusInGame.Pages:
    /// they have no id of their own, but this one stays as long as the room does.</summary>
    public static string Link(object? storefront) => storefront is null ? ":storefronts" : $":storefront:{OldGame.Call(storefront, "GetInstanceID")}";

    private Dictionary<string, object> Fronts() => _fronts.Get(Now, () => Or("the storefronts", new Dictionary<string, object>(), () =>
    {
        var type = OldGame.Type(Front);
        var found = OldGame.Items(OldGame.Static("UnityEngine.Object", "FindObjectsOfType", Game.TypeOf(type))).Select(one => Game.As(one, type))
            .ToDictionary(one => $"{OldGame.Call(one, "GetInstanceID")}");
        if (found.Count > 0) Tell("storefronts", $"storefronts in this room: {found.Count}");
        return found;
    }))!;

    private void DropFronts()
    {
        foreach (var id in Fronts().Keys) _models.Forget("Storefront " + id);
        _shelves.Clear();
        _fronts.Again();
        _dark = false;
    }

    public IReadOnlyList<string>? Storefronts(string room) => At(room).Here ? Fronts().Keys.OrderBy(long.Parse).ToList() : Array.Empty<string>();

    public IReadOnlyList<OldRoomShopShelf>? Shelves(string room, string storefront)
    {
        if (!At(room).Here || !Fronts().TryGetValue(storefront, out var front) || !_ui.Alive(front)) return Array.Empty<OldRoomShopShelf>();
        if (!_shelves.TryGetValue(storefront, out var reading)) _shelves[storefront] = reading = new(ReadSeconds);
        return reading.Get(Now, () => Part<IReadOnlyList<OldRoomShopShelf>>(OldRoomShopPart.Storefronts, "the shelves", () =>
        {
            const int viewing = 0;
            var model = _models.Need("Storefront " + storefront, "RRUI.Data.UGCStorefrontModel", it => OldGame.Call(it, "Set", front, viewing));
            // One nobody has set up yet has nothing to load.
            if (!model.Ready && model.Age > EmptySeconds && OldGame.Call(model.It, "DOKCPLJOKIE") is not true) return Array.Empty<OldRoomShopShelf>();
            _dark = model.Failed;
            if (!model.Ready) return null;
            // A package has no name of its own that says what is in it.
            var money = Currencies(room);
            if (money is null && !Broken(MoneyOf(_at.Id)) || money?.Any(one => one.Packs is null && !Broken(PacksOf(one.Id))) == true) return null;
            var shelves = OldGame.Items(OldGame.Get(model.It, "Carousels")).Select((shelf, i) => new OldRoomShopShelf($"{i}", Words(shelf, "BMMEDNPBNHC"),
                OldGame.Items(OldGame.Call(shelf, "NHFFHPOCGKN")).Select(slot => OldGame.Call(slot, "KECFNLPCAHB")).OfType<object>().Select(one => Offer(one, money)).OfType<OldRoomShopOffer>().ToList())).ToList();
            Tell("shelves " + storefront, $"a storefront with {shelves.Count} shelves and {shelves.Sum(s => s.Offers.Count)} things, after {model.Age:0.0} s");
            return shelves;
        }));
    }

    private static OldRoomShopOffer? Offer(object one, IReadOnlyList<OldRoomShopCurrency>? money)
    {
        const int key = 0, consumable = 1, package = 2, clothing = 3;
        var id = GuidIn(one, "EGGMNHFKHOC");
        var (name, picture, price, currency) = (Name(one), Image(one), Long(OldGame.Call(one, "KIMEHCNCKDP")), GuidOrNone(one, "LOEEMGEIJJI"));
        switch (Whole(OldGame.Call(one, "MDGMEKPBJNN")))
        {
            case key: return new(OldRoomShopKind.Key, id, "", name, picture, price, currency);
            case consumable: return new(OldRoomShopKind.Consumable, id, "", name, picture, price, currency);
            case clothing: return new(OldRoomShopKind.Clothing, id, "", name, picture, price, currency);
            case package when money?.FirstOrDefault(c => c.Packs?.Any(p => p.Id == id) == true) is { } of:
                var pack = of.Packs!.First(p => p.Id == id);
                return new(OldRoomShopKind.Pack, id, of.Id, $"{pack.Amount.ToString("N0", CultureInfo.InvariantCulture)} {of.Name}", picture ?? of.Picture, pack.Price, null);
            default: return null; // gone, or of a kind this version doesn't know
        }
    }

    // ── The lines that explain things ──

    /// <summary>The game's own settings for them, so what was hidden on the
    /// new pages stays hidden.</summary>
    private static string LineOf(OldRoomShopKind kind) => kind switch
    {
        OldRoomShopKind.Key => "RoomKey_ShowInfoInDetailView",
        OldRoomShopKind.Consumable => "RoomConsumable_ShowInfoInDetailView",
        _ => "RoomCurrency_ShowInfoInDetailView",
    };

    private static object Settings()
    {
        var container = OldGame.Static("GOBKBBJHBCO", "OICLHHKAKJL")!;
        var find = container.GetType().GetMethods().First(m => m.Name == "HEJAGBNBHFE" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
        return find.MakeGenericMethod(OldGame.Type("GCIJEEDBMMC")).Invoke(container, new object?[] { null }) ?? throw new InvalidOperationException("the game has no settings yet");
    }

    public bool Explains(OldRoomShopKind kind)
    {
        if (!_explains.TryGetValue(kind, out var shows)) _explains[kind] = shows = Or("a line that explains", true, () => OldGame.Call(Settings(), "BEAHDKKBOLM", LineOf(kind), true, 0) is true);
        return shows;
    }

    public void StopExplaining(OldRoomShopKind kind)
    {
        _explains[kind] = false;
        Or("hiding a line", 0, () => { OldGame.Call(Settings(), "OAEIJIAODIM", LineOf(kind), false, 0); return 0; });
    }

    public void OpenCodeOfConduct() => Or("the Code of Conduct", 0, () => { OldGame.Static("HKFMFPEDLGG", "KKKEMHJJMMO", true); return 0; });
}
