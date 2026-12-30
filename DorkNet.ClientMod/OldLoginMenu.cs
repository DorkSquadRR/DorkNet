// The old login screen's menu, as it was: choose an account, and log in.
// Everything is where the old game had it, on its page of 1280 by 960.
// The pages it didn't have (making an account, a new password, agreements,
// codes) stay the game's own; OldLogin shows those instead.
// (2021-04-09, resources [AccountSelectionScreen], [LoginDialogScreen],
// [AccountSelectionButton3D])
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace DorkNet.ClientMod;

/// <summary>An account this computer knows.</summary>
/// <param name="Level">0 if it isn't known.</param>
internal sealed record OldLoginAccount(int Id, string Name, string Username, bool Junior, string? Picture, int Level, bool AsksPassword);

/// <summary>The game's own pictures on the menu. The last three are nodes:
/// some of those are turned.</summary>
internal sealed record OldLoginPictures(object Eye, object EyeShut, object Square, object Level, object NoPicture, object Dot, object Back, object Before, object Next);

/// <summary>What the menu needs of the title screen.</summary>
internal interface IOldLogin
{
    IReadOnlyList<OldLoginAccount> Accounts { get; }
    /// <summary>What it is loading, or "".</summary>
    string Progress { get; }
    bool LoggingIn { get; }
    /// <summary>What went wrong, or "".</summary>
    string Problem { get; }
    void Choose(int account);
    void OpenLogin();
    void Login(string name, string password, bool remember);
    void Create();
    void UseCode();
    void Leave();
    void Secret(object field, bool hidden);
}

internal sealed class OldLoginMenu : OldMenu
{
    public const string Wait = "wait", Accounts = "accounts", Login = "login";
    public const float Width = OldBoard.Width, Height = 960;

    private const int Columns = 2, PerPage = 6;
    // The old buttons' colors.
    private const int Purple = 0x6900C1, Blue = 0x00B6FF, HeaderBlue = 0x0086FF, Pink = 0xFF77FD, Red = 0xFF0000;

    private readonly IOldLogin _title;
    private readonly OldLoginPictures _draw;
    private bool _show, _hiddenNow, _remember = true;
    private string _name = ""; // whose password is asked for, until it's in the field
    private int _page;

    public OldLoginMenu(IOldLogin title, OldLoginPictures draw) => (_title, _draw) = (title, draw);

    protected override string Start(string arg) => arg;

    /// <summary>While it waits, the accounts page stays.</summary>
    public static bool SamePage(string a, string b) => (a == Login) == (b == Login);

    /// <summary>What the game's own page is about; ours follows it.</summary>
    public void Follow(string view)
    {
        if (view == View) return;
        if (view == Login) _show = false;
        Go(view);
    }

    protected override void Draw(Box all)
    {
        if (View == Login) DrawLogin();
        else DrawAccounts(ready: View == Accounts);
    }

    private void Heading(string text) => B.Word("heading", new(40, 15, 940, 100), text, 64, shrink: 40);

    /// <param name="ready">Its buttons can be pressed.</param>
    private void DrawAccounts(bool ready)
    {
        Heading("Select an account");
        void Button(string id, float middle, string text, Action press, bool wrap = false, bool marks = false) =>
            B.Key(id, new(middle - 150, 140, 300, 90), text, press, Purple, 35, usable: ready, wrap: wrap, marks: marks);
        Button("log in", 250, "Login", _title.OpenLogin);
        Button("create", 640, "Create\nAccount", _title.Create, wrap: true);
        Button("code", 1030, "Use Code  <sprite index=39>", _title.UseCode, marks: true);

        var accounts = _title.Accounts;
        var pages = Math.Max(1, (accounts.Count + PerPage - 1) / PerPage);
        _page = Math.Clamp(_page, 0, pages - 1);
        var shown = accounts.Skip(_page * PerPage).Take(PerPage).ToList();
        for (var i = 0; i < shown.Count; i++) DrawAccount(i, new(100 + i % Columns * 600, 275 + i / Columns * 180, 500, 150), shown[i], ready);

        if (accounts.Count == 0)
        {
            if (!ready) B.Word("connecting", new(100, 455, 1080, 150), "Trying to connect to DorkNet...", 50, OldWatchUi.Align.Middle, shrink: 30);
        }
        else if (accounts.Count < 3)
            B.Word("reminder", new(120, 470, 1040, 290), "Don't share your Rec Room account!\n\nIf someone else wants to play,\nhave them create a new account.", 50, OldWatchUi.Align.Middle, wrap: true, shrink: 40);

        var says = ready || _title.Problem.Length > 0 ? _title.Problem : accounts.Count == 0 ? "" : _title.LoggingIn ? "Logging in..." : _title.Progress;
        // Between the arrows, in place of the dots: there is no room under the third row.
        if (says.Length > 0) B.Word("info", new(230, 800, 820, 105), says, 36, OldWatchUi.Align.Middle, wrap: true, shrink: 24);

        if (pages == 1) return;
        var (before, next) = (new Box(100, 840, 120, 90), new Box(1060, 840, 120, 90));
        B.Key("accounts before", before, "", () => _page--, Purple, usable: _page > 0);
        B.CopyOn("accounts before", "arrow", before, _draw.Before);
        B.Key("accounts after", next, "", () => _page++, Purple, usable: _page < pages - 1);
        B.CopyOn("accounts after", "arrow", next, _draw.Next);
        if (says.Length > 0) return;
        if (pages > 12) B.Word("accounts page", new(440, 860, 400, 50), $"{_page + 1} / {pages}", 35, OldWatchUi.Align.Middle);
        else
            for (var i = 0; i < pages; i++)
                B.Icon($"dot {i}", new(640 + (i - (pages - 1) / 2f) * 50 - 21, 864, 43, 43), _draw.Dot, i == _page ? OldPaint.White : 0x707070);
    }

