// Inventions and custom clothing: a page for each, laid out like the watch had
// it for inventions, what their creators can change, and everyone's lists.
//
// The old watch had two pages for an invention, one in the store and one in the
// Maker Pen's palette for those you made. They are one here: who made it sees
// the pencils and Setup, everyone else Report, Try and Get.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldCreationsMenu : OldMenu
{
    private const float NoteHeight = 44, NoteGap = 10, BottomHeight = 335, LeftWidth = 400, RowsHigh = 60, PencilWidth = 100, SettleSeconds = 0.8f;

    private readonly IOldCreationsData _data;
    private string _note = "";
    private float _height;
    private bool _busy;
    private string? _fill;
    // What was picked but isn't saved yet.
    private OldCreationsLeave _leave;
    private bool _keyLock, _listed, _isPublic;
    private float _settles;
    private int _price;

    public OldCreationsMenu(IOldCreationsData data) => _data = data;

    protected override string Start(string arg)
    {
        (_busy, _settles, _fill) = (false, 0, null);
        var (kind, id) = arg.IndexOf(':') is var at and >= 0 ? (arg[..at], arg[(at + 1)..].Trim()) : (arg, "");
        return kind switch
        {
            "invention" when id.Length > 0 => "invention:" + id,
            "clothing-item" when id.Length > 0 => "item:" + id,
            // An account's id is a number, a piece of clothing's is a guid.
            "new-clothing" => Fresh("item-new:new"),
            "clothing" => id.Length == 0 ? "clothing" : id.All(char.IsDigit) ? "clothing:" + id : "item:" + id,
            "inventions" when id.Length > 0 => "inventions:" + id,
            _ => "inventions",
        };
    }

    private string Fresh(string view)
    {
        (_isPublic, _newClothing) = (false, true);
        return view;
    }

    protected override void Closed() => _data.Close();

    protected override void Draw(Box all)
    {
        // The line at the bottom is always kept free, so nothing jumps when
        // the menu has something to say.
        var telling = Math.Abs(_height - NoteHeight - NoteGap - all.H) < 1;
        if (!telling) _height = all.H;
        var page = all with { H = _height - NoteHeight - NoteGap };
        _note = "";
        DrawView(page);
        if (!telling && _note.Length > 0) B.Word("note", page.Below(page.H, NoteGap) with { H = NoteHeight }, _note, 28, OldWatchUi.Align.Middle, shrink: 20, color: OldPaint.Heading);
    }

    private void DrawView(Box page)
    {
        var parts = View.Split(':', 3);
        var (view, id, part) = (parts[0], parts.Length > 1 ? parts[1] : "", parts.Length > 2 ? parts[2] : "");
        if (view is "inventions" or "clothing") { Cards(page, view == "clothing" ? OldCreationsKind.Clothing : OldCreationsKind.Inventions, id); return; }
        if (view.StartsWith("item"))
        {
            Title("Clothing Details");
            if (view == "item-new")
            {
                if (_data.NewClothing() is { } drawn) EditClothing(page, drawn, true);
                else Missing(page, "item-new:new", "Making a picture of your shirt…");
                return;
            }
            if (_data.Clothing(id) is not { } item) Missing(page, "item:" + id, "Loading the clothing…");
            else if (view == "item-edit" && item.IsMine) EditClothing(page, item);
            else if (view == "item-about") AboutClothing(page, item);
            else Clothing(page, item);
            return;
        }
        Title("Invention Details");
        if (_data.Invention(id) is not { } made) Missing(page, "invention:" + id, "Loading the invention…");
        else if (view == "about") About(page, made);
        else if (view == "despawn") AskDespawn(page, made);
        else if (view == "setup" && made.IsMine) Setup(page, made);
        else if (view == "edit" && made.IsMine) Edit(page, made, part);
        else if (view == "publish" && made.IsMine) Publish(page, made, part);
        else Details(page, made, made.IsMine && view != "preview");
    }

    private void Missing(Box page, string key, string loading)
    {
        if (_data.Problem(key) is not { } problem) { Middle(page, loading); return; }
        Middle(page.Above(150), problem);
        B.Key("again", Centered(page.Foot(120).Inset(0, 20), 360), "Try Again", () => _data.Reload(key), OldPaint.Main);
    }

    // ── An invention ──

    private void Details(Box page, OldCreationsInvention made, bool mine)
    {
        var top = page.Above(BottomHeight, 12);
        var bottom = page.Foot(BottomHeight);
        var left = top.Left(LeftWidth);
        const float apart = 4;
        var facts = 3 * (RowsHigh + apart);
        Picture(left.Above(facts, apart), made.Picture, mine, () => Do("Take a picture of it with the camera…", done => _data.ChangePicture(made.Id, done), "Picture changed."));
        var rows = left.Foot(facts);
        Fact(0, "price", made.IsPublished ? Price(made.Price) : "Price: -");
        Fact(1, "ink", made.Ink is { } ink ? $"Ink Cost: {ink.ToString("0.0", CultureInfo.InvariantCulture)}% ({made.InkLevel})" : "Ink Cost: …");
        Fact(2, "permission", made.IsPublished ? $"Permissions: {Name(made.Leave)}{(made.HasKeyLock ? "" : ", no keys")}" : "Permissions: -");

        var words = top.RightOf(LeftWidth, 30);
        var (name, tags) = (words.Top(92), words.Foot(75));
        var about = new Box(words.X, name.Bottom + 8, words.W, tags.Y - name.Bottom - 16);
        Plate("name", name, (made.IsUnlisted ? "[Unlisted] " : "") + made.Name, 50, 26, false, mine ? () => BeginEdit("name", made) : null, made.IsCertified ? "Certified" : "");
        Plate("description", about, made.Description.Length > 0 ? Short(made.Description, 230) : "No description yet", 30, 24, true, mine ? () => BeginEdit("description", made) : null, more: () => Enter("about:" + made.Id));
        Plate("tags", tags, made.Tags.Count + made.AutoTags.Count > 0 ? TagLine(made.Tags.Concat(made.AutoTags).ToList(), mine ? 44 : 52) : "No #tags yet", 28, 22, false, mine ? () => BeginEdit("tags", made) : null);

        Creator(bottom.Left(500), made.Creator, made.IsMine, made.Subscribers, made.IsSubscribed, made.MaySubscribe);
        var right = bottom.RightOf(500, 20);
        B.Panel("tools plate", right);
        right = right.Inset(20, 14);
        Tools(right.Top(110), made, mine);
        Ways(right.Below(110, 14).Top(130), made, mine);
        var counts = right.Foot(36);
        B.Word("owners", counts.Part(0, 2), "Owners: " + Count(made.Owners), 28, OldWatchUi.Align.Middle, shrink: 20);
        B.Word("rooms", counts.Part(1, 2), "Rooms: " + Count(made.Rooms), 28, OldWatchUi.Align.Middle, shrink: 20);

        _note = made.WhyNot.Length > 0 ? made.WhyNot
            : mine && !made.IsPublished ? "Only you can see this until you publish it."
            : "Inventions can be used in rooms where you have Maker Pen permissions.";

        void Fact(int i, string id, string says) => B.Word(id, rows.Row(i, 3, apart), says, 30, OldWatchUi.Align.Middle, shrink: 22);
    }

    private void Picture(Box at, string? picture, bool mine, Action change)
    {
        var side = Math.Min(at.H, at.W);
        var square = new Box(at.X + (at.W - side) / 2, at.Y, side, side);
        if (mine) B.Tile("picture", square, picture, "Add a picture", change);
        else if (picture is not null) B.Picture("picture shown", square, picture);
        else
        {
            B.Panel("no picture", square);
            B.Word("no picture says", square.Inset(10, 0), "No picture", 28, OldWatchUi.Align.Middle, shrink: 20);
        }
    }

    /// <summary>Words on a plate, with a pencil for who may change them.</summary>
    private void Plate(string id, Box at, string text, float size, float least, bool wrap, Action? edit, string mark = "", Action? more = null)
    {
        var high = Math.Min(70, at.H - 14);
        B.Panel(id + " plate", at);
        var inside = at.Inset(20, 4);
        var keys = inside.End(PencilWidth);
        if (edit is not null || more is not null) inside = inside.LeftOf(PencilWidth, 15);
        if (mark.Length > 0)
        {
            B.Word(id + " mark", inside.End(140), mark, 28, OldWatchUi.Align.Right, shrink: 20, color: OldPaint.Heading);
            inside = inside.LeftOf(140, 15);
        }
        B.Word(id, inside, text, size, OldWatchUi.Align.Left, wrap: wrap, shrink: least);
        var middle = keys with { Y = keys.Y + (keys.H - high) / 2, H = high };
        if (edit is not null) B.Key("edit " + id, more is null ? middle : keys.Inset(0, 6).Top(high), "", edit, icon: OldIcons.Edit);
        if (more is not null) B.Key("more " + id, edit is null ? middle : keys.Inset(0, 6).Foot(high), "More", more, OldPaint.Go, size: 28);
    }

    private void Creator(Box at, OldCreationsPerson creator, bool isMe, long subscribers, bool subscribed, bool maySubscribe)
    {
        B.Panel("creator plate", at);
        var inside = at.Inset(20, 14);
        B.Word("creator says", inside.Top(44), "Creator", 34, shrink: 22);
        var row = inside.Below(44, 20).Top(200);
        B.Tile("creator", row.Left(200), creator.Picture, creator.Name, () => OldMenus.Open(isMe ? "me" : "profile", isMe ? "" : creator.Id));
        var words = row.RightOf(200, 20);
        B.Word("creator name", words.Top(50), creator.Name, 32, shrink: 20);
        if (!isMe && maySubscribe)
            B.Key("subscribe", (words with { Y = words.Y + 62 }).Top(80), subscribed ? "Unsubscribe" : "Subscribe",
                () => _data.SetSubscribed(creator.Id, !subscribed, Told(subscribed ? "Unsubscribed." : "Subscribed. You'll hear when they make something new.")),
                subscribed ? OldPaint.Main : OldPaint.Tool, size: 32);
        if (subscribers >= 0) B.Word("subscribers", words.Foot(40), "Subscribers: " + Count(subscribers), 28, shrink: 20);
    }

    /// <summary>The upper row: Setup or Report, Cheer with its count, Share,
    /// and for its creator how it looks to others.</summary>
    private void Tools(Box at, OldCreationsInvention made, bool mine)
    {
        const float high = 74, gap = 18;
        // The last one has the longest name.
        const float longest = 232;
        var count = made.MayShare ? 3 : 2;
        var step = mine ? (at.W - longest - count * gap) / count : (at.W - (count - 1) * gap) / count;
        Box Place(int i) => new(at.X + i * (step + gap), at.Y, i == count ? longest : step, high);

        if (mine) B.Key("setup", Place(0), "Setup", () => { (_leave, _keyLock) = (made.Leave, made.HasKeyLock); Enter("setup:" + made.Id); }, OldPaint.Go, size: 32);
        else B.Key("report", Place(0), "Report", () => OldMenus.Open("report", "invention:" + made.Id), OldPaint.Danger, size: 32, usable: made.MayReport && !made.IsMine);
        B.Key("cheer", Place(1), "Cheer", () => _data.SetCheered(made.Id, !made.IsCheered, Told((made.IsCheered ? "Uncheered " : "Cheered ") + made.Name + ".")),
            made.IsCheered ? OldPaint.Main : OldPaint.Tool, size: 32, usable: made.IsPublished);
        B.Word("cheers", at.Foot(32) with { X = Place(1).X, W = step }, "Cheers: " + Count(made.Cheers), 24, OldWatchUi.Align.Middle, shrink: 20);
        if (made.MayShare) B.Key("share", Place(2), "Share", () => Do("", done => _data.Share(made.Id, done), "Shared."), size: 32, usable: made.IsPublished);
        if (mine) B.Key("store", Place(count), made.IsPublished ? "View in Store" : "Preview in Store", () => Enter("preview:" + made.Id), OldPaint.Go, size: 26);
    }

    /// <summary>The big buttons: Try and Get, and once it's yours Despawn and
    /// Spawn in their places.</summary>
    private void Ways(Box at, OldCreationsInvention made, bool mine)
    {
        var count = mine ? 3 : 2;
        var (first, last) = (at.Part(count - 2, count), at.Part(count - 1, count));
        var may = made.WhyNot.Length == 0 && !_busy;
        if (mine)
        {
            if (made.IsPublished) B.Key("unpublish", at.Part(0, 3), "Unpublish", () => Confirm($"Take {made.Name} out of the store? Nobody can find it there until you publish it again.", "Unpublish",
                () => Do("Unpublishing…", done => _data.Unpublish(made.Id, done), $"{made.Name} isn't in the store anymore."), true), OldPaint.Danger, size: 32, usable: made.MayUnpublish);
            else B.Key("publish", at.Part(0, 3), "Publish", () => Enter($"publish:{made.Id}:rules"), OldPaint.Go, size: 32);
        }
        if (made.IsOwned)
        {
            B.Key("despawn", first, "Despawn", () => BeginDespawn(made), size: 34, usable: made.IsSpawned && !_busy);
            B.Key("spawn", last, "Spawn", () => Spawn(made), OldPaint.Main, size: 38, detail: mine ? "" : "You own this", usable: may);
            return;
        }
        if (made.IsTrying) B.Key("despawn", first, "Despawn", () => BeginDespawn(made), detail: "Ends the trial", usable: !_busy);
        else B.Key("try", first, "Try", () => Do("Starting the trial…", done => _data.Try(made.Id, done), $"Your trial of {made.Name} started. It lasts {_data.TrialMinutes} minutes."),
            size: 38, detail: made.Price == 0 ? "It's free, just get it" : $"For {_data.TrialMinutes} minutes", usable: made.Price > 0 && may);
        if (made.Price == 0) B.Key("get", last, "Get", () => Get(made), OldPaint.Main, size: 38, detail: "Free", usable: !_busy);
        else B.Key("get", last, "Buy", () => Buy(made.Name, made.Price, "invention", () => Get(made)), OldPaint.Main, size: 38, detail: Tokens(made.Price), usable: !_busy);
    }

    private void Get(OldCreationsInvention made) => Do(made.Price == 0 ? "Getting it…" : "Buying it…", done => _data.GetInvention(made.Id, made.Price, done),
        $"{made.Name} is yours. Spawn it now, or find it later in your Maker Pen's palette.");

    private void Buy(string name, int price, string kind, Action buy)
    {
        if (_data.Tokens is { } have && have < price)
            Confirm($"You need {Number(price - have)} more tokens to buy {name}. Do you want to get more?", "Get Tokens", () => OldMenus.Open("store", "tokens"));
        else
            Confirm($"Buy {name} for {Tokens(price)}?\n\nThis purchase is between you and its creator. If the {kind} isn't what it claims to be or breaks the Code of Conduct, please report it.", "Buy", buy);
    }

    private void Spawn(OldCreationsInvention made)
    {
        void Now() => Do("Spawning…", done => _data.Spawn(made.Id, done), $"Spawned {made.Name}.");
        if (made.IsDormSkin && _data.DormSkin is { Length: > 0 } old && old != made.Name)
            Confirm($"Replace your current dorm skin? This spawns {made.Name} and despawns {old}.", "Replace", Now);
        else Now();
    }

    private void BeginDespawn(OldCreationsInvention made)
    {
        if (made.IsTrying || !_data.WarnsBeforeDespawn) Despawn(made, null);
        else Enter("despawn:" + made.Id);
    }

    private void Despawn(OldCreationsInvention made, Action? then) => Do("Despawning…", done => _data.Despawn(made.Id, done), $"Despawned {made.Name}.", then);

    private void AskDespawn(Box page, OldCreationsInvention made)
    {
        Title("Despawn Invention");
        B.Word("question", page.Top(page.H * .45f).Inset(80, 0), $"Despawn {made.Name}? This could affect other objects in the room if the invention was changed. It can't be undone.", 38, OldWatchUi.Align.Middle, wrap: true, shrink: 26);
        Toggle("never", page.Below(page.H * .45f).Top(RowHeight).Inset(260, 0), "Don't show this again", !_data.WarnsBeforeDespawn, on => _data.WarnsBeforeDespawn = !on);
        Decide(page.Below(page.H * .45f, 130), "Cancel", "Despawn", !_busy, () => Despawn(made, Back), OldPaint.Danger);
    }

    private void About(Box page, OldCreationsInvention made)
    {
        Title("About This Invention");
        var tags = made.Tags.Concat(made.AutoTags).ToList();
        B.Word("about name", page.Top(60), made.Name, 40, shrink: 24);
        if (tags.Count > 0) B.Word("about tags", page.Below(60, 4).Top(72), "#" + string.Join("  #", tags), 26, OldWatchUi.Align.TopLeft, wrap: true, shrink: 20);
        const float allowed = 230;
        LongText("about", page.Above(allowed, 14).Below(tags.Count > 0 ? 146 : 74), made.Description.Length > 0 ? made.Description : "No description yet");
        var plate = page.Foot(allowed);
        B.Panel("allowed plate", plate);
        plate = plate.Inset(20, 10);
        B.Word("allowed", plate.Top(44), "Permissions: " + Name(made.Leave), 32, shrink: 22);
        B.Word("allowed says", plate.Below(44, 4).Above(40, 0), Explain(made.Leave), 26, OldWatchUi.Align.TopLeft, wrap: true, shrink: 20);
        B.Word("allowed keys", plate.Foot(36), made.HasKeyLock ? "Can be locked with a room key." : "Can't be configured with room keys.", 26, shrink: 20);
    }

    // ── Clothing ──

    private void Clothing(Box page, OldCreationsClothing item)
    {
        var top = page.Above(BottomHeight, 12);
        var bottom = page.Foot(BottomHeight);
        var left = top.Left(LeftWidth);
        const float apart = 4;
        var facts = (item.IsMine ? 2 : 1) * (RowsHigh + apart);
        Picture(left.Above(facts, apart), item.Picture, false, () => { });
        var rows = left.Foot(facts);
        B.Word("price", rows.Top(RowsHigh), item.IsPublic ? Price(item.Price) : "Not for sale", 30, OldWatchUi.Align.Middle, shrink: 22);
        if (item.IsMine) B.Word("permission", rows.Foot(RowsHigh), "Permission: " + (item.IsPublic ? "Everyone" : "Just Me"), 30, OldWatchUi.Align.Middle, shrink: 22);

        var words = top.RightOf(LeftWidth, 30);
        Plate("name", words.Top(92), item.Name, 50, 26, false, null);
        Plate("description", words.Below(92, 8), item.Description.Length > 0 ? Short(item.Description, 260) : "No description yet", 32, 24, true, null, more: item.Description.Length > 260 ? () => Enter("item-about:" + item.Id) : null);

        Creator(bottom.Left(500), item.Creator, item.IsMine, item.Subscribers, item.IsSubscribed, item.MaySubscribe);
        var right = bottom.RightOf(500, 20);
        B.Panel("tools plate", right);
        right = right.Inset(20, 0);
        // Fewer rows than an invention has, so they stand in the middle.
        const float big = 130, report = 74, between = 24;
        var ways = new Box(right.X, right.Y + (right.H - big) / 2, right.W, big);
        if (!item.IsMine)
        {
            var above = new Box(right.X, right.Y + (right.H - big - between - report) / 2, right.W, report);
            B.Key("report", above.Part(0, 2), "Report", () => OldMenus.Open("report", "clothing:" + item.Id), OldPaint.Danger, size: 32, usable: item.MayReport);
            ways = ways with { Y = above.Bottom + between };
        }

        var (wardrobe, wears) = ("clothing:" + item.Id, _data.HasWardrobe);
        var (first, last) = wears ? (ways.Part(0, 2), ways.Part(1, 2)) : (ways, ways);
        if (item.IsMine || item.IsOwned)
        {
            if (item.IsMine) B.Key("edit", first, "Edit", () => BeginEditClothing(item), OldPaint.Go, size: 38);
            else B.Key("owned", first, "Owned", () => { }, size: 38, usable: false);
            if (wears) B.Key("wear", last, "Wear", () => OldMenus.Open("wardrobe", wardrobe), OldPaint.Main, size: 38, detail: "At your dorm mirror");
        }
        else
        {
            if (wears) B.Key("try", first, "Try On", () => OldMenus.Open("wardrobe", wardrobe), OldPaint.Go, size: 38, detail: "At your dorm mirror", usable: item.IsPublic);
            B.Key("get", last, item.IsPublic ? "Buy" : "Not Available", () => Buy(item.Name, item.Price, "clothing",
                () => Do("Buying it…", done => _data.BuyClothing(item.Id, item.Price, done), $"{item.Name} is yours. Put it on at your dorm mirror.")),
                OldPaint.Main, size: item.IsPublic ? 38 : 32, detail: item.IsPublic ? Tokens(item.Price) : "", usable: item.IsPublic && item.WhyNot.Length == 0 && !_busy);
        }
        _note = item.WhyNot.Length > 0 ? item.WhyNot : item.Warning;
    }

    private void AboutClothing(Box page, OldCreationsClothing item)
    {
        Title("About This Clothing");
        B.Word("about name", page.Top(60), item.Name, 40, shrink: 24);
        LongText("about", page.Below(60, 14), item.Description);
    }

    // ── Lists ──

    private void Cards(Box page, OldCreationsKind kind, string account)
    {
        var clothing = kind == OldCreationsKind.Clothing;
        var things = clothing ? "Custom Clothing" : "Inventions";
        var key = View;
        var filters = _data.Filters(kind, account);
        var filter = filters.Contains(_filter) ? _filter : "";
        // Nothing to filter for who hasn't made anything.
        if (filter.Length == 0 && _searched.Length == 0 && _data.List(kind, account, "", "") is { Cards.Count: 0 }) filters = Array.Empty<string>();
        var body = page;
        if (filters.Count > 0)
        {
            const float wide = 240;
            var column = page.End(wide);
            B.Word("filters", column.Top(TabHeight), "Filters", 34, OldWatchUi.Align.Middle, shrink: 22);
            var all = filters.Take(6).Prepend("").ToList();
            for (var i = 0; i < all.Count; i++)
            {
                var one = all[i];
                B.Key("filter " + i, column.Below(TabHeight, 14).Row(i, 7, 14), one.Length == 0 ? "All" : "#" + one, () => { _filter = one; FirstPage("cards"); }, one == filter ? OldPaint.Main : OldPaint.Go, size: 28);
            }
            body = page.LeftOf(wide, 24);
        }

        // Known by the address until the list says so itself.
        var mine = account.Length == 0;
        const float wideKey = 320;
        var tools = body.Top(TabHeight);
        if (mine && !clothing) B.Key("more", tools.Left(wideKey), "Get More Inventions", () => OldMenus.Open("store", "inventions"), OldPaint.Go, size: 28);
        else if (mine) B.Key("make", tools.Left(wideKey), "Make Clothing", () => Do("", _data.MakeClothing, ""), OldPaint.Main, size: 28);
        var search = B.Field("search " + key, mine ? tools.RightOf(wideKey, 16) : tools, clothing ? "Search custom clothing" : "Search inventions").Trim();
        if (search != _searched) { _searched = search; FirstPage("cards"); }
        var list = _data.List(kind, account, search, filter);
        Title(list?.Mine ?? mine ? "My " + things : list is { Owner.Length: > 0 } ? $"{list.Owner}'s {things}" : things);

        var foot = body.Foot(TabHeight);
        var grid = body.Below(TabHeight, 16).Above(TabHeight, 14);
        if (list is null)
        {
            if (_data.Problem(key) is null) Middle(grid, clothing ? "Loading custom clothing…" : "Loading inventions…");
            else Missing(grid, key, "");
            return;
        }
        if (list.Cards.Count == 0)
        {
            var own = mine && search.Length == 0 && filter.Length == 0;
            Middle(own && !clothing ? grid.Above(130) : grid, search.Length > 0 || filter.Length > 0 ? "Nothing matches what you're looking for. Try other words."
                : clothing ? mine ? "You haven't made any clothing yet. Your custom shirts show up here." : "This player hasn't shared any custom clothing yet."
                : mine ? "You haven't created any inventions yet. Select some objects with your Maker Pen, then press Create Invention." : "This player hasn't created any inventions yet.");
            if (own && !clothing) B.Key("make", Centered(grid.Foot(110), 440) with { H = 90 }, "Create New Invention", () => Do("", _data.MakeInvention, ""), OldPaint.Main);
            return;
        }
        var (across, down) = (filters.Count > 0 ? 3 : 4, 2);
        var page1 = Pages("cards", foot, list.Cards.Count, across * down, list.HasMore, () => _data.LoadMore(kind, account, search, filter));
        for (var i = 0; i < across * down && page1 * across * down + i < list.Cards.Count; i++)
        {
            var card = list.Cards[page1 * across * down + i];
            var says = card.Price is not { } price ? clothing ? "Just Me" : "Not published" : card.Owned && !mine ? "Owned" : price == 0 ? "Free" : Tokens(price);
            RoomCard("card " + i, grid.Cell(i, across, down, 20), card.Picture, card.Name, card.Certified ? says + ", Certified" : says, () => Enter((clothing ? "item:" : "invention:") + card.Id));
        }
    }

    private string _searched = "", _filter = "";

    // ── Small things ──

    /// <summary>A text of any length, with pages if it needs them.</summary>
    private void LongText(string id, Box at, string text)
    {
        const float size = 30;
        var fits = B.Tall(text, at.W, size) <= at.H;
        if (!fits && _cut.Of != text) _cut = (text, Cut(text, at.W, at.H - TabHeight - 10, size));
        var page = fits ? 0 : Pages(id, at.Foot(TabHeight), _cut.Parts.Count, 1);
        B.Word(id, fits ? at : at.Above(TabHeight, 10), fits ? text : _cut.Parts[page], size, OldWatchUi.Align.TopLeft, wrap: true, shrink: 24);
    }

    private (string Of, List<string> Parts) _cut = ("", new());

    /// <summary>Cuts a text between words, so that every part fits.</summary>
    private List<string> Cut(string text, float width, float height, float size)
    {
        var parts = new List<string>();
        while (text.Length > 0)
        {
            var (fits, most) = (1, text.Length);
            while (fits < most)
            {
                var half = (fits + most + 1) / 2;
                if (B.Tall(text[..half], width, size) <= height) fits = half; else most = half - 1;
            }
            if (fits < text.Length && text.LastIndexOfAny(new[] { ' ', '\n' }, fits) is var gap && gap > fits / 2) fits = gap;
            parts.Add(text[..fits].Trim());
            text = text[fits..].TrimStart();
        }
        return parts;
    }

    private void Decide(Box at, string no, string yes, bool usable, Action act, int color = OldPaint.Main)
    {
        var keys = at.Top(90).Inset(200, 0);
        B.Key("cancel", keys.Part(0, 2, 60), no, Back, color == OldPaint.Danger ? OldPaint.Go : OldPaint.Danger);
        B.Key("yes", keys.Part(1, 2, 60), yes, act, color, usable: usable && !_busy);
    }

    private void Do(string during, Action<Action<string?>> start, string after, Action? then = null)
    {
        if (_busy) { Say("One moment. The last thing isn't done yet."); return; }
        _busy = true;
        if (during.Length > 0) Say(during);
        var from = View;
        start(problem =>
        {
            _busy = false;
            if (problem is null && then is not null && View == from) then();
            // Also when there is nothing to say: "Publishing…" is over.
            Say(problem ?? after);
        });
    }

    private static Box Centered(Box at, float wide) => new(at.X + (at.W - wide) / 2, at.Y, wide, at.H);

    private Action<string?> Told(string after) => problem => Say(problem ?? after);

    private static string Name(OldCreationsLeave leave) => leave switch { OldCreationsLeave.EditAndSave => "Edit & Save", OldCreationsLeave.Publish => "Publish", _ => "Use Only" };

    private static string Explain(OldCreationsLeave leave) => leave switch
    {
        OldCreationsLeave.EditAndSave => "Other players can change this invention as they see fit. They can create new inventions that contain objects from this invention. They can also monetize this invention in their rooms, but they can't publish inventions that contain any piece of this invention.",
        OldCreationsLeave.Publish => "Other players can change this invention as they see fit. They can create new inventions that contain any objects from this invention. They can publish this invention to the store in part or in whole. They can also monetize this invention in their rooms.",
        _ => "Other players can't Edit Shapes, Recolor, or Merge/Split objects from this invention. They also can't create a new invention that contains any object from it, but they can still monetize this invention in their rooms.",
    };

    /// <summary>As many tags as fit on a line; all are under More.</summary>
    private static string TagLine(IReadOnlyList<string> tags, int most)
    {
        var (line, shown) = ("", 0);
        foreach (var tag in tags)
        {
            if (shown > 0 && line.Length + tag.Length + 3 > most) break;
            line += (shown++ > 0 ? ", #" : "#") + Short(tag, most);
        }
        return shown < tags.Count ? $"{line} and {tags.Count - shown} more" : line;
    }

    private static string Price(int price) => price == 0 ? "Free" : "Price: " + Number(price);
    private static string Tokens(int price) => price == 0 ? "Free" : price == 1 ? "1 token" : Number(price) + " tokens";
    private static string Number(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
    /// <summary>Cut after a word, if there's one near the end.</summary>
    private static string Short(string text, int most)
    {
        if (text.Length <= most) return text;
        var cut = text[..(most - 1)];
        var space = cut.LastIndexOf(' ');
        return (space > most * 2 / 3 ? cut[..space] : cut).TrimEnd(' ', ',', '.') + "…";
    }

    /// <summary>999 as it is, then 1.2k, 15k, 3.4M.</summary>
    private static string Count(long n) => n switch
    {
        < 1000 => n.ToString(),
        < 10_000 => (n / 100 / 10.0).ToString("0.#", CultureInfo.InvariantCulture) + "k",
        < 1_000_000 => n / 1000 + "k",
        < 10_000_000 => (n / 100_000 / 10.0).ToString("0.#", CultureInfo.InvariantCulture) + "M",
        _ => n / 1_000_000 + "M",
    };
}
