// Another player's page, as "Player Details" was on the old watch, with what
// the new watch added since: their portfolio, wishlist, mutual friends and
// what they did lately.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DorkNet.ClientMod;

/// <summary>Opened with an account id, or "id:tab" (profile, bio, outfit,
/// portfolio, wishlist).</summary>
internal sealed class OldProfileMenu : OldMenu
{
    // The old page: 30 free at both sides, the tabs right below the header,
    // and everything else from 100 down.
    private const float Left = 30, Right = 1250, Below = 100, TabsHeight = 80;
    private static readonly string[] TabNames = { "Profile", "Bio", "Outfit", "Portfolio", "Wishlist" };
    private const string Loading = "Loading…", NoBio = "This player has not written a bio yet!";
    /// <summary>A button that only tells why it can't be used now.</summary>
    private const int NotNow = 0x4F5A78;

    private readonly IOldProfileData _data;
    private readonly Dictionary<string, int> _turned = new();
    private long _id;
    private OldProfileThing? _photo;
    private OldProfileSort _sort;

    public OldProfileMenu(IOldProfileData data) => _data = data;

    protected override string Start(string arg)
    {
        var parts = arg.Split(':');
        _ = long.TryParse(parts[0], out _id);
        _turned.Clear();
        _sort = OldProfileSort.Newest;
        var tab = parts.Length > 1 ? parts[1] : "";
        return TabNames.Any(name => name.ToLowerInvariant() == tab) ? tab : "profile";
    }

    protected override void Closed() => _data.Close();

    protected override void Draw(Box all)
    {
        var page = new Box(Left, 0, Right - Left, all.Bottom + 2);
        if (_data.Problem(_id) is { } problem) Failed(page, problem);
        else if (_data.Player(_id) is not { } player)
        {
            Title("Player");
            Middle(page, Loading);
        }
        else if (player.IsMe)
        {
            Title(player.Name);
            Middle(page.Top(page.H * 0.5f), "This is you.");
            B.Key("me", Under(page, page.H * 0.55f, 96).Inset(380, 0), "Open my profile", () => OldMenus.Open("me", ""), OldPaint.Main);
        }
        else Show(page, player);
    }

    private void Failed(Box page, string problem)
    {
        Title("Player");
        Again(page, problem);
    }

    /// <summary>In place of a list that isn't there yet, or won't come.</summary>
    private void Wait(Box page, OldProfileList list)
    {
        if (_data.Failed(_id, list)) Again(page, "This couldn't be loaded. Check your connection and try again.");
        else Middle(page, Loading);
    }

    private void Again(Box page, string problem)
    {
        Middle(page.Top(page.H * 0.5f), problem);
        B.Key("again", Under(page, page.H * 0.55f, 96).Inset(420, 0), "Try again", () => _data.Retry(_id), OldPaint.Main, icon: OldIcons.Refresh);
    }

    private void Show(Box page, OldProfilePlayer p)
    {
        // The game hides all but the first tab of an account under 13.
        var view = p.Restricted ? "profile" : View;
        if (view.StartsWith("list ", StringComparison.Ordinal)) { Things(page, p, Enum.Parse<OldProfileList>(view[5..])); return; }
        if (view == "mutual") { Mutual(page, p); return; }
        if (view == "photo" && _photo is { } photo) { Photo(page, photo); return; }

        Title(view is "outfit" or "portfolio" or "wishlist" ? $"{p.Name}'s {TabNames.First(name => name.ToLowerInvariant() == view)}" : "Player Details");
        if (!p.Restricted)
        {
            var row = new Box(70, 0, 1140, TabsHeight);
            for (var i = 0; i < TabNames.Length; i++)
            {
                var tab = TabNames[i].ToLowerInvariant();
                B.Key("tab " + tab, row.Part(i, TabNames.Length, 35), TabNames[i], () => Go(tab), tab == view ? OldPaint.Main : OldPaint.Go);
            }
        }
        var body = page with { Y = Below, H = page.Bottom - Below };
        switch (view)
        {
            case "bio": Bio(body, p); break;
            case "outfit": Items(body, _data.Outfit(_id), p, wishlist: false); break;
            case "wishlist": Items(body, _data.Wishlist(_id), p, wishlist: true); break;
            case "portfolio": Portfolio(body, p); break;
            default: Profile(body, p); break;
        }
    }

