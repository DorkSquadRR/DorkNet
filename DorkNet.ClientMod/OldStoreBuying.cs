// One thing from the store: what it is, what it costs, trying it, buying it,
// and giving it to someone.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldStoreMenu
{
    private const string Purchase = "Purchase", MoreTokens = "Get more Tokens", GiveAsGift = "Give as Gift";
    internal const string StillInBox = "This is in a gift box you haven't opened. Open it to get it.";
    private const int GiftWords = 150, FreeGiftWords = 250;

    /// <summary>What's being done, on the view that waits for it.</summary>
    private (string View, string Says)? _doing;
    private (string View, string Text)? _problem;
    /// <summary>What came out of it: a page of its own. Without a press its key
    /// leads back to the store.</summary>
    private (string Title, string Text, OldStoreItem? Item, string Key, Action? Press)? _done;
    private int _turn;
    private string _group = "nearby";
    private OldStorePerson? _receiver;
    private readonly List<OldStorePerson> _chosen = new();

    private void Forget()
    {
        _turn++;
        (_doing, _problem, _done, _receiver, _group) = (null, null, null, null, "nearby");
        _chosen.Clear();
    }

    private void DrawBuying(Box all, string view, string id)
    {
        if (_problem is { } p && p.View != View) _problem = null;
        switch (view)
        {
            case "item": Item(all, long.Parse(id)); break;
            case "pick": Pick(all, long.Parse(id)); break;
            case "give": Give(all, long.Parse(id)); break;
            case "done": Done(all); break;
            default: DrawExtras(all, view); break;
        }
    }

    /// <summary>Does something that takes a while. The page says so; what went
    /// wrong shows on it. If the player has left by then, a line tells them.</summary>
    private void Do(string says, Action<Action<string?>> act, Action ok, string okText)
    {
        var (view, turn) = (View, ++_turn);
        (_doing, _problem) = ((view, says), null);
        act(problem =>
        {
            if (turn != _turn) return;
            _doing = null;
            if (View != view) Say(problem ?? okText);
            else if (problem is not null) _problem = (view, problem);
            else ok();
        });
    }

    private void Finish(string title, string text, OldStoreItem? item, string key, Action? press = null)
    {
        _done = (title, text, item, key, press);
        Swap("done");
    }

    private const string BoxLater = "The box will be in front of you in the next room. Open it to get what's inside.";

    /// <summary>What was bought is in the gift box in front of the player: the
    /// watch gets out of the way. When the game doesn't want a box here, the page
    /// tells when it comes.</summary>
    private void Unpack(Action tell)
    {
        if (!_data.Boxed) { tell(); return; }
        Go(LastTab);
        OldMenus.CloseWatch();
    }

    private void Done(Box all)
    {
        if (_done is not { } done) { Middle(all, "That's done."); return; }
        Title("Store");
        B.Panel("done plate", all.Above(90, 28));
        var mid = all.Above(90, 28).Inset(60, 24);
        B.Word("done title", mid.Top(70), done.Title, 50, OldWatchUi.Align.Middle, shrink: 30);
        var text = mid.Below(70, 10);
        if (done.Item is not null)
        {
            var side = text.H - 170;
            ItemPicture("done picture", new(all.X + (all.W - side) / 2, text.Y, side, side), done.Item);
            text = text.Foot(150);
        }
        B.Word("done text", text, done.Text, 34, OldWatchUi.Align.Middle, wrap: true, shrink: 26);
        if (done.Press is null) { B.Key("done key", all.Foot(90).Inset(400, 0), done.Key, () => Go(LastTab), OldPaint.Main); return; }
        B.Key("back to store", all.Foot(90).Part(0, 2), "Back to Store", () => Go(LastTab), OldPaint.Go);
        B.Key("done key", all.Foot(90).Part(1, 2), done.Key, done.Press, OldPaint.Main);
    }

    /// <summary>What went wrong here, above the buttons.</summary>
    private void Problem(Box at, string otherwise = "")
    {
        var text = _problem?.Text ?? otherwise;
        if (text.Length > 0) B.Word("problem", at, text, 30, OldWatchUi.Align.Middle, wrap: true, shrink: 20, color: _problem is null ? OldPaint.White : OldPaint.Heading);
    }

    private bool CanPay(int price) => Me.Tokens is not { } have || have >= price;

    /// <summary>The balance after buying, or how much is missing.</summary>
    private string Afterwards(int price) => Me.Tokens is not { } have ? ""
        : have >= price ? $"You have {Many(have, "token")}, and {Number(have - price)} after this."
        : $"You have {Many(have, "token")}. You need {Number(price - have)} more.";

    // ── An item: the old page asked "Buy … for … tokens?" right away ──

    private void Item(Box all, long id)
    {
        Title(_giftTo is { } to ? "Gift for " + to.Name : "Store");
        var one = _data.Item(id);
        if (Waits(all, one.Value is not null, one.Problem, () => _data.Reload("item"))) return;
        var item = one.Value!;
        var gone = item.Left is { } left && left <= TimeSpan.Zero;
        var forSale = item.Price is not null && !gone;
        var price = item.Price ?? 0;
        var join = item.MembersOnly && !Me.Plus;
        var gifting = _giftTo is not null;

        var foot = all.Foot(90);
        var body = all.Above(90, 24);
        B.Panel("item plate", body);
        body = body.Inset(24, 20);
        var wide = Math.Min(480, body.H - 66 - 24 - 66 - 20);
        var side = body.Left(wide);
        ItemPicture("item picture", side.Top(wide), item);
        var below = side.Below(wide, 20);
        if (item.Wearable && !item.Owned && !item.InBox && !gifting)
            B.Key("try", below.Top(66), item.Trying ? "Take It Off" : "Try", () => TryOn(item), item.Trying ? OldPaint.Main : OldPaint.Tool, icon: OldIcons.Shirt);
        var small = below.Foot(66);
        if (!gifting) B.Key("wish", small, item.Wished ? "On Wishlist" : "Wishlist", () => _data.Wish(id, !item.Wished, problem => Say(problem ?? (item.Wished ? "Removed from your wishlist." : "Added to your wishlist."))),
            item.Wished ? OldPaint.Main : OldPaint.Tool, size: 30, icon: OldIcons.Heart);

        var right = body.RightOf(wide, 36);
        var asks = forSale && (!item.Owned && !item.InBox || gifting) && (!join || gifting);
        B.Word("item name", right.Top(110), asks ? gifting ? $"Buy {item.Name} as a gift for {_giftTo!.Name} for {Tokens(price)}?" : $"Buy {item.Name} for {Tokens(price)}?" : item.Name,
            42, OldWatchUi.Align.Left, wrap: true, shrink: 26);
        var y = right.Below(110, 8);
        var facts = new List<string>();
        if (item.Stars > 0) facts.Add(item.Stars + "-Star");
        if (item.MembersOnly) facts.Add("Rec Room Plus Members Item");
        if (item.Owned) facts.Add(gifting ? "Owned by you" : "Already Owned");
        if (item.InBox && !gifting) facts.Add("In a gift box");
        if (facts.Count > 0) { B.Word("item facts", y.Top(36), string.Join(", ", facts), 28, shrink: 20, color: OldPaint.Heading); y = y.Below(36, 6); }
        if (item.Was is { } was && forSale)
        {
            B.Word("item sale", y.Top(36), $"{(item.Discount.Length > 0 ? item.Discount + ": " : "")}{Percent(was, price)}% off. You save {Number(was - price)} tokens.{(item.SaleLeft is { } s ? $" Ends in {Time(s)}." : "")}", 28, shrink: 20, color: OldPaint.Heading);
            y = y.Below(36, 6);
        }
        if (item.Left is { } l) { B.Word("item left", y.Top(36), gone ? "No longer for sale." : $"Gone in {Time(l)}.", 28, shrink: 20, color: OldPaint.Heading); y = y.Below(36, 6); }

        var says = item.Price is null ? "This item isn't sold in the store."
            : gone ? "This item is unavailable."
            : gifting && item.MembersOnly ? "Rec Room Plus Members items cannot be given as gifts."
            : item.InBox && !gifting ? StillInBox
            : item.Owned && !gifting ? item.Wearable ? "You own this. Find it in your wardrobe." : "You own this."
            : join && !gifting ? "Only Rec Room Plus members can buy this item."
            : Afterwards(price);
        B.Panel("item line", y.Foot(70) with { X = y.X, W = y.W }, OldPaint.White, 0.08f);
        Problem(y.Foot(70).Inset(10, 0), says);
        y = y.Above(70, 14);
        B.Word("item about", y, item.About, 30, OldWatchUi.Align.TopLeft, wrap: true, shrink: 20);

        B.Key("cancel", foot.Part(0, 3), "Back", LeaveOrBack, OldPaint.Go);
        if (gifting)
        {
            B.Key("gift", foot.RightOf(foot.Part(0, 3).W), CanPay(price) || !forSale ? GiveAsGift : MoreTokens, () => { if (CanPay(price)) StartGift(item, _giftTo); else Enter("tokens"); },
                OldPaint.Main, usable: forSale && !item.MembersOnly);
            return;
        }
        B.Key("gift", foot.Part(1, 3), GiveAsGift, () => StartGift(item, null), detail: item.MembersOnly ? "Not for RR+ items" : "", usable: forSale && !item.MembersOnly);
        var last = foot.Part(2, 3);
        if (item.Owned && item.Wearable) B.Key("buy", last, "Wardrobe", () => OldMenus.Open("wardrobe", ""), OldPaint.Main);
        else if (join && forSale) B.Key("buy", last, "About RR+", () => Enter("plus"), OldPaint.Go, size: 32);
        else if (forSale && !item.Owned && !item.InBox && !CanPay(price)) B.Key("buy", last, MoreTokens, () => Enter("tokens"), OldPaint.Main, size: 32);
        else B.Key("buy", last, Purchase, () => Do($"Purchasing {item.Name}...", done => _data.BuyItem(id, price, done), () => Unpack(() => Finish("Got it!",
            $"{item.Name} is in a gift box. {BoxLater}", item, "Okay")), $"You bought {item.Name}. It's in a gift box."), OldPaint.Main, usable: forSale && !item.Owned && !item.InBox);
    }

    private static string Tokens(int price) => price == 0 ? "free" : Many(price, "token");

    /// <summary>Opened from another menu there's no view before this one.</summary>
    private void LeaveOrBack()
    {
        var was = View;
        Back();
        if (View == was) Go(LastTab);
    }

    // ── Giving ──

    private void StartGift(OldStoreItem item, OldStorePerson? to)
    {
        if (_data.Level is not { } level) { Say("Your level is still loading. Try again in a moment."); return; }
        if (level < _data.GiftLevel) { _problem = (View, $"You need to be at least level {_data.GiftLevel} before you can gift items!"); return; }
        _receiver = to;
        B.SetField("gift message", "");
        Enter((to is null ? "pick:" : "give:") + item.Id);
    }

    private void Pick(Box all, long id)
    {
        Title("Choose a player to gift");
        People(all, person => { _receiver = person; B.SetField("gift message", ""); Enter("give:" + id); }, _ => false);
    }

    private void People(Box all, Action<OldStorePerson> press, Func<OldStorePerson, bool> chosen, int rows = 5)
    {
        var groups = new[] { ("nearby", "Nearby"), ("close", "Close Friends"), ("all", "All Friends") };
        for (var i = 0; i < 3; i++)
        {
            var group = groups[i].Item1;
            B.Key("group " + group, all.Top(TabTall).Part(i, 3), groups[i].Item2, () => _group = group, _group == group ? OldPaint.Main : OldPaint.Go, size: 32);
        }
        var body = all.Below(TabTall, 26);
        var list = _data.People(_group);
        if (Waits(body, list.Items is not null, list.Problem, () => _data.Reload("people"))) return;
        if (list.Items!.Count == 0)
        {
            Middle(body, _group switch { "nearby" => "Nobody else is in this room.", "close" => "None of your friends are close friends yet. All Friends has everyone.", _ => "You have no friends here yet. Add some from their profile." });
            return;
        }
        var grid = body.Above(Turning, 22);
        var page = Turn("people " + _group, body.Foot(Turning), list.Items.Count, rows * 3, list.More, () => _data.LoadMore("people", new(_group)));
        for (var i = 0; i < rows * 3 && page * rows * 3 + i < list.Items.Count; i++)
        {
            var person = list.Items[page * rows * 3 + i];
            var at = grid.Cell(i, 3, rows, 20);
            if (chosen(person)) B.Panel("chosen " + i, at.Inset(-8, -6), OldPaint.Main, 0.9f);
            PersonRow("person " + i, at, person.Picture, person.Name, person.Detail, () => press(person));
        }
    }

    private void Give(Box all, long id)
    {
        Title(GiveAsGift);
        if (_receiver is not { } to || _data.Item(id).Value is not { } item) { Middle(all, "Loading..."); return; }
        var price = item.Price ?? 0;
        var foot = all.Foot(90);
        var body = all.Above(90, 24);
        B.Panel("give plate", body);
        body = body.Inset(40, 26);
        ItemPicture("give picture", body.Top(240) with { X = body.X + body.W / 2 - 270, W = 240 }, item);
        B.Picture("give to", body.Top(240) with { X = body.X + body.W / 2 + 30, W = 240 }, to.Picture);
        B.Word("give words", body.Below(240, 16).Top(100), $"Buy {item.Name} as a gift for {to.Name} for {Tokens(price)}?", 38, OldWatchUi.Align.Middle, wrap: true, shrink: 26);
        var rest = body.Below(356, 14);
        var message = "";
        if (Me.Junior) B.Word("message off", rest.Top(ToolTall + 34), "Customizing gift messages is disabled for Junior accounts [=)]", 30, OldWatchUi.Align.Middle, shrink: 20);
        else message = Message(rest.Above(56, 8), "gift message", GiftWords);
        Problem(rest.Foot(56), Afterwards(price));

        B.Key("cancel", foot.Part(0, 3), "Back", Back, OldPaint.Go);
        B.Key("someone else", foot.Part(1, 3), "Someone Else", () => { if (_giftTo is not null) _giftTo = null; Swap("pick:" + id); }, OldPaint.Go, size: 32);
        if (!CanPay(price)) { B.Key("send", foot.Part(2, 3), MoreTokens, () => Enter("tokens"), OldPaint.Main, size: 32); return; }
        B.Key("send", foot.Part(2, 3), "Send Gift", () =>
        {
            if (message.Length > GiftWords) { _problem = (View, $"Your message is too long. {GiftWords} characters is the most."); return; }
            Do("Processing...", done => _data.GiveItem(id, price, to.Id, message, done), () => Finish("Your Gift is Sent!",
                $"Hooray! You've successfully sent a gift to {to.Name}. They will receive it soon.", item, "Yay!"), $"Your gift to {to.Name} is sent!");
        }, OldPaint.Main);
    }

    /// <summary>Room to write to someone, with how much of it is left.</summary>
    private string Message(Box at, string id, int most)
    {
        B.Word(id + " name", at.Top(32).LeftOf(160), "Message", 26, color: OldPaint.Heading);
        var text = B.Field(id, at.Below(32, 2).Top(120), "Enter your message here...", limit: most, lines: true).Trim();
        B.Word(id + " count", at.Top(32).End(140), $"{text.Length} / {most}", 26, OldWatchUi.Align.Right, color: text.Length > most ? OldPaint.Heading : OldPaint.White);
        return text;
    }
}
