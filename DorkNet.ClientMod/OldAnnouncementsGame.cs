// The announcement menu's data, from the game's club requests (IKMMOCKDKAF):
// what a player says to their subscribers belongs to a club too, the one made
// for those. People to pick from come from the game's account model.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DorkNet.ClientMod;

internal sealed class OldAnnouncementsGame : OldPhotosService, IOldAnnouncementsData
{
    private const string EventService = "EMMAMFINMMJ", InventionService = "OEGFNFEAAGO", People = "OPMAPIOEIFG", News_ = "JDPPAFLFNBD", Meta_ = "JDPPAFLFNBD+MetaData", Club_ = "FOIJDINBPFG", Event_ = "HPIOAGDJHDH", Invention_ = "IFJONDCAKKM", Person_ = "MIMFEOHELNC";
    private const string Wait = "…", NoPicture = "DefaultClub", DefaultPicture = "DefaultClubImage2k.jpg", Gone = "This announcement isn't there anymore.";
    private const int PerPart = 50, Moderator = 20, Creator = 100;
    /// <summary>How long the clubs may keep the others waiting, and a photo.</summary>
    private const float RightsPatience = 6, PhotoSeconds = 300;

    /// <summary>The last one read in each club; those before count as read
    /// too, for the game and the server.</summary>
    private readonly Dictionary<long, long> _readTo = new();
    private readonly HashSet<(long Club, long Id)> _deleted = new();
    private readonly HashSet<long> _cheered = new();
    private readonly OldReading<List<OldAnnouncementsThing>> _friends = new(2);
    private readonly OldReading<string> _noWriting = new(5);

    private OldAnnouncementsGame(OldWatchUi ui) : base(ui, "announcements", _ => { }) { }

    public static void Register()
    {
        OldMenusInGame.Add("announcements", ui => new OldAnnouncementsMenu(new OldAnnouncementsGame(ui)));
        OldMenusInGame.Lead("ShowScreenAndGoToCreateAnnouncement", "announcements", a => Prepare(a[0], a[1]));
    }

    private static OldAnnouncement? _prepared;

    /// <summary>For ShowScreenAndGoToCreateAnnouncement: keeps what the game
    /// has filled in, and tells what to open the menu with.</summary>
    private static string Prepare(object? club, object? filled)
    {
        _prepared = OldGame.Or<OldAnnouncement?>("announcements: what the game filled in", null, () =>
        {
            if (filled is null || OldGame.Get(filled, "AOEAIMMJFBP") is not { } meta) return null;
            var link = (OldAnnouncementsLink)Convert.ToInt32(OldGame.Get(meta, "Type"), Words);
            var target = TargetNames.TryGetValue(link, out var name) ? Target(OldGame.Get(meta, "JsonData") as string, name) : "";
            var photo = OldGame.Get(filled, "DPMHEJDCGDO") as string;
            return new(Convert.ToInt64(club, Words), 0)
            {
                Title = OldGame.Get(filled, "ILFMIGCIICI") as string ?? "", Body = OldGame.Get(filled, "FBOOKMHNHFI") as string ?? "",
                Picture = string.IsNullOrEmpty(photo) || photo.StartsWith(NoPicture, StringComparison.Ordinal) ? null : photo,
                Link = target.Length > 0 ? link : OldAnnouncementsLink.None, Target = target,
            };
        });
        // The question before it closes the watch.
        Plex.Later(() => OldGame.Or("announcements: opening the watch", false, () =>
        {
            if (OldGame.Static("RecRoom.Core.WatchUI", "get_Local") is { } watch) OldGame.Call(watch, "AuthorityOpenMenuDetached", false);
            return true;
        }));
        return _prepared is null ? $"create:club:{club}" : "prepared";
    }

    /// <summary>For other menus: opens the page with this filled in.</summary>
    public static void Write(OldAnnouncement filled)
    {
        _prepared = filled;
        OldMenus.Open("announcements", "prepared");
    }

