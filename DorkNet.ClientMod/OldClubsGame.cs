// The clubs menu's data, from the game. Clubs, members and announcements come
// through the game's own club requests (IKMMOCKDKAF), which keep what it needs
// to know elsewhere, such as what is unread. Lists of players come from its
// account model.
//
// This half reads; OldClubsGameDoings.cs does.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using HarmonyLib;

namespace DorkNet.ClientMod;

internal sealed partial class OldClubsGame : IOldClubsData
{
    private const string Clubs = "IKMMOCKDKAF", EventService = "EMMAMFINMMJ", RoomService = "IBEOONPEELF", InventionService = "OEGFNFEAAGO", PhotoService = "KLJOGJHBONK";
    private const string Club_ = "FOIJDINBPFG", Details_ = "LCLFBBPEMIH", Mate_ = "CADEIMCFIIG", Event_ = "HPIOAGDJHDH", Room_ = "NEMINAEBALC", Invention_ = "IFJONDCAKKM", Rank_ = "MJOOBDNCHBO", Order_ = "GNLOJEONFIG";
    private const string Trouble = "That didn't work. Try again in a moment.";
    private const string Wait = "…", DefaultPicture = "DefaultClub";
    private const int AtOnce = 8, PerPart = 50, MostClubs = 5, MostHeld = 400;
    /// <summary>After this long away, what is there loads anew.</summary>
    private const float Fresh = 60, RankPatience = 6;

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly Dictionary<string, OldClubsHeld> _held = new();
    private readonly Dictionary<OldClubsFrom, OldReading<List<OldPlayer>>> _around = new();
    private readonly Dictionary<long, (float Until, int Version, OldClub Club)> _pages = new();
    private readonly Dictionary<long, (float Until, bool Yes)> _unread = new();
    /// <summary>Lists of players that can't be read; asking on would only fail again.</summary>
    private readonly HashSet<OldClubsFrom> _broken = new();
    private bool _away, _mineShown;

    private OldClubsGame(OldWatchUi ui) => (_ui, _models) = (ui, new(ui, _ => { }));

    public static void Register()
    {
        OldMenusInGame.Add("clubs", ui => new OldClubsMenu(new OldClubsGame(ui)));
        try
        {
            var told = AccessTools.Method(OldGame.Type(Clubs), "KIBFBNHMJAF") ?? throw new MissingMethodException(Clubs, "KIBFBNHMJAF");
            Mod.Instance!.HarmonyInstance.Patch(told, prefix: new HarmonyMethod(AccessTools.Method(typeof(OldClubsGame), nameof(MembershipChanged))));
        }
        catch (Exception ex) { Log("hearing of membership changes", ex); }
    }

    /// <summary>Clubs in which I'm something else now: someone let me in,
    /// removed me or gave me another role.</summary>
    private static readonly ConcurrentQueue<long> Changed = new();
    private static void MembershipChanged(long __0) => Changed.Enqueue(__0);

    /// <summary>The game keeps the server's answers about clubs for up to an
    /// hour, so asking again would only give the same ones.</summary>
    internal static void Forget()
    {
        const int clubs = 13;
        Attempt("forgetting old answers", () => OldGame.Static("LBIIOPNIDAC", "JGHPNBOKGAO", clubs));
    }

    private float Now => Plex.Now(_ui);
    private static long Me => OldPlayers.Me;

    public void Close()
    {
        _models.Drop();
        _around.Clear();
        _broken.Clear();
        _away = true;
    }

    // ── What is kept ──

    /// <summary>A club as the game has it.</summary>
    private sealed record Facts(object It, OldClub Club, long Creator, long? Room, bool Juniors);
    private sealed record Mate(long Id, OldClubsRank Rank, DateTime? Since);
    private sealed record Happening(object It, long Id, string Name, string? Picture, long Maker, long Room, long Club, DateTime Start, DateTime End);
    private sealed record Post(OldClubsNews News, DateTime Date);
    private sealed record Flag(bool On);

    /// <summary>A list by its name, asked for the first time it's looked at.
    /// What belongs to a club starts with the club's id.</summary>
    /// <param name="turn">It waits until few others are on their way.</param>
    private OldClubsHeld<T> Keep<T>(string key, string kind, Func<string?, object> ask, Func<OldAnswer, (List<T>, string?)> read, bool turn = false) where T : class
    {
        var now = Now;
        while (Changed.TryDequeue(out var club)) RenewClub(club);
        if (_away)
        {
            _away = false;
            foreach (var old in _held.Values.Where(h => now - h.Came > Fresh)) old.Again();
        }
        if (_held.GetValueOrDefault(key) is not OldClubsHeld<T> held)
        {
            if (_held.Count >= MostHeld)
                foreach (var gone in _held.Where(h => now - h.Value.Seen > 30 && !h.Value.Asking).Select(h => h.Key).ToList()) _held.Remove(gone);
            _held[key] = held = new(ask, read) { Kind = kind, MayBeNone = turn };
        }
        held.Seen = now;
        held.Look(now, turn ? HasTurn : () => true);
        return held;
    }

    private bool HasTurn()
    {
        var now = Now;
        var on = 0;
        foreach (var held in _held.Values)
        {
            if (!held.Asking || !held.MayBeNone) continue;
            if (now - held.Seen > 1) held.Look(now, () => false); // nobody else looks at it any more
            if (held.Asking) on++;
        }
        return on < AtOnce;
    }

