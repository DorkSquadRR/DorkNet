// What a creator can change: the words, the price, what others may do, and
// the steps to publish an invention, in the order the watch asked for them.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldCreationsMenu
{
    private static readonly string[] Steps = { "rules", "name", "description", "tags", "price", "permissions" };

    // ── Setup ──

    private void Setup(Box page, OldCreationsInvention made)
    {
        Title("Invention Setup");
        const float high = 120;
        var keys = page.Top(high).Inset(40, 8);
        if (made.IsPublished) B.Key("set price", keys.Part(0, 2, 60), "Edit Price", () => BeginEdit("price", made), OldPaint.Go, detail: Price(made.Price).Replace("Price: ", "Now "));
        else B.Key("update", keys.Part(0, 2, 60), "Update Invention", () => Confirm($"What is in {made.Name} can be changed with your Maker Pen: open it there under your inventions, then press Update Invention in its Setup.\n\nDo you want to take the pen out now?", "Maker Pen",
            () => Do("", done => _data.Update(made.Id, done), "")), detail: made.MayUpdate ? "With your Maker Pen" : "Not in this room", usable: made.MayUpdate && !_busy);
        B.Key("delete", keys.Part(1, 2, 60), "Delete", () => Confirm($"Delete {made.Name}? This can't be undone.", "Delete",
            () => Do("Deleting…", done => _data.DeleteInvention(made.Id, done), $"Deleted {made.Name}.", () => Leave("", made.Id, "inventions")), true), OldPaint.Danger, usable: made.MayDelete && !_busy);

        var plate = page.Below(high, 14);
        B.Panel("setup plate", plate);
        plate = plate.Inset(25, 12);
        B.Word("setup title", plate.Top(50), "Permissions", 40, shrink: 24);
        if (!made.IsPublished && !made.MaySetLeave)
        {
            B.Word("setup later", plate.Below(50, 20).Top(120), "You pick what other players may do with it in the last step of publishing.", 32, OldWatchUi.Align.TopLeft, wrap: true, shrink: 22);
            return;
        }
        Allow(plate.Below(50, 4), !made.IsPublished && made.MayEdit, true);
        if (made.IsPublished) B.Word("setup locked", plate.Foot(44), "Permission settings can't be changed once an invention is published.", 28, shrink: 20, color: OldPaint.Heading);
        else B.Word("setup locks", plate.Foot(44), "You can change this until you publish the invention.", 28, shrink: 20);

        // A dragged slider reports every place on its way; save where it stops.
        if (_settles > 0 && Now >= _settles)
        {
            _settles = 0;
            if (_leave != made.Leave || _keyLock != made.HasKeyLock)
                Do("Setting permissions…", done => _data.SetLeave(made.Id, _leave, _keyLock, problem =>
                {
                    if (problem is not null) (_leave, _keyLock) = (made.Leave, made.HasKeyLock);
                    done(problem);
                }), "Permissions changed.");
        }
    }

    /// <summary>What others may do: the slider with its three places, what the
    /// picked one means, and the lock. Returns where it ends.</summary>
    private float Allow(Box at, bool usable, bool settles)
    {
        void Picked() { if (settles) _settles = Now + SettleSeconds; }
        B.Word("allow says", at.Top(40), "Other players can:", 32, shrink: 22);
        var slider = at.Below(40, 12).Top(60).Inset(60, 0);
        B.Slider("allow", slider, (int)_leave / 2f, to =>
        {
            var leave = (OldCreationsLeave)Math.Clamp((int)Math.Round(to * 2), 0, 2);
            if (leave == _leave) return;
            _leave = leave;
            Picked();
        }, usable);
        var names = at.Below(112, 10).Top(44);
        for (var i = 0; i < 3; i++)
        {
            var one = (OldCreationsLeave)i;
            B.Word("allow " + i, names.Part(i, 3), Name(one), 30, i == 0 ? OldWatchUi.Align.Left : i == 1 ? OldWatchUi.Align.Middle : OldWatchUi.Align.Right, shrink: 22, color: one == _leave ? OldPaint.Heading : OldPaint.White);
        }
        B.Word("allow means", at.Below(166, 16).Top(160), Explain(_leave), 30, OldWatchUi.Align.TopLeft, wrap: true, shrink: 22);
        var y = at.Y + 354;
        // Whoever may edit it can take the lock off anyway.
        if (_leave == OldCreationsLeave.UseOnly)
            Toggle("lock", at with { Y = y, H = RowHeight }, "Enable Lock Pickup/Equip With Key", _keyLock, on => { _keyLock = on; Picked(); }, "Others can lock it by configuring it with the Maker Pen", usable);
        return y + RowHeight + 10;
    }

    // ── One thing at a time ──

    private void BeginEdit(string what, OldCreationsInvention made)
    {
        Fill(what, made);
        Enter($"edit:{made.Id}:{what}");
    }

    private void Fill(string what, OldCreationsInvention made) => _fill = what switch
    {
        "name" => made.Name,
        "description" => made.Description,
        "tags" => string.Join(", ", made.Tags),
        "price" => made.Price.ToString(CultureInfo.InvariantCulture),
        _ => null,
    };

    private void Edit(Box page, OldCreationsInvention made, string what) => Editor(page, made, what, "Cancel", "Save", (_, price) =>
    {
        if (what == "price") Do("Updating the price…", done => _data.SetPrice(made.Id, price, done), "Price changed. It can take several minutes until everyone sees it.", Back);
        else Back();
    });

    /// <summary>One of the old dialogs. The words are saved here; the price is
    /// handed on, since a new invention gets it when it's published.</summary>
    private void Editor(Box page, OldCreationsInvention made, string what, string no, string yes, Action<string, int> then)
    {
        void Save(string text, string now, string saved, Action<Action<string?>> save)
        {
            if (text == now) then(text, 0);
            else Do("Updating…", save, saved, () => then(text, 0));
        }
        switch (what)
        {
            case "tags":
                Title("Edit Invention Tags");
                TagEditor(page, made, no, yes, Save);
                return;
            case "price":
                Title("Set Invention Price");
                PriceEditor(page, no, yes, price => then("", price));
                return;
        }
        var isName = what == "name";
        Title(isName ? "Enter Invention Name" : "Enter Invention Description");
        B.Word("edit says", page.Top(100), isName ? "Invention Name:" : "Invention Description:", 36, shrink: 24);
        var text = isName ? Filled("field name", page.Below(100, 20).Top(90), "Enter invention name here") : Filled("field description", page.Below(100, 20).Top(250), "Enter invention description here", 500);
        Decide(page.Below(isName ? 300 : 410), no, yes, !isName || text.Length > 0, () => Save(text, isName ? made.Name : made.Description, isName ? "Invention name updated!" : "Invention description updated!",
            done => { if (isName) _data.SetName(made.Id, text, done); else _data.SetDescription(made.Id, text, done); }));
    }

    private void TagEditor(Box page, OldCreationsInvention made, string no, string yes, Action<string, string, string, Action<Action<string?>>> save)
    {
        var auto = page.Top(150);
        B.Panel("auto plate", auto);
        auto = auto.Inset(30, 12);
        B.Word("auto says", auto.Top(44), "Automatic tags", 32, shrink: 22);
        B.Word("auto", auto.Foot(76), made.AutoTags.Count > 0 ? "#" + string.Join(", #", made.AutoTags) : "None yet. The game adds them for what's inside.", 28, OldWatchUi.Align.TopLeft, wrap: true, shrink: 20);

        var most = _data.Limits.Tags;
        var plate = page.Below(150, 20).Top(430);
        B.Panel("tags plate", plate);
        plate = plate.Inset(35, 18);
        B.Word("edit says", plate.Top(44), $"Add up to {most} #tags, separated by commas", 32, shrink: 22);
        var typed = Tags(Filled("field tags", plate.Below(44, 10).Top(80), $"Add up to {most} #tags"));
        var suggested = _data.SuggestedTags(made.Id);
        for (var i = 0; i < Math.Min(10, suggested.Count); i++)
        {
            var tag = suggested[i];
            var on = typed.Contains(tag, StringComparer.OrdinalIgnoreCase);
            B.Key("tag " + i, plate.Foot(175).Cell(i, 5, 2, 25), "#" + tag, () =>
                _fill = string.Join(", ", on ? typed.Where(t => !t.Equals(tag, StringComparison.OrdinalIgnoreCase)) : typed.Append(tag)), on ? OldPaint.Main : OldPaint.Tool, size: 28, usable: on || typed.Count < most);
        }
        if (typed.Count > most) _note = $"That's {typed.Count} tags. {most} is the most.";
        Decide(page.Foot(100), no, yes, typed.Count <= most, () => save(string.Join(",", typed), string.Join(",", made.Tags), "Tags changed.", done => _data.SetTags(made.Id, typed, done)));
    }

    private static List<string> Tags(string text) => text.Split(new[] { ',', '#', ' ' }, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private void PriceEditor(Box page, string no, string yes, Action<int> then)
    {
        var limits = _data.Limits;
        B.Word("edit says", page.Below(40).Top(60), "Invention Price (in tokens)", 36, OldWatchUi.Align.Middle, shrink: 24);
        var row = page.Below(120).Top(100).Inset(180, 0);
        var typed = Filled("field price", row.Inset(180, 10), "Price");
        var known = int.TryParse(typed.Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var price);
        void Step(int by)
        {
            var next = by > 0 ? price / limits.InventionPriceStep * limits.InventionPriceStep + by : (price + limits.InventionPriceStep - 1) / limits.InventionPriceStep * limits.InventionPriceStep + by;
            next = Math.Clamp(next, 0, limits.InventionPriceMost);
            if (next > 0 && next < limits.InventionPriceLeast) next = by > 0 ? limits.InventionPriceLeast : 0;
            _fill = next.ToString(CultureInfo.InvariantCulture);
        }
        B.Key("less", row.Left(120), "", () => Step(-limits.InventionPriceStep), icon: OldIcons.Minus, usable: price > 0);
        B.Key("greater", row.End(120), "", () => Step(limits.InventionPriceStep), icon: OldIcons.Plus, usable: price < limits.InventionPriceMost);
        B.Word("delay", page.Below(240).Top(50), "This change can take several minutes to take effect", 28, OldWatchUi.Align.Middle, shrink: 20);

        var wrong = !known ? "Enter a number. 0 makes it free."
            : price < 0 ? "Invention price cannot be negative"
            : price > limits.InventionPriceMost ? $"Maximum price allowed is {Number(limits.InventionPriceMost)} tokens"
            : price > 0 && price < limits.InventionPriceLeast ? $"Invention can either be free (0 tokens) or have a minimum price of {Number(limits.InventionPriceLeast)}"
            : price % limits.InventionPriceStep != 0 ? $"Invention prices can only be set in increments of {Number(limits.InventionPriceStep)}" : "";
        var needsPlus = price > 0 && !_data.HasPlus;
        if (needsPlus) wrong = "Only Rec Room Plus members can set a price greater than 0";
        B.Word("edit wrong", page.Below(450).Top(60), wrong, 30, OldWatchUi.Align.Middle, shrink: 20, color: OldPaint.Heading);
        Decide(page.Below(330), no, needsPlus ? "Sign Up" : yes, needsPlus || wrong.Length == 0, () => { if (needsPlus) _data.JoinPlus(); else then(price); });
    }

    // ── Publishing ──

    private void Publish(Box page, OldCreationsInvention made, string step)
    {
        if (step == "done") { Published(page, made); return; }
        // Somebody else, or another watch, was faster.
        if (made.IsPublished) { Middle(page, $"{made.Name} is published."); return; }
        var at = Array.IndexOf(Steps, step);
        void Next()
        {
            var next = Steps[at + 1];
            Fill(next, made);
            if (next == "price") _fill = "0";
            if (next == "permissions") (_leave, _keyLock, _listed) = (made.Leave, made.HasKeyLock, true);
            Enter($"publish:{made.Id}:{next}");
        }
        if (step == "rules") Rules(page, Next);
        else if (step != "permissions") Editor(page, made, step, "Back", "Next", (_, price) => { if (step == "price") _price = price; Next(); });
        else
        {
            Title("Set Publishing Permissions");
            var y = Allow(page, true, false);
            if (_data.MayPublishUnlisted) Toggle("listed", page with { Y = y, H = RowHeight }, "List In Store", _listed, on => _listed = on);
            Decide(page.Foot(100), "Back", "Publish!", true, () => Do("Publishing…", done => _data.Publish(made.Id, _price, _leave, _keyLock, _listed, done), "", () =>
            {
                Leave("publish", made.Id, "invention:" + made.Id);
                Enter($"publish:{made.Id}:done");
            }));
        }
        if (_note.Length == 0) _note = $"Step {at + 1} of {Steps.Length}";
    }

    private void Rules(Box page, Action next)
    {
        Title("Invention Reminder");
        B.Word("rules", page.Above(120), "Once you publish an invention, it can no longer be updated!\n\nAll published inventions must follow the Rec Room Code of Conduct!\n\nBefore publishing, please ensure your invention does not contain:\n- Sexual content\n- Discriminatory content\n- Illegal content",
            32, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
        var keys = page.Foot(100).Inset(60, 0);
        B.Key("cancel", keys.Part(0, 3), "Cancel", Back, OldPaint.Danger);
        B.Key("conduct", keys.Part(1, 3), "Details", _data.ShowCodeOfConduct, OldPaint.Go, detail: "The whole Code of Conduct");
        B.Key("yes", keys.Part(2, 3), "Next", next, OldPaint.Main);
    }

    private void Published(Box page, OldCreationsInvention made)
    {
        Title("Publish Invention");
        B.Word("published", page.Top(90), "Invention published!", 48, OldWatchUi.Align.Middle, shrink: 28);
        B.Word("published says", page.Below(90).Top(110).Inset(80, 0), made.IsUnlisted ? $"{made.Name} is out, but not listed in the store." : $"{made.Name} is now available in the invention store!", 34, OldWatchUi.Align.Middle, wrap: true, shrink: 22);
        if (!_data.MayAnnounce)
        {
            B.Key("cancel", Centered(page.Below(400).Top(90), 360), "Done", Back, OldPaint.Main);
            return;
        }
        B.Word("published asks", page.Below(230).Top(130).Inset(80, 0), "Do you want to customize an invention published announcement for your subscribers?", 34, OldWatchUi.Align.Middle, wrap: true, shrink: 22);
        var keys = page.Below(400).Top(90).Inset(200, 0);
        B.Key("cancel", keys.Part(0, 2, 60), "Not Now", Back, OldPaint.Go);
        B.Key("yes", keys.Part(1, 2, 60), "Customize", () => { Back(); _data.Announce(made); }, OldPaint.Main);
    }

    /// <summary>Out of every view of something that's done or gone.</summary>
    /// <param name="view">Only this kind of view; empty for all of them.</param>
    private void Leave(string view, string id, string otherwise)
    {
        // A list's number is an account's, which may be the same.
        while (View.Split(':', 3) is { Length: > 1 } parts && parts[1] == id && parts[0] is not ("inventions" or "clothing") && (view.Length == 0 || parts[0] == view))
        {
            var here = View;
            Back();
            if (View != here) continue;
            Swap(otherwise);
            return;
        }
    }

    // ── Clothing ──

    private void BeginEditClothing(OldCreationsClothing item)
    {
        (_isPublic, _newClothing) = (item.IsPublic, true);
        Enter("item-edit:" + item.Id);
    }

    private bool _newClothing;

    /// <param name="made">It was just drawn, and has yet to be made.</param>
    private void EditClothing(Box page, OldCreationsClothing item, bool made = false)
    {
        Title(made ? "Create Clothing" : "Edit Clothing");
        var foot = page.Foot(86);
        if (made)
        {
            const float side = 300;
            B.Picture("drawn", page.Left(side).Top(side), item.Picture);
            page = page.RightOf(side, 30);
        }
        var limits = _data.Limits;
        const float label = 40, field = 76, step = 136;
        var fresh = _newClothing;
        _newClothing = false;
        string Row(string id, float y, string name, string hint, string start, int most)
        {
            var at = new Box(page.X, page.Y + y, page.W, label + 8 + field);
            var typed = B.Field("clothing " + id, at.Foot(field), hint, start);
            if (fresh) B.SetField("clothing " + id, typed = start);
            typed = typed.Trim();
            B.Word(id + " says", at.Top(label).LeftOf(200, 20), name, 30, shrink: 22);
            B.Word(id + " count", at.Top(label).End(200), $"{typed.Length}/{most}", 26, OldWatchUi.Align.Right, shrink: 20, color: typed.Length > most ? OldPaint.Heading : OldPaint.White);
            return typed;
        }
        var name = Row("name", 0, "Clothing Name", "Type a name for it", item.Name, limits.ClothingNameMost);
        var about = Row("description", step, "Description", "Type a description", item.Description, limits.ClothingAboutMost);

        var who = page.Below(2 * step + 4);
        B.Word("who says", who.Top(74).Left(330), "Permission", 32, shrink: 22);
        var keys = who.Top(74).RightOf(330, 20);
        B.Key("just me", keys.Part(0, 2), "Just Me", () => _isPublic = false, _isPublic ? OldPaint.Tool : OldPaint.Main);
        B.Key("everyone", keys.Part(1, 2), "Everyone", () => _isPublic = true, _isPublic ? OldPaint.Main : OldPaint.Tool);
        B.Word("who means", who.Below(74, 10).Top(120), _isPublic
            ? "You can show your custom shirt on your profile, and you can submit it to be featured in the store."
            : "Other players won't be able to see your custom shirt unless they are in a room with you while you are wearing it. You will not be able to sell your shirt or show it on your profile.",
            28, OldWatchUi.Align.TopLeft, wrap: true, shrink: 22);

        var price = item.Price;
        var known = true;
        if (_isPublic)
        {
            var row = who.Below(204, 8).Top(field);
            B.Word("cost says", row.Left(330), "Clothing Cost", 32, shrink: 22);
            var start = (item.Price > 0 ? item.Price : limits.ClothingPriceLeast).ToString(CultureInfo.InvariantCulture);
            var typed = B.Field("clothing price", row.RightOf(330, 20).Left(300), "Tokens", start);
            if (fresh) B.SetField("clothing price", typed = start);
            known = int.TryParse(typed.Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out price);
            B.Word("cost limits", row.RightOf(330, 20).RightOf(300, 20), $"{Number(limits.ClothingPriceLeast)} to {Number(limits.ClothingPriceMost)} tokens", 28, shrink: 20);
        }

        var wrong = name.Length < limits.ClothingNameLeast ? $"The name must be at least {Letters(limits.ClothingNameLeast)}."
            : name.Length > limits.ClothingNameMost ? $"The name can't be longer than {Letters(limits.ClothingNameMost)}."
            : about.Length > limits.ClothingAboutMost ? $"The description can't be longer than {Letters(limits.ClothingAboutMost)}."
            : _isPublic && about.Length < limits.ClothingAboutLeast ? $"The description must be at least {Letters(limits.ClothingAboutLeast)}, so everyone knows what it is."
            : _isPublic && (!known || price < limits.ClothingPriceLeast || price > limits.ClothingPriceMost) ? $"The cost must be between {Number(limits.ClothingPriceLeast)} and {Number(limits.ClothingPriceMost)} tokens." : "";
        var needsPlus = (made || _isPublic && !item.IsPublic) && !_data.HasPlus;
        _note = needsPlus ? made ? "You need Rec Room Plus to create clothing." : "You need Rec Room Plus to share clothing with everyone." : wrong;

        if (made)
        {
            B.Key("cancel", foot.Part(0, 3), "Cancel", Back, OldPaint.Danger, usable: !_busy);
            B.Key("conduct", foot.Part(1, 3), "Code of Conduct", _data.ShowCodeOfConduct, OldPaint.Go);
            B.Key("yes", foot.Part(2, 3), needsPlus ? "Get RR+" : "Create Shirt", () =>
            {
                if (needsPlus) _data.JoinPlus();
                else Do("Creating…", done => _data.CreateClothing(name, about, price, _isPublic, done), "Success! Equip your shirt from the dorm mirror.", () => Swap("item:" + _data.Created));
            }, OldPaint.Main, usable: (needsPlus || wrong.Length == 0) && !_busy);
            return;
        }
        B.Key("delete", foot.Part(0, 3), "Delete", () => Confirm($"Delete {item.Name}? Everyone who has it loses it too. This can't be undone.", "Delete",
            () => Do("Deleting…", done => _data.DeleteClothing(item.Id, done), $"Deleted {item.Name}.", () => Leave("", item.Id, "clothing")), true), OldPaint.Danger, usable: !_busy);
        B.Key("cancel", foot.Part(1, 3), "Cancel", Back, OldPaint.Go);
        B.Key("yes", foot.Part(2, 3), needsPlus ? "Get RR+" : "Save", () =>
        {
            if (needsPlus) _data.JoinPlus();
            else Do("Updating…", done => _data.SaveClothing(item.Id, name, about, price, _isPublic, done), "Saved. Put it on at your dorm mirror.", Back);
        }, OldPaint.Main, usable: (needsPlus || wrong.Length == 0) && !_busy);
    }

    private static string Letters(int n) => n == 1 ? "1 character" : n + " characters";

    /// <summary>A field that starts with what <see cref="_fill"/> says.</summary>
    /// <param name="limit">For a text of several lines: how long it may get.</param>
    private string Filled(string id, Box at, string hint, int limit = 0)
    {
        var text = B.Field(id, at, hint, _fill ?? "", limit, limit > 0);
        if (_fill is { } start) B.SetField(id, text = start);
        _fill = null;
        return text.Trim();
    }
}
