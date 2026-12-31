// The game's own icons for the old watch's menus, taken from the running game.
//
// The game keeps lists of its icon sheets that can be loaded by name; the few
// icons on no list are looked for among what is loaded. Each is copied as a
// white shape, turned and fitted into its button's square.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace DorkNet.ClientMod;

internal static class OldGameIcons
{
    private static readonly string[] Sheets = { "rrui_icon_atlas", "menuicon_sprites(hr)", "menuicon_sprites_2(hr)", "menuicon_sprites_3(hr)", "makerpen_sprites", "shortcut_menu_icons_ui(hr)" };
    private const string Inline = "MenuIcon_TEXT_INLINE_Sprites(HR)", Chevron = "MenuIcon_Sprites_2_Chevron", Third = "MenuIcon_Sprites_3(HR)_";

    /// <summary>What the game calls our icons, the best first, and how far
    /// they are turned, in degrees clockwise.</summary>
    private static readonly Dictionary<string, (string[] Names, int Turn)> Known = new()
    {
        ["check"] = On("icon_checkmark2"),
        ["close"] = (new[] { "icon_Math_Plus" }, 45),
        ["plus"] = On("icon_Math_Plus"),
        ["minus"] = On("icon_Math_Minus"),
        ["left"] = (new[] { Chevron }, 90),
        ["up"] = (new[] { Chevron }, 180),
        ["right"] = (new[] { Chevron }, 270),
        ["down"] = On(Chevron),
        ["back"] = (new[] { Chevron }, 90),
        ["on"] = (new[] { Chevron }, 270),
        ["search"] = On(Third + "MagnifyingGlassSearch"),
        ["heart"] = On("icon_Heart"),
        ["star"] = On("icon_Star"),
        ["star 1"] = On("MenuIcon_Sprites_2_Star1"),
        ["star 2"] = On("MenuIcon_Sprites_2_Star2"),
        ["star 3"] = On("MenuIcon_Sprites_2_Star3"),
        ["star 4"] = On("MenuIcon_Sprites_2_Star4"),
        ["star 5"] = On("MenuIcon_Sprites_2_Star5"),
        ["lock"] = On("icon_Lock"),
        ["trash"] = On("icon_MakerPen_Delete"),
        ["edit"] = On("icon_Pencil"),
        ["person"] = On("icon_ProfilePic"),
        ["people"] = On("icon_Players"),
        ["chat"] = On("icon_Chat"),
        ["bell"] = On("icon_Notification"),
        ["camera"] = On("camera", "MenuIcon_Sprites_2_Take_Photo_Cutout"),
        ["gear"] = On("icon_Gear"),
        ["flag"] = On("icon_Report"),
        ["club"] = On("icon_Club"),
        ["token"] = On(Inline + "_1"),
        ["cart"] = On(Third + "shoppingcart"),
        ["play"] = On("RightTriangleArrow"),
        ["clock"] = On("icon_Emoji_CategoryRecent"),
        ["shirt"] = On("MenuIcon_Sprites_2_Shirt"),
        ["refresh"] = On(Third + "refresh"),
        ["more"] = On("MenuIcon_Sprites_2_27"),
        ["filter"] = On("MenuIcon_Sprites_2_Sliders"),
        ["home"] = On("icon_Home"),
        ["unticked"] = On("ProfileLevelProgressBar"),
        // Chat
        ["no bell"] = On(Third + "Notification_Off"),
        ["announce"] = On(Third + "Announcement"),
        ["leave"] = On("icon_Exit"),
        ["add person"] = On("icon_AddPlayers"),
        ["newest"] = On("MenuIcon_Sprites_2_Chevron_Double"),
        ["mic"] = On("icon_MicOn"),
        ["smile"] = On("icon_Emoji_CategorySmileysAndPeople"),
        ["event"] = On("icon_Calendar"),
        // People and profiles
        ["sound"] = On("audio"),
        ["mute"] = On("mute"),
        ["muted"] = On("mute"),
        ["profile muted"] = On("audio"), // the button that lets them be heard again
        ["warn"] = On("icon_Warning"),
        ["go to"] = On("icon_GoTo"),
        ["ignore"] = On("ignore"),
        ["news"] = On("icon_Feed"),
        ["clothes"] = On(Third + "Clotheshangerrack"),
        ["blocks"] = On("icon_MakerPen_Tools"),
        ["ticket"] = On("icon_Ticket"),
        ["switch"] = On("icon_SwitchAccount"),
        ["party"] = On("icon_Party"),
        ["report"] = On("icon_Report"),
        ["add friend"] = On("icon_AddPlayers"),
        ["friend"] = On("Helpful"),
        ["waiting"] = On("icon_Clock"),
        ["cheer"] = On("icon_cheer"),
        ["invite"] = On("icon_Mail"),
        ["gift"] = On("icon_Gift"),
        ["favorite"] = On("icon_Star"),
        ["room ban"] = On(Third + "RoomBan"),
        // Rooms, codes and events
        ["calendar"] = On("icon_Calendar"),
        ["info"] = On("icon_Info", "MenuIcon_Sprites_Room_Info"),
        ["squares"] = On("icon_chooseroom"),
        ["hash"] = On("icon_UseCode"),
        ["dot"] = On("MakerPen_Sprites_35"),
        // Store
        ["film"] = On("MenuIcon_Sprites_2_Photos"),
        ["potion"] = On("MenuIcon_Sprites_2_Potions"),
        ["food"] = On("MenuIcon_Sprites_2_Pizza"),
        ["box"] = On("MenuIcon_Sprites_Package_Rarity"),
        ["dye"] = On(Third + "HighInk"),
        ["hat"] = On("MenuIcon_Sprites_2_TopHat"),
        ["hair"] = On("MenuIcon_Sprites_2_Hair"),
        ["glasses"] = On("MenuIcon_Sprites_2_Glasses"),
        ["glove"] = On("MenuIcon_Sprites_2_Gloves"),
        ["ko"] = On("KO_Skull"),
        ["brush"] = On("icon_MakerPen_Recolor"),
        ["new"] = On(Third + "NewBadge"),
        ["sort"] = On("Menu_Icon_Sprite_Sheet_RRUI_UI_28"),
        // Wardrobe and photos
        ["undo"] = On("icon_Undo"),
        ["redo"] = On("icon_Redo"),
        ["dice"] = On("icon_Dice"),
        ["zoom in"] = On("icon_ZoomIn"),
        ["zoom out"] = On("icon_ZoomOut"),
        ["palette"] = On("icon_MakerPen_Palette"),
        ["sliders"] = On("MenuIcon_Sprites_2_Sliders"),
        ["hanger"] = On(Third + "singleshirtonhanger"),
        ["ear"] = On("icon_Avatar_HaveEars"),
        ["no ear"] = On("icon_Avatar_NoEar"),
        ["print"] = On("icon_PrintPhoto"),
        ["tripod"] = On("icon_Tripod"),
        ["flip"] = On("icon_Flip"),
        ["roll"] = On("MenuIcon_Sprites_2_Photos"),
        // The old login screen
        ["login pictures"] = On("Unignore", "ignore", "checkbox"),
    };
    private static (string[], int) On(params string[] names) => (names, 0);

