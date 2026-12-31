// "People" as it was on the old watch: friends, party, who is nearby, friend
// requests and the search, two cards in a row. New since then: orders,
// favorites, a filter, and more to do on each card.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

/// <summary>Opened with nothing (friends) or a view: favorites, party,
/// party-invite, nearby, recent, pending, invite, find; "search:words" looks
/// for them at once.</summary>
internal sealed class OldPeopleMenu : OldPeopleLook
{
    private const float CardGap = 40, RowGap = 20, CardTall = 150;
    private const int Columns = 2, Rows = 3;

    private readonly IOldPeopleData _data;
    private readonly Dictionary<string, OldPeopleSort> _sorts = new();
    private readonly HashSet<string> _picked = new();
    private OldPeopleFrom _from;
    private string _searched = "", _typed = "";
    private bool _busy;

    public OldPeopleMenu(IOldPeopleData data) => _data = data;

    protected override string Start(string arg)
    {
        ForgetPages();
        _sorts.Clear();
        _picked.Clear();
        (_from, _busy, _searched) = (OldPeopleFrom.HereNow, false, "");
        if (arg.StartsWith("search:", StringComparison.Ordinal))
        {
            _searched = arg[7..].Trim();
            B.SetField("find", _searched);
            return "find";
        }
        return arg switch
        {
            "nearby" or "room" => "room",
            "favorites" or "party" or "party-invite" or "recent" or "pending" or "invite" or "find" => arg,
            _ => "friends",
        };
    }

    protected override void Closed() => _data.Close();

    protected override void Draw(Box all)
    {
        if (View.StartsWith("sort ", StringComparison.Ordinal)) { SortView(all, View[5..]); return; }
        if (View.StartsWith("sound ", StringComparison.Ordinal)) { Sound(all, long.Parse(View[6..])); return; }
        if (View == "party-invite") { PartyInvite(all); return; }

        Title("People");
        TabRow(all.Top(TabTall));
        var body = all.Below(TabTall, 34);
        switch (View)
        {
            case "party": Party(body); break;
            case "room" or "recent" or "blocking": Nearby(body); break;
            case "pending": Pending(body); break;
            case "invite": Invite(body); break;
            case "find": Find(body); break;
            default: Friends(body); break;
        }
    }

    private void TabRow(Box row)
    {
        const float icon = 90;
        void Tab(Box at, string name, string view, params string[] also) =>
            B.Key("tab " + view, at, name, () => Go(view), view == View || also.Contains(View) ? OldPaint.Main : OldPaint.Go, 32, icon: name.Length == 0 ? OldIcons.Search : null);

        var words = row.LeftOf(icon);
        var last = _data.Junior ? 0 : 236;
        var four = last > 0 ? words.LeftOf(last) : words;
        Tab(four.Part(0, 4), "Friends", "friends", "favorites");
        Tab(four.Part(1, 4), "Party", "party");
        Tab(four.Part(2, 4), "Nearby", "room", "recent", "blocking");
        Tab(four.Part(3, 4), Counted("Pending", _data.WaitingRequests), "pending", "invite");
        if (last > 0) B.Key("tab subscriptions", words.End(last), "Subscriptions", () => OldMenus.Open("me", "subscriptions"), OldPaint.Go, 32);
        Tab(row.End(icon), "", "find");
    }

    // ── The tabs ──

    private void Friends(Box body)
    {
        var tools = body.Top(TabTall);
        Two(tools.Left(396), ("All Friends", "friends"), ("Favorites", "favorites"));
        var search = Tools(tools.RightOf(396), View, OldPeopleSort.Online, field: "Search friends");
        var favorites = View == "favorites";
        People(body.Below(TabTall, 24), favorites ? OldPeopleList.Favorites : OldPeopleList.Friends, SortOf(View, OldPeopleSort.Online), search,
            search.Length > 0 ? "None of your friends goes by that name."
            : favorites ? "You have no favorite friends yet.\n\nPress the star next to a friend to find them here."
            : "Looks like you don't have any friends in Rec Room yet.\n\nAsk the people you meet: they are under Nearby.");
    }