    private OldClubsHeld<T> KeepOne<T>(string key, string kind, Func<object> ask, string type, Func<object, T> read) where T : class =>
        Keep<T>(key, kind, _ => ask(), answer => (answer.As(OldGame.Type(type)) is { } it ? new List<T> { read(it) } : new(), null), true);

    private OldClubsHeld<T> KeepAll<T>(string key, string kind, Func<object> ask, string type, Func<object, T> read, string list = "List") where T : class =>
        Keep<T>(key, kind, _ => ask(), answer => (All(answer, type, list).Select(read).ToList(), null));

    private static IEnumerable<object> All(OldAnswer answer, string type, string list = "List") => OldGame.Items(answer.As(OldGame.ListOf(OldGame.Type(type), list)));

    /// <summary>Loads anew what this may have changed. A list one has gone
    /// far down in stays as long as it is.</summary>
    private void Renew(string start)
    {
        foreach (var (key, held) in _held)
            if (key.StartsWith(start, StringComparison.Ordinal) && !held.LongList) held.Again();
    }

    private void RenewClub(long id)
    {
        foreach (var start in new[] { $"{id} ", "mine", "created", "home", "upcoming" }) Renew(start);
        _unread.Remove(id);
    }

    private static OldClubsList<T>? Show<R, T>(OldClubsHeld<R> held, string order, Func<IEnumerable<R>, IEnumerable<R>>? arrange, Func<R, T> dress) where R : class
    {
        if (held.Items is null) return held.Problem is { } why ? new(Array.Empty<T>(), false, why) { Again = held.Again } : null;
        var items = held.Arranged(order, arrange);
        return new(new OldClubsShown<T>(items.Count, i => dress(items[i])), held.HasMore) { More = held.More, Again = held.Again };
    }

    // ── Reading the game's things ──

    internal static string Why(string problem, string otherwise = Trouble)
    {
        var text = problem.Trim(' ', ';', '\n');
        return text.Length is > 0 and < 140 && text.Contains(' ') && !char.IsDigit(text[0]) && !text.Contains("Exception") && !text.Contains("HTTP") && !text.Contains('{') && !text.Contains('<') ? text : otherwise;
    }

    private static readonly HashSet<string> Told = new();

    internal static void Tell(string kind, int count, float seconds)
    {
        if (!Told.Add(count < 0 ? kind + " failed" : kind)) return;
        if (count < 0) Mod.Log.Warning($"[menus] clubs: {kind} couldn't be loaded");
        else Mod.Log.Msg($"[menus] clubs: {kind}: {count} in {seconds.ToString("0.0", CultureInfo.InvariantCulture)} s");
    }

    internal static void Log(string what, Exception ex)
    {
        while (ex is TargetInvocationException { InnerException: { } inner }) ex = inner;
        if (Told.Add($"{what} {ex.GetType().Name}")) Mod.Log.Warning($"[menus] clubs: {what}: {ex.GetType().Name}: {ex.Message}");
    }

    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("clubs: " + what, otherwise, read);

    private static object Ask(string service, string method, params object?[] args) =>
        OldGame.Static(service, method, args) ?? throw new InvalidOperationException($"{method} gave nothing to wait for");

    private static object None(Type of) => OldGame.Nothing(of);
    private static object Maybe(Type of, object value) => OldGame.Some(of, value);
    private static object Maybe(string type, int value) => Maybe(OldGame.Type(type), value);

    private static long Long(object it, string getter) => Convert.ToInt64(OldGame.Plain(OldGame.Call(it, getter)) ?? 0);
    private static long? LongOrNone(object it, string getter) => OldGame.Maybe(OldGame.Call(it, getter)) is { } n ? Convert.ToInt64(n) : null;
    private static string Text(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) as string ?? "";
    private static bool Yes(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) is true;
    private static string? Image(object it, string getter) => Text(it, getter) is { Length: > 0 } name && !name.StartsWith(DefaultPicture, StringComparison.Ordinal) ? name : null;
    private static DateTime? Time(object it, string getter) => OldGame.Time(OldGame.Call(it, getter));

    private static readonly CultureInfo Words = CultureInfo.InvariantCulture;
    private static string Day(DateTime? at) => at is { } day && day.Year > 1 ? day.ToString("M/d/yyyy", Words) : "";

    private static string When(DateTime start, DateTime end)
    {
        var now = DateTime.Now;
        if (start <= now && now < end) return "Now";
        var time = start.ToString("h:mm tt", Words);
        return (start.Date - now.Date).Days switch { 0 => "Today, " + time, 1 => "Tomorrow, " + time, _ => start.ToString("M/d/yyyy, ", Words) + time };
    }

    private static Facts ReadClub(object it) => new(it, new OldClub
    {
        Id = Long(it, "BLBABPJPBCG"),
        Name = Text(it, "PBPGPHMFGHP"),
        Description = Text(it, "MNALFFFBMOP"),
        Picture = Image(it, "MFCEAGJKKJL"),
        Category = Text(it, "HBOLOEJKDMA"),
        Members = (int)Long(it, "ILOJOEMBMIB"),
        Public = Long(it, "CKIBMAIJGGP") == 1,
        Joining = (OldClubsJoining)Long(it, "GLHHBIMCIMJ"),
        MinLevel = (int)Long(it, "PJOOLLFICKG"),
        Official = Yes(it, "MNCCCJKJIPD"),
        ForCreator = Long(it, "GIFBADIFFCJ") == 1,
        Chat = Yes(it, "LKGJCJDMMJN"),
    }, Long(it, "DPJMMBLGKGF"), LongOrNone(it, "IBNFHDILMDA") is { } room and > 0 ? room : null, Yes(it, "MPAMHBKPEMG"));

