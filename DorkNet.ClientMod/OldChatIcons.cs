// Icons for the chat menu that the kit doesn't have.
using System;

namespace DorkNet.ClientMod;

internal static class OldChatIcons
{
    private static object Draw(string name, Func<double, double, double> shape) => OldIcons.Draw("chat " + name, shape);

    private static double BellShape(double x, double y) => OldIcons.Any(OldIcons.Disc(x, y, .5, .4, .27), OldIcons.Rect(x, y, .23, .4, .77, .72, .02),
        OldIcons.Rect(x, y, .12, .68, .88, .78), OldIcons.Disc(x, y, .5, .84, .09));

    public static object NoBell => Draw("no bell", (x, y) => OldIcons.Any(OldIcons.Less(BellShape(x, y), OldIcons.Line(x, y, .1, .02, .98, .9, .2)), OldIcons.Line(x, y, .1, .1, .9, .9, .09)));
    public static object Announce => Draw("announce", (x, y) => OldIcons.Any(OldIcons.Shape(x, y, .3, .36, .82, .12, .82, .82, .3, .6), OldIcons.Rect(x, y, .08, .35, .34, .61, .08),
        OldIcons.Shape(x, y, .2, .6, .38, .6, .46, .9, .28, .9), OldIcons.Rect(x, y, .85, .38, .94, .56, .04)));
    public static object Leave => Draw("leave", (x, y) => OldIcons.Any(OldIcons.Less(OldIcons.Rect(x, y, .1, .08, .62, .92, .06), OldIcons.Rect(x, y, .22, .2, .8, .8, .02)),
        OldIcons.Line(x, y, .4, .5, .74, .5, .13), OldIcons.Shape(x, y, .68, .28, .96, .5, .68, .72)));
    public static object AddPerson => Draw("add person", (x, y) => OldIcons.Any(OldIcons.Disc(x, y, .36, .3, .19), OldIcons.Less(OldIcons.Disc(x, y, .36, .92, .36), OldIcons.Rect(x, y, -1, .92, 2, 2, 0)),
        OldIcons.Line(x, y, .82, .2, .82, .52, .1), OldIcons.Line(x, y, .66, .36, .98, .36, .1)));
    public static object Newest => Draw("newest", (x, y) => OldIcons.Any(OldIcons.Line(x, y, .18, .2, .5, .52, .15), OldIcons.Line(x, y, .5, .52, .82, .2, .15), OldIcons.Rect(x, y, .14, .72, .86, .86, .03)));
    public static object Mic => Draw("mic", (x, y) => OldIcons.Any(OldIcons.Line(x, y, .5, .22, .5, .46, .28), OldIcons.Less(OldIcons.Ring(x, y, .5, .46, .29, .09), OldIcons.Rect(x, y, -1, -1, 2, .46, 0)),
        OldIcons.Line(x, y, .5, .76, .5, .9, .09), OldIcons.Line(x, y, .32, .91, .68, .91, .09)));
    public static object Smile => Draw("smile", (x, y) => OldIcons.Any(OldIcons.Ring(x, y, .5, .5, .39, .1), OldIcons.Disc(x, y, .36, .4, .065), OldIcons.Disc(x, y, .64, .4, .065),
        OldIcons.Less(OldIcons.Ring(x, y, .5, .5, .22, .09), OldIcons.Rect(x, y, -1, -1, 2, .56, 0))));
    public static object Event => Draw("event", (x, y) => OldIcons.Any(OldIcons.Less(OldIcons.Rect(x, y, .1, .18, .9, .9, .07), OldIcons.Rect(x, y, .2, .42, .8, .8, .02)),
        OldIcons.Rect(x, y, .26, .07, .36, .26), OldIcons.Rect(x, y, .64, .07, .74, .26), OldIcons.Rect(x, y, .52, .56, .7, .72)));
}
