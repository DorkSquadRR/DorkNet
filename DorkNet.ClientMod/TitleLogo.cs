// DorkNet's logo in place of Rec Room's on the title pages: choosing an
// account, loading, connection errors, updates. All of them (21, counting the
// upright ones) show one sprite, in a square image, so we look for it by name
// in each title page the game opens.
// (2023-03-21, UI bundles: RecRoomLogo_Sprite, "Title..." page prefabs)
//
// dorknet-logo.png is the website's dorknet.svg, cropped to a square.
using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace DorkNet.ClientMod;

internal static class TitleLogo
{
    private const string Theirs = "RecRoomLogo_Sprite", Ours = "dorknet-logo.png";
    private const string TitlePart = "Page - Place Windowed Page Here"; // what every title page has

    private static Pictures? _ui;
    private static bool _off;

    /// <summary>Harmony postfix on RRUI.PageWrapper.Initialize(contents,
    /// parent, route).</summary>
    public static void TitleOpened_Postfix(object __0)
    {
        if (_off || __0 is null) return;
        try
        {
            var ui = _ui ??= new Pictures(Mod.ResolveType);
            if (ui.Missing.Count > 0)
            {
                _off = true;
                Mod.Log.Warning($"[logo] off: this game version lacks {string.Join(", ", ui.Missing)}");
                return;
            }
            var page = ui.GameObjectTransform.Invoke(__0, null)!;
            if (!ui.Children(page).Any(c => ui.Name(c) == TitlePart)) return;
            if (ui.Replace(page, Theirs)) Mod.Log.Msg($"[logo] DorkNet's logo is on {ui.Name(page)}");
        }
        catch (Exception ex)
        {
            _off = true;
            var cause = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
            Mod.Log.Warning($"[logo] off after an error: {cause.GetType().Name}: {cause.Message}");
        }
    }

    /// <summary>The logo's file.</summary>
    internal static byte[] Png() => File(Ours);

    /// <summary>One of the pictures built into the mod.</summary>
    internal static byte[] File(string name)
    {
        using var file = typeof(TitleLogo).Assembly.GetManifestResourceStream(name) ?? throw new FileNotFoundException(name);
        using var png = new MemoryStream();
        file.CopyTo(png);
        return png.ToArray();
    }

    private sealed class Pictures : WatchUi
    {
        private readonly Type _image;
        private readonly MethodInfo _sprite, _setSprite, _spriteName, _width;
        private object? _logo;

        public Pictures(Func<string, Type?> resolve) : base(resolve)
        {
            _image = T("UnityEngine.UI.Image");
            _sprite = M(_image, "get_sprite");
            _setSprite = M(_image, "set_sprite", "Sprite");
            _spriteName = M(T("UnityEngine.Object"), "get_name");
            _width = M(T("UnityEngine.Texture"), "get_width");
        }

        /// <summary>Puts the logo in the images that show this sprite.</summary>
        public bool Replace(object page, string sprite)
        {
            var found = false;
            foreach (var image in PartsBelow(page, _image))
            {
                if (_sprite.Invoke(image, null) is not { } shown || IsNull(shown) || _spriteName.Invoke(shown, null) as string != sprite) continue;
                _setSprite.Invoke(image, new[] { _logo ??= Load() });
                found = true;
            }
            return found;
        }

        private object Load()
        {
            const int rgba32 = 4;
            var texture = NewTexture.Invoke(new[] { 2, 2, Enum.ToObject(TextureFormat, rgba32), true });
            LoadImage.Invoke(null, new[] { texture, Game.Bytes(Png()) });
            return NewSprite(texture, (int)_width.Invoke(texture, null)!);
        }
    }
}
