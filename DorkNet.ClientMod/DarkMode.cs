// Themes for the watch and every other menu made of RRUI parts: dark, and
// DorkNet's own colours in dark and light, next to the game's light one.
//
// The game was built for this and never finished it. ThemesConfig holds two
// palettes, each themed widget takes its colours from the active one, and a
// theme setting (saved with the player's other settings as RRUI_Theme) picks
// it and repaints whatever is open. What's missing is a usable dark palette:
// the one that ships lacks 30 styles the menus use, which then stay as they
// were, and has dark text on dark cards. So we copy the light palette, which
// has everything, give the copy the colours below, and put it where the game
// looks for its dark one. The switch for it is in the unused "Dev Only"
// settings; ours is a choice of themes under Visuals.
//
// The game knows two themes, 0 (light) and 1 (dark), and shows the light one
// for any other number. The DorkNet themes are saved as 2 (dark) and 3 (light),
// and while one is on its palette takes the light one's place. Someone who
// chose it and then plays without the mod gets the light theme.
//
// The title pages always show DorkNet's light theme. The game doesn't know who
// is playing until they've signed in, and it would show its own light one.
// (2023-03-21, ISIL: ThemesConfig, Palette, BPBNFJELBCA, SettingsModel)
//
// Two things on the watch's home page have colours of their own, which no theme
// changes: the backdrop, orange at the top, and the light cards of its newer
// icons (one of the A/B tests). We colour those ourselves.
//
// Like everything in this project, by reflection only.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace DorkNet.ClientMod;

internal static class DarkMode
{
    // The light palette's styles that need another colour in the dark; the
    // rest, white text on an orange button say, work in both. Names are the
    // game's own. RRGGBB or RRGGBBAA; "a>b" is a gradient.
    //
    //   surface, text   one colour
    //   button          background | foreground, each as normal, pointed at,
    //                   pressed and disabled. Fewer: one colour for the first
    //                   three, and disabled is the normal one at 40%.
    //   toggle          the same for off, then on
    //   input           background, text, hint
    //   dropdown        background, text
    //   slider          track, filled part, handle, text
    //   tiler           pattern, background
    private const string DarkColors = @"
surface  PrimarySolid               1f1e1d
surface  SecondarySolid             2c2a28
surface  HighlightSolid             1f1e1d
surface  HighlightGradient          2f2a26>3b322b
surface  BannerBG                   3d3833>332f2b
surface  InputField                 383532
surface  LineColor                  4a443f
surface  CardImageBase              3a3633
surface  DarkGradient               171615>24201c
surface  Shadow                     00000099
surface  BackgroundAccent           2b2826>1f1e1d
surface  SideBarBG                  2a2623>1a1918
surface  LoadingScreen              2f2a26
surface  HomeButtonBase             4a4541>34302d
surface  TitleRoot                  2f2a26>3b322b
surface  LoadingCard                6b625a80
surface  LimitedEventBgSolid        182b2a
surface  WinterWonderlandBG         263350>30505c

text     MainPrimary                f4f1ee
text     MainSecondary              bdb6b0
text     CardPrimary                ff9c69
text     CardSecondary              d6d0ca
text     Error                      ff8079
text     Modified                   35d6a0
text     Orange                     ff9c69

button   Secondary                  e06c2138 e06c215c e06c2180 e06c2100 | ff9c69
button   FlatPrimary                ffffff00 ffffff1f ffffff33 ffffff00 | e2ddd8
button   CarouselArrowDark          4a4541d9 5a544ee6 6a635cf2 4a454100 | ff9c69 ffb38c ffc4a5 ff9c6900
button   CarouselArrowLight         4a4541d9 5a544ee6 6a635cf2 4a454100 | ff9c69 ffb38c ffc4a5 ff9c6900
button   Tertiary                   3d3936 4b4642 58524d 3d393600 | ff9c69
button   DropDown                   383532 45413d 524d48 38353233 | ff9c69
button   SecondaryHeaderSection     3d3936 4b4642 58524d 3d393633 | ff9c69 ff9c69 ff9c69 bdb6b066
button   ChatButton                 347987>1d6379 3f8c9b>25758e 3f8c9b>25758e | ffffff ffffff ffffff c9c2bc66
button   FeedButton                 347987>1d6379 3f8c9b>25758e 3f8c9b>25758e | ffffff ffffff ffffff c9c2bc66

toggle   Default                    3d3936 4b4642 58524d | ff9c69 || d45427 f86c3c fa905b b1422b66 | ffffff
toggle   FlatOrange                 e06c2138 e06c215c e06c2180 e06c2100 | ff9c69 || e06c2170 e06c2199 e06c21b8 e06c2126 | ffd2bb
toggle   InputToggle                ffffff00 ffffff1f ffffff33 ffffff00 | bdb6b0 d1cac4 e2ddd8 || ffffff00 ffffff1f ffffff33 ffffff00 | f86c3c ff8358 fa905b f86c3c66
toggle   Chips                      45403c 544e49 635c56 | f4f1ee || db3906 ec5b2e ff713b | ffffff
toggle   Switch                     6b645e 7d756e 8e867e | ffffff || d45427 ef683a e98655 b1422b66 | ffffff
toggle   RSVPToggleHeaderSection    3d3936 4b4642 58524d 3d393633 | ff9c69 || d45427 e2683d c04a20 d4542733 | ffffff
toggle   CardSelectableToggle       ffffff00 ffffff40 ffffff59 ffffff00 | ffffff00 ffffff40 ffffff59 ffffff00 || e09d2180 e09d2199 e09d21b3 e09d2133 | e09d2199 e09d21b3 e09d21cc e09d2133
toggle   CardSelectableToggleWithBacking  ffffff26 ffffff4d ffffff66 ffffff14 | ffffff26 ffffff4d ffffff66 ffffff14 || e09d2180 e09d2199 e09d21b3 e09d2133 | e09d2199 e09d21b3 e09d21cc e09d2133
toggle   MainNavToggle              ffffff00 ffffff1f ffffff33 ffffff00 | ffffff ffffff ffffff ffffff80 || ffffff33 ffffff47 ffffff5c ffffff00 | ffffff ffffff ffffff ffffff80
toggle   HomeMainNav                ffffff00 ffffff1f ffffff33 ffffff00 | ffffff ffffff ffffff ffffff80 || ffffff33 ffffff47 ffffff5c ffffff00 | ffffff ffffff ffffff ffffff80
toggle   MainNavVrDetach            ffffff00 ffffff1f ffffff33 ffffff00 | ffffff ffffff ffffff ffffff80 || ffffff00 ffffff1f ffffff33 ffffff00 | ffffff ffffff ffffff ffffff80
toggle   ListItem                   383532 45413d 524d48 383532 | f4f1ee || db3906 db3906 db3906 db3906 | ffffff
toggle   NotiUnread                 2a94884d 2a948866 2a948880 2a948800 | 3fb5a7 4fc6b8 62d4c7 3fb5a700 || e09d2180 e09d2199 e09d21b3 e09d2133 | e09d2100
toggle   FlatPrimary                ffffff00 ffffff1f ffffff33 ffffff00 | e2ddd8 || ffffff33 ffffff47 ffffff5c ffffff00 | ffffff
toggle   SecondaryHeaderSectionToggle  3d3936 4b4642 58524d 3d393633 | ff9c69 ff9c69 ff9c69 bdb6b066 || 3d3936 4b4642 58524d 3d393633 | ff9c69 ff9c69 ff9c69 bdb6b066
toggle   PrimaryToSecondaryHeader   = || 3d3936 4b4642 58524d 3d393633 | ff9c69 ff9c69 ff9c69 bdb6b066
toggle   NegativeToSecondaryHeader  = || 3d3936 4b4642 58524d 3d393633 | ff9c69 ff9c69 ff9c69 bdb6b066
toggle   RoomCardWithLimitedEvent   182b2a 213937 2a4745 | cfeee6 || 182b2a 213937 2a4745 | cfeee6

input    Default                    383532 f4f1ee a59d96
input    Modified                   24402f f4f1ee a9bdb0
dropdown Default                    383532 f4f1ee
dropdown DarkFlat                   ffffff00 e2ddd8
slider   Default                    6b645e db3906 57504a f4f1ee

tiler    WatchBackground            0000002e 1f1e1d
tiler    HomePage                   0000004d 00000000
tiler    DialogPage                 0000004d 00000000
tiler    Card                       00000066 3a3633
";

