// The wardrobe's own icons.
using static DorkNet.ClientMod.OldIcons;

namespace DorkNet.ClientMod;

internal static class OldWardrobeIcons
{
    private static double Bow(double x, double y, bool back)
    {
        if (!back) x = 1 - x;
        return Any(Less(Ring(x, y, .52, .6, .28, .13), Rect(x, y, 0, .6, .5, 1, 0)), Shape(x, y, .02, .5, .36, .2, .4, .66));
    }

    public static object Undo => Draw("wardrobe undo", (x, y) => Bow(x, y, back: true));
    public static object Redo => Draw("wardrobe redo", (x, y) => Bow(x, y, back: false));
    public static object Dice => Draw("wardrobe dice", (x, y) => Less(Rect(x, y, .1, .1, .9, .9, .16),
        Any(Disc(x, y, .3, .3, .085), Disc(x, y, .7, .3, .085), Disc(x, y, .5, .5, .085), Disc(x, y, .3, .7, .085), Disc(x, y, .7, .7, .085))));
    public static object ZoomIn => Draw("wardrobe zoom in", (x, y) => Any(Ring(x, y, .42, .42, .32, .12), Line(x, y, .67, .67, .9, .9, .15), Line(x, y, .3, .42, .54, .42, .09), Line(x, y, .42, .3, .42, .54, .09)));
    public static object ZoomOut => Draw("wardrobe zoom out", (x, y) => Any(Ring(x, y, .42, .42, .32, .12), Line(x, y, .67, .67, .9, .9, .15), Line(x, y, .3, .42, .54, .42, .09)));
    public static object Palette => Draw("wardrobe palette", (x, y) => Less(Less(Disc(x, y, .5, .5, .42), Disc(x, y, .7, .78, .16)),
        Any(Disc(x, y, .3, .4, .075), Disc(x, y, .5, .26, .075), Disc(x, y, .7, .4, .075), Disc(x, y, .3, .62, .075))));
    public static object Sliders => Draw("wardrobe sliders", (x, y) => Any(Line(x, y, .1, .24, .9, .24, .08), Line(x, y, .1, .5, .9, .5, .08), Line(x, y, .1, .76, .9, .76, .08),
        Disc(x, y, .68, .24, .11), Disc(x, y, .32, .5, .11), Disc(x, y, .6, .76, .11)));
    public static object Hanger => Draw("wardrobe hanger", (x, y) => Any(Less(Ring(x, y, .5, .24, .11, .08), Rect(x, y, .3, .25, .49, .5, 0)), Line(x, y, .5, .35, .5, .46, .08),
        Line(x, y, .5, .46, .08, .74, .09), Line(x, y, .5, .46, .92, .74, .09), Line(x, y, .08, .76, .92, .76, .09)));
    public static object Ear => Draw("wardrobe ear", (x, y) => Any(Less(Ring(x, y, .5, .38, .26, .12), Rect(x, y, .1, .42, .5, .9, 0)), Line(x, y, .74, .42, .56, .74, .12), Less(Ring(x, y, .46, .74, .1, .11), Rect(x, y, .3, .5, .7, .72, 0)), Line(x, y, .4, .4, .52, .36, .1), Line(x, y, .52, .36, .54, .5, .1)));
    public static object NoEar => Draw("wardrobe no ear", (x, y) => Any(Ring(x, y, .5, .5, .38, .11), Line(x, y, .24, .24, .76, .76, .11)));
}
