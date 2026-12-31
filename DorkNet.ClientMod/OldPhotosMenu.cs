// Photos on the old watch: one's own, those of a player or a room, and the
// feed.
using System;

namespace DorkNet.ClientMod;

/// <summary>Opened with nothing (one's own photos), "feed", "of:" and an
/// account, "room:" and a room, or a photo's name.</summary>
internal sealed class OldPhotosMenu : OldPhotosPages
{
    private bool _ofMe;
    private string _player = "", _room = "";

    public OldPhotosMenu(IOldPhotosData photos) : base(photos) { }

    protected override string Start(string arg)
    {
        (_ofMe, Sort) = (false, OldPhotosSort.Newest);
        if (arg.Length == 0) return "mine";
        if (arg == "feed") return "feed";
        if (arg.StartsWith("of:")) { _player = arg[3..]; return "player"; }
        if (arg.StartsWith("room:")) { _room = arg[5..]; return "room"; }
        return "photo:" + arg;
    }

    protected override void Draw(Box all)
    {
        if (DrawShared(all)) return;
        switch (View)
        {
            case "feed": Feed(Tabbed(all)); break;
            case "here": Room(Tabbed(all), Photos.RoomHere ?? ""); break;
            case "room":
                Title(Photos.NameOf(OldPhotosFrom.Room, _room) is { } room ? $"Photos in ^{room}" : "Photos");
                Room(all, _room);
                break;
            case "player":
                Title(Photos.NameOf(OldPhotosFrom.Player, _player) is { } name ? $"Photos by {name}" : "Photos");
                SortKey(all.Top(ToolHeight).Left(300));
                Grid(all.Below(ToolHeight, 22), all.Top(ToolHeight), $"photos {Sort}", Photos.Photos(OldPhotosFrom.Player, _player, Sort, false), "Looks like this player hasn't taken any photos yet.", take: false);
                break;
            default: Mine(Tabbed(all)); break;
        }
    }

    private Box Tabbed(Box all)
    {
        Title("Photos");
        var row = all.Top(TabHeight);
        if (Photos.RoomHere is null) Tabs(row, ("My Photos", "mine"), ("Feed", "feed"));
        else Tabs(row, ("My Photos", "mine"), ("Feed", "feed"), ("This Room", "here"));
        return all.Below(TabHeight, 24);
    }

    private void Mine(Box at)
    {
        var tools = at.Top(ToolHeight);
        var list = Photos.Photos(OldPhotosFrom.Mine, "", Sort, false);
        // With no photos there is nothing to sort, and the big button is there.
        if (list is not { Items.Count: 0 })
        {
            SortKey(tools.Left(300));
            TakeKey(tools.RightOf(300).Left(330));
        }
        Grid(at.Below(ToolHeight, 22), tools, $"photos {Sort}", list,
            "Looks like you haven't taken any photos yet.\nWhy not take your first photo today?", take: true);
    }

    private void Room(Box at, string room)
    {
        var tools = at.Top(ToolHeight);
        SortKey(tools.Left(300));
        B.Key("of me", tools.RightOf(300).Left(260), "Photos of Me", () => _ofMe = !_ofMe, _ofMe ? OldPaint.Main : OldPaint.Tool, size: 28);
        var list = Photos.Photos(OldPhotosFrom.Room, room, Sort, _ofMe);
        Grid(at.Below(ToolHeight, 22), tools, $"photos {Sort} {_ofMe}", list,
            _ofMe ? "Looks like there's no photo of you here.\nIt's selfie time!" : "Looks like no one took a photo here.\nBe the first!", take: Photos.RoomHere == room);
    }

    // ── The feed ──

    private void Feed(Box at)
    {
        if (Photos.Feed is not { } feed) { Middle(at, "Loading the feed…"); return; }
        if (feed.Problem is { } problem) { Failed(at, problem, feed.Retry); return; }
        if (feed.Items.Count == 0)
        {
            Middle(at.Top(at.H * .5f), "There's nothing in the feed yet.\nPhotos that everyone can view show up here.");
            return;
        }
        var turn = at.Foot(ToolHeight);
        B.Key("refresh", turn.Left(240), "Refresh", () => { FirstPage("feed"); Photos.RefreshFeed(); }, size: 28, icon: OldIcons.Refresh);
        var first = Pages("feed", turn, feed.Items.Count, 2, feed.HasMore, feed.More) * 2;
        for (var i = 0; i < 2 && first + i < feed.Items.Count; i++) Post(at.Above(ToolHeight, 24).Part(i, 2, 40), feed.Items[first + i], i);
    }

    private void Post(Box at, OldPhotosPost post, int i)
    {
        if (post.Photo.Length == 0)
        {
            B.Word("wait " + i, at.Top(at.H * .6f), post.Gone ? "This photo isn't there anymore." : "Loading the photo…", 30, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
            return;
        }
        const float line = 44, key = 72, below = 12 + line + 12 + key + 24 + key;
        var high = Math.Min(at.H - below, at.W / Wide);
        var width = high * Wide;
        B.Tile("post " + i, at.Top(high).Inset((at.W - width) / 2, 0), post.Photo, "", () => Enter("photo:" + post.Photo));
        var words = at.Below(high, 12).Top(line);
        B.Word("room " + i, words.LeftOf(200, 12), post.Room is null ? "Private Room" : "^" + post.Room, 32, shrink: 20);
        B.Word("when " + i, words.End(200), post.When, 26, OldWatchUi.Align.Right, shrink: 20);

        var keys = at.Below(high + 12 + line, 12).Top(2 * key + 24);
        Box Place(int n) => post.MayShare ? keys.Cell(n, 2, 2, 24) : keys.Top(key).Part(Math.Min(n, 2), 3, 20);
        B.Key("cheer " + i, Place(0), "Cheer", () => Do("", done => Photos.SetCheered(post.Photo, !post.Cheered, done), post.Cheered ? "Uncheered photo!" : "Cheered photo!"),
            post.Cheered ? OldPaint.Main : OldPaint.Tool, 28, detail: OldPhotosText.Count(post.Cheers, "cheer", "cheers"));
        if (post.Room is not null && post.MayGoTo) B.Key("go " + i, Place(1), "Go To", () => Confirm($"Are you sure you want to go to ^{post.Room}?", "Go To",
            () => Do($"Going to ^{post.Room}…", done => Photos.GoTo(post, done), "")), OldPaint.Go, 28);
        if (post.MayShare) B.Key("share " + i, Place(2), "Share Photo", () => Do("", done => Photos.Share(post.Photo, done), ""), OldPaint.Tool, 28);
        B.Key("report " + i, Place(3), "Report", () => OldMenus.Open("report", "photo:" + post.Photo), OldPaint.Danger, 28);
    }
}
