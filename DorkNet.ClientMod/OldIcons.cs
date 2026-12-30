// Icons for the old watch's buttons, white on the button: the game's own where
// it has them (OldGameIcons), otherwise drawn from shapes.
// Places run from 0 to 1, from the top left.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

internal static class OldIcons
{
    private static readonly Dictionary<string, object> Made = new();
    internal static OldWatchUi? Ui; // set by whoever hosts the pages

    // ── Shapes: how far a place is inside (negative) or outside ──

    public static double Disc(double x, double y, double cx, double cy, double r) => Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - r;
    public static double Ring(double x, double y, double cx, double cy, double r, double thick) => Math.Abs(Disc(x, y, cx, cy, r)) - thick / 2;
    public static double Rect(double x, double y, double left, double top, double right, double bottom, double round = 0.04)
    {
        var dx = Math.Abs(x - (left + right) / 2) - (right - left) / 2 + round;
        var dy = Math.Abs(y - (top + bottom) / 2) - (bottom - top) / 2 + round;
        return Math.Sqrt(Math.Pow(Math.Max(dx, 0), 2) + Math.Pow(Math.Max(dy, 0), 2)) + Math.Min(Math.Max(dx, dy), 0) - round;
    }
    public static double Line(double x, double y, double x1, double y1, double x2, double y2, double thick)
    {
        var (dx, dy) = (x2 - x1, y2 - y1);
        var t = Math.Clamp(((x - x1) * dx + (y - y1) * dy) / (dx * dx + dy * dy), 0, 1);
        return Disc(x, y, x1 + t * dx, y1 + t * dy, thick / 2);
    }
    /// <summary>A filled shape with these corners, x and y in turn.</summary>
    public static double Shape(double x, double y, params double[] p)
    {
        var (inside, near) = (false, double.MaxValue);
        for (int i = 0, j = p.Length - 2; i < p.Length; j = i, i += 2)
        {
            if (p[i + 1] > y != p[j + 1] > y && x < (p[j] - p[i]) * (y - p[i + 1]) / (p[j + 1] - p[i + 1]) + p[i]) inside = !inside;
            near = Math.Min(near, Line(x, y, p[j], p[j + 1], p[i], p[i + 1], 0));
        }
        return inside ? -near : near;
    }
    public static double Any(params double[] d) { var m = d[0]; foreach (var v in d) m = Math.Min(m, v); return m; }
    /// <summary>The first without the second.</summary>
    public static double Less(double a, double b) => Math.Max(a, -b);

    /// <summary>An icon, made once: the game's of that name, or else this
    /// shape. Give your own ones a name of their own.</summary>
    /// <param name="upper">How much of the height the game's may take, from the top.</param>
    public static object Draw(string name, Func<double, double, double> shape, float upper = 1)
    {
        if (Made.TryGetValue(name, out var known) && !Ui!.IsNull(known)) return known;
        const int size = 64, sharp = 128;
        if (OldGameIcons.Cover(Ui!, name, sharp, upper) is { } copied) return Made[name] = Ui!.NewIcon(copied, sharp);
        var coverage = new byte[size * size];
        for (var i = 0; i < coverage.Length; i++)
        {
            var d = shape((i % size + 0.5) / size, 1 - (i / size + 0.5) / size); // the game counts rows from the bottom
            coverage[i] = (byte)(Math.Clamp(0.5 - d * size, 0, 1) * 255);
        }
        return Made[name] = Ui!.NewIcon(coverage, size);
    }

