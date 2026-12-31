// The last tab of the old backpack, For This Room: what one bought in the shop
// of the room. The other tabs are still the game's own old page; this one had
// moved to a new page, so it is drawn here like Food and Other are there.
using System;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed class OldBackpackMenu : OldMenu
{
    private const float NoteHeight = 44, NoteGap = 10, UseWidth = 150;
    private const int Across = 2, Down = 3;

    private readonly IOldBackpackData _data;
    private string _note = "";
    private float _height;

    public OldBackpackMenu(IOldBackpackData data) => _data = data;

    protected override string Start(string arg) => "room";

    protected override void Closed() => _data.Close();

    protected override void Draw(Box all)
    {
        Title("Backpack");
        // The line at the bottom is always kept free, so nothing jumps.
        var telling = Math.Abs(_height - NoteHeight - NoteGap - all.H) < 1;
        if (!telling) _height = all.H;
        var page = all with { H = _height - NoteHeight - NoteGap };
        _note = "";
        var tabs = page.Top(TabHeight);
        Tab(0, "Tools", OldBackpackPage.Tools);
        Tab(1, "Skins", OldBackpackPage.Skins);
        Tab(2, "Food", OldBackpackPage.Food);
        Tab(3, "Other", OldBackpackPage.Other);
        B.Key("tab room", tabs.Part(4, 5), "For This Room", () => { }, OldPaint.Main, size: 30);
        ForThisRoom(page.Below(TabHeight, 20));
        if (!telling && _note.Length > 0) B.Word("note", page.Below(page.H, NoteGap) with { H = NoteHeight }, _note, 28, OldWatchUi.Align.Middle, shrink: 20, color: OldPaint.Heading);

        void Tab(int i, string name, OldBackpackPage to) => B.Key("tab " + name, tabs.Part(i, 5), name, () => _data.OpenPage(to), OldPaint.Go, size: 30);
    }

    private void ForThisRoom(Box page)
    {
        if (_data.Problem() is { } problem)
        {
            Middle(page.Above(150), problem);
            B.Key("again", page.Foot(120).Inset(420, 20), "Try Again", _data.Reload, OldPaint.Main);
            return;
        }
        if (_data.Items() is not { } items) { Middle(page, "Loading your things for this room…"); return; }
        if (items.Count == 0)
        {
            Middle(page.Above(150), $"You have nothing for ^{_data.RoomName} yet." + (_data.HasShop ? " What you buy in its shop shows up here." : ""));
            if (_data.HasShop) B.Key("shop", page.Foot(120).Inset(380, 15), "Open Room Shop", OpenShop, OldPaint.Main);
            return;
        }

        var top = page.Top(72);
        var words = B.Field("search", top.LeftOf(_data.HasShop ? 300 : 0, _data.HasShop ? OldBoard.Gap : 0), "Search your things for this room").Trim();
        if (_data.HasShop) B.Key("shop", top.End(300), "Room Shop", OpenShop, OldPaint.Go);

        var found = items.Where(i => i.Name.Contains(words, StringComparison.OrdinalIgnoreCase)).ToList();
        var body = page.Below(72, 20);
        var foot = body.Foot(ToolHeight);
        var list = body.Above(ToolHeight, 18);
        if (found.Count == 0) Middle(list, $"Nothing here is called \"{Short(words, 40)}\".");
        const int each = Across * Down;
        var turned = Pages("items", foot, found.Count, each);
        for (var i = 0; i < each && turned * each + i < found.Count; i++) Item("item " + i, list.Cell(i, Across, Down, 20), found[turned * each + i]);
        B.Word("where", foot.LeftOf(300), $"These only work in ^{_data.RoomName}.", 26, shrink: 20);
    }

    /// <summary>As Food and Other have them: the thing at the left, its name,
    /// how many there are, and the button in the corner.</summary>
    private void Item(string id, Box at, OldBackpackItem item)
    {
        B.Panel(id + " panel", at);
        B.Tile(id + " picture", at.Left(at.H), item.Picture, item.Name, () => OldMenus.Open("room-shop", $"{_data.RoomId}:consumable:{item.Id}"), _data.HasShop);
        var words = at.RightOf(at.H, 24).LeftOf(0, 16);
        const float foot = 62, name = 36;
        B.Word(id + " name", words.Top(name), item.Name, 30, shrink: 20);
        var middle = words.Below(name, 0).Above(foot, 0);
        if (item.Description.Length > 0) B.Word(id + " about", middle, Short(item.Description, 76), 20, OldWatchUi.Align.TopLeft, wrap: true);

        var (says, use) = item.State switch
        {
            OldBackpackState.Active => ("", "Active"),
            OldBackpackState.Starting => ("Starting…", "Use"),
            _ => (item.Failed ? "It didn't start" : item.MayUse ? "" : "Not right now", item.Failed ? "Try Again" : "Use"),
        };
        var row = words.Foot(foot).Above(6, 0);
        B.Word(id + " count", row.Left(90), "x" + item.Count, 32, shrink: 20);
        B.Word(id + " says", row.RightOf(90, 8).LeftOf(UseWidth, 16), says, 24, shrink: 20, color: OldPaint.Heading);
        B.Key(id + " use", words.Foot(foot).End(UseWidth), use, () => Use(item), item.State == OldBackpackState.Active ? OldPaint.Main : OldPaint.Tool, size: 30,
            usable: item is { State: OldBackpackState.Ready, MayUse: true, Count: > 0 });
        if (item.Failed) _note = "If it keeps failing, leave a comment for the owner of the room.";
    }

    private void Use(OldBackpackItem item) => _data.Use(item.Id, problem => Say(problem ?? $"Used {Short(item.Name, 40)}."));

    private void OpenShop() => OldMenus.Open("room-shop", _data.RoomId);

    private static string Short(string text, int most) => text.Length <= most ? text : text[..(most - 1)].TrimEnd() + "…";
}