    // The website's colours: its greys, and the cyan of the logo wherever the
    // game is orange.
    private const string DorkNetColors = @"
surface  PrimarySolid               131418
surface  SecondarySolid             1b1d22
surface  HighlightSolid             131418
surface  HighlightGradient          0a2330>0e3446
surface  BannerBG                   1d2a33>162027
surface  InputField                 23252b
surface  LineColor                  34363d
surface  CardImageBase              23252b
surface  DarkGradient               0a0b0e>0d1a22
surface  Shadow                     00000099
surface  NotiBase                   0a465f
surface  BackgroundAccent           122029>131418
surface  SideBarBG                  0d1c26>0a0b0e
surface  LoadingScreen              0a1a23
surface  LoadingBarGradient         0b95c7>51e5ff
surface  HomeButtonBase             26323b>1b1d22
surface  TitleRoot                  0a1a23>0a3a50
surface  HighlightedAccent          087aa8
surface  LoadingCard                5d606b80
surface  ChipBase                   087aa8
surface  LimitedEventBgSolid        182b2a
surface  WinterWonderlandBG         263350>30505c

text     MainPrimary                f1f3f6
text     MainSecondary              a9abb4
text     CardPrimary                51e5ff
text     CardSecondary              d3d4d9
text     Error                      ff8079
text     Modified                   3ecf8e
text     Orange                     51e5ff

button   Primary                    0b95c7>087aa8 0fa3d8>0a86b5 087aa8>096083 34363d | ffffff ffffff ffffff 7e818d
button   Secondary                  0b95c738 0b95c75c 0b95c780 0b95c700 | 51e5ff
button   FlatPrimary                ffffff00 ffffff1f ffffff33 ffffff00 | d3d4d9
button   Chips                      087aa8 0b88b8 0f9bcf | ffffff ffffff ffffff ffffff99
button   CarouselArrowDark          34363dd9 43464fe6 5d606bf2 34363d00 | 51e5ff 8bedff c8f3ff 51e5ff00
button   CarouselArrowLight         34363dd9 43464fe6 5d606bf2 34363d00 | 51e5ff 8bedff c8f3ff 51e5ff00
button   FlatWhite                  22cfee00 22cfee2e 22cfee47 22cfee00 | ffffff ffffff ffffff ffffff33
button   Tertiary                   2b2e35 383b43 464a54 2b2e3500 | 51e5ff
button   HomePageMainButton         0b95c700 0b95c74c 087aa84c 0b95c700 | ffffff ffffff ffffff ffffff99
button   DropDown                   23252b 34363d 43464f 23252b33 | 51e5ff
button   SecondaryHeaderSection     2b2e35 383b43 464a54 2b2e3533 | 51e5ff 51e5ff 51e5ff a9abb466
button   ChatButton                 0a6f96>0a465f 0b86b3>096083 0b86b3>096083 | ffffff ffffff ffffff a9abb466
button   FeedButton                 0a6f96>0a465f 0b86b3>096083 0b86b3>096083 | ffffff ffffff ffffff a9abb466

toggle   Default                    2b2e35 383b43 464a54 | 51e5ff || 087aa8 0b88b8 0f9bcf 0a465f66 | ffffff
toggle   FlatOrange                 0b95c738 0b95c75c 0b95c780 0b95c700 | 51e5ff || 0b95c770 0b95c799 0b95c7b8 0b95c726 | c8f3ff
toggle   InputToggle                ffffff00 ffffff1f ffffff33 ffffff00 | a9abb4 d3d4d9 ececef || ffffff00 ffffff1f ffffff33 ffffff00 | 22cfee 51e5ff 8bedff 22cfee66
toggle   Chips                      2f323a 3b3f48 4a4e59 | f1f3f6 || 087aa8 0b88b8 0f9bcf | ffffff
toggle   Switch                     5d606b 6d717d 7e818d | ffffff || 0b95c7 0fa3d8 22b4e0 09608366 | ffffff
toggle   RSVPToggleHeaderSection    2b2e35 383b43 464a54 2b2e3533 | 51e5ff || 087aa8 0b88b8 096083 087aa833 | ffffff
toggle   CardSelectableToggle       ffffff00 ffffff40 ffffff59 ffffff00 | ffffff00 ffffff40 ffffff59 ffffff00 || 22cfee80 22cfee99 22cfeeb3 22cfee33 | 22cfee99 22cfeeb3 22cfeecc 22cfee33
toggle   CardSelectableToggleWithBacking  ffffff26 ffffff4d ffffff66 ffffff14 | ffffff26 ffffff4d ffffff66 ffffff14 || 22cfee80 22cfee99 22cfeeb3 22cfee33 | 22cfee99 22cfeeb3 22cfeecc 22cfee33
toggle   ChipsDark                  555555 666666 777777 55555566 | ffffff ffffff ffffff ffffff99 || 087aa8 0b88b8 0f9bcf | ffffff ffffff ffffff ffffff99
toggle   MainNavToggle              ffffff00 ffffff1f ffffff33 ffffff00 | ffffff ffffff ffffff ffffff80 || 22cfee47 22cfee5c 22cfee70 ffffff00 | ffffff ffffff ffffff ffffff80
toggle   HomeMainNav                ffffff00 ffffff1f ffffff33 ffffff00 | ffffff ffffff ffffff ffffff80 || 22cfee47 22cfee5c 22cfee70 ffffff00 | ffffff ffffff ffffff ffffff80
toggle   MainNavVrDetach            ffffff00 ffffff1f ffffff33 ffffff00 | ffffff ffffff ffffff ffffff80 || ffffff00 ffffff1f ffffff33 ffffff00 | ffffff ffffff ffffff ffffff80
toggle   ListItem                   23252b 2f323a 3b3f48 23252b | f1f3f6 || 087aa8 087aa8 087aa8 087aa8 | ffffff
toggle   NotiUnread                 0b95c74d 0b95c766 0b95c780 0b95c700 | 51e5ff 8bedff c8f3ff 51e5ff00 || 22cfee80 22cfee99 22cfeeb3 22cfee33 | 22cfee00
toggle   FlatPrimary                ffffff00 ffffff1f ffffff33 ffffff00 | d3d4d9 || 22cfee33 22cfee47 22cfee5c ffffff00 | ffffff
toggle   CharadePen                 = || ffffff ffffff ffffff ffffff80 | 087aa8 0b88b8 087aa8 087aa833
toggle   SecondaryHeaderSectionToggle  2b2e35 383b43 464a54 2b2e3533 | 51e5ff 51e5ff 51e5ff a9abb466 || 2b2e35 383b43 464a54 2b2e3533 | 51e5ff 51e5ff 51e5ff a9abb466
toggle   PrimaryToSecondaryHeader   0b95c7>087aa8 0fa3d8>0a86b5 087aa8>096083 34363d | ffffff ffffff ffffff 7e818d || 2b2e35 383b43 464a54 2b2e3533 | 51e5ff 51e5ff 51e5ff a9abb466
toggle   NegativeToSecondaryHeader  = || 2b2e35 383b43 464a54 2b2e3533 | 51e5ff 51e5ff 51e5ff a9abb466
toggle   RoomCardWithLimitedEvent   182b2a 213937 2a4745 | cfeee6 || 182b2a 213937 2a4745 | cfeee6

input    Default                    23252b f1f3f6 8b8e99
input    Modified                   16352a f1f3f6 a0b5aa
dropdown Default                    23252b f1f3f6
dropdown DarkFlat                   ffffff00 d3d4d9
slider   Default                    5d606b 0b95c7 43464f f1f3f6

tiler    WatchBackground            22cfee12 131418
tiler    HomePage                   22cfee1a 00000000
tiler    DialogPage                 22cfee1a 00000000
tiler    Card                       00000066 23252b
";

