// The player's own pages, from the game's own models and services.
//
// What others may see comes from AccountModel, like on anyone's page; what only
// the player knows (e-mail, phone, privacy) from the account the game is logged
// in with. Changes go through the same calls as on the game's new pages.
// E-mail addresses, phone numbers and codes never go in the log.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;

namespace DorkNet.ClientMod;

internal sealed class OldMeGame : IOldMeData
{
    private const string Trouble = "That didn't work. Try again in a moment.", WrongCode = "Invalid Video Partner code";
    private const string Accounts = "OPMAPIOEIFG", Links = "RecRoom.Sharing.LinkManager", Subscribers = "subscribers", Subscriptions = "subscriptions";
    private const float ListSeconds = 5, PeopleSeconds = 1, Patience = 8, DialogSeconds = 300, PageSeconds = 2, SamePageSeconds = 15;
    private const int Tokens = 2, InfluencerCode = 6, FriendCode = 0, AskForText = 0x1D, Affirmative = 1, NextPage = 2, Member = 10;
    private const int MySubscriptions = 5, OfCreator = 5, ShowcaseOf = 7, ClubsOfCreator = 4;
    private static readonly int[] Cheers = { 0, 10, 20, 30, 40, 9000 };

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly Dictionary<string, OldReading<IReadOnlyList<Item>>> _lists = new();
    private readonly Dictionary<string, (object From, string Search, IReadOnlyList<OldMeThing> Things)> _things = new();
    private readonly Dictionary<string, OldReading<IReadOnlyList<OldMePerson>>> _people = new();
    private readonly Dictionary<string, int> _sorts = new();
    /// <summary>The filter each list was last asked with.</summary>
    private readonly Dictionary<string, string> _asked = new();
    private readonly HashSet<string> _broken = new(), _told = new();
    private readonly Dictionary<int, object> _badges = new();
    private readonly Dictionary<string, Change> _changes = new();

    private readonly OldReading<OldMeAccount> _me = new();
    /// <summary>What the game said last, without what was changed here. Also
    /// there while another page is on top of ours.</summary>
    private OldMeAccount? _said;
    private string? _problem, _ageLink;
    private OldAnswer? _club, _emojis;
    private Flag? _password, _activity;
    private IReadOnlyList<string>? _emojiList;
    private (int Badge, float Until, Action<string?> Done)? _badge;
    private (string Token, float At) _page = ("", float.MinValue);

    /// <param name="Number">Cheers or members: what a list can be sorted by.</param>
    private sealed record Item(OldMeThing Thing, int Number, DateTime? When);

    /// <summary>Something the player changed here. The game's own account
    /// follows when the server says so; until then it shows as it was before.</summary>
    private sealed record Change(Func<OldMeAccount, object?> Of, object? Before, Func<OldMeAccount, OldMeAccount> With);

    /// <summary>A yes or no the server is asked for.</summary>
    private sealed class Flag
    {
        private readonly object _promise;
        private readonly OldAnswer _answer;
        public Flag(object promise) => (_promise, _answer) = (promise, new OldAnswer(promise));
        public bool Failed => _answer.Failed;
        public bool? Value => _answer.Done && !_answer.Failed ? OldGame.Unboxed(OldGame.Field(_promise, "KGFIMLECODA")) as bool? : null;
    }

    private OldMeGame(OldWatchUi ui)
    {
        _ui = ui;
        _models = new(ui, _ => { }); // the menu says how everything went itself
    }

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register() => OldMenusInGame.Add("me", ui => new OldMeMenu(new OldMeGame(ui)));

    private float Now => Plex.Now(_ui);

    // ── The player ──

    public OldMeAccount? Me => _me.Get(Now, Read);

    string? IOldMeData.Trouble(string what) => what switch
    {
        "me" => _problem,
        "emojis" => _emojis?.Failed == true ? "The emojis couldn't be loaded. Check your connection and try again." : null,
        _ => _broken.Contains(Key(what)) || _models.Known(Key(what))?.Failed == true ? "This list couldn't be loaded. Check your connection and try again." : null,
    };

    public void Retry(string what)
    {
        if (what == "emojis") { _emojis = null; return; }
        if (what != "me" && _models.Known(Key(what)) is not null)
        {
            _models.Forget(Key(what));
            _broken.Remove(Key(what));
            return;
        }
        // What comes with the account comes back with it.
        _models.Forget("Account");
        _broken.Clear();
        _club = null;
        _problem = null;
        _me.Again();
    }

    public void Close()
    {
        _models.Drop();
        // Both may be different when the page is back on show.
        (_password, _activity, _badge) = (null, null, null);
        _broken.Clear();
        _page = ("", float.MinValue);
        _me.Again();
    }

    /// <summary>What the list is kept under: rooms have one for each filter.</summary>
    private string Key(string list) => _asked.TryGetValue(list, out var filter) ? Key(list, filter) : list;
    private static string Key(string list, string filter) => filter.Length > 0 ? $"{list}:{filter}" : list;

