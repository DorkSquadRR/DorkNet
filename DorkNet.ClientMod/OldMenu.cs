// What every menu on the old watch has in common: a header with Back, views
// to go between, pages to turn, questions to answer.
//
// The old watch doesn't scroll and has no drop-downs. Lists turn over, with
// arrows; a choice gets a view of its own, and Back leads to where it was
// opened.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

/// <summary>From one menu to another, by name.</summary>
internal static class OldMenus
{
    /// <summary>Opens a menu on top of this one. What <paramref name="arg"/>
    /// means is up to that menu; Back returns here.</summary>
    public static Action<string, string> Open = (_, _) => { };
    /// <summary>Closes the watch, as if the player had.</summary>
    public static Action CloseWatch = () => { };
}

internal abstract class OldMenu
{
    protected const float Side = 40, Edge = 12, Gap = OldBoard.Gap, TabHeight = 66, ToolHeight = 62, ArrowWidth = 76, RowHeight = 76;
    private const float NoticeSeconds = 5;

    private readonly Stack<string> _trail = new();
    private readonly Dictionary<string, int> _turned = new();
    private (string Text, string Yes, bool Danger, Action Do)? _question;
    private string _notice = "", _title = "";
    private float _noticeUntil;
    private Action<string>? _setTitle;
    private Action? _leave;

    protected OldBoard B { get; private set; } = null!;
    /// <summary>Seconds since the game started.</summary>
    protected float Now { get; private set; }
    /// <summary>What the menu shows; its own words, such as "photos:12".</summary>
    protected string View { get; private set; } = "";

    /// <summary>Called when the menu is opened; the view to begin with.</summary>
    protected abstract string Start(string arg);

    /// <summary>Draws the view, ten times a second. Never wait in here.</summary>
    protected abstract void Draw(Box all);

    /// <summary>When it's no longer on show; let go of what costs something.</summary>
    protected virtual void Closed() { }

    // ── For the host ──

    internal void Attach(OldBoard board, Action<string> title, Action? leave = null) => (B, _setTitle, _title, _leave) = (board, title, "", leave);
    internal void Begin(string arg)
    {
        _trail.Clear();
        _turned.Clear();
        (_question, _notice) = (null, "");
        View = Start(arg);
    }
    internal void End() => Closed();

    /// <summary>False when there is nothing left to go back to in here.</summary>
    internal bool GoBack()
    {
        if (_question is not null) { _question = null; return true; }
        if (_trail.Count == 0) return false;
        View = _trail.Pop();
        return true;
    }

    internal void Update(float now, float height)
    {
        Now = now;
        B.Begin();
        var all = new Box(Side, Edge, OldBoard.Width - 2 * Side, height - 2 * Edge);
        if (_question is { } q) Ask(all, q);
        else
        {
            if (now < _noticeUntil)
            {
                B.Word("notice", all.Foot(44), _notice, 30, OldWatchUi.Align.Middle, shrink: 20, color: OldPaint.Heading);
                all = all.Above(44, 10);
            }
            Draw(all);
        }
        B.End(now);
    }

    private void Ask(Box all, (string Text, string Yes, bool Danger, Action Do) q)
    {
        B.Word("question", all.Inset(120, 0) with { H = all.H * 0.55f }, q.Text, 40, OldWatchUi.Align.Middle, wrap: true, shrink: 28);
        var row = (all.Inset(200, 0) with { Y = all.Y + all.H * 0.6f }).Top(90);
        B.Key("no", row.Part(0, 2), "Cancel", () => _question = null, OldPaint.Go);
        B.Key("yes", row.Part(1, 2), q.Yes, () => { _question = null; q.Do(); }, q.Danger ? OldPaint.Danger : OldPaint.Main);
    }

    // ── Getting around ──

    protected void Title(string title)
    {
        if (title != _title) _setTitle?.Invoke(_title = title);
    }

    /// <summary>One further in; Back returns to this view.</summary>
    protected void Enter(string view)
    {
        _trail.Push(View);
        _turned.Remove(view);
        View = view;
    }

    /// <summary>To another view on the same level.</summary>
    protected void Go(string view)
    {
        _trail.Clear();
        View = view;
    }

    /// <summary>Another view in place of this one; Back leads where it did.</summary>
    protected void Swap(string view) => View = view;

    protected void Back()
    {
        if (_trail.Count > 0) View = _trail.Pop();
    }

    /// <summary>Off this menu, to what was on the watch before it.</summary>
    protected void Leave() => _leave?.Invoke();

    /// <summary>Asks before it does something.</summary>
    protected void Confirm(string question, string yes, Action act, bool danger = false) => _question = (question, yes, danger, act);

    /// <summary>A line at the bottom for a few seconds: what was done, or
    /// what went wrong and what to do about it.</summary>
    protected void Say(string text) => (_notice, _noticeUntil) = (text, Now + NoticeSeconds);

    // ── What most views need ──

    /// <summary>A row of tabs; the open one is orange.</summary>
    protected void Tabs(Box row, params (string Name, string View)[] tabs) => TabRow(row, tabs, Go);

    /// <summary>The same for tabs further in: Back still leads out of them.</summary>
    protected void InnerTabs(Box row, params (string Name, string View)[] tabs) => TabRow(row, tabs, Swap);

    private void TabRow(Box row, (string Name, string View)[] tabs, Action<string> go)
    {
        for (var i = 0; i < tabs.Length; i++)
        {
            var view = tabs[i].View;
            B.Key("tab " + view, row.Part(i, tabs.Length), tabs[i].Name, () => go(view), view == View ? OldPaint.Main : OldPaint.Go, size: 32);
        }
    }

