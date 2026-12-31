// Events, from the game's own service for them (EMMAMFINMMJ): the one its new
// pages stand on. It keeps what it got and follows what the server says, and
// it gives whole lists, so there are no further pages to ask for.
//
// An event only names its room, club and organizer by number. Those are looked
// up for the ones on show, not for a list of a hundred.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;

namespace DorkNet.ClientMod;

internal sealed class OldEventsGame : IOldEventsData
{
    private const string Service = "EMMAMFINMMJ", RoomService = "IBEOONPEELF", ClubService = "IKMMOCKDKAF", Matchmaking = "RecNet.Matchmaking";
    private const string Trouble = "That didn't work. Try again in a moment.";
    private const float Patience = 20, ListSeconds = 30, OneSeconds = 15, InstanceSeconds = 5, AnswerSeconds = 5, FriendSeconds = 30, LongSeconds = 600, PhotoSeconds = 300, HereSeconds = 0.5f;
    private const int RoomsAtOnce = 100, AtOnce = 4, FarAheadDays = 14, FriendsWith = 3;
    // The game's numbers.
    private const int ByStart = 0, ByAttendance = 1, Success = 0, Unchanged = 5, TagsFailed = 25;
    private const int FromEventPage = 20, Matchmade = 0, NewPrivate = 2, AlreadyInBest = 13, AlreadyThere = 17, ShareEvent = 4;
    private const int Hosts = 256, Everyone = int.MaxValue;

    private readonly OldWatchUi _ui;
    private readonly Dictionary<string, Held> _held = new();
    private readonly Dictionary<long, Mine> _answers = new();
    /// <summary>How many were in it when the list of running events came.</summary>
    private readonly Dictionary<long, int> _inside = new();
    private readonly Dictionary<string, FoundRooms> _found = new();
    private readonly HashSet<string> _told = new();
    private readonly OldReading<HashSet<long>> _friends = new(FriendSeconds);
    private readonly OldReading<Place> _here = new(HereSeconds);

    /// <summary>Something asked for, and what came last.</summary>
    private sealed class Held
    {
        public OldAnswer? Answer;
        public float Since, Until;
        public object? Value;
        public string? Problem;
    }

    /// <summary>What I answered to an event.</summary>
    private sealed class Mine
    {
        public object? Promise;
        public OldAnswer? Answer;
        public float Until;
        public OldEventsAnswer Value;
    }

    private sealed class FoundRooms
    {
        public List<Hall>? Rooms;
        public OldAnswer? Answer;
        public float Since;
        public bool More, Wanted = true;
        public string? Problem;
    }

    /// <summary>Where I am: numbers, zero for nowhere.</summary>
    private sealed record Place(long Instance, long Event);

    /// <summary>One of the game's events; the picture and names of what it
    /// only has numbers for come with <see cref="Dressed"/>.</summary>
    private sealed record Known(object It, OldEvent Event, long RoomId, long SubroomId, long ClubId, long Organizer, long Broadcasting);

    /// <summary>A room of an event, whose maker is a number as well.</summary>
    private sealed record Hall(long Id, string Name, string? Picture, long Creator, int Capacity);

    private sealed record Guest(long Player, OldEventsAnswer Answer);
    private sealed record Copy(long Id, long Room, long Subroom, int Players, bool Full, bool Private, DateTime? Opened);

    /// <summary>A list whose items are only made when they're looked at.</summary>
    private sealed class Shown<T> : IReadOnlyList<T>
    {
        private readonly Func<int, T> _at;
        public Shown(int count, Func<int, T> at) => (Count, _at) = (count, at);
        public int Count { get; }
        public T this[int index] => _at(index);
        public IEnumerator<T> GetEnumerator() => Enumerable.Range(0, Count).Select(_at).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private OldEventsGame(OldWatchUi ui) => _ui = ui;

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register() => OldMenusInGame.Add("events", ui => new OldEventsMenu(new OldEventsGame(ui)));

    private float Now => Plex.Now(_ui);
    public DateTime Clock => DateTime.Now;

    /// <summary>For what the page can do without.</summary>
    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("events: " + what, otherwise, read);

    public void Close()
    {
        // What came stays, so that the page is there at once when one comes
        // back from a photo or a profile; it only is asked for again.
        foreach (var held in _held.Values) (held.Problem, held.Until) = (null, 0);
        foreach (var gone in _found.Where(f => f.Value.Rooms is null).Select(f => f.Key).ToList()) _found.Remove(gone);
        foreach (var answer in _answers.Values) answer.Until = 0;
        _friends.Again();
    }

    // ── Asking ──

    /// <summary>What was asked for, as soon as it's there. It is asked for
    /// again when it got old, and what there was stays until then.</summary>
    /// <param name="keep">Seconds until it's old.</param>
    private T? Load<T>(string key, string what, float keep, string problem, Func<object?> ask, Func<OldAnswer, T?> read) where T : class
    {
        if (!_held.TryGetValue(key, out var held)) _held[key] = held = new();
        var now = Now;
        if (held.Answer is { } answer)
        {
            var done = answer.Done;
            if (!done && now - held.Since < Patience) return held.Value as T;
            (held.Answer, held.Until) = (null, now + keep);
            if (done && !answer.Failed && Or(what, null, () => read(answer)) is { } value)
            {
                held.Value = value;
                Tell(what, value is ICollection all ? $"{all.Count}" : "there", now - held.Since);
            }
            else if (held.Value is null) held.Problem = problem;
            return held.Value as T;
        }
        if (held.Problem is not null || now < held.Until) return held.Value as T;
        (held.Since, held.Until) = (now, now + keep);
        held.Answer = Or("asking for " + what, null, () => ask() is { } promise ? new OldAnswer(promise) : null);
        if (held.Answer is null && held.Value is null) held.Problem = problem;
        return held.Value as T;
    }

