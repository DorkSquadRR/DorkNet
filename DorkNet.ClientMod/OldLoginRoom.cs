// The room behind the old login screen, as the game had it until spring 2021:
// a dark stage with a wooden floor, a spotlight on the logo, and its music. The logo is ours,
// in 3D (tools/build-logo-3d.py makes it from the website's dorknet.svg).
//
// The room went with the old screen; what it was made of is still used
// elsewhere: the wood by the Charades room, the light by a circuits object.
// Places, colors and lights are those of the old room.
// (2021-04-09, scene VRAccountSelection; 2023-03-21, resources
// "[charades_inkspace_mainhull_sandbox] variant" and "[circuitstagelight]")
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;

namespace DorkNet.ClientMod;

internal sealed class OldLoginRoom
{
    private const string Shader = "AG/Standard-Opaque";
    private const float FloorSize = 37.69f;
    // Where the player's eyes were, in the old room.
    private static readonly Vector3 Eyes = new(-0.02f, 1.025f, -0.5f);
    // Higher than it was (1.35): on a flat screen the menu would cover it.
    private static readonly Vector3 LogoAt = new(0, 2.26f, 4.146f);
    private const float LogoWidth = 2.3f, LogoSwing = 14, SwingSeconds = 9;

    private static readonly string[] Ambient = { "ambientMode", "ambientSkyColor", "ambientEquatorColor", "ambientGroundColor", "fog", "fogMode", "fogColor", "fogStartDistance", "fogEndDistance" };

    private const string Sound = "RecRoom.Audio.AudioManager";
    private readonly OldWatchUi _ui;
    private readonly object _camera, _root, _logo;
    private readonly List<object> _made = new(); // what doesn't go with its object
    private readonly List<Action> _undo = new();

    public OldLoginRoom(OldWatchUi ui, object camera, int layer)
    {
        (_ui, _camera) = (ui, camera);
        _root = Node(null, "DorkNet old login room", default, layer);
        try
        {
            Backdrop();
            Floor(layer);
            _logo = Logo(layer);
            Lights(layer);
            OldGame.Or("login: stage light", false, () => { StageLight(layer); return true; });
            OldGame.Or("login: music", false, () => { Music(); return true; });
        }
        catch
        {
            Remove();
            throw;
        }
    }

    /// <summary>Stays in front of the player, and turns the logo a little.</summary>
    public void Update(float now)
    {
        // Only the old music: the title screen starts its own a little later.
        OldGame.Or("login: the new music", false, () =>
        {
            if (OldGame.Static(Sound, "IsPlayingMusic") is true) OldGame.Static(Sound, "StopMusic");
            return true;
        });
        var eye = OldGame.Call(_camera, "get_transform")!;
        OldGame.Set(_root, "position", OldGame.Get(eye, "position"));
        var turn = Read(OldGame.Get(eye, "eulerAngles")!);
        OldGame.Set(_root, "eulerAngles", Vector(new(0, turn.Y, 0)));
        OldGame.Set(_logo, "localEulerAngles", Vector(new(0, LogoSwing * MathF.Sin(now * MathF.Tau / SwingSeconds), 0)));
    }

    public void Remove()
    {
        foreach (var undo in _undo) OldGame.Or("login: putting it back", false, () => { undo(); return true; });
        _undo.Clear();
        if (_ui.Alive(_root)) _ui.Remove(_root);
        foreach (var made in _made) if (_ui.Alive(made)) OldGame.Static("UnityEngine.Object", "Destroy", made);
        _made.Clear();
    }

    // ── What is in it ──