    public OldAnnouncement? Prepared()
    {
        var one = _prepared;
        _prepared = null;
        return one;
    }

    // ── Reading ──

    private sealed record Post(OldAnnouncement News, DateTime Date);
    private sealed record Club(long Id, string Name, string? Picture, int Members, bool ForCreator, bool Public);
    private sealed record Rights(int Rank, bool MayAnnounce);
    private sealed record Happening(long Id, string Name, string? Picture, long Room, DateTime Start, DateTime End);

    /// <summary>What each kind of announcement calls its target.</summary>
    private static readonly Dictionary<OldAnnouncementsLink, string> TargetNames = new()
    {
        [OldAnnouncementsLink.Room] = "RoomId", [OldAnnouncementsLink.Invention] = "InventionId", [OldAnnouncementsLink.Event] = "PlayerEventId", [OldAnnouncementsLink.Club] = "ClubId",
        [OldAnnouncementsLink.Player] = "AccountId", [OldAnnouncementsLink.Code] = "Code", [OldAnnouncementsLink.Photo] = "ImageId",
    };

    private static string? Picture(object it, string getter) => Image(it, getter) is { } name && !name.StartsWith(NoPicture, StringComparison.Ordinal) ? name : null;

    private Post ReadNews(object it)
    {
        var date = Time(it, "KNFOANAFIFN");
        var link = Or("what one leads to", OldAnnouncementsLink.None, () => (OldAnnouncementsLink)Long(it, "DJIBKOEEKDF"));
        var target = Or("what one leads to", "", () => TargetNames.TryGetValue(link, out var name) && OldGame.Call(it, "CKAJNPHNEBK") is { } meta ? Target(OldGame.Get(meta, "JsonData") as string, name) : "");
        return new(new(Long(it, "BLBABPJPBCG"), Long(it, "FHDJBJIIGEH"))
        {
            Title = Text(it, "HGPFNGJDAKM"), Body = Text(it, "IDIBLHNOLFF"), Picture = Picture(it, "LBODOGDPCIG"), Writer = Long(it, "DPJMMBLGKGF"), When = Day(date),
            Link = target.Length > 0 ? link : OldAnnouncementsLink.None, Target = target,
        }, date ?? DateTime.MinValue);
    }

    private static string Target(string? json, string name)
    {
        if (string.IsNullOrWhiteSpace(json)) return "";
        using var all = JsonDocument.Parse(json);
        if (all.RootElement.ValueKind != JsonValueKind.Object) return "";
        foreach (var one in all.RootElement.EnumerateObject())
            if (one.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && one.Value.ToString() is { Length: > 0 } target && target != "0") return target;
        return "";
    }

    private static Club ReadClub(object it) => new(Long(it, "BLBABPJPBCG"), Text(it, "PBPGPHMFGHP"), Picture(it, "MFCEAGJKKJL"), (int)Long(it, "ILOJOEMBMIB"), Long(it, "GIFBADIFFCJ") == 1, Long(it, "CKIBMAIJGGP") == 1);
    private static Rights ReadRights(object it)
    {
        var rank = Long(OldGame.Call(it, "KGJNKKCMNCN")!, "DPJMMBLGKGF") == Me ? Creator : (int)Long(it, "PHPGFMPPCJL");
        return new(rank, rank == Creator || OldGame.Call(it, "KAEMKOBAPOH") is { } may && Yes(may, "IMANBACIOEG"));
    }

    private static Happening ReadEvent(object it) => new(Long(it, "GKPJOHLCEIB"), Text(it, "PBPGPHMFGHP"), Image(it, "LBODOGDPCIG"), Long(it, "JDMFAGDAABC"), Time(it, "CNBPCNBBLLM") ?? DateTime.MinValue, Time(it, "LAHGHMKCMDM") ?? DateTime.MinValue);
    private static OldAnnouncementsThing ReadRoom(object it) => new(Id(Long(it, "JDMFAGDAABC")), Text(it, "PBPGPHMFGHP"), "", Image(it, "LBODOGDPCIG"));
    private static OldAnnouncementsThing ReadInvention(object it) => new(Id(Long(it, "FDANFCJIOOC")), Text(it, "PBPGPHMFGHP"), "", Image(it, "LBODOGDPCIG"));
    private static string Id(long id) => id.ToString(Words);
    private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