    private void Tell(string what, string much, float seconds)
    {
        if (_told.Add(what)) Mod.Log.Msg($"[menus] events: {what}: {much}, after {seconds:0.0} s");
    }

    private static string KeyOf(object asked) => asked is OldEventsAsk ask ? $"list|{Base(ask.List)}|{Query(ask)}|{(ask.List is OldEventsList.Room or OldEventsList.Club ? ask.About : "")}" : (string)asked;

    /// <summary>Three lists are parts of the same one.</summary>
    private static OldEventsList Base(OldEventsList list) => list == OldEventsList.Created ? OldEventsList.Mine : list;

    public string? Problem(object asked)
    {
        var key = KeyOf(asked);
        if (key.StartsWith("rooms:", StringComparison.Ordinal)) return _found.TryGetValue(key[6..], out var found) && found.Rooms is null ? found.Problem : null;
        if (key.StartsWith("subrooms:", StringComparison.Ordinal)) key = "room details:" + key[9..];
        return _held.TryGetValue(key, out var held) && held is { Value: null, Problem: { } problem } ? problem
            : asked is OldEventsAsk { List: OldEventsList.MyClubs } ? Problem("clubs") : null;
    }

    public void Reload(object asked)
    {
        var key = KeyOf(asked);
        if (key.StartsWith("rooms:", StringComparison.Ordinal)) _found.Remove(key[6..]);
        if (key.StartsWith("subrooms:", StringComparison.Ordinal)) key = "room details:" + key[9..];
        Old(key);
        if (asked is OldEventsAsk { List: OldEventsList.MyClubs }) Old("clubs");
    }

    /// <summary>Asks for it again the next time it's drawn.</summary>
    private void Old(string key)
    {
        if (_held.TryGetValue(key, out var held)) (held.Problem, held.Until) = (null, 0);
    }

    // ── What the game says ──

    private static long Whole(object? number) => Convert.ToInt64(OldGame.Plain(number) ?? 0L);
    private static long WholeIn(object it, string getter) => Whole(OldGame.Call(it, getter));
    private static long MaybeIn(object it, string getter) => OldGame.Maybe(OldGame.Call(it, getter)) as long? ?? 0;
    private static string Words(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) as string ?? "";
    private static string? Image(object it, string getter) => Words(it, getter) is { Length: > 0 } name ? name : null;
    private static bool Yes(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) is true;
    private static Type ListOf(string item, string kind = "List") => OldGame.ListOf(OldGame.Type(item), kind);

    /// <summary>What a promise of one of the game's enums came to; -1 for none.</summary>
    private static int Choice(OldAnswer? answer, object promise) =>
        answer is { Done: true, Failed: false } && OldGame.Field(promise, "KGFIMLECODA") is var box && box != IntPtr.Zero ? Marshal.ReadInt32(IL2CPP.il2cpp_object_unbox(box)) : -1;

    private static object None(Type of) => OldGame.Nothing(of);
    private static object Maybe(long number) => number == 0 ? None(typeof(long)) : OldGame.Some(typeof(long), number);

    /// <summary>A time on this computer's clock as the game's, which is in UTC.</summary>
    private static object Time(DateTime local) => Activator.CreateInstance(OldGame.Type("Il2CppSystem.DateTime"), local.ToUniversalTime().Ticks, Enum.ToObject(OldGame.Type("Il2CppSystem.DateTimeKind"), (int)DateTimeKind.Utc))!;

    private static object Texts(IEnumerable<string> texts)
    {
        var list = Activator.CreateInstance(OldGame.ListOf(typeof(string)))!;
        foreach (var text in texts) OldGame.Call(list, "Add", text);
        return list;
    }

    private static object GameService(string type)
    {
        var container = OldGame.Static("GOBKBBJHBCO", "OICLHHKAKJL")!;
        var find = container.GetType().GetMethods().First(m => m.Name == "HEJAGBNBHFE" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
        return find.MakeGenericMethod(OldGame.Type(type)).Invoke(container, new object?[] { null }) ?? throw new InvalidOperationException($"the game has no {type} yet");
    }

    private Place Here() => _here.Get(Now, () => Or("where I am", new Place(0, 0), () =>
        OldGame.Static(Matchmaking, "JHCBBGAFJEB") is { } here ? new Place(WholeIn(here, "BENNFKJBEPG"), WholeIn(here, "OHEHFPJMOFI")) : new(0, 0)))!;

    // ── Me ──

    public string MyName => OldPlayers.Find(OldPlayers.Me) is { } me ? "@" + me.Username : "";
    public bool MaySearch => OldPlayers.Find(OldPlayers.Me)?.Junior != true;

    /// <summary>The game doesn't know beforehand either: the server refuses,
    /// and says why.</summary>
    public string WhyNotCreate => "";

    public bool MayOverflow => _overflow ??= Or("whether overflow instances are allowed", false, () => OldGame.Plain(OldGame.Static("OPMAPIOEIFG", "PLHAPELCOLJ")) is true);
    private bool? _overflow;

    // ── Lists of events ──

    private const string NoEvents = "The events couldn't be loaded. Check your connection and try again.";

    /// <summary>The game sends the tags and the words as one text.</summary>
    private static string Query(OldEventsAsk ask) =>
        string.Join(" ", new[] { ask.Tags, ask.List == OldEventsList.Search ? ask.About : "" }.Where(w => w.Length > 0));

    public bool HasMore(OldEventsAsk ask) => false; // they come all at once
    public void More(OldEventsAsk ask) { }

