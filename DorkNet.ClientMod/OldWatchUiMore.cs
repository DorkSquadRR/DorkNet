// What only the menus of the PC mod need from the old watch. The Quest build
// has none of them and leaves this file out.
using System;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldWatchUi
{
    /// <summary>Shows the middle of a picture, as much as fits a frame of this
    /// shape (width by height) without stretching it. 0 shows all of it.</summary>
    public void FillPicture(object node, object texture, float shape)
    {
        var (width, height) = (Convert.ToSingle(OldGame.Get(texture, "width")), Convert.ToSingle(OldGame.Get(texture, "height")));
        var (wide, tall) = shape > 0 && width > 0 && height > 0 ? (Math.Min(1, shape * height / width), Math.Min(1, width / height / shape)) : (1f, 1f);
        _cut.Invoke(PartBelow(node, _pictureType), new[] { _newRect.Invoke(new object[] { (1 - wide) / 2, (1 - tall) / 2, wide, tall }) });
    }

    /// <summary>The color of a symbol, and whether it keeps its shape or
    /// fills its place.</summary>
    public void IconLook(object node, int color, bool keepShape)
    {
        var image = PartBelow(node, _imageType);
        _setGraphicColor.Invoke(image, new[] { ColorOf(color) });
        OldGame.Set(image, "preserveAspect", keepShape);
        OldGame.Set(image, "type", 0); // whole, not in tiles
    }

    /// <summary>Whether a text can be told by &lt;marks> how to look. Never
    /// for what a player wrote: "&lt;size=99>" in it would be an order.</summary>
    public void Marks(object node, bool read)
    {
        var text = PartBelow(node, _textType);
        OldGame.Set(text, "richText", read);
        // A mark for a symbol means one of the watch's own sheet, which a
        // text without a sheet uses. That one has no emojis.
        OldGame.Set(text, "spriteAsset", read ? null : Emojis());
    }

    private static object? _emojis;

    /// <summary>The game's sheet of emojis. A text without it leaves them out.</summary>
    private static object? Emojis()
    {
        const string type = "TMPro.TMP_SpriteAsset";
        if (_emojis is not null && OldGame.Static("UnityEngine.Object", "op_Implicit", _emojis) is true) return _emojis;
        return _emojis = OldGame.Or<object?>("the emojis", null, () =>
            OldGame.Items(OldGame.Static("UnityEngine.Resources", "FindObjectsOfTypeAll", Game.TypeOf(OldGame.Type(type))))
                .Select(one => OldGame.As(one, type)).FirstOrDefault(one => OldGame.Get(one, "name") as string == "emoji"));
    }

    /// <summary>Makes something flat a button.</summary>
    public void Press(object node, Action done)
    {
        OldGame.Set(PartBelow(node, _imageType), "raycastTarget", true);
        var button = OldGame.Add(Go(node), "UnityEngine.UI.Button");
        OldGame.Set(button, "transition", 0);
        _addClick.Invoke(OldGame.Get(button, "onClick"), new[] { _toAction.Invoke(null, new object[] { done }) });
    }

    /// <summary>Clicks on a node's texts and pictures go to what is behind them.</summary>
    public void LetThrough(object node)
    {
        foreach (var part in PartsBelow(node, _textType).Concat(PartsBelow(node, _imageType)).ToList()) OldGame.Set(part, "raycastTarget", false);
    }
}
