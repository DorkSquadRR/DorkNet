// What a room sells: keys, consumables and currencies, laid out like the 2022
// store had its items: cards two next to each other, a page for one thing, and
// the question before buying. Making and editing them is in OldRoomShopOwner.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldRoomShopMenu : OldRoomShopLook
{
    private const int Across = 2, Down = 4, ShelvesDown = 3, OnShelf = 4, LongestTitle = 16;
    private const string GetPlus = "Join RR+", Buying = "Purchase";

    private readonly IOldRoomShopData _data;
    private string _arg = "", _search = "";
    private bool _yours;
    private int _storefront;
    /// <summary>The one a link asked for, until it is found.</summary>
    private string _wanted = "";
    /// <summary>What came out of buying: a page of its own.</summary>
    private (string Title, string Text, string? Picture, OldRoomShopKind Kind, string Again)? _bought;

    public OldRoomShopMenu(IOldRoomShopData data) => _data = data;

    protected override string Start(string arg)
    {
        Forget();
        (_search, _yours, _storefront, _wanted, _bought, _draft, _shares) = ("", false, 0, "", null, null, null);
        B.SetField("search", "");
        (_arg, var part) = Parts(arg);
        var (what, id) = Parts(part);
        if (what == "storefront") _wanted = id;
        return what switch
        {
            "" or "keys" => "keys",
            "currency" when id.Length > 0 => "money:" + id,
            "consumables" or "currency" or "storefronts" or "earnings" => what,
            "key" or "consumable" when id.Length > 0 => part,
            "storefront" => "storefronts",
            // The backpack links with nothing but the consumable's id.
            _ when id.Length == 0 => "consumable:" + what,
            _ => "keys",
        };
    }

    protected override void Closed() => _data.Close();

    protected override void Draw(Box all)
    {
        if (_data.Room(_arg) is not { } room)
        {
            Title("Room Shop");
            Waiting(all, "Loading the room…", _data.Problem(OldRoomShopPart.Room, _arg), () => _data.Reload(OldRoomShopPart.Room, _arg));
            return;
        }
        var (view, id) = Parts(View);
        Title(view switch
        {
            "buy" or "buypack" => "Purchase",
            "bought" => "Room Shop",
            "edit" => (id.Split(':') is { Length: 2 } parts && parts[1].Length > 0 ? "Edit " : "Add ") + Named(KindOf(id.Split(':')[0])),
            "packs" => "Currency Package",
            "pay" => "Select Currency",
            "picture" => "Select Image",
            _ => room.Name.Length <= LongestTitle ? room.Name + " Shop" : "Room Shop",
        });
        switch (view)
        {
            case "key": ItemPage(all, room, OldRoomShopKind.Key, id); break;
            case "consumable": ItemPage(all, room, OldRoomShopKind.Consumable, id); break;
            case "money": CurrencyPage(all, room, id); break;
            case "buy": Ask(all, room, KindOf(Parts(id).Name), Parts(id).Of); break;
            case "buypack": AskPack(all, room, Parts(id).Name, Parts(id).Of); break;
            case "bought": Bought(all); break;
            case "shelf": Shelf(all, room, id); break;
            case "edit": Edit(all, room, KindOf(Parts(id).Name), Parts(id).Of); break;
            case "packs": EditPacks(all, room, id); break;
            case "pay": PayWith(all, room); break;
            case "picture": PickPicture(all, room); break;
            case "full": Dead(all, TooMany(room, KindOf(id)), "OK", Back); break;
            default: Tab(all, room, view); break;
        }
    }

    // ── Words ──

    private static string Named(OldRoomShopKind kind) => kind switch
    {
        OldRoomShopKind.Key => "Key",
        OldRoomShopKind.Consumable => "Consumable",
        _ => "Currency",
    };

    private static string ViewOf(OldRoomShopKind kind) => kind switch { OldRoomShopKind.Key => "key", OldRoomShopKind.Consumable => "consumable", _ => "money" };
    private static OldRoomShopKind KindOf(string view) => view switch { "key" => OldRoomShopKind.Key, "consumable" => OldRoomShopKind.Consumable, _ => OldRoomShopKind.Currency };
    private static string TabOf(OldRoomShopKind kind) => kind switch { OldRoomShopKind.Key => "keys", OldRoomShopKind.Consumable => "consumables", _ => "currency" };
    private static OldRoomShopPart PartOf(OldRoomShopKind kind) => kind switch { OldRoomShopKind.Key => OldRoomShopPart.Keys, OldRoomShopKind.Consumable => OldRoomShopPart.Consumables, _ => OldRoomShopPart.Currencies };

    private IReadOnlyList<OldRoomShopItem>? Items(OldRoomShopRoom room, OldRoomShopKind kind) => kind == OldRoomShopKind.Key ? _data.Keys(room.Id) : _data.Consumables(room.Id);

    private string? MoneyProblem(OldRoomShopRoom room) => _data.Problem(OldRoomShopPart.Currencies, room.Id);
    private string NoBalance(OldRoomShopRoom room) => MoneyProblem(room) is null ? "Loading…" : "Balance not loaded";

    private OldRoomShopCurrency? Money(OldRoomShopRoom room, string? id) => id is null ? null : _data.Currencies(room.Id)?.FirstOrDefault(c => c.Id == id || c.Alias.Length > 0 && c.Alias == id);

    /// <summary>"250 tokens", "250 Gems" or "Free".</summary>
    private string Cost(OldRoomShopRoom room, long price, string? currency) =>
        price <= 0 ? "Free" : currency is null ? $"{Number(price)} {(price == 1 ? "token" : "tokens")}" : $"{Number(price)} {Money(room, currency)?.Name ?? "…"}";

    /// <summary>For a card, where a picture says that it's tokens.</summary>
    private string ShortCost(OldRoomShopRoom room, long price, string? currency) => price > 0 && currency is null ? Number(price) : Cost(room, price, currency);

    private static bool InTokens(long price, string? currency) => price > 0 && currency is null;

    // ── The tabs ──

    private void Tab(Box all, OldRoomShopRoom room, string view)
    {
        var tabs = new List<(string, string)> { ("Keys", "keys"), ("Consumables", "consumables"), ("Currencies", "currency") };
        if (room.HasStorefronts || view == "storefronts") tabs.Add(("Storefronts", "storefronts"));
        if (room.CoOwner || view == "earnings") tabs.Add(("Earnings", "earnings"));
        Tabs(all.Top(TabHeight), tabs.ToArray());
        var body = all.Below(TabHeight, 24);
        switch (view)
        {
            case "currency": Currencies(body, room); break;
            case "storefronts": Storefronts(body, room); break;
            case "earnings": Earnings(body, room); break;
            default: List(body, room, view == "keys" ? OldRoomShopKind.Key : OldRoomShopKind.Consumable); break;
        }
    }

    /// <summary>Search, and the balance with the way to more, as the store had
    /// them.</summary>
    private Box Tools(Box all, string hint, bool yours)
    {
        var row = all.Top(ToolTall);
        const float balance = 440, get = 210, own = 150;
        var end = row.End(balance);
        Amount("tokens", end.LeftOf(get, 20).Inset(0, 8), _data.Tokens is { } tokens ? Number(tokens) : "…", true, 32);
        B.Key("get tokens", end.End(get), "Get Tokens", () => OldMenus.Open("store", "tokens"), OldPaint.Go, size: 30);
        var left = row.LeftOf(balance, 36);
        if (yours)
        {
            B.Key("yours", left.End(own), "Yours", () => { _yours = !_yours; FirstPage(); }, _yours ? OldPaint.Main : OldPaint.Tool, size: 30);
            left = left.LeftOf(own, 20);
        }
        var typed = B.Field("search", left, hint).Trim();
        if (typed != _search) { _search = typed; FirstPage(); }
        return all.Below(ToolTall, Between);
    }

    private bool Found(string name, string about) => _search.Length == 0 || name.Contains(_search, StringComparison.OrdinalIgnoreCase) || about.Contains(_search, StringComparison.OrdinalIgnoreCase);

    private void NothingFound(Box at)
    {
        Dead(at, "Nada! Looks like nothing matches what you're looking for. Try some other keywords.", "Clear Search", () => { _search = ""; B.SetField("search", ""); });
    }

    private void List(Box all, OldRoomShopRoom room, OldRoomShopKind kind)
    {
        var (one, many) = kind == OldRoomShopKind.Key ? ("key", "keys") : ("consumable", "consumables");
        var body = Tools(all, $"Search {many}", yours: true);
        var list = Items(room, kind);
        var foot = body.Foot(Turning);
        var grid = body.Above(Turning, Between);
        if (list is null) { Waiting(grid, $"Loading the {many}…", _data.Problem(PartOf(kind), room.Id), () => _data.Reload(PartOf(kind), room.Id)); return; }

        var turning = Owner(foot, room, kind, list.Count);
        var shown = list.Where(i => (!_yours || i.Owned > 0) && Found(i.Name, i.About)).ToList();
        if (shown.Count == 0)
        {
            if (list.Count == 0) Middle(grid, $"Looks like there are no {many} in this room." + (room.CoOwner && room.IsHere && room.WhyNoChanges.Length == 0 ? $" Add a new {one} using the button below." : ""));
            else if (_search.Length > 0) NothingFound(grid);
            else Dead(grid, $"You don't have any {many} from this room yet.", $"Show All {many[..1].ToUpperInvariant()}{many[1..]}", () => _yours = false);
            return;
        }
        const int perPage = Across * Down;
        var page = Turn(turning, shown.Count, perPage);
        for (var i = 0; i < perPage && page * perPage + i < shown.Count; i++) ItemCard($"card {i}", grid.Cell(i, Across, Down, CardGap), room, kind, shown[page * perPage + i]);
    }

    private void ItemCard(string id, Box at, OldRoomShopRoom room, OldRoomShopKind kind, OldRoomShopItem item)
    {
        var view = ViewOf(kind) + ":" + item.Id;
        var mark = item.WhyNotBuy.Length > 0 && item.Owned == 0 ? "Not for sale" : item.Owned == 0 ? "" : kind == OldRoomShopKind.Key ? "Owned" : $"You have {Number(item.Owned)}";
        var (key, act, color, usable) = ("", (Action?)null, OldPaint.Go, true);
        if (MayEdit(room)) (key, act) = ("Edit", () => OpenEdit(kind, item));
        else if (kind == OldRoomShopKind.Consumable && item.Owned > 0) (key, act, color, usable) = (UseKey(item), () => Use(room, item), OldPaint.Tool, WhyNotUse(room, item).Length == 0);
        else if (item.Owned == 0 && item.WhyNotBuy.Length == 0) (key, act) = (item.Price == 0 ? "Get" : "Buy", () => Enter("buy:" + view));
        Card(id, at, item.Picture, item.Name, ShortCost(room, item.Price, item.Currency), InTokens(item.Price, item.Currency), mark, () => Enter(view), key, act, color, usable);
    }

    private void Currencies(Box all, OldRoomShopRoom room)
    {
        var body = Tools(all, "Search currencies", yours: false);
        var list = _data.Currencies(room.Id);
        var foot = body.Foot(Turning);
        var grid = body.Above(Turning, Between);
        if (list is null) { Waiting(grid, "Loading the currencies…", _data.Problem(OldRoomShopPart.Currencies, room.Id), () => _data.Reload(OldRoomShopPart.Currencies, room.Id)); return; }

        var turning = Owner(foot, room, OldRoomShopKind.Currency, list.Count);
        var shown = list.Where(c => Found(c.Name, c.About)).ToList();
        if (shown.Count == 0)
        {
            if (list.Count > 0) NothingFound(grid);
            else Middle(grid, "Looks like there are no currencies in this room." + (room.MakesCurrencies && room.WhyNoChanges.Length == 0 ? " Add a new currency using the button below." : ""));
            return;
        }
        const int perPage = Across * Down;
        var page = Turn(turning, shown.Count, perPage);
        for (var i = 0; i < perPage && page * perPage + i < shown.Count; i++)
        {
            var one = shown[page * perPage + i];
            void Open() => Enter("money:" + one.Id);
            var edit = MayEdit(room) && room.MakesCurrencies;
            Card($"card {i}", grid.Cell(i, Across, Down, CardGap), one.Picture, one.Name, "", false, one.Balance is { } has ? $"You have {Number(has)}" : NoBalance(room), Open,
                edit ? "Edit" : one.Packs is { Count: > 0 } ? "Get" : "View", edit ? () => OpenEdit(one) : Open);
        }
    }

    // ── One key or consumable ──

    /// <summary>Finds a thing for its page, or says why it isn't there.</summary>
    private bool Finds<T>(Box all, OldRoomShopRoom room, OldRoomShopKind kind, IReadOnlyList<T>? list, T? one) where T : class
    {
        if (one is not null) return true;
        var name = Named(kind).ToLowerInvariant();
        if (list is null) Waiting(all, $"Loading the {name}…", _data.Problem(PartOf(kind), room.Id), () => _data.Reload(PartOf(kind), room.Id));
        else Dead(all, $"This {name} isn't in the room any more.", "Room Shop", () => Go(TabOf(kind)));
        return false;
    }

    private OldRoomShopItem? Item(OldRoomShopRoom room, OldRoomShopKind kind, string id) => Items(room, kind)?.FirstOrDefault(i => i.Id == id || i.Alias.Length > 0 && i.Alias == id);

    private void ItemPage(Box all, OldRoomShopRoom room, OldRoomShopKind kind, string id)
    {
        var item = Item(room, kind, id);
        if (!Finds(all, room, kind, Items(room, kind), item)) return;
        var consumable = kind == OldRoomShopKind.Consumable;
        var mayBuy = item!.WhyNotBuy.Length == 0 && (consumable || item.Owned == 0);
        var note = item.WhyNotBuy.Length > 0 && (consumable || item.Owned == 0) ? item.WhyNotBuy
            : item.Owned > 0 && consumable ? UseNote(room, item) : "";
        var right = Sheet(all, out var foot, note, item.Picture, item.Name,
            Cost(room, item.Price, item.Currency), InTokens(item.Price, item.Currency),
            item.Owned == 0 ? "" : consumable ? $"You have {Number(item.Owned)}" : "Owned", item.Price > 0 ? Balance(room, item.Currency) : null);
        About(right, kind, item.About, consumable
            ? "Consumables are used once and are gone. You can own many and they are found in your Backpack."
            : "Keys unlock Room perks that you own forever.");

        var keys = new List<(string, string, Action, int, bool)>();
        if (MayEdit(room)) keys.Add(("edit", "Edit", () => OpenEdit(kind, item), OldPaint.Go, true));
        if (!mayBuy || keys.Count == 0) keys.Insert(0, ("shop", consumable ? "All Consumables" : "All Keys", () => Go(TabOf(kind)), OldPaint.Go, true));
        if (consumable && item.Owned > 0) keys.Add(("use", UseKey(item), () => Use(room, item), OldPaint.Tool, WhyNotUse(room, item).Length == 0 && !Busy));
        if (mayBuy) keys.Add(("buy", item.Price == 0 ? "Get" : "Buy", () => Enter($"buy:{ViewOf(kind)}:{item.Id}"), OldPaint.Main, true));
        Foot(foot, keys);
    }

    /// <summary>A thing's page as the old store had it: picture, price and
    /// what you have on the left, the name on the right. What's left of the
    /// right side is given back.</summary>
    private Box Sheet(Box all, out Box foot, string note, string? picture, string name, string price, bool tokens, string has, (string Text, Action Press)? balance)
    {
        var body = WithFoot(all, out foot, note);
        var side = Math.Min(500, body.H - 2 * (LowPlate + PlateGap) - 10);
        var left = body.Left(side);
        B.Panel("sheet frame", left.Top(side));
        if (picture is null) B.Word("sheet none", left.Top(side), "No picture", 32, OldWatchUi.Align.Middle);
        else B.Picture("sheet picture", left.Top(side), picture);
        var low = left.Below(side, PlateGap);
        var line = low.Top(LowPlate).Inset(20, 10);
        B.Panel("price plate", low.Top(LowPlate));
        if (price.Length > 0) Amount("price", has.Length > 0 ? line.LeftOf(180, 10) : line, price, tokens, 34);
        if (has.Length > 0) B.Word("has", price.Length > 0 ? line.End(180) : line, has, 30, price.Length > 0 ? OldWatchUi.Align.Right : OldWatchUi.Align.Left, shrink: 20, color: OldPaint.Heading);
        if (balance is { } b) B.Key("balance", low.Below(LowPlate, PlateGap + 6).Top(LowPlate + 4), b.Text, b.Press, OldPaint.Go, size: 28);
        var right = body.RightOf(side);
        Plate("name", right.Top(92), name, 44, shrink: 28, wrap: true);
        return right.Below(92, PlateGap);
    }

    /// <summary>What the player has of what something costs, which leads to
    /// where there is more of it.</summary>
    private (string, Action)? Balance(OldRoomShopRoom room, string? currency)
    {
        if (currency is null) return (_data.Tokens is { } tokens ? $"Balance: {Number(tokens)} tokens" : "Balance: …", () => OldMenus.Open("store", "tokens"));
        if (Money(room, currency) is not { } one) return null;
        return ($"Balance: {(one.Balance is { } has ? Number(has) : "…")} {one.Name}", () => Enter("money:" + one.Id));
    }

    /// <summary>What it is, and the line that explains the kind of thing until
    /// it's hidden for good.</summary>
    private void About(Box at, OldRoomShopKind kind, string about, string explains)
    {
        if (_data.Explains(kind))
        {
            const float tall = 96;
            var line = at.Foot(tall);
            B.Panel("explains plate", line);
            B.Word("explains", line.LeftOf(104, 0).Inset(20, 6), explains, 27, wrap: true, shrink: 22);
            B.Key("hide", line.End(92).Inset(8, 16), "", () => Confirm("Do you want to permanently hide this information?", "Hide Info", () => _data.StopExplaining(kind)), icon: OldIcons.Close);
            at = at.Above(tall, PlateGap);
        }
        B.Panel("about plate", at);
        B.Word("about", at.Inset(20, 16), about.Length > 0 ? about : "There is no description.", 32, OldWatchUi.Align.TopLeft, wrap: true, shrink: 22);
    }

    // ── Using a consumable ──

    private static string UseKey(OldRoomShopItem item) => item.Use switch
    {
        OldRoomShopUse.Waiting => "Using…",
        OldRoomShopUse.Active => "In use",
        _ => item.UseFailed && item.MayRetry ? "Retry" : "Use",
    };

    private static string WhyNotUse(OldRoomShopRoom room, OldRoomShopItem item) =>
        !room.IsHere ? "You can use it once you're in the room."
        : item.Use == OldRoomShopUse.Waiting ? "Waiting for the room…"
        : item.Use == OldRoomShopUse.Active ? "It's working right now."
        : item.UseFailed && !item.MayRetry ? "It didn't work, and can't be tried again right now." : "";

    private static string UseNote(OldRoomShopRoom room, OldRoomShopItem item) =>
        WhyNotUse(room, item) is { Length: > 0 } why ? why : item.UseFailed ? "It didn't work. You still have it, so you can try again." : "";

    private void Use(OldRoomShopRoom room, OldRoomShopItem item) => Do("Using it…", done => _data.Use(room.Id, item.Id, problem => { if (problem is not null && Parts(View).Name != "consumable") Say(problem); done(problem); }), "");

    // ── A currency and its packages ──

    private void CurrencyPage(Box all, OldRoomShopRoom room, string id)
    {
        var one = Money(room, id);
        if (!Finds(all, room, OldRoomShopKind.Currency, _data.Currencies(room.Id), one)) return;
        var right = Sheet(all, out var foot, one!.WhyNotBuy, one.Picture, one.Name, "", false, one.Balance is { } has ? $"You have {Number(has)} {one.Name}" : NoBalance(room), Balance(room, null));
        const float packTall = 104, heading = 44;
        var packs = one.Packs;
        var rows = packs is null || packs.Count == 0 ? 1 : (packs.Count + 1) / 2;
        var sells = right.Foot(heading + 6 + rows * packTall + (rows - 1) * 20);
        About(right.Above(sells.H, 18), OldRoomShopKind.Currency, one.About, "Currencies are used to purchase Keys and Consumables in this room only.");
        B.Word("packs", sells.Top(heading), "Available packages", 32, color: OldPaint.Heading);
        var grid = sells.Below(heading, 6);
        if (packs is null)
        {
            if (MoneyProblem(room) is null) Middle(grid, "Loading the packages…");
            else B.Key("again", grid.Top(Math.Min(grid.H, 90)), "Try Again", () => _data.Reload(OldRoomShopPart.Currencies, room.Id), OldPaint.Main, detail: "The packages couldn't be loaded.");
        }
        else if (packs.Count == 0) B.Word("no packs", grid, "This currency isn't for sale.", 30, wrap: true, shrink: 24);
        else for (var i = 0; i < packs.Count; i++)
        {
            var pack = packs[i];
            B.Key("pack " + i, grid.Cell(i, 2, rows, 20), $"{Number(pack.Amount)} {one.Name}", () => Enter($"buypack:{one.Id}:{pack.Id}"), OldPaint.Go, size: 34, detail: "for " + Cost(room, pack.Price, null), usable: one.WhyNotBuy.Length == 0);
        }

        var keys = new List<(string, string, Action, int, bool)> { ("shop", "All Currencies", () => Go("currency"), OldPaint.Go, true) };
        if (MayEdit(room) && room.MakesCurrencies) keys.Add(("edit", "Edit", () => OpenEdit(one), OldPaint.Go, true));
        Foot(foot, keys);
    }

    // ── Buying: the old page asked, with Back and Confirm below ──

    private void Ask(Box all, OldRoomShopRoom room, OldRoomShopKind kind, string id)
    {
        var item = Item(room, kind, id);
        if (!Finds(all, room, kind, Items(room, kind), item)) return;
        var consumable = kind == OldRoomShopKind.Consumable;
        if (!consumable && item!.Owned > 0 && !Busy) { Dead(all, "You already own this key.", "All Keys", () => Go("keys")); return; }
        if (item!.WhyNotBuy.Length > 0) { Dead(all, item.WhyNotBuy, consumable ? "All Consumables" : "All Keys", () => Go(TabOf(kind))); return; }
        var pays = Money(room, item.Currency);
        if (item.Currency is not null && item.Price > 0 && pays is null)
        {
            if (_data.Currencies(room.Id) is null) Waiting(all, "Loading the currency…", _data.Problem(OldRoomShopPart.Currencies, room.Id), () => _data.Reload(OldRoomShopPart.Currencies, room.Id));
            else Dead(all, $"The currency needed for this {(consumable ? "consumable" : "key")} could not be found. It may be under moderation. Try again later!", "Room Shop", () => Go(TabOf(kind)));
            return;
        }
        var saving = _data.Saving(room.Id, kind, item.Id);
        var price = saving?.Price ?? item.Price;
        Question(all, room, item.Name, item.Picture, item.Price, saving, pays, item.ForPlus, "the room creator", "room", () =>
            Do("Purchasing…", done => _data.Buy(room.Id, kind, item.Id, price, done), "", () => Finish(kind, Named(kind) + " Purchased",
                $"Thanks for purchasing {item.Name}!" + (consumable ? " You can find it in your backpack." : ""), item.Picture, $"{ViewOf(kind)}:{item.Id}")));
    }

    private void AskPack(Box all, OldRoomShopRoom room, string currency, string id)
    {
        var one = Money(room, currency);
        if (!Finds(all, room, OldRoomShopKind.Currency, _data.Currencies(room.Id), one)) return;
        if (one!.Packs is null) { Waiting(all, "Loading the package…", MoneyProblem(room), () => _data.Reload(OldRoomShopPart.Currencies, room.Id)); return; }
        if (one.Packs.FirstOrDefault(p => p.Id == id) is not { } pack) { Dead(all, "This package isn't for sale any more.", one.Name.Length > 14 ? "Other Packages" : $"All {one.Name}", () => Swap("money:" + one.Id)); return; }
        var name = $"{Number(pack.Amount)} {one.Name}";
        var saving = _data.Saving(room.Id, OldRoomShopKind.Pack, pack.Id);
        var price = saving?.Price ?? pack.Price;
        Question(all, room, name, one.Picture, pack.Price, saving, null, false, "the room creator and the currency creator", "currency", () =>
            Do("Purchasing…", done => _data.Buy(room.Id, OldRoomShopKind.Pack, pack.Id, price, done), "", () => Finish(OldRoomShopKind.Pack, "Currency Purchased!", $"You bought {name}.", one.Picture, "money:" + one.Id)));
    }

    /// <param name="pays">The currency it costs, or null for tokens.</param>
    private void Question(Box all, OldRoomShopRoom room, string name, string? picture, long usual, OldRoomShopSaving? saving, OldRoomShopCurrency? pays, bool forPlus, string between, string what, Action buy)
    {
        var price = saving?.Price ?? usual;
        var body = WithFoot(all, out var foot);
        B.Panel("ask plate", body);
        body = body.Inset(40, 22);
        var cost = Cost(room, price, pays?.Id);
        B.Word("ask", body.Top(100), price == 0 ? $"Get {name} for free?" : $"Buy {name} for {cost}?", 42, OldWatchUi.Align.Middle, wrap: true, shrink: 28);
        var (have, unit) = pays is null ? (_data.Tokens, "tokens") : (pays.Balance, pays.Name);
        var short_ = price > 0 && have is { } h && h < price ? price - h : 0;
        var join = forPlus && !room.Plus;
        if (saving is not null) B.Word("saves", body.Below(100, 2).Top(42), $"You save: {Cost(room, usual - price, pays?.Id)} with {saving.With}", 30, OldWatchUi.Align.Middle, shrink: 22);
        var top = saving is null ? 100 : 142;
        B.Word("after", body.Below(top, 4).Top(44), join ? "Only RR+ members can buy this." : price == 0 ? "" : have is not { } has ? pays is null || MoneyProblem(room) is null ? "Loading your balance…" : "Your balance couldn't be loaded. Go back and try again in a moment."
            : short_ > 0 ? $"You have {Number(has)}. You need {Number(short_)} more {unit}." : $"You have {Number(has)}, and {Number(has - price)} after this.", 30, OldWatchUi.Align.Middle, shrink: 22, color: OldPaint.Heading);
        const float agreement = 84;
        var mid = body.Below(top + 48, 16).Above(agreement, 16);
        if (picture is not null) B.Picture("ask picture", Center(mid, mid.H), picture);
        B.Word("agreement", body.Foot(agreement),
            $"This purchase is between you and {between}. If you find the {what} is misrepresented or violates the Code of Conduct, please report it.", 26, OldWatchUi.Align.Middle, wrap: true, shrink: 22);

        B.Key("no", foot.Part(0, 3), "Back", Back, OldPaint.Go);
        B.Key("conduct", foot.Part(1, 3), "Code of Conduct", () => Confirm("The Code of Conduct opens in your web browser.", "Open", _data.OpenCodeOfConduct), OldPaint.Tool);
        var last = foot.Part(2, 3);
        if (join) B.Key("plus", last, GetPlus, () => OldMenus.Open("store", "plus"), OldPaint.Main);
        else if (short_ == 0) B.Key("yes", last, price == 0 ? "Get" : Buying, buy, OldPaint.Main, usable: !Busy && (price == 0 || have is not null));
        else if (pays is null) B.Key("more", last, "Get Tokens", () => OldMenus.Open("store", "tokens"), OldPaint.Main);
        else B.Key("more", last, "Get " + pays.Name, () => Enter("money:" + pays.Id), OldPaint.Main);
    }

    private void Finish(OldRoomShopKind kind, string title, string text, string? picture, string again)
    {
        _bought = (title, text, picture, kind, again);
        Swap("bought");
    }

    private void Bought(Box all)
    {
        if (_bought is not { } b) { Dead(all, "That's done.", "Room Shop", () => Go("keys")); return; }
        var body = WithFoot(all, out var foot);
        B.Panel("bought plate", body);
        body = body.Inset(40, 24);
        B.Word("bought title", body.Top(70), b.Title, 48, OldWatchUi.Align.Middle, shrink: 30);
        B.Word("bought text", body.Foot(100), b.Text, 32, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
        var mid = body.Below(70, 20).Above(100, 20);
        if (b.Picture is not null) B.Picture("bought picture", Center(mid, mid.H), b.Picture);
        var keys = new List<(string, string, Action, int, bool)> { ("shop", "Back to Shop", () => Go(TabOf(b.Kind)), b.Kind == OldRoomShopKind.Consumable ? OldPaint.Go : OldPaint.Main, true) };
        if (b.Kind == OldRoomShopKind.Consumable)
        {
            keys.Add(("backpack", "View Backpack", () => OldMenus.Open("backpack", ""), OldPaint.Go, true));
            keys.Add(("again", "Use or Buy More", () => Swap(b.Again), OldPaint.Main, true));
        }
        Foot(foot, keys);
    }

    // ── What the storefronts in the room show ──

    private void Storefronts(Box all, OldRoomShopRoom room)
    {
        var foot = all.Foot(Turning);
        var body = all.Above(Turning, Between);
        if (_data.Storefronts(room.Id) is not { } list) { Waiting(body, "Loading the storefronts…", _data.Problem(OldRoomShopPart.Storefronts, room.Id), () => _data.Reload(OldRoomShopPart.Storefronts, room.Id)); return; }
        if (list.Count == 0) { Middle(body, "There are no storefronts in this room."); return; }
        if (_wanted.Length > 0 && list.ToList().IndexOf(_wanted) is >= 0 and var asked) _storefront = asked;
        _wanted = "";
        _storefront = Math.Clamp(_storefront, 0, list.Count - 1);
        var down = list.Count > 1 ? ShelvesDown - 1 : ShelvesDown; // the choice takes the place of one
        if (list.Count > 1)
        {
            Choice("storefront", body.Top(ToolHeight), "Storefront in this room", $"{_storefront + 1} of {list.Count}", by => { _storefront = (_storefront + by + list.Count) % list.Count; FirstPage(); });
            body = body.Below(ToolHeight, 18);
        }
        var front = list[_storefront];
        if (_data.Shelves(room.Id, front) is not { } shelves) { Waiting(body, "Loading the shelves…", _data.Problem(OldRoomShopPart.Storefronts, room.Id), () => _data.Reload(OldRoomShopPart.Storefronts, room.Id)); return; }
        var editing = room.CoOwner && room.IsHere;
        if (shelves.Count == 0) { Middle(body, editing ? "It's an Empty Shelf! Add a Carousel to start customizing your store. Point your Maker Pen at the storefront and open its settings." : "It's an Empty Shelf! There is nothing in this storefront yet."); return; }
        var several = shelves.Count > down;
        if (!several && !editing) body = body with { H = body.H + 40 };
        if (editing) B.Word("shelf help", several ? foot.LeftOf(420, 30) : foot, "To change the shelves, point your Maker Pen at the storefront and open its settings.", 26, wrap: true, shrink: 22);
        var page = Turn(editing && several ? foot.End(420) : foot, shelves.Count, down);
        for (var i = 0; i < down && page * down + i < shelves.Count; i++)
        {
            var shelf = shelves[page * down + i];
            var row = body.Row(i, down, 20);
            var id = $"shelf {i}";
            B.Panel(id + " plate", row);
            var label = row.Left(270).Inset(18, 10);
            B.Word(id + " name", label.Above(64, 6), shelf.Name.Length > 0 ? shelf.Name : "Carousel", 32, wrap: true, shrink: 22);
            if (shelf.Offers.Count > OnShelf) B.Key(id + " all", label.Foot(62), "See All", () => Enter($"shelf:{front}:{shelf.Id}"), OldPaint.Go, size: 30);
            if (shelf.Offers.Count == 0) { B.Word(id + " none", row.RightOf(270, 0).Inset(18, 10), "Nothing on this shelf yet.", 28); continue; }
            for (var j = 0; j < OnShelf && j < shelf.Offers.Count; j++) OnTheShelf($"{id} {j}", row.RightOf(270, 0).Inset(12, 10).Part(j, OnShelf, 22), room, shelf.Offers[j]);
        }
    }

    private void OnTheShelf(string id, Box at, OldRoomShopRoom room, OldRoomShopOffer offer)
    {
        const float words = 58;
        var side = at.H - words - 8;
        B.Tile(id, Center(at.Top(side), side), offer.Picture, "No picture", () => Open(offer));
        B.Word(id + " name", at.Foot(words).Top(30), offer.Name, 24, OldWatchUi.Align.Middle, shrink: 20);
        B.Word(id + " price", at.Foot(27), Cost(room, offer.Price, offer.Currency), 23, OldWatchUi.Align.Middle, shrink: 20, color: OldPaint.Heading);
    }

    private void Open(OldRoomShopOffer offer)
    {
        switch (offer.Kind)
        {
            case OldRoomShopKind.Clothing: OldMenus.Open("creations", "clothing:" + offer.Id); break;
            case OldRoomShopKind.Pack: Enter($"buypack:{offer.Of}:{offer.Id}"); break;
            default: Enter($"{ViewOf(offer.Kind)}:{offer.Id}"); break;
        }
    }

    private void Shelf(Box all, OldRoomShopRoom room, string id)
    {
        var (front, shelfId) = Parts(id);
        if (_data.Shelves(room.Id, front) is not { } shelves) { Waiting(all, "Loading the shelf…", _data.Problem(OldRoomShopPart.Storefronts, room.Id), () => _data.Reload(OldRoomShopPart.Storefronts, room.Id)); return; }
        if (shelves.FirstOrDefault(s => s.Id == shelfId) is not { } shelf) { Dead(all, "This shelf isn't in the storefront any more.", "Storefronts", () => Go("storefronts")); return; }
        B.Word("shelf title", all.Top(60), shelf.Name.Length > 0 ? shelf.Name : "Carousel", 40, shrink: 26);
        var body = all.Below(60, 16);
        if (shelf.Offers.Count == 0) { Middle(body, "Nothing on this shelf yet."); return; }
        const int perPage = Across * Down;
        var page = Turn(body.Foot(Turning), shelf.Offers.Count, perPage);
        var grid = body.Above(Turning, Between);
        for (var i = 0; i < perPage && page * perPage + i < shelf.Offers.Count; i++)
        {
            var offer = shelf.Offers[page * perPage + i];
            Card($"card {i}", grid.Cell(i, Across, Down, CardGap), offer.Picture, offer.Name, ShortCost(room, offer.Price, offer.Currency), InTokens(offer.Price, offer.Currency), "", () => Open(offer), "View", () => Open(offer));
        }
    }
}
