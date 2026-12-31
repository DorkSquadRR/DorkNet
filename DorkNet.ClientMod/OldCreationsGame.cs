// Inventions and custom clothing, from the game itself.
//
// Reading goes through the models of the new pages. Changing something is the
// request that the Maker Pen's own pages make once their questions are
// answered; buying is the one behind the new page's dialog, which can't open
// here. After a change the game is told to forget what it knew.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace DorkNet.ClientMod;

internal sealed class OldCreationsGame : IOldCreationsData
{
    private const string Service = "OEGFNFEAAGO", Shop = "DCFKEFHJAGC", Clothes = "ABPFKMIEMBA", From = "OldWatch",
        Trouble = "That didn't work. Try again in a moment.", NoAnswer = "No answer came. Try again in a moment.", NotYet = "One moment, it's still loading.",
        Unsure = "The store didn't say whether that worked. Look at your tokens before you try again.";
    // The game's own numbers.
    private const int CreatedBy = 1, Portfolio = 0, Currency = 2, Hidden = 0, Everyone = 1, Unlisted = 2, NoKeys = 15, UseOnly = 20, EditAndSave = 40, PublishToo = 60;
    private const int NotAllowed = 21, AlreadyOwned = 19, AlreadyCheered = 23, AlreadyUncheered = 24, TagsUnchanged = 8;
    private const int EnoughToFilter = 9, TagsAtOnce = 4, MostFilters = 6, MostKept = 40;
    private const float ListSeconds = 5, NowAndThen = 1, Settles = 4, SpawnSeconds = 15, PhotoSeconds = 300, SkinSeconds = 3, LongSeconds = 600;
    private const float LowInk = 2, MediumInk = 5; // the limits the Maker Pen's page starts out with

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly HashSet<string> _told = new();
    private readonly Dictionary<string, string> _problems = new();
    private string _said = ""; // the game's last short message

    private OldCreationsGame(OldWatchUi ui)
    {
        _ui = ui;
        _models = new(ui, text => _said = text);
    }

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register()
    {
        OldMenusInGame.Add("creations", ui => new OldCreationsMenu(new OldCreationsGame(ui)));
        // Either a finished piece of clothing, or what the board has just drawn.
        OldMenusInGame.Lead("ShowScreenAndGoToCustomAvatarItemDetails", "creations", a =>
        {
            if (a.Length != 5 || a[1] is not { } design || a[2] is not { } color) return $"clothing:{a[0]}";
            _drawn = new(design, color, ++_drawings);
            return "new-clothing";
        });
    }

    private float Now => Plex.Now(_ui);

    // ── Me ──

    private sealed record Wallet(long? Tokens, bool Plus);
    private readonly OldReading<Wallet> _wallet = new(NowAndThen);

    private Wallet Mine => _wallet.Get(Now, () => new(
        Or<long?>("tokens", null, () => OldGame.Maybe(OldGame.Static(Shop, "CELHNIHHGLJ", Currency, null)) as long?),
        Or("membership", false, () => OldGame.Static("EAIGBBHMIKM", "JDKLOJAKAMC") is { } member && OldGame.Call(member, "ONIKEPGMKHJ") is true)))!;

    public OldCreationsLimits Limits { get; } = new();
    public long? Tokens => Mine.Tokens;
    public bool HasPlus => Mine.Plus;
    public void JoinPlus() => OldMenus.Open("store", "plus");
    public bool HasWardrobe => OldMenusInGame.Has("wardrobe");
    public bool MayAnnounce => OldMenusInGame.Has("announcements");
    // In the words of the game's own publishing page.
    public void Announce(OldCreationsInvention made) => OldAnnouncementsGame.Write(new(0, 0)
    {
        Title = "New Invention now Available", Body = $"{made.Name} is now available in the invention store!", Picture = made.Picture,
        Link = OldAnnouncementsLink.Invention, Target = made.Id, TargetName = made.Name,
    });
    public void ShowCodeOfConduct() => Or("the Code of Conduct", 0, () => { OldGame.Static("HKFMFPEDLGG", "KKKEMHJJMMO", true); return 0; });

    // ── Lists ──

    /// <summary>A card, and the invention behind it if it is one.</summary>
    private sealed record Entry(OldCreationsCard Card, long Invention);
    private readonly Dictionary<string, OldReading<List<Entry>>> _lists = new();
    private readonly HashSet<string> _deleted = new(); // the game's list takes a moment to notice

    private static string Key(OldCreationsKind kind, string account) => (kind == OldCreationsKind.Clothing ? "clothing" : "inventions") + (account.Length > 0 ? ":" + account : "");

    private List<Entry>? Entries(OldCreationsKind kind, string account)
    {
        var key = Key(kind, account);
        if (!_lists.TryGetValue(key, out var reading)) _lists[key] = reading = new(ListSeconds);
        return reading.Get(Now, () => Guard<List<Entry>?>(key, null, () =>
        {
            var whose = account.Length == 0 ? OldPlayers.Me : long.Parse(account);
            var clothing = kind == OldCreationsKind.Clothing;
            var model = clothing
                ? _models.Need(key, "RRUI.Data.CustomAvatarItemListModel", it =>
                {
                    OldGame.Set(it, "source", Portfolio);
                    OldGame.Call(it, "Set", (int)whose);
                })
                : _models.Need(key, "RRUI.Data.InventionListModel", it =>
                {
                    OldGame.Set(it, "source", CreatedBy);
                    OldGame.Set(it, "CreatorAccountId", (int)whose);
                });
            if (model.Shown() is not { } items)
            {
                if (model.Failed) _problems[key] = clothing ? "The clothing couldn't be loaded. Check your connection and try again." : "The inventions couldn't be loaded. Check your connection and try again.";
                return null;
            }
            _problems.Remove(key);
            Tell((account.Length == 0 ? "my " : "someone's ") + (clothing ? "clothing" : "inventions"), $"{items.Count}, {model.Age:0.0} s after asking");
            return items.Select(it => clothing ? Clothes1(it) : Invention1(it)).ToList();
        }));
    }