    // ── What is asked for ──

    private OldPhotosHeld<Post> Subscriptions() => KeepAll("news subscriptions", "announcements of subscriptions", () => Ask(ClubService, "IIOMOLFOLPD"), News_, ReadNews);
    private OldPhotosHeld<Post> MyClubs() => KeepAll("news clubs", "announcements of my clubs", () => Ask(ClubService, "IOCFHCFLIMJ"), News_, ReadNews);
    private OldPhotosHeld<Post> NewsOf(long club) => Keep<Post>($"news of {club}", "announcements of one club", _ => Ask(ClubService, "JLLJOBFOGPC", club),
        answer => (answer.As(OldGame.Type("FIAKMDGGIHH")) is { } all ? OldGame.Items(OldGame.Call(all, "CDCKJGCFKEO")).Select(ReadNews).ToList() : new(), null));
    private OldPhotosHeld<Post> OneNews(long club, long id) => KeepOne($"news one {club} {id}", "an announcement", () => Ask(ClubService, "CFJBEPAEKMO", club, id), News_, ReadNews);
    private OldPhotosHeld<Club> ClubHeld(long id) => KeepOne($"club {id}", "a club", () => Ask(ClubService, "IBHIAIFDBLJ", id, true), Club_, ReadClub);
    private OldPhotosHeld<Rights> RightsHeld(long club) => KeepOne($"rights {club}", "what I may do in a club", () => Ask(ClubService, "LJAEPKNEGBN", club, false), "LCLFBBPEMIH", ReadRights);
    private OldPhotosHeld<int> RankHeld(long club, long player) => KeepOne($"rank {club} {player}", "a rank", () => Ask(ClubService, "DGLLHIHIHPK", club, (int)player), "CADEIMCFIIG", it => (int)Long(it, "KDAMIFPANDI"));

    /// <summary>The club my subscribers are in; without one there is no number,
    /// or only a problem.</summary>
    private OldPhotosHeld<long> SubscribersHeld() => Keep<long>("subscribers", "my subscribers", _ => Ask(ClubService, "IJLBIFJNKEO", (int)Me), answer => (answer.Number is > 0 and var club ? new() { club } : new(), null), true);

    /// <summary>Which are unread, of all the clubs that have any.</summary>
    private OldPhotosHeld<(long Club, long Id)> UnreadHeld(OldAnnouncementsFrom from)
    {
        var which = from == OldAnnouncementsFrom.Clubs ? 0 : 1;
        return Keep<(long, long)>($"unread {which}", "unread announcements", _ => Ask(ClubService, "GIPHILENPAA", which), answer => (All(answer, "NCHLBFPHFJE").SelectMany(row =>
        {
            var (club, last) = (Long(row, "BLBABPJPBCG"), Long(row, "KPPBMKABKEH"));
            return OldGame.Items(OldGame.Call(row, "CDCKJGCFKEO")).Select(n => Long(n, "FHDJBJIIGEH")).Where(id => id > last).Select(id => (club, id));
        }).ToList(), null));
    }

    private bool StillUnread((long Club, long Id) one) => !_deleted.Contains(one) && one.Id > _readTo.GetValueOrDefault(one.Club);

    public int Unread(OldAnnouncementsFrom from) => from == OldAnnouncementsFrom.Mine ? 0 : UnreadHeld(from).Items?.Count(StillUnread) ?? 0;

    private bool IsUnread(long club, long id) => StillUnread((club, id)) && new[] { OldAnnouncementsFrom.Clubs, OldAnnouncementsFrom.Subscriptions }.Any(from => UnreadHeld(from).Items?.Contains((club, id)) == true);

    // ── Lists ──