    private OldModel Account() => _models.Need("Account", "RRUI.Data.AccountModel", it =>
        // Bio, reputation, level, subscribers, new announcements, portfolio,
        // phone notifications, influencer, whom they support, platform, private room names.
        OldGame.Call(it, "Set", (int)OldPlayers.Me, true, true, true, true, false, true, false, true, true, true, false));

    /// <summary>For what the page can do without.</summary>
    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("me: " + what, otherwise, read);

    private OldMeAccount? Read()
    {
        var model = Account();
        if (!model.Ready || OldGame.Static(Accounts, "ODGLAFHKFDL") is not { } account)
        {
            if (model.Failed || model.Late && model.Ready) _problem = "Your profile couldn't be loaded. Check your connection and try again.";
            return null;
        }
        _problem = null;
        Tell("the account", "loaded", model);

        var who = OldPlayers.From(account);
        var (level, progress) = Or("level", (0, 0f), () => model.Get("Progression") is { } to
            ? (Whole(OldGame.Call(to, "NCFDGELBANL")), Convert.ToSingle(OldGame.Plain(OldGame.Call(to, "JIHCBHFJCIF")))) : (0, 0f));
        var me = new OldMeAccount
        {
            Username = who.Username,
            DisplayName = who.Name,
            Emoji = Or("emoji", "", () => Words(account, "MEDPFPIFKOO")),
            Bio = model.Text("Bio"),
            Picture = who.Picture,
            Banner = who.Banner,
            Junior = who.Junior,
            Level = level,
            Progress = progress,
            Friends = Or("friends", 0, () => OldGame.Items(OldGame.Static("EEGNOHOELBG", "EGHCPGHABGH")).Count()),
            Subscribers = Or("subscribers", 0, () => (int)(OldGame.Maybe(model.Get("SubscriberCount")) as long? ?? 0)),
            Tokens = Or("tokens", 0L, () => OldGame.Maybe(OldGame.Static("DCFKEFHJAGC", "CELHNIHHGLJ", Tokens, null)) as long? ?? 0),
            Plus = Or("RR+", false, () => OldGame.Static("EAIGBBHMIKM", "JDKLOJAKAMC") is { } plus && OldGame.Call(plus, "ONIKEPGMKHJ") is true),
            InParty = Or("party", false, () => LocalPlayer() is { } player && OldGame.Get(player, "IsInParty") is true),
            HasPassword = Or<bool?>("password", true, HasPassword),
            Email = Or("e-mail", "", () => Words(account, "ABFKLOMEEKI")),
            Phone = Or("phone", "", () => Words(account, "OHCCCPOFLKC")),
            Badge = Or("badge", -1, () => Cheers.Where(cheer => OldGame.Call(model.It, "IsSelectedCheer", cheer) is true).Append(-1).First()),
            EarnedBadges = Or("badges", new List<int>(), () => Cheers.Where(cheer => OldGame.Call(model.It, "HasEarnedCheer", cheer) is true).ToList()),
            Pronouns = Or("pronouns", 0, () => Whole(OldGame.Call(account, "BNKCCJINBLC"))),
            Pride = Or("pride", 0, () => Whole(OldGame.Call(account, "NFECJDINMKJ"))),
            VisibleTo = Or("visibility", OldMeVisible.All, () => (OldMeVisible)Whole(OldGame.Call(Settings(), "JNMKAEINDLI"))),
            TellsFriends = Or("notifying friends", false, () => OldGame.Static("PDNMHAFBHIB", "AABDOIFKHLI") is true),
            ShowsActivity = Or("recent activity", false, () => (_activity ??= new Flag(OldGame.Static(Accounts, "KJBEHCJFFGG", (int)who.Id)!)).Value == true),
            ShinyNametag = Or("nametag", false, () => OldGame.Call(Settings(), "CLBKGMCIADB") is true),
            Partner = model.Is("IsInfluencer"),
            Supports = Or("whom I support", null, () => OldGame.Maybe(model.Get("SupportedInfluencerId")) is long partner && OldPlayers.Find(partner) is { } supported ? Person(supported) : null),
            Linked = Or<(string, string)?>("platform", null, () => model.Text("PlatformNetworkName") is { Length: > 0 } platform && model.Text("PlatformDisplayName") is { Length: > 0 } name ? (platform, name) : null),
            Creations = Or("creations", true, () => OldGame.Static("JELENGCOCLA", "BIPMIENEACF") is true),
            CanDelete = model.Is("CanDeleteAccount"),
            CanQuit = Or("quit", false, () => Session().Is("CanQuit")),
            CreatorClub = Or("creator club", 0L, () => Club() ?? 0),
        };
        _said = me;
        me = Changed(me);
        Check(me);
        return me;
    }