    private static Entry Invention1(object it)
    {
        var id = Long(it, "FDANFCJIOOC");
        return new(new($"{id}", Words(it, "PBPGPHMFGHP"), Image(it, "LBODOGDPCIG"), Access(it) != Hidden ? PriceOf(it) : null,
            Gotten.Contains(id), OldGame.Plain(OldGame.Call(it, "MGLEOJDOMDH")) is true), id);
    }

    private static Entry Clothes1(object it) => new(new(IdOf(it), Words(it, "PBPGPHMFGHP"), Image(it, "BFMACPKMHKG"),
        Access(it) == Everyone ? Whole(OldGame.Call(it, "KIMEHCNCKDP")) : null, GottenClothes.Contains(IdOf(it))), 0);

    public OldCreationsList? List(OldCreationsKind kind, string account, string search, string filter)
    {
        if (Entries(kind, account) is not { } all) return null;
        IEnumerable<Entry> shown = _deleted.Count > 0 ? all.Where(e => !_deleted.Contains(Key(kind, "") + e.Card.Id)) : all;
        if (search.Length > 0) shown = shown.Where(e => e.Card.Name.Contains(search, StringComparison.OrdinalIgnoreCase));
        if (filter.Length > 0) shown = shown.Where(e => _tags.TryGetValue(e.Invention, out var tags) && tags.Has(filter));
        var mine = account.Length == 0 || account == $"{OldPlayers.Me}";
        return new() { Mine = mine, Owner = mine ? "" : Or("whose list it is", "", () => OldPlayers.Find(long.Parse(account))?.Name ?? ""), Cards = shown.Select(e => e.Card).ToList() };
    }

    /// <summary>The game's lists come whole.</summary>
    public void LoadMore(OldCreationsKind kind, string account, string search, string filter) { }

    private readonly OldReading<IReadOnlyList<string>> _filters = new(NowAndThen);