    private void Nearby(Box body)
    {
        var tools = body.Top(TabTall);
        var more = _data.Moderator;
        var wide = more ? 610 : 396;
        if (more) Two(tools.Left(wide), ("In Room", "room"), ("Recent", "recent"), ("Blocking Me", "blocking"));
        else Two(tools.Left(wide), ("In Room", "room"), ("Recent", "recent"));
        var rest = tools.RightOf(wide);
        B.Key("block list", rest.Left(180), "Block List", () => _data.Open(OldPeoplePage.BlockList), OldPaint.Go, 30);
        var search = Tools(rest.RightOf(180), View, OldPeopleSort.Friends, field: more ? null : "Search");
        var list = View switch { "recent" => OldPeopleList.Recent, "blocking" => OldPeopleList.BlockingMe, _ => OldPeopleList.InRoom };
        People(body.Below(TabTall, 24), list, SortOf(View, OldPeopleSort.Friends), search,
            search.Length > 0 ? "Nobody here goes by that name."
            : View == "recent" ? "People you met during your room visits will show up here."
            : View == "blocking" ? "No one is blocking you."
            : "There's no one here [|:(]");
    }

    private void Party(Box body)
    {
        var tools = body.Top(TabTall);
        B.Key("invite to party", tools.Left(300), "Invite To Party", () => { _picked.Clear(); Enter("party-invite"); }, OldPaint.Main, 32);
        if (_data.InParty)
            B.Key("leave party", tools.RightOf(300).Left(250), "Leave Party", () => Confirm("Are you sure you want to leave your current party?", "Leave Party",
                () => _data.LeaveParty(problem => Say(problem ?? "You left the party"))), OldPaint.Tool, 32);
        var members = _data.InParty ? _data.People(OldPeopleList.Party, OldPeopleSort.Name, "") : Array.Empty<OldPeoplePerson>();
        if (members is { Count: > 0 }) B.Word("party size", tools.RightOf(606), $"{members.Count + 1} in your party, counting you", 28, OldWatchUi.Align.Right, shrink: 20);
        var rest = body.Below(TabTall, 24);
        const string how = "\n\nSelect Invite To Party or use the fist bump gesture to add people to your group!";
        if (!_data.InParty) Middle(rest, "Looks like you aren't in a party yet." + how);
        else People(rest, OldPeopleList.Party, OldPeopleSort.Name, "", "Looks like your party is empty." + how);
    }

    private void Pending(Box body)
    {
        var rest = PendingTools(body.Top(TabTall));
        SortKey(rest.LeftOf(TabTall), View, OldPeopleSort.Newest);
        B.Key("refresh", rest.End(TabTall), "", () => _data.Refresh(OldPeopleList.Requests), OldPaint.Tool, icon: OldIcons.Refresh);
        People(body.Below(TabTall, 24), OldPeopleList.Requests, SortOf(View, OldPeopleSort.Newest), "",
            "Looks like you don't have any friend requests right now.\n\nInvite Friends gets you a link to send to people you know.");
    }

    /// <summary>What is behind "Pending": requests, and the ways to get more friends.</summary>
    private Box PendingTools(Box row)
    {
        Two(row.Left(440), ("Requests", "pending"), ("Invite Friends", "invite"));
        row = row.RightOf(440);
        B.Key("import", row.Left(212), "Find Friends!", () => { _data.Open(OldPeoplePage.ImportFriends); Say($"Adding your {_data.Platform} friends who play too"); }, OldPaint.Go, 30);
        row = row.RightOf(212);
        B.Key("rewards", row.Left(160), "Rewards", () => OldMenus.Open("challenges", "referral"), OldPaint.Go, 30);
        return row.RightOf(160);
    }

    private void Find(Box body)
    {
        const float tall = 80;
        var row = body.Top(tall);
        _typed = B.Field("find", row.LeftOf(506), "Display name or @username", _searched).Trim();
        B.Key("search", row.End(506).Left(210), "Search", () =>
        {
            if (_typed.Length == 0) { Say("Type a name first"); return; }
            _searched = _typed;
            ToStart("people");
            _data.Refresh(OldPeopleList.Found);
        }, OldPaint.Main);
        SortKey(row.End(268), "find", OldPeopleSort.Online);
        var rest = body.Below(tall, 24);
        if (_searched.Length == 0) Middle(rest, "Search for a player here.");
        else People(rest, OldPeopleList.Found, SortOf("find", OldPeopleSort.Online), _searched, "Nada! Looks like there aren't any players matching that name…");
    }

    // ── Rows of small things ──

    /// <summary>Views next to each other, the open one orange.</summary>
    private void Two(Box row, params (string Name, string View)[] views)
    {
        for (var i = 0; i < views.Length; i++)
        {
            var view = views[i].View;
            B.Key("show " + view, row.Part(i, views.Length), views[i].Name, () => Go(view), view == View ? OldPaint.Main : OldPaint.Go, 30);
        }
    }

