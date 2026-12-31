// Codes on the old watch: make one to share, or use one from someone else.
//
// The page that was here until 2021: "Create a Code" with a button for each
// kind and what it does below, and "Use a Code" with a field.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal enum OldCodesKind { Friend = 0, Referral = 1, Meetup = 2, Club = 3, Event = 4, Room = 5, Influencer = 6, Photo = 7 }

/// <summary>What came of using a code.</summary>
/// <param name="Text">What to tell about it; if it worked and there's nothing to tell, the menu opens at once.</param>
/// <param name="Menu">Where to see what it was for, or empty.</param>
internal sealed record OldCodesUsed(bool Worked, string Text, string Button = "", string Menu = "", string Arg = "");

/// <summary>One's own code, ready to share.</summary>
internal sealed record OldCodesOwn(string Code, OldCodesKind? Kind, string For = "");

internal interface IOldCodesData
{
    /// <summary>The game's own words about a kind of code.</summary>
    string About(OldCodesKind kind);
    /// <summary>Why this kind can't be made here and now, or null.</summary>
    string? WhyNot(OldCodesKind kind);
    /// <summary>Neither a code nor a problem: the game goes on by itself. For a
    /// meetup it asks its own questions and then shows the code.</summary>
    void Create(OldCodesKind kind, Action<OldCodesOwn?, string?> done);
    /// <summary>The code the game made last, or null.</summary>
    OldCodesOwn? Made(OldCodesKind? kind);

    /// <summary>The meetup code that worked last, to use again; or empty.</summary>
    string LastMeetup { get; }
    void Use(string code, Action<OldCodesUsed> done);

    /// <summary>What a code made on another page is for, or null if that isn't known.</summary>
    OldCodesOwn? Find(string code);
    /// <summary>Not for junior accounts.</summary>
    bool CanChat { get; }
    bool CanCopy { get; }
    /// <summary>Whether a link with this code leads anywhere.</summary>
    bool HasLink(string code);
    string? Copy(string code, bool link);
    string? SendToChat(string code);

    /// <summary>The menu is no longer on show.</summary>
    void Close();
}

internal sealed class OldCodesMenu : OldMenu
{
    private const float TabTall = 80;
    private const string Rule = "Codes only have letters and numbers, and no spaces.";
    private static readonly OldCodesKind[] First = { OldCodesKind.Club, OldCodesKind.Event, OldCodesKind.Meetup, OldCodesKind.Friend, OldCodesKind.Referral };
    private static readonly OldCodesKind[] All = First.Concat(new[] { OldCodesKind.Room, OldCodesKind.Photo, OldCodesKind.Influencer }).ToArray();

    private readonly IOldCodesData _data;
    private OldCodesKind? _kind;
    private OldCodesOwn? _own;
    private OldCodesUsed? _used;
    private bool _all, _busy;
    private int _asked;
    private string _tried = "", _given = "";

    public OldCodesMenu(IOldCodesData data) => _data = data;

    /// <param name="arg">create, "create:" and a kind (friend, referral, meetup,
    /// club, event, room, photo, influencer), "made:" and a kind for the code the
    /// game just made, "show:" and a code, a code to use; or nothing to type one in.</param>
    protected override string Start(string arg)
    {
        (_kind, _own, _used, _all, _busy, _tried) = (null, null, null, false, false, "");
        _asked++;
        if (arg == "create") return "create";
        if (arg == "referrals") arg = "create:referral"; // what the People menu calls it
        if (arg.StartsWith("create:", StringComparison.Ordinal) && Kind(arg[7..]) is { } kind)
        {
            (_kind, _all) = (kind, !First.Contains(kind));
            return "create";
        }
        if (arg.StartsWith("made:", StringComparison.Ordinal)) return "show:" + (_own = _data.Made(Kind(arg[5..])))?.Code;
        if (arg.StartsWith("show:", StringComparison.Ordinal)) return arg;
        B.SetField("code", _given = arg.Length > 0 ? arg : _data.LastMeetup);
        return "use";
    }

    protected override void Closed() => _data.Close();

    /// <summary>By name, or by the number the game has for it.</summary>
    private static OldCodesKind? Kind(string name) => Enum.TryParse<OldCodesKind>(name, true, out var kind) && Enum.IsDefined(kind) ? kind : null;

    protected override void Draw(Box all)
    {
        Title("Codes");
        if (View.StartsWith("show:", StringComparison.Ordinal)) { Show(all, View[5..]); return; }
        Tabs(all);
        var body = all.Below(TabTall, 24);
        if (View == "create") Create(body);
        else Use(body);
    }