    /// <summary>Black all around, and the warm light from below that the wood
    /// gives back.</summary>
    private void Backdrop()
    {
        const int color = 2, threeColors = 1;
        foreach (var name in new[] { "clearFlags", "backgroundColor" })
        {
            var before = OldGame.Get(_camera, name);
            _undo.Add(() => { if (_ui.Alive(_camera)) OldGame.Set(_camera, name, before); });
        }
        OldGame.Set(_camera, "clearFlags", color);
        OldGame.Set(_camera, "backgroundColor", Color(0, 0, 0));

        const string settings = "UnityEngine.RenderSettings";
        foreach (var name in Ambient)
        {
            var before = OldGame.Static(settings, "get_" + name);
            _undo.Add(() => OldGame.Static(settings, "set_" + name, before));
        }
        // The floor fades away into the dark.
        const int even = 1;
        OldGame.Static(settings, "set_fog", true);
        OldGame.Static(settings, "set_fogMode", even);
        OldGame.Static(settings, "set_fogColor", Color(0, 0, 0));
        OldGame.Static(settings, "set_fogStartDistance", 2f);
        OldGame.Static(settings, "set_fogEndDistance", 20f);
        // The new title screen has a small floor of its own, which its pages cover.
        if (OldGame.Static("UnityEngine.GameObject", "Find", "/Plane") is { } plane && _ui.Alive(plane))
        {
            OldGame.Call(plane, "SetActive", false);
            _undo.Add(() => { if (_ui.Alive(plane)) OldGame.Call(plane, "SetActive", true); });
        }
        OldGame.Static(settings, "set_ambientMode", threeColors);
        OldGame.Static(settings, "set_ambientSkyColor", Color(0, 0, 0));
        OldGame.Static(settings, "set_ambientEquatorColor", Color(.144f, .074f, .043f));
        OldGame.Static(settings, "set_ambientGroundColor", Color(.561f, .286f, .169f));
    }

    private void Floor(int layer)
    {
        var half = FloorSize / 2;
        var floor = Shape("Floor", new(0, 0, 2.739f), layer,
            new[] { -half, 0, -half, -half, 0, half, half, 0, half, half, 0, -half },
            new float[] { 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1, 0 },
            new float[] { 0, 0, 1, 0, 1, 1, 0, 1 },
            new[] { 0, 1, 2, 0, 2, 3 }, tangents: true);
        var material = Material(Wood());
        // The planks run away from the player.
        foreach (var picture in new[] { "_BaseMap", "_BumpMap", "_SpecGlossMap" })
            OldGame.Or("login: " + picture, false, () => { OldGame.Call(material, "SetTextureScale", picture, Two(14.1f, 47.47f)); return true; });
        OldGame.Call(material, "SetColor", "_BaseColor", Color(1, .66f, .35f));
        Paint(floor, material, shadows: false);
    }

    private object Wood()
    {
        var room = Resource("[charades_inkspace_mainhull_sandbox] variant");
        foreach (var part in _ui.PartsIn(room, OldGame.Type("UnityEngine.MeshRenderer")))
            foreach (var material in OldGame.Items(OldGame.Get(part, "sharedMaterials")))
                if (_ui.Alive(material) && OldGame.Get(material, "name") is string name && name.StartsWith("Wood_Floor", StringComparison.Ordinal)) return material;
        throw new MissingMemberException("the game has no wooden floor");
    }

    private object Logo(int layer)
    {
        var file = TitleLogo.File("dorknet-logo-3d.bin");
        using var read = new BinaryReader(new MemoryStream(file));
        var (corners, triangles) = (read.ReadInt32(), read.ReadInt32());
        var (places, normals, onPicture) = (new float[corners * 3], new float[corners * 3], new float[corners * 2]);
        for (var i = 0; i < corners; i++)
        {
            for (var j = 0; j < 3; j++) places[i * 3 + j] = read.ReadSingle();
            for (var j = 0; j < 3; j++) normals[i * 3 + j] = read.ReadSingle();
            for (var j = 0; j < 2; j++) onPicture[i * 2 + j] = read.ReadSingle();
        }
        var order = new int[triangles * 3];
        for (var i = 0; i < order.Length; i++) order[i] = read.ReadUInt16();

