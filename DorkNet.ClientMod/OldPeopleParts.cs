// What the People, Notifications, More and Report pages have in common: the
// arrows below a grid, picking an order, and icons.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

internal abstract class OldPeopleLook : OldMenu
{
    protected const float TabTall = 62, Foot = 70;
    protected const string Loading = "Loading…";
    /// <summary>A button that only tells why it can't be used now.</summary>
    protected const int NotNow = 0x4F5A78;

    private readonly Dictionary<string, int> _turned = new();

    /// <summary>The arrows of the old grids, at both ends below them, with the
    /// page in between; which page it is, from 0.</summary>
    protected int Turn(string id, Box row, int count, int perPage)
    {
        var pages = Math.Max(1, (count + perPage - 1) / perPage);
        var key = View + " " + id;
        var page = Math.Clamp(_turned.GetValueOrDefault(key), 0, pages - 1);
        if (pages == 1) return 0;
        if (page > 0) B.Key(id + " back", row.Left(120), "", () => _turned[key] = page - 1, OldPaint.Go, icon: OldIcons.Left);
        if (page < pages - 1) B.Key(id + " next", row.End(120), "", () => _turned[key] = page + 1, OldPaint.Go, icon: OldIcons.Right);
        B.Word(id + " page", row.Inset(148, 0), $"{page + 1} of {pages}", 30, OldWatchUi.Align.Middle, shrink: 20);
        return page;
    }

    protected void ToStart(string id) => _turned.Remove(View + " " + id);
    protected void ForgetPages() => _turned.Clear();

    /// <summary>A list of choices, the picked one orange.</summary>
    protected void Pick(Box all, string title, IReadOnlyList<string> names, int picked, Action<int> pick)
    {
        Title(title);
        var columns = names.Count > 6 ? 2 : 1;
        var rows = (names.Count + columns - 1) / columns;
        const float tall = 80;
        var area = all.Inset(columns == 1 ? 340 : 120, 0) with { Y = all.Y + 20, H = rows * tall + (rows - 1) * OldBoard.Gap };
        for (var i = 0; i < names.Count; i++)
        {
            var choice = i;
            B.Key("pick " + i, area.Cell(i, columns, rows), names[i], () => { pick(choice); Back(); }, i == picked ? OldPaint.Main : OldPaint.Go);
        }
    }

    protected void Failed(Box at, string problem, Action again)
    {
        Middle(at.Top(at.H * 0.55f), problem);
        B.Key("again", new(at.X + at.W / 2 - 160, at.Y + at.H * 0.6f, 320, 84), "Try again", again, OldPaint.Main, icon: OldIcons.Refresh);
    }

    protected static string Some(int count, string one, string many) => count == 1 ? "1 " + one : $"{count:N0} {many}";

    /// <summary>A name with how many wait there.</summary>
    protected static string Counted(string name, int count) => count <= 0 ? name : count > 99 ? name + " (99+)" : $"{name} ({count})";
}

internal static class OldPeopleIcons
{
    private static object Draw(string name, Func<double, double, double> shape) => OldIcons.Draw("people " + name, shape);

    private static double Speaker(double x, double y) => OldIcons.Shape(x, y, .06, .34, .28, .34, .56, .08, .56, .92, .28, .66, .06, .66);

    private static double Human(double x, double y, double cx, double size) => OldIcons.Any(
        OldIcons.Disc(x, y, cx, .28, .2 * size),
        OldIcons.Less(OldIcons.Disc(x, y, cx, .94, .4 * size), OldIcons.Rect(x, y, -1, .94, 2, 2, 0)));

    public static object Sound => Draw("sound", (x, y) => OldIcons.Any(Speaker(x, y),
        OldIcons.Less(OldIcons.Any(OldIcons.Ring(x, y, .5, .5, .2, .09), OldIcons.Ring(x, y, .5, .5, .4, .09)), OldIcons.Rect(x, y, -1, -1, .64, 2, 0))));
    public static object Muted => Draw("muted", (x, y) => OldIcons.Any(Speaker(x, y), OldIcons.Line(x, y, .68, .36, .94, .64, .1), OldIcons.Line(x, y, .94, .36, .68, .64, .1)));
    public static object Warn => Draw("warn", (x, y) => OldIcons.Less(OldIcons.Shape(x, y, .5, .08, .98, .92, .02, .92),
        OldIcons.Any(OldIcons.Line(x, y, .5, .4, .5, .62, .11), OldIcons.Disc(x, y, .5, .78, .06))));
    public static object Unticked => Draw("unticked", (x, y) => OldIcons.Less(OldIcons.Rect(x, y, .1, .1, .9, .9, .12), OldIcons.Rect(x, y, .2, .2, .8, .8, .06)));
    public static object GoTo => Draw("go to", (x, y) => OldIcons.Any(OldIcons.Line(x, y, .08, .5, .6, .5, .2), OldIcons.Shape(x, y, .5, .12, .98, .5, .5, .88)));
    public static object Ignore => Draw("ignore", (x, y) => OldIcons.Any(OldIcons.Ring(x, y, .5, .5, .38, .14), OldIcons.Line(x, y, .24, .24, .76, .76, .14)));
    public static object News => Draw("news", (x, y) => OldIcons.Any(
        OldIcons.Shape(x, y, .3, .32, .84, .06, .84, .82, .3, .6), OldIcons.Rect(x, y, .06, .32, .26, .6, .04), OldIcons.Line(x, y, .2, .62, .28, .88, .13),
        OldIcons.Rect(x, y, .9, .34, .98, .54, .03)));
    public static object Clothes => Draw("clothes", (x, y) => OldIcons.Any(
        OldIcons.Shape(x, y, .5, .36, .96, .72, .04, .72), OldIcons.Rect(x, y, .04, .68, .96, .78, .03),
        OldIcons.Less(OldIcons.Ring(x, y, .5, .24, .12, .08), OldIcons.Rect(x, y, 0, .24, .5, .5, 0))));
    public static object Blocks => Draw("blocks", (x, y) => OldIcons.Any(OldIcons.Rect(x, y, .3, .08, .7, .46), OldIcons.Rect(x, y, .06, .52, .46, .9), OldIcons.Rect(x, y, .54, .52, .94, .9)));
    public static object Ticket => Draw("ticket", (x, y) => OldIcons.Less(OldIcons.Rect(x, y, .04, .22, .96, .78, .06),
        OldIcons.Any(OldIcons.Disc(x, y, .04, .5, .11), OldIcons.Disc(x, y, .96, .5, .11), OldIcons.Rect(x, y, .62, .3, .67, .7, 0))));
    public static object Switch => Draw("switch", (x, y) => OldIcons.Any(Human(x, y, .3, .85), Human(x, y, .76, .6)));
    public static object Leave => Draw("leave", (x, y) => OldIcons.Any(
        OldIcons.Less(OldIcons.Rect(x, y, .06, .08, .6, .92, .04), OldIcons.Rect(x, y, .18, .2, .7, .8, 0)),
        OldIcons.Line(x, y, .36, .5, .74, .5, .13), OldIcons.Shape(x, y, .68, .28, .98, .5, .68, .72)));
    public static object Party => Draw("party", (x, y) => OldIcons.Any(Human(x, y, .27, .8), Human(x, y, .75, .8)));
}
