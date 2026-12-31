// "Messages" as it was on the old watch: announcements, the way to the chats,
// and the notifications, with arrows on the right. New since then: kinds,
// orders, what to do right on each one, and picking several.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

/// <summary>Opened with nothing, or a kind: announcements, activities, clubs,
/// events, friends.</summary>
internal sealed class OldNotificationsMenu : OldPeopleLook
{
    private const float ItemGap = 20, Arrow = 120, Side100 = 100;
    private const int PerPage = 4;
    private static readonly (string View, string Name, OldNotificationsGroup Group)[] Kinds =
    {
        ("activities", "Activities", OldNotificationsGroup.Activities), ("clubs", "Club Invites", OldNotificationsGroup.ClubInvites),
        ("events", "Event Invites", OldNotificationsGroup.EventInvites), ("friends", "Friends", OldNotificationsGroup.Friends),
    };

    private readonly IOldNotificationsData _data;
    private readonly HashSet<string> _picked = new();
    private readonly Dictionary<string, int> _at = new();
    private bool _picking, _busy;
    private string _kind = "activities";

    public OldNotificationsMenu(IOldNotificationsData data) => _data = data;

    protected override string Start(string arg)
    {
        ForgetPages();
        _at.Clear();
        StopPicking();
        _busy = false;
        return arg == "announcements" || Kinds.Any(kind => kind.View == arg && Allowed(kind.Group)) ? arg : _data.Junior ? "friends" : "activities";
    }

    protected override void Closed() => _data.Close();

    /// <summary>Accounts under 13 have no clubs and no events.</summary>
    private bool Allowed(OldNotificationsGroup group) => !_data.Junior || group is OldNotificationsGroup.Activities or OldNotificationsGroup.Friends;

    protected override void Draw(Box all)
    {
        if (View.StartsWith("one ", StringComparison.Ordinal)) { One(all, View[4..]); return; }
        if (View == "sort") { Pick(all, "Sort by", _data.Sorts(GroupOf(_kind)), _data.Sort, i => _data.Sort = i); return; }

        _kind = View;
        var news = View == "announcements";
        Title(news ? "Announcements" : "Notifications");
        TopRow(all.Top(80));
        var group = GroupOf(View);
        var body = all.Below(80, 22);
        var items = _data.Problem(group) is null ? _data.List(group) : null;
        if (!news)
        {
            KindRow(body.Top(TabTall), items);
            body = body.Below(TabTall, 24);
        }
        if (_data.Problem(group) is { } problem) Failed(body, problem, () => _data.Refresh(group));
        else if (items is null) Middle(body, Loading);
        else if (items.Count == 0) Middle(body, news ? "No announcements" : "Nada! No new notifications today.\nMaybe check back later!");
        else List(body, items);
    }

    private static OldNotificationsGroup GroupOf(string view) =>
        view == "announcements" ? OldNotificationsGroup.Official : Kinds.First(kind => kind.View == view).Group;

    /// <summary>The row of the old page, each button where it was.</summary>
    private void TopRow(Box row)
    {
        var news = View == "announcements";
        var official = _data.Unread(OldNotificationsGroup.Official);
        void Show(string view) { StopPicking(); Go(view); }
        B.Key("announcements", row.Left(official > 0 ? 160 : 100), official > 0 ? (official > 99 ? "99+" : official.ToString()) : "", () => Show("announcements"),
            news ? OldPaint.Main : OldPaint.Go, icon: OldPeopleIcons.News);
        const float ends = 412;
        var rest = row.RightOf(official > 0 ? 160 : 100, 40).LeftOf(ends, 40);
        var unread = Kinds.Where(kind => Allowed(kind.Group)).Sum(kind => _data.Unread(kind.Group));
        if (!_data.Junior) B.Key("messages", rest.Part(0, 2, 40), Counted("Messages", _data.UnreadChats), () => OldMenus.Open("chat", ""), OldPaint.Go);
        B.Key("notifications", _data.Junior ? rest : rest.Part(1, 2, 40), Counted("Notifications", unread), () => Show(_data.Junior ? "friends" : "activities"), news ? OldPaint.Go : OldPaint.Main);

        var end = row.End(ends);
        B.Key("refresh", end.Left(90), "", () => _data.Refresh(GroupOf(View)), OldPaint.Tool, icon: OldIcons.Refresh);
        B.Key("clear all", end.RightOf(90).LeftOf(90), "Clear All", ClearAll, OldPaint.Tool, 32);
        B.Key("settings", end.End(90), "", () => OldMenus.Open("settings", "notifications"), OldPaint.Go, icon: OldIcons.Gear);
    }

