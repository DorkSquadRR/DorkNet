// Announcements of players and clubs on the old watch: the list, one to read,
// and writing one. They look as they do in the clubs menu. Rec Room's own are
// with the notifications.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

/// <summary>Opened with nothing (the list), an announcement as "id" or
/// "club:id", "create", "create:club:" and a club, or "prepared" for the one
/// the game has filled in.</summary>
internal sealed class OldAnnouncementsMenu : OldMenu
{
    private const int TitleLeast = 3, TitleMost = 50, BodyMost = 1000;
    private const float BusySeconds = 20, Wide = 16f / 9, NewsRow = 96;

    private readonly IOldAnnouncementsData _data;
    /// <summary>What fields begin with, the next time they are drawn.</summary>
    private readonly Dictionary<string, string> _fill = new();
    private readonly Dictionary<string, (string Text, float At, string Settled)> _typed = new();
    private OldAnnouncementsSort _sort;
    private float _busyUntil;

    /// <summary>The one being written.</summary>
    private OldAnnouncement? _draft;
    private string _audience = "", _title = "", _body = "";
    private bool _anotherThing;

    public OldAnnouncementsMenu(IOldAnnouncementsData data) => _data = data;

    private bool Busy => Now < _busyUntil;

    protected override string Start(string arg)
    {
        (_draft, _sort) = (null, OldAnnouncementsSort.Newest);
        _typed.Clear();
        if (arg == "create") { _draft = null; return "to"; }
        if (arg == "prepared")
        {
            if (_data.Prepared() is not { } news) return "to";
            // Without a club it is for the subscribers, or whoever the player picks.
            if (news.Club == 0 && _data.MySubscribers is > 0 and var mine) news = news with { Club = mine };
            Begin(news);
            return news.Club > 0 ? "write" : "to";
        }
        if (arg.StartsWith("create:club:") && long.TryParse(arg[12..], out var club)) return "kind:" + club;
        var colon = arg.IndexOf(':');
        var (of, one) = colon < 0 ? ("0", arg) : (arg[..colon], arg[(colon + 1)..]);
        return long.TryParse(of, out var c) && long.TryParse(one, out var id) ? $"read:{c}:{id}" : "subscriptions";
    }

    protected override void Closed()
    {
        _busyUntil = 0;
        _data.Close();
    }

    protected override void Draw(Box all)
    {
        var parts = View.Split(':');
        switch (parts[0])
        {
            case "read" or "picture": One(all, long.Parse(parts[1]), long.Parse(parts[2]), parts[0] == "picture"); break;
            case "sort": Sorts(all); break;
            case "to": Audiences(all); break;
            case "kind": Kinds(all, long.Parse(parts[1])); break;
            case "thing": Thing(all); break;
            case "write": Write(all); break;
            case "cover": Cover(all); break;
            case "clubs": List(all, OldAnnouncementsFrom.Clubs); break;
            case "mine": List(all, OldAnnouncementsFrom.Mine); break;
            default: List(all, OldAnnouncementsFrom.Subscriptions); break;
        }
    }

    private void Do(string doing, Action<Action<string?>> act, string did, Action? after = null)
    {
        if (Busy) return;
        var from = View;
        _busyUntil = Now + BusySeconds;
        if (doing.Length > 0) Say(doing);
        act(problem =>
        {
            _busyUntil = 0;
            if (problem is not null || did.Length > 0) Say(problem ?? did);
            if (problem is null && View == from) after?.Invoke();
        });
    }

    private void Failed(Box all, string problem, Action retry)
    {
        var at = all.Top(Math.Min(all.H, 420));
        B.Word("message", at.Above(90), problem, 36, OldWatchUi.Align.Middle, wrap: true, shrink: 26);
        B.Key("retry", at.Foot(90).Inset(430, 0), "Retry", retry, OldPaint.Main);
    }

    private string Field(string id, Box at, string hint, int most = 0, bool lines = false)
    {
        var fill = _fill.Remove(id, out var text) ? text : null;
        var now = B.Field("in " + id, at, hint, fill ?? "", most, lines);
        if (fill is null) return now;
        B.SetField("in " + id, fill);
        return fill;
    }