    /// <summary>With what the player changed, as long as the game still has
    /// the old value.</summary>
    private OldMeAccount Changed(OldMeAccount me)
    {
        var now = me;
        foreach (var (what, change) in _changes.ToList())
            if (Equals(change.Of(me), change.Before)) now = change.With(now);
            else _changes.Remove(what);
        return now;
    }

    /// <summary>When the server won't say, the page to change it is the safe one.</summary>
    private bool? HasPassword()
    {
        _password ??= new Flag(OldGame.Static("LBNJFPOLCDL", "LKEHLNAAEMA")!);
        return _password.Failed ? true : _password.Value;
    }

    private OldModel Session() => _models.Need("Session", "RRUI.Data.SessionModel", _ => { });

    private static object? LocalPlayer() => OldGame.Static("Player", "get_LocalPlayerExists") is true ? OldGame.Static("Player", "get_LocalPlayer") : null;

    /// <summary>The game's settings. It keeps its services in a container, by
    /// their interface.</summary>
    private static object Settings() => Service("JDFENMFDINB");

    private static object Service(string type)
    {
        var container = OldGame.Static("GOBKBBJHBCO", "OICLHHKAKJL")!;
        var find = container.GetType().GetMethods().First(m => m.Name == "HEJAGBNBHFE" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
        return find.MakeGenericMethod(OldGame.Type(type)).Invoke(container, new object?[] { null }) ?? throw new InvalidOperationException($"the game has no {type} yet");
    }

    private long? Club()
    {
        _club ??= new OldAnswer(OldGame.Static("IKMMOCKDKAF", "IJLBIFJNKEO", (int)OldPlayers.Me)!);
        return _club.Number is > 0 and var club ? club : null;
    }

    private static OldMePerson Person(OldPlayer player) => new($"{player.Id}", player.Name, "@" + player.Username, player.Picture);

    public object? BadgeIcon(int badge)
    {
        if (_badges.TryGetValue(badge, out var known) && _ui.Alive(known)) return known;
        var icon = Or("badge pictures", null, () => OldGame.Static("RRUI.CheersBadgeConfig", "get_Instance") is { } all ? OldGame.Call(all, "CDHBPPEDDAN", badge) : null);
        if (icon is null) return null;
        return _badges[badge] = icon;
    }

    // ── The portfolio ──

    public IReadOnlyList<OldMeThing>? Things(string kind, string filter, string search)
    {
        var list = kind == "rooms" ? filter : "";
        _asked[kind] = list;
        if (All(kind, list) is not { } all) return null;
        var key = Key(kind, filter);
        if (_things.TryGetValue(key, out var made) && ReferenceEquals(made.From, all) && made.Search == search) return made.Things;
        IEnumerable<Item> shown = all;
        if (search.Length > 0) shown = shown.Where(item => item.Thing.Name.Contains(search, StringComparison.OrdinalIgnoreCase));
        if (kind == "photos") shown = filter == "cheers" ? shown.OrderByDescending(item => item.Number).ThenByDescending(item => item.When) : shown.OrderByDescending(item => item.When);
        var things = shown.Select(item => item.Thing).ToList();
        _things[key] = (all, search, things);
        return things;
    }

    public int? Count(string kind) => kind switch
    {
        Subscribers => Me?.Subscribers,
        Subscriptions => People(kind, _sorts.GetValueOrDefault(kind, 2), "")?.Count,
        _ => All(kind, kind == "rooms" ? "all" : "")?.Count,
    };

    private IReadOnlyList<Item>? All(string kind, string filter)
    {
        var key = Key(kind, filter);
        if (!_lists.TryGetValue(key, out var reading)) _lists[key] = reading = new(ListSeconds);
        return reading.Get(Now, () => Listing<IReadOnlyList<Item>>(key, () =>
        {
            var items = kind switch
            {
                "rooms" => Rooms(key, filter),
                "inventions" => Owned("OwnedInventions", it => Made(Key64(it, "FDANFCJIOOC"), Words(it, "PBPGPHMFGHP"), Image(it, "LBODOGDPCIG"), Whole(OldGame.Call(it, "DIOBGJLKJKI")), "cheer")),
                "clothing" => Owned("OwnedCustomAvatarItems", it => Made(OldGame.Call(OldGame.Call(it, "JNDOKABABBB")!, "ToString") as string ?? "", Words(it, "PBPGPHMFGHP"), Image(it, "BFMACPKMHKG"), Whole(OldGame.Call(it, "KIMEHCNCKDP")), "token")),
                "photos" => Owned("OwnedPhotos", it =>
                {
                    var when = OldGame.Time(OldGame.Call(it, "KNFOANAFIFN"));
                    return Made(Key64(it, "ECKNNMEEKDJ"), Day(when), Image(it, "LBODOGDPCIG"), Whole(OldGame.Call(it, "DIOBGJLKJKI")), "cheer", when);
                }),
                "announcements" => Announcements(),
                _ => Listed("clubs", "RRUI.Data.ClubListModel", it =>
                {
                    OldGame.Set(it, "source", ClubsOfCreator);
                    OldGame.Set(it, "CreatorAccountId", (int)OldPlayers.Me);
                }, club => Made(Key64(club, "BLBABPJPBCG"), Words(club, "PBPGPHMFGHP"), Image(club, "MFCEAGJKKJL"), Whole(OldGame.Call(club, "ILOJOEMBMIB")), "member")),
            };
            if (items is not null) Tell(key, $"{items.Count}", _models.Known(key) ?? Account());
            return items;
        }));
    }