    private void ClearAll()
    {
        var count = _data.Clearable;
        if (count == 0) { Say("No notifications to delete"); return; }
        Confirm($"Do you want to delete {Some(count, "notification", "notifications")}?", "Delete all",
            () => _data.ClearAll(problem => Say(problem ?? "Deleted all notifications")), danger: true);
    }

    /// <summary>The kinds; or, while several are being picked, what to do with them.</summary>
    private void KindRow(Box row, IReadOnlyList<OldNotification>? items)
    {
        if (_picking && items is { Count: > 0 }) { Picked(row, items); return; }
        const float sort = 100, select = 130;
        var kinds = Kinds.Where(kind => Allowed(kind.Group)).ToArray();
        var names = row.LeftOf(sort + select + 2 * OldBoard.Gap, 0);
        for (var i = 0; i < kinds.Length; i++)
        {
            var kind = kinds[i];
            B.Key("kind " + kind.View, names.Part(i, kinds.Length), Counted(kind.Name, _data.Unread(kind.Group)), () => { StopPicking(); Go(kind.View); },
                kind.View == View ? OldPaint.Main : OldPaint.Go, 28);
        }
        B.Key("sort", row.End(sort + select + OldBoard.Gap).Left(sort), "Sort", () => Enter("sort"), OldPaint.Go, 28);
        B.Key("select", row.End(select), "Select", () => _picking = true, OldPaint.Tool, 28, usable: items is { Count: > 0 });
    }

    private void Picked(Box row, IReadOnlyList<OldNotification> items)
    {
        _picked.IntersectWith(items.Select(item => item.Id));
        var chosen = items.Where(item => _picked.Contains(item.Id)).ToArray();
        var all = chosen.Length == items.Count;
        B.Key("done", row.Part(0, 5), "Cancel", StopPicking, OldPaint.Go, 28);
        B.Key("all", row.Part(1, 5), all ? "Select None" : "Select All", () =>
        {
            _picked.Clear();
            if (!all) _picked.UnionWith(items.Select(item => item.Id));
        }, OldPaint.Tool, 28);
        // Together they can only do what all of them can.
        string Shared(Func<OldNotification, string> name) => chosen.Length > 0 && name(chosen[0]).Length > 0 && chosen.All(item => name(item) == name(chosen[0])) ? name(chosen[0]) : "";
        var (act, second) = (Shared(item => item.Act), Shared(item => item.Second));
        var ids = chosen.Select(item => item.Id).ToArray();
        if (act.Length > 0) B.Key("act all", row.Part(2, 5), $"{act.TrimEnd('!')} ({ids.Length})", () => Do(ids, false, act), OldPaint.Main, 28, usable: !_busy);
        if (second.Length > 0) B.Key("second all", row.Part(3, 5), $"{second.TrimEnd('!')} ({ids.Length})", () => Do(ids, true, second), OldPaint.Tool, 28, usable: !_busy);
        var gone = chosen.Where(item => !item.Stays).Select(item => item.Id).ToArray();
        B.Key("dismiss all", row.Part(4, 5), gone.Length == 0 ? "Dismiss" : $"Dismiss ({gone.Length})", () => Dismiss(gone), OldPaint.Tool, 28, usable: gone.Length > 0 && !_busy);
    }

    private void StopPicking()
    {
        _picking = false;
        _picked.Clear();
    }

    // ── The list, with its arrows on the right ──

