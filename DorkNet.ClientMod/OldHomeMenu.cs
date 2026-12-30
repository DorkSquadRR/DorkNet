// What the home page has no button for. The game's own home page of the old
// watch still works and stays; a button "More" in its grid opens this, made
// the same way: what waits for me at the top, and a grid of big buttons.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

internal sealed class OldHomeMenu : OldPeopleLook
{
    // The grid of the old home page.
    private const float Side200 = 200, Across = 50, Down = 40;
    private const int Columns = 5;

    private readonly IOldHomeData _data;
    public OldHomeMenu(IOldHomeData data) => _data = data;

    protected override string Start(string arg) => "more";

    protected override void Closed() => _data.Close();

    protected override void Draw(Box all)
    {
        Title("More");
        const float who = 120, news = 96;
        // Who never chose a picture has none, and the place would stay empty.
        if (_data.Picture is { } picture) B.Tile("me", all.Left(who).Top(who), picture, "", () => OldMenus.Open("me", ""));
        else B.Key("me no picture", all.Left(who).Top(who), "", () => OldMenus.Open("me", ""), OldPaint.Go, icon: OldIcons.Person);
        var words = all.Top(who).RightOf(who, 30);
        B.Word("name", words.Top(70), _data.Name, 56, shrink: 30);
        B.Word("username", words.Foot(44), "@" + _data.Username, 30, shrink: 20);

        News(all.Below(who, 28).Top(news));

        var keys = Keys();
        var grid = all.Below(who + 28 + news, 36);
        var rows = (keys.Count + Columns - 1) / Columns;
        var columns = (keys.Count + rows - 1) / rows;
        var size = Math.Min(Side200, (grid.H - (rows - 1) * Down) / rows);
        for (var i = 0; i < keys.Count; i++)
        {
            var (name, icon, press, color) = keys[i];
            var inRow = Math.Min(columns, keys.Count - i / columns * columns);
            var left = grid.X + (grid.W - inRow * size - (inRow - 1) * Across) / 2;
            B.Key("go " + name, new(left + i % columns * (size + Across), grid.Y + i / columns * (size + Down), size, size), name, press, color, 28, icon: icon, stacked: true);
        }
    }

    /// <summary>What waits, each with its number; pressing leads there.</summary>
    private void News(Box row)
    {
        var news = new List<(int Count, string One, string Many, string Menu, string Arg)>
        {
            (_data.FriendRequests, "friend request", "friend requests", "people", "pending"),
            (_data.Notifications, "notification", "notifications", "notifications", ""),
            (_data.Chats, "unread chat", "unread chats", "chat", ""),
            (_data.PartySize, "in your party", "in your party", "people", "party"),
            (_data.FriendsOnline ?? 0, "friend online", "friends online", "people", ""),
        };
        news.RemoveAll(n => n.Count <= 0 || n.Menu == "chat" && _data.Junior);
        if (news.Count == 0)
        {
            B.Word("nothing new", row, _data.FriendsOnline is null ? Loading : "Nothing new, and none of your friends is online.", 30, OldWatchUi.Align.Middle, shrink: 22);
            return;
        }
        for (var i = 0; i < news.Count; i++)
        {
            var (count, one, many, menu, arg) = news[i];
            var waits = menu == "chat" || menu == "notifications" || arg == "pending";
            B.Key("news " + many, row.Part(i, news.Count), count > 99 ? "99+" : count.ToString(), () => OldMenus.Open(menu, arg), waits ? OldPaint.Main : OldPaint.Go, 36, count == 1 ? one : many);
        }
    }

    private List<(string Name, object Icon, Action Press, int Color)> Keys()
    {
        var keys = new List<(string, object, Action, int)>();
        void Lead(string name, object icon, string menu, string arg = "") => keys.Add((name, icon, () => OldMenus.Open(menu, arg), OldPaint.Go));
        Lead("My Profile", OldIcons.Person, "me");
        Lead("Wardrobe", OldPeopleIcons.Clothes, "wardrobe");
        Lead("Photos", OldIcons.Camera, "photos");
        if (!_data.Junior) Lead("Creations", OldPeopleIcons.Blocks, "creations");
        if (!_data.Junior) Lead("Codes", OldPeopleIcons.Ticket, "codes");
        Lead("Settings", OldIcons.Gear, "settings");
        if (_data.CanSwitchAccount) keys.Add(("Switch Account", OldPeopleIcons.Switch, () => Confirm("Are you sure you would like to logout?", "Switch Account", _data.SwitchAccount), OldPaint.Tool));
        if (_data.CanQuit) keys.Add(("Quit Game", OldPeopleIcons.Leave, () => Confirm("Are you sure you would like to quit Rec Room?", "Quit Game", _data.Quit), OldPaint.Tool));
        return keys;
    }
}
