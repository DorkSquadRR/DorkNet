// The drawing board for pages on the old watch (AGUI, from before 2022).
//
// A page is drawn anew ten times a second: each part says where it goes and
// what it shows, and only what changed reaches the game. Parts are kept by
// name; what wasn't mentioned in a drawing is hidden.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace DorkNet.ClientMod;

/// <summary>A place on the board, from the top left, 1280 across.</summary>
internal readonly record struct Box(float X, float Y, float W, float H)
{
    public float Right => X + W;
    public float Bottom => Y + H;

    /// <summary>One of several next to each other.</summary>
    public Box Part(int i, int of, float gap = OldBoard.Gap)
    {
        var width = (W - gap * (of - 1)) / of;
        return this with { X = X + i * (width + gap), W = width };
    }

    /// <summary>One of several below each other.</summary>
    public Box Row(int i, int of, float gap = OldBoard.Gap)
    {
        var height = (H - gap * (of - 1)) / of;
        return this with { Y = Y + i * (height + gap), H = height };
    }

    /// <summary>A cell of a grid, counted along the rows.</summary>
    public Box Cell(int i, int columns, int rows, float gap = OldBoard.Gap) => Row(i / columns, rows, gap).Part(i % columns, columns, gap);

    public Box Top(float height) => this with { H = height };
    public Box Below(float height, float gap = OldBoard.Gap) => this with { Y = Y + height + gap, H = H - height - gap };
    public Box Foot(float height) => this with { Y = Bottom - height, H = height };
    public Box Above(float height, float gap = OldBoard.Gap) => this with { H = H - height - gap };
    public Box Left(float width) => this with { W = width };
    public Box RightOf(float width, float gap = OldBoard.Gap) => this with { X = X + width + gap, W = W - width - gap };
    public Box End(float width) => this with { X = Right - width, W = width };
    public Box LeftOf(float width, float gap = OldBoard.Gap) => this with { W = W - width - gap };
    /// <summary>The largest place for a photo in here, so it isn't stretched.</summary>
    public Box ForPhoto()
    {
        const float wide = 16f / 9;
        return W < H * wide ? Inset(0, (H - W / wide) / 2) : Inset((W - H * wide) / 2, 0);
    }
    public Box Inset(float x, float y) => new(X + x, Y + y, W - 2 * x, H - 2 * y);
}

/// <summary>The colors the old pages use, one for each kind of button.</summary>
internal static class OldPaint
{
    /// <summary>Leads somewhere, or can be picked.</summary>
    public const int Go = 0x0086FF;
    /// <summary>Picked or switched on, or what one came for.</summary>
    public const int Main = 0xFF6400;
    /// <summary>Does something.</summary>
    public const int Tool = 0x6900C1;
    /// <summary>Can't be taken back.</summary>
    public const int Danger = 0xE01020;
    /// <summary>Text: plain, and a heading among settings.</summary>
    public const int White = 0xFFFFFF, Heading = 0xFFB95E;
    /// <summary>A panel behind what belongs together.</summary>
    public const int Panel = 0x12407A;
}

/// <summary>Where pictures come from. A path is whatever the menu's data
/// calls them; the game's side sets Fetch.</summary>
internal static class OldPictures
{
    private const int MaxKept = 120, MaxAtOnce = 4;
    private const float RetrySeconds = 20;

    public static Action<string, Action<byte[]?>> Fetch = (_, done) => done(null);
    private static readonly Dictionary<string, (byte[]? Image, float RetryAt)> Kept = new();
    private static readonly Queue<string> Age = new();
    private static readonly HashSet<string> Coming = new();

    /// <summary>One that was made here, under a name nothing else has.</summary>
    public static void Put(string path, byte[] image) => Kept[path] = (image, 0);

    /// <summary>What came is no picture.</summary>
    public static void Drop(string path, float now) => Kept[path] = (null, now + RetrySeconds * 30);

    /// <summary>It was asked for, and there is none.</summary>
    public static bool Missing(string path) => Kept.TryGetValue(path, out var kept) && kept.Image is null;