    private static Facts ReadDetails(object details)
    {
        var facts = ReadClub(OldGame.Call(details, "KGJNKKCMNCN") ?? throw new InvalidOperationException("details without a club"));
        var me = (OldClubsRank)Long(details, "PHPGFMPPCJL");
        if (facts.Creator == Me) me = OldClubsRank.Creator;
        var may = new Dictionary<OldClubsRank, OldClubsMay>
        {
            [OldClubsRank.Creator] = OldClubsMay.Everything,
            [OldClubsRank.CoOwner] = ReadMay(OldGame.Call(details, "DGNAECLGKBG")),
            [OldClubsRank.Moderator] = ReadMay(OldGame.Call(details, "CNNAHKGAOAC")),
            [OldClubsRank.Member] = ReadMay(OldGame.Call(details, "EBCNNLIDGOL")),
        };
        var photos = new string?[3];
        foreach (var photo in OldGame.Items(OldGame.Call(details, "EBNAFBPDMHF")))
            if (Long(photo, "OFMNIPAHCBK") is >= 0 and < 3 and var place) photos[place] = Image(photo, "LBODOGDPCIG");
        return facts with
        {
            Club = facts.Club with
            {
                Me = me, May = may.GetValueOrDefault(me), Permissions = may, Photos = photos,
                Tags = OldGame.Items(OldGame.Call(details, "GJINIMMCHHF")).OfType<string>().Select(t => t.TrimStart('#')).Where(t => t.Length > 0).ToList(),
            },
        };
    }

    private static readonly (OldClubsMay May, string Get, string Set)[] Rights =
    {
        (OldClubsMay.EditDetails, "FJFNHJGIKHB", "BOLDJKKKADJ"), (OldClubsMay.Invite, "EDIOJKLIFHE", "GEFIGMIHIJM"), (OldClubsMay.CreateEvents, "GGMBHAMCDDP", "FJABLKDJJEA"),
        (OldClubsMay.Announce, "IMANBACIOEG", "APCIBBOJMEP"), (OldClubsMay.SetPermissions, "MGPGKOCBKHA", "GDCAJMDDMBJ"), (OldClubsMay.Ban, "NIIMAIJMMPE", "MCMCJJLJODJ"),
    };

    private static OldClubsMay ReadMay(object? it) =>
        it is null ? OldClubsMay.Nothing : Rights.Aggregate(OldClubsMay.Nothing, (all, right) => Yes(it, right.Get) ? all | right.May : all);

    private static Mate ReadMate(object it) => new(Long(it, "ADDIBBGJMJO"), (OldClubsRank)Long(it, "KDAMIFPANDI"), Time(it, "KNFOANAFIFN"));

    private static Happening ReadEvent(object it) => new(it, Long(it, "GKPJOHLCEIB"), Text(it, "PBPGPHMFGHP"), Image(it, "LBODOGDPCIG"), Long(it, "DBPMOJHBJJO"),
        Long(it, "JDMFAGDAABC"), LongOrNone(it, "BLBABPJPBCG") ?? 0, Time(it, "CNBPCNBBLLM") ?? DateTime.MinValue, Time(it, "LAHGHMKCMDM") ?? DateTime.MinValue);

    private static OldClubsThing ReadRoom(object it) => new(Long(it, "JDMFAGDAABC").ToString(), Text(it, "PBPGPHMFGHP"), Image(it, "LBODOGDPCIG"));
    private static OldClubsThing ReadInvention(object it) => new(Long(it, "FDANFCJIOOC").ToString(), Text(it, "PBPGPHMFGHP"), Image(it, "LBODOGDPCIG"));

    private static OldClubsPerson Person(Mate mate)
    {
        var since = Day(mate.Since);
        if (OldPlayers.Find(mate.Id, out var loading) is { } player) return Person(player) with { Rank = mate.Rank, Since = since };
        return new(mate.Id, loading ? Wait : "Unknown player", loading ? Wait : "unknown", null, mate.Rank, since);
    }

    private static OldClubsPerson Person(OldPlayer player) => new(player.Id, player.Name, player.Username, player.Picture, OldClubsRank.None);
    private static string NameOf(long player) => OldPlayers.Find(player, out var loading)?.Name ?? (loading ? Wait : "someone");

    // ── Finding clubs ──

    public IReadOnlyList<string>? Categories()
    {
        var held = Keep<string>("categories", "categories", _ => Ask(Clubs, "KNHJMGALBCI"),
            answer => (OldGame.Items(answer.As(OldGame.ListOf(typeof(string)))).OfType<string>().Where(t => t.Length > 0).ToList(), null));
        // Without them one can still look in all.
        return held.Items ?? (held.Problem is null ? null : new List<string>());
    }

    public OldClubsList<OldClubsCard>? Search(string words, string category, OldClubsSort sort)
    {
        var mine = MineHeld();
        var held = Keep<Facts>($"search {sort} {category} {words}", "clubs found", next => Ask(Clubs, "MDFDOKEJIIM", words.Length > 0 ? words : null, category.Length > 0 ? category : null, (int)sort, Maybe(typeof(int), PerPart), next),
            answer => answer.As(OldGame.Type("EEMELNLCJJF")) is { } found
                ? (OldGame.Items(OldGame.Call(found, "ECCONHBEGHN")).Select(ReadClub).ToList(), OldGame.Call(found, "LNMEFMLJGDG") as string) : (new(), null));
        var ids = mine.Items?.Select(c => c.Club.Id).ToHashSet() ?? new();
        // Which clubs can be found is up to the server, as on the game's own page.
        return Show(held, $"{mine.Version}", null, c => Card(c, ids.Contains(c.Club.Id) ? RankIn(c) ?? OldClubsRank.None : OldClubsRank.None));
    }

