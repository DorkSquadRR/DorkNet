// "Videos" for the old watch.
//
// The game still has the watch from before 2022 (AGUI): 3D buttons, square
// pages, and a home page that is a grid of buttons. When the game runs with
// that one, its home page gets a "Videos" button, and what VideoWatchPage does
// on the new watch happens on a page made like the old ones. What it shows and
// how it talks to the server is shared; this is only how it looks.
//
// How a page gets into the old watch (2023-03-21):
//   • RecRoom.Core.WatchUI is a stack of pages ("flows"), and PushFlow takes
//     any WatchUIFlow, also one that isn't from the game's own list.
//   • Ours is a copy of the photo page, the simplest there is: a header, whose
//     Home, Back and Expand buttons work by themselves, and an empty body.
//   • Buttons, text field, slider and labels are copies from the events page.
//
// Old pages don't scroll and have no drop-downs. Lists turn over like there,
// with arrows at the top right, and a choice gets a page of its own, with
// Back leading to where it was opened.
//
// The page is drawn anew a few times a second: each part says where it goes
// and what it shows (see Board), and only what changed reaches the game.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DorkNet.ClientMod;

internal static partial class VideoWatchPage
{
    private const float OldLookSeconds = 0.25f, OldDrawSeconds = 0.1f;
    private const string OldLibraries = "libraries", OldQueue = "queue", OldPeople = "people", OldSwitches = "switches";
    private const string PickSubtitles = "pick:subtitles", PickSound = "pick:sound", PickQuality = "pick:quality", PickLanguage = "pick:language", PickFound = "pick:found";

    private static OldWatchUi? _old;
    private static bool _oldOff, _oldShown;
    private static int _oldFailures;
    private static float _lookAtOld;
    private static object? _oldHome; // while it is on show
    private static OldHomeButton? _oldButton;
    private static OldPage? _oldPage;

    /// <summary>Whether the old watch shows a page of ours, or its home page.
    /// Costs next to nothing with the new one.</summary>
    private static bool LookAtOldWatch(float now)
    {
        if (_oldOff || _ui is not { } ui) return false;
        if (now < _lookAtOld) return _oldShown;
        _lookAtOld = now + OldLookSeconds;
        try
        {
            // The game takes the watch away between two looks, on the way to another room.
            if (_oldPage is not null && !ui.Alive(_oldPage.Node)) DropOldPage();
            var watch = ui.OldWatch();
            if (watch is null)
            {
                _oldHome = null;
                if (_oldPage is not null) _oldPage.Shown = false;
                return _oldShown = false;
            }
            if (_old is null)
            {
                var made = new OldWatchUi(Mod.ResolveType);
                if (made.Missing.Count > 0)
                {
                    _oldOff = true;
                    Mod.Log.Warning($"[watch] no video page on the old watch: this game version lacks {string.Join(", ", made.Missing)}");
                    return false;
                }
                _old = made;
            }
            var top = _old.Top(watch);
            _oldHome = top is not null && _old.IsHome(top) ? top : null;
            if (_oldPage is not null) _oldPage.Shown = top is not null && WatchUi.Same(top, _oldPage.Node);
            return _oldShown = _oldHome is not null || _oldPage is { Shown: true };
        }
        catch (Exception ex)
        {
            OldFailed("looking at the watch", ex);
            return false;
        }
    }

    /// <summary>For a page that went with its watch: only its pictures are left.</summary>
    private static void DropOldPage()
    {
        _oldPage?.Free();
        _oldPage = null;
    }

    private static void UpdateOldWatch(float now)
    {
        try
        {
            if (_oldPage is { Shown: true } page) page.Update(now);
            else if (_oldHome is { } home && _old!.Alive(home))
            {
                if (_oldButton is null || !WatchUi.Same(_oldButton.Home, home)) _oldButton = new OldHomeButton(_old, home);
                _oldButton.Update(now);
            }
        }
        catch (Exception ex) { OldFailed("drawing the page", ex); }
    }

    /// <summary>Opens the page there; false when the game runs with the new
    /// watch, or can't show it.</summary>
    internal static bool OpenOnOldWatch()
    {
        if (_oldOff || _old is not { } ui || ui.OldWatch() is not { } watch) return false;
        try
        {
            if (_oldPage is not null && !ui.Alive(_oldPage.Node)) DropOldPage();
            _oldPage ??= new OldPage(ui, watch);
            _oldPage.Open(watch);
            _lookAtOld = 0;
            return true;
        }
        catch (Exception ex)
        {
            OldFailed("opening the page", ex);
            return false;
        }
    }