    /// <summary>A field to search with; what's in it once the player paused.</summary>
    private string Search(string id, Box at, string hint, string list)
    {
        const float pause = .6f;
        var text = Field(id, at, hint).Trim();
        if (!_typed.TryGetValue(id, out var was)) was = (text, Now - pause, text);
        if (text != was.Text) was = (text, Now, was.Settled);
        if (was.Settled != was.Text && Now - was.At >= pause)
        {
            was.Settled = was.Text;
            FirstPage(list);
        }
        _typed[id] = was;
        return was.Settled;
    }

    // ── The list ──

    private void List(Box all, OldAnnouncementsFrom from)
    {
        Title("Announcements");
        const float tabs = 80;
        var row = all.Top(tabs);
        void Tab(int i, OldAnnouncementsFrom to, string name, string view)
        {
            var unread = _data.Unread(to);
            B.Key("tab " + view, row.Part(i, 4), unread > 0 ? $"{name} ({(unread > 99 ? "99+" : unread)})" : name, () => Go(view), to == from ? OldPaint.Main : OldPaint.Go, size: 30);
        }
        Tab(0, OldAnnouncementsFrom.Subscriptions, "Subscriptions", "subscriptions");
        Tab(1, OldAnnouncementsFrom.Clubs, "My Clubs", "clubs");
        Tab(2, OldAnnouncementsFrom.Mine, "By Me", "mine");
        B.Key("official", row.Part(3, 4), "Rec Room", () => OldMenus.Open("notifications", "announcements"), OldPaint.Go, size: 30);

        var tools = all.Below(tabs, 22).Top(ToolHeight);
        const float make = 330, sort = 320;
        var may = _data.NoWriting is null;
        var ends = may ? sort + make + Gap : sort;
        var words = Search("search " + from, tools.LeftOf(ends), "Search…", "news");
        B.Key("sort", tools.End(ends).Left(sort), "Sort: " + Name(_sort), () => Enter("sort"), OldPaint.Go, size: 28);
        if (may) B.Key("create", tools.End(make), "New Announcement", () => { _draft = null; Enter("to"); }, OldPaint.Main, size: 28);

        var rest = all.Below(tabs + 22 + ToolHeight, 24);
        var list = _data.List(from, words, _sort);
        if (list is null) { Middle(rest, "Loading announcements…"); return; }
        if (list.Problem is { } problem) { Failed(rest, problem, () => _data.RetryList(from)); return; }
        if (list.Items.Count == 0)
        {
            Middle(rest.Top(rest.H * .8f), words.Length > 0 ? "No results found." : from switch
            {
                OldAnnouncementsFrom.Clubs => "Your clubs haven't announced anything yet.",
                OldAnnouncementsFrom.Mine => "Looks like you haven't created any announcements yet.",
                _ => "No announcements.\nSubscribe to players to hear from them here.",
            });
            return;
        }
        const float gap = 16;
        var body = rest.Above(ToolHeight, 20);
        var rows = Math.Max(1, (int)((body.H + gap) / (NewsRow + gap)));
        var first = Pages("news", rest.Foot(ToolHeight), list.Items.Count, rows) * rows;
        for (var i = 0; i < rows && first + i < list.Items.Count; i++) Row(new(body.X, body.Y + i * (NewsRow + gap), body.W, NewsRow), list.Items[first + i], "news " + i);
    }

    private void Row(Box row, OldAnnouncement news, string id)
    {
        const float wide = NewsRow * Wide;
        B.Tile(id + " picture", row.Left(wide), news.Picture, "No picture", () => Read(news));
        var words = row.RightOf(wide, 24).LeftOf(170, 0);
        B.Word(id + " name", words.Top(54), news.Title, 34, shrink: 22);
        B.Word(id + " detail", words.Foot(40), (news.Unread ? "New, " : "") + By(news), 26, shrink: 20, color: news.Unread ? OldPaint.Heading : OldPaint.White);
        B.Key(id + " open", row.End(150).Inset(0, 15), "Read", () => Read(news), OldPaint.Go, size: 30);
    }

    private static string By(OldAnnouncement news) => $"{news.When} by {news.WriterName}{(news.From.Length > 0 ? ", " + news.From : "")}";

    private void Read(OldAnnouncement news)
    {
        _data.MarkRead(news);
        Enter($"read:{news.Club}:{news.Id}");
    }

    private static string Name(OldAnnouncementsSort sort) => sort switch
    {
        OldAnnouncementsSort.Oldest => "Oldest", OldAnnouncementsSort.TitleUp => "Title (A - Z)", OldAnnouncementsSort.TitleDown => "Title (Z - A)", _ => "Newest",
    };