    // The menu whose own icon it is, before the name; profile icons leave
    // room for the button's name below them.
    private static readonly string[] Menus = { "chat ", "people ", "profile ", "store ", "wardrobe ", "photos ", "rooms ", "codes ", "events ", "settings " };

    private static readonly Dictionary<string, object> Listed = new();
    private static Dictionary<string, object>? _loose;

    /// <summary>How much each pixel of this icon is covered, from the bottom
    /// left, or null for one the game doesn't have.</summary>
    /// <param name="upper">How much of the height it may take, from the top.</param>
    public static byte[]? Cover(WatchUi ui, string name, int size, float upper = 1)
    {
        if (!Known.TryGetValue(name, out var icon))
        {
            var menu = Menus.FirstOrDefault(m => name.StartsWith(m, StringComparison.Ordinal));
            if (menu is null || !Known.TryGetValue(name[menu.Length..], out icon)) return null;
        }
        return OldGame.Or<byte[]?>($"icon {name}", null, () =>
        {
            if (icon.Names.Select(n => Find(ui, n)).FirstOrDefault(s => s is not null) is { } sprite) return Fit(Read(ui, sprite), icon.Turn, size, upper);
            Mod.Log.Msg($"[menus] icon {name}: the game has none loaded, so it is drawn");
            return null;
        });
    }

    /// <summary>One of the game's own pictures as it is, by the game's name for it.</summary>
    public static object Picture(WatchUi ui, string name) => Find(ui, name) ?? throw new MissingMemberException($"the game has no picture {name}");

    private static object? Find(WatchUi ui, string name)
    {
        if (Listed.TryGetValue(name, out var known) && ui.Alive(known)) return known;
        if (known is not null || Listed.Count == 0) Load(); // the game lets go of sheets it doesn't use
        if (Listed.TryGetValue(name, out known) && ui.Alive(known)) return known;
        if (_loose is null || _loose.TryGetValue(name, out known) && !ui.Alive(known))
        {
            var wanted = Known.Values.SelectMany(k => k.Names).Where(n => !Listed.ContainsKey(n)).ToHashSet();
            _loose = new();
            foreach (var one in OldGame.Items(OldGame.Static("UnityEngine.Resources", "FindObjectsOfTypeAll", Game.TypeOf(OldGame.Type("UnityEngine.Sprite")))))
                if (OldGame.Get(one, "name") is string called && wanted.Contains(called)) _loose[called] = OldGame.As(one, "UnityEngine.Sprite");
        }
        return _loose.TryGetValue(name, out known) && ui.Alive(known) ? known : null;
    }

