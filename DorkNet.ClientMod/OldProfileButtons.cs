// The big buttons of the old player page: an icon with its name below. The
// kit's buttons have the icon in front of the name.
using System;

namespace DorkNet.ClientMod;

internal static class OldProfileButtons
{
    private const float LabelSize = 32, Upper = 0.62f;

    /// <summary>The name is the button's second line, and the icon keeps to
    /// the upper part of its square, so they don't touch.</summary>
    public static void Stacked(OldBoard board, string id, Box at, string name, object icon, Action press, int color = OldPaint.Tool, bool usable = true) =>
        board.Key(id, at, "", press, color, LabelSize, name, icon: icon, usable: usable);

    private static object Draw(string name, Func<double, double, double> shape) =>
        OldIcons.Draw("profile " + name, (x, y) => shape((x - (1 - Upper) / 2) / Upper, y / Upper) * Upper, Upper);

    private static double Human(double x, double y, double cx, double size) => OldIcons.Any(
        OldIcons.Disc(x, y, cx, .28, .2 * size),
        OldIcons.Less(OldIcons.Disc(x, y, cx, .94, .4 * size), OldIcons.Rect(x, y, -1, .94, 2, 2, 0)));

    private static double Crossed(double x, double y, double shape) => OldIcons.Any(
        OldIcons.Less(shape, OldIcons.Line(x, y, .1, .06, .94, .9, .24)), OldIcons.Line(x, y, .1, .1, .9, .9, .1));

    private static double Speaker(double x, double y) => OldIcons.Shape(x, y, .06, .34, .28, .34, .56, .08, .56, .92, .28, .66, .06, .66);

    public static object Ignore => Draw("ignore", (x, y) => OldIcons.Any(OldIcons.Ring(x, y, .5, .5, .38, .14), OldIcons.Line(x, y, .24, .24, .76, .76, .14)));
    public static object Mute => Draw("mute", (x, y) => OldIcons.Any(Speaker(x, y), OldIcons.Line(x, y, .68, .36, .94, .64, .1), OldIcons.Line(x, y, .94, .36, .68, .64, .1)));
    public static object Muted => Draw("muted", (x, y) => OldIcons.Any(Speaker(x, y), OldIcons.Less(OldIcons.Ring(x, y, .5, .5, .34, .1), OldIcons.Rect(x, y, -1, -1, .68, 2, 0))));
    public static object Report => Draw("report", (x, y) => OldIcons.Any(OldIcons.Line(x, y, .22, .08, .22, .94, .11), OldIcons.Shape(x, y, .26, .1, .92, .33, .26, .58)));
    public static object Chat => Draw("chat", (x, y) => OldIcons.Any(OldIcons.Rect(x, y, .04, .1, .96, .7, .14), OldIcons.Shape(x, y, .2, .64, .2, .96, .5, .66)));
    public static object AddFriend => Draw("add friend", (x, y) => OldIcons.Any(Human(x, y, .36, 1), OldIcons.Line(x, y, .84, .16, .84, .5, .11), OldIcons.Line(x, y, .67, .33, 1.01, .33, .11)));
    public static object Friend => Draw("friend", (x, y) => OldIcons.Any(Human(x, y, .36, 1), OldIcons.Line(x, y, .66, .34, .78, .46, .11), OldIcons.Line(x, y, .78, .46, .98, .2, .11)));
    public static object Waiting => Draw("waiting", (x, y) => OldIcons.Any(Human(x, y, .36, 1), OldIcons.Disc(x, y, .66, .36, .06), OldIcons.Disc(x, y, .82, .36, .06), OldIcons.Disc(x, y, .98, .36, .06)));
    public static object Party => Draw("party", (x, y) => OldIcons.Any(Human(x, y, .27, .8), Human(x, y, .75, .8)));
    public static object Cheer => Draw("cheer", (x, y) => OldIcons.Any(OldIcons.Disc(x, y, .28, .33, .24), OldIcons.Disc(x, y, .72, .33, .24), OldIcons.Shape(x, y, .08, .46, .5, .94, .92, .46, .7, .28, .5, .34, .3, .28)));
    public static object Invite => Draw("invite", (x, y) => OldIcons.Less(OldIcons.Rect(x, y, .02, .16, .98, .84, .07), OldIcons.Any(OldIcons.Line(x, y, .1, .26, .5, .58, .08), OldIcons.Line(x, y, .5, .58, .9, .26, .08))));
    public static object GoTo => Draw("go to", (x, y) => OldIcons.Any(OldIcons.Line(x, y, .08, .5, .6, .5, .2), OldIcons.Shape(x, y, .5, .12, .98, .5, .5, .88)));
    public static object Gift => Draw("gift", (x, y) => OldIcons.Any(
        OldIcons.Less(OldIcons.Rect(x, y, .06, .3, .94, .5), OldIcons.Rect(x, y, .44, .2, .56, 1, 0)),
        OldIcons.Less(OldIcons.Rect(x, y, .12, .55, .88, .95), OldIcons.Rect(x, y, .44, .2, .56, 1, 0)),
        OldIcons.Ring(x, y, .36, .18, .1, .08), OldIcons.Ring(x, y, .64, .18, .1, .08)));
    public static object Favorite => Draw("favorite", (x, y) =>
    {
        var p = new double[20];
        for (var i = 0; i < 10; i++)
        {
            var (r, a) = (i % 2 == 0 ? .52 : .22, Math.PI * i / 5);
            (p[2 * i], p[2 * i + 1]) = (.5 + r * Math.Sin(a), .53 - r * Math.Cos(a));
        }
        return OldIcons.Shape(x, y, p);
    });
    public static object RoomBan => Draw("room ban", (x, y) => Crossed(x, y, OldIcons.Any(OldIcons.Shape(x, y, .02, .5, .5, .06, .98, .5), OldIcons.Rect(x, y, .16, .46, .84, .94, .02))));
}
