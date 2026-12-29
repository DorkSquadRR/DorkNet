// The light a Remote Video Player's picture throws on what's around it, in
// the picture's own colours: on walls and floors, and on players. What shines
// shows the picture itself instead (VideoMirror): there these lights would
// only be bright dots.
//
// Nearly all of the game's shaders take real lights (_ADDITIONAL_LIGHTS), so
// these are ordinary Unity lights, one for each quarter of the picture. Spot
// lights won't do: the game cuts them down to 90 degrees (2023-03-21, ISIL
// LightBinningPass.txt, CopyToBinnableLights), and their edges show as rings
// on a plain wall. Its own dome light is a point light that only shines
// ahead, weaker to the sides, until nothing at 90 degrees: just like a
// screen, so it's set up the same (URPLight, as in the prefab
// [DynamicDomeLightGadget_CV2]). They cast no shadows, which would cost far
// more than the lights do.
using System;
using System.Numerics;
using System.Reflection;

namespace DorkNet.ClientMod;

internal sealed unsafe class VideoLight
{
    private const string Setting = "DorkNet.VideoLight"; // with the game's own settings
    // The screen is Unity's plane, lying on its back: 10 by 10, its left side
    // at +x and its top at -z as seen by who watches it.
    private const float PlaneHalf = 5;
    private const float InFront = 0.03f;                   // metres, clear of the frame
    private const float Angle = 180, FullAngle = 0;        // of the half in front, weaker from the middle on
    private const float Strength = 2;                      // times what the screen would really give
    private const float Reach = 4, MaxRange = 40;          // in screen widths, and metres
    private const float Fade = 0.12f;                      // seconds; cuts and flashes come softened
    private const float MeasureEvery = 0.04f, PlaceEvery = 0.1f;
    private const float Dark = 0.004f;                     // off below this
    private const int Across = 96, Down = 54;              // pixels looked at

    /// <summary>One light for the whole picture, for headsets.</summary>
    public static bool Simple { get; set; }

    /// <summary>Whether videos light up the room, for this player alone.</summary>
    public static bool On { get; private set; } = true;

    internal static readonly float[] Linear = MakeLinear();
    private static Bindings? _b;
    private static bool _off, _read;

    private readonly Vector3[] _picture = new Vector3[4], _shown = new Vector3[4], _put = new Vector3[4];
    private readonly object?[] _objects = new object?[4], _places = new object?[4], _lights = new object?[4];
    private readonly bool[] _lit = new bool[4];
    private float _area, _last, _nextMeasure, _nextPlace;

    /// <summary>False once lights don't work in this game.</summary>
    public static bool Available => !_off;

    public static void Set(Plex.Bindings b, bool on)
    {
        (On, _read) = (on, true);
        b.WriteSetting.Invoke(null, new object[] { Setting, on ? 1f : 0f });
        b.SaveSettings.Invoke(null, null);
    }

    /// <summary>Takes the colours of a new picture.</summary>
    /// <param name="pixels">RGBA, from the bottom row up.</param>
    public void See(IntPtr pixels, int width, int height, float now)
    {
        if (_off || !On || now < _nextMeasure) return;
        _nextMeasure = now + MeasureEvery;
        Measure((byte*)pixels, width, height, _picture);
    }

    /// <summary>The average colour of each quarter, in linear light: bottom
    /// left, bottom right, top left, top right.</summary>
    internal static void Measure(byte* pixels, int width, int height, Vector3[] into)
    {
        Span<Vector3> sums = stackalloc Vector3[4];
        Span<int> counts = stackalloc int[4];
        sums.Clear();
        counts.Clear();
        var (columns, rows) = (Math.Min(Across, width), Math.Min(Down, height));
        for (var row = 0; row < rows; row++)
        {
            var line = pixels + (long)(height * (2 * row + 1) / (2 * rows)) * width * 4;
            for (var column = 0; column < columns; column++)
            {
                var pixel = line + (long)(width * (2 * column + 1) / (2 * columns)) * 4;
                var quarter = (2 * row < rows ? 0 : 2) + (2 * column < columns ? 0 : 1);
                sums[quarter] += new Vector3(Linear[pixel[0]], Linear[pixel[1]], Linear[pixel[2]]);
                counts[quarter]++;
            }
        }
        for (var i = 0; i < 4; i++) into[i] = counts[i] == 0 ? default : sums[i] / counts[i];
    }