    /// <summary>Those with these words in the wanted order, as one sees them.</summary>
    public OldAnnouncementsList? List(OldAnnouncementsFrom from, string search, OldAnnouncementsSort sort)
    {
        List<Post> posts;
        if (from == OldAnnouncementsFrom.Mine)
        {
            var subscribers = SubscribersHeld();
            var clubs = MyClubs();
            var own = MySubscribers is > 0 and var mine ? NewsOf(mine) : null;
            if (!subscribers.Known || !clubs.Known || own is { Known: false }) return null;
            if ((clubs.Problem ?? own?.Problem) is { } why) return new() { Problem = why };
            posts = Arrange((own?.Items ?? new()).Concat(clubs.Items!).Where(p => p.News.Writer == Me).DistinctBy(p => (p.News.Club, p.News.Id)), search, sort).ToList();
        }
        else
        {
            var held = from == OldAnnouncementsFrom.Clubs ? MyClubs() : Subscriptions();
            if (held.Items is null) return held.Problem is { } why ? new() { Problem = why } : null;
            posts = held.Arranged($"{sort} {search}", all => Arrange(all, search, sort));
        }
        return new() { Items = new OldPhotosShown<OldAnnouncement>(posts.Count, i => Dress(posts[i].News)) };
    }

    private static IEnumerable<Post> Arrange(IEnumerable<Post> all, string words, OldAnnouncementsSort sort)
    {
        var fitting = all.Where(p => p.News.Title.Contains(words, StringComparison.OrdinalIgnoreCase) || p.News.Body.Contains(words, StringComparison.OrdinalIgnoreCase));
        return sort switch
        {
            OldAnnouncementsSort.Oldest => fitting.OrderBy(p => p.Date),
            OldAnnouncementsSort.TitleUp => fitting.OrderBy(p => p.News.Title, StringComparer.OrdinalIgnoreCase),
            OldAnnouncementsSort.TitleDown => fitting.OrderByDescending(p => p.News.Title, StringComparer.OrdinalIgnoreCase),
            _ => fitting.OrderByDescending(p => p.Date),
        };
    }

    private OldAnnouncement Dress(OldAnnouncement news)
    {
        var club = ClubHeld(news.Club);
        return news with
        {
            From = club.Items?.FirstOrDefault() is { } from ? from.ForCreator ? "" : from.Name : club.Known ? "" : Wait,
            WriterName = NameOf(news.Writer), Unread = IsUnread(news.Club, news.Id),
        };
    }

    private static string NameOf(long player) => OldPlayers.Find(player, out var loading)?.Name ?? (loading ? Wait : "someone");

    public void RetryList(OldAnnouncementsFrom from)
    {
        Renew("news");
        Renew("subscribers");
    }

    // ── One of them ──

    private Post? Known(long club, long id) =>
        Kept<Post>("news").Where(held => held.Items is not null).SelectMany(held => held.Items!).FirstOrDefault(p => p.News.Id == id && (club == 0 || p.News.Club == club));

    public OldAnnouncement? Find(long club, long id)
    {
        if (_deleted.Any(d => d.Id == id && (club == 0 || d.Club == club))) return null;
        if (Known(club, id) is not { } post)
        {
            // Without the club only the lists can have it.
            if (club > 0) OneNews(club, id);
            else { Subscriptions(); MyClubs(); }
            return null;
        }
        var news = Dress(post.News);
        var name = news.Link == OldAnnouncementsLink.None ? "" : TargetName(news.Link, news.Target);
        var mine = news.Writer == Me;
        var me = mine ? 0 : RightsHeld(news.Club).Items?.FirstOrDefault()?.Rank ?? 0;
        return news with
        {
            TargetName = name ?? Wait,
            Cheered = news.Link == OldAnnouncementsLink.Photo && long.TryParse(news.Target, out var photo) && IsCheered(photo),
            // The name goes along into the editor, so it has to be there.
            MayEdit = mine && name is not null,
            MayDelete = mine || me >= Moderator && RankHeld(news.Club, news.Writer) is { Known: true } writer && me > (writer.Items?.FirstOrDefault() ?? 0) && writer.Problem is null,
        };
    }

