// DorkNet's logo in place of Rec Room's on the title pages (choosing an
// account, loading, connection errors, updates), the screen between rooms, the
// desktop menu, the top of the watch's Explore page, and the preview in a
// room's loading screen settings. The title pages (21, counting the upright ones) all show one sprite,
// in a square image, so we look for it by name in each one the game opens. The
// screen between rooms is made once, with two layouts: tips with pictures,
// whose logo has a shadow drawn in, and text only. The game shows and hides
// their logos but never sets another sprite. The last two are parts that the
// game adds to their page a little later, with a StaggeredPrefabSpawner.
// (2023-03-21, UI bundles: RecRoomLogo_Sprite, "Title..." page prefabs,
// (EscapeMenu_standalone), (HomeTopHeader), [EditLoadingScreen] Loading screen;
// (Startup) prefab: [LoadingScreen]; LoadingScreen.recroomLogo;
// StaggeredPrefabSpawner.DKLAADGJPHF makes the part and puts it in instance)
//
// dorknet-logo.png is the website's dorknet.svg, cropped to a square.
using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace DorkNet.ClientMod;

internal static class TitleLogo
{
    private const string Ours = "dorknet-logo.png";
    private static readonly string[] Theirs = { "RecRoomLogo_Sprite", "RecRoomLogo_Sprite_Shadow", "Illustration_RecRoomLogo" };
    private const string TitlePart = "Page - Place Windowed Page Here"; // what every title page has
    private const string DesktopMenu = "(EscapeMenu_standalone)";
    private static readonly string[] Parts = { "(HomeTopHeader)", "[EditLoadingScreen] Loading screen" };

    private static Pictures? _ui;
    private static bool _off;

    /// <summary>Harmony postfix on RRUI.PageWrapper.Initialize(contents,
    /// parent, route).</summary>
    public static void TitleOpened_Postfix(object __0) => Change(__0, ui =>
    {
        var page = ui.GameObjectTransform.Invoke(__0, null)!;
        return ui.Name(page).StartsWith(DesktopMenu, StringComparison.Ordinal) || ui.Children(page).Any(c => ui.Name(c) == TitlePart) ? page : null;
    });

    /// <summary>Harmony postfix on LoadingScreen.Awake(): the screen between
    /// rooms.</summary>
    public static void LoadingScreenReady_Postfix(object __instance) =>
        Change(__instance, ui => ui.ComponentTransform.Invoke(__instance, null));

    /// <summary>Harmony postfix on StaggeredPrefabSpawner.DKLAADGJPHF(): it
    /// has made its part of a page.</summary>
    public static void PartMade_Postfix(object __instance) => Change(__instance, ui =>
        ui.Spawned.Invoke(__instance, null) is { } part && !ui.IsNull(part)
        && Parts.Any(p => ui.Name(part).StartsWith(p, StringComparison.Ordinal)) ? part : null);

    /// <summary>Changes the logos below what <paramref name="find"/>
    /// returns.</summary>
    private static void Change(object? opened, Func<Pictures, object?> find)
    {
        if (_off || opened is null) return;
        try
        {
            var ui = _ui ??= new Pictures(Mod.ResolveType);
            if (ui.Missing.Count > 0)
            {
                _off = true;
                Mod.Log.Warning($"[logo] off: this game version lacks {string.Join(", ", ui.Missing)}");
                return;
            }
            if (find(ui) is { } page && ui.Replace(page, Theirs)) Mod.Log.Msg($"[logo] DorkNet's logo is on {ui.Name(page)}");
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
        public readonly MethodInfo Spawned;
        private object? _logo;

        public Pictures(Func<string, Type?> resolve) : base(resolve)
        {
            _image = T("UnityEngine.UI.Image");
            _sprite = M(_image, "get_sprite");
            _setSprite = M(_image, "set_sprite", "Sprite");
            _spriteName = M(T("UnityEngine.Object"), "get_name");
            _width = M(T("UnityEngine.Texture"), "get_width");
            Spawned = M(T("RRUI.StaggeredPrefabSpawner"), "get_instance");
        }

        /// <summary>Puts the logo in the images that show one of these
        /// sprites.</summary>
        public bool Replace(object page, string[] sprites)
        {
            var found = false;
            foreach (var image in PartsBelow(page, _image))
            {
                if (_sprite.Invoke(image, null) is not { } shown || IsNull(shown) || !sprites.Contains(_spriteName.Invoke(shown, null) as string)) continue;
                if (_logo is null || IsNull(_logo)) _logo = Load();
                _setSprite.Invoke(image, new[] { _logo });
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