    /// <summary>Every frame while there's a picture.</summary>
    /// <param name="screen">The gadget's screen, a GameObject.</param>
    public void Update(object gadget, object screen, float now)
    {
        if (_off)
        {
            if (_objects[0] is not null) Close(); // an error with another video turned them all off
            return;
        }
        try
        {
            if (Ready() is not { } b) return;
            if (!On)
            {
                Remove(b);
                return;
            }
            if (_lights[0] is null || b.IsNull(_lights[0]!)) Make(b);
            if (now >= _nextPlace)
            {
                _nextPlace = now + PlaceEvery;
                Place(b, gadget, screen);
            }
            var step = 1 - MathF.Exp(-Math.Clamp(now - _last, 0, 1) / Fade);
            _last = now;
            for (var i = 0; i < Count; i++)
            {
                var target = Simple ? (_picture[0] + _picture[1] + _picture[2] + _picture[3]) / 4 : _picture[i];
                _shown[i] += (target - _shown[i]) * step;
                Shine(b, i);
            }
        }
        catch (Exception ex) { TurnOff(ex); }
    }

    /// <summary>Takes the lights away.</summary>
    public void Close()
    {
        if (_b is not { } b) return;
        try { Remove(b); }
        catch (Exception ex) { TurnOff(ex); }
    }

    private static int Count => Simple ? 1 : 4;

    private static Bindings? Ready()
    {
        if (_b is null)
        {
            var b = new Bindings(Mod.ResolveType);
            if (b.Missing.Count > 0) throw new MissingMemberException("this game version lacks " + string.Join(", ", b.Missing));
            _b = b;
        }
        if (!_read)
        {
            _read = true;
            On = (float)_b.ReadSetting.Invoke(null, new object[] { Setting, 1f })! > 0.5f;
        }
        return _b;
    }

    private void Make(Bindings b)
    {
        Remove(b); // what a room change left of them
        for (var i = 0; i < Count; i++)
        {
            // Not below the gadget, whose parts the game copies and counts.
            var made = _objects[i] = b.NewObject.Invoke(new object[] { "DorkNet video light" });
            _places[i] = b.GameObjectTransform.Invoke(made, null)!;
            var light = _lights[i] = b.AddLight(made);
            b.SetEnabled.Invoke(light, new object[] { false });
            b.SetType.Invoke(light, new[] { Enum.ToObject(b.LightType, 2) }); // point
            b.SetShadows.Invoke(light, new[] { Enum.ToObject(b.LightShadows, 0) });
            var extras = b.Add(made, b.LightExtras);
            b.SetHighlight.Invoke(extras, new object[] { 0f });
            b.SetHemisphere.Invoke(extras, new object[] { true });
            b.SetAngle.Invoke(extras, new object[] { Angle });
            b.SetFullAngle.Invoke(extras, new object[] { FullAngle });
            (_lit[i], _put[i], _shown[i]) = (false, default, default);
        }
        _nextPlace = 0;
        Mod.Log.Msg($"[light] a video lights up the room, with {Count} light{(Count == 1 ? "" : "s")}");
    }

    private void Place(Bindings b, object gadget, object screen)
    {
        var plane = b.GameObjectTransform.Invoke(screen, null)!;
        Vector3 At(float x, float z) => b.Read(b.TransformPoint.Invoke(plane, new[] { b.Vector(new(x, 0, z)) })!);
        var (left, top, middle) = (At(PlaneHalf, 0), At(0, -PlaneHalf), At(0, 0));
        var (width, height) = (2 * Vector3.Distance(left, middle), 2 * Vector3.Distance(top, middle));
        var area = width * height;
        if (Math.Abs(area - _area) > _area * 0.01f)
        {
            _area = area; // another size gives another brightness, also in the same colours
            Array.Fill(_put, new Vector3(-1));
        }

        var facing = b.Rotation(b.ComponentTransform.Invoke(gadget, null)!);
        var forward = Vector3.Transform(Vector3.UnitZ, facing) * InFront;
        for (var i = 0; i < Count; i++)
        {
            var (across, up) = Simple ? (0, 0) : (i % 2 == 0 ? 1 : -1, i < 2 ? -1 : 1);
            var at = middle + (left - middle) * (across * 0.5f) + (top - middle) * (up * 0.5f) + forward;
            b.SetPosition.Invoke(_places[i], new[] { b.Vector(at) });
            b.SetRotation.Invoke(_places[i], new[] { b.Turn(facing) });
            b.SetRange.Invoke(_lights[i], new object[] { Math.Clamp(width * Reach, 0.1f, MaxRange) });
        }
    }

    private void Shine(Bindings b, int i)
    {
        var colour = _shown[i];
        var most = Math.Max(colour.X, Math.Max(colour.Y, colour.Z));
        var lit = most > Dark;
        if (lit != _lit[i]) b.SetEnabled.Invoke(_lights[i], new object[] { _lit[i] = lit });
        if (!lit || Vector3.DistanceSquared(colour, _put[i]) < 1e-7f) return;
        _put[i] = colour;
        // A screen gives its area over pi. Unity wants a colour as it's
        // written, not as light, so how bright goes into the intensity.
        b.SetColor.Invoke(_lights[i], new[] { b.NewColor.Invoke(new object[] { Written(colour.X / most), Written(colour.Y / most), Written(colour.Z / most), 1f }) });
        b.SetIntensity.Invoke(_lights[i], new object[] { most * Strength * _area / Count / MathF.PI });
    }