    // The same cyan on the website's light greys. Not listed, so as in the
    // game's light theme: what has no orange or beige in it.
    private const string DorkNetLightColors = @"
surface  PrimarySolid               f1f6f9
surface  HighlightSolid             f1f6f9
surface  HighlightGradient          087aa8>0f9bcf
surface  BannerBG                   0f9bcf>087aa8
surface  LineColor                  0b95c7
surface  CardImageBase              a3b0b8>6c7880
surface  DarkGradient               087aa8>0f9bcf
surface  NotiBase                   0a465f
surface  BackgroundAccent           c3e6f3>f1f6f9
surface  SideBarBG                  087aa8>0a5878
surface  LoadingScreen              0f9bcf
surface  LoadingBarGradient         087aa8>22b4e0
surface  HomeButtonBase             ffffff>c6ced3
surface  TitleRoot                  087aa8>22b4e0
surface  HighlightedAccent          087aa8
surface  LoadingCard                8799a380
surface  ChipBase                   087aa8

text     MainPrimary                22303a
text     MainSecondary              43525c
text     CardPrimary                07678e
text     CardSecondary              2b3a44
text     Orange                     07709b

button   Primary                    0b95c7>087aa8 0fa3d8>0a86b5 087aa8>096083 c9d3d9 | ffffff ffffff ffffff 5f6e79
button   Secondary                  0b95c726 0b95c74c 0b95c773 0b95c700 | 07678e
button   Chips                      087aa8 0b88b8 0f9bcf | ffffff ffffff ffffff ffffff99
button   CarouselArrowDark          f1f6f9b2 f1f6f9d9 f1f6f9f2 f1f6f900 | 07709b 087aa8 0b88b8 ffffff00
button   CarouselArrowLight         ffffffb2 ffffffd9 fffffff2 ffffff00 | 07709b 087aa8 0b88b8 ffffff00
button   FlatWhite                  06384d00 06384d4c 06384d66 06384d00 | ffffff ffffff ffffff ffffff33
button   Tertiary                   ffffff ecf3f7 dde8ee ffffff00 | 087aa8 087aa8 087aa8 087aa880
button   HomePageMainButton         0b95c700 0b95c74c 087aa84c 0b95c700 | ffffff ffffff ffffff ffffff99
button   DropDown                   ffffff ecf3f7 dde8ee ffffff33 | 087aa8
button   SecondaryHeaderSection     f1f6f9 dfe9ee d0dde4 d1d8dc33 | 07709b 07709b 07709b 55555566

toggle   Default                    ffffff e2ebef cdd9df | 087aa8 || 087aa8 0b88b8 0f9bcf 0a465f66 | ffffff
toggle   FlatOrange                 0b95c726 0b95c74c 0b95c773 0b95c700 | 07678e || 0b95c74c 0b95c780 0b95c799 0b95c71a | 06506e 06506e 06506e 06506e66
toggle   InputToggle                = || 55555500 5555554c 5050504c 55555500 | 087aa8 0b88b8 0f9bcf 087aa866
toggle   Chips                      = || 087aa8 0b88b8 0f9bcf | ffffff
toggle   Switch                     = || 0b95c7 0fa3d8 22b4e0 09608366 | ffffff
toggle   RSVPToggleHeaderSection    f1f6f9 dfe9ee d0dde4 f1f6f933 | 07709b 07709b 07709b 55555566 || 087aa8 0b88b8 096083 087aa833 | ffffff
toggle   CardSelectableToggle       = || 0b95c780 0b95c799 0b95c7b3 0b95c733 | 0b95c780 0b95c799 0b95c7b3 0b95c733
toggle   CardSelectableToggleWithBacking  = || 0b95c780 0b95c799 0b95c7b3 0b95c733 | 0b95c780 0b95c799 0b95c7b3 0b95c733
toggle   ChipsDark                  = || 087aa8 0b88b8 0f9bcf | ffffff ffffff ffffff ffffff99
toggle   MainNavToggle              06384d00 06384d4c 06384d66 06384d00 | ffffff ffffff ffffff ffffff80 || 06384d80 06384d99 06384db3 06384d00 | ffffff ffffff ffffff ffffff80
toggle   HomeMainNav                06384d00 06384d4c 06384d66 06384d00 | ffffff ffffff ffffff ffffff80 || 06384d80 06384d99 06384db3 06384d00 | ffffff ffffff ffffff ffffff80
toggle   MainNavVrDetach            06384d00 06384d4c 06384d66 06384d00 | ffffff ffffff ffffff ffffff80 || 06384d00 06384d4c 06384d66 06384d00 | ffffff ffffff ffffff ffffff80
toggle   ListItem                   e4eef3 e4eef3 e4eef3 e4eef3 | 43525c 43525c 43525c 43525c80 || 087aa8 087aa8 087aa8 087aa8 | ffffff ffffff ffffff ffffff80
toggle   NotiUnread                 0b95c74c 0b95c766 0b95c780 0b95c700 | 0a465f 087aa8 0b95c7 0a465f00 || 22b4e080 22b4e099 22b4e0b3 22b4e033 | 22b4e000
toggle   CharadePen                 = || ffffff ffffff ffffff ffffff80 | 087aa8 0b88b8 087aa8 087aa833
toggle   SecondaryHeaderSectionToggle  f1f6f9 dfe9ee d0dde4 d1d8dc33 | 07709b 07709b 07709b 55555566 || f1f6f9 dfe9ee d0dde4 d1d8dc33 | 07709b 07709b 07709b 55555566
toggle   PrimaryToSecondaryHeader   0b95c7>087aa8 0fa3d8>0a86b5 087aa8>096083 c9d3d9 | ffffff ffffff ffffff 5f6e79 || f1f6f9 dfe9ee d0dde4 d1d8dc33 | 07709b 07709b 07709b 55555566
toggle   NegativeToSecondaryHeader  = || f1f6f9 dfe9ee d0dde4 d1d8dc33 | 07709b 07709b 07709b 55555566

dropdown Default                    ffffff 0a465f
slider   Default                    6c7880 0b95c7 ffffff 43525c

tiler    HomePage                   d3e9f24c 0b95c700
tiler    DialogPage                 eef6fa66 a9d3e400
";