    private bool IsCheered(long photo) => _cheered.Contains(photo) || Keep<bool>($"cheered {photo}", "a cheer", _ => Ask(ImageService, "JCLGICHPPGB", Longs(new[] { photo }, "IEnumerable")),
        answer => (All(answer, "KLJOGJHBONK+LAKGLIDCEDE").Where(c => Long(c, "ECKNNMEEKDJ") == photo).Select(c => Yes(c, "OOKCAIPIPKM")).ToList(), null), true).Items?.FirstOrDefault() == true;

    /// <summary>What one leads to, by name; null while loading.</summary>
    public string? TargetName(OldAnnouncementsLink link, string target)
    {
        if (link is OldAnnouncementsLink.Code) return target;
        if (link is OldAnnouncementsLink.Photo) return "A photo";
        if (!long.TryParse(target, out var id)) return target;
        return link switch
        {
            OldAnnouncementsLink.Player => OldPlayers.Find(id, out var loading)?.Name ?? (loading ? null : "Unknown player"),
            OldAnnouncementsLink.Room => Name(RoomHeld(id), r => r.Name, "Unknown room"),
            OldAnnouncementsLink.Event => Name(KeepOne($"event {id}", "an event", () => Ask(EventService, "NLEFILEAMIP", id), Event_, ReadEvent), e => e.Name, "Unknown event"),
            OldAnnouncementsLink.Club => Name(ClubHeld(id), c => c.Name, "Unknown club"),
            _ => Name(KeepOne($"invention {id}", "an invention", () => Ask(InventionService, "DNGMHJMANGP", id), Invention_, ReadInvention), i => i.Name, "Unknown invention"),
        };
    }

    private static string? Name<T>(OldPhotosHeld<T> held, Func<T, string> name, string without) => held.Items is { Count: > 0 } one ? name(one[0]) : held.Known ? without : null;
    private OldPhotosHeld<OldAnnouncementsThing> RoomHeld(long id) => KeepOne($"room {id}", "a room", () => Ask(RoomService, "GCDEEOBDKHA", id), Room_, ReadRoom);

    public string? Problem(long club, long id)
    {
        if (_deleted.Any(d => d.Id == id && (club == 0 || d.Club == club))) return "This announcement was deleted.";
        if (Known(club, id) is not null) return null;
        if (club > 0) return OneNews(club, id) is { Known: true } one ? one.Problem ?? Gone : null;
        return Subscriptions() is { Known: true } theirs && MyClubs() is { Known: true } ours ? theirs.Problem ?? ours.Problem ?? Gone : null;
    }

    public void Retry(long club, long id) => Renew(club > 0 ? $"news one {club} {id}" : "news");

    public void MarkRead(OldAnnouncement news)
    {
        if (!IsUnread(news.Club, news.Id)) return;
        _readTo[news.Club] = news.Id;
        Send("marking as read", () => Ask(ClubService, "NEAJDAOHHLL", news.Club, news.Id), (_, _) => { });
    }

    // ── Writing ──

    public long MySubscribers => SubscribersHeld().Items?.FirstOrDefault() ?? 0;

    public IReadOnlyList<OldAnnouncementsAudience>? Audiences
    {
        get
        {
            var subscribers = SubscribersHeld();
            var clubs = KeepAll("my clubs", "my clubs", () => Ask(ClubService, "CKPGDOGLMOC"), Club_, ReadClub);
            if (!subscribers.Known || !clubs.Known) return null;
            // The list has those too that I only asked to join, and doesn't say what I may do.
            var mine = (clubs.Items ?? new()).Where(c => c.Id != MySubscribers && !c.ForCreator).Select(c => (Club: c, Rights: RightsHeld(c.Id))).ToList();
            if (mine.Any(c => !c.Rights.Known) && Now - clubs.Came < RightsPatience) return null;
            var to = mine.Where(c => c.Rights.Items?.FirstOrDefault()?.MayAnnounce == true).Select(c => new OldAnnouncementsAudience(c.Club.Id, c.Club.Name, Count(c.Club.Members, "member"), c.Club.Picture)).ToList();
            if (MySubscribers is > 0 and var own) to.Insert(0, new(own, "My Subscribers", "Everyone who subscribed to you", OldPlayers.Find(Me)?.Picture));
            return to;
        }
    }