    private OldClubsHeld<Facts> MineHeld() => KeepAll("mine", "my clubs", () => Ask(Clubs, "CKPGDOGLMOC"), Club_, ReadClub);

    /// <summary>What I am in one of my clubs; null while that loads. The list
    /// of my clubs doesn't say, and has those too that I only asked to join
    /// or that banned me.</summary>
    private OldClubsRank? RankIn(Facts club)
    {
        if (club.Creator == Me) return OldClubsRank.Creator;
        // Through DetailsHeld, or what is out of date would only load anew on the club's page.
        if (Known(club.Club.Id) is not null && DetailsHeld(club.Club.Id).One is { } details) return details.Club.Me;
        var held = RankHeld(club.Club.Id, Me);
        return held.One?.Rank ?? (held.Problem is null && held.Items is null ? null : OldClubsRank.Member);
    }

    private OldClubsHeld<Mate> RankHeld(long id, long player) => KeepOne($"{id} rank {player}", "a rank", () => Ask(Clubs, "DGLLHIHIHPK", id, (int)player), Mate_, ReadMate);

    /// <summary>My clubs once it's known what I am in them; or without, if
    /// that takes too long.</summary>
    private bool MineReady(OldClubsHeld<Facts> held)
    {
        if (held.Items is null) return false;
        var missing = held.Items.Count(c => RankIn(c) is null);
        return _mineShown |= missing == 0 || Now - held.Came > RankPatience;
    }

    public OldClubsList<OldClubsCard>? Mine()
    {
        var held = MineHeld();
        return held.Items is not null && !MineReady(held) ? null : Show(held, "", null, c => Card(c, RankIn(c) ?? OldClubsRank.Member));
    }

    private OldClubsHeld<Facts> CreatedHeld() => KeepAll("created", "clubs I created", () => Ask(Clubs, "FPODDBHONDH"), Club_, ReadClub);

    public OldClubsList<OldClubsCard>? Created(string words, OldClubsSort sort) => Show(CreatedHeld(), $"{sort} {words}", all =>
    {
        var fitting = all.Where(c => c.Club.Name.Contains(words, StringComparison.OrdinalIgnoreCase));
        // Ids count up, and the game doesn't tell when a club was made.
        return sort switch { OldClubsSort.Members => fitting.OrderByDescending(c => c.Club.Members), OldClubsSort.Newest => fitting.OrderByDescending(c => c.Club.Id), _ => fitting.OrderBy(c => c.Club.Id) };
    }, c => Card(c, OldClubsRank.Creator));

    private OldClubsCard Card(Facts facts, OldClubsRank me)
    {
        var club = facts.Club;
        return new(club.Id, club.Name, club.Picture, club.Members, me, me >= OldClubsRank.Member && HasNews(club.Id), HomeId() == club.Id, club.Official);
    }

    /// <summary>The game knows this by itself for the clubs one is in.</summary>
    private bool HasNews(long id)
    {
        if (_unread.TryGetValue(id, out var known) && Now < known.Until) return known.Yes;
        var yes = Or("what is unread", false, () => OldGame.Static(Clubs, "EOAKEDIHNNC", id) is true);
        _unread[id] = (Now + 3, yes);
        return yes;
    }

    private OldClubsHeld<Facts> HomeHeld() => KeepOne("home", "home club", () => Ask(Clubs, "HCBFCIHCCIC"), Club_, ReadClub);
    private long HomeId() => HomeHeld().One?.Club.Id ?? 0;

    public OldClubsList<OldClubsEvent>? Upcoming()
    {
        var mine = MineHeld();
        if (mine.Items is null) return Show(mine, "", null, _ => (OldClubsEvent)null!);
        if (!MineReady(mine)) return null;
        var ids = mine.Items.Where(c => RankIn(c) is null or >= OldClubsRank.Member).Select(c => c.Club.Id).ToList();
        if (ids.Count == 0) return new(Array.Empty<OldClubsEvent>());
        var held = KeepAll("upcoming", "events of my clubs", () => Ask(EventService, "IEGLMOOPLED", Longs(ids, "IReadOnlyCollection")), Event_, ReadEvent);
        return Show(held, Minute, Coming, e => Event(e, mine.Items.Find(c => c.Club.Id == e.Club)?.Club.Name ?? ""));
    }

    /// <summary>What is over leaves the list by itself.</summary>
    private static string Minute => DateTime.Now.ToString("HHmm", Words);
    private static IEnumerable<Happening> Coming(IEnumerable<Happening> all) => all.Where(e => e.End > DateTime.Now).OrderBy(e => e.Start);

    private OldClubsEvent Event(Happening e, string club, bool mayRemove = false) =>
        new(e.Id.ToString(), e.Name, e.Picture ?? (e.Room > 0 ? Room(e.Room)?.Picture : null), NameOf(e.Maker), When(e.Start, e.End), club, mayRemove);

    private static object Longs(IEnumerable<long> numbers, string kind)
    {
        var list = Activator.CreateInstance(OldGame.ListOf(typeof(long)))!;
        foreach (var number in numbers) OldGame.Call(list, "Add", number);
        return Game.As(list, OldGame.ListOf(typeof(long), kind));
    }