    private void Sorts(Box all)
    {
        Title("Sort By");
        var at = all.Inset(300, 40).Top(4 * 110 + 3 * Gap);
        foreach (var sort in Enum.GetValues<OldAnnouncementsSort>())
            B.Key("by " + sort, at.Row((int)sort, 4), Name(sort), () => { _sort = sort; Back(); }, sort == _sort ? OldPaint.Main : OldPaint.Go, size: 38);
    }

    // ── One to read ──

    private void One(Box page, long club, long id, bool picture)
    {
        Title("Announcement");
        if (_data.Problem(club, id) is { } problem) { Failed(page, problem, () => _data.Retry(club, id)); return; }
        if (_data.Find(club, id) is not { } news) { Middle(page, "Loading the announcement…"); return; }
        if (picture)
        {
            var full = Math.Min(1152, page.H * Wide);
            B.Picture("full", new(page.X + (page.W - full) / 2, page.Y + (page.H - full / Wide) / 2, full, full / Wide), news.Picture);
            return;
        }
        if (news.Unread) _data.MarkRead(news);
        const float high = 180, wide = high * Wide;
        var top = page.Top(high);
        var words = news.Picture is null ? top : top.RightOf(wide, 28);
        if (news.Picture is not null) B.Tile("picture", top.Left(wide), news.Picture, "", () => Enter($"picture:{club}:{id}"));
        B.Word("title", words.Top(high - 62), news.Title, 44, wrap: true, shrink: 30);
        var under = words.Foot(60);
        B.Key("writer", under.End(260), "Visit Profile", () => OldMenus.Open("profile", news.Writer.ToString()), OldPaint.Go, size: 26);
        B.Word("when", under.LeftOf(260), By(news), 26, shrink: 20);

        // Everything one can write has to fit; longer texts turn over.
        var body = page.Below(high, 24).Above(82, 24);
        const float line = 36;
        var lines = Wrap(news.Body.Trim(), 84);
        var each = Math.Max(1, (int)(body.H / line));
        var foot = page.Foot(82);
        var shown = Pages("text", foot.Inset(0, 10), lines.Count, each);
        B.Word("body", body, string.Join("\n", lines.Skip(shown * each).Take(each)).Trim('\n'), 28, OldWatchUi.Align.TopLeft, wrap: true, shrink: 22);

        var keys = lines.Count > each ? foot.LeftOf(300) : foot;
        var x = 0f;
        void Next(float w, string key, string says, Action act, int color, string detail = "")
        {
            B.Key(key, new Box(keys.X + x, keys.Y, w, keys.H), says, act, color, size: 30, detail: detail);
            x += w + Gap;
        }
        var (leads, press) = Leads(news);
        if (leads.Length > 0) Next(380, "follow", leads, press, OldPaint.Main, news.Link is OldAnnouncementsLink.Photo or OldAnnouncementsLink.Code ? "" : news.TargetName);
        if (news.MayEdit) Next(170, "edit", "Edit", () => { Begin(news); Enter("write"); }, OldPaint.Tool);
        if (news.MayDelete) Next(190, "delete", "Delete", () => Confirm("Delete announcement?\nNo one will be able to read it anymore.", "Delete",
            () => Do("Deleting…", done => _data.Delete(news, done), "Announcement deleted", Leave), danger: true), OldPaint.Danger);
    }

    /// <summary>Back to where it was opened, or to the list if that was
    /// another menu.</summary>
    private void Leave()
    {
        var from = View;
        Back();
        if (View == from) Go("subscriptions");
    }

    /// <summary>The button of an announcement: what it says, and does.</summary>
    private (string Says, Action Press) Leads(OldAnnouncement news) => news.Link switch
    {
        OldAnnouncementsLink.Room => ("View Room", () => OldMenus.Open("room", news.Target)),
        OldAnnouncementsLink.Invention => ("View Invention", () => OldMenus.Open("creations", "invention:" + news.Target)),
        OldAnnouncementsLink.Event => ("View Event", () => OldMenus.Open("events", news.Target)),
        OldAnnouncementsLink.Club => ("View Club", () => OldMenus.Open("clubs", news.Target)),
        OldAnnouncementsLink.Player => ("View Player", () => OldMenus.Open("profile", news.Target)),
        OldAnnouncementsLink.Code => ("Use Code", () => OldMenus.Open("codes", news.Target)),
        OldAnnouncementsLink.Photo when news.Cheered => ("Already Cheered", () => Say("You cheered this photo.")),
        OldAnnouncementsLink.Photo => ("Cheer Photo", () => Do("", done => _data.CheerPhoto(news.Target, done), "Cheered photo!")),
        _ => ("", () => { }),
    };