    /// <summary>The order, a filter and Refresh; what is in the filter.</summary>
    private string Tools(Box row, string view, OldPeopleSort first, string? field)
    {
        const float sort = 236;
        SortKey(field is null ? row.LeftOf(TabTall) : row.Left(sort), view, first);
        var list = view switch { "favorites" => OldPeopleList.Favorites, "recent" => OldPeopleList.Recent, "blocking" => OldPeopleList.BlockingMe, "room" => OldPeopleList.InRoom, _ => OldPeopleList.Friends };
        B.Key("refresh", row.End(TabTall), "", () => _data.Refresh(list), OldPaint.Tool, icon: OldIcons.Refresh);
        return field is null ? "" : B.Field("filter " + view, row.RightOf(sort).LeftOf(TabTall), field).Trim();
    }

    private OldPeopleSort SortOf(string view, OldPeopleSort first) => _sorts.GetValueOrDefault(view, first);

    private static string Name(OldPeopleSort sort) => sort switch
    {
        OldPeopleSort.Name => "A-Z", OldPeopleSort.NameBackwards => "Z-A", _ => sort.ToString(),
    };

    private void SortKey(Box at, string view, OldPeopleSort first) =>
        B.Key("sort", at, "Sort: " + Name(SortOf(view, first)), () => Enter("sort " + view), OldPaint.Go, 30);

    private void SortView(Box all, string view)
    {
        var sorts = view switch
        {
            "pending" => new[] { OldPeopleSort.Newest, OldPeopleSort.Oldest },
            "find" => new[] { OldPeopleSort.Online, OldPeopleSort.Name, OldPeopleSort.NameBackwards },
            "party-invite" => new[] { OldPeopleSort.Online, OldPeopleSort.Name, OldPeopleSort.Level },
            "friends" or "favorites" => new[] { OldPeopleSort.Online, OldPeopleSort.Name, OldPeopleSort.NameBackwards, OldPeopleSort.Level },
            _ => new[] { OldPeopleSort.Friends, OldPeopleSort.Online, OldPeopleSort.Name, OldPeopleSort.NameBackwards, OldPeopleSort.Level },
        };
        Pick(all, "Sort by", sorts.Select(Name).ToArray(), Array.IndexOf(sorts, SortOf(view, sorts[0])), i => _sorts[view] = sorts[i]);
    }

    // ── Cards ──

    private void People(Box at, OldPeopleList list, OldPeopleSort sort, string search, string nobody)
    {
        if (_data.Problem(list) is { } problem) { Failed(at, problem, () => _data.Refresh(list)); return; }
        if (_data.People(list, sort, search) is not { } people) { Middle(at, Loading); return; }
        if (people.Count == 0) { Middle(at, nobody); return; }
        const int perPage = Columns * Rows;
        var page = Turn("people", at.Foot(Foot), people.Count, perPage);
        var grid = at.Above(Foot, 18);
        var tall = Math.Min(CardTall, (grid.H - (Rows - 1) * RowGap) / Rows);
        var gap = Math.Min(RowGap + 15, (grid.H - Rows * tall) / (Rows - 1));
        for (var i = 0; i < perPage && page * perPage + i < people.Count; i++)
        {
            var place = grid.Part(i % Columns, Columns, CardGap) with { Y = grid.Y + i / Columns * (tall + gap), H = tall };
            Card("card " + i, place, _data.Person(people[page * perPage + i].Id) ?? people[page * perPage + i], list == OldPeopleList.Requests);
        }
    }