    public string? NoWriting => _noWriting.Get(Now, () => Or("chat", "", () =>
        OldGame.Static("PlatformManager", "get_Instance") is { } platform && OldGame.Get(platform, "ChatAllowed") is false ? "Chat is turned off for this account, so it can't write announcements." : "")) is { Length: > 0 } why ? why : null;

    /// <summary>One's own first; with words, everyone's.</summary>
    public OldAnnouncementsThings? Things(OldAnnouncementsLink kind, string search)
    {
        const int byStart = 0, byMembers = 0;
        var look = search.Length > 0;
        switch (kind)
        {
            case OldAnnouncementsLink.Room:
                return Show(look ? KeepAll("rooms " + search, "rooms found", () => Ask(RoomService, "MOBJJDBNBMF", search, 0, PerPart), Room_, ReadRoom, "IReadOnlyList")
                    : KeepAll("rooms", "my rooms", () => Ask(RoomService, "OMFEPJHBKBC"), Room_, ReadRoom, "IReadOnlyList"), r => r);
            case OldAnnouncementsLink.Event:
                return Show(look ? KeepAll("events " + search, "events found", () => Ask(EventService, "MCNHGNLEFPM", search, byStart, None(OldGame.Type("BJBLPLKMLBE"))), Event_, ReadEvent)
                    : KeepAll("events", "my events", () => Ask(EventService, "KICMJAJDBPA"), Event_, ReadEvent),
                    e => new(Id(e.Id), e.Name, When(e), e.Picture ?? (e.Room > 0 ? RoomHeld(e.Room).Items?.FirstOrDefault()?.Picture : null)),
                    all => all.Where(e => e.End > DateTime.Now).OrderBy(e => e.Start), DateTime.Now.ToString("HHmm", Words));
            case OldAnnouncementsLink.Club:
                static OldAnnouncementsThing ClubThing(Club c) => new(Id(c.Id), c.Name, Count(c.Members, "member"), c.Picture);
                if (!look) return Show(KeepAll("my clubs", "my clubs", () => Ask(ClubService, "CKPGDOGLMOC"), Club_, ReadClub), ClubThing, all => all.Where(c => !c.ForCreator));
                return Show(Keep<Club>("clubs " + search, "clubs found", _ => Ask(ClubService, "MDFDOKEJIIM", search, null, byMembers, Some(PerPart), null),
                    answer => (answer.As(OldGame.Type("EEMELNLCJJF")) is { } found ? OldGame.Items(OldGame.Call(found, "ECCONHBEGHN")).Select(ReadClub).ToList() : new(), null)), ClubThing, all => all.Where(c => c.Public));
            case OldAnnouncementsLink.Invention:
                return Show(look ? KeepAll("inventions " + search, "inventions found", () => Ask(InventionService, "CLLFIPCIKCB", search, 0, PerPart), Invention_, ReadInvention)
                    : KeepAll("inventions", "my inventions", () => Ask(InventionService, "MJEJKIAELLN"), Invention_, ReadInvention), i => i);
            case OldAnnouncementsLink.Player:
                return look ? Show(KeepAll("players " + search, "players found", () => Ask(People, "FNMEIKBJNGJ", search), Person_, it => PersonThing(OldPlayers.From(it))), p => p) : Friends();
            default: return Photos();
        }
    }

