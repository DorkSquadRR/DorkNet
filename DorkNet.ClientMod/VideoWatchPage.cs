// "Video" in the game's own watch menu.
//
// While a Remote Video Player (the Maker Pen gadget) stands in the room, the
// room's page in the watch gets a "Video" button for its owners. It
// opens a page to browse the server's Plex library and to control what the
// room's video players show. The controls work for any video, Plex or not.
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
// through PlexPanel, which also knows how to play something for the room.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text.Json;

namespace DorkNet.ClientMod;

internal static class VideoWatchPage
{
    private const string PagePrefab = "951b161665112754bb590c8a4e3e190c"; // bars, tabs, search field, scrolling list
    private const string CardPrefab = "865af600a5fc6964a88950ed5124172b"; // (RoomCard)
    private const string ChipPrefab = "9939ffe48d9620343bb1e3c7d945a439"; // (ButtonChip)
    private static readonly Guid RouteId = new("6d3f0c52-8a41-4b7e-9c1d-52e7a90b3f16");
    private const string ViewKey = "DorkNetVideos";
    private const string Recent = "recent", Section = "section:", Entry = "item:";

    private const float ScanSeconds = 1.5f, TypingSeconds = 0.4f, RetrySeconds = 5f, KeepSeconds = 300f;
    private const float PageWidth = 1920, BarHeight = 110, SearchHeight = 150;
    private const int PageSize = 60, MaxDownloads = 6, MaxKeptPictures = 200;

    private static WatchUi? _ui;
    private static object? _route;
    private static bool _off;

    private static readonly List<Page> Pages = new();
    private static readonly List<RoomPage> RoomPages = new();

    // The room, looked at while one of those pages is open.
    private static float _nextScan;
    private static bool _owns;
    private static readonly List<object> Players = new();
    private static object? _player; // the one being controlled