    private void Remove(Bindings b)
    {
        for (var i = 0; i < _objects.Length; i++)
        {
            var made = _objects[i];
            (_objects[i], _places[i], _lights[i]) = (null, null, null);
            if (made is not null && !b.IsNull(made)) b.Destroy.Invoke(null, new[] { made });
        }
    }

    internal static float Written(float light) => light <= 0.0031308f ? light * 12.92f : 1.055f * MathF.Pow(light, 1 / 2.4f) - 0.055f;

    private static float[] MakeLinear()
    {
        var table = new float[256];
        for (var i = 0; i < table.Length; i++)
        {
            var c = i / 255f;
            table[i] = c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        }
        return table;
    }

    private void TurnOff(Exception ex)
    {
        _off = true; // the video itself goes on
        var cause = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
        Mod.Log.Warning($"[light] off after an error: {cause.GetType().Name}: {cause.Message}");
        try { if (_b is { } b) Remove(b); }
        catch (Exception again) { Mod.Log.Warning($"[light] couldn't remove the lights: {again.GetType().Name}"); }
    }

    /// <summary>What this needs on top of the rest.</summary>
    internal class Bindings : Plex.Bindings
    {
        public readonly Type LightType, LightShadows, LightExtras;
        public readonly ConstructorInfo NewObject;
        public readonly MethodInfo SetEnabled, SetType, SetShadows, SetRange, SetColor, SetIntensity, SetHighlight, SetHemisphere, SetAngle, SetFullAngle;
        public readonly MethodInfo TransformPoint, SetPosition, SetRotation;
        private readonly Type _light;
        private readonly MethodInfo _addComponent, _rotation;
        private readonly ConstructorInfo _newVector, _newQuaternion;
        private readonly FieldInfo _x, _y, _z, _w;

        public Bindings(Func<string, Type?> resolve) : base(resolve)
        {
            var gameObject = T("UnityEngine.GameObject");
            NewObject = C(gameObject, "String");
            _addComponent = M(gameObject, "AddComponent", "Type");
            _light = T("UnityEngine.Light");
            SetEnabled = M(_light, "set_enabled", "Boolean");
            SetType = M(_light, "set_type", "LightType");
            LightType = ParameterType(SetType);
            SetShadows = M(_light, "set_shadows", "LightShadows");
            LightShadows = ParameterType(SetShadows);
            SetRange = M(_light, "set_range", "Single");
            SetColor = M(_light, "set_color", "Color");
            SetIntensity = M(_light, "set_intensity", "Single");
            LightExtras = T("UnityEngine.Rendering.Universal.URPLight"); // the game's own
            SetHighlight = M(LightExtras, "set_specularContribution", "Single");
            SetHemisphere = M(LightExtras, "set_isHemisphereLight", "Boolean");
            SetAngle = M(LightExtras, "set_hemisphereLightOuterAngle", "Single");
            SetFullAngle = M(LightExtras, "set_hemisphereLightInnerAngle", "Single");

            var transform = T("UnityEngine.Transform");
            TransformPoint = M(transform, "TransformPoint", "Vector3");
            SetPosition = M(transform, "set_position", "Vector3");
            SetRotation = M(transform, "set_rotation", "Quaternion");
            _rotation = M(transform, "get_rotation");
            _newVector = C(T("UnityEngine.Vector3"), "Single", "Single", "Single");
            var quaternion = T("UnityEngine.Quaternion");
            _newQuaternion = C(quaternion, "Single", "Single", "Single", "Single");
            (_x, _y, _z, _w) = (F(quaternion, "x"), F(quaternion, "y"), F(quaternion, "z"), F(quaternion, "w"));
        }

        public object AddLight(object gameObject) => Add(gameObject, _light);
        public object Add(object gameObject, Type component) => As(_addComponent.Invoke(gameObject, new[] { Il2CppTypeOf(component) })!, component);

        public object Vector(Vector3 v) => _newVector.Invoke(new object[] { v.X, v.Y, v.Z });
        public object Turn(Quaternion q) => _newQuaternion.Invoke(new object[] { q.X, q.Y, q.Z, q.W });

        public Quaternion Rotation(object transform)
        {
            var q = _rotation.Invoke(transform, null)!;
            return new((float)_x.GetValue(q)!, (float)_y.GetValue(q)!, (float)_z.GetValue(q)!, (float)_w.GetValue(q)!);
        }
    }
}