    public IReadOnlyList<OldEvent>? Events(OldEventsAsk ask)
    {
        var list = Base(ask.List);
        var clubs = new List<OldEventsClub>();
        if (list == OldEventsList.MyClubs)
        {
            if (MyClubs() is not { } mine) return null;
            if (mine.Count == 0) return Array.Empty<OldEvent>();
            clubs = mine;
        }
        if (Load(KeyOf(ask), $"{list}", ListSeconds, NoEvents, () => Request(ask with { List = list }, clubs), answer => Read(answer, list)) is not { } all) return null;
        var clock = Clock;
        var fitting = all.Where(k => Fits(ask, k.Event, clock));
        var shown = (ask.List switch
        {
            OldEventsList.Popular => fitting.OrderByDescending(k => k.Event.Going),
            OldEventsList.Live => fitting,
            OldEventsList.Past => fitting.OrderByDescending(k => k.Event.Start),
            _ => fitting.OrderBy(k => k.Event.Start),
        }).ToList();
        return new Shown<OldEvent>(shown.Count, i => Dressed(shown[i]));
    }

    private static object? Request(OldEventsAsk ask, List<OldEventsClub> clubs)
    {
        switch (ask.List)
        {
            case OldEventsList.Live: return OldGame.Static(Service, "FIKHCEPDIBF", Query(ask));
            case OldEventsList.Upcoming when ask.Tags.Length == 0: return OldGame.Static(Service, "HIHEFBMPOGC");
            case OldEventsList.Mine: return OldGame.Static(Service, "KICMJAJDBPA");
            // The game leaves out what is over, so this one is from the server.
            case OldEventsList.Past: return OldGame.Call(OldGame.Static(Service, "get_IIFCFJOCLHC")!, "KICMJAJDBPA", OldGame.Static("Il2CppSystem.Threading.CancellationToken", "get_None"));
            case OldEventsList.Room: return OldGame.Static(Service, "ACNDOCAIHFG", long.Parse(ask.About));
            case OldEventsList.Club: return OldGame.Static(Service, "PHNEDJAPIKI", long.Parse(ask.About));
            case OldEventsList.MyClubs:
                var ids = Activator.CreateInstance(OldGame.ListOf(typeof(long)))!;
                foreach (var club in clubs) OldGame.Call(ids, "Add", long.Parse(club.Id));
                return OldGame.Static(Service, "IEGLMOOPLED", Game.As(ids, OldGame.ListOf(typeof(long), "IReadOnlyCollection")));
            default: return OldGame.Static(Service, "MCNHGNLEFPM", Query(ask), ask.List == OldEventsList.Popular ? ByAttendance : ByStart, None(OldGame.Type("BJBLPLKMLBE")));
        }
    }

    private List<Known>? Read(OldAnswer answer, OldEventsList list)
    {
        var events = new List<Known>();
        if (list == OldEventsList.Past)
        {
            const int notGoing = 2, invited = 3;
            if (answer.As(OldGame.Type("PCELKKHNPHJ")) is not { } mine) return null;
            foreach (var it in OldGame.Items(OldGame.Call(mine, "LDFOBPIOBGP")!)) events.Add(Describe(it, false));
            foreach (var it in OldGame.Items(OldGame.Call(mine, "KEOJNCPLAOC")!))
                if (Whole(OldGame.Call(OldGame.Call(it, "OFGINJOKFDG")!, "LIGOFFHEJJO")) is not (notGoing or invited)) events.Add(Describe(OldGame.Call(it, "BLNIOHINIBP")!, false));
            return events.DistinctBy(e => e.Event.Id).ToList();
        }
        if (answer.As(ListOf(list == OldEventsList.Live ? "CLDDIKOJMAM" : "HPIOAGDJHDH")) is not { } all) return null;
        foreach (var it in OldGame.Items(all))
        {
            if (list == OldEventsList.Live) _inside[WholeIn(it, "GKPJOHLCEIB")] = (int)WholeIn(it, "FIHGECMFLGA");
            events.Add(Describe(it, false));
        }
        return events;
    }

    private static bool Fits(OldEventsAsk ask, OldEvent it, DateTime clock)
    {
        var named = ask.About.Length == 0 || it.Name.Contains(ask.About, StringComparison.OrdinalIgnoreCase);
        var soon = ask.FarAhead || it.Start < clock.AddDays(FarAheadDays);
        return ask.List switch
        {
            OldEventsList.Past => it.End <= clock && named,
            OldEventsList.Mine => it.End > clock && named,
            OldEventsList.Created => it.End > clock && named && it.IsMine,
            OldEventsList.Upcoming => it.Start > clock && soon,
            OldEventsList.Search => it.End > clock && soon,
            _ => it.End > clock,
        };
    }

    // ── One event ──

    private static OldEventsSpeakers Speakers(long permission) => permission == Everyone ? OldEventsSpeakers.Everyone : permission == 0 ? OldEventsSpeakers.Fewest : OldEventsSpeakers.RoomHosts;
    private static int Permission(OldEventsSpeakers who) => who switch { OldEventsSpeakers.Everyone => Everyone, OldEventsSpeakers.RoomHosts => Hosts, _ => 0 };

    // The game has private first, then public, then unlisted.
    private static OldEventsAccess Access(long access) => access switch { 1 => OldEventsAccess.Public, 2 => OldEventsAccess.Unlisted, _ => OldEventsAccess.Private };
    private static int Access(OldEventsAccess access) => access switch { OldEventsAccess.Public => 1, OldEventsAccess.Unlisted => 2, _ => 0 };

