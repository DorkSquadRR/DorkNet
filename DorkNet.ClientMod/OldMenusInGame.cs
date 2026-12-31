// Our menus on the old watch, in place of the new-looking pages.
//
// The old watch opens every page it no longer has through one method each on
// RRUIRootScreen, ShowScreenAndGoTo... Each of those is patched: when the game
// runs with the old watch and we have that menu, it opens instead. Any other
// page, and a menu that broke, stays the game's own.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace DorkNet.ClientMod;

internal static class OldMenusInGame
{
    private const float LookSeconds = 0.25f;
    private const int TooMany = 5; // mistakes in one menu before the game's own page comes back
    private const int AtOnce = 5; // pages of one menu on top of each other: a friend of a friend of a friend

    /// <summary>The menus we have. Each is made the first time it opens.</summary>
    private static readonly Dictionary<string, Func<OldWatchUi, OldMenu>> Menus = new();

    /// <summary>The game's methods, the menu that replaces the page, and what
    /// it is opened with. Null: this one time, the game's own page.</summary>
    private static readonly Dictionary<string, (string Menu, Func<object?[], string?> Arg)> Pages = new()
    {
        ["ShowScreenAndGoToPlay"] = ("rooms", _ => ""),
        ["ShowScreenAndGoToPlayMenu"] = ("rooms", _ => ""),
        ["ShowScreenAndGoToPlayMenuSearch"] = ("rooms", a => "search:" + a[0]),
        ["ShowScreenAndGoToRoomDetails"] = ("room", a => $"{a[0]}"),
        ["ShowScreenAndGoToThisRoom"] = ("room", _ => ""),
        ["ShowScreenAndGoToProfile"] = ("profile", a => Other(a[0])),
        ["ShowScreenAndGotoOutfit"] = ("profile", a => Other(a[0], ":outfit")),
        ["ShowScreenAndGotoPortfolio"] = ("profile", a => Other(a[0], ":portfolio")),
        ["ShowScreenAndGotoWishlist"] = ("profile", a => Other(a[0], ":wishlist")),
        ["ShowScreenAndGoToMyProfile"] = ("me", _ => ""),
        ["ShowScreenAndGotoSubscriptions"] = ("me", _ => "subscriptions"),
        ["ShowScreenAndGoToCreateMenu"] = ("create", _ => ""),
        ["ShowScreenAndGoToSettings"] = ("settings", _ => ""),
        ["ShowScreenAndGoToNotificationsPreferences"] = ("settings", _ => "notifications"),
        ["ShowScreenAndGoToStore"] = ("store", _ => ""),
        ["ShowScreenAndGoToStoreTab"] = ("store", _ => ""),
        ["ShowScreenAndGoToStoreClothing"] = ("store", a => Convert.ToInt64(a[0]) is > 0 and var friend ? $"gift:{friend}" : "clothing"),
        ["ShowScreenAndGoToStoreDormSkins"] = ("store", _ => "skins"),
        ["ShowScreenAndGoToStoreItemSearch"] = ("store", a => "search:" + a[0]),
        ["ShowScreenAndGoToItemDetails"] = ("store", a => $"item:{a[0]}"),
        ["ShowScreenAndGoToTokenStore"] = ("store", _ => "tokens"),
        ["ShowScreenAndGoToStoreInventions"] = ("store", _ => "inventions"),
        ["ShowScreenAndGoToInventionDetails"] = ("creations", a => $"invention:{a[0]}"),
        ["ShowScreenAndGoToCustomAvatarItemFeaturedPage"] = ("store", _ => "community"),
        ["ShowScreenAndGoToCustomAvatarItemSearch"] = ("store", a => "search clothing:" + a[1]),
        ["ShowScreenAndGoToInventionSearch"] = ("store", a => a[2] is string { Length: > 0 } words ? "search inventions:" + words
            : OldGame.Items(a[0]).FirstOrDefault() is string tag ? "tag:" + tag.TrimStart('#') : "inventions"),
        ["ShowScreenAndGoToCustomAvatarItemStorePage"] = ("creations", a => $"clothing:{a[0]}"),
        ["ShowScreenAndGoToRRPlusSignUp"] = ("store", _ => "plus"),
        ["ShowScreenAndGoToFriendotronMain"] = ("store", _ => "friendotron"),
        ["ShowScreenAndGoToEvents"] = ("events", _ => ""),
        ["ShowScreenAndGoToEventsBrowser"] = ("events", _ => ""),
        ["ShowScreenAndGoToEventDetails"] = ("events", a => $"{a[0]}"),
        ["ShowScreenAndGoToPeople"] = ("people", _ => ""),
        ["ShowScreenAndGoToParty"] = ("people", _ => "party"),
        ["ShowScreenAndGoToNotifications"] = ("notifications", _ => ""),
        ["ShowScreenAndGoToBugReporting"] = ("report", _ => "bug"),
        ["ShowScreenAndGoToPlayerWarned"] = ("report", _ => "status"),
        ["ShowScreenAndGoToRoomConsumablesBackpack"] = ("backpack", _ => ""), // the rest of the backpack is still there on the old watch
        ["GoToChat"] = ("chat", a => a[0] is long chat ? $"{chat}" : ""),
        ["ShowScreenAndGoToClubs"] = ("clubs", _ => ""),
        ["ShowScreenAndGoToClubDetails"] = ("clubs", a => $"{a[0]}"),
        ["ShowScreenAndGoToAvatarCustomization"] = ("wardrobe", _ => ""),
        ["ShowScreenAndGoToHighestPriorityChallengesPage"] = ("challenges", _ => ""),
        ["ShowScreenAndGotoNewPlayerChallenges"] = ("challenges", _ => "new-player"),
        ["ShowScreenAndGotoProgressionEvents"] = ("challenges", _ => "event"),
        ["ShowScreenAndGotoKeepsakeEvents"] = ("challenges", _ => "event"),
        ["ShowScreenAndGoToReferralRewards"] = ("challenges", _ => "referral"),
        ["ShowScreenAndGoToEnterActionCode"] = ("codes", _ => ""),
        ["ShowScreenAndGoToRoomKeysBrowser"] = ("room-shop", a => $"{a[0]}"),
        ["ShowScreenAndGoToRoomCurrenciesBrowser"] = ("room-shop", a => $"{a[0]}:currency"),
        ["ShowScreenAndGoToRoomConsumablesBrowser"] = ("room-shop", a => $"{a[0]}:consumables"),
    };