    private static Item Made(string id, string name, string? picture, int number, string of, DateTime? when = null) =>
        new(new(id, name, number > 0 ? $"{number.ToString("N0", CultureInfo.InvariantCulture)} {of}{(number == 1 ? "" : "s")}" : "", picture), number, when);

    /// <summary>A mistake in one list costs that list.</summary>
    private T? Listing<T>(string key, Func<T?> read) where T : class
    {
        if (_broken.Contains(key)) return null;
        var worked = false;
        var value = Or(key, null, () => { var it = read(); worked = true; return it; });
        if (!worked) _broken.Add(key);
        return value;
    }

    /// <summary>What the account model lists by itself.</summary>
    private List<Item>? Owned(string list, Func<object, Item> item)
    {
        if (Account() is not { Ready: true } model) return null;
        if (model.Get(list) is { } items) return OldGame.Items(items).Select(item).ToList();
        return model.Late ? throw new InvalidOperationException("it never came") : null;
    }

    private List<Item>? Listed(string key, string type, Action<object> set, Func<object, Item> item) => _models.Need(key, type, set).Shown()?.Select(item).ToList();

    private List<Item>? Rooms(string key, string filter) => Listed(key, "RRUI.Data.RoomListModel", it =>
    {
        OldGame.Set(it, "source", filter == "showcase" ? ShowcaseOf : OfCreator);
        if (filter != "showcase") OldGame.Set(it, "PlayerCreatedRoomsFilter", filter switch { "created" => 1, "co-owned" => 2, _ => 0 });
        OldGame.Set(it, "CreatorAccountId", (int)OldPlayers.Me);
    }, room => Made(Key64(room, "JDMFAGDAABC"), "^" + Words(room, "PBPGPHMFGHP"), Image(room, "LBODOGDPCIG"),
        OldGame.Call(room, "NHNPKMPKNGE") is { } stats ? Whole(OldGame.Call(stats, "DIOBGJLKJKI")) : 0, "cheer"));

    /// <summary>What I told my subscribers; a press opens the club.</summary>
    private List<Item>? Announcements()
    {
        if (Club() is not { } club) return _club is { Done: true } ? new() : null;
        return Listed("announcements", "RRUI.Data.ClubAnnouncementListModel", it => OldGame.Call(it, "Set", club), it =>
        {
            var when = OldGame.Time(OldGame.Call(it, "KNFOANAFIFN"));
            return new(new($"{club}", Words(it, "HGPFNGJDAKM"), Day(when), Image(it, "LBODOGDPCIG")), 0, when);
        });
    }

    // ── Subscribers and subscriptions ──

    public IReadOnlyList<OldMePerson>? People(string list, int sort, string search)
    {
        if (_sorts.TryGetValue(list, out var before) && before != sort)
        {
            _models.Forget(list);
            _people.Remove(list);
            _broken.Remove(list);
        }
        _sorts[list] = sort;
        if (!_people.TryGetValue(list, out var reading)) _people[list] = reading = new(list == Subscribers ? PeopleSeconds : ListSeconds);
        if (reading.Get(Now, () => Listing<IReadOnlyList<OldMePerson>>(list, () => list == Subscribers ? MySubscribers(sort) : MySubscribed(sort))) is not { } all) return null;
        if (search.Length == 0) return all;
        var found = all.Where(person => person.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || person.Detail.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count > 0 || !HasMore(list)) return found;
        LoadMore(list); // they may be further down
        return null;
    }

    private IReadOnlyList<OldMePerson>? MySubscribed(int sort)
    {
        var model = _models.Need(Subscriptions, "RRUI.Data.AccountListModel", it =>
        {
            OldGame.Set(it, "defaultSource", MySubscriptions);
            OldGame.Set(it, "sortCriteria", sort);
            foreach (var them in new[] { "includeLocalPlayer", "includeJuniors", "includeOffline" }) OldGame.Set(it, them, true);
        });
        if (model.Shown() is not { } accounts) return null;
        Tell(Subscriptions, $"{accounts.Count}", model);
        return accounts.Select(account => Person(OldPlayers.From(account))).ToList();
    }

