// The picture of a Remote Video Player mirrored in the flat, shiny surfaces
// around it: a glossy floor, a polished wall. VideoLight does the soft light.
//
// The mirror image is a second screen, put where a mirror shows it: as far
// behind the surface as the real one is in front. That way it's right for
// both eyes. The game's UI materials keep it inside the surface: the first
// marks the part of the surface that can be seen in the stencil buffer, the
// second draws there only, whatever is in front of it otherwise, and the last
// wipes the marks before the next surface has its turn. Marks that stay would
// show in the game's menus, which cut their corners with the same buffer.
//
// Only a perfect mirror is equally sharp all over. On anything else the image
// is sharp where the screen meets the surface and blurs the further a part of
// the screen is from it, so each surface gets a picture of its own.
//
// Surfaces are found with rays from the screen, and what they're made of
// comes from the shape's material (2023-03-21: ShapeContainer), or from the
// renderer's for what isn't a shape.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;

namespace DorkNet.ClientMod;

internal sealed unsafe class VideoMirror
{
    internal const int Wide = 128, High = 72, Taps = 4;    // the picture, and looks per pixel and way
    internal const int Margin = 32;                        // around it, for what the blur spreads
    internal const int Width = Wide + 2 * Margin, Height = High + 2 * Margin;
    private const float PictureEvery = 0.03f, SearchEvery = 5f, MovedBy = 0.01f;
    private const int MaxSurfaces = 6, MaxPieces = 6, Cells = 24, RaysPerFrame = 40;
    private const float Reach = 2.5f, Far = 40;            // of a surface, in screen widths; and of the rays
    private const float Flat = 0.01f, SameWay = 0.999f;    // metres, and the cosine
    private const float Above = 0.003f;                    // the surface, for the marks
    private const float MinArea = 0.5f;                    // square metres
    private const float Boost = 2, Most = 0.8f;            // of what the material would reflect
    private const int FirstQueue = 2501;                   // after everything solid, before the rest that's see-through
    // The game has a use for every other one (2023-03-21: EOLNNPFKCLL, by
    // number: 2 and 3 for menus in the world, 4 for fading, 5 and 6 for the
    // watch's buttons and cutouts, 7 for outlines; its grids take 0).
    private const int StencilBit = 1 << 1;
    // Not players, triggers, menus and what only stops players.
    private const int Layers = ~(1 << 1 | 1 << 2 | 1 << 5 | 1 << 8 | 1 << 9 | 1 << 12 | 1 << 14 | 1 << 15 | 1 << 19 | 1 << 20
        | 1 << 22 | 1 << 25 | 1 << 26 | 1 << 29 | 1 << 31);

    // By IMLBBKFCDOI, the game's list of shape materials. How much of the
    // light it sends back straight on is its specular map's average; how
    // clear the image is follows from the gloss map's. How soft: metres of
    // blur for each metre away. The others are too rough or bumpy to see a
    // picture in.
    private static readonly Dictionary<int, Gloss> Materials = new()
    {
        [6] = new(0.6f, 0.89f, 0.02f),   // reflective metal
        [8] = new(0.75f, 0.11f, 0.09f),  // linoleum
        [9] = new(0.35f, 0.08f, 0.2f),   // painted wall
        [13] = new(0.15f, 0.14f, 0.2f),  // wood floor
        [15] = new(1, 0.05f, 0.06f),     // glossy plastic
        [21] = new(0.3f, 0.19f, 0.2f),   // painted wood
        [23] = new(0.3f, 0.89f, 0.15f),  // galvanized metal
        [25] = new(0.8f, 0.11f, 0.09f),  // checkered floor
        [26] = new(0.75f, 0.3f, 0.09f),  // vinyl
    };

    private static Bindings? _b;
    private static bool _off;
    private static readonly HashSet<int> Turns = new(); // taken; two at once would show in each other's surface

    private readonly Vector4[] _picture = new Vector4[Wide * High]; // light, not as it's written
    private Task? _softening;
    private readonly Dictionary<IntPtr, Gloss> _known = new(); // by collider, for one search
    private readonly List<Surface> _surfaces = new();
    private bool _seen, _fresh;
    private float _nextPicture, _nextSearch;
    private IEnumerator<bool>? _search;
    private Vector3 _searchedAt;
    private string _layout = "";