    private void Card(string id, Box at, OldPeoplePerson p, bool request)
    {
        B.Tile(id, at.Left(at.H), p.Picture, "No picture", () => OldMenus.Open("profile", p.Id.ToString()));
        var plate = at.RightOf(at.H, 14);
        B.Panel(id + " plate", plate);
        var words = plate.Inset(16, 0);
        B.Word(id + " name", new(words.X, at.Y + 4, words.W - 104, 34), p.Name, 30, shrink: 22);
        if (p.Level > 0) B.Word(id + " level", new(words.Right - 100, at.Y + 4, 100, 34), "Level " + p.Level, 24, OldWatchUi.Align.Right, shrink: 20);
        var (says, special) = request ? (p.Mutual.Length > 0 ? p.Mutual : "Wants to be your friend", false) : About(p);
        B.Word(id + " about", new(words.X, at.Y + 39, words.W, 28), says, 24, shrink: 20, color: special ? OldPaint.Heading : OldPaint.White);

        const float tall = 60;
        var row = words with { Y = at.Bottom - tall - 9, H = tall };
        if (p.BlocksMe) return;
        if (request)
        {
            Word(row.Part(0, 2), "Accept", OldPeopleAct.AddFriend, $"You and {p.Name} are friends now", OldPaint.Main);
            Word(row.Part(1, 2), "Decline", OldPeopleAct.Decline, $"Declined {p.Name}'s friend request");
            return;
        }

        const float icon = 84;
        var chat = !_data.Junior && !p.Ignored;
        var first = row.LeftOf(2 * icon + OldBoard.Gap);
        var offline = p.Friend == OldPeopleFriend.Friends && !p.Online;
        if (p.Ignored) Word(first, "Unignore", OldPeopleAct.Unignore, $"You see and hear {p.Name} again", OldPaint.Main);
        else if (p.Friend == OldPeopleFriend.AsksMe) Word(first, "Accept", OldPeopleAct.AddFriend, $"You and {p.Name} are friends now", OldPaint.Main);
        else if (p.Friend == OldPeopleFriend.Asked) B.Key(id + " do", first, "Requested", () => { }, OldPaint.Tool, 28, usable: false);
        else if (p.Friend == OldPeopleFriend.None) Word(first, "Add Friend", OldPeopleAct.AddFriend, "Friend request sent");
        else if (p.InMyRoom && p.InMyParty) B.Key(id + " do", first, "In Party", () => { }, OldPaint.Tool, 28, usable: false);
        else if (p.InMyRoom) Word(first, "Party Up", OldPeopleAct.PartyUp, "Sent a party up request!");
        else if (offline && chat) B.Key(id + " do", first, "Chat", () => OldMenus.Open("chat", "with:" + p.Id), OldPaint.Go, 28);
        else if (!offline) Reach(first, "Go To", null);

        if (chat && !offline) B.Key(id + " chat", row.End(2 * icon + OldBoard.Gap).Left(icon), "", () => OldMenus.Open("chat", "with:" + p.Id), OldPaint.Go, icon: OldIcons.Chat);
        var last = row.End(icon);
        if (p.InMyRoom) B.Key(id + " sound", last, "", () => Enter("sound " + p.Id), p.Muted ? OldPaint.Main : OldPaint.Go, icon: p.Muted ? OldPeopleIcons.Muted : OldPeopleIcons.Sound);
        else if (p.Friend == OldPeopleFriend.Friends)
            B.Key(id + " star", last, "", () => Act(p.Id, p.Favorite ? OldPeopleAct.Unfavorite : OldPeopleAct.Favorite, p.Favorite ? $"Unfavorited @{p.Username}" : $"Favorited @{p.Username}"),
                p.Favorite ? OldPaint.Main : OldPaint.Tool, icon: OldIcons.Star);
        else if (p.Online && !p.Ignored) Reach(last, "", OldPeopleIcons.GoTo);

        void Word(Box place, string name, OldPeopleAct act, string done, int color = OldPaint.Tool) =>
            B.Key(id + " " + (act == OldPeopleAct.Decline ? "decline" : "do"), place, name, () => Act(p.Id, act, done), color, 28);
        void Reach(Box place, string name, object? draws) => B.Key(id + " go", place, name, () =>
        {
            if (p.CanGoTo) Act(p.Id, OldPeopleAct.GoTo, $"On the way to {p.Name}");
            else Say(p.WhyNot.Length > 0 ? p.WhyNot : $"You can't go to {p.Name} right now");
        }, p.CanGoTo ? OldPaint.Tool : NotNow, 28, icon: draws);
    }

    private static (string Text, bool Special) About(OldPeoplePerson p) =>
        p.BlocksMe ? ("No action available for this player", false)
        : p.Ignored ? ("You ignore this player", true)
        : p.Friend == OldPeopleFriend.AsksMe ? ("Wants to be your friend", true)
        : p.InMyRoom ? (p.InMyParty ? "In your party, in this room" : "In this room", true)
        : p.InMyParty ? ("In your party, " + p.Presence, true)
        : (p.Presence, false);

    private void Act(long id, OldPeopleAct act, string done) => _data.Do(id, act, problem => Say(problem ?? done));

    // ── Someone in my room: peace from them ──

