// The co-owners' side of the room shop: making and editing keys, consumables
// and currencies, and who gets which share of the earnings.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldRoomShopMenu
{
    private const int MostPacks = 4, PeopleAtOnce = 4, PeopleDown = 3, Digits = 13, PicturesAcross = 5, PicturesDown = 3, LeastName = 3, LeastAbout = 10, WholeShare = 100;
    private const long MostOfCurrency = 1_000_000_000, LeastForKey = 10, MostTokens = 10_000, MostForConsumable = 1_000_000;

    private sealed class Pack
    {
        public string Id = "", Amount = "", Price = "";
    }

    /// <summary>What is being made or edited. It is kept until it's saved or
    /// cancelled, so that Back by mistake loses nothing.</summary>
    private sealed class Draft
    {
        public OldRoomShopKind Kind;
        public string Id = "", Name = "", About = "", Cost = "", Limit = "";
        public string? Picture, Currency;
        /// <summary>What it costs now: who may not change that keeps it.</summary>
        public long Price;
        public string? PaidWith;
        public List<Pack> Packs = new();
        /// <summary>As it was, to tell whether something was changed.</summary>
        public string Was = "";
        public string Now => string.Join("\n", new[] { Name, About, Picture, Currency, Cost, Limit }.Concat(Packs.Select(p => $"{p.Id} {p.Amount} {p.Price}")));
        public string View => $"edit:{ViewOf(Kind)}:{Id}";
    }

    private Draft? _draft;
    private Dictionary<string, string>? _shares;
    private bool _equal;

    private static int MostName(OldRoomShopKind kind) => kind == OldRoomShopKind.Currency ? 20 : 40;
    private static int MostAbout(OldRoomShopKind kind) => kind == OldRoomShopKind.Consumable ? 180 : 174;
    /// <summary>What the server takes. Only consumables can be free, and a key
    /// costs the same range in a currency as in tokens.</summary>
    private static (long Least, long Most) Costs(OldRoomShopKind kind, string? currency) =>
        kind == OldRoomShopKind.Consumable ? (0, currency is null ? MostTokens : MostForConsumable) : (LeastForKey, MostTokens);

    private static bool MayEdit(OldRoomShopRoom room) => room.CoOwner && room.IsHere;

    private static long? Whole(string text) => long.TryParse(text.Trim(), NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var n) && n >= 0 ? n : null;

    // ── Below a list ──

    /// <summary>What co-owners have below a list; the rest is for turning pages.</summary>
    private Box Owner(Box foot, OldRoomShopRoom room, OldRoomShopKind kind, int count)
    {
        var currency = kind == OldRoomShopKind.Currency;
        if (!room.CoOwner || currency && !room.MakesCurrencies && room.IsHere) return foot;
        const float wide = 400;
        var at = foot.End(wide);
        if (!room.IsHere) B.Key("go", at, "Go to Room Page", () => OldMenus.Open("room", room.Id), OldPaint.Go, size: 32, detail: "Edit the shop from in the room");
        else
        {
            B.Key("add", at, "Add " + Named(kind), () => Add(room, kind, count), OldPaint.Main, icon: OldIcons.Plus);
        }
        return foot.LeftOf(wide, 40);
    }

    private void Add(OldRoomShopRoom room, OldRoomShopKind kind, int count)
    {
        var name = Named(kind).ToLowerInvariant();
        if (room.WhyNoChanges.Length > 0) Say(room.WhyNoChanges);
        else if (kind != OldRoomShopKind.Consumable && !room.Plus)
            Confirm($"Adding a {name} is only available for RR+ members.", GetPlus, () => OldMenus.Open("store", "plus"));
        else if (count >= Most(room, kind)) Enter("full:" + ViewOf(kind));
        else Edit(new Draft { Kind = kind });
    }

    private static int Most(OldRoomShopRoom room, OldRoomShopKind kind) => kind switch { OldRoomShopKind.Key => room.MostKeys, OldRoomShopKind.Consumable => room.MostConsumables, _ => room.MostCurrencies };

    private static string TooMany(OldRoomShopRoom room, OldRoomShopKind kind)
    {
        var name = Named(kind).ToLowerInvariant();
        var many = kind == OldRoomShopKind.Currency ? "currencies" : name + "s";
        return $"There are too many {many} in this room! A room can only have a maximum of {Most(room, kind)} {many}." + (kind == OldRoomShopKind.Currency ? "" : $" Delete a {name} if you would like to make a new one.");
    }

    private void OpenEdit(OldRoomShopKind kind, OldRoomShopItem item) => Edit(new Draft
    {
        Kind = kind, Id = item.Id, Name = item.Name, About = item.About, Picture = item.Picture, Currency = item.Currency, Price = item.Price, PaidWith = item.Currency,
        Cost = item.Price.ToString(CultureInfo.InvariantCulture),
    });

    private void OpenEdit(OldRoomShopCurrency one) => Edit(new Draft
    {
        Kind = OldRoomShopKind.Currency, Id = one.Id, Name = one.Name, About = one.About, Picture = one.Picture,
        Limit = one.DailyLimit.ToString(CultureInfo.InvariantCulture),
        Packs = (one.Packs ?? Array.Empty<OldRoomShopPack>()).Select(p => new Pack { Id = p.Id, Amount = p.Amount.ToString(CultureInfo.InvariantCulture), Price = p.Price.ToString(CultureInfo.InvariantCulture) }).ToList(),
    });

    private void Edit(Draft draft)
    {
        draft.Was = draft.Now;
        var kept = _draft is { } old && old.View == draft.View && old.Now != old.Was;
        if (!kept)
        {
            _draft = draft;
            Refill();
        }
        Enter(draft.View);
        if (kept) Tell("These are your changes from before. They aren't saved yet.");
        else TellNothing();
    }

    // ── Making and editing ──

    private void Edit(Box all, OldRoomShopRoom room, OldRoomShopKind kind, string id)
    {
        if (_draft is not { } d || d.Kind != kind || d.Id != id) { Dead(all, "There is nothing to edit here any more.", "Room Shop", () => Go(TabOf(kind))); return; }
        var currency = kind == OldRoomShopKind.Currency;
        var body = WithFoot(all, out var foot, room.WhyNoChanges);
        const float side = 320;

        var left = body.Left(side);
        B.Tile("picture", left.Top(side), d.Picture, "No picture yet", PickAPicture);
        B.Key("edit image", left.Below(side, 24).Top(70), "Edit Image", PickAPicture, size: 30, icon: OldIcons.Camera);
        if (!currency && id.Length > 0) B.Key("delete", left.Foot(70), "Delete " + Named(kind), () => AskDelete(room, d), OldPaint.Danger, size: 28, icon: OldIcons.Trash, usable: !Busy && room.WhyNoChanges.Length == 0);

        var right = body.RightOf(side, 40);
        const float label = 40, gap = 8, field = 72, block = label + gap + field, between = 22; // the frame of a field stands out at the top
        Label("name", right.Top(label), $"{Named(kind)} Name", Letters(d.Name, LeastName, MostName(kind)));
        d.Name = Edited("name field", right.Below(label, gap).Top(field), $"{LeastName} to {MostName(kind)} letters", d.Name, MostName(kind));
        var second = right.Below(block, between);
        Label("about", second.Top(label), $"{Named(kind)} Description", Letters(d.About, LeastAbout, MostAbout(kind)));
        const float whole = 230;
        d.About = Edited("about field", second.Below(label, gap).Top(whole), $"{LeastAbout} to {MostAbout(kind)} letters", d.About, MostAbout(kind), lines: true);
        var third = second.Below(label + gap + whole, between);
        if (currency)
        {
            Label("limit", third.Top(label), "Daily limit", "1 to 1,000,000,000");
            d.Limit = Edited("limit field", third.Below(label, 0).Top(field).Left(370), "Amount", d.Limit, Digits);
            B.Word("limit about", third.Below(label, 0).Top(field).RightOf(370, 24), "Maximum amount a player can earn in a day.", 25, wrap: true, shrink: 20);
        }
        else CostRow(third, room, d, label, field);

        B.Key("cancel", foot.Part(0, currency ? 3 : 2), "Cancel", Cancel, OldPaint.Go, usable: !Busy);
        if (currency) B.Key("packages", foot.Part(1, 3), "Packages", () => { TellNothing(); Enter("packs:" + d.Id); }, OldPaint.Go, detail: d.Packs.Count == 0 ? "None yet" : $"{d.Packs.Count} of {MostPacks}");
        B.Key("save", foot.Part(currency ? 2 : 1, currency ? 3 : 2), "Save", () => Save(room, d), OldPaint.Main, usable: !Busy && room.WhyNoChanges.Length == 0);
    }

    /// <summary>A heading, and what the field below takes at the end of it.</summary>
    private void Label(string id, Box row, string text, string takes, bool good = true)
    {
        B.Word(id + " label", row.LeftOf(420, 10), text, 30, shrink: 22);
        B.Word(id + " takes", row.End(410), takes, 25, OldWatchUi.Align.Right, shrink: 20, color: good ? OldPaint.White : OldPaint.Heading);
    }

    private void Label(string id, Box row, string text, (string Text, bool Good) takes) => Label(id, row, text, takes.Text, takes.Good);

    private static (string, bool) Letters(string text, int least, int most)
    {
        var length = text.Trim().Length;
        return (length > 0 && length < least ? $"Must be at least {least} characters" : $"{length} / {most}", length <= most && (length == 0 || length >= least));
    }

    private void CostRow(Box at, OldRoomShopRoom room, Draft d, float label, float field)
    {
        var name = Named(d.Kind);
        var row = at.Below(label, 0).Top(field);
        if (!room.Plus)
        {
            Label("cost", at.Top(label), name + " Cost", d.Id.Length > 0 ? "Current set price: " + Cost(room, d.Price, d.Currency) : "Free");
            B.Word("cost why", row.LeftOf(220, 20), $"Changing {name} Cost only available for RR+ members.", 26, wrap: true, shrink: 22, color: OldPaint.Heading);
            B.Key("plus", row.End(220), GetPlus, () => OldMenus.Open("store", "plus"), OldPaint.Go, size: 30);
            return;
        }
        var (least, most) = Costs(d.Kind, d.Currency);
        Label("cost", at.Top(label), name + " Cost", $"Must be between {Number(least)} to {Number(most)}", d.Cost.Length == 0 || Whole(d.Cost) is { } cost && cost >= least && cost <= most);
        d.Cost = Edited("cost field", row.Part(0, 2), "Price", d.Cost, Digits);
        var pays = d.Currency is null ? "Tokens" : Money(room, d.Currency)?.Name ?? "…";
        B.Key("pay", row.Part(1, 2), pays, () => Enter("pay"), OldPaint.Go, size: 30, detail: "Select Currency", over: true);
    }

    private void PickAPicture()
    {
        TellNothing();
        Enter("picture");
    }

    /// <summary>The photos taken in the room, which is where the new pages
    /// take them from too.</summary>
    private void PickPicture(Box all, OldRoomShopRoom room)
    {
        if (_draft is not { } d) { Dead(all, "There is nothing to edit here any more.", "Room Shop", () => Go("keys")); return; }
        if (_data.Pictures(room.Id) is not { } list) { Waiting(all, "Loading the photos…", _data.Problem(OldRoomShopPart.Pictures, room.Id), () => _data.Reload(OldRoomShopPart.Pictures, room.Id)); return; }
        if (list.Count == 0) { Middle(all, "There are no photos of this room yet. Take one in the room with your Share Camera and save it, then pick it here."); return; }
        const int perPage = PicturesAcross * PicturesDown;
        var page = Turn(all.Foot(Turning), list.Count, perPage);
        var grid = all.Above(Turning, Between);
        for (var i = 0; i < perPage && page * perPage + i < list.Count; i++)
        {
            var (at, one) = (grid.Cell(i, PicturesAcross, PicturesDown, CardGap), list[page * perPage + i]);
            B.Panel($"photo {i} plate", at, one == d.Picture ? OldPaint.Main : OldPaint.Panel, one == d.Picture ? 1 : 0.45f);
            B.Tile($"photo {i}", at.Inset(8, 8), one, "", () => { d.Picture = one; Back(); });
        }
    }

    private void Cancel()
    {
        _draft = null;
        TellNothing();
        Back();
    }

    /// <summary>What has to be put right before it can be saved, or null.</summary>
    private static string? Wrong(OldRoomShopRoom room, Draft d)
    {
        var name = Named(d.Kind);
        var (named, about) = (d.Name.Trim().Length, d.About.Trim().Length);
        if (named < LeastName) return $"{name} name is too short. It must be at least {LeastName} characters.";
        if (named > MostName(d.Kind)) return $"{name} name is too long. It can have {MostName(d.Kind)} characters.";
        if (about < LeastAbout) return $"{name} description is too short. It must be at least {LeastAbout} characters.";
        if (about > MostAbout(d.Kind)) return $"{name} description is too long. It can have {MostAbout(d.Kind)} characters.";
        if (d.Kind == OldRoomShopKind.Currency)
        {
            if (d.Name.Trim().Equals("tokens", StringComparison.OrdinalIgnoreCase)) return $"Currency name {d.Name.Trim()} is invalid.";
            if (Whole(d.Limit) is not { } limit || limit < 1 || limit > MostOfCurrency) return $"The daily limit must be between 1 to {Number(MostOfCurrency)}.";
            return WrongPacks(d);
        }
        if (!room.Plus) return null;
        if (d.Id.Length > 0 && Whole(d.Cost) == d.Price && d.Currency == d.PaidWith) return null;
        var (least, most) = Costs(d.Kind, d.Currency);
        return Whole(d.Cost) is { } cost && cost >= least && cost <= most ? null : $"The price must be between {Number(least)} to {Number(most)}.";
    }

    private static string? WrongPacks(Draft d) =>
        d.Packs.All(p => Whole(p.Amount) is >= 1 and <= MostOfCurrency && Whole(p.Price) is >= 1 and <= MostOfCurrency) ? null : $"Amounts and prices of packages must be between 1 to {Number(MostOfCurrency)}.";

    private void Save(OldRoomShopRoom room, Draft d)
    {
        if (Wrong(room, d) is { } wrong) { Tell(wrong, wrong: true); return; }
        string? missing = null;
        void Done()
        {
            _draft = null;
            TellNothing();
            Say(missing ?? $"Successfully {(d.Id.Length > 0 ? "modified" : "created")} {Named(d.Kind).ToLowerInvariant()} {d.Name.Trim()}!");
            Back();
        }
        var doing = d.Id.Length > 0 ? "Updating…" : "Creating…";
        var (name, about) = (d.Name.Trim(), d.About.Trim());
        if (d.Kind == OldRoomShopKind.Currency)
        {
            var packs = d.Packs.Select(p => new OldRoomShopPack(p.Id, Whole(p.Amount)!.Value, Whole(p.Price)!.Value)).ToList();
            Do(doing, done => _data.SaveCurrency(room.Id, new(d.Id, name, about, d.Picture, Whole(d.Limit)!.Value, packs), (problem, saved) =>
            {
                // Saving a new one again would make a second currency.
                if (saved) missing = problem;
                done(saved ? null : problem);
            }), "", Done);
        }
        else Do(doing, done => _data.Save(room.Id, new(d.Kind, d.Id, name, about, d.Picture, room.Plus ? Whole(d.Cost)!.Value : d.Price, d.Currency), done), "", Done);
    }

    private void AskDelete(OldRoomShopRoom room, Draft d)
    {
        var name = Named(d.Kind).ToLowerInvariant();
        var view = View;
        void Delete() => Do("Deleting…", done => _data.Delete(room.Id, d.Kind, d.Id, done), "", () =>
        {
            _draft = null;
            Go(TabOf(d.Kind));
            Say($"The {name} is deleted.");
        });
        var question = d.Kind == OldRoomShopKind.Key
            ? $"You are about to delete the key with the name \"{d.Name.Trim()}\". Once this key is deleted, this name cannot be used again. This action cannot be undone."
            : "Are you sure you want to delete this consumable? This action cannot be undone.";
        var sold = d.Kind == OldRoomShopKind.Key
            ? "Players have purchased this key. Deleting this key will remove it from all players that purchased it. This may result in moderation action against you. Are you sure you want to delete it?"
            : "Players have purchased this consumable. Deleting this consumable will remove it from the inventory of all players that purchased it. This could lead to moderation action against you. Are you sure you want to delete it?";
        Confirm(question, "Delete", () =>
        {
            var bought = false;
            Do("Loading…", done => _data.WasBought(room.Id, d.Kind, d.Id, (was, problem) => { bought = was == true; done(was is null ? problem ?? $"Failed to delete {name}." : null); }), "", () =>
            {
                if (View != view) return;
                if (bought) Confirm(sold, "Delete", Delete, danger: true);
                else Delete();
            });
        }, danger: true);
    }

    /// <summary>What a key or consumable is paid with.</summary>
    private void PayWith(Box all, OldRoomShopRoom room)
    {
        if (_draft is not { } d) { Dead(all, "There is nothing to edit here any more.", "Room Shop", () => Go("keys")); return; }
        void Pick(string? id) { d.Currency = id; Back(); }
        if (_data.Currencies(room.Id) is not { } list) { Waiting(all, "Loading the currencies…", _data.Problem(OldRoomShopPart.Currencies, room.Id), () => _data.Reload(OldRoomShopPart.Currencies, room.Id)); return; }
        const int perPage = Across * Down;
        var page = Turn(all.Foot(Turning), list.Count + 1, perPage);
        var grid = all.Above(Turning, Between);
        for (var i = 0; i < perPage && page * perPage + i <= list.Count; i++)
        {
            var at = grid.Cell(i, Across, Down, CardGap);
            var one = page * perPage + i is var n and > 0 ? list[n - 1] : null;
            var picked = d.Currency == one?.Id;
            Card($"card {i}", at, one?.Picture, one?.Name ?? "Tokens", "", false, one is null ? "Work in every room" : "Only in this room", () => Pick(one?.Id), picked ? "Picked" : "Pick", () => Pick(one?.Id), picked ? OldPaint.Main : OldPaint.Go, none: one is null ? "" : "No picture");
            if (one is null) B.Icon("tokens icon", at.Left(at.H).Inset(at.H * 0.2f, at.H * 0.2f), OldIcons.Token);
        }
    }

    // ── Packages of a currency ──

    private void EditPacks(Box all, OldRoomShopRoom room, string id)
    {
        if (_draft is not { Kind: OldRoomShopKind.Currency } d || d.Id != id) { Dead(all, "There is nothing to edit here any more.", "Room Shop", () => Go("currency")); return; }
        var body = WithFoot(all, out var foot, "Packages are saved together with the currency.");
        B.Word("packs about", body.Top(76), "Set up 1-4 packages to sell your currency for different amounts of tokens.", 30, wrap: true, shrink: 24);
        body = body.Below(76, 18);
        var unit = d.Name.Trim().Length > 0 ? d.Name.Trim() : "of it";
        const float tall = 92;
        for (var i = 0; i < d.Packs.Count; i++)
        {
            var (pack, row) = (d.Packs[i], body.Below(i * (tall + 18), 0).Top(tall));
            B.Panel($"pack {i} plate", row);
            var at = row.Inset(16, 10);
            pack.Amount = Edited($"pack {i} amount", at.Left(330), "Amount", pack.Amount, Digits);
            B.Word($"pack {i} unit", at.RightOf(330, 16).Left(270), unit + " for", 28, shrink: 20);
            pack.Price = Edited($"pack {i} price", at.RightOf(616, 16).Left(290), "Price", pack.Price, Digits);
            B.Word($"pack {i} tokens", at.RightOf(922, 16).Left(110), "tokens", 28, shrink: 20);
            B.Key($"pack {i} delete", at.End(84), "", () => Confirm("Delete this package? It's gone once you save the currency.", "Delete", () => { d.Packs.Remove(pack); Refill(); }, danger: true), OldPaint.Danger, icon: OldIcons.Trash);
        }
        if (d.Packs.Count < MostPacks)
            B.Key("add pack", Center(body.Below(d.Packs.Count * (tall + 18), 0).Top(80), 440), "Add a Package", () => d.Packs.Add(new Pack()), icon: OldIcons.Plus);
        B.Key("done", Center(foot, 440), "Done", () =>
        {
            if (WrongPacks(d) is { } wrong) Tell(wrong, wrong: true);
            else { TellNothing(); Back(); }
        }, OldPaint.Main);
    }

    // ── Earnings ──

    private void Earnings(Box all, OldRoomShopRoom room)
    {
        if (!room.CoOwner) { Dead(all, "Only the creator and co-owners of this room can see its earnings.", "All Keys", () => Go("keys")); return; }
        if (_data.Earnings(room.Id) is not { } saved) { Waiting(all, "Loading the shares…", _data.Problem(OldRoomShopPart.Earnings, room.Id), () => _data.Reload(OldRoomShopPart.Earnings, room.Id)); return; }
        if (_shares is null || !_shares.Keys.ToHashSet().SetEquals(saved.People.Select(p => p.Id))) Revert(saved);
        var people = saved.People;
        var mine = room.Creator && room.IsHere;
        var body = WithFoot(all, out var foot, mine ? "" : room.Creator ? "Go to the room to change this." : "Only the room's creator can edit earnings distribution.");

        const float toggle = 84, info = 84;
        Toggle("equal", body.Top(toggle), "Distribute Earnings Equally", _equal, on => { _equal = on; TellNothing(); }, _equal ? "Divided equally between the total number of co-owners, and updated automatically." : "Divided by the percentages below. Update them when co-owners are added or removed.", usable: mine && !Busy);
        var facts = "Only RR+ members are eligible for earnings. " + saved.Note;
        var line = body.Below(toggle, 10).Top(info);
        B.Panel("earnings plate", line);
        if (!room.Plus) B.Key("plus", line.End(220).Inset(10, 10), GetPlus, () => OldMenus.Open("store", "plus"), OldPaint.Go, size: 28);
        B.Word("earnings about", (room.Plus ? line : line.LeftOf(220, 0)).Inset(18, 6), facts, 26, wrap: true, shrink: 20);

        var list = body.Below(toggle + 10 + info, 18);
        var turning = people.Count > PeopleAtOnce;
        var down = turning ? PeopleDown : PeopleAtOnce;
        var page = turning ? Turn(list.Foot(66), people.Count, PeopleDown) : 0;
        var rows = turning ? list.Above(66, 24) : list;
        for (var i = 0; i < down && page * down + i < people.Count; i++)
        {
            var person = people[page * down + i];
            var row = rows.Row(i, down, 16);
            row = row.Top(Math.Min(row.H, 92));
            PersonRow($"person {i}", row, person.Picture, person.Name, person.Role, () => OldMenus.Open("profile", person.Id), 440);
            Share($"share {i}", row.End(420), person, people.Count, mine);
        }

        var total = _equal ? WholeShare : _shares!.Values.Sum(s => (int)Math.Min(Whole(s) ?? 0, 999));
        var changed = _equal != saved.Equal || !_equal && people.Any(p => Whole(_shares![p.Id]) != p.Percent);
        B.Word("total", foot.Part(0, 3), $"Total Percentage: {total}%", 32, shrink: 22, color: total == WholeShare ? OldPaint.White : OldPaint.Heading);
        if (!mine) return;
        B.Key("revert", foot.Part(1, 3), "Revert", () => { Revert(saved); TellNothing(); }, usable: changed && !Busy);
        B.Key("save", foot.Part(2, 3), "Save Settings", () => SaveShares(room, total), OldPaint.Main, usable: changed && !Busy);
    }

    private void Share(string id, Box at, OldRoomShopPerson person, int count, bool mine)
    {
        var tall = Math.Min(at.H, 66);
        at = at with { Y = at.Y + (at.H - tall) / 2, H = tall };
        if (_equal || !mine)
        {
            var part = _equal ? (100.0 / count).ToString("0.##", CultureInfo.InvariantCulture) : person.Percent.ToString(CultureInfo.InvariantCulture);
            B.Word(id + " equal", at, part + "%", 34, OldWatchUi.Align.Right);
            return;
        }
        var now = Whole(_shares![person.Id]) ?? 0;
        void Step(int by) => _shares![person.Id] = Math.Clamp(now + by, 0, WholeShare).ToString(CultureInfo.InvariantCulture);
        B.Key(id + " less", at.Left(76), "", () => Step(-5), icon: OldIcons.Minus, usable: now > 0);
        _shares[person.Id] = Edited("percent " + person.Id, at.Inset(96, 0).LeftOf(46, 0), "0", _shares[person.Id], 3);
        B.Word(id + " sign", at.LeftOf(96, 0).End(32), "%", 32);
        B.Key(id + " more", at.End(76), "", () => Step(5), icon: OldIcons.Plus, usable: now < WholeShare);
    }

    private void Revert(OldRoomShopEarnings saved)
    {
        _equal = saved.Equal;
        _shares = saved.People.ToDictionary(p => p.Id, p => p.Percent.ToString(CultureInfo.InvariantCulture));
    }

    private void SaveShares(OldRoomShopRoom room, int total)
    {
        if (!_equal && _shares!.Values.Any(s => Whole(s) is null or > WholeShare)) { Tell("Each percentage must be a whole number between 0 to 100.", wrong: true); return; }
        if (total != WholeShare) { Tell($"The percentages must add up to 100. They are at {total} now.", wrong: true); return; }
        var shares = _shares!.ToDictionary(s => s.Key, s => (int)(Whole(s.Value) ?? 0));
        Do("Updating…", done => _data.SaveEarnings(room.Id, _equal, shares, done), "Earnings Distribution Saved!");
    }
}