    /// <summary>The picture, or null while it isn't there.</summary>
    public static byte[]? Get(string path, float now)
    {
        if (Kept.TryGetValue(path, out var kept) && (kept.Image is not null || now < kept.RetryAt)) return kept.Image;
        if (Coming.Count >= MaxAtOnce || !Coming.Add(path)) return null;
        Fetch(path, image =>
        {
            Coming.Remove(path);
            if (!Kept.ContainsKey(path)) Age.Enqueue(path);
            Kept[path] = (image is { Length: > 0 } ? image : null, now + RetrySeconds);
            while (Age.Count > MaxKept) Kept.Remove(Age.Dequeue());
        });
        return null;
    }
}

/// <summary>An area to draw on, always 1280 wide; where the page is bigger,
/// everything grows with it.</summary>
internal sealed class OldBoard
{
    public const float Width = 1280;
    /// <summary>Between buttons: they are solid, and their sides stick out.</summary>
    public const float Gap = 28;
    private const float Edge = 16, SmallerBy = 0.74f, Handle = 80, FieldFrame = 30;

    /// <summary>A picture's frame, and the picture in it.</summary>
    private sealed class Frame
    {
        private readonly object _node;
        private string? _path;
        private object? _texture;
        private bool _used;
        private float _shape; // width by height of the frame when the picture has to fill it; 0: all of it shows

        public Frame(object node) => _node = node;

        public void Want(OldWatchUi ui, string? path, float shape = 0)
        {
            if (_shape != shape)
            {
                _shape = shape;
                if (_texture is not null) ui.FillPicture(_node, _texture, shape);
            }
            if (_used && path == _path) return;
            (_used, _path) = (true, path);
            ui.NoPicture(_node);
            if (_texture is not null && !ui.IsNull(_texture)) ui.Destroy.Invoke(null, new[] { _texture });
            _texture = null;
        }

        /// <summary>True if it took a picture's worth of work.</summary>
        public bool Update(OldWatchUi ui, float now)
        {
            if (_path is null || _texture is not null || OldPictures.Get(_path, now) is not { } image) return false;
            _texture = ui.Picture(_node, image);
            if (ui.CanRead)
            {
                if (_shape > 0) ui.FillPicture(_node, _texture, _shape);
                return true;
            }
            OldPictures.Drop(_path, now);
            var path = _path;
            Want(ui, null, _shape);
            Want(ui, path, _shape);
            return true;
        }
    }

    /// <summary>A place on a button.</summary>
    private sealed class Spot
    {
        public object Node = null!;
        public Box At;
        public bool Used, Shown = true;
    }

    private sealed class Part
    {
        public object Like = null!, Node = null!, Text = null!;
        public object? Detail, Picture, Icon, Control;
        public Dictionary<string, Spot>? Spots;
        public Frame? Frame;
        public Action? Press;
        public Action<float>? Moved;
        public Box At;
        public object? Style, Look, Draws;
        public string? Says, Adds;
        public int Color = -1;
        public float Value = -1;
        public int Limit;
        public bool Usable = true, Used, Shown, Held, Through;
    }

    private readonly OldWatchUi _ui;
    private readonly Func<Action, Action> _safe;
    private readonly object _around, _node, _key, _word, _slider, _picture, _field, _icon, _empty, _ruler;
    private readonly Dictionary<string, Part> _parts = new();
    private readonly Dictionary<(string, float, float), float> _tall = new();
    private (float, float) _fits;
    private int _drawn;

    /// <param name="events">The watch's own events page, to copy parts from.</param>
    /// <param name="safe">What a press goes through, so a mistake stays small.</param>
    public OldBoard(OldWatchUi ui, object events, object around, Func<Action, Action> safe)
    {
        (_ui, _around, _node, _safe) = (ui, around, ui.NewNode(around, "Board"), safe);
        _word = ui.Copy(ui.Find(events, "NoCreatedEvents/Text"), _node, "Text to copy");
        ui.Marks(_word, false);
        _slider = ui.Copy(ui.Find(events, "EventAccessibilitySlider"), _node, "Slider to copy");
        _picture = ui.Copy(ui.Find(events, "[PlayerEventButton]/RoomImage/Image"), _node, "Picture to copy");
        ui.WholePicture(_picture);
        _field = ui.Copy(ui.Find(events, "SearchField/SearchInputField"), _node, "Field to copy", null,
            "ValidatedButtonInputField", "DisabledAltRenderedObject", "AccountRestrictedVisibilityObject");

        _icon = ui.Copy(ui.Find(ui.Find(events, "PagingControls/NextButton"), "ImageContainer/Image"), _node, "Icon to copy");
        _empty = ui.NewNode(_node, "Place to copy");
        // A text can only be measured by a label that is on.
        _ruler = ui.Duplicate(_word, _node);
        ui.Rename(_ruler, "Ruler");
        Put(_ruler, new(0, 0, 1, 1));
        ui.Text(_ruler, "");
        ui.Show(_ruler, true);

        // A button with all it can have: a picture that covers it, an icon,
        // its name and a second line.
        _key = ui.Copy(ui.Find(events, "NoCreatedEvents/CreateEventButton"), _node, "Button to copy", null, "Tooltip");
        var text = ui.Find(_key, "BG/Text");
        ui.Marks(text, false);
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
        _drawn = 0;
        foreach (var part in _parts.Values)
        {
            part.Used = false;
            if (part.Spots is not null) foreach (var spot in part.Spots.Values) spot.Used = false;
        }
    }