    public static object Check => Draw("check", (x, y) => Any(Line(x, y, .14, .54, .4, .8, .15), Line(x, y, .4, .8, .88, .22, .15)));
    public static object Close => Draw("close", (x, y) => Any(Line(x, y, .18, .18, .82, .82, .16), Line(x, y, .82, .18, .18, .82, .16)));
    public static object Plus => Draw("plus", (x, y) => Any(Line(x, y, .5, .12, .5, .88, .17), Line(x, y, .12, .5, .88, .5, .17)));
    public static object Minus => Draw("minus", (x, y) => Line(x, y, .14, .5, .86, .5, .17));
    public static object Left => Draw("left", (x, y) => Any(Line(x, y, .66, .14, .3, .5, .16), Line(x, y, .3, .5, .66, .86, .16)));
    public static object Right => Draw("right", (x, y) => Any(Line(x, y, .34, .14, .7, .5, .16), Line(x, y, .7, .5, .34, .86, .16)));
    public static object Up => Draw("up", (x, y) => Any(Line(x, y, .14, .66, .5, .3, .16), Line(x, y, .5, .3, .86, .66, .16)));
    public static object Down => Draw("down", (x, y) => Any(Line(x, y, .14, .34, .5, .7, .16), Line(x, y, .5, .7, .86, .34, .16)));
    public static object Search => Draw("search", (x, y) => Any(Ring(x, y, .42, .42, .28, .13), Line(x, y, .64, .64, .88, .88, .15)));
    public static object Heart => Draw("heart", (x, y) => Any(Disc(x, y, .3, .35, .22), Disc(x, y, .7, .35, .22), Shape(x, y, .115, .46, .5, .9, .885, .46, .7, .3, .5, .35, .3, .3)));
    public static object Star => Draw("star", StarShape);
    private static double StarShape(double x, double y) { var p = new double[20]; for (var i = 0; i < 10; i++) { var (r, a) = (i % 2 == 0 ? .47 : .2, Math.PI * i / 5); p[2 * i] = .5 + r * Math.Sin(a); p[2 * i + 1] = .53 - r * Math.Cos(a); } return Shape(x, y, p); }
    public static object Lock => Draw("lock", (x, y) => Any(Rect(x, y, .18, .44, .82, .92, .08), Less(Ring(x, y, .5, .4, .2, .12), Rect(x, y, 0, .44, 1, 1, 0))));
    public static object Trash => Draw("trash", (x, y) => Any(Rect(x, y, .14, .18, .86, .28), Rect(x, y, .38, .08, .62, .2), Less(Rect(x, y, .22, .34, .78, .92, .06), Any(Rect(x, y, .38, .44, .44, .82, 0), Rect(x, y, .56, .44, .62, .82, 0)))));
    public static object Edit => Draw("edit", (x, y) => Any(Line(x, y, .32, .68, .74, .26, .2), Shape(x, y, .12, .88, .19, .62, .38, .81)));
    public static object Person => Draw("person", (x, y) => Any(Disc(x, y, .5, .3, .2), Less(Disc(x, y, .5, .92, .38), Rect(x, y, 0, .92, 1, 2, 0))));
    public static object People => Draw("people", (x, y) => Any(Disc(x, y, .34, .34, .16), Less(Disc(x, y, .34, .88, .3), Rect(x, y, 0, .88, 1, 2, 0)), Less(Any(Disc(x, y, .7, .38, .13), Less(Disc(x, y, .72, .86, .24), Rect(x, y, 0, .86, 1, 2, 0))), Disc(x, y, .34, .88, .35))));
    public static object Chat => Draw("chat", (x, y) => Any(Rect(x, y, .08, .14, .92, .7, .14), Shape(x, y, .22, .64, .22, .92, .5, .66)));
    public static object Bell => Draw("bell", (x, y) => Any(Disc(x, y, .5, .4, .27), Rect(x, y, .23, .4, .77, .72, .02), Rect(x, y, .12, .68, .88, .78), Disc(x, y, .5, .85, .09)));
    public static object Camera => Draw("camera", (x, y) => Less(Any(Rect(x, y, .06, .26, .94, .84, .08), Rect(x, y, .34, .14, .66, .4)), Ring(x, y, .5, .55, .17, .08)));
    public static object Gear => Draw("gear", (x, y) => { var a = Math.Atan2(y - .5, x - .5); return Less(Disc(x, y, .5, .5, .36 + .08 * Math.Clamp(3 * Math.Cos(8 * a), -1, 1)), Disc(x, y, .5, .5, .15)); });
    public static object Flag => Draw("flag", (x, y) => Any(Line(x, y, .22, .1, .22, .92, .1), Shape(x, y, .26, .12, .86, .32, .26, .56)));
    public static object Club => Draw("club", (x, y) => Any(Line(x, y, .22, .1, .22, .92, .1), Shape(x, y, .26, .12, .86, .32, .26, .56)));
    /// <summary>The star of a rarity, with its number.</summary>
    public static object Stars(int count) => Draw("star " + count, StarShape);
    public static object Token => Draw("token", (x, y) => Less(Disc(x, y, .5, .5, .43), Ring(x, y, .5, .5, .28, .07)));
    public static object Cart => Draw("cart", (x, y) => Any(Line(x, y, .06, .16, .2, .16, .09), Line(x, y, .2, .16, .32, .64, .09), Shape(x, y, .24, .28, .92, .28, .8, .62, .32, .62), Disc(x, y, .4, .82, .09), Disc(x, y, .72, .82, .09)));
    public static object Play => Draw("play", (x, y) => Shape(x, y, .24, .12, .88, .5, .24, .88));
    public static object Clock => Draw("clock", (x, y) => Any(Ring(x, y, .5, .5, .36, .12), Line(x, y, .5, .28, .5, .52, .1), Line(x, y, .5, .52, .66, .62, .1)));
    public static object Shirt => Draw("shirt", (x, y) => Less(Shape(x, y, .32, .12, .68, .12, .96, .32, .82, .5, .74, .45, .74, .9, .26, .9, .26, .45, .18, .5, .04, .32), Disc(x, y, .5, .1, .12)));
    public static object Refresh => Draw("refresh", (x, y) => Any(Less(Ring(x, y, .5, .52, .32, .13), Shape(x, y, .5, .52, 1.1, .1, 1.1, .5)), Shape(x, y, .94, .16, .94, .52, .6, .44)));
    public static object More => Draw("more", (x, y) => Any(Disc(x, y, .18, .5, .1), Disc(x, y, .5, .5, .1), Disc(x, y, .82, .5, .1)));
    public static object Filter => Draw("filter", (x, y) => Shape(x, y, .06, .14, .94, .14, .6, .54, .6, .92, .4, .78, .4, .54));
    public static object Home => Draw("home", (x, y) => Less(Any(Shape(x, y, .04, .5, .5, .08, .96, .5), Rect(x, y, .18, .46, .82, .9, .02)), Rect(x, y, .41, .6, .59, .95, 0)));
}