    /// <param name="full">It's the kind that comes with its tags.</param>
    private static Known Describe(object it, bool full)
    {
        var over = Yes(it, "EBHONJPCDDJ");
        var mine = Yes(it, "OHMMJLAABFE");
        var access = Access(WholeIn(it, "DPBLLFOLCEA"));
        var many = Yes(it, "EOKKHAGDMFN");
        return new(it, new OldEvent
        {
            Id = $"{WholeIn(it, "GKPJOHLCEIB")}", Name = Words(it, "PBPGPHMFGHP"), Description = Words(it, "MNALFFFBMOP"), Picture = Image(it, "LBODOGDPCIG"),
            Tags = full ? Tags(it) : Array.Empty<string>(),
            Start = OldGame.Time(OldGame.Call(it, "CNBPCNBBLLM")) ?? default, End = OldGame.Time(OldGame.Call(it, "LAHGHMKCMDM")) ?? default,
            Access = access, Going = (int)WholeIn(it, "BDFAIDBFFGD"), IsMine = mine,
            MayInvite = !over && (mine || access != OldEventsAccess.Private), MayEdit = mine && !over, HasInstances = many || mine,
            Overflow = many, RoomChat = Yes(it, "APBNNFGNCBL"), Speak = Speakers(WholeIn(it, "NOJELPJPLCE")), AskToSpeak = Speakers(WholeIn(it, "LKOHCOEJBLF")),
        }, WholeIn(it, "JDMFAGDAABC"), MaybeIn(it, "HBLMFIADMCD"), MaybeIn(it, "BLBABPJPBCG"), WholeIn(it, "DBPMOJHBJJO"), MaybeIn(it, "LCNKELOHPAC"));
    }

    /// <summary>Those that were put there by hand; the game adds others by itself.</summary>
    private static IReadOnlyList<string> Tags(object it) => Or("tags", Array.Empty<string>(), () =>
        OldGame.Items(OldGame.Call(it, "NIHIAHMKEIB")).Where(t => WholeIn(t, "LIGOFFHEJJO") is 0 or 2).Select(t => Words(t, "OJNGCHKEBFK").TrimStart('#')).Where(t => t.Length > 0).ToArray());

    private Known? One(string id) => long.TryParse(id, out var number)
        ? Load("event:" + id, "one event", OneSeconds, "This event couldn't be loaded. It may have been deleted.", () => OldGame.Static(Service, "NJOLHJIEIBD", number),
            answer => answer.As(OldGame.Type("MDCBEPJCJPO")) is { } it ? Describe(it, true) : null)
        : null;

    public OldEvent? Event(string id)
    {
        if (One(id) is not { } known) return null;
        var it = Dressed(known);
        var guests = GuestsOf(id);
        var subroom = known.SubroomId == 0 ? null : Subrooms($"{known.RoomId}")?.FirstOrDefault(s => s.Id == $"{known.SubroomId}");
        return it with
        {
            Subroom = subroom?.Name ?? "", Capacity = subroom?.Capacity ?? it.Capacity,
            Club = known.ClubId == 0 ? null : Club($"{known.ClubId}") ?? new($"{known.ClubId}", "…"),
            Interested = guests?.Count(g => g.Answer == OldEventsAnswer.Interested) ?? 0,
            Friends = guests is null ? it.Friends : guests.Where(g => g.Answer == OldEventsAnswer.Going && FriendIds().Contains(g.Player)).Select(g => OldPlayers.Find(g.Player)?.Name ?? "").Where(n => n.Length > 0).ToList(),
        };
    }

    /// <summary>With what the event only has a number for, and what changes
    /// by itself.</summary>
    private OldEvent Dressed(Known known)
    {
        var it = known.Event;
        var here = Here();
        var isHere = here.Event != 0 && $"{here.Event}" == it.Id;
        var hall = HallOf(known.RoomId);
        var organizer = OldPlayers.Find(known.Organizer);
        // On now, or up to an hour early for who made it.
        var joinable = !isHere && Or("whether one can go", false, () => Yes(known.It, "CDJMGHEILFE"));
        return it with
        {
            // Without a picture of its own it looks like its room.
            Picture = it.Picture ?? hall?.Picture,
            Room = hall is null ? new($"{known.RoomId}", "", null, "") : AsShown(hall),
            Organizer = new($"{known.Organizer}", organizer?.Name ?? "", organizer?.Picture),
            Inside = _inside.TryGetValue(long.Parse(it.Id), out var inside) ? inside : null, Capacity = hall?.Capacity is > 0 and var most ? most : null,
            Answer = it.IsMine ? OldEventsAnswer.None : AnswerOf(long.Parse(it.Id)),
            IsHere = isHere, MayGo = joinable,
            MayGoPrivately = joinable && it.Overflow && it.Access == OldEventsAccess.Public && (known.Broadcasting == 0 || known.Broadcasting != here.Instance),
        };
    }

    private OldEventsAnswer AnswerOf(long id)
    {
        if (!_answers.TryGetValue(id, out var mine)) _answers[id] = mine = new();
        var now = Now;
        if (mine.Answer is { } answer)
        {
            if (!answer.Done && now < mine.Until) return mine.Value;
            mine.Value = Or("my answer", mine.Value, () => Choice(answer, mine.Promise!) switch
            {
                0 => OldEventsAnswer.Going, 1 => OldEventsAnswer.Interested, 2 => OldEventsAnswer.No, 3 => OldEventsAnswer.Invited, _ => OldEventsAnswer.None,
            });
            (mine.Answer, mine.Promise, mine.Until) = (null, null, now + AnswerSeconds);
        }
        else if (now >= mine.Until)
        {
            mine.Until = now + Patience;
            mine.Promise = Or("asking for my answer", null, () => OldGame.Static(Service, "PGLODAIEJJD", id));
            mine.Answer = mine.Promise is { } promise ? new OldAnswer(promise) : null;
        }
        return mine.Value;
    }

    // ── Guests ──

    private List<Guest>? GuestsOf(string id) => Load("guests:" + id, "guests", OneSeconds, "The guests couldn't be loaded. Check your connection and try again.",
        () => OldGame.Static(Service, "GJEAPBEANCA", long.Parse(id)),
        answer => answer.As(ListOf("JPIKCIGABBI")) is { } all ? OldGame.Items(all).Select(r => new Guest(WholeIn(r, "JIMFICDIGGM"), WholeIn(r, "LIGOFFHEJJO") switch
        {
            0 => OldEventsAnswer.Going, 1 => OldEventsAnswer.Interested, 2 => OldEventsAnswer.No, _ => OldEventsAnswer.Invited, // asked, but didn't say
        })).ToList() : null);

