// The login screen as it was until spring 2021, as an option: a dark stage in
// 3D with the logo in a spotlight, and the old blue and purple menu.
//
// The game's own title screen keeps running underneath. It decides which page
// is next, connects and logs in; ours shows that page in the old look and
// presses its buttons. Pages the old game didn't have (making an account,
// a new password, agreements, codes, updates) are shown as they are. When
// anything goes wrong in here the new screen comes back, so that logging in
// always works. In VR the new screen stays.
// (2023-03-21, scene TitleScreen: TitleScreenManager, TitleScreenFlowModel;
// pages by the names of their prefabs)
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace DorkNet.ClientMod;

internal static class OldLogin
{
    private const string Setting = "DorkNet.LoginScreen"; // with the game's own settings: 0 new, 1 old
    private const float LookSeconds = 0.1f, LaunchSeconds = 60;

    /// <summary>Which of our views goes with a page. Any other is shown as it is.</summary>
    private static readonly Dictionary<string, string> Views = new()
    {
        ["(TitleInitialBootScreen)"] = OldLoginMenu.Wait,
        ["(TitleLoadingScreen)"] = OldLoginMenu.Wait,
        ["(SwitchAccountLoadingScreen)"] = OldLoginMenu.Wait,
        ["(TitleScreenCachedAccount)"] = OldLoginMenu.Accounts,
        ["(TitleScreenNewAccount)"] = OldLoginMenu.Accounts,
        ["(SwitchAccount)"] = OldLoginMenu.Accounts,
        ["(Login)"] = OldLoginMenu.Login,
    };

    private static Screen? _screen;
    private static object? _started;
    private static OldWatchUi? _ui;
    private static bool _off;

    // The game opens its title screen anew for every other account, so these
    // outlive one.
    private const int Nobody = -1, Anyone = 0;
    private static int _launch = Nobody; // the account to go in with once it's logged in, or Anyone
    private static float _launchUntil;
    private static string _problem = ""; // what went wrong last, until something else is tried
    private static bool _codes; // the page with the code is open, or about to be
    private static bool _refused, _tried; // the server said no to what the player asked for
    private static List<OldLoginAccount> _accounts = new();

    public static bool CanPick => !_off;

    /// <summary>After GECEDJDONPB.KHFAJJOGODA, the variant of the game's test
    /// of signing in without a password. The page with the code shows it only
    /// in V2. That also changes other pages, so it is on only while this one
    /// is open.</summary>
    public static void CodeVariant_Postfix(ref string __result)
    {
        if (_codes && !_off) __result = "V2";
    }

    /// <summary>0 the game's own, 1 the old one. Counts from the next time
    /// the title screen opens.</summary>
    public static int Picked
    {
        get => Ui() is { } ui && (float)ui.ReadSetting.Invoke(null, new object[] { Setting, 0f })! > 0.5f ? 1 : 0;
        set
        {
            if (Ui() is not { } ui) return;
            ui.WriteSetting.Invoke(null, new object[] { Setting, value == 1 ? 1f : 0f });
            ui.SaveSettings.Invoke(null, null);
        }
    }

    /// <summary>Harmony postfix on TitleScreenManager.Start().</summary>
    public static void TitleStarted_Postfix(object __instance) => _started = __instance;

    /// <summary>Harmony postfix on LBNJFPOLCDL.OOMKEBAJBGC(answer), which
    /// words why the server refused a login or a new account. The game then
    /// opens its title screen anew and forgets it.</summary>
    public static void LoginRefused_Postfix(string __result)
    {
        if (string.IsNullOrWhiteSpace(__result)) return;
        (_problem, _launch) = (__result, Nobody);
        (_refused, _tried) = (_tried, false);
    }