    private IReadOnlyList<OldMePerson>? MySubscribers(int sort)
    {
        if (Club() is not { } club) return _club is { Done: true } ? Array.Empty<OldMePerson>() : null;
        var model = _models.Need(Subscribers, "RRUI.Data.CreatorClubMembershipListModel", it =>
        {
            // Both what it is and what it goes back to when it starts over.
            foreach (var type in new[] { "defaultMembershipType", "DGJAFEEILNK" }) OldGame.Set(it, type, Member);
            foreach (var order in new[] { "defaultMembershipSortCriteria", "DCEHDLDFBAO" }) OldGame.Set(it, order, sort);
            OldGame.Set(it, "infiniteScrollMaxNumInMemoryPages", int.MaxValue); // it would refuse the eleventh
            OldGame.Call(it, "DEOHNFKPNPL", club);
        });
        if (!model.Ready) return null;
        var (people, waiting) = (new List<OldMePerson>(), false);
        foreach (var membership in OldGame.Items(model.Get("ClubMemberships")))
        {
            if (OldPlayers.Find(Whole(OldGame.Call(membership, "ADDIBBGJMJO")), out var loading) is { } player) people.Add(Person(player));
            waiting |= loading;
        }
        if (waiting) return null;
        Tell(Subscribers, $"{people.Count}", model);
        return people;
    }

    public bool HasMore(string list) => list == Subscribers && NextToken() is not null;

    public void LoadMore(string list)
    {
        if (list != Subscribers || NextToken() is not { } token || _models.Known(Subscribers) is not { } model) return;
        var wait = token == _page.Token ? SamePageSeconds : PageSeconds;
        if (Now < _page.At + wait) return;
        _page = (token, Now);
        Or("more subscribers", 0, () => { OldGame.Call(model.It, "RefreshPage", token, NextPage); return 0; });
        if (_people.TryGetValue(list, out var reading)) reading.Again();
    }

    /// <summary>Where the list goes on; null at its end.</summary>
    private string? NextToken() => Or<string?>("the end of the subscribers", null, () =>
        _models.Known(Subscribers) is { Ready: true } model && model.Get("InfiniteScrollListState") is { } state && OldGame.Call(state, "ELBFBNAEJLP") is string { Length: > 0 } token ? token : null);

    // ── Lists to pick from ──

    public IReadOnlyList<string>? Emojis => _emojiList ??= Or<IReadOnlyList<string>?>("emojis", null, () =>
    {
        _emojis ??= new OldAnswer(OldGame.Static(Accounts, "OCLADNJMPMI")!);
        return _emojis.As(OldGame.ListOf(typeof(string), "IReadOnlyList")) is { } all ? OldGame.Items(all).OfType<string>().ToList() : null;
    });

    public IReadOnlyList<(string Country, string Code)> DialCodes => OldMeCountries.All;

    // ── Changes ──

    public void SetUsername(string name, Action<string?> done) => Send("username", done, () => OldGame.Static(Accounts, "NJOGHPOIEFP", name), me => me.Username, me => me with { Username = name });
    public void SetDisplayName(string name, Action<string?> done) => Send("name", done, () => OldGame.Static(Accounts, "DNOKELLGHFG", name), me => me.DisplayName, me => me with { DisplayName = name });
    public void SetBio(string bio, Action<string?> done) => Send("bio", done, () => OldGame.Static(Accounts, "HFLDJIFDHAI", bio), me => me.Bio, me => me with { Bio = bio });
    public void SetEmoji(string emoji, Action<string?> done) => Send("emoji", done, () => OldGame.Static(Accounts, "OPCMHKPNCJL", emoji), me => me.Emoji, me => me with { Emoji = emoji });
    public void SetPronouns(int flags, Action<string?> done) => Send("pronouns", done, () => OldGame.Static(Accounts, "OKMNEFFJHJK", flags), me => me.Pronouns, me => me with { Pronouns = flags });
    public void SetPride(int flags, Action<string?> done) => Send("pride", done, () => OldGame.Static(Accounts, "AGCFHIMNBHN", flags), me => me.Pride, me => me with { Pride = flags });
    public void SetPicture(OldMeThing photo, Action<string?> done) => Send("picture", done, () => OldGame.Static(Accounts, "IHAEDFPNIFN", long.Parse(photo.Id)), me => me.Picture, me => me with { Picture = photo.Picture });
    public void SetBanner(OldMeThing photo, Action<string?> done) => Send("banner", done, () => OldGame.Static(Accounts, "EKEBFJBMBBD", long.Parse(photo.Id)), me => me.Banner, me => me with { Banner = photo.Picture });
    public void SetEmail(string email, Action<string?> done) => Send("e-mail", done, () => OldGame.Static(Accounts, "HMNHFICIDBM", email, true), me => me.Email, me => me with { Email = email });
    public void SetShowsActivity(bool on, Action<string?> done) => Send("recent activity", done, () => OldGame.Static(Accounts, "PNEDPCJCKHI", on), me => me.ShowsActivity, me => me with { ShowsActivity = on });
    public void SupportPartner(OldMePerson partner, Action<string?> done) => Send("partner", done, () => OldGame.Static("IBEEFFGHGND", "AOFHIMHDDCP", int.Parse(partner.Id)), me => me.Supports?.Id, me => me with { Supports = partner });
    public void UnlinkDevice(Action<string?> done) => Send("unlink", done, () => OldGame.Static("LBNJFPOLCDL", "KJOCKNGDMBJ"));
    public void ImportFriends(Action<string?> done) => Send("friend link", done, () => OldGame.Call(OldGame.Static(Links, "get_Instance")!, "CreateAndShare", FriendCode, false, null));