    private static OldAnnouncementsThings? Show<R>(OldPhotosHeld<R> held, Func<R, OldAnnouncementsThing> dress, Func<IEnumerable<R>, IEnumerable<R>>? arrange = null, string order = "")
    {
        if (held.Items is null) return held.Problem is { } why ? new() { Problem = why, Retry = held.Again } : null;
        var items = held.Arranged(order, arrange ?? (all => all));
        return new() { Items = new OldPhotosShown<OldAnnouncementsThing>(items.Count, i => dress(items[i])) };
    }

    private static OldAnnouncementsThing PersonThing(OldPlayer p) => new(Id(p.Id), p.Name, "@" + p.Username, p.Picture);

    private OldAnnouncementsThings? Friends()
    {
        const int friends = 1, byName = 8;
        var model = Models.Need("friends", "RRUI.Data.AccountListModel", it =>
        {
            foreach (var also in new[] { "includeJuniors", "includeOffline", "includeLocalPlayerPartyMembers" }) OldGame.Set(it, also, true);
            OldGame.Set(it, "sortCriteria", byName);
            // The source goes in last: that is what starts it.
            OldGame.Set(it, "Source", friends);
        });
        if (_friends.Get(Now, () => model.Shown()?.Select(OldPlayers.From).Where(p => p.Id != Me).Select(PersonThing).ToList()) is { } people) return new() { Items = people };
        return model.Failed ? new() { Problem = NotLoaded, Retry = () => Models.Forget("friends") } : null;
    }

    /// <summary>One's own, and those of the room one is in that everyone may see.</summary>
    private OldAnnouncementsThings? Photos()
    {
        var mine = MyShots();
        var here = SeesCreations && Here is > 0 and var room ? RoomShots(room, NewestFirst) : null;
        if (!mine.Known || here is { Known: false }) return null;
        if (mine.Problem is { } why && here?.Items is not { Count: > 0 }) return new() { Problem = why, Retry = mine.Again };
        return new()
        {
            Items = (mine.Items ?? new()).Concat(here?.Items?.Where(s => s.Access == Public) ?? Array.Empty<Shot>()).Where(s => s.Name.Length > 0).DistinctBy(s => s.Id)
                .Select(s => new OldAnnouncementsThing(Id(s.Id), Day(s.Taken), Count(s.Cheers, "cheer"), s.Name)).ToList(),
        };
    }

    private static string When(Happening e)
    {
        var now = DateTime.Now;
        if (e.Start <= now) return "Now";
        var time = e.Start.ToString("h:mm tt", Words);
        return (e.Start.Date - now.Date).Days switch { 0 => "Today, " + time, 1 => "Tomorrow, " + time, _ => e.Start.ToString("M/d/yyyy, ", Words) + time };
    }

    /// <summary>The game closes the watch, lets the player take one picture
    /// and opens the watch again, with the page that was on it.</summary>
    public void TakePhoto(Action<string?, string?> done)
    {
        object? texture = null;
        try
        {
            texture = Activator.CreateInstance(OldGame.Type("RecRoom.Utils.Image.ManagedTexture"), "Announcement Image", false)!;
            var nothing = OldGame.Type("JFMLIOGHDCC").GetMethod("EMGEGFCPMDM")!.GetParameters()[3].ParameterType;
            var promise = OldGame.Static("JFMLIOGHDCC", "EMGEGFCPMDM", texture, "Announcement Image", "Take a picture for your announcement!", Activator.CreateInstance(nothing))!;
            var (answer, until) = (new OldAnswer(promise), Now + PhotoSeconds);
            void Look(OldAnswer? came)
            {
                // Waiting ends sooner than some take to find the right angle.
                if (came is null && Now < until) { OldWaiting.Then(Ui, answer, Look); return; }
                LetGo(texture);
                var name = Or("the photo taken", null, () => came is { Failed: false } && OldGame.Field(promise, "KGFIMLECODA") is var text && text != IntPtr.Zero ? Il2CppInterop.Runtime.IL2CPP.Il2CppStringToManaged(text) : null);
                Or("the photo taken", 0, () => { done(string.IsNullOrEmpty(name) ? null : name, string.IsNullOrEmpty(name) ? "No photo was taken." : null); return 0; });
            }
            OldWaiting.Then(Ui, answer, Look);
        }
        catch (Exception ex)
        {
            Log("taking a photo", ex);
            LetGo(texture);
            done(null, "You can't take a photo here.");
        }
    }