    internal readonly record struct Gloss(float Clear, float Straight, float Soft)
    {
        public bool Mirrors => Clear > 0;

        /// <summary>How much is reflected at an angle (Schlick).</summary>
        public float At(float cosine) =>
            Math.Min(Most, Clear * Boost * (Straight + (1 - Straight) * MathF.Pow(1 - Math.Clamp(cosine, 0, 1), 5)));
    }

    internal readonly record struct Hit(Vector3 Point, Vector3 Normal, object Collider);
    /// <summary>A screen in the world. Its picture faces along Facing.</summary>
    private readonly record struct Pose(Vector3 At, Quaternion Turn, Vector3 Scale)
    {
        public Vector3 Facing => Vector3.Transform(Vector3.UnitY, Turn);
        public Vector3 Right => Vector3.Transform(Vector3.UnitX, Turn);
        public Vector3 Down => Vector3.Transform(Vector3.UnitZ, Turn);
        public float Wide => 10 * Math.Abs(Scale.X);
        public float High => 10 * Math.Abs(Scale.Z);
    }
    private sealed record Found(Vector3 Point, Vector3 Normal, Vector3 Across, Gloss Gloss, List<(Vector2 From, Vector2 To)> Pieces);

    private sealed class Surface
    {
        public Found What = null!;
        public object Image = null!, Material = null!, Place = null!, Texture = null!;
        public readonly Vector4[] Light = new Vector4[Width * Height];
        public readonly byte[] Pixels = new byte[Width * Height * 4];
        public readonly List<object> Everything = new(); // to destroy
        public bool Shown, Ready; // its image, and new pixels for it
        public int Turn;          // when it's drawn, among those of all videos
        public float Alpha = -1;
    }

    // ── The picture ───────────────────────────────────────────────────────

    /// <param name="pixels">RGBA, from the bottom row up.</param>
    public void See(IntPtr pixels, int width, int height, float now)
    {
        if (_off || now < _nextPicture || _surfaces.Count == 0 && _seen || _softening is not null) return;
        _nextPicture = now + PictureEvery;
        Shrink((byte*)pixels, width, height, _picture);
        (_seen, _fresh) = (true, true);
    }

    /// <summary>Makes the small picture.</summary>
    internal static void Shrink(byte* pixels, int width, int height, Vector4[] into)
    {
        for (var y = 0; y < High; y++)
        {
            for (var x = 0; x < Wide; x++)
            {
                float r = 0, g = 0, b = 0;
                for (var i = 0; i < Taps; i++)
                {
                    var line = pixels + (long)height * (2 * (y * Taps + i) + 1) / (2 * High * Taps) * width * 4;
                    for (var j = 0; j < Taps; j++)
                    {
                        var pixel = line + (long)width * (2 * (x * Taps + j) + 1) / (2 * Wide * Taps) * 4;
                        r += VideoLight.Linear[pixel[0]];
                        g += VideoLight.Linear[pixel[1]];
                        b += VideoLight.Linear[pixel[2]];
                    }
                }
                into[y * Wide + x] = new Vector4(r, g, b, 0) / (Taps * Taps);
            }
        }
    }

    /// <summary>How blurred each pixel is: its distance from the surface in
    /// metres, and what that makes in pixels each way.</summary>
    internal readonly record struct Blur(float First, float PerColumn, float PerRow, float Across, float Up);

    private static Blur BlurOf(Surface s, Pose screen, Vector3 eye)
    {
        var (normal, wide, high) = (s.What.Normal, screen.Wide / Wide, screen.High / High); // metres per pixel
        // The first pixel is at the bottom left: +x and +z on the plane.
        var (column, row) = (-wide * Vector3.Dot(screen.Right, normal), -high * Vector3.Dot(screen.Down, normal));
        var middle = Vector3.Dot(screen.At - s.What.Point, normal);
        // Seen at a slant, light goes further from the surface to the eye's
        // image, which stretches the blur, but only towards the surface.
        var slant = Math.Clamp(Vector3.Dot(Vector3.Normalize(eye - Mirrored(screen.At, s.What.Point, normal)), normal), 0.3f, 1);
        float Way(Vector3 way) => 1 + (1 / slant - 1) * Math.Abs(Vector3.Dot(way, normal));
        return new(middle - column * (Width - 1) / 2 - row * (Height - 1) / 2, column, row,
            s.What.Gloss.Soft * Way(screen.Right) / wide, s.What.Gloss.Soft * Way(screen.Down) / high);
    }

