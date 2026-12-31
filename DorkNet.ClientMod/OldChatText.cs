// How much room a text needs. The page is laid out before the game has drawn
// it, so this has to guess; it guesses a little too wide.
using System;
using System.Text;

namespace DorkNet.ClientMod;

internal static class OldChatText
{
    public const float LineHeight = 1.2f;

    private static float Letter(char c) => c switch
    {
        'i' or 'j' or 'l' or 'I' or '.' or ',' or '\'' or '!' or ':' or ';' or '|' => .3f,
        ' ' or 't' or 'f' or 'r' or '(' or ')' or '-' or '/' => .4f,
        'm' or 'w' or 'M' or 'W' or '@' => 1f,
        >= 'A' and <= 'Z' => .8f,
        > '\u2fff' => 1.1f,
        > '\u00ff' => .8f,
        _ => .64f,
    };

    public static float Width(string text, float size)
    {
        var width = 0f;
        foreach (var c in text) width += Letter(c);
        return width * size;
    }

    /// <summary>The text on lines of at most <paramref name="width"/>. Words
    /// longer than a line are broken, which the watch doesn't do.</summary>
    public static (string Text, int Lines, float Widest) Wrap(string text, float size, float width)
    {
        var made = new StringBuilder();
        var (lines, widest) = (1, 0f);
        void Next(float used)
        {
            made.Append('\n');
            (lines, widest) = (lines + 1, Math.Max(widest, used));
        }
        var paragraphs = text.Replace("\r", "").Split('\n');
        for (var p = 0; p < paragraphs.Length; p++)
        {
            var used = 0f;
            if (p > 0) Next(0);
            foreach (var word in paragraphs[p].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var wide = Width(word, size);
                if (used > 0)
                {
                    if (used + Width(" ", size) + wide <= width) { made.Append(' '); used += Width(" ", size); }
                    else { Next(used); used = 0; }
                }
                foreach (var c in word)
                {
                    var letter = Letter(c) * size;
                    if (used + letter > width && used > 0) { Next(used); used = 0; }
                    made.Append(c);
                    used += letter;
                }
            }
            widest = Math.Max(widest, used);
        }
        return (made.ToString(), lines, widest);
    }

    /// <summary>Without the marks that keep a text as it is.</summary>
    public static string Unmarked(string text)
    {
        foreach (var mark in new[] { "<noparse>", "</noparse>" })
            while (text.Contains(mark, StringComparison.OrdinalIgnoreCase)) text = text.Replace(mark, "", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    /// <summary>As much of it as fits on so many lines.</summary>
    public static string Fit(string text, float size, float width, int lines)
    {
        text = text.Replace("\r", "").Replace('\n', ' ');
        var made = Wrap(text, size, width);
        if (made.Lines <= lines) return made.Text;
        var kept = string.Join("\n", made.Text.Split('\n')[..lines]);
        return kept[..Math.Max(0, kept.Length - 2)].TrimEnd() + "…";
    }
}