    private void Tabs(Box all)
    {
        var row = all.Top(TabTall).Inset(60, 0);
        void Tab(int i, string name, string view) => B.Key("tab " + view, row.Part(i, 2, 60), name, () => Go(view), view == View ? OldPaint.Main : OldPaint.Go, 36);
        Tab(0, "Create a Code", "create");
        Tab(1, "Use a Code", "use");
    }

    // ── Create ──

    private static string Name(OldCodesKind kind) => kind.ToString();

    /// <summary>Clubs, events and photos are chosen on their own pages, which
    /// make the code too.</summary>
    private static (string Menu, string Text)? ChosenOn(OldCodesKind kind) => kind switch
    {
        OldCodesKind.Club => ("clubs", "Choose the club on the next page."),
        OldCodesKind.Event => ("events", "Choose the event on the next page."),
        OldCodesKind.Photo => ("photos", "Choose the photo on the next page."),
        _ => null,
    };

    private void Create(Box all)
    {
        var kinds = _all ? All : First;
        const float side = 200, across = 60, down = 30;
        var grid = all.Inset((all.W - 4 * side - 3 * across) / 2, 0).Top(2 * side + down);
        Box Spot(int i) => new(grid.X + i % 4 * (side + across), grid.Y + i / 4 * (side + down), side, side);
        for (var i = 0; i < kinds.Length; i++)
        {
            var kind = kinds[i];
            B.Key("kind " + Name(kind), Spot(i), Name(kind), () => _kind = kind, kind == _kind ? OldPaint.Main : OldPaint.Go, 32, icon: Icon(kind), stacked: true);
        }
        if (!_all) B.Key("show all", Spot(kinds.Length), "Show All", () => _all = true, OldPaint.Tool, 32, icon: OldIcons.More, stacked: true);

        var under = all.Below(grid.H, 20);
        var go = under.Foot(84);
        var text = under.Above(84, 16);
        var wide = go.Inset((go.W - 400) / 2, 0);
        if (_kind is not { } picked)
        {
            B.Word("info", text, "Choose a code type above!", 34, OldWatchUi.Align.Middle);
            B.Key("go", wide, "Go", () => { }, OldPaint.Main, 38, usable: false);
            return;
        }
        var why = _data.WhyNot(picked);
        var on = ChosenOn(picked);
        var says = why ?? _data.About(picked) + (on is { } page ? "\n" + page.Text : "");
        B.Word("info", text, says, 32, OldWatchUi.Align.Middle, wrap: true, shrink: 22, color: why is null ? OldPaint.White : OldPaint.Heading);
        if (picked == OldCodesKind.Referral) B.Key("rewards", go.End(330), "Referral Rewards", () => OldMenus.Open("challenges", "referral"), OldPaint.Go, 30);
        B.Key("go", wide, _busy ? "Making your code…" : "Go", () => Make(picked), OldPaint.Main, 38, usable: why is null && !_busy);
    }

    private void Make(OldCodesKind kind)
    {
        if (ChosenOn(kind) is { } on) { OldMenus.Open(on.Menu, ""); return; }
        _busy = true;
        var asked = ++_asked;
        _data.Create(kind, (own, problem) =>
        {
            if (asked != _asked) return;
            _busy = false;
            if (problem is not null) Say(problem);
            if (own is null) return;
            _own = own;
            if (View == "create") Enter("show:" + own.Code);
        });
    }

    private static object Icon(OldCodesKind kind) => kind switch
    {
        OldCodesKind.Club => OldIcons.Club,
        OldCodesKind.Event => Calendar,
        OldCodesKind.Meetup => OldIcons.People,
        OldCodesKind.Friend => OldIcons.Person,
        OldCodesKind.Referral => Gift,
        OldCodesKind.Room => OldIcons.Home,
        OldCodesKind.Photo => OldIcons.Camera,
        _ => OldIcons.Star,
    };

    private static object Calendar => OldIcons.Draw("codes calendar", (x, y) => OldIcons.Any(
        OldIcons.Less(OldIcons.Rect(x, y, .1, .18, .9, .9, .08), OldIcons.Rect(x, y, .2, .4, .8, .8, .02)),
        OldIcons.Rect(x, y, .26, .06, .36, .26), OldIcons.Rect(x, y, .64, .06, .74, .26), OldIcons.Rect(x, y, .54, .56, .72, .72)));