    public IReadOnlyList<OldEventsGuest>? Guests(string id) => GuestsOf(id)?.Select(g =>
    {
        var player = OldPlayers.Find(g.Player);
        return new OldEventsGuest($"{g.Player}", player?.Name ?? "", player?.Picture, g.Answer, FriendIds().Contains(g.Player));
    }).ToList();

    private HashSet<long> FriendIds() => _friends.Get(Now, () => Or("friends", new HashSet<long>(), () =>
        OldGame.Items(OldGame.Static("EEGNOHOELBG", "EGHCPGHABGH")).Where(r => WholeIn(r, "LIGOFFHEJJO") == FriendsWith).Select(r => WholeIn(r, "JONBLJJNHFB")).ToHashSet()))!;

    // ── Instances ──

    public IReadOnlyList<OldEventsInstance>? Instances(string id)
    {
        if (One(id) is not { } known) return null;
        if (Load("instances:" + id, "instances", InstanceSeconds, "The instances couldn't be loaded. Check your connection and try again.",
            () => OldGame.Static(Matchmaking, "KIGKEGNCHOE", long.Parse(id)), answer => answer.As(ListOf("PNDCMIMEJLD")) is { } list ? OldGame.Items(list).Select(Read).ToList() : null) is not { } all) return null;
        var (room, subrooms, here) = (HallOf(known.RoomId), Subrooms($"{known.RoomId}"), Here().Instance);
        return new Shown<OldEventsInstance>(all.Count, i =>
        {
            var one = all[i];
            var subroom = subrooms?.FirstOrDefault(s => s.Id == $"{one.Subroom}");
            var most = subroom?.Capacity ?? room?.Capacity ?? 0;
            // The server knows better whether it's full than a number that may be old.
            most = one.Full ? one.Players : Math.Max(most, one.Players + 1);
            return new($"{one.Id}", (room?.Name ?? "") + (subroom is null ? "" : "." + subroom.Name), one.Players, most, Clock - (one.Opened ?? Clock), one.Private, one.Id == here);
        });

        static Copy Read(object it) => new(WholeIn(it, "BENNFKJBEPG"), WholeIn(it, "JDMFAGDAABC"), WholeIn(it, "HBLMFIADMCD"),
            (int)Math.Max(WholeIn(it, "FIHGECMFLGA"), OldGame.Call(it, "BMMKIGFPCNP") is { } players ? WholeIn(players, "get_Count") : 0), Yes(it, "MFCPFMOGNBA"), Yes(it, "KBPKPGMAOMD"), OldGame.Time(OldGame.Call(it, "KNFOANAFIFN")));
    }

    // ── Rooms and clubs ──

    private static OldEventsRoom AsShown(Hall hall) => new($"{hall.Id}", hall.Name, hall.Picture, OldPlayers.Find(hall.Creator) is { } maker ? "@" + maker.Username : "");
    private static Hall Read(object room) => new(WholeIn(room, "JDMFAGDAABC"), Words(room, "PBPGPHMFGHP"), Image(room, "LBODOGDPCIG"), WholeIn(room, "DPJMMBLGKGF"), (int)WholeIn(room, "PMACNGODDHI"));

    private Hall? HallOf(long id) => id <= 0 ? null : Load($"room:{id}", "one room", LongSeconds, "This room couldn't be loaded.",
        () => OldGame.Static(RoomService, "GCDEEOBDKHA", id), answer => answer.As(OldGame.Type("NEMINAEBALC")) is { } room ? Read(room) : null);

    public OldEventsRoom? Room(string id) => long.TryParse(id, out var number) && HallOf(number) is { } hall ? AsShown(hall) : null;

    /// <summary>My own for my name, private ones too; otherwise a search.</summary>
    public IReadOnlyList<OldEventsRoom>? Rooms(string words)
    {
        if (!_found.TryGetValue(words, out var found)) _found[words] = found = new();
        var now = Now;
        var mine = words == MyName;
        if (found.Answer is { } answer)
        {
            if (answer.Done || now - found.Since > Patience)
            {
                found.Answer = null;
                if (answer.Done && Or("rooms", null, () => answer.As(ListOf("NEMINAEBALC", "IReadOnlyList")) is { } list ? OldGame.Items(list).Select(Read).ToList() : null) is { } came)
                {
                    var known = (found.Rooms ??= new()).Select(r => r.Id).ToHashSet();
                    found.Rooms.AddRange(came.Where(r => known.Add(r.Id)));
                    found.More = !mine && came.Count >= RoomsAtOnce;
                    Tell(mine ? "my rooms" : "rooms", $"{came.Count}", now - found.Since);
                }
                else (found.More, found.Problem) = (false, "The rooms couldn't be loaded. Check your connection and try again.");
            }
        }
        else if (found.Wanted)
        {
            (found.Wanted, found.Since) = (false, now);
            found.Answer = Or("asking for rooms", null, () => new OldAnswer((mine ? OldGame.Static(RoomService, "OMFEPJHBKBC") : OldGame.Static(RoomService, "MOBJJDBNBMF", words, found.Rooms?.Count ?? 0, RoomsAtOnce))!));
            if (found.Answer is null) found.Problem = Trouble;
        }
        return found.Rooms is { } rooms ? new Shown<OldEventsRoom>(rooms.Count, i => AsShown(rooms[i])) : null;
    }

    public bool HasMoreRooms(string words) => _found.TryGetValue(words, out var found) && found.More;

    public void MoreRooms(string words)
    {
        if (_found.TryGetValue(words, out var found) && found.More && found.Answer is null) found.Wanted = true;
    }

    public IReadOnlyList<OldEventsSubroom>? Subrooms(string room) => Load("room details:" + room, "subrooms", LongSeconds, "The subrooms couldn't be loaded. Check your connection and try again.",
        () => OldGame.Static(RoomService, "LODINMOIMEC", long.Parse(room), false),
        answer => answer.As(OldGame.Type("FGCPNAACHIK")) is { } details
            ? OldGame.Items(OldGame.Call(details, "LPNBJIBJJKF")).Select(s => new OldEventsSubroom($"{WholeIn(s, "HBLMFIADMCD")}", Words(s, "PBPGPHMFGHP"), (int)WholeIn(s, "PMACNGODDHI"))).ToList() : null);

