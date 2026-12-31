// Pictures for the challenges that have no name to download them by: the
// game's sprites and textures, and things to wear or use, which it draws in 3D.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

internal sealed class OldChallengesDrawings
{
    private const int Size = 256, FitInside = 3;

    private sealed class Drawing
    {
        public object Node = null!, Raw = null!;
        public object? Imposter;
        public string Name = "";
        public bool Shown;
    }

    private readonly OldWatchUi _ui;
    private readonly Dictionary<string, object> _what = new();
    private readonly Dictionary<IntPtr, Drawing> _drawn = new();
    private object? _light;
    private float _drewAt;
    private bool _broken;

    public OldChallengesDrawings(OldWatchUi ui) => _ui = ui;

    /// <summary>The name to draw a sprite, texture or gift drop by; null when there is none.</summary>
    public string? Name(string name, object? what)
    {
        if (_broken || what is null) return null;
        _what[name] = what;
        return OldChallengesMenu.Drawn + name;
    }

    public void Paint(object place, string picture)
    {
        if (_broken || !_what.TryGetValue(picture[OldChallengesMenu.Drawn.Length..], out var what)) return;
        try
        {
            var key = Game.Pointer(place);
            if (_drawn.TryGetValue(key, out var drawing) && _ui.Alive(drawing.Node) && drawing.Name == picture)
            {
                if (!drawing.Shown && drawing.Imposter is not null && OldGame.Get(drawing.Raw, "texture") is { } texture && _ui.Alive(texture)) OldGame.Set(drawing.Raw, "enabled", drawing.Shown = true);
                return;
            }
            var thing = what.GetType().Name == "EFFIEFEFHHB";
            // One thing begins at a time, so nothing stutters. On a page that
            // isn't on show yet it would never begin.
            if (thing && (_drewAt == Plex.Now(_ui) || _ui.ActiveInScene.Invoke(_ui.Go(place), null) is not true)) return;
            if (drawing is not null && _ui.Alive(drawing.Node)) _ui.Remove(drawing.Node);
            _drawn[key] = drawing = thing ? Thing(place, what) : Flat(place, what);
            drawing.Name = picture;
        }
        catch (Exception ex)
        {
            _broken = true;
            OldGame.Or<object?>("challenges: pictures", null, () => throw ex);
            Clear();
        }
    }

    /// <summary>The next page may show others in the same places.</summary>
    public void Clear()
    {
        foreach (var drawing in _drawn.Values) if (_ui.Alive(drawing.Node)) _ui.Remove(drawing.Node);
        _drawn.Clear();
    }

    private Drawing Flat(object place, object what)
    {
        if (!_ui.Alive(what)) throw new InvalidOperationException("the picture is gone");
        var node = Node(place);
        var sprite = what.GetType().Name == "Sprite";
        var image = OldGame.Add(_ui.Go(node), sprite ? "UnityEngine.UI.Image" : "UnityEngine.UI.RawImage");
        OldGame.Set(image, "raycastTarget", false); // presses go to the button below
        if (sprite)
        {
            OldGame.Set(image, "sprite", what);
            OldGame.Set(image, "preserveAspect", true);
        }
        else
        {
            OldGame.Set(image, "texture", what);
            var fit = OldGame.Add(_ui.Go(node), "UnityEngine.UI.AspectRatioFitter");
            OldGame.Set(fit, "aspectRatio", Convert.ToSingle(OldGame.Get(what, "width")) / Math.Max(1, Convert.ToSingle(OldGame.Get(what, "height"))));
            OldGame.Set(fit, "aspectMode", FitInside);
        }
        _ui.Show(node, true);
        return new() { Node = node, Raw = image, Shown = true };
    }

    private Drawing Thing(object place, object drop)
    {
        _drewAt = Plex.Now(_ui);
        // The game's part looks for its picture when it wakes up.
        var node = Node(place);
        var raw = OldGame.Add(_ui.Go(node), "UnityEngine.UI.RawImage");
        OldGame.Set(raw, "raycastTarget", false);
        OldGame.Set(raw, "enabled", false);
        var imposter = OldGame.Add(_ui.Go(node), "ImposterRawImage");
        OldGame.Set(imposter, "rawImage", raw);
        OldGame.Set(imposter, "size", Size);
        if (Light() is { } light) OldGame.Set(imposter, "imposterRenderConfig", light);
        _ui.Show(node, true);
        OldGame.Call(imposter, "Set", OldGame.As(OldGame.Static("OBEPOPBILKB", "EAKICDKABHM", drop)!, "AOJLHHPJHEL"));
        return new() { Node = node, Raw = raw, Imposter = imposter };
    }

    private object Node(object place)
    {
        var node = _ui.NewNode(place, "Drawn");
        _ui.Show(node, false);
        _ui.Fill(node);
        return node;
    }

    /// <summary>How the game lights such pictures, from one of its own pages.</summary>
    private object? Light()
    {
        if (_ui.Alive(_light)) return _light;
        return _light = OldGame.Or<object?>("challenges: light for pictures", null, () =>
        {
            foreach (var one in OldGame.Items(OldGame.Static("UnityEngine.Resources", "FindObjectsOfTypeAll", Game.TypeOf(OldGame.Type("ImposterRawImage")))))
                if (OldGame.Get(OldGame.As(one, "ImposterRawImage"), "imposterRenderConfig") is { } light && _ui.Alive(light)) return light;
            return null;
        });
    }
}