    // The library, kept a while so that Back is instant.
    private static List<(long Id, string Title)>? _libraries;
    private static bool _askingLibraries;
    private static float _askLibrariesAt;
    private static readonly Dictionary<string, Listing> Listings = new();
    private static readonly Dictionary<string, byte[]?> Pictures = new(); // null: there is none
    private static readonly Queue<string> PictureAge = new();
    private static readonly HashSet<string> Downloading = new();
    private static readonly Dictionary<string, string?> Titles = new(); // by Video Url; null: unknown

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
            var here = name.StartsWith("(ThisRoom_RoomDetails2.0)", StringComparison.Ordinal);
            if ((here || name.StartsWith("(RoomDetails2.0)", StringComparison.Ordinal))
                && !RoomPages.Any(p => WatchUi.Same(p.Contents, contents)))
                RoomPages.Add(new RoomPage(contents, here));
        }
        catch (Exception ex) { TurnOff("opening a page", ex); }
    }

    public static void Tick()
    {
        if (_off || _ui is not { } ui) return;
        try
        {
            Pages.RemoveAll(p => !ui.Alive(p.Contents));
            RoomPages.RemoveAll(p => !ui.Alive(p.Contents));
            var page = Pages.FirstOrDefault(p => ui.Showing(p.Contents));
            var rooms = RoomPages.Where(p => ui.Showing(p.Contents)).ToList();
            foreach (var left in Pages.Where(p => p != page)) left.Rest();
            if (page is null && rooms.Count == 0)
            {
                _nextScan = 0; // look again as soon as one opens
                return;
            }
            var now = PlexPanel.Now(ui);
            if (now >= _nextScan)
            {
                _nextScan = now + ScanSeconds;
                Scan(ui);
                foreach (var room in rooms) room.Update(ui);
            }
            if (!PlexPanel.Enabled) Forget(); // signed out, or no longer allowed
            page?.Update(now);
        }
        catch (Exception ex) { TurnOff("updating the watch page", ex); }
    }

    private static WatchUi? Ui()
    {
        if (_ui is not null) return _ui;
        var ui = new WatchUi(Mod.ResolveType);
        if (ui.Missing.Count > 0)
        {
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
        var found = ui.FindObjects.Invoke(null, new[] { ui.PlayerIl2CppType });
        for (var i = 0; i < PlexPanel.Bindings.Count(found); i++)
            if (PlexPanel.Bindings.Item(found, i) is { } o) Players.Add(PlexPanel.Bindings.As(o, ui.PlayerType));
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
        _player = Players.OrderBy(p => Vector3.Distance(places[p], head)).First();
    }

    private static void NextPlayer()
    {
        if (Players.Count == 0) return;
        _player = Players[(Players.FindIndex(p => ReferenceEquals(p, _player)) + 1) % Players.Count];
    }

    private static void Say(WatchUi ui, string text)
    {
        _notice = text;
        _noticeUntil = PlexPanel.Now(ui) + 5;
    }

    private static void Start(WatchUi ui, long id)
    {
        if (_starting || _player is not { } player) return;
        _starting = true;
        Ask(ui, $"items/{id}/play", "{}", answer =>
        {
            _starting = false;
            if (ui.IsNull(player)) return;
            if (answer is not { } json || json.GetProperty("Url").GetString() is not { Length: > 0 } url)
            {
                Say(ui, "Plex couldn't start this video.");
                return;
            }
            Titles[url] = json.GetProperty("Title").GetString();
            PlexPanel.Play(ui, player, url);
            _player = player;
            (_verifyUrl, _verifyAt) = (url, PlexPanel.Now(ui) + 2);
        });
    }

    /// <summary>What a Video Url is called; asks the server the first time.</summary>
    private static string TitleOf(WatchUi ui, string url)
    {
        if (Titles.TryGetValue(url, out var title)) return title ?? "Another video";
        Titles[url] = null;
        // Only the server's own links: others are none of its business.
        if (url.StartsWith("plex/", StringComparison.Ordinal))
            Ask(ui, "nowplaying", JsonSerializer.Serialize(new { VideoUrl = url }),
                answer => Titles[url] = answer?.GetProperty("Title").GetString());
        return "Another video";
    }

    // ── The library ───────────────────────────────────────────────────────

    private sealed record Item(long Id, string Title, string Detail, bool Poster);
    private sealed record Film(long Id, string Title, string Facts, string Summary, bool CanPlay, bool Wide, bool Poster);

    /// <summary>What one view shows, as far as it's loaded.</summary>
    private sealed class Listing
    {
        public Listing(string address, float now) => (Address, Made) = (address, now);
        public readonly string Address; // a view, or "search:" and the words
        public readonly float Made;
        public string? Heading;
        public readonly List<Item> Items = new();
        public Film? Film;
        public bool Wide, Loading, Failed, Opened;
        public int Total = -1; // not known yet
        public float RetryAt, Scroll;
        public bool Complete => Film is not null || Total >= 0 && Items.Count >= Total;
    }

    private static void Ask(WatchUi ui, string path, string? body, Action<JsonElement?> done) =>
        PlexPanel.Run(ui, path, body, answer => Safe(() => done(answer))());

    private static Listing Open(string address, float now)
    {
        if (Listings.TryGetValue(address, out var known) && now - known.Made < KeepSeconds) return known;
        foreach (var old in Listings.Where(l => now - l.Value.Made >= KeepSeconds).Select(l => l.Key).ToList()) Listings.Remove(old);
        return Listings[address] = new Listing(address, now);
    }

    private static void Forget()
    {
        if (_libraries is null && Listings.Count == 0 && Pictures.Count == 0) return;
        _libraries = null;
        Listings.Clear();
        Pictures.Clear();
        PictureAge.Clear();
    }

    private static void LoadMore(WatchUi ui, Listing l, float now)
    {
        if (l.Loading || l.Complete || now < l.RetryAt) return;
        l.Loading = true;
        var item = l.Address.StartsWith(Entry, StringComparison.Ordinal) ? Id(l.Address, Entry) : 0;
        if (item != 0 && !l.Opened)
        {
            Ask(ui, $"items/{item}", null, answer =>
            {
                if (Failed(ui, l, answer) || answer is not { } json) return;
                l.Opened = true;
                l.Heading = json.GetProperty("Heading").GetString();
                if (json.GetProperty("Folder").GetBoolean()) return; // its contents are next
                l.Film = new Film(item, Words(json, "Title"), Words(json, "Facts"), Words(json, "Summary"),
                    json.GetProperty("CanPlay").GetBoolean(), json.GetProperty("Wide").GetBoolean(), json.GetProperty("Poster").GetBoolean());
            });
            return;
        }
        var part = $"offset={l.Items.Count}&count={PageSize}";
        var path = item != 0 ? $"items/{item}/children?{part}"
            : l.Address.StartsWith(Section, StringComparison.Ordinal) ? $"libraries/{Id(l.Address, Section)}/items?{part}"
            : l.Address.StartsWith("search:", StringComparison.Ordinal) ? "search?q=" + Uri.EscapeDataString(l.Address["search:".Length..])
            : "recent";
        Ask(ui, path, null, answer =>
        {
            if (Failed(ui, l, answer) || answer is not { } json) return;
            l.Wide = json.GetProperty("Wide").GetBoolean();
            var before = l.Items.Count;
            foreach (var i in json.GetProperty("Items").EnumerateArray())
                l.Items.Add(new Item(i.GetProperty("Id").GetInt64(), Words(i, "Title"), Words(i, "Detail"), i.GetProperty("Poster").GetBoolean()));
            // Nothing new means the end, whatever the total says.
            l.Total = l.Items.Count == before || !path.Contains("offset=") ? l.Items.Count : json.GetProperty("Total").GetInt32();
        });
    }

    private static bool Failed(WatchUi ui, Listing l, JsonElement? answer)
    {
        l.Loading = false;
        l.Failed = answer is null;
        if (l.Failed) l.RetryAt = PlexPanel.Now(ui) + RetrySeconds;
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
            _askLibrariesAt = PlexPanel.Now(ui) + RetrySeconds;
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
            if (image is null) return false;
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
            PlexPanel.Fetch(ui, path, image =>
            {
                Downloading.Remove(path);
                if (!Pictures.ContainsKey(path)) PictureAge.Enqueue(path);
                Pictures[path] = image is { Length: > 0 } ? image : null;
                while (PictureAge.Count > MaxKeptPictures) Pictures.Remove(PictureAge.Dequeue());
            });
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
            var show = _owns && Players.Count > 0 && (_alwaysHere || ui.ShowsThisRoom(Contents));
            if (!ui.Alive(_button))
            {
                if (!show || ui.TryFind(Contents, "[PanelHorizontal] EditButtons/[TextButton] Settings") is not { } settings) return;
                var button = _button = ui.Copy(settings, ui.Parent(settings), "[TextButton] Video", null, "Hideable");
                ui.Text(button, "Video");
                ui.Click(button, Safe(() => Go(ui, button, Recent)));
                ui.PlaceBefore(button, settings);
                Mod.Log.Msg("[watch] video player button added to the room's page");
            }
            ui.Show(_button!, show);
        }

        public void Hide(WatchUi ui)
        {
            if (ui.Alive(_button)) ui.Show(_button!, false);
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
        private List<(long Id, string Title)>? _tabsFor;

        // Made once the game has loaded the prefabs they come from.
        private object? _card, _film, _filmPicture, _filmTitle, _filmFacts, _filmPlay, _filmSummary;
        private Frame? _filmFrame;
        private Film? _shownFilm;
        private Bar? _bar;

        private readonly Dictionary<int, Tile> _tiles = new(); // by place in the listing
        private readonly Stack<Tile> _spare = new();
        private Listing? _listing;
        private bool _barShown;
        private float _height = -1, _typedAt;
        private string _typed = "", _words = "", _selected = "", _heading = "";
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
            _field = ui.Field(ui.Find(_search, "SearchBar/[InputField]"), "Search films and shows");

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
            _ui.Remove(_root);
            _ui.Show(_original, true);
            _ui.Rename(Contents, _name);
        }

        public void Update(float now)
        {
            if (_ui.OpenedWith(Contents, _route!, ViewKey) is not { } view) return;
            if (view.Length == 0) view = Recent;
            if (!Finish()) return;
            var inside = view.StartsWith(Entry, StringComparison.Ordinal);
            var controls = _owns && Players.Count > 0;
            var browse = controls && PlexPanel.Enabled;

            // The part of the page that depends on where we are.
            if (browse) LoadLibraries(_ui, now);
            Tabs(browse && !inside, view);
            _ui.Show(_search, browse && !inside);
            _ui.Show(_shadow, browse && !inside);
            if (_barShown != controls)
            {
                _barShown = controls;
                _ui.Show(_bar!.Node, controls);
                _ui.Fill(_list, bottom: controls ? BarHeight : 0);
            }
            if (controls) _bar!.Update(now);

            var typed = inside ? _typed : _ui.FieldText(_field).Trim();
            if (typed != _typed) (_typed, _typedAt) = (typed, now);
            if (now - _typedAt >= TypingSeconds) _words = _typed.Length >= 2 ? _typed : "";
            var address = inside || _words.Length == 0 ? view : "search:" + _words;

            if (!browse) Switch(null);
            else if (_listing?.Address != address || !Listings.ContainsKey(address)) Switch(Open(address, now));
            if (_listing is { } l)
            {
                if (!l.Complete && (l.Items.Count == 0 || NearEnd(l))) LoadMore(_ui, l, now);
                Details(l.Film);
                if (l.Film is null) Grid(l, !inside);
                l.Scroll = _ui.PositionOf(_content).Y;
            }
            var heading = _listing?.Heading ?? "Videos";
            if (heading != _heading) _ui.Text(_title, _heading = heading);
            Message(!_owns ? "Only this room's owners can control its video players."
                : !controls ? "There is no video player in this room."
                : !browse ? "Browsing videos isn't available to you here.\nThe controls below work for any video."
                : _listing is not { Items.Count: 0, Film: null } empty ? ""
                : empty.Failed ? "The video library isn't answering. Trying again…"
                : !empty.Complete ? "Loading…"
                : _words.Length > 0 && !inside ? "Nothing found." : "Nothing here yet.");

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
            Details(null);
            _height = -1;
            if (listing is null) return;
            if (listing.Items.Count > 0) Height(GridHeight(listing, !listing.Address.StartsWith(Entry, StringComparison.Ordinal)));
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
            // Both, so they load together.
            var (card, chip) = (_ui.Prefab(CardPrefab), _ui.Prefab(ChipPrefab));
            if (card is null || chip is null) return false;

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
            _filmTitle = _ui.Find(header, "[Text] Primary");
            _filmFacts = _ui.Find(header, "[Text] Secondary");
            _ui.TextFit(_filmTitle, wrap: true);
            _ui.TextFit(_filmFacts, wrap: true);
            _filmPlay = _ui.Copy(chip, words, "Play");
            _ui.Wants(_filmPlay, height: 70);
            _ui.Primary(_filmPlay);
            _ui.Click(_filmPlay, Safe(() =>
            {
                if (_shownFilm is { CanPlay: true } film) Start(_ui, film.Id);
            }));
            _ui.Show(_filmPlay, true);
            _filmSummary = _ui.Duplicate(_filmFacts, words);
            _ui.Rename(_filmSummary, "Summary");
            _ui.Wants(_filmSummary, stretchX: 1);

            _ui.Show(_film, false);

            _bar = new Bar(_ui, _ui.Find(_root, "[PageBar]"), _body, chip);
            Mod.Log.Msg("[watch] video page ready");
            return true;
        }

        // ── Tabs ──

        private void Tabs(bool show, string view)
        {
            _ui.Show(_tabs, show && _libraries is { Count: > 0 });
            if (!show || _libraries is null) return;
            if (!ReferenceEquals(_tabsFor, _libraries))
            {
                _tabsFor = _libraries;
                foreach (var (node, _) in _tabNodes) _ui.Remove(node);
                _tabNodes.Clear();
                foreach (var (name, at) in _libraries.Select(l => (l.Title, Section + l.Id)).Prepend(("Recently added", Recent)))
                {
                    var tab = _ui.Duplicate(_chip, _chips);
                    _ui.Rename(tab, "[ToggleChip] " + name);
                    _ui.Text(tab, name);
                    _ui.Click(tab, Safe(() =>
                    {
                        _ui.SetFieldText(_field, "");
                        (_typed, _words) = ("", "");
                        if (_selected != at) Go(_ui, Contents, at);
                    }));
                    _ui.Show(tab, true);
                    _tabNodes.Add((tab, at));
                }
                _selected = "";
                return; // a tab only takes on its look once it has woken up
            }
            var selected = _words.Length > 0 ? "search" : view;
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
                tile.Show(l.Items[i], l.Wide, place, new(width, height));
            }
        }

        // ── One film or episode ──

        private void Details(Film? film)
        {
            if (film is not null && _shownFilm is not null) Height(_ui.SizeOf(_film!).Height);
            if (ReferenceEquals(film, _shownFilm)) return;
            _shownFilm = film;
            if (_film is null) return;
            if (film is not null) _ui.Show(_film, true);
            _filmFrame!.Want(_ui, film is { Poster: true } ? $"items/{film.Id}/image?wide={(film.Wide ? "true" : "false")}&large=true" : null);
            if (film is null)
            {
                _ui.Show(_film, false);
                return;
            }
            _ui.Wants(_filmPicture!, film.Wide ? 720 : 400, film.Wide ? 405 : 600);
            _ui.Text(_filmTitle!, film.Title);
            _ui.Text(_filmFacts!, film.Facts);
            _ui.Text(_filmPlay!, film.CanPlay ? "Play for the room" : "Can't be played");
            _ui.Usable(_filmPlay!, film.CanPlay);
            _ui.Show(_filmSummary!, film.Summary.Length > 0);
            _ui.Text(_filmSummary!, film.Summary);
        }
    }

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
            Frame = new Frame(_node);
            ui.Click(_node, Safe(() =>
            {
                if (_item is { } item) Go(ui, _node, Entry + item.Id);
            }));
        }

        public void Show(Item item, bool wide, Vector2 place, Vector2 size)
        {
            _item = item;
            _ui.Place(_node, new(0, 1), new(0, 1), new(0, 1), place, size);
            _ui.Text(_title, item.Title);
            _ui.Text(_detail, item.Detail);
            _ui.Show(_node, true);
            Frame.Want(_ui, item.Poster ? $"items/{item.Id}/image?wide={(wide ? "true" : "false")}&large=false" : null);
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
        private readonly object _title, _time, _screen, _back, _forward, _pause, _stop, _playIcon, _pauseIcon;
        private float _next;
        private bool _playing;

        public Bar(WatchUi ui, object pageBar, object parent, object chip)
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

            _screen = Chip("Screen", () => { NextPlayer(); _next = 0; });
            _back = Chip("-30 s", () => Do(p => PlexPanel.Seek(ui, p, -30)));
            _pause = IconButton("Pause", () => Do(p => PlexPanel.SetPlayback(ui, p, PlexPanel.Playback(ui, p) == 2 ? 1 : 2)));
            _forward = Chip("+30 s", () => Do(p => PlexPanel.Seek(ui, p, 30)));
            _stop = IconButton("Stop", () => Do(p => PlexPanel.SetPlayback(ui, p, 0)));

            _playIcon = Draw((x, y) => x > 0.26 && x < 0.84 && Math.Abs(y - 0.5) < (0.84 - x) * 0.6);
            _pauseIcon = Draw((x, y) => y > 0.2 && y < 0.8 && (x > 0.26 && x < 0.42 || x > 0.58 && x < 0.74));
            ui.Icon(ui.Find(_stop, "Icon - Change Icon Here"), Draw((x, y) => x > 0.24 && x < 0.76 && y > 0.24 && y < 0.76));
            ui.Icon(ui.Find(_pause, "Icon - Change Icon Here"), _playIcon);
        }

        private void Do(Action<object> what)
        {
            if (_player is not { } player || _ui.IsNull(player)) return;
            what(player);
            _next = 0;
        }

        /// <summary>A 64-pixel icon from its shape, with smooth edges.</summary>
        private object Draw(Func<double, double, bool> inside)
        {
            const int size = 64, fine = 4;
            var coverage = new byte[size * size];
            for (var i = 0; i < coverage.Length; i++)
            {
                var hits = 0;
                for (var s = 0; s < fine * fine; s++)
                    if (inside((i % size + (s % fine + 0.5) / fine) / size, (i / size + (s / fine + 0.5) / fine) / size)) hits++;
                coverage[i] = (byte)(hits * 255 / (fine * fine));
            }
            return _ui.NewIcon(coverage, size);
        }

        public void Update(float now)
        {
            if (now < _next || _player is not { } player || _ui.IsNull(player)) return;
            _next = now + 0.25f;
            var url = PlexPanel.VideoUrl(_ui, player);
            var state = PlexPanel.Playback(_ui, player);
            if (_verifyUrl is { } expected && now >= _verifyAt)
            {
                _verifyUrl = null;
                if (url != expected)
                {
                    Mod.Log.Warning("[watch] the video player didn't take the pick (no permission to change it in this room?)");
                    Say(_ui, "The room didn't let you change this video player.");
                }
            }

            _ui.Text(_title, now < _noticeUntil ? _notice
                : _starting ? "Starting…"
                : url.Length == 0 ? "Nothing playing"
                : TitleOf(_ui, url));
            var progress = state == 0 ? null : PlexPanel.Progress(_ui, player);
            _ui.Text(_time, progress is var (at, length, _) ? $"{Clock(at)} / {Clock(length)}"
                : url.Length == 0 ? "" : state == 0 ? "Stopped" : "Loading…");
            _ui.Usable(_back, progress is not null);
            _ui.Usable(_forward, progress is not null);
            _ui.Usable(_pause, url.Length > 0);
            _ui.Usable(_stop, state != 0);
            _ui.Show(_screen, Players.Count > 1);
            if (Players.Count > 1)
                _ui.Text(_screen, $"Screen {Players.FindIndex(p => ReferenceEquals(p, player)) + 1} of {Players.Count}");
            if (_playing == (state == 2)) return;
            _playing = state == 2;
            _ui.Icon(_ui.Find(_pause, "Icon - Change Icon Here"), _playing ? _pauseIcon : _playIcon);
        }

        private static string Clock(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(@"h\:mm\:ss");
    }
}