    private void LetGo(object? texture) => Or("letting go of a photo", 0, () => { if (texture is not null) OldGame.Call(texture, "Dispose"); return 0; });

    public void Publish(OldAnnouncement news, Action<string?, string?> done)
    {
        var isNew = news.Id == 0;
        if (NoWriting is { } reason) { done(reason, null); return; }
        Send("an announcement", () =>
        {
            var request = Activator.CreateInstance(OldGame.Type("IKMMOCKDKAF+NFACBGLHIPC"))!;
            OldGame.Call(request, "DEOHNFKPNPL", news.Club);
            OldGame.Call(request, "NCMFODNJCFH", news.Id);
            OldGame.Call(request, "KNAPAOAAPKJ", news.Title);
            OldGame.Call(request, "ACFKIPGBOPE", news.Body);
            OldGame.Call(request, "CHJOPDPNDPE", news.Picture ?? DefaultPicture);
            OldGame.Call(request, "BANBOPENDOC", Leads(news));
            return isNew ? Ask("KPNCGDDBMHL", "JAHHBMCABNL", request, false, false, false) : Ask(ClubService, "GHFAFMKHLCN", request);
        }, (problem, answer) =>
        {
            if (problem is not null) { done(problem, null); return; }
            if (!isNew) Change(news.Club, news.Id, p => p with { News = p.News with { Title = news.Title, Body = news.Body, Picture = news.Picture } });
            Renew("news");
            if (!isNew || news.Link == OldAnnouncementsLink.None || answer?.Number is not (> 0 and var id)) { done(null, null); return; }
            // Not every server keeps what it leads to, and the writer should know.
            Send("reading it back", () => Ask(ClubService, "CFJBEPAEKMO", news.Club, id), (_, back) =>
                done(null, back is { Failed: false } && back.As(OldGame.Type(News_)) is { } it && ReadNews(it).News.Link == OldAnnouncementsLink.None ? "Announcement created, but the server didn't keep its button. Say in the message where to go." : null));
        });
    }

    /// <summary>What one leads to, in the game's words.</summary>
    private static object? Leads(OldAnnouncement news)
    {
        if (!TargetNames.TryGetValue(news.Link, out var name) || news.Target.Length == 0) return OldGame.Static(Meta_, "OJONNLHFKNA", 0, "{}");
        object target = news.Link != OldAnnouncementsLink.Code && long.TryParse(news.Target, out var number) ? number : news.Target;
        return OldGame.Static(Meta_, "OJONNLHFKNA", (int)news.Link, JsonSerializer.Serialize(new Dictionary<string, object> { [name] = target }));
    }

    private void Change(long club, long id, Func<Post, Post> change)
    {
        foreach (var held in Kept<Post>("news")) held.Change(all =>
        {
            for (var i = 0; i < all.Count; i++)
                if (all[i].News.Id == id && all[i].News.Club == club) all[i] = change(all[i]);
        });
    }

    public void Delete(OldAnnouncement news, Action<string?> done) => Do("deleting an announcement", done, () => Ask(ClubService, "GIAOINPGDOP", news.Club, news.Id), () =>
    {
        _deleted.Add((news.Club, news.Id));
        foreach (var held in Kept<Post>("news")) held.Change(all => all.RemoveAll(p => p.News.Id == news.Id && p.News.Club == news.Club));
    });

    public void CheerPhoto(string photo, Action<string?> done)
    {
        if (!long.TryParse(photo, out var id)) { done("This photo isn't there anymore."); return; }
        Do("cheering", done, () => Ask(ImageService, "BMMDHMCFPLD", id, true), () => _cheered.Add(id));
    }
}