    // The numbers behind the names, which obfuscation took from this build.
    // They are the same in the next one whose names we have (2023-06-21).
    private static readonly Dictionary<string, string[]> Names = new()
    {
        ["surface"] = Split("PrimarySolid SecondarySolid HighlightSolid HighlightGradient BannerBG InputField LineColor CardImageBase DarkGradient Shadow Error Warning NotiBase BackgroundAccent SideBarBG Modified LoadingScreen LoadingBarGradient HomeButtonBase TitleRoot HighlightedAccent LoadingCard ChipBase LimitedEventCard LimitedEventBgSolid DateChip WinterWonderlandBG"),
        ["text"] = Split("MainPrimary MainSecondary InversePrimary NotUse WhitePrimary WhiteSecondary CardPrimary CardSecondary Error Modified Orange"),
        ["button"] = Split("Primary Secondary FlatPrimary FlatButtonForWarningBanner Negative Chips CarouselArrowDark FlatWhite MagicDoor Tertiary CarouselArrowLight HomePageMainButton DropDown SecondaryHeaderSection ChatButton FeedButton NameTag"),
        ["toggle"] = Split("Default FlatOrange FlatWhite InputToggle Chips Switch WhitePagingBlob RSVPToggleHeaderSection CardSelectableToggle ChipsDark MainNavToggle ListItem NotiUnread FlatPrimary CharadePen ShareCam CardSelectableToggleWithBacking SecondaryHeaderSectionToggle PrimaryToSecondaryHeader NegativeToSecondaryHeader LimitedEventPrimary LimitedEventSecondary RoomCardWithLimitedEvent MainNavVrDetach HomeMainNav"),
        ["input"] = Split("Default LightFlat DarkFlat Modified"),
        ["dropdown"] = Split("Default LightFlat DarkFlat"),
        ["slider"] = Split("Default"),
        ["tiler"] = Split("WatchBackground HomePage DialogPage Card"),
    };

    private const string SettingsPage = "(Watch_Settings_Page_Visuals_Tab)";
    private const string HomePage = "(Explore)";
    private const string TitlePages = "(Title"; // (TitleLoadingScreen), (TitleConnectionError) and so on
    private const float RetrySeconds = 0.5f, LookSeconds = 0.25f, CheckSeconds = 1f;

    private static Theme? _theme;
    private static bool _off, _ready;

    /// <summary>The themes can be picked.</summary>
    internal static bool CanPick => _ready && !_off && _theme is not null;

    /// <summary>The player's theme; only while <see cref="CanPick"/>.</summary>
    internal static int Picked { get => _theme!.Current; set => _theme!.Current = value; }
    private static float _next;
    private static readonly List<Choice> Choices = new();
    private static readonly List<object> Titles = new();
    private static object? _titleScreen; // there until the first room loads, so also behind the pages for a new player
    private static bool _arriving; // from the title screen until the first room shows
    private static readonly List<Home> Homes = new();

    /// <summary>Harmony postfix on RRUI.PageWrapper.Initialize(contents,
    /// parent, route).</summary>
    public static void ThemedPageOpened_Postfix(object __0)
    {
        if (_off || !_ready || __0 is null || _theme is not { } ui) return;
        try
        {
            var contents = ui.GameObjectTransform.Invoke(__0, null)!;
            var name = ui.Name(contents);
            if (name.StartsWith(SettingsPage, StringComparison.Ordinal) && !Choices.Any(c => WatchUi.Same(c.Page, contents)))
            {
                Choices.Add(new Choice(contents, "DorkNet Theme", "Theme", new[] { "Light", "Dark", "DorkNet", "DorkNet Light" }, t => t.Current, (t, to) => t.Current = to));
                if (OldLogin.CanPick) Choices.Add(new Choice(contents, "DorkNet Login", "Login screen", new[] { "New", "Old" }, _ => OldLogin.Picked, (_, to) => OldLogin.Picked = to));
                if (OldPen.CanPick) Choices.Add(new Choice(contents, "DorkNet Maker Pen", "Maker Pen menus", new[] { "New", "Old" }, _ => OldPen.Picked, (_, to) => OldPen.Picked = to, () => OldPen.CanPick));
            }
            if (name.StartsWith(HomePage, StringComparison.Ordinal) && !Homes.Any(h => WatchUi.Same(h.Page, contents)))
                Homes.Add(new Home(contents));
            if (!name.StartsWith(TitlePages, StringComparison.Ordinal)) return;
            if (!Titles.Any(t => WatchUi.Same(t, contents))) Titles.Add(contents);
            _next = 0; // give it its theme at once
        }
        catch (Exception ex) { TurnOff("opening a page", ex); }
    }

