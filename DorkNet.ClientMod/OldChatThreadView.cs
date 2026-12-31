// A chat: its name and what can be done with it, the messages from the bottom
// up, and the line to write on. All where the old page had it.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldChatMenu
{
    private const float ToolWidth = 116, ToolGap = 20, WriteHeight = 76;
    private const float Face = 108, PlateEdge = 20, NameHeight = 34, Letters = 30, Least = 132, Between = 10;
    private const float WidestPlate = 860, NarrowestText = 440, CardHeight = 100, PhotoHeight = 200;

    /// <summary>The last message on show, or 0 to stay with the newest.</summary>
    private long _end;
    private long _readTo;
    private readonly Dictionary<long, Once> _sending = new();
    /// <summary>What didn't get through, and why, until its chat is on show.</summary>
    private readonly Dictionary<long, (string Text, string Problem)> _back = new();

    private void Chat(Box all, long chat)
    {
        Title("Chat");
        if (_data.Thread(chat) is not { } thread)
        {
            if (_data.Problem(chat) is { } wrong) Failed(all, wrong, () => _data.Retry(chat));
            else Middle(all, "Opening the chat…");
            return;
        }
        ThreadHeader(all.Top(Top), thread);
        Write(all.Foot(WriteHeight), thread);

        var body = all.Below(Top, Space).Above(WriteHeight, 24);
        if (_data.Messages(chat) is not { } messages)
        {
            if (_data.Problem(chat) is { } problem) Failed(body, problem, () => _data.Retry(chat));
            else Middle(body, "Loading messages…");
        }
        else if (messages.Count == 0) Middle(body, thread.CantWrite is null ? "No messages\nSay hi! Your message is the first one here." : "No messages");
        else Messages(body, thread, messages);
    }

    // ── What can be done with it ──

    private void ThreadHeader(Box row, OldChatThread thread)
    {
        var chat = thread.Id;
        if (!thread.Club)
        {
            B.Key("rename", row.Left(ToolWidth), "Rename", () => { _wrongName = ""; Enter("rename:" + chat); }, size: 22, icon: OldIcons.Edit, stacked: true);
            row = row.RightOf(ToolWidth, 24);
        }
        if (!thread.Club)
        {
            B.Key("leave", row.End(ToolWidth), "Leave", () => AskToLeave(chat), size: 22, icon: OldChatIcons.Leave, stacked: true);
            row = row.LeftOf(ToolWidth, ToolGap);
        }
        B.Key("snooze", row.End(ToolWidth), thread.Snoozed ? "Alerts off" : "Alerts on",
            () => _data.Snooze(chat, !thread.Snoozed, Told(thread.Snoozed ? "You get alerts from this chat again" : "No more alerts from this chat")),
            thread.Snoozed ? OldPaint.Main : OldPaint.Tool, 22, icon: thread.Snoozed ? OldChatIcons.NoBell : OldIcons.Bell, stacked: true);
        row = row.LeftOf(ToolWidth, ToolGap);
        B.Key("members", row.End(ToolWidth), "Members", () => Enter("members:" + chat), OldPaint.Go, 22, icon: OldIcons.People, stacked: true);
        B.Word("name", row.LeftOf(ToolWidth, 24), thread.Name, 40, shrink: 24);
    }

    private void AskToLeave(long chat) => Confirm("Leave this chat?\nYou will not be able to be invited back to this chat for 24 hours.", "Leave", () => Do(done => _data.Leave(chat, done), problem =>
    {
        if (problem is not null) { Say(problem); return; }
        Say("You left the chat");
        if (View == "chat:" + chat) Go("list");
    }), danger: true);

    /// <summary>Says what went wrong, or else that it's done.</summary>
    private Action<string?> Told(string done) => problem => Say(problem ?? done);

    // ── Messages ──

    /// <summary>How a message is laid out; only its place on the page is
    /// still open.</summary>
    private sealed record Laid(OldChatMessage Message, string Text, float TextHeight, float Width, float Height);

    private void Messages(Box body, OldChatThread thread, IReadOnlyList<OldChatMessage> messages)
    {
        var area = body.LeftOf(ColumnWidth, 30);
        var older = _data.Older(thread.Id);
        var laid = new Dictionary<int, Laid>();
        Laid At(int i) => laid.TryGetValue(i, out var known) ? known : laid[i] = LayOut(messages[i], area.H);

        // The first that still fits above the last one, and the other way round.
        int Up(int last)
        {
            var (first, used) = (last, At(last).Height);
            while (first > 0 && used + Between + At(first - 1).Height <= area.H) used += Between + At(--first).Height;
            return first;
        }
        int Down(int first)
        {
            var (last, used) = (first, At(first).Height);
            while (last < messages.Count - 1 && used + Between + At(last + 1).Height <= area.H) used += Between + At(++last).Height;
            return last;
        }

        var newest = messages.Count - 1;
        var end = newest;
        if (_end != 0)
        {
            for (end = newest; end >= 0 && messages[end].Id != _end; end--) { }
            if (end < 0 || end == newest) (_end, end) = (0, newest);
        }
        void To(int last) => _end = last >= newest ? 0 : messages[last].Id;

        var from = Up(end);
        if (end == newest) MarkRead(thread.Id, messages);
        if (from < 8 && older == OldChatOlder.More) _data.LoadOlder(thread.Id);

        var y = body.Bottom;
        for (var i = end; i >= from; i--)
        {
            y -= At(i).Height;
            Message("m" + (end - i), area with { Y = y, H = At(i).Height }, thread, At(i));
            y -= Between;
        }

        var side = body.End(ColumnWidth).Inset(0, 8);
        if (from > 0)
            B.Key("older", side.Top(100), "Older", () =>
            {
                var last = from - 1;
                // At the very beginning the page fills from the top instead.
                To(Up(last) == 0 && older == OldChatOlder.None ? Math.Max(last, Down(0)) : last);
            }, size: 24, icon: OldIcons.Up, stacked: true);
        else if (older == OldChatOlder.Failed) B.Key("older again", side.Top(100), "Retry", () => _data.LoadOlder(thread.Id), size: 24, icon: OldIcons.Refresh, stacked: true);
        else if (older != OldChatOlder.None) B.Word("older loading", side.Top(100), "Loading…", 24, OldWatchUi.Align.Middle, shrink: 20);

        if (end == newest) return;
        var fresh = messages.Skip(end + 1).Count(m => m.Id > _readTo && !m.Mine);
        B.Key("newest", side with { Y = side.Y + (side.H - 100) / 2, H = 100 }, fresh > 0 ? fresh + " new" : "Newest", () => _end = 0, OldPaint.Go, 24, icon: OldChatIcons.Newest, stacked: true);
        B.Key("newer", side.Foot(100), "Newer", () => To(Down(end + 1)), size: 24, icon: OldIcons.Down, stacked: true);
    }

    private void MarkRead(long chat, IReadOnlyList<OldChatMessage> messages)
    {
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            if (messages[i].Sending) continue;
            if (messages[i].Id > _readTo) _data.Read(chat, _readTo = messages[i].Id);
            return;
        }
    }

    private Laid LayOut(OldChatMessage message, float most)
    {
        if (message.FromGame)
        {
            var line = OldChatText.Wrap(message.Text, 27, 960);
            return new(message, line.Text, line.Lines * 34, 960, line.Lines * 34 + 16);
        }
        const float beside = PlateEdge + Face + 20 + 24;
        var says = message.Deleted ? "Message Deleted" : message.Party?.Text ?? message.Text;
        // A shared room is told by its card; its link in words says nothing more.
        var (text, _, widest) = OldChatText.Wrap(says, Letters, WidestPlate - beside);
        var textHeight = says.Length == 0 ? 0 : B.Tall(text, WidestPlate - beside, Letters) + 2;
        var (inside, extra) = (Math.Max(NarrowestText, widest + 6), 0f);
        if (!message.Deleted)
        {
            if (message.Cards.Count > 0) (inside, extra) = (Math.Max(inside, message.Cards.Count == 1 ? NarrowestText : WidestPlate - beside), CardHeight + 12);
            if (message.Photo is not null) extra += PhotoHeight + 12;
            if (message.Party?.CanJoin == true) extra += 64 + 14;
        }
        if (textHeight == 0) extra += 4;
        var height = Math.Max(Least, 12 + NameHeight + 2 + textHeight + extra + 12);
        // One that is taller than the page gets smaller letters.
        if (height > most) (textHeight, height) = (textHeight - (height - most), most);
        return new(message, text, textHeight, Math.Min(WidestPlate, inside + beside), height);
    }

    private void Message(string id, Box area, OldChatThread thread, Laid laid)
    {
        var message = laid.Message;
        if (message.FromGame)
        {
            B.Word(id + " line", area.Inset((area.W - laid.Width) / 2, 0), laid.Text, 27, OldWatchUi.Align.Middle, wrap: true, shrink: 22);
            return;
        }
        var plate = message.Mine ? area.End(laid.Width) : area.Left(laid.Width);
        B.Panel(id + " plate", plate);
        B.Tile(id + " face", new(plate.X + PlateEdge, plate.Y + 12, Face, Face), message.Picture, message.Name, () => OldMenus.Open("profile", message.Sender.ToString()));

        var at = new Box(plate.X + PlateEdge + Face + 20, plate.Y + 12, plate.W - PlateEdge - Face - 20 - 24, plate.H - 24);
        var when = message.Sending ? "Sending…" : message.Time;
        var timeWidth = OldChatText.Width(when, 24) + 10;
        B.Word(id + " name", at.Top(NameHeight).LeftOf(timeWidth, 10), message.Name, 28, shrink: 20, color: OldPaint.Heading);
        B.Word(id + " time", at.Top(NameHeight).End(timeWidth), when, 24, OldWatchUi.Align.Right, shrink: 20);
        at = at.Below(NameHeight, 2);
        if (laid.TextHeight > 0)
        {
            var only = message.Cards.Count == 0 && message.Photo is null && message.Party?.CanJoin != true;
            B.Word(id + " text", at.Top(only ? Math.Max(laid.TextHeight, at.H) : laid.TextHeight), laid.Text, Letters, OldWatchUi.Align.TopLeft, wrap: true, shrink: 20);
            at = at.Below(laid.TextHeight, 12);
        }
        else at = at.Below(0, 14);

        if (!message.Deleted)
        {
            if (message.Cards.Count > 0)
            {
                Cards(id, at.Top(CardHeight), thread, message);
                at = at.Below(CardHeight, 12);
            }
            if (message.Photo is { } photo) B.Tile(id + " photo", at.Top(PhotoHeight).Left(PhotoHeight * 16 / 9), photo, "Photo", () => Enter($"photo:{thread.Id}:{message.Id}"));
            if (message.Party?.CanJoin == true) B.Key(id + " join", at.Top(64).Left(280), "Join Party", () => Do(done => _data.JoinParty(thread.Id, message.Id, done), Told("Joining the party…")), usable: !_once.Busy);
        }
        if (!message.CanDelete || message.Deleted || message.Sending) return;
        B.Key(id + " delete", new(message.Mine ? plate.X - 28 - 64 : plate.Right + 28, plate.Y + (plate.H - 64) / 2, 64, 64), "",
            () => Confirm("Delete this message?\nOnce deleted, this message cannot be recovered.", "Delete", () => Do(done => _data.Delete(thread.Id, message.Id, done), Told("Message deleted.")), danger: true),
            icon: OldIcons.Trash);
    }

    /// <summary>Two of the things a message names, as before; the others are
    /// one press away.</summary>
    private void Cards(string id, Box row, OldChatThread thread, OldChatMessage message)
    {
        var cards = message.Cards;
        if (cards.Count > 2)
        {
            B.Key(id + " more", row.End(90), "+" + (cards.Count - 2), () => Enter($"links:{thread.Id}:{message.Id}"), OldPaint.Go, 32);
            row = row.LeftOf(90, 20);
        }
        for (var i = 0; i < Math.Min(2, cards.Count); i++)
        {
            var card = cards[i];
            var at = cards.Count == 1 ? row : row.Part(i, 2, 16);
            B.Tile($"{id} card {i}", at.Left(CardHeight), card.Picture, "", () => Follow(card));
            var words = at.RightOf(CardHeight, 18);
            B.Word($"{id} card {i} name", words.Top(60), card.Name, 28, wrap: cards.Count > 1, shrink: 20);
            B.Word($"{id} card {i} detail", words.Below(60, 4), card.Detail.Length > 0 ? card.Detail : card.Kind.ToString(), 23, shrink: 20);
        }
    }

    // ── Writing ──

    private void Write(Box row, OldChatThread thread)
    {
        if (thread.CantWrite is { } reason)
        {
            B.Word("cant write", row, reason, 30, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
            return;
        }
        var chat = thread.Id;
        var field = "write " + chat;
        if (_data.Dictating is { } listening)
        {
            B.Key("dictate", row.Left(92), "", () => _data.Dictate(!listening), listening ? OldPaint.Main : OldPaint.Tool, icon: OldChatIcons.Mic);
            row = row.RightOf(92);
        }
        B.Key("add", row.Left(92), "", () => Enter("add:" + chat), OldPaint.Go, icon: OldIcons.Plus);
        row = row.RightOf(92);
        var typed = B.Field(field, row.LeftOf(180, 34), _data.Dictating == true ? "Listening… say your message" : "Type a message here", limit: MostLetters);
        if (_data.Dictating == true && _data.TakeDictated() is { Length: > 0 } said) B.SetField(field, typed = Joined(typed, said));
        if (_back.Remove(chat, out var back))
        {
            // Before what was typed since.
            B.SetField(field, typed = Joined(back.Text, typed));
            Say(back.Problem);
        }
        _typed = typed;
        if (!_sending.TryGetValue(chat, out var once)) _sending[chat] = once = new();
        once.Drawn();

        var tooLong = typed.Trim().Length > MostLetters;
        B.Key("send", row.End(180), "Send", () => Send(once, chat, field, typed.Trim()), OldPaint.Main, tooLong ? 30 : 34,
            detail: tooLong ? $"{typed.Trim().Length} of {MostLetters}" : "", usable: !tooLong && !once.Busy && typed.Trim().Length > 0);
    }

    private string _typed = "";

    private static string Joined(string before, string more) =>
        before.Trim().Length == 0 ? more : more.Trim().Length == 0 ? before.TrimEnd() : before.TrimEnd() + " " + more;

    /// <summary>The field is free again at once. If it doesn't get through, the
    /// words go back in, also when the player went on to another chat.</summary>
    private void Send(Once once, long chat, string field, string text)
    {
        if (!once.Begin()) return;
        _typed = "";
        B.SetField(field, "");
        _end = 0;
        _data.Send(chat, text, problem =>
        {
            once.End();
            if (problem is null) return;
            _back[chat] = (_back.TryGetValue(chat, out var other) ? Joined(other.Text, text) : text, problem);
            if (View != "chat:" + chat) Say("A message didn't get through. It's back in its chat.");
        });
    }
}