    /// <summary>A room by its id; null while loading.</summary>
    private OldClubsThing? Room(long id) => Thing(KeepOne($"room {id}", "a room", () => Ask(RoomService, "GCDEEOBDKHA", id), Room_, ReadRoom), id, "Unknown room");

    private static OldClubsThing? Thing(OldClubsHeld<OldClubsThing> held, long id, string unknown) =>
        held.One ?? (held.Items is null && held.Problem is null ? null : new(id.ToString(), unknown, null));

    // ── A club ──

    private OldClubsHeld<Facts> DetailsHeld(long id) =>
        Keep<Facts>($"{id} details", "a club", _ => Ask(Clubs, "LJAEPKNEGBN", id, false), answer => (answer.As(OldGame.Type(Details_)) is { } it ? new List<Facts> { ReadDetails(it) } : throw new InvalidOperationException("no details"), null));

    /// <summary>The club as last seen, without asking.</summary>
    private Facts? Known(long id) => (_held.GetValueOrDefault($"{id} details") as OldClubsHeld<Facts>)?.One;

    public OldClub? Club(long id)
    {
        var held = DetailsHeld(id);
        if (held.One is not { } facts) return null;
        if (_pages.TryGetValue(id, out var page) && page.Version == held.Version && Now < page.Until) return page.Club;
        var club = Whole(facts);
        _pages[id] = (Now + .5f, held.Version, club);
        return club;
    }

    public string? Problem(long id) => DetailsHeld(id).Problem is null ? null : "This club couldn't be loaded. It may not exist anymore.";
    public void Reload(long id) => Renew($"{id} ");

    /// <summary>With what comes from other requests; each fills in when it's there.</summary>
    private OldClub Whole(Facts facts)
    {
        const int most = 6;
        var club = facts.Club;
        var isIn = club.Me >= OldClubsRank.Member;
        var leaders = new List<Mate> { new(facts.Creator, OldClubsRank.Creator, null) };
        var newest = new List<Mate>();
        if (club.Public || isIn)
        {
            foreach (var rank in new[] { OldClubsRank.CoOwner, OldClubsRank.Moderator })
                leaders.AddRange(MatesHeld(club.Id, "", rank, OldClubsPeopleSort.Default).Items?.Where(m => m.Id != facts.Creator).Take(most) ?? Array.Empty<Mate>());
            newest.AddRange(MatesHeld(club.Id, "", OldClubsRank.Member, OldClubsPeopleSort.Newest).Items?.Take(most) ?? Array.Empty<Mate>());
        }
        return club with
        {
            Leaders = leaders.Take(most).Select(Person).ToList(),
            NewMembers = newest.Select(Person).ToList(),
            Clubhouse = facts.Room is { } room ? Room(room) ?? new(room.ToString(), Wait, null) : null,
            Home = isIn && HomeId() == club.Id,
            Unread = isIn ? NewsHeld(club.Id).Items?.Count(n => n.News.Unread) ?? 0 : 0,
        };
    }

    // ── Its people ──

    private static object Sorted(OldClubsPeopleSort sort, string type) => Maybe(type, sort switch
    {
        OldClubsPeopleSort.Oldest => 1, OldClubsPeopleSort.Newest => 2, OldClubsPeopleSort.NameUp => 3, OldClubsPeopleSort.NameDown => 4, _ => 0,
    });

    private OldClubsHeld<Mate> MatesHeld(long id, string words, OldClubsRank rank, OldClubsPeopleSort sort) => Keep<Mate>($"{id} members {rank} {sort} {words}", "members", next =>
        Ask(Clubs, "PGMGPEKCNJP", id, words.Length > 0 ? words : null, Sorted(sort, Order_), rank == OldClubsRank.None ? None(OldGame.Type(Rank_)) : Maybe(Rank_, (int)rank), Maybe(typeof(int), PerPart), next),
        answer => answer.As(OldGame.Type("MBMNHFAPFCJ")) is { } found
            // The ones who only asked, and those who were banned, have lists of their own.
            ? (OldGame.Items(OldGame.Call(found, "GGEIFLBLION")).Select(ReadMate).Where(m => m.Rank >= OldClubsRank.Member).ToList(), OldGame.Call(found, "LNMEFMLJGDG") as string) : (new(), null));

    public OldClubsList<OldClubsPerson>? Members(long id, string words, OldClubsRank rank, OldClubsPeopleSort sort) => Show(MatesHeld(id, words, rank, sort), "", null, Person);

    public OldClubsList<OldClubsPerson>? Requests(long id, string words, OldClubsPeopleSort sort) => Show(Keep<Mate>($"{id} requests {sort} {words}", "join requests",
        next => AskRequests(id, words, sort, PerPart, next), ReadRequests), "", null, Person);

    private static object AskRequests(long id, string words, OldClubsPeopleSort sort, int count, string? next)
    {
        const int open = 1;
        return Ask(Clubs, "EDANLDCJECM", id, words.Length > 0 ? words : null, Sorted(sort, "NAHBJCGNJKA"), Maybe("MDFFODMAIGJ", open), Maybe(typeof(int), count), next);
    }

    private static (List<Mate>, string?) ReadRequests(OldAnswer answer) => answer.As(OldGame.Type("EDFOCLNECPM")) is { } found
        ? (OldGame.Items(OldGame.Call(found, "FENNKBDNMMA")).Select(r => new Mate(Long(r, "ADDIBBGJMJO"), OldClubsRank.Asked, Time(r, "KNFOANAFIFN"))).ToList(), OldGame.Call(found, "LNMEFMLJGDG") as string) : (new(), null);