    public static void Tick()
    {
        if (_off || (_started ?? (object?)_screen) is null) return;
        try
        {
            if (Ui() is not { } ui) return;
            if (_started is { } title)
            {
                // Its camera may come a little later than the title screen.
                if (Picked == 1 && ui.Alive(title) && Screen.Drawing(ui) is null) return;
                _started = null;
                _screen?.Remove();
                _screen = null;
                if (Picked == 1 && ui.Alive(title)) _screen = Screen.Make(ui, title);
                if (_screen is not null) Mod.Log.Msg("[login] the old login screen is on");
            }
            if (_screen?.Update(Plex.Now(ui)) != false) return;
            _screen.Remove();
            _screen = null;
        }
        catch (Exception ex) { TurnOff(ex); }
    }

    private static void TurnOff(Exception ex)
    {
        _off = true;
        while (ex is TargetInvocationException { InnerException: { } inner }) ex = inner;
        Mod.Log.Warning($"[login] back to the new login screen after an error: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
        try { _screen?.Remove(); }
        catch (Exception again) { Mod.Log.Warning($"[login] {again.Message}"); }
        _screen = null;
    }

    private static OldWatchUi? Ui()
    {
        if (_ui is not null) return _ui;
        var ui = new OldWatchUi(Mod.ResolveType);
        if (ui.Missing.Count == 0) { OldIcons.Ui ??= ui; return _ui = ui; }
        _off = true;
        Mod.Log.Warning($"[login] off: this game version lacks {string.Join(", ", ui.Missing)}");
        return null;
    }

    private sealed class Screen : IOldLogin
    {
        private readonly OldWatchUi _ui;
        private readonly object _title, _flow, _root, _browser, _surface, _router, _area, _hologram;
        private readonly OldModels _models;
        private readonly OldLoginRoom _room;
        private readonly OldBoard _board;
        private readonly OldLoginMenu _menu;
        private string _page = "";
        private bool _ours = true;
        private float _next, _now;
        private string _view = "";
        private float _changed; // when the menu began to change to that view
        private bool _opening = true;

        // How the menu opened, and how one page became the next: seconds,
        // width, height. (2021-04-09, animations of the menu's VisualRoot)
        private static readonly (float At, float X, float Y)[] Opens = { (0, .01f, .01f), (.056f, 1, .0457f), (.211f, 1.2f, 1.2f), (.422f, 1, 1) };
        private static readonly (float At, float X, float Y)[] Changes = { (0, 1, 1), (.044f, 1.05f, 1.1f), (.133f, 1, .5f), (.267f, 1, .5f), (.367f, 1.05f, 1.1f), (.411f, 1, 1) };
        private const float Swaps = .2f; // the next page is there when it is at its flattest

        /// <summary>The camera that draws the world. The canvas names another one, which is only there for pointing.</summary>
        public static object? Drawing(OldWatchUi ui)
        {
            if (OldGame.Static("UnityEngine.Camera", "get_main") is { } main && ui.Alive(main)) return main;
            return OldGame.Items(OldGame.Static("UnityEngine.Camera", "get_allCameras"))
                .Where(c => OldGame.Get(c, "cullingMask") is int and not 0 && OldGame.Get(c, "targetTexture") is null)
                .OrderByDescending(c => (float)OldGame.Get(c, "depth")!).FirstOrDefault();
        }

        public static Screen? Make(OldWatchUi ui, object title)
        {
            var canvas = OldGame.Get(title, "mainCanvas")!;
            var camera = Drawing(ui)!;
            if (OldGame.Static("UnityEngine.XR.XRSettings", "get_isDeviceActive") is true)
            {
                Mod.Log.Msg("[login] the old login screen is for flat screens; this is the new one");
                return null;
            }
            return new Screen(ui, title, canvas, camera);
        }

        private Screen(OldWatchUi ui, object title, object canvas, object camera)
        {
            (_ui, _title) = (ui, title);
            _flow = OldGame.Get(title, "flowModel")!;
            _root = ui.ComponentTransform.Invoke(canvas, null)!;
            _browser = ui.Part(_root, OldGame.Type("RRUI.Data.BrowserModel")) ?? throw new MissingMemberException("the title screen has no BrowserModel");
            (_surface, _router) = (ui.Find(_root, "Surface"), ui.Find(_root, "Surface/Mask/Content/Router"));
            _models = new OldModels(ui, _ => { }, _root);
            _room = new OldLoginRoom(ui, camera, layer: 0);
            try
            {
                // Before the pop-ups, so that those lie on top of it.
                _area = ui.NewNode(_root, "DorkNet old login");
                ui.PlaceBefore(_area, ui.Find(_root, "Overlay"));
                var parts = OldGame.Static("UnityEngine.Resources", "Load", "[eventsscreen]") is { } found && ui.Alive(found)
                    ? ui.TransformOf(OldGame.As(found, "UnityEngine.GameObject")) : throw new MissingMemberException("the game has no [eventsscreen]");
                _menu = new OldLoginMenu(this, new(
                    Eye: OldGameIcons.Picture(ui, "Unignore"), EyeShut: OldGameIcons.Picture(ui, "ignore"), Square: OldGameIcons.Picture(ui, "checkbox"),
                    Level: OnPage("[cheerscreen]", "UnityEngine.UI.Image", "sprite", "Player_Role_Icon_Guest"), NoPicture: NoPicture(),
                    Dot: OnPage("[eventsscreen]", "UnityEngine.UI.Image", "sprite", "pagedot"),
                    Back: ui.Find(ui.Child(parts, "BackButton")!, "ImageContainer/Icon"),
                    Before: ui.Find(parts, "PagingControls/PreviousButton/ImageContainer/Image"), Next: ui.Find(parts, "PagingControls/NextButton/ImageContainer/Image")));
                _hologram = _room.Hologram(_area, Convert.ToInt32(OldGame.Get(OldGame.Call(canvas, "get_gameObject")!, "layer")), OldLoginMenu.Width / OldLoginMenu.Height);
                Lay();
                _board = new OldBoard(ui, parts, _area, press => () =>
                {
                    try { press(); }
                    catch (Exception ex) { TurnOff(ex); }
                });
                _menu.Attach(_board, _ => { });
                _menu.Begin(OldLoginMenu.Wait);
                OldLoginRoom.Size(_area, 0, 0);
            }
            catch
            {
                Remove();
                throw;
            }
        }

        /// <summary>What someone without a picture had. The page of saved
        /// outfits brings it along, for its own use.</summary>
        private static object NoPicture()
        {
            const string page = "[savedoutfitsscreen]", name = "ProfileLogo";
            OldGame.Static("UnityEngine.Resources", "Load", page);
            foreach (var picture in OldGame.Items(OldGame.Static("UnityEngine.Resources", "FindObjectsOfTypeAll", Game.TypeOf(OldGame.Type("UnityEngine.Texture2D")))))
                if (OldGame.Get(picture, "name") as string == name) return OldGame.As(picture, "UnityEngine.Texture");
            throw new MissingMemberException($"{page} has no {name}");
        }

        /// <summary>One of the game's pictures, off an old page that shows it.</summary>
        private object OnPage(string page, string part, string what, string name)
        {
            var from = OldGame.Static("UnityEngine.Resources", "Load", page) ?? throw new MissingMemberException($"the game has no {page}");
            foreach (var shows in _ui.PartsIn(_ui.TransformOf(OldGame.As(from, "UnityEngine.GameObject")), OldGame.Type(part)))
                if (OldGame.Get(shows, what) is { } picture && _ui.Alive(picture) && OldGame.Get(picture, "name") as string == name) return picture;
            throw new MissingMemberException($"{page} has no {name}");
        }

        /// <summary>The lower half of the screen, below the logo. It was
        /// smaller on a flat screen, and hard to read.</summary>
        private void Lay()
        {
            const float high = .54f, up = .03f;
            var (_, height) = _ui.SizeOf(_root);
            var (w, h) = (height * high * OldLoginMenu.Width / OldLoginMenu.Height, height * high);
            _ui.Place(_area, new(.5f, 0), new(.5f, 0), new(.5f), new(0, height * up + h / 2), new(w, h));
            OldLoginRoom.Size(_hologram, w, h);
        }

        /// <summary>The menu's size on its way to a page.</summary>
        private void Move()
        {
            var (steps, at) = (_opening ? Opens : Changes, _now - _changed);
            var next = Array.FindIndex(steps, s => s.At > at);
            if (next <= 0)
            {
                OldLoginRoom.Size(_area, 1, 1);
                return;
            }
            var (a, b) = (steps[next - 1], steps[next]);
            var way = (at - a.At) / (b.At - a.At);
            way = way * way * (3 - 2 * way);
            OldLoginRoom.Size(_area, a.X + (b.X - a.X) * way, a.Y + (b.Y - a.Y) * way);
        }

        /// <summary>False when the title screen is gone.</summary>
        public bool Update(float now)
        {
            if (!_ui.Alive(_title) || !_ui.Alive(_root)) return false;
            _now = now;
            _room.Update(now);
            if (_view.Length > 0) Move();
            if (now < _next) return true;
            _next = now + LookSeconds;

            var page = _ui.Children(_router).Where(_ui.Showing).SelectMany(_ui.Children).Where(_ui.Showing).Select(_ui.Name).LastOrDefault(n => n.StartsWith('(')) ?? "";
            if (page.EndsWith("(Clone)", StringComparison.Ordinal)) page = page[..^7].TrimEnd();
            if (page.Length > 0 && page != _page)
            {
                Mod.Log.Msg($"[login] page {_page = page}");
                _codes = _page == "(TitleLoginWithAnotherDevice)";
                _switching = false;
            }
            var ours = Views.TryGetValue(_page, out var view) || _page.Length == 0;
            // A refusal is told on a page of its own, whose button starts
            // over. Ours starts over by itself and tells it with the
            // accounts; once, so that a login that can't work shows its page.
            if (_page == "(TitleConnectionError)" && _refused)
            {
                (_refused, _page) = (false, "");
                Do("Reboot");
                return true;
            }
            // It is told only for a moment before the title screen opens anew.
            if (WentWrong() is { Length: > 0 } problem) (_problem, _launch) = (problem, Nobody);
            if (view == OldLoginMenu.Accounts && GoesIn()) view = OldLoginMenu.Wait;
            if (view == OldLoginMenu.Accounts) _accounts = ReadAccounts();

            // The new page keeps working, too small to be seen or pressed.
            _ui.Scale(_surface, ours ? 0 : 1);
            if (ours != _ours) _ui.Show(_area, _ours = ours);
            if (!ours)
            {
                _view = "";
                return true;
            }
            if (_view != (view ??= OldLoginMenu.Wait))
            {
                _opening = _view.Length == 0;
                // Waiting is the accounts page too.
                if (_opening || OldLoginMenu.SamePage(_view, view) is false) _changed = now;
                _view = view;
            }
            if (_opening || now >= _changed + Swaps) _menu.Follow(_view);
            Lay();
            var height = _board.Fit();
            if (height > 0) _menu.Update(now, height);
            return true;
        }

        public void Remove()
        {
            if (_ui.Alive(_surface)) _ui.Scale(_surface, 1);
            if (_area is not null && _ui.Alive(_area)) _ui.Remove(_area);
            _models.Drop();
            _room.Remove();
        }

        /// <summary>Goes into the game with the account that was chosen, as
        /// soon as the title screen shows it.</summary>
        private bool GoesIn()
        {
            if (_launch == Nobody) return false;
            if (_now > _launchUntil)
            {
                _launch = Nobody;
                return false;
            }
            // The game has the picked account before it is done switching to it.
            if (_switching) return true;
            if (_page != "(TitleScreenCachedAccount)" || Mine is not { } mine || _launch != Anyone && mine.Id != _launch) return true;
            _launch = Nobody;
            Mod.Log.Msg("[login] into the game");
            Do("LaunchGameCachedAccount");
            return true;
        }

        /// <summary>The page that is open is still the one from before the
        /// switch to another account.</summary>
        private bool _switching;

        private void GoInWith(int account) => (_launch, _launchUntil, _problem, _tried) = (account, _now + LaunchSeconds, "", true);

        private void Do(string action, params object?[] with) => OldGame.Call(_flow, action, with);
        private string Says(string has, string what) => OldGame.Get(_flow, has) is true ? OldGame.Get(_flow, what) as string ?? "" : "";

        /// <summary>The account the title screen has ready.</summary>
        private OldPlayer? Mine => OldGame.Get(_flow, "LocalAccount") is { } account ? OldPlayers.From(account) : null;

        private List<OldLoginAccount> ReadAccounts()
        {
            var all = new List<OldLoginAccount>();
            void Add(int id, OldPlayer? player, string name, bool asks = false)
            {
                if (all.Any(a => a.Id == id)) return;
                all.Add(new(id, player?.Name ?? name, player?.Username ?? name, player?.Junior ?? false, player?.Picture, player is null ? 0 : LevelOf(id), asks));
            }
            if (Mine is { Id: > 0 } mine) Add((int)mine.Id, mine, "");
            foreach (var saved in OldGame.Items(OldGame.Get(_flow, "AllAvailableCachedAccounts")))
                Add(Convert.ToInt32(OldGame.Plain(OldGame.Call(saved, "ADDIBBGJMJO"))),
                    OldGame.Call(saved, "DOEJEEGOCPF") is { } account ? OldPlayers.From(account) : null,
                    OldGame.Plain(OldGame.Call(saved, "GPHEGGAAEPC")) as string ?? "",
                    OldGame.Call(saved, "NBNDKJHJGMH") is true);
            return all;
        }

        /// <summary>0 until it is known. Only someone who is logged in may ask.</summary>
        private int LevelOf(int id) => Mine is not { Id: > 0 } ? 0 : OldGame.Or("login: level", 0, () =>
        {
            // Of all it can load, only the level.
            var model = _models.Need("Account " + id, "RRUI.Data.AccountModel", it =>
                OldGame.Call(it, "Set", id, false, false, true, false, false, false, false, false, false, false, false));
            return model.Ready && model.Get("Progression") is { } to ? OldPeopleShared.Whole(OldGame.Call(to, "NCFDGELBANL")) : 0;
        });

        // ── What the menu asks for ──

        public IReadOnlyList<OldLoginAccount> Accounts => _accounts;
        public string Progress => OldGame.Get(_flow, "LoadingProgressStatus") as string ?? "";
        public bool LoggingIn => _launch != Nobody || _page == "(SwitchAccountLoadingScreen)";
        public string Problem => _problem;

        private string WentWrong() => new[] { Says("HasManualLoginError", "ManualLoginError"), Says("HasAccountCreationError", "AccountCreationError"),
            Says("HasAutoLoginError", "AutoLoginError"), Says("HasConnectionError", "ConnectionError") }.FirstOrDefault(p => p.Length > 0) ?? "";

        public void Choose(int account)
        {
            GoInWith(account);
            _switching = Mine?.Id != account || _page != "(TitleScreenCachedAccount)";
            if (_switching) Do("LoginToCachedAccountById", account);
        }

        public void OpenLogin()
        {
            _problem = "";
            Do("GoToLogin");
        }

        public void Login(string name, string password, bool remember)
        {
            GoInWith(Anyone);
            OldGame.Set(_flow, "ManualLoginUsername", name);
            OldGame.Set(_flow, "ManualLoginPassword", password);
            OldGame.Set(_flow, "ManualLoginRequirePassword", !remember);
            Do("ManuallyLogin");
        }

        public void Create()
        {
            (_problem, _tried) = ("", true);
            Do("CreateNewAccountThenGoToStartAccountCreationFlow");
        }
        public void UseCode()
        {
            _codes = true;
            Do("GoToLoginWithAnotherDevice");
        }
        public void Leave()
        {
            if (OldGame.Get(_browser, "CanGoBack") is true) OldGame.Call(_browser, "GoBack");
        }

        public void Secret(object field, bool hidden)
        {
            const int plain = 0, password = 7;
            OldGame.Set(field, "contentType", hidden ? password : plain);
            OldGame.Call(field, "ForceLabelUpdate");
        }
    }
}