    /// <summary>Blurs the picture for one surface. Each pixel takes over a
    /// share of the one before it, there and back, twice each way: close to
    /// a real (Gaussian) blur, and equally fast however wide it is.</summary>
    internal static void Soften(Vector4[] picture, Blur blur, Vector4[] light, byte[] into)
    {
        Array.Clear(light, 0, light.Length);
        for (var y = 0; y < High; y++) Array.Copy(picture, y * Wide, light, (y + Margin) * Width + Margin, Wide);

        float Kept(int x, int y, float each) // from the pixel before, for this much blur
        {
            var pixels = Math.Max(0, blur.First + blur.PerColumn * x + blur.PerRow * y) * each;
            var square = pixels * pixels;
            return square < 1e-3f ? 0 : (square + 2 - 2 * MathF.Sqrt(square + 1)) / square;
        }
        Span<float> kept = stackalloc float[Math.Max(Width, Height)];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++) kept[x] = Kept(x, y, blur.Across);
            Along(light, y * Width, 1, kept[..Width]);
        }
        for (var x = 0; x < Width; x++)
        {
            for (var y = 0; y < Height; y++) kept[y] = Kept(x, y, blur.Up);
            Along(light, x, Width, kept[..Height]);
        }

        // Dark is see-through instead of black, so the image mostly adds
        // light. The steps of that are coarse; the colour makes up for it.
        for (var i = 0; i < light.Length; i++)
        {
            var (c, at) = (light[i], i * 4);
            var most = Math.Max(c.X, Math.Max(c.Y, c.Z));
            if (most < 1e-5f)
            {
                into[at] = into[at + 1] = into[at + 2] = into[at + 3] = 0;
                continue;
            }
            var seen = Math.Min(255, MathF.Ceiling(MathF.Sqrt(most * MathF.Sqrt(most)) * 255));
            c *= 255 / seen * (Writing.Length - 1);
            (into[at], into[at + 1], into[at + 2], into[at + 3]) = (Writing[Step(c.X)], Writing[Step(c.Y)], Writing[Step(c.Z)], (byte)seen);
        }
        static int Step(float light) => Math.Min((int)(light + 0.5f), Writing.Length - 1);
    }

    private static readonly byte[] Writing = Enumerable.Range(0, 4096).Select(i => (byte)(VideoLight.Written(i / 4095f) * 255 + 0.5f)).ToArray();

    private static void Along(Vector4[] light, int first, int step, ReadOnlySpan<float> kept)
    {
        for (var twice = 0; twice < 2; twice++)
        {
            var before = Vector4.Zero;
            for (int i = 0, at = first; i < kept.Length; i++, at += step) light[at] = before = light[at] + (before - light[at]) * kept[i];
            before = Vector4.Zero;
            for (int i = kept.Length - 1, at = first + i * step; i >= 0; i--, at -= step) light[at] = before = light[at] + (before - light[at]) * kept[i];
        }
    }

    // ── Every frame ───────────────────────────────────────────────────────

    /// <param name="screen">The gadget's screen, a GameObject.</param>
    /// <param name="eye">Where the player looks from.</param>
    public void Update(object screen, Vector3 eye, float now)
    {
        if (_off && _surfaces.Count > 0) Close(); // an error with another video turned them all off
        if (_off || !_seen) return;
        try
        {
            if (Ready() is not { } b) return;
            var plane = b.GameObjectTransform.Invoke(screen, null)!;
            var pose = new Pose(b.Position(plane), b.Rotation(plane), b.Read(b.Scale.Invoke(plane, null)!));
            if (_search is null && (now >= _nextSearch || Vector3.Distance(pose.At, _searchedAt) > MovedBy))
            {
                _nextSearch = now + SearchEvery;
                _searchedAt = pose.At;
                _search = Search(b, pose, screen).GetEnumerator();
            }
            for (var i = 0; i < RaysPerFrame && _search is not null; i++)
                if (!_search.MoveNext()) _search = null;
            if (_surfaces.Count == 0) return;
            if (_surfaces.Any(s => b.IsNull(s.Image)) ) // a room change
            {
                Remove(b);
                return;
            }
            foreach (var surface in _surfaces)
            {
                var before = surface.Shown;
                Show(b, surface, pose, eye);
                _fresh |= surface.Shown && !before; // it has no picture yet, or an old one
            }
            if (_softening is { IsCompleted: true } done)
            {
                _softening = null;
                done.GetAwaiter().GetResult(); // throws what went wrong in it
                foreach (var s in _surfaces.Where(s => s.Ready))
                {
                    s.Ready = false;
                    fixed (byte* p = s.Pixels) b.LoadPixels.Invoke(s.Texture, new object[] { (IntPtr)p, s.Pixels.Length });
                    b.Apply.Invoke(s.Texture, new object[] { false, false });
                }
            }
            if (!_fresh || _softening is not null) return;
            _fresh = false;
            // Beside the game, which would wait a few ms for it otherwise.
            var work = _surfaces.Where(s => s.Shown).Select(s => (s, BlurOf(s, pose, eye))).ToArray();
            if (work.Length > 0) _softening = Task.Run(() =>
            {
                foreach (var (s, blur) in work)
                {
                    Soften(_picture, blur, s.Light, s.Pixels);
                    s.Ready = true;
                }
            });
        }
        catch (Exception ex) { TurnOff(ex); }
    }

    public void Close()
    {
        if (_b is not { } b) return;
        try { Remove(b); }
        catch (Exception ex) { TurnOff(ex); }
    }

    /// <summary>A point on the other side of a mirror.</summary>
    internal static Vector3 Mirrored(Vector3 v, Vector3 point, Vector3 normal) => v - 2 * Vector3.Dot(v - point, normal) * normal;

    /// <summary>Half a turn around the mirror's normal; with the size negative
    /// all ways, that's the mirror image.</summary>
    internal static Quaternion Mirrored(Quaternion turn, Vector3 normal) => new Quaternion(normal, 0) * turn;

    private static void Show(Bindings b, Surface s, Pose screen, Vector3 eye)
    {
        var (point, normal) = (s.What.Point, s.What.Normal);
        var at = Mirrored(screen.At, point, normal);
        var toEye = eye - at;
        // Both in front of the surface, and the picture's front to be seen.
        var shown = Vector3.Dot(eye - point, normal) > 0.01f && Vector3.Dot(screen.At - point, normal) > 0
            && Vector3.Dot(Mirrored(eye, point, normal) - screen.At, screen.Facing) > 0;
        if (shown != s.Shown) b.SetActive.Invoke(s.Image, new object[] { s.Shown = shown });
        if (!shown) return;
        b.SetPosition.Invoke(s.Place, new[] { b.Vector(at) });
        b.SetRotation.Invoke(s.Place, new[] { b.Turn(Mirrored(screen.Turn, normal)) });
        b.SetScale.Invoke(s.Place, new[] { b.Vector(-screen.Scale * new Vector3((float)Width / Wide, 1, (float)Height / High)) });
        var alpha = s.What.Gloss.At(Vector3.Dot(Vector3.Normalize(toEye), normal));
        if (Math.Abs(alpha - s.Alpha) < 0.004f) return;
        b.SetMaterialColor.Invoke(s.Material, new[] { "_Color", b.NewColor.Invoke(new object[] { 1f, 1f, 1f, s.Alpha = alpha }) });
    }

    // ── Surfaces ──────────────────────────────────────────────────────────

    /// <summary>Finds what the screen is mirrored in. Goes on by one ray with
    /// each step.</summary>
    private IEnumerable<bool> Search(Bindings b, Pose screen, object screenObject)
    {
        _known.Clear();
        var found = new List<Found>();
        var tried = new List<Hit>();
        var (facing, right, down, wide) = (screen.Facing, screen.Right, screen.Down, screen.Wide);
        var rays = new List<(Vector3 From, Vector3 Way)> { (screen.At + facing * 0.05f, facing) };
        foreach (var ahead in new[] { 0.05f, 0.4f, 1, 2 })
            foreach (var way in new[] { down, -down, right, -right })
                rays.Add((screen.At + facing * (0.05f + ahead * wide), way));
        foreach (var (origin, way) in rays)
        {
            yield return true;
            if (found.Count == MaxSurfaces) break;
            if (b.Cast(origin, way, Far, Layers) is not { } hit) continue;
            // The same surface again, or one that faces away.
            if (tried.Any(t => Vector3.Dot(t.Normal, hit.Normal) > SameWay && Math.Abs(Vector3.Dot(t.Point - hit.Point, hit.Normal)) < Flat)) continue;
            tried.Add(hit);
            var gloss = GlossOf(b, hit.Collider);
            if (_layout.Length == 0) Mod.Log.Msg($"[light] {b.About(hit.Collider)} at {hit.Point:0.0}: {(gloss.Mirrors ? $"mirrors {gloss.Straight:0.00}, clear {gloss.Clear:0.00}" : "doesn't mirror")}");
            if (!gloss.Mirrors) continue;

            // Which part of it is there: looked at in squares, in line with
            // the surface's own sides.
            var middle = screen.At - Vector3.Dot(screen.At - hit.Point, hit.Normal) * hit.Normal;
            var turn = b.Rotation(b.ComponentTransform.Invoke(hit.Collider, null)!);
            var side = new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }.Select(v => Vector3.Transform(v, turn)).MinBy(v => Math.Abs(Vector3.Dot(v, hit.Normal)));
            var across = Vector3.Normalize(side - Vector3.Dot(side, hit.Normal) * hit.Normal);
            var along = Vector3.Cross(hit.Normal, across);
            var (cell, start) = (2 * Reach * wide / Cells, -Reach * wide);
            bool There(float u, float v)
            {
                var on = middle + across * u + along * v;
                return b.Cast(on + hit.Normal * 0.05f, -hit.Normal, 0.1f, Layers) is { } there
                    && Vector3.Dot(there.Normal, hit.Normal) > SameWay && Math.Abs(Vector3.Dot(there.Point - hit.Point, hit.Normal)) < Flat
                    && GlossOf(b, there.Collider) == gloss;
            }
            var cells = new bool[Cells, Cells];
            for (var i = 0; i < Cells; i++)
                for (var j = 0; j < Cells; j++)
                {
                    cells[i, j] = There(start + (i + 0.5f) * cell, start + (j + 0.5f) * cell);
                    yield return true;
                }
            var pieces = new List<(Vector2 From, Vector2 To)>();
            foreach (var (left, top, columns, rows) in Rectangles(cells, MaxPieces))
            {
                // From the middle of the outer squares to where it really ends.
                var from = new Vector2(start + (left + 0.5f) * cell, start + (top + 0.5f) * cell);
                var to = from + new Vector2((columns - 1) * cell, (rows - 1) * cell);
                var (a, z) = (from, to);
                for (var edge = 0; edge < 4; edge++)
                {
                    var (none, all) = (0f, 1f); // squares further that are surely there, and surely not
                    for (var step = 0; step < 6; step++)
                    {
                        var further = (none + all) / 2;
                        var there = true;
                        for (var k = 0; k < 3 && there; k++)
                        {
                            var share = k / 2f;
                            var (u, v) = edge switch
                            {
                                0 => (from.X - further * cell, from.Y + (to.Y - from.Y) * share),
                                1 => (to.X + further * cell, from.Y + (to.Y - from.Y) * share),
                                2 => (from.X + (to.X - from.X) * share, from.Y - further * cell),
                                _ => (from.X + (to.X - from.X) * share, to.Y + further * cell),
                            };
                            there = There(u, v);
                            yield return true;
                        }
                        if (there) none = further;
                        else all = further;
                    }
                    if (all == 1) none = 1;
                    if (edge == 0) a.X -= none * cell;
                    else if (edge == 1) z.X += none * cell;
                    else if (edge == 2) a.Y -= none * cell;
                    else z.Y += none * cell;
                }
                pieces.Add((a, z));
            }
            if (pieces.Sum(p => (p.To.X - p.From.X) * (p.To.Y - p.From.Y)) >= MinArea)
                found.Add(new(middle, hit.Normal, across, gloss, pieces));
        }
        var layout = string.Join("; ", found.Select(f => $"{f.Point:0.00} {f.Normal:0.00} {f.Gloss.Clear} {f.Gloss.Straight} {f.Gloss.Soft} {string.Join(" ", f.Pieces.Select(p => $"{p.From:0.0}{p.To:0.0}"))}"));
        if (layout == _layout || !b.IsNull(screenObject) && layout.Length == 0 && _surfaces.Count == 0)
        {
            _layout = layout.Length == 0 ? "none" : layout;
            yield break;
        }
        Remove(b);
        _layout = layout;
        foreach (var f in found) Make(b, f, screenObject);
        Mod.Log.Msg($"[light] the picture is mirrored in {found.Count} surface{(found.Count == 1 ? "" : "s")}");
    }

    private Gloss GlossOf(Bindings b, object collider)
    {
        var key = Game.Pointer(collider);
        if (!_known.TryGetValue(key, out var gloss)) _known[key] = gloss = b.Shape(collider) is { } shape
            ? Materials.GetValueOrDefault(shape)
            : b.OwnGloss(collider) is var (smooth, straight) ? OfSmoothness(smooth, straight) : default;
        return gloss;
    }

    private static Gloss OfSmoothness(float smooth, float straight)
    {
        var clear = Math.Clamp((smooth - 0.5f) / 0.4f, 0, 1);
        return new(clear, straight, 0.04f + 0.2f * (1 - clear));
    }

    /// <summary>The largest rectangles of squares that are there, without
    /// overlap.</summary>
    internal static List<(int Left, int Top, int Columns, int Rows)> Rectangles(bool[,] cells, int most)
    {
        var left = (bool[,])cells.Clone();
        var (columns, rows) = (left.GetLength(0), left.GetLength(1));
        var all = new List<(int, int, int, int)>();
        while (all.Count < most)
        {
            var (best, area) = ((0, 0, 0, 0), 0);
            for (var i = 0; i < columns; i++)
                for (var j = 0; j < rows; j++)
                {
                    var high = rows - j;
                    for (var wide = 0; i + wide < columns && high > 0; wide++)
                    {
                        var free = 0;
                        while (free < high && left[i + wide, j + free]) free++;
                        high = free;
                        if ((wide + 1) * high > area) (best, area) = ((i, j, wide + 1, high), (wide + 1) * high);
                    }
                }
            if (area == 0) break;
            all.Add(best);
            for (var i = 0; i < best.Item3; i++)
                for (var j = 0; j < best.Item4; j++) left[best.Item1 + i, best.Item2 + j] = false;
        }
        return all;
    }

    private void Make(Bindings b, Found f, object screenObject)
    {
        var s = new Surface { What = f }; // nothing to see until its picture is there
        _surfaces.Add(s); // first, so that Remove knows it
        const int rgba32 = 4;
        s.Texture = b.NewTexture.Invoke(new[] { Width, Height, Enum.ToObject(b.TextureFormat, rgba32), false });
        s.Everything.Add(s.Texture);
        fixed (byte* p = s.Pixels) b.LoadPixels.Invoke(s.Texture, new object[] { (IntPtr)p, s.Pixels.Length });
        b.Apply.Invoke(s.Texture, new object[] { false, false });
        _fresh = true;
        while (!Turns.Add(s.Turn)) s.Turn++;
        var mesh = b.Mesh(screenObject);

        object Material(string shader, int queue, int comparison, int operation)
        {
            var found = b.FindShader.Invoke(null, new object[] { shader }) ?? throw new MissingMemberException("no material " + shader);
            var material = b.NewMaterial.Invoke(new[] { found });
            s.Everything.Add(material);
            foreach (var (name, value) in new[] { ("_Stencil", StencilBit), ("_StencilComp", comparison), ("_StencilOp", operation),
                ("_StencilReadMask", StencilBit), ("_StencilWriteMask", StencilBit) })
                b.SetFloat.Invoke(material, new object[] { name, (float)value });
            b.SetQueue.Invoke(material, new object[] { queue });
            return material;
        }
        object Panel(string name, object material)
        {
            var made = b.NewObject.Invoke(new object[] { name });
            s.Everything.Add(made);
            b.SetMesh.Invoke(b.Add(made, b.MeshFilter), new[] { mesh });
            var renderer = b.Add(made, b.MeshRenderer);
            b.SetMaterial.Invoke(renderer, new[] { material });
            b.SetCastShadows.Invoke(renderer, new[] { Enum.ToObject(b.CastShadows, 0) });
            return made;
        }

        const int always = 8, equal = 3, nearer = 4, keep = 0, zero = 1, replace = 2;
        object Unseen(int queue, int operation)
        {
            var material = Material("UI/Default", queue, always, operation);
            b.SetFloat.Invoke(material, new object[] { "_ColorMask", 0f });
            b.SetFloat.Invoke(material, new object[] { "unity_GUIZTestMode", (float)nearer });
            return material;
        }
        var first = FirstQueue + 3 * s.Turn;
        var (mark, wipe) = (Unseen(first, replace), Unseen(first + 2, zero));
        // Unity's plane is 10 by 10 and faces up.
        var along = Vector3.Cross(f.Normal, f.Across);
        var turn = Quaternion.CreateFromRotationMatrix(new(f.Across.X, f.Across.Y, f.Across.Z, 0, f.Normal.X, f.Normal.Y, f.Normal.Z, 0,
            -along.X, -along.Y, -along.Z, 0, 0, 0, 0, 1));
        foreach (var ((from, to), material) in f.Pieces.SelectMany(piece => new[] { (piece, mark), (piece, wipe) }))
        {
            var place = b.GameObjectTransform.Invoke(Panel("DorkNet video mirror", material), null)!;
            var middle = (from + to) / 2;
            b.SetPosition.Invoke(place, new[] { b.Vector(f.Point + f.Across * middle.X + along * middle.Y + f.Normal * Above) });
            b.SetRotation.Invoke(place, new[] { b.Turn(turn) });
            b.SetScale.Invoke(place, new[] { b.Vector(new((to.X - from.X) / 10, 1, (to.Y - from.Y) / 10)) });
        }

        s.Material = Material("UI/Default-ZTestAlways", first + 1, equal, keep);
        b.SetTexture.Invoke(s.Material, new[] { "_MainTex", Game.As(s.Texture, b.TextureType) });
        s.Image = Panel("DorkNet mirrored video", s.Material);
        s.Place = b.GameObjectTransform.Invoke(s.Image, null)!;
        b.SetActive.Invoke(s.Image, new object[] { false });
    }

    private void Remove(Bindings b)
    {
        var all = _surfaces.SelectMany(s => s.Everything).ToList();
        foreach (var s in _surfaces) Turns.Remove(s.Turn);
        _surfaces.Clear();
        (_layout, _search, _nextSearch) = ("", null, 0);
        foreach (var made in all)
            if (!b.IsNull(made)) b.Destroy.Invoke(null, new[] { made });
    }

    private static Bindings? Ready()
    {
        if (_b is not null) return _b;
        var b = new Bindings(Mod.ResolveType);
        if (b.Missing.Count > 0) throw new MissingMemberException("this game version lacks " + string.Join(", ", b.Missing));
        return _b = b;
    }

    private void TurnOff(Exception ex)
    {
        _off = true; // the video and its light go on
        var cause = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
        Mod.Log.Warning($"[light] mirrored pictures are off after an error: {cause.GetType().Name}: {cause.Message}");
        try { if (_b is { } b) Remove(b); }
        catch (Exception again) { Mod.Log.Warning($"[light] couldn't remove them: {again.GetType().Name}"); }
    }

    /// <summary>What this needs on top of the light.</summary>
    internal sealed class Bindings : VideoLight.Bindings
    {
        public readonly Type TextureType, MeshFilter, MeshRenderer, CastShadows;
        public readonly MethodInfo Scale, SetScale, LoadPixels, Apply, SetMesh, SetMaterial, SetCastShadows;
        public readonly MethodInfo FindShader, SetFloat, SetMaterialColor, SetTexture, SetQueue;
        public readonly ConstructorInfo NewMaterial;
        private readonly Type _toolCollider, _container, _triggers;
        private readonly MethodInfo _raycast, _hitPoint, _hitNormal, _hitCollider, _getMesh, _inParent, _shapeOf, _shapeMaterial;
        private readonly MethodInfo _materialOf, _hasProperty, _getFloat, _nameOf;

        public Bindings(Func<string, Type?> resolve) : base(resolve)
        {
            var transform = T("UnityEngine.Transform");
            Scale = M(transform, "get_lossyScale");
            SetScale = M(transform, "set_localScale", "Vector3");
            TextureType = T("UnityEngine.Texture");
            var texture = T("UnityEngine.Texture2D");
            LoadPixels = M(texture, "LoadRawTextureData", "IntPtr", "Int32");
            Apply = M(texture, "Apply", "Boolean", "Boolean");

            MeshFilter = T("UnityEngine.MeshFilter");
            _getMesh = M(MeshFilter, "get_sharedMesh");
            SetMesh = M(MeshFilter, "set_sharedMesh", "Mesh");
            MeshRenderer = T("UnityEngine.MeshRenderer");
            SetMaterial = M(RendererType, "set_sharedMaterial", "Material");
            _materialOf = M(RendererType, "get_sharedMaterial");
            SetCastShadows = M(RendererType, "set_shadowCastingMode", "ShadowCastingMode");
            CastShadows = ParameterType(SetCastShadows);

            var material = T("UnityEngine.Material");
            FindShader = M(T("UnityEngine.Shader"), "Find", "String");
            NewMaterial = C(material, "Shader");
            SetFloat = M(material, "SetFloat", "String", "Single");
            SetMaterialColor = M(material, "SetColor", "String", "Color");
            SetTexture = M(material, "SetTexture", "String", "Texture");
            SetQueue = M(material, "set_renderQueue", "Int32");
            _hasProperty = M(material, "HasProperty", "String");
            _getFloat = M(material, "GetFloat", "String");
            _nameOf = M(T("UnityEngine.Object"), "get_name");

            _raycast = M(T("UnityEngine.Physics"), "Raycast", "Vector3", "Vector3", "RaycastHit&", "Single", "Int32", "QueryTriggerInteraction");
            _triggers = T("UnityEngine.QueryTriggerInteraction");
            var hit = T("UnityEngine.RaycastHit");
            _hitPoint = M(hit, "get_point");
            _hitNormal = M(hit, "get_normal");
            _hitCollider = M(hit, "get_collider");

            _toolCollider = T("ToolCollider");
            _container = T("RecRoom.Core.Creation.Shapes.ShapeContainer");
            _inParent = M(T("UnityEngine.GameObject"), "GetComponentInParent", "Type");
            _shapeOf = M(_container, "TryGetShapeFromToolCollider", "ToolCollider", "KODCANDBONA&");
            _shapeMaterial = M(T("RecRoom.Core.Creation.Shapes.ShapeContainer+KODCANDBONA"), "get_IEGHFJJGFMO");
        }

        public object? Mesh(object gameObject) =>
            GetComponent.Invoke(gameObject, new[] { Il2CppTypeOf(MeshFilter) }) is { } filter ? _getMesh.Invoke(As(filter, MeshFilter), null)
                : throw new MissingMemberException("the screen has no mesh");

        public Hit? Cast(Vector3 from, Vector3 way, float far, int layers)
        {
            const int ignore = 1;
            var arguments = new[] { Vector(from), Vector(way), null, far, layers, Enum.ToObject(_triggers, ignore) };
            if (_raycast.Invoke(null, arguments) is not true || arguments[2] is not { } hit || _hitCollider.Invoke(hit, null) is not { } collider) return null;
            return new(Read(_hitPoint.Invoke(hit, null)!), Read(_hitNormal.Invoke(hit, null)!), collider);
        }

        /// <summary>The material of the shape this belongs to.</summary>
        public int? Shape(object collider)
        {
            var thing = ComponentGameObject.Invoke(collider, null)!;
            if (GetComponent.Invoke(thing, new[] { Il2CppTypeOf(_toolCollider) }) is not { } part || IsNull(part)
                || _inParent.Invoke(thing, new[] { Il2CppTypeOf(_container) }) is not { } container || IsNull(container)) return null;
            var arguments = new[] { As(part, _toolCollider), null };
            return _shapeOf.Invoke(As(container, _container), arguments) is true && arguments[1] is { } shape
                ? Convert.ToInt32(_shapeMaterial.Invoke(shape, null)) : null;
        }

        /// <summary>For what isn't a shape: its renderer's smoothness, with
        /// what most things reflect straight on.</summary>
        public (float Smooth, float Straight)? OwnGloss(object collider)
        {
            if (OwnMaterial(collider) is not { } material) return null;
            foreach (var name in new[] { "_Smoothness", "_Glossiness" })
                if (_hasProperty.Invoke(material, new object[] { name }) is true) return ((float)_getFloat.Invoke(material, new object[] { name })!, 0.04f);
            return null;
        }

        private object? OwnMaterial(object collider) =>
            GetComponent.Invoke(ComponentGameObject.Invoke(collider, null), new[] { Il2CppTypeOf(RendererType) }) is { } renderer && !IsNull(renderer)
            && _materialOf.Invoke(As(renderer, RendererType), null) is { } material && !IsNull(material) ? material : null;

        /// <summary>For the log.</summary>
        public string About(object collider) => Shape(collider) is { } shape ? $"a shape of material {shape}"
            : $"{_nameOf.Invoke(collider, null)} ({(OwnMaterial(collider) is { } material ? _nameOf.Invoke(material, null) : "no material")})";
    }
}
