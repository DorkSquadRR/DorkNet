// Another player's page, from the game's own models.
//
// AccountModel is what the new page is made of: it asks for everything about
// one player, follows what changes and does what the buttons do. The lists
// come from their own models. All of them live on our page and go with it.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed class OldProfileGame : IOldProfileData
{
    private const string Trouble = "That didn't work. Try again in a moment.";
    private const float Patience = 8, ListSeconds = 5;
    private const int Coach = 1, Tokens = 2, Moderator = 20;

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly Dictionary<OldProfileList, OldReading<IReadOnlyList<OldProfileThing>>> _lists = new();
    private readonly HashSet<string> _told = new();
    /// <summary>What they wear, for trying it on; and what I have on trial.</summary>
    private readonly Dictionary<string, object> _worn = new();
    private readonly HashSet<string> _trying = new();
    private readonly HashSet<OldProfileList> _broken = new();

    private long _id;
    private string? _problem;
    private string _bio = "";
    private bool? _recent;
    private float _nextRecent;
    private OldReading<OldProfilePlayer> _player = new();
    private OldReading<IReadOnlyList<OldProfilePerson>> _mutual = new(30);
    private OldReading<IReadOnlyList<OldProfileItem>> _outfit = new(ListSeconds), _wishlist = new(ListSeconds);
    private OldAnswer? _friends, _club;
    private Doing? _doing;
    private Action<string?>? _hears; // whoever pressed last gets the game's messages

    /// <summary>Something that was asked for and shows in the player's state
    /// once it's done.</summary>
    private sealed record Doing(OldProfileAct Act, OldProfileFriend Before, float Until, Action<string?> Done);

    private OldProfileGame(OldWatchUi ui)
    {
        _ui = ui;
        _models = new(ui, text =>
        {
            _doing = null;
            _hears?.Invoke(text);
        });
    }

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register() => OldMenusInGame.Add("profile", ui => new OldProfileMenu(new OldProfileGame(ui)));

    // ── The player ──

    public OldProfilePlayer? Player(long id)
    {
        At(id);
        return _player.Get(Plex.Now(_ui), Read);
    }

    public string? Problem(long id)
    {
        Player(id);
        return _problem;
    }

    public void Retry(long id) => Forget();

    public void Close()
    {
        _models.Drop();
        _doing = null;
        // What was read stays, so the page isn't empty when it's back on show.
        _player.Again();
    }

    private void At(long id)
    {
        if (id == _id) return;
        _id = id;
        Forget();
    }

    private void Forget()
    {
        _models.Drop();
        _lists.Clear();
        _told.Clear();
        _worn.Clear();
        _trying.Clear();
        _broken.Clear();
        _player = new();
        _mutual = new(30);
        (_outfit, _wishlist) = (new(ListSeconds), new(ListSeconds));
        (_problem, _friends, _club, _doing, _hears, _wishes) = (null, null, null, null, null, null);
        (_recent, _nextRecent) = (null, 0);
    }

    private OldModel Account() => _models.Need("Account", "RRUI.Data.AccountModel", it =>
    {
        // Bio, reputation, level, subscribers, new announcements, portfolio,
        // phone notifications, influencer, whom they support, platform, private room names.
        OldGame.Call(it, "Set", (int)_id, true, true, true, true, false, true, false, true, true, true, false);
        OldGame.Set(it, "IncludeCanReceiveInvitation", true);
    });

    /// <summary>For what a player's page can do without.</summary>
    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("profile: " + what, otherwise, read);

    private OldProfilePlayer? Read()
    {
        if (_id == OldPlayers.Me) return new() { IsMe = true, Name = OldPlayers.Find(_id)?.Name ?? "Player" };
        var model = Account();
        if (!model.Ready || model.Get("Account") is not { } account)
        {
            if (model.Failed || model.Late && model.Ready) _problem = "This player couldn't be loaded. Check your connection and try again.";
            return null;
        }
        _problem = null;
        Tell("the player", "loaded", model);
        _bio = model.Text("Bio");

        var who = OldPlayers.From(account);
        var presence = model.Get("PlayerPresence");
        var (ignored, ignoresMe) = (model.Is("IsBlockedByLocalPlayer"), model.Is("IsBlockingLocalPlayer"));
        var (level, progress) = Or("level", (0, 0f), () => model.Get("Progression") is { } to
            ? (Whole(OldGame.Call(to, "NCFDGELBANL")), Convert.ToSingle(OldGame.Plain(OldGame.Call(to, "JIHCBHFJCIF")))) : (0, 0f));
        var (mine, theirs) = Or("roles in the room", (0, 0), Roles);
        var player = new OldProfilePlayer
        {
            Name = who.Name,
            Username = who.Username,
            Picture = who.Picture,
            Banner = who.Banner,
            Pronouns = Or("pronouns", "", () => Said(model.Text("PronounText"))),
            Pride = Or("pride", "", () => Said(model.Text("IdentityFlagText").Replace("\r", "").Replace('\n', ' ').Trim())),
            Presence = Or("presence", "", () => model.Text("FriendlyPresence")),
            Platform = Or("platform", "", () => model.Text("PlatformNetworkName")),
            PlatformName = Or("name on the platform", "", () => model.Is("ShouldDisplayPlatformDisplayName") ? model.Text("PlatformDisplayName") : ""),
            PlatformLeads = Or("platform button", false, () => model.Is("ShouldShowPlatformLogoButton")),
            WhyNot = Or("why not", "", () => OldGame.Call(model.It, "GetCannotGoToOrInviteReason") as string ?? ""),
            Level = level,
            Progress = progress,
            Subscribers = Or("subscribers", 0, () => (int)(OldGame.Maybe(model.Get("SubscriberCount")) as long? ?? 0)),
            Influencer = model.Is("IsInfluencer"),
            Coach = _id == Coach,
            Restricted = who.Junior || Or("my age", false, () => OldPlayers.Find(OldPlayers.Me)?.Junior == true),
            // The second is whether the versions match, which says nothing about someone who is offline.
            OtherVersion = presence is not null && OldGame.Call(presence, "EDACGHBBPFD") is true && OldGame.Call(presence, "EIIFPJAFLKD") is false,
            InMyRoom = presence is not null && Or("same room", false, () => OldPeopleShared.InMyRoom(presence)),
            InMyParty = Or("party", false, () => model.Is("IsInPartyWithLocalPlayer")),
            CanGoTo = !ignored && !ignoresMe && Or("go to", false, () => OldGame.Call(model.It, "CanLocalJoinPlayer") is true),
            CanInvite = Or("invite", false, () => model.Is("CanReceiveInvitationFromLocalPlayer")),
            Ignored = ignored,
            IgnoresMe = ignoresMe,
            Muted = model.Is("IsMutedByLocalPlayer"),
            Favorite = model.Is("IsFavoritedByLocalPlayer"),
            Subscribed = model.Is("IsLocalSubscribedTo"),
            Supported = model.Is("IsSupportedByLocalAccount"),
            MayRoomBan = mine >= Moderator && theirs < Moderator,
            RoomBanned = model.Is("RoomBannedByLocalPlayer"),
            MayReport = !ignoresMe,
            RecentVisible = Friendship(model.Get("Relationship")) == OldProfileFriend.Friends && Or("recent history", false, () => RecentVisible(model)),
            CreationsHidden = Or("creations", false, () => OldGame.Static("JELENGCOCLA", "BIPMIENEACF") is false),
            Friend = Friendship(model.Get("Relationship")),
            CreatorClub = Or("subscriber club", null, Club),
            Supports = Or("whom they support", null, () => OldGame.Maybe(model.Get("SupportedInfluencerId")) is long influencer && OldPlayers.Find(influencer) is { } supported ? Person(supported) : null),
            CheerBadges = Or("cheers", new List<string>(), () => Cheers.Where(cheer => OldGame.Call(model.It, "HasEarnedCheer", cheer.Kind) is true).Select(cheer => cheer.Name).ToList()),
        };
        Check(player);
        return player;
    }

    private static readonly (int Kind, string Name)[] Cheers = { (0, "General"), (10, "Helpful"), (20, "Sportsmanship"), (30, "Great Host"), (40, "Creative") };

    private static OldProfileFriend Friendship(object? relationship) =>
        relationship is null ? OldProfileFriend.None : (OldProfileFriend)Whole(OldGame.Call(relationship, "LIGOFFHEJJO"));

    /// <summary>What I am in the room I'm in, and what they are there.</summary>
    private (int Mine, int Theirs) Roles() => Room() is { } room
        ? (Whole(OldGame.Call(room, "BIBIBNPPPFN")), Whole(OldGame.Call(room, "ONECLLALJEO", (int)_id))) : (0, 0);

    private static object? Room() => OldGame.Static("RecNet.Matchmaking", "PLJAKMDEAEG");

    private long? Club()
    {
        _club ??= new OldAnswer(OldGame.Static("IKMMOCKDKAF", "IJLBIFJNKEO", (int)_id)!);
        return _club.Number is > 0 and var club ? club : null;
    }

    private static OldProfilePerson Person(OldPlayer player) => new(player.Id, player.Name, player.Username, player.Picture);

    /// <summary>The model asks the server each time as long as it doesn't
    /// know, so it isn't read twice a second.</summary>
    /// <summary>What a player never picked comes as "None".</summary>
    private static string Said(string text) => text == "None" ? "" : text;

    private bool RecentVisible(OldModel model)
    {
        var now = Plex.Now(_ui);
        if (_recent is null && now >= _nextRecent)
        {
            _nextRecent = now + (_nextRecent == 0 ? 2 : 15);
            _recent = OldGame.Maybe(model.Get("IsRecentHistoryVisible")) as bool?;
        }
        return _recent == true;
    }

    public string? Bio(long id) => Player(id) is null ? null : _bio;

    public IReadOnlyList<OldProfilePerson>? MutualFriends(long id)
    {
        At(id);
        return _mutual.Get(Plex.Now(_ui), () => Or<IReadOnlyList<OldProfilePerson>?>("mutual friends", null, () =>
        {
            if (Player(id) is not { } player) return null;
            if (player.Friend != OldProfileFriend.Friends) return Array.Empty<OldProfilePerson>(); // the game only tells for friends
            _friends ??= new OldAnswer(OldGame.Static("EEGNOHOELBG", "LEKDLGKJJHP", (int)_id)!);
            if (_friends.Failed) return Array.Empty<OldProfilePerson>();
            var relationships = _friends.As(OldGame.ListOf(OldGame.Type("ECGNEHMCGCN")));
            if (relationships is null) return _friends.Done ? Array.Empty<OldProfilePerson>() : null;
            var (found, waiting) = (new List<OldProfilePerson>(), false);
            foreach (var relationship in OldGame.Items(relationships))
            {
                if (OldPlayers.Find(Whole(OldGame.Call(relationship, "JONBLJJNHFB")), out var loading) is { } friend) found.Add(Person(friend));
                waiting |= loading;
            }
            return waiting ? null : found;
        }));
    }

    // ── What they wear and wish for ──

    public IReadOnlyList<OldProfileItem>? Outfit(long id)
    {
        At(id);
        return _outfit.Get(Plex.Now(_ui), () => Listing<IReadOnlyList<OldProfileItem>>(OldProfileList.Outfit, () =>
        {
            var model = _models.Need("Outfit", "RRUI.Data.BrowsableAvatarItemListModel", it => OldGame.Call(it, "Set", (int)_id));
            if (model.Shown() is not { } items) return null;
            Tell("Outfit", $"{items.Count}", model);
            _worn.Clear();
            return items.Select((item, i) =>
            {
                var about = OldGame.Call(item, "CKAJNPHNEBK");
                var name = about is null ? "" : OldGame.Get(about, "FriendlyName") as string ?? "";
                var inStore = OldGame.Call(item, "KNJIKPNDEMK");
                var key = inStore is null ? $"{name} {i}" : $"{Whole(OldGame.Call(inStore, "BMCGEAEHOPD"))}";
                _worn[key] = item;
                return new OldProfileItem(key, name, about is null ? 0 : Stars(OldGame.Get(about, "Rarity")), Price(inStore), PercentOff(inStore),
                    OldGame.Plain(OldGame.Call(item, "ELMPCNEKHHN")) is true, _trying.Contains(key));
            }).ToList();
        }));
    }

    private OldAnswer? _wishes;

    public IReadOnlyList<OldProfileItem>? Wishlist(long id)
    {
        At(id);
        return _wishlist.Get(Plex.Now(_ui), () => Listing<IReadOnlyList<OldProfileItem>>(OldProfileList.Wishlist, () =>
        {
            // First the list itself, then the store's items on it.
            _wishes ??= new OldAnswer(OldGame.Static("BPAIBFBKKCN", "ELPBIBPOBJF", (int)_id)!);
            if (!_wishes.Done) return null;
            if (_wishes.As(OldGame.ListOf(OldGame.Type("BFJNGMGONED"))) is not { } wishes) throw new InvalidOperationException(_wishes.Problem);
            var ids = OldGame.Items(wishes).Select(wish => Whole(OldGame.Call(wish, "BMCGEAEHOPD"))).Distinct().ToArray();
            if (ids.Length == 0) return Array.Empty<OldProfileItem>();
            var model = _models.Need("Wishlist", "RRUI.Data.StoreItemListModel", it =>
            {
                OldGame.Set(it, "source", 2); // a wishlist; Set is what starts it
                OldGame.Call(it, "Set", OldGame.List(ids), (int)_id);
            });
            if (model.Shown() is not { } items) return null;
            Tell("Wishlist", $"{items.Count}", model);
            return items.Select(item =>
            {
                var what = OldGame.Call(item, "HPCBLBNCIGO");
                return new OldProfileItem($"{Whole(OldGame.Call(item, "BMCGEAEHOPD"))}", what is null ? "" : Words(what, "PAOFGLNLIOD"),
                    what is null ? 0 : Stars(OldGame.Call(what, "HLACMCFEFOH")), Price(item), PercentOff(item),
                    what is not null && OldGame.Static("CENNKDPAAOA", "EEJKFKPAPAH", what) is true);
            }).ToList();
        }));
    }

    private static int Stars(object? rarity) => Whole(rarity) switch { 0 => 1, 10 => 2, 20 => 3, 30 => 4, 50 => 5, _ => 0 };

    private static int? Price(object? inStore) =>
        inStore is not null && Convert.ToInt64(OldGame.Plain(OldGame.Call(inStore, "GCMHCGHIJPN", Tokens))) is >= 0 and var price ? (int)price : null;

    private static int PercentOff(object? inStore) =>
        inStore is not null && OldGame.Call(inStore, "FFOCMDHBGCA", Tokens) is true ? Whole(OldGame.Call(inStore, "JNCLEAHCPDC", Tokens)) : 0;

    public void TryOn(long id, OldProfileItem item, Action<string?> done) => Attempt(done, () =>
    {
        if (!_worn.TryGetValue(item.Id, out var worn)) { done(Trouble); return; }
        var model = _models.Need("Try " + item.Id, "RRUI.Data.BrowsableAvatarItemModel", it => OldGame.Call(it, "Set", worn));
        OldGame.Call(model.It, "TryBrowsableAvatarItem");
        if (!_trying.Remove(item.Id)) _trying.Add(item.Id);
        _outfit.Again();
        done(null);
    });

    // ── Their portfolio and what they did lately ──

    public IReadOnlyList<OldProfileThing>? Things(long id, OldProfileList list, string search, OldProfileSort sort)
    {
        if (All(id, list) is not { } all) return null;
        if (search.Length > 0) all = all.Where(thing => thing.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        if (list != OldProfileList.Photos) return all;
        return (sort switch
        {
            OldProfileSort.MostCheers => all.OrderByDescending(photo => photo.Number).ThenByDescending(photo => photo.When),
            OldProfileSort.Oldest => all.OrderBy(photo => photo.When),
            _ => all.OrderByDescending(photo => photo.When),
        }).ToList();
    }

    /// <summary>A mistake in one list costs that list.</summary>
    private T? Listing<T>(OldProfileList list, Func<T?> read) where T : class
    {
        if (_broken.Contains(list)) return null;
        var worked = false;
        var value = Or(list.ToString(), null, () => { var it = read(); worked = true; return it; });
        if (!worked) _broken.Add(list);
        return value;
    }

    public bool Failed(long id, OldProfileList list)
    {
        At(id);
        return _broken.Contains(list) || _models.Known(list.ToString())?.Failed == true;
    }

    public int? Count(long id, OldProfileList list) => All(id, list)?.Count;

    private IReadOnlyList<OldProfileThing>? All(long id, OldProfileList list)
    {
        At(id);
        if (!_lists.TryGetValue(list, out var reading)) _lists[list] = reading = new(ListSeconds);
        return reading.Get(Plex.Now(_ui), () => Listing<IReadOnlyList<OldProfileThing>>(list, () =>
        {
            var things = list switch
            {
                OldProfileList.Rooms => Rooms(list, 5, "CreatorAccountId", 0),
                OldProfileList.CreatedRooms => Rooms(list, 5, "CreatorAccountId", 1),
                OldProfileList.CoOwnedRooms => Rooms(list, 5, "CreatorAccountId", 2),
                OldProfileList.Showcase => Rooms(list, 7, "CreatorAccountId"),
                OldProfileList.RecentRooms => Rooms(list, 21, "VisitorAccountId"),
                OldProfileList.Clubs => Clubs(list, 4, "CreatorAccountId"),
                OldProfileList.Memberships => Clubs(list, 7, "MemberAccountId"),
                OldProfileList.Events => Events(),
                OldProfileList.Announcements => Announcements(),
                OldProfileList.Inventions => Owned("OwnedInventions", it => new(Key(it, "FDANFCJIOOC"), Words(it, "PBPGPHMFGHP"), "", Image(it, "LBODOGDPCIG"),
                    Whole(OldGame.Call(it, "DIOBGJLKJKI")), (int?)(OldGame.Maybe(OldGame.Call(it, "KIMEHCNCKDP")) as long?))),
                OldProfileList.Clothing => Owned("OwnedCustomAvatarItems", it => new(OldGame.Call(OldGame.Call(it, "JNDOKABABBB")!, "ToString") as string ?? "",
                    Words(it, "PBPGPHMFGHP"), "", Image(it, "BFMACPKMHKG"), Price: Whole(OldGame.Call(it, "KIMEHCNCKDP")))),
                _ => Owned("OwnedPhotos", it => new(Key(it, "ECKNNMEEKDJ"), "", "", Image(it, "LBODOGDPCIG"),
                    Whole(OldGame.Call(it, "DIOBGJLKJKI")), When: OldGame.Time(OldGame.Call(it, "KNFOANAFIFN")))),
            };
            if (things is not null) Tell(list.ToString(), $"{things.Count}", _models.Known(list.ToString()) ?? Account());
            return things;
        }));
    }

    /// <summary>What the account model lists by itself.</summary>
    private List<OldProfileThing>? Owned(string list, Func<object, OldProfileThing> thing) =>
        Account() is { Ready: true } model && model.Get(list) is { } items ? OldGame.Items(items).Select(thing).ToList() : null;

    private List<OldProfileThing>? Listed(OldProfileList list, string type, Action<object> set, Func<object, OldProfileThing> thing) =>
        _models.Need(list.ToString(), type, set).Shown()?.Select(thing).ToList();

    private List<OldProfileThing>? Rooms(OldProfileList list, int source, string whose, int? filter = null) => Listed(list, "RRUI.Data.RoomListModel", it =>
    {
        OldGame.Set(it, "source", source);
        if (filter is { } only) OldGame.Set(it, "PlayerCreatedRoomsFilter", only);
        OldGame.Set(it, whose, (int)_id);
    }, room => new(Key(room, "JDMFAGDAABC"), "^" + Words(room, "PBPGPHMFGHP"), Maker(OldGame.Call(room, "DPJMMBLGKGF")), Image(room, "LBODOGDPCIG"),
        OldGame.Call(room, "NHNPKMPKNGE") is { } stats ? Whole(OldGame.Call(stats, "DIOBGJLKJKI")) : 0));

    private List<OldProfileThing>? Clubs(OldProfileList list, int source, string whose) => Listed(list, "RRUI.Data.ClubListModel", it =>
    {
        OldGame.Set(it, "source", source);
        OldGame.Set(it, whose, (int)_id);
    }, club => new(Key(club, "BLBABPJPBCG"), Words(club, "PBPGPHMFGHP"), "", Image(club, "MFCEAGJKKJL"), Whole(OldGame.Call(club, "ILOJOEMBMIB"))));

    private List<OldProfileThing>? Events() => Listed(OldProfileList.Events, "RRUI.Data.EventListModel", it =>
    {
        OldGame.Set(it, "source", 7); // of someone else
        OldGame.Set(it, "RemoteAccountId", (int)_id);
    }, it =>
    {
        var (from, to, now) = (OldGame.Time(OldGame.Call(it, "CNBPCNBBLLM")), OldGame.Time(OldGame.Call(it, "LAHGHMKCMDM")), DateTime.Now);
        return new(Key(it, "GKPJOHLCEIB"), Words(it, "PBPGPHMFGHP"), Maker(OldGame.Call(it, "DBPMOJHBJJO")), Image(it, "LBODOGDPCIG"),
            When: from, Badge: from <= now && now < to ? "Now" : from?.Date == now.Date ? "Today" : "");
    });

    /// <summary>What they told their subscribers; a press opens the club.</summary>
    private List<OldProfileThing>? Announcements()
    {
        if (Club() is not { } club) return _club is { Done: true } ? new() : null;
        return Listed(OldProfileList.Announcements, "RRUI.Data.ClubAnnouncementListModel", it => OldGame.Call(it, "Set", club),
            it => new($"{club}", Words(it, "HGPFNGJDAKM"), "", Image(it, "LBODOGDPCIG"), When: OldGame.Time(OldGame.Call(it, "KNFOANAFIFN"))));
    }

    private static int Whole(object? number) => Convert.ToInt32(OldGame.Plain(number) ?? 0);
    private static string Key(object it, string getter) => $"{OldGame.Plain(OldGame.Call(it, getter))}";
    private static string Words(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) as string ?? "";
    private static string? Image(object it, string getter) => Words(it, getter) is { Length: > 0 } name ? name : null;
    private static string Maker(object? id) => OldPlayers.Find(Whole(id))?.Username ?? "";

    /// <summary>Once per player and list, for the log. No names in there.</summary>
    private void Tell(string what, string came, OldModel by)
    {
        if (_told.Add(what)) Mod.Log.Msg($"[menus] profile: {what}: {came}, {by.Age:0.0} s after asking");
    }

    // ── What the buttons do ──

    public string SupportQuestion(long id) =>
        SupportsSomeone() ? "You support someone else now, and you can only support one influencer at a time. Support this player instead?"
        : "Support this influencer? You can only support one at a time.";

    private bool SupportsSomeone() => OldGame.Maybe(Account().Get("LocalSupportedInfluencerId")) is long;

    public void Do(long id, OldProfileAct act, Action<string?> done) => Attempt(done, () =>
    {
        if (Player(id) is not { } player || Account() is not { Ready: true, It: var it }) { done("This player is still loading."); return; }
        _hears = done;
        _doing = new(act, player.Friend, Plex.Now(_ui) + Patience, done);
        switch (act)
        {
            case OldProfileAct.Ignore or OldProfileAct.Unignore: OldGame.Call(it, "ToggleBlock"); break;
            case OldProfileAct.Mute or OldProfileAct.Unmute: OldGame.Call(it, "ToggleMute"); break;
            case OldProfileAct.AddFriend: OldGame.Call(it, "ToggleRelationship"); break;
            case OldProfileAct.RemoveFriend: OldGame.Call(it, "ILGNEOPKION"); break; // what the game does after its own question
            case OldProfileAct.Favorite or OldProfileAct.Unfavorite: OldGame.Call(it, "ToggleIsFavorited"); break;
            case OldProfileAct.PartyUp: OldGame.Call(it, "SendPartyRequest", 2); break; // from a profile
            case OldProfileAct.Invite: OldGame.Call(it, "InvitePlayer"); break;
            case OldProfileAct.Subscribe or OldProfileAct.Unsubscribe: OldGame.Call(it, "ToggleIsSubscribed", "PlayerProfile"); break;
            case OldProfileAct.Support: OldGame.Call(it, "AOFHIMHDDCP", SupportsSomeone()); break; // after its question; true: in place of another
            case OldProfileAct.Unsupport: OldGame.Call(it, "UnsupportInfluencer"); break;
            case OldProfileAct.Unban: OldGame.Call(it, "TryRoomUnbanPlayer"); break;
            case OldProfileAct.Ban: Ban(done); break;
            case OldProfileAct.GoTo:
                OldGame.Call(it, "TryJoinPlayer");
                _doing = null; // the watch closes on the way
                done(null);
                break;
        }
        _player.Again();
    });

    private void Ban(Action<string?> done)
    {
        _doing = null;
        if (Room() is not { } room) { done(Trouble); return; }
        var answer = new OldAnswer(OldGame.Static("IBEOONPEELF", "JANMKCKFMCL", Convert.ToInt64(OldGame.Plain(OldGame.Call(room, "JDMFAGDAABC"))),
            Game.As(OldGame.List((int)_id), OldGame.ListOf(typeof(int), "IReadOnlyList")), 0)!); // 0: this room only
        OldWaiting.Then(_ui, answer, end =>
        {
            done(end is null || end.Failed ? Trouble : null);
            _player.Again();
        });
    }

    /// <summary>Whether what was asked for shows by now.</summary>
    private void Check(OldProfilePlayer now)
    {
        if (_doing is not { } doing) return;
        var done = doing.Act switch
        {
            OldProfileAct.Ignore => now.Ignored,
            OldProfileAct.Unignore => !now.Ignored,
            OldProfileAct.Mute => now.Muted,
            OldProfileAct.Unmute => !now.Muted,
            OldProfileAct.AddFriend or OldProfileAct.RemoveFriend => now.Friend != doing.Before,
            OldProfileAct.Favorite => now.Favorite,
            OldProfileAct.Unfavorite => !now.Favorite,
            OldProfileAct.Subscribe => now.Subscribed,
            OldProfileAct.Unsubscribe => !now.Subscribed,
            OldProfileAct.Support => now.Supported,
            OldProfileAct.Unsupport => !now.Supported,
            OldProfileAct.Unban => !now.RoomBanned,
            _ => false, // party requests and invitations: the game says it
        };
        if (!done && Plex.Now(_ui) < doing.Until) return;
        _doing = null;
        doing.Done(done ? null : Trouble);
    }

    public void Open(long id, OldProfilePage page, Action<string?> done) => Attempt(done, () =>
    {
        if (Player(id) is null || Account() is not { Ready: true } model || model.Get("Account") is not { } account || _ui.AnyWatch() is not { } watch)
        {
            done("This player is still loading.");
            return;
        }
        switch (page)
        {
            case OldProfilePage.Report: OldPlayers.Report(_ui, OldPlayers.From(account)); break;
            case OldProfilePage.Chat: OldPlayers.Chat(_ui, id, done); break;
            case OldProfilePage.Gift when OldMenusInGame.Has("store"): OldMenus.Open("store", $"gift:{id}"); break;
            case OldProfilePage.Gift: OldMenusInGame.Theirs("ShowScreenAndGoToStoreClothing", (int)id, true); break;
            case OldProfilePage.PlatformAccount: OldGame.Call(model.It, "OpenPlatformAccountUI"); break;
            case OldProfilePage.Cheer:
                var cheer = OldMenusInGame.Flow(watch, "AGUI.StackedUI.CheerPlayerWatchUIFlow");
                OldGame.Call(cheer, "SetAccount", account);
                OldGame.Call(watch, "PushFlow", cheer, null);
                break;
        }
    });

    /// <summary>A button that fails says so, and the page stays as it is.</summary>
    private static void Attempt(Action<string?> done, Action act)
    {
        try { act(); }
        catch (Exception ex)
        {
            while (ex is System.Reflection.TargetInvocationException { InnerException: { } inner }) ex = inner;
            Mod.Log.Warning($"[menus] profile: a button failed: {ex.GetType().Name}: {ex.Message}");
            done(Trouble);
        }
    }
}
