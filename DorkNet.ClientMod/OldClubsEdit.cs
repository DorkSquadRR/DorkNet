// A club's settings, each with a view of its own, and creating a club, which
// uses the same ones.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldClubsMenu
{
    private const int NameLeast = 3, NameMost = 50, AboutMost = 280, TagsMost = 3, LevelMost = 50;

    private OldClubsRank _permissionsOf = OldClubsRank.Member;
    private int _level;
    private string _newCategory = "";

    // ── Settings ──

    private void Settings(Box page, OldClub club)
    {
        var body = ClubTabs(page, club);
        var edits = May(club, OldClubsMay.EditDetails);
        var creator = club.Me == OldClubsRank.Creator;
        var keys = new List<(string Id, string Name, string Detail, bool Usable, Action? First)>();
        if (edits)
        {
            keys.Add(("name", "Club Name", Short(club.Name, 24), true, () => Fill("club name", club.Name)));
            keys.Add(("description", "Description", club.Description.Length > 0 ? Short(Clean(club.Description), 24) : "None yet", true, () => Fill("club about", Tidy(club.Description))));
            keys.Add(("pictures", "Pictures", club.Photos.Count(p => p is not null) + (club.Picture is null ? 0 : 1) + " of 4", true, null));
            keys.Add(("category", "Club Category", "#" + club.Category.ToLowerInvariant(), true, null));
            keys.Add(("tags", "Custom Tags", club.Tags.Count == 0 ? "None" : Short("#" + string.Join(" #", club.Tags), 24), true, () => Fill("club tags", string.Join(", ", club.Tags))));
            keys.Add(("clubhouse", "Clubhouse", club.Clubhouse?.Name ?? "None", true, () => { Fill("rooms", ""); _typed.Remove("rooms"); }));
            keys.Add(("privacy", "Visibility", club.Public ? "Public" : "Private", true, null));
            keys.Add(("joining", "Membership Type", Name(club.Joining), true, null));
            keys.Add(("level", "Minimum Level", club.MinLevel > 1 ? $"Level {club.MinLevel}" : "None", true, () => _level = club.MinLevel));
        }
        if (May(club, OldClubsMay.SetPermissions)) keys.Add(("permissions", "Permissions", "What each rank may do", true, null));
        if (creator) keys.Add(("chat", "Club Chat", club.Chat ? "On" : club.Members >= FullWithChat ? "Not eligible" : "Off", true, null));

        const float home = 90, foot = 82, between = 22;
        var (rows, y) = ((keys.Count + 2) / 3, body.Y);
        if (rows > 0)
        {
            var high = Math.Min(104, (body.H - home - foot - 2 * between) / rows - between);
            var grid = body.Top(rows * (high + between) - between);
            y = grid.Bottom + between;
            for (var i = 0; i < keys.Count; i++)
            {
                var key = keys[i];
                B.Key("set " + key.Id, grid.Cell(i, 3, rows, between), key.Name, () => { key.First?.Invoke(); In(club, "edit:" + key.Id); }, OldPaint.Go, size: 31, detail: key.Detail, usable: key.Usable);
            }
        }

        var spawn = body with { Y = y, H = home };
        if (club.Clubhouse is not null)
            Toggle("home", spawn, "Make this my home club", club.Home, on => Do("", done => _data.SetHome(club.Id, on, done), on ? "This is your home club now." : "This isn't your home club anymore."),
                "You spawn in its clubhouse when you log in.", !_busy);
        else B.Word("no home", spawn, "Once this club has a clubhouse, you can make it your home club and spawn there.", 28, shrink: 20);

        var ends = body with { Y = y + home + between, H = foot };
        if (creator && club.ForCreator) return; // it belongs to their account
        if (creator) B.Key("delete club", ends.End(340), "Delete Club", () => { Fill("delete name", ""); In(club, "edit:delete"); }, OldPaint.Danger, size: 32);
        else B.Key("leave", ends.End(340), club.ForCreator ? "Unsubscribe" : "Leave Club", () => Confirm(club.ForCreator ? $"Are you sure you want to unsubscribe from {club.Name}?" : $"Are you sure you want to leave {club.Name}?", club.ForCreator ? "Unsubscribe" : "Leave Club",
            () => Do(club.ForCreator ? "Unsubscribing…" : "Leaving…", done => _data.Leave(club.Id, done), club.ForCreator ? "Unsubscribed." : "Successfully left club", () => Swap("club:" + club.Id)), true), OldPaint.Danger, size: 32, usable: !_busy);
    }

    private static string Name(OldClubsJoining who) => who switch { OldClubsJoining.Anyone => "Open", OldClubsJoining.Ask => "Ask to Join", _ => "Invite Only" };

    private void Edit(Box page, OldClub club, string what)
    {
        var allowed = what switch
        {
            "permissions" => May(club, OldClubsMay.SetPermissions),
            "chat" or "delete" => club.Me == OldClubsRank.Creator,
            _ => May(club, OldClubsMay.EditDetails),
        };
        if (!allowed) { Title("Club Settings"); Middle(page, "You can't change this in this club."); return; }
        switch (what)
        {
            case "name": EditName(page, club); break;
            case "description": EditAbout(page, club); break;
            case "tags": EditTags(page, club); break;
            case "category": EditCategory(page, club); break;
            case "pictures": EditPictures(page, club); break;
            case "clubhouse": EditClubhouse(page, club); break;
            case "rooms": PickClubhouse(page, club); break;
            case "privacy": EditPrivacy(page, club); break;
            case "rules": Rules(page, club); break;
            case "joining": EditJoining(page, club); break;
            case "level": EditLevel(page, club); break;
            case "permissions": EditPermissions(page, club); break;
            case "chat": EditChat(page, club); break;
            case "delete": Delete(page, club); break;
        }
    }

    private void Save(Action<Action<string?>> act, Action? then = null) => Do("Saving…", act, "Successfully updated!", then);

    /// <summary>Cancel and Save at the bottom of what one types.</summary>
    private void SaveRow(Box page, bool usable, Action save)
    {
        var foot = page.Foot(90);
        B.Key("cancel", foot.Part(0, 3), "Cancel", Back, OldPaint.Go);
        B.Key("save", foot.Part(2, 3), "Save", save, OldPaint.Main, usable: usable && !_busy);
    }

    private static string NameProblem(string name) => name.Length == 0 ? "Club name cannot be empty." : name.Length < NameLeast ? "Club name is too short." : "";

    /// <summary>The game refuses a description with any other letters.</summary>
    private static string AboutProblem(string about) => about.All(c => c < 128 && c is not ('"' or '~' or '`') && (c >= ' ' || c == '\n'))
        ? "" : "Only plain letters, numbers and common signs work here: no accents, emojis or quotation marks.";

    private void EditName(Box page, OldClub club)
    {
        Title("Club Name");
        var name = Labeled(page.Below(60, 0).Top(120), "club name", "Club Name", "Name", NameMost);
        _note = NameProblem(name);
        SaveRow(page, _note.Length == 0 && name != club.Name, () => Save(done => _data.SetName(club.Id, name, done), Back));
    }

    private void EditAbout(Box page, OldClub club)
    {
        Title("Describe Your Club");
        B.Word("says", page.Top(44), "Say what you do together, and how to join if one can't just walk in.", 30, shrink: 22);
        var about = Labeled(page.Below(70, 0).Top(300), "club about", "Description", "What your club is about", AboutMost, true);
        _note = AboutProblem(about);
        SaveRow(page, _note.Length == 0 && about != Tidy(club.Description), () => Save(done => _data.SetDescription(club.Id, about, done), Back));
    }

    private static List<string> TagsIn(string text) =>
        text.Split(new[] { ',', '#' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim().ToLowerInvariant()).Where(t => t.Length > 0).Distinct().ToList();

    private void EditTags(Box page, OldClub club)
    {
        Title("Custom Club Tags");
        var at = page.Below(60, 0);
        B.Word("says", at.Top(40), "Up to three, comma separated. Example: music, anime, paintball", 30, shrink: 22);
        var tags = TagsIn(Write("club tags", at.Below(40, 14).Top(72), "Tags"));
        B.Word("tags", at.Below(150, 0).Top(50), tags.Count == 0 ? "No custom tags" : "#" + string.Join("  #", tags.Select(t => Short(t, 24)).Take(8)), 32, shrink: 20, color: OldPaint.Heading);
        if (tags.Count > TagsMost) _note = $"That's {tags.Count} tags. A club can have three.";
        SaveRow(page, tags.Count <= TagsMost && !tags.SequenceEqual(club.Tags), () => Save(done => _data.SetTags(club.Id, tags, done), Back));
    }

    private void EditCategory(Box page, OldClub club)
    {
        Title("Club Category");
        CategoryGrid(page.Below(20, 0).Top(500), club.Category, name => Save(done => _data.SetCategory(club.Id, name, done), Back));
    }

    private void CategoryGrid(Box at, string now, Action<string> pick)
    {
        if (_data.Categories() is not { } all) { Middle(at, "Loading categories…"); return; }
        var rows = Math.Max(2, (all.Count + 2) / 3);
        for (var i = 0; i < all.Count; i++)
        {
            var name = all[i];
            B.Key("category " + name, at.Cell(i, 3, rows, 24), "#" + name.ToLowerInvariant(), () => pick(name), name == now ? OldPaint.Main : OldPaint.Go, size: 34, usable: !_busy);
        }
    }

    private void EditPictures(Box page, OldClub club)
    {
        Title("Club Pictures");
        var row = page.Below(20, 0).Top(400);
        for (var i = 0; i < 4; i++)
        {
            var place = i;
            var at = row.Part(i, 4);
            var picture = i == 0 ? club.Picture : club.Photos.ElementAtOrDefault(i - 1);
            var id = "place " + i;
            B.Word(id + " name", at.Top(40), i == 0 ? "Club Picture" : $"Photo {i}", 30, OldWatchUi.Align.Middle, shrink: 22, color: OldPaint.Heading);
            B.Tile(id, at.Below(40, 10).Top(200), picture, "Add Photo", Change, !_busy);
            B.Key(id + " change", at.Below(268, 0).Top(ToolHeight), picture is null ? "Add" : "Change", Change, size: 30, usable: !_busy);
            if (picture is not null) B.Key(id + " clear", at.Below(268 + ToolHeight + 14, 0).Top(ToolHeight), "Clear", () => Confirm("Are you sure you want to clear this club photo?", "Clear", () => Save(done => _data.ClearPicture(club.Id, place, done))), size: 30, usable: !_busy);

            void Change() => In(club, "photo:" + place);
        }
        _note = "The photos are optional. They show with the arrows below the club's picture.";
    }

    // ── The clubhouse ──

    private void EditClubhouse(Box page, OldClub club)
    {
        Title("Clubhouse");
        const float side = 420;
        var picture = page.Top(side * 9 / 16).Left(side);
        if (club.Clubhouse is { } room)
        {
            B.Tile("room", picture, room.Picture, room.Name, () => OldMenus.Open("room", room.Id));
            B.Word("room name", (picture with { Y = picture.Bottom + 12 }).Top(44), room.Name, 32, shrink: 20);
        }
        else
        {
            B.Panel("no room", picture);
            B.Word("no room says", picture, "No clubhouse", 32, OldWatchUi.Align.Middle);
        }
        var words = page.RightOf(side, 36).Top(330);
        var says = new[]
        {
            "Choose one of your rooms to be a clubhouse where all club members can meet each other!", "Only rooms created by the club's creator can be selected.",
            "All club members can enter it, even if it's a private room.", "Members can choose to make it their spawn point.",
        };
        B.Word("says", words, string.Join("\n\n", says), 28, OldWatchUi.Align.TopLeft, wrap: true, shrink: 21);

        var foot = page.Foot(100);
        if (club.Clubhouse is not null)
            B.Key("clear", foot.Part(0, 3), "Clear", () => Confirm("Clear clubhouse?\nMembers who spawn here will spawn in the new clubhouse you select. If no clubhouse is selected they will spawn in the dorm room.", "Clear",
                () => Save(done => _data.SetClubhouse(club.Id, null, done))), usable: !_busy);
        B.Key("choose", foot.End(foot.Part(0, 3).W * 1.4f), club.Clubhouse is null ? "Choose Clubhouse" : "Change Clubhouse", () => In(club, "edit:rooms"), OldPaint.Main, usable: club.Me == OldClubsRank.Creator && !_busy);
        if (club.Me != OldClubsRank.Creator) _note = "Only the club's creator can choose one of their rooms.";
    }

    private void PickClubhouse(Box page, OldClub club)
    {
        Title("Choose a Clubhouse");
        var words = Look("rooms", page.Top(ToolHeight), "Search for a room…");
        Things(page.Below(ToolHeight, 22), _data.Clubhouses(club.Id, words), words.Length > 0 ? "No results found." : "You haven't created any rooms yet. Make one in Create, then choose it here.",
            room => Save(done => _data.SetClubhouse(club.Id, room.Id, done), Back));
    }

    // ── Who gets in ──

    private void EditPrivacy(Box page, OldClub club)
    {
        Title("Visibility");
        Big(page, 0, 2, "public", "Public", "Everyone can find it and see its members", club.Public, () => AskPublic(club));
        Big(page, 1, 2, "private", "Private", "Invite only, and only members see its members", !club.Public, () => Save(done => _data.SetPublic(club.Id, false, done), Back));
        _note = club.Public ? "Private clubs must be invite only, so nobody can join or ask to join by themselves." : "";
    }

    private void AskPublic(OldClub club) => In(club, "edit:rules");

    private void EditJoining(Box page, OldClub club)
    {
        Title("Membership Type");
        Way(0, OldClubsJoining.Anyone, "Anyone can join");
        Way(1, OldClubsJoining.Ask, "Members with permission accept or deny requests");
        Way(2, OldClubsJoining.InviteOnly, "Players need an invite");
        if (!club.Public) _note = "Private clubs must be invite only. Make the club public under Visibility to change this.";

        void Way(int i, OldClubsJoining who, string detail) => Big(page, i, 3, who.ToString(), Name(who), detail, club.Joining == who, () => Save(done => _data.SetJoining(club.Id, who, done), Back), club.Public || who == OldClubsJoining.InviteOnly);
    }

    /// <summary>A choice with an explanation, across the page.</summary>
    private void Big(Box page, int i, int of, string id, string name, string detail, bool on, Action pick, bool usable = true) =>
        B.Key("way " + id, page.Inset(180, 0).Below(30, 0).Top(of * 150 - 28).Row(i, of), name, () => { if (on) Back(); else pick(); }, on ? OldPaint.Main : OldPaint.Go, size: 38, detail: detail, usable: usable && !_busy);

    private void EditLevel(Box page, OldClub club)
    {
        Title("Minimum Level");
        B.Word("says", page.Below(30, 0).Top(90), "Players below this level can't join your club.", 32, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
        var row = page.Inset(170, 0).Below(170, 0).Top(110);
        var steps = new[] { -10, -1, 1, 10 };
        for (var i = 0; i < 4; i++)
        {
            var step = steps[i];
            var place = row.Part(i < 2 ? i : i + 2, 6);
            B.Key("step " + step, place, step < 0 ? $"-{-step}" : $"+{step}", () => _level = Math.Clamp(Math.Max(_level, 1) + step, 1, LevelMost), size: 40, usable: step < 0 ? _level > 1 : _level < LevelMost);
        }
        B.Word("level", row.Part(2, 6) with { W = row.Part(0, 3).W }, _level > 1 ? $"Level {_level}" : "None", 48, OldWatchUi.Align.Middle, shrink: 30);
        SaveRow(page, Math.Max(_level, 1) != Math.Max(club.MinLevel, 1), () => Save(done => _data.SetMinLevel(club.Id, _level > 1 ? _level : 0, done), Back));
    }

    // ── What each rank may do ──

    private void EditPermissions(Box page, OldClub club)
    {
        Title("Club Permissions");
        var ranks = new[] { OldClubsRank.CoOwner, OldClubsRank.Moderator, OldClubsRank.Member };
        var row = page.Top(TabHeight);
        for (var i = 0; i < 3; i++)
        {
            var rank = ranks[i];
            B.Key("rank " + rank, row.Part(i, 3), Name(rank), () => _permissionsOf = rank, rank == _permissionsOf ? OldPaint.Main : OldPaint.Go, size: 32);
        }
        var may = club.Me >= _permissionsOf;
        var now = club.Permissions.GetValueOrDefault(_permissionsOf);
        var list = page.Below(TabHeight, 40).Top(400);
        One(0, OldClubsMay.EditDetails, "Edit club details", "Name, description, pictures, who can join");
        One(1, OldClubsMay.SetPermissions, "Edit permission settings", "Their own, and those of lower ranks");
        One(2, OldClubsMay.Invite, "Invite members", "And answer join requests");
        One(3, OldClubsMay.Ban, "Manage club ban list", "Ban and unban players");
        One(4, OldClubsMay.Announce, "Create club announcements", "Every member can read them");
        One(5, OldClubsMay.CreateEvents, "Create club events", "They show on the club's page");
        _note = may ? "A higher permission can promote, demote, or remove members from any lower permission." : "You can only change your own rank and lower ones.";

        void One(int i, OldClubsMay what, string name, string detail)
        {
            var on = now.HasFlag(what);
            Toggle("may " + what, list.Cell(i, 2, 3, 40), name, on, _ =>
            {
                var rank = _permissionsOf;
                void Set() => Save(done => _data.SetPermissions(club.Id, rank, now ^ what, done));
                if (on && what == OldClubsMay.SetPermissions && rank == club.Me)
                    Confirm("You won't be able to change permissions in this club anymore.", "Turn Off", Set, true);
                else Set();
            }, detail, may && !_busy);
        }
    }

    // ── Club chat ──

    private void EditChat(Box page, OldClub club)
    {
        Title("Club Chat");
        var fits = club.Members < FullWithChat;
        B.Word("says", page.Inset(120, 0).Below(30, 0).Top(200),
            club.Chat ? $"Club chat is on. While it's on, your club is limited to {FullWithChat} members."
            : fits ? $"Turn on club chat, and all members can talk in Chat. While it's on, your club is limited to {FullWithChat} members."
            : $"This club is not eligible for club chat. Your club must have less than {FullWithChat} members; it has {Count(club.Members)}.", 36, OldWatchUi.Align.Middle, wrap: true, shrink: 26);
        var key = page.Inset(400, 0).Below(270, 0).Top(100);
        if (club.Chat)
            B.Key("off", key, "Turn Off", () => Confirm("If you turn off club chat all messages will be erased. This cannot be undone! You will not be able to turn club chat back on for several hours.", "Turn Off",
                () => Save(done => _data.SetChat(club.Id, false, done)), true), OldPaint.Danger, usable: !_busy);
        else B.Key("on", key, "Turn On", () => Save(done => _data.SetChat(club.Id, true, done)), OldPaint.Main, usable: fits && !_busy);
    }

    // ── Deleting ──

    private void Delete(Box page, OldClub club)
    {
        Title("Delete Club");
        var at = page.Inset(120, 0);
        B.Word("name", at.Top(70), club.Name, 46, OldWatchUi.Align.Middle, shrink: 26);
        B.Word("member count", at.Below(70, 0).Top(50), club.Members == 1 ? "You're its only member." : $"Your club has {Count(club.Members)} members :(", 32, OldWatchUi.Align.Middle, shrink: 24, color: OldPaint.Heading);
        B.Word("says", at.Below(140, 0).Top(100), "Enter the club name to permanently delete your club. This can not be undone!", 32, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
        var typed = Write("delete name", at.Below(256, 0).Top(72), "Club name").Trim();
        var foot = page.Foot(100);
        B.Key("cancel", foot.Part(0, 3), "Cancel", Back, OldPaint.Go);
        B.Key("delete", foot.Part(2, 3), "Delete Club", () => Do("Deleting…", done => _data.DeleteClub(club.Id, done), $"Successfully deleted {club.Name}", () => Go("mine")), OldPaint.Danger, usable: typed == club.Name.Trim() && !_busy);
    }

    // ── Creating a club ──

    private void BeginCreate()
    {
        Fill("new name", "");
        Fill("new about", "");
        _newCategory = "";
    }

    /// <param name="step">Empty, then "2 12" and "3 12" for club 12: from there
    /// on the club exists, and Back leaves it as it is.</param>
    private void Create(Box page, string step)
    {
        Title("Create Club");
        var parts = step.Split(' ');
        if (parts.Length == 2 && long.TryParse(parts[1], out var id))
        {
            if (_data.Club(id) is not { } club) { Middle(page, _data.Problem(id) ?? "Loading your club…"); return; }
            if (parts[0] == "2") Access(page, club);
            else House(page, club);
            return;
        }
        if (_data.Limit() is not { } limit) { Middle(page, "One moment…"); return; }
        if (limit.Created >= limit.Most)
        {
            Middle(page.Above(130), $"You have too many clubs!\nPlayers can only be the creator of {limit.Most} clubs. Delete a club if you would like to make a new one.");
            B.Key("created", page.Foot(100).Inset(380, 0), "See My Clubs", () => { _onlyCreated = true; Go("mine"); }, OldPaint.Main);
            return;
        }

        var name = Labeled(page.Top(112), "new name", "Name your club", "Name", NameMost);
        var about = Labeled(page.Below(112, 14).Top(166), "new about", "Describe your club (optional)", "What your club is about", AboutMost, true);
        var pick = page.Below(306, 0).Above(90, 20);
        B.Word("category says", pick.Top(40), "Pick a category", 30);
        CategoryGrid(pick.Below(40, 12).Top(Math.Min(250, pick.H - 52)), _newCategory, one => _newCategory = one);

        var foot = page.Foot(90);
        B.Word("count", foot.LeftOf(400), $"Clubs you created: {limit.Created} of {limit.Most}", 28, shrink: 22);
        _note = name.Length == 0 ? "" : NameProblem(name) is { Length: > 0 } wrong ? wrong : AboutProblem(about) is { Length: > 0 } strange ? strange : _newCategory.Length == 0 ? "Pick a category to go on." : "";
        B.Key("create", foot.End(380), "Create Club", () => MakeClub(name, about), OldPaint.Main, size: 36,
            usable: NameProblem(name).Length == 0 && AboutProblem(about).Length == 0 && _newCategory.Length > 0 && !_busy);
    }

    private void MakeClub(string name, string about)
    {
        long made = 0;
        Do("Creating your club…", done => _data.Create(name, about, _newCategory, (id, problem) => { made = id; done(problem); }), "", () => Swap($"create:2 {made}"));
    }

    private void Access(Box page, OldClub club)
    {
        var y = page.Y;
        Box Next(float high, float gap) { var at = page with { Y = y, H = high }; y += high + gap; return at; }

        B.Word("made", Next(50, 14), $"{club.Name} is created. Now decide who gets in.", 32, shrink: 22, color: OldPaint.Heading);
        Pick(Next(84, 18), "Visibility", 2, ("public", "Public", club.Public, true, () => { if (!club.Public) AskPublic(club); }),
            ("private", "Private", !club.Public, true, () => { if (club.Public) Save(done => _data.SetPublic(club.Id, false, done)); }));
        Pick(Next(84, 18), "Membership", 3, Way(OldClubsJoining.Anyone), Way(OldClubsJoining.Ask), Way(OldClubsJoining.InviteOnly));
        var more = Next(84, 18);
        B.Word("more", more.Left(250), "Optional", 32);
        var keys = more.RightOf(250, 0);
        B.Key("set tags", keys.Part(0, 2), "Custom Tags", () => { Fill("club tags", string.Join(", ", club.Tags)); In(club, "edit:tags"); }, OldPaint.Go, size: 30, detail: club.Tags.Count == 0 ? "None" : Short("#" + string.Join(" #", club.Tags), 30));
        B.Key("set pictures", keys.Part(1, 2), "Pictures", () => In(club, "edit:pictures"), OldPaint.Go, size: 30, detail: club.Photos.Count(p => p is not null) + (club.Picture is null ? 0 : 1) + " of 4");
        if (!club.Public) _note = "Private clubs must be invite only.";
        B.Key("next", page.Foot(100).End(380), "Next", () => Swap($"create:3 {club.Id}"), OldPaint.Main, size: 36);

        (string, string, bool, bool, Action) Way(OldClubsJoining who) => (who.ToString(), Name(who), club.Joining == who, club.Public || who == OldClubsJoining.InviteOnly,
            () => { if (club.Joining != who) Save(done => _data.SetJoining(club.Id, who, done)); });
    }

    private void Pick(Box row, string name, int of, params (string Id, string Name, bool On, bool Usable, Action Press)[] ways)
    {
        B.Word(name, row.Left(230), name, 32, shrink: 22);
        for (var i = 0; i < ways.Length; i++)
        {
            var way = ways[i];
            B.Key("pick " + way.Id, row.RightOf(250, 0).Part(i, of), way.Name, way.Press, way.On ? OldPaint.Main : OldPaint.Tool, size: 30, usable: way.Usable && !_busy);
        }
    }

    private void House(Box page, OldClub club)
    {
        B.Word("ready", page.Top(60), $"{club.Name} is ready!", 40, OldWatchUi.Align.Middle, shrink: 24, color: OldPaint.Heading);
        var row = page.Below(60, 40).Top(150);
        B.Key("share", row.Part(0, 3), "Share", () => Do("", done => _data.Share(club.Id, done), "The link to this club is copied."), size: 36, detail: "Copy a link to your club", usable: club.MayShare && !_busy);
        B.Key("send", row.Part(1, 3), "Send Invites", () => BeginFind(club, false), OldPaint.Go, size: 36, detail: "Friends and others");
        B.Key("house", row.Part(2, 3), "Clubhouse", () => In(club, "edit:clubhouse"), OldPaint.Go, size: 36, detail: club.Clubhouse?.Name ?? "Choose one (optional)");
        B.Word("says", page.Below(300, 0).Top(110), "The clubhouse is one of your rooms where all club members can meet. You can choose it later, too: everything here is in the club's Settings.", 30, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
        B.Key("done", page.Foot(100).End(380), "Done", () => Swap("club:" + club.Id), OldPaint.Main, size: 36);
    }

    /// <summary>What one agrees to before a club is there for everyone.</summary>
    private void Rules(Box page, OldClub club)
    {
        Title("Public Clubs");
        B.Word("must", page.Top(50), "Public clubs must follow these rules", 34, color: OldPaint.Heading);
        var says = new[]
        {
            "Club ownership is an active responsibility. You are responsible for ensuring your club has enough moderators and maintains a good reputation.", "Clubs with sexual themes must be private.",
            "Clubs may not promote illegal behavior.", "Clubs associated with moderation incidents may be reviewed and forced private or shut down.",
        };
        B.Word("rules", page.Below(50, 14).Above(100, 24), string.Join("\n\n", says.Select(s => "• " + s)), 32, OldWatchUi.Align.TopLeft, wrap: true, shrink: 24);
        var foot = page.Foot(100);
        B.Key("cancel", foot.Part(0, 3), "Cancel", Back, OldPaint.Go);
        B.Key("rules all", foot.Part(1, 3), "Full Rules", () => _data.ShowRules(), OldPaint.Go);
        B.Key("agree", foot.Part(2, 3), "I Agree", () => Save(done => _data.SetPublic(club.Id, true, done), Back), OldPaint.Main, usable: !_busy);
    }
}
