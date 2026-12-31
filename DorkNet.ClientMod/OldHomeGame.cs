// What "More" shows, and the button that opens it on the game's own home page.
using System;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed class OldHomeGame : IOldHomeData
{
    private const int OnlineFriends = 10, ByName = 8; // the game's list of players

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly OldReading<News> _news = new(1);
    private bool _told;

    /// <summary>What waits, read together.</summary>
    private sealed record News(OldPlayer? Me, int Requests, int Notifications, int Chats, int? Online, int Party, bool CanSwitch, bool CanQuit);

    private OldHomeGame(OldWatchUi ui)
    {
        _ui = ui;
        _models = new(ui, _ => { });
    }

    /// <summary>Switches the menu and its button on; before OldMenusInGame.Prepare.</summary>
    public static void Register()
    {
        OldMenusInGame.Add("home", ui => new OldHomeMenu(new OldHomeGame(ui)));
        OldMoreButton.Wanted = true;
        OldMenusInGame.Always += OldMoreButton.Tick;
    }

    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("home: " + what, otherwise, read);

    private News Now => _news.Get(Plex.Now(_ui), () =>
    {
        int Count(string what) => Or(what, 0, () =>
            _models.Need("Notifications", "RRUI.Data.NotificationModel", _ => { }) is { Ready: true } model ? OldPeopleShared.Whole(model.Get(what)) : 0);
        bool May(string what) => Or(what, false, () => Session().Is(what));
        var news = new News(Or("me", null, () => OldPlayers.Find(OldPlayers.Me)), Count("UnreadFriendRequestCount"), Count("UnreadNotificationCountIgnoringFriendRequests"),
            Count("UnreadChatThreadsCount"), Or("friends online", null, Online), Or("party", 0, InParty), May("CanLogout"), May("CanQuit"));
        if (!_told && news.Online is { } online)
        {
            _told = true;
            Mod.Log.Msg($"[menus] home: {online} friends online, {news.Requests} requests, {news.Notifications} notifications, {news.Chats} chats; switch account {news.CanSwitch}, quit {news.CanQuit}");
        }
        return news;
    })!;

    private OldModel Session() => _models.Need("Session", "RRUI.Data.SessionModel", _ => { });

    private int? Online() => OldPeopleShared.Accounts(_models, "Online", OnlineFriends, ByName) is var friends && friends.Ready ? friends.Shown()?.Count : friends.Failed ? 0 : null;

    /// <summary>With me; 0 when I'm not in one.</summary>
    private static int InParty() => OldPeopleShared.Party() is { } party && OldGame.Get(party, "IsInParty") is true ? OldPeopleShared.Whole(OldGame.Get(party, "PartySize")) : 0;

    public string Name => Now.Me?.Name ?? "";
    public string Username => Now.Me?.Username ?? "";
    public string? Picture => Now.Me?.Picture;
    public bool Junior => Now.Me?.Junior == true;
    public int FriendRequests => Now.Requests;
    public int Notifications => Now.Notifications;
    public int Chats => Now.Chats;
    public int? FriendsOnline => Now.Online;
    public int PartySize => Now.Party;
    public bool CanSwitchAccount => Now.CanSwitch;
    public bool CanQuit => Now.CanQuit;

    // Both of the model's own methods ask in a dialog of the new look first.
    // These are what it does after a yes.
    public void SwitchAccount() => OldPeopleShared.Attempt("home", _ => { }, () =>
        OldGame.Call(OldGame.Static("RRUI.Data.SessionModel+__c", "get___9")!, "_Logout_b__35_0"));

    public void Quit() => OldPeopleShared.Attempt("home", _ => { }, () => OldGame.Call(Session().It, "KDIIEGECPBJ"));

    public void Close()
    {
        _models.Drop();
        _news.Again();
    }
}

/// <summary>"More", last in the grid of the old home page. Made the way the
/// Videos button is, and it follows the same rule for a fourth row.</summary>
internal static class OldMoreButton
{
    private const float LookSeconds = 0.25f;
    private const int Fits = 12; // four in a row, three rows
    private const int More = 5; // in a row, when there are more
    private const int Narrow = 20, Wide = 150; // left and right of them
    private const int TooMany = 5;

    public static bool Wanted;