    private void DrawAccount(int i, Box at, OldLoginAccount account, bool ready)
    {
        var id = $"account {i}";
        var key = account.Picture is null ? id + " without a picture" : id;
        void Pick()
        {
            if (!ready) return;
            if (account is { AsksPassword: true, Username.Length: > 0 })
            {
                _name = account.Username;
                _title.OpenLogin();
            }
            else _title.Choose(account.Id);
        }
        B.Plate(id + " panel", at, Pink, 20, Pick);
        if (account.Picture is { } picture) B.Tile(key, at.Left(150), picture, "", Pick, ready, Blue);
        else B.Key(key, at.Left(150), "", Pick, Blue, usable: ready);
        if (account.Picture is null) B.PictureOn(key, "no picture", _draw.NoPicture);
        if (account.Junior)
        {
            var corner = new Box(at.X + 100, at.Y, 50, 50);
            B.IconOn(key, "junior", corner, B.Rounded(50, 50, 8), Red);
            B.WordOn(key, "junior text", corner, "Jr", 40);
        }
        var left = at.X + 170;
        if (account.Level > 0)
        {
            var badge = new Box(left, at.Y + 20, 50, 50);
            B.Icon(id + " badge", badge, _draw.Level);
            B.Word(id + " level", badge, $"{account.Level}", 30, OldWatchUi.Align.Middle, shrink: 18);
            left += 60;
        }
        B.Word(id + " name", new(left, at.Y + 10, at.Right - 10 - left, 70), account.Name, 35, shrink: 20);
        B.Word(id + " username", new(at.X + 170, at.Y + 80, 320, 70), account.Username.Length > 0 ? "@" + account.Username : "", 35, shrink: 20);
        B.LetThrough(id + " badge", id + " level", id + " name", id + " username");
    }

    private void DrawLogin()
    {
        Heading("Log in");
        var back = new Box(1090, 15, 150, 100);
        B.Key("back", back, "", _title.Leave, Purple);
        B.CopyOn("back", "arrow", back, _draw.Back);

        B.Word("name label", new(150, 130, 980, 100), "Email or Rec Room Username", 50, shrink: 30);
        var name = B.Field("name", new(150, 235, 980, 100), "", limit: 100).Trim();
        if (_name.Length > 0)
        {
            B.SetField("name", name = _name);
            _name = "";
        }
        B.Word("password label", new(150, 345, 980, 136), "Rec Room Password", 50, shrink: 30);
        var password = B.Field("password", new(150, 499, 824, 100), "", limit: 100);
        if (_hiddenNow == _show) _title.Secret(B.Control("password"), _hiddenNow = !_show);
        B.Key("show", new(1077, 499, 103, 100), "", () => _show = !_show, HeaderBlue, icon: _show ? _draw.EyeShut : _draw.Eye, iconSize: new(95, 95));

        // The check mark comes and goes, so there is a button for each.
        var (box, boxSize) = (new Box(135, 689, 100, 100), new Vector2(100, 100));
        if (_remember)
        {
            B.Key("remember on", box, "", () => _remember = false, Purple, icon: _draw.Square, iconSize: boxSize);
            B.IconOn("remember on", "check", new(box.X + 22, box.Y + 20, 56, 56), OldIcons.Check);
        }
        else B.Key("remember off", box, "", () => _remember = true, Purple, icon: _draw.Square, iconSize: boxSize);
        B.Word("remember text", new(270, 689, 575, 100), "Remember password", 50, shrink: 30);
        B.Key("submit", new(880, 689, 300, 100), "Submit", () => _title.Login(name, password, _remember), Purple, 45, usable: name.Length > 0 && password.Length > 0);

        var problem = _title.Problem;
        if (problem.Length > 0) B.Word("login problem", new(100, 800, 1080, 110), problem, 40, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
    }
}
