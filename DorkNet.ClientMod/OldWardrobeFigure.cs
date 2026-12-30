// The player as a figure on the wardrobe's pages.
//
// Two parts of the game's own page do all of it. One keeps a copy of the
// player far away in the world and dresses it like them; the other films that
// into a picture. Both clean up after themselves when their nodes go, so the
// figure is gone with the page whatever happens to it.
using System;
using System.Linq;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace DorkNet.ClientMod;

internal sealed class OldWardrobeFigure
{
    private const string Loading = "Loading...", Out = "Your avatar can't be shown here.", ConfigType = "RecRoom.Core.Imposters.ImposterRenderConfig";
    private const int PictureSize = 1024, KeepLoaded = 61; // hidden, and not cleared away between rooms
    private const float Patience = 12, LookSeconds = 1;

    private readonly OldWatchUi _ui;
    private IntPtr _place;
    private object? _puppetNode, _pictureNode, _puppet, _film, _picture;
    private bool _filmed, _shown, _out, _near;
    private float _since, _lookAt;

    // The game's own settings for this page. They come with a bundle that is
    // only loaded for the new page, so they are made here from its numbers.
    private static object? _whole, _head;

    public OldWardrobeFigure(OldWatchUi ui) => _ui = ui;

    /// <summary>Puts the figure in this place, and keeps it going.</summary>
    /// <returns>What to say there instead, or null when it's shown.</returns>
    public string? Show(object place, object avatar)
    {
        if (_out) return Out;
        try
        {
            var now = Plex.Now(_ui);
            if (_place != Game.Pointer(place) || !_ui.Alive(_puppetNode) || !_ui.Alive(_pictureNode))
            {
                Drop();
                Make(place, avatar);
                (_place, _since) = (Game.Pointer(place), now);
                return Loading;
            }
            if (now >= _lookAt)
            {
                _lookAt = now + LookSeconds;
                // Its own start may have come after ours, and a loaded look is a new avatar.
                if (OldGame.Get(_puppet!, "Avatar") is not { } on || Game.Pointer(on) != Game.Pointer(avatar)) OldGame.Call(_puppet!, "SetAvatarReference", avatar);
            }
            if (_shown) return null;
            if (!_filmed && OldGame.Get(_puppet!, "Puppet") is { } puppet && _ui.Alive(puppet))
            {
                OldGame.Set(_film!, "Puppet", puppet);
                _filmed = true;
            }
            else if (_filmed && OldGame.Get(_film!, "RenderTexture") is { } texture && _ui.Alive(texture))
            {
                OldGame.Set(_picture!, "texture", texture);
                OldGame.Set(_picture!, "enabled", true);
                _shown = true;
                Mod.Log.Msg($"[menus] wardrobe: the figure is there after {now - _since:0.0} s");
                return null;
            }
            if (now - _since < Patience) return Loading;
            throw new TimeoutException(_filmed ? "no picture came" : "no puppet came");
        }
        catch (Exception ex)
        {
            while (ex is System.Reflection.TargetInvocationException { InnerException: { } inner }) ex = inner;
            Mod.Log.Warning($"[menus] wardrobe: no figure: {ex.GetType().Name}: {ex.Message}");
            Drop();
            _out = true;
            return Out;
        }
    }

    public void Turn(float degrees)
    {
        if (_shown && _ui.Alive(_film)) OldGame.Call(_film!, "AddCameraDeltaRotationDegrees", degrees, 0f);
    }

    /// <summary>Only the head, for hats and faces.</summary>
    public bool Near
    {
        get => _near;
        set
        {
            _near = value;
            if (_ui.Alive(_film)) OldGame.Set(_film!, "OverrideRenderConfig", value ? Head() : null);
        }
    }

    /// <summary>For the menu's Close; the next page may try again.</summary>
    public void Close()
    {
        Drop();
        (_out, _near) = (false, false);
    }

    private void Drop()
    {
        foreach (var node in new[] { _pictureNode, _puppetNode })
            if (_ui.Alive(node)) _ui.Remove(node!);
        (_place, _puppetNode, _pictureNode, _puppet, _film, _picture, _filmed, _shown, _lookAt) = (IntPtr.Zero, null, null, null, null, null, false, false, 0);
    }