    private static OldWatchUi? _ui;
    private static object? _button;
    private static bool? _narrow;
    private static int _failures;
    private static float _next;

    /// <summary>Called every frame by OldMenusInGame.</summary>
    public static void Tick()
    {
        if (!Wanted || !SplitTests.OldWatch) return;
        try
        {
            if (_ui is null)
            {
                var ui = new OldWatchUi(Mod.ResolveType);
                if (ui.Missing.Count > 0) { Wanted = false; return; }
                _ui = ui;
            }
            var now = Plex.Now(_ui);
            if (now < _next) return;
            _next = now + LookSeconds;
            if (_ui.OldWatch() is { } watch && _ui.Top(watch) is { } top && _ui.IsHome(top)) Update(_ui, top);
        }
        catch (Exception ex)
        {
            if (++_failures == TooMany) Wanted = false;
            Mod.Log.Warning($"[menus] the More button: {ex.GetType().Name}: {(ex.InnerException ?? ex).Message}{(Wanted ? "" : "; it's off")}");
        }
    }

    private static (object Grid, object? Constraint, object? Count, object? Spacing)? _was;

    /// <summary>The grid keeps to four in a row; a fifth needs less space between them.</summary>
    private static void Columns(OldWatchUi ui, object node, bool narrow)
    {
        const int fixedColumns = 1;
        var grid = ui.Part(node, OldGame.Type("UnityEngine.UI.GridLayoutGroup"));
        if (grid is null) return;
        if (_was is not { } was || !WatchUi.Same(was.Grid, node))
            _was = was = (node, OldGame.Get(grid, "constraint"), OldGame.Get(grid, "constraintCount"), OldGame.Get(grid, "spacing"));
        if (!narrow)
        {
            foreach (var (name, value) in new[] { ("constraint", was.Constraint), ("constraintCount", was.Count), ("spacing", was.Spacing) }) OldGame.Set(grid, name, value);
            return;
        }
        static float Side(object? of, string name) => Convert.ToSingle(of!.GetType().GetField(name)!.GetValue(of));
        var (cell, width) = (Side(OldGame.Get(grid, "cellSize"), "x"), ui.SizeOf(node).Width);
        var (across, down) = (Side(was.Spacing, "x"), Side(was.Spacing, "y"));
        var between = Math.Min(across, (width - 2 * Narrow - More * cell) / (More - 1));
        OldGame.Set(grid, "constraint", fixedColumns);
        OldGame.Set(grid, "constraintCount", More);
        OldGame.Set(grid, "spacing", Activator.CreateInstance(was.Spacing!.GetType(), between, down));
        Mod.Log.Msg($"[menus] home page: {More} in a row, was {was.Constraint} {was.Count}; {cell} wide, {between:0} between (was {across}), in {width}");
    }

    private static void Update(OldWatchUi ui, object home)
    {
        OldIcons.Ui ??= ui;
        var grid = ui.Find(home, "ButtonGrid");
        if (!ui.Alive(_button))
        {
            // One that opens a page. What it shows when pointed at is about that page.
            _button = ui.Copy(ui.Find(grid, "BackpackButton"), grid, "DorkNetMoreButton", null, "Tooltip");
            ui.Click(_button, () => OldPeopleShared.Attempt("the More button", _ => { }, () => OldMenus.Open("home", "")));
            ui.Icon(ui.Find(_button, "Icon"), OldIcons.Draw("more", (x, y) =>
                OldIcons.Any(OldIcons.Disc(x, y, .18, .5, .12), OldIcons.Disc(x, y, .5, .5, .12), OldIcons.Disc(x, y, .82, .5, .12))));
            ui.Text(ui.Find(_button, "LabelText"), "More");
            _narrow = null;
            Mod.Log.Msg("[menus] More button added to the old watch's home page");
        }
        ui.Show(_button!, OldMenusInGame.Has("home"));
        ui.ToFront(_button!); // last, also after a button that came later
        var narrow = ui.Children(grid).Count(b => ui.ActiveInScene.Invoke(ui.Go(b), null) is true) > Fits;
        if (narrow == _narrow || _narrow is null && !narrow) return;
        _narrow = narrow;
        var side = narrow ? Narrow : Wide;
        ui.Pad(grid, side, side, 0, 0);
        Columns(ui, grid, narrow);
    }
}