    public static void Tick()
    {
        if (_off) return;
        try
        {
            if (!_ready)
            {
                if (_theme is null)
                {
                    var theme = new Theme(Mod.ResolveType);
                    if (theme.Missing.Count > 0)
                    {
                        _off = true;
                        Mod.Log.Warning($"[dark] off: this game version lacks {string.Join(", ", theme.Missing)}");
                        return;
                    }
                    _theme = theme;
                }
                if (Plex.Now(_theme) < _next) return;
                _next = Plex.Now(_theme) + RetrySeconds;
                if (!_theme.Install(Parse(DarkColors), Parse(DorkNetColors), Parse(DorkNetLightColors))) return; // not loaded yet
                _ready = true;
                _next = 0;
                Mod.Log.Msg("[dark] themes are ready: Settings > Visuals > Theme");
            }
            var ui = _theme!;
            // Signing in brings the player's settings, which the game doesn't
            // announce: menus from before that would stay as they were.
            if (Plex.Now(ui) >= _next)
            {
                _next = Plex.Now(ui) + CheckSeconds;
                Titles.RemoveAll(t => !ui.Alive(t));
                if (!ui.Alive(_titleScreen)) _titleScreen = Titles.Count > 0 ? ui.TitleScreen() : null;
                // The loading screen after it would change color halfway.
                var title = _titleScreen is not null || Titles.Any(ui.Showing);
                _arriving = title || _arriving && ui.Loading();
                ui.CatchUp(_arriving);
            }
            Homes.RemoveAll(h => !ui.Alive(h.Page));
            foreach (var h in Homes.Where(h => ui.Showing(h.Page))) h.Update(ui);
            if (Choices.Count == 0) return;
            Choices.RemoveAll(c => !ui.Alive(c.Page));
            foreach (var c in Choices.Where(c => ui.Showing(c.Page))) c.Update(ui);
        }
        catch (Exception ex) { TurnOff("setting it up", ex); }
    }

    private static void TurnOff(string doing, Exception ex)
    {
        _off = true;
        var cause = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
        Mod.Log.Warning($"[dark] off after an error {doing}: {cause.GetType().Name}: {cause.Message}");
    }

    // ── The choice ────────────────────────────────────────────────────────

    /// <summary>"Theme", "Login screen" or "Maker Pen menus", with a round button for each, at
    /// the top of the UI section of the game's visual settings. Made from the
    /// one for graphics quality, which has a four-button row in the section
    /// above.</summary>
    private sealed class Choice
    {
        private const string Quality = "AppearanceSettingsInputs [PanelWithPaddingVertical]";
        private static readonly string[] Places = { "[RadioButton]", "[RadioButton] (1)", "[RadioButton] (2)", "[RadioButton] (3)" };

        public readonly object Page;
        private object? _row;
        private readonly string _name, _title;
        private readonly string[] _options;
        private readonly Func<Theme, int> _read;
        private readonly Action<Theme, int> _write;
        private readonly Func<bool>? _can; // goes away while this says no
        private readonly object[] _buttons;
        private int? _shown;
        private float _look;

        public Choice(object page, string name, string title, string[] options, Func<Theme, int> read, Action<Theme, int> write, Func<bool>? can = null)
        {
            (Page, _name, _title, _options, _read, _write, _can) = (page, name, title, options, read, write, can);
            _buttons = new object[options.Length];
        }

        public void Update(Theme ui)
        {
            if (_can is not null && !_can())
            {
                if (ui.Alive(_row)) ui.Show(_row!, false);
                return;
            }
            if (!ui.Alive(_row))
            {
                // The game fills this page in a moment after it opens.
                var now = Plex.Now(ui);
                if (now < _look) return;
                _look = now + LookSeconds;
                if (ui.TryFind(Page, "[PanelVertical] UISettings") is not { } section
                    || ui.TryFind(section, "UISettingsInputs [PanelWithPaddingVertical]") is not { } switches
                    || ui.TryFind(Page, Quality) is not { } like) return;
                var row = ui.Copy(like, section, _name);
                ui.Text(ui.Find(row, "[InputHeader] Header/[Text] Primary"), _title);
                for (var i = 0; i < Places.Length; i++)
                {
                    var option = i;
                    var button = ui.Find(row, Places[i]);
                    if (i >= _options.Length)
                    {
                        ui.Show(button, false);
                        continue;
                    }
                    ui.Text(ui.Find(button, "Label"), _options[i]);
                    ui.Click(button, () =>
                    {
                        try { _write(ui, option); }
                        catch (Exception ex) { TurnOff("changing a setting", ex); }
                    });
                    ui.Show(button, true);
                    _buttons[i] = button;
                }
                ui.PlaceBefore(row, switches);
                ui.Show(row, true);
                (_row, _shown) = (row, null);
            }
            var current = _read(ui);
            if (current == _shown) return;
            for (var i = 0; i < _buttons.Length; i++) ui.Selected(_buttons[i], i == current);
            _shown = current;
        }
    }

    // ── The home page ─────────────────────────────────────────────────────

    private sealed class Home
    {
        public readonly object Page;
        private object? _top, _backdrop, _original;
        private readonly List<object> _cards = new();
        private int _theme, _menus = -1; // the game's light theme, as the page comes
        private float _look;

        public Home(object page) => Page = page;

        public void Update(Theme ui)
        {
            var now = Plex.Now(ui);
            if (now < _look && _theme == ui.Painted) return;
            _look = now + LookSeconds;
            if (!ui.Alive(_top)) _top = ui.TryFind(Page, "Top Part");
            if (_top is null) return;
            // Which menu it has depends on the A/B tests, and each comes in a
            // moment after the page.
            var menus = ui.Children(_top).Where(c => ui.Name(c).StartsWith("MainMenu", StringComparison.Ordinal)).ToList();
            var count = menus.Sum(m => ui.Children(m).Count());
            if (_theme == ui.Painted && _menus == count && _cards.All(ui.Alive)) return;
            (_theme, _menus) = (ui.Painted, count);
            if (!ui.Alive(_backdrop) && ui.TryFind(_top, "Top Background/Image - MainGradient") is { } backdrop)
                (_backdrop, _original) = (backdrop, ui.Shading(backdrop));
            if (_backdrop is not null)
            {
                ui.Shade(_backdrop, ui.Backdrop ?? _original!);
                // Rec Room's logo all over it, which stands out on a dark one.
                if (ui.TryFind(_top, "Top Background/Image - TileLogo") is { } logos) ui.Show(logos, ui.CardColor is null);
            }
            _cards.Clear();
            foreach (var card in menus.SelectMany(ui.PlainCards))
            {
                ui.Tint(card, ui.CardColor ?? Rgba.White);
                _cards.Add(card);
            }
        }
    }