    /// <summary>The tags of my own inventions. The server can't narrow a list
    /// down by tag, so each is asked for its own, once there are more than
    /// fit on a page.</summary>
    public IReadOnlyList<string> Filters(OldCreationsKind kind, string account)
    {
        if (kind == OldCreationsKind.Clothing || account.Length > 0 || Entries(kind, account) is not { } all || all.Count < EnoughToFilter) return Array.Empty<string>();
        return _filters.Get(Now, () => Or<IReadOnlyList<string>>("filters", Array.Empty<string>(), () =>
        {
            foreach (var entry in all) if (Tags(entry.Invention) is null && _asked.Count >= TagsAtOnce) break;
            return all.Select(e => _tags.GetValueOrDefault(e.Invention)).Where(t => t is not null).SelectMany(t => t!.Own.Concat(t.Auto))
                .GroupBy(t => t, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Take(MostFilters).Select(g => g.Key).ToList();
        })) ?? Array.Empty<string>();
    }

    // ── Tags ──

    /// <summary>The creator's own, and those the game adds for what's inside.</summary>
    private sealed record Tagged(IReadOnlyList<string> Own, IReadOnlyList<string> Auto)
    {
        public bool Has(string tag) => Own.Concat(Auto).Contains(tag, StringComparer.OrdinalIgnoreCase);
    }

    private readonly Dictionary<long, Tagged> _tags = new();
    private readonly Dictionary<long, OldAnswer> _asked = new();

    private Tagged? Tags(long id)
    {
        if (_tags.TryGetValue(id, out var known)) return known;
        if (!_asked.TryGetValue(id, out var answer))
        {
            if (_asked.Count < TagsAtOnce) _asked[id] = new OldAnswer(OldGame.Static(Service, "IPFPDPAFBII", id)!);
            return null;
        }
        if (!answer.Done) return null;
        _asked.Remove(id);
        var all = answer.As(OldGame.Type("OIABGAKJABE")) is { } details
            ? OldGame.Items(OldGame.Call(details, "NIHIAHMKEIB")).Select(t => (Name: Words(t, "OJNGCHKEBFK").TrimStart('#'), Own: Whole(OldGame.Call(t, "LIGOFFHEJJO")) == 0)).Where(t => t.Name.Length > 0).ToList()
            : new();
        return _tags[id] = new(all.Where(t => t.Own).Select(t => t.Name).ToList(), all.Where(t => !t.Own).Select(t => t.Name).ToList());
    }

    private readonly OldReading<IReadOnlyList<string>> _suggested = new(LongSeconds);
    private OldAnswer? _suggesting;

    public IReadOnlyList<string> SuggestedTags(string id) => _suggested.Get(Now, () => Or<IReadOnlyList<string>?>("tags to pick from", Array.Empty<string>(), () =>
    {
        _suggesting ??= new OldAnswer(OldGame.Static(Service, "BIKFODODNPD")!);
        if (!_suggesting.Done) return null;
        var names = _suggesting.As(OldGame.ListOf(typeof(string)));
        _suggesting = null;
        return OldGame.Items(names).OfType<string>().Select(n => n.TrimStart('#')).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToList();
    })) ?? Array.Empty<string>();

    // ── One invention ──

    /// <summary>Bought or gotten since the game started. The server's list of
    /// what I own only has what I made myself.</summary>
    private static readonly HashSet<long> Gotten = new();
    private static readonly HashSet<string> GottenClothes = new();

    private readonly Dictionary<string, OldReading<object>> _pages = new();
    private readonly Dictionary<string, object> _known = new(), _raw = new(); // as our pages have it, and as the game does
    private string _on = ""; // the page whose model there is

    /// <summary>One page's worth. Only the one on show has a model.</summary>
    private T? One<T>(string key, Func<T?> read) where T : class
    {
        if (_on != key)
        {
            if (_on.Length > 0) _models.Forget(_on);
            _on = key;
            if (_pages.Count > MostKept) { _pages.Clear(); _known.Clear(); _raw.Clear(); }
        }
        if (!_pages.TryGetValue(key, out var reading)) _pages[key] = reading = new();
        Settle();
        var one = reading.Get(Now, () => Guard<T?>(key, null, read)) as T;
        if (one is not null) _known[key] = one;
        return one;
    }

    private OldModel InventionModel(long id) => _models.Need("invention:" + id, "RRUI.Data.InventionModel", it => Give(it, "Set", id, true, true, From, null, null, false));
    private OldModel ClothingModel(string id) => _models.Need("item:" + id, "RRUI.Data.CustomAvatarItemStoreModel", it => Give(it, "Set", AsGuid(id), true, 0, null, null));

    public OldCreationsInvention? Invention(string id) => One<OldCreationsInvention>("invention:" + id, () =>
    {
        var key = "invention:" + id;
        if (!long.TryParse(id, out var number)) { _problems[key] = "This link doesn't lead to an invention."; return null; }
        var model = InventionModel(number);
        if (!model.Ready || model.Get("Invention") is not { } it)
        {
            if (model.Failed || model is { Ready: true, Late: true }) _problems[key] = "This invention couldn't be loaded. It may be gone, or its creator keeps it private.";
            return null;
        }
        _problems.Remove(key);
        _raw[key] = it;
        var maker = Long(it, "DBPMOJHBJJO");
        var mine = maker == OldPlayers.Me;
        var (creator, tags) = (Or("makers", null, () => OldPlayers.Find(maker)), Or<Tagged?>("tags", null, () => Tags(number)));
        var personal = model.Get("InventionPersonalDetails");
        // Whether it's mine and the rest come one by one; without this the buttons would change places.
        var owned = mine || Gotten.Contains(number) || model.Is("IsInventionOwnedAndDownloaded");
        if (model.Age < Settles && (tags is null || personal is null || creator is null || !owned && !model.Is("CanBuyInvention") && !model.Is("CanGetInvention"))) return null;
        Tell("an invention", $"{model.Age:0.0} s after asking");

        var level = Whole(OldGame.Call(it, "LAOJPNMFJGI"));
        var published = Access(it) != Hidden;
        var ink = Or<float?>("ink", null, () => Percent(model.Text("InkCostText")));
        var isSkin = model.Is("IsDormSkin");
        if (isSkin && owned) LookForSkin(model, number);
        return new()
        {
            Id = id, Name = Words(it, "PBPGPHMFGHP"), Description = Words(it, "MNALFFFBMOP"), Picture = Image(it, "LBODOGDPCIG"),
            Creator = Person(maker, creator), Tags = tags?.Own ?? Array.Empty<string>(), AutoTags = tags?.Auto ?? Array.Empty<string>(),
            IsMine = mine, IsPublished = published, IsUnlisted = Access(it) == Unlisted,
            IsCertified = OldGame.Plain(OldGame.Call(it, "MGLEOJDOMDH")) is true, IsDormSkin = isSkin,
            Price = PriceOf(it), Ink = ink, InkLevel = ink is not { } i ? "" : i <= LowInk ? "Low" : i < MediumInk ? "Medium" : "High",
            Leave = level >= PublishToo ? OldCreationsLeave.Publish : level >= EditAndSave ? OldCreationsLeave.EditAndSave : OldCreationsLeave.UseOnly, HasKeyLock = level != NoKeys,
            Owners = Whole(OldGame.Call(it, "IHCJLGJCNGP")), Rooms = Whole(OldGame.Call(it, "HNMEGHBLMIH")), Cheers = Whole(OldGame.Call(it, "DIOBGJLKJKI")), Subscribers = Subscribers(maker),
            IsCheered = personal is not null && OldGame.Call(personal, "NMOBJBCFKAJ") is true, IsSubscribed = model.Is("SubscribedToCreator"),
            IsOwned = owned, IsSpawned = model.Is("IsInventionSpawned"), IsTrying = model.Is("IsTryingInvention"),
            MaySubscribe = !mine && creator is not null, MayReport = !mine, MayShare = false,
            MayEdit = mine, MayUpdate = mine && !published && Or("updating inventions", false, () => OldGame.Static("AGMBHDNGOEH", "EGBPDADAFDO") is true),
            MayUnpublish = mine && published, MayDelete = mine, MaySetLeave = false,
            WhyNot = Or("spawning here", true, () => OldGame.Static("AGMBHDNGOEH", "MLBHINFBIKM") is true) ? "" : "You need Maker Pen permissions in this room to use inventions.",
        };
    });

    private static OldCreationsPerson Person(long id, OldPlayer? player) => new($"{id}", player?.Name ?? "Player", player?.Picture);

    /// <summary>"1.2% Ink Usage", in the way this computer writes numbers.</summary>
    private static float? Percent(string text) =>
        Regex.Match(text, @"\d+([.,]\d+)?") is { Success: true } number ? float.Parse(number.Value.Replace(',', '.'), CultureInfo.InvariantCulture) : null;

    /// <summary>How many follow somebody; less than nothing while unknown.</summary>
    private long Subscribers(long maker) => Or("subscribers", -1L, () =>
    {
        // Only that, of all it can load.
        var model = _models.Need("Subscribers " + maker, "RRUI.Data.AccountModel", it => OldGame.Call(it, "Set", (int)maker, false, false, false, true, false, false, false, false, false, false, false));
        return model.Ready ? OldGame.Maybe(model.Get("SubscriberCount")) is { } count ? Convert.ToInt64(count) : -1 : -1;
    });

    public string? Problem(string key) => _problems.GetValueOrDefault(key);

    public void Reload(string key)
    {
        _problems.Remove(key);
        _models.Forget(key);
        if (_lists.TryGetValue(key, out var list)) list.Again();
        if (_pages.TryGetValue(key, out var page)) page.Again();
    }

    // ── Getting and using it ──

    /// <summary>One purchase at a time, whatever is pressed.</summary>
    private bool _buying;

    public void GetInvention(string id, int price, Action<string?> done) => Attempt(done, () =>
    {
        if (_buying) { done("Another purchase isn't finished yet. Wait a moment."); return; }
        var number = long.Parse(id);
        if (!_raw.TryGetValue("invention:" + id, out var it)) { done(Trouble); return; }
        // Never more or less than what the page said.
        if (PriceOf(it) != price) { Anew(number); done($"The price is {PriceOf(it):N0} tokens now. If that's all right, try again."); return; }
        var answer = new OldAnswer(OldGame.Static(Shop, "KIMCIMLMNOF", number, price)!);
        _buying = true;
        OldWaiting.Then(_ui, answer, end =>
        {
            _buying = false;
            var problem = Asking(() =>
            {
                if (end is null) return Unsure;
                if (end.Failed) return Why(end.Problem);
                return end.As(OldGame.Type(Shop + "+InventionPurchaseResponseDTO")) is { } came && OldGame.Get(came, "InventionResponse") is { } said ? Verdict(said, AlreadyOwned) : Unsure;
            }, Unsure);
            Mod.Log.Msg($"[menus] creations: an invention for {price} tokens: {(problem is null ? "done" : "refused or unclear")}");
            Balance();
            if (problem is null)
            {
                Gotten.Add(number);
                if (_known.GetValueOrDefault("invention:" + id) is OldCreationsInvention known) (known.IsOwned, known.IsTrying) = (true, false);
            }
            Again("invention:" + id);
            done(problem);
        });
    });

    private void Balance()
    {
        Or("the balance after a purchase", 0, () => { OldGame.Static(Shop, "GIGLEDAPAFD", Currency); return 0; });
        _wallet.Again();
    }

    private static object Inventions => OldGame.Static("RecRoom.Core.Creation.InventionManager", "get_Instance") ?? throw new InvalidOperationException("the room isn't ready");

    public void Try(string id, Action<string?> done) => Use(id, done, trial: true);
    public void Spawn(string id, Action<string?> done) => Use(id, done, trial: false);

    private void Use(string id, Action<string?> done, bool trial) => Attempt(done, () =>
    {
        var number = long.Parse(id);
        var key = "invention:" + id;
        if (_models.Known(key) is not { Ready: true } model || !_raw.TryGetValue(key, out var it)) { done(NotYet); return; }
        var kind = Or<object?>("the kind of an invention", null, () => model.Get("OIDMOMDEGGO"));
        var another = !trial && model.Is("IsInventionSpawned"); // then nothing can be seen to change
        if (!trial && _skinsOut is { } old && _skinsFor == number)
        {
            OldGame.Call(Inventions, "ReplaceInventionList", old, false, number, kind, From);
            _skins.Again();
        }
        else OldGame.Call(Inventions, "HandleInventionTrialOrSpawning", trial, it, kind, From);
        if (another) { done(null); return; }
        Watch(done, () => Is(key, trial ? "IsTryingInvention" : "IsInventionSpawned") == true, trial ? "The trial didn't start. Try again in a moment." : "It didn't appear. Try again in a moment.");
    });

    public void Despawn(string id, Action<string?> done) => Attempt(done, () =>
    {
        var key = "invention:" + id;
        if (_models.Known(key) is not { Ready: true } model) { done(NotYet); return; }
        var trying = model.Is("IsTryingInvention");
        OldGame.Call(model.It, trying ? "TryDespawnTrialInvention" : "LLIMIEAJPEF"); // the second is what the game does after its warning
        Watch(done, () => Is(key, trying ? "IsTryingInvention" : "IsInventionSpawned") == false, "It's still there. Try again in a moment.");
    });

    /// <summary>A yes or no of the model on show; null while it loads.</summary>
    private bool? Is(string key, string what) => _models.Known(key) is { Ready: true } model ? model.Is(what) : null;

    private OldAnswer? _trialLength;
    private int _trialMinutes = 5; // what our server says unless it's set up differently

    public int TrialMinutes => Or("the length of a trial", _trialMinutes, () =>
    {
        _trialLength ??= new OldAnswer(OldGame.Static(Shop, "JCBNCBCANIE")!);
        if (_trialLength.Number is > 0 and var seconds) _trialMinutes = Math.Max(1, (int)(seconds / 60));
        return _trialMinutes;
    });

    public bool WarnsBeforeDespawn
    {
        get => Or("the despawn warning", true, () => _on.StartsWith("invention:", StringComparison.Ordinal) && _models.Known(_on) is { } model ? model.Is("UserAllowsDespawnWarning") : true);
        set => Or("the despawn warning", 0, () =>
        {
            if (_models.Known(_on) is { } model) OldGame.Set(model.It, "UserAllowsDespawnWarning", value);
            return 0;
        });
    }

    // ── A dorm skin instead of another ──

    private readonly OldReading<object> _skins = new(SkinSeconds);
    private OldAnswer? _skinsAsked;
    private object? _skinsOut; // the game's list of those that would go
    private long _skinsFor;

    public string DormSkin { get; private set; } = "";

    /// <summary>The game only replaces skins in your own dorm, and only with
    /// its test for that on. Otherwise a new one comes on top.</summary>
    private void LookForSkin(OldModel model, long id)
    {
        if (_skinsFor != id) (_skinsFor, _skinsOut, DormSkin) = (id, null, "");
        _skins.Get(Now, () => Or<object?>("dorm skins", "", () =>
        {
            if (OldGame.Static("RecNet.Matchmaking", "get_IsInOwnDorm") is not true || !model.Is("IsSpawnQolActive")) { (_skinsOut, DormSkin) = (null, ""); return ""; }
            _skinsAsked ??= new OldAnswer(OldGame.Call(Inventions, "BMGMENGFJEI")!);
            if (!_skinsAsked.Done) return null;
            var (all, ids) = (_skinsAsked.As(OldGame.ListOf(typeof(long), "IEnumerable")), _skinsAsked.As(OldGame.ListOf(typeof(long), "IReadOnlyList")));
            _skinsAsked = null;
            var first = OldGame.Items(ids).OfType<long>().FirstOrDefault(other => other != id);
            _skinsOut = first == 0 ? null : all;
            DormSkin = first == 0 ? "" : OldGame.Static(Service, "GDGFOGHPKHL", first) is { } old && Words(old, "PBPGPHMFGHP") is { Length: > 0 } name ? name : "the one you have now";
            return "";
        }));
    }

    // ── What follows a press later ──

    private sealed record Doing(Action<string?> Done, Func<bool> Came, float Until, string Otherwise);
    private readonly List<Doing> _doing = new();
    private float _settled;

    /// <summary>The game only shows in what it has now whether this worked.</summary>
    private void Watch(Action<string?> done, Func<bool> came, string otherwise)
    {
        _said = "";
        _doing.Add(new(done, came, Now + SpawnSeconds, otherwise));
    }

    private void Settle()
    {
        if (_doing.Count == 0 || Now < _settled) return;
        _settled = Now + 0.25f;
        foreach (var one in _doing.ToList())
        {
            var came = Or("whether that worked", false, one.Came);
            if (!came && Now < one.Until) continue;
            _doing.Remove(one);
            Again(_on);
            one.Done(came ? null : _said.Length > 0 ? _said : one.Otherwise);
        }
    }

    // ── Cheering and following ──

    public void SetCheered(string id, bool on, Action<string?> done) => Change(id, done, (number, _) => OldGame.Static(Service, "EINNGGDLICL", number, on), known =>
    {
        if (known.IsCheered != on) known.Cheers += on ? 1 : -1;
        known.IsCheered = on;
    }, on ? AlreadyCheered : AlreadyUncheered);

    public void SetSubscribed(string account, bool on, Action<string?> done) => Attempt(done, () =>
    {
        var key = _on;
        if (_models.Known(key) is not { Ready: true } model) { done(NotYet); return; }
        if (model.Is("SubscribedToCreator") == on) { done(null); return; }
        if (_on.StartsWith("invention:", StringComparison.Ordinal)) OldGame.Call(model.It, "ToggleIsSubscribed", From);
        else OldGame.Call(model.It, "ToggleIsSubscribed");
        Watch(problem =>
        {
            _models.Forget("Subscribers " + account); // the count is another now
            done(problem);
        }, () => Is(key, "SubscribedToCreator") == on, Trouble);
    });

    /// <summary>A link would lead to a page the website doesn't have, so
    /// nobody is offered one.</summary>
    public void Share(string id, Action<string?> done) => done("Inventions can't be shared yet.");

    // ── My own ──

    public void MakeInvention(Action<string?> done) => Take(OldMenusInGame.MakerPen, "You can't use the Maker Pen in this room.", done);
    public void Update(string id, Action<string?> done) => MakeInvention(done);
    public void MakeClothing(Action<string?> done) => Take(OldMenusInGame.Customizer, "You can't make clothing in this room.", done);

    private void Take(int tool, string cannot, Action<string?> done) => Attempt(done, () =>
    {
        if (_ui.AnyWatch() is not { } watch) { done(Trouble); return; }
        if (!OldMenusInGame.TakeTool(tool)) { done(cannot); return; }
        done("");
        OldGame.Call(OldGame.Get(watch, "WatchMenuProjector")!, "AuthorityCloseMenu");
    });

    /// <summary>The game closes the watch, lets the player take one picture
    /// and opens the watch again.</summary>
    public void ChangePicture(string id, Action<string?> done) => Attempt(done, () =>
    {
        var texture = Activator.CreateInstance(OldGame.Type("RecRoom.Utils.Image.ManagedTexture"), "Invention Image", false)!;
        var promise = GiveStatic("JFMLIOGHDCC", "EMGEGFCPMDM", texture, "Invention Image", "Take a picture of your invention!", null)!;
        var (answer, until) = (new OldAnswer(promise), Now + PhotoSeconds);
        void Look(OldAnswer? came)
        {
            // Waiting ends sooner than some take to find the right angle.
            if (came is null && Now < until) { OldWaiting.Then(_ui, answer, Look); return; }
            Attempt(done, () =>
            {
                Or("letting go of the picture", 0, () => { OldGame.Call(texture, "Dispose"); return 0; });
                var name = came is { Failed: false } && OldGame.Field(promise, "KGFIMLECODA") is var text && text != IntPtr.Zero ? IL2CPP.Il2CppStringToManaged(text) : null;
                if (string.IsNullOrEmpty(name)) done("No picture was taken, so it stays as it was.");
                else Change(id, done, (number, _) => OldGame.Static(Service, "APLFKKMFEBL", number, name), known => known.Picture = name);
            });
        }
        OldWaiting.Then(_ui, answer, Look);
    });

    public void SetName(string id, string name, Action<string?> done) => Change(id, done, (number, _) => OldGame.Static(Service, "PPFIMNGAEDN", number, name), known => known.Name = name);
    public void SetDescription(string id, string description, Action<string?> done) => Change(id, done, (number, _) => OldGame.Static(Service, "NBCJIFHNFFI", number, description), known => known.Description = description);
    public void SetPrice(string id, int price, Action<string?> done) => Change(id, done, (number, _) => OldGame.Static(Service, "IEBEKDLEJID", number, price), known => known.Price = price);

    public void SetLeave(string id, OldCreationsLeave leave, bool keyLock, Action<string?> done) =>
        Change(id, done, (number, _) => OldGame.Static(Service, "PLPKNNGAPIB", number, Level(leave, keyLock)), known => (known.Leave, known.HasKeyLock) = (leave, keyLock));

    private static int Level(OldCreationsLeave leave, bool keyLock) => leave switch { OldCreationsLeave.Publish => PublishToo, OldCreationsLeave.EditAndSave => EditAndSave, _ => keyLock ? UseOnly : NoKeys };

    public bool MayPublishUnlisted => true;

    public void Publish(string id, int price, OldCreationsLeave leave, bool keyLock, bool listed, Action<string?> done) =>
        Change(id, done, (number, _) => OldGame.Static(Service, "MGIIONLKONN", number, Level(leave, keyLock), listed ? Everyone : Unlisted, Some(typeof(int), price)), known =>
        {
            (known.IsPublished, known.IsUnlisted, known.Price, known.Leave, known.HasKeyLock) = (true, !listed, price, leave, keyLock || leave != OldCreationsLeave.UseOnly);
            (known.MayUpdate, known.MayUnpublish) = (false, true);
        });

    public void Unpublish(string id, Action<string?> done) =>
        Change(id, done, (number, _) => OldGame.Static(Service, "HBLJHKABJIL", number), known => (known.IsPublished, known.IsUnlisted, known.MayUnpublish) = (false, false, false));

    public void DeleteInvention(string id, Action<string?> done) => Change(id, done, (_, it) => OldGame.Static(Service, "HKKJLANEGHM", it), null);

    public void SetTags(string id, IReadOnlyList<string> tags, Action<string?> done) => Attempt(done, () =>
    {
        var number = long.Parse(id);
        var auto = (_known.GetValueOrDefault("invention:" + id) as OldCreationsInvention)?.AutoTags ?? Array.Empty<string>();
        OldWaiting.Then(_ui, new OldAnswer(OldGame.Static(Service, "NBFMDFEGJAI", number, Texts(auto), Texts(tags))!), answer =>
        {
            var problem = Asking(() =>
            {
                if (answer is null) return NoAnswer;
                if (answer.Failed) return Why(answer.Problem);
                if (answer.As(OldGame.Type("PNGLFHEAJIH")) is not { } said) return Trouble;
                return Whole(OldGame.Call(said, "OPFOEKEJILM")) is 0 or TagsUnchanged ? null : ForPeople(OldGame.Call(said, "JOINLPHPMAL", Limits.Tags) as string);
            });
            if (problem is null && _known.GetValueOrDefault("invention:" + id) is OldCreationsInvention known) known.Tags = tags;
            Anew(number);
            done(problem);
        });
    });

    /// <summary>Asks for a change, shows it at once if it worked, and has the
    /// game load the invention again.</summary>
    /// <param name="fine">An answer that means it was like that already.</param>
    private void Change(string id, Action<string?> done, Func<long, object, object?> ask, Action<OldCreationsInvention>? changed, int fine = 0) => Attempt(done, () =>
    {
        var number = long.Parse(id);
        if (!_raw.TryGetValue("invention:" + id, out var it)) { done(Trouble); return; }
        OldWaiting.Then(_ui, new OldAnswer(ask(number, it)!), answer =>
        {
            var problem = Asking(() => answer is null ? NoAnswer : answer.Failed ? Why(answer.Problem) : answer.As(OldGame.Type("BDNCJIPHHOK")) is { } said ? Verdict(said, fine) : Trouble);
            if (problem is null && _known.GetValueOrDefault("invention:" + id) is OldCreationsInvention known) changed?.Invoke(known);
            // Once deleted there is nothing to load.
            if (changed is null && problem is null) _deleted.Add("inventions" + id);
            else Anew(number);
            OldLists("inventions");
            done(problem);
        });
    });

    /// <summary>What the service said to a change; null when it's done.</summary>
    private static string? Verdict(object said, int fine)
    {
        var status = Whole(OldGame.Call(said, "OMKACDDIFKH"));
        return status == 0 || status == fine ? null
            : status == NotAllowed ? "Permissions can't be more lenient than those of the original invention"
            : ForPeople(OldGame.Static(Service, "MMLNKGBHMHP", status) as string);
    }

    /// <summary>So that everything about it is loaded again; until then the
    /// page keeps what it shows.</summary>
    private void Anew(long id)
    {
        Or("loading an invention again", 0, () =>
        {
            OldGame.Static(Service, "ILKECNMABBH", id);
            OldGame.Static(Service, "OMINALECLIL", id);
            return 0;
        });
        _tags.Remove(id);
        _asked.Remove(id);
        var key = "invention:" + id;
        _models.Forget(key);
        // What was changed here stays on show until the new answer is in.
        Again(key);
    }

    private void Again(string key)
    {
        if (_pages.TryGetValue(key, out var page)) page.Again();
    }

    private void OldLists(string kind)
    {
        foreach (var (key, list) in _lists.Where(l => l.Key.StartsWith(kind, StringComparison.Ordinal)))
        {
            _models.Forget(key);
            list.Again();
        }
    }

    // ── Clothing ──

    /// <summary>The game keeps its services in a container, by their interface.</summary>
    private static object Wardrobe()
    {
        var container = OldGame.Static("GOBKBBJHBCO", "OICLHHKAKJL")!;
        var find = container.GetType().GetMethods().First(m => m.Name == "HEJAGBNBHFE" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
        return find.MakeGenericMethod(OldGame.Type(Clothes)).Invoke(container, new object?[] { null })!;
    }

    public OldCreationsClothing? Clothing(string id) => One<OldCreationsClothing>("item:" + id, () =>
    {
        var key = "item:" + id;
        if (!Guid.TryParse(id, out _)) { _problems[key] = "This link doesn't lead to a piece of clothing."; return null; }
        var model = ClothingModel(id);
        if (!model.Ready || model.Get("CustomAvatarItem") is not { } it)
        {
            if (model.Failed || model is { Ready: true, Late: true }) _problems[key] = "This piece of clothing couldn't be loaded. It may be gone, or its creator keeps it private.";
            return null;
        }
        _problems.Remove(key);
        _raw[key] = it;
        var maker = Long(it, "DPJMMBLGKGF");
        var mine = maker == OldPlayers.Me;
        var creator = Or("makers", null, () => OldPlayers.Find(maker));
        if (creator is null && model.Age < Settles) return null;
        Tell("a piece of clothing", $"{model.Age:0.0} s after asking");
        Or("prices for clothing", 0, () =>
        {
            var (least, most) = (Whole(model.Get("MinimumPrice")), Whole(model.Get("MaximumPrice")));
            if (least > 0 && most > least) (Limits.ClothingPriceLeast, Limits.ClothingPriceMost) = (least, most);
            return 0;
        });
        return new()
        {
            Id = id, Name = Words(it, "PBPGPHMFGHP"), Description = Words(it, "MNALFFFBMOP"), Picture = Image(it, "BFMACPKMHKG"), Creator = Person(maker, creator),
            IsMine = mine, IsPublic = Access(it) == Everyone, IsOwned = GottenClothes.Contains(id) || model.Is("IsCustomAvatarItemOwned"),
            IsSubscribed = model.Is("SubscribedToCreator"), MaySubscribe = !mine && creator is not null, MayReport = !mine,
            Price = Whole(OldGame.Call(it, "KIMEHCNCKDP")), Subscribers = Subscribers(maker),
        };
    });

    public void BuyClothing(string id, int price, Action<string?> done) => Attempt(done, () =>
    {
        if (_buying) { done("Another purchase isn't finished yet. Wait a moment."); return; }
        if (!_raw.TryGetValue("item:" + id, out var it)) { done(Trouble); return; }
        if (Whole(OldGame.Call(it, "KIMEHCNCKDP")) is var now && now != price) { Again("item:" + id); done($"The price is {now:N0} tokens now. If that's all right, try again."); return; }
        var answer = new OldAnswer(OldGame.Call(Wardrobe(), "IDEHOMIOJMD", AsGuid(id), price)!);
        _buying = true;
        OldWaiting.Then(_ui, answer, end =>
        {
            _buying = false;
            var problem = Asking(() => end is null ? Unsure : end.Failed ? Why(end.Problem) : null, Unsure);
            Mod.Log.Msg($"[menus] creations: clothing for {price} tokens: {(problem is null ? "done" : "refused or unclear")}");
            Balance();
            if (problem is null)
            {
                GottenClothes.Add(id);
                if (_known.GetValueOrDefault("item:" + id) is OldCreationsClothing known) known.IsOwned = true;
            }
            else _models.Forget("item:" + id); // the price may be another by now
            Again("item:" + id);
            done(problem);
        });
    });

    public void SaveClothing(string id, string name, string description, int price, bool isPublic, Action<string?> done) =>
        ChangeClothing(id, done, clothes => Give(clothes, "BKDHEPIEBDM", AsGuid(id), name, description, isPublic ? Some(typeof(int), price) : null, Some(OldGame.Type("IFJONDCAKKM+GGEKBCHLINO"), isPublic ? Everyone : Hidden)), known =>
        {
            (known.Name, known.Description, known.IsPublic) = (name, description, isPublic);
            if (isPublic) known.Price = price;
        });

    // ── New clothing ──

    /// <summary>What the clothing board handed over: a picture to wrap around
    /// a shirt, and the color of the rest of it.</summary>
    private sealed record Drawn(object Design, object Color, int Number)
    {
        public byte[]? Picture;
        public bool Asked;
    }

    private const string NewShirt = "item-new:new", ShirtTemplate = "CustomAvatarItems.CustomShirtId";
    private const float PictureSeconds = 12;
    private static Drawn? _drawn;
    private static int _drawings;

    public string Created { get; private set; } = "";

    /// <summary>The game's model puts the drawing on a shirt and takes a
    /// picture of that, once it knows in which light.</summary>
    public OldCreationsClothing? NewClothing() => One<OldCreationsClothing>(NewShirt, () =>
    {
        if (_drawn is not { } drawn || !_ui.Alive(OldGame.Get(drawn.Design, "LastRenderTexture"))) { _problems[NewShirt] = "The drawing is gone. Take the clothing board out again and press Create there."; return null; }
        var name = "new clothing " + drawn.Number;
        if (drawn.Picture is null)
        {
            var model = _models.Need(NewShirt, "RRUI.Data.CustomAvatarItemDetailsModel", it =>
            {
                if (Light() is { } light) OldGame.Set(it, "thumbnailRenderConfig", light);
                Give(it, "Set", drawn.Design, drawn.Color, 0);
            });
            var limits = (Whole(model.Get("MinimumPrice")), Whole(model.Get("MaximumPrice")));
            if (limits is ( > 0, > 0) && limits.Item2 > limits.Item1) (Limits.ClothingPriceLeast, Limits.ClothingPriceMost) = limits;
            if (!drawn.Asked && model.Get("CustomAvatarItemThumbnail") is { } made && _ui.Alive(made))
            {
                drawn.Asked = true;
                Png(OldGame.Static("DHJEGCGGLHK", "DNICACFNDCN", made, false)!, image => Kept(image, "a picture"));
            }
            // It can be made without: what was drawn is a picture too.
            else if (!drawn.Asked && model.Age > PictureSeconds)
            {
                drawn.Asked = true;
                Png(Design(drawn), image => Kept(image, "only what was drawn"));
            }
            return null;
        }
        return new() { Id = "new", Picture = name, IsMine = true };

        void Kept(byte[]? image, string what)
        {
            if (image is null) { _problems[NewShirt] = "The picture of your shirt couldn't be made."; drawn.Asked = false; }
            else { _problems.Remove(NewShirt); OldPictures.Put(name, drawn.Picture = image); }
            Tell("new clothing", $"{(image is null ? "no picture" : what)}, {image?.Length ?? 0} bytes");
            Again(NewShirt);
        }
    });

    private static object Design(Drawn drawn) => OldGame.Call(drawn.Design, "DCIMLNBLGOI", false)!;

    /// <summary>From one of the game's new pages, which has it built in.</summary>
    private object? Light() => Or<object?>("the light for a shirt", null, () =>
    {
        IEnumerable<object> All(string type) => OldGame.Items(OldGame.Static("UnityEngine.Resources", "FindObjectsOfTypeAll", Game.TypeOf(OldGame.Type(type)))).Select(one => OldGame.As(one, type));
        foreach (var page in All("RRUI.Data.CustomAvatarItemDetailsModel"))
            if (OldGame.Get(page, "thumbnailRenderConfig") is { } its && _ui.Alive(its)) return its;
        var lights = All("RecRoom.Core.Imposters.ImposterRenderConfig").ToList();
        Tell("lights to choose from", string.Join(", ", lights.Select(one => OldGame.Get(one, "name"))));
        return lights.FirstOrDefault(one => OldGame.Get(one, "name") is string name && name.Contains("Avatar")) ?? lights.FirstOrDefault();
    });

    private void Png(object promise, Action<byte[]?> then) => OldWaiting.Then(_ui, new OldAnswer(promise), answer =>
        then(Or<byte[]?>("a picture of clothing", null, () => answer is { Failed: false } && OldGame.Field(promise, "KGFIMLECODA") is var image && image != IntPtr.Zero ? new Il2CppStructArray<byte>(image).ToArray() : null)));

    public void CreateClothing(string name, string description, int price, bool isPublic, Action<string?> done) => Attempt(done, () =>
    {
        if (_drawn is not { Picture: { } picture } drawn) { done(NotYet); return; }
        Png(Design(drawn), design => Attempt(done, () =>
        {
            if (design is null) { done(Trouble); return; }
            // As the game's own page does; the server knows the template if the settings don't.
            var template = Or("the shirt to draw on", 0, () => Setting(ShirtTemplate));
            var asked = new OldAnswer(OldGame.Call(Wardrobe(), "ENLOGMPHHJN", name, description, price, (long)template, isPublic ? Everyone : Hidden, Game.Bytes(picture), Game.Bytes(design), drawn.Color)!);
            OldWaiting.Then(_ui, asked, answer =>
            {
                var problem = Asking(() =>
                {
                    if (answer is null) return NoAnswer;
                    if (answer.Failed) return Why(answer.Problem);
                    Created = IdOf(answer.As(OldGame.Type("NOAAFNFJPFB"))!);
                    return null;
                });
                Mod.Log.Msg($"[menus] creations: new clothing, template {template}: {(problem is null ? "made" : "refused or unclear")}");
                OldLists("clothing");
                done(problem);
            });
        }));
    });

    private static int Setting(string name)
    {
        var settings = OldGame.Service("BDKABIKNKDN");
        var read = settings.GetType().GetMethods().First(m => m.Name == "HEJAGBNBHFE" && m.IsGenericMethodDefinition && m.GetParameters().Length == 3).MakeGenericMethod(typeof(int));
        return Convert.ToInt32(read.Invoke(settings, new object?[] { name, 0, null }));
    }

    public void DeleteClothing(string id, Action<string?> done) => ChangeClothing(id, done, clothes => OldGame.Call(clothes, "IKKPAOCMPMM", AsGuid(id)), null);

    private void ChangeClothing(string id, Action<string?> done, Func<object, object?> ask, Action<OldCreationsClothing>? changed) => Attempt(done, () =>
        OldWaiting.Then(_ui, new OldAnswer(ask(Wardrobe())!), answer =>
        {
            var problem = Asking(() => answer is null ? NoAnswer : answer.Failed ? Why(answer.Problem) : null);
            if (problem is null && _known.GetValueOrDefault("item:" + id) is OldCreationsClothing known) changed?.Invoke(known);
            if (problem is null && changed is null) _deleted.Add("clothing" + id);
            _models.Forget("item:" + id);
            Again("item:" + id);
            OldLists("clothing");
            done(problem);
        }));

    // ── Housekeeping ──

    public void Close()
    {
        _models.Drop();
        _on = "";
        _asked.Clear();
        _problems.Clear();
        (_suggesting, _skinsAsked, _skinsOut, _skinsFor, DormSkin) = (null, null, null, 0, "");
        foreach (var list in _lists.Values) list.Again();
        foreach (var page in _pages.Values) page.Again();
        _wallet.Again();
        // Whoever waits is told that it's over, without a word about how.
        var waiting = _doing.ToList();
        _doing.Clear();
        foreach (var one in waiting) one.Done("");
    }

    // ── Small things ──

    private static int Whole(object? number) => Convert.ToInt32(OldGame.Plain(number) ?? 0);
    private static long Long(object it, string getter) => Convert.ToInt64(OldGame.Plain(OldGame.Call(it, getter)) ?? 0L);
    private static string Words(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) as string ?? "";
    private static string? Image(object it, string getter) => Words(it, getter) is { Length: > 0 } name ? name : null;
    private static int Access(object made) => Whole(OldGame.Call(made, "DPBLLFOLCEA"));
    private static int PriceOf(object invention) => OldGame.Maybe(OldGame.Call(invention, "KIMEHCNCKDP")) is { } price ? Convert.ToInt32(price) : 0;
    private static string IdOf(object clothing) => OldGame.Call(OldGame.Call(clothing, "JNDOKABABBB")!, "ToString") as string ?? "";
    private static object AsGuid(string id) => OldGame.Static("Il2CppSystem.Guid", "Parse", id)!;

    private static object Texts(IEnumerable<string> texts)
    {
        var list = Activator.CreateInstance(OldGame.ListOf(typeof(string)))!;
        foreach (var text in texts) OldGame.Call(list, "Add", text);
        return list;
    }

    /// <summary>A Nullable of the game's with something in it.</summary>
    private static object Some(Type of, int value) =>
        OldGame.Some(of, value);

    private static object? Give(object target, string method, params object?[] with) => OldGame.Call(target, method, Filled(target.GetType(), method, with));
    private static object? GiveStatic(string type, string method, params object?[] with) => OldGame.Static(type, method, Filled(OldGame.Type(type), method, with));

    /// <summary>The game's wrappers don't take null for an empty Nullable.</summary>
    private static object?[] Filled(Type type, string method, object?[] with)
    {
        var wanted = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .FirstOrDefault(m => m.Name == method && m.GetParameters().Length == with.Length)?.GetParameters() ?? throw new MissingMethodException(type.Name, method);
        return with.Select((value, i) => value is null && wanted[i].ParameterType.Name == "Nullable`1" ? OldGame.Nothing(wanted[i].ParameterType.GenericTypeArguments[0]) : value).ToArray();
    }

    /// <summary>For what a page can do without.</summary>
    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("creations: " + what, otherwise, read);

    /// <summary>A page that trips says so, and the others go on.</summary>
    private T Guard<T>(string key, T otherwise, Func<T> read)
    {
        try { return read(); }
        catch (Exception ex)
        {
            _problems[key] = "This didn't load. Try again in a moment.";
            var what = key.Split(':')[0];
            if (_told.Add("tripped over " + what)) Mod.Log.Warning($"[menus] creations: loading ({what}): {Cause(ex)}");
            return otherwise;
        }
    }

    /// <summary>Once per kind, for the log. No names in there.</summary>
    private void Tell(string what, string how)
    {
        if (_told.Add(what)) Mod.Log.Msg($"[menus] creations: {what}: {how}");
    }

    private static string Cause(Exception ex)
    {
        while (ex is TargetInvocationException { InnerException: { } inner }) ex = inner;
        return $"{ex.GetType().Name}: {ex.Message}";
    }

    /// <summary>The server's words if they are meant for people.</summary>
    private static string Why(string problem) => problem.Length is > 0 and < 160 && problem.Contains(' ') && !problem.Contains("Exception") && !problem.Contains('{') ? ForPeople(problem) : Trouble;

    /// <summary>Without the texts that send players to the old support page.</summary>
    private static string ForPeople(string? text) => string.IsNullOrWhiteSpace(text) || text.Contains("zendesk") ? Trouble : text;

    /// <summary>Reads an answer; one that can't be read is a problem too.</summary>
    private static string? Asking(Func<string?> read, string otherwise = Trouble)
    {
        try { return read(); }
        catch (Exception ex)
        {
            Mod.Log.Warning($"[menus] creations: an answer: {Cause(ex)}");
            return otherwise;
        }
    }

    /// <summary>A button that fails says so, and the page stays as it is.</summary>
    private static void Attempt(Action<string?> done, Action act)
    {
        try { act(); }
        catch (Exception ex)
        {
            Mod.Log.Warning($"[menus] creations: a button failed: {Cause(ex)}");
            done(Trouble);
        }
    }
}