    public OldClubsList<OldClubsPerson>? Bans(long id, string words, OldClubsPeopleSort sort)
    {
        // Two requests: all of them count their parts, the search gives one.
        var from = 0;
        var held = words.Length > 0
            ? Keep<Mate>($"{id} bans {sort} {words}", "bans found", _ => Ask(Clubs, "CONAGPCPEDA", id, words, Sorted(sort, Order_), Maybe(typeof(int), 2 * PerPart), null),
                answer => (All(answer, Mate_).Select(m => ReadMate(m) with { Rank = OldClubsRank.Banned }).ToList(), null))
            : Keep<Mate>($"{id} bans {sort}", "bans", next => Ask(Clubs, "MBKDPCIOMDD", id, Sorted(sort, Order_), Maybe(typeof(int), from = int.Parse(next ?? "0", Words)), Maybe(typeof(int), PerPart)), answer =>
            {
                var bans = All(answer, "ICPNBOOIDLI").Select(b => new Mate(Long(b, "ADDIBBGJMJO"), OldClubsRank.Banned, Time(b, "KNFOANAFIFN"))).ToList();
                return (bans, bans.Count >= PerPart ? (from + bans.Count).ToString(Words) : null);
            });
        return Show(held, "", null, Person);
    }

    public OldClubsRank? RankOf(long id, long player)
    {
        if (Known(id) is { } club && club.Creator == player) return OldClubsRank.Creator;
        var held = RankHeld(id, player);
        // No answer isn't a no: an invite would undo what they are.
        if (held.One is null && held.Problem == OldClubsHeld.NoAnswer) held.Again();
        return held.One?.Rank ?? (held.Problem is null && held.Items is null ? null : OldClubsRank.None);
    }

    public OldClubsList<OldClubsPerson>? Players(long id, OldClubsFrom from, string words)
    {
        if (from == OldClubsFrom.Search) return Show(FoundPlayers(words), "", null, Person);
        var problem = "";
        var them = Around(from, ref problem);
        if (them is null && problem.Length > 0) return new(Array.Empty<OldClubsPerson>(), false, problem) { Again = () => { _models.Forget(from.ToString()); _around.Remove(from); _broken.Remove(from); } };
        return them is null ? null : new(new OldClubsShown<OldClubsPerson>(them.Count, i => Person(them[i])));
    }

    private OldClubsHeld<OldPlayer> FoundPlayers(string words) => Keep<OldPlayer>("players " + words, "players found", _ => Ask("OPMAPIOEIFG", "FNMEIKBJNGJ", words),
        answer => (All(answer, "MIMFEOHELNC").Select(OldPlayers.From).Where(p => p.Id != Me).ToList(), null));

    /// <summary>The players the game itself knows of: friends, those met
    /// lately, those here, those I blocked.</summary>
    private List<OldPlayer>? Around(OldClubsFrom from, ref string problem)
    {
        const int byName = 8;
        if (!_around.TryGetValue(from, out var reading)) _around[from] = reading = new(from == OldClubsFrom.Nearby ? 1 : 5);
        var them = _broken.Contains(from) ? null : reading.Get(Now, () =>
        {
            var worked = false;
            var read = Or($"{from} players", null, () => { var players = Read(); worked = true; return players; });
            if (!worked) _broken.Add(from);
            return read;
        });
        if (them is null && (_broken.Contains(from) || _models.Known(from.ToString()) is { Failed: true })) problem = "The players couldn't be loaded. Try again in a moment.";
        return them;

        List<OldPlayer>? Read()
        {
            if (from == OldClubsFrom.Blocked) return Blocked();
            var model = _models.Need(from.ToString(), "RRUI.Data.AccountListModel", it =>
            {
                foreach (var also in new[] { "includeJuniors", "includeOffline", "includeLocalPlayerPartyMembers" }) OldGame.Set(it, also, true);
                OldGame.Set(it, "sortCriteria", byName);
                // The source goes in last: that is what starts it.
                OldGame.Set(it, "Source", from switch { OldClubsFrom.Friends => 1, OldClubsFrom.Recent => 2, _ => 3 });
            });
            if (model.Shown() is not { } accounts) return null;
            Tell(from + " players", accounts.Count, model.Age);
            return accounts.Select(OldPlayers.From).Where(p => p.Id != Me).ToList();
        }
    }