    /// <summary>Arrows and "2 of 5" at the end of a row, 300 wide; which page
    /// it is, from 0. Draws nothing for a single page. <paramref name="more"/>:
    /// there is more to load, <paramref name="last"/> hears that the last page
    /// is on show.</summary>
    protected int Pages(string id, Box row, int count, int perPage, bool more = false, Action? last = null)
    {
        var pages = Math.Max(1, (count + perPage - 1) / perPage);
        var page = Math.Clamp(_turned.GetValueOrDefault(View + id), 0, pages - 1);
        if (page >= pages - 1 && more) last?.Invoke();
        if (pages == 1 && !more) return page;
        var at = row.End(300);
        var key = View + id;
        if (page > 0) B.Key(id + " back", at.Left(ArrowWidth), "", () => _turned[key] = page - 1, icon: OldIcons.Left);
        B.Word(id + " page", at with { X = at.X + ArrowWidth + 10, W = at.W - 2 * ArrowWidth - 20 }, $"{page + 1} of {pages}{(more ? "+" : "")}", 30, OldWatchUi.Align.Middle, shrink: 20);
        if (page < pages - 1) B.Key(id + " next", at.End(ArrowWidth), "", () => _turned[key] = page + 1, icon: OldIcons.Right);
        return page;
    }

    protected void FirstPage(string id) => _turned.Remove(View + id);

    /// <summary>A name with a box to tick at the end of the row. A
    /// <paramref name="detail"/> explains it in a second line.</summary>
    protected void Toggle(string id, Box row, string name, bool on, Action<bool> set, string detail = "", bool usable = true)
    {
        var words = row.LeftOf(ArrowWidth, 20);
        if (detail.Length == 0) B.Word(id + " name", words, name, 32, shrink: 22);
        else
        {
            B.Word(id + " name", words.Top(row.H * 0.56f), name, 32, shrink: 22);
            B.Word(id + " detail", words with { Y = row.Y + row.H * 0.56f, H = row.H * 0.44f }, detail, 24, shrink: 20);
        }
        B.Key(id, row.End(ArrowWidth) with { Y = row.Y + (row.H - Math.Min(row.H, 62)) / 2, H = Math.Min(row.H, 62) }, "", () => set(!on),
            on ? OldPaint.Main : OldPaint.Tool, icon: on ? OldIcons.Check : Unticked, usable: usable);
    }

    private static object Unticked => OldIcons.Draw("unticked", (x, y) => OldIcons.Less(OldIcons.Rect(x, y, .1, .1, .9, .9, .12), OldIcons.Rect(x, y, .2, .2, .8, .8, .06)));

    /// <summary>A name, and arrows to go through its choices.</summary>
    protected void Choice(string id, Box row, string name, string value, Action<int> step, bool usable = true)
    {
        var at = row.End(420);
        B.Word(id + " name", row.LeftOf(420, 20), name, 32, shrink: 22);
        B.Key(id + " less", at.Left(ArrowWidth), "", () => step(-1), icon: OldIcons.Left, usable: usable);
        B.Word(id + " value", at.Inset(ArrowWidth + 10, 0), value, 30, OldWatchUi.Align.Middle, shrink: 20);
        B.Key(id + " more", at.End(ArrowWidth), "", () => step(1), icon: OldIcons.Right, usable: usable);
    }

    /// <summary>A name, a slider, and what it's at in words.</summary>
    protected void Level(string id, Box row, string name, float value, string says, Action<float> moved, bool usable = true, Action? left = null)
    {
        B.Word(id + " name", row.Left(430), name, 32, shrink: 22);
        B.Slider(id, row.Inset(0, Math.Max(0, (row.H - 56) / 2)) with { X = row.X + 450, W = row.W - 450 - 150 }, value, moved, usable, left);
        B.Word(id + " value", row.End(130), says, 30, OldWatchUi.Align.Right, shrink: 20);
    }

    /// <summary>A line in the middle: loading, empty, or what went wrong.</summary>
    protected void Middle(Box all, string text) => B.Word("message", all, text, 36, OldWatchUi.Align.Middle, wrap: true, shrink: 26);

    /// <summary>A room: its picture to press, its name, and a line below, such
    /// as who made it or how many are in it. 16:9 fits best.</summary>
    protected void RoomCard(string id, Box at, string? picture, string name, string detail, Action press)
    {
        const float words = 74;
        B.Tile(id, at.Above(words, 14), picture, name, press);
        B.Word(id + " name", at.Foot(words).Top(40), name, 28, OldWatchUi.Align.Middle, shrink: 20);
        B.Word(id + " detail", at.Foot(32), detail, 23, OldWatchUi.Align.Middle, shrink: 20);
    }

    /// <summary>A player's picture to press. Who never chose one has none.</summary>
    protected void Face(string id, Box at, string? picture, Action press)
    {
        if (picture is not null) B.Tile(id, at, picture, "", press);
        else B.Key(id + " no picture", at, "", press, OldPaint.Go, icon: OldIcons.Person);
    }

    /// <summary>A player: picture and name to press, and a line about them.
    /// Leaves <paramref name="end"/> free for buttons at the end of the row.</summary>
    protected void PersonRow(string id, Box row, string? picture, string name, string detail, Action press, float end = 0)
    {
        var side = row.H;
        Face(id, row.Left(side), picture, press);
        var words = row with { X = row.X + side + 26, W = row.W - side - 26 - end };
        B.Word(id + " name", detail.Length > 0 ? words.Top(row.H * 0.56f) : words, name, 32, shrink: 22);
        if (detail.Length > 0) B.Word(id + " detail", words with { Y = row.Y + row.H * 0.56f, H = row.H * 0.44f }, detail, 24, shrink: 20);
    }
}
