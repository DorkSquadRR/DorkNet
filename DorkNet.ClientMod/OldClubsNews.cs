// A club's announcements and events: reading them, and making them.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldClubsMenu
{
    private const int TitleLeast = 3, TitleMost = 50, BodyMost = 1000;
    private const float NewsRow = 96;

    private OldClubsNewsSort _newsSort;
    /// <summary>The announcement being written.</summary>
    private OldClubsNews? _draft;
    private bool _choosingAnother;

    private void News(Box page, OldClub club)
    {
        var body = ClubTabs(page, club);
        var tools = body.Top(ToolHeight);
        const float sort = 320, make = 330;
        var may = May(club, OldClubsMay.Announce);
        var ends = may ? sort + make + Gap : sort;
        var words = Look("news", tools.LeftOf(ends), "Search…");
        B.Key("sort", tools.End(ends).Left(sort), "Sort: " + Name(_newsSort), () => In(club, "newsorder"), OldPaint.Go, size: 28);
        if (may) B.Key("write", tools.End(make), "New Announcement", () => { _draft = null; In(club, "choose"); }, OldPaint.Main, size: 28);
        var list = _data.News(club.Id, words, _newsSort);
        Rows(body.Below(ToolHeight, 24), list, words.Length > 0 ? "No results found." : may ? "There are no announcements yet. Write the first one with New Announcement." : "There are no announcements yet.", "Loading announcements…",
            (row, news, id) =>
            {
                Lines(row, id, news.Picture, news.Title, news.Unread ? $"New, {news.When} by {news.By}" : $"{news.When} by {news.By}", news.Unread, 170);
                B.Key(id + " read", row.End(150).Inset(0, 15), "Read", () => Read(club, news.Id), OldPaint.Go, size: 30);
            });
    }

    private void Read(OldClub club, long news)
    {
        _data.MarkRead(club.Id, news);
        In(club, "news:" + news);
    }

    private void NewsOrder(Box page)
    {
        Title("Sort By");
        Options(page, Enum.GetValues<OldClubsNewsSort>(), _newsSort, Name, sort => _newsSort = sort);
    }

    private static string Name(OldClubsNewsSort sort) => sort switch { OldClubsNewsSort.Oldest => "Oldest", OldClubsNewsSort.TitleUp => "Title (A - Z)", OldClubsNewsSort.TitleDown => "Title (Z - A)", _ => "Newest" };

    /// <summary>A list with a wide row for each thing, and the arrows below.</summary>
    private void Rows<T>(Box at, OldClubsList<T>? list, string empty, string loading, Action<Box, T, string> draw)
    {
        var place = at.Above(ToolHeight, 20);
        if (!Ready(place, list, empty, loading)) return;
        var (rows, gap) = Fit(place.H, NewsRow, 16);
        var first = Pages("news", at.Foot(ToolHeight), list!.Items.Count, rows, list.HasMore, list.More) * rows;
        for (var i = 0; i < rows && first + i < list.Items.Count; i++)
            draw(new Box(place.X, place.Y + i * (NewsRow + gap), place.W, NewsRow), list.Items[first + i], "row " + i);
    }

    private void Lines(Box row, string id, string? picture, string name, string detail, bool strong, float end)
    {
        const float wide = NewsRow * 16 / 9;
        if (picture is null)
        {
            B.Panel(id + " no picture", row.Left(wide));
            B.Word(id + " no picture says", row.Left(wide).Inset(8, 0), "No picture", 22, OldWatchUi.Align.Middle, shrink: 18);
        }
        else B.Picture(id + " picture", row.Left(wide), picture);
        var words = row.RightOf(wide, 24).LeftOf(end, 0);
        B.Word(id + " name", words.Top(54), name, 34, shrink: 22);
        B.Word(id + " detail", words.Foot(40), detail, 26, shrink: 20, color: strong ? OldPaint.Heading : OldPaint.White);
    }

    // ── One announcement ──

    private void ANews(Box page, OldClub club, long id)
    {
        Title("Announcement");
        if (_data.Announcement(club.Id, id) is not { } news)
        {
            Middle(page, _data.News(club.Id, "", OldClubsNewsSort.Newest) is null ? "Loading the announcement…" : "This announcement isn't there anymore.");
            return;
        }
        const float high = 180, wide = high * 16 / 9;
        var top = page.Top(high);
        var words = news.Picture is null ? top : top.RightOf(wide, 28);
        if (news.Picture is not null) B.Picture("picture", top.Left(wide), news.Picture);
        B.Word("title", words.Top(high - 62), news.Title, 44, wrap: true, shrink: 30);
        B.Key("by", words.Foot(48).End(260).Inset(0, 0) with { Y = top.Bottom - 60, H = 60 }, "Visit Profile", () => OldMenus.Open("profile", news.Writer.ToString()), OldPaint.Go, size: 26);
        B.Word("when", (words.LeftOf(260) with { Y = top.Bottom - 60 }).Top(60), $"{news.When} by {news.By}", 26, shrink: 20);

        // Everything one can write has to fit; longer texts turn over.
        var body = page.Below(high, 24).Above(82, 24);
        const float line = 36;
        var lines = Wrap(news.Body.Trim(), 84);
        var each = Math.Max(1, (int)(body.H / line));
        var foot = page.Foot(82);
        var shown = Pages("body", foot.Inset(0, 10), lines.Count, each);
        B.Word("body", body, string.Join("\n", lines.Skip(shown * each).Take(each)).Trim('\n'), 28, OldWatchUi.Align.TopLeft, wrap: true, shrink: 22);

        var keys = lines.Count > each ? foot.LeftOf(300) : foot;
        var (says, press) = Leads(news);
        var x = 0f;
        if (says.Length > 0) Next(380, "lead", says, press, OldPaint.Main, news.Link == OldClubsLink.Photo ? !news.Cheered && !_busy : true, news.Link is OldClubsLink.Photo or OldClubsLink.Code ? "" : news.TargetName);
        if (news.MayEdit) Next(170, "edit", "Edit", () => { BeginWrite(news); In(club, "write"); }, OldPaint.Tool, !_busy);
        if (news.MayDelete) Next(190, "delete", "Delete", () => Confirm("Delete announcement?\nNo one will be able to read it anymore.", "Delete",
            () => Do("Deleting…", done => _data.Delete(club.Id, news.Id, done), "Announcement deleted", Back), true), OldPaint.Danger, !_busy);

        void Next(float w, string key, string text, Action act, int color, bool usable, string detail = "")
        {
            B.Key(key, new Box(keys.X + x, keys.Y, w, keys.H), text, act, color, size: 30, detail: detail, usable: usable);
            x += w + Gap;
        }
    }

    /// <summary>The button of an announcement: what it says, and does.</summary>
    private (string Says, Action Press) Leads(OldClubsNews news) => news.Link switch
    {
        OldClubsLink.Room => ("View Room", () => OldMenus.Open("room", news.Target)),
        OldClubsLink.Invention => ("View Invention", () => OldMenus.Open("creations", "invention:" + news.Target)),
        OldClubsLink.Event => ("View Event", () => OldMenus.Open("events", news.Target)),
        OldClubsLink.Club => ("View Club", () => { if (long.TryParse(news.Target, out var id)) OpenClub(id); }),
        OldClubsLink.Player => ("View Player", () => OldMenus.Open("profile", news.Target)),
        OldClubsLink.Code => ("Use Code", () => OldMenus.Open("codes", news.Target)),
        OldClubsLink.Photo => (news.Cheered ? "Already Cheered" : "Cheer Photo", () => Do("", done => _data.CheerPhoto(news.Target, done), "Cheered the photo.")),
        _ => ("", () => { }),
    };

    /// <summary>A text as lines of about this many letters.</summary>
    private static List<string> Wrap(string text, int most)
    {
        var lines = new List<string>();
        foreach (var part in text.Replace("\r", "").Split('\n'))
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

    // ── Writing one: what it leads to, which one, and the words ──

    private void ChooseLink(Box page, OldClub club)
    {
        Title("Choose Announcement Type");
        var all = new (OldClubsLink Link, string Name, string Detail)[]
        {
            (OldClubsLink.Room, "View Room", "Shows a room"), (OldClubsLink.Event, "View Event", "Shows an event"),
            (OldClubsLink.Club, "View Club", "Shows another club"), (OldClubsLink.Invention, "View Invention", "Shows an invention"),
            (OldClubsLink.Player, "View Player", "Shows someone's profile"), (OldClubsLink.Code, "Use Code", "Gives members a code"),
            (OldClubsLink.Photo, "Cheer Photo", "Asks for cheers"), (OldClubsLink.None, "Custom", "Just your message"),
        };
        var grid = page.Inset(0, 0).Top(Math.Min(page.H, 4 * 130 + 3 * Gap));
        for (var i = 0; i < all.Length; i++)
        {
            var one = all[i];
            B.Key("type " + one.Link, grid.Cell(i, 2, 4), one.Name, () =>
            {
                BeginWrite(new(0, "", "", null, "", 0, "") { Link = one.Link });
                In(club, one.Link == OldClubsLink.None ? "write" : "target");
            }, OldPaint.Go, size: 36, detail: one.Detail);
        }
    }

    private void BeginWrite(OldClubsNews news)
    {
        (_draft, _choosingAnother) = (news, false);
        Fill("title", news.Title);
        Fill("message", Tidy(news.Body));
        Fill("things", "");
        _typed.Remove("things");
        Fill("code", news.Link == OldClubsLink.Code ? news.Target : "");
    }

    private void ChooseTarget(Box page, OldClub club)
    {
        if (_draft is not { } draft) { Title("Announcement"); Middle(page, "Pick a type of announcement first."); return; }
        if (draft.Link == OldClubsLink.Code)
        {
            Title("Enter Code");
            var at = page.Inset(150, 0);
            B.Word("says", at.Top(150), "Enter a valid code here to add it to your announcement. Nobody checks it for you, so look twice.", 34, OldWatchUi.Align.Middle, wrap: true, shrink: 26);
            var code = Clean(Write("code", at.Below(150, 10).Top(72), "Code"));
            B.Key("use", (at with { Y = at.Y + 270 }).Top(100).Inset(250, 0), "Next", () => Chosen(code, code), OldPaint.Main, usable: code.Length > 0);
            return;
        }
        var what = What(draft.Link);
        Title("Select " + what);
        var words = Look("things", page.Top(ToolHeight), "Search…");
        Things(page.Below(ToolHeight, 22), _data.Things(draft.Link, words), words.Length > 0 ? "No results found." : $"There is no {what.ToLowerInvariant()} here to pick. Search for one by name.", thing => Chosen(thing.Id, thing.Name, thing.Picture));

        void Chosen(string id, string name, string? picture = null)
        {
            _draft = draft with { Target = id, TargetName = name, Picture = draft.Picture ?? picture };
            if (_choosingAnother) Back();
            else Swap($"club:{club.Id}:write");
        }
    }

    private static string What(OldClubsLink link) => link.ToString();

    /// <summary>Cards to pick one from.</summary>
    private void Things(Box at, OldClubsList<OldClubsThing>? list, string empty, Action<OldClubsThing> pick)
    {
        var grid = at.Above(ToolHeight, 20);
        if (!Ready(grid, list, empty, "Loading…")) return;
        var first = Pages("things", at.Foot(ToolHeight), list!.Items.Count, 8, list.HasMore, list.More) * 8;
        for (var i = 0; i < 8 && first + i < list.Items.Count; i++)
        {
            var thing = list.Items[first + i];
            RoomCard("thing " + i, grid.Cell(i, 4, 2, 24), thing.Picture, thing.Name, thing.Detail, () => pick(thing));
        }
    }

    private void WriteNews(Box page, OldClub club)
    {
        if (_draft is not { } draft) { Title("Announcement"); Middle(page, "Pick a type of announcement first."); return; }
        var isNew = draft.Id == 0;
        Title(isNew ? "Create Announcement" : "Edit Announcement");
        const float left = 330;
        var picture = page.Top(left * 9 / 16).Left(left);
        B.Tile("photo", picture, draft.Picture, "Choose Photo", ChoosePhoto);
        var under = (page.Left(left) with { Y = picture.Bottom + 18 }).Top(ToolHeight);
        B.Key("change photo", under.Part(0, 2, 20), "Change", ChoosePhoto, size: 28);
        B.Key("clear photo", under.Part(1, 2, 20), "Clear", () => Confirm("Are you sure you want to clear this photo?", "Clear", () => _draft = _draft! with { Picture = null }), size: 28, usable: draft.Picture is not null);
        if (draft.Link != OldClubsLink.None)
        {
            var link = under with { Y = under.Bottom + 22 };
            B.Word("leads", link.Top(36), $"{What(draft.Link)}:", 26, color: OldPaint.Heading);
            B.Word("leads to", link.Below(36, 0) with { H = 40 }, draft.TargetName, 28, shrink: 20);
            B.Key("other", link.Below(36, 0) with { Y = link.Y + 86, H = ToolHeight }, draft.Link == OldClubsLink.Code ? "Change Code" : $"Change {What(draft.Link)}", () => { _choosingAnother = true; In(club, "target"); }, OldPaint.Go, size: 26);
        }

        var right = page.RightOf(left, 36);
        var title = Labeled(right.Top(120), "title", "Title", "What it's about", TitleMost);
        var body = Labeled(right.Below(120, 16).Above(90, 22), "message", "Message", "What you want to say", BodyMost, true);

        var problem = title.Length == 0 ? "Title cannot be empty." : title.Length < TitleLeast ? "Title is too short." : body.Length == 0 ? "Message cannot be empty." : "";
        _note = problem;
        var foot = page.Foot(90);
        B.Key("cancel", foot.Part(0, 3), "Cancel", Back, OldPaint.Go);
        B.Key("publish", foot.Part(2, 3), isNew ? "Publish" : "Save", () => Do(isNew ? "Creating…" : "Updating…",
            done => _data.Publish(club.Id, draft with { Title = title, Body = body }, done), isNew ? "Announcement created!" : "Announcement updated!", () =>
            {
                _draft = null;
                if (isNew) Published(club);
                else Back();
            }), OldPaint.Main, usable: problem.Length == 0 && !_busy);

        void ChoosePhoto() => In(club, "photo:" + ForNews);
    }

    /// <summary>The place of an announcement's photo; the club's own have 0 to 3.</summary>
    private const string ForNews = "4";

    /// <summary>One of the player's own photos, for the club or an announcement.</summary>
    private void PickPhoto(Box page, OldClub club, int place)
    {
        Title("Choose Photo");
        Things(page, _data.Photos(), "You haven't taken any photos yet. Take one with the share camera, then choose it here.", photo =>
        {
            if (photo.Picture is not { } picture) return;
            if ($"{place}" != ForNews) { Save(done => _data.ChangePicture(club.Id, place, picture, done), Back); return; }
            if (_draft is { } draft) _draft = draft with { Picture = picture };
            Back();
        });
    }

    /// <summary>Back to the list, past the views the announcement was made in.</summary>
    private void Published(OldClub club)
    {
        var list = $"club:{club.Id}:announcements";
        for (var i = 0; i < 4 && View != list; i++) Back();
        if (View != list) Swap(list);
    }

    /// <summary>A field with its name and how much is in it.</summary>
    /// <param name="lines">It may have several; the field is as high as there's room.</param>
    private string Labeled(Box at, string id, string name, string hint, int most, bool lines = false)
    {
        var text = Tidy(Write(id, at.Below(48, 0), hint, most, lines));
        B.Word(id + " name", at.Top(40).LeftOf(220), name, 30, shrink: 22);
        B.Word(id + " count", at.Top(40).End(200), $"{text.Length}/{most}", 26, OldWatchUi.Align.Right, color: text.Length >= most ? OldPaint.Heading : OldPaint.White);
        return text;
    }

    // ── Events ──

    private void Events(Box page, OldClub club)
    {
        var body = ClubTabs(page, club);
        var tools = body.Top(ToolHeight);
        var may = May(club, OldClubsMay.CreateEvents);
        var words = Look("events", may ? tools.LeftOf(280) : tools, "Search…");
        if (may) B.Key("new event", tools.End(280), "New Event", () => OldMenus.Open("events", "new:club:" + club.Id), OldPaint.Main, size: 30);
        Rows(body.Below(ToolHeight, 24), _data.Events(club.Id, words), words.Length > 0 ? "No results found." : may ? "Nothing is planned. Set something up with New Event." : "Nothing is planned.", "Loading events…",
            (row, one, id) =>
            {
                Lines(row, id, one.Picture, one.Name, $"{one.When}, by {one.By}", false, one.MayRemove ? 370 : 170);
                var keys = row.End(one.MayRemove ? 350 : 150).Inset(0, 15);
                B.Key(id + " view", keys.End(150), "View", () => OldMenus.Open("events", one.Id), OldPaint.Go, size: 30);
                if (one.MayRemove) B.Key(id + " remove", keys.Left(172), "Remove", () => Confirm($"Remove event?\n\"{one.Name}\" from this club?", "Remove",
                    () => Do("Removing…", done => _data.RemoveEvent(club.Id, one.Id, done), "Event removed")), size: 30, usable: !_busy);
            });
    }

    /// <summary>A text with the one kind of line break the game knows.</summary>
    private static string Tidy(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\v', '\n').Trim();
}