    /// <summary>Where those of a player lead when it's me.</summary>
    private static readonly Dictionary<string, (string Menu, string Arg)> Mine = new()
    {
        ["ShowScreenAndGoToProfile"] = ("me", ""),
        ["ShowScreenAndGotoOutfit"] = ("me", ""),
        ["ShowScreenAndGotoPortfolio"] = ("me", "portfolio"),
        ["ShowScreenAndGotoWishlist"] = ("store", "wishlist"),
    };

    /// <summary>Another player's page; mine is a menu of its own.</summary>
    private static string? Other(object? id, string tab = "") => Convert.ToInt64(id) == OldPlayers.Me ? null : $"{id}{tab}";

    /// <summary>Pages the old watch still has, whose menu here does all they
    /// did and what came after them.</summary>
    private static readonly Dictionary<string, (string Menu, string Arg)> Old = new()
    {
        ["PeopleWatchUIFlow"] = ("people", ""),
        ["MessagesWatchUIFlow"] = ("notifications", ""),
        ["EventsScreen"] = ("events", ""),
    };

    /// <summary>Where a link leads as long as we don't have that menu: the
    /// game's method and its values. "id" and "guid" stand for what
    /// the link says; "clubs:" is for a link to one club, "store:item" for
    /// "item:12".</summary>
    private static readonly Dictionary<string, (string Method, object?[] With)> Instead = new()
    {
        ["rooms"] = ("ShowScreenAndGoToPlay", new object?[] { true }),
        ["room"] = ("ShowScreenAndGoToRoomDetails", new object?[] { "id", 0, true }),
        ["profile"] = ("ShowScreenAndGoToProfile", new object?[] { "id", true, false, false }),
        ["me"] = ("ShowScreenAndGoToMyProfile", new object?[] { true }),
        ["create"] = ("ShowScreenAndGoToCreateMenu", new object?[] { true }),
        ["settings"] = ("ShowScreenAndGoToSettings", new object?[] { true }),
        ["store"] = ("ShowScreenAndGoToStore", new object?[] { true }),
        ["store:item"] = ("ShowScreenAndGoToItemDetails", new object?[] { "id", true }),
        ["creations"] = ("ShowScreenAndGoToStoreInventions", Array.Empty<object?>()),
        ["creations:invention"] = ("ShowScreenAndGoToInventionDetails", new object?[] { "id", "", true }),
        ["creations:clothing"] = ("ShowScreenAndGoToCustomAvatarItemDetails", new object?[] { "guid", true, 0 }),
        ["clubs"] = ("ShowScreenAndGoToClubs", Array.Empty<object?>()),
        ["clubs:"] = ("ShowScreenAndGoToClubDetails", new object?[] { "id", true }),
        ["wardrobe"] = ("ShowScreenAndGoToAvatarCustomization", Array.Empty<object?>()),
        ["challenges"] = ("ShowScreenAndGoToHighestPriorityChallengesPage", Array.Empty<object?>()),
        ["events"] = ("ShowScreenAndGoToEvents", Array.Empty<object?>()),
        ["events:"] = ("ShowScreenAndGoToEventDetails", new object?[] { "id", true }),
        ["backpack"] = ("ShowScreenAndGoToBackpack", new object?[] { true }),
        ["people"] = ("ShowScreenAndGoToPeople", new object?[] { true }),
        ["notifications"] = ("ShowScreenAndGoToNotifications", new object?[] { true }),
        ["room-shop"] = ("ShowScreenAndGoToRoomKeysBrowser", new object?[] { "id" }),
        ["room-settings"] = ("ShowScreenAndGoToThisRoom", new object?[] { 0, true }),
        ["chat"] = ("GoToChat", new object?[] { 0, true, true }),
        ["codes"] = ("ShowScreenAndGoToEnterActionCode", Array.Empty<object?>()),
    };

