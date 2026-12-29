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
// with buttons at the bottom, and a choice gets a page of its own, with Back
// leading to where it was opened.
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

/// <summary>Building blocks of the old watch.</summary>
internal sealed class OldWatchUi : WatchUi
{
    /// <summary>TextMeshPro's numbers for where a text goes.</summary>
    public enum Align { Left = 513, Middle = 514, Right = 516, TopLeft = 257 }

    private readonly MethodInfo _top, _onStack, _push, _pop, _pages, _pageName, _pagePrefab;
    private readonly MethodInfo _prepare, _setHeader, _background, _setBackground, _scanline, _setScanline, _setTitle, _back;
    private readonly MethodInfo _setKeyClick, _setBaseColor, _state, _repaint, _pressed, _pointedAt;
    private readonly MethodInfo _oldWholeSteps, _slid, _slideMoved, _slideLeft;
    private readonly MethodInfo _fontSize, _autoSize, _smallest, _largest, _align;
    private readonly ConstructorInfo _newKeyClick, _newSlid, _newSlide;
    private readonly Type _pageType, _homeType, _headerType, _keyType, _keyBase, _slider3dType, _handleType;

    public OldWatchUi(Func<string, Type?> resolve) : base(resolve)
    {
        var watch = T("RecRoom.Core.WatchUI");
        _top = M(watch, "PeekFlow");
        _onStack = M(watch, "IsFlowOnStack", "StackedUIFlowBase");
        _push = M(watch, "PushFlow", "StackedUIFlowBase", "String");
        _pop = M(watch, "PopFlow");
        _pages = M(watch, "get_flowResources");
        var page = T("AGUI.StackedUI.StackedUIBase+FlowPrefabResourceReference");
        _pageName = M(page, "get_TypeName");
        _pagePrefab = M(page, "NJPKDACAEMF");

        _pageType = T("WatchUIFlow");
        _homeType = T("AGUI.StackedUI.HomeScreenFlow");
        _prepare = M(_pageType, "Initialize", "StackedUIBase");
        _setHeader = M(_pageType, "set_screenHeader", "ScreenHeader");
        (_background, _setBackground) = (M(_pageType, "get_backgroundColor"), M(_pageType, "set_backgroundColor", "Color"));
        (_scanline, _setScanline) = (M(_pageType, "get_largeScanlineColor"), M(_pageType, "set_largeScanlineColor", "Color"));
        _headerType = T("ScreenHeader");
        _setTitle = M(_headerType, "set_Title", "String");
        _back = M(_headerType, "Button_Back");

        _keyType = T("AGUI.StackedUI.Button3D");
        _setKeyClick = M(_keyType, "set_OnClick", "OnButton3DClick");
        _newKeyClick = C(ParameterType(_setKeyClick));
        _keyBase = T("AGUI.StackedUI.Button3DBase");
        _setBaseColor = M(_keyBase, "set_BaseColor", "Color");
        _state = M(_keyBase, "get_currentSelectionState");
        _repaint = M(_keyBase, "DoStateTransition", "SelectionState", "Boolean");
        _pressed = M(_keyBase, "get_ButtonPressed");
        _pointedAt = M(_keyBase, "get_PointerPressed");

        _slider3dType = T("AGUI.StackedUI.Slider3D");
        _handleType = T("SliderHandleButton");
        _oldWholeSteps = M(_slider3dType, "set_UseWholeNumbers", "Boolean");
        _slid = M(_slider3dType, "set_onValueChanged", "SliderEvent");
        _slideMoved = M(_slider3dType, "set_OnSlider3DValueChanged", "OnSlider3DValueUpdateEvent");
        _slideLeft = M(_slider3dType, "set_OnSlider3DReleased", "OnSlider3DValueUpdateEvent");
        (_newSlid, _newSlide) = (C(ParameterType(_slid)), C(ParameterType(_slideMoved)));

        _fontSize = M(_textType, "set_fontSize", "Single");
        _autoSize = M(_textType, "set_enableAutoSizing", "Boolean");
        _smallest = M(_textType, "set_fontSizeMin", "Single");
        _largest = M(_textType, "set_fontSizeMax", "Single");
        _align = M(_textType, "set_alignment", "TextAlignmentOptions");
        _pictureType = T("UnityEngine.UI.RawImage"); // the old pages show theirs in plain ones
    }

    // ── The watch ─────────────────────────────────────────────────────────

    /// <summary>The page on show, as a node.</summary>
    public object? Top(object watch) =>
        _top.Invoke(watch, null) is { } page && !IsNull(page) ? ComponentTransform.Invoke(page, null) : null;

    public bool IsHome(object page) => Part(page, _homeType) is not null;

    /// <summary>Shows a page made here on top of the others. One that is
    /// already open further down is returned to.</summary>
    public void Push(object watch, object page)
    {
        var flow = Part(page, _pageType);
        if (_onStack.Invoke(watch, new[] { flow }) is not true) _push.Invoke(watch, new[] { flow, null });
        else
            for (var i = 0; i < 20 && Top(watch) is { } top && !Same(top, page); i++) _pop.Invoke(watch, null);
    }

