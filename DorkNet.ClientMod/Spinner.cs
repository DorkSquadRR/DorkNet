// The turning arc on a Remote Video Player while its video isn't ready, as a
// drawing in the subtitle format ASS, which mpv puts over its picture.
using System;
using System.Globalization;
using System.Text;

namespace DorkNet.ClientMod;

internal static class Spinner
{
    /// <summary>The size of the canvas it's drawn for; mpv scales it.</summary>
    public const int Width = 1280, Height = 720;

    private const double Radius = 46, Thickness = 10;
    private const double GrowSeconds = 1.3, TurnSeconds = 2.4;
    private const double Shortest = 24, Longest = 270; // degrees
    private const int Fine = 8;                        // drawn in eighths: "\p4"

    /// <param name="seconds">Any clock that runs on.</param>
    /// <param name="shown">From 0 (nothing) to 1, to fade it in.</param>
    /// <param name="caption">A line below it, of our own words, or null.</param>
    public static string Draw(double seconds, double shown, string? caption)
    {
        shown = Math.Clamp(shown, 0, 1);
        // One end runs ahead, then the other catches up; each round starts
        // where the last one stopped.
        var round = Math.Floor(seconds / GrowSeconds);
        var part = seconds / GrowSeconds - round;
        var ahead = Ease(Math.Min(1, part * 2));
        var behind = Ease(Math.Max(0, part * 2 - 1));
        var turned = (seconds / TurnSeconds * 360 + round * (Longest - Shortest)) % 360;
        var from = turned + behind * (Longest - Shortest);
        var to = turned + ahead * (Longest - Shortest) + Shortest;

        var text = new StringBuilder();
        // Darker behind it, so it stands out from a bright picture.
        Shape(text, 0x000000, 0.45 * shown).Append($"m 0 0 l {Width * Fine} 0 {Width * Fine} {Height * Fine} 0 {Height * Fine}\n");
        Arc(Shape(text, 0xFFFFFF, 0.2 * shown), 0, 360).Append('\n');
        Arc(Shape(text, 0xFFFFFF, shown), from, to);
        if (caption is not null)
            text.Append(CultureInfo.InvariantCulture, $"\n{{\\an8\\pos({Width / 2},{Height / 2 + 74})\\fs34\\bord0\\shad0\\1c&HFFFFFF&\\1a&H{Clear(shown)}&}}{caption}");
        return text.ToString();
    }

    /// <summary>Text of our own in the middle instead, to stay.</summary>
    public static string Say(string text)
    {
        var said = new StringBuilder();
        Shape(said, 0x000000, 0.45).Append($"m 0 0 l {Width * Fine} 0 {Width * Fine} {Height * Fine} 0 {Height * Fine}\n");
        return said.Append(CultureInfo.InvariantCulture, $"{{\\an5\\pos({Width / 2},{Height / 2})\\fs38\\bord0\\shad0\\1c&HFFFFFF&}}{text}").ToString();
    }

    private static double Ease(double x) => x * x * (3 - 2 * x);

    private static string Clear(double solid) => ((int)Math.Round(255 * (1 - solid))).ToString("X2", CultureInfo.InvariantCulture);

    private static StringBuilder Shape(StringBuilder text, int colour, double solid) =>
        text.Append(CultureInfo.InvariantCulture, $"{{\\an7\\pos(0,0)\\bord0\\shad0\\1c&H{colour:X6}&\\1a&H{Clear(solid)}&\\p4}}");

    /// <summary>A band with round ends, clockwise from the top.</summary>
    private static StringBuilder Arc(StringBuilder text, double from, double to)
    {
        const double step = 5, half = Thickness / 2;
        var first = true;
        void Point(double degrees, double radius, double aroundX = 0, double aroundY = 0)
        {
            var angle = (degrees - 90) * Math.PI / 180;
            var x = Math.Round((Width / 2 + aroundX + radius * Math.Cos(angle)) * Fine);
            var y = Math.Round((Height / 2 + aroundY + radius * Math.Sin(angle)) * Fine);
            text.Append(first ? "m " : " ").Append(CultureInfo.InvariantCulture, $"{x} {y}");
            if (first) text.Append(" l");
            first = false;
        }
        void End(double at, double start)
        {
            var angle = (at - 90) * Math.PI / 180;
            for (var d = 15.0; d < 180; d += 15) Point(start + d, half, Radius * Math.Cos(angle), Radius * Math.Sin(angle));
        }

        for (var d = from; d < to; d += step) Point(d, Radius + half);
        Point(to, Radius + half);
        if (to - from < 360) End(to, to);
        Point(to, Radius - half);
        for (var d = to - step; d > from; d -= step) Point(d, Radius - half);
        Point(from, Radius - half);
        if (to - from < 360) End(from, from + 180);
        return text;
    }
}
