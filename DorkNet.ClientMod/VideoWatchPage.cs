// "Video" in the game's own watch menu.
//
// While a Remote Video Player (the Maker Pen gadget) stands in the room, the
// room's page in the watch gets a "Video" button. For the room's owners it
// opens a page to browse the server's Plex library and to control what the
// room's video players show. The controls work for any video, Plex or not;
// for Plex titles they also pick subtitles and sound for the room, line up
// what comes next and show whether everyone is at the same place (see
// VideoRoom). Others may browse too, if the server lets them, and suggest
// titles to the owners. Owners on PC also get a YouTube tab: search it, or
// paste a video's address (see YouTube).
//
// While something plays, "Now playing" is there for everyone: what's on, who
// is in sync, and how loud it is for them. Only the room's owners control it,
// unless they let everyone (room/control); who holds the gadget in Photon
// doesn't matter (see Plex.Take). The watch's audio settings get the same
// volume, next to the game's own.
//
// A game that runs with the old watch gets a page in that one's style instead,
// with the same things on it: see VideoOldWatchPage.
//
// How a page gets into the watch (2023-03-21):
//   • A page's address is a chain of routes, and RRUI.Navigation.RoutesConfig
//     maps a route's GUID to a prefab. Ours is a route of its own that opens
//     a page the game ships with, so history and Back work as on any page.
//   • RRUI.PageWrapper.Initialize gets every page's contents just before they
//     show. There ours swaps the page's body for its own copy (see WatchUi).
//     Contents are pooled: if the same ones come back for another route, the
//     original body is put back.
//   • Which view shows (a library, a show, a film) is part of the address.
//
// The library and its pictures come from api/plex/v1 on the game's server,
// through Plex, which also knows how to play something for the room.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DorkNet.ClientMod;

internal static partial class VideoWatchPage
{
    private const string PagePrefab = "951b161665112754bb590c8a4e3e190c"; // bars, tabs, search field, scrolling list
    private const string CardPrefab = "865af600a5fc6964a88950ed5124172b"; // (RoomCard)
    private const string ChipPrefab = "9939ffe48d9620343bb1e3c7d945a439"; // (ButtonChip)
    private static readonly Guid RouteId = new("6d3f0c52-8a41-4b7e-9c1d-52e7a90b3f16");
    private const string ViewKey = "DorkNetVideos";
    private const string InputsPrefab = "7344ba9ddca7645458d4e814b573dcd4"; // (RoomSettingsSubroomSettings): a slider and a drop-down field
    private const string AudioPage = "(Watch_Settings_Page_Audio_Tab)";
    private const string Controls = "controls", Recent = "recent", Continue = "continue", History = "history", Section = "section:", Entry = "item:";
    private const string Tube = "youtube", TubeSearch = "youtube-search:", Clip = "youtube:"; // the last one with an id

    private const float ScanSeconds = 1.5f, TypingSeconds = 0.4f, TubeTypingSeconds = 1.2f, RetrySeconds = 5f, TubeRetrySeconds = 15f, SuggestionSeconds = 10f, ControlSeconds = 3f;
    private const float PictureRetrySeconds = 30f;
    private const float KeepSeconds = 300f, KeepPlacesSeconds = 20f; // the latter for what tells how far someone got
    private const float PageWidth = 1920, BarHeight = 110, SearchHeight = 150;
    private const int MaxWords = 64, PageSize = 60, MaxDownloads = 6, MaxKeptPictures = 200;

    private static WatchUi? _ui;
    private static bool _triedEarly;
    private static object? _route;
    private static bool _off;

    private static readonly List<Page> Pages = new();
    private static readonly List<RoomPage> RoomPages = new();
    private static readonly List<AudioSettings> AudioPages = new();

    // The room, looked at while one of those pages is open.
    private static float _nextScan;
    private static bool _owns, _playing; // the room is ours; something is on
    private static readonly List<object> Players = new();
    private static object? _player; // the one being controlled

    // The library, kept a while so that Back is instant.
    private static List<(long Id, string Title)>? _libraries;
    private static bool _askingLibraries;
    private static float _askLibrariesAt;
    private static readonly Dictionary<string, Listing> Listings = new();
    private static bool _browsed; // the library was open to us
    private static bool? _anyToContinue; // null: not known yet
    private static readonly Dictionary<string, byte[]?> Pictures = new(); // null: there is none, or it didn't come
    private static readonly Dictionary<string, float> PictureRetry = new(); // when to ask for those again
    private static readonly Queue<string> PictureAge = new();
    private static readonly HashSet<string> Downloading = new();
    private static readonly Dictionary<string, string?> Titles = new(); // by Video Url; null: unknown

    private static int _suggestions; // waiting for the owner's answer
    private static float _askSuggestionsAt;

    // Whether the owners let everyone control what's on; null: this server
    // doesn't know such a thing.
    private static bool? _everyone;
    private static int _everyoneChanges;
    private static bool _askingControl;
    private static float _askControlAt;
    private static bool May => _owns || _everyone == true;

    private static string _notice = "";
    private static float _noticeUntil, _verifyAt;
    private static string? _verifyUrl;
    private static bool _starting;

    // ── Hooks ─────────────────────────────────────────────────────────────

    /// <summary>Harmony postfix on RRUI.PageWrapper.Initialize(contents,
    /// parent, route).</summary>
    public static void PageOpened_Postfix(object __0, object __2)
    {
        if (_off || __0 is null) return;
        try
        {
            if (Ui() is not { } ui) return;
            var contents = ui.GameObjectTransform.Invoke(__0, null)!;
            var ours = Pages.FirstOrDefault(p => WatchUi.Same(p.Contents, contents));
            if (ui.SameRoute(__2, _route))
            {
                if (ours is null) Pages.Add(new Page(ui, contents));
                return;
            }
            if (ours is not null)
            {
                Pages.Remove(ours);
                ours.Restore();
            }
            // Two pages with the same body: any room's, and the "This Room"
            // tab, which has no room of its own because it's always ours.
            var name = ui.Name(contents);
            if (name.StartsWith(AudioPage, StringComparison.Ordinal) && !AudioPages.Any(p => WatchUi.Same(p.Contents, contents)))
                AudioPages.Add(new AudioSettings(contents));
            var here = name.StartsWith("(ThisRoom_RoomDetails2.0)", StringComparison.Ordinal);
            if ((here || name.StartsWith("(RoomDetails2.0)", StringComparison.Ordinal))
                && !RoomPages.Any(p => WatchUi.Same(p.Contents, contents)))
                RoomPages.Add(new RoomPage(contents, here));
        }
        catch (Exception ex) { TurnOff("opening a page", ex); }
    }

    public static void Tick()
    {
        if (_off || (_ui ?? EarlyUi()) is not { } ui) return;
        try
        {
            Pages.RemoveAll(p => !ui.Alive(p.Contents));
            RoomPages.RemoveAll(p => !ui.Alive(p.Contents));
            AudioPages.RemoveAll(p => !ui.Alive(p.Contents));
            Loudnesses(ui);
            var page = Pages.FirstOrDefault(p => ui.Showing(p.Contents));
            var rooms = RoomPages.Where(p => ui.Showing(p.Contents)).ToList();
            foreach (var left in Pages.Where(p => p != page)) left.Rest();
            var now = Plex.Now(ui);
            var old = LookAtOldWatch(now);
            if (page is null && rooms.Count == 0 && !old)
            {
                (_nextScan, _askControlAt) = (0, 0); // look again as soon as one opens
                NewRoom(); // the next one may be in another
                return;
            }
            if (now >= _nextScan)
            {
                _nextScan = now + ScanSeconds;
                Scan(ui);
                foreach (var room in rooms) room.Update(ui);
            }
            if (_browsed && !Plex.Enabled) Forget(); // signed out, or no longer allowed
            _browsed = Plex.Enabled;
            CountSuggestions(ui, now);
            AskControl(ui, now);
            page?.Update(now);
            if (old) UpdateOldWatch(now);
        }
        catch (Exception ex) { TurnOff("updating the watch page", ex); }
    }

    private static void Loudnesses(WatchUi ui)
    {
        try
        {
            foreach (var audio in AudioPages.Where(p => ui.Showing(p.Contents))) audio.Update(ui);
        }
        catch (Exception ex) // no reason to give up the video page as well
        {
            AudioPages.Clear();
            Mod.Log.Warning($"[watch] can't add the video volume to the audio settings: {(ex.InnerException ?? ex).Message}");
        }
    }

    /// <summary>The old watch's pages don't come by PageOpened_Postfix, so
    /// this can't wait for one of the new watch's.</summary>
    private static WatchUi? EarlyUi()
    {
        if (_triedEarly) return null;
        _triedEarly = true;
        try { return Ui(early: true); }
        catch (Exception ex) // the first page of the new watch tries again
        {
            Mod.Log.Warning($"[watch] not ready yet: {(ex.InnerException ?? ex).Message}");
            return null;
        }
    }

    private static WatchUi? Ui(bool early = false)
    {
        if (_ui is not null) return _ui;
        var ui = new WatchUi(Mod.ResolveType);
        if (ui.Missing.Count > 0)
        {
            if (early) return null; // the game may still be loading its parts
            _off = true;
            Mod.Log.Warning($"[watch] off: this game version lacks {string.Join(", ", ui.Missing)}");
            return null;
        }
        _route = ui.NewRoute(RouteId);
        return _ui = ui;
    }

    private static void TurnOff(string doing, Exception ex)
    {
        _off = true;
        var cause = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
        Mod.Log.Warning($"[watch] off after an error {doing}: {cause.GetType().Name}: {cause.Message}");
        Mod.Log.Warning($"[watch] {ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains(nameof(VideoWatchPage)))?.Trim()}");
        foreach (var room in RoomPages)
            try { room.Hide(_ui!); }
            catch { /* the page is gone, and the button with it */ }
    }

    /// <summary>What the game calls back must not throw into it.</summary>
    private static Action Safe(Action what) => () =>
    {
        if (_off) return;
        try { what(); }
        catch (Exception ex) { TurnOff("handling a press", ex); }
    };

    private static void Go(WatchUi ui, object from, string view)
    {
        ui.Register(RouteId, "Videos", PagePrefab);
        ui.Open(from, _route!, ViewKey, view);
    }

    // ── The room's video players ──────────────────────────────────────────

    private static void Scan(WatchUi ui)
    {
        _owns = ui.OwnsRoom();
        Players.Clear();
        Players.AddRange(Plex.VideoPlayers(ui));
        _playing = Players.Any(p => Plex.Playback(ui, p) != 0);
        if (_player is not null && !ui.IsNull(_player) && Players.FirstOrDefault(p => WatchUi.Same(p, _player)) is { } same)
            _player = same;
        else _player = null;
        if (Players.Count == 0) return;

        // The same number for the same screen each time, and the nearest first.
        var places = Players.ToDictionary(p => p, p => ui.Position(ui.ComponentTransform.Invoke(p, null)!));
        Players.Sort((a, b) =>
        {
            var (x, y) = (places[a], places[b]);
            return x.X != y.X ? x.X.CompareTo(y.X) : x.Z != y.Z ? x.Z.CompareTo(y.Z) : x.Y.CompareTo(y.Y);
        });
        if (_player is not null) return;
        var me = ui.LocalPlayer.Invoke(null, null);
        var head = me is null || ui.IsNull(me) ? Vector3.Zero : ui.Read(ui.HeadPosition.Invoke(me, null)!);
        // One without a video is of no use to someone who can't start any.
        _player = Players.OrderBy(p => !_owns && Plex.Playback(ui, p) == 0).ThenBy(p => Vector3.Distance(places[p], head)).First();
    }

    /// <summary>How many suggestions wait for the owner; null without a page to show.</summary>
    internal static int? SuggestionsHere => AnythingToShow ? _suggestions : null;

    /// <summary>Whether the page would be of any use here.</summary>
    private static bool AnythingToShow => Players.Count > 0 && (_owns || _playing || Plex.Enabled);

    private static int PlayerNumber => Players.FindIndex(p => ReferenceEquals(p, _player)) + 1;

    private static void NextPlayer()
    {
        if (Players.Count == 0) return;
        _player = Players[PlayerNumber % Players.Count];
    }

    /// <summary>The game didn't let us change a video player.</summary>
    public static void Refused(Plex.Bindings b)
    {
        _verifyUrl = null;
        (_notice, _noticeUntil) = (NotAllowed, Plex.Now(b) + 5);
    }

    private const string NotAllowed = "The room didn't let you change this video player.";

    private static void AskControl(WatchUi ui, float now)
    {
        if (Players.Count == 0)
        {
            NewRoom(); // maybe another one next
            return;
        }
        if (_askingControl || now < _askControlAt) return;
        (_askingControl, _askControlAt) = (true, now + ControlSeconds);
        var changes = _everyoneChanges;
        Ask(ui, "room/control", null, answer =>
        {
            _askingControl = false;
            // One from before our own change would undo it on screen.
            if (answer is { } json && changes == _everyoneChanges)
                _everyone = json.TryGetProperty("Everyone", out var on) ? on.GetBoolean() : null;
        });
    }

    /// <summary>Forgets who may control, and an answer still on its way: it
    /// is about the room we were in.</summary>
    private static void NewRoom()
    {
        (_everyone, _askControlAt) = (null, 0);
        _everyoneChanges++;
    }

    private static void LetEveryone(WatchUi ui, bool on)
    {
        (_everyone, _everyoneChanges) = (on, _everyoneChanges + 1);
        Ask(ui, "room/control", new JsonObject { ["Everyone"] = on }.ToJsonString(), answer =>
        {
            _everyoneChanges++;
            _askControlAt = 0;
            if (answer is null) Say(ui, "The server didn't take that. Try again.");
        });
    }

