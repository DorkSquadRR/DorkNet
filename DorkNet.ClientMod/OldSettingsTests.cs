// The A/B tests on the old watch's settings page: the player's own choice for
// each, on top of the server's. The new watch has a page of its own for them,
// SplitTestsPage. Which watch there is, is one of them too, so this is the
// way back to the new one: that choice is at the top.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldSettingsMenu
{
    private const string Changed = "changed", SearchField = "test search", WatchTitle = "Old or new watch";
    private const float LineHeight = 66, LineGap = 12, TitleHeight = 40, TitleSpace = 14, Choices = 800, DefaultWidth = 230;

    private static readonly (OldSettingsWatch Watch, string Name)[] Watches =
    {
        (OldSettingsWatch.Default, "Default"), (OldSettingsWatch.Old, "Old watch"), (OldSettingsWatch.New, "New watch"),
    };

    /// <summary>A line of a list; without a test it's the choice of watch.</summary>
    private readonly record struct Line(string Title, string Note, OldSettingsTest? Test);

    private string _search = "";
    /// <summary>What was changed when that list was opened: what one resets
    /// there stays, to be changed again.</summary>
    private IReadOnlyList<OldSettingsTest> _changed = Array.Empty<OldSettingsTest>();

    private bool Testable => (_data.Has & OldSettingsHas.Tests) != 0 && _data.Tests.Count > 0;

    private void Tests(Box at)
    {
        if (View == OldSettingsTable.Tests) { AllTests(at); return; }
        var area = View[(OldSettingsTable.Tests.Length + 1)..];
        var changes = area == Changed;
        var row = at.Top(HeadingRow);
        B.Word("heading", row.LeftOf(changes ? 580 : 300), changes ? "Changed by you" : area, 36, color: OldPaint.Heading, shrink: 24);
        var list = Footed(at.Below(HeadingRow, 14));
        var lines = (changes ? _changed : _data.Tests.Where(t => t.Area == area)).Select(t => new Line(t.Title, t.Note, t)).ToList();
        if (lines.Count == 0) { Middle(list, "You haven't changed anything."); return; }
        if (changes) B.Key("reset", row.LeftOf(300).End(250), "Reset all", () => Confirm(
            "Put everything you changed here back to the default?" + (_data.Watch == OldSettingsWatch.Default ? "" : " That includes your choice of watch."), "Reset all", () =>
            {
                _data.ResetTests(Say);
                _changed = Array.Empty<OldSettingsTest>();
            }, danger: true), size: 30);
        Lines(list, row, lines);
    }

    /// <summary>Which watch, a search, and the groups.</summary>
    private void AllTests(Box at)
    {
        const float field = 480, picks = 96;
        var row = at.Top(76);
        var typed = B.Field(SearchField, row.End(field).LeftOf(76, 12), "Search tests").Trim();
        if (typed != _search) { _search = typed; FirstPage("lines"); }
        B.Key("search off", row.End(76), "", ForgetSearch, icon: OldIcons.Close, usable: _search.Length > 0);
        var rest = at.Below(76, 16);
        if (_search.Length >= 2)
        {
            var found = Found();
            B.Word("heading", row.LeftOf(field).LeftOf(300), "Found", 36, color: OldPaint.Heading);
            if (found.Count == 0) Middle(rest, "Nothing found.");
            else Lines(Footed(rest), row.LeftOf(field), found);
            return;
        }

        B.Word("heading", row.LeftOf(field), WatchTitle, 36, color: OldPaint.Heading);
        var watch = _data.Watch;
        var keys = rest.Top(picks);
        for (var i = 0; i < Watches.Length; i++)
        {
            var (which, name) = Watches[i];
            B.Key("watch " + i, keys.Part(i, Watches.Length), name, () => _data.PickWatch(which, Say), which == watch ? OldPaint.Main : OldPaint.Tool, size: 38, icon: which == watch ? OldIcons.Check : null);
        }
        B.Word("watch why", rest.Below(picks, 8).Top(38), watch == OldSettingsWatch.Mixed
            ? "Right now you have a mix: some of its settings are your own. Restart the game after changing this."
            : "Restart the game after changing this. Default is what this server picked.", 26, Middle_, shrink: 20, color: _data.TestsWantRestart ? OldPaint.Heading : OldPaint.White);

        rest = rest.Below(picks + 46, 22);
        B.Word("tests heading", rest.Left(300).Top(64), "All A/B tests", 36, color: OldPaint.Heading);
        B.Word("tests state", rest.RightOf(300, 10).Top(64), State(false), 24, wrap: true, shrink: 20, color: StateColor);
        rest = rest.Below(64, 14);
        var groups = _data.Tests.GroupBy(t => t.Area).ToList();
        const int columns = 3;
        var rows = groups.Count / columns + 1;
        Box Place(int i) => rest.Row(i / columns, rows, 16).Part(i % columns, columns);
        var all = 0;
        for (var i = 0; i < groups.Count; i++)
        {
            var (area, own) = (groups[i].Key, groups[i].Count(_data.IsOwn));
            all += own;
            B.Key("group " + i, Place(i), area, () => Enter($"{OldSettingsTable.Tests}:{area}"), OldPaint.Go, size: 30,
                detail: own == 0 ? $"{groups[i].Count()} settings" : $"{groups[i].Count()} settings, {own} changed");
        }
        B.Key("changed", Place(rows * columns - 1), "Changed by you", () =>
        {
            _changed = _data.Tests.Where(_data.IsOwn).ToList();
            Enter($"{OldSettingsTable.Tests}:{Changed}");
        }, OldPaint.Go, size: 30, detail: all switch { 0 => "nothing yet", 1 => "1 setting", _ => $"{all} settings" });
    }

    private void ForgetSearch()
    {
        if (_search.Length == 0) return;
        _search = "";
        B.SetField(SearchField, "");
    }

    private List<Line> Found()
    {
        bool Fits(string text) => text.Contains(_search, StringComparison.OrdinalIgnoreCase);
        var found = _data.Tests.Where(t => Fits(t.Title) || Fits(t.Name) || Fits(t.Id)).Select(t => new Line(t.Title, t.Note, t)).ToList();
        if (Fits(WatchTitle) || Watches.Any(w => Fits(w.Name))) found.Insert(0, new Line(WatchTitle, "Restart the game after changing this.", null));
        return found;
    }

    /// <summary>Says below a list whether what one does has an effect;
    /// returns what's left above.</summary>
    private Box Footed(Box at)
    {
        B.Word("tests state", at.Foot(34), State(true), 26, Middle_, shrink: 20, color: StateColor);
        return at.Above(34, 12);
    }

    private int StateColor => _data.TestsRun && !_data.TestsWantRestart ? OldPaint.White : OldPaint.Heading;

    private string State(bool brief) =>
        !_data.TestsRun ? brief ? "The tests aren't running, so nothing here has an effect." : "The tests aren't running, so nothing here has an effect: the game couldn't get them from this server."
        : _data.TestsWantRestart ? brief ? "Saved. Restart the game to see all of it." : "Saved. Restart the game to see all of it: some changes show when you open a page again, others only after a restart."
        : brief ? "Only for you, on this PC. Some changes need a restart of the game." : "Only for you, on this PC. Rec Room never finished many of these. Some changes need a restart of the game.";

    /// <summary>Tests with their settings, page by page. A test that goes on
    /// has its name on the next page too.</summary>
    private void Lines(Box at, Box pager, IReadOnlyList<Line> lines)
    {
        var pages = new List<List<(Line Line, bool Titled, float Y)>> { new() };
        var y = 0f;
        for (var i = 0; i < lines.Count; i++)
        {
            var titled = i == 0 || lines[i].Title != lines[i - 1].Title;
            var needs = LineHeight + (titled ? TitleHeight + (y > 0 ? TitleSpace : 0) : 0);
            if (y > 0 && y + needs > at.H)
            {
                pages.Add(new());
                (y, titled) = (0, true);
            }
            if (titled) y += TitleHeight + (y > 0 ? TitleSpace : 0);
            pages[^1].Add((lines[i], titled, y));
            y += LineHeight + LineGap;
        }
        var page = pages[Pages("lines", pager, pages.Count, 1)];
        for (var i = 0; i < page.Count; i++)
        {
            var (line, titled, top) = page[i];
            var row = (at with { Y = at.Y + top }).Top(LineHeight);
            if (titled) B.Word("title " + i, row with { Y = row.Y - TitleHeight, H = TitleHeight - 4 }, line.Note.Length > 0 ? $"{line.Title}. {line.Note}" : line.Title, 28, shrink: 22, color: OldPaint.Heading);
            if (line.Test is { } test) TestLine("line " + i, row, test);
            else WatchLine("line " + i, row);
        }
    }

    private void WatchLine(string id, Box row)
    {
        B.Word(id + " name", row.LeftOf(Choices, 20), "Watch", 30);
        for (var i = 0; i < Watches.Length; i++)
        {
            var (which, name) = Watches[i];
            B.Key($"{id} watch {i}", row.End(Choices).Part(i, Watches.Length, 16), name, () => _data.PickWatch(which, Say), which == _data.Watch ? OldPaint.Main : OldPaint.Tool, size: 28);
        }
    }

    /// <summary>A setting: its name, the default, and what else it can be.</summary>
    private void TestLine(string id, Box row, OldSettingsTest test)
    {
        var (own, otherwise, fromServer) = _data.TestValue(test);
        B.Word(id + " name", row.LeftOf(Choices, 20), test.Name, 28, wrap: true, shrink: 22);
        var choices = row.End(Choices);
        B.Key(id + " default", choices.Left(DefaultWidth), fromServer ? "Server" : "Default", () => _data.SetTest(test, null, Say), own is null ? OldPaint.Main : OldPaint.Tool, size: 28, detail: otherwise);
        choices = choices.RightOf(DefaultWidth, 16);
        if (test.Options.Count == 0)
        {
            var now = own ?? (float.TryParse(otherwise, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? otherwise : "?");
            B.Key(id + " less", choices.Left(120), "", () => _data.StepTest(test, -1, Say), icon: OldIcons.Minus);
            B.Word(id + " value", choices.Inset(130, 0), now, 32, Middle_, shrink: 22, color: own is null ? OldPaint.White : OldPaint.Heading);
            B.Key(id + " more", choices.End(120), "", () => _data.StepTest(test, 1, Say), icon: OldIcons.Plus);
            return;
        }
        for (var i = 0; i < test.Options.Count; i++)
        {
            var (value, name) = test.Options[i];
            B.Key($"{id} option {i}", choices.Part(i, test.Options.Count, 14), name, () => _data.SetTest(test, value, Say), own == value ? OldPaint.Main : OldPaint.Tool, size: 28);
        }
    }
}