        var logo = Shape("DorkNet logo", LogoAt, layer, places, normals, onPicture, order);
        OldGame.Set(logo, "localScale", Vector(new(LogoWidth, LogoWidth, LogoWidth)));
        var shader = OldGame.Static("UnityEngine.Shader", "Find", Shader);
        var material = shader is not null && _ui.Alive(shader)
            ? Keep(Activator.CreateInstance(OldGame.Type("UnityEngine.Material"), shader)!)
            : Bare(Material(Wood()));
        var picture = Keep(_ui.Load(TitleLogo.File("dorknet-logo-3d.png")));
        OldGame.Call(material, "SetTexture", "_BaseMap", OldGame.As(picture, "UnityEngine.Texture"));
        OldGame.Call(material, "SetColor", "_BaseColor", Color(1, 1, 1));
        OldGame.Call(material, "SetColor", "_SpecColor", Color(.2f, .2f, .2f));
        OldGame.Call(material, "SetFloat", "_Smoothness", .45f);
        Paint(logo, material, shadows: true);
        return logo;
    }

    /// <summary>Without the pictures of what it was made for.</summary>
    private static object Bare(object material)
    {
        foreach (var picture in new[] { "_BumpMap", "_SpecGlossMap" }) OldGame.Call(material, "SetTexture", picture, null);
        return material;
    }

    private void Lights(int layer)
    {
        Light("Spot", new(-.462f, 4.709f, -3.339f), layer, Color(1, .81f, .60f), 75, .54f);
        var key = Light("Key light", new(-1.6f, 4.9f, -.6f), layer, Color(1, .98f, .91f), 1.1f);
        OldGame.Set(_ui.TransformOf(key), "localEulerAngles", Vector(new(17.3f, 0, 0)));
        Light("Logo bounce", LogoAt + new Vector3(.191f, .785f, -.9f), layer, Color(.91f, .63f, .54f), .36f, 5.69f);
        Light("Floor bounce", new(0, .27f, 2.873f), layer, Color(1, .60f, .28f), .5f, 4.44f);
    }

    /// <summary>One that shines everywhere, or, with a reach, all around it.</summary>
    private object Light(string name, Vector3 at, int shinesOn, object color, float strength, float reach = 0)
    {
        const int sun = 1, point = 2, soft = 2;
        var made = OldGame.Call(Node(_root, name, at, shinesOn), "get_gameObject")!;
        var light = OldGame.Add(made, "UnityEngine.Light");
        OldGame.Set(light, "type", reach > 0 ? point : sun);
        OldGame.Set(light, "color", color);
        OldGame.Set(light, "intensity", strength);
        if (reach > 0) OldGame.Set(light, "range", reach);
        else OldGame.Set(light, "shadows", soft);
        OldGame.Set(light, "cullingMask", 1 << shinesOn);
        OldGame.Add(made, "UnityEngine.Rendering.Universal.URPLight");
        return made;
    }

    /// <summary>The lamp above the player with its beam. Only what is to be
    /// seen of it: the rest belongs to circuits.</summary>
    private void StageLight(int layer)
    {
        var from = Resource("[circuitstagelight]");
        var lamp = _ui.Child(from, "StageLight") ?? throw new MissingMemberException("it has no StageLight");
        var at = Node(_root, "Stage light", new(-.442f, 4.91f, -3.81f), layer);
        foreach (var part in _ui.PartsIn(lamp, OldGame.Type("UnityEngine.MeshRenderer")))
        {
            var like = OldGame.Call(part, "get_transform")!;
            if (_ui.Part(like, OldGame.Type("UnityEngine.MeshFilter")) is not { } filter || OldGame.Get(filter, "sharedMesh") is not { } mesh || !_ui.Alive(mesh)) continue;
            var copy = Node(at, _ui.Name(like), default, layer);
            // Where it is in the lamp, whatever lies between.
            OldGame.Set(copy, "localPosition", OldGame.Call(lamp, "InverseTransformPoint", OldGame.Get(like, "position")));
            OldGame.Set(copy, "localRotation", OldGame.Static("UnityEngine.Quaternion", "op_Multiply",
                OldGame.Static("UnityEngine.Quaternion", "Inverse", OldGame.Get(lamp, "rotation")), OldGame.Get(like, "rotation")));
            OldGame.Set(copy, "localScale", OldGame.Get(like, "lossyScale"));
            var made = OldGame.Call(copy, "get_gameObject")!;
            OldGame.Set(OldGame.Add(made, "UnityEngine.MeshFilter"), "sharedMesh", mesh);
            var renderer = OldGame.Add(made, "UnityEngine.MeshRenderer");
            OldGame.Set(renderer, "sharedMaterials", OldGame.Get(part, "sharedMaterials"));
            OldGame.Set(renderer, "shadowCastingMode", 0);
        }
    }

