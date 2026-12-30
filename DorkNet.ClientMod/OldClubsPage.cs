// A club's page, laid out like Room Details: picture, name, description and
// tags on top, below them its people, the tools, and the way in. And its
// members, with what can be done to them.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed partial class OldClubsMenu
{
    private const float MiddleHeight = 345;

    private int _photo;
    private OldClubsRank _onlyRank;
    private readonly Dictionary<string, OldClubsPeopleSort> _peopleSort = new();
    private OldClubsFrom _from = OldClubsFrom.Friends;
    private OldClubsPerson? _person;
    private readonly HashSet<(long Club, long Player)> _invited = new();

    /// <summary>Back to how everything is when the menu opens.</summary>
    private void Forget()
    {
        (_photo, _onlyRank, _from, _person, _draft) = (0, OldClubsRank.None, OldClubsFrom.Friends, null, null);
        _peopleSort.Clear();
        _invited.Clear();
    }

    private void AClub(Box page, long id, string view, string part)
    {
        if (_data.Club(id) is not { } club)
        {
            Title("Club Details");
            if (_data.Problem(id) is not { } problem) { Middle(page, "Loading the club…"); return; }
            Middle(page.Above(150), problem);
            B.Key("again", page.Foot(120).Inset(420, 20), "Try Again", () => _data.Reload(id), OldPaint.Main);
            return;
        }
        // What a view is for can be taken from the player while it is open.
        var may = view switch
        {
            "requests" or "invite" => May(club, OldClubsMay.Invite),
            "bans" or "ban" => May(club, OldClubsMay.Ban),
            "choose" or "target" or "write" => May(club, OldClubsMay.Announce),
            "photo" => May(club, part == ForNews ? OldClubsMay.Announce : OldClubsMay.EditDetails),
            "announcements" or "events" or "news" or "settings" => IsIn(club),
            "members" or "member" => SeesMembers(club),
            _ => true,
        };
        if (!may)
        {
            Title("Club Details");
            Middle(page, view is "announcements" or "events" or "news" or "settings" or "members" ? "Only members of this club can see this." : "You can't do this in this club.");
            return;
        }
        switch (view)
        {
            case "announcements": News(page, club); break;
            case "news": ANews(page, club, long.TryParse(part, out var news) ? news : 0); break;
            case "newsorder": NewsOrder(page); break;
            case "choose": ChooseLink(page, club); break;
            case "target": ChooseTarget(page, club); break;
            case "write": WriteNews(page, club); break;
            case "photo": PickPhoto(page, club, int.TryParse(part, out var place) ? place : 0); break;
            case "events": Events(page, club); break;
            case "members": Members(page, club); break;
            case "show": Show(page); break;
            case "order": PeopleOrder(page, part); break;
            case "member": Member(page, club); break;
            case "requests": Requests(page, club); break;
            case "invite": Find(page, club, false); break;
            case "bans": Bans(page, club); break;
            case "ban": Find(page, club, true); break;
            case "settings": Settings(page, club); break;
            case "edit": Edit(page, club, part); break;
            default: Details(page, club); break;
        }
    }

    private static bool May(OldClub club, OldClubsMay what) => IsIn(club) && club.May.HasFlag(what);
    private static bool IsIn(OldClub club) => club.Me >= OldClubsRank.Member;
    private static bool SeesMembers(OldClub club) => club.Public || IsIn(club);

    private void In(OldClub club, string view) => Enter($"club:{club.Id}:{view}");

    /// <summary>None is picked on the club's first view; a picked one leads
    /// back to it, and so does Back.</summary>
    private Box ClubTabs(Box page, OldClub club)
    {
        Title(View == $"club:{club.Id}" ? "Club Details" : Short(club.Name, 30));
        var tabs = new List<(string View, string Name, bool Usable)>
        {
            ("announcements", IsIn(club) && club.Unread > 0 ? $"Announcements ({club.Unread})" : "Announcements", IsIn(club)),
            ("events", "Events", IsIn(club)),
            ("members", club.ForCreator ? "Subscribers" : "Members", SeesMembers(club)),
        };
        if (IsIn(club)) tabs.Add(("settings", "Settings", true));
        var row = page.Top(TabHeight);
        var first = $"club:{club.Id}";
        for (var i = 0; i < tabs.Count; i++)
        {
            var tab = tabs[i];
            var view = $"{first}:{tab.View}";
            B.Key("tab " + tab.View, row.Part(i, tabs.Count), tab.Name, () =>
            {
                if (View == first) { Enter(view); return; }
                if (View != view) { Swap(view); return; }
                Back();
                if (View == view) Swap(first); // it was opened on this tab
            }, View == view ? OldPaint.Main : OldPaint.Go, size: 30, usable: tab.Usable);
        }
        return page.Below(TabHeight, 22);
    }

    // ── The club ──

    private void Details(Box page, OldClub club)
    {
        var body = ClubTabs(page, club);
        var top = body.Above(MiddleHeight, 20);
        Pictures(top.Left(top.H), club);

        var words = top.RightOf(top.H, 24);
        var tags = (club.Category.Length > 0 ? new[] { club.Category.ToLowerInvariant() } : Array.Empty<string>()).Concat(club.Tags).Select(t => "#" + t);
        B.Word("name", words.Top(64), club.Name, 50, shrink: 28);
        B.Word("description", words.Below(64, 8).Above(40, 8), club.Description.Length > 0 ? club.Description : "This club has no description yet.", 28, OldWatchUi.Align.TopLeft, wrap: true, shrink: 21);
        B.Word("tags", words.Foot(40), string.Join("  ", tags), 28, shrink: 20);

        var middle = body.Foot(MiddleHeight);
        const float between = 24, tools = 184;
        var side = (middle.W - 2 * between - tools) / 2;
        Leaders(middle.Left(side), club);
        ClubTools(middle with { X = middle.X + side + between, W = tools }, club);
        WayIn(middle.End(side), club);
    }

    /// <summary>The club's picture, and arrows when there are photos too.</summary>
    private void Pictures(Box at, OldClub club)
    {
        var all = new[] { club.Picture }.Concat(club.Photos).Where(p => p is not null).ToList();
        var place = all.Count > 1 ? at.Above(ToolHeight, 12) : at;
        if (all.Count == 0)
        {
            B.Panel("no picture", place);
            B.Word("no picture says", place.Inset(20, 0), "No picture", 28, OldWatchUi.Align.Middle, shrink: 20);
            return;
        }
        _photo = (_photo % all.Count + all.Count) % all.Count;
        B.Picture("picture", place, all[_photo]);
        if (all.Count == 1) return;
        var row = at.Foot(ToolHeight);
        B.Key("photo back", row.Left(ArrowWidth), "", () => _photo--, icon: OldIcons.Left);
        B.Word("photo of", row.Inset(ArrowWidth + 6, 0), $"{_photo + 1} of {all.Count}", 28, OldWatchUi.Align.Middle, shrink: 20);
        B.Key("photo next", row.End(ArrowWidth), "", () => _photo++, icon: OldIcons.Right);
    }

    private void Leaders(Box at, OldClub club)
    {
        const int across = 3;
        Faces(at.Row(0, 2, 12), "Leaders", "leader ", club.Leaders);
        if (SeesMembers(club)) Faces(at.Row(1, 2, 12), club.ForCreator ? "New Subscribers" : "New Members", "new ", club.NewMembers);

        void Faces(Box row, string heading, string id, IReadOnlyList<OldClubsPerson> people)
        {
            if (people.Count == 0) return;
            B.Word(id + "heading", row.Top(34), heading, 28, shrink: 22);
            for (var i = 0; i < across && i < people.Count; i++)
            {
                var person = people[i];
                var cell = row.Below(34, 6).Part(i, across, 20);
                Face(id + i, cell.Above(28, 6) with { W = cell.H - 34 }, person.Picture, () => OldMenus.Open("profile", person.Id.ToString()));
                B.Word(id + i + " name", cell.Foot(28), Short(person.Name, 14), 22, shrink: 20);
            }
        }
    }

    private void ClubTools(Box at, OldClub club)
    {
        Tool(0, "share", "Share", () => Do("", done => _data.Share(club.Id, done), "The link to this club is copied."), OldPaint.Tool, IsIn(club) && club.MayShare && !_busy);
        Tool(1, "chat", "Chat", () => OldMenus.Open("chat", "club:" + club.Id), OldPaint.Go, IsIn(club) && club.Chat);
        Tool(2, "report", "Report", () => OldMenus.Open("report", "club:" + club.Id), OldPaint.Danger, club.MayReport && club.Me != OldClubsRank.Creator);

        void Tool(int i, string id, string name, Action press, int color, bool usable) =>
            B.Key(id, new Box(at.X, at.Y + 14 + i * 110, at.W, 82), name, press, color, size: 32, usable: usable);
    }

    private void WayIn(Box at, OldClub club)
    {
        B.Word("count", at.Top(44), HowMany(club), 34, shrink: 24);
        var facts = new List<string>();
        if (!club.ForCreator) facts.Add((club.Public ? "Public. " : "Private. ") + club.Joining switch { OldClubsJoining.Anyone => "Anyone can join.", OldClubsJoining.Ask => "Ask to join.", _ => "Invite only." });
        if (club.MinLevel > 1) facts.Add($"From level {club.MinLevel}.");
        if (club.Official) facts.Add("Made by Rec Room.");
        B.Word("facts", at.Below(44, 6).Top(68), string.Join(" ", facts), 26, OldWatchUi.Align.TopLeft, wrap: true, shrink: 20);
        if (IsIn(club)) B.Word("you", at.Below(118, 6).Top(36), $"You're {(club.ForCreator && club.Me == OldClubsRank.Member ? "subscribed" : A(club.Me))}." + (club.Home ? " This is your home club." : ""), 26, shrink: 20, color: OldPaint.Heading);

        var ways = at.Foot(150).Top(130);
        if (IsIn(club))
        {
            var invites = May(club, OldClubsMay.Invite);
            if (invites) B.Key("send", ways.Left(ways.W * .4f), "Send Invites", () => BeginFind(club, false), OldPaint.Go, size: 30);
            var creator = club.ForCreator && club.Clubhouse is null && club.Leaders.Count > 0 ? club.Leaders[0] : null;
            if (creator is not null) B.Key("creator", invites ? ways.RightOf(ways.W * .4f) : ways, "Visit Profile", () => OldMenus.Open("profile", creator.Id.ToString()), OldPaint.Main, size: 36);
            else B.Key("clubhouse", invites ? ways.RightOf(ways.W * .4f) : ways, "Visit Clubhouse", () => Visit(club), OldPaint.Main, size: 36,
                detail: club.Clubhouse?.Name ?? "No clubhouse", usable: club.Clubhouse is not null && !_busy);
            _note = club.Unread switch { 0 => "", 1 => "There's an announcement you haven't read.", _ => $"There are {club.Unread} announcements you haven't read." };
            return;
        }

        var (says, detail, usable, why) = Joining(club);
        _note = why.Length > 0 ? why : club.ForCreator ? "Subscribe to see their announcements and events." : "Join to see announcements and events, and to visit the clubhouse.";
        var left = ways.Left(ways.W * .4f);
        if (club.Me == OldClubsRank.Invited)
            B.Key("decline", left, "Decline", () => Confirm($"Decline the invite to {club.Name}?", "Decline", () => Do("Declining…", done => _data.Decline(club.Id, done), "Invite declined.")), size: 30, usable: !_busy);
        else
            B.Key("clubhouse", left, "Clubhouse", () => Confirm("Become a member!\nYou must be a member of the club to visit the clubhouse.", "Join and Go", () => StartJoin(club, true)), OldPaint.Go, size: 30,
                detail: club.Clubhouse is null ? "No clubhouse" : "For members", usable: usable && club.Clubhouse is not null && club.Joining == OldClubsJoining.Anyone);
        B.Key("join", ways.RightOf(ways.W * .4f), says, () => Join(club), OldPaint.Main, size: 36, detail: detail, usable: usable);
    }

    /// <summary>What the button to join says, and why it can't be pressed.</summary>
    private (string Says, string Detail, bool Usable, string Why) Joining(OldClub club)
    {
        var full = club.Chat && club.Members >= FullWithChat;
        if (_busy) return ("Loading…", "", false, "");
        return club.Me switch
        {
            OldClubsRank.Banned => ("Banned", "", false, "You have been banned from this club by one of the club's leaders or moderators."),
            OldClubsRank.Denied => ("Request Denied", "", false, "The club's leaders decided against your request."),
            OldClubsRank.Asked => ("Request Pending", "", false, "One of the club's leaders has to accept your request."),
            _ when full => ("Club Full", $"{FullWithChat} members", false, $"With club chat on, a club is limited to {FullWithChat} members."),
            OldClubsRank.Invited => ("Accept Invite", "", true, "You're invited to this club."),
            _ when club.Joining == OldClubsJoining.InviteOnly => ("Join Club", "Invite only", false, "You need an invite. The description may say how to apply, or ask one of the leaders."),
            _ when club.Joining == OldClubsJoining.Ask => ("Ask to Join", "", true, ""),
            _ => (club.ForCreator ? "Subscribe" : "Join Club", "", true, ""),
        };
    }

    private void Join(OldClub club)
    {
        var (question, yes) = club switch
        {
            { ForCreator: true } => ($"Subscribe to {club.Name}?", "Subscribe"),
            { Me: OldClubsRank.Invited } => ($"Accept the invite and join {club.Name}?", "Join"),
            { Joining: OldClubsJoining.Ask } => ($"Ask to join {club.Name}?\nOne of the club's leaders has to accept your request.", "Ask to Join"),
            _ => ($"Join {club.Name}?", "Join"),
        };
        Confirm(question, yes, () => StartJoin(club, false));
    }

    private void StartJoin(OldClub club, bool go)
    {
        var asks = club.Joining == OldClubsJoining.Ask && club.Me != OldClubsRank.Invited;
        if (club.ForCreator) Do("Subscribing…", done => _data.Join(club.Id, done), $"Subscribed to {club.Name}!");
        else Do(asks ? "Requesting…" : "Joining…", done => _data.Join(club.Id, done), asks ? $"Requested to join {club.Name}!" : $"Successfully joined {club.Name}!", go ? () => Visit(club) : null);
    }

    private void Visit(OldClub club) => Do("Going to the clubhouse…", done => _data.Visit(club.Id, done), "");

    private static string HowMany(OldClub club) => (club.Members, club.ForCreator) switch
    {
        (1, true) => "1 subscriber",
        (1, false) => "1 member",
        (_, true) => Count(club.Members) + " subscribers",
        _ => Count(club.Members) + " members",
    };

    private static string A(OldClubsRank rank) => rank == OldClubsRank.Creator ? "the creator" : "a " + Name(rank).ToLowerInvariant();

    // ── Members ──

    private void Members(Box page, OldClub club)
    {
        var body = ClubTabs(page, club);
        var tools = body.Top(ToolHeight);
        const float show = 280, sort = 350;
        var words = Look("members", tools.LeftOf(show + sort + Gap), "Search…");
        B.Key("show", tools.End(show + sort + Gap).Left(show), "Show: " + (_onlyRank == OldClubsRank.None ? "Any" : Name(_onlyRank)), () => In(club, "show"), OldPaint.Go, size: 28);
        Order("members", tools.End(sort), club);

        var rest = body.Below(ToolHeight, 24);
        var keys = new List<(string Id, string Name, Action Press)>();
        if (May(club, OldClubsMay.Invite))
        {
            keys.Add(("send", "Send Invites", () => BeginFind(club, false)));
            // Nobody can ask where asking isn't a way in.
            if (club.Joining == OldClubsJoining.Ask) keys.Add(("requests", "Join Requests", () => In(club, "requests")));
        }
        if (May(club, OldClubsMay.Ban)) keys.Add(("bans", "Club Bans", () => In(club, "bans")));
        for (var i = 0; i < keys.Count; i++) B.Key(keys[i].Id, rest.Foot(ToolHeight).LeftOf(300).Part(i, 3), keys[i].Name, keys[i].Press, OldPaint.Go, size: 28);

        PeopleList(rest, _data.Members(club.Id, words, _onlyRank, SortOf("members")), 2, ArrowWidth + 16,
            words.Length > 0 || _onlyRank != OldClubsRank.None ? "No results found." : "This club has no members.", "Loading members…",
            p => p.Since.Length > 0 ? $"{Name(p.Rank)}, joined {p.Since}" : Name(p.Rank),
            (end, person, id) =>
            {
                if (MayChange(club, person)) B.Key(id + " edit", end.End(ArrowWidth).Inset(0, 7), "", () => { _person = person; In(club, "member"); }, icon: OldIcons.Edit);
            });
    }

    private static bool MayChange(OldClub club, OldClubsPerson person) =>
        IsIn(club) && club.Me > person.Rank && club.Me > OldClubsRank.Member;

    /// <summary>People in one or two columns, with room for buttons at the end
    /// of each. The picture leads to their profile.</summary>
    private void PeopleList(Box at, OldClubsList<OldClubsPerson>? list, int across, float end, string empty, string loading,
        Func<OldClubsPerson, string> detail, Action<Box, OldClubsPerson, string> keys)
    {
        var place = at.Above(ToolHeight, 24);
        if (!Ready(place, list, empty, loading)) return;
        var (rows, gap) = Fit(place.H, RowHeight, 18);
        var each = rows * across;
        var first = Pages("people", at.Foot(ToolHeight), list!.Items.Count, each, list.HasMore, list.More) * each;
        for (var i = 0; i < each && first + i < list.Items.Count; i++)
        {
            var person = list.Items[first + i];
            var row = new Box(place.X, place.Y + i / across * (RowHeight + gap), place.W, RowHeight).Part(i % across, across, 32);
            PersonRow("person " + i, row, person.Picture, person.Name, detail(person), () => OldMenus.Open("profile", person.Id.ToString()), end);
            keys(row.End(end), person, "person " + i);
        }
    }

    private OldClubsPeopleSort SortOf(string list) => _peopleSort.GetValueOrDefault(list);

    private void Order(string list, Box at, OldClub club) =>
        B.Key("sort", at, "Sort: " + Name(SortOf(list), list), () => In(club, "order:" + list), OldPaint.Go, size: 28);

    private void PeopleOrder(Box page, string list)
    {
        Title("Sort By");
        Options(page, Enum.GetValues<OldClubsPeopleSort>(), SortOf(list), sort => Name(sort, list), sort => _peopleSort[list] = sort);
    }

    private static string Name(OldClubsPeopleSort sort, string list) => sort switch
    {
        OldClubsPeopleSort.Newest => list == "members" ? "Joined (Newest)" : "Newest First",
        OldClubsPeopleSort.Oldest => list == "members" ? "Joined (Oldest)" : "Oldest First",
        OldClubsPeopleSort.NameUp => "Username (A - Z)",
        OldClubsPeopleSort.NameDown => "Username (Z - A)",
        _ => "Default",
    };

    private void Show(Box page)
    {
        Title("Show");
        Options(page, new[] { OldClubsRank.None, OldClubsRank.Creator, OldClubsRank.CoOwner, OldClubsRank.Moderator, OldClubsRank.Member }, _onlyRank,
            rank => rank == OldClubsRank.None ? "Any" : Name(rank), rank => _onlyRank = rank);
    }

    // ── One member ──

    private void Member(Box page, OldClub club)
    {
        Title("Edit Player");
        if (_person is not { } person) { Middle(page, "Pick someone in Members first."); return; }
        const float face = 200;
        Face("face", page.Top(face).Left(face), person.Picture, () => OldMenus.Open("profile", person.Id.ToString()));
        var words = page.Top(face).RightOf(face).LeftOf(280);
        B.Word("name", words.Top(70), person.Name, 48, shrink: 26);
        B.Word("user", words.Below(70, 0).Top(44), "@" + person.User, 30, shrink: 20);
        B.Word("since", words.Below(118, 0).Top(44), $"{Name(person.Rank)}, joined {person.Since}", 28, shrink: 20);
        B.Key("profile", page.Top(82).End(252), "Visit Profile", () => OldMenus.Open("profile", person.Id.ToString()), OldPaint.Go, size: 30);

        var may = MayChange(club, person);
        var rest = page.Below(face, 34);
        B.Word("permission", rest.Top(42), "Permission", 32, color: OldPaint.Heading);
        var ranks = new[] { OldClubsRank.Member, OldClubsRank.Moderator, OldClubsRank.CoOwner }.Where(r => r < club.Me).ToList();
        for (var i = 0; i < ranks.Count; i++)
        {
            var rank = ranks[i];
            var place = rest.Below(42, 12).Top(92).Part(i, 3);
            B.Key("rank " + rank, place, Name(rank), () => AskRank(club, person, rank), rank == person.Rank ? OldPaint.Main : OldPaint.Tool, usable: may && !_busy);
            B.Word($"rank {rank} may", (place with { Y = place.Bottom + 14 }) with { H = page.Bottom - 90 - 20 - place.Bottom - 14 }, Can(club.Permissions.GetValueOrDefault(rank)), 26, OldWatchUi.Align.TopLeft, wrap: true, shrink: 20);
        }

        var foot = page.Foot(90);
        if (May(club, OldClubsMay.Invite))
            B.Key("remove", foot.Part(0, 3), "Remove", () => Confirm($"Are you sure you want to remove @{person.User} from the club?", "Remove",
                () => Do("Removing…", done => _data.Remove(club.Id, person.Id, done), $"Successfully removed @{person.User}", Back)), usable: may && !_busy, detail: "Without a ban");
        if (May(club, OldClubsMay.Ban))
            B.Key("ban", foot.Part(1, 3), "Ban", () => AskBan(club, person, true, Back), OldPaint.Danger, usable: may && !_busy, detail: "Until they're unbanned");
        _note = "A higher permission can promote, demote, or remove members from any lower permission.";
    }

    private void AskRank(OldClub club, OldClubsPerson person, OldClubsRank rank)
    {
        if (rank == person.Rank) return;
        var asked = rank == OldClubsRank.CoOwner;
        Confirm(asked ? $"Invite {person.Name} to be a Co-owner?\nThey have to accept before it counts." : $"Make {person.Name} a {Name(rank)}?", asked ? "Invite" : "Make " + Name(rank),
            () => Do("Updating…", done => _data.SetRank(club.Id, person.Id, rank, done),
                asked ? $"Successfully invited {person.Name} to be Co-owner" : $"Successfully updated {person.Name}'s permission",
                () => { if (!asked) _person = person with { Rank = rank }; }));
    }

    private void AskBan(OldClub club, OldClubsPerson person, bool on, Action? then = null) =>
        Confirm(on ? $"Are you sure you want to ban @{person.User} from the club?" : $"Are you sure you want to unban {person.Name} (@{person.User})?", on ? "Ban" : "Unban",
            () => Do(on ? "Banning…" : "Unbanning…", done => _data.SetBanned(club.Id, person.Id, on, done), on ? $"Successfully banned @{person.User}" : $"Successfully unbanned @{person.User}", then), on);

    /// <summary>What a rank may do, a line for each.</summary>
    private static string Can(OldClubsMay may)
    {
        var all = new List<string>();
        void Add(OldClubsMay one, string says) { if (may.HasFlag(one)) all.Add(says); }
        Add(OldClubsMay.EditDetails, "Edits club details");
        Add(OldClubsMay.SetPermissions, "Edits permissions");
        Add(OldClubsMay.Invite, "Invites, accepts requests");
        Add(OldClubsMay.Ban, "Bans and unbans");
        Add(OldClubsMay.Announce, "Creates announcements");
        Add(OldClubsMay.CreateEvents, "Creates events");
        return all.Count == 0 ? "No special permissions" : string.Join("\n", all);
    }

    // ── Requests ──

    private void Requests(Box page, OldClub club)
    {
        Title("Join Requests");
        var tools = page.Top(ToolHeight);
        var words = Look("requests", tools.LeftOf(350), "Search…");
        Order("requests", tools.End(350), club);
        var rest = page.Below(ToolHeight, 24);
        const float accept = 200, deny = 170;
        var list = _data.Requests(club.Id, words, SortOf("requests"));
        PeopleList(rest, list, 1, accept + deny + 2 * Gap, words.Length > 0 ? "No results found." : "No one is asking to join right now.", "Loading requests…",
            p => p.Since.Length > 0 ? $"@{p.User}, asked {p.Since}" : "@" + p.User,
            (end, person, id) =>
            {
                var keys = end.RightOf(0).Inset(0, 5);
                B.Key(id + " deny", keys.Left(deny), "Deny", () => Do("Denying…", done => _data.Answer(club.Id, person.Id, false, done), $"Successfully denied @{person.User}"), size: 30, usable: !_busy);
                B.Key(id + " accept", keys.End(accept), "Accept", () => Do("Accepting…", done => _data.Answer(club.Id, person.Id, true, done), $"Successfully accepted @{person.User}"), OldPaint.Main, size: 30, usable: !_busy);
            });
        if (list is not { Problem: null, Items.Count: > 1 } || words.Length > 0) return;
        var foot = rest.Foot(ToolHeight).Left(600);
        B.Key("accept all", foot.Part(0, 2), "Accept All", () => Confirm("Are you sure you want to accept all of the club's join requests?", "Accept All",
            () => Do("Accepting…", done => _data.AnswerAll(club.Id, true, done), "Successfully accepted all requests!")), size: 30, usable: !_busy);
        B.Key("deny all", foot.Part(1, 2), "Deny All", () => Confirm("Are you sure you want to deny all of the club's join requests?", "Deny All",
            () => Do("Denying…", done => _data.AnswerAll(club.Id, false, done), "Successfully denied all requests"), true), OldPaint.Danger, size: 30, usable: !_busy);
    }

    // ── Bans ──

    private void Bans(Box page, OldClub club)
    {
        Title("Club Bans");
        var tools = page.Top(ToolHeight);
        const float add = 200, sort = 350;
        var words = Look("bans", tools.LeftOf(sort + add + Gap), "Search…");
        Order("bans", tools.End(sort + add + Gap).Left(sort), club);
        B.Key("add", tools.End(add), "Add Ban", () => BeginFind(club, true), OldPaint.Go, size: 30);
        PeopleList(page.Below(ToolHeight, 24), _data.Bans(club.Id, words, SortOf("bans")), 2, 170, words.Length > 0 ? "No results found." : "No one is banned from this club.", "Loading bans…",
            p => "@" + p.User, (end, person, id) => B.Key(id + " unban", end.End(150).Inset(0, 5), "Unban", () => AskBan(club, person, false), size: 28, usable: !_busy));
    }

    // ── Finding players, to invite or to ban ──

    private void BeginFind(OldClub club, bool ban)
    {
        _from = ban ? OldClubsFrom.Recent : OldClubsFrom.Friends;
        Fill("players", "");
        _typed.Remove("players");
        In(club, ban ? "ban" : "invite");
    }

    private void Find(Box page, OldClub club, bool ban)
    {
        Title(ban ? "Add Ban" : "Send Invites");
        var from = ban ? new[] { OldClubsFrom.Recent, OldClubsFrom.Nearby, OldClubsFrom.Blocked, OldClubsFrom.Search } : new[] { OldClubsFrom.Friends, OldClubsFrom.Recent, OldClubsFrom.Nearby, OldClubsFrom.Search };
        var row = page.Top(TabHeight);
        for (var i = 0; i < from.Length; i++)
        {
            var one = from[i];
            B.Key("from " + one, row.Part(i, 4), one.ToString(), () => { _from = one; FirstPage("people"); }, one == _from ? OldPaint.Main : OldPaint.Go, size: 32);
        }
        var rest = page.Below(TabHeight, 24);
        var words = "";
        if (_from == OldClubsFrom.Search)
        {
            words = Look("players", rest.Top(ToolHeight), "Search for players…");
            rest = rest.Below(ToolHeight, 24);
            if (words.Length == 0) { Middle(rest, ban ? "Type the name of the player to ban." : "Type the name of the player to invite."); return; }
        }
        var list = _data.Players(club.Id, _from, words);
        PeopleList(rest, list, 2, 170, _from switch
            {
                OldClubsFrom.Friends => "There are no friends who can be invited :(",
                OldClubsFrom.Nearby => ban ? "There are no other players in this room." : "There are no nearby players who can be invited :(",
                OldClubsFrom.Recent => "You haven't met anyone recently.",
                OldClubsFrom.Blocked => "You haven't blocked anyone.",
                _ => "No players found. Check the spelling, or try a part of the name.",
            }, "Loading players…", p => "@" + p.User, (end, person, id) =>
            {
                var key = end.End(150).Inset(0, 5);
                if (_data.RankOf(club.Id, person.Id) is not { } rank) { B.Key(id + (ban ? " ban" : " invite"), key, "…", () => { }, size: 28, usable: false); return; }
                if (ban)
                {
                    if (rank == OldClubsRank.Banned) B.Key(id + " unban", key, "Unban", () => AskBan(club, person, false), size: 28, usable: !_busy);
                    else B.Key(id + " ban", key, "Ban", () => AskBan(club, person, true), OldPaint.Danger, size: 28, usable: !_busy && club.Me > rank);
                    return;
                }
                var sent = rank == OldClubsRank.Invited || _invited.Contains((club.Id, person.Id));
                B.Key(id + " invite", key, sent ? "Invited" : rank >= OldClubsRank.Member ? "Member" : rank == OldClubsRank.Banned ? "Banned" : rank == OldClubsRank.Asked ? "Asked" : "Invite",
                    () => Do("Inviting…", done => _data.Invite(club.Id, person.Id, done), "Invite sent!", () => _invited.Add((club.Id, person.Id))),
                    size: 28, usable: !_busy && !sent && rank is OldClubsRank.None or OldClubsRank.Denied);
            });
        if (ban || list is not { Problem: null, Items.Count: > 0 }) return;
        var all = rest.Foot(ToolHeight).Left(420);
        if (_from == OldClubsFrom.Friends)
            B.Key("all friends", all, "Invite All Friends", () => Confirm($"Are you sure you want to invite everyone on your friends list to {club.Name}?\nYou can only do this once per month.", "Invite All Friends",
                () => Do("Inviting all friends…", done => _data.InviteFriends(club.Id, done), "Invited all your friends!")), size: 30, usable: !_busy);
        if (_from == OldClubsFrom.Nearby)
            B.Key("all nearby", all, "Invite All Nearby", () => Confirm($"Are you sure you want to invite all of the players in this room to {club.Name}?", "Invite All Nearby",
                () => Do("Inviting everyone nearby…", done => _data.InviteNearby(club.Id, done), "Invited everyone nearby!")), size: 30, usable: !_busy);
    }
}