    public void SetVisibleTo(OldMeVisible who, Action<string?> done) => AtOnce(done, () => OldGame.Call(Settings(), "KMJFPDBOPMB", (int)who));
    public void SetTellsFriends(bool on, Action<string?> done) => AtOnce(done, () => OldGame.Static("PDNMHAFBHIB", "EDIFLPPBNLJ", on));
    public void SetShinyNametag(bool on, Action<string?> done) => AtOnce(done, () => OldGame.Call(Settings(), "CEHGMEJOCPA", on));
    public void LeaveParty(Action<string?> done) => AtOnce(done, () =>
    {
        if (LocalPlayer() is { } player && OldGame.Get(player, "PlayerParty") is { } party) OldGame.Call(party, "LeaveCurrentParty");
    });

    /// <summary>Something the game does at once.</summary>
    private void AtOnce(Action<string?> done, Action act) => Attempt(done, () =>
    {
        act();
        _me.Again();
        done(null);
    });

    /// <summary>Something the server has to agree to.</summary>
    private void Send(string what, Action<string?> done, Func<object?> ask, Func<OldMeAccount, object?>? of = null, Func<OldMeAccount, OldMeAccount>? with = null) => Attempt(done, () =>
    {
        var before = _said is { } said ? of?.Invoke(said) : null;
        OldWaiting.Then(_ui, new OldAnswer(ask()!), answer =>
        {
            if (Refusal(answer) is { } problem) { done(problem); return; }
            if (of is not null && with is not null) _changes[what] = new(of, before, with);
            _me.Again();
            done(null);
        });
    });

    /// <summary>Why something didn't work, in the server's words when they are
    /// meant to be read; null if it did.</summary>
    private static string? Refusal(OldAnswer? answer)
    {
        if (answer is null) return "The server didn't answer. Try again in a moment.";
        if (!answer.Failed) return null;
        return answer.Problem is { Length: > 3 and < 140 } why && why.Contains(' ') && why.IndexOfAny(new[] { '{', '<', '/', '\n' }) < 0 ? why : Trouble;
    }

    /// <summary>The model does it without saying when it's done, so the badge
    /// is looked at.</summary>
    public void SetBadge(int badge, Action<string?> done) => Attempt(done, () =>
    {
        if (Me is not { } me) { done(Trouble); return; }
        // Pressing the one that is on takes it off.
        OldGame.Call(Account().It, "UpdateSelectedCheer", badge < 0 ? me.Badge : badge);
        _badge = (badge, Now + Patience, done);
        _me.Again();
    });

    private void Check(OldMeAccount me)
    {
        if (_badge is not { } badge || me.Badge != badge.Badge && Now < badge.Until) return;
        _badge = null;
        badge.Done(me.Badge == badge.Badge ? null : Trouble);
    }

    // ── Phone: the server sends a code, and the game's own dialog asks for it ──

    public void SetPhone(string dialCode, string number, Action<string?> done) => Attempt(done, () =>
    {
        var phone = dialCode + number;
        OldWaiting.Then(_ui, new OldAnswer(OldGame.Static(Accounts, "JLKOPPLDPFL", phone)!), sent =>
        {
            if (Refusal(sent) is { } problem) done(problem);
            else Attempt(done, () => AskForCode(phone, done));
        });
    });

    private void AskForCode(string phone, Action<string?> done)
    {
        if (_ui.AnyWatch() is not { } watch) { done(Trouble); return; }
        var said = OldGame.Call(watch, "ShowConfirmationDialog", AskForText, "Verify phone", "Type the code we sent to your phone.", "Submit", "Cancel", "", -9, true, true)!;
        Then(new OldAnswer(said), DialogSeconds, answer => Attempt(done, () =>
        {
            var code = Pressed(answer, said) == Affirmative ? (OldGame.Get(OldGame.Get(OldGame.Get(watch, "ConfirmationDialog")!, "TextInputField")!, "Text") as string ?? "").Trim() : "";
            if (code.Length == 0) { done("Your phone number wasn't added."); return; }
            Send("phone", done, () => OldGame.Static(Accounts, "CPEAIHKGGHK", phone, code), me => me.Phone, me => me with { Phone = phone });
        }));
    }

    /// <summary>The button of a dialog of the game's. Its number sits in a box
    /// of its own type.</summary>
    private static int Pressed(OldAnswer? answer, object said) =>
        answer is { Done: true, Failed: false } && OldGame.Field(said, "KGFIMLECODA") is var box && box != IntPtr.Zero ? Marshal.ReadInt32(IL2CPP.il2cpp_object_unbox(box)) : -1;

