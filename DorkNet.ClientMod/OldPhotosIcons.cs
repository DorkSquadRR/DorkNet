namespace DorkNet.ClientMod;

using static OldIcons;

internal static class OldPhotosIcons
{
    public static object Print => Draw("photos print", (x, y) => Any(Rect(x, y, .28, .08, .72, .3, .02), Less(Rect(x, y, .08, .34, .92, .72, .06), Rect(x, y, .24, .56, .76, .8, 0)), Rect(x, y, .3, .62, .7, .92, .02)));
    public static object Tripod => Draw("photos tripod", (x, y) => Any(Rect(x, y, .26, .06, .74, .36, .05), Line(x, y, .5, .36, .5, .9, .09), Line(x, y, .5, .44, .2, .9, .09), Line(x, y, .5, .44, .8, .9, .09)));
    public static object Flip => Draw("photos flip", (x, y) => Any(Disc(x, y, .5, .42, .13), Less(Disc(x, y, .5, .8, .22), Rect(x, y, 0, .76, 1, 2, 0)),
        Less(Ring(x, y, .5, .5, .4, .09), Any(Rect(x, y, .38, 0, 1, .2, 0), Rect(x, y, 0, .8, .62, 1, 0))), Shape(x, y, .34, .02, .34, .24, .54, .13), Shape(x, y, .66, .76, .66, .98, .46, .87)));
    public static object Photos => Draw("photos roll", (x, y) => Any(Less(Rect(x, y, .06, .2, .8, .94, .06), Rect(x, y, .14, .28, .72, .86, .03)), Shape(x, y, .14, .84, .34, .5, .48, .68, .58, .58, .72, .84),
        Less(Rect(x, y, .24, .06, .94, .78, .06), Rect(x, y, 0, .14, .86, 1, 0))));
}
