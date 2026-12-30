// The rooms to browse, from the game itself.
//
// Two ways lead to them. Lists that belong to the player (favorites, recent,
// their own...) come from RoomListModel, which follows what changes. Hot, New,
// the originals and searches are asked for directly, the way that model does,
// because it has no pages: this way there can be more than the first hundred.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed class OldRoomsGame : IOldRoomsData
{
    private const string Trouble = "The rooms didn't load. Check your connection, then try again.";
    private const string MoodTrouble = "The moods didn't load. Check your connection, then try again.";
    private const int AtOnce = 100, FromCategory = 20;
    private const int Loading = 2, LoadingMoods = 5; // so that More doesn't ask for eight lists in one go
    private const float ListSeconds = 10, MoodSeconds = 600, FriendSeconds = 5, TestSeconds = 30, Patience = 20;
    private const float Fresh = 60; // how long rooms are kept for when one comes back from looking at one

    /// <summary>The numbers RoomListModel has for its lists.</summary>
    private static readonly Dictionary<string, int> Sources = new()
    {
        ["staff"] = 2, ["recent"] = 3, ["mine"] = 4, ["recommended"] = 9, ["favorites"] = 10,
        ["friends"] = 11, ["subscriptions"] = 13, ["shuffle"] = 19,
    };
    private const int EventRooms = 24;

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly Dictionary<string, Held> _held = new();
    private readonly Dictionary<long, OldRoomsRoom> _rooms = new();
    private readonly Dictionary<long, (int Count, float Until)> _friends = new();
    private readonly Dictionary<string, (bool On, float Until)> _tests = new();
    private readonly Dictionary<long, (OldAnswer? Answer, float Asked)> _playlists = new();
    private readonly HashSet<string> _told = new();
    private readonly Random _random = new();

    private (OldAnswer? Answer, float Asked)? _moodsAsked, _tagsAsked;
    private List<long>? _moodIds;
    private List<OldRoomsMood>? _moods;
    private string? _moodProblem;
    private float _moodsCame;
    private IReadOnlyList<string>? _filterTags, _trendingTags;
    private OldReading<IReadOnlyList<(string, string?)>> _categories = new(TestSeconds);
    private OldReading<List<long>> _eventLists = new(TestSeconds);
    private bool? _junior;

    /// <summary>One list, as far as it came.</summary>
    private sealed class Held
    {
        public List<OldRoomsRoom>? Rooms;
        public string? Problem;
        public bool More, WantsMore, Left;
        public OldAnswer? Answer;
        public float Asked;
        public int Skip;
        public OldReading<List<OldRoomsRoom>> Reading = new(ListSeconds);
        private (List<OldRoomsRoom> From, OldRoomsSort Sort, IReadOnlyList<OldRoomsRoom> To)? _sorted;

        /// <summary>The game too only sorts what it has loaded.</summary>
        public IReadOnlyList<OldRoomsRoom>? By(OldRoomsSort sort)
        {
            if (Rooms is not { } rooms || sort == OldRoomsSort.Hot) return Rooms;
            if (_sorted is { } known && ReferenceEquals(known.From, rooms) && known.Sort == sort) return known.To;
            var sorted = (sort switch
            {
                OldRoomsSort.Newest => rooms.OrderByDescending(r => r.Created),
                OldRoomsSort.Oldest => rooms.OrderBy(r => r.Created),
                OldRoomsSort.NameAToZ => rooms.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase),
                _ => rooms.OrderByDescending(r => r.Name, StringComparer.OrdinalIgnoreCase),
            }).ToList();
            _sorted = (rooms, sort, sorted);
            return sorted;
        }
    }

    private OldRoomsGame(OldWatchUi ui) => (_ui, _models) = (ui, new(ui, _ => { }));

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register() => OldMenusInGame.Add("rooms", ui => new OldRoomsMenu(new OldRoomsGame(ui)));

    private float Now => Plex.Now(_ui);

    /// <summary>For what the page can do without.</summary>
    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("rooms: " + what, otherwise, read);

    // ── The lists ──

    private static string KeyOf(OldRoomsAsk ask) => $"{ask.List}|{ask.Words}|{ask.Tags}";

    public OldRoomsList<OldRoomsRoom> Rooms(OldRoomsAsk ask)
    {
        var key = KeyOf(ask);
        if (!_held.TryGetValue(key, out var held)) _held[key] = held = new();
        if (Sources.TryGetValue(ask.List, out var source)) FromModel(held, ask.List, source);
        else if (ask.List == "event") FromEvent(held);
        else if (ask.List == "clubhouses") FromAnswer(held, ask.List, _ => OldGame.Static("IKMMOCKDKAF", "CKPGDOGLMOC"), Clubhouses);
        else if (ask.List.StartsWith("mood:", StringComparison.Ordinal) && long.TryParse(ask.List[5..], out var mood)) FromMood(held, mood);
        else FromAnswer(held, ask.List, skip => Ask(ask, skip), RoomsIn);
        return new(held.By(ask.Sort), held.More, held.Rooms is null ? held.Problem : null);
    }

    public void LoadMore(OldRoomsAsk ask)
    {
        if (_held.TryGetValue(KeyOf(ask), out var held) && held.More && held.Answer is null) held.WantsMore = true;
    }

    public void Reload(OldRoomsAsk ask)
    {
        _held.Remove(KeyOf(ask));
        _models.Forget(ask.List);
        if (ask.List == "event") foreach (var list in EventLists()) _models.Forget($"event {list}");
        if (ask.List.StartsWith("mood:", StringComparison.Ordinal) && long.TryParse(ask.List[5..], out var mood) && _playlists.Remove(mood)) _moodRooms.Remove(mood);
    }

    public void Close()
    {
        _models.Drop();
        // What came stays, so that the page is as one left it after looking at a room.
        foreach (var held in _held.Values) held.Left = true;
        _friends.Clear();
        _rooms.Clear();
        if (_filterTags is { Count: 0 }) (_tagsAsked, _filterTags, _trendingTags) = (null, null, null);
        if (_moods is not null && Now - _moodsCame > MoodSeconds) ReloadMoods();
    }

    // ── From a request ──

    /// <summary>What RoomListModel asks for: its searches are the words and
    /// the tags in one text, its other lists are tags without "#".</summary>
    private static object? Ask(OldRoomsAsk ask, int skip)
    {
        var tags = ask.Tags.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (ask.List == "search")
            return OldGame.Static("IBEOONPEELF", "MOBJJDBNBMF", string.Join(" ", tags.Select(t => "#" + t).Prepend(ask.Words)).Trim(), skip, AtOnce);
        var list = Activator.CreateInstance(OldGame.ListOf(typeof(string)))!;
        if (ask.List is "new") OldGame.Call(list, "Add", "new");
        if (ask.List is "originals") OldGame.Call(list, "Add", "rro");
        foreach (var tag in tags) OldGame.Call(list, "Add", tag);
        return OldGame.Static("IBEOONPEELF", "FANOAMOPHBE", Game.As(list, OldGame.ListOf(typeof(string), "IReadOnlyList")), skip, AtOnce);
    }

    /// <summary>Keeps a list going: asks, waits, and asks for the next part.</summary>
    /// <param name="read">The rooms in an answer, and how many there were before any were left out.</param>
    private void FromAnswer(Held held, string list, Func<int, object?> ask, Func<OldAnswer, (List<OldRoomsRoom> Rooms, int Of)?> read)
    {
        var now = Now;
        if (held.Left && held.Answer is null && (now - held.Asked > Fresh || held.Problem is not null)) (held.Skip, held.WantsMore, held.Problem) = (0, true, null);
        held.Left = false;
        if (held.Answer is null)
        {
            if (held.Problem is not null || held.Rooms is not null && !held.WantsMore) return;
            (held.WantsMore, held.Asked) = (false, now);
            held.Answer = Or("asking for " + list, null, () => ask(held.Skip) is { } promise ? new OldAnswer(promise) : null);
        }
        else if (!held.Answer.Done && now - held.Asked < Patience) return;
        else
        {
            var answer = held.Answer;
            held.Answer = null;
            if (Or(list, null, () => read(answer)) is { } came)
            {
                Tell(list, $"{came.Rooms.Count} of {came.Of}", now - held.Asked);
                var before = held.Skip == 0 ? new() : held.Rooms!;
                var known = before.Select(r => r.Id).ToHashSet();
                held.Rooms = before.Concat(came.Rooms.Where(r => known.Add(r.Id))).ToList();
                held.Skip += came.Of;
                held.More = came.Of >= AtOnce;
                held.Problem = null;
                return;
            }
        }
        if (held.Answer is not null) return;
        // With rooms on show it's only the next part that is missing.
        held.More = false;
        if (held.Rooms is null) held.Problem = Trouble;
    }

    private (List<OldRoomsRoom>, int)? RoomsIn(OldAnswer answer)
    {
        if (answer.As(OldGame.ListOf(OldGame.Type("NEMINAEBALC"), "IReadOnlyList")) is not { } list) return null;
        var all = OldGame.Items(list).ToList();
        return (all.Where(MayShow).Select(Room).ToList(), all.Count);
    }

    /// <summary>Clubs I'm in that have a room of their own.</summary>
    private static (List<OldRoomsRoom>, int)? Clubhouses(OldAnswer answer)
    {
        if (answer.As(OldGame.ListOf(OldGame.Type("FOIJDINBPFG"))) is not { } list) return null;
        var clubs = new List<OldRoomsRoom>();
        foreach (var club in OldGame.Items(list))
            if (OldGame.Maybe(OldGame.Call(club, "IBNFHDILMDA")) is long room)
                clubs.Add(new(room, Words(club, "PBPGPHMFGHP"), 0, Image(club, "MFCEAGJKKJL"), Club: Long(OldGame.Call(club, "BLBABPJPBCG"))));
        return (clubs, 0);
    }

    /// <summary>The game leaves out rooms one can't go into from here, and
    /// those of players one ignores.</summary>
    private static bool MayShow(object room) => Or("who may go in", true, () =>
    {
        if (OldGame.Static("EEGNOHOELBG", "HEJAGBNBHFE", (int)Long(OldGame.Call(room, "DPJMMBLGKGF"))) is { } maker && OldGame.Call(maker, "JJNABIKJJDO") is true) return false;
        return OldGame.Static("IPNCAIGNFHM", "JGDFFOOEAHJ", room) is not { } may || OldGame.Call(may, "GADGPGENCLP") is true || OldGame.Call(may, "MGICMPLGAMN") is true;
    });

    // ── From the game's list model ──

    private void FromModel(Held held, string list, int source)
    {
        if (list == "shuffle" && held.Rooms is not null) return; // other rooms only when asked for
        if (Model(held, list, list, source, null) is not { } model) return;
        Look(held, list, model, () => model.Shown(), list == "shuffle" ? it => Room(it) with { Tags = Tags(it) } : Room);
    }

    /// <summary>Null when it isn't its turn yet, or it can't be made.</summary>
    private OldModel? Model(Held held, string name, string list, int source, long? keepsakes)
    {
        if (_models.Known(name) is { } known) return known;
        if (held.Problem is not null && !held.Left || _modelsMade.Count(made => _models.Known(made) is { Ready: false, Late: false }) >= Loading) return null;
        held.Left = false;
        _modelsMade.Add(name);
        var model = Or("the list " + list, null, () => _models.Need(name, "RRUI.Data.RoomListModel", it =>
        {
            OldGame.Set(it, "source", source);
            OldGame.Set(it, "maximumResultCount", AtOnce); // 32 if nobody says
            if (keepsakes is { } id) OldGame.Call(it, "BHIGKBJOGLM", id);
        }));
        held.Problem = model is null ? Trouble : null;
        return model;
    }

    private readonly HashSet<string> _modelsMade = new();

    private void Look(Held held, string list, OldModel model, Func<List<object>?> shown, Func<object, OldRoomsRoom> room)
    {
        held.Rooms = held.Reading.Get(Now, () => Or(list, null, () => shown()?.Select(room).ToList()));
        if (held.Rooms is not null && model.Ready) Tell(list, $"{held.Rooms.Count}", model.Age);
        held.Problem = held.Rooms is null && (model.Failed || model.Age > Patience) ? Trouble : null;
    }

    // ── The rooms of an event, where keepsakes are hidden ──

    private static object? Keepsakes() => OldGame.Service("HNDFNMJHEPM");

    private List<long> EventLists() => _eventLists.Get(Now, () => Or("event", new List<long>(), () =>
        Keepsakes() is { } keepsakes ? OldGame.Items(OldGame.Call(keepsakes, "MINBOEEEBDL")).Select(l => Long(OldGame.Call(l, "APJAKCMHHPN"))).ToList() : new())) ?? new();

    private void FromEvent(Held held)
    {
        var lists = EventLists();
        if (lists.Count == 0) { held.Rooms = new(); return; }
        var models = lists.Select(id => Model(held, $"event {id}", "event", EventRooms, id)).ToList();
        if (models.Any(m => m is null)) return;
        Look(held, "event", models[0]!, () =>
        {
            var parts = models.Select(m => m!.Shown()).ToList();
            return parts.Any(p => p is null) ? null : parts.SelectMany(p => p!).GroupBy(IdOf).Select(same => same.First()).ToList();
        }, Room);
    }

    public (string Item, string Id)? Needs(long room) => Or("what a room needs", ((string, string)?)null, () =>
    {
        if (Keepsakes() is not { } keepsakes || OldGame.Call(keepsakes, "BFGFHDJHBNJ", room) is not true) return null;
        foreach (var list in EventLists())
        {
            if (OldGame.Call(keepsakes, "IOIOGKPEEFB", list) is true || _models.Known($"event {list}") is not { } model) continue;
            if (OldGame.Call(model.It, "PFLIDCHOLJO") is { } item && OldGame.Call(item, "HPCBLBNCIGO") is { } what)
                return (Words(what, "PAOFGLNLIOD"), $"{Long(OldGame.Call(item, "BMCGEAEHOPD"))}");
        }
        return null;
    });

    // ── Moods ──

    public OldRoomsList<OldRoomsMood> Moods
    {
        get
        {
            if (_moods is null && _moodProblem is null) LoadMoods();
            return new(_moods, Problem: _moodProblem);
        }
    }

    public void ReloadMoods()
    {
        (_moodsAsked, _moodIds, _moods, _moodProblem) = (null, null, null, null);
        _playlists.Clear();
        _moodRooms.Clear();
    }

    /// <summary>First which playlists, then each of them.</summary>
    private void LoadMoods()
    {
        var now = Now;
        if (_moodIds is null)
        {
            _moodsAsked ??= (Or("asking for moods", null, () => new OldAnswer(OldGame.Static("IBEOONPEELF", "CMFICCFKJLH")!)), now);
            var (answer, asked) = _moodsAsked.Value;
            if (answer is { Done: false } && now - asked < Patience) return;
            _moodIds = Or("moods", null, () => answer?.As(OldGame.ListOf(typeof(long))) is { } ids ? OldGame.Items(ids).Select(Long).Distinct().ToList() : null);
            if (_moodIds is null) { _moodProblem = MoodTrouble; return; }
        }
        var (moods, waiting) = (new List<OldRoomsMood>(), 0);
        foreach (var id in _moodIds)
        {
            if (waiting >= LoadingMoods) break;
            if (Playlist(id, out var loading) is { } list)
                moods.Add(new(id, Words(list, "PBPGPHMFGHP"), Words(list, "MNALFFFBMOP"), Image(list, "LBODOGDPCIG"), RoomsOf(id, list).Count));
            if (loading) waiting++;
        }
        if (waiting > 0) return;
        if (moods.Count == 0 && _moodIds.Count > 0) { _moodProblem = MoodTrouble; return; }
        (_moods, _moodsCame) = (moods, now);
        Tell("moods", $"{moods.Count} of {_moodIds.Count}", now - _moodsAsked!.Value.Asked);
    }

    private object? Playlist(long id, out bool loading)
    {
        if (!_playlists.TryGetValue(id, out var asked))
            _playlists[id] = asked = (Or("asking for a mood", null, () => new OldAnswer(OldGame.Static("IBEOONPEELF", "ODHLLDKKGHO", id, false)!)), Now);
        loading = asked.Answer is { Done: false } && Now - asked.Asked < Patience;
        return loading ? null : Or("a mood", null, () => asked.Answer?.As(OldGame.Type("DAFNFCFDPJB")));
    }

    private readonly Dictionary<long, List<OldRoomsRoom>> _moodRooms = new();

    private List<OldRoomsRoom> RoomsOf(long id, object playlist)
    {
        if (_moodRooms.TryGetValue(id, out var known)) return known;
        return _moodRooms[id] = Or("rooms of a mood", new List<OldRoomsRoom>(), () => OldGame.Items(OldGame.Call(playlist, "LOJPBPBNBGL")).Where(MayShow).Select(Room).ToList());
    }

    private void FromMood(Held held, long id)
    {
        if ((held.Rooms ?? (object?)held.Problem) is not null && !held.Left) return;
        var list = Playlist(id, out var loading);
        if (loading) return;
        held.Left = false;
        if (list is not null) held.Rooms = RoomsOf(id, list);
        held.Problem = held.Rooms is null ? Trouble : null;
    }

    // ── Tags, shuffle and categories ──

    public IReadOnlyList<string>? FilterTags { get { LoadTags(); return _filterTags; } }
    public IReadOnlyList<string>? TrendingTags { get { LoadTags(); return _trendingTags; } }

    private void LoadTags()
    {
        if (_filterTags is not null) return;
        _tagsAsked ??= (Or("asking for tags", null, () => new OldAnswer(OldGame.Static("IBEOONPEELF", "EBHOKNECPBA")!)), Now);
        var (answer, asked) = _tagsAsked.Value;
        if (answer is { Done: false } && Now - asked < Patience) return;
        // Without them there are no filters, and the rooms are still there.
        (_filterTags, _trendingTags) = Or("tags", (Array.Empty<string>(), Array.Empty<string>()), () =>
        {
            if (answer?.As(OldGame.Type("AKCLLEJNFFD")) is not { } tags) return (Array.Empty<string>(), Array.Empty<string>());
            string[] Read(string getter) => OldGame.Items(OldGame.Call(tags, getter)).OfType<string>().Select(t => t.TrimStart('#')).Where(t => t.Length > 0).Distinct().ToArray();
            var (pinned, trending) = (Read("KPLCGLDDBKN"), Read("HNGFNJALHMC"));
            Tell("tags", $"{pinned.Length} to filter by, {trending.Length} on the rise", Now - asked);
            return (pinned, trending);
        });
    }

    public bool IsJunior => _junior ??= Or("my age", (bool?)false, () => OldPlayers.Find(OldPlayers.Me)?.Junior) ?? false;

    public bool HasShuffle => Test("LMIBEBGIMFA");
    public bool CategoryPicksRoom => Test("CPLGKCLCPCN");

    /// <summary>What the game decides by its split tests.</summary>
    private bool Test(string name)
    {
        if (_tests.TryGetValue(name, out var known) && Now < known.Until) return known.On;
        var on = Or("the test " + name, false, () => OldGame.Static("MFADOFJBIGO", name) is true);
        _tests[name] = (on, Now + TestSeconds);
        return on;
    }

    public IReadOnlyList<(string Tag, string? Picture)>? Categories => _categories.Get(Now, () => Or("categories", Array.Empty<(string, string?)>(), () =>
        !Test("BFNPIFAHHMA") ? Array.Empty<(string, string?)>() : OldGame.Items(OldGame.Static("MFADOFJBIGO", "JKJDPOIOMKL"))
            .Select(c => ((OldGame.Get(c, "Tag") as string ?? "").TrimStart('#'), OldGame.Get(c, "ImageName") is string { Length: > 0 } picture ? picture : null))
            .Where(c => c.Item1.Length > 0).ToArray()));

    /// <summary>The game goes straight into the room it picks; here one gets to see it first.</summary>
    public void PickRoom(string tag, Action<long, string?> done)
    {
        var answer = Or("asking for a category", null, () => new OldAnswer(OldGame.Static("IBEOONPEELF", "MOBJJDBNBMF", "#" + tag, 0, FromCategory)!));
        if (answer is null) { done(0, Trouble); return; }
        OldWaiting.Then(_ui, answer, end =>
        {
            if (end is null || Or("a category", null, () => RoomsIn(end)) is not { } came) done(0, Trouble);
            else if (came.Item1.Count == 0) done(0, $"No room came up for #{tag}. Pick it again, or another one.");
            else done(came.Item1[_random.Next(came.Item1.Count)].Id, null);
        });
    }

    // ── A room ──

    public string Creator(long maker) => maker == 0 ? "" : Or("makers", "", () => OldPlayers.Find(maker)?.Username ?? "");

    public int Friends(long room)
    {
        var now = Now;
        if (_friends.TryGetValue(room, out var known) && now < known.Until) return known.Count;
        var count = Or("friends in a room", 0, () => OldGame.Items(OldGame.Static("RecNet.Matchmaking", "JDGCCKHNGGC", room)).Count());
        _friends[room] = (count, now + FriendSeconds);
        return count;
    }

    private static long IdOf(object room) => Long(OldGame.Call(room, "JDMFAGDAABC"));

    private OldRoomsRoom Room(object it)
    {
        var id = IdOf(it);
        if (_rooms.TryGetValue(id, out var known)) return known;
        return _rooms[id] = new(id, Words(it, "PBPGPHMFGHP"), Long(OldGame.Call(it, "DPJMMBLGKGF")), Image(it, "LBODOGDPCIG"),
            Or("originals", false, () => OldGame.Plain(OldGame.Call(it, "MNCCCJKJIPD")) is true),
            Or("cheers", 0, () => OldGame.Call(it, "NHNPKMPKNGE") is { } stats ? (int)Long(OldGame.Call(stats, "DIOBGJLKJKI")) : 0),
            Or("dates", default(DateTime), () => OldGame.Time(OldGame.Call(it, "KNFOANAFIFN")) ?? default));
    }

    /// <summary>Only rooms to shuffle come with their tags, and one of the
    /// game's tests says whether to show them.</summary>
    private IReadOnlyList<string> Tags(object room) => Or("tags of a room", Array.Empty<string>(), () => !Test("PEFFNBMHPPG") ? Array.Empty<string>()
        : OldGame.Items(OldGame.Call(OldGame.As(room, "FGCPNAACHIK"), "OAFEIGOEJEK")).OfType<string>().Select(t => t.TrimStart('#')).ToArray());

    private static long Long(object? number) => Convert.ToInt64(OldGame.Plain(number) ?? 0);
    private static string Words(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) as string ?? "";
    private static string? Image(object it, string getter) => Words(it, getter) is { Length: > 0 } name ? name : null;

    /// <summary>Once per list, for the log.</summary>
    private void Tell(string what, string came, float seconds)
    {
        if (_told.Add(what)) Mod.Log.Msg($"[menus] rooms: {what}: {came}, {seconds:0.0} s after asking");
    }
}