    private void Make(object place, object avatar)
    {
        _puppetNode = _ui.NewNode(place, "Puppet");
        _puppet = OldGame.Add(_ui.Go(_puppetNode), "RRUI.Data.AnimatedPlayerPuppetAvatarModel");
        OldGame.Call(_puppet, "SetAvatarReference", avatar);

        // The film looks at its settings when it starts.
        _pictureNode = _ui.NewNode(place, "Figure");
        _ui.Show(_pictureNode, false);
        _ui.Fill(_pictureNode);
        _picture = OldGame.Add(_ui.Go(_pictureNode), "UnityEngine.UI.RawImage");
        OldGame.Set(_picture, "raycastTarget", false);
        OldGame.Set(_picture, "enabled", false);
        // The film is square, the place isn't: what's too much is cut off.
        var (width, height) = _ui.SizeOf(place);
        if (width > 0 && height > 0)
        {
            var (x, y) = (Math.Min(1, width / height), Math.Min(1, height / width));
            OldGame.Set(_picture, "uvRect", New("UnityEngine.Rect", (1 - x) / 2, (1 - y) / 2, x, y));
        }
        _film = OldGame.Add(_ui.Go(_pictureNode), "RRUI.Data.AnimatedPlayerPuppetRenderTextureModel");
        OldGame.Set(_film, "size", PictureSize);
        OldGame.Set(_film, "customSize", 0);
        OldGame.Set(_film, "dynamicOffsetSmoothTime", 0.2f);
        OldGame.Set(_film, "applyInputYawToPuppet", true);
        OldGame.Set(_film, "defaultImposterRenderConfig", Whole());
        _ui.Show(_pictureNode, true);
        OldGame.Call(_film, "AddApplyInputRotation", _film); // or turning does nothing
        if (_near) OldGame.Set(_film, "OverrideRenderConfig", Head());
    }

    private object Whole() => _ui.Alive(_whole) ? _whole! : _whole = Config(1.25f, 60);
    private object Head() => _ui.Alive(_head) ? _head! : _head = Config(1.5f, 40.27f);

    /// <summary>Camera and light, as on the game's page.</summary>
    private object Config(float height, float angle)
    {
        var type = OldGame.Type(ConfigType);
        var config = OldGame.As(OldGame.Static("UnityEngine.ScriptableObject", "CreateInstance", Game.TypeOf(type))!, ConfigType);
        OldGame.Set(config, "hideFlags", KeepLoaded);
        OldGame.Set(config, "cameraOffsetPosition", Vector(0, height, 0));
        OldGame.Set(config, "cameraOffsetDirection", Vector(0, 0.05f, -1.7f));
        OldGame.Set(config, "cameraOffsetMinDistance", 0.1f);
        OldGame.Set(config, "cameraPerspectiveAngle", angle);
        OldGame.Set(config, "normalizedCameraTargetOffset", Vector(0, 0, 0));
        OldGame.Set(config, "environmentSkyColor", Color(1, 0.78f, 0.655f));
        OldGame.Set(config, "environmentEquatorColor", Color(0.078f, 0.078f, 0.078f));
        OldGame.Set(config, "environmentGroundColor", Color(0.871f, 0.434f, 0.327f));
        const int spot = 0, point = 2, soft = 2, none = 0;
        var lights = new[]
        {
            Light("Key Light", (24.07f, 42.91f, 21.9f), 5, spot, 8.31f, 24.5f, Color(1, 0.953f, 0.827f), 2.4f, 1, soft, 0.9f),
            Light("Fill Light", (-147.17f, 141.9f, 0), 10, point, 16.29f, 90, Color(0.98f, 0.721f, 0.591f), 1.3f, 0.1f, none, 0),
            Light("Kick Light", (23.08f, 145.6f, 0), 10, point, 18.21f, 90, Color(1, 1, 1), 3.14f, 1, none, 0),
            Light("Rim Light", (166.42f, 33.7f, 0), 10, point, 15.55f, 90, Color(0.98f, 0.913f, 0.73f), 2.8f, 0.3f, none, 0),
        };
        var of = OldGame.Type(ConfigType + "+LightConfig");
        var array = Array.CreateInstance(of, lights.Length);
        for (var i = 0; i < lights.Length; i++) array.SetValue(lights[i], i);
        OldGame.Set(config, "lights", Activator.CreateInstance(typeof(Il2CppReferenceArray<>).MakeGenericType(of), new object[] { array }));
        return config;
    }

    private static object Light(string name, (float X, float Y, float Z) from, float distance, int kind, float range, float spotAngle, object color, float intensity, float shine, int shadows, float shadowStrength)
    {
        var light = Activator.CreateInstance(OldGame.Type(ConfigType + "+LightConfig"))!;
        OldGame.Set(light, "name", name);
        OldGame.Set(light, "offsetOrientationEulerAngles", Vector(from.X, from.Y, from.Z));
        OldGame.Set(light, "offsetDistance", distance);
        OldGame.Set(light, "lightType", kind);
        OldGame.Set(light, "range", range);
        OldGame.Set(light, "spotAngle", spotAngle);
        OldGame.Set(light, "color", color);
        OldGame.Set(light, "intensity", intensity);
        OldGame.Set(light, "indirectMultiplier", 0f);
        OldGame.Set(light, "specularContribution", shine);
        OldGame.Set(light, "shadowType", shadows);
        OldGame.Set(light, "shadowStrength", shadowStrength);
        OldGame.Set(light, "shadowNearPlane", 0.1f);
        return light;
    }

    private static object Vector(float x, float y, float z) => New("UnityEngine.Vector3", x, y, z);
    private static object Color(float r, float g, float b) => New("UnityEngine.Color", r, g, b, 1f);
    private static object New(string type, params float[] with) => Activator.CreateInstance(OldGame.Type(type), with.Cast<object>().ToArray())!;
}