    /// <summary>As OldWaiting, for what takes a player longer than a server.</summary>
    private void Then(OldAnswer answer, float seconds, Action<OldAnswer?> then)
    {
        var until = Now + seconds;
        void Look(OldAnswer? came)
        {
            if (came is null && Now < until) OldWaiting.Then(_ui, answer, Look);
            else then(came);
        }
        OldWaiting.Then(_ui, answer, Look);
    }

    // ── Video Partners ──

    public void FindPartner(string code, Action<OldMePerson?, string?> done)
    {
        void Fail(string? problem) => done(null, problem);
        Attempt(Fail, () =>
        {
            if (OldGame.Static(Links, "GetWellFormattedActionCode", code) is not string { Length: > 0 } tidy) { Fail(WrongCode); return; }
            OldWaiting.Then(_ui, new OldAnswer(OldGame.Static("CKBKHENHCAN", "CGIEJDIHJBD", tidy)!), answer => Attempt(Fail, () =>
            {
                if (answer is null) { Fail(Refusal(answer)); return; }
                if (answer.As(OldGame.Type("NBAFGFFIOLK")) is not { } response) { Fail(WrongCode); return; }
                var link = Activator.CreateInstance(OldGame.Type("CKBKHENHCAN+LAJFIAIJMPN"), tidy, response)!;
                if (OldGame.Call(link, "JCFHNEJAFKL") is not true || OldGame.Call(link, "DBOODJALOMO") is not true) { Fail(WrongCode); return; }
                if (Whole(OldGame.Get(OldGame.Call(link, "CKAJNPHNEBK")!, "Type")) != InfluencerCode) { Fail("That code is for something else, not for a Video Partner."); return; }
                var id = Whole(OldGame.Call(link, "DBPMOJHBJJO"));
                if (id == OldPlayers.Me) { Fail("You can't support yourself!"); return; }
                if (_said?.Supports?.Id == $"{id}") { Fail("You're already supporting this Video Partner!"); return; }
                OldWaiting.Then(_ui, new OldAnswer(OldGame.Static(Accounts, "EJPJEPOLEEA", id)!), found => Attempt(Fail, () =>
                {
                    if (found?.As(OldGame.Type("MIMFEOHELNC")) is { } account) done(Person(OldPlayers.From(account)), null);
                    else Fail(Trouble);
                }));
            }));
        });
    }

    // ── Age ──

    public void GetAgeCode(Action<string?, string?> done)
    {
        void Fail(string? problem) => done(null, problem);
        Attempt(Fail, () => OldWaiting.Then(_ui, new OldAnswer(OldGame.Call(Service("NEHEMPKFCEC"), "GKEBPOPAEJC")!), answer => Attempt(Fail, () =>
        {
            // The answer has the page to go to in it, and that has the code.
            var link = answer?.As(OldGame.Type("IPCJLCNIBEG").MakeGenericType(typeof(string))) is { } response ? OldGame.Call(response, "DIMCDBOHOHC") as string ?? "" : "";
            var code = link.IndexOf('?') is >= 0 and var at ? link[(at + 1)..].Split('&').Select(part => part.Split('=', 2)).Where(part => part.Length == 2).Select(part => Uri.UnescapeDataString(part[1])).FirstOrDefault() : link;
            if (string.IsNullOrEmpty(code)) { Fail("Couldn't get a code. Try again in a minute."); return; }
            _ageLink = link;
            done(code, null);
        })));
    }

    public void CopyAgeLink() => OldGame.Static("UnityEngine.GUIUtility", "set_systemCopyBuffer", _ageLink);

    // ── Leaving ──

    public void DeleteAccount(string username, Action<string?> done) => Attempt(done, () =>
        OldWaiting.Then(_ui, new OldAnswer(OldGame.Static(Accounts, "ADFMLPGEBOF")!), answer =>
        {
            if (Refusal(answer) is { } problem) { done(problem); return; }
            done(null);
            Attempt(done, Logout);
        }));

    /// <summary>SessionManager can't be loaded as a type here, so its method
    /// is called without one.</summary>
    private static unsafe void Logout()
    {
        var type = IL2CPP.GetIl2CppClass("Assembly-CSharp.dll", "", "SessionManager");
        var method = type == IntPtr.Zero ? IntPtr.Zero : IL2CPP.il2cpp_class_get_method_from_name(type, "LogoutToBootScene", 0);
        if (method == IntPtr.Zero) throw new MissingMethodException("SessionManager", "LogoutToBootScene");
        var error = IntPtr.Zero;
        IL2CPP.il2cpp_runtime_invoke(method, IntPtr.Zero, (void**)null, ref error);
        if (error != IntPtr.Zero) throw new InvalidOperationException("the game couldn't log out");
    }

    // ── The game's own pages and tools ──