    /// <summary>A text as lines of about this many letters.</summary>
    private static List<string> Wrap(string text, int most)
    {
        var lines = new List<string>();
        foreach (var part in Tidy(text).Split('\n'))
        {
            var line = "";
            foreach (var word in part.Split(' '))
            {
                var rest = word;
                if (line.Length > 0 && line.Length + 1 + rest.Length > most) { lines.Add(line); line = ""; }
                while (rest.Length > most) { lines.Add(rest[..most]); rest = rest[most..]; }
                line = line.Length == 0 ? rest : line + " " + rest;
            }
            lines.Add(line);
        }
        return lines;
    }

    /// <summary>A text with the one kind of line break the game knows.</summary>
    private static string Tidy(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\v', '\n').Trim();

    // ── Writing one: to whom, what it leads to, and the words ──

    private void Audiences(Box all)
    {
        Title("Create Announcement");
        if (_data.NoWriting is { } reason) { Middle(all, reason); return; }
        if (_data.Audiences is not { } to) { Middle(all, "Loading your clubs…"); return; }
        if (to.Count == 0) { Middle(all, "You can't announce anything yet.\nMake a club, or get subscribers."); return; }
        // Prepared before the subscribers' club was known.
        if (_draft is { Club: 0 } ready && _data.MySubscribers is > 0 and var mine)
        {
            Begin(ready with { Club = mine });
            Swap("write");
            return;
        }
        B.Word("ask", all.Top(60), "Who is it for?", 40, OldWatchUi.Align.Middle);
        var list = all.Below(60, 20).Above(ToolHeight, 20);
        const float high = 110;
        var down = Math.Max(1, (int)((list.H + Gap) / (high + Gap)));
        var first = Pages("to", all.Foot(ToolHeight), to.Count, 2 * down) * 2 * down;
        for (var i = 0; i < 2 * down && first + i < to.Count; i++)
        {
            var one = to[first + i];
            PersonRow("to " + i, (list with { H = down * (high + Gap) - Gap }).Cell(i, 2, down), one.Picture, one.Name, one.Detail, () =>
            {
                if (_draft is not { Club: 0 } filled) { Enter("kind:" + one.Club); return; }
                Begin(filled with { Club = one.Club });
                Enter("write");
            });
        }
    }

    private static readonly (OldAnnouncementsLink Link, string Name, string Detail)[] AllKinds =
    {
        (OldAnnouncementsLink.Room, "View Room", "Shows a room"), (OldAnnouncementsLink.Event, "View Event", "Shows an event"),
        (OldAnnouncementsLink.Club, "View Club", "Shows a club"), (OldAnnouncementsLink.Invention, "View Invention", "Shows an invention"),
        (OldAnnouncementsLink.Player, "View Player", "Shows someone's profile"), (OldAnnouncementsLink.Code, "Use Code", "Gives readers a code"),
        (OldAnnouncementsLink.Photo, "Cheer Photo", "Asks for cheers"), (OldAnnouncementsLink.None, "Custom", "Just your message"),
    };

    private void Kinds(Box all, long club)
    {
        Title("Choose Announcement Type");
        if (_data.NoWriting is { } reason) { Middle(all, reason); return; }
        var name = ToWhom(club);
        B.Word("to", all.Top(44), name.Length > 0 ? "For: " + name : "", 32, OldWatchUi.Align.Middle, shrink: 22, color: OldPaint.Heading);
        var grid = all.Below(44, 24);
        grid = grid.Top(Math.Min(grid.H, 4 * 130 + 3 * Gap));
        for (var i = 0; i < AllKinds.Length; i++)
        {
            var (link, says, detail) = AllKinds[i];
            B.Key("kind " + link, grid.Cell(i, 2, 4), says, () =>
            {
                Begin(new(club, 0) { Link = link });
                Enter(link == OldAnnouncementsLink.None ? "write" : "thing");
            }, OldPaint.Go, size: 36, detail: detail);
        }
    }

    private string ToWhom(long club) => _data.Audiences?.FirstOrDefault(one => one.Club == club)?.Name ?? "";

    private void Begin(OldAnnouncement news)
    {
        (_draft, _anotherThing) = (news, false);
        (_title, _body) = (news.Title.Trim(), Tidy(news.Body));
        _typed.Remove("find");
        _fill["find"] = "";
        _fill["code"] = news.Link == OldAnnouncementsLink.Code ? news.Target : "";
        Written(news);
    }

    /// <summary>The fields show what was written so far.</summary>
    private void Written(OldAnnouncement news)
    {
        _audience = ToWhom(news.Club);
        (_fill["title"], _fill["message"]) = (_title, _body);
    }

    private static string What(OldAnnouncementsLink link) => link.ToString();

    private void Thing(Box all)
    {
        if (_draft is not { } draft) { Lost(all); return; }
        if (draft.Link == OldAnnouncementsLink.Code)
        {
            Title("Enter Code");
            var at = all.Inset(150, 0);
            B.Word("says", at.Top(150), "Enter a valid code here to add it to your announcement. Nobody checks it for you, so look twice.", 34, OldWatchUi.Align.Middle, wrap: true, shrink: 26);
            var code = Field("code", at.Below(150, 10).Top(72), "Code").Trim();
            B.Key("done", (at with { Y = at.Y + 270 }).Top(100).Inset(250, 0), "Next", () =>
            {
                if (code.Length == 0) Say("Enter a code first.");
                else Picked(code, code, null);
            }, OldPaint.Main);
            return;
        }
        Title("Select " + What(draft.Link));
        Things(all, draft.Link, take: false, thing => Picked(thing.Id, thing.Name, thing.Picture));
    }

    private void Picked(string id, string name, string? picture)
    {
        _draft = _draft! with { Target = id, TargetName = name, Picture = _draft.Picture ?? picture };
        if (_anotherThing) Back();
        else Swap("write");
    }

    /// <summary>Cards to pick one from.</summary>
    private void Things(Box all, OldAnnouncementsLink kind, bool take, Action<OldAnnouncementsThing> pick)
    {
        var photos = kind == OldAnnouncementsLink.Photo;
        var tools = all.Top(ToolHeight);
        var words = "";
        if (photos)
        {
            B.Word("from", take ? tools.LeftOf(320) : tools, "Your photos, and those of this room that everyone can view", 28, shrink: 20);
            if (take) B.Key("take", tools.End(300), "Take Photo", TakePhoto, OldPaint.Tool, size: 28, icon: OldIcons.Camera);
        }
        else words = Search("find", tools, "Search…", "things");
        var at = all.Below(ToolHeight, 24).Above(ToolHeight, 20);
        if (_data.Things(kind, words) is not { } things) { Middle(at, "Loading…"); return; }
        if (things.Problem is { } problem) { Failed(at, problem, things.Retry); return; }
        var items = things.Items;
        if (items.Count == 0)
        {
            Middle(at.Top(at.H * .8f), words.Length > 0 ? "No results found." : photos ? "There are no photos to pick yet." : $"There is no {What(kind).ToLowerInvariant()} here to pick. Search for one by name.");
            return;
        }
        var first = Pages("things", all.Foot(ToolHeight), items.Count, 8) * 8;
        for (var i = 0; i < 8 && first + i < items.Count; i++)
        {
            var thing = items[first + i];
            RoomCard("thing " + i, at.Cell(i, 4, 2, 24), thing.Picture, thing.Name, thing.Detail, () => pick(thing));
        }
    }

    /// <summary>The watch closes meanwhile; the game puts this page back on
    /// it afterwards, still as it was.</summary>
    private void TakePhoto()
    {
        if (Busy || _draft is not { } draft) return;
        _data.TakePhoto((name, problem) =>
        {
            if (_draft is null || _draft.Id != draft.Id || _draft.Club != draft.Club) return;
            if (name is null)
            {
                Say(problem ?? "No photo was taken.");
                return;
            }
            _draft = _draft with { Picture = name };
            Written(_draft);
            if (View == "cover") Back();
        });
    }

    private void Lost(Box all)
    {
        Title("Create Announcement");
        Middle(all, "This announcement isn't being written anymore.\nGo back and begin a new one.");
    }

    private void Write(Box all)
    {
        if (_draft is not { } draft) { Lost(all); return; }
        var isNew = draft.Id == 0;
        Title(isNew ? "Create Announcement" : "Edit Announcement");
        const float left = 330;
        var side = all.Left(left);
        B.Tile("photo", side.Top(left / Wide), draft.Picture, "Choose Photo", () => Enter("cover"));
        var under = side.Below(left / Wide, 18).Top(ToolHeight);
        if (draft.Picture is not null)
        {
            B.Key("change", under.Part(0, 2, 20), "Change", () => Enter("cover"), size: 28);
            B.Key("clear", under.Part(1, 2, 20), "Clear", () => Confirm("Are you sure you want to clear this photo?", "Clear", () => _draft = _draft! with { Picture = null }), size: 28);
        }
        if (draft.Link != OldAnnouncementsLink.None)
        {
            var link = under with { Y = draft.Picture is null ? under.Y : under.Bottom + 22 };
            B.Word("leads", link.Top(36), $"{What(draft.Link)}:", 26, color: OldPaint.Heading);
            B.Word("leads to", link with { Y = link.Y + 36, H = 40 }, draft.TargetName.Length > 0 ? draft.TargetName : _data.TargetName(draft.Link, draft.Target) ?? "…", 28, shrink: 20);
            // Only the words and the photo of a published one can change.
            if (isNew) B.Key("another", link with { Y = link.Y + 86 }, $"Change {What(draft.Link)}", () => { _anotherThing = true; Enter("thing"); }, OldPaint.Go, size: 26);
        }

        var right = all.RightOf(left, 36);
        if (_audience.Length > 0)
        {
            B.Word("to", right.Top(36), "For: " + _audience, 26, shrink: 20, color: OldPaint.Heading);
            right = right.Below(36, 8);
        }
        _title = Labeled(right.Top(120), "title", "Title", "What it's about", TitleMost);
        _body = Labeled(right.Below(120, 16).Above(90, 22), "message", "Message", "What you want to say", BodyMost, lines: true);

        var problem = _data.NoWriting ?? (_title.Length == 0 ? "Title cannot be empty." : _title.Length < TitleLeast ? "Title is too short." : _title.Length > TitleMost ? "Title is too long."
            : _body.Length == 0 ? "Message cannot be empty." : _body.Length > BodyMost ? "Message is too long." : "");
        var keys = all.Foot(90);
        B.Key("cancel", keys.Part(0, 3), "Cancel", Quit, OldPaint.Go);
        B.Key("publish", keys.Part(2, 3), isNew ? "Publish" : "Save", () =>
        {
            if (problem.Length > 0) { Say(problem); return; }
            var did = isNew ? "Announcement created!" : "Announcement updated!";
            string? note = null;
            Do(isNew ? "Creating…" : "Updating…", done => _data.Publish(draft with { Title = _title, Body = _body }, (trouble, more) => { note = more; done(trouble); }), did, () =>
            {
                _draft = null;
                if (note is not null) Say(note);
                if (isNew) Go(draft.Club == _data.MySubscribers ? "mine" : "clubs");
                else Back();
            });
        }, OldPaint.Main);
    }

    private void Quit()
    {
        void Out()
        {
            _draft = null;
            // Out of all of it, not one step back into choosing.
            var from = "";
            while (View != from && (View is "write" or "thing" or "to" || View.StartsWith("kind:"))) { from = View; Back(); }
            if (View == "write") Go("subscriptions");
        }
        if (_draft is { } draft && _title == draft.Title.Trim() && _body == Tidy(draft.Body)) Out();
        else Confirm("Stop writing?\nWhat you wrote will be gone.", "Stop Writing", Out);
    }

    /// <summary>A field with its name and how much is in it.</summary>
    private string Labeled(Box at, string id, string name, string hint, int most, bool lines = false)
    {
        var text = Tidy(Field(id, at.Below(48, 0), hint, most, lines));
        B.Word(id + " name", at.Top(40).LeftOf(220), name, 30, shrink: 22);
        B.Word(id + " count", at.Top(40).End(200), $"{text.Length}/{most}", 26, OldWatchUi.Align.Right, color: text.Length >= most ? OldPaint.Heading : OldPaint.White);
        return text;
    }

    private void Cover(Box all)
    {
        Title("Choose Photo");
        if (_draft is null) { Lost(all); return; }
        Things(all, OldAnnouncementsLink.Photo, take: true, photo =>
        {
            _draft = _draft! with { Picture = photo.Picture };
            Back();
        });
    }
}