    /// <summary>What the old screen played. The game's radio still has it.</summary>
    private void Music()
    {
        const string name = "Organism";
        const float loud = .35f;
        Resource("[radio]");
        foreach (var clip in Loaded("UnityEngine.AudioClip"))
        {
            if (OldGame.Get(clip, "name") as string != name) continue;
            var plays = OldGame.Add(OldGame.Call(Node(_root, "Music", default, 0), "get_gameObject")!, "UnityEngine.AudioSource");
            OldGame.Set(plays, "playOnAwake", false);
            OldGame.Set(plays, "clip", OldGame.As(clip, "UnityEngine.AudioClip"));
            OldGame.Set(plays, "loop", true);
            OldGame.Set(plays, "volume", loud);
            OldGame.Set(plays, "spatialBlend", 0f);
            // As loud as the player set the game's music.
            if (OldGame.Items(OldGame.Static("UnityEngine.Resources", "LoadAll", "audio/routingmixers/music", Game.TypeOf(OldGame.Type("UnityEngine.Audio.AudioMixerGroup")))).FirstOrDefault() is { } music)
                OldGame.Set(plays, "outputAudioMixerGroup", OldGame.As(music, "UnityEngine.Audio.AudioMixerGroup"));
            OldGame.Call(plays, "Play");
            return;
        }
        throw new MissingMemberException($"the game has no {name}");
    }

    private static IEnumerable<object> Loaded(string type) =>
        OldGame.Items(OldGame.Static("UnityEngine.Resources", "FindObjectsOfTypeAll", Game.TypeOf(OldGame.Type(type))));

    /// <summary>The golden hologram behind the menu, with the watch's round
    /// corners; one wide and one high until <see cref="Size"/>.</summary>
    /// <param name="shape">How wide it is for its height.</param>
    public object Hologram(object on, int layer, float shape)
    {
        const float round = .06f; // of the height
        const int steps = 8;
        var (places, normals, picture) = (new List<float>(), new List<float>(), new List<float>());
        void Corner(float x, float y)
        {
            places.AddRange(new[] { x, y, 0 });
            normals.AddRange(new float[] { 0, 0, -1 });
            picture.AddRange(new[] { x + .5f, y + .5f });
        }
        Corner(0, 0);
        for (var corner = 0; corner < 4; corner++)
            for (var i = 0; i <= steps; i++)
            {
                var (sin, cos) = MathF.SinCos((corner + (float)i / steps) * MathF.PI / 2);
                var (right, up) = (corner is 0 or 3 ? 1 : -1, corner < 2 ? 1 : -1);
                Corner(right * (.5f - round / shape) + cos * round / shape, up * (.5f - round) + sin * round);
            }
        var (all, order) = (places.Count / 3 - 1, new List<int>());
        for (var i = 0; i < all; i++) order.AddRange(new[] { 0, (i + 1) % all + 1, i + 1 });

        var made = Shape("Hologram", default, layer, places.ToArray(), normals.ToArray(), picture.ToArray(), order.ToArray(), parent: on);
        object? material = null;
        foreach (var part in _ui.PartsIn(Resource("[radio]"), OldGame.Type("UnityEngine.SkinnedMeshRenderer")))
            foreach (var one in OldGame.Items(OldGame.Get(part, "sharedMaterials")))
                if (_ui.Alive(one) && OldGame.Get(one, "name") is "WatchUI_Holographic_Background_Mat") material = one;
        Paint(made, Material(material ?? throw new MissingMemberException("the game has no hologram")), shadows: false);
        // Behind everything on the menu.
        OldGame.Set(_ui.Part(made, OldGame.Type("UnityEngine.MeshRenderer"))!, "sortingOrder", -1);
        return made;
    }