    /// <summary>One of the watch's own pages to copy from, which stays as it is.</summary>
    public object PagePrefab(object watch, string name)
    {
        var pages = _pages.Invoke(watch, null);
        for (var i = 0; i < Count(pages); i++)
            if (Item(pages, i) is { } page && _pageName.Invoke(page, null) as string == name && _pagePrefab.Invoke(page, null) is { } prefab && !IsNull(prefab))
                return ComponentTransform.Invoke(prefab, null)!;
        throw new MissingMemberException($"the old watch has no {name}");
    }

    /// <summary>An empty page with a header, not open yet. Back does what
    /// <paramref name="back"/> says; it gets what the button did before.</summary>
    public object NewPage(object watch, string name, Action<Action> back)
    {
        const string like = "PhotoImageScreen";
        var prefab = PagePrefab(watch, like);
        var page = Copy(prefab, ComponentTransform.Invoke(watch, null)!, name, null, like);
        Show(Find(page, "Body"), false);
        var (flow, from) = (AddPart(page, _pageType), Part(prefab, _pageType)!);
        var header = PartBelow(page, _headerType);
        _setHeader.Invoke(flow, new[] { header });
        _setBackground.Invoke(flow, new[] { _background.Invoke(from, null) });
        _setScanline.Invoke(flow, new[] { _scanline.Invoke(from, null) });
        _prepare.Invoke(flow, new[] { watch });
        Click(Find(page, "BackButton"), () => back(() => _back.Invoke(header, null)));
        return page;
    }

    public void Title(object page, string title)
    {
        var label = Find(page, "TitleText");
        Text(label, title); // also sets the direction and adds the letters
        // The header writes its title again whenever it refreshes.
        _setTitle.Invoke(PartBelow(page, _headerType), new object[] { InDrawingOrder(title).Text });
    }

    // ── Parts ─────────────────────────────────────────────────────────────

    public override void Click(object node, Action done)
    {
        var click = _newKeyClick.Invoke(null);
        _addClick.Invoke(click, new[] { _toAction.Invoke(null, new object[] { done }) });
        _setKeyClick.Invoke(PartBelow(node, _keyType), new[] { click });
    }

    public override void Usable(object node, bool usable) => _interactable.Invoke(PartBelow(node, _keyBase), new object[] { usable });

    /// <summary>The color of a button, as 0xRRGGBB.</summary>
    public void Paint(object node, int color)
    {
        var key = PartBelow(node, _keyBase);
        _setBaseColor.Invoke(key, new[] { ColorOf(color) });
        // It takes that color on when it shows, or when its state changes.
        if (ActiveInScene.Invoke(Go(node), null) is true) _repaint.Invoke(key, new[] { _state.Invoke(key, null), true });
    }

    private object ColorOf(int color) =>
        NewColor.Invoke(new object[] { (color >> 16 & 255) / 255f, (color >> 8 & 255) / 255f, (color & 255) / 255f, 1f });

    /// <summary>How a label writes. With <paramref name="shrink"/> a text that
    /// is too long gets smaller first, down to that size.</summary>
    public void Style(object node, float size, Align align, float shrink = 0)
    {
        var label = PartBelow(node, _textType);
        _autoSize.Invoke(label, new object[] { shrink > 0 });
        _fontSize.Invoke(label, new object[] { size });
        if (shrink > 0)
        {
            _smallest.Invoke(label, new object[] { shrink });
            _largest.Invoke(label, new object[] { size });
        }
        _align.Invoke(label, new[] { Value(_align, (int)align) });
    }

    public override object Picture(object node, byte[] image)
    {
        var (texture, frame) = (Decode(image), PartBelow(node, _pictureType));
        _setTexture.Invoke(frame, new[] { texture });
        _setGraphicColor.Invoke(frame, new[] { ColorOf(0xFFFFFF) });
        return texture;
    }

    /// <summary>The old slider moves in steps with a mark for each, and tells
    /// the page it is from.</summary>
    public override object Slider(object node)
    {
        var slider = PartBelow(node, _slider3dType);
        _oldWholeSteps.Invoke(slider, new object[] { false });
        _wholeSteps.Invoke(slider, new object[] { false });
        _slid.Invoke(slider, new[] { _newSlid.Invoke(null) });
        foreach (var tell in new[] { _slideMoved, _slideLeft }) tell.Invoke(slider, new[] { _newSlide.Invoke(null) });
        _slideFrom.Invoke(slider, new object[] { 0f });
        _slideUpTo.Invoke(slider, new object[] { 1f });
        foreach (var mark in Children(Find(node, "Background")).ToList()) Show(mark, false);
        return slider;
    }

    /// <summary>By the pointer, or by a hand on its handle.</summary>
    public override bool Held(object slider)
    {
        if (base.Held(slider)) return true;
        var handle = PartBelow(ComponentTransform.Invoke(slider, null)!, _handleType);
        return _pressed.Invoke(handle, null) is true || _pointedAt.Invoke(handle, null) is true;
    }
}

internal static partial class VideoWatchPage
{
    private const float OldLookSeconds = 0.25f, OldDrawSeconds = 0.1f;
    private const string OldLibraries = "libraries", OldQueue = "queue", OldPeople = "people";
    private const string PickSubtitles = "pick:subtitles", PickSound = "pick:sound", PickQuality = "pick:quality", PickLanguage = "pick:language", PickFound = "pick:found";