    private static void Say(WatchUi ui, string text)
    {
        _notice = text;
        _noticeUntil = Plex.Now(ui) + 5;
    }

    private static void CountSuggestions(WatchUi ui, float now)
    {
        if (!_owns || Players.Count == 0) _suggestions = 0;
        else if (now >= _askSuggestionsAt)
        {
            _askSuggestionsAt = now + SuggestionSeconds;
            Ask(ui, "room/suggestions", null, answer =>
            {
                if (answer is { } json) _suggestions = json.TryGetProperty("Count", out var count) ? count.GetInt32() : 0;
            });
        }
    }

    /// <summary>A name with how many suggestions wait behind it.</summary>
    private static string WithSuggestions(string name) => _suggestions == 0 ? name : $"{name} ({_suggestions})";

    /// <summary>Whether we can start YouTube videos here.</summary>
    private static bool MayTube => _owns && YouTube.Here;

    private static void Start(WatchUi ui, Film film, double from)
    {
        if (_starting || _player is not { } player) return;
        _starting = true;
        var before = Plex.VideoUrl(ui, player);
        var (path, body) = film.Video is null ? ($"items/{film.Id}/play", "{}")
            : ("room/youtube", new JsonObject { ["Video"] = film.Video, ["Name"] = film.Title }.ToJsonString());
        Ask(ui, path, body, answer =>
        {
            _starting = false;
            if (ui.IsNull(player)) return;
            if (Plex.VideoUrl(ui, player) != before)
            {
                Say(ui, "Someone else just started a video here.");
                return;
            }
            if (answer is not { } json || json.GetProperty("Url").GetString() is not { Length: > 0 } url)
            {
                Say(ui, film.Video is null ? "Plex couldn't start this video." : "The server didn't start this video. Try again.");
                return;
            }
            Begin(ui, player, url, json.GetProperty("Title").GetString(), from);
        });
    }

    private static void Begin(WatchUi ui, object player, string url, string? title, double from = 0)
    {
        Titles[url] = title;
        Plex.Play(ui, player, url, from);
        _player = player;
        (_verifyUrl, _verifyAt) = (url, Plex.Now(ui) + VerifySeconds);
    }

    private const float VerifySeconds = 5; // after Plex.Take had its chance

    /// <summary>The server's own link on a player, or "" for any other video:
    /// those are none of its business.</summary>
    private static string LinkOf(string url) => IsTitle(url) || YouTube.IdOf(url) is not null ? url : "";
    private static bool IsTitle(string url) => url.StartsWith("plex/", StringComparison.Ordinal);

    /// <summary>What a Video Url is called; asks the server the first time.</summary>
    private static string TitleOf(WatchUi ui, string url)
    {
        if (YouTube.IdOf(url) is { } id && YouTube.Known(id) is { } video) return video.Title;
        if (Titles.TryGetValue(url, out var title)) return title ?? "Another video";
        Titles[url] = null;
        if (LinkOf(url).Length > 0)
            Ask(ui, "nowplaying", new JsonObject { ["VideoUrl"] = url }.ToJsonString(),
                answer => Titles[url] = answer?.GetProperty("Title").GetString());
        return "Another video";
    }

    /// <summary>Notices when the room refused our pick.</summary>
    private static void Verify(WatchUi ui, float now)
    {
        if (_verifyUrl is not { } expected || now < _verifyAt) return;
        _verifyUrl = null;
        if (_player is not { } player || ui.IsNull(player) || Plex.VideoUrl(ui, player) == expected) return;
        Mod.Log.Warning("[watch] the video player didn't take the pick (no permission to change it in this room?)");
        Say(ui, NotAllowed);
    }

    private static void PlayOrPause(WatchUi ui, object player)
    {
        if (VideoRoom.Waiting(player)) VideoRoom.StopWaiting(ui, player);
        else Plex.SetPlayback(ui, player, Plex.Playback(ui, player) == 2 ? 1 : 2);
    }

    /// <summary>What a held video waits for, or null.</summary>
    private static string? WaitingText(object player) =>
        !VideoRoom.Waiting(player) ? null
            : VideoRoom.WaitingFor(player) is var (ready, of) && of > 1 ? $"Loading, {ready} of {of} ready"
            : "Loading…";

    /// <summary>What's on, or what just went wrong.</summary>
    private static string Headline(WatchUi ui, float now, object player, string url) =>
        now < _noticeUntil ? _notice : _starting ? "Starting…" : NextText(player) ?? (url.Length == 0 ? "Nothing playing" : TitleOf(ui, url));

    private static string? NextText(object player) =>
        VideoRoom.NextUp(player) is var (title, seconds) ? $"Next in {seconds} s: {title}" : null;

