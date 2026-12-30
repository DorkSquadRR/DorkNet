// Where tokens and Rec Room Plus come from: neither is sold here, and the pages
// for them say so. And Friendotron's gift of the day, sorting out what was only
// tried on, and inventions on trial.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldStoreMenu
{
    private void DrawExtras(Box all, string view)
    {
        switch (view)
        {
            case "plus": Plus(all); break;
            case "friendotron": Friendotron(all); break;
            case "free pick": FreePick(all); break;
            case "free send": FreeSend(all); break;
            case "worn": Worn(all); break;
            case "trials": Trials(all); break;
            default: Middle(all, "There's nothing here."); break;
        }
    }

    // ── Tokens and Rec Room Plus: no money is taken for either ──

    private void Tokens(Box body)
    {
        B.Panel("tokens plate", body);
        body = body.Inset(40, 26);
        B.Word("tokens title", body.Top(64), "How to get tokens", 46, OldWatchUi.Align.Middle, shrink: 30);
        B.Word("tokens about", body.Below(64, 0).Top(50), "Tokens aren't sold for money here. You earn them as you play.", 32, OldWatchUi.Align.Middle, shrink: 22);
        var rows = body.Below(114, 20);
        var ways = new List<(string Text, string Key, Action Press)>
        {
            ("Finish challenges. They're new every week.", "Challenges", () => OldMenus.Open("challenges", "")),
            ("Play games: after a round you can get a gift, and every level you reach brings tokens too.", "Find a Game", () => OldMenus.Open("rooms", "")),
        };
        if (Me.SeesCreations) ways.Add(("Sell inventions and clothing you made to other players.", "My Creations", () => OldMenus.Open("creations", "")));
        for (var i = 0; i < ways.Count; i++)
        {
            var row = rows.Row(i, 3, 18);
            var (text, key, press) = ways[i];
            row = row with { H = Math.Min(row.H, 110) };
            B.Panel("way plate " + i, row, OldPaint.White, 0.08f);
            B.Word("way " + i, row.LeftOf(330).Inset(24, 6), text, 32, wrap: true, shrink: 24);
            B.Key("way key " + i, row.End(300).Inset(12, 12), key, press, OldPaint.Go, size: 32);
        }
    }

    private void Plus(Box all)
    {
        Title("Rec Room Plus");
        B.Panel("plus plate", all.Above(90, 24));
        var body = all.Above(90, 24).Inset(100, 40);
        B.Word("plus title", body.Top(body.H * 0.4f), Me.Plus ? "You're a Rec Room Plus member" : "You're not a Rec Room Plus member", 48, OldWatchUi.Align.Middle, wrap: true, shrink: 30);
        B.Word("plus about", body.Below(body.H * 0.4f, 0), "Memberships aren't sold here, and nothing in this store costs money. Everything in it is for tokens"
            + (HasMembersItems && !Me.Plus ? ", except for the few items only members can buy." : ".")
            + (Me.PlusPercent <= 0 ? "" : Me.Plus ? $" You get {Me.PlusPercent}% off its prices." : $" Members get {Me.PlusPercent}% off its prices."), 36, OldWatchUi.Align.Top, wrap: true, shrink: 26);
        var foot = all.Foot(90);
        B.Key("cancel", foot.Part(0, 2), "Back", LeaveOrBack, OldPaint.Go);
        B.Key("visit", foot.Part(1, 2), "Visit Store", () => Go(LastTab), OldPaint.Main);
    }

    // ── Friendotron ──

    private void Friendotron(Box all)
    {
        Title("Friendotron");
        var one = _data.Friendotron;
        if (Waits(all, one.Value is not null, one.Problem, () => _data.Reload("friendotron"))) return;
        var box = one.Value!;
        B.Panel("free plate", all.Above(90, 24));
        var mid = all.Above(90, 24).Inset(80, 40);
        B.Word("free title", mid.Top(80), "Friendotron Daily Gift Box", 50, OldWatchUi.Align.Middle, shrink: 30);
        B.Word("free price", mid.Below(80, 10).Top(60), box.Sent ? "Sold Out" : "FREE", 44, OldWatchUi.Align.Middle, color: OldPaint.Heading);
        B.Word("free about", mid.Below(150, 20).Top(170), box.Sent ? "You've sent today's gift. Come back tomorrow to send more gifts with Friendotron!"
            : box.People == 1 ? "Send one player a free gift every day. What's in the box is a surprise." : $"Send up to {box.People} players a free gift every day. What's in the box is a surprise.", 36, OldWatchUi.Align.Middle, wrap: true, shrink: 26);
        B.Key("cancel", all.Foot(90).Part(0, 2), "Back", LeaveOrBack, OldPaint.Go);
        B.Key("send free", all.Foot(90).Part(1, 2), "Send Free Gift", () => { _chosen.Clear(); Enter("free pick"); }, OldPaint.Main, usable: !box.Sent);
    }

    private void FreePick(Box all)
    {
        Title("Choose who gets it");
        var most = Math.Max(1, _data.Friendotron.Value?.People ?? 1);
        People(all.Above(80, 16), person =>
        {
            if (_chosen.RemoveAll(c => c.Id == person.Id) > 0) return;
            if (most == 1) _chosen.Clear();
            if (_chosen.Count >= most) { Say($"You can pick {most} players. Take one off the list first."); return; }
            _chosen.Add(person);
        }, person => _chosen.Any(c => c.Id == person.Id), rows: 4);
        var foot = all.Foot(80);
        B.Word("chosen", foot.LeftOf(320), _chosen.Count == 0 ? $"Pick {(most == 1 ? "a player" : $"up to {most} players")}." : "For " + string.Join(", ", _chosen.Select(c => c.Name)), 30, wrap: true, shrink: 20);
        B.Key("next", foot.End(300), "Next", () => { B.SetField("free message", ""); Enter("free send"); }, OldPaint.Main, usable: _chosen.Count > 0);
    }

    private void FreeSend(Box all)
    {
        Title("Friendotron");
        var names = string.Join(", ", _chosen.Select(c => c.Name));
        B.Panel("free send plate", all.Above(90, 24));
        var body = all.Above(90, 24).Inset(60, 30);
        for (var i = 0; i < Math.Min(4, _chosen.Count); i++)
            B.Picture("free to " + i, body.Top(220) with { X = body.X + body.W / 2 - Math.Min(4, _chosen.Count) * 120 + i * 240 + 10, W = 220 }, _chosen[i].Picture);
        B.Word("free ask", body.Below(220, 14).Top(110), $"Send today's free gift to {names}?", 40, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
        var rest = body.Below(344, 14);
        var message = "";
        if (Me.Junior) B.Word("message off", rest.Top(100), "Customizing gift messages is disabled for Junior accounts [=)]", 30, OldWatchUi.Align.Middle, shrink: 20);
        else message = Message(rest.Above(56, 8), "free message", FreeGiftWords);
        Problem(rest.Foot(56));
        B.Key("cancel", all.Foot(90).Part(0, 2), "Back", Back, OldPaint.Go);
        B.Key("send", all.Foot(90).Part(1, 2), "Send FREE gift", () =>
        {
            if (message.Length > FreeGiftWords) { _problem = (View, $"Your message is too long. {FreeGiftWords} characters is the most."); return; }
            Do("Processing...", done => _data.SendFree(_chosen.Select(c => c.Id).ToList(), message, done), () => Finish("Your Gift is Sent!",
                $"A wonderful surprise is on its way to {names}! Come back tomorrow to send more gifts with Friendotron!", null, "Yay!"), "Your Gift is Sent!");
        }, OldPaint.Main, usable: _chosen.Count > 0);
    }

    // ── What was tried on and isn't owned ──

    private void Worn(Box all)
    {
        Title("Purchase");
        var ask = new OldStoreAsk("worn");
        var list = _data.Items(ask);
        if (Waits(all, list.Items is not null, list.Problem, () => _data.Reload("items"))) return;
        var items = list.Items!;
        if (items.Count == 0) { Nothing(all, "You're not wearing anything you don't own."); return; }
        var members = !Me.Plus && items.Any(i => i.MembersOnly);
        var total = items.Where(i => !i.MembersOnly || Me.Plus).Sum(i => i.Price ?? 0);
        var body = all.Above(90, 20);
        B.Panel("worn plate", body);
        body = body.Inset(28, 18);
        B.Word("worn words", body.Top(88), "You're wearing items you don't own. If you leave your dorm without purchasing them, they'll be removed.", 32, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
        var rest = body.Below(88, 6);
        if (members) { B.Word("worn members", rest.Top(36), "The items marked RR+ can only be bought by Rec Room Plus members.", 28, OldWatchUi.Align.Middle, shrink: 20, color: OldPaint.Heading); rest = rest.Below(36, 6); }
        Problem(rest.Foot(66), $"All of them cost {Many(total, "token")}. {Afterwards(total)}");
        ItemGrid(rest.Above(66, 12), ask, 2, "", rows: 3);
        var foot = all.Foot(90);
        B.Key("buy none", foot.Part(0, 2), "Buy None", () => Do("Loading...", done => TakeOff(items, done), Leave, "You took it off."), OldPaint.Go);
        if (!CanPay(total)) B.Key("buy all", foot.Part(1, 2), MoreTokens, () => Enter("tokens"), OldPaint.Main);
        else if (total == 0 && members) B.Key("buy all", foot.Part(1, 2), "About RR+", () => Enter("plus"), OldPaint.Go);
        else B.Key("buy all", foot.Part(1, 2), "Buy All", () => Confirm($"Buy {(items.Count == 1 ? items[0].Name : "all items")} for {Tokens(total)}?", "Buy All",
            () => Do("Purchasing in progress...", done => BuyNext(items.Where(i => !i.MembersOnly || Me.Plus).ToList(), 0, done), () => Unpack(() => Finish("Got it!", $"Everything you tried on is in gift boxes. {BoxLater}", null, "Okay")), "You bought everything you tried on. It's in gift boxes.")), OldPaint.Main);
        void Leave() { Go(LastTab); Say("You took it off."); }
    }

    private void TakeOff(IReadOnlyList<OldStoreItem> items, Action<string?> done, int from = 0)
    {
        if (from == items.Count) done(null);
        else _data.TryItem(items[from].Id, problem => { if (problem is null) TakeOff(items, done, from + 1); else done(problem); });
    }

    /// <summary>One after the other; the first problem stops it.</summary>
    private void BuyNext(IReadOnlyList<OldStoreItem> items, int i, Action<string?> done)
    {
        if (i == items.Count) done(null);
        else _data.BuyItem(items[i].Id, items[i].Price ?? 0, problem => { if (problem is null) BuyNext(items, i + 1, done); else done($"{items[i].Name}: {problem}"); });
    }

    private void Nothing(Box all, string text)
    {
        Middle(all.Above(240, 0), text);
        B.Key("visit", all.Foot(230).Top(90) with { X = all.X + all.W / 2 - 200, W = 400 }, "Visit Store", () => Go(LastTab), OldPaint.Main);
    }

    private void Trials(Box all)
    {
        Title("Trial Inventions");
        var ask = new OldStoreAsk("trial");
        var list = _data.Inventions(ask);
        if (Waits(all, list.Items is not null, list.Problem, () => _data.Reload("inventions"))) return;
        if (list.Items!.Count == 0) { Nothing(all, "There are no trial inventions in this room."); return; }
        B.Word("trial words", all.Top(96), "Rooms cannot be saved with Trial Inventions present. Purchase or remove these Inventions.", 34, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
        const int fits = 6;
        var body = all.Below(96, 18);
        var page = Turn("trials", body.Foot(Turning), list.Items.Count, fits);
        for (var k = 0; k < fits && page * fits + k < list.Items.Count; k++)
        {
            var i = list.Items[page * fits + k];
            var at = body.Above(Turning, Between).Cell(k, 3, 2, 22);
            void See() => OldMenus.Open("creations", "invention:" + i.Id);
            B.Panel($"trial {k} plate", at);
            at = at.Inset(12, 10);
            B.Tile("trial " + k, at.Above(118, 0), i.Picture, "No picture", See);
            B.Word($"trial {k} name", at.Foot(112).Top(42), i.Name, 26, OldWatchUi.Align.Middle, shrink: 20);
            B.Key($"trial {k} remove", at.Foot(62).Part(0, 2, 22), "Remove", () => Confirm($"Remove {i.Name} from the room?", "Remove",
                () => _data.RemoveTrial(i.Id, problem => Say(problem ?? $"{i.Name} is gone from the room.")), danger: true), size: 28);
            B.Key($"trial {k} buy", at.Foot(62).Part(1, 2, 22), i.Price == 0 ? "Get" : "Buy", See, OldPaint.Main, size: 28, detail: i.Price == 0 ? "" : Many(i.Price, "token"));
        }
    }
}
