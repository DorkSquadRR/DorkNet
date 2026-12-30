// How the store looked on the 2022 watch: cards of two next to each other with
// "Try" on them, filters in three columns at the end, arrows with dots below.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DorkNet.ClientMod;

internal abstract class OldStoreLook : OldMenu
{
    protected const float TabTall = 64, ToolTall = 66, Between = 16, Turning = 62, GridWide = 720, EndWide = 440, CardGap = 18, TryWide = 76;
    private const int MostDots = 5;

    private readonly Dictionary<string, int> _turned = new();

    // ── Words ──

    protected static string Number(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    protected static string Short(int n) => n switch
    {
        >= 1_000_000 => (n / 100_000 / 10.0).ToString("0.#", CultureInfo.InvariantCulture) + "m",
        >= 10_000 => (n / 1_000).ToString(CultureInfo.InvariantCulture) + "k",
        >= 1_000 => (n / 100 / 10.0).ToString("0.#", CultureInfo.InvariantCulture) + "k",
        _ => n.ToString(CultureInfo.InvariantCulture),
    };

    protected static string Many(long n, string one) => $"{Number(n)} {one}{(n == 1 ? "" : "s")}";

    protected static string Time(TimeSpan left) =>
        left.TotalDays >= 2 ? Many((long)left.TotalDays, "day") : left.TotalHours >= 2 ? Many((long)left.TotalHours, "hour") : Many(Math.Max(1, (long)left.TotalMinutes), "minute");

    // ── Pages ──

    /// <summary>The arrows at the bottom, with a dot for each page between
    /// them, or "7 / 12" when there are more than the old page had dots for.
    /// Which page it is, from 0; draws nothing for a single one.</summary>
    protected int Turn(string list, Box row, int count, int perPage, bool more = false, Action? last = null, string id = "")
    {
        var pages = Math.Max(1, (count + perPage - 1) / perPage);
        var page = Math.Clamp(_turned.GetValueOrDefault(list), 0, pages - 1);
        if (more && page >= pages - 2) last?.Invoke();
        if (pages == 1 && !more) return page;
        B.Key(id + "back a page", row.Left(100), "", () => _turned[list] = page - 1, icon: OldIcons.Left, usable: page > 0);
        B.Key(id + "next page", row.End(100), "", () => _turned[list] = page + 1, icon: OldIcons.Right, usable: page < pages - 1);
        if (pages > MostDots || more) B.Word(id + "page", row.Inset(120, 0), $"{page + 1} / {pages}{(more ? "+" : "")}", 32, OldWatchUi.Align.Middle);
        else for (var i = 0; i < pages; i++) Dot(id + i, row.X + row.W / 2 + (i - (pages - 1) / 2f) * 56, row.Y + row.H / 2, i == page ? 13 : 7);
        return page;
    }

    protected void FirstPages() => _turned.Clear();

    /// <summary>Plates across each other: as round as plates get.</summary>
    private void Dot(string id, float x, float y, float r)
    {
        B.Panel($"dot {id} wide", new(x - r, y - r * 0.6f, 2 * r, 1.2f * r), OldPaint.White, 1);
        B.Panel($"dot {id} tall", new(x - r * 0.6f, y - r, 1.2f * r, 2 * r), OldPaint.White, 1);
        B.Panel($"dot {id} mid", new(x - r * 0.82f, y - r * 0.82f, 1.64f * r, 1.64f * r), OldPaint.White, 1);
    }

    // ── Cards ──

    /// <summary>A thing for sale: its picture to press, name, a word about it,
    /// what it costs, and one button.</summary>
    /// <param name="item">What the game draws when there is no picture.</param>
    protected void Card(string id, Box at, string? picture, long? item, string name, string mark, bool special, string price, bool tokens, Action press,
        string button = "", Action? act = null, bool on = false)
    {
        B.Panel(id + " plate", at);
        ItemTile(id, at.Left(at.H), picture, item, "No picture", press);
        var words = at.RightOf(at.H, 12).LeftOf(6, 0);
        var low = Math.Min(60, at.H / 2);
        B.Word(id + " name", words.Above(low, 2) with { Y = at.Y + 2 }, name, 24, wrap: true, shrink: 20);
        var foot = words.Foot(low);
        if (act is not null) B.Key(id + " try", foot.End(TryWide), button, act, on ? OldPaint.Main : OldPaint.Tool, size: 28);
        var left = act is not null ? foot.LeftOf(TryWide, 16) : foot;
        if (mark.Length > 0) B.Word(id + " mark", left.Top(low / 2), mark, 22, shrink: 20, color: special ? OldPaint.Heading : OldPaint.White);
        Price(id + " price", left.Foot(low / 2), price, tokens, 26);
    }

    /// <summary>An amount, after the picture of a token if it's in tokens.</summary>
    protected void Price(string id, Box at, string price, bool tokens, float size)
    {
        if (price.Length == 0) return;
        if (tokens) B.Icon(id + " token", at.Left(at.H), OldIcons.Token);
        B.Word(id, tokens ? at.RightOf(at.H, 6) : at, price, size, shrink: 18);
    }

    protected abstract bool DrawsItems { get; }
    protected abstract void DrawItem(object place, long id);

    /// <summary>A picture to press; the game's own drawing of an item goes on
    /// top of it.</summary>
    protected void ItemTile(string id, Box at, string? picture, long? item, string name, Action press)
    {
        var draws = picture is null && item is not null && DrawsItems;
        B.Tile(id, at, picture, draws ? "" : name, press);
        if (draws) DrawItem(B.PlaceOn(id, "item", Square(at)), item!.Value);
    }

    protected void ItemPicture(string id, Box at, OldStoreItem item)
    {
        if (item.Picture is null && DrawsItems) { B.Panel(id + " back", at, OldPaint.Panel, 0.3f); DrawItem(B.Place(id + " drawn", Square(at)), item.Id); }
        else B.Picture(id, at, item.Picture);
    }

    private static Box Square(Box at)
    {
        var side = Math.Min(at.W, at.H) - 8;
        return new(at.X + (at.W - side) / 2, at.Y + (at.H - side) / 2, side, side);
    }

    /// <summary>The place of a card in a grid.</summary>
    protected static Box CardAt(Box grid, int i, int columns, int rows) => grid.Cell(i, columns, rows, CardGap);

    /// <summary>A filter as the old page had it: a square with an icon, now
    /// with its name.</summary>
    protected void Filter(string id, Box at, string name, object? icon, bool on, Action press) =>
        B.Key(id, at, name, press, on ? OldPaint.Main : OldPaint.Tool, size: icon is null ? 25 : 22, icon: icon, stacked: icon is not null);

    /// <summary>Three pictures of what's in a list, and its name below; all
    /// lead there.</summary>
    protected void Quick(string id, Box at, string name, IReadOnlyList<OldStoreItem>? items, Action press)
    {
        const float words = 40;
        B.Panel(id + " plate", at);
        Pictures(id, at.Above(words + 4, 0).Inset(12, 10), items, name, press);
        B.Word(id + " name", at.Foot(words + 4).Inset(12, 0), name, 30, OldWatchUi.Align.Middle, shrink: 20);
    }

    protected void Pictures(string id, Box row, IReadOnlyList<OldStoreItem>? items, string name, Action press)
    {
        for (var i = 0; i < 3; i++)
        {
            var item = items is not null && i < items.Count ? items[i] : null;
            ItemTile($"{id} {i}", row.Part(i, 3, 18), item?.Picture, item?.Id, items is null ? "Loading..." : items.Count == 0 ? "Empty" : name, press);
        }
    }

    /// <summary>What a list or a page shows until it's there. False: there is
    /// something to draw.</summary>
    protected bool Waits(Box at, bool there, string? problem, Action again)
    {
        if (there) return false;
        if (problem is null) { Middle(at, "Loading..."); return true; }
        var tall = Math.Min(300, at.H);
        var mid = at with { Y = at.Y + (at.H - tall) / 2, H = tall };
        B.Word("message", mid.Above(80, 10), problem, 36, OldWatchUi.Align.Middle, wrap: true, shrink: 26);
        B.Key("again", mid.Foot(80) with { X = at.X + at.W / 2 - 130, W = 260 }, "Try Again", again, OldPaint.Main);
        return true;
    }
}
