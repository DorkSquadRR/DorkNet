// The limited-time event of the challenges menu: its rewards, its rooms and the
// XP boost. The game has one service for the event, one for what is hidden in
// its rooms ("keepsakes"), and its own requests for the boost.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldChallengesGame
{
    private const string Events = "EEOBFBBKMOJ", Keepsakes = "HNDFNMJHEPM", EventRequests = "CKJEDAHMJHO";
    private const int Tokens = 2, RoomsAtOnce = 10;
    private const float FreshFor = 60, BoostPatience = 30;
    // The event's own texts, by the game's numbers for them.
    private const int ShopRoom = 1, FirstInfo = 3, Infos = 3, RoomsHead = 27, BonusHead = 28, RoomsAbout = 32, BonusAbout = 33;

    private OldReading<OldChallengesEvent> _event = new(1);
    private OldAnswer? _looking, _boosts, _boostXp, _shop;
    private float _fresh, _xpAsked, _boughtAt = -1;
    private DateTime? _start, _end;
    private DateTime? _lastBoost, _boostBefore;
    private object? _boost;
    private bool _none, _seen;
    private readonly Dictionary<long, OldAnswer> _roomsAsked = new();
    private readonly Dictionary<long, OldChallengesRoom?> _rooms = new();

    public bool EventKnown => Event is not null || _none;

    public OldChallengesEvent? Event
    {
        get
        {
            if (_event.Get(Now, () => Read("event", ReadEvent)) is not { } now) return null;
            var left = Left(_end);
            var all = _start is { } start && _end is { } end ? (end - start).TotalSeconds : 0;
            return now with { SecondsLeft = left, TimeShare = all > 0 ? (float)Math.Clamp(left / all, 0, 1) : 0 };
        }
    }

    private void ForgetEvent()
    {
        LeaveEvent();
        _event = new(1);
        _none = false;
        _roomsAsked.Clear();
        _rooms.Clear();
        _shop = null;
    }

    private void LeaveEvent()
    {
        (_looking, _boosts, _boostXp, _boost) = (null, null, null, null);
        (_fresh, _xpAsked, _seen) = (0, 0, false);
        _event.Again();
    }

    private OldChallengesEvent? ReadEvent()
    {
        var events = Service(Events);
        // While the game asks for it again there is none for a moment; what was read before stays.
        if (OldGame.Call(events, "GNEGKAGDFJG") is not { } it || OldGame.Call(events, "LNPDJFNINGJ") is not { } record)
        {
            _looking ??= new OldAnswer(OldGame.Call(events, "CEEDBCIPDDB")!);
            if (_looking.Failed) _problems.TryAdd("event", _looking.Problem is { Length: > 0 } why ? why : NoLoad);
            else if (_looking.Done) _none = true;
            return null;
        }
        var status = Whole(OldGame.Call(events, "GABFINCBLHE"));
        if (status == 0) { _none = true; return null; }
        var phase = status switch { 1 => OldChallengesPhase.Running, 2 => OldChallengesPhase.Collecting, 4 => OldChallengesPhase.Completed, _ => OldChallengesPhase.Ended };
        var (start, end, collect) = (OldGame.Time(OldGame.Call(it, "CNBPCNBBLLM")), OldGame.Time(OldGame.Call(it, "LAHGHMKCMDM")), OldGame.Time(OldGame.Call(it, "DIGFJDOEBJM")));
        (_start, _end) = phase == OldChallengesPhase.Collecting || end < Clock ? (end, collect) : (start, end);

        var xp = Whole(OldGame.Call(record, "APEGAPNELEN"));
        var rewards = Rewards(events, it, record, xp);
        var hides = OldGame.Or("challenges: what is hidden", false, () => OldGame.Call(Service(Keepsakes), "BCOPGOAOABE") is true);
        var rooms = hides ? OldGame.Or<IReadOnlyList<OldChallengesRooms>?>("challenges: event rooms", Array.Empty<OldChallengesRooms>(), () => RoomLists(it)) : null;
        var (times, minutes) = (Convert.ToSingle(OldGame.Call(it, "GGLJCJPGBLL")), Whole(OldGame.Call(it, "FAKBNLPGENA")));
        var now = new OldChallengesEvent(OldGame.Call(it, "PBPGPHMFGHP") as string is { Length: > 0 } name ? name : "Limited-time event", phase, 0, 0, xp)
        {
            Rewards = rewards,
            Keepsakes = hides ? OldGame.Or("challenges: what the hidden things are called", "keepsakes", () => OldGame.Call(Service(Keepsakes), "KBFEHPPOHLN", OldGame.Call(Service(Keepsakes), "DIFNIEPPCLA")) as string is { Length: > 0 } called ? called : "keepsakes") : "",
            Picture = OldGame.Call(it, "NGGMEDMBOIK") as string is { Length: > 0 } picture ? picture : null,
            Info = Enumerable.Range(0, Infos).Select(i => (Title: Words(FirstInfo + i * 2), Text: Words(FirstInfo + i * 2 + 1))).Where(i => i.Title.Length + i.Text.Length > 0).ToList(),
            Daily = times > 1 && minutes > 0 ? (times, minutes, Whole(OldGame.Call(record, "JJLJNEOCKJO"))) : null,
            Shop = Shop(Words(ShopRoom)),
            RoomsText = hides ? Words(RoomsAbout) : "",
            BonusText = hides ? Words(BonusAbout) : "",
            Rooms = rooms,
            Items = rooms?.Where(r => r.Item is not null).Select(r => r.Item!).GroupBy(i => i.Id).Select(g => g.First()).ToList() ?? (IReadOnlyList<OldChallengesItem>)Array.Empty<OldChallengesItem>(),
            Boost = OldGame.Call(it, "JPCLIADDJBB") is true ? OldGame.Or<OldChallengesBoost?>("challenges: XP boost", null, () => Boost(it, record)) : null,
        };
        Tell("event", $"an event with {rewards.Count} rewards, {phase}");
        if (!_seen)
        {
            _seen = true;
            OldGame.Call(events, "PBGDAAALFEP"); // the watch stops pointing at it
        }
        if (Now >= _fresh) Refresh();
        return now;

        string Words(int which) => OldGame.Or("challenges: the event's texts", "", () => OldGame.Call(events, "PMINJHPIJGA", which) as string ?? "");
    }

    /// <summary>Asks for the event and one's XP again.</summary>
    private void Refresh()
    {
        _fresh = Now + FreshFor;
        OldGame.Call(Service(EventRequests), "CBNCHHFAABE"); // or the game shows the XP it asked for first
        OldGame.Call(Service(Events), "LNPEMMMGCPC");
        _event.Again();
    }

    // ── Rewards ──

    /// <summary>The XP for each counts from the beginning. The bonus reward at
    /// the end can be had again and again, for as much XP each time.</summary>
    private List<OldChallengesReward> Rewards(object events, object it, object record, int xp)
    {
        var all = OldGame.Items(OldGame.Call(it, "LKMCIHEKLNN")).ToList();
        var main = Whole(OldGame.Call(events, "KNEIMEHNBGB"));
        var (claimed, bonus) = (Whole(OldGame.Call(record, "HOAINDBGNHN")), Whole(OldGame.Call(record, "EMLGBHKMOPK")));
        var last = main >= 0 && main < all.Count ? Xp(all[main]) : 0;
        return all.Select((reward, i) =>
        {
            var need = Xp(reward);
            var again = OldGame.Call(reward, "FMIAHGPFNMO") is true;
            var have = again ? Math.Max(0, xp - last - bonus * need) : xp;
            var state = !again && i < claimed ? OldChallengesClaim.Claimed : have >= need && (!again || need > 0 && claimed > main) ? OldChallengesClaim.Ready : OldChallengesClaim.Locked;
            var item = OldGame.Or<object?>("challenges: what an event gives", null, () => StoreItem(Whole(OldGame.Call(reward, "BDNPIOOBFNP"))));
            var drop = item is null ? null : OldGame.Call(item, "HPCBLBNCIGO");
            var picture = OldGame.Call(reward, "LBODOGDPCIG") as string is { Length: > 0 } image ? image : drop is null ? null : _drawings.Name($"drop {OldGame.Call(drop, "BDNPIOOBFNP")}", drop);
            return new OldChallengesReward(i, drop is null ? "Gift box" : Name(drop), picture, have, need, state, i == main && !again, again);
        }).ToList();

        static int Xp(object reward) => Whole(OldGame.Call(reward, "APEGAPNELEN"));
    }

    private object? StoreItem(int drop) => Handed(Service("AGOLALPNOBE"), "LAGGPPMJCOE", drop);

    public void Claim(int reward, bool again, Action<string?> done) => Try("claiming", done, () =>
    {
        // The game only counts how many were claimed, so it goes one by one.
        if (Event?.Rewards is { } all && all.Any(r => r.Index < reward && r.State != OldChallengesClaim.Claimed)) { done("Claim the rewards before this one first."); return; }
        if (OldGame.Call(Service(Events), "GKANPKEGBGE", reward) is not { } promise) { done(Playing); return; }
        Answer(promise, problem =>
        {
            if (problem is null) OldGame.Or("challenges: the event anew", false, () => { Refresh(); return true; });
            done(problem);
        });
    });

    // ── Rooms ──

    private (string Id, string Name) Shop(string room)
    {
        if (room.Length == 0) return ("", "");
        _shop ??= new OldAnswer(OldGame.Type("IBEOONPEELF").GetMethod("GCDEEOBDKHA", new[] { typeof(string) })!.Invoke(null, new object[] { room })!);
        return Room(_shop) is { } it ? (it.Id, it.Name) : ("", "");
    }

    private static OldChallengesRoom? Room(OldAnswer answer) => answer.As(OldGame.Type("NEMINAEBALC")) is { } it
        ? new($"{OldGame.Plain(OldGame.Call(it, "JDMFAGDAABC"))}", OldGame.Plain(OldGame.Call(it, "PBPGPHMFGHP")) as string ?? "", OldGame.Plain(OldGame.Call(it, "LBODOGDPCIG")) as string is { Length: > 0 } picture ? picture : null, 0, 0) : null;

    /// <summary>A room by its id; false while it's on its way.</summary>
    private bool Room(long id, out OldChallengesRoom? room)
    {
        if (_rooms.TryGetValue(id, out room)) return true;
        if (!_roomsAsked.TryGetValue(id, out var answer))
        {
            if (_roomsAsked.Count < RoomsAtOnce) _roomsAsked[id] = new OldAnswer(OldGame.Static("IBEOONPEELF", "GCDEEOBDKHA", id)!);
            return false;
        }
        if (!answer.Done) return false;
        _roomsAsked.Remove(id);
        _rooms[id] = room = Room(answer);
        return true;
    }

    /// <summary>Null until every room is there.</summary>
    private IReadOnlyList<OldChallengesRooms>? RoomLists(object it)
    {
        var keepsakes = Service(Keepsakes);
        var lists = new List<OldChallengesRooms>();
        var all = true;
        var counts = new int[2];
        foreach (var list in OldGame.Items(OldGame.Call(it, "HNPFKOCNDIE")))
        {
            var id = Convert.ToInt64(OldGame.Call(list, "APJAKCMHHPN"));
            var bonus = Whole(OldGame.Call(list, "HNPIMBDBBGC")) == 1;
            var rooms = new List<OldChallengesRoom>();
            foreach (var one in OldGame.Items(OldGame.Call(list, "JBKCIAONEPH")))
                if (!Room(Convert.ToInt64(OldGame.Call(one, "JDMFAGDAABC")), out var room)) all = false;
                else if (room is not null) rooms.Add(room);
            var today = Convert.ToInt64(OldGame.Call(keepsakes, "AGOIFMBBOCB", id));
            var next = Handed(keepsakes, "PMMEFCNIMFH", id);
            var head = OldGame.Call(Service(Events), "PMINJHPIJGA", bonus ? BonusHead : RoomsHead) as string;
            lists.Add(new($"{(string.IsNullOrEmpty(head) ? bonus ? "Bonus Rooms" : "Event Rooms" : head)} {++counts[bonus ? 1 : 0]}", bonus, rooms, bonus && OldGame.Call(keepsakes, "IOIOGKPEEFB", id) is not true ? Opens(keepsakes, id) : null)
            {
                Today = rooms.Find(r => r.Id == $"{today}"),
                NextRoomIn = Left(OldGame.Time(next)),
            });
        }
        return all ? lists : null;
    }

    /// <summary>What has to be bought for a list of rooms.</summary>
    private OldChallengesItem? Opens(object keepsakes, long list)
    {
        if (StoreItem(Whole(OldGame.Call(keepsakes, "ABKNOJPGEDP", list))) is not { } item || OldGame.Call(item, "HPCBLBNCIGO") is not { } drop) return null;
        return new($"{Whole(OldGame.Call(item, "BMCGEAEHOPD"))}", Name(drop), _drawings.Name($"drop {OldGame.Call(drop, "BDNPIOOBFNP")}", drop),
            Whole(OldGame.Call(item, "GCMHCGHIJPN", Tokens)), OldGame.Static("CENNKDPAAOA", "EEJKFKPAPAH", drop) is true);
    }

    // ── XP boost ──

    private OldChallengesBoost? Boost(object it, object record)
    {
        var id = Convert.ToInt64(OldGame.Call(it, "KLPCJKIDFMF"));
        var requests = Service(EventRequests);
        _boosts ??= new OldAnswer(OldGame.Call(requests, "HKMBEFABIBD", id)!);
        if (_boost is null && _boosts.Done) _boost = OldGame.Items(_boosts.As(OldGame.ListOf(OldGame.Type("RecNet.ProgressionEventPurchasableXpBoostDTO")))).FirstOrDefault();
        if (_boost is not { } boost) return null;
        if (_boostXp is null || Now > _xpAsked + FreshFor && _boostXp.Done)
            (_boostXp, _xpAsked) = (new OldAnswer(OldGame.Call(requests, "GBNFGMOGLNG", id, OldGame.Call(boost, "EAFOKEBEFNC"))!), Now);
        if (_boostXp.Number is { } counted) _boostGives = (int)counted;

        _lastBoost = Maybe(OldGame.Call(record, "FHLOFIMPKDC"));
        var again = _lastBoost + Ticks("GOHGJMCMACK");
        // Between paying and the XP being there.
        var coming = _boughtAt >= 0 && _lastBoost == _boostBefore && Now < _boughtAt + BoostPatience;
        if (!coming) _boughtAt = -1;
        var state = coming ? OldChallengesBoostState.Coming : again > Clock ? OldChallengesBoostState.Resting : OldChallengesBoostState.Ready;
        var full = Whole(OldGame.Call(boost, "NLHIIGODPFH"));
        // Without anything off for members there is no reason to become one.
        var member = OldGame.Or("challenges: membership", false, () => OldPlus.Member);
        var plus = member || OldGame.Or("challenges: the discount for members", 0, () => OldPlus.Percent) <= 0;
        return new(state, _boostGives, Whole(OldGame.Call(boost, "LGJAMODMILC")), Span(Ticks("DHLDDPMOBIM")), Whole(OldGame.Call(boost, "PINJCLBOMEA")), BoostPrice(boost), full, plus, Span(Ticks("GOHGJMCMACK")), Left(again));

        TimeSpan Ticks(string getter) => new(Convert.ToInt64(OldGame.Call(boost, getter)));
    }

    private int _boostGives;

    /// <summary>What the game's own page asks for it, and sends: members pay less.</summary>
    private static int BoostPrice(object boost)
    {
        var full = Whole(OldGame.Call(boost, "NLHIIGODPFH"));
        return OldGame.Or("challenges: the price for members", full, () => OldPlus.Price(full));
    }

    private static string Span(TimeSpan time)
    {
        var (count, unit) = time.TotalDays >= 1 && time.TotalDays % 1 == 0 ? ((int)time.TotalDays, "day") : time.TotalHours >= 1 ? ((int)Math.Round(time.TotalHours), "hour") : ((int)Math.Ceiling(time.TotalMinutes), "minute");
        return count == 1 ? unit : $"{count} {unit}s";
    }

    public void BuyBoost(Action<string?> done) => Try("the boost", done, () =>
    {
        if (_boost is not { } boost || OldGame.Call(Service(Events), "GNEGKAGDFJG") is not { } it) { done(Trouble); return; }
        var before = _lastBoost;
        Answer(OldGame.Static("DCFKEFHJAGC", "BBOHELBIKCE", OldGame.Call(it, "KLPCJKIDFMF"), OldGame.Call(boost, "EAFOKEBEFNC"), BoostPrice(boost), _boostGives), problem =>
        {
            if (problem is null)
            {
                (_boughtAt, _boostBefore, _boostXp) = (Now, before, null);
                OldGame.Or("challenges: after the boost", false, () =>
                {
                    Refresh();
                    return true;
                });
            }
            done(problem switch
            {
                null => null,
                _ when problem.Contains("fund", StringComparison.OrdinalIgnoreCase) => "You don't have enough tokens for this boost.",
                _ when problem.Contains("cooldown", StringComparison.OrdinalIgnoreCase) => "You used this boost already. Wait until it's available again.",
                _ when problem.Contains("price", StringComparison.OrdinalIgnoreCase) => "The price has changed. Go back and look again.",
                _ => problem,
            });
        });
    });
}