    private static OldEventsClub ClubIn(object club) => new($"{WholeIn(club, "BLBABPJPBCG")}", Words(club, "PBPGPHMFGHP"));

    /// <summary>The clubs I'm in.</summary>
    private List<OldEventsClub>? MyClubs() => Load("clubs", "my clubs", LongSeconds, "Your clubs couldn't be loaded. Check your connection and try again.",
        () => OldGame.Static(ClubService, "CKPGDOGLMOC"), answer => answer.As(ListOf("FOIJDINBPFG")) is { } all ? OldGame.Items(all).Select(ClubIn).ToList() : null);

    /// <summary>What a member may do is only in each club's details.</summary>
    public IReadOnlyList<OldEventsClub>? Clubs()
    {
        if (MyClubs() is not { } mine) return null;
        var (may, waiting) = (new List<OldEventsClub>(), 0);
        foreach (var club in mine)
        {
            var key = "club rights:" + club.Id;
            var right = Load(key, "a club's rights", LongSeconds, Trouble, () => OldGame.Static(ClubService, "LJAEPKNEGBN", long.Parse(club.Id), true),
                answer => answer.As(OldGame.Type("LCLFBBPEMIH")) is { } details ? OldGame.Call(details, "KAEMKOBAPOH") is { } rights && Yes(rights, "GGMBHAMCDDP") ? "may" : "" : null);
            if (right == "may") may.Add(club);
            else if (right is null && _held[key].Problem is null && ++waiting >= AtOnce) break;
        }
        return waiting > 0 ? null : may;
    }

    public OldEventsClub? Club(string id) => long.TryParse(id, out var number) ? Load("club:" + id, "one club", LongSeconds, "This club couldn't be loaded.",
        () => OldGame.Static(ClubService, "IBHIAIFDBLJ", number, true), answer => answer.As(OldGame.Type("FOIJDINBPFG")) is { } club ? ClubIn(club) : null) : null;

    // ── Tags ──

    private IReadOnlyList<string>? TagList(string key, string method)
    {
        var tags = Load(key, key, LongSeconds, Trouble, () => OldGame.Static(Service, method),
            answer => answer.As(OldGame.ListOf(typeof(string))) is { } all ? OldGame.Items(all).Select(t => (t as string ?? $"{t}").TrimStart('#')).Where(t => t.Length > 0).ToList() : null);
        // Without them the page still works; it only has nothing to pick.
        return tags ?? (_held[key].Problem is null ? null : new());
    }

    public IReadOnlyList<string>? Filters() => TagList("filters", "BIKFODODNPD");

    /// <summary>A new event needs one of these, so there have to be some.</summary>
    public IReadOnlyList<string>? PopularTags()
    {
        var tags = TagList("popular tags", "IHOLJJJKKON");
        return tags is { Count: 0 } ? Filters() : tags;
    }

    // ── Doing something ──

    private static void Attempt(Action<string?> done, Action act)
    {
        try { act(); }
        catch (Exception ex)
        {
            while (ex is System.Reflection.TargetInvocationException { InnerException: { } inner }) ex = inner;
            // The message may have names in it.
            Mod.Log.Warning($"[menus] events: {ex.GetType().Name} at {ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("DorkNet"))?.Trim()}");
            done(Trouble);
        }
    }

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

    /// <summary>For what is done to an event the game has to be given.</summary>
    private void With(string id, Action<string?> done, Action<Known> act) => Attempt(done, () =>
    {
        if (One(id) is { } known) act(known);
        else done("The event isn't loaded yet. Try again in a moment.");
    });

    public void GoTo(string id, bool privately, Action<string?> done) => Listed(id, done, it =>
    {
        var went = OldGame.Call(GameService("DIELEEMOKKP"), "RunGoToPlayerEvent", it, FromEventPage, privately ? NewPrivate : Matchmade) is true;
        done(went ? null : "You can't go to this event right now.");
    });

    /// <summary>As With, also for an event that is only known from a list.</summary>
    private void Listed(string id, Action<string?> done, Action<object> act) => Attempt(done, () =>
    {
        var listed = _held.Values.Select(h => h.Value as List<Known>).Where(l => l is not null).SelectMany(l => l!).FirstOrDefault(k => k.Event.Id == id);
        var opened = _held.TryGetValue("event:" + id, out var held) ? held.Value as Known : null;
        if ((opened ?? listed) is { } known) act(known.It);
        else done("The event isn't loaded yet. Try again in a moment.");
    });

    public void Join(string id, string instance, Action<string?> done) => Attempt(done, () =>
    {
        var promise = OldGame.Static(Matchmaking, "ANOAAIHGHMG", long.Parse(instance), null, false)!;
        OldWaiting.Then(_ui, new OldAnswer(promise), answer => Attempt(done, () =>
        {
            Old("instances:" + id);
            done(answer is null or { Failed: true } ? Trouble : Joined(Choice(answer, promise)));
        }));
    });

    private static string? Joined(int result) => result switch
    {
        Success or AlreadyInBest or AlreadyThere => null,
        1 or 20 => "This instance is closed.",
        3 or 36 => "This instance is full.",
        4 => "The event hasn't started yet.",
        5 => "The event is over.",
        7 or 55 => "You are banned from this room.",
        11 or 83 => "Junior accounts can't go to this room.",
        16 => "This room needs another version of the game.",
        22 or 23 or 25 => "This room isn't open to everyone.",
        26 or 35 or 76 => "This instance is private.",
        30 or 31 or 32 => "This room doesn't work with what you're playing on.",
        _ => "You can't go to this instance right now.",
    };