    private void List(Box body, IReadOnlyList<OldNotification> items)
    {
        var pages = (items.Count + PerPage - 1) / PerPage;
        var page = Math.Clamp(_at.GetValueOrDefault(View), 0, pages - 1);
        var list = body;
        if (pages > 1)
        {
            var view = View;
            var side = body.End(Side100);
            list = body.LeftOf(Side100, 32);
            if (page > 0) B.Key("before", side.Top(Arrow), "", () => _at[view] = page - 1, OldPaint.Go, icon: OldIcons.Up);
            if (page < pages - 1) B.Key("after", side.Foot(Arrow), "", () => _at[view] = page + 1, OldPaint.Go, icon: OldIcons.Down);
            var middle = side.Y + side.H / 2;
            B.Word("page", new(side.X, middle - 60, Side100, 50), (page + 1).ToString(), 40, OldWatchUi.Align.Middle);
            B.Panel("page line", new(side.X + 10, middle - 3, Side100 - 20, 6), OldPaint.White, 1);
            B.Word("pages", new(side.X, middle + 10, Side100, 50), pages.ToString(), 40, OldWatchUi.Align.Middle);
        }
        for (var i = 0; i < PerPage && page * PerPage + i < items.Count; i++) Item("item " + i, list.Row(i, PerPage, ItemGap), items[page * PerPage + i]);
    }

    private void Item(string id, Box at, OldNotification item)
    {
        if (item.Unread) B.Panel(id + " unread", at.Left(10), OldPaint.Main, 1);
        var plate = at.RightOf(10, 0);
        B.Panel(id, plate);
        var inside = plate.Inset(14, 6);
        // Without a picture the place would be an empty plate.
        if (item.Picture is not null) B.Tile(id + " picture", inside.Left(inside.H), item.Picture, "", () => Enter("one " + item.Id));
        else B.Key(id + " no picture", inside.Left(inside.H), "", () => Enter("one " + item.Id), OldPaint.Go, icon: View == "announcements" ? OldPeopleIcons.News : OldIcons.Bell);
        var row = inside.RightOf(inside.H, 20);
        var end = row.Right;
        Box Key(float wide)
        {
            var place = new Box(end - wide, at.Y + (at.H - 66) / 2, wide, 66);
            end = place.X - 22;
            return place;
        }
        if (_picking)
        {
            var on = _picked.Contains(item.Id);
            B.Key(id + " pick", Key(84), "", () => { if (!_picked.Remove(item.Id)) _picked.Add(item.Id); }, on ? OldPaint.Main : OldPaint.Tool, icon: on ? OldIcons.Check : OldPeopleIcons.Unticked);
        }
        else
        {
            if (!item.Stays) B.Key(id + " dismiss", Key(66), "", () => Dismiss(new[] { item.Id }), OldPaint.Tool, icon: OldIcons.Close, usable: !_busy);
            if (item.Second.Length > 0) B.Key(id + " second", Key(144), item.Second, () => Do(new[] { item.Id }, true, item.Second), OldPaint.Tool, 28, usable: !_busy);
            if (item.Act.Length > 0) ActKey(id + " act", Key(172), item, 28);
        }
        var words = row with { W = end - row.X };
        // Many have a whole sentence for a title, and nothing below it.
        var alone = item.Body.Length == 0;
        B.Word(id + " title", words.Top(alone ? words.H - 26 : 36), item.Title, 28, OldWatchUi.Align.TopLeft, wrap: alone, shrink: 22);
        B.Word(id + " body", new(words.X, words.Y + 36, words.W, words.H - 36 - 26), item.Body, 24, wrap: true, shrink: 20);
        B.Word(id + " when", words.Foot(26), item.At.ToString("g"), 21, color: OldPaint.Heading);
    }

    /// <summary>The first action; one that can't be done now tells why below its name.</summary>
    private void ActKey(string id, Box at, OldNotification item, float size) =>
        B.Key(id, at, item.Act, () =>
        {
            if (item.CantAct.Length > 0) Say(item.CantAct);
            else Do(new[] { item.Id }, false, item.Act);
        }, item.CantAct.Length > 0 ? NotNow : OldPaint.Main, size, item.CantAct, usable: !_busy);

    // ── One of them, as the old dialog showed it ──