    private sealed class Open
    {
        public OldMenuHost Host = null!; // it needs the presses, and they need this
    }

    /// <summary>The pages made for each menu. One that is still open further
    /// down keeps what it shows, so another opens on top of it.</summary>
    private static readonly Dictionary<string, List<Open>> Opened = new();
    private static readonly Dictionary<string, int> Failures = new();
    private static readonly HashSet<string> Broken = new();
    private static OldWatchUi? _ui;
    private static object? _theirs; // the game's RRUIRootScreen, once it was asked for something
    private static float _theirsPut = -1; // when that last went on the watch
    private static float _insteadAt = -1; // when one of ours last came instead of one of its pages
    private static (string Menu, Open Open)? _on; // the menu on show
    private static bool _off, _themselves;
    private static float _next, _nextHome;
    private static bool _newHome; // the game's new home page was on the old watch at the last look

    /// <summary>The page of the menu that is opening, drawing or handling a
    /// press; what the menu needs in the game goes in there.</summary>
    public static object? Page { get; private set; }

    /// <summary>Whether a link to this menu opens ours. For buttons that lead
    /// nowhere without it.</summary>
    public static bool Has(string menu) => Menus.ContainsKey(menu) && !Broken.Contains(menu);

    /// <summary>What a menu wants done every frame, also when none is open.
    /// It handles its own mistakes.</summary>
    public static Action? Always;