    /// <summary>The game only knows this one way, and only the instance one
    /// is in may be closed off.</summary>
    public void MakePrivate(string id, string instance, Action<string?> done) => Attempt(done, () =>
        OldWaiting.Then(_ui, new OldAnswer(OldGame.Static(Matchmaking, "NKJBFMCPKLF", long.Parse(instance))!), answer =>
        {
            Old("instances:" + id);
            done(answer is { Failed: false } ? null : "This instance couldn't be made private.");
        }));

    public void Reply(string id, OldEventsAnswer answer, Action<string?> done) => Attempt(done, () =>
    {
        var number = long.Parse(id);
        int As(OldEventsAnswer of) => of switch { OldEventsAnswer.Going => 0, OldEventsAnswer.Interested => 1, _ => 2 };
        var promise = (answer == OldEventsAnswer.None ? OldGame.Static(Service, "MLKMGDGFBEL", number, As(AnswerOf(number))) : OldGame.Static(Service, "KJHEGEAJCKI", number, As(answer)))!;
        OldWaiting.Then(_ui, new OldAnswer(promise), came => Attempt(done, () =>
        {
            var result = came is null or { Failed: true } ? -1 : Choice(came, promise);
            if (result is Success or Unchanged)
            {
                if (_answers.TryGetValue(number, out var mine)) (mine.Answer, mine.Promise, mine.Value, mine.Until) = (null, null, answer, Now + AnswerSeconds);
                Old("guests:" + id);
                Old("event:" + id);
                Old("list|Mine||");
            }
            done(Says(result));
        }));
    });

    public void Share(string id, Action<string?> done) => Listed(id, done, it =>
        OldWaiting.Then(_ui, new OldAnswer(OldGame.Call(OldGame.Static("RecRoom.Sharing.LinkManager", "get_Instance")!, "CreateAndShare", ShareEvent, false, it)!),
            answer => done(answer is { Failed: false } ? null : "The link couldn't be made. Try again in a moment.")));

    /// <summary>The old event page still has the dialog, and brings it on
    /// itself; the page stays where it is.</summary>
    public void Invite(string id, Action<string?> done) => With(id, done, known =>
    {
        if (_ui.AnyWatch() is not { } watch) { done(Trouble); return; }
        var page = OldMenusInGame.Flow(watch, "AGUI.StackedUI.EventDetailsScreen");
        OldGame.Set(page, "LHBGLKMIAPN", known.It);
        OldGame.Call(page, "ShowInviteDialog", true);
        Old("guests:" + id);
        done(null);
    });

    /// <summary>Our page to report things, or the dialog the old watch has.</summary>
    public void Report(string id, Action<string?> done) => With(id, done, known =>
    {
        if (OldMenusInGame.Has("report")) OldMenus.Open("report", "event:" + id);
        else if (_ui.AnyWatch() is { } watch) OldGame.Call(watch, "ShowEventReportDialog", known.It);
        done(null);
    });

    // ── The picture ──

    public string? DraftPicture { get; set; }

    /// <summary>The game closes the watch, lets the player take one photo and
    /// opens the watch again where it was.</summary>
    public void ChangePicture(string id, Action<string?> done)
    {
        if (id.Length == 0) Photo(done, name =>
        {
            DraftPicture = name;
            done(null);
        });
        else With(id, done, known => Photo(done, name => Change(id, done, it => OldGame.Static(Service, "BGGIMPANMEN", it, name))));
    }

    private void Photo(Action<string?> done, Action<string> taken) => Attempt(done, () =>
    {
        var texture = Activator.CreateInstance(OldGame.Type("RecRoom.Utils.Image.ManagedTexture"), "Player Event Image", false)!;
        var promise = OldGame.Static("JFMLIOGHDCC", "EMGEGFCPMDM", texture, "Player Event Image", "Take an event photo!", None(OldGame.Type("KLJOGJHBONK+GCEMFHEDHPB")))!;
        Then(new OldAnswer(promise), PhotoSeconds, answer => Attempt(done, () =>
        {
            Or("letting go of the photo", 0, () => { OldGame.Call(texture, "Dispose"); return 0; });
            var name = answer is { Failed: false } && OldGame.Field(promise, "KGFIMLECODA") is var text && text != IntPtr.Zero ? IL2CPP.Il2CppStringToManaged(text) : null;
            if (string.IsNullOrEmpty(name)) done("No photo was taken, so the picture is as it was.");
            else taken(name);
        }));
    });

    // ── Making and changing ──

    public void Create(OldEventsDraft draft, Action<string?, string> done)
    {
        void Fail(string? problem) => done(problem ?? Trouble, "");
        Attempt(Fail, () => OldWaiting.Then(_ui, new OldAnswer(OldGame.Static(Service, "KKMMBCDGFFN",
            long.Parse(draft.Room!.Id), Maybe(draft.Subroom is { } subroom ? long.Parse(subroom.Id) : 0), Maybe(draft.Club is { } club ? long.Parse(club.Id) : 0),
            draft.Name, draft.Description, Texts(draft.Tags), DraftPicture, Time(draft.Start), Time(draft.End), Access(draft.Access),
            draft.Overflow, draft.Overflow && draft.RoomChat, draft.Overflow ? Permission(draft.Speak) : 0, draft.Overflow ? Permission(draft.AskToSpeak) : 0)!), answer => Attempt(Fail, () =>
        {
            // Without all its tags it is made all the same; Setup can add them.
            var problem = Settled(answer, out var made);
            if (made is null) { Fail(problem); return; }
            DraftPicture = null;
            OldLists();
            Mod.Log.Msg("[menus] events: made one");
            done(null, made.Event.Id);
        })));
    }