    private static Box Under(Box at, float y, float height) => at with { Y = at.Y + y, H = height };

    private void Act(OldProfileAct act, string done) => _data.Do(_id, act, problem => Say(problem ?? done));

    private void Lead(OldProfilePage page) => _data.Open(_id, page, problem => { if (problem is not null) Say(problem); });

    // ── Profile ──

    private void Profile(Box body, OldProfilePlayer p)
    {
        const float rightColumn = 793;
        Head(body with { W = rightColumn - Left - 20 }, p);

        var rest = body with { Y = body.Y + 232, H = body.H - 232 };
        var known = string.Join("\n", new[] { p.Influencer ? "Influencer" : "", p.CheerBadges.Count > 0 ? "Cheered as " + string.Join(", ", p.CheerBadges) : "" }.Where(line => line.Length > 0));
        var height = known.Length > 0 ? 8 + 32 * Lines(known, 27).Count : 0;
        var side = Math.Min(420, rest.H - height);
        var picture = rest with { W = side, H = side };
        B.Picture("picture", picture, p.Picture);
        B.Panel("picture plate", picture);
        if (known.Length > 0) B.Word("known for", Under(picture, side + 8, height - 8), known, 26, wrap: true, shrink: 20);

        // The old page had a figure of the player here.
        var middle = rest with { X = Left + side + 20, W = rightColumn - Left - side - 40 };
        if (p.Supports is { } supports)
        {
            var foot = middle.Foot(110);
            B.Tile("supports", foot.Left(110), supports.Picture, "", () => OldMenus.Open("profile", supports.Id.ToString()));
            var words = foot.RightOf(110, 20);
            B.Word("supports says", words.Top(50), "I support:", 28, shrink: 20);
            B.Word("supports name", Under(words, 50, 50), "@" + supports.Username, 28, shrink: 20);
            middle = middle.Above(110, 14);
        }
        if (!p.Restricted) AtAGlance(middle);

        var column = body with { X = rightColumn, W = Right - rightColumn };
        Following(column.Top(115), p);
        Buttons(column with { Y = body.Y + 125, H = body.H - 125 }, p);
    }

    /// <summary>The first lines of the bio.</summary>
    private void AtAGlance(Box plate)
    {
        const float size = 28, line = size * 1.25f;
        B.Panel("glance plate", plate);
        var text = plate.Inset(18, 14);
        B.Word("glance title", text.Top(40), "Bio", 30, color: OldPaint.Heading);
        text = text.Below(40, 6);
        var bio = _data.Bio(_id);
        if (bio is null || bio.Trim().Length == 0) { B.Word("glance", text.Top(3 * line), bio is null ? Loading : NoBio, size, OldWatchUi.Align.TopLeft, wrap: true, shrink: 20); return; }
        var lines = Lines(bio, (int)(text.W / (size * 0.6f)));
        var cut = lines.Count * line > text.H;
        if (cut)
        {
            B.Key("glance more", text.Foot(58), "Read more", () => Go("bio"), OldPaint.Go, 28);
            text = text.Above(58, 10);
        }
        B.Word("glance", text, string.Join("\n", lines.Take((int)(text.H / line))) + (cut ? "…" : ""), size, OldWatchUi.Align.TopLeft, wrap: true, shrink: 20);
    }

    private void Head(Box at, OldProfilePlayer p)
    {
        // The level was a ring that filled up; the kit has bars.
        var level = new Box(at.X, at.Y, 150, 150);
        var bar = new Box(level.X + 16, level.Bottom - 30, level.W - 32, 14);
        B.Panel("level bar", bar with { W = Math.Max(1, bar.W * Math.Clamp(p.Progress, 0, 1)) }, OldPaint.Main, 1);
        B.Panel("level track", bar, OldPaint.White, 0.35f);
        B.Panel("level plate", level);
        B.Word("level says", Under(level, 10, 32), "Level", 26, OldWatchUi.Align.Middle);
        B.Word("level", Under(level, 42, 70), p.Level.ToString(), 60, OldWatchUi.Align.Middle, shrink: 30);

        var names = at with { X = at.X + 170, W = at.W - 170 };
        B.Word("username", names.Top(40), "@" + p.Username + (p.Pronouns.Length > 0 ? $" ({p.Pronouns})" : ""), 30, shrink: 20);
        B.Word("name", Under(names, 40, 72), p.Name, 56, shrink: 28);
        var (presence, special) = Presence(p);
        B.Word("presence", Under(names, 112, 40), presence, 30, shrink: 20, color: special ? OldPaint.Heading : OldPaint.White);

        var row = Under(at, 160, 58);
        if (p.Platform.Length > 0)
        {
            var text = p.PlatformName.Length > 0 ? $"{p.Platform}: {p.PlatformName}" : p.Platform;
            if (p.PlatformLeads) B.Key("platform", row.Left(420), text, () => Lead(OldProfilePage.PlatformAccount), OldPaint.Go, 28);
            else B.Word("platform says", row.Left(420), text, 28, shrink: 20);
        }
        if (!p.Influencer && _data.MutualFriends(_id) is { Count: > 0 } mutual)
            B.Key("mutual", row.RightOf(420, 20), mutual.Count == 1 ? "1 mutual friend" : $"{mutual.Count} mutual friends", () => Enter("mutual"), OldPaint.Go, 28);
    }

