// What SteamVR shows while the game loads and can't draw for itself: a logo
// and a bar that fills up. DorkNet's logo and the colours of its light theme,
// in place of Rec Room's, and the player's own SteamVR backdrop around them,
// where Rec Room has black.
//
// The game hands SteamVR two textures of its SteamVRDeviceManager for it, each
// time it's needed, so it's enough to change those once. A third one replaces
// the backdrop; that call we leave out, and nothing else in the game makes it.
// (2023-03-21, ISIL: SteamVRDeviceManager.IEOLBDKMIGJ, DDJGPJIKGOC and Update;
// the bundle's [SteamVRManager]: RecRoom_Logo_SteamSplash_Tex, VRFillBarFrames)
using System;
using System.Reflection;

namespace DorkNet.ClientMod;

internal static unsafe class SteamVrLoading
{
    // The light DorkNet theme's LoadingBarGradient, see DarkMode.
    private const uint BarFrom = 0x087aa8, BarTo = 0x22b4e0, BarEmpty = 0xffffff;
    // The bar's frames lie below each other. The game shows one of them, each
    // this part of the height, so some is left over at the bottom.
    internal const int Side = 1024, Frames = 8;
    internal const float FrameHeight = 0.1171875f * Side;
    private const float LogoShare = 0.62f; // of the picture's width, or it would reach the bar

    private static bool _on, _off;

    /// <summary>Harmony postfix on VRDeviceManager.Awake(), which SteamVR's
    /// shares with those of other headsets.</summary>
    public static void HeadsetsReady_Postfix(object __instance)
    {
        if (_off || __instance is null) return;
        try
        {
            var b = new Bindings(Mod.ResolveType);
            if (b.Missing.Count > 0) throw new MissingMemberException("this game version lacks " + string.Join(", ", b.Missing));
            if (!b.Change(__instance)) return;
            _on = true;
            Mod.Log.Msg("[logo] DorkNet's logo and colours are on SteamVR's loading screen");
        }
        catch (Exception ex)
        {
            _off = true;
            var cause = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
            Mod.Log.Warning($"[logo] SteamVR's loading screen stays as it was: {cause.GetType().Name}: {cause.Message}");
        }
    }

    /// <summary>Harmony prefix on SteamVR_Skybox.SetOverride(), which would
    /// replace the backdrop. The game calls it only while SteamVR is there, so
    /// it's also the time to say what this game is.</summary>
    public static bool Backdrop_Prefix()
    {
        SteamVrDetails.Tell();
        return !_on;
    }

    /// <summary>The bar's frames as RGBA, from the bottom row up: the first,
    /// at the top, is nearly empty and the last one full.</summary>
    internal static byte[] Bar()
    {
        const float edge = 8, inner = 8, round = 20;
        var pixels = new byte[Side * Side * 4];
        for (var y = 0; y < Frames * (int)FrameHeight; y++)
        {
            var frame = y / (int)FrameHeight;
            var (top, bottom) = (frame * FrameHeight + 4, (frame + 1) * FrameHeight - 4);
            var full = Math.Max(edge + inner + 2 * (round - inner), edge + inner + (Side - 2 * (edge + inner)) * frame / (Frames - 1));
            for (var x = 0; x < Side; x++)
            {
                var outside = Inside(x, y, edge, top, Side - edge, bottom, round);
                if (outside == 0) continue;
                var filled = Inside(x, y, edge + inner, top + inner, full, bottom - inner, round - inner);
                var at = ((Side - 1 - y) * Side + x) * 4;
                for (var c = 0; c < 3; c++)
                {
                    var (from, to, empty) = (Part(BarFrom, c), Part(BarTo, c), Part(BarEmpty, c));
                    pixels[at + c] = (byte)(empty + (from + (to - from) * x / Side - empty) * filled + 0.5f);
                }
                pixels[at + 3] = (byte)(outside * 255 + 0.5f);
            }
        }
        return pixels;
    }

    private static float Part(uint colour, int c) => colour >> (16 - 8 * c) & 0xff;

    /// <summary>How much of a pixel a rectangle with round corners covers.</summary>
    private static float Inside(int x, int y, float left, float top, float right, float bottom, float round)
    {
        var (px, py) = (x + 0.5f, y + 0.5f);
        var (dx, dy) = (Math.Max(Math.Max(left + round - px, px - right + round), 0), Math.Max(Math.Max(top + round - py, py - bottom + round), 0));
        return Math.Clamp(round - MathF.Sqrt(dx * dx + dy * dy) + 0.5f, 0, 1);
    }

    internal sealed class Bindings : WatchUi
    {
        private static object? _screen, _bar;
        private readonly Type _manager, _texture;
        private readonly MethodInfo _setLogo, _setBar, _loadPixels, _apply, _getPixels, _setPixels, _width;

        public Bindings(Func<string, Type?> resolve) : base(resolve)
        {
            _manager = T("RecRoom.Platforms.Steam.SteamVRDeviceManager");
            _setLogo = M(_manager, "set_ScreenTexture", "Texture");
            _setBar = M(_manager, "set_ProgressBarTextureFrames", "Texture");
            _texture = T("UnityEngine.Texture");
            _width = M(_texture, "get_width");
            var texture = T("UnityEngine.Texture2D");
            _loadPixels = M(texture, "LoadRawTextureData", "IntPtr", "Int32");
            _apply = M(texture, "Apply", "Boolean", "Boolean");
            _getPixels = M(texture, "GetPixels32");
            _setPixels = M(texture, "SetPixels32", "Int32", "Int32", "Int32", "Int32", "Il2CppStructArray`1");
        }

        /// <summary>False for another headset's manager.</summary>
        public bool Change(object anyManager)
        {
            if (GetComponent.Invoke(ComponentGameObject.Invoke(anyManager, null), new[] { Il2CppTypeOf(_manager) }) is not { } found || IsNull(found)) return false;
            var manager = As(found, _manager);

            // Once for each sign-in: the second time with the same pictures.
            if (_screen is null || IsNull(_screen)) _screen = Screen();
            if (_bar is null || IsNull(_bar)) _bar = Made(Side, Bar());
            _setLogo.Invoke(manager, new[] { As(_screen, _texture) });
            _setBar.Invoke(manager, new[] { As(_bar, _texture) });
            return true;
        }

        /// <summary>The logo with room around it.</summary>
        private object Screen()
        {
            var logo = NewTexture.Invoke(new[] { 2, 2, Enum.ToObject(TextureFormat, Rgba32), false });
            LoadImage.Invoke(null, new[] { logo, Game.Bytes(TitleLogo.Png()) });
            var width = (int)_width.Invoke(logo, null)!;
            var size = (int)(width / LogoShare);
            var screen = Made(size, new byte[size * size * 4]);
            _setPixels.Invoke(screen, new[] { (size - width) / 2, (size - width) / 2, width, width, _getPixels.Invoke(logo, null) });
            _apply.Invoke(screen, new object[] { false, false });
            Destroy.Invoke(null, new[] { logo });
            return screen;
        }

        private const int Rgba32 = 4;

        private object Made(int size, byte[] pixels)
        {
            var texture = NewTexture.Invoke(new[] { size, size, Enum.ToObject(TextureFormat, Rgba32), false });
            fixed (byte* p = pixels) _loadPixels.Invoke(texture, new object[] { (IntPtr)p, pixels.Length });
            _apply.Invoke(texture, new object[] { false, false });
            Keep(texture);
            return texture;
        }
    }
}