    /// <summary>Links of a menu that lead past it, straight to a page of the
    /// game's. Each says whether it did.</summary>
    public static readonly Dictionary<string, Func<object, string, bool>> Direct = new();

    /// <summary>One more of the game's methods that a menu replaces.</summary>
    public static void Lead(string method, string menu, Func<object?[], string?> arg) => Pages[method] = (menu, arg);

    /// <summary>Makes a menu known; its page is ours from then on.</summary>
    public static void Add(string name, Func<OldWatchUi, OldMenu> make) => Menus[name] = make;

    /// <summary>Takes over the pages we have menus for; false when there are
    /// none. Some of the game's methods come in several versions.</summary>
    public static bool Prepare(Action<MethodBase, string> patch)
    {
        OldPictures.Fetch = FetchPicture;
        OldMenus.Open = Follow;
        OldMenus.CloseWatch = () => OldGame.Or("closing the watch", 0, () =>
        {
            if (OldGame.Static("RecRoom.Core.WatchUI", "get_Local") is { } watch && OldGame.Call(watch, "get_WatchMenuProjector") is { } projector) OldGame.Call(projector, "AuthorityCloseMenu");
            return 0;
        });
        if (Mod.ResolveType("AGUI.StackedUI.RRUIRootScreen") is not { } screen) return false;
        var taken = screen.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => Pages.TryGetValue(m.Name, out var page) && Menus.ContainsKey(page.Menu)).ToList();
        foreach (var method in taken) patch(method, method.ReturnType == typeof(bool) ? nameof(Asked_Prefix) : nameof(Page_Prefix));
        // Every way to open a page ends in this one.
        if (taken.Count > 0) patch(OldGame.Type("RecRoom.Core.WatchUI").GetMethod("NIEBFJKOMLC", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            ?? throw new MissingMethodException("WatchUI.NIEBFJKOMLC"), nameof(Flow_Prefix));
        if (taken.Count > 0)
            foreach (var method in OldGame.Type("RRUI.Data.ToastListModel").GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m.Name == "AddMessageToast"))
                patch(method, nameof(Toast_Prefix));
        if (taken.Count > 0) Mod.Log.Msg($"[menus] on the old watch: {string.Join(", ", Menus.Keys)}");
        return taken.Count > 0;
    }

    /// <summary>Harmony prefix on each of them.</summary>
    public static bool Page_Prefix(object __instance, object[] __args, MethodBase __originalMethod)
    {
        _theirs = __instance;
        if (_off || _themselves || !SplitTests.OldWatch || !Pages.TryGetValue(__originalMethod.Name, out var page) || !Has(page.Menu)) return true;
        try
        {
            var shown = page.Arg(__args) is { } arg ? Show(page.Menu, arg)
                : Mine.TryGetValue(__originalMethod.Name, out var mine) && Has(mine.Menu) && Show(mine.Menu, mine.Arg);
            if (shown && Ui() is { } ui) _insteadAt = Plex.Now(ui);
            return !shown;
        }
        catch (Exception ex)
        {
            Failed(page.Menu, "opening", ex);
            return true;
        }
    }

    /// <summary>The same for those that say whether there is anything to
    /// show; the game only brings up the watch when there is.</summary>
    public static bool Asked_Prefix(object __instance, object[] __args, MethodBase __originalMethod, ref bool __result)
    {
        if (Page_Prefix(__instance, __args, __originalMethod)) return true;
        __result = true;
        return false;
    }

    /// <summary>Harmony prefix on the opening of any page.</summary>
    public static bool Flow_Prefix(object __0)
    {
        if (_off || !SplitTests.OldWatch) return true;
        var name = "";
        try
        {
            name = OldGame.Name(__0);
            if (name == "RRUIRootScreen" && Ui() is { } ui)
            {
                // Some say what it should show first and put it on the watch after that.
                if (!_themselves && _insteadAt == Plex.Now(ui)) return false;
                _theirsPut = Plex.Now(ui);
            }
            return _themselves || !Old.TryGetValue(name, out var page) || !Has(page.Menu) || !Show(page.Menu, page.Arg);
        }
        catch (Exception ex)
        {
            if (Old.TryGetValue(name, out var page)) Failed(page.Menu, "opening", ex);
            else Mod.Log.Warning($"[menus] a page of the game's: {Cause(ex)}");
            return true;
        }
    }

    /// <summary>Harmony prefix on the game's short messages: the ones for our
    /// menus are shown there.</summary>
    public static bool Toast_Prefix(object __instance, object[] __args)
    {
        try { return !OldModels.Heard(__instance, __args[0]); }
        catch (Exception ex)
        {
            Mod.Log.Warning($"[menus] a message got lost: {Cause(ex)}");
            return true;
        }
    }

    private static bool Show(string menu, string arg)
    {
        if (Ui() is not { } ui || ui.AnyWatch() is not { } watch) return false;
        if (!Opened.TryGetValue(menu, out var pages)) Opened[menu] = pages = new();
        pages.RemoveAll(p => !ui.Alive(p.Host.Node));
        var flow = OldGame.Type("WatchUIFlow");
        var open = pages.Find(p => OldGame.Call(watch, "IsFlowOnStack", ui.Part(p.Host.Node, flow)) is not true);
        if (open is null && pages.Count >= AtOnce) open = pages[0]; // back to the first one, with what was asked for
        if (open is null)
        {
            open = new Open();
            open.Host = new OldMenuHost(ui, watch, pages.Count == 0 ? menu : menu + (pages.Count + 1), Menus[menu](ui), press => () =>
            {
                try { On(open, press); }
                catch (Exception ex) { Failed(menu, "handling a press", ex); }
            });
            pages.Add(open);
            Mod.Log.Msg($"[menus] made \"{menu}\"{(pages.Count > 1 ? $", page {pages.Count}" : "")}");
        }
        TakeOff(ui, watch);
        Forget(watch);
        On(open, () => open.Host.Open(watch, arg));
        _next = 0;
        return true;
    }

    /// <summary>Many of the game's buttons put its new page on the watch first
    /// and then say what it should show. When that is ours, theirs goes again,
    /// or Back would lead there.</summary>
    private static void TakeOff(OldWatchUi ui, object watch)
    {
        if (_theirs is not { } theirs || _theirsPut != Plex.Now(ui) || OldGame.Call(watch, "PeekFlow") is not { } top || !WatchUi.Same(top, theirs)) return;
        _theirsPut = -1;
        // Without this it first goes back through what it showed before.
        OldGame.Set(theirs, "PoppingAllFlows", true);
        try { OldGame.Call(watch, "PopFlow"); }
        finally { OldGame.Set(theirs, "PoppingAllFlows", false); }
    }

    /// <summary>The game's new pages end in a home page of their own. Saving
    /// a photo brings that up behind the camera, and it then stays on the old
    /// watch in place of the old one, which is right under it.</summary>
    private static void NoNewHome(OldWatchUi ui)
    {
        var home = false;
        if (ui.AnyWatch() is { } watch && OldGame.Call(watch, "PeekFlow") is { } top && OldGame.Name(top) == "RRUIRootScreen")
        {
            var screen = Flow(watch, "AGUI.StackedUI.RRUIRootScreen");
            home = OldGame.Get(screen, "BrowserModel") is { } browser && OldGame.Get(browser, "Uri") is { } shown
                && OldGame.Call(shown, "JEBNAOILLLF", OldGame.Get(screen, "HomeUri")) is true;
            // Some buttons bring it up a moment before they say what it should show.
            if (home && _newHome)
            {
                OldGame.Set(screen, "PoppingAllFlows", true);
                try { OldGame.Call(watch, "PopFlow"); }
                finally { OldGame.Set(screen, "PoppingAllFlows", false); }
                Mod.Log.Msg("[menus] the game's new home page is off the old watch again");
                home = false;
            }
        }
        _newHome = home;
    }

    /// <summary>One of the game's new pages that was left with Home comes back
    /// over whatever the next Back leads to. This makes the game forget it.</summary>
    private static void Forget(object watch)
    {
        if (_theirs is not { } theirs) return;
        try
        {
            // Still further down: then Back does lead there.
            if (OldGame.Get(theirs, "BrowserModel") is null || OldGame.Call(watch, "IsFlowOnStack", theirs) is true) return;
            OldGame.Call(theirs, "ClearHistoryForActiveTab");
        }
        catch (Exception ex)
        {
            _theirs = null;
            Mod.Log.Warning($"[menus] an earlier page may come back: {Cause(ex)}");
        }
    }

    private static void On(Open open, Action act)
    {
        // A press may open another menu, which comes back here.
        var before = Page;
        Page = open.Host is { } host ? host.Node : null;
        try { act(); }
        finally { Page = before; }
    }

    /// <summary>A link in one of our menus.</summary>
    private static void Follow(string menu, string arg)
    {
        if (Direct.TryGetValue(menu, out var direct) && Has(menu) && Ui()?.AnyWatch() is { } on && direct(on, arg)) return;
        if (Has(menu) && Show(menu, arg)) return;
        var parts = arg.Split(':');
        var what = parts.Length > 1 && !long.TryParse(parts[0], out _) ? parts[0] : "";
        if (!(arg.Length > 0 && Instead.TryGetValue($"{menu}:{what}", out var page)) && !Instead.TryGetValue(menu, out page)) { Mod.Log.Warning($"[menus] nothing to open for \"{menu}\""); return; }
        long? id = parts.Select(p => long.TryParse(p, out var number) ? number : (long?)null).FirstOrDefault(n => n is not null);
        var with = page.With.Select(v => v switch { "id" => id, "guid" => OldGame.Static("Il2CppSystem.Guid", "Parse", parts[^1]), _ => v }).ToArray();
        if (page.With.Contains("id") && id is null) (page.Method, with) = ("ShowScreenAndGoToThisRoom", new object?[] { 0, true });
        Theirs(page.Method, with);
    }

    /// <summary>Opens one of the game's own new pages, on top of ours: a
    /// method of its RRUIRootScreen and what that takes.</summary>
    public static void Theirs(string method, params object?[] with)
    {
        if (Ui()?.AnyWatch() is not { } watch) return;
        _themselves = true;
        try { OldGame.Call(_theirs = Flow(watch, "AGUI.StackedUI.RRUIRootScreen"), method, with); }
        finally { _themselves = false; }
    }

    /// <summary>Tools in the backpack, by the game's own numbers.</summary>
    public const int MakerPen = 1, Customizer = 3;

    public static object? Backpack => OldGame.Static("Player", "get_LocalPlayerExists") is true && OldGame.Static("Player", "get_LocalPlayer") is { } me
        ? OldGame.Get(me, "Backpack") : null;

    /// <summary>Puts a tool from the backpack in the player's hand, or in front
    /// of them. False where it can't be used.</summary>
    public static bool TakeTool(int tool)
    {
        PutToolAway(tool); // one left lying around comes back first
        return Backpack is { } backpack && OldGame.Call(backpack, "UseTool", tool, false) is true;
    }

    public static void PutToolAway(int tool)
    {
        if (Backpack is { } backpack) OldGame.Call(backpack, "RecallTool", tool);
    }

    /// <summary>A page the game still has for the old watch. After pointing it
    /// at something, open it with PushFlow(page, null).</summary>
    public static object Flow(object watch, string type)
    {
        var find = watch.GetType().GetMethod("GetFlowByType", Type.EmptyTypes) ?? throw new MissingMethodException("GetFlowByType");
        return find.MakeGenericMethod(OldGame.Type(type)).Invoke(watch, null) ?? throw new InvalidOperationException($"the old watch has no {type}");
    }

    public static void Tick()
    {
        Always?.Invoke();
        if (_off || !SplitTests.OldWatch || Ui() is not { } ui) return;
        var now = Plex.Now(ui);
        if (now >= _nextHome)
        {
            _nextHome = now + LookSeconds;
            try { NoNewHome(ui); }
            catch (Exception ex)
            {
                _nextHome = float.MaxValue;
                Mod.Log.Warning($"[menus] the game's new home page may come up: {Cause(ex)}");
            }
        }
        if (Opened.Count == 0) return;
        try
        {
            if (now >= _next)
            {
                _next = now + LookSeconds;
                try { OldWaiting.Tick(now); }
                catch (Exception ex) { Mod.Log.Warning($"[menus] an answer got lost: {Cause(ex)}"); }
                var top = ui.OldWatch() is { } watch ? ui.Top(watch) : null;
                _on = null;
                foreach (var (name, pages) in Opened)
                    foreach (var open in pages)
                    {
                        if (!ui.Alive(open.Host.Node)) continue;
                        open.Host.Shown = top is not null && WatchUi.Same(top, open.Host.Node);
                        if (open.Host.Shown) _on = (name, open);
                    }
            }
        }
        catch (Exception ex)
        {
            _off = true;
            Mod.Log.Warning($"[menus] off: {Cause(ex)}");
            return;
        }
        if (_on is not { } on) return;
        // On the way to another room the game takes the watch away between two looks.
        if (!ui.Alive(on.Open.Host.Node)) { _on = null; return; }
        try { On(on.Open, () => on.Open.Host.Update(now)); }
        catch (Exception ex) { Failed(on.Menu, "drawing", ex); }
    }

    /// <summary>One mistake costs the view it is in; the menu is gone only
    /// when they keep coming.</summary>
    private static void Failed(string menu, string doing, Exception ex)
    {
        Mod.Log.Warning($"[menus] \"{menu}\": an error {doing}: {Cause(ex)}");
        Mod.Log.Warning($"[menus] {(ex.InnerException ?? ex).StackTrace?.Split('\n').FirstOrDefault()?.Trim()} / {ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains(nameof(OldMenu)))?.Trim()}");
        if (!Opened.TryGetValue(menu, out var pages) || pages.Count == 0) { Broken.Add(menu); return; }
        if ((Failures[menu] = Failures.GetValueOrDefault(menu) + 1) < TooMany) return;
        Broken.Add(menu);
        Mod.Log.Warning($"[menus] \"{menu}\" is off; the game's own page opens instead");
        foreach (var open in pages)
            if (_ui?.Alive(open.Host.Node) is true) open.Host.GiveUp();
    }

    private static string Cause(Exception ex)
    {
        while (ex is TargetInvocationException { InnerException: { } inner }) ex = inner;
        return $"{ex.GetType().Name}: {ex.Message}";
    }

    private static OldWatchUi? Ui()
    {
        if (_ui is not null || _off) return _ui;
        var ui = new OldWatchUi(Mod.ResolveType);
        if (ui.Missing.Count == 0) return _ui = ui;
        _off = true;
        Mod.Log.Warning($"[menus] off: this game version lacks {string.Join(", ", ui.Missing)}");
        return null;
    }

    /// <summary>JPEG or PNG. Of anything else the engine makes a red question mark.</summary>
    private static bool IsPicture(byte[]? content) =>
        content is [0xFF, 0xD8, ..] or [0x89, 0x50, 0x4E, 0x47, ..];

    /// <summary>A picture of the game's, by its name: rooms, profiles, photos.</summary>
    private static void FetchPicture(string name, Action<byte[]?> done)
    {
        if (Plex.HostOf("img") is not { } server) { done(null); return; }
        Web.Send(server + Uri.EscapeDataString(name), null, null, (status, content, _) => Plex.Later(() => done(status is >= 200 and < 300 && IsPicture(content) ? content : null)));
    }
}