    private void Sound(Box all, long id)
    {
        if (_data.Person(id) is not { } p) { Title("Player"); Middle(all, "This player has left."); return; }
        Title(p.Name);
        const float side = 280, tall = 90;
        B.Tile("who", all.Left(side).Top(side), p.Picture, "No picture", () => OldMenus.Open("profile", id.ToString()));
        var right = all.RightOf(side, 40);
        B.Word("who name", right.Top(44), "@" + p.Username, 32, shrink: 22);
        var (about, special) = About(p);
        B.Word("who about", right with { Y = right.Y + 48, H = 40 }, about, 28, shrink: 20, color: special ? OldPaint.Heading : OldPaint.White);

        B.Word("explains", right with { Y = right.Y + 124, H = 130 }, "Mute only changes what you hear. Ignore also hides you two from each other.", 28, OldWatchUi.Align.TopLeft, wrap: true, shrink: 22);

        var row = all with { Y = all.Y + side + 40, H = tall };
        var keys = _data.Moderator ? 4 : 3;
        B.Key("mute", row.Part(0, keys), p.Muted ? "Unmute" : "Mute", () => Act(id, p.Muted ? OldPeopleAct.Unmute : OldPeopleAct.Mute, p.Muted ? $"Unmuted {p.Name}" : $"Muted {p.Name}"),
            p.Muted ? OldPaint.Main : OldPaint.Tool, icon: p.Muted ? OldPeopleIcons.Sound : OldPeopleIcons.Muted);
        B.Key("ignore", row.Part(1, keys), p.Ignored ? "Unignore" : "Ignore", () => Act(id, p.Ignored ? OldPeopleAct.Unignore : OldPeopleAct.Ignore,
            p.Ignored ? $"You see and hear {p.Name} again" : $"You ignore {p.Name}. You won't see or hear each other."), p.Ignored ? OldPaint.Main : OldPaint.Tool, icon: OldPeopleIcons.Ignore);
        B.Key("report", row.Part(2, keys), "Report", () => _data.Report(id, problem => { if (problem is not null) Say(problem); }), OldPaint.Go, icon: OldIcons.Flag);
        if (_data.Moderator) B.Key("warn", row.Part(3, keys), "Warn", () => OldMenus.Open("report", "warn:" + id), OldPaint.Go, icon: OldPeopleIcons.Warn);
    }

    // ── Who to invite to the party ──

    private void PartyInvite(Box all)
    {
        Title("Choose Players");
        var tools = all.Top(TabTall);
        var sources = _data.Junior ? new[] { OldPeopleFrom.HereNow, OldPeopleFrom.FriendsOnline } : new[] { OldPeopleFrom.HereNow, OldPeopleFrom.FriendsOnline, OldPeopleFrom.Chats };
        var rest = tools;
        foreach (var from in sources)
        {
            var (name, wide) = from switch { OldPeopleFrom.HereNow => ("Here Now", 170f), OldPeopleFrom.FriendsOnline => ("Friends Online", 236f), _ => ("Chats", 130f) };
            B.Key("from " + from, rest.Left(wide), name, () => { _from = from; ToStart("picks"); }, from == _from ? OldPaint.Main : OldPaint.Go, 28);
            rest = rest.RightOf(wide);
        }
        SortKey(rest.Left(212), View, OldPeopleSort.Online);
        var search = B.Field("filter picks", rest.RightOf(212), "Search").Trim();

        var foot = all.Foot(Foot);
        var chosen = _picked.Count;
        B.Key("send", foot.End(420), chosen == 0 ? "Invite to party" : $"Invite {chosen} to party", Send, OldPaint.Main, 32, usable: chosen > 0 && !_busy);

        var body = all.Below(TabTall, 24).Above(Foot, 24);
        if (_data.ForParty(_from, SortOf(View, OldPeopleSort.Online), search) is not { } picks) { Middle(body, Loading); return; }
        if (picks.Count == 0)
        {
            Middle(body, search.Length > 0 ? "Nobody here goes by that name."
                : _from == OldPeopleFrom.Chats ? "You have no chats yet."
                : "Looks like there are no online friends or nearby players to party with.\n\nTry going somewhere with more people!");
            return;
        }
        const int columns = 3;
        var rows = 5;
        var page = Turn("picks", foot.LeftOf(420).RightOf(230), picks.Count, columns * rows);
        var on = picks.All(pick => _picked.Contains(pick.Key));
        B.Key("all", foot.Left(230), on ? "Select None" : "Select All", () =>
        {
            foreach (var pick in picks) if (on) _picked.Remove(pick.Key); else _picked.Add(pick.Key);
        }, OldPaint.Tool, 30);
        var tall = Math.Min(92, (body.H - (rows - 1) * 22) / rows);
        for (var i = 0; i < columns * rows && page * columns * rows + i < picks.Count; i++)
        {
            var pick = picks[page * columns * rows + i];
            var at = body.Part(i % columns, columns) with { Y = body.Y + i / columns * (tall + 22), H = tall };
            void Toggle() { if (!_picked.Remove(pick.Key)) _picked.Add(pick.Key); }
            B.Tile("pick picture " + i, at.Left(tall), pick.Picture, "No picture", Toggle);
            B.Key("pick " + i, at.RightOf(tall, 18), pick.Name, Toggle, _picked.Contains(pick.Key) ? OldPaint.Main : OldPaint.Go, 28, pick.Detail);
        }
    }