    private static (string Text, bool Special) Presence(OldProfilePlayer p) =>
        p.Ignored ? ("You ignore this player", true)
        : p.InMyRoom ? ("You are in the same room", true)
        : p.OtherVersion ? ("On a different version of Rec Room", true)
        : (p.Presence, false);

    /// <summary>Support and Subscribe, side by side above the buttons.</summary>
    private void Following(Box row, OldProfilePlayer p)
    {
        B.Panel("following", row);
        row = row.Inset(16, 13);
        if (p.Influencer)
        {
            var on = p.Supported;
            B.Key("support", row.Part(0, 2, 14), on ? "Unsupport" : "Support", () =>
            {
                if (on) Act(OldProfileAct.Unsupport, $"You no longer support {p.Name}");
                else Confirm(_data.SupportQuestion(_id), "Support", () => Act(OldProfileAct.Support, $"You support {p.Name} now"));
            }, on ? OldPaint.Main : OldPaint.Tool, 30);
            row = row.Part(1, 2, 14);
        }
        Subscribe(row, p);
    }

    private void Subscribe(Box at, OldProfilePlayer p) =>
        B.Key("subscribe", at, p.Subscribed ? "Unsubscribe" : "Subscribe", () =>
        {
            if (p.Subscribed) Act(OldProfileAct.Unsubscribe, $"Unsubscribed from {p.Name}");
            else Act(OldProfileAct.Subscribe, $"Subscribed to {p.Name}. You'll hear about their new rooms.");
        }, p.Subscribed ? OldPaint.Main : OldPaint.Tool, 32, Subscribers(p));

    private static string Subscribers(OldProfilePlayer p) =>
        $"{Short(p.Subscribers)} subscriber{(p.Subscribers == 1 ? "" : "s")}";