    /// <summary>One mistake costs the player the view it is in, not the whole
    /// page; it's gone only when they keep coming. The new watch's page stays
    /// as it is either way.</summary>
    private static void OldFailed(string doing, Exception ex)
    {
        const int tooMany = 5;
        _oldOff = ++_oldFailures >= tooMany;
        var cause = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
        Mod.Log.Warning($"[watch] {(_oldOff ? "no video page on the old watch anymore" : "the old watch's video page starts over")} after an error {doing}: {cause.GetType().Name}: {cause.Message}");
        Mod.Log.Warning($"[watch] {ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains(nameof(VideoWatchPage)))?.Trim()}");
        _oldPage?.StartOver();
        if (!_oldOff) return;
        _oldShown = false;
        try { _oldButton?.Hide(); }
        catch { /* gone with its page */ }
    }

    private static Action OldSafe(Action what) => () =>
    {
        if (_off || _oldOff) return;
        try { what(); }
        catch (Exception ex) { OldFailed("handling a press", ex); }
    };

    /// <summary>Like Ask, but an answer this can't read costs no more than
    /// other mistakes here.</summary>
    private static void OldAsk(WatchUi ui, string path, string? body, Action<JsonElement?> done) =>
        Plex.Run(ui, path, body, answer => OldSafe(() => done(answer))());

    /// <summary>"Videos" among the buttons of the old home page.</summary>
    private sealed class OldHomeButton
    {
        private const int Fits = 12; // four in a row, three rows
        private const int Narrow = 20, Wide = 150; // left and right of them

        public readonly object Home;
        private readonly OldWatchUi _ui;
        private object? _button;
        private bool? _narrow;
        private float _next;

        public OldHomeButton(OldWatchUi ui, object home) => (_ui, Home) = (ui, home);

        public void Update(float now)
        {
            if (now < _next) return;
            _next = now + OldLookSeconds;
            var grid = _ui.Find(Home, "ButtonGrid");
            if (!_ui.Alive(_button))
            {
                if (!AnythingToShow) return;
                // One that opens a page. What it shows when pointed at is about that page.
                var like = _ui.Find(grid, "BackpackButton");
                _button = _ui.Copy(like, grid, "DorkNetVideosButton", null, "Tooltip");
                _ui.Click(_button, OldSafe(() => OpenOnOldWatch()));
                _ui.Icon(_ui.Find(_button, "Icon"), Draw(_ui, "videos", (x, y) =>
                    x > 0.08 && x < 0.92 && y > 0.2 && y < 0.8 && !(x > 0.4 && x < 0.66 && Math.Abs(y - 0.5) < (0.66 - x) * 0.62)));
                if (_ui.TryFind(grid, "ThisEventButton") is { } next) _ui.PlaceBefore(_button, next);
                Mod.Log.Msg("[watch] video button added to the old watch's home page");
            }
            if (AnythingToShow) _ui.Text(_ui.Find(_button!, "LabelText"), WithSuggestions("Videos"));
            _ui.Show(_button!, AnythingToShow);
            // Another column when they'd need a fourth row.
            var narrow = _ui.Children(grid).Count(b => _ui.ActiveInScene.Invoke(_ui.Go(b), null) is true) > Fits;
            if (narrow == _narrow || _narrow is null && !narrow) return;
            _narrow = narrow;
            var side = narrow ? Narrow : Wide;
            _ui.Pad(grid, side, side, 0, 0);
        }

        public void Hide()
        {
            if (_ui.Alive(_button)) _ui.Show(_button!, false);
        }
    }

    private readonly record struct Box(float X, float Y, float W, float H)
    {
        public float Right => X + W;
        public float Bottom => Y + H;

        /// <summary>One of several next to each other.</summary>
        public Box Part(int i, int of, float gap)
        {
            var width = (W - gap * (of - 1)) / of;
            return this with { X = X + i * (width + gap), W = width };
        }
    }

    /// <summary>The colors the old pages use, one for each kind of button.</summary>
    private static class Paint
    {
        public const int Go = 0x0086FF, Main = 0xFF6400, Tool = 0x6900C1; // leads somewhere; picked, or what one came for; does something
    }

    /// <summary>An area to draw on, always 1280 wide: the watch's own page is,
    /// except for the bigger one on a computer screen, where everything grows
    /// with it. Between Begin and End everything on it says what it is and
    /// where; what wasn't mentioned is hidden. Parts are kept by name, and
    /// only changes reach the game.</summary>
    private sealed class Board
    {
        public const float Width = 1280;
        private const float Edge = 16, SmallerBy = 0.74f;

        private sealed class Part
        {
            public object Node = null!, Text = null!;
            public object? Detail, Picture, Icon; // on a button
            public Frame? Frame;
            public Action? Press;
            public Box At;
            public (float Size, float Shrink, OldWatchUi.Align Align, bool Wrap)? Style;
            public (float Size, bool Over, bool Detailed, bool Icon, bool Text, float Width, float Height)? Look;
            public string? Says, Adds;
            public object? Draws;
            public int Color = -1;
            public bool Usable = true, Used, Shown;
        }

        private readonly OldWatchUi _ui;
        private readonly object _around, _node, _key, _word, _slider, _picture;
        private readonly Dictionary<string, Part> _parts = new();
        private (float, float) _fits;

        public Board(OldWatchUi ui, object events, object around)
        {
            (_ui, _around, _node) = (ui, around, ui.NewNode(around, "Board"));
            _word = ui.Copy(ui.Find(events, "NoCreatedEvents/Text"), _node, "Text to copy");
            _slider = ui.Copy(ui.Find(events, "EventAccessibilitySlider"), _node, "Slider to copy");
            _picture = ui.Copy(ui.Find(events, "[PlayerEventButton]/RoomImage/Image"), _node, "Picture to copy");
            ui.WholePicture(_picture);

            // A button with all it can have: a picture that covers it, an icon,
            // its name and a second line.
            _key = ui.Copy(ui.Find(events, "NoCreatedEvents/CreateEventButton"), _node, "Button to copy", null, "Tooltip");
            var text = ui.Find(_key, "BG/Text");
            void Add(object like, string name)
            {
                var made = ui.Duplicate(like, ui.Parent(text));
                ui.Rename(made, name);
                ui.PlaceBefore(made, text);
                ui.InFront(made);
                ui.Show(made, false);
            }
            Add(_picture, "Picture");
            Add(ui.Find(ui.Find(events, "PagingControls/NextButton"), "ImageContainer/Image"), "Icon");
            Add(text, "Detail");
        }

        /// <summary>For parts that aren't drawn anew.</summary>
        public object Node => _node;

        /// <summary>Takes on the size of the page; its own height, or 0 as long
        /// as the page isn't laid out.</summary>
        public float Fit()
        {
            var (width, height) = _ui.SizeOf(_around);
            if (width < 100) return 0;
            var scale = width / Width;
            if (_fits == (width, height)) return height / scale;
            _fits = (width, height);
            Put(_node, new(0, 0, Width, height / scale));
            _ui.Scale(_node, scale);
            return height / scale;
        }

        public void Begin()
        {
            foreach (var part in _parts.Values) part.Used = false;
        }

        public void End()
        {
            foreach (var part in _parts.Values)
            {
                if (part.Used == part.Shown) continue;
                _ui.Show(part.Node, part.Shown = part.Used);
                if (!part.Used) part.Frame?.Want(_ui, null);
            }
            // One picture each time, so nothing stutters.
            foreach (var part in _parts.Values)
                if (part.Used && part.Frame?.Update(_ui) == true) break;
        }

        /// <summary>Lets go of the pictures, while the page isn't on show.</summary>
        public void Rest()
        {
            foreach (var part in _parts.Values) part.Frame?.Want(_ui, null);
        }

        /// <summary>The same once the frames themselves are gone.</summary>
        public void Free()
        {
            foreach (var part in _parts.Values) part.Frame?.Free(_ui);
        }

        private Part Use(string id, object like, Box at)
        {
            if (!_parts.TryGetValue(id, out var part))
            {
                part = _parts[id] = new Part { Node = _ui.Duplicate(like, _node) };
                _ui.Rename(part.Node, id);
                // On from the start: a text takes on the alignment it was copied
                // with when it first shows, whatever it was given before.
                _ui.Show(part.Node, part.Shown = true);
            }
            part.Used = true;
            if (at != part.At) Put(part.Node, part.At = at);
            return part;
        }

        public void Put(object node, Box at) => _ui.Place(node, new(0, 1), new(0, 1), new(0, 1), new(at.X, -at.Y), new(at.W, at.H));

        /// <summary>A text. One that's too long gets smaller first, down to
        /// <paramref name="shrink"/>.</summary>
        public void Word(string id, Box at, string text, float size = 32, OldWatchUi.Align align = OldWatchUi.Align.Left, bool wrap = false, float shrink = 0)
        {
            var part = Use(id, _word, at);
            var style = (size, shrink, align, wrap);
            if (part.Style != style)
            {
                part.Style = style;
                _ui.Style(part.Node, size, align, shrink);
                _ui.TextFit(part.Node, wrap);
                // It may have been a text of one line in another view.
                if (wrap) _ui.OwnHeight(part.Node);
            }
            if (part.Says != text) _ui.Text(part.Node, part.Says = text);
        }

        public void Picture(string id, Box at, string path)
        {
            var part = Use(id, _picture, at);
            (part.Frame ??= new Frame(part.Node)).Want(_ui, path);
        }

        /// <summary>A button. <paramref name="detail"/> is a second, smaller
        /// line below the name, or above it if <paramref name="over"/>.</summary>
        public void Key(string id, Box at, string text, Action press, int color = Paint.Tool, float size = 34,
            string detail = "", bool over = false, object? icon = null, bool usable = true)
        {
            var part = KeyPart(id, at, press, color, usable);
            var look = (size, over, detail.Length > 0, icon is not null, text.Length > 0, at.W, at.H);
            if (part.Look != look)
            {
                part.Look = look;
                // An icon alone in the middle, or before the name.
                var left = icon is not null && text.Length > 0 ? at.H * 0.86f : Edge;
                var side = at.H * (text.Length > 0 ? 0.46f : 0.52f);
                if (icon is not null) Put(part.Icon!, new(text.Length > 0 ? at.H * 0.34f : (at.W - side) / 2, (at.H - side) / 2, side, side));
                _ui.Show(part.Icon!, icon is not null);

                var (small, first, second) = (size * SmallerBy, size * 1.25f, size * SmallerBy * 1.3f);
                var free = (at.H - first - second) / 2; // above and below both lines
                if (detail.Length == 0) _ui.Fill(part.Text, left, Edge);
                else if (over) _ui.Fill(part.Text, left, Edge, free + second, free);
                else _ui.Fill(part.Text, left, Edge, free, free + second);
                _ui.Style(part.Text, size, OldWatchUi.Align.Middle, shrink: Math.Min(size, 20));
                _ui.TextFit(part.Text, wrap: false);
                if (detail.Length > 0)
                {
                    if (over) _ui.Fill(part.Detail!, left, Edge, free, free + first);
                    else _ui.Fill(part.Detail!, left, Edge, free + first, free);
                    _ui.Style(part.Detail!, small, OldWatchUi.Align.Middle, shrink: Math.Min(small, 18));
                    _ui.TextFit(part.Detail!, wrap: false);
                }
                _ui.Show(part.Detail!, detail.Length > 0);
            }
            if (part.Says != text) _ui.Text(part.Text, part.Says = text);
            if (part.Adds != detail) _ui.Text(part.Detail!, part.Adds = detail);
            if (icon is not null && !ReferenceEquals(part.Draws, icon)) _ui.Icon(part.Icon!, part.Draws = icon);
        }

        /// <summary>A button that is a picture; with <paramref name="name"/>
        /// on it if there is none.</summary>
        public void Tile(string id, Box at, string? picture, string name, Action press)
        {
            var part = KeyPart(id, at, press, Paint.Go, true);
            if (part.Frame is null)
            {
                part.Frame = new Frame(part.Picture!);
                _ui.Fill(part.Picture!);
                _ui.Show(part.Picture!, true);
                _ui.Fill(part.Text, Edge, Edge, Edge, Edge);
                _ui.Style(part.Text, 28, OldWatchUi.Align.Middle, shrink: 18);
                _ui.TextFit(part.Text, wrap: true);
            }
            part.Frame.Want(_ui, picture);
            var says = picture is null ? name : "";
            if (part.Says != says) _ui.Text(part.Text, part.Says = says);
        }

        private Part KeyPart(string id, Box at, Action press, int color, bool usable)
        {
            var part = Use(id, _key, at);
            if (part.Text is null)
            {
                (part.Text, part.Detail) = (_ui.Find(part.Node, "BG/Text"), _ui.Find(part.Node, "BG/Detail"));
                (part.Picture, part.Icon) = (_ui.Find(part.Node, "BG/Picture"), _ui.Find(part.Node, "BG/Icon"));
                _ui.Click(part.Node, OldSafe(() => part.Press?.Invoke()));
            }
            part.Press = press;
            if (part.Color != color) _ui.Paint(part.Node, part.Color = color);
            if (part.Usable != usable) _ui.Usable(part.Node, part.Usable = usable);
            return part;
        }

        /// <summary>A slider there, and its node.</summary>
        public object Slider(string id, Box at) => Use(id, _slider, at).Node;

        /// <summary>A label's node, for what writes it itself.</summary>
        public object Label(string id, Box at, float size, OldWatchUi.Align align)
        {
            var part = Use(id, _word, at);
            if (part.Style is not null) return part.Node;
            part.Style = (size, 0, align, false);
            _ui.Style(part.Node, size, align);
            _ui.TextFit(part.Node, wrap: false);
            return part.Node;
        }
    }

    /// <summary>What the server last said about the room and what's on.</summary>
    private sealed class OldRoom
    {
        public string Url; // changes with the quality
        public List<(string Name, string Detail, long? Id)> Subtitles = new(), Sounds = new(), Qualities = new();
        public long? Subtitle, Sound, Quality;
        public string? Adding; // the language of subtitles on their way
        public string Problem = "";
        public List<(string Name, string State)> People = new();
        public string PeopleFacts = "";
        public List<UpNextEntry>? Queue; // null: this server has none
        public bool Autoplay;
        public bool Asked, Known; // the server was asked, and it knows

        public OldRoom(string url) => Url = url;
    }

    private sealed class OldPage
    {
        // Buttons are solid: their sides stick out, so they need room between them.
        private const float Side = 40, Top = 12, Gap = 28, TabHeight = 66, ToolHeight = 62, ArrowWidth = 76, PagerWidth = 300, RowHeight = 76, TallRow = 96;
        private const float AskSeconds = 2, AskAgainSeconds = 10, KeepPickSeconds = 5;

        public readonly object Node;
        public bool Shown
        {
            get => _shown;
            set
            {
                if (_shown && !value) _board.Rest();
                _shown = value;
            }
        }

        private readonly OldWatchUi _ui;
        private readonly object _fieldNode, _field;
        private readonly Board _board;
        private readonly Stack<string> _trail = new(); // where Back leads
        private readonly Dictionary<string, int> _turned = new(); // how far each list was turned
        private SeekBar? _seek;
        private Loudness? _loudness;
        private string _view = Continue, _title = "", _hint = "", _typed = "", _words = "", _fieldFor = "";
        private Box _fieldAt;
        private float _typedAt, _next;
        private bool _shown;
        private Listing? _listing; // on show; kept when it's asked for again, until the new one is there

        // What's on.
        private Film? _film;
        private OldRoom _room = new("");
        private float _askAt, _keepPicks;
        private bool _asking, _may;
        private int _changes; // of ours to the queue

        // Looking for subtitles.
        private int _language, _searches;
        private string _said = "";
        private List<(string Name, string Detail, long Id)> _found = new();

        public OldPage(OldWatchUi ui, object watch)
        {
            _ui = ui;
            Node = ui.NewPage(watch, "[DorkNetVideosScreen]", back =>
            {
                if (_off || _oldOff) back(); // the page does nothing any more; the way out stays
                else OldSafe(() =>
                {
                    if (_trail.Count > 0) Turn(_trail.Pop());
                    else back();
                })();
            });
            var area = ui.NewNode(Node, "Videos");
            ui.Wants(area, stretchX: 1, stretchY: 1);
            var events = ui.PagePrefab(watch, "EventsScreen");
            _board = new Board(ui, events, area);
            _fieldNode = ui.Copy(ui.Find(events, "SearchField/SearchInputField"), _board.Node, "Search", null,
                "ValidatedButtonInputField", "DisabledAltRenderedObject", "AccountRestrictedVisibilityObject");
            _field = ui.Field(_fieldNode);
            var last = ui.ReadTextSetting.Invoke(null, new object[] { LastLanguage, "" }) as string;
            _language = Array.FindIndex(Languages, l => l.Code == last);
            Mod.Log.Msg("[watch] video page made for the old watch");
        }

        /// <summary>From the start, on top of what the watch shows.</summary>
        public void Open(object watch)
        {
            _trail.Clear();
            ClearField();
            Turn(_playing ? Controls : Continue);
            _ui.Push(watch, Node);
        }

        // ── Getting around ──

        private void Turn(string view)
        {
            (_view, _next) = (view, 0);
        }

        /// <summary>One further in, from where Back returns.</summary>
        private void Enter(string view)
        {
            _trail.Push(_view);
            _turned.Remove(view);
            Turn(view);
        }

        private void Tab(string view)
        {
            _trail.Clear();
            ClearField();
            Turn(view);
        }

        private void Back() => Turn(_trail.Count > 0 ? _trail.Pop() : Controls);

        private void ClearField()
        {
            _ui.SetFieldText(_field, "");
            (_typed, _words) = ("", "");
        }

        private static bool Inside(string view) => view.StartsWith(Entry, StringComparison.Ordinal) || view.StartsWith(Clip, StringComparison.Ordinal);
        private static bool Room(string view) => view is Controls or OldQueue or OldPeople or OldSwitches || view.StartsWith("pick:", StringComparison.Ordinal);

        public void Free() => _board.Free();

        /// <summary>After an error: away from the view that had it.</summary>
        public void StartOver()
        {
            _trail.Clear();
            (_listing, _room, _film) = (null, new OldRoom(""), null);
            _view = Room(_view) && Plex.Enabled ? Recent : Controls; // or what is there instead
            _next = Plex.Now(_ui) + 1;
        }

        public void Update(float now)
        {
            if (now < _next) return;
            _next = now + OldDrawSeconds;
            var height = _board.Fit();
            if (height <= 0) return; // not laid out yet

            var watching = Players.Count > 0 && (_owns || _playing);
            var library = Players.Count > 0 && Plex.Enabled;
            var tube = Players.Count > 0 && MayTube;
            if (library)
            {
                LoadLibraries(_ui, now);
                LookForContinue(_ui, now);
            }
            // Somewhere we can still be, now.
            var clip = _view.StartsWith(Clip, StringComparison.Ordinal);
            if (Room(_view) ? !watching : clip || _view == Tube ? !tube : !library || _view == Continue && _anyToContinue == false)
            {
                _trail.Clear();
                _view = library ? _anyToContinue == false ? Recent : Continue : watching ? Controls : tube ? Tube : _view;
            }
            Verify(_ui, now);
            Follow(now, watching);

            _board.Begin();
            var all = new Box(Side, Top, Board.Width - 2 * Side, height - 2 * Top);
            var field = false;
            if (Players.Count == 0 || !watching && !library && !tube)
            {
                Middle(all, Players.Count == 0 ? "There is no video player in this room." : "Nothing is playing. Only this room's owners can start a video.");
                Title("Videos");
            }
            else if (_view != Controls && Room(_view)) Pick(all, now);
            else if (Inside(_view))
            {
                var listing = Look(_view, now);
                if (clip && FilmOf(_view[Clip.Length..]) is { } known) listing.Film = known; // more about it comes in
                Title(listing.Heading ?? "Videos");
                if (listing.Film is { } film) Details(all, film, now);
                else Cards(all, listing, now);
            }
            else
            {
                Tabs(all with { H = TabHeight }, watching, library, tube);
                var rest = Below(all, TabHeight);
                Title("Videos");
                if (_view == Controls) WhatIsOn(rest, now);
                else
                {
                    field = true;
                    Field(rest with { H = ToolHeight, W = rest.W - PagerWidth - Gap }, now);
                    var address = _words.Length == 0 ? _view : _view == Tube ? TubeSearch + _words
                        : "search:" + (_words.Length > MaxWords ? _words[..MaxWords] : _words);
                    if (address == OldLibraries) Libraries(rest);
                    else Cards(rest, Look(address, now), now, tools: true);
                }
            }
            _ui.Show(_fieldNode, field);
            _board.End();
        }

        private static Box Below(Box all, float height) => new(all.X, all.Y + height + Gap, all.W, all.H - height - Gap);

        private void Title(string title)
        {
            if (title != _title) _ui.Title(Node, _title = title);
        }

        private void Middle(Box all, string text) => _board.Word("message", all, text, 38, OldWatchUi.Align.Middle, wrap: true);

        /// <summary>A list or title, asked for again when it's old without
        /// going blank meanwhile.</summary>
        private Listing Look(string address, float now)
        {
            var latest = VideoWatchPage.Open(address, now);
            if (!latest.Complete && latest.Items.Count == 0) LoadMore(_ui, latest, now);
            if (_listing is null || _listing.Address != address || latest.Complete || latest.Items.Count > 0) _listing = latest;
            latest.Used = now;
            return _listing;
        }

        // ── Browsing ──

        private void Tabs(Box row, bool watching, bool library, bool tube)
        {
            var tabs = new List<(string Name, string View)>();
            if (watching) tabs.Add((WithSuggestions(NowPlaying), Controls));
            if (library && _anyToContinue == true) tabs.Add(("Continue", Continue));
            if (library) tabs.AddRange(new[] { ("Recent", Recent), ("Library", OldLibraries) });
            if (tube) tabs.Add(("YouTube", Tube));
            for (var i = 0; i < tabs.Count; i++)
            {
                var view = tabs[i].View;
                var on = view == _view || view == OldLibraries && (_view == History || _view.StartsWith(Section, StringComparison.Ordinal));
                _board.Key("tab " + i, row.Part(i, tabs.Count, Gap), tabs[i].Name, () => Tab(view), on ? Paint.Main : Paint.Go, size: 32);
            }
        }

        private void Field(Box at, float now)
        {
            // The field's frame sticks out this far on both sides.
            const float frame = 30;
            if (at != _fieldAt)
            {
                _fieldAt = at;
                _board.Put(_fieldNode, at with { X = at.X + frame, W = at.W - 2 * frame });
            }
            var hint = _view == Tube ? "Search YouTube or paste a link" : "Search films and shows";
            if (hint != _hint) _ui.FieldHint(_field, _hint = hint);
            var typed = _ui.FieldText(_field).Trim();
            if (typed != _typed || _fieldFor != _view) (_typed, _typedAt, _fieldFor) = (typed, now, _view);
            if (now - _typedAt >= (_view == Tube ? TubeTypingSeconds : TypingSeconds)) _words = typed.Length >= 2 ? typed : "";
        }

        private void Libraries(Box area)
        {
            if (_libraries is null)
            {
                Middle(area, "Loading…");
                return;
            }
            const int columns = 3;
            const float height = 104;
            var all = _libraries.Select(l => (l.Title, View: Section + l.Id)).Prepend((Title: "History", View: History)).ToList();
            var grid = Below(area, ToolHeight);
            var rows = Fits(grid, height);
            var (from, to, _) = Turned(area, OldLibraries, all.Count, columns * rows);
            for (var i = from; i < to; i++)
            {
                var (title, view) = all[i];
                _board.Key("library " + (i - from), Cell(grid, i - from, columns, height), title, () => Enter(view), Paint.Go, size: 38);
            }
        }

        /// <summary>How many rows of that height have room.</summary>
        private static int Fits(Box area, float height, float gap = Gap) => Math.Max(1, (int)((area.H + gap + 0.5f) / (height + gap)));

        /// <summary>The place of one of a list, with <paramref name="gap"/>
        /// between the rows.</summary>
        private static Box Cell(Box area, int i, int columns, float height, float gap = Gap)
        {
            var row = new Box(area.X, area.Y + i / columns * (height + gap), area.W, height);
            return row.Part(i % columns, columns, Gap);
        }

        /// <summary>Titles as on a shelf: two rows of posters, or of wide
        /// pictures, each with its name below. With <paramref name="tools"/>
        /// the search field is in the row above.</summary>
        private void Cards(Box area, Listing l, float now, bool tools = false)
        {
            l.Used = now;
            var under = Below(area, ToolHeight);
            if (l.Items.Count == 0)
            {
                Middle(tools ? under : area, WhyEmpty(l));
                return;
            }
            const float rowGap = 20, pictureGap = 10, detailHeight = 32;
            var columns = l.Wide ? 4 : 5;
            var nameHeight = l.Wide ? 64f : 36f;
            var words = pictureGap + nameHeight + detailHeight;
            var width = area.Part(0, columns, Gap).W;
            var known = Math.Max(l.Items.Count, l.Total);

            var shelf = tools ? under : area;
            var rows = l.Wide ? Fits(shelf, width * 9 / 16 + words, rowGap) : 2;
            if (!tools && known > rows * columns)
            {
                shelf = under; // the arrows need a row
                rows = l.Wide ? Fits(shelf, width * 9 / 16 + words, rowGap) : 2;
                _board.Word("many", area with { H = ToolHeight, W = area.W - PagerWidth - Gap }, $"{known} {(l.Wide ? "videos" : "titles")}", 32);
            }
            // As big as fits, in both directions.
            var height = (shelf.H - (rows - 1) * rowGap) / rows;
            var picture = l.Wide ? new Box(0, 0, width, width * 9 / 16) : new Box(0, 0, 0, Math.Min(height - words, width * 3 / 2));
            if (!l.Wide) picture = picture with { W = picture.H * 2 / 3 };
            height = Math.Min(height, picture.H + words + 24);

            var (from, to, more) = Turned(area, l.Address, l.Items.Count, rows * columns, l.Total);
            if (more && !l.Complete) LoadMore(_ui, l, now);
            for (var i = from; i < to; i++)
            {
                var (item, id, at) = (l.Items[i], "title " + (i - from), Cell(shelf, i - from, columns, height, rowGap));
                _board.Tile(id, picture with { X = at.X + (at.W - picture.W) / 2, Y = at.Y }, item.Picture, item.Title, () => Enter(item.View));
                var name = new Box(at.X, at.Y + picture.H + pictureGap, at.W, nameHeight);
                _board.Word(id + " name", name, item.Title, 28, l.Wide ? OldWatchUi.Align.Top : OldWatchUi.Align.Middle, wrap: l.Wide, shrink: 20);
                _board.Word(id + " detail", new(at.X, name.Bottom, at.W, detailHeight), item.Detail, 23, OldWatchUi.Align.Middle, shrink: 18);
            }
        }

        /// <summary>Which of a list to show with that many on a page, and the
        /// arrows to turn it at the top right; and whether its end is near.</summary>
        private (int From, int To, bool More) Turned(Box area, string list, int count, int each, int total = -1)
        {
            var pages = Math.Max(1, (Math.Max(count, total) + each - 1) / each);
            var at = Math.Clamp(_turned.GetValueOrDefault(list), 0, pages - 1);
            if (pages > 1)
            {
                var row = new Box(area.Right - PagerWidth, area.Y, PagerWidth, ToolHeight);
                // An arrow that leads nowhere isn't there; the other one stays where it is.
                if (at > 0) _board.Key("previous", row with { W = ArrowWidth }, "", () => TurnTo(list, at - 1), icon: Shape("back"));
                _board.Word("pages", new(row.X + ArrowWidth + 8, row.Y, row.W - 2 * ArrowWidth - 16, row.H), $"{at + 1} of {pages}", 30, OldWatchUi.Align.Middle, shrink: 22);
                if (at < pages - 1) _board.Key("next", row with { X = row.Right - ArrowWidth, W = ArrowWidth }, "", () => TurnTo(list, at + 1), icon: Shape("on"));
            }
            return (Math.Min(count, at * each), Math.Min(count, (at + 1) * each), (at + 2) * each > count);
        }

        private void TurnTo(string list, int page) => (_turned[list], _next) = (page, 0);

        /// <summary>The icons for turning pages and for playing.</summary>
        private object Shape(string name) => Draw(_ui, name, name switch
        {
            "back" => (x, y) => x > 0.24 && x < 0.72 && Math.Abs(y - 0.5) < (x - 0.24) * 0.85,
            "on" => (x, y) => x > 0.28 && x < 0.76 && Math.Abs(y - 0.5) < (0.76 - x) * 0.85,
            "play" => (x, y) => x > 0.2 && x < 0.9 && Math.Abs(y - 0.5) < (0.9 - x) * 0.6,
            "pause" => (x, y) => y > 0.1 && y < 0.9 && (x > 0.18 && x < 0.42 || x > 0.58 && x < 0.82),
            "stop" => (x, y) => x > 0.15 && x < 0.85 && y > 0.15 && y < 0.85,
            "start" => (x, y) => y > 0.14 && y < 0.86 && x > 0.12 && x < 0.26 || x > 0.3 && x < 0.88 && Math.Abs(y - 0.5) < (x - 0.3) * 0.62,
            _ => throw new ArgumentException(name),
        });

        /// <summary>Whether a text likely takes more than one line.</summary>
        private static bool Long(string text, float size, float width) => text.Length * size * 0.56f > width;

        private void Details(Box all, Film film, float now)
        {
            var picture = film.Picture is null ? default : film.Wide ? new Box(all.X, all.Y + 8, 560, 315) : new Box(all.X, all.Y + 8, 380, 570);
            if (film.Picture is not null) _board.Picture("poster", picture, film.Picture);
            var x = film.Picture is null ? all.X : picture.Right + 44;
            var right = new Box(x, all.Y, all.Right - x, all.H);

            const float size = 52;
            var title = Long(film.Title, size, right.W) ? 130f : 68f;
            _board.Word("title", right with { H = title }, film.Title, size, OldWatchUi.Align.TopLeft, wrap: true, shrink: 34);
            var y = right.Y + title;
            _board.Word("facts", right with { Y = y, H = 42 }, film.Facts, 30, shrink: 22);
            y += 42 + 24;
            _board.Key("play", new(right.X, y, Math.Min(right.W, 460), 96), PlayText(film, _owns), () =>
            {
                if (_owns) Play(film, film.Position);
                else Queue(_ui, film);
            }, Paint.Main, 36, icon: film.CanPlay && _owns ? Shape("play") : null, usable: film.CanPlay && (_owns || film.Video is null));
            y += 96 + Gap;
            if (_owns && film.CanPlay)
            {
                var more = new List<(string, Action)> { ("Add to queue", () => Queue(_ui, film)) };
                if (film.Position > 0) more.Add(("Start over", () => Play(film, 0)));
                for (var i = 0; i < more.Count; i++)
                    _board.Key("film " + i, new(right.X + i * (240 + Gap), y, 240, RowHeight), more[i].Item1, more[i].Item2, size: 30);
                y += RowHeight + Gap;
            }
            if (film.CanPlay)
            {
                var hint = PlayHint(film, _owns, now);
                var height = Long(hint, 26, right.W) ? 74f : 40f;
                _board.Word("hint", right with { Y = y, H = height }, hint, 26, OldWatchUi.Align.TopLeft, wrap: true);
                y += height + 16;
            }
            if (film.Summary.Length > 0 && all.Bottom - y > 40)
                _board.Word("summary", right with { Y = y, H = all.Bottom - y }, film.Summary, 28, OldWatchUi.Align.TopLeft, wrap: true);
        }

        private void Play(Film film, double from)
        {
            Start(_ui, film, from);
            Enter(Controls); // says how it goes; Back returns to the film
        }

        // ── What's on ──

        private void Do(Action<object> what)
        {
            if (_player is not { } player || _ui.IsNull(player)) return;
            what(player);
            _next = 0;
        }

        /// <summary>Keeps up with the chosen screen and the server's view of
        /// the room.</summary>
        private void Follow(float now, bool watching)
        {
            if (!watching || !Room(_view) || _player is not { } player || _ui.IsNull(player)) return;
            var url = Plex.VideoUrl(_ui, player);
            // Only another quality: what's shown stays until the server has
            // answered, or half the page would go away for a moment.
            if (_room.Url != url && _may == May && SameTitle(_room.Url, url)) (_room.Url, _askAt) = (url, 0);
            if (_room.Url != url || _may != May)
            {
                // Another video: nothing about the last one holds.
                (_may, _askAt, _film, _keepPicks) = (May, 0, null, 0);
                _room = new OldRoom(url);
                _searches++;
                if (_view.StartsWith("pick:", StringComparison.Ordinal))
                {
                    _trail.Clear();
                    _view = Controls;
                }
            }
            _film = FilmOn(_ui, now, url, _film);
            if (now >= _askAt && !_asking) AskRoom(url);
        }

        private static bool SameTitle(string one, string other) =>
            IsTitle(one) && IsTitle(other) && one.Split('-')[0] == other.Split('-')[0];

        private void AskRoom(string url)
        {
            _asking = true;
            var changes = _changes;
            OldAsk(_ui, "room/view", new JsonObject { ["VideoUrl"] = LinkOf(url) }.ToJsonString(), answer =>
            {
                _asking = false;
                // Not our room after all, or a server without this.
                _askAt = Plex.Now(_ui) + (answer is null ? AskAgainSeconds : AskSeconds);
                if (url != _room.Url) return;
                _room.Asked = true;
                if (answer is not { } json) return;
                if (changes != _changes)
                {
                    _askAt = 0; // from before our last change, which it would undo on screen
                    return;
                }
                _room = Read(json, url);
            });
        }

        private OldRoom Read(JsonElement json, string url)
        {
            static long? Picked(JsonElement id) => id.ValueKind == JsonValueKind.Number ? id.GetInt64() : null;
            static List<(string, string, long?)> Choices(JsonElement from, string id) =>
                from.EnumerateArray().Select(t => (Words(t, "Title"), t.TryGetProperty("Detail", out var d) ? d.GetString() ?? "" : "", (long?)t.GetProperty(id).GetInt64())).ToList();
            var room = new OldRoom(url)
            {
                Asked = true, Known = true,
                Subtitles = Choices(json.GetProperty("Subtitles"), "Id"), Sounds = Choices(json.GetProperty("Sounds"), "Id"),
                Qualities = Choices(json.GetProperty("Qualities"), "Kbps"),
                Subtitle = Picked(json.GetProperty("Subtitle")), Sound = Picked(json.GetProperty("Sound")), Quality = Picked(json.GetProperty("Quality")),
            };
            room.Subtitles.Insert(0, ("Off", "", null));
            room.Sounds.Insert(0, ("Usual track", "", null));
            // Not there on servers that don't tell.
            if (json.TryGetProperty("Adding", out var adding) && adding.ValueKind == JsonValueKind.Object)
            {
                if (adding.GetProperty("Failed").GetBoolean()) room.Problem = "Plex couldn't get those. Try others.";
                else room.Adding = LanguageOf(Words(adding, "Language"));
            }
            // An answer from before the last pick would undo it on screen.
            if (Plex.Now(_ui) < _keepPicks)
                (room.Subtitle, room.Sound, room.Quality, room.Adding) = (_room.Subtitle, _room.Sound, _room.Quality, _room.Adding ?? room.Adding);
            (room.People, room.PeopleFacts) = PeopleOf(json.GetProperty("Players"), room.Subtitle is not null);
            if (json.TryGetProperty("Queue", out var queue))
            {
                room.Queue = QueueOf(json, queue, () => PlayNext(_ui, url, () => _askAt = 0),
                    (id, change) => Change("room/queue/edit", new JsonObject { ["Entry"] = id, ["Change"] = change }));
                room.Autoplay = json.GetProperty("Autoplay").GetBoolean();
            }
            return room;
        }

        private void Change(string path, JsonObject body)
        {
            _changes++;
            OldAsk(_ui, path, body.ToJsonString(), answer =>
            {
                if (answer is null) Say(_ui, "The server didn't take that. Try again.");
                _changes++;
                (_askAt, _askSuggestionsAt) = (0, 0);
            });
        }

        private void WhatIsOn(Box all, float now)
        {
            if (_player is not { } player || _ui.IsNull(player)) return;
            var (url, state) = (_room.Url, Plex.Playback(_ui, player));
            var waiting = VideoRoom.Waiting(player);
            var progress = waiting || state == 0 ? null : Plex.Progress(_ui, player);

            // The picture, and next to it what it is and how far.
            const float top = 336;
            var picture = _film is not { Picture: not null } film ? default : film.Wide ? new Box(all.X, all.Y, 496, 279) : new Box(all.X, all.Y, top * 2 / 3, top);
            if (_film?.Picture is { } path) _board.Picture("on", picture, path);
            var x = picture.W > 0 ? picture.Right + 40 : all.X;
            var right = new Box(x, all.Y, all.Right - x, 0);
            var (title, facts) = WhatsOn(_ui, now, player, url, _film);
            _board.Word("title", right with { H = 64 }, title, 50, shrink: 32);
            _board.Word("facts", right with { Y = right.Y + 66, H = 40 }, May && _room.Problem.Length > 0 && now >= _noticeUntil ? _room.Problem : facts, 28, shrink: 22);
            if (url.Length > 0)
            {
                var slider = _board.Slider("seek", right with { Y = right.Y + 124, H = 54 });
                var at = _board.Label("at", right with { Y = right.Y + 184, H = 38, W = right.W / 2 }, 28, OldWatchUi.Align.Left);
                var length = _board.Label("length", new(right.X + right.W / 2, right.Y + 184, right.W / 2, 38), 28, OldWatchUi.Align.Right);
                _seek ??= new SeekBar(_ui, _ui.Slider(slider), at, length);
                _seek.Update(now, player, progress);
                Transport(right with { Y = right.Y + 244, H = 92 }, player, state, waiting, progress is not null);
            }

            var rest = url.Length > 0 ? Below(all, top) : Below(all, 110);
            var choices = new List<(string Caption, string Chosen, string View)>();
            if (url.Length > 0 && May && _room.Known)
            {
                // The picked one may be gone from the list, and the list may be empty.
                static string Chosen(List<(string Name, string Detail, long? Id)> from, long? id) =>
                    from.FirstOrDefault(c => c.Id == id).Name ?? from.FirstOrDefault().Name ?? "";
                if (_room.Subtitles.Count > 1 || CanSearch)
                    choices.Add(("Subtitles", _room.Adding is { } language ? $"Getting {language}…" : Chosen(_room.Subtitles, _room.Subtitle), PickSubtitles));
                if (_room.Sounds.Count > 2) choices.Add(("Sound", Chosen(_room.Sounds, _room.Sound), PickSound));
                if (_room.Qualities.Count > 1) choices.Add(("Quality", Chosen(_room.Qualities, _room.Quality), PickQuality));
            }
            for (var i = 0; i < choices.Count; i++)
            {
                var (caption, chosen, view) = choices[i];
                _board.Key("choice " + i, (rest with { H = TallRow }).Part(i, 3, Gap), chosen, () => Enter(view), detail: caption, over: true, size: 32);
            }
            if (choices.Count > 0 || url.Length > 0 && May && !_room.Asked) rest = Below(rest, TallRow); // so nothing jumps when they come

            var pages = new List<(string Text, Action Press)>();
            if (_room.Queue is { } queue && (Plex.Enabled || MayTube || queue.Count > 0))
                pages.Add((queue.Count == 0 ? "Up next" : $"Up next ({queue.Count})", () => Enter(OldQueue)));
            if (_room.People.Count > 0) pages.Add((_room.PeopleFacts.Split('.')[0], () => Enter(OldPeople)));
            if (Switches(player).Count > 0) pages.Add(("Options", () => Enter(OldSwitches)));
            if (Players.Count > 1) pages.Add(($"Screen {PlayerNumber} of {Players.Count}", () => { NextPlayer(); _next = 0; }));
            for (var i = 0; i < pages.Count; i++)
                _board.Key("page " + i, (rest with { H = RowHeight }).Part(i, Math.Max(3, pages.Count), Gap), pages[i].Text, pages[i].Press, size: 32);
            rest = Below(rest, RowHeight);

            var volume = rest with { H = 54 };
            _board.Word("volume", volume with { W = 230 }, "Your volume", 32);
            // The handle sticks out at the end of the bar.
            var loud = _board.Slider("loudness", volume with { X = volume.X + 250, W = volume.W - 430 });
            _loudness ??= new Loudness(_ui, loud);
            _loudness.Update();
            _board.Word("percent", volume with { X = volume.Right - 110, W = 110 }, $"{VideoVolume.Own * 100:0} %", 32, OldWatchUi.Align.Right);
        }

        private void Transport(Box row, object player, int state, bool waiting, bool moves)
        {
            if (!May)
            {
                _board.Word("whose", row, "Only this room's owners control the video.", 30, wrap: true);
                return;
            }
            var keys = new List<(string Text, string? Icon, float Width, Action Press, bool Usable)>
            {
                ("", "start", 1, () => Do(p => Plex.SeekTo(_ui, p, 0)), moves),
                ("-30 s", null, 1.15f, () => Do(p => Plex.Seek(_ui, p, -30)), moves),
                (waiting ? "Start now" : "", waiting ? null : state == 2 ? "pause" : "play", 1.9f, () => Do(p => PlayOrPause(_ui, p)), true),
                ("+30 s", null, 1.15f, () => Do(p => Plex.Seek(_ui, p, 30)), moves),
            };
            if (_owns) keys.Add(("", "stop", 1, () => Do(p => Plex.SetPlayback(_ui, p, 0)), state != 0));
            var one = Math.Min(130, (row.W - (keys.Count - 1) * Gap) / keys.Sum(k => k.Width));
            var x = row.X;
            for (var i = 0; i < keys.Count; i++)
            {
                var (text, icon, width, press, usable) = keys[i];
                _board.Key("transport " + i, row with { X = x, W = width * one }, text, press, i == 2 ? Paint.Main : Paint.Tool, 32, icon: icon is null ? null : Shape(icon), usable: usable);
                x += width * one + Gap;
            }
        }

        /// <summary>What can be turned on and off here.</summary>
        private List<(string Name, string Says, bool On, Action Turn)> Switches(object player)
        {
            var all = new List<(string, string, bool, Action)>();
            if (_owns && _everyone is not null)
                all.Add(("Everyone can control", "Anyone in the room can pause, skip and pick subtitles.", _everyone == true, () => LetEveryone(_ui, _everyone != true)));
            if (MpvScreens.StateOf(player) is null) return all;
            all.Add(("Stats for nerds", "Numbers about the video, on the screen. Only you see them.", MpvScreens.ShowStats, () => MpvScreens.ShowStats = !MpvScreens.ShowStats));
            if (VideoLight.Available)
                all.Add(("Light up the room", "The video shines on what is around the screen. Only you see it.", VideoLight.On, () => VideoLight.Set(_ui, !VideoLight.On)));
            return all;
        }

        // ── Pages of their own for the room's choices ──

        /// <summary>Servers that know "Everyone can control" can search too.</summary>
        private bool CanSearch => IsTitle(_room.Url) && _everyone is not null;

        private void Pick(Box all, float now)
        {
            // What a page has above its list, left of the arrows.
            var tools = all with { H = ToolHeight, W = all.W - PagerWidth - Gap };
            switch (_view)
            {
                case PickSubtitles:
                    Title("Subtitles");
                    if (CanSearch)
                    {
                        _board.Key("find", tools.Part(0, 2, Gap), _language < 0 ? "Find more online" : $"Find {Languages[_language].Name} online",
                            () => { if (_language < 0) Enter(PickLanguage); else Search(_language); }, size: 30);
                        if (_language >= 0) _board.Key("languages", tools.Part(1, 2, Gap), "Other languages", () => Enter(PickLanguage), size: 30);
                    }
                    Options(all, _room.Subtitles, _room.Subtitle, id =>
                    {
                        (_room.Subtitle, _room.Adding, _room.Problem) = (id, null, "");
                        Choose(_ui, _room.Url, "subtitles", id, Answered);
                    }, tools: CanSearch);
                    break;
                case PickSound:
                    Title("Sound");
                    Options(all, _room.Sounds, _room.Sound, id =>
                    {
                        _room.Sound = id;
                        Choose(_ui, _room.Url, "sound", id, Answered);
                    });
                    break;
                case PickQuality:
                    Title("Quality");
                    Options(all, _room.Qualities, _room.Quality, id =>
                    {
                        _room.Quality = id;
                        Convert(_ui, _room.Url, (int)(id ?? 0), Answered);
                    });
                    break;
                case PickLanguage:
                    PickALanguage(all);
                    break;
                case PickFound:
                    Title("Subtitles");
                    _board.Word("said", tools, _said, 32, shrink: 24);
                    Rows(all, PickFound, _found.Count, 2, TallRow, (i, at, id) =>
                    {
                        var (name, detail, track) = _found[i];
                        _board.Key(id, at, name, () => Add(track), size: 28, detail: detail);
                    });
                    break;
                case OldQueue:
                    UpNext(all, now);
                    break;
                case OldPeople:
                    Title("In this room");
                    _board.Word("facts", tools with { W = tools.W - 300 }, _room.PeopleFacts, 32, shrink: 24);
                    if (May && _player is { } player && !_ui.IsNull(player) && Plex.Playback(_ui, player) == 2
                        && !VideoRoom.Waiting(player) && Plex.Progress(_ui, player) is not null)
                        _board.Key("sync", tools with { X = tools.Right - 280, W = 280 }, "Sync everyone", () => Do(p => VideoRoom.SyncAll(_ui, p)), size: 30);
                    Rows(all, OldPeople, _room.People.Count, 1, 56, (i, at, id) =>
                    {
                        _board.Word(id + " name", at with { W = at.W * 0.55f }, _room.People[i].Name, 34);
                        _board.Word(id + " state", at with { X = at.X + at.W * 0.57f, W = at.W * 0.43f }, _room.People[i].State, 30, OldWatchUi.Align.Right);
                    }, gap: 14);
                    break;
                case OldSwitches:
                    Title("Options");
                    if (_player is not { } on || _ui.IsNull(on)) break;
                    var switches = Switches(on);
                    for (var i = 0; i < switches.Count; i++)
                    {
                        var (name, says, isOn, turn) = switches[i];
                        var row = Cell(all with { Y = all.Y + 12 }, i, 1, 92);
                        _board.Word("switch " + i, row with { H = 48, W = row.W - 220 }, name, 38);
                        _board.Word("switched " + i, row with { Y = row.Y + 50, H = 38, W = row.W - 220 }, says, 27, shrink: 22);
                        _board.Key("turn " + i, new(row.Right - 180, row.Y + 8, 180, RowHeight), isOn ? "On" : "Off", () => { turn(); _next = 0; }, isOn ? Paint.Main : Paint.Go);
                    }
                    break;
            }
        }

        /// <summary>What the server says now is after our pick.</summary>
        private void Answered() => (_askAt, _keepPicks) = (0, 0);

        /// <summary>A list, below a row for <paramref name="tools"/> or for
        /// arrows if it needs one.</summary>
        private void Rows(Box area, string list, int count, int columns, float height, Action<int, Box, string> draw, float gap = Gap, bool tools = true)
        {
            var grid = tools || count > columns * Fits(area, height, gap) ? Below(area, ToolHeight) : area;
            var (from, to, _) = Turned(area, list, count, columns * Fits(grid, height, gap));
            for (var i = from; i < to; i++) draw(i, Cell(grid, i - from, columns, height, gap), $"{list} {i - from}");
        }

        /// <summary>One of these for the room; a pick leads back.</summary>
        private void Options(Box area, List<(string Name, string Detail, long? Id)> options, long? picked, Action<long?> pick, bool tools = false)
        {
            if (!_room.Known)
            {
                Middle(area, _room.Asked ? "The server doesn't know this video." : "Loading…");
                return;
            }
            Rows(area, _view, options.Count, 2, options.Any(o => o.Detail.Length > 0) ? TallRow : RowHeight, (i, at, row) =>
            {
                var (name, detail, id) = options[i];
                _board.Key(row, at, name, () =>
                {
                    Back();
                    if (id == picked) return;
                    _keepPicks = Plex.Now(_ui) + KeepPickSeconds;
                    pick(id);
                }, id == picked ? Paint.Main : Paint.Go, size: 30, detail: detail);
            }, tools: tools);
        }

        private void PickALanguage(Box all)
        {
            Title("Subtitles in which language?");
            // The last one first: most look for the same language each time.
            var order = Enumerable.Range(0, Languages.Length).OrderBy(i => i != _language).ToList();
            Rows(all, PickLanguage, order.Count, 4, RowHeight, (i, at, id) =>
            {
                var language = order[i];
                _board.Key(id, at, Languages[language].Name, () => Search(language), language == _language ? Paint.Main : Paint.Go, size: 32);
            }, tools: false);
        }

        private void Search(int language)
        {
            var ((name, code), search) = (Languages[language], ++_searches);
            if (language != _language)
            {
                _language = language;
                _ui.WriteTextSetting.Invoke(null, new object[] { LastLanguage, code });
                _ui.SaveSettings.Invoke(null, null);
            }
            (_found, _said) = (new(), $"Looking for {name} subtitles…");
            Enter(PickFound);
            OldAsk(_ui, "room/subtitles/search", new JsonObject { ["VideoUrl"] = _room.Url, ["Language"] = code }.ToJsonString(), answer =>
            {
                if (search != _searches) return; // looking for others by now
                if (answer is { } json)
                    _found = json.GetProperty("Found").EnumerateArray().Select(f => (Words(f, "Name"), Words(f, "Detail"), f.GetProperty("Id").GetInt64())).ToList();
                _said = answer is null ? "Plex couldn't search for them. Try again later."
                    : _found.Count == 0 ? $"Plex found no {name} subtitles for this."
                    : $"{name} subtitles, best match first";
            });
        }

        /// <summary>Has Plex download these. They turn on for the room by
        /// themselves once it has.</summary>
        private void Add(long id)
        {
            var url = _room.Url;
            (_room.Adding, _room.Problem, _keepPicks) = (Languages[_language].Name, "", Plex.Now(_ui) + KeepPickSeconds);
            _trail.Clear();
            Turn(Controls);
            OldAsk(_ui, "room/subtitles/add", new JsonObject { ["VideoUrl"] = url, ["Id"] = id }.ToJsonString(), answer =>
            {
                if (url != _room.Url) return;
                Answered();
                VideoRoom.AskSoon();
                if (answer is not null) return;
                _room.Adding = null;
                Say(_ui, "Plex couldn't get those. Try others.");
            });
        }

        private void UpNext(Box all, float now)
        {
            Title("Up next");
            var queue = _room.Queue ?? new();
            var tools = all with { H = ToolHeight, W = all.W - PagerWidth - Gap };
            var auto = _owns && LinkOf(_room.Url).Length > 0 && _room.Queue is not null;
            if (auto)
                _board.Key("auto", tools with { W = 380 }, "Play automatically", () =>
                {
                    _room.Autoplay = !_room.Autoplay;
                    Change("room/autoplay", new JsonObject { ["VideoUrl"] = LinkOf(_room.Url), ["On"] = _room.Autoplay });
                }, _room.Autoplay ? Paint.Main : Paint.Go, size: 30);
            if (now < _noticeUntil)
                _board.Word("facts", auto ? tools with { X = tools.X + 380 + Gap, W = tools.W - 380 - Gap } : tools, _notice, 28, wrap: true, shrink: 20);
            if (queue.Count == 0)
                Middle(Below(all, ToolHeight), $"Nothing yet. Open a video and {(_owns ? "add it to the queue" : "suggest it")}.");
            Rows(all, OldQueue, queue.Count, 1, 84, (i, at, id) =>
            {
                const float key = 200;
                var entry = queue[i];
                var right = at.Right;
                void Button(string name, string? text, Action? press, int color)
                {
                    if (text is null || press is null) return;
                    _board.Key(id + name, new(right - key, at.Y + 6, key, at.H - 12), text, press, color, size: 30);
                    right -= key + Gap;
                }
                Button(" no", entry.No, entry.OnNo, Paint.Tool);
                Button(" yes", entry.Yes, entry.OnYes, i == 0 ? Paint.Main : Paint.Tool);
                _board.Word(id + " title", new(at.X, at.Y, right - at.X, 46), entry.Title, 34, shrink: 26);
                _board.Word(id + " facts", new(at.X, at.Y + 46, right - at.X, 36), entry.Facts, 26);
            }, gap: 22, tools: auto || now < _noticeUntil);
        }
    }
}
