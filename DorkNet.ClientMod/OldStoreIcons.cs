// The store's own icons: the old filters were buttons with only these on them.
using static DorkNet.ClientMod.OldIcons;

namespace DorkNet.ClientMod;

internal static class OldStoreIcons
{
    public static object Film => Draw("store film", (x, y) => Less(Rect(x, y, .1, .22, .9, .78, .05), Any(Rect(x, y, .3, .32, .7, .68, .02),
        Rect(x, y, .16, .3, .23, .39, .01), Rect(x, y, .16, .455, .23, .545, .01), Rect(x, y, .16, .61, .23, .7, .01),
        Rect(x, y, .77, .3, .84, .39, .01), Rect(x, y, .77, .455, .84, .545, .01), Rect(x, y, .77, .61, .84, .7, .01))));
    public static object Potion => Draw("store potion", (x, y) => Any(Rect(x, y, .36, .06, .64, .16, .03), Rect(x, y, .42, .1, .58, .42, .01),
        Less(Disc(x, y, .5, .64, .3), Less(Disc(x, y, .5, .64, .2), Rect(x, y, .2, .62, .8, .95, .01)))));
    public static object Food => Draw("store food", (x, y) => Less(Any(Shape(x, y, .1, .28, .9, .28, .5, .94), Line(x, y, .12, .2, .88, .2, .13)),
        Any(Disc(x, y, .38, .42, .07), Disc(x, y, .6, .46, .07), Disc(x, y, .49, .64, .07))));
    public static object Box => Draw("store box", (x, y) => Any(Rect(x, y, .08, .3, .92, .46, .03), Less(Rect(x, y, .14, .5, .86, .92, .03), Rect(x, y, .45, .4, .55, .95, .0)),
        Ring(x, y, .37, .2, .1, .07), Ring(x, y, .63, .2, .1, .07)));
    public static object Dye => Draw("store dye", (x, y) => Any(Disc(x, y, .5, .64, .27), Shape(x, y, .25, .54, .5, .08, .75, .54)));
    public static object Hat => Draw("store hat", (x, y) => Any(Rect(x, y, .06, .68, .94, .8, .06), Rect(x, y, .26, .2, .74, .7, .08)));
    public static object Hair => Draw("store hair", (x, y) => Any(Less(Disc(x, y, .5, .42, .34), Disc(x, y, .5, .56, .22)), Less(Rect(x, y, .16, .42, .84, .9, .06), Rect(x, y, .28, .4, .72, .95, 0))));
    public static object Glasses => Draw("store glasses", (x, y) => Any(Ring(x, y, .27, .54, .16, .09), Ring(x, y, .73, .54, .16, .09), Line(x, y, .42, .5, .58, .5, .08)));
    public static object Glove => Draw("store glove", (x, y) => Any(Rect(x, y, .32, .4, .76, .78, .06), Rect(x, y, .34, .83, .74, .93, .03), Line(x, y, .39, .16, .39, .5, .11),
        Line(x, y, .54, .1, .54, .5, .11), Line(x, y, .69, .16, .69, .5, .11), Line(x, y, .16, .42, .36, .64, .12)));
    public static object Ko => Draw("store ko", (x, y) => Less(Any(Disc(x, y, .5, .42, .34), Rect(x, y, .32, .6, .68, .9, .04)),
        Any(Disc(x, y, .37, .44, .09), Disc(x, y, .63, .44, .09), Rect(x, y, .42, .76, .46, .95, 0), Rect(x, y, .54, .76, .58, .95, 0))));
    public static object Brush => Draw("store brush", (x, y) => Any(Line(x, y, .86, .12, .52, .5, .13), Disc(x, y, .34, .68, .19), Shape(x, y, .1, .9, .2, .6, .42, .86)));
    public static object New => Draw("store new", (x, y) => Any(Shape(x, y, .5, .04, .6, .4, .96, .5, .6, .6, .5, .96, .4, .6, .04, .5, .4, .4)));
    public static object Gift => Box;
    public static object Sort => Draw("store sort", (x, y) => Any(Line(x, y, .14, .24, .86, .24, .11), Line(x, y, .14, .5, .64, .5, .11), Line(x, y, .14, .76, .42, .76, .11)));
}
