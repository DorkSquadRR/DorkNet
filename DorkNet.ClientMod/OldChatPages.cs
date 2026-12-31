// What a chat leads to: its members, its name, who to add, what to share.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldChatMenu
{
    private const int ShortestName = 3, LongestName = 25;

    private readonly List<OldChatPerson> _chosen = new();
    private string _wrongName = "";

    // ── Its name: the dialog the old watch had for it ──

    private void Rename(Box all, long chat)
    {
        Title("Change Chat Name");
        B.Word("ask", all.Top(150), "Enter a new chat name:", 44, OldWatchUi.Align.Middle);
        var name = B.Field("rename " + chat, (all.Inset(160, 0) with { Y = all.Y + 170 }).Top(80), "Type here...", limit: LongestName).Trim();
        B.Word("info", (all.Inset(120, 0) with { Y = all.Y + 280 }).Top(130), _wrongName.Length > 0 ? _wrongName : "This will be visible to all players.", 32,
            OldWatchUi.Align.Middle, wrap: true, shrink: 26, color: _wrongName.Length > 0 ? OldPaint.Heading : OldPaint.White);
        var keys = new Box(all.X + 240, all.Y + 440, 720, 100);
        B.Key("cancel", keys.Left(300), "Cancel", Back, OldPaint.Go);
        B.Key("submit", keys.End(300), "Submit", () =>
        {
            _wrongName = name.Length < ShortestName ? $"Chat name must be at least {ShortestName} characters."
                : name.Length > LongestName ? $"Chat name must be less than {LongestName} characters." : "";
            if (_wrongName.Length > 0) return;
            Do(done => _data.Rename(chat, name, done), problem =>
            {
                _wrongName = problem ?? "";
                if (problem is null && View == "rename:" + chat) { Say("The chat has a new name"); Back(); }
            });
        }, OldPaint.Main, usable: name.Length > 0 && !_once.Busy);
    }

    // ── Who is in it ──

    private void Members(Box all, long chat)
    {
        Title("Members");
        var thread = _data.Thread(chat);
        var members = _data.Members(chat);
        var top = all.Top(Top);
        B.Word("count", top.Left(400), members is null ? "" : members.Count == 1 ? "1 member" : $"{members.Count:N0} members", 40, shrink: 28);
        if (thread is not null)
        {
            if (!thread.Club)
            {
                B.Key("add players", top.End(300), "Add Players", () => { _chosen.Clear(); Enter("invite:" + chat); }, OldPaint.Go, icon: OldChatIcons.AddPerson);
                top = top.LeftOf(300);
            }
            B.Key("favorite", top.End(270), "Favorite", () => _data.Favorite(chat, !thread.Favorite, Told(thread.Favorite ? "Not a favorite chat anymore" : "This is a favorite chat now")),
                thread.Favorite ? OldPaint.Main : OldPaint.Tool, icon: OldIcons.Star);
        }

        var body = all.Below(Top, Space);
        if (members is null)
        {
            if (_data.Problem(chat) is { } problem) Failed(body, problem, () => _data.Retry(chat));
            else Middle(body, "Loading members…");
            return;
        }
        const int shown = 10;
        var first = Pages("members", body.Foot(ToolHeight), members.Count, shown) * shown;
        var grid = body.Above(ToolHeight, Space);
        for (var i = 0; i < shown && first + i < members.Count; i++)
        {
            var member = members[first + i];
            PersonRow("member " + i, Half(grid, i, shown), member.Picture, member.Name, "@" + member.Username, () => OldMenus.Open("profile", member.Id.ToString()));
        }
    }

    /// <summary>One of two columns, clearly apart, so a button at the end of
    /// a row isn't taken for the next player's.</summary>
    private static Box Half(Box grid, int i, int shown) => grid.Row(i / 2, shown / 2, 20).Part(i % 2, 2, 64);

    // ── Picking friends, for a new chat or one there is ──

    private void Pick(Box all, long chat)
    {
        var isNew = chat == 0;
        Title(isNew ? "New Chat" : "Add Players");
        var top = all.Top(Top);
        var words = B.Field("friends", top.LeftOf(300).Inset(0, 5), "Search friends").Trim();
        B.Key("done", top.End(300), isNew ? "Start Chat" : "Add Players", () => Picked(chat), OldPaint.Main, usable: _chosen.Count > 0 && !_once.Busy);
        var line = all.Below(Top, 10).Top(ToolHeight);
        B.Word("chosen", line.LeftOf(300), _once.Busy ? isNew ? "Creating chat..." : "Adding…"
            : _chosen.Count == 0 ? "No friends selected"
            : OldChatText.Fit($"{_chosen.Count} selected: {string.Join(", ", _chosen.Select(p => p.Name))}", 30, line.W - 328, 1), 30, shrink: 22);

        var body = all.Below(Top + 10 + ToolHeight, 14);
        if (_data.Friends(chat) is not { } friends) { Middle(body, "Loading your friends…"); return; }
        var found = words.Length == 0 ? friends : friends.Where(p => p.Name.Contains(words, StringComparison.OrdinalIgnoreCase) || p.Username.Contains(words, StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count == 0)
        {
            Middle(body, friends.Count > 0 ? "No friend has that name. Try another one." : isNew ? "You have no friends to chat with yet.\nAdd some from their profile." : "All your friends are in this chat already.");
            return;
        }
        const int shown = 10;
        var first = Pages("friends " + words, line, found.Count, shown) * shown;
        for (var i = 0; i < shown && first + i < found.Count; i++)
        {
            var person = found[first + i];
            var at = Half(body, i, shown);
            var on = _chosen.FindIndex(p => p.Id == person.Id);
            PersonRow("friend " + i, at, person.Picture, person.Name, "@" + person.Username, () => OldMenus.Open("profile", person.Id.ToString()), end: 130);
            B.Key("pick " + i, at.End(110).Inset(0, Math.Max(0, (at.H - 80) / 2)), "", () => { if (on < 0) _chosen.Add(person); else _chosen.RemoveAt(on); },
                on < 0 ? OldPaint.Tool : OldPaint.Main, icon: on < 0 ? OldIcons.Plus : OldIcons.Check, usable: !_once.Busy);
        }
    }

    private void Picked(long chat)
    {
        var ids = _chosen.Select(p => p.Id).ToList();
        var names = _chosen.Count == 1 ? _chosen[0].Name : _chosen.Count + " players";
        if (chat == 0)
        {
            var started = 0L;
            Do(done => _data.Start(ids, (made, problem) =>
            {
                started = made;
                done(problem);
            }), problem =>
            {
                if (problem is not null) { Say(problem); return; }
                _chosen.Clear();
                if (View == "new") Swap("chat:" + started);
            });
        }
        else
            Do(done => _data.Add(chat, ids, done), problem =>
            {
                Say(problem ?? $"Added {names} to chat.");
                if (problem is not null) return;
                _chosen.Clear();
                if (View == "invite:" + chat) Back();
            });
    }

    // ── Sharing ──

    private void AddToChat(Box all, long chat)
    {
        Title("Share in Chat");
        B.Word("to", all.Top(60), "Send to " + (_data.Thread(chat)?.Name ?? "this chat"), 34, shrink: 24);
        var keys = new List<(string Id, string Name, object Icon, Action Press)>();
        void Offer(OldChatShare kind, object icon) => keys.Add(("add " + kind, kind.ToString(), icon, () => Enter($"share:{chat}:{kind}:0")));
        Offer(OldChatShare.Photo, OldIcons.Camera);
        Offer(OldChatShare.Room, OldIcons.Home);
        Offer(OldChatShare.Club, OldIcons.People);
        Offer(OldChatShare.Event, OldChatIcons.Event);
        if (_data.PartyQuestion is { } question)
            keys.Add(("add party", "Party Invite", OldChatIcons.AddPerson, () => Confirm(question, "Send", () => Do(done => _data.InviteToParty(chat, done), problem => Shared(chat, "add:" + chat, 1, problem)))));
        if (_data.EmojiAllowed)
            keys.Add(("add emoji", "Emoji", OldChatIcons.Smile, () => _data.PickEmoji(emoji =>
            {
                B.SetField("write " + chat, _typed += emoji);
                if (View == "add:" + chat) Back();
            })));
        var grid = all.Below(60, Space).Top(430);
        for (var i = 0; i < keys.Count; i++) B.Key(keys[i].Id, grid.Cell(i, 3, 2), keys[i].Name, keys[i].Press, OldPaint.Go, 40, icon: keys[i].Icon, stacked: true);
    }

    private void Share(Box all, long chat, OldChatShare kind, int list)
    {
        Title("Choose " + kind);
        var lists = _data.Lists(kind);
        if (lists.Count > 1)
        {
            var row = all.Top(TabHeight);
            for (var i = 0; i < lists.Count; i++)
            {
                var view = $"share:{chat}:{kind}:{i}";
                B.Key("list " + i, row.Part(i, lists.Count), lists[i], () => Swap(view), i == list ? OldPaint.Main : OldPaint.Go, 32);
            }
            all = all.Below(TabHeight, Space);
        }
        var tools = all.Top(ToolHeight);
        var words = "";
        if (kind == OldChatShare.Room) words = B.Field("find room", tools.LeftOf(300), "Search rooms").Trim();
        else B.Word("hint", tools.LeftOf(300), "Press one to send it to " + (_data.Thread(chat)?.Name ?? "this chat"), 30, shrink: 22);
        var body = all.Below(ToolHeight, Space);
        if (_data.Items(kind, list, words) is not { } items)
        {
            if (_data.ItemsProblem is { } wrong) { Failed(body, wrong, _data.RetryItems); return; }
            Middle(body, kind switch { OldChatShare.Club => "Getting clubs to share...", OldChatShare.Event => "Getting events to share...", OldChatShare.Room => "Getting rooms to share...", _ => "Getting your photos…" });
            return;
        }
        if (items.Count == 0)
        {
            Middle(body, words.Length > 0 ? "No public room has that name. Try other words." : kind switch
            {
                OldChatShare.Photo => "No photos yet.\nTake one with your camera, and it shows up here.",
                OldChatShare.Club => "No clubs here to share.",
                OldChatShare.Event => "No events here to share.\nPrivate events can't be sent in a chat.",
                _ => "No rooms here to share.\nOnly public rooms can be sent in a chat.",
            });
            return;
        }
        const int columns = 4;
        var (rows, gap) = kind == OldChatShare.Photo ? (3, 28) : (2, 24);
        var shown = columns * rows;
        var first = Pages("items " + words, tools, items.Count, shown) * shown;
        for (var i = 0; i < shown && first + i < items.Count; i++)
        {
            var item = items[first + i];
            var at = body.Cell(i, columns, rows, gap);
            void Send() => Confirm((kind == OldChatShare.Photo ? "Send this photo to the chat?" : $"Send {item.Name} to the chat?")
                + (item.Private ? "\nThis photo is private! Others won't see it until you make it public." : "")
                + (_typed.Trim().Length > 0 ? "\nWhat you typed goes with it." : ""), "Send",
                () => Do(done => _data.Share(chat, kind, item, _typed.Trim(), done), problem =>
                {
                    if (problem is null) { _typed = ""; B.SetField("write " + chat, ""); }
                    Shared(chat, $"share:{chat}:{kind}:{list}", 2, problem);
                }));
            if (kind == OldChatShare.Photo) B.Tile("item " + i, at, item.Picture, "Photo", Send);
            else RoomCard("item " + i, at, item.Picture, item.Name, item.Detail, Send);
        }
    }

    /// <summary>Back in the chat once it's sent, unless the player went on.</summary>
    private void Shared(long chat, string from, int steps, string? problem)
    {
        Say(problem ?? "Sent!");
        if (problem is not null || View != from) return;
        _end = 0;
        while (steps-- > 0) Back();
    }

    // ── What is in a message ──

    /// <summary>A photo as large as it gets; the game has no page for one.</summary>
    private void Photo(Box all, long chat, long id)
    {
        Title("Photo");
        if (_data.Messages(chat)?.FirstOrDefault(m => m.Id == id) is not { Photo: { } photo, Deleted: false }) { Middle(all, "This photo isn't there anymore."); return; }
        var width = Math.Min(all.W, all.H * 16 / 9);
        B.Picture("photo", new(all.X + (all.W - width) / 2, all.Y, width, width * 9 / 16), photo);
    }

    private void Links(Box all, long chat, long id)
    {
        Title("In This Message");
        var cards = _data.Messages(chat)?.FirstOrDefault(m => m.Id == id)?.Cards;
        if (cards is null || cards.Count == 0) { Middle(all, "This message isn't there anymore."); return; }
        const int shown = 10;
        var first = Pages("links", all.Foot(ToolHeight), cards.Count, shown) * shown;
        var grid = all.Above(ToolHeight, Space);
        for (var i = 0; i < shown && first + i < cards.Count; i++)
        {
            var card = cards[first + i];
            PersonRow("link " + i, Half(grid, i, shown), card.Picture, card.Name, card.Detail.Length > 0 ? card.Detail : card.Kind.ToString(), () => Follow(card));
        }
    }
}