    // ── The colours ───────────────────────────────────────────────────────

    internal readonly record struct Rgba(float R, float G, float B, float A)
    {
        public static readonly Rgba White = new(1, 1, 1, 1);

        public static Rgba Parse(string hex)
        {
            float At(int i) => int.Parse(hex.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255f;
            return hex.Length is 6 or 8 ? new Rgba(At(0), At(2), At(4), hex.Length == 8 ? At(6) : 1) : throw new FormatException($"'{hex}' isn't a colour");
        }
    }

    /// <summary>A colour, or a gradient from one to another.</summary>
    internal readonly record struct Paint(Rgba From, Rgba To, bool Gradient)
    {
        public static Paint Parse(string text)
        {
            var at = text.IndexOf('>');
            if (at >= 0) return new Paint(Rgba.Parse(text[..at]), Rgba.Parse(text[(at + 1)..]), true);
            var color = Rgba.Parse(text);
            return new Paint(color, color, false);
        }
    }

    /// <summary>What a button looks like in each state: normal, pointed at,
    /// pressed, disabled.</summary>
    internal sealed record Look(Paint[] Back, Paint[] Front)
    {
        public static Look? Parse(string text)
        {
            if (text.Trim() == "=") return null; // as in the light palette
            var sides = text.Split('|');
            return sides.Length == 2 ? new Look(States(sides[0]), States(sides[1])) : throw new FormatException($"'{text}' needs a background and a foreground");
        }

        private static Paint[] States(string text)
        {
            var given = Split(text).Select(Paint.Parse).ToList();
            if (given.Count == 1) given.AddRange(new[] { given[0], given[0] });
            if (given.Count == 3) given.Add(given[0].Gradient ? given[0] : Faded(given[0]));
            return given.Count == 4 ? given.ToArray() : throw new FormatException($"'{text}' needs 1, 3 or 4 colours");
        }

        private static Paint Faded(Paint p) { var c = p.From with { A = p.From.A * 0.4f }; return new Paint(c, c, false); }
    }

    /// <summary>One line of the table.</summary>
    internal sealed record Style(string Kind, int Number, Paint[] Paints, Look?[] Looks);

    internal static List<Style> Parse(string colors)
    {
        var styles = new List<Style>();
        foreach (var line in colors.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            var words = line.Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
            var number = Array.IndexOf(Names[words[0]], words[1]);
            if (number < 0) throw new FormatException($"the game has no {words[0]} '{words[1]}'");
            styles.Add(words[0] is "button" or "toggle"
                ? new Style(words[0], number, Array.Empty<Paint>(), words[2].Split("||").Select(Look.Parse).ToArray())
                : new Style(words[0], number, Split(words[2]).Select(Paint.Parse).ToArray(), Array.Empty<Look?>()));
        }
        return styles;
    }

    private static string[] Split(string words) => words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    // ── The game's themes ─────────────────────────────────────────────────

    private sealed class Theme : WatchUi
    {
        private const int Light = 0, Dark = 1, DorkNet = 2, DorkNetLight = 3, // as in Options, and as saved
            SigningIn = -1,
            PlayersOwn = 0; // settings of the account; 1 is those of this PC

        private static readonly Rgba UnusableTool = Rgba.Parse("c3cbdc99");

        // The home page's backdrop, from top to bottom. It ends in the page's
        // own colour, PrimarySolid.
        private static readonly Dictionary<int, Rgba[]> Backdrops = new()
        {
            [Dark] = new[] { Rgba.Parse("4a3a2e"), Rgba.Parse("2f2a26"), Rgba.Parse("1f1e1d") },
            [DorkNet] = new[] { Rgba.Parse("0e3f54"), Rgba.Parse("0f2833"), Rgba.Parse("131418") },
            [DorkNetLight] = new[] { Rgba.Parse("6fc3e2"), Rgba.Parse("c3e6f3"), Rgba.Parse("f1f6f9") },
        };
        private readonly Dictionary<int, object> _backdrops = new();

        // Lighter than HomeButtonBase: some of the icons on them are nearly black.
        private static readonly Rgba DarkCard = Rgba.Parse("5c534d"), DorkNetCard = Rgba.Parse("4a5f6c");

        // List in the palette, the number of an entry, and what it leads to.
        private static readonly Dictionary<string, (string List, string Number, string? Inner)> Lists = new()
        {
            ["surface"] = ("backgroundColorPalettes", "backgroundColorPaletteType", null),
            ["text"] = ("foregroundColorPalettes", "foregroundColorPaletteType", null),
            ["button"] = ("buttonPalettes", "buttonPaletteType", "buttonPalette"),
            ["toggle"] = ("togglePalettes", "togglePaletteType", "togglePalette"),
            ["input"] = ("inputFieldPalettes", "inputFieldPaletteType", "inputFieldPalette"),
            ["dropdown"] = ("dropdownPalettes", "dropdownPaletteType", "dropdownPalette"),
            ["slider"] = ("sliderPalettes", "sliderPaletteType", "sliderPalette"),
            ["tiler"] = ("tilerPaletteItems", "tilerPaletteType", "tilerPalette"),
        };

        private readonly MethodInfo _config, _light, _setLight, _setDark, _clone, _settings, _loaded, _saved, _setTheme, _colorKeys, _setColorKeys, _find, _listeners, _repaint, _animated, _setAnimated, _setImageColor, _shading, _setShading;
        private readonly Type _titleType, _paletteType, _rootType, _keysType, _depthType, _surfaceType, _cardType, _shadingType;
        private readonly ConstructorInfo _newKey, _newGradient;
        private readonly FieldInfo[] _states;
        private object? _lightPalette, _darkPalette, _dorkNetPalette, _dorkNetLightPalette;
        private int _painted; // the theme the menus show

        public Theme(Func<string, Type?> resolve) : base(resolve)
        {
            var config = T("RRUI.ThemesConfig");
            _config = M(config, "get_Instance");
            _light = M(config, "get__light");
            _setLight = M(config, "set__light", "Palette");
            _setDark = M(config, "set__dark", "Palette");
            _paletteType = T("RRUI.Theme.Palette");
            var unityObject = T("UnityEngine.Object");
            _clone = M(unityObject, "Instantiate", "Object");
            var themes = T("BPBNFJELBCA");
            _settings = M(themes, "FNEOMKIMIBE");
            _loaded = M(T("GCIJEEDBMMC"), "OGMHHBCJNCJ", "CGPBNGPAHJH");
            _saved = M(themes, "HCFBALLGEFP");
            _setTheme = M(themes, "APBIADGFNKJ", "HFBAIDBDHAB");
            _find = M(unityObject, "FindObjectsOfType", "Type", "Boolean");
            _titleType = T("TitleScreenManager");
            _rootType = T("RRUI.Theme.PaletteTheme");
            _listeners = M(_rootType, "get_PaletteChangeEvent");
            _repaint = M(_rootType, "GANIGAGCJKE", "HFBAIDBDHAB"); // what it does when the setting changes
            _depthType = T("RRUI.Theme.DepthTheme");
            _animated = M(_depthType, "get_animateOnEnable");
            _setAnimated = M(_depthType, "set_animateOnEnable", "Boolean");
            _surfaceType = T("RRUI.Theme.SurfaceTheme");
            _cardType = T("UnityEngine.UI.Image");
            _setImageColor = M(_cardType, "set_color", "Color");
            var gradient = T("UnityEngine.Gradient");
            _newGradient = C(gradient);
            _shadingType = T("RRUI.UIGradient");
            _shading = M(_shadingType, "get_Gradient");
            _setShading = M(_shadingType, "set_Gradient", "Gradient");
            _colorKeys = M(gradient, "get_colorKeys");
            _setColorKeys = M(gradient, "set_colorKeys", "Il2CppStructArray`1");
            _keysType = ParameterType(_setColorKeys);
            _newKey = C(T("UnityEngine.GradientColorKey"), "Color", "Single");
            var block = T("UnityEngine.UI.ColorBlock");
            _states = new[] { "m_NormalColor", "m_HighlightedColor", "m_PressedColor", "m_DisabledColor", "m_SelectedColor" }.Select(n => F(block, n)).ToArray();
        }

        /// <summary>The player's setting. Changing it saves it and repaints
        /// what's open.</summary>
        public int Current
        {
            get => SignedIn && Convert.ToInt32(_saved.Invoke(null, null)) is var saved and (Dark or DorkNet or DorkNetLight) ? saved : Light;
            set
            {
                Prepare(value);
                KeepingPlaces(() => _setTheme.Invoke(null, new[] { Value(_setTheme, value) }));
                _painted = value;
            }
        }

        /// <summary>The theme the menus show now.</summary>
        public int Painted => _painted;

        /// <summary>For cards that have no theme; null when theirs is
        /// right.</summary>
        public Rgba? CardColor => _painted switch { Dark => DarkCard, DorkNet => DorkNetCard, _ => null };

        /// <summary>What the home page's backdrop should be; null for the
        /// game's own.</summary>
        public object? Backdrop
        {
            get
            {
                if (!Backdrops.TryGetValue(_painted, out var colors)) return null;
                if (!_backdrops.TryGetValue(_painted, out var made)) SetKeys(_backdrops[_painted] = made = _newGradient.Invoke(null), colors);
                return made;
            }
        }

        /// <summary>A copy of an image's gradient: a new one is written into
        /// the same object.</summary>
        public object Shading(object image)
        {
            var copy = _newGradient.Invoke(null);
            _setColorKeys.Invoke(copy, new[] { _colorKeys.Invoke(_shading.Invoke(Part(image, _shadingType), null), null) });
            return copy;
        }

        public void Shade(object image, object gradient) => _setShading.Invoke(Part(image, _shadingType), new[] { gradient });

        /// <summary>A home menu's cards that take no colour from the
        /// theme.</summary>
        public IEnumerable<object> PlainCards(object menu) =>
            PartsBelow(menu, _cardType).Where(i => Name(i) == "Icon - Base" && Part(i, _surfaceType) is null);

        /// <summary>Colours an image. Its own shading stays.</summary>
        public void Tint(object image, Rgba color) => _setImageColor.Invoke(image, new[] { Color(color) });

        /// <summary>Whether the player's settings have come from the
        /// server.</summary>
        private bool SignedIn =>
            _settings.Invoke(null, null) is { } settings && _loaded.Invoke(settings, new[] { Value(_loaded, PlayersOwn) }) is true;

        /// <summary>Gives the game its palettes; false while its themes
        /// aren't loaded.</summary>
        public bool Install(List<Style> dark, List<Style> dorkNet, List<Style> dorkNetLight)
        {
            if (_config.Invoke(null, null) is not { } config || IsNull(config)
                || _light.Invoke(config, null) is not { } light || IsNull(light)) return false;
            _darkPalette = Made(light, dark);
            _dorkNetPalette = Made(light, dorkNet);
            LightenUnusableTools(_darkPalette);
            LightenUnusableTools(_dorkNetPalette);
            _dorkNetLightPalette = Made(light, dorkNetLight);
            Keep(light); // the game may lose sight of it for a while
            _lightPalette = light;
            Prepare(Light);
            return true;
        }

        private object Made(object light, List<Style> styles)
        {
            var palette = As(_clone.Invoke(null, new[] { light })!, _paletteType);
            Keep(palette);
            foreach (var style in styles) Apply(palette, style);
            return palette;
        }

        /// <summary>The Maker Pen's tools keep their own colours, but one that
        /// can't be used is see-through with a dark icon, which only shows on
        /// a light page.</summary>
        private void LightenUnusableTools(object palette)
        {
            var tools = Get(palette, "makerPenToolPalettes");
            for (var i = 0; i < Count(tools); i++)
            {
                var button = Get(Get(Item(tools, i)!, "makerPenToolPalette"), "buttonPalette");
                var tints = Get(button, "foregroundTints"); // a copy, as it's a struct
                _states[3].SetValue(tints, Color(UnusableTool));
                Setter(button, "foregroundTints").Invoke(button, new[] { tints });
            }
        }

        /// <summary>Has the right palette in the light one's place. While
        /// signing in it's in both, as the player's setting may arrive before
        /// the last title page has closed.</summary>
        private void Prepare(int theme)
        {
            var config = _config.Invoke(null, null);
            _setLight.Invoke(config, new[] { theme switch { DorkNet => _dorkNetPalette, DorkNetLight or SigningIn => _dorkNetLightPalette, _ => _lightPalette } });
            _setDark.Invoke(config, new[] { theme == SigningIn ? _dorkNetLightPalette : _darkPalette });
        }

        /// <summary>Repaints everything if the setting changed without the
        /// game saying so, or the title screen came or went. It also has the
        /// pages for a new player (e-mail, birthday, name, first outfit),
        /// which come after signing in.</summary>
        public void CatchUp(bool titleShowing)
        {
            int theme;
            try { theme = titleShowing || !SignedIn ? SigningIn : Current; }
            catch (TargetInvocationException) { return; } // the game is still starting
            if (theme == _painted) return;
            Prepare(theme);
            _painted = theme;
            Mod.Log.Msg(theme == SigningIn ? "[dark] DorkNet Light until the first room" : $"[dark] the player's own theme: {theme}");
            KeepingPlaces(() =>
            {
                foreach (var root in Every(_rootType))
                    // No listeners: nothing in it has woken up, and it will read the setting then.
                    if (_listeners.Invoke(root, null) is not null) _repaint.Invoke(root, new[] { Value(_repaint, Light) }); // it looks up the palette itself
            });
        }

        /// <summary>The game's title screen; null once the player is in a
        /// room.</summary>
        public object? TitleScreen() => Every(_titleType).FirstOrDefault();

        /// <summary>The picture between two rooms is up.</summary>
        public bool Loading() => OldGame.Or("loading screen", false, () => Every(OldGame.Type("LoadingScreen")).Any(l => OldGame.Get(l, "IsVisible") is true));

        private List<object> Every(Type type)
        {
            var found = _find.Invoke(null, new object[] { Il2CppTypeOf(type), true });
            var all = new List<object>();
            for (var i = 0; i < Count(found); i++)
                if (Item(found, i) is { } part) all.Add(As(part, type));
            return all;
        }

        /// <summary>Repaints without moving anything. In VR a theme also has
        /// tabs and bars stand out from the page (DepthTheme), and applying
        /// one puts them back at the place and size they had when they first
        /// woke up. For most that was before the page laid them out: size 0,
        /// so all tabs vanished. Our themes have the light one's depths, so
        /// there is nothing to apply. Those that slide in when shown skip it,
        /// and we have them all pass for that.</summary>
        private void KeepingPlaces(Action repaint)
        {
            var still = Every(_depthType).Where(d => _animated.Invoke(d, null) is false).ToList();
            foreach (var d in still) _setAnimated.Invoke(d, new object[] { true });
            try { repaint(); }
            finally { foreach (var d in still) _setAnimated.Invoke(d, new object[] { false }); }
        }

        private void Apply(object palette, Style style)
        {
            var (list, number, inner) = Lists[style.Kind];
            var entries = Get(palette, list);
            object? entry = null;
            for (var i = 0; i < Count(entries) && entry is null; i++)
                if (Item(entries, i) is { } e && Convert.ToInt32(Get(e, number)) == style.Number) entry = e;
            if (entry is null) throw new MissingMemberException($"the light palette has no {style.Kind} {style.Number}");
            if (inner is not null) entry = Get(entry, inner);
            var p = style.Paints;
            switch (style.Kind)
            {
                case "surface":
                    Set(entry, "color", p[0].Gradient ? Rgba.White : p[0].From);
                    Shade(Get(entry, "gradient"), p[0].Gradient ? p[0] : new Paint(Rgba.White, Rgba.White, true));
                    break;
                case "text": Set(entry, "color", p[0].From); break;
                case "button": Apply(entry, style.Looks[0]); break;
                case "toggle":
                    Apply(Get(entry, "inactiveButtonPalette"), style.Looks[0]);
                    Apply(Get(entry, "activeButtonPalette"), style.Looks[1]);
                    break;
                case "input": Set(entry, p, "backgroundColor", "foregroundColor", "placeholderColor"); break;
                case "dropdown": Set(entry, p, "backgroundColor", "foregroundColor"); break;
                case "slider": Set(entry, p, "sliderColor", "fillColor", "handleColor", "textColor"); break;
                case "tiler": Set(entry, p, "tintColor", "backgroundColor"); break;
            }
        }

        /// <summary>The game multiplies a colour, a tint for each state and a
        /// gradient. We put all of it in the tint, or in the gradient.</summary>
        private void Apply(object button, Look? look)
        {
            if (look is null) return;
            Set(button, "backgroundColor", Rgba.White);
            Set(button, "foregroundColor", Rgba.White);
            Tint(button, "backgroundTints", look.Back);
            Tint(button, "foregroundTints", look.Front);
            var gradients = Get(button, "backgroundGradients");
            var names = new[] { "normalGradient", "highlightedGradient", "pressedGradient", "disabledGradient", "selectedGradient" };
            for (var i = 0; i < names.Length; i++)
            {
                var paint = look.Back[i == 4 ? 0 : i];
                Shade(Get(gradients, names[i]), paint.Gradient ? paint : new Paint(Rgba.White, Rgba.White, true));
            }
        }

        private void Tint(object button, string name, Paint[] paints)
        {
            var block = Get(button, name); // a copy, as it's a struct
            for (var i = 0; i < _states.Length; i++)
            {
                var paint = paints[i == 4 ? 0 : i];
                _states[i].SetValue(block, Color(paint.Gradient ? Rgba.White : paint.From));
            }
            Setter(button, name).Invoke(button, new[] { block });
        }

        private void Shade(object gradient, Paint paint) => SetKeys(gradient, paint.From, paint.To);

        /// <summary>Colours at equal distances.</summary>
        private void SetKeys(object gradient, params Rgba[] colors)
        {
            var keys = Activator.CreateInstance(_keysType, (long)colors.Length)!;
            var set = keys.GetType().GetMethod("set_Item", new[] { typeof(int), _newKey.DeclaringType! })!;
            for (var i = 0; i < colors.Length; i++)
                set.Invoke(keys, new[] { i, _newKey.Invoke(new[] { Color(colors[i]), i / (colors.Length - 1f) }) });
            _setColorKeys.Invoke(gradient, new[] { keys });
            if (Count(_colorKeys.Invoke(gradient, null)) != colors.Length) throw new InvalidOperationException("a gradient didn't take its colours");
        }

        private void Set(object on, Paint[] paints, params string[] names)
        {
            for (var i = 0; i < names.Length; i++) Set(on, names[i], paints[i].From);
        }

        private void Set(object on, string name, Rgba color) => Setter(on, name).Invoke(on, new[] { Color(color) });
        private object Color(Rgba c) => NewColor.Invoke(new object[] { c.R, c.G, c.B, c.A });

        private static MethodInfo Setter(object on, string name) =>
            Game.Method(on, "set_" + name) ?? throw new MissingMemberException($"no '{name}' to set");

        private static object Get(object on, string name) =>
            (Game.Method(on, "get_" + name) ?? throw new MissingMemberException($"no '{name}'")).Invoke(on, null)
            ?? throw new MissingMemberException($"'{name}' is empty");
    }
}