    private static string Clock(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(@"h\:mm\:ss");
    private static string ShortClock(double seconds) => seconds >= 3600 ? Clock(seconds) : TimeSpan.FromSeconds(seconds).ToString(@"m\:ss");

    // ── The library ───────────────────────────────────────────────────────

    /// <param name="View">What a press opens.</param>
    /// <param name="Picture">Where its picture is, or null.</param>
    private sealed record Item(string View, string Title, string Detail, string? Picture);

    /// <param name="Video">A YouTube video's id; null for one of Plex.</param>
    private sealed record Film(string? Video, long Id, string Title, string Facts, string Summary, bool CanPlay, bool Wide, string? Picture, double Position);

    /// <summary>A YouTube video as far as we know it, or null.</summary>
    private static Film? FilmOf(string id)
    {
        var problem = YouTube.Look(id).Problem;
        if (YouTube.Known(id) is not { } video) return problem is null ? null : new(id, 0, "YouTube video", "", problem, false, true, null, 0);
        return new(id, 0, video.Title, FactsOf(video), problem ?? video.About, problem is null, true, Clip + id + ":large", 0);
    }

    private static string FactsOf(YouTube.Video video) =>
        string.Join(" · ", new[] { video.Channel, video.Seconds > 0 ? ShortClock(video.Seconds) : "" }.Where(f => f.Length > 0));

    /// <summary>What one view shows, as far as it's loaded.</summary>
    private sealed class Listing
    {
        public Listing(string address, float now) => (Address, Made) = (address, now);
        public readonly string Address; // a view, or "search:" and the words
        public readonly float Made;
        public string? Heading;
        public readonly List<Item> Items = new();
        public Film? Film;
        public float Used; // last on show
        public bool Wide, Loading, Failed, Opened;
        public int Total = -1; // not known yet
        public float RetryAt, Scroll;
        public bool Complete => Film is not null || Total >= 0 && Items.Count >= Total;
        public bool Old(float now) => now - Made >= (Film is not null || Address is Continue or History ? KeepPlacesSeconds : KeepSeconds);
    }

    private static void Ask(WatchUi ui, string path, string? body, Action<JsonElement?> done) =>
        Plex.Run(ui, path, body, answer => Safe(() => done(answer))());

    private static Listing Open(string address, float now)
    {
        if (Listings.TryGetValue(address, out var known) && !known.Old(now)) return known;
        foreach (var old in Listings.Where(l => l.Value.Old(now) && now - l.Value.Used > 1).Select(l => l.Key).ToList()) Listings.Remove(old);
        return Listings[address] = new Listing(address, now);
    }

    private static void Forget()
    {
        if (_libraries is null && Listings.Count == 0 && Pictures.Count == 0) return;
        (_libraries, _anyToContinue) = (null, null);
        Listings.Clear();
        Pictures.Clear();
        PictureRetry.Clear();
        PictureAge.Clear();
    }

    private static void LoadMore(WatchUi ui, Listing l, float now)
    {
        if (l.Loading || l.Complete || now < l.RetryAt) return;
        if (l.Address == Tube)
        {
            l.Total = 0; // it waits for words
            return;
        }
        if (l.Address.StartsWith(Clip, StringComparison.Ordinal))
        {
            l.Film = FilmOf(l.Address[Clip.Length..]);
            return;
        }
        l.Loading = true;
        if (l.Address.StartsWith(TubeSearch, StringComparison.Ordinal))
        {
            l.Wide = true;
            YouTube.Search(l.Address[TubeSearch.Length..], found => Safe(() =>
            {
                (l.Loading, l.Failed) = (false, found is null);
                l.RetryAt = Plex.Now(ui) + TubeRetrySeconds;
                if (found is null) return;
                l.Items.AddRange(found.Select(v => new Item(Clip + v.Id, v.Title, FactsOf(v), Clip + v.Id + ":small")));
                l.Total = l.Items.Count;
            })());
            return;
        }
        var item = l.Address.StartsWith(Entry, StringComparison.Ordinal) ? Id(l.Address, Entry) : 0;
        if (item != 0 && !l.Opened)
        {
            Ask(ui, $"items/{item}", null, answer =>
            {
                if (Failed(ui, l, answer) || answer is not { } json) return;
                l.Opened = true;
                l.Heading = json.GetProperty("Heading").GetString();
                if (json.GetProperty("Folder").GetBoolean()) return; // its contents are next
                var wide = json.GetProperty("Wide").GetBoolean();
                l.Film = new Film(null, item, Words(json, "Title"), Words(json, "Facts"), Words(json, "Summary"),
                    json.GetProperty("CanPlay").GetBoolean(), wide, json.GetProperty("Poster").GetBoolean() ? PictureOf(item, wide, large: true) : null,
                    json.TryGetProperty("Position", out var position) ? position.GetDouble() : 0);
            });
            return;
        }
        var part = $"offset={l.Items.Count}&count={PageSize}";
        var path = item != 0 ? $"items/{item}/children?{part}"
            : l.Address.StartsWith(Section, StringComparison.Ordinal) ? $"libraries/{Id(l.Address, Section)}/items?{part}"
            : l.Address.StartsWith("search:", StringComparison.Ordinal) ? "search?q=" + Uri.EscapeDataString(l.Address["search:".Length..])
            : l.Address; // Recent, Continue or History
        Ask(ui, path, null, answer =>
        {
            if (Failed(ui, l, answer) || answer is not { } json) return;
            if (!json.TryGetProperty("Items", out var items)) // a server without this list
            {
                l.Total = 0;
                return;
            }
            l.Wide = json.GetProperty("Wide").GetBoolean();
            var before = l.Items.Count;
            foreach (var i in items.EnumerateArray())
            {
                var id = i.GetProperty("Id").GetInt64();
                l.Items.Add(new Item(Entry + id, Words(i, "Title"), Words(i, "Detail"), i.GetProperty("Poster").GetBoolean() ? PictureOf(id, l.Wide, large: false) : null));
            }
            // Nothing new means the end, whatever the total says.
            l.Total = l.Items.Count == before || !path.Contains("offset=") ? l.Items.Count : json.GetProperty("Total").GetInt32();
        });
    }

    private static string PictureOf(long id, bool wide, bool large) =>
        $"items/{id}/image?wide={(wide ? "true" : "false")}&large={(large ? "true" : "false")}";

    /// <summary>Keeps an eye on whether there's something to continue.</summary>
    private static void LookForContinue(WatchUi ui, float now)
    {
        var l = Open(Continue, now);
        if (l.Complete) _anyToContinue = l.Items.Count > 0;
        else LoadMore(ui, l, now);
    }

    private static bool Failed(WatchUi ui, Listing l, JsonElement? answer)
    {
        l.Loading = false;
        l.Failed = answer is null;
        if (l.Failed) l.RetryAt = Plex.Now(ui) + RetrySeconds;
        return l.Failed;
    }

    private static string Words(JsonElement json, string name) => json.GetProperty(name).GetString() ?? "";
    private static long Id(string address, string kind) => long.TryParse(address.AsSpan(kind.Length), out var id) ? id : 0;

    private static void LoadLibraries(WatchUi ui, float now)
    {
        if (_libraries is not null || _askingLibraries || now < _askLibrariesAt) return;
        _askingLibraries = true;
        Ask(ui, "libraries", null, answer =>
        {
            _askingLibraries = false;
            _askLibrariesAt = Plex.Now(ui) + RetrySeconds;
            _libraries = answer?.EnumerateArray().Select(l => (l.GetProperty("Id").GetInt64(), Words(l, "Title"))).ToList();
        });
    }

    /// <summary>One of the game's picture frames, showing one of ours.</summary>
    private sealed class Frame
    {
        private readonly object _node;
        private string? _path;
        private object? _texture;
        private bool _used;

        public Frame(object node) => _node = node;

        /// <summary>Shown from the next updates on; until then, and for null,
        /// the frame's own pattern. The frame must be active the first time:
        /// it remembers its original look when it wakes up.</summary>
        public void Want(WatchUi ui, string? path)
        {
            if (_used && path == _path) return;
            (_used, _path) = (true, path);
            ui.NoPicture(_node);
            Free(ui);
        }

        /// <summary>One step on; true if it took a picture's worth of work.</summary>
        public bool Update(WatchUi ui)
        {
            if (_path is null || _texture is not null) return false;
            if (!Pictures.TryGetValue(_path, out var image))
            {
                Download(ui, _path);
                return false;
            }
            if (image is null)
            {
                if (Plex.Now(ui) >= PictureRetry.GetValueOrDefault(_path)) Download(ui, _path);
                return false;
            }
            _texture = ui.Picture(_node, image);
            return true;
        }

        public void Free(WatchUi ui)
        {
            if (_texture is not null && !ui.IsNull(_texture)) ui.Destroy.Invoke(null, new[] { _texture });
            _texture = null;
        }

        private static void Download(WatchUi ui, string path)
        {
            if (Downloading.Count >= MaxDownloads || !Downloading.Add(path)) return;
            void Fetch(Action<byte[]?> done)
            {
                if (!path.StartsWith(Clip, StringComparison.Ordinal)) Plex.Fetch(ui, path, done);
                else if (path[Clip.Length..].Split(':') is { Length: 2 } parts) YouTube.Picture(parts[0], parts[1] == "large", done);
            }
            Fetch(image =>
            {
                Downloading.Remove(path);
                if (!Pictures.ContainsKey(path)) PictureAge.Enqueue(path);
                Pictures[path] = image is { Length: > 0 } ? image : null;
                PictureRetry[path] = Plex.Now(ui) + PictureRetrySeconds;
                while (PictureAge.Count > MaxKeptPictures)
                {
                    var old = PictureAge.Dequeue();
                    Pictures.Remove(old);
                    PictureRetry.Remove(old);
                }
            });
        }
    }

    /// <summary>One of the page's tabs, copied to be a quiet button.</summary>
    private static object Quiet(WatchUi ui, object tab, object parent, string text, float height, Action press)
    {
        var made = ui.Duplicate(tab, parent);
        ui.Rename(made, "[ToggleChip] " + text);
        ui.Selected(made, false);
        return Button(ui, made, text, height, press);
    }

    private static object Button(WatchUi ui, object made, string text, float height, Action press)
    {
        ui.Wants(made, height: height, stretchX: 0, stretchY: 0);
        ui.Text(made, text);
        ui.Click(made, Safe(press));
        ui.Show(made, true);
        return made;
    }

    // ── What both watches say and do ──────────────────────────────────────
    // This page is for the new watch; the old one has its own, in
    // VideoOldWatchPage, which shows the same things.

    private const float InStep = 1; // seconds off that nobody notices across a room

    private static (string Text, bool Watching, bool InStep) Describe(JsonElement p, bool subtitles)
    {
        var drift = p.GetProperty("Drift").GetDouble();
        return Words(p, "State") switch
        {
            "loading" => ("Loading…", true, false),
            "buffering" => ("Buffering…", true, false),
            "failed" => ("Can't play it", true, false),
            "playing" or "paused" when Math.Abs(drift) >= InStep => ($"{Math.Abs(drift):0} s {(drift < 0 ? "behind" : "ahead")}", true, false),
            "playing" or "paused" => (subtitles && !p.GetProperty("AnyFormat").GetBoolean() ? "In sync, no subtitles" : "In sync", true, true),
            _ => ("Unknown", false, false),
        };
    }

    /// <summary>Everyone in the room with what they see, and that in short.</summary>
    private static (List<(string Name, string State)> People, string Facts) PeopleOf(JsonElement players, bool subtitles)
    {
        var people = new List<(string, string)>();
        var (watching, inStep, silent) = (0, 0, 0);
        foreach (var p in players.EnumerateArray())
        {
            var (text, following, together) = Describe(p, subtitles);
            if (following) watching++;
            else silent++;
            if (together) inStep++;
            people.Add((Words(p, "Name"), text));
        }
        return (people, (watching == 0 ? "Nobody is watching yet."
                : inStep < watching ? $"{inStep} of {watching} in sync."
                : watching == 1 ? "1 watching." : $"All {watching} in sync.")
            + (silent > 0 ? " Unknown: no PC mod." : ""));
    }

    /// <summary>What the library knows about what's on, as far as it's here
    /// yet and we may look.</summary>
    private static Film? FilmOn(WatchUi ui, float now, string url, Film? known)
    {
        if (YouTube.IdOf(url) is { } video) return YouTube.Here ? FilmOf(video) : null;
        // "plex/<id>-..."
        if (known is not null || !Plex.Enabled || !IsTitle(url) || !long.TryParse(url.AsSpan(5).ToString().Split('-')[0], out var id)) return known;
        var listing = Open(Entry + id, now);
        if (listing.Film is null) LoadMore(ui, listing, now);
        return listing.Film;
    }

    /// <summary>The name of what's on, and the line below it.</summary>
    private static (string Title, string Facts) WhatsOn(WatchUi ui, float now, object player, string url, Film? film)
    {
        var video = YouTube.IdOf(url);
        // An episode is called "show · number · name".
        var name = url.Length == 0 ? "Nothing is playing" : TitleOf(ui, url);
        var cut = film is { Wide: false } || video is not null ? -1 : name.IndexOf(" · ", StringComparison.Ordinal);
        return (cut < 0 ? name : name[..cut], now < _noticeUntil ? _notice
            : _starting ? "Starting…"
            : NextText(player) is { } next ? next
            : video is not null && !YouTube.Here ? YouTube.Unavailable
            : video is not null && film is { CanPlay: false } ? film.Summary
            : url.Length == 0 ? Plex.Enabled || MayTube ? "Pick something from the tabs above." : "The room can watch once someone picks a video."
            : cut >= 0 ? name[(cut + 3)..]
            : film?.Facts ?? "");
    }

    private static string PlayText(Film film, bool owner) =>
        !film.CanPlay ? "Can't be played"
        : !owner ? film.Video is null ? "Suggest for the room" : "Only owners can play this"
        : film.Position > 0 ? "Resume from " + ShortClock(film.Position) : "Play for the room";

    private static string PlayHint(Film film, bool owner, float now) =>
        now < _noticeUntil ? _notice
        : !owner ? "The room's owner decides what plays."
        : "Starts once everyone here has loaded it." + (film.Video is null ? "" : " YouTube videos play for players on PC only.");

    /// <summary>Why a list shows nothing, or "" when it does.</summary>
    private static string WhyEmpty(Listing l)
    {
        var tube = l.Address == Tube || l.Address.StartsWith(TubeSearch, StringComparison.Ordinal);
        return l is not { Items.Count: 0, Film: null } ? ""
            : l.Failed ? (tube ? "YouTube isn't answering. Trying again…" : "The video library isn't answering. Trying again…")
            : !l.Complete ? (tube ? "Searching…" : "Loading…")
            : l.Address == Tube ? "Search for a video, or paste its link."
            : tube || l.Address.StartsWith("search:", StringComparison.Ordinal) ? "Nothing found."
            : l.Address == History ? "What you watch shows up here." : "Nothing here yet.";
    }

    /// <summary>What can be done about something that plays later: the first
    /// button and the second, or null for none.</summary>
    private sealed record UpNextEntry(string Title, string Facts, string? Yes, Action OnYes, string? No, Action? OnNo);

    /// <summary>The next episode or the queue, and what others suggest for
    /// it. Only the room's owners change it.</summary>
    private static List<UpNextEntry> QueueOf(JsonElement json, JsonElement queue, Action playNow, Action<string, string> edit)
    {
        var entries = new List<UpNextEntry>();
        if (json.GetProperty("Next") is { ValueKind: JsonValueKind.Object } next && !next.GetProperty("Queued").GetBoolean())
            entries.Add(new(Words(next, "Title"), "Next episode", "Play now", playNow, null, null));
        var first = true;
        foreach (var q in queue.EnumerateArray())
        {
            var (id, title, by) = (Words(q, "Id"), Words(q, "Title"), Words(q, "By"));
            if (q.GetProperty("Suggested").GetBoolean())
                entries.Add(new(title, $"Suggested by {by}", "Add", () => edit(id, "accept"), "Dismiss", () => edit(id, "remove")));
            else
            {
                entries.Add(new(title, $"Added by {by}", first ? "Play now" : "Play next", first ? playNow : () => edit(id, "first"),
                    "Remove", () => edit(id, "remove")));
                first = false;
            }
        }
        return _owns ? entries : entries.Select(e => e with { Yes = null, No = null }).ToList();
    }

    /// <summary>Subtitles or sound for the room.</summary>
    private static void Choose(WatchUi ui, string url, string kind, long? id, Action answered) =>
        Ask(ui, "room/choose", new JsonObject { ["VideoUrl"] = url, ["Kind"] = kind, ["Track"] = id }.ToJsonString(), answer =>
        {
            if (answer is null) Say(ui, "The server didn't take that. Try again.");
            answered();
            VideoRoom.AskSoon();
        });

    /// <summary>The same place in another quality, for everyone.</summary>
    private static void Convert(WatchUi ui, string url, int kbps, Action answered)
    {
        var player = _player;
        Ask(ui, "room/quality", new JsonObject { ["VideoUrl"] = url, ["Kbps"] = kbps }.ToJsonString(), answer =>
        {
            answered();
            if (player is null || ui.IsNull(player) || Plex.VideoUrl(ui, player) != url) return;
            if (answer is not { } json || json.GetProperty("Url").GetString() is not { Length: > 0 } next)
            {
                Say(ui, "Plex can't convert this video right now.");
                return;
            }
            if (next == url) return;
            Titles[next] = Titles.GetValueOrDefault(url);
            Plex.Replace(ui, player, next);
            (_verifyUrl, _verifyAt) = (next, Plex.Now(ui) + VerifySeconds);
        });
    }

    /// <summary>What's up next, now.</summary>
    private static void PlayNext(WatchUi ui, string url, Action answered)
    {
        if (_starting || _player is not { } player) return;
        _starting = true;
        Ask(ui, "room/next", new JsonObject { ["VideoUrl"] = LinkOf(url), ["Now"] = true }.ToJsonString(), answer =>
        {
            _starting = false;
            if (ui.IsNull(player) || Plex.VideoUrl(ui, player) != url) return;
            if (answer is { } json && json.GetProperty("Url").GetString() is { Length: > 0 } next)
                Begin(ui, player, next, json.GetProperty("Title").GetString());
            else Say(ui, "That didn't start. Try again.");
            answered();
        });
    }

    /// <summary>For later; from anyone but an owner it's a suggestion.</summary>
    private static void Queue(WatchUi ui, Film film) =>
        Ask(ui, "room/queue", (film.Video is null ? new JsonObject { ["Title"] = film.Id }
            : new JsonObject { ["Video"] = film.Video, ["Name"] = film.Title }).ToJsonString(), answer =>
            Say(ui, answer?.GetProperty("Result").GetString() switch
            {
                "added" => "Added to the queue.",
                "suggested" => "Suggested. The room's owner sees it on their watch.",
                "there" => "It's already in the queue.",
                "full" => _owns ? "The queue is full." : "No more suggestions until the owner answers yours.",
                _ => "The server didn't take that. Try again.",
            }));

    // Plex takes two letters only.
    private static readonly (string Name, string Code)[] Languages =
    {
        ("English", "en"), ("Arabic", "ar"), ("Bulgarian", "bg"), ("Chinese", "zh"), ("Croatian", "hr"), ("Czech", "cs"),
        ("Danish", "da"), ("Dutch", "nl"), ("Finnish", "fi"), ("French", "fr"), ("German", "de"), ("Greek", "el"), ("Hebrew", "he"),
        ("Hindi", "hi"), ("Hungarian", "hu"), ("Indonesian", "id"), ("Italian", "it"), ("Japanese", "ja"), ("Korean", "ko"),
        ("Norwegian", "no"), ("Persian", "fa"), ("Polish", "pl"), ("Portuguese", "pt"), ("Romanian", "ro"), ("Russian", "ru"),
        ("Serbian", "sr"), ("Spanish", "es"), ("Swedish", "sv"), ("Thai", "th"), ("Turkish", "tr"), ("Ukrainian", "uk"), ("Vietnamese", "vi"),
    };
    private const string LastLanguage = "DorkNet.SubtitleLanguage"; // with the game's own settings
    private static string LanguageOf(string code) => Languages.FirstOrDefault(l => l.Code == code).Name ?? "new";

    private static readonly Dictionary<string, object> Icons = new(); // drawn once: they stay for good

    /// <summary>The game's icon of that name, or one from this shape, with smooth edges.</summary>
    private static object Draw(WatchUi ui, string name, Func<double, double, bool> inside)
    {
        if (Icons.TryGetValue(name, out var known) && !ui.IsNull(known)) return known;
        if (OldGameIcons.Cover(ui, name, 128) is { } copied) return Icons[name] = ui.NewIcon(copied, 128);
        const int size = 64, fine = 4;
        var coverage = new byte[size * size];
        for (var i = 0; i < coverage.Length; i++)
        {
            var hits = 0;
            for (var s = 0; s < fine * fine; s++)
                if (inside((i % size + (s % fine + 0.5) / fine) / size, (i / size + (s / fine + 0.5) / fine) / size)) hits++;
            coverage[i] = (byte)(hits * 255 / (fine * fine));
        }
        return Icons[name] = ui.NewIcon(coverage, size);
    }

    /// <summary>A slider that shows how far the video is and moves it, with
    /// the time so far and the length.</summary>
    private sealed class SeekBar
    {
        private readonly WatchUi _ui;
        private readonly object _slider, _at, _length;

        // Where we last put it, and where the user wants to be.
        private float _put, _aimUntil;
        private double _aim;

        public SeekBar(WatchUi ui, object slider, object at, object length) => (_ui, _slider, _at, _length) = (ui, slider, at, length);

        /// <summary>Follows the video, unless the user is moving it.</summary>
        public void Update(float now, object player, (double Position, double Duration, double FrameRate)? progress)
        {
            _ui.SliderUsable(_slider, progress is not null && May);
            if (progress is not var (at, length, _) || length <= 0)
            {
                _ui.SlideTo(_slider, _put = 0);
                _ui.Text(_at, WaitingText(player) ?? (Plex.Playback(_ui, player) == 0 ? "Stopped" : "Loading…"));
                _ui.Text(_length, "");
                return;
            }
            var value = _ui.SlidTo(_slider);
            if (_ui.Held(_slider))
            {
                _ui.Text(_at, Clock(value * length));
                return;
            }
            if (May && Math.Abs(value - _put) > 0.0001f)
            {
                _put = value;
                (_aim, _aimUntil) = (value * length, now + 3); // until the room has followed
                Plex.SeekTo(_ui, player, _aim);
            }
            if (now < _aimUntil && Math.Abs(at - _aim) > 3) at = _aim;
            else _aimUntil = 0;
            var shown = (float)Math.Clamp(at / length, 0, 1);
            // Whole seconds, so the watch isn't laid out again each frame.
            _ui.Text(_at, Plex.Playback(_ui, player) == 1 ? "Paused at " + Clock(at) : Clock(at));
            _ui.Text(_length, Clock(length));
            if (Math.Abs(shown - _put) * length < 0.5) return;
            _ui.SlideTo(_slider, shown);
            _put = _ui.SlidTo(_slider);
        }
    }

    // ── The button on the room's page ─────────────────────────────────────

    private sealed class RoomPage
    {
        public readonly object Contents;
        private readonly bool _alwaysHere;
        private object? _button;

        public RoomPage(object contents, bool alwaysHere) => (Contents, _alwaysHere) = (contents, alwaysHere);

        public void Update(WatchUi ui)
        {
            var show = AnythingToShow && (_alwaysHere || ui.ShowsThisRoom(Contents));
            if (!ui.Alive(_button))
            {
                if (!show || ui.TryFind(Contents, "[PanelHorizontal] EditButtons/[TextButton] Settings") is not { } settings) return;
                var button = _button = ui.Copy(settings, ui.Parent(settings), "[TextButton] Video", null, "Hideable");
                ui.Click(button, Safe(() =>
                {
                    if (!OpenOnOldWatch()) Go(ui, button, _playing ? Controls : Continue);
                }));
                ui.PlaceBefore(button, settings);
                Mod.Log.Msg("[watch] video player button added to the room's page");
            }
            if (show) ui.Text(_button!, WithSuggestions("Video"));
            ui.Show(_button!, show);
        }

        public void Hide(WatchUi ui)
        {
            if (ui.Alive(_button)) ui.Show(_button!, false);
        }
    }

    // ── Your own volume ───────────────────────────────────────────────────

    /// <summary>One of the game's sliders, set to VideoVolume.</summary>
    private sealed class Loudness
    {
        private readonly WatchUi _ui;
        private readonly object _slider;
        private readonly object? _number; // on the handle
        private float _put = -1;
        private int _shown = -1;

        public Loudness(WatchUi ui, object node)
        {
            (_ui, _slider, _number) = (ui, ui.Slider(node), ui.TryFind(node, "HandleValueText"));
            if (_number is not null) ui.Show(_number, true);
        }

        public void Update()
        {
            var value = _ui.SlidTo(_slider);
            if (_put >= 0 && Math.Abs(value - _put) > 0.0001f) VideoVolume.Set(_ui, _put = value);
            else if (_put < 0 || Math.Abs(VideoVolume.Own - value) > 0.0001f)
            {
                _ui.SlideTo(_slider, VideoVolume.Own);
                _put = _ui.SlidTo(_slider);
            }
            var percent = (int)MathF.Round(_put * 100);
            if (_number is null || percent == _shown) return;
            _ui.Text(_number, (_shown = percent).ToString());
        }
    }

    /// <summary>"Videos" among the volumes in the game's audio settings.</summary>
    private sealed class AudioSettings
    {
        public readonly object Contents;
        private object? _row;
        private Loudness? _loudness;
        private float _look;

        public AudioSettings(object contents) => Contents = contents;

        public void Update(WatchUi ui)
        {
            if (ui.Alive(_row))
            {
                _loudness!.Update();
                return;
            }
            // The game fills this page in a moment after it opens.
            var now = Plex.Now(ui);
            if (now < _look) return;
            _look = now + 0.25f;
            if (ui.TryFind(Contents, "VolumeSettingsInputs [PanelWithPaddingVertical]") is not { } rows
                || ui.TryFind(rows, "SFXVolume [Slider_Continuous_Compact]") is not { } like) return;
            var row = ui.Copy(like, rows, "VideoVolume [Slider_Continuous_Compact]", null, "Hideable");
            ui.Text(ui.Find(row, "[InputHeader] Header/[Text] Primary"), "Videos");
            _loudness = new Loudness(ui, row);
            ui.Show(row, true);
            _row = row;
            Mod.Log.Msg("[watch] video volume added to the audio settings");
        }
    }

    // ── The page ──────────────────────────────────────────────────────────

    private sealed class Page
    {
        public readonly object Contents;
        private readonly WatchUi _ui;
        private readonly string _name;
        private readonly object _original, _root, _body, _title, _tabs, _chips, _chip, _list, _view, _content, _search, _shadow, _message, _field;
        private readonly List<(object Node, string View)> _tabNodes = new();
        private (List<(long Id, string Title)>? Libraries, bool Controls, bool Continue, bool Tube) _tabsFor;

        // Made once the game has loaded the prefabs they come from.
        private object? _card, _film, _filmPicture, _filmTitle, _filmFacts, _filmPlay, _filmAgain, _filmQueue, _filmHint, _filmSummary;
        private Frame? _filmFrame;
        private Film? _shownFilm;
        private bool _filmForOwner;
        private Bar? _bar;
        private Remote? _remote;

        private readonly Dictionary<int, Tile> _tiles = new(); // by place in the listing
        private readonly Stack<Tile> _spare = new();
        private Listing? _listing;
        private bool _barShown;
        private float _height = -1, _typedAt;
        private string _typed = "", _words = "", _selected = "", _heading = "", _hint = "";
        private bool _inside; // a film's or show's page, which has no tabs
        private string? _said;

        public Page(WatchUi ui, object contents)
        {
            (_ui, Contents, _name) = (ui, contents, ui.Name(contents));
            _original = ui.Find(contents, "Root");
            _root = ui.Copy(_original, contents, "DorkNet videos", "[Bar_BackButton]", "RecyclingListTheme", "RecyclingListScrollRect");
            _body = ui.Find(_root, "Content");
            ui.Rename(contents, "DorkNet videos page");

            var bar = ui.Find(_root, "[PageBar]");
            _title = Stretch(ui, bar);
            _tabs = ui.Find(_root, "[ChipTabBarNonScrollable] DevDebugTools");
            _chips = ui.Find(_tabs, "Content - Put Chips Here");
            _chip = ui.Children(_chips).First();
            foreach (var chip in ui.Children(_chips).ToList()) ui.Show(chip, false);
            // Centred while they fit, scrolled when there are more.
            ui.AtLeast(_chips, PageWidth - 4);
            ui.Place(_chips, new(0, 0), new(0, 1), new(0, 1), new(0), new(PageWidth - 4, 0));
            ui.Fit(_chips, width: true);
            ui.Scroll(_tabs, ui.Find(_tabs, "Viewport"), _chips, horizontal: true);

            _list = ui.Find(_body, "[VerticalList]");
            ui.Fill(_list);
            var scroll = ui.Find(_list, "RecyclingListScrollRect - Put Spawner Controller Here");
            _view = ui.Find(scroll, "Viewport");
            // The debug page's own rows, if someone filled them in.
            foreach (var old in ui.Children(_view).ToList()) ui.Show(old, false);
            _content = ui.NewNode(_view, "DorkNet videos content");
            ui.Place(_content, new(0, 1), new(1, 1), new(0.5f, 1), new(0), new(0));
            ui.Scroll(scroll, _view, _content, horizontal: false);

            _message = ui.Find(_body, "[SectionNoResult]");
            ui.Show(ui.Find(_message, "[Icon]"), false);
            _shadow = ui.Find(_body, "[ScrollShadow]");
            _search = ui.Find(_body, "Floating Bar");
            ui.Show(ui.Find(_search, "Run Command Input"), false);
            ui.Show(ui.Find(_search, "Run Command Button"), false);
            _field = ui.Field(ui.Find(_search, "SearchBar/[InputField]"));

            ui.Show(_original, false);
            ui.Show(_root, true);
        }

        /// <summary>The title of a page bar, cut off where its buttons start.</summary>
        private static object Stretch(WatchUi ui, object bar)
        {
            var title = ui.Find(bar, "[Text] Title");
            ui.Show(ui.Find(ui.Parent(title), "Container"), false); // what pushed the buttons to the right
            ui.Wants(title, width: 0, stretchX: 1);
            ui.TextFit(title, wrap: false);
            return title;
        }

        /// <summary>Gives the contents back as they were.</summary>
        public void Restore()
        {
            foreach (var tile in _tiles.Values.Concat(_spare)) tile.Frame.Free(_ui);
            _filmFrame?.Free(_ui);
            _remote?.Free();
            _ui.Remove(_root);
            _ui.Show(_original, true);
            _ui.Rename(Contents, _name);
        }

        public void Update(float now)
        {
            if (_ui.OpenedWith(Contents, _route!, ViewKey) is not { } view) return;
            if (!Finish()) return;
            var clip = view.StartsWith(Clip, StringComparison.Ordinal);
            var inside = _inside = clip || view.StartsWith(Entry, StringComparison.Ordinal);
            var watching = Players.Count > 0 && (_owns || _playing);
            var browse = Players.Count > 0 && (Plex.Enabled && !clip || MayTube);
            var remote = watching && (view == Controls || !browse);
            if (browse && Plex.Enabled && !inside) LookForContinue(_ui, now);
            if (!inside && (view.Length == 0 || view == Continue || view == Controls && !remote || view == Tube && !MayTube || view != Tube && !Plex.Enabled))
                view = remote ? Controls : !Plex.Enabled ? Tube : _anyToContinue == false ? Recent : Continue;

            // The part of the page that depends on where we are.
            if (browse && Plex.Enabled) LoadLibraries(_ui, now);
            Tabs(browse && !inside, view, watching);
            _ui.Show(_search, browse && !inside && !remote);
            _ui.Show(_shadow, browse && !inside && !remote);
            var hint = view == Tube ? "Search YouTube or paste a link" : "Search films and shows";
            if (hint != _hint) _ui.FieldHint(_field, _hint = hint);
            var bar = watching && !remote;
            if (_barShown != bar)
            {
                _barShown = bar;
                _ui.Show(_bar!.Node, bar);
                _ui.Fill(_list, bottom: bar ? BarHeight : 0);
            }
            Verify(_ui, now);
            if (bar) _bar!.Update(now);

            var typed = inside ? _typed : _ui.FieldText(_field).Trim();
            if (typed != _typed) (_typed, _typedAt) = (typed, now);
            if (now - _typedAt >= (view == Tube ? TubeTypingSeconds : TypingSeconds)) _words = _typed.Length >= 2 ? _typed : "";
            var address = inside || _words.Length == 0 ? view : view == Tube ? TubeSearch + _words
                : "search:" + (_words.Length > MaxWords ? _words[..MaxWords] : _words);

            if (!browse || remote) Switch(null);
            else if (_listing?.Address != address || !Listings.TryGetValue(address, out var latest)) Switch(Open(address, now));
            else if (latest != _listing && latest.Complete && !latest.Items.SequenceEqual(_listing.Items))
            {
                latest.Scroll = _listing.Scroll; // the same list, asked for again
                Switch(latest);
            }
            if (_listing is { } l)
            {
                l.Used = now;
                // More about it comes in while it's open.
                if (clip && FilmOf(view[Clip.Length..]) is { } known && known != l.Film) l.Film = known;
                if (!l.Complete && (l.Items.Count == 0 || NearEnd(l))) LoadMore(_ui, l, now);
                Details(l.Film, now, _owns);
                if (l.Film is null) Grid(l, !inside);
                l.Scroll = _ui.PositionOf(_content).Y;
            }
            if (remote != _remote!.Shown)
            {
                _ui.Show(_remote.Node, _remote.Shown = remote);
                if (remote) _ui.MoveTo(_content, new(0));
            }
            if (remote)
            {
                _remote.Update(now);
                Height(_remote.Height);
                if (_remote.Reveal is var (from, to))
                {
                    // All of an opened list, or as much as fits below its field.
                    _remote.Reveal = null;
                    var at = _ui.PositionOf(_content).Y;
                    _ui.MoveTo(_content, new(0, Math.Max(at, Math.Min(from - 20, to + 50 - _ui.SizeOf(_view).Height))));
                }
            }
            var heading = _listing?.Heading ?? (remote ? "Now playing" : "Videos");
            if (heading != _heading) _ui.Text(_title, _heading = heading);
            Message(Players.Count == 0 ? "There is no video player in this room."
                : !watching && !browse ? "Nothing is playing. Only this room's owners can start a video."
                : remote ? ""
                : _listing is { } shown ? WhyEmpty(shown) : "");

            // A few pictures each frame, so scrolling stays smooth.
            var work = 0;
            foreach (var tile in _tiles.Values)
                if (tile.Frame.Update(_ui) && ++work == 2) break;
            if (_shownFilm is not null) _filmFrame!.Update(_ui);
        }

        private void Message(string text)
        {
            if (text == _said) return;
            _said = text;
            _ui.Show(_message, text.Length > 0);
            if (text.Length > 0) _ui.Text(_message, text);
        }

        /// <summary>While another page shows: lets go of the pictures.</summary>
        public void Rest() => Switch(null);

        private void Switch(Listing? listing)
        {
            if (ReferenceEquals(_listing, listing)) return;
            _listing = listing;
            foreach (var tile in _tiles.Values) _spare.Push(tile.Hide());
            _tiles.Clear();
            Details(null, 0, false);
            _height = -1;
            if (listing is null) return;
            if (listing.Items.Count > 0) Height(GridHeight(listing, !listing.Address.StartsWith(Entry, StringComparison.Ordinal))); // no clip has items
            _ui.MoveTo(_content, new(0, listing.Scroll));
        }

        private void Height(float height)
        {
            if (Math.Abs(height - _height) < 1) return;
            _height = height;
            _ui.Resize(_content, new(0, height));
        }

        /// <summary>The parts that need prefabs; false until those are there.</summary>
        private bool Finish()
        {
            if (_bar is not null) return true;
            // All of them, so they load together.
            var (card, chip, inputs) = (_ui.Prefab(CardPrefab), _ui.Prefab(ChipPrefab), _ui.Prefab(InputsPrefab));
            if (card is null || chip is null || inputs is null) return false;

            _card = _ui.Copy(card, _body, "[Card] to copy", null, "Hideable", "Highlight");
            _ui.Show(_ui.Find(_card, "[Icon] Secondary"), false);
            _ui.Show(_ui.Find(_card, "BadgeContainer"), false);

            _film = _ui.NewNode(_content, "Film");
            _ui.Place(_film, new(0, 1), new(1, 1), new(0.5f, 1), new(0), new(0));
            _ui.Row(_film, 60);
            _ui.Pad(_film, 120, 120, 50, 50);
            _ui.Fit(_film, width: false);
            _filmPicture = _ui.Copy(_ui.Find(card, "Image"), _film, "Picture");
            _ui.Show(_filmPicture, true);
            _filmFrame = new Frame(_filmPicture);
            var words = _ui.NewNode(_film, "Words");
            _ui.Column(words, 30);
            _ui.Wants(words, width: 0, stretchX: 1);
            var header = _ui.Copy(_ui.Find(_root, "[VerticalList]/[SectionHeader]"), words, "Header");
            _ui.Wants(header, stretchX: 1);
            _ui.Show(header, true);
            _ui.Show(_ui.Find(header, "[Text] Primary"), false);
            _filmFacts = _ui.Find(header, "[Text] Secondary");
            _ui.TextFit(_filmFacts, wrap: true);
            _filmTitle = _ui.Duplicate(_filmFacts, words);
            _ui.Rename(_filmTitle, "Title");
            _ui.TextSize(_filmTitle, WatchUi.Size.XL);
            _ui.Wants(_filmTitle, stretchX: 1);
            _ui.Show(_filmTitle, true);
            _ui.PlaceBefore(_filmTitle, header);
            var buttons = _ui.NewNode(words, "Buttons");
            _ui.Row(buttons, 20);
            _ui.Wants(buttons, height: FilmButtonHeight);
            _filmPlay = _ui.Copy(chip, buttons, "Play");
            _ui.WideChip(_filmPlay, 420, FilmButtonHeight);
            _ui.Click(_filmPlay, Safe(() =>
            {
                if (_shownFilm is not { CanPlay: true } film) return;
                if (_filmForOwner) Start(_ui, film, film.Position);
                else Queue(_ui, film);
            }));
            _ui.Show(_filmPlay, true);
            _filmAgain = Quiet(_ui, _chip, buttons, "Start over", FilmButtonHeight, () =>
            {
                if (_shownFilm is { CanPlay: true } film) Start(_ui, film, 0);
            });
            _filmQueue = Quiet(_ui, _chip, buttons, "Add to queue", FilmButtonHeight, () =>
            {
                if (_shownFilm is { CanPlay: true } film) Queue(_ui, film);
            });
            _filmHint = _ui.Duplicate(_filmFacts, words);
            _ui.Rename(_filmHint, "Hint");
            _ui.TextSize(_filmHint, WatchUi.Size.XS);
            _filmSummary = _ui.Duplicate(_filmFacts, words);
            _ui.Rename(_filmSummary, "Summary");
            _ui.Wants(_filmSummary, stretchX: 1);

            _ui.Show(_film, false);

            _remote = new Remote(_ui, _content, _filmFacts, _ui.Find(card, "Image"), chip, _chip, _ui.Find(inputs, "[SliderBase_Continuous]"),
                _ui.Find(inputs, "[DropDown]/Container - Put Input Here"));
            _bar = new Bar(_ui, _ui.Find(_root, "[PageBar]"), _body, chip, () =>
            {
                if (_inside) Go(_ui, Contents, Controls); // Back returns to the film
                else Turn(Controls);
            });
            Mod.Log.Msg("[watch] video page ready");
            return true;
        }

        // ── Tabs ──

        /// <summary>To another tab of this same page. Back leaves the page,
        /// like in the game's own menus.</summary>
        private void Turn(string view)
        {
            _ui.SetFieldText(_field, "");
            (_typed, _words) = ("", "");
            if (!_ui.Readdress(Contents, _route!, ViewKey, view)) Go(_ui, Contents, view);
        }

        private void Tabs(bool show, string view, bool controls)
        {
            // The library's names come first, or its tabs would push the others
            // aside a moment later.
            show &= Plex.Enabled && _libraries is not null || MayTube && (!Plex.Enabled || _askLibrariesAt > 0);
            _ui.Show(_tabs, show);
            if (!show) return;
            var wanted = (_libraries, controls, _anyToContinue == true, MayTube);
            if (_tabsFor != wanted)
            {
                _tabsFor = wanted;
                foreach (var (node, _) in _tabNodes) _ui.Remove(node);
                _tabNodes.Clear();
                var tabs = new List<(string Name, string View)>();
                if (_libraries is not null && _anyToContinue == true) tabs.Add(("Continue watching", Continue));
                if (_libraries is not null) tabs.Add(("History", History));
                if (controls) tabs.Add((NowPlaying, Controls));
                if (MayTube) tabs.Add(("YouTube", Tube));
                if (_libraries is not null)
                {
                    tabs.Add(("Recently added", Recent));
                    tabs.AddRange(_libraries.Select(l => (l.Title, Section + l.Id)));
                }
                foreach (var (name, at) in tabs)
                {
                    var tab = _ui.Duplicate(_chip, _chips);
                    _ui.Rename(tab, "[ToggleChip] " + name);
                    _ui.Text(tab, name);
                    _ui.Click(tab, Safe(() => Turn(at)));
                    _ui.Show(tab, true);
                    _tabNodes.Add((tab, at));
                }
                _selected = "";
            }
            if (_tabNodes.FirstOrDefault(t => t.View == Controls).Node is { } playing) _ui.Text(playing, WithSuggestions(NowPlaying));
            var selected = _words.Length > 0 && view != Tube ? "search" : view;
            if (selected == _selected) return;
            _selected = selected;
            foreach (var (node, at) in _tabNodes) _ui.Selected(node, at == selected);
        }

        // ── A grid of cards ──
        // Only those in view exist; they're reused while scrolling.

        private const float Margin = 121, RowGap = 38;

        private static (int Columns, float Width, float Height, float Gap) Shape(Listing l) =>
            l.Wide ? (4, 400, 320, 26) : (5, 305, 552, 38);

        private static float GridHeight(Listing l, bool search)
        {
            var (columns, _, height, _) = Shape(l);
            var rows = (l.Items.Count + columns - 1) / columns;
            return (search ? SearchHeight : 50) + rows * (height + RowGap) + 20;
        }

        private bool NearEnd(Listing l) =>
            l.Scroll + _ui.SizeOf(_view).Height * 2 > _height;

        private void Grid(Listing l, bool search)
        {
            if (l.Items.Count == 0) return;
            var (columns, width, height, gap) = Shape(l);
            var top = search ? SearchHeight : 50;
            Height(GridHeight(l, search));
            var (from, window) = (_ui.PositionOf(_content).Y - top, _ui.SizeOf(_view).Height);
            var first = Math.Max(0, (int)MathF.Floor(from / (height + RowGap)) - 1) * columns;
            var last = Math.Min(l.Items.Count, ((int)MathF.Floor((from + window) / (height + RowGap)) + 2) * columns);

            foreach (var i in _tiles.Keys.Where(i => i < first || i >= last).ToList())
            {
                _spare.Push(_tiles[i].Hide());
                _tiles.Remove(i);
            }
            var made = 0;
            for (var i = first; i < last; i++)
            {
                if (_tiles.ContainsKey(i)) continue;
                if (_spare.Count == 0 && ++made > 5) break; // the rest next frame
                var tile = _tiles[i] = _spare.Count > 0 ? _spare.Pop() : new Tile(_ui, _card!, _content);
                var place = new Vector2(Margin + i % columns * (width + gap), -top - i / columns * (height + RowGap));
                tile.Show(l.Items[i], place, new(width, height));
            }
        }

        // ── One film or episode ──

        private const float FilmButtonHeight = 96;

        private void Details(Film? film, float now, bool owner)
        {
            if (film is not null && _shownFilm is not null)
            {
                Height(_ui.SizeOf(_film!).Height);
                _ui.Text(_filmHint!, PlayHint(film, owner, now));
            }
            if (ReferenceEquals(film, _shownFilm) && owner == _filmForOwner) return;
            (_shownFilm, _filmForOwner) = (film, owner);
            if (_film is null) return;
            if (film is not null) _ui.Show(_film, true);
            _filmFrame!.Want(_ui, film?.Picture);
            if (film is null)
            {
                _ui.Show(_film, false);
                return;
            }
            _ui.Wants(_filmPicture!, film.Wide ? 720 : 400, film.Wide ? 405 : 600, stretchX: 0, stretchY: 0);
            _ui.Text(_filmTitle!, film.Title);
            _ui.Text(_filmFacts!, film.Facts);
            _ui.Text(_filmPlay!, PlayText(film, owner));
            _ui.Show(_filmAgain!, owner && film is { CanPlay: true, Position: > 0 });
            _ui.Show(_filmQueue!, owner && film.CanPlay);
            _ui.Usable(_filmPlay!, film.CanPlay && (owner || film.Video is null));
            _ui.Show(_filmHint!, film.CanPlay);
            _ui.Show(_filmSummary!, film.Summary.Length > 0);
            _ui.Text(_filmSummary!, film.Summary);
        }

    }

    private const string NowPlaying = "Now playing";

    private sealed class Tile
    {
        public readonly Frame Frame;
        private readonly WatchUi _ui;
        private readonly object _node, _title, _detail;
        private Item? _item;

        public Tile(WatchUi ui, object card, object parent)
        {
            _ui = ui;
            _node = ui.Duplicate(card, parent);
            ui.Rename(_node, "[Card] Video");
            _title = ui.Find(_node, "[Text] Primary");
            _detail = ui.Find(_node, "[Text] Secondary");
            ui.AnyHeight(_title);
            ui.AnyHeight(_detail);
            Frame = new Frame(_node);
            ui.Click(_node, Safe(() =>
            {
                if (_item is { } item) Go(ui, _node, item.View);
            }));
        }

        public void Show(Item item, Vector2 place, Vector2 size)
        {
            _item = item;
            _ui.Place(_node, new(0, 1), new(0, 1), new(0, 1), place, size);
            _ui.Text(_title, item.Title);
            _ui.Text(_detail, item.Detail);
            _ui.Show(_node, true);
            Frame.Want(_ui, item.Picture);
        }

        public Tile Hide()
        {
            _item = null;
            Frame.Want(_ui, null);
            _ui.Show(_node, false);
            return this;
        }
    }

    /// <summary>What's on the chosen screen, and its controls.</summary>
    private sealed class Bar
    {
        public readonly object Node;
        private readonly WatchUi _ui;
        private readonly object _title, _time, _more, _screen, _back, _forward, _pause, _stop, _playIcon, _pauseIcon;
        private float _next;
        private bool _playing;

        public Bar(WatchUi ui, object pageBar, object parent, object chip, Action more)
        {
            _ui = ui;
            Node = ui.Copy(pageBar, parent, "Now playing");
            ui.Place(Node, new(0, 0), new(1, 0), new(0.5f, 0), new(0), new(0, BarHeight));
            var goBack = ui.Find(Node, "[Bar_BackButton]");
            ui.Show(goBack, false);
            ui.Remove(goBack);
            _title = ui.Find(Node, "[Text] Title");
            ui.TextSize(_title, WatchUi.Size.M);
            var actions = ui.Find(Node, "Actions");

            _time = ui.Duplicate(_title, actions);
            ui.Wants(_time, width: 330);
            ui.TextSize(_time, WatchUi.Size.S);
            ui.Show(_time, true);

            object Chip(string text, Action press)
            {
                var made = ui.Copy(chip, actions, "[ButtonChip] " + text);
                ui.Text(made, text);
                ui.Click(made, Safe(press));
                ui.Show(made, true);
                return made;
            }
            object IconButton(string name, Action press)
            {
                var made = ui.Duplicate(ui.Find(actions, "[IconButton]_Search"), actions);
                ui.Rename(made, "[IconButton]_" + name);
                ui.Click(made, Safe(press));
                ui.Show(made, true);
                return made;
            }

            _more = Chip("Controls", more);
            _screen = Chip("Screen", () => { NextPlayer(); _next = 0; });
            _back = Chip("-30 s", () => Do(p => Plex.Seek(ui, p, -30)));
            _pause = IconButton("Pause", () => Do(p => PlayOrPause(ui, p)));
            _forward = Chip("+30 s", () => Do(p => Plex.Seek(ui, p, 30)));
            _stop = IconButton("Stop", () => Do(p => Plex.SetPlayback(ui, p, 0)));

            _playIcon = Draw(ui, "play", (x, y) => x > 0.26 && x < 0.84 && Math.Abs(y - 0.5) < (0.84 - x) * 0.6);
            _pauseIcon = Draw(ui, "pause", (x, y) => y > 0.2 && y < 0.8 && (x > 0.26 && x < 0.42 || x > 0.58 && x < 0.74));
            ui.Icon(ui.Find(_stop, "Icon - Change Icon Here"), Draw(ui, "stop", (x, y) => x > 0.24 && x < 0.76 && y > 0.24 && y < 0.76));
            ui.Icon(ui.Find(_pause, "Icon - Change Icon Here"), _playIcon);
        }

        private void Do(Action<object> what)
        {
            if (_player is not { } player || _ui.IsNull(player)) return;
            what(player);
            _next = 0;
        }

        public void Update(float now)
        {
            if (now < _next || _player is not { } player || _ui.IsNull(player)) return;
            _next = now + 0.25f;
            var url = Plex.VideoUrl(_ui, player);
            var state = Plex.Playback(_ui, player);
            _ui.Text(_title, Headline(_ui, now, player, url));
            var progress = state == 0 || VideoRoom.Waiting(player) ? null : Plex.Progress(_ui, player);
            _ui.Text(_time, progress is var (at, length, _) ? $"{Clock(at)} / {Clock(length)}"
                : url.Length == 0 ? "" : state == 0 ? "Stopped" : WaitingText(player) ?? "Loading…");
            _ui.Text(_more, May ? "Controls" : NowPlaying);
            foreach (var control in new[] { _back, _pause, _forward }) _ui.Show(control, May);
            _ui.Show(_stop, _owns);
            _ui.Usable(_back, progress is not null);
            _ui.Usable(_forward, progress is not null);
            _ui.Usable(_pause, url.Length > 0);
            _ui.Usable(_stop, state != 0);
            _ui.Show(_screen, Players.Count > 1);
            if (Players.Count > 1)
                _ui.Text(_screen, $"Screen {PlayerNumber} of {Players.Count}");
            if (_playing == (state == 2)) return;
            _playing = state == 2;
            _ui.Icon(_ui.Find(_pause, "Icon - Change Icon Here"), _playing ? _pauseIcon : _playIcon);
        }
    }

    /// <summary>The "Now playing" view. What's on comes first, large, with
    /// its picture, the seek bar and one main button; below it what the room
    /// shares: subtitles, sound and what comes next on the left, the people on
    /// the right.
    /// </summary>
    private sealed class Remote
    {
        private const float Side = 90, Width = PageWidth - 2 * Side, Gap = 20;
        private const float Top = 44, PictureHeight = 351, PictureGap = 56, Below = Top + PictureHeight + 56;
        private const float ChipHeight = 70, MainHeight = 90, MainWidth = 270, ShareWidth = 500;
        private const float TracksWidth = 1020, NameWidth = 240, FieldHeight = 84, FieldGap = 18;
        private const float PeopleWidth = Width - TracksWidth - 90, StateWidth = 330, RowHeight = 54;
        private const float AskSeconds = 2, RetryViewSeconds = 10;

        public readonly object Node;
        public bool Shown;

        public (float From, float To)? Reveal; // a part of it to scroll to

        /// <summary>How much of the page it takes.</summary>
        public float Height => Below + Math.Max(_leftHeight, _ui.SizeOf(_people).Height) + 50;

        private readonly WatchUi _ui;
        private readonly object _word, _picture, _panel, _title, _facts, _at, _length, _play, _stop, _screen;
        private readonly object _buttons, _whose; // one or the other
        private readonly object[] _transport, _jumps;
        private readonly Frame _frame;
        private readonly object _menuArea, _stats, _light, _share, _volumeName, _volume, _people, _peopleFacts, _sync, _rows;
        private readonly Loudness _loudness;
        private readonly SubtitleMenu _subtitles;
        private readonly Menu _sounds, _quality;
        private readonly object _problem; // with the subtitles
        private readonly Menu[] _menus;
        private readonly UpNext _upNext;
        private float _leftHeight;
        private readonly List<(object Name, object State)> _rowNodes = new();
        private Film? _film; // what's on, when the library knows it
        private float _pictureWidth = -1;

        private readonly SeekBar _seek;
        private float _next;

        // The room, as the server last told.
        private string _roomFor = "";
        private float _askAt;
        private bool _asking, _may;

        public Remote(WatchUi ui, object parent, object word, object picture, object chip, object toggle, object slider, object dropDown)
        {
            (_ui, _word) = (ui, word);
            Node = ui.NewNode(parent, "Now playing");
            ui.Place(Node, new(0, 1), new(1, 1), new(0.5f, 1), new(0), new(0));

            _picture = ui.Copy(picture, Node, "Picture");
            _frame = new Frame(_picture);

            _panel = ui.NewNode(Node, "What's on");
            _title = Word(_panel, "Title", WatchUi.Size.XL);
            Across(_title, 0, 70, right: 300);
            _facts = Word(_panel, "Facts", WatchUi.Size.S);
            Across(_facts, 74, 46);

            var seek = ui.Copy(slider, _panel, "Seek");
            Across(seek, 142, 60);
            _at = Word(_panel, "Position", WatchUi.Size.S);
            Across(_at, 204, 44, right: 170);
            _length = Word(_panel, "Length", WatchUi.Size.S);
            ui.Place(_length, new(1, 1), new(1, 1), new(1, 1), new(0, -204), new(125, 44));
            _seek = new SeekBar(ui, ui.Slider(seek), _at, _length);

            object Quiet(object to, string text, Action press) => VideoWatchPage.Quiet(ui, toggle, to, text, MainHeight, press);

            var buttons = _buttons = ui.NewNode(_panel, "Buttons");
            Across(buttons, PictureHeight - MainHeight, MainHeight);
            ui.Row(buttons, Gap);
            var again = Quiet(buttons, "Start over", () => Do(p => Plex.SeekTo(ui, p, 0)));
            var back = Quiet(buttons, "-30 s", () => Do(p => Plex.Seek(ui, p, -30)));
            _play = Button(ui, ui.Copy(chip, buttons, "[ButtonChip] Play"), "Play", MainHeight, () => Do(p => PlayOrPause(ui, p)));
            ui.WideChip(_play, MainWidth, MainHeight);
            var on = Quiet(buttons, "+30 s", () => Do(p => Plex.Seek(ui, p, 30)));
            _stop = Quiet(buttons, "Stop", () => Do(p => Plex.SetPlayback(ui, p, 0)));
            _jumps = new[] { again, back, on };
            _transport = new[] { seek, _at, _length };
            _whose = Word(_panel, "Whose", WatchUi.Size.S);
            Across(_whose, PictureHeight - MainHeight + 20, 50);
            ui.Text(_whose, "Only this room's owners control the video.");

            _screen = Quiet(_panel, "Screen", () => { NextPlayer(); _next = 0; });
            ui.Place(_screen, new(1, 1), new(1, 1), new(1, 1), new(0), new(280, ChipHeight));

            _menuArea = ui.NewNode(Node, "Choices");
            ui.Place(_menuArea, new(0, 1), new(0, 1), new(0, 1), new(Side, -Below), new(TracksWidth, 0));
            _stats = Quiet(_menuArea, "Stats for nerds", () => { MpvScreens.ShowStats = !MpvScreens.ShowStats; _next = 0; });
            _light = Quiet(_menuArea, "Light up the room", () => { VideoLight.Set(ui, !VideoLight.On); _next = 0; });
            _share = Quiet(_menuArea, "Everyone can control", () => { LetEveryone(ui, _everyone != true); _next = 0; });
            _volumeName = Word(_menuArea, "Volume", WatchUi.Size.S);
            ui.Text(_volumeName, "Your volume");
            _volume = ui.Copy(slider, _menuArea, "Your volume");
            _loudness = new Loudness(ui, _volume);
            ui.Show(_volume, true);
            _subtitles = new SubtitleMenu(this, dropDown, toggle, id => Choose(ui, _roomFor, "subtitles", id, Answered));
            _problem = Word(_menuArea, "Problem", WatchUi.Size.XS);
            _sounds = new Menu(this, dropDown, "Sound", id => Choose(ui, _roomFor, "sound", id, Answered));
            _quality = new Menu(this, dropDown, "Quality", id => Convert(ui, _roomFor, (int)(id ?? 0), Answered));
            _menus = new[] { _subtitles, _sounds, _quality };
            _upNext = new UpNext(this, toggle);

            _people = ui.NewNode(Node, "People");
            ui.Place(_people, new(1, 1), new(1, 1), new(1, 1), new(-Side, -Below), new(PeopleWidth, 0));
            ui.Column(_people, 14);
            ui.Fit(_people, width: false);
            var top = ui.NewNode(_people, "Top");
            ui.Row(top, Gap);
            var name = Word(top, "Title", WatchUi.Size.M);
            ui.Wants(name, height: ChipHeight, width: 0, stretchX: 1);
            ui.Text(name, "In this room");
            _sync = Quiet(top, "Sync everyone", () => Do(p => VideoRoom.SyncAll(ui, p)));
            ui.Wants(_sync, height: ChipHeight, stretchX: 0, stretchY: 0);
            _peopleFacts = Word(_people, "Facts", WatchUi.Size.XS);
            _rows = ui.NewNode(_people, "Rows");

            ui.Show(_people, false);
            ui.Show(Node, false);
        }

        public void Free() => _frame.Free(_ui);

        /// <summary>A line over the panel's width, so far below its top.</summary>
        private void Across(object node, float top, float height, float left = 0, float right = 0) =>
            _ui.Place(node, new(0, 1), new(1, 1), new(0, 1), new(left, -top), new(-left - right, height));

        private object Word(object parent, string name, WatchUi.Size size)
        {
            var made = _ui.Duplicate(_word, parent);
            _ui.Rename(made, "[Text] " + name);
            _ui.TextSize(made, size);
            _ui.TextFit(made, wrap: false);
            _ui.Show(made, true);
            return made;
        }

        private void Do(Action<object> what)
        {
            if (_player is not { } player || _ui.IsNull(player)) return;
            what(player);
            _next = 0;
        }

        public void Update(float now)
        {
            if (_player is not { } player || _ui.IsNull(player)) return;
            var waiting = VideoRoom.Waiting(player);
            var progress = waiting || Plex.Playback(_ui, player) == 0 ? null : Plex.Progress(_ui, player);
            _seek.Update(now, player, progress);
            _loudness.Update();
            _frame.Update(_ui);
            if (now < _next) return;
            _next = now + 0.25f;

            var url = Plex.VideoUrl(_ui, player);
            var state = Plex.Playback(_ui, player);
            if (_roomFor != url || _may != May)
            {
                _may = May;
                // Another video: nothing about the last one holds.
                (_roomFor, _askAt, _film) = (url, 0, null);
                foreach (var menu in _menus) menu.Forget();
                _upNext.Forget();
                _ui.Show(_people, false);
            }
            Head(now, player, url);

            foreach (var part in _transport) _ui.Show(part, url.Length > 0);
            _ui.Show(_buttons, url.Length > 0 && May);
            _ui.Show(_whose, url.Length > 0 && !May);
            _ui.Show(_stop, _owns);
            _ui.Show(_sync, May);
            foreach (var jump in _jumps) _ui.Usable(jump, progress is not null);
            _ui.Text(_play, waiting ? "Start now" : state == 2 ? "Pause" : "Play");
            _ui.Usable(_stop, state != 0);
            _ui.Usable(_sync, state == 2 && progress is not null);
            _ui.Show(_screen, Players.Count > 1);
            if (Players.Count > 1) _ui.Text(_screen, $"Screen {PlayerNumber} of {Players.Count}");
            var stats = MpvScreens.StateOf(player) is not null;
            _ui.Show(_stats, stats);
            if (stats) _ui.Selected(_stats, MpvScreens.ShowStats);
            var light = stats && VideoLight.Available;
            _ui.Show(_light, light);
            if (light) _ui.Selected(_light, VideoLight.On);
            var share = _owns && _everyone is not null;
            _ui.Show(_share, share);
            if (share) _ui.Selected(_share, _everyone == true);
            Arrange(stats, light, share);
            if (now >= _askAt && !_asking) AskRoom(url);
        }

        /// <summary>What's on: its picture, name and the line below.</summary>
        private void Head(float now, object player, string url)
        {
            _film = FilmOn(_ui, now, url, _film);
            var width = _film is not { Picture: not null } film ? 0 : film.Wide ? PictureHeight * 16 / 9 : PictureHeight * 2 / 3;
            if (width != _pictureWidth)
            {
                _pictureWidth = width;
                _ui.Place(_picture, new(0, 1), new(0, 1), new(0, 1), new(Side, -Top), new(width, PictureHeight));
                var left = Side + (width > 0 ? width + PictureGap : 0);
                _ui.Place(_panel, new(0, 1), new(0, 1), new(0, 1), new(left, -Top), new(PageWidth - Side - left, PictureHeight));
            }
            _ui.Show(_picture, width > 0);
            if (width > 0) _frame.Want(_ui, _film!.Picture);

            var (title, facts) = WhatsOn(_ui, now, player, url, _film);
            _ui.Text(_title, title);
            _ui.Text(_facts, facts);
        }

        private void AskRoom(string url)
        {
            _asking = true;
            var queue = _upNext.Changes;
            Ask(_ui, "room/view", new JsonObject { ["VideoUrl"] = LinkOf(url) }.ToJsonString(), answer =>
            {
                _asking = false;
                // Not our room after all, or a server without this.
                _askAt = Plex.Now(_ui) + (answer is null ? RetryViewSeconds : AskSeconds);
                if (url != _roomFor || answer is not { } json) return;
                static int Least(int options) => May ? options : int.MaxValue; // to show the menu
                static long? Picked(JsonElement id) => id.ValueKind == JsonValueKind.Number ? id.GetInt64() : null;
                static IEnumerable<(string, long?)> Tracks(JsonElement tracks, string none) =>
                    tracks.EnumerateArray().Select(t => (Words(t, "Title"), (long?)t.GetProperty("Id").GetInt64())).Prepend((none, null));
                // Servers that know "Everyone can control" can search too.
                _subtitles.Set(json, canSearch: IsTitle(url) && _everyone is not null);
                _sounds.Set(Tracks(json.GetProperty("Sounds"), "Usual track"), Picked(json.GetProperty("Sound")), Least(3));
                _quality.Set(json.GetProperty("Qualities").EnumerateArray().Select(q => (Words(q, "Title"), (long?)q.GetProperty("Kbps").GetInt64())),
                    json.GetProperty("Quality").GetInt64(), Least(2));
                People(json.GetProperty("Players"), json.GetProperty("Subtitle").ValueKind == JsonValueKind.Number);
                // An answer from before the last change would undo it on screen.
                if (queue == _upNext.Changes) _upNext.Set(json);
                else _askAt = 0;
            });
        }

        private void People(JsonElement players, bool subtitles)
        {
            var count = players.GetArrayLength();
            _ui.Show(_people, count > 0);
            if (count == 0) return;
            _ui.Wants(_rows, height: count * RowHeight, stretchX: 1);
            var (people, facts) = PeopleOf(players, subtitles);
            var row = 0;
            foreach (var (who, how) in people)
            {
                if (row == _rowNodes.Count)
                {
                    var (name, state) = (Word(_rows, "Name", WatchUi.Size.S), Word(_rows, "State", WatchUi.Size.S));
                    _ui.Place(name, new(0, 1), new(1, 1), new(0, 1), new(0, -row * RowHeight), new(-StateWidth - Gap, RowHeight));
                    _ui.Place(state, new(1, 1), new(1, 1), new(1, 1), new(0, -row * RowHeight), new(StateWidth, RowHeight));
                    _rowNodes.Add((name, state));
                }
                _ui.Text(_rowNodes[row].Name, who);
                _ui.Text(_rowNodes[row].State, how);
                row++;
            }
            for (var i = 0; i < _rowNodes.Count; i++)
            {
                _ui.Show(_rowNodes[i].Name, i < row);
                _ui.Show(_rowNodes[i].State, i < row);
            }
            _ui.Text(_peopleFacts, facts);
        }

        // ── Choices for the room ──

        /// <summary>What the server says now is after our pick.</summary>
        private void Answered()
        {
            _askAt = 0;
            foreach (var menu in _menus) menu.KeepUntil = 0;
        }

        /// <summary>The fields below each other, and an open list over what
        /// comes after its field.</summary>
        private void Arrange(bool stats, bool light, bool share)
        {
            _ui.Place(_volumeName, new(0, 1), new(0, 1), new(0, 1), new(0, -18), new(NameWidth - Gap, 50));
            _ui.Place(_volume, new(0, 1), new(0, 1), new(0, 1), new(NameWidth, -12), new(TracksWidth - NameWidth, 60));
            var (y, end) = (FieldHeight + FieldGap, 0f);
            foreach (var menu in _menus)
            {
                if (!menu.Shown) continue;
                var to = menu.Place(y);
                if (menu.JustOpened)
                {
                    menu.JustOpened = false;
                    Reveal = (Below + y, Below + to);
                }
                end = Math.Max(end, to);
                y += FieldHeight + FieldGap;
                if (menu != _subtitles || _subtitles.Problem.Length == 0) continue;
                _ui.Text(_problem, _subtitles.Problem);
                _ui.Place(_problem, new(0, 1), new(0, 1), new(0, 1), new(NameWidth, -y + 8), new(TracksWidth - NameWidth, 44));
                y += 44;
            }
            _ui.Show(_problem, _subtitles.Shown && _subtitles.Problem.Length > 0);
            y = _upNext.Place(y + 16);
            var x = 0f;
            void Switch(object node, bool shown, float width)
            {
                if (!shown) return;
                if (x > 0 && x + width > TracksWidth) (x, y) = (0, y + ChipHeight + Gap);
                _ui.Place(node, new(0, 1), new(0, 1), new(0, 1), new(x, -y - 30), new(width, ChipHeight));
                x += width + Gap;
            }
            Switch(_share, share, ShareWidth);
            Switch(_stats, stats, 330);
            Switch(_light, light, 390);
            if (x > 0) y += 30 + ChipHeight;
            _leftHeight = Math.Max(y, end);
        }

        /// <summary>What plays after this: the next episode or the queue, and
        /// what others suggest for it. Only the room's owners change it.</summary>
        private sealed class UpNext
        {
            private const float ButtonHeight = 62, EntryHeight = 104, ButtonWidth = 215;
            private const int MaxEntries = 8;

            private sealed record Row(object Node, object Title, object Facts, object Yes, object No);

            private readonly Remote _of;
            private readonly WatchUi _ui;
            private readonly object _node, _tab, _auto, _more;
            private readonly List<Row> _rows = new();
            private List<UpNextEntry> _entries = new();
            private bool _known, _onAuto;

            public int Changes { get; private set; } // of ours, so far

            public UpNext(Remote of, object tab)
            {
                (_of, _ui, _tab) = (of, of._ui, tab);
                _node = _ui.NewNode(of._menuArea, "Up next");
                var name = of.Word(_node, "Title", WatchUi.Size.M);
                of.Across(name, 8, ChipHeight - 8, right: 420);
                _ui.Text(name, "Up next");
                _auto = Quiet(_ui, tab, _node, "Play automatically", ChipHeight, () =>
                    Change("room/autoplay", new JsonObject { ["VideoUrl"] = LinkOf(of._roomFor), ["On"] = _onAuto = !_onAuto }));
                _ui.Place(_auto, new(1, 1), new(1, 1), new(1, 1), new(0), new(390, ChipHeight));
                _more = of.Word(_node, "More", WatchUi.Size.XS);
                Forget();
            }

            public void Forget()
            {
                _known = false;
                _ui.Show(_node, false);
            }

            public void Set(JsonElement json)
            {
                if (!json.TryGetProperty("Queue", out var queue)) return; // an older server
                var entries = _entries = QueueOf(json, queue, () => PlayNext(_ui, _of._roomFor, () => _of._askAt = 0), Edit);
                _onAuto = json.GetProperty("Autoplay").GetBoolean();
                _known = Plex.Enabled || MayTube || entries.Count > 0;
                _ui.Show(_node, _known);
                if (!_known) return;
                _ui.Show(_auto, _owns && LinkOf(_of._roomFor).Length > 0);
                _ui.Selected(_auto, _onAuto);

                for (var i = 0; i < Math.Max(_rows.Count, Math.Min(entries.Count, MaxEntries)); i++)
                {
                    if (i == _rows.Count) _rows.Add(NewRow(i));
                    var row = _rows[i];
                    _ui.Show(row.Node, i < entries.Count);
                    if (i >= entries.Count) continue;
                    _ui.Text(row.Title, entries[i].Title);
                    _ui.Text(row.Facts, entries[i].Facts);
                    _ui.Show(row.Yes, entries[i].Yes is not null);
                    if (entries[i].Yes is { } yes) _ui.Text(row.Yes, yes);
                    _ui.Show(row.No, entries[i].No is not null);
                    if (entries[i].No is { } no) _ui.Text(row.No, no);
                    var left = entries[i].No is null ? 0 : ButtonWidth + Gap; // of the first button, from the right edge
                    _ui.Place(row.Yes, new(1, 1), new(1, 1), new(1, 1), new(-left, -16), new(ButtonWidth, ButtonHeight));
                    var right = entries[i].Yes is null ? 0 : left + ButtonWidth + Gap;
                    _of.Across(row.Title, 4, 48, right: right);
                    _of.Across(row.Facts, 50, 40, right: right);
                }
                _ui.Show(_more, entries.Count is 0 or > MaxEntries);
                _ui.Text(_more, entries.Count == 0 ? $"Nothing yet. Open a video and {(_owns ? "add it to the queue" : "suggest it")}." : $"And {entries.Count - MaxEntries} more.");
                _of.Across(_more, ChipHeight + 12 + Math.Min(entries.Count, MaxEntries) * EntryHeight, 44);
            }

            private Row NewRow(int i)
            {
                var node = _ui.NewNode(_node, "Entry");
                _of.Across(node, ChipHeight + 12 + i * EntryHeight, EntryHeight);
                var (title, facts) = (_of.Word(node, "Title", WatchUi.Size.S), _of.Word(node, "Facts", WatchUi.Size.XS));
                var yes = Quiet(_ui, _tab, node, "Yes", ButtonHeight, () => { if (i < _entries.Count) _entries[i].OnYes(); });
                var no = Quiet(_ui, _tab, node, "No", ButtonHeight, () => { if (i < _entries.Count) _entries[i].OnNo?.Invoke(); });
                foreach (var button in new[] { yes, no })
                {
                    _ui.ButtonTextSize(button, WatchUi.Size.S);
                    _ui.WideChip(button, ButtonWidth, ButtonHeight);
                }
                _ui.Place(no, new(1, 1), new(1, 1), new(1, 1), new(0, -16), new(ButtonWidth, ButtonHeight));
                return new(node, title, facts, yes, no);
            }

            /// <summary>Puts it there; answers where it ends.</summary>
            public float Place(float y)
            {
                if (!_known) return y;
                var height = ChipHeight + 12 + Math.Min(_entries.Count, MaxEntries) * EntryHeight + (_entries.Count is 0 or > MaxEntries ? 44 : 0);
                _of.Across(_node, y, height);
                return y + height;
            }

            private void Edit(string id, string change) => Change("room/queue/edit", new JsonObject { ["Entry"] = id, ["Change"] = change });

            private void Change(string path, JsonObject body)
            {
                Changes++;
                Ask(_ui, path, body.ToJsonString(), answer =>
                {
                    if (answer is null) Say(_ui, "The server didn't take that. Try again.");
                    Changes++;
                    (_of._askAt, _askSuggestionsAt) = (0, 0);
                });
            }

        }

        /// <summary>A drop-down: the game's field, and below it while open a
        /// list made of the same parts.</summary>
        private class Menu
        {
            protected const float Edge = 14;
            private const float OptionHeight = 80;
            protected readonly Remote Of;
            protected readonly WatchUi Ui;
            protected readonly object List;
            private readonly object _name, _field;
            private readonly Action<long?> _pick;
            private readonly List<object> _rows = new();
            private float _listHeight;

            protected List<(string Text, long? Id)> Options { get; private set; } = new();
            protected long? Picked { get; private set; }
            protected bool IsOpen { get; private set; }
            public bool Shown { get; private set; }
            public bool JustOpened;
            public float KeepUntil; // our pick shows until then, whatever an older answer says

            public Menu(Remote of, object dropDown, string name, Action<long?> pick)
            {
                (Of, Ui, _pick) = (of, of._ui, pick);
                _name = of.Word(of._menuArea, name, WatchUi.Size.S);
                Ui.Text(_name, name);
                Ui.Show(_name, false);
                _field = Ui.Copy(Ui.Find(dropDown, "MultiGraphicButton"), of._menuArea, "[DropDown] " + name);
                var bright = Ui.Children(_field).Last(c => Ui.Name(c) == "[ButtonBorder]");
                Ui.Rename(bright, "[ButtonBorder] Selected");
                Ui.Show(bright, false);
                Ui.TextFit(_field, wrap: false);
                Ui.Click(_field, Safe(() => Open(!IsOpen)));

                // Its own column would squeeze the options, so they lie on it.
                List = Ui.NewNode(of._menuArea, "[DropDown] List");
                var surface = Ui.Copy(dropDown, List, "Surface");
                foreach (var old in Ui.Children(surface).ToList())
                {
                    Ui.Show(old, false);
                    Ui.Remove(old);
                }
                Ui.Fill(surface);
                Ui.Show(surface, true);
                var edge = Ui.Duplicate(Ui.Find(_field, "[ButtonBorder]"), List);
                Ui.Fill(edge);
                Ui.Show(edge, true);
                Ui.Show(List, false);
            }

            public virtual void Forget()
            {
                KeepUntil = 0;
                Open(false);
                Show(false);
            }

            /// <summary>Shown when there are at least that many options.</summary>
            public void Set(IEnumerable<(string Text, long? Id)> options, long? picked, int least)
            {
                var now = options.ToList();
                Show(now.Count >= least);
                if (!Shown)
                {
                    Open(false);
                    return;
                }
                var same = now.SequenceEqual(Options);
                // An answer from before the last pick would undo it on screen.
                if (same && Plex.Now(Ui) < KeepUntil) return;
                (Options, Picked) = (now, picked);
                if (!same) Changed();
                Mark();
            }

            /// <summary>Puts the field there; answers where it all ends.</summary>
            public float Place(float y)
            {
                Ui.Place(_name, new(0, 1), new(0, 1), new(0, 1), new(0, -y - 20), new(NameWidth - Gap, 50));
                Ui.Place(_field, new(0, 1), new(0, 1), new(0, 1), new(NameWidth, -y), new(TracksWidth - NameWidth, FieldHeight));
                if (!IsOpen) return y + FieldHeight;
                Ui.Place(List, new(0, 1), new(0, 1), new(0, 1), new(TracksWidth - ListWidth, -y - FieldHeight - 6), new(ListWidth, _listHeight));
                Mark();
                return y + FieldHeight + 6 + _listHeight;
            }

            private void Show(bool show)
            {
                Shown = show;
                Ui.Show(_name, show);
                Ui.Show(_field, show);
            }

            public void Open(bool open)
            {
                if (IsOpen == open) return;
                IsOpen = open;
                if (open)
                {
                    foreach (var other in Of._menus)
                        if (other != this) other.Open(false);
                    Opening();
                    Refill();
                    Ui.ToFront(List);
                }
                else Ui.Show(List, false);
                Of._next = 0;
            }

            protected virtual void Opening() { }

            /// <summary>Puts what belongs there in the open list.</summary>
            protected void Refill()
            {
                if (!IsOpen) return;
                JustOpened = true;
                Ui.Show(List, true); // first: a new option resets its borders
                _listHeight = Fill();
                Mark();
                Of._next = 0;
            }

            protected virtual float ListWidth => TracksWidth - NameWidth;

            /// <summary>Fills the list; answers how high it is.</summary>
            protected virtual float Fill()
            {
                for (var i = _rows.Count; i < Options.Count; i++)
                {
                    var at = i;
                    var row = NewOption(() => Pick(at));
                    Ui.Place(row, new(0, 1), new(1, 1), new(0.5f, 1), new(0, -Edge - i * OptionHeight), new(-2 * Edge, OptionHeight - 4));
                    _rows.Add(row);
                }
                for (var i = 0; i < _rows.Count; i++)
                {
                    Ui.Show(_rows[i], i < Options.Count);
                    if (i < Options.Count) Ui.Text(_rows[i], Options[i].Text);
                }
                return Options.Count * OptionHeight + 2 * Edge;
            }

            /// <summary>Something to press in the list.</summary>
            protected object NewOption(Action press)
            {
                var row = Ui.Duplicate(_field, List);
                Ui.Rename(row, "[Option]");
                Ui.Show(Ui.Find(row, "[Icon]"), false);
                Ui.Show(Ui.Find(row, "[ButtonBorder]"), false);
                Ui.Click(row, Safe(press));
                return row;
            }

            /// <summary>There are other options. Nobody should press one
            /// that just took another's place.</summary>
            protected virtual void Changed() => Open(false);

            protected virtual string FieldText => Options[PickedAt < 0 ? 0 : PickedAt].Text;
            protected int PickedAt => Options.FindIndex(o => o.Id == Picked);

            protected void Mark()
            {
                if (Options.Count == 0) return;
                Ui.Text(_field, FieldText);
                if (IsOpen) MarkRows(PickedAt);
            }

            protected virtual void MarkRows(int at)
            {
                for (var i = 0; i < Math.Min(_rows.Count, Options.Count); i++) MarkRow(_rows[i], i == at);
            }

            protected void MarkRow(object row, bool picked) => Ui.Show(Ui.Find(row, "[ButtonBorder] Selected"), picked);

            protected virtual void Pick(int at)
            {
                Open(false);
                if (at >= Options.Count || Options[at].Id == Picked) return;
                Picked = Options[at].Id;
                KeepUntil = Plex.Now(Ui) + 5;
                Mark();
                _pick(Picked);
            }
        }

        /// <summary>Everything about subtitles in one drop-down: the ones the
        /// title has, and on two more pages of the same list a language to
        /// look for online and what Plex found. What's picked there turns on
        /// for the room by itself once Plex has downloaded it.</summary>
        private sealed class SubtitleMenu : Menu
        {
            private const float ButtonHeight = 68, ButtonGap = 16, LineHeight = 72, DetailedHeight = 100, CellHeight = 76, BackWidth = 170;
            private const float Inside = TracksWidth - 2 * Edge;
            private const int Columns = 4;

            private enum Page { Tracks, Languages, Found }
            private sealed record Line(object Node, object Title, object Detail);

            private readonly object _tab, _heading, _back, _find, _others;
            private readonly List<Line> _lines = new();
            private readonly List<object> _cells = new();
            private Page _page, _before; // the latter: where Back leads from what was found
            private bool _stay; // on what was found, when it opens again
            private Dictionary<long, string> _details = new();
            private bool _canSearch;

            private int _last; // the language looked for last, or -1
            private int _searches;
            private string _said = "";
            private List<(string Name, string Detail, long Id)> _found = new();
            private string? _adding; // the language of what Plex is downloading
            private bool _asking;

            /// <summary>What went wrong, for below the field; or "".</summary>
            public string Problem { get; private set; } = "";

            public SubtitleMenu(Remote of, object dropDown, object tab, Action<long?> pick) : base(of, dropDown, "Subtitles", pick)
            {
                _tab = tab;
                var last = Ui.ReadTextSetting.Invoke(null, new object[] { LastLanguage, "" }) as string;
                _last = Array.FindIndex(Languages, l => l.Code == last);
                _heading = of.Word(List, "Heading", WatchUi.Size.S);
                of.Across(_heading, Edge + 10, 50, left: Edge + BackWidth + 24, right: Edge);
                object Header(string text, Action press)
                {
                    var made = Quiet(Ui, tab, List, text, ButtonHeight, press);
                    Ui.ButtonTextSize(made, WatchUi.Size.S);
                    return made;
                }
                _back = Header("Back", () =>
                {
                    _stay = false;
                    Turn(_page == Page.Found ? _before : Page.Tracks);
                });
                _find = Header("Find online", () =>
                {
                    if (_last < 0) Turn(Page.Languages);
                    else Search(_last);
                });
                _others = Header("Other languages", () => Turn(Page.Languages));
                At(_back, 0, BackWidth);
            }

            /// <summary>A button at the top of the list.</summary>
            private void At(object button, float left, float width)
            {
                Ui.WideChip(button, width, ButtonHeight);
                Ui.Place(button, new(0, 1), new(0, 1), new(0, 1), new(Edge + left, -Edge), new(width, ButtonHeight));
            }

            protected override float ListWidth => TracksWidth;

            public override void Forget()
            {
                _searches++; // what's still being looked for is for the last video
                (_page, _stay, _adding, _asking, Problem, _said) = (Page.Tracks, false, null, false, "", "");
                _found.Clear();
                base.Forget();
            }

            /// <summary>What the server says about the room's subtitles.</summary>
            public void Set(JsonElement json, bool canSearch)
            {
                if (!_asking)
                {
                    // Not there on servers that don't tell.
                    var adding = json.TryGetProperty("Adding", out var a) && a.ValueKind == JsonValueKind.Object ? a : (JsonElement?)null;
                    var failed = adding?.GetProperty("Failed").GetBoolean() == true;
                    if (failed) Problem = "Plex couldn't get those. Try others.";
                    else if (adding is not null) Problem = "";
                    else if (_adding is not null) _stay = false; // they're on
                    _adding = adding is { } coming && !failed ? LanguageOf(Words(coming, "Language")) : null;
                }
                var tracks = json.GetProperty("Subtitles").EnumerateArray().ToList();
                _details = tracks.ToDictionary(t => t.GetProperty("Id").GetInt64(), t => t.TryGetProperty("Detail", out var d) ? d.GetString() ?? "" : "");
                _canSearch = canSearch;
                Set(tracks.Select(t => (Words(t, "Title"), (long?)t.GetProperty("Id").GetInt64())).Prepend(("Off", null)),
                    json.GetProperty("Subtitle") is { ValueKind: JsonValueKind.Number } id ? id.GetInt64() : null, !May ? int.MaxValue : canSearch ? 1 : 2);
            }

                        protected override string FieldText => _adding is null ? base.FieldText : $"Getting {_adding} subtitles…";

            protected override void Changed()
            {
                if (_page == Page.Tracks) base.Changed(); // the others don't show them
            }

            protected override void Opening()
            {
                Problem = "";
                if (!_stay) _page = Page.Tracks;
            }

            private void Turn(Page page)
            {
                _page = page;
                Refill();
            }

            protected override float Fill()
            {
                foreach (var node in _cells.Concat(_lines.Select(l => l.Node))) Ui.Show(node, false);
                Ui.Show(_back, _page != Page.Tracks);
                Ui.Show(_heading, _page != Page.Tracks);
                Ui.Show(_find, _page == Page.Tracks && _canSearch);
                Ui.Show(_others, _page == Page.Tracks && _canSearch && _last >= 0);
                var top = _page == Page.Tracks && !_canSearch ? Edge : Edge + ButtonHeight + ButtonGap;
                switch (_page)
                {
                    case Page.Languages:
                        Ui.Text(_heading, "Subtitles in which language?");
                        return Grid(top);
                    case Page.Found:
                        Ui.Text(_heading, _said);
                        return Rows(top, _found.Select(f => (f.Name, f.Detail)).ToList());
                    default:
                        var half = (Inside - ButtonGap) / 2;
                        Ui.Text(_find, _last < 0 ? "Find online" : $"Find {Languages[_last].Name} online");
                        At(_find, 0, _last < 0 ? Inside : half);
                        At(_others, half + ButtonGap, half);
                        return Rows(top, Options.Select(o => (o.Text, o.Id is { } id ? _details.GetValueOrDefault(id, "") : "")).ToList());
                }
            }

            private float Rows(float top, List<(string Title, string Detail)> rows)
            {
                if (rows.Count == 0) return top - ButtonGap + Edge;
                for (var i = 0; i < rows.Count; i++)
                {
                    if (i == _lines.Count) _lines.Add(NewLine(i));
                    var ((node, title, detail), (name, facts)) = (_lines[i], rows[i]);
                    var height = facts.Length > 0 ? DetailedHeight : LineHeight;
                    Of.Across(node, top, height - 4, Edge, Edge);
                    top += height;
                    Ui.Text(title, name);
                    Ui.Text(detail, facts);
                    Ui.Show(detail, facts.Length > 0);
                    Of.Across(title, facts.Length > 0 ? 6 : (height - 4 - 48) / 2, 48);
                    Of.Across(detail, 50, 40);
                    Ui.Show(node, true);
                }
                return top - 4 + Edge;
            }

            /// <summary>An option with a line below its name, from the left.</summary>
            private Line NewLine(int at)
            {
                var node = NewOption(() => { if (_page == Page.Found) Add(at); else Pick(at); });
                Ui.Show(Ui.Find(node, "Text - Change Text Here"), false);
                var words = Ui.NewNode(node, "Words");
                Ui.Row(node, 0);
                Ui.Pad(node, 32, 32, 0, 0);
                Ui.Wants(words, width: 0, stretchX: 1);
                return new(node, Of.Word(words, "Title", WatchUi.Size.S), Of.Word(words, "Detail", WatchUi.Size.XS));
            }

            private float Grid(float top)
            {
                // The last one first: most look for the same language each time.
                var order = Enumerable.Range(0, Languages.Length).OrderBy(i => i != _last).ToList();
                for (var i = _cells.Count; i < order.Count; i++)
                {
                    var at = i;
                    _cells.Add(NewOption(() => Search(Order(at))));
                    var (column, row) = (i % Columns, i / Columns);
                    Ui.Place(_cells[i], new(0, 1), new(0, 1), new(0, 1), new(Edge + column * Inside / Columns, -top - row * CellHeight),
                        new(Inside / Columns - 4, CellHeight - 4));
                }
                for (var i = 0; i < order.Count; i++)
                {
                    Ui.Text(_cells[i], Languages[order[i]].Name);
                    Ui.Show(_cells[i], true);
                }
                return top + (order.Count + Columns - 1) / Columns * CellHeight - 4 + Edge;
            }

            /// <summary>The language in a cell, with the last one first.</summary>
            private int Order(int cell) => _last < 0 || cell > _last ? cell : cell == 0 ? _last : cell - 1;

            protected override void MarkRows(int at)
            {
                for (var i = 0; i < _lines.Count; i++) MarkRow(_lines[i].Node, _page == Page.Tracks && i == at);
                foreach (var cell in _cells) MarkRow(cell, false);
            }

            private void Search(int language)
            {
                var ((name, code), url, search) = (Languages[language], Of._roomFor, ++_searches);
                if (_page != Page.Found) _before = _page;
                if (language != _last)
                {
                    _last = language;
                    Ui.WriteTextSetting.Invoke(null, new object[] { LastLanguage, code });
                    Ui.SaveSettings.Invoke(null, null);
                }
                _found.Clear();
                (_said, _stay) = ($"Looking for {name} subtitles…", true);
                Turn(Page.Found);
                Ask(Ui, "room/subtitles/search", new JsonObject { ["VideoUrl"] = url, ["Language"] = code }.ToJsonString(), answer =>
                {
                    if (search != _searches) return; // looking for others by now
                    if (answer is { } json)
                        _found = json.GetProperty("Found").EnumerateArray().Select(f => (Words(f, "Name"), Words(f, "Detail"), f.GetProperty("Id").GetInt64())).ToList();
                    _said = answer is null ? "Plex couldn't search for them. Try again later."
                        : _found.Count == 0 ? $"Plex found no {name} subtitles for this."
                        : $"{name} subtitles, best match first";
                    if (_page == Page.Found) Refill();
                });
            }

            private void Add(int at)
            {
                if (at >= _found.Count) return;
                var url = Of._roomFor;
                (_adding, _asking) = (Languages[_last].Name, true);
                Open(false);
                Mark();
                Ask(Ui, "room/subtitles/add", new JsonObject { ["VideoUrl"] = url, ["Id"] = _found[at].Id }.ToJsonString(), answer =>
                {
                    if (url != Of._roomFor) return;
                    _asking = false;
                    if (answer is null) (_adding, Problem) = (null, "Plex couldn't get those. Try others.");
                    Mark();
                    Of.Answered();
                    VideoRoom.AskSoon();
                });
            }

            protected override void Pick(int at)
            {
                (_adding, _stay) = (null, false); // this one is the last word
                base.Pick(at);
            }
        }
    }
}