    private static void Load()
    {
        var time = Stopwatch.StartNew();
        Listed.Clear();
        foreach (var sheet in Sheets)
            OldGame.Or("icons " + sheet, 0, () =>
            {
                var list = OldGame.As(OldGame.Static("UnityEngine.Resources", "Load", $"spritelookupconfig[{sheet}]") ?? throw new MissingMemberException("not in the game"), "RecRoom.Sprites.SpriteLookupConfig");
                foreach (var sprite in OldGame.Items(OldGame.Get(list, "sprites"))) Add(sprite);
                return 0;
            });
        OldGame.Or("icons in texts", 0, () =>
        {
            foreach (var sprite in OldGame.Items(OldGame.Static("UnityEngine.Resources", "LoadAll", Inline.ToLowerInvariant(), Game.TypeOf(OldGame.Type("UnityEngine.Sprite"))))) Add(sprite);
            return 0;
        });
        Mod.Log.Msg($"[menus] {Listed.Count} of the game's icons listed in {time.ElapsedMilliseconds} ms");

        static void Add(object sprite) => Listed[OldGame.Get(sprite, "name") as string ?? ""] = OldGame.As(sprite, "UnityEngine.Sprite");
    }

    // ── Copying ──

    private const int Side = 160; // the sheets have about this many pixels for an icon
    private static object? _copy;

    /// <summary>How much a sprite covers, stretched to a square, and how wide it is for its height.</summary>
    private static (byte[] Cover, float Wide) Read(WatchUi ui, object sprite)
    {
        var sheet = OldGame.Get(sprite, "texture")!;
        var (all, part) = (OldGame.Type("UnityEngine.Vector2"), OldGame.Get(sprite, "textureRect")!);
        float Of(object from, string what) => Convert.ToSingle(OldGame.Get(from, what));
        var (w, h, sheetW, sheetH) = (Of(part, "width"), Of(part, "height"), Of(sheet, "width"), Of(sheet, "height"));
        if (!ui.Alive(_copy))
        {
            const int rgba32 = 4;
            _copy = Activator.CreateInstance(OldGame.Type("UnityEngine.Texture2D"), Side, Side, Enum.ToObject(OldGame.Type("UnityEngine.TextureFormat"), rgba32), false)!;
        }
        var before = OldGame.Static("UnityEngine.RenderTexture", "get_active");
        var paper = OldGame.Static("UnityEngine.RenderTexture", "GetTemporary", Side, Side)!;
        try
        {
            OldGame.Static("UnityEngine.Graphics", "Blit", sheet, paper, Activator.CreateInstance(all, w / sheetW, h / sheetH), Activator.CreateInstance(all, Of(part, "x") / sheetW, Of(part, "y") / sheetH));
            OldGame.Static("UnityEngine.RenderTexture", "set_active", paper);
            OldGame.Call(_copy!, "ReadPixels", Activator.CreateInstance(OldGame.Type("UnityEngine.Rect"), 0f, 0f, (float)Side, (float)Side), 0, 0);
        }
        finally
        {
            OldGame.Static("UnityEngine.RenderTexture", "set_active", before);
            OldGame.Static("UnityEngine.RenderTexture", "ReleaseTemporary", paper);
        }
        var pixels = Game.Bytes(OldGame.Call(_copy!, "GetRawTextureData")!, Side * Side * 4);
        var cover = new byte[Side * Side];
        for (var i = 0; i < cover.Length; i++) cover[i] = pixels[i * 4 + 3];
        return (cover, w / h);
    }

    /// <summary>Turns it, cuts off its empty edges and makes it as large as
    /// the drawn icons are.</summary>
    internal static byte[] Fit((byte[] Cover, float Wide) from, int turn, int size, float upper)
    {
        const int fine = 3;
        const float full = .84f;
        var (sin, cos) = MathF.SinCos(turn * MathF.PI / 180);
        var (halfW, halfH) = (from.Wide / 2, .5f);
        var (left, right, low, high) = (float.MaxValue, float.MinValue, float.MaxValue, float.MinValue);
        for (var i = 0; i < from.Cover.Length; i++)
        {
            if (from.Cover[i] < 40) continue;
            var (x, y) = (((i % Side + .5f) / Side * 2 - 1) * halfW, ((i / Side + .5f) / Side * 2 - 1) * halfH);
            (x, y) = (x * cos + y * sin, y * cos - x * sin);
            (left, right, low, high) = (MathF.Min(left, x), MathF.Max(right, x), MathF.Min(low, y), MathF.Max(high, y));
        }
        var cover = new byte[size * size];
        if (left > right) return cover;
        var scale = MathF.Max(right - left, high - low) / (full * upper);
        var (midX, midY, placeY) = ((left + right) / 2, (low + high) / 2, 1 - upper / 2);
        for (var i = 0; i < cover.Length; i++)
        {
            var sum = 0;
            for (var s = 0; s < fine * fine; s++)
            {
                var x = ((i % size + (s % fine + .5f) / fine) / size - .5f) * scale + midX;
                var y = ((i / size + (s / fine + .5f) / fine) / size - placeY) * scale + midY;
                (x, y) = (x * cos - y * sin, y * cos + x * sin);
                var (column, row) = ((int)MathF.Floor((x / halfW + 1) / 2 * Side), (int)MathF.Floor((y / halfH + 1) / 2 * Side));
                if (column >= 0 && column < Side && row >= 0 && row < Side) sum += from.Cover[row * Side + column];
            }
            cover[i] = (byte)(sum / (fine * fine));
        }
        return cover;
    }
}