    private static OldWatchUi? _old;
    private static bool _oldOff, _oldShown;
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
            if (_oldPage is not null && !_old.Alive(_oldPage.Node)) _oldPage = null; // the watch is another one now
            if (_oldPage is not null) _oldPage.Shown = top is not null && WatchUi.Same(top, _oldPage.Node);
            return _oldShown = _oldHome is not null || _oldPage is { Shown: true };
        }
        catch (Exception ex)
        {
            OldFailed("looking at the watch", ex);
            return false;
        }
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
    private static bool OpenOnOldWatch()
    {
        if (_oldOff || _old is not { } ui || ui.OldWatch() is not { } watch) return false;
        try
        {
            if (_oldPage is null || !ui.Alive(_oldPage.Node)) _oldPage = new OldPage(ui, watch);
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

    /// <summary>Leaves the new watch's page as it is.</summary>
    private static void OldFailed(string doing, Exception ex)
    {
        (_oldOff, _oldShown) = (true, false);
        var cause = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
        Mod.Log.Warning($"[watch] no video page on the old watch after an error {doing}: {cause.GetType().Name}: {cause.Message}");
        Mod.Log.Warning($"[watch] {ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains(nameof(VideoWatchPage)))?.Trim()}");
        try { _oldButton?.Hide(); }
        catch { /* gone with its page */ }
    }

    private static Action OldSafe(Action what) => () =>
    {
        if (_off || _oldOff) return;
        try { what(); }
        catch (Exception ex) { OldFailed("handling a press", ex); }
    };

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

        /// <summary>One of several next to each other, with these shares of the width.</summary>
        public Box Part(int i, float[] shares, float gap)
        {
            var all = W - gap * (shares.Length - 1);
            var before = shares.Take(i).Sum() / shares.Sum() * all + gap * i;
            return new(X + before, Y, all * shares[i] / shares.Sum(), H);
        }
    }

    /// <summary>The colors the old pages use for the same things.</summary>
    private static class Paint
    {
        public const int Tab = 0x0086FF, Picked = 0xFF6400, Tool = 0x6900C1, Card = 0x1D3F8A;
    }

    /// <summary>An area to draw on. Between Begin and End everything on it
    /// says what it is and where; what wasn't mentioned is hidden. Parts are
    /// kept by name, and only changes reach the game.</summary>
    private sealed class Board
    {
        private const float Edge = 16, SmallerBy = 0.76f;

        private sealed class Part
        {
            public object Node = null!, Text = null!;
            public object? Detail, Picture; // on a button
            public Frame? Frame;
            public Action? Press;
            public Box At, PictureAt;
            public (float Size, OldWatchUi.Align Align, bool Wrap, bool Detailed, float Left, float Height)? Style;
            public string? Says, Adds;
            public int Color = -1;
            public bool Usable = true, Used, Shown;
        }

        private readonly OldWatchUi _ui;
        private readonly object _node, _key, _word, _slider, _picture;
        private readonly Dictionary<string, Part> _parts = new();

        public Board(OldWatchUi ui, object events, object node)
        {
            (_ui, _node) = (ui, node);
            _word = ui.Copy(ui.Find(events, "NoCreatedEvents/Text"), node, "Text to copy");
            _slider = ui.Copy(ui.Find(events, "EventAccessibilitySlider"), node, "Slider to copy");

            _key = ui.Copy(ui.Find(events, "NoCreatedEvents/CreateEventButton"), node, "Button to copy", null, "Tooltip");
            var text = ui.Find(_key, "BG/Text");
            _picture = ui.Copy(ui.Find(events, "[PlayerEventButton]/RoomImage/Image"), node, "Picture to copy");
            var picture = ui.Duplicate(_picture, ui.Parent(text));
            ui.Rename(picture, "Picture");
            ui.PlaceBefore(picture, text);
            ui.Rename(ui.Duplicate(text, ui.Parent(text)), "Detail");
            ui.Show(ui.Find(_key, "Detail"), false);
        }

        public (float Width, float Height) Size => _ui.SizeOf(_node);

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

        private Part Use(string id, object like, Box at)
        {
            if (!_parts.TryGetValue(id, out var part))
            {
                part = _parts[id] = new Part { Node = _ui.Duplicate(like, _node) };
                _ui.Rename(part.Node, id);
            }
            part.Used = true;
            if (at != part.At) Put(part.Node, part.At = at);
            return part;
        }

        private void Put(object node, Box at) => _ui.Place(node, new(0, 1), new(0, 1), new(0, 1), new(at.X, -at.Y), new(at.W, at.H));

        public void Word(string id, Box at, string text, float size = 32, OldWatchUi.Align align = OldWatchUi.Align.Left, bool wrap = false)
        {
            var part = Use(id, _word, at);
            var style = (size, align, wrap, false, 0f, 0f);
            if (part.Style != style)
            {
                part.Style = style;
                _ui.Style(part.Node, size, align);
                _ui.TextFit(part.Node, wrap);
            }
            if (part.Says != text) _ui.Text(part.Node, part.Says = text);
        }

        public void Picture(string id, Box at, string path)
        {
            var part = Use(id, _picture, at);
            (part.Frame ??= new Frame(part.Node)).Want(_ui, path);
        }

        /// <summary>A button, with its text in the middle; or with a picture on
        /// the left and up to two texts next to it.</summary>
        public void Key(string id, Box at, string text, Action press, int color = Paint.Tool, bool usable = true, float size = 34,
            bool left = false, string detail = "", float pictureWidth = 0, string? picture = null)
        {
            var part = Use(id, _key, at);
            if (part.Text is null)
            {
                (part.Text, part.Detail, part.Picture) = (_ui.Find(part.Node, "BG/Text"), _ui.Find(part.Node, "Detail"), _ui.Find(part.Node, "Picture"));
                _ui.Click(part.Node, OldSafe(() => part.Press?.Invoke()));
            }
            part.Press = press;
            var from = pictureWidth > 0 ? pictureWidth + Edge : Edge;
            var style = (size, left ? OldWatchUi.Align.Left : OldWatchUi.Align.Middle, left && pictureWidth > 0, detail.Length > 0, from, at.H);
            if (part.Style != style)
            {
                part.Style = style;
                var small = size * SmallerBy;
                // Below its name if there's more to say, which takes one line.
                _ui.Fill(part.Text, from, Edge, detail.Length > 0 ? 8 : 0, detail.Length > 0 ? small * 1.3f + 10 : 0);
                _ui.Fill(part.Detail!, from, Edge, at.H - small * 1.3f - 10, 10);
                _ui.Style(part.Text, size, style.Item2, shrink: left ? 0 : 20);
                _ui.Style(part.Detail!, small, style.Item2);
                _ui.TextFit(part.Text, wrap: left && pictureWidth > 0);
                _ui.TextFit(part.Detail!, wrap: false);
                _ui.Show(part.Detail!, detail.Length > 0);
            }
            if (part.Says != text) _ui.Text(part.Text, part.Says = text);
            if (part.Adds != detail) _ui.Text(part.Detail!, part.Adds = detail);
            if (part.Color != color) _ui.Paint(part.Node, part.Color = color);
            if (part.Usable != usable) _ui.Usable(part.Node, part.Usable = usable);
            if (pictureWidth <= 0 && part.Frame is null) return;
            var place = new Box(0, 0, pictureWidth, at.H);
            if (part.PictureAt != place)
            {
                Put(part.Picture!, part.PictureAt = place);
                _ui.Show(part.Picture!, pictureWidth > 0);
            }
            part.Frame ??= new Frame(part.Picture!);
            part.Frame.Want(_ui, pictureWidth > 0 ? picture : null);
        }

        /// <summary>A slider there, and its node.</summary>
        public object Slider(string id, Box at) => Use(id, _slider, at).Node;

        /// <summary>A label's node, for what writes it itself.</summary>
        public object Label(string id, Box at, float size, OldWatchUi.Align align)
        {
            var part = Use(id, _word, at);
            if (part.Style is not null) return part.Node;
            part.Style = (size, align, false, false, 0, 0);
            _ui.Style(part.Node, size, align);
            _ui.TextFit(part.Node, wrap: false);
            return part.Node;
        }
    }

    /// <summary>What the server last said about the room and what's on.</summary>
    private sealed class OldRoom
    {
        public readonly string Url;
        public List<(string Name, string Detail, long? Id)> Subtitles = new(), Sounds = new(), Qualities = new();
        public long? Subtitle, Sound, Quality;
        public string? Adding; // the language of subtitles on their way
        public string Problem = "";
        public List<(string Name, string State)> People = new();
        public string PeopleFacts = "";
        public List<UpNextEntry>? Queue; // null: this server has none
        public bool Autoplay;

        public OldRoom(string url) => Url = url;
    }

    private sealed class OldPage
    {
        private const float Side = 40, Gap = 16, TabHeight = 78, FieldHeight = 76, PagingHeight = 76, RowHeight = 80;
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
        private readonly object _area, _fieldNode, _field;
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
            Node = ui.NewPage(watch, "[DorkNetVideosScreen]", back => OldSafe(() =>
            {
                if (_trail.Count > 0) Turn(_trail.Pop());
                else back();
            })());
            _area = ui.NewNode(Node, "Videos");
            ui.Wants(_area, stretchX: 1, stretchY: 1);
            var events = ui.PagePrefab(watch, "EventsScreen");
            _board = new Board(ui, events, _area);
            _fieldNode = ui.Copy(ui.Find(events, "SearchField/SearchInputField"), _area, "Search", null,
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
        private static bool Room(string view) => view is Controls or OldQueue or OldPeople || view.StartsWith("pick:", StringComparison.Ordinal);

        public void Update(float now)
        {
            if (now < _next) return;
            _next = now + OldDrawSeconds;
            var size = _board.Size;
            if (size.Width < 100) return; // not laid out yet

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
            var all = new Box(Side, Gap, size.Width - 2 * Side, size.Height - 2 * Gap);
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
                Title(listing.Heading ?? listing.Film?.Title ?? "Videos");
                if (listing.Film is { } film) Details(all, film, now);
                else Cards(all, listing, now);
            }
            else
            {
                Tabs(all with { H = TabHeight }, watching, library, tube);
                var rest = new Box(all.X, all.Y + TabHeight + Gap, all.W, all.H - TabHeight - Gap);
                if (_view == Controls)
                {
                    Title(WithSuggestions(NowPlaying));
                    WhatIsOn(rest, now);
                }
                else
                {
                    field = true;
                    Title("Videos");
                    Field(rest with { H = FieldHeight }, now);
                    rest = new Box(rest.X, rest.Y + FieldHeight + Gap, rest.W, rest.H - FieldHeight - Gap);
                    var address = _words.Length == 0 ? _view : _view == Tube ? TubeSearch + _words
                        : "search:" + (_words.Length > MaxWords ? _words[..MaxWords] : _words);
                    if (address == OldLibraries) Libraries(rest);
                    else Cards(rest, Look(address, now), now);
                }
            }
            _ui.Show(_fieldNode, field);
            _board.End();
        }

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
            var shares = tabs.Select(t => t.View == Controls ? 1.3f : 1f).ToArray();
            for (var i = 0; i < tabs.Count; i++)
            {
                var view = tabs[i].View;
                var on = view == _view || view == OldLibraries && (_view == History || _view.StartsWith(Section, StringComparison.Ordinal));
                _board.Key("tab " + i, row.Part(i, shares, Gap), tabs[i].Name, () => Tab(view), on ? Paint.Picked : Paint.Tab);
            }
        }

        private void Field(Box at, float now)
        {
            if (at != _fieldAt)
            {
                _fieldAt = at;
                _ui.Place(_fieldNode, new(0, 1), new(0, 1), new(0, 1), new(at.X, -at.Y), new(at.W, at.H));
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
            const float height = 110;
            var all = _libraries.Select(l => (l.Title, View: Section + l.Id)).Prepend((Title: "History", View: History)).ToList();
            var (from, to, _) = Turned(area, OldLibraries, all.Count, columns, height, out var width);
            for (var i = from; i < to; i++)
            {
                var (title, view) = all[i];
                _board.Key("library " + (i - from), Cell(area, i - from, columns, width, height), title, () => Enter(view), i == 0 ? Paint.Tool : Paint.Card);
            }
        }

        private static Box Cell(Box area, int i, int columns, float width, float height) =>
            new(area.X + i % columns * (width + Gap), area.Y + i / columns * (height + Gap), width, height);

        /// <summary>Titles with their picture next to the name: posters three
        /// in a row, wide pictures two.</summary>
        private void Cards(Box area, Listing l, float now)
        {
            l.Used = now;
            if (l.Items.Count == 0)
            {
                Middle(area, WhyEmpty(l));
                return;
            }
            var rows = l.Wide ? 4 : 3;
            var columns = Math.Max(1, (int)MathF.Round(area.W / (l.Wide ? 590 : 390)));
            var height = (area.H - PagingHeight - Gap - (rows - 1) * Gap) / rows;
            var (from, to, more) = Turned(area, l.Address, l.Items.Count, columns, height, out var width, l.Total);
            if (more && !l.Complete) LoadMore(_ui, l, now);
            for (var i = from; i < to; i++)
            {
                var item = l.Items[i];
                _board.Key("card " + (i - from), Cell(area, i - from, columns, width, height), item.Title, () => Enter(item.View), Paint.Card,
                    size: 30, left: true, detail: item.Detail, pictureWidth: height * (l.Wide ? 16 / 9f : 2 / 3f), picture: item.Picture);
            }
        }

        /// <summary>Which of a list to show, with the buttons to turn it below
        /// when it doesn't fit; and whether its end is near.</summary>
        private (int From, int To, bool More) Turned(Box area, string list, int count, int columns, float height, out float width, int total = -1)
        {
            width = (area.W - (columns - 1) * Gap) / columns;
            var known = Math.Max(count, total);
            var rows = Math.Max(1, (int)((area.H + Gap + 1) / (height + Gap)));
            if (known > rows * columns) rows = Math.Max(1, (int)((area.H - PagingHeight + 1) / (height + Gap)));
            var each = rows * columns;
            var pages = Math.Max(1, (known + each - 1) / each);
            var at = Math.Clamp(_turned.GetValueOrDefault(list), 0, pages - 1);
            if (pages > 1)
            {
                var row = new Box(area.X, area.Bottom - PagingHeight, area.W, PagingHeight);
                var shares = new[] { 1f, 1.4f, 1f };
                _board.Key("previous", row.Part(0, shares, Gap), "Previous", () => TurnTo(list, at - 1), Paint.Tab, at > 0);
                _board.Word("pages", row.Part(1, shares, Gap), $"{at + 1} / {pages}", 36, OldWatchUi.Align.Middle);
                _board.Key("next", row.Part(2, shares, Gap), "Next", () => TurnTo(list, at + 1), Paint.Tab, at < pages - 1);
            }
            return (Math.Min(count, at * each), Math.Min(count, (at + 1) * each), (at + 2) * each > count);
        }

        private void TurnTo(string list, int page) => (_turned[list], _next) = (page, 0);

        private void Details(Box all, Film film, float now)
        {
            var (width, height) = film.Wide ? (540f, 304f) : (340f, 510f);
            if (film.Picture is null) width = 0;
            else _board.Picture("poster", new(all.X, all.Y + 10, width, height), film.Picture);
            var x = all.X + (width > 0 ? width + 40 : 0);
            var right = new Box(x, all.Y, all.Right - x, 0);
            _board.Word("title", right with { H = 116 }, film.Title, 46, wrap: true);
            _board.Word("facts", right with { Y = right.Y + 122, H = 42 }, film.Facts, 28);
            var y = right.Y + 182;
            var play = film.CanPlay && (_owns || film.Video is null);
            _board.Key("play", right with { Y = y, H = 96 }, PlayText(film, _owns), () =>
            {
                if (_owns) Play(film, film.Position);
                else Queue(_ui, film);
            }, Paint.Picked, play, 38);
            y += 96 + Gap;
            if (_owns && film.CanPlay)
            {
                var more = new List<(string, Action)>();
                if (film.Position > 0) more.Add(("Start over", () => Play(film, 0)));
                more.Add(("Add to queue", () => Queue(_ui, film)));
                Keys("film", right with { Y = y, H = 78 }, more.Select(m => (m.Item1, m.Item2, Paint.Tool, true)));
                y += 78 + Gap;
            }
            if (film.CanPlay)
            {
                _board.Word("hint", right with { Y = y, H = 72 }, PlayHint(film, _owns, now), 26, OldWatchUi.Align.TopLeft, wrap: true);
                y += 84;
            }
            if (film.Summary.Length > 0 && all.Bottom - y > 40)
                _board.Word("summary", right with { Y = y, H = all.Bottom - y }, film.Summary, 28, OldWatchUi.Align.TopLeft, wrap: true);
        }

        private void Play(Film film, double from)
        {
            Start(_ui, film, from);
            Enter(Controls); // says how it goes; Back returns to the film
        }

        /// <summary>Buttons that share a row.</summary>
        private void Keys(string id, Box row, IEnumerable<(string Text, Action Press, int Color, bool Usable)> keys, float[]? shares = null)
        {
            var all = keys.ToList();
            shares ??= all.Select(_ => 1f).ToArray();
            for (var i = 0; i < all.Count; i++)
                _board.Key($"{id} {i}", row.Part(i, shares, Gap), all[i].Text, all[i].Press, all[i].Color, all[i].Usable);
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

        private void AskRoom(string url)
        {
            _asking = true;
            var changes = _changes;
            Ask(_ui, "room/view", new JsonObject { ["VideoUrl"] = LinkOf(url) }.ToJsonString(), answer =>
            {
                _asking = false;
                // Not our room after all, or a server without this.
                _askAt = Plex.Now(_ui) + (answer is null ? AskAgainSeconds : AskSeconds);
                if (url != _room.Url || answer is not { } json) return;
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
            Ask(_ui, path, body.ToJsonString(), answer =>
            {
                if (answer is null) Say(_ui, "The server didn't take that. Try again.");
                _changes++;
                (_askAt, _askSuggestionsAt) = (0, 0);
            });
        }

        private void WhatIsOn(Box all, float now)
        {
            if (_player is not { } player || _ui.IsNull(player)) return;
            const float pictureHeight = 210;
            var (url, state) = (_room.Url, Plex.Playback(_ui, player));
            var waiting = VideoRoom.Waiting(player);
            var progress = waiting || state == 0 ? null : Plex.Progress(_ui, player);

            var width = _film is not { Picture: not null } film ? 0 : film.Wide ? pictureHeight * 16 / 9 : pictureHeight * 2 / 3;
            if (width > 0) _board.Picture("on", new(all.X, all.Y, width, pictureHeight), _film!.Picture!);
            var x = all.X + (width > 0 ? width + 32 : 0);
            var right = new Box(x, all.Y, all.Right - x, 0);
            var (title, facts) = WhatsOn(_ui, now, player, url, _film);
            _board.Word("title", right with { H = 58 }, title, 44);
            _board.Word("facts", right with { Y = right.Y + 60, H = 42 }, May && _room.Problem.Length > 0 && now >= _noticeUntil ? _room.Problem : facts, 28);
            if (url.Length > 0)
            {
                var slider = _board.Slider("seek", right with { Y = right.Y + 108, H = 58 });
                var at = _board.Label("at", right with { Y = right.Y + 170, H = 40, W = right.W / 2 }, 28, OldWatchUi.Align.Left);
                var length = _board.Label("length", new(right.X + right.W / 2, right.Y + 170, right.W / 2, 40), 28, OldWatchUi.Align.Right);
                _seek ??= new SeekBar(_ui, _ui.Slider(slider), at, length);
                _seek.Update(now, player, progress);
            }

            var y = all.Y + pictureHeight + 24;
            Box Row(float height)
            {
                var row = new Box(all.X, y, all.W, height);
                y += height + Gap;
                return row;
            }
            if (url.Length > 0 && May)
            {
                var keys = new List<(string, Action, int, bool)>
                {
                    ("Start over", () => Do(p => Plex.SeekTo(_ui, p, 0)), Paint.Tab, progress is not null),
                    ("-30 s", () => Do(p => Plex.Seek(_ui, p, -30)), Paint.Tab, progress is not null),
                    (waiting ? "Start now" : state == 2 ? "Pause" : "Play", () => Do(p => PlayOrPause(_ui, p)), Paint.Picked, true),
                    ("+30 s", () => Do(p => Plex.Seek(_ui, p, 30)), Paint.Tab, progress is not null),
                };
                if (_owns) keys.Add(("Stop", () => Do(p => Plex.SetPlayback(_ui, p, 0)), Paint.Tab, state != 0));
                Keys("transport", Row(90), keys, new[] { 1f, 0.8f, 1.3f, 0.8f, 0.8f }.Take(keys.Count).ToArray());
            }
            else if (url.Length > 0) _board.Word("whose", Row(50), "Only this room's owners control the video.", 30);

            var choices = new List<(string, Action, int, bool)>();
            static string Chosen(List<(string Name, string Detail, long? Id)> from, long? id) => from.FirstOrDefault(c => c.Id == id).Name ?? from[0].Name;
            var search = CanSearch;
            if (May && (_room.Subtitles.Count > 1 || search))
                choices.Add((_room.Adding is { } language ? $"Getting {language} subtitles…" : "Subtitles: " + Chosen(_room.Subtitles, _room.Subtitle), () => Enter(PickSubtitles), Paint.Tool, true));
            if (May && _room.Sounds.Count > 2) choices.Add(("Sound: " + Chosen(_room.Sounds, _room.Sound), () => Enter(PickSound), Paint.Tool, true));
            if (May && _room.Qualities.Count > 1) choices.Add(("Quality: " + Chosen(_room.Qualities, _room.Quality), () => Enter(PickQuality), Paint.Tool, true));
            if (choices.Count > 0) Keys("choice", Row(RowHeight), choices);

            var pages = new List<(string, Action, int, bool)>();
            if (_room.Queue is { } queue && (Plex.Enabled || MayTube || queue.Count > 0))
                pages.Add((queue.Count == 0 ? "Up next" : $"Up next ({queue.Count})", () => Enter(OldQueue), Paint.Tool, true));
            if (_room.People.Count > 0) pages.Add((_room.PeopleFacts.Split('.')[0], () => Enter(OldPeople), Paint.Tool, true));
            if (Players.Count > 1) pages.Add(($"Screen {PlayerNumber} of {Players.Count}", () => { NextPlayer(); _next = 0; }, Paint.Tool, true));
            if (pages.Count > 0) Keys("page", Row(RowHeight), pages);

            var switches = new List<(string, Action, int, bool)>();
            static int On(bool on) => on ? Paint.Picked : Paint.Tab;
            if (_owns && _everyone is not null) switches.Add(("Everyone can control", () => { LetEveryone(_ui, _everyone != true); _next = 0; }, On(_everyone == true), true));
            if (MpvScreens.StateOf(player) is not null)
            {
                switches.Add(("Stats for nerds", () => { MpvScreens.ShowStats = !MpvScreens.ShowStats; _next = 0; }, On(MpvScreens.ShowStats), true));
                if (VideoLight.Available) switches.Add(("Light up the room", () => { VideoLight.Set(_ui, !VideoLight.On); _next = 0; }, On(VideoLight.On), true));
            }
            if (switches.Count > 0) Keys("switch", Row(RowHeight), switches);

            var volume = Row(58);
            _board.Word("volume", volume with { W = 250 }, "Your volume", 32);
            var loud = _board.Slider("loudness", volume with { X = volume.X + 260, W = volume.W - 400 });
            _loudness ??= new Loudness(_ui, loud);
            _loudness.Update();
            _board.Word("percent", volume with { X = volume.Right - 120, W = 120 }, $"{VideoVolume.Own * 100:0} %", 32, OldWatchUi.Align.Right);
        }

        // ── Pages of their own for the room's choices ──

        /// <summary>Servers that know "Everyone can control" can search too.</summary>
        private bool CanSearch => IsTitle(_room.Url) && _everyone is not null;

        private void Pick(Box all, float now)
        {
            switch (_view)
            {
                case PickSubtitles:
                    Title("Subtitles");
                    if (CanSearch)
                    {
                        var keys = new List<(string, Action, int, bool)> { (_language < 0 ? "Find online" : $"Find {Languages[_language].Name} online",
                            () => { if (_language < 0) Enter(PickLanguage); else Search(_language); }, Paint.Tool, true) };
                        if (_language >= 0) keys.Add(("Other languages", () => Enter(PickLanguage), Paint.Tool, true));
                        Keys("find", all with { H = RowHeight }, keys);
                        all = new(all.X, all.Y + RowHeight + Gap, all.W, all.H - RowHeight - Gap);
                    }
                    Options(all, _room.Subtitles, _room.Subtitle, id =>
                    {
                        (_room.Subtitle, _room.Adding, _room.Problem) = (id, null, "");
                        Choose(_ui, _room.Url, "subtitles", id, Answered);
                    });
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
                    _board.Word("said", all with { H = 50 }, _said, 32);
                    all = new(all.X, all.Y + 50 + Gap, all.W, all.H - 50 - Gap);
                    Rows(all, PickFound, _found.Count, (i, at, id) =>
                    {
                        var (name, detail, track) = _found[i];
                        _board.Key(id, at, name, () => Add(track), Paint.Card, left: true, size: 30, detail: detail);
                    }, 96);
                    break;
                case OldQueue:
                    UpNext(all, now);
                    break;
                case OldPeople:
                    Title("In this room");
                    var top = all with { H = RowHeight };
                    _board.Word("facts", top with { W = all.W - 340 }, _room.PeopleFacts, 30);
                    if (May && _player is { } player && !_ui.IsNull(player))
                        _board.Key("sync", top with { X = all.Right - 320, W = 320 }, "Sync everyone", () => Do(p => VideoRoom.SyncAll(_ui, p)), Paint.Tool,
                            Plex.Playback(_ui, player) == 2 && !VideoRoom.Waiting(player) && Plex.Progress(_ui, player) is not null);
                    Rows(new(all.X, all.Y + RowHeight + Gap, all.W, all.H - RowHeight - Gap), OldPeople, _room.People.Count, (i, at, id) =>
                    {
                        _board.Word(id + " name", at with { W = at.W * 0.55f }, _room.People[i].Name, 34);
                        _board.Word(id + " state", at with { X = at.X + at.W * 0.57f, W = at.W * 0.43f }, _room.People[i].State, 30, OldWatchUi.Align.Right);
                    }, 60);
                    break;
            }
        }

        /// <summary>What the server says now is after our pick.</summary>
        private void Answered() => (_askAt, _keepPicks) = (0, 0);

        private void Rows(Box area, string list, int count, Action<int, Box, string> draw, float height = RowHeight)
        {
            var (from, to, _) = Turned(area, list, count, 1, height, out var width);
            for (var i = from; i < to; i++) draw(i, Cell(area, i - from, 1, width, height), $"{list} {i - from}");
        }

        /// <summary>One of these for the room; a pick leads back.</summary>
        private void Options(Box area, List<(string Name, string Detail, long? Id)> options, long? picked, Action<long?> pick) =>
            Rows(area, _view, options.Count, (i, at, row) =>
            {
                var (name, detail, id) = options[i];
                _board.Key(row, at, name, () =>
                {
                    Back();
                    if (id == picked) return;
                    _keepPicks = Plex.Now(_ui) + KeepPickSeconds;
                    pick(id);
                }, id == picked ? Paint.Picked : Paint.Card, left: true, size: 30, detail: detail);
            }, options.Any(o => o.Detail.Length > 0) ? 96 : RowHeight);

        private void PickALanguage(Box all)
        {
            Title("Subtitles in which language?");
            // The last one first: most look for the same language each time.
            var order = Enumerable.Range(0, Languages.Length).OrderBy(i => i != _language).ToList();
            const int columns = 4;
            var (from, to, _) = Turned(all, PickLanguage, order.Count, columns, RowHeight, out var width);
            for (var i = from; i < to; i++)
            {
                var language = order[i];
                _board.Key("language " + (i - from), Cell(all, i - from, columns, width, RowHeight), Languages[language].Name,
                    () => Search(language), language == _language ? Paint.Tool : Paint.Card);
            }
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
            Ask(_ui, "room/subtitles/search", new JsonObject { ["VideoUrl"] = _room.Url, ["Language"] = code }.ToJsonString(), answer =>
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
            Ask(_ui, "room/subtitles/add", new JsonObject { ["VideoUrl"] = url, ["Id"] = id }.ToJsonString(), answer =>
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
            var top = all with { H = RowHeight };
            var auto = _owns && LinkOf(_room.Url).Length > 0 && _room.Queue is not null;
            _board.Word("facts", top with { W = all.W - (auto ? 420 : 0) }, now < _noticeUntil ? _notice
                : queue.Count == 0 ? $"Nothing yet. Open a video and {(_owns ? "add it to the queue" : "suggest it")}." : "", 30);
            if (auto)
                _board.Key("auto", top with { X = all.Right - 400, W = 400 }, "Play automatically", () =>
                {
                    _room.Autoplay = !_room.Autoplay;
                    Change("room/autoplay", new JsonObject { ["VideoUrl"] = LinkOf(_room.Url), ["On"] = _room.Autoplay });
                }, _room.Autoplay ? Paint.Picked : Paint.Tab);
            Rows(new(all.X, all.Y + RowHeight + Gap, all.W, all.H - RowHeight - Gap), OldQueue, queue.Count, (i, at, id) =>
            {
                const float key = 210;
                var entry = queue[i];
                var right = at.Right;
                void Button(string name, string? text, Action? press, int color)
                {
                    if (text is null || press is null) return;
                    _board.Key(id + name, new(right - key, at.Y + 6, key, at.H - 12), text, press, color, size: 30);
                    right -= key + Gap;
                }
                Button(" no", entry.No, entry.OnNo, Paint.Tool);
                Button(" yes", entry.Yes, entry.OnYes, Paint.Tab);
                _board.Word(id + " title", new(at.X, at.Y + 4, right - at.X, 46), entry.Title, 32);
                _board.Word(id + " facts", new(at.X, at.Y + 50, right - at.X, 38), entry.Facts, 26);
            }, 96);
        }
    }
}