    /// <summary>The twelve buttons, each where it always was. One that can't
    /// be used right now stays in its place, grey.</summary>
    private void Buttons(Box plate, OldProfilePlayer p)
    {
        B.Panel("buttons", plate);
        var grid = plate.Inset(14, 18);
        const float gap = 18;
        var free = !p.Ignored && !p.IgnoresMe;

        void Key(int i, string id, string name, object icon, Action press, int color = OldPaint.Tool, bool usable = true)
        {
            var row = grid.Row(i / 3, 4, gap);
            OldProfileButtons.Stacked(B, id, row.Part(i % 3, 3, gap), name, icon, press, color, usable);
        }

        // The new watch tells why on hovering; here a press does.
        Action Reach(OldProfileAct act, bool can, string done) => () =>
        {
            if (can) Act(act, done);
            else Say(p.WhyNot);
        };

        Key(0, "ignore", p.Ignored ? "Unignore" : "Ignore", OldProfileButtons.Ignore, () =>
        {
            if (p.Ignored) Act(OldProfileAct.Unignore, $"You see and hear {p.Name} again");
            else Act(OldProfileAct.Ignore, $"You ignore {p.Name}. You won't see or hear each other.");
        }, p.Ignored ? OldPaint.Main : OldPaint.Tool, !p.Coach);
        Key(1, "mute", p.Muted ? "Unmute" : "Mute", p.Muted ? OldProfileButtons.Muted : OldProfileButtons.Mute, () =>
        {
            if (p.Muted) Act(OldProfileAct.Unmute, $"Unmuted {p.Name}");
            else Act(OldProfileAct.Mute, $"Muted {p.Name}");
        }, p.Muted ? OldPaint.Main : OldPaint.Tool, !p.Coach && !p.Ignored);
        Key(2, "report", "Report", OldProfileButtons.Report, () => Lead(OldProfilePage.Report), OldPaint.Go, !p.Coach && p.MayReport);

        Key(3, "chat", "Chat", OldProfileButtons.Chat, () => Lead(OldProfilePage.Chat), OldPaint.Go, free && !p.Restricted);
        Friend(Key, p);
        Key(5, "party", p.InMyParty ? "In Party" : "Party Up", OldProfileButtons.Party, () => Act(OldProfileAct.PartyUp, "Sent a party up request!"),
            usable: free && !p.InMyParty && !p.OtherVersion);

        Key(6, "cheer", "Cheer", OldProfileButtons.Cheer, () => Lead(OldProfilePage.Cheer), OldPaint.Go, free);
        Key(7, "invite", "Invite", OldProfileButtons.Invite, Reach(OldProfileAct.Invite, p.CanInvite, $"Invited {p.Name}"),
            p.CanInvite ? OldPaint.Tool : NotNow, free && !p.InMyRoom && (p.CanInvite || p.WhyNot.Length > 0));
        Key(8, "goto", "Go To", OldProfileButtons.GoTo, Reach(OldProfileAct.GoTo, p.CanGoTo, $"On the way to {p.Name}"),
            p.CanGoTo ? OldPaint.Tool : NotNow, free && !p.InMyRoom && (p.CanGoTo || p.WhyNot.Length > 0));

        Key(9, "gift", "Gift", OldProfileButtons.Gift, () => Lead(OldProfilePage.Gift), OldPaint.Go, free);
        Key(10, "favorite", "Favorite", OldProfileButtons.Favorite, () =>
        {
            if (p.Favorite) Act(OldProfileAct.Unfavorite, $"Unfavorited @{p.Username}");
            else Act(OldProfileAct.Favorite, $"Favorited @{p.Username}");
        }, p.Favorite ? OldPaint.Main : OldPaint.Tool, free && p.Friend == OldProfileFriend.Friends);
        if (p.RoomBanned) Key(11, "ban", "Unban", OldProfileButtons.RoomBan, () => Act(OldProfileAct.Unban, "Unbanned player from this room"), OldPaint.Main, p.MayRoomBan);
        else if (p.MayRoomBan) Key(11, "ban", "Room Ban", OldProfileButtons.RoomBan, () => Confirm($"Ban {p.Name} from this room? They'll have to leave and can't come back until someone unbans them.",
            "Room Ban", () => Act(OldProfileAct.Ban, $"Banned {p.Name} from this room"), danger: true));
    }

    private void Friend(Action<int, string, string, object, Action, int, bool> key, OldProfilePlayer p)
    {
        void Ask(string done) => Act(OldProfileAct.AddFriend, done);
        void Remove() => Confirm($"Are you sure you would like to remove @{p.Username} from your friends?", "Remove Friend",
            () => Act(OldProfileAct.RemoveFriend, $"Removed @{p.Username} from your friends"), danger: true);
        // Someone I ignore can still be removed, but not added.
        var free = !p.Ignored && !p.IgnoresMe;
        switch (p.Friend)
        {
            case OldProfileFriend.Friends: key(4, "friend", p.Ignored ? "Unfriend" : "Friends", OldProfileButtons.Friend, Remove, OldPaint.Tool, true); break;
            case OldProfileFriend.AsksMe: key(4, "friend", "Accept?", OldProfileButtons.AddFriend, () => Ask($"You and {p.Name} are friends now"), OldPaint.Main, free); break;
            case OldProfileFriend.Asked: key(4, "friend", "Sent", OldProfileButtons.Waiting, () => { }, OldPaint.Tool, false); break;
            default: key(4, "friend", "Friend", OldProfileButtons.AddFriend, () => Ask("Friend request sent"), OldPaint.Tool, free); break;
        }
    }