    private void Send()
    {
        var count = _picked.Count;
        _busy = true;
        _data.InviteToParty(_picked.ToArray(), problem =>
        {
            _busy = false;
            Say(problem ?? (count == 1 ? "Invited 1 player to your party" : $"Invited {count} players to your party"));
            if (problem is not null) return;
            _picked.Clear();
            if (View == "party-invite") Go("party");
        });
    }

    // ── Friends who don't play yet ──

    private void Invite(Box body)
    {
        PendingTools(body.Top(TabTall));
        var at = body.Below(TabTall, 24);
        var link = at.Top(136);
        B.Panel("link plate", link);
        link = link.Inset(24, 10);
        B.Word("link says", link.Top(40), "Friend not on the list? Send your invite link to them:", 28, shrink: 22);
        var row = link.Foot(64);
        var keys = (_data.CanCopy ? 1 : 0) + (_data.CanShare ? 1 : 0);
        const float key = 180;
        B.Word("link", keys == 0 ? row : row.LeftOf(keys * (key + OldBoard.Gap), 0), _data.InviteLink ?? "Making your link…", 30, shrink: 20, color: OldPaint.Heading);
        var ready = _data.InviteLink is not null;
        if (_data.CanCopy) B.Key("copy", row.End(keys * (key + OldBoard.Gap) - OldBoard.Gap).Left(key), "Copy", () => _data.CopyLink(problem => Say(problem ?? "Copied. Paste it wherever you talk to them.")), OldPaint.Main, 32, usable: ready);
        if (_data.CanShare) B.Key("share", row.End(key), "Share", () => _data.ShareLink(problem => Say(problem ?? "Shared")), OldPaint.Main, 32, usable: ready);

        var list = at.Below(136, 24);
        var head = list.Top(TabTall);
        B.Word("outsiders", head.Left(640), $"Your {_data.Platform} friends who don't play yet", 32, shrink: 22);
        var search = B.Field("filter outsiders", head.RightOf(640), "Search").Trim();
        list = list.Below(TabTall, 22);
        if (_data.Outsiders(search) is not { } friends) { Middle(list, Loading); return; }
        if (friends.Count == 0) { Middle(list, search.Length > 0 ? "None of them goes by that name." : $"No {_data.Platform} friends available to invite [|=(]"); return; }
        const int rows = 3;
        var page = Turn("outsiders", list.Foot(Foot), friends.Count, Columns * rows);
        var grid = list.Above(Foot, 18);
        var tall = Math.Min(92, (grid.H - (rows - 1) * 18) / rows);
        for (var i = 0; i < Columns * rows && page * Columns * rows + i < friends.Count; i++)
        {
            var friend = friends[page * Columns * rows + i];
            var place = grid.Part(i % Columns, Columns, CardGap) with { Y = grid.Y + i / Columns * (tall + 18), H = tall };
            B.Picture("outsider picture " + i, place.Left(tall), friend.Picture);
            B.Word("outsider " + i, place.RightOf(tall, 20).LeftOf(170, 20), friend.Name, 30, shrink: 22);
            B.Key("outsider invite " + i, place.End(170) with { Y = place.Y + (tall - 62) / 2, H = 62 }, friend.Invited ? "Invited" : "Invite",
                () => _data.InviteOutsider(friend.Key, problem => Say(problem ?? $"Invited {friend.Name}")), OldPaint.Tool, 30, usable: !friend.Invited);
        }
    }
}
