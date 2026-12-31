// "People" from the game's own models: one list model per list, and an
// account model per card on show, which knows where they are and what I may do.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed class OldPeopleGame : IOldPeopleData
{
    private const float ListSeconds = 3, BetweenInvites = 5;
    private const int CardsKept = 14; // two pages of cards
    private const int Asked = 1, AsksMe = 2, Friends = 3; // what a relationship is
    private const int FriendRequest = 4; // the kind of message

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly Dictionary<string, OldReading<IReadOnlyList<OldPeoplePerson>>> _lists = new();
    private readonly Dictionary<string, OldPeopleSort> _order = new();
    private readonly HashSet<string> _broken = new(), _told = new();
    /// <summary>Everyone a list named so far.</summary>
    private readonly Dictionary<long, OldPlayer> _known = new();
    private readonly Dictionary<long, (OldReading<OldPeoplePerson> Reading, float Used)> _cards = new();
    private readonly Dictionary<long, OldAnswer> _mutual = new();
    private readonly OldPeopleDoings _doing = new();
    private OldAnswer? _found;
    private string _searched = "";
    private Action<string?>? _hears; // whoever pressed last gets the game's messages
    private float _nextInvite;

    private readonly OldReading<Mine> _mine = new();
    private readonly OldReading<IReadOnlyList<OldPeoplePick>> _chats = new(ListSeconds);
    private readonly OldReading<IReadOnlyList<OldPeopleOutsider>> _outsiders = new(ListSeconds);
    private readonly HashSet<string> _invited = new();
    private OldAnswer? _link;
    private object? _code;
    private bool? _canCopy, _canShare;
    private string? _platform;

    /// <summary>What the page asks for all the time.</summary>
    private sealed record Mine(bool Junior, bool Moderator, int Requests, bool InParty, HashSet<long> Party);

    private OldPeopleGame(OldWatchUi ui)
    {
        _ui = ui;
        _models = new(ui, text => _hears?.Invoke(text));
    }

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register() => OldMenusInGame.Add("people", ui => new OldPeopleMenu(new OldPeopleGame(ui)));

    private float Now => Plex.Now(_ui);
    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("people: " + what, otherwise, read);
    private static void Attempt(Action<string?> done, Action act) => OldPeopleShared.Attempt("people", done, act);

    public void Close()
    {
        _doing.Clear();
        _models.Drop();
        foreach (var list in _lists.Values) list.Again();
        _cards.Clear();
        _hears = null;
        _mine.Again();
    }

    // ── Me ──

    private Mine Me() => _mine.Get(Now, () => new(
        Or("my age", null, OldPeopleShared.Junior) ?? false,
        Or("moderator", false, () => OldGame.Plain(OldGame.Static("OPMAPIOEIFG", "LJCEHEKKOOO")) is true || OldGame.Plain(OldGame.Static("OPMAPIOEIFG", "NCOPIGIIOBJ")) is true),
        Or("waiting requests", 0, () => OldGame.Items(OldGame.Static("EEGNOHOELBG", "EGHCPGHABGH")).Count(r => OldPeopleShared.Whole(OldGame.Call(r, "LIGOFFHEJJO")) == AsksMe)),
        Or("in a party", false, () => OldPeopleShared.Party() is { } party && OldGame.Get(party, "IsInParty") is true),
        Or("my party", new HashSet<long>(), PartyIds)))!;

    /// <summary>Who is in my party, without me.</summary>
    private static HashSet<long> PartyIds()
    {
        var ids = new HashSet<long>();
        if (OldPeopleShared.Party() is { } party && OldGame.Call(party, "GetPlayerIDs", false) is IEnumerable<int> all) foreach (var id in all) ids.Add(id);
        ids.Remove(OldPlayers.Me);
        return ids;
    }

    public bool Junior => Me().Junior;
    public bool Moderator => Me().Moderator;
    public int WaitingRequests => Me().Requests;
    public bool InParty => Me().InParty;

    // ── The lists ──

    public IReadOnlyList<OldPeoplePerson>? People(OldPeopleList list, OldPeopleSort sort, string search)
    {
        Look();
        if (list == OldPeopleList.Found) return Found(sort, search);
        var all = list == OldPeopleList.Requests ? Listed("Requests", sort, () => Requests(sort)) : Listed(list.ToString(), Source(list), sort);
        return Matching(all, search);
    }

    private static IReadOnlyList<OldPeoplePerson>? Matching(IReadOnlyList<OldPeoplePerson>? all, string search) => search.Length == 0 ? all
        : all?.Where(p => p.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || p.Username.Contains(search.TrimStart('@'), StringComparison.OrdinalIgnoreCase)).ToList();

    private static int Source(OldPeopleList list) => list switch
    {
        OldPeopleList.Friends => 1, OldPeopleList.Recent => 2, OldPeopleList.InRoom => 3, OldPeopleList.BlockingMe => 4, OldPeopleList.Party => 14, _ => 15,
    };

    private static int Order(OldPeopleSort sort) => sort switch
    {
        OldPeopleSort.Online => 5, OldPeopleSort.Level => 7, OldPeopleSort.Name => 8, OldPeopleSort.NameBackwards => 9, _ => 10,
    };

    private IReadOnlyList<OldPeoplePerson>? Listed(string name, int source, OldPeopleSort sort) => Listed(name, sort, () =>
    {
        var model = OldPeopleShared.Accounts(_models, name, source, Order(sort));
        if (model.Shown() is not { } accounts) return null;
        Tell(name, accounts.Count, model.Age);
        return accounts.Select(Person).Where(p => p.Id != OldPlayers.Me).ToList();
    });

    /// <summary>Another order is another list to the model. A mistake in one
    /// list costs that list.</summary>
    private IReadOnlyList<OldPeoplePerson>? Listed(string name, OldPeopleSort sort, Func<IReadOnlyList<OldPeoplePerson>?> read)
    {
        if (_order.TryGetValue(name, out var before) && before != sort) Forget(name);
        _order[name] = sort;
        if (!_lists.TryGetValue(name, out var reading)) _lists[name] = reading = new(ListSeconds);
        return reading.Get(Now, () =>
        {
            if (_broken.Contains(name)) return null;
            var worked = false;
            var people = Or(name, null, () => { var them = read(); worked = true; return them; });
            if (!worked) _broken.Add(name);
            return people;
        });
    }

    private void Tell(string what, int count, float seconds)
    {
        if (_told.Add(what)) Mod.Log.Msg($"[menus] people: {what}: {count}, {seconds:0.0} s after asking");
    }

    /// <summary>By name; the rest is only read for those on show.</summary>
    private OldPeoplePerson Person(object account)
    {
        var id = (long)OldPeopleShared.Whole(OldGame.Call(account, "ADDIBBGJMJO"));
        if (!_known.TryGetValue(id, out var player)) _known[id] = player = OldPlayers.From(account);
        return Named(player);
    }

    private static OldPeoplePerson Named(OldPlayer player) => new() { Id = player.Id, Name = player.Name, Username = player.Username, Picture = player.Picture };

    private IReadOnlyList<OldPeoplePerson>? Requests(OldPeopleSort sort)
    {
        var (found, waiting) = (new List<OldPeoplePerson>(), false);
        foreach (var relationship in OldGame.Items(OldGame.Static("EEGNOHOELBG", "EGHCPGHABGH")))
        {
            if (OldPeopleShared.Whole(OldGame.Call(relationship, "LIGOFFHEJJO")) != AsksMe) continue;
            if (OldPlayers.Find(OldPeopleShared.Whole(OldGame.Call(relationship, "JONBLJJNHFB")), out var loading) is { } player)
            {
                _known[player.Id] = player;
                found.Add(Named(player));
            }
            waiting |= loading;
        }
        if (waiting) return null;
        // When they asked is only in the message about it, which may be gone.
        var when = Or("when they asked", new Dictionary<long, DateTime>(), Times);
        var known = found.Where(p => when.ContainsKey(p.Id));
        var sorted = sort == OldPeopleSort.Oldest ? known.OrderBy(p => when[p.Id]) : known.OrderByDescending(p => when[p.Id]);
        return sorted.Concat(found.Where(p => !when.ContainsKey(p.Id))).ToList();
    }

    private static Dictionary<long, DateTime> Times()
    {
        var when = new Dictionary<long, DateTime>();
        foreach (var type in new[] { "CMCDFODMFMA", "PDNMHAFBHIB" })
            foreach (var message in OldGame.Items(OldGame.Static(type, "JJHJDFFOFGC")))
                if (OldPeopleShared.Whole(OldGame.Call(message, "LIGOFFHEJJO")) == FriendRequest && OldGame.Time(OldGame.Call(message, "KBPMBIJKBOM")) is { } time)
                    when[OldPeopleShared.Whole(OldGame.Call(message, "NJOKMAONLCM"))] = time;
        return when;
    }

    private IReadOnlyList<OldPeoplePerson>? Found(OldPeopleSort sort, string search)
    {
        if (search != _searched || _found is null)
        {
            Forget("Found");
            _searched = search;
            _found = Or("search", null, () => new OldAnswer(OldGame.Static("OPMAPIOEIFG", "FNMEIKBJNGJ", search)!));
            if (_found is null) _broken.Add("Found");
        }
        var found = Listed("Found", OldPeopleSort.Online, () =>
        {
            if (_found is not { Done: true, Failed: false } answer) return null;
            var players = OldGame.Items(answer.As(OldGame.ListOf(OldGame.Type("MIMFEOHELNC")))).Select(Person).ToList();
            foreach (var player in players) player.Online = Online(player.Id);
            return players;
        });
        return sort switch
        {
            OldPeopleSort.Name => found?.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            OldPeopleSort.NameBackwards => found?.OrderByDescending(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            _ => found?.OrderByDescending(p => p.Online).ToList(),
        };
    }

    public string? Problem(OldPeopleList list)
    {
        var failed = _broken.Contains(list.ToString()) || (list == OldPeopleList.Found ? _found?.Failed == true : _models.Known(list.ToString())?.Failed == true);
        return failed ? "These players couldn't be loaded. Check your connection and try again." : null;
    }

    public void Refresh(OldPeopleList list)
    {
        Forget(list.ToString());
        _cards.Clear();
        if (list == OldPeopleList.Found) _found = null;
    }

    private void Forget(string list)
    {
        _models.Forget(list);
        _lists.Remove(list);
        _broken.Remove(list);
    }

    // ── One of them ──

    public OldPeoplePerson? Person(long id)
    {
        Look();
        if (!_known.TryGetValue(id, out var player))
        {
            if (OldPlayers.Find(id) is not { } other) return null;
            _known[id] = player = other;
        }
        if (!_cards.TryGetValue(id, out var card)) card = (new(), 0);
        _cards[id] = card with { Used = Now };
        return card.Reading.Get(Now, () => Or("a player", null, () => Full(player))) ?? Named(player);
    }

    private OldModel Account(long id) => _models.Need("Card " + id, "RRUI.Data.AccountModel", it =>
        // Of all it can load, only the level.
        OldGame.Call(it, "Set", (int)id, false, false, true, false, false, false, false, false, false, false, false));

    private OldPeoplePerson Full(OldPlayer player)
    {
        var p = Named(player);
        var id = (int)player.Id;
        // What the game knows without asking; so a card has its buttons at once.
        var relationship = OldGame.Static("EEGNOHOELBG", "HEJAGBNBHFE", id);
        int Side(string getter) => relationship is null ? 0 : OldPeopleShared.Whole(OldGame.Call(relationship, getter)); // 1: I did, 2: they did, 3: both
        p.Friend = relationship is null ? OldPeopleFriend.None : OldPeopleShared.Whole(OldGame.Call(relationship, "LIGOFFHEJJO")) switch
        {
            Asked => OldPeopleFriend.Asked, AsksMe => OldPeopleFriend.AsksMe, Friends => OldPeopleFriend.Friends, _ => OldPeopleFriend.None,
        };
        p.Favorite = relationship is not null && OldGame.Call(relationship, "GCGMNABFLGL") is true;
        (p.Muted, p.Ignored, p.BlocksMe) = (Side("PNAKOFDIMLO") is 1 or 3, Side("POLDMNNPPLM") is 1 or 3, Side("POLDMNNPPLM") is 2 or 3);
        p.InMyParty = Me().Party.Contains(player.Id);
        if (p.Friend == OldPeopleFriend.AsksMe) p.Mutual = Mutual(id);

        var model = Account(player.Id);
        var presence = (model.Ready ? model.Get("PlayerPresence") : null) ?? OldGame.Static("RecNet.Matchmaking", "AJJAMBACOGD", id);
        p.Online = presence is not null && OldGame.Call(presence, "EDACGHBBPFD") is true;
        p.InMyRoom = presence is not null && Or("same room", false, () => OldPeopleShared.InMyRoom(presence));
        p.Presence = p.Online ? "" : "Offline";

        if (!model.Ready) return p;
        p.Presence = Or("presence", p.Presence, () => model.Text("FriendlyPresence"));
        p.Level = Or("level", 0, () => model.Get("Progression") is { } to ? OldPeopleShared.Whole(OldGame.Call(to, "NCFDGELBANL")) : 0);
        p.CanGoTo = !p.Ignored && !p.BlocksMe && Or("go to", false, () => OldGame.Call(model.It, "CanLocalJoinPlayer") is true);
        if (!p.CanGoTo && p.Online) p.WhyNot = Or("why not", "", () => OldGame.Call(model.It, "GetCannotGoToOrInviteReason") as string ?? "");
        return p;
    }

    private static bool Online(long id) => Or("online", false, () =>
        OldGame.Static("RecNet.Matchmaking", "AJJAMBACOGD", (int)id) is { } presence && OldGame.Call(presence, "EDACGHBBPFD") is true);

    /// <summary>"3 mutual friends", which the game asks for one by one.</summary>
    private string Mutual(int id) => Or("mutual friends", "", () =>
    {
        if (!_mutual.TryGetValue(id, out var answer)) _mutual[id] = answer = new(OldGame.Static("AGUI.StackedUI.MutualFriendsText", "GetNumMutualFriends", id)!);
        return answer.Number switch { null or 0 => "", 1 => "1 mutual friend", var many => $"{many} mutual friends" };
    });

    /// <summary>What is done by now, and which cards weren't on show for long.</summary>
    private void Look()
    {
        var now = Now;
        if (!_doing.Look(now) || _cards.Count <= CardsKept) return;
        foreach (var (id, _) in _cards.Where(card => now - card.Value.Used > 1).OrderBy(card => card.Value.Used).Take(_cards.Count - CardsKept).ToList())
        {
            _cards.Remove(id);
            _models.Forget("Card " + id);
        }
    }

    // ── What the buttons do ──

    public void Do(long id, OldPeopleAct act, Action<string?> done) => Attempt(done, () =>
    {
        _hears = null;
        void Ask(string method, params object[] more) =>
            OldPeopleShared.Then(_ui, OldGame.Static("EEGNOHOELBG", method, more.Prepend((int)id).ToArray()), problem => { Again(id); done(problem); });
        switch (act)
        {
            case OldPeopleAct.AddFriend when Person(id)?.Friend == OldPeopleFriend.AsksMe: Ask("IIFOFHCODCE"); break;
            case OldPeopleAct.AddFriend: Ask("HIEAIFDKNLJ", 0); break;
            case OldPeopleAct.Decline: Ask("IFKPJJOJODB"); break;
            case OldPeopleAct.Favorite: Ask("PGJDDCLOIKK"); break;
            case OldPeopleAct.Unfavorite: Ask("GBMNKMFIFPI"); break;
            case OldPeopleAct.Mute or OldPeopleAct.Unmute: Turn(id, "ToggleMute", p => p.Muted, act == OldPeopleAct.Mute, done); break;
            case OldPeopleAct.Ignore or OldPeopleAct.Unignore: Turn(id, "ToggleBlock", p => p.Ignored, act == OldPeopleAct.Ignore, done); break;
            case OldPeopleAct.PartyUp:
                _hears = done; // it says that it's sent, or why not
                OldGame.Call(Loaded(id).It, "SendPartyRequest", 2);
                break;
            case OldPeopleAct.GoTo:
                OldGame.Call(Loaded(id).It, "TryJoinPlayer");
                done(null); // the watch closes on the way
                break;
        }
    });

    /// <summary>The model does more than the request: it hides them, tells the room.</summary>
    private void Turn(long id, string method, Func<OldPeoplePerson, bool> state, bool wanted, Action<string?> done)
    {
        var model = Loaded(id);
        if (state(Full(_known[id])) != wanted) OldGame.Call(model.It, method);
        _doing.Add(Now, () => state(Full(_known[id])) == wanted, problem => { Again(id); done(problem); });
    }

    private OldModel Loaded(long id) => Account(id) is { Ready: true } model ? model : throw new InvalidOperationException("the player is still loading");

    private void Again(long id)
    {
        if (_cards.TryGetValue(id, out var card)) card.Reading.Again();
        foreach (var list in _lists.Values) list.Again();
        _mine.Again();
    }

    public void Report(long id, Action<string?> done) => Attempt(done, () =>
    {
        if (_ui.AnyWatch() is { } watch) OldGame.Call(watch, "ShowPlayerReportScreen", _known[id].Account, "PlayerProfile");
    });

    public void Open(OldPeoplePage page) => Attempt(_ => { }, () =>
    {
        if (_ui.AnyWatch() is not { } watch) return;
        if (page == OldPeoplePage.BlockList) OldGame.Call(OldMenusInGame.Flow(watch, "AGUI.StackedUI.PersonalBlockListScreen"), "ShowScreen");
        else OldGame.Call(OldMenusInGame.Flow(watch, "AGUI.StackedUI.PeopleWatchUIFlow"), "Button_FindPlatformFriends");
    });

    // ── The party ──

    public IReadOnlyList<OldPeoplePick>? ForParty(OldPeopleFrom from, OldPeopleSort sort, string search)
    {
        Look();
        if (from == OldPeopleFrom.Chats)
        {
            var chats = _chats.Get(Now, () => Or<IReadOnlyList<OldPeoplePick>?>("chats", Array.Empty<OldPeoplePick>(), Chats));
            return search.Length == 0 ? chats : chats?.Where(chat => chat.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        var people = from == OldPeopleFrom.HereNow ? Listed("InRoom", 3, sort) : Listed("OnlineFriends", 10, sort);
        if (people is null && _broken.Contains(from == OldPeopleFrom.HereNow ? "InRoom" : "OnlineFriends")) return Array.Empty<OldPeoplePick>();
        var party = Me().Party;
        return Matching(people, search)?.Where(p => !party.Contains(p.Id)).Select(p => new OldPeoplePick("player:" + p.Id, p.Name, "@" + p.Username, p.Picture)).ToList();
    }

    private IReadOnlyList<OldPeoplePick> Chats()
    {
        var chats = OldPeopleShared.Service("LCBDAJCENEE");
        var picks = new Dictionary<string, OldPeoplePick>();
        foreach (var list in new[] { "DGJFCOKKCHF", "CCHHMFPGPIE", "KLMOEBJIEOA" })
            foreach (var chat in OldGame.Items(OldGame.Call(chats, list)))
            {
                var key = "chat:" + Convert.ToInt64(OldGame.Call(chat, "AABPKEDIBFM"));
                if (picks.ContainsKey(key)) continue;
                var members = OldGame.Items(OldGame.Call(chat, "BMMKIGFPCNP")).Count();
                picks[key] = new(key, OldGame.Call(chat, "EFHLCPIOEGE", false) as string ?? "Chat", members == 0 ? "" : members == 1 ? "1 person" : $"{members} people", null);
            }
        Tell("Chats", picks.Count, 0);
        return picks.Values.ToList();
    }

    public void InviteToParty(IReadOnlyCollection<string> keys, Action<string?> done) => Attempt(done, () =>
    {
        if (OldPeopleShared.Party() is not { } party) { done("You can't invite anyone between rooms. Try again in a moment."); return; }
        // The game's own page has such a pause too, against floods of invitations.
        if (Now < _nextInvite) { done("Wait a few seconds before you invite more people."); return; }
        _nextInvite = Now + BetweenInvites;

        long[] Ids(string kind) => keys.Where(key => key.StartsWith(kind, StringComparison.Ordinal)).Select(key => long.Parse(key[kind.Length..])).ToArray();
        var type = OldGame.Type("MIMFEOHELNC");
        var players = Activator.CreateInstance(OldGame.ListOf(type))!;
        var ids = Ids("player:").Where(_known.ContainsKey).ToArray();
        foreach (var id in ids) OldGame.Call(players, "Add", _known[id].Account);
        if (ids.Length > 0) OldGame.Call(party, "InviteAccountsToParty", Game.As(players, OldGame.ListOf(type, "IReadOnlyList")), true);

        var left = Ids("chat:").ToHashSet();
        if (left.Count == 0) { done(null); return; }
        var message = Activator.CreateInstance(OldGame.Type("RecRoom.Chat.Runtime.PartyInviteMessageDetails"), OldPlayers.Find(OldPlayers.Me)?.Name ?? "")!;
        _doing.Add(Now, () =>
        {
            foreach (var id in left.ToList())
            {
                var chat = _models.Need("Chat " + id, "RRUI.Data.ChatThreadModel", it => OldGame.Call(it, "Set", id, false, false, false, false));
                if (chat.Ready && OldGame.Call(chat.It, "CanSendMessage", message) is true && OldGame.Call(chat.It, "TrySendMessage", message, null) is true) left.Remove(id);
            }
            return left.Count == 0;
        }, problem => done(problem is null ? null : left.Count == 1 ? "One chat didn't get the invitation." : $"{left.Count} chats didn't get the invitation."));
    });

    public void LeaveParty(Action<string?> done) => Attempt(done, () =>
    {
        if (OldPeopleShared.Party() is { } party) OldGame.Call(party, "LeaveCurrentParty");
        Again(0);
        done(null);
    });

    // ── Friends who don't play yet ──

    public string Platform => _platform ??= Or("platform", "platform", () => OldGame.Get(OldPeopleShared.One("PlatformManager"), "PlatformName") as string is { Length: > 0 } name ? name : "platform");
    public bool CanCopy => _canCopy ??= Or("copying", false, () => OldGame.Call(Links, "get_PlatformCanCopy") is true);
    public bool CanShare => _canShare ??= Or("sharing", false, () => OldGame.Call(Links, "get_PlatformCanShare") is true);

    private static object Links => OldPeopleShared.One("RecRoom.Sharing.LinkManager");
    private static object FriendLink => OldGame.Call(Links, "GetHandler", 0) ?? throw new InvalidOperationException("the game makes no friend links");

    public string? InviteLink => Code() is not { } code ? null
        : code is string problem ? problem
        : OldPeopleShared.Words(code, "NEBKAJFFCFI") is { Length: > 0 } url ? url : OldPeopleShared.Words(code, "PPOIFEDKECL");

    /// <summary>The link with its code once it's made; a text if that failed.</summary>
    private object? Code()
    {
        if (_code is not null) return _code;
        _link ??= Or("invite link", null, () => new OldAnswer(OldGame.Call(FriendLink, "Create", new object?[] { null })!));
        if (_link is null || _link.Failed) return _code = "Your link couldn't be made. Open this page again later.";
        if (!_link.Done) return null;
        _code = Or("invite link", null, () => _link.As(OldGame.Type("RecRoom.Sharing.ActionCode+JHFINLIBHEG"))) ?? "Your link couldn't be made. Open this page again later.";
        Tell("Invite link", 1, 0);
        return _code;
    }

    public void CopyLink(Action<string?> done) => Attempt(done, () =>
    {
        if (Code() is not { } code || code is string) { done("There is no link to copy yet."); return; }
        done(OldGame.Call(Links, "PlatformCopy", 0, OldPeopleShared.Words(code, "PPOIFEDKECL"), OldPeopleShared.Words(code, "NEBKAJFFCFI")) is true ? null : OldPeopleShared.Trouble);
    });

    public void ShareLink(Action<string?> done) => Attempt(done, () =>
    {
        if (Code() is not { } code || code is string) { done("There is no link to share yet."); return; }
        var shared = OldGame.Call(FriendLink, "PlatformShareOrCopy", FriendLink, OldPeopleShared.Words(code, "PPOIFEDKECL"), OldPeopleShared.Words(code, "NEBKAJFFCFI"), false);
        done(shared is true ? null : OldPeopleShared.Trouble);
    });

    public IReadOnlyList<OldPeopleOutsider>? Outsiders(string search)
    {
        Look();
        var all = _outsiders.Get(Now, () => Or<IReadOnlyList<OldPeopleOutsider>?>("friends who don't play", Array.Empty<OldPeopleOutsider>(), () =>
        {
            var model = _models.Need("Outsiders", "RRUI.Data.PlatformFriendOrContactListModel", _ => { });
            if (!model.Ready) return model.Failed ? Array.Empty<OldPeopleOutsider>() : null;
            var friends = OldGame.Items(OldGame.Call(model.It, "PEDCIMGMMOL")).Select(friend =>
            {
                var id = OldPeopleShared.Words(friend, "DNAIIBFCJLF");
                return new OldPeopleOutsider(id, OldPeopleShared.Words(friend, "PBPGPHMFGHP"), null, _invited.Contains(id));
            }).Where(friend => friend.Key.Length > 0).OrderBy(friend => friend.Name, StringComparer.OrdinalIgnoreCase).ToList();
            Tell("Friends who don't play", friends.Count, model.Age);
            return friends;
        }));
        return search.Length == 0 ? all : all?.Where(friend => friend.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public void InviteOutsider(string key, Action<string?> done) => Attempt(done, () =>
    {
        if (Code() is not { } code || code is string) { done("Your link isn't ready yet. Try again in a moment."); return; }
        _hears = done;
        var model = _models.Need("Outsider " + key, "RRUI.Data.PlatformFriendOrContactModel", it =>
        {
            OldGame.Call(it, "Set", key);
            OldGame.Call(it, "SetFriendCodeAndUrl", code);
        });
        _doing.Add(Now, () =>
        {
            if (_invited.Contains(key)) return OldGame.Get(model.It, "HasBeenInvited") is true;
            if (!model.Ready) return false;
            OldGame.Call(model.It, "BHDAABNDHJK", key);
            _invited.Add(key);
            return false;
        }, problem =>
        {
            if (problem is not null) _invited.Remove(key);
            _outsiders.Again();
            done(problem);
        });
    });
}
