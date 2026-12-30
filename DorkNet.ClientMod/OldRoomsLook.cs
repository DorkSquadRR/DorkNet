// How the rooms pages looked on the 2021 watch: the row of tabs, the cards,
// and the arrows with dots at the bottom. Places and sizes are the old page's
// own, on the same 1280 units.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

internal abstract class OldRoomsLook : OldMenu
{
    protected const float TabTall = 80, TabGap = 35, Turning = 70;
    /// <summary>Where the grid begins, from the left; and what one cell takes.</summary>
    protected const float GridSide = 25, TurnSide = 40, CardWide = 250, CardTall = 300, CardGapX = 50, CardGapY = 40;
    /// <summary>The filters at the end of the grid.</summary>
    protected const float FilterWide = 230, FilterTall = 60, FilterGap = 19;
    private const int MostDots = 5;

    private readonly Dictionary<string, int> _turned = new();

    /// <summary>What's left below the tabs.</summary>
    protected static Box Body(Box all) => all.Below(TabTall, 22);

    /// <summary>The place of a card. They get lower where two rows don't fit.</summary>
    protected static Box CardAt(Box grid, int i, int columns, int rows)
    {
        var tall = Math.Min(CardTall, (grid.H - CardGapY * (rows - 1)) / rows);
        return new(grid.X + GridSide + i % columns * (CardWide + CardGapX), grid.Y + i / columns * (tall + CardGapY), CardWide, tall);
    }

    /// <summary>A card: the picture to press, the name, and a line with its maker
    /// and how many friends are there. The old one had that number on the picture.</summary>
    protected void Card(string id, Box at, string? picture, string name, string by, int friends, Action press)
    {
        const float words = 74;
        at = at.Inset(10, 0);
        B.Tile(id, at.Above(words, 12), picture, "No picture", press);
        var text = at.Foot(words);
        text = text with { W = text.W + 50 }; // room names are one long word: they may use the gap to the next card
        B.Word(id + " name", text.Top(40), name, 30, shrink: 20);
        var line = (text with { Y = text.Y + 40 }).Top(32);
        if (friends > 0)
        {
            const float count = 70;
            B.Icon(id + " friends", new(line.Right - count, line.Y + 1, 30, 30), OldIcons.People);
            B.Word(id + " friends count", line.End(count - 36), $"{friends}", 26, shrink: 18, color: OldPaint.Heading);
            line = line.LeftOf(count, 8);
        }
        if (by.Length > 0) B.Word(id + " by", line, by, 23, shrink: 20);
    }

    /// <summary>The place of a mood or category: three next to each other, in the middle.</summary>
    protected static Box MoodAt(Box grid, int i)
    {
        const float wide = 310, gapX = 36, gapY = 20;
        var tall = Math.Min(wide, (grid.H - gapY) / 2);
        return new(grid.X + (grid.W - 3 * wide - 2 * gapX) / 2 + i % 3 * (wide + gapX), grid.Y + i / 3 * (tall + gapY), wide, tall);
    }

    protected void Mood(string id, Box at, string? picture, string name, string detail, Action press)
    {
        var words = detail.Length > 0 ? 82 : 50;
        B.Tile(id, at.Above(words, 12), picture, "No picture", press);
        B.Word(id + " name", at.Foot(words).Top(48).Inset(-15, 0), name, 34, OldWatchUi.Align.Middle, shrink: 20);
        if (detail.Length > 0) B.Word(id + " detail", at.Foot(34), detail, 26, OldWatchUi.Align.Middle, shrink: 20);
    }

    /// <summary>The arrows at the bottom, with a dot for each page between them,
    /// or "7 / 12" when there are more than the old page had dots for. Says
    /// which page it is, from 0; draws nothing for a single one.</summary>
    protected int Turn(string list, Box row, int count, int perPage, bool more = false, Action? last = null)
    {
        var pages = Math.Max(1, (count + perPage - 1) / perPage);
        var page = Math.Clamp(_turned.GetValueOrDefault(list), 0, pages - 1);
        if (more && page >= pages - 2) last?.Invoke();
        if (pages == 1 && !more) return page;
        B.Key("back a page", row.Left(120), "", () => _turned[list] = page - 1, icon: OldIcons.Left, usable: page > 0);
        B.Key("next page", row.End(120), "", () => _turned[list] = page + 1, icon: OldIcons.Right, usable: page < pages - 1);
        if (pages > MostDots || more)
        {
            B.Word("page", row.Inset(150, 0), $"{page + 1} / {pages}{(more ? "+" : "")}", 34, OldWatchUi.Align.Middle);
            return page;
        }
        const float apart = 56;
        for (var i = 0; i < pages; i++) Dot(i, row.X + row.W / 2 + (i - (pages - 1) / 2f) * apart, row.Y + row.H / 2, i == page ? 13 : 7);
        return page;
    }

    protected void FirstPageOf(string list) => _turned.Remove(list);
    protected void FirstPages() => _turned.Clear();

    private void Dot(int i, float x, float y, float r) =>
        B.Icon($"dot {i}", new(x - r, y - r, 2 * r, 2 * r), OldIcons.Draw("rooms dot", (px, py) => OldIcons.Disc(px, py, .5, .5, .48)));
}