    private void Mutual(Box page, OldProfilePlayer p)
    {
        Title("Friends in common");
        const int columns = 2, rows = 6;
        if (_data.MutualFriends(_id) is not { } friends) { Middle(page, Loading); return; }
        if (friends.Count == 0) { Middle(page, $"You and {p.Name} have no friends in common."); return; }
        var top = new Box(Left + 10, 14, Right - Left - 20, ToolHeight);
        B.Word("mutual says", top.LeftOf(300), $"Friends of both you and {p.Name}", 32, shrink: 22);
        var turned = Pages("mutual", top, friends.Count, columns * rows);
        var grid = new Box(top.X, 104, top.W, page.Bottom - 104);
        for (var i = 0; i < columns * rows && turned * columns * rows + i < friends.Count; i++)
        {
            var friend = friends[turned * columns * rows + i];
            PersonRow("friend " + i, grid.Cell(i, columns, rows, 22), friend.Picture, friend.Name, "@" + friend.Username, () => OldMenus.Open("profile", friend.Id.ToString()));
        }
    }

    // ── Bio ──

    private void Bio(Box body, OldProfilePlayer p)
    {
        var bio = _data.Bio(_id);
        var links = p.RecentVisible && p.Friend == OldProfileFriend.Friends && !p.Ignored && !p.IgnoresMe;
        var plate = links ? body.Above(84, 24) : body;
        B.Panel("bio plate", plate);
        B.Word("bio title", Under(plate, 16, 70).Inset(40, 0), $"{p.Name}'s Bio", 46, OldWatchUi.Align.Middle, shrink: 28);

        var text = plate.Inset(110, 0) with { Y = plate.Y + 100, H = plate.H - 120 };
        if (p.Pride.Length > 0)
        {
            B.Word("pride", text.Foot(48), p.Pride, 28, OldWatchUi.Align.Middle, shrink: 20, color: OldPaint.Heading);
            text = text.Above(48, 18);
        }
        if (bio is null) Middle(text, Loading);
        else if (bio.Trim().Length == 0) Middle(text, NoBio);
        else Paged(text, bio);

        if (!links) return;
        var row = body.Foot(84);
        B.Key("recent rooms", row.Part(0, 3), "Recent Rooms", () => Enter("list " + OldProfileList.RecentRooms), OldPaint.Go, icon: OldIcons.Home);
        B.Key("memberships", row.Part(1, 3), "Club Memberships", () => Enter("list " + OldProfileList.Memberships), OldPaint.Go, 32, icon: OldIcons.People);
        B.Key("events", row.Part(2, 3), "Upcoming Events", () => Enter("list " + OldProfileList.Events), OldPaint.Go, 32, icon: OldIcons.Clock);
    }

    /// <summary>A long bio turns over; the old watch doesn't scroll.</summary>
    private void Paged(Box at, string bio)
    {
        const float size = 32, letter = size * 0.6f, line = size * 1.25f;
        var lines = Lines(bio, (int)(at.W / letter));
        var fit = (int)(at.H / line);
        if (lines.Count > fit) fit = (int)((at.H - ToolHeight - 10) / line);
        fit = Math.Max(1, fit);
        var turned = lines.Count > fit ? Pages("bio", at.Foot(ToolHeight), lines.Count, fit) : 0;
        B.Word("bio", at.Top(fit * line), string.Join("\n", lines.Skip(turned * fit).Take(fit)), size, OldWatchUi.Align.Top, wrap: true, shrink: 24);
    }