    public void End(float now)
    {
        foreach (var part in _parts.Values)
        {
            if (part.Spots is not null) foreach (var spot in part.Spots.Values) if (spot.Used != spot.Shown) _ui.Show(spot.Node, spot.Shown = spot.Used);
            if (part.Used == part.Shown) continue;
            _ui.Show(part.Node, part.Shown = part.Used);
            if (!part.Used) part.Frame?.Want(_ui, null);
        }
        // One picture each time, so nothing stutters.
        foreach (var part in _parts.Values)
            if (part.Used && part.Frame?.Update(_ui, now) == true) break;
    }

    public void Clear()
    {
        Begin();
        End(0);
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
            part = _parts[id] = new Part { Like = like, Node = _ui.Duplicate(like, _node) };
            _ui.Rename(part.Node, id);
            // On from the start: a text takes on the alignment it was copied
            // with when it first shows, whatever it was given before.
            _ui.Show(part.Node, part.Shown = true);
        }
        else if (part.Used) throw new InvalidOperationException($"\"{id}\" is drawn twice");
        else if (!ReferenceEquals(part.Like, like)) throw new InvalidOperationException($"\"{id}\" is another kind of part in another view; give one of them another name");
        part.Used = true;
        _drawn++;
        if (at != part.At) Put(part.Node, part.At = at);
        return part;
    }

    private void Put(object node, Box at) => _ui.Place(node, new(0, 1), new(0, 1), new(0, 1), new(at.X, -at.Y), new(at.W, at.H));

    /// <summary>A see-through plate behind what belongs together. Draw it
    /// before what goes on it: it is put behind everything the first time.</summary>
    public void Panel(string id, Box at, int color = OldPaint.Panel, float solid = 0.45f)
    {
        var isNew = !_parts.ContainsKey(id);
        var part = Use(id, _picture, at);
        if (isNew) _ui.ToBack(part.Node);
        var look = (color, solid);
        if (Equals(part.Look, look)) return;
        part.Look = look;
        _ui.Tint(part.Node, color, solid);
    }

    /// <summary>A text. One that's too long gets smaller first, down to
    /// <paramref name="shrink"/>.</summary>
    public void Word(string id, Box at, string text, float size = 32, OldWatchUi.Align align = OldWatchUi.Align.Left,
        bool wrap = false, float shrink = 0, int color = OldPaint.White)
    {
        var part = Use(id, _word, at);
        var style = (size, shrink, align, wrap);
        if (!Equals(part.Style, style))
        {
            part.Style = style;
            _ui.Style(part.Node, size, align, shrink);
            _ui.TextFit(part.Node, wrap);
            // It may have been a text of one line in another view.
            if (wrap) _ui.OwnHeight(part.Node);
        }
        if (part.Color != color) _ui.TextColor(part.Node, part.Color = color);
        if (part.Says != text) _ui.Text(part.Node, part.Says = text);
    }

    /// <summary>How high a wrapped text gets at this width, to place what
    /// comes below it.</summary>
    public float Tall(string text, float width, float size = 32)
    {
        if (text.Length == 0) return 0;
        if (_tall.TryGetValue((text, width, size), out var tall)) return tall;
        if (_tall.Count > 300) _tall.Clear();
        return _tall[(text, width, size)] = (float)Math.Ceiling(_ui.TallText(_ruler, text, width, size));
    }

    /// <summary>A symbol from OldIcons by itself, that can't be pressed.</summary>
    public void Icon(string id, Box at, object icon, int color = OldPaint.White)
    {
        var part = Use(id, _icon, at);
        if (color != part.Color && (part.Color >= 0 || color != OldPaint.White)) _ui.IconLook(part.Node, part.Color = color, keepShape: true);
        if (!ReferenceEquals(part.Draws, icon)) _ui.Icon(part.Node, part.Draws = icon);
    }

    /// <summary>A plain plate with round corners, solid; behind what is drawn
    /// after it. <paramref name="press"/> makes all of it a button.</summary>
    public void Plate(string id, Box at, int color, float round, Action? press = null)
    {
        var part = Use(id, _icon, at);
        var look = (color, round, at.W, at.H);
        if (!Equals(part.Look, look))
        {
            part.Look = look;
            _ui.Icon(part.Node, Rounded(at.W, at.H, round));
            _ui.IconLook(part.Node, color, keepShape: false);
        }
        if (part.Press is null && press is not null) _ui.Press(part.Node, _safe(() => part.Press?.Invoke()));
        part.Press = press;
    }

    private readonly Dictionary<(float, float, float), object> _rounded = new();

    /// <summary>Lies on top of a plate that can be pressed, without catching the clicks.</summary>
    public void LetThrough(params string[] ids)
    {
        foreach (var id in ids)
            if (_parts.TryGetValue(id, out var part) && !part.Through)
            {
                part.Through = true;
                _ui.LetThrough(part.Node);
            }
    }

    /// <summary>A white plate of that size, to color.</summary>
    public object Rounded(float w, float h, float round)
    {
        if (_rounded.TryGetValue((w, h, round), out var known) && !_ui.IsNull(known)) return known;
        const int size = 256;
        var cover = new byte[size * size];
        for (var i = 0; i < cover.Length; i++)
        {
            var (x, y) = ((i % size + .5f) / size * w, (i / size + .5f) / size * h);
            var (dx, dy) = (MathF.Abs(x - w / 2) - w / 2 + round, MathF.Abs(y - h / 2) - h / 2 + round);
            var outside = MathF.Sqrt(MathF.Pow(MathF.Max(dx, 0), 2) + MathF.Pow(MathF.Max(dy, 0), 2)) - round;
            cover[i] = (byte)(Math.Clamp(.5f - outside * size / MathF.Max(w, h), 0, 1) * 255);
        }
        return _rounded[(w, h, round)] = _ui.NewIcon(cover, size);
    }

    /// <summary>A symbol on a button drawn just before, over what it shows.</summary>
    public void IconOn(string key, string what, Box at, object icon, int color = OldPaint.White)
    {
        var isNew = _parts[key].Spots?.ContainsKey(what) != true;
        var place = PlaceOn(key, what, at);
        if (isNew)
        {
            var made = _ui.Duplicate(_icon, place);
            _ui.Fill(made);
            _ui.Icon(made, icon);
            _ui.IconLook(made, color, keepShape: true);
            _ui.Show(made, true);
        }
    }

    /// <summary>What one of the game's own buttons shows, on a button drawn just before.</summary>
    public void CopyOn(string key, string what, Box at, object like)
    {
        var isNew = _parts[key].Spots?.ContainsKey(what) != true;
        var place = PlaceOn(key, what, at);
        if (isNew) _ui.Show(_ui.Duplicate(like, place), true);
    }

    /// <summary>One of the game's pictures all over a button drawn just before.</summary>
    public void PictureOn(string key, string what, object texture)
    {
        var part = _parts[key];
        var isNew = part.Spots?.ContainsKey(what) != true;
        var place = PlaceOn(key, what, part.At);
        if (!isNew) return;
        var made = _ui.Duplicate(_picture, place);
        _ui.Fill(made);
        _ui.Tint(made, OldPaint.White, solid: 1);
        OldGame.Set(_ui.Part(made, OldGame.Type("UnityEngine.UI.RawImage"))!, "texture", texture);
        _ui.Show(made, true);
    }

    /// <summary>A short text on a button drawn just before.</summary>
    public void WordOn(string key, string what, Box at, string text, float size)
    {
        var isNew = _parts[key].Spots?.ContainsKey(what) != true;
        var place = PlaceOn(key, what, at);
        if (!isNew) return;
        var made = _ui.Duplicate(_word, place);
        _ui.Fill(made);
        _ui.Show(made, true);
        _ui.Style(made, size, OldWatchUi.Align.Middle);
        _ui.TextFit(made, wrap: false);
        _ui.Text(made, text);
    }

    /// <summary>An empty place for something of the game's own, such as the
    /// ring around a level; the menu's game side puts it in the node.</summary>
    public object Place(string id, Box at) => Use(id, _empty, at).Node;

    /// <summary>The same, but on a button drawn just before: the buttons
    /// stand out from the page and would hide it.</summary>
    /// <param name="what">One word for each kind of thing that is put there.</param>
    /// <param name="at">Where on the page, as for the button itself.</param>
    public object PlaceOn(string key, string what, Box at)
    {
        var part = _parts[key];
        part.Spots ??= new();
        if (!part.Spots.TryGetValue(what, out var spot))
        {
            part.Spots[what] = spot = new() { Node = _ui.NewNode(_ui.Parent(part.Text), what) };
            _ui.InFront(spot.Node);
        }
        var within = at with { X = at.X - part.At.X, Y = at.Y - part.At.Y };
        if (within != spot.At) Put(spot.Node, spot.At = within);
        spot.Used = true;
        return spot.Node;
    }

    /// <summary>A picture that can't be pressed.</summary>
    public void Picture(string id, Box at, string? path)
    {
        var part = Use(id, _picture, at);
        (part.Frame ??= new Frame(part.Node)).Want(_ui, path);
    }

    /// <summary>A button. <paramref name="detail"/> is a second, smaller
    /// line below the name, or above it if <paramref name="over"/>.</summary>
    /// <param name="icon">From OldIcons; alone in the middle, or before the name.</param>
    /// <param name="wrap">A long name takes a second line, on a button high enough for it; not together with a detail.</param>
    /// <param name="marks">The name is ours, and what is in &lt;> is for the game to read.</param>
    /// <param name="iconSize">How large the icon is, if not the usual; it keeps its shape.</param>
    /// <param name="stacked">The icon above the name, as on the old home page; for buttons about as high as wide.</param>
    public void Key(string id, Box at, string text, Action press, int color = OldPaint.Tool, float size = 34,
        string detail = "", bool over = false, object? icon = null, bool usable = true, bool stacked = false, bool wrap = false,
        bool marks = false, Vector2 iconSize = default)
    {
        var part = KeyPart(id, at, press, color, usable);
        var look = (size, over, detail.Length > 0, icon is not null, text.Length > 0, (stacked, wrap, iconSize), at.W, at.H);
        if (!Equals(part.Look, look))
        {
            part.Look = look;
            var left = icon is not null && text.Length > 0 ? at.H * 0.86f : Edge;
            var side = at.H * (text.Length > 0 ? 0.46f : 0.52f);
            if (icon is not null) Put(part.Icon!, new(text.Length > 0 ? at.H * 0.34f : (at.W - side) / 2, (at.H - side) / 2, side, side));
            _ui.Show(part.Icon!, icon is not null);
            if (iconSize != default)
            {
                Put(part.Icon!, new((at.W - iconSize.X) / 2, (at.H - iconSize.Y) / 2, iconSize.X, iconSize.Y));
                _ui.IconLook(part.Icon!, OldPaint.White, keepShape: true);
            }

            if (stacked)
            {
                side = Math.Min(at.H * 0.44f, at.W * 0.5f);
                Put(part.Icon!, new((at.W - side) / 2, at.H * 0.13f, side, side));
                _ui.Fill(part.Text, 8, 8, at.H * 0.13f + side, at.H * 0.08f);
                _ui.Style(part.Text, size, OldWatchUi.Align.Middle, shrink: Math.Min(size, 20));
                _ui.TextFit(part.Text, wrap);
                _ui.Show(part.Detail!, false);
            }
            else
            {
                LayOut(part, at, size, detail, over, left);
                if (wrap)
                {
                    _ui.TextFit(part.Text, wrap: true);
                    _ui.OwnHeight(part.Text);
                }
            }
        }
        if (part.Says != text)
        {
            part.Says = text;
            _ui.Marks(part.Text, marks);
            _ui.Text(part.Text, text);
        }
        if (part.Adds != detail) _ui.Text(part.Detail!, part.Adds = detail);
        if (icon is not null && !ReferenceEquals(part.Draws, icon)) _ui.Icon(part.Icon!, part.Draws = icon);
    }

    /// <summary>The name of a button, and its second line.</summary>
    private void LayOut(Part part, Box at, float size, string detail, bool over, float left)
    {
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

    /// <summary>A button that is a picture; with <paramref name="name"/> on it
    /// if there is none.</summary>
    public void Tile(string id, Box at, string? picture, string name, Action press, bool usable = true, int color = OldPaint.Go)
    {
        var part = KeyPart(id, at, press, color, usable);
        if (part.Frame is null)
        {
            part.Frame = new Frame(part.Picture!);
            _ui.Fill(part.Picture!);
            _ui.Show(part.Picture!, true);
            _ui.Fill(part.Text, Edge, Edge, Edge, Edge);
            _ui.Style(part.Text, 28, OldWatchUi.Align.Middle, shrink: 18);
            _ui.TextFit(part.Text, wrap: true);
        }
        part.Frame.Want(_ui, picture, at.W / at.H);
        var says = picture is null ? name : !OldPictures.Missing(picture) ? "" : name.Length > 0 ? name : "No picture";
        if (part.Says != says) _ui.Text(part.Text, part.Says = says);
    }

    private Part KeyPart(string id, Box at, Action press, int color, bool usable)
    {
        var part = Use(id, _key, at);
        if (part.Text is null)
        {
            (part.Text, part.Detail) = (_ui.Find(part.Node, "BG/Text"), _ui.Find(part.Node, "BG/Detail"));
            (part.Picture, part.Icon) = (_ui.Find(part.Node, "BG/Picture"), _ui.Find(part.Node, "BG/Icon"));
            _ui.Click(part.Node, _safe(() => part.Press?.Invoke()));
        }
        part.Press = press;
        if (part.Color != color) _ui.Paint(part.Node, part.Color = color);
        if (part.Usable != usable) _ui.Usable(part.Node, part.Usable = usable);
        return part;
    }

    /// <summary>A slider from 0 to 1. <paramref name="moved"/> gets every
    /// place the player drags it to, <paramref name="left"/> is called once
    /// they let go.</summary>
    public void Slider(string id, Box at, float value, Action<float> moved, bool usable = true, Action? left = null)
    {
        var isNew = !_parts.ContainsKey(id);
        var part = Use(id, _slider, at with { W = at.W - Handle }); // its handle sticks out past the end
        part.Control ??= _ui.Slider(part.Node);
        part.Moved = moved;
        if (part.Usable != usable) _ui.SliderUsable(part.Control, part.Usable = usable);
        // A quick press on its line is over before anyone looks.
        var (held, at01) = (_ui.Held(part.Control), _ui.SlidTo(part.Control));
        var put = !isNew && Math.Abs(at01 - part.Value) > 0.001f;
        if (put) part.Moved(part.Value = at01);
        if (held || put)
        {
            part.Held = true;
            return;
        }
        if (part.Held)
        {
            part.Held = false;
            left?.Invoke();
        }
        if (Math.Abs(value - part.Value) <= 0.001f) return;
        _ui.SlideTo(part.Control, part.Value = value);
    }

    /// <summary>A field to type in; what's in it now.</summary>
    /// <param name="limit">How many letters it takes; 200 if not said.</param>
    /// <param name="lines">For longer texts: takes new lines too, and may be as high as it needs to be.</param>
    public string Field(string id, Box at, string hint, string start = "", int limit = 0, bool lines = false)
    {
        var isNew = !_parts.ContainsKey(id);
        // Its frame sticks out this far on both sides.
        var part = Use(id, _field, at with { X = at.X + FieldFrame, W = at.W - 2 * FieldFrame });
        part.Control ??= _ui.Field(part.Node);
        if (isNew && lines) _ui.FieldLines(part.Control);
        if (limit > 0 && part.Limit != limit) _ui.FieldLimit(part.Control, part.Limit = limit);
        if (isNew && start.Length > 0) _ui.SetFieldText(part.Control, start);
        if (part.Says != hint) _ui.FieldHint(part.Control, part.Says = hint);
        return _ui.FieldText(part.Control);
    }

    /// <summary>The game's own part behind a field, for what the board can't do.</summary>
    public object Control(string id) => _parts[id].Control ?? throw new InvalidOperationException($"\"{id}\" has none");

    /// <summary>Writes into a field that was drawn before.</summary>
    public void SetField(string id, string text)
    {
        if (_parts.TryGetValue(id, out var part) && part.Control is not null) _ui.SetFieldText(part.Control, text);
    }
}