    /// <summary>The game's own list of blocked players has those too that
    /// block me, which isn't theirs to find out here.</summary>
    private static List<OldPlayer>? Blocked()
    {
        const int byMe = 1, byBoth = 3;
        var type = OldGame.Type("ECGNEHMCGCN");
        if (OldGame.Static("EEGNOHOELBG", "MJBCPLMGCGC") is not { } all) return null;
        var ids = OldGame.Items(Activator.CreateInstance(OldGame.ListOf(type), all)).Where(r => Long(r, "POLDMNNPPLM") is byMe or byBoth).Select(r => Long(r, "JONBLJJNHFB")).ToList();
        var players = ids.Select(id => (Player: OldPlayers.Find(id, out var loading), Loading: loading)).ToList();
        return players.Any(p => p.Loading) ? null : players.Where(p => p.Player is not null).Select(p => p.Player!).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ── Announcements ──

    private OldClubsHeld<Post> NewsHeld(long id) => Keep<Post>($"{id} news", "announcements", _ => Ask(Clubs, "JLLJOBFOGPC", id), answer =>
        (answer.As(OldGame.Type("FIAKMDGGIHH")) is { } all ? OldGame.Items(OldGame.Call(all, "CDCKJGCFKEO")).Select(n => ReadNews(id, n)).ToList() : new(), null));

    private static Post ReadNews(long club, object it)
    {
        var id = Long(it, "FHDJBJIIGEH");
        var date = Time(it, "KNFOANAFIFN");
        var link = Or("what an announcement leads to", OldClubsLink.None, () => (OldClubsLink)Long(it, "DJIBKOEEKDF"));
        var target = link == OldClubsLink.None ? "" : Or("what an announcement leads to", "", () => Target(OldGame.Call(it, "CKAJNPHNEBK") is { } meta ? OldGame.Get(meta, "JsonData") as string : null));
        return new(new(id, Text(it, "HGPFNGJDAKM"), Text(it, "IDIBLHNOLFF"), Image(it, "LBODOGDPCIG"), Wait, Long(it, "DPJMMBLGKGF"), Day(date))
        {
            Unread = Long(it, "DPJMMBLGKGF") != Me && Or("what is unread", false, () => OldGame.Static(Clubs, "CNHPJKNHKOE", club, id) is false), // whether it was read
            Link = target.Length > 0 && Enum.IsDefined(link) ? link : OldClubsLink.None, Target = target,
        }, date ?? DateTime.MinValue);
    }

    /// <summary>What each kind of announcement calls its target.</summary>
    private static readonly Dictionary<OldClubsLink, string> TargetNames = new()
    {
        [OldClubsLink.Room] = "RoomId", [OldClubsLink.Invention] = "InventionId", [OldClubsLink.Event] = "PlayerEventId", [OldClubsLink.Club] = "ClubId",
        [OldClubsLink.Player] = "AccountId", [OldClubsLink.Code] = "Code", [OldClubsLink.Photo] = "ImageId",
    };

    private static string Target(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return "";
        using var all = JsonDocument.Parse(json);
        if (all.RootElement.ValueKind != JsonValueKind.Object) return "";
        foreach (var one in all.RootElement.EnumerateObject())
            if (TargetNames.Values.Contains(one.Name, StringComparer.OrdinalIgnoreCase) && one.Value.ToString() is { Length: > 0 } target && target != "0") return target;
        return "";
    }

    public OldClubsList<OldClubsNews>? News(long id, string words, OldClubsNewsSort sort) => Show(NewsHeld(id), $"{sort} {words}", all =>
    {
        var fitting = all.Where(n => n.News.Title.Contains(words, StringComparison.OrdinalIgnoreCase) || n.News.Body.Contains(words, StringComparison.OrdinalIgnoreCase));
        return sort switch
        {
            OldClubsNewsSort.Oldest => fitting.OrderBy(n => n.Date),
            OldClubsNewsSort.TitleUp => fitting.OrderBy(n => n.News.Title, StringComparer.OrdinalIgnoreCase),
            OldClubsNewsSort.TitleDown => fitting.OrderByDescending(n => n.News.Title, StringComparer.OrdinalIgnoreCase),
            _ => fitting.OrderByDescending(n => n.Date),
        };
    }, n => n.News with { By = NameOf(n.News.Writer) });

    public OldClubsNews? Announcement(long id, long news)
    {
        if (NewsHeld(id).Items?.Find(n => n.News.Id == news)?.News is not { } it) return null;
        var name = it.Link == OldClubsLink.None ? "" : TargetName(it.Link, it.Target);
        var mine = it.Writer == Me;
        var me = Known(id)?.Club.Me ?? OldClubsRank.None;
        return it with
        {
            By = NameOf(it.Writer), TargetName = name ?? Wait,
            Cheered = it.Link == OldClubsLink.Photo && long.TryParse(it.Target, out var photo) && CheeredHeld(photo).One is { On: true },
            // The name goes along into the editor, so it has to be there.
            MayEdit = mine && name is not null,
            MayDelete = mine || me >= OldClubsRank.Moderator && RankOf(id, it.Writer) is { } writer && me > writer,
        };
    }

    private OldClubsHeld<Flag> CheeredHeld(long photo) => Keep<Flag>($"cheered {photo}", "a cheer", _ => Ask(PhotoService, "JCLGICHPPGB", Longs(new[] { photo }, "IEnumerable")),
        answer => (All(answer, "KLJOGJHBONK+LAKGLIDCEDE").Where(c => Long(c, "ECKNNMEEKDJ") == photo).Select(c => new Flag(Yes(c, "OOKCAIPIPKM"))).ToList(), null), true);

    /// <summary>What an announcement leads to, by name; null while loading.</summary>
    private string? TargetName(OldClubsLink link, string target)
    {
        if (link is OldClubsLink.Code) return target;
        if (link is OldClubsLink.Photo) return "A photo";
        if (!long.TryParse(target, out var id)) return target;
        switch (link)
        {
            case OldClubsLink.Room: return Room(id)?.Name;
            case OldClubsLink.Player: return OldPlayers.Find(id, out var loading)?.Name ?? (loading ? null : "Unknown player");
            case OldClubsLink.Event: return Thing(KeepOne($"event {id}", "an event", () => Ask(EventService, "NLEFILEAMIP", id), Event_, e => EventThing(ReadEvent(e))), id, "Unknown event")?.Name;
            case OldClubsLink.Club: return Thing(KeepOne($"club {id}", "another club", () => Ask(Clubs, "IBHIAIFDBLJ", id, true), Club_, c => ClubThing(ReadClub(c))), id, "Unknown club")?.Name;
            default: return Thing(KeepOne($"invention {id}", "an invention", () => Ask(InventionService, "DNGMHJMANGP", id), Invention_, ReadInvention), id, "Unknown invention")?.Name;
        }
    }

    private static OldClubsThing EventThing(Happening e) => new(e.Id.ToString(), e.Name, e.Picture, When(e.Start, e.End));
    private static OldClubsThing ClubThing(Facts c) => new(c.Club.Id.ToString(), c.Club.Name, c.Club.Picture, c.Club.Members == 1 ? "1 member" : $"{c.Club.Members} members");
    private static OldClubsThing PersonThing(OldPlayer p) => new(p.Id.ToString(), p.Name, p.Picture, "@" + p.Username);

    /// <summary>One's own first; with words, everyone's.</summary>
    public OldClubsList<OldClubsThing>? Things(OldClubsLink link, string words)
    {
        const int byStart = 0;
        var look = words.Length > 0;
        switch (link)
        {
            case OldClubsLink.Room:
                return look ? Show(KeepAll("rooms " + words, "rooms found", () => Ask(RoomService, "MOBJJDBNBMF", words, 0, PerPart), Room_, ReadRoom, "IReadOnlyList"), "", null, r => r) : MyRooms("");
            case OldClubsLink.Event:
                var events = look ? KeepAll("events " + words, "events found", () => Ask(EventService, "MCNHGNLEFPM", words, byStart, None(OldGame.Type("BJBLPLKMLBE"))), Event_, ReadEvent)
                    : KeepAll("events", "my events", () => Ask(EventService, "KICMJAJDBPA"), Event_, ReadEvent);
                return Show(events, Minute, Coming, e => EventThing(e) with { Picture = e.Picture ?? (e.Room > 0 ? Room(e.Room)?.Picture : null) });
            case OldClubsLink.Club:
                if (!look) return Show(MineHeld(), "", null, ClubThing);
                var clubs = Keep<Facts>($"search {OldClubsSort.Members}  {words}", "clubs found", _ => Ask(Clubs, "MDFDOKEJIIM", words, null, (int)OldClubsSort.Members, Maybe(typeof(int), PerPart), null),
                    answer => (answer.As(OldGame.Type("EEMELNLCJJF")) is { } found ? OldGame.Items(OldGame.Call(found, "ECCONHBEGHN")).Select(ReadClub).ToList() : new(), null));
                return Show(clubs, "", null, ClubThing);
            case OldClubsLink.Invention:
                return Show(look ? KeepAll("inventions " + words, "inventions found", () => Ask(InventionService, "CLLFIPCIKCB", words, 0, PerPart), Invention_, ReadInvention)
                    : KeepAll("inventions", "my inventions", () => Ask(InventionService, "MJEJKIAELLN"), Invention_, ReadInvention), "", null, i => i);
            case OldClubsLink.Player:
                if (look) return Show(FoundPlayers(words), "", null, PersonThing);
                var problem = "";
                var friends = Around(OldClubsFrom.Friends, ref problem);
                return friends is not null ? new(friends.Select(PersonThing).ToList()) : problem.Length > 0 ? new(Array.Empty<OldClubsThing>()) : null;
            default: return Photos();
        }
    }

    private OldClubsList<OldClubsThing>? MyRooms(string words) => Show(KeepAll("rooms", "my rooms", () => Ask(RoomService, "OMFEPJHBKBC"), Room_, ReadRoom, "IReadOnlyList"),
        words, all => all.Where(r => r.Name.Contains(words, StringComparison.OrdinalIgnoreCase)), r => r);

    public OldClubsList<OldClubsThing>? Photos()
    {
        const int newestFirst = 0;
        return Show(KeepAll("photos", "my photos", () => Ask(PhotoService, "JENIAPNJOFC", newestFirst), "KLJOGJHBONK+ICOFKEGOGOD", p =>
        {
            var cheers = Long(p, "DIOBGJLKJKI");
            return new OldClubsThing(Long(p, "ECKNNMEEKDJ").ToString(), Day(Time(p, "KNFOANAFIFN")), Image(p, "LBODOGDPCIG"), cheers == 1 ? "1 cheer" : $"{cheers} cheers");
        }), "", all => all.Where(p => p.Picture is not null), p => p);
    }

    public OldClubsList<OldClubsThing>? Clubhouses(long id, string words) => MyRooms(words);

    // ── Events ──

    private OldClubsHeld<Happening> EventsHeld(long id) => KeepAll($"{id} events", "events of a club", () => Ask(EventService, "PHNEDJAPIKI", id), Event_, ReadEvent);

    public OldClubsList<OldClubsEvent>? Events(long id, string words)
    {
        var me = Known(id)?.Club.Me ?? OldClubsRank.None;
        return Show(EventsHeld(id), Minute + words, all => Coming(all).Where(e => e.Name.Contains(words, StringComparison.OrdinalIgnoreCase)),
            e => Event(e, "", e.Maker == Me || me >= OldClubsRank.Moderator && RankOf(id, e.Maker) is { } maker && me > maker));
    }

    // ── Creating ──

    public OldClubsLimit? Limit()
    {
        var held = CreatedHeld();
        // The server has the last word, so not knowing is no reason to stop anyone.
        return held.Items is { } clubs ? new(clubs.Count, MostClubs) : held.Problem is null ? null : new(0, MostClubs);
    }
}