    private static List<string> Lines(string text, int letters)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Trim().Replace("\r", "").Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' '))
            {
                var rest = word;
                if (line.Length > 0 && line.Length + 1 + rest.Length > letters) { lines.Add(line); line = ""; }
                for (; rest.Length > letters; rest = rest[letters..]) lines.Add(rest[..letters]);
                line = line.Length > 0 ? line + " " + rest : rest;
            }
            lines.Add(line);
        }
        return lines;
    }

    // ── Outfit and Wishlist: the same cards ──

    private void Items(Box body, IReadOnlyList<OldProfileItem>? items, OldProfilePlayer p, bool wishlist)
    {
        if (!wishlist && !p.InMyRoom) { Middle(body, "You can only view outfits of players in the same room with you."); return; }
        if (items is null) { Wait(body, wishlist ? OldProfileList.Wishlist : OldProfileList.Outfit); return; }
        if (items.Count == 0) { Middle(body, wishlist ? $"{p.Name} hasn't wished for anything yet." : $"{p.Name} isn't wearing anything from the store."); return; }
        const int columns = 2, rows = 3, perPage = columns * rows;
        var turned = Turn(body.Foot(90).Inset(50, 0), items.Count, perPage);
        var grid = body.Above(90, 30).Inset(50, 0);
        var height = Math.Min(160, (grid.H - 2 * 24) / rows);
        var gap = Math.Min(50, (grid.H - rows * height) / (rows - 1));
        for (var i = 0; i < perPage && turned * perPage + i < items.Count; i++)
        {
            var place = new Box(grid.X + i % columns * (540 + 40), grid.Y + i / columns * (height + gap), 540, height);
            Item("item " + i, place, items[turned * perPage + i], tryOn: !wishlist);
        }
    }

    private void Item(string id, Box at, OldProfileItem item, bool tryOn)
    {
        B.Panel(id, at);
        var words = at.Inset(20, 0);
        B.Word(id + " name", Under(words, 8, 44), item.Name, 34, shrink: 22);
        B.Word(id + " about", Under(words, 52, 30), About(item), 24, shrink: 20, color: item.PercentOff > 0 ? OldPaint.Heading : OldPaint.White);

        var row = at with { X = words.X, W = words.W, Y = at.Bottom - 74, H = 62 };
        void Shop() => OldMenus.Open("store", "item:" + item.Id);
        if (tryOn)
        {
            B.Key(id + " try", row.End(120), item.Trying ? "Remove" : "Try", () => _data.TryOn(_id, item, problem => Say(problem ?? (item.Trying ? $"Removing {item.Name}" : $"Trying {item.Name}"))),
                item.Trying ? OldPaint.Main : OldPaint.Tool, 28);
            row = row.LeftOf(120, 16);
        }
        if (item.Owned) B.Key(id + " buy", row, "Already Owned", Shop, OldPaint.Go, 28, usable: false);
        else if (item.Price is { } price) B.Key(id + " buy", row, price == 0 ? "Get" : $"Buy {price:N0}", Shop, OldPaint.Go, 30, icon: OldIcons.Token);
        else B.Key(id + " buy", row, "Not for sale", Shop, OldPaint.Go, 28, usable: false);
    }

    private static string About(OldProfileItem item)
    {
        var says = new List<string>();
        if (item.Stars > 0) says.Add(item.Stars == 1 ? "1 star" : $"{item.Stars} stars");
        if (item.PercentOff > 0) says.Add($"{item.PercentOff}% off");
        return string.Join(", ", says);
    }

    /// <summary>The old page's own arrows: one at each end of the last row.</summary>
    private int Turn(Box row, int count, int perPage)
    {
        var pages = Math.Max(1, (count + perPage - 1) / perPage);
        var view = View;
        var page = Math.Clamp(_turned.GetValueOrDefault(view), 0, pages - 1);
        if (pages == 1) return page;
        if (page > 0) B.Key("back", row.Left(150), "", () => _turned[view] = page - 1, OldPaint.Tool, icon: OldIcons.Left);
        B.Word("page", row.Inset(300, 0), $"{page + 1} of {pages}", 34, OldWatchUi.Align.Middle);
        if (page < pages - 1) B.Key("next", row.End(150), "", () => _turned[view] = page + 1, OldPaint.Tool, icon: OldIcons.Right);
        return page;
    }

    // ── Portfolio ──

    private static readonly (OldProfileList List, string Name)[] Sections =
    {
        (OldProfileList.Rooms, "Rooms"), (OldProfileList.Inventions, "Inventions"), (OldProfileList.Clothing, "Custom Clothing"),
        (OldProfileList.Photos, "Photos"), (OldProfileList.Clubs, "Clubs"), (OldProfileList.Announcements, "Announcements"),
    };

    private void Portfolio(Box body, OldProfilePlayer p)
    {
        if (p.Ignored || p.IgnoresMe) { Middle(body, p.Ignored ? $"You ignore {p.Name}, so their portfolio is hidden." : "This portfolio can't be shown."); return; }
        if (p.CreationsHidden) { Middle(body, "Your account can't see what other players made."); return; }
        const float head = 156, sections = 96, between = 26;
        var top = body.Top(head);
        var side = top.End(330);
        B.Picture("banner", top.LeftOf(330, 24), p.Banner ?? p.Picture);
        Subscribe(side.Top(p.CreatorClub is null ? head : 84), p);
        if (p.CreatorClub is { } club) B.Key("club", side.Foot(58), "Subscriber club", () => OldMenus.Open("clubs", club.ToString()), OldPaint.Go, 28);

        var grid = Under(body, head + 22, 2 * sections + between);
        for (var i = 0; i < Sections.Length; i++)
        {
            var (list, name) = Sections[i];
            var closed = list == OldProfileList.Announcements && !p.Subscribed;
            var count = closed ? null : _data.Count(_id, list);
            var says = closed ? "Only for subscribers" : count is { } n ? n.ToString("N0") : _data.Failed(_id, list) ? "Couldn't load" : "…";
            B.Key("section " + list, grid.Cell(i, 3, 2, between), name, () => Enter("list " + list), OldPaint.Go, 32, says);
        }

        var rest = body with { Y = grid.Bottom + 20, H = body.Bottom - grid.Bottom - 20 };
        var (shown, heading) = (OldProfileList.Showcase, "Room Showcase");
        if (_data.Things(_id, shown, "", OldProfileSort.Newest) is { Count: 0 }) (shown, heading) = (OldProfileList.Photos, "Photos");
        var things = _data.Things(_id, shown, "", OldProfileSort.Newest);
        if (things is { Count: 0 }) { Middle(rest, $"{p.Name} hasn't shared any rooms or photos yet."); return; }
        B.Word("shown", rest.Top(40), heading, 32, color: OldPaint.Heading);
        var row = rest.Below(40, 10);
        if (things is null) Wait(row, shown);
        else
            for (var i = 0; i < 4 && i < things.Count; i++) Card("shown " + i, row.Part(i, 4), shown, things[i]);
    }

    private void Things(Box page, OldProfilePlayer p, OldProfileList list)
    {
        Title($"{p.Name}'s {Named(list)}");
        var tools = new Box(Left + 10, 14, Right - Left - 20, ToolHeight);
        var rest = page with { X = tools.X, W = tools.W, Y = 98, H = page.Bottom - 98 };
        var search = "";
        if (list is OldProfileList.Rooms or OldProfileList.Showcase or OldProfileList.CreatedRooms or OldProfileList.CoOwnedRooms)
        {
            Pick(tools, list, view => Swap("list " + view), (OldProfileList.Rooms, "All"), (OldProfileList.Showcase, "Showcase"), (OldProfileList.CreatedRooms, "Created"), (OldProfileList.CoOwnedRooms, "Co-Owned"));
            tools = tools with { Y = tools.Bottom + 20 };
            rest = rest with { Y = tools.Bottom + 22, H = page.Bottom - tools.Bottom - 22 };
        }
        if (list == OldProfileList.Photos)
            Pick(tools.LeftOf(300), _sort, sort => { _sort = sort; FirstPage("things"); }, (OldProfileSort.Newest, "Newest"), (OldProfileSort.MostCheers, "Most Cheers"), (OldProfileSort.Oldest, "Oldest"));
        else if (list < OldProfileList.RecentRooms)
            search = B.Field("search " + list, tools.LeftOf(300), $"Search {Named(list).ToLowerInvariant()}...").Trim();

        if (list == OldProfileList.Announcements && !p.Subscribed) { Middle(rest, $"Subscribe to {p.Name} to see their announcements."); return; }
        if (_data.Things(_id, list, search, _sort) is not { } things) { Wait(rest, list); return; }
        if (things.Count == 0) { Middle(rest, search.Length > 0 ? "Nada! Looks like nothing matches what you're looking for. Try some other keywords." : Empty(list)); return; }

        var (columns, rows) = list switch { OldProfileList.Photos => (4, 3), OldProfileList.Announcements => (1, 5), OldProfileList.Events => (3, 2), _ => (4, 2) };
        var perPage = columns * rows;
        var turned = Pages("things", tools, things.Count, perPage);
        for (var i = 0; i < perPage && turned * perPage + i < things.Count; i++)
            Card("thing " + i, rest.Cell(i, columns, rows, 24), list, things[turned * perPage + i]);
    }

    private void Photo(Box page, OldProfileThing photo)
    {
        Title("Photo");
        // Photos are 16 by 9.
        var at = page.Above(56, 14);
        var width = Math.Min(at.W, at.H * 16 / 9);
        var height = width * 9 / 16;
        at = new Box(at.X + (at.W - width) / 2, at.Y + (at.H - height) / 2, width, height);
        B.Picture("photo", at, photo.Picture);
        B.Panel("photo plate", at);
        B.Word("photo says", page.Foot(50), $"{Many(photo.Number, "cheer")}, taken {When(photo)}", 30, OldWatchUi.Align.Middle, shrink: 20);
    }

    /// <summary>A few choices next to each other; the picked one is orange.</summary>
    private void Pick<T>(Box row, T now, Action<T> pick, params (T Value, string Name)[] choices) where T : struct, Enum
    {
        for (var i = 0; i < choices.Length; i++)
        {
            var (value, name) = choices[i];
            B.Key("pick " + value, row.Part(i, choices.Length, 16), name, () => pick(value), EqualityComparer<T>.Default.Equals(value, now) ? OldPaint.Main : OldPaint.Go, 30);
        }
    }

    private void Card(string id, Box at, OldProfileList list, OldProfileThing thing)
    {
        switch (list)
        {
            case OldProfileList.Photos:
                B.Tile(id, at.Above(34, 10), thing.Picture, "Photo", () =>
                {
                    _photo = thing;
                    Enter("photo");
                });
                B.Word(id + " detail", at.Foot(32), Many(thing.Number, "cheer"), 24, OldWatchUi.Align.Middle, shrink: 20);
                break;
            case OldProfileList.Announcements:
                PersonRow(id, at, thing.Picture, thing.Name, When(thing), () => OldMenus.Open("clubs", thing.Id));
                break;
            case OldProfileList.Inventions:
                RoomCard(id, at, thing.Picture, thing.Name, Price(thing), () => OldMenus.Open("creations", "invention:" + thing.Id));
                break;
            case OldProfileList.Clothing:
                RoomCard(id, at, thing.Picture, thing.Name, Price(thing), () => OldMenus.Open("creations", "clothing:" + thing.Id));
                break;
            case OldProfileList.Clubs or OldProfileList.Memberships:
                RoomCard(id, at, thing.Picture, thing.Name, Many(thing.Number, "member"), () => OldMenus.Open("clubs", thing.Id));
                break;
            case OldProfileList.Events:
                RoomCard(id, at, thing.Picture, thing.Name, (thing.Badge.Length > 0 ? thing.Badge + ", " : "") + By(thing) + When(thing), () => OldMenus.Open("events", thing.Id));
                break;
            default:
                RoomCard(id, at, thing.Picture, thing.Name, By(thing) + Many(thing.Number, "cheer"), () => OldMenus.Open("room", thing.Id));
                break;
        }
    }

    // ── Words ──

    private static string Named(OldProfileList list) => list switch
    {
        OldProfileList.Clothing => "Custom Clothing",
        OldProfileList.RecentRooms => "Recent Rooms",
        OldProfileList.Memberships => "Club Memberships",
        OldProfileList.Events => "Upcoming Events",
        OldProfileList.Showcase or OldProfileList.CreatedRooms or OldProfileList.CoOwnedRooms => "Rooms",
        _ => list.ToString(),
    };

    private static string Empty(OldProfileList list) => list switch
    {
        OldProfileList.RecentRooms => "This player hasn't visited any public rooms yet. Invite them to yours!",
        OldProfileList.Memberships => "This player hasn't joined any public clubs yet. Invite them to yours!",
        OldProfileList.Events => "This player hasn't said they're going to any public events yet. Invite them to yours!",
        OldProfileList.Photos => "Looks like this player hasn't taken any photos yet.",
        OldProfileList.Showcase => "This player hasn't put any rooms in their showcase.",
        OldProfileList.CoOwnedRooms => "This player isn't a co-owner of any public rooms.",
        _ => $"Looks like this player hasn't created any {Named(list).ToLowerInvariant()} yet.",
    };

    private static string By(OldProfileThing thing) => thing.By.Length > 0 ? $"@{thing.By}, " : "";

    private static string Price(OldProfileThing thing) => thing.Price switch { null => "Not for sale", 0 => "Free", { } price => $"{price:N0} tokens" };

    private static string When(OldProfileThing thing) => thing.When?.ToString("M/d/yy h:mm tt", CultureInfo.InvariantCulture) ?? "";

    private static string Many(int count, string what) => count == 1 ? $"1 {what}" : $"{Short(count)} {what}s";

    private static string Short(int count) => count switch
    {
        >= 1_000_000 => (count / 1_000_000d).ToString("0.#", CultureInfo.InvariantCulture) + "M",
        >= 10_000 => (count / 1_000d).ToString("0.#", CultureInfo.InvariantCulture) + "K",
        _ => count.ToString("N0", CultureInfo.InvariantCulture),
    };
}