    internal static object Gift => OldIcons.Draw("codes gift", (x, y) => OldIcons.Any(
        OldIcons.Less(OldIcons.Any(OldIcons.Rect(x, y, .08, .3, .92, .46), OldIcons.Rect(x, y, .15, .52, .85, .92)), OldIcons.Rect(x, y, .46, .3, .54, .92, 0)),
        OldIcons.Ring(x, y, .37, .2, .1, .07), OldIcons.Ring(x, y, .63, .2, .1, .07)));

    // ── Use ──

    private void Use(Box all)
    {
        B.Word("description", all.Top(60), "Use a code below, or learn more in the Create tab", 36, OldWatchUi.Align.Middle, shrink: 24);
        var field = all.Below(60, 34).Top(120);
        var code = B.Field("code", field.Inset((field.W - 620) / 2, 0), "Enter code", _given).Trim();
        if (code != _tried) (_used, _tried) = (null, code);
        var wrong = code.Length > 0 && !code.All(char.IsLetterOrDigit);

        var submit = all.Below(214, 34).Top(120);
        B.Key("submit", submit.Inset((submit.W - 400) / 2, 0), "Submit", () => Submit(code), OldPaint.Main, 40, usable: code.Length > 0 && !wrong && !_busy);

        var rest = all.Below(368, 30);
        if (_used is not { } used)
        {
            B.Word("info", rest.Top(120), _busy ? "Checking your code…" : wrong ? Rule : "Do you have a code from a friend?\nIt should only have letters or numbers and no spaces.", 32, OldWatchUi.Align.Middle, wrap: true, shrink: 24, color: wrong ? OldPaint.Heading : OldPaint.White);
            return;
        }
        B.Word("info", rest.Top(150), used.Text, 36, OldWatchUi.Align.Middle, wrap: true, shrink: 24, color: used.Worked ? OldPaint.White : OldPaint.Heading);
        if (used.Button.Length > 0) B.Key("see", rest.Below(150, 16).Top(84).Inset((rest.W - 400) / 2, 0), used.Button, () => OldMenus.Open(used.Menu, used.Arg), OldPaint.Go);
    }

    private void Submit(string code)
    {
        (_busy, _used) = (true, null);
        var asked = ++_asked;
        _data.Use(code, used =>
        {
            if (asked != _asked) return;
            (_busy, _used) = (false, used);
            if (used is { Worked: true, Text: "" }) OldMenus.Open(used.Menu, used.Arg);
        });
    }

    // ── One's own ──

    private void Show(Box all, string code)
    {
        if (code.Length == 0) { Middle(all, "There's no code to show. Go back and make a new one."); return; }
        var own = (_own?.Code == code ? _own : _data.Find(code)) ?? new OldCodesOwn(code, null);
        Title(own.Kind is { } kind ? $"{Name(kind)} Code" : "Code");
        var body = all.Inset(100, 0);
        if (own.For.Length > 0) B.Word("for", body.Top(60), own.For, 40, OldWatchUi.Align.Middle, shrink: 24);
        var plate = body.Below(60, 14).Top(210);
        B.Panel("plate", plate);
        B.Word("own code", plate.Inset(30, 20), own.Code, 110, OldWatchUi.Align.Middle, shrink: 40);
        B.Word("about", body.Below(284, 20).Top(190), own.Kind is { } what ? _data.About(what) : "It's More Fun with Friends", 32, OldWatchUi.Align.Middle, wrap: true, shrink: 22);

        var keys = new List<(string Id, string Name, Action Press, int Color)>();
        if (_data.CanCopy) keys.Add(("copy", "Copy Code", () => Say(_data.Copy(code, false) ?? "Code copied."), OldPaint.Main));
        if (_data.CanCopy && _data.HasLink(code)) keys.Add(("copy link", "Copy Link", () => Say(_data.Copy(code, true) ?? "Link copied."), OldPaint.Tool));
        if (_data.CanChat) keys.Add(("chat", "Send to Chat", () => { if (_data.SendToChat(code) is { } problem) Say(problem); }, OldPaint.Tool));
        var row = body.Below(494, 20).Top(96);
        row = row.Inset((row.W - keys.Count * 380 + 20) / 2, 0);
        for (var i = 0; i < keys.Count; i++) B.Key(keys[i].Id, row.Part(i, keys.Count, 20), keys[i].Name, keys[i].Press, keys[i].Color);
    }
}
