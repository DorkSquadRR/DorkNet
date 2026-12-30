// Pictures on the wardrobe's tiles that the game has no files for: clothes,
// which it draws in 3D, and the small drawings of faces and patterns.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed class OldWardrobeDrawings
{
    private const int PictureSize = 256;

    private sealed class Drawing
    {
        public object Node = null!, Raw = null!, Imposter = null!;
        public string Of = "";
        public bool Shown;
    }

    private readonly OldWatchUi _ui;
    private readonly Dictionary<IntPtr, Drawing> _drawings = new();
    private readonly Dictionary<IntPtr, (object Node, object Image, IntPtr Sprite)> _sprites = new();
    private float _drewAt;
    private object? _light;

    public OldWardrobeDrawings(OldWatchUi ui) => _ui = ui;

    /// <summary>False once drawing went wrong; the names have to do then.</summary>
    public bool Works { get; private set; } = true;

    /// <param name="item">The game's AvatarItem, asked for when its turn comes.</param>
    public void Item(object place, string id, Func<object?> item) => Try("pictures of clothes", () =>
    {
        var key = Game.Pointer(place);
        if (!_drawings.TryGetValue(key, out var drawing) || !_ui.Alive(drawing.Node)) _drawings[key] = drawing = NewDrawing(place);
        if (drawing.Of == id)
        {
            if (!drawing.Shown && OldGame.Get(drawing.Raw, "texture") is { } texture && _ui.Alive(texture)) Show(drawing, true);
            return;
        }
        if (drawing.Shown) Show(drawing, false);
        // One begins at a time, so nothing stutters. On a page that isn't on
        // show yet it would never begin.
        var now = Plex.Now(_ui);
        if (_drewAt == now || _ui.ActiveInScene.Invoke(_ui.Go(drawing.Node), null) is not true || item() is not { } avatarItem) return;
        _drewAt = now;
        drawing.Of = id;
        var wanted = Activator.CreateInstance(OldGame.Type("EFFLNJPJBID"), avatarItem)!;
        OldGame.Call(drawing.Imposter, "Set", OldGame.As(wanted, "AOJLHHPJHEL"));
    });

    public void Sprite(object place, object sprite) => Try("pictures of shapes", () =>
    {
        var key = Game.Pointer(place);
        if (!_sprites.TryGetValue(key, out var shown) || !_ui.Alive(shown.Node))
        {
            var node = _ui.NewNode(place, "Shape");
            _ui.Fill(node);
            var image = OldGame.Add(_ui.Go(node), "UnityEngine.UI.Image");
            OldGame.Set(image, "raycastTarget", false);
            OldGame.Set(image, "preserveAspect", true);
            shown = (node, image, IntPtr.Zero);
        }
        if (shown.Sprite == Game.Pointer(sprite)) return;
        OldGame.Set(shown.Image, "sprite", sprite);
        _sprites[key] = shown with { Sprite = Game.Pointer(sprite) };
    });

    public void Close()
    {
        foreach (var node in _drawings.Values.Select(d => d.Node).Concat(_sprites.Values.Select(s => s.Node)))
            OldGame.Or("wardrobe: letting go of pictures", 0, () => { if (_ui.Alive(node)) _ui.Remove(node); return 0; });
        _drawings.Clear();
        _sprites.Clear();
        Works = true;
    }

    private void Try(string what, Action draw)
    {
        if (!Works) return;
        try { draw(); }
        catch (Exception ex)
        {
            Works = false;
            OldGame.Or<object?>("wardrobe: " + what, null, () => throw ex);
            foreach (var node in _drawings.Values.Select(d => d.Node).Concat(_sprites.Values.Select(s => s.Node)))
                if (_ui.Alive(node)) _ui.Show(node, false);
        }
    }

    private static void Show(Drawing drawing, bool on) => OldGame.Set(drawing.Raw, "enabled", drawing.Shown = on);

    private Drawing NewDrawing(object place)
    {
        // The game's part looks for its picture when it wakes up.
        var node = _ui.NewNode(place, "Item");
        _ui.Show(node, false);
        _ui.Fill(node);
        var raw = OldGame.Add(_ui.Go(node), "UnityEngine.UI.RawImage");
        OldGame.Set(raw, "raycastTarget", false); // presses go to the button below
        OldGame.Set(raw, "enabled", false);
        var imposter = OldGame.Add(_ui.Go(node), "ImposterRawImage");
        OldGame.Set(imposter, "rawImage", raw);
        OldGame.Set(imposter, "size", PictureSize);
        if (Light() is { } light) OldGame.Set(imposter, "imposterRenderConfig", light);
        _ui.Show(node, true);
        return new() { Node = node, Raw = raw, Imposter = imposter };
    }

    /// <summary>How the game lights such pictures, from one of its own pages.</summary>
    private object? Light()
    {
        if (_ui.Alive(_light)) return _light;
        return _light = OldGame.Or<object?>("wardrobe: light for pictures", null, () =>
        {
            foreach (var one in OldGame.Items(OldGame.Static("UnityEngine.Resources", "FindObjectsOfTypeAll", Game.TypeOf(OldGame.Type("ImposterRawImage")))))
                if (OldGame.Get(OldGame.As(one, "ImposterRawImage"), "imposterRenderConfig") is { } light && _ui.Alive(light)) return light;
            return null;
        });
    }
}