    public static void Size(object node, float x, float y, float z = 1) => OldGame.Set(node, "localScale", Vector(new(x, y, z)));

    // ── Making things ──

    private object Resource(string name) =>
        OldGame.Static("UnityEngine.Resources", "Load", name) is { } found && _ui.Alive(found)
            ? OldGame.Call(OldGame.As(found, "UnityEngine.GameObject"), "get_transform")! : throw new MissingMemberException($"the game has no {name}");

    /// <param name="at">In the old room; what hangs on something else starts there.</param>
    private object Node(object? parent, string name, Vector3 at, int layer)
    {
        var made = Activator.CreateInstance(OldGame.Type("UnityEngine.GameObject"), name)!;
        OldGame.Set(made, "layer", layer);
        var node = OldGame.Call(made, "get_transform")!;
        if (parent is null) return node;
        OldGame.Call(node, "SetParent", parent, false);
        OldGame.Set(node, "localPosition", Vector(ReferenceEquals(parent, _root) ? at - Eyes : at));
        return node;
    }

    private object Shape(string name, Vector3 at, int layer, float[] places, float[] normals, float[] onPicture, int[] triangles, bool tangents = false, object? parent = null)
    {
        var mesh = Keep(Activator.CreateInstance(OldGame.Type("UnityEngine.Mesh"))!);
        Fill(mesh, "set_vertices", places, 3);
        Fill(mesh, "set_normals", normals, 3);
        Fill(mesh, "set_uv", onPicture, 2);
        Fill(mesh, "set_triangles", triangles, 1);
        OldGame.Call(mesh, "RecalculateBounds");
        if (tangents) OldGame.Call(mesh, "RecalculateTangents");
        var node = Node(parent ?? _root, name, at, layer);
        OldGame.Set(OldGame.Add(OldGame.Call(node, "get_gameObject")!, "UnityEngine.MeshFilter"), "sharedMesh", mesh);
        return node;
    }

    private static void Paint(object node, object material, bool shadows)
    {
        var renderer = OldGame.Add(OldGame.Call(node, "get_gameObject")!, "UnityEngine.MeshRenderer");
        OldGame.Set(renderer, "sharedMaterial", material);
        OldGame.Set(renderer, "shadowCastingMode", shadows ? 1 : 0);
    }

    /// <summary>Hands numbers over in one of the game's arrays.</summary>
    private static void Fill(object mesh, string setter, Array numbers, int each)
    {
        var method = mesh.GetType().GetMethod(setter) ?? throw new MissingMethodException("Mesh." + setter);
        var array = Activator.CreateInstance(method.GetParameters()[0].ParameterType, (long)(numbers.Length / each))!;
        // An array begins with its type, a lock, its bounds and its length.
        var first = Game.Pointer(array) + 4 * IntPtr.Size;
        if (numbers is float[] floats) Marshal.Copy(floats, 0, first, floats.Length);
        else Marshal.Copy((int[])numbers, 0, first, numbers.Length);
        method.Invoke(mesh, new[] { array });
    }

    private object Material(object like) => Keep(Activator.CreateInstance(OldGame.Type("UnityEngine.Material"), like)!);

    private object Keep(object made)
    {
        _made.Add(made);
        return made;
    }

    private static object Vector(Vector3 v) => Activator.CreateInstance(OldGame.Type("UnityEngine.Vector3"), v.X, v.Y, v.Z)!;
    private static object Two(float x, float y) => Activator.CreateInstance(OldGame.Type("UnityEngine.Vector2"), x, y)!;
    private static object Color(float r, float g, float b) => Activator.CreateInstance(OldGame.Type("UnityEngine.Color"), r, g, b, 1f)!;

    private static Vector3 Read(object vector)
    {
        float Of(string name) => (float)vector.GetType().GetField(name)!.GetValue(vector)!;
        return new(Of("x"), Of("y"), Of("z"));
    }
}