    /// <summary>What came of making or changing an event: the problem, or null.</summary>
    private string? Settled(OldAnswer? answer, out Known? now)
    {
        now = null;
        if (answer?.As(OldGame.Type("PHHAKLPGNGC")) is not { } response) return Trouble;
        var result = (int)WholeIn(response, "OPFOEKEJILM");
        if (OldGame.Call(response, "BLNIOHINIBP") is { } it && WholeIn(it, "GKPJOHLCEIB") > 0)
        {
            now = Describe(it, true);
            _held["event:" + now.Event.Id] = new() { Value = now, Until = Now + OneSeconds };
            if (result == TagsFailed) Mod.Log.Msg("[menus] events: the tags weren't all taken");
        }
        if (result == Success) return null;
        return result == TagsFailed && OldGame.Call(response, "HNBLIEGKFCN") is { } tags ? AboutTags((int)WholeIn(tags, "OPFOEKEJILM")) : Says(result);
    }

    private void OldLists()
    {
        foreach (var key in _held.Keys.Where(k => k.StartsWith("list|", StringComparison.Ordinal)).ToList()) Old(key);
    }

    private void Change(string id, Action<string?> done, Func<object, object?> ask) => With(id, done, known =>
        OldWaiting.Then(_ui, new OldAnswer(ask(known.It)!), answer => Attempt(done, () =>
        {
            var problem = Settled(answer, out _);
            Old("event:" + id);
            OldLists();
            done(problem);
        })));

    public void SetName(string id, string name, Action<string?> done) => Change(id, done, it => OldGame.Static(Service, "HLBGGPDEKHH", it, name));
    public void SetDescription(string id, string text, Action<string?> done) => Change(id, done, it => OldGame.Static(Service, "KOIOIEPLDHN", it, text));
    public void SetTags(string id, IReadOnlyList<string> tags, Action<string?> done) => Change(id, done, it => OldGame.Static(Service, "JHLMDMGELFD", it, Texts(tags)));
    public void SetTimes(string id, DateTime start, DateTime end, Action<string?> done) => Change(id, done, it => OldGame.Static(Service, "PJMOJKFGOEH", it, Time(start), Time(end)));
    public void SetPlace(string id, OldEventsRoom room, OldEventsSubroom? subroom, Action<string?> done) =>
        Change(id, done, it => OldGame.Static(Service, "FPPNHCMPAKK", it, long.Parse(room.Id), Maybe(subroom is null ? 0 : long.Parse(subroom.Id))));
    public void SetAccess(string id, OldEventsAccess access, Action<string?> done) => Change(id, done, it => OldGame.Static(Service, "DOMOEPOMFMK", it, Access(access)));
    public void SetClub(string id, OldEventsClub? club, Action<string?> done) => Change(id, done, it => OldGame.Static(Service, "JLHJHGANFDM", it, Maybe(club is null ? 0 : long.Parse(club.Id))));

    // These four are one request, so the other three go along as they are.
    public void SetOverflow(string id, bool on, Action<string?> done) => SetInstances(id, done, it => it with { Overflow = on });
    public void SetRoomChat(string id, bool on, Action<string?> done) => SetInstances(id, done, it => it with { RoomChat = on });
    public void SetSpeak(string id, OldEventsSpeakers who, Action<string?> done) => SetInstances(id, done, it => it with { Speak = who });
    public void SetAskToSpeak(string id, OldEventsSpeakers who, Action<string?> done) => SetInstances(id, done, it => it with { AskToSpeak = who });

    private void SetInstances(string id, Action<string?> done, Func<OldEvent, OldEvent> with) => Change(id, done, it =>
    {
        var to = with(Describe(it, false).Event);
        return OldGame.Static(Service, "IEGDKKAKHBD", it, to.Overflow, to.Overflow && to.RoomChat, to.Overflow ? Permission(to.Speak) : 0, to.Overflow ? Permission(to.AskToSpeak) : 0);
    });

    public void Delete(string id, Action<string?> done) => With(id, done, known =>
        OldWaiting.Then(_ui, new OldAnswer(OldGame.Static(Service, "GJMCEDALKJO", known.It)!), answer => Attempt(done, () =>
        {
            var problem = answer?.As(OldGame.Type("PHHAKLPGNGC")) is { } response ? Says((int)WholeIn(response, "OPFOEKEJILM")) : Trouble;
            if (problem is null)
            {
                _held.Remove("event:" + id);
                OldLists();
            }
            done(problem);
        })));

    // ── Why something didn't work ──

    private static string? Says(int result) => result switch
    {
        Success or Unchanged => null,
        1 or 30 => "This event was closed by a moderator.",
        2 or 9 => "This event doesn't exist any more.",
        4 => "This room doesn't exist any more.",
        6 => "This event is private.",
        8 => "You don't own this room.",
        11 => "The date or time isn't possible. Please choose another one.",
        12 => "The event is too long. It can last up to 24 hours.",
        13 => "The event is too short.",
        14 => "This name isn't allowed. Please choose another one.",
        15 => "This description isn't allowed. Please change it.",
        18 => "You already have the maximum number of open events.",
        19 => "You are not the organizer of this event.",
        20 => "Junior accounts can't create events here.",
        21 => "This club doesn't let you hold events for it.",
        22 => "The picture is gone. Please take another one.",
        23 => "This subroom doesn't exist any more.",
        24 => "You don't own this subroom.",
        TagsFailed => "The tags couldn't be changed.",
        26 => "The room has to have space for at least 2 players.",
        27 => "Broadcasting needs overflow instances.",
        28 => "Your account can't use overflow instances.",
        29 => "You can't create events at the moment.",
        31 => "This event is being looked at by a moderator.",
        _ => Trouble,
    };

    private static string? AboutTags(int result) => result switch
    {
        Success or 8 => null,
        1 => "These are too many tags.",
        2 or 10 => "One of these tags can't be used by everyone.",
        3 => "One of these tags isn't possible.",
        4 => "One of these tags isn't allowed.",
        5 => "One of these tags is too long.",
        7 or 9 => "One of these tags is there twice.",
        _ => "The tags couldn't be changed.",
    };
}
