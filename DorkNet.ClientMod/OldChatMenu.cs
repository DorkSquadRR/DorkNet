// The chat pages of the old watch: "Messages", with a row for each chat, and
// the chat itself with its messages from the bottom up. Places and sizes are
// those of the pages the game had until 2022.
//
// New since then: searching, club chats, favorites, unread counts, and one
// button next to the field for all that can be shared.
//
// Argument: a chat's id, "with:<account id>", "club:<club id>", or nothing
// for the list.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldChatMenu : OldMenu
{
    private const float Top = 80, Space = 18, ColumnWidth = 100, ColumnGap = 60;
    private const int RowsShown = 4, MostUnread = 25, MostLetters = 400;

    private readonly IOldChatData _data;
    private readonly Dictionary<string, int> _turned = new();
    private string _problem = "";
    private bool _finding;
    private long _showing;

    public OldChatMenu(IOldChatData data) => _data = data;

    protected override string Start(string arg)
    {
        (_problem, _finding, _end, _readTo) = ("", false, 0, 0);
        _turned.Clear();
        _chosen.Clear();
        var parts = arg.Split(':');
        if (parts.Length == 1 && long.TryParse(arg, out var chat) && chat > 0) return "chat:" + chat;
        if (parts.Length != 2 || parts[0] is not ("with" or "club") || !long.TryParse(parts[1], out var id)) return "list";
        Open(parts[0] == "club", id);
        return $"opening:{parts[0]}:{id}";
    }

    private void Open(bool club, long id)
    {
        _problem = "";
        var view = $"opening:{(club ? "club" : "with")}:{id}";
        _data.Find(club, id, (chat, problem) =>
        {
            if (View == view) (_opened, _problem) = ((view, chat), problem ?? "");
        });
    }

    private (string View, long Chat) _opened;

    protected override void Closed()
    {
        Show(0);
        if (_data.Dictating == true) _data.Dictate(false);
        _data.Close();
    }

    private void Show(long chat)
    {
        if (chat == _showing) return;
        _data.Showing(_showing = chat);
        (_end, _readTo) = (0, 0);
    }

    protected override void Draw(Box all)
    {
        _once.Drawn();
        var parts = View.Split(':');
        var chat = parts.Length > 1 && long.TryParse(parts[1], out var id) ? id : 0;
        Show(chat);
        switch (parts[0])
        {
            case "opening": Opening(all, parts); break;
            case "chat": Chat(all, chat); break;
            case "rename": Rename(all, chat); break;
            case "members": Members(all, chat); break;
            case "links": Links(all, chat, long.Parse(parts[2])); break;
            case "photo": Photo(all, chat, long.Parse(parts[2])); break;
            case "new": Pick(all, 0); break;
            case "invite": Pick(all, chat); break;
            case "add": AddToChat(all, chat); break;
            case "share": Share(all, chat, Enum.Parse<OldChatShare>(parts[2]), int.Parse(parts[3])); break;
            default: List(all, View == "clubs"); break;
        }
    }

    private void Opening(Box all, string[] parts)
    {
        Title("Chat");
        if (_opened.View == View && _opened.Chat != 0 && _problem.Length == 0)
        {
            Swap("chat:" + _opened.Chat);
            _opened = default;
        }
        if (_problem.Length > 0) Failed(all, _problem, () => Open(parts[1] == "club", long.Parse(parts[2])));
        else Middle(all, "Opening the chat…");
    }

    private void Failed(Box all, string problem, Action again)
    {
        Middle(all.Top(all.H * 0.6f), problem);
        B.Key("again", new(all.X + 440, all.Y + all.H * 0.62f, 320, 80), "Try again", again, icon: OldIcons.Refresh);
    }

    // ── The list ──

    private void List(Box all, bool clubs)
    {
        Title("Messages");
        Header(all.Top(Top), clubs);
        var body = all.Below(Top, Space);
        var words = "";
        if (_finding)
        {
            words = B.Field("find", body.Top(ToolHeight).LeftOf(ColumnWidth, ColumnGap), "Search chats").Trim();
            B.Key("find close", body.Top(ToolHeight).End(ColumnWidth), "", () => { _finding = false; B.SetField("find", ""); }, icon: OldIcons.Close);
            body = body.Below(ToolHeight, Space);
        }

        if (_data.Threads(clubs) is not { } threads)
        {
            if (_data.ListProblem is { } problem) Failed(body, problem, _data.RetryList);
            else Middle(body, "Loading your chats…");
            return;
        }
        var found = words.Length == 0 ? threads : threads.Where(t => t.Name.Contains(words, StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count == 0)
        {
            Middle(body, threads.Count > 0 ? "Nada! Looks like nothing matches what you're looking for. Try some other keywords."
                : clubs ? "No club chats yet. Clubs you join show up here."
                : _data.CanStartChats ? "No chat messages\nPress New Chat to write to your friends." : "No chat messages");
            return;
        }
        var first = Column(words, body.End(ColumnWidth), found.Count, RowsShown) * RowsShown;
        var rows = body.LeftOf(ColumnWidth, ColumnGap);
        rows = rows.Top(Math.Min(rows.H, RowsShown * 150 + (RowsShown - 1) * 20));
        for (var i = 0; i < RowsShown && first + i < found.Count; i++) ThreadRow("row " + i, rows.Row(i, RowsShown, 20), found[first + i]);
    }

    /// <summary>Keeps a second press from doing something twice. It stays shut
    /// until the page was drawn again: before that, the old key is still there.</summary>
    private sealed class Once
    {
        private bool _over;
        public bool Busy { get; private set; }
        public bool Begin()
        {
            if (Busy) return false;
            (Busy, _over) = (true, false);
            return true;
        }
        public void End() => _over = true;
        public void Drawn()
        {
            if (_over) (Busy, _over) = (false, false);
        }
    }

    private readonly Once _once = new();

    /// <summary>Does something that can't be done again until it's over.</summary>
    private void Do(Action<Action<string?>> what, Action<string?> done)
    {
        if (!_once.Begin()) return;
        what(problem =>
        {
            _once.End();
            done(problem);
        });
    }

    /// <summary>As it was: the three kinds of messages, then what can be done
    /// here. Club chats get their own button once there are any.</summary>
    private void Header(Box row, bool clubs)
    {
        const float find = 90, start = 190, gap = 28;
        var tabs = row.LeftOf(find + gap + start, gap);
        if (!_data.CanStartChats) tabs = row.LeftOf(find, gap);
        if (_data.HasClubChats || clubs)
        {
            B.Key("announcements", tabs.Left(100), "", () => OldMenus.Open("notifications", "announcements"), OldPaint.Go, icon: OldChatIcons.Announce);
            tabs = tabs.RightOf(100, gap);
            B.Key("messages", tabs.Part(0, 3, gap), "Messages", () => Go("list"), clubs ? OldPaint.Go : OldPaint.Main, 32);
            B.Key("clubs", tabs.Part(1, 3, gap), "Club Chat", () => Go("clubs"), clubs ? OldPaint.Main : OldPaint.Go, 32);
            B.Key("notifications", tabs.Part(2, 3, gap), "Notifications", () => OldMenus.Open("notifications", ""), OldPaint.Go, 32);
        }
        else
        {
            B.Key("announcements", tabs.Part(0, 3, gap), "", () => OldMenus.Open("notifications", "announcements"), OldPaint.Go, icon: OldChatIcons.Announce);
            B.Key("messages", tabs.Part(1, 3, gap), "Messages", () => Go("list"), OldPaint.Main, 32);
            B.Key("notifications", tabs.Part(2, 3, gap), "Notifications", () => OldMenus.Open("notifications", ""), OldPaint.Go, 32);
        }
        if (_data.CanStartChats) B.Key("new", row.LeftOf(find, gap).End(start), "New Chat", () => { _chosen.Clear(); Enter("new"); }, size: 32);
        B.Key("search", row.End(find), "", () => { if (_finding) B.SetField("find", ""); _finding = !_finding; }, _finding ? OldPaint.Main : OldPaint.Tool, icon: OldIcons.Search);
    }

    private void ThreadRow(string id, Box at, OldChatThread thread)
    {
        var fresh = thread.Unread > 0;
        var side = at.H - 10;
        var text = new Box(at.X + side + 35, at.Y + 5, at.W - side - 35 - 190, at.H - 15);
        var (name, below) = (text.Top(text.H * 0.36f), text.Below(text.H * 0.36f, 4));
        if (fresh) B.Panel(id + " count plate", name.End(130) with { Y = name.Y + 4, H = name.H - 4 }, OldPaint.Main, 1);
        B.Panel(id, at);
        Faces(id, new(at.X + 5, at.Y + 5, side, side), thread);
        B.Word(id + " name", fresh ? name.LeftOf(130, 20) : name, thread.Name, 36, shrink: 24, color: fresh ? OldPaint.Heading : OldPaint.White);
        if (fresh) B.Word(id + " count", name.End(130) with { Y = name.Y + 4, H = name.H - 4 }, thread.Unread > MostUnread ? $"{MostUnread}+ new" : thread.Unread + " new", 26, OldWatchUi.Align.Middle, shrink: 20);
        B.Word(id + " preview", below.LeftOf(150, 30), OldChatText.Fit(thread.Preview, 27, below.W - 180, 2), 27, OldWatchUi.Align.TopLeft, wrap: true, shrink: 24);
        B.Word(id + " time", below.End(150), thread.Time.Replace(", ", ",\n"), 25, OldWatchUi.Align.Top, wrap: true, shrink: 20);
        B.Key(id + " open", new(at.Right - 155, at.Y + (at.H - 100) / 2, 130, 100), "Open", () => Enter("chat:" + thread.Id), OldPaint.Go);
    }

    /// <summary>The other player to press, or up to four small pictures.</summary>
    private void Faces(string id, Box at, OldChatThread thread)
    {
        var known = thread.Pictures.Where(p => p is not null).ToList();
        if (thread.Person != 0) B.Tile(id + " face", at, known.FirstOrDefault(), thread.Name, () => OldMenus.Open("profile", thread.Person.ToString()));
        else if (known.Count < 2) B.Picture(id + " face 0", at, known.FirstOrDefault());
        else
            for (var i = 0; i < Math.Min(4, known.Count); i++)
                B.Picture(id + " face " + i, known.Count == 2 ? at.Inset(0, at.H / 4).Part(i, 2, 6)
                    : known.Count == 3 && i == 2 ? at.Inset((at.W + 6) / 4, 0).Row(1, 2, 6) : at.Cell(i, 2, 2, 6), known[i]);
    }

    /// <summary>The old page's arrows, one above the other at the right.</summary>
    private int Column(string id, Box at, int count, int perPage)
    {
        var (key, pages) = (View + id, Math.Max(1, (count + perPage - 1) / perPage));
        var page = Math.Clamp(_turned.GetValueOrDefault(key), 0, pages - 1);
        if (pages == 1) return 0;
        B.Key("page up", at.Top(100), "", () => _turned[key] = page - 1, icon: OldIcons.Up, usable: page > 0);
        B.Word("page", at.Inset(0, 110), $"{page + 1} of {pages}", 30, OldWatchUi.Align.Middle, shrink: 22);
        B.Key("page down", at.Foot(100), "", () => _turned[key] = page + 1, icon: OldIcons.Down, usable: page < pages - 1);
        return page;
    }

    private static void Follow(OldChatCard card) =>
        OldMenus.Open(card.Kind switch { OldChatLink.Player => "profile", OldChatLink.Room => "room", OldChatLink.Club => "clubs", _ => "events" }, card.Id);
}