    private void One(Box all, string id)
    {
        var item = (_data.List(GroupOf(_kind)) ?? Array.Empty<OldNotification>()).FirstOrDefault(item => item.Id == id);
        if (item is null) { Title("Notification"); Middle(all, "This notification is gone."); return; }
        var news = _kind == "announcements";
        Title(news ? "Announcement" : "Notification");
        var foot = all.Foot(84);
        var body = all.Above(84, 26);
        B.Panel("one plate", body);
        body = body.Inset(30, 26);

        void Follow() => _data.Follow(item.Id);
        var words = body;
        if ((item.Banner ?? item.Picture) is { } picture)
        {
            var side = item.Banner is not null ? new Box(body.X, body.Y, 480, 270) : new Box(body.X, body.Y, 220, 220);
            if (item.Leads.Length > 0) B.Tile("one picture", side, picture, item.Leads, Follow);
            else B.Picture("one picture still", side, picture);
            if (item.Leads.Length > 0) B.Key("one leads", new(side.X, side.Bottom + 26, side.W, 66), item.Leads, Follow, OldPaint.Go, 28);
            words = body.RightOf(side.W, 34);
        }
        else if (item.Leads.Length > 0)
        {
            // No picture, no empty place for one: the words get the whole width.
            B.Key("one leads", body.Foot(66).Left(480), item.Leads, Follow, OldPaint.Go, 28);
            words = body.Above(66, 20);
        }
        B.Word("one title", words.Top(50), item.Title, 40, shrink: 24);
        B.Word("one when", new(words.X, words.Y + 54, words.W, 34), item.At.ToString("f"), 26, shrink: 20, color: OldPaint.Heading);
        var text = words with { Y = words.Y + 108, H = words.H - 108 };
        var lines = Lines(item.Body, (int)(text.W / 17.5f));
        const float line = 37;
        var fit = Math.Max(1, (int)(text.H / line));
        if (lines.Count > fit) fit = Math.Max(1, (int)((text.H - Foot - 14) / line));
        var turns = lines.Count > fit;
        var page = turns ? Turn("text", text.Foot(Foot), lines.Count, fit) : 0;
        B.Word("one text", text.Top(fit * line), turns ? string.Join("\n", lines.Skip(page * fit).Take(fit)) : item.Body.Trim(), 30, OldWatchUi.Align.TopLeft, wrap: true, shrink: 24);

        if (!item.Stays) B.Key("one dismiss", foot.Part(0, 3), "Dismiss", () => { Dismiss(new[] { id }); Back(); }, OldPaint.Tool, 32, usable: !_busy);
        if (item.Second.Length > 0) B.Key("one second", foot.Part(1, 3), item.Second, () => { Do(new[] { id }, true, item.Second); Back(); }, OldPaint.Tool, 32, usable: !_busy);
        if (item.Act.Length > 0) ActKey("one act", foot.Part(2, 3), item, 32);
    }

    private static List<string> Lines(string text, int letters)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Trim().Replace("\r", "").Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' '))
            {
                var rest = word;
                if (line.Length > 0 && line.Length + 1 + rest.Length > letters) { lines.Add(line); line = ""; }
                for (; rest.Length > letters; rest = rest[letters..]) lines.Add(rest[..letters]);
                line = line.Length > 0 ? line + " " + rest : rest;
            }
            lines.Add(line);
        }
        return lines;
    }

    // ── What pressing does ──

    private void Do(IReadOnlyCollection<string> ids, bool second, string name)
    {
        if (ids.Count == 0) return;
        _busy = true;
        _data.Act(ids, second, problem =>
        {
            _busy = false;
            if (problem is null) StopPicking();
            Say(problem ?? $"{name.TrimEnd('!')}: done");
        });
    }

    private void Dismiss(IReadOnlyCollection<string> ids)
    {
        if (ids.Count == 0) return;
        _busy = true;
        _data.Dismiss(ids, problem =>
        {
            _busy = false;
            if (problem is null) StopPicking();
            Say(problem ?? (ids.Count == 1 ? "Dismissed" : $"Dismissed {ids.Count} notifications"));
        });
    }
}