    /// <summary>This page belongs to making an account, where there's no way
    /// back. From here there has to be one: a headset has no Escape key.</summary>
    private void CreatePassword(object watch)
    {
        var page = OldMenusInGame.Flow(watch, "CreatePasswordScreen");
        if (OldGame.Get(page, "screenHeader") is { } header)
        {
            OldGame.Set(header, "showBackButton", true);
            OldGame.Set(header, "showHomeButton", true);
        }
        OldGame.Call(page, "ShowScreen");
        _ui.Title(OldGame.Get(page, "transform")!, "Create Password");
    }

    public void Open(OldMePage page, Action<string?> done) => Attempt(done, () =>
    {
        if (_ui.AnyWatch() is not { } watch) return;
        switch (page)
        {
            case OldMePage.BlockList: OldGame.Call(OldMenusInGame.Flow(watch, "AGUI.StackedUI.PersonalBlockListScreen"), "ShowScreen"); break;
            case OldMePage.SavedOutfits: OldGame.Call(watch, "ShowSavedOutfitsPage"); break;
            case OldMePage.ChangePassword: OldGame.Call(OldMenusInGame.Flow(watch, "ChangePasswordScreen"), "ShowScreen"); break;
            case OldMePage.CreatePassword: CreatePassword(watch); break;
            case OldMePage.JuniorName: JuniorName(watch); break;
            case OldMePage.Membership: OldGame.Call(watch, "ShowRecRoomPlusPage", "MyProfile", null, true); break;
            case OldMePage.LinkedAccount: OldGame.Call(Account().It, "OpenPlatformAccountUI"); break;
            case OldMePage.PrivacyPolicy: OldGame.Static("HKFMFPEDLGG", "NLLIDCBMDIL", true); break;
            case OldMePage.PartnerInfo: OldGame.Static("HKFMFPEDLGG", "OPOCGABECFO", true); break;
            case OldMePage.AgeWebsite: OldGame.Static("HKFMFPEDLGG", "ENMKGOPLJBM", _ageLink, "Verify Age", true, true); break;
            case OldMePage.Camera:
                if (OldGame.Static("RecRoom.ShareCamera", "LocalRequestTakeOutShareCamera", true, false, null) is true) CloseWatch(watch);
                else done("You can't take out the Share Camera here.");
                break;
            case OldMePage.MakerPen:
                if (OldMenusInGame.TakeTool(OldMenusInGame.MakerPen)) CloseWatch(watch);
                else done("You can't use the Maker Pen in this room.");
                break;
            case OldMePage.Customizer:
                if (OldMenusInGame.TakeTool(OldMenusInGame.Customizer)) CloseWatch(watch);
                else done("You can't make clothing in this room.");
                break;
            case OldMePage.Logout: Logout(); break;
            case OldMePage.Quit: OldGame.Call(Session().It, "KDIIEGECPBJ"); break; // what the game does after its own question
        }
    });

    private static void CloseWatch(object watch) => OldGame.Call(OldGame.Get(watch, "WatchMenuProjector")!, "AuthorityCloseMenu");

    /// <summary>Juniors put their name together from words, in a dialog that
    /// the old watch still has.</summary>
    private void JuniorName(object watch)
    {
        var dialog = OldMenusInGame.Flow(watch, "AGUI.StackedUI.Dialog.UIChangeNameDialog");
        var said = OldGame.Call(dialog, "ShowDialog", "Change name", true, true)!; // the display name, and with a way back
        OldGame.Call(watch, "PushFlow", dialog, null);
        Then(new OldAnswer(said), DialogSeconds, _ =>
        {
            _me.Again();
            if (OldGame.Call(watch, "IsFlowOnStack", dialog) is true) OldGame.Call(watch, "PopFlow");
        });
    }

    private static int Whole(object? number) => Convert.ToInt32(OldGame.Plain(number) ?? 0);
    private static string Key64(object it, string getter) => $"{OldGame.Plain(OldGame.Call(it, getter))}";
    private static string Words(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) as string ?? "";
    private static string? Image(object it, string getter) => Words(it, getter) is { Length: > 0 } name ? name : null;
    private static string Day(DateTime? when) => when?.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture) ?? "";

    /// <summary>Once per list, for the log. Nothing personal in there.</summary>
    private void Tell(string what, string came, OldModel by)
    {
        if (_told.Add(what)) Mod.Log.Msg($"[menus] me: {what}: {came}, {by.Age:0.0} s after asking");
    }

    /// <summary>A button that fails says so, and the page stays as it is. The
    /// game's own message stays out of the log: it may repeat what was typed.</summary>
    private static void Attempt(Action<string?> done, Action act)
    {
        try { act(); }
        catch (Exception ex)
        {
            while (ex is System.Reflection.TargetInvocationException { InnerException: { } inner }) ex = inner;
            var ours = ex is MissingMemberException or InvalidOperationException or TypeLoadException;
            Mod.Log.Warning($"[menus] me: a button failed: {ex.GetType().Name}{(ours ? ": " + ex.Message : "")}");
            done(Trouble);
        }
    }
}
