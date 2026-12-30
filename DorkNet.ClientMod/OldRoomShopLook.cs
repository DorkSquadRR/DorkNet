// What the pages of the room shop have in common: the old store's cards,
// arrows with dots, plates, and the line above the buttons.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace DorkNet.ClientMod;

internal abstract class OldRoomShopLook : OldMenu
{
    protected const float FootHeight = 90, NoteHeight = 44, Small = 8, ToolTall = 66, Between = 22, Turning = 76, CardGap = 18, CardKey = 128, PlateGap = 12, LowPlate = 62;
    private const float TellSeconds = 6;
    private const int MostDots = 9;

    private readonly Dictionary<string, int> _page = new();
    private readonly Dictionary<string, string> _seen = new();
    private string _told = "", _toldIn = "", _busy = "";
    private bool _wrong;
    private float _toldUntil;
    private int _run;

    protected bool Busy => _busy.Length > 0;

    /// <summary>Forgets what was going on, for when the menu is opened anew.</summary>
    protected void Forget()
    {
        _run++;
        (_told, _busy) = ("", "");
        _page.Clear();
        _seen.Clear();
    }

    // ── Words ──

    protected static string Number(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    protected static (string Name, string Of) Parts(string text) => text.IndexOf(':') is var at and >= 0 ? (text[..at], text[(at + 1)..]) : (text, "");

    protected static Box Center(Box row, float width) => row with { X = row.X + (row.W - width) / 2, W = width };

    // ── The line above the buttons ──

    /// <summary>For this view only.</summary>
    /// <param name="wrong">It stays until something else happens.</param>
    protected void Tell(string text, bool wrong = false) => (_told, _toldIn, _toldUntil, _wrong) = (text, View, Now + TellSeconds, wrong);

    protected void TellNothing() => _told = "";

    private void Note(Box at, string otherwise)
    {
        var told = _told.Length > 0 && _toldIn == View && (_wrong || Now < _toldUntil);
        var text = Busy ? _busy : told ? _told : otherwise;
        if (text.Length > 0) B.Word("note", at, text, 28, OldWatchUi.Align.Middle, wrap: true, shrink: 20, color: OldPaint.Heading);
    }

    /// <summary>The page without its line and, below that, its buttons.</summary>
    protected Box WithFoot(Box all, out Box foot, string note = "")
    {
        foot = all.Foot(FootHeight);
        Note(all.Above(FootHeight, 14).Foot(NoteHeight), note);
        return all.Above(FootHeight + NoteHeight, 14 + Small);
    }

    /// <summary>One at a time. An answer that comes after the menu was opened
    /// for something else is dropped; one that comes on another page is told
    /// at the bottom of it.</summary>
    protected void Do(string doing, Action<Action<string?>> act, string done, Action? then = null)
    {
        if (Busy) return;
        TellNothing();
        _busy = doing;
        var (run, view) = (++_run, View);
        act(problem =>
        {
            if (run != _run) return;
            _busy = "";
            if (View != view) { Say(problem ?? done); return; }
            if (problem is not null) Tell(problem, wrong: true);
            else
            {
                if (done.Length > 0) Tell(done);
                then?.Invoke();
            }
        });
    }

    // ── Waiting ──

    /// <summary>What a page shows until what it needs is there.</summary>
    protected void Waiting(Box at, string text, string? problem, Action again)
    {
        if (problem is null) { Middle(at, text); return; }
        var mid = at with { Y = at.Y + Math.Max(0, at.H - 320) / 2, H = Math.Min(320, at.H) };
        Middle(mid.Above(90, 20), problem);
        B.Key("again", Center(mid.Foot(90), 360), "Try Again", again, OldPaint.Main);
    }

    /// <summary>A line in the middle, and what one can do about it below.</summary>
    protected void Dead(Box at, string text, string key, Action press, float wide = 440)
    {
        var mid = at with { Y = at.Y + Math.Max(0, at.H - 340) / 2, H = Math.Min(340, at.H) };
        Middle(mid.Above(90, 20), text);
        B.Key("way out", Center(mid.Foot(90), wide), key, press, OldPaint.Main);
    }

    // ── Pages ──

    /// <summary>The old way to turn pages: wide arrows and a dot for each
    /// page. Too many pages for dots are counted.</summary>
    protected int Turn(Box row, int count, int perPage)
    {
        var view = View;
        var pages = Math.Max(1, (count + perPage - 1) / perPage);
        var page = Math.Clamp(_page.GetValueOrDefault(view), 0, pages - 1);
        if (pages == 1) return page;
        const float arrow = 110, dot = 16, step = 34;
        B.Key("page back", row.Left(arrow), "", () => _page[view] = page - 1, icon: OldIcons.Left, usable: page > 0);
        B.Key("page next", row.End(arrow), "", () => _page[view] = page + 1, icon: OldIcons.Right, usable: page < pages - 1);
        if (pages > MostDots)
        {
            B.Word("page", row.Inset(arrow + 10, 0), $"{page + 1} / {pages}", 32, OldWatchUi.Align.Middle);
            return page;
        }
        var x = row.X + (row.W - step * (pages - 1) - dot) / 2;
        for (var i = 0; i < pages; i++)
            B.Panel("dot " + i, new(x + i * step, row.Y + (row.H - dot) / 2, dot, dot), OldPaint.White, i == page ? 1 : 0.3f);
        return page;
    }

    protected void FirstPage() => _page.Remove(View);

    // ── Fields ──

    /// <summary>A field for a value that buttons can change too: what the
    /// player types comes back, and what was changed elsewhere is written in.</summary>
    protected string Edited(string id, Box at, string hint, string value, int limit = 0, bool lines = false)
    {
        if (!_seen.TryGetValue(id, out var seen))
        {
            B.Field(id, at, hint, value, limit, lines);
            B.SetField(id, value);
            return _seen[id] = value;
        }
        var text = B.Field(id, at, hint, "", limit, lines);
        if (text != seen) return _seen[id] = text;
        if (value != seen) B.SetField(id, _seen[id] = value);
        return value;
    }

    /// <summary>All fields take what they are given the next time.</summary>
    protected void Refill() => _seen.Clear();

    // ── Plates ──

    protected void Plate(string id, Box at, string text, float size, OldWatchUi.Align align = OldWatchUi.Align.Left, float shrink = 22, bool wrap = false, int color = OldPaint.White)
    {
        B.Panel(id + " plate", at);
        B.Word(id, at.Inset(20, 6), text, size, align, wrap, shrink, color);
    }

    /// <summary>An amount, after the token if it's in tokens.</summary>
    protected void Amount(string id, Box at, string text, bool tokens, float size, int color = OldPaint.White)
    {
        var side = Math.Min(at.H, size * 1.2f);
        if (tokens) B.Icon(id + " token", at.Left(side) with { Y = at.Y + (at.H - side) / 2, H = side }, OldIcons.Token);
        B.Word(id, tokens ? at.RightOf(side, 10) : at, text, size, shrink: 20, color: color);
    }

    // ── Cards ──

    /// <summary>A thing in a list, as the old store had them: its picture to
    /// press, name, price, and one button.</summary>
    protected void Card(string id, Box at, string? picture, string name, string price, bool tokens, string mark, Action press, string key, Action? act, int color = OldPaint.Go, bool usable = true, string none = "No picture")
    {
        B.Panel(id + " plate", at);
        B.Tile(id, at.Left(at.H).Inset(6, 6), picture, none, press);
        var words = at.RightOf(at.H, 14).LeftOf(16, 0).Inset(0, 8);
        if (act is not null)
        {
            var tall = Math.Min(66, words.H);
            B.Key(id + " key", words.End(CardKey) with { Y = at.Y + (at.H - tall) / 2, H = tall }, key, act, color, size: 30, usable: usable);
            words = words.LeftOf(CardKey, 14);
        }
        const float low = 34;
        B.Word(id + " name", words.Above(low, 2), name, 28, wrap: true, shrink: 22);
        var foot = words.Foot(low);
        if (price.Length == 0) { B.Word(id + " mark", foot, mark, 25, shrink: 20, color: OldPaint.Heading); return; }
        if (mark.Length == 0) { Amount(id + " price", foot, price, tokens, 26); return; }
        Amount(id + " price", foot.Part(0, 2, 10), price, tokens, 26);
        B.Word(id + " mark", foot.Part(1, 2, 10), mark, 24, OldWatchUi.Align.Right, shrink: 20, color: OldPaint.Heading);
    }

    /// <summary>What several buttons in a row do, the main one last.</summary>
    protected void Foot(Box foot, IReadOnlyList<(string Id, string Name, Action Press, int Color, bool Usable)> keys)
    {
        var row = keys.Count == 1 ? Center(foot, 440) : foot;
        for (var i = 0; i < keys.Count; i++) B.Key(keys[i].Id, row.Part(i, keys.Count), keys[i].Name, keys[i].Press, keys[i].Color, usable: keys[i].Usable);
    }
}
