// The player's own pages on the old watch: Profile and Bio as they were until
// January 2023, the portfolio, and what the new watch added to them.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DorkNet.ClientMod;

/// <summary>Who may see that the player is online; the game's own numbers.</summary>
internal enum OldMeVisible { All = 0, Friends = 1, Favorites = 2, NoOne = 3 }

/// <summary>The player, as their own pages show them.</summary>
internal sealed record OldMeAccount
{
    public string Username { get; init; } = "";
    public string DisplayName { get; init; } = "";
    /// <summary>After the name on the nametag; empty for none.</summary>
    public string Emoji { get; init; } = "";
    public string Bio { get; init; } = "";
    public string? Picture { get; init; }
    public string? Banner { get; init; }
    public bool Junior { get; init; }
    public int Level { get; init; }
    /// <summary>How far to the next one, 0 to 1.</summary>
    public float Progress { get; init; }
    public int Friends { get; init; }
    public int Subscribers { get; init; }
    public long Tokens { get; init; }
    public bool Plus { get; init; }
    public bool InParty { get; init; }
    /// <summary>Null while it isn't known.</summary>
    public bool? HasPassword { get; init; }
    public string Email { get; init; } = "";
    public string Phone { get; init; } = "";
    /// <summary>False for a while after a change, if the server limits it.</summary>
    public bool CanChangeUsername { get; init; } = true;
    /// <summary>The badge on the nametag, or -1.</summary>
    public int Badge { get; init; } = -1;
    public IReadOnlyList<int> EarnedBadges { get; init; } = Array.Empty<int>();
    public int Pronouns { get; init; }
    public int Pride { get; init; }
    public OldMeVisible VisibleTo { get; init; }
    public bool TellsFriends { get; init; }
    public bool ShowsActivity { get; init; }
    public bool ShinyNametag { get; init; }
    public bool Partner { get; init; }
    public OldMePerson? Supports { get; init; }
    /// <summary>Its name, what it is and what its players are like; null when
    /// there are no leagues.</summary>
    public (string Name, string About, string Traits)? League { get; init; }
    /// <summary>Such as "Steam", and the name there; null if there is none.</summary>
    public (string Platform, string Name)? Linked { get; init; }
    /// <summary>May see and make inventions and custom clothing.</summary>
    public bool Creations { get; init; } = true;
    public bool CanDelete { get; init; }
    public bool CanQuit { get; init; }
    public long CreatorClub { get; init; }
}

internal sealed record OldMePerson(string Id, string Name, string Detail, string? Picture);

/// <summary>A room, invention, photo or whatever else is in the portfolio.</summary>
internal sealed record OldMeThing(string Id, string Name, string Detail, string? Picture);

/// <summary>Pages and tools of the game's own that the menu opens.</summary>
internal enum OldMePage
{
    BlockList, SavedOutfits, ChangePassword, CreatePassword, JuniorName, Membership,
    LinkedAccount, PrivacyPolicy, PartnerInfo, AgeWebsite, Camera, MakerPen, Customizer, Logout, Quit,
}

/// <summary>What the pages need from the game. Lists and the account are null
/// while they load, and asking again costs nothing. Actions report a problem
/// in words, or null when it worked.</summary>
internal interface IOldMeData
{
    OldMeAccount? Me { get; }
    /// <summary>The game's own drawing of a cheer badge.</summary>
    object? BadgeIcon(int badge);

    /// <summary>What went wrong loading "me" or a list, or null.</summary>
    string? Trouble(string what);
    void Retry(string what);

    /// <param name="kind">rooms, inventions, clothing, photos, announcements or clubs.</param>
    /// <param name="filter">Rooms: all, showcase, created, co-owned. Photos: recent, cheers.</param>
    IReadOnlyList<OldMeThing>? Things(string kind, string filter, string search);
    /// <summary>How many there are of a kind of thing, or people on a list.</summary>
    int? Count(string kind);
    /// <param name="list">subscribers or subscriptions.</param>
    /// <param name="sort">The game's number for the order.</param>
    IReadOnlyList<OldMePerson>? People(string list, int sort, string search);
    /// <summary>Whether the list last asked for goes on, and to get the rest.</summary>
    bool HasMore(string list);
    void LoadMore(string list);

    IReadOnlyList<string>? Emojis { get; }
    IReadOnlyList<(string Country, string Code)>? DialCodes { get; }

    void SetUsername(string name, Action<string?> done);
    void SetDisplayName(string name, Action<string?> done);
    void SetBio(string bio, Action<string?> done);
    void SetEmoji(string emoji, Action<string?> done);
    void SetPronouns(int flags, Action<string?> done);
    void SetPride(int flags, Action<string?> done);
    void SetBadge(int badge, Action<string?> done);
    void SetPicture(OldMeThing photo, Action<string?> done);
    void SetBanner(OldMeThing photo, Action<string?> done);
    void SetVisibleTo(OldMeVisible who, Action<string?> done);
    void SetTellsFriends(bool on, Action<string?> done);
    void SetShowsActivity(bool on, Action<string?> done);
    void SetShinyNametag(bool on, Action<string?> done);
    void SetEmail(string email, Action<string?> done);
    /// <summary>Sends a code there; the game's own dialog then asks for it.</summary>
    void SetPhone(string dialCode, string number, Action<string?> done);
    void FindPartner(string code, Action<OldMePerson?, string?> done);
    void SupportPartner(OldMePerson partner, Action<string?> done);
    /// <summary>A code to verify one's age with on the website.</summary>
    void GetAgeCode(Action<string?, string?> done);
    void CopyAgeLink();
    void LeaveParty(Action<string?> done);
    void ImportFriends(Action<string?> done);
    void UnlinkDevice(Action<string?> done);
    void DeleteAccount(string username, Action<string?> done);

    /// <summary>Tells the problem if it doesn't open.</summary>
    void Open(OldMePage page, Action<string?> done);
    /// <summary>The page isn't on show any more.</summary>
    void Close();
}

internal sealed class OldMeMenu : OldMenu
{
    private const int Orange = 0xFF6420, Pink = 0xFF1491, Name = 0x00B6FF, NameLimit = 15, UsernameLimit = 50, BioLimit = 255;
    private const float BusySeconds = 20;

    private static readonly (int Id, string Name)[] Badges = { (0, "Cheers!"), (10, "Helpful"), (20, "Good Sport"), (30, "Great Host"), (40, "Creative"), (9000, "Developer") };
    private const int DeveloperBadge = 9000;
    private static readonly (int Flag, string Name)[] Pronouns = { (1, "She/Her"), (2, "He/Him"), (4, "They/Them"), (8, "Ze/Hir"), (16, "Ze/Zir"), (32, "Xe/Xem") };
    private static readonly (int Flag, string Name)[] Pride =
    {
        (1, "LGBTQIA+"), (2, "Transgender"), (4, "Bisexual"), (8, "Lesbian"), (16, "Pansexual"),
        (32, "Asexual"), (64, "Intersex"), (128, "Genderqueer"), (256, "Nonbinary"), (512, "Aromantic"),
    };
    private static readonly string[] SubscriberSorts = { "Default", "Followed (Oldest)", "Followed (Newest)", "Username (A - Z)", "Username (Z - A)" };
    private static readonly (int Id, string Name)[] SubscriptionSorts = { (2, "New Announcements"), (3, "Subscribers (Least)"), (4, "Subscribers (Most)"), (0, "Username (A - Z)"), (1, "Username (Z - A)") };
    private static readonly (string Id, string Name)[] RoomFilters = { ("all", "All"), ("showcase", "Showcase"), ("created", "Created"), ("co-owned", "Co-Owned") };
    private static readonly (string Id, string Name)[] PhotoSorts = { ("recent", "Most recent"), ("cheers", "Most cheers") };

    /// <summary>A part of the portfolio, and how one adds to it.</summary>
    private sealed record Kind(string Id, string Name, string Empty, string Add);
    private static readonly Kind[] Kinds =
    {
        new("rooms", "Rooms", "Looks like you haven't created any rooms yet.", "Create a room"),
        new("inventions", "Inventions", "Looks like you haven't created any inventions yet. Take out your Maker Pen and create your first one!", "Take out Maker Pen"),
        new("clothing", "Custom Clothing", "Looks like you haven't made any custom clothing yet.", "Make clothing"),
        new("photos", "Photos", "Looks like you haven't taken any photos yet. Why not take your first one today?", "Take a photo"),
        new("announcements", "Announcements", "Looks like you haven't created any announcements yet. Your subscribers get to see them.", "Manage"),
        new("clubs", "Clubs", "Looks like you haven't created any clubs yet.", "Go to Clubs"),
    };

    private readonly IOldMeData _data;
    /// <summary>What a field was last filled with; one that isn't in here is filled anew.</summary>
    private readonly Dictionary<string, string> _filled = new();
    private readonly Dictionary<string, string> _filter = new(), _searched = new();
    private readonly Dictionary<string, int> _sort = new();
    private string _busy = "";
    private float _busyUntil;
    private int _picked;
    private string _dialCode = "+1", _dialCountry = "US";
    private OldMePerson? _partner;
    private string? _ageCode;

    public OldMeMenu(IOldMeData data) => _data = data;

    protected override string Start(string arg)
    {
        _filled.Clear();
        _searched.Clear();
        (_busy, _partner, _ageCode) = ("", null, null);
        return arg switch
        {
            "bio" or "portfolio" or "customize" or "account" or "online" or "picture" or "email" or "phone" or "subscribers" or "subscriptions" => arg,
            _ when Kinds.Any(k => k.Id == arg) => "list:" + arg,
            _ => "profile",
        };
    }

    protected override void Closed() => _data.Close();

    protected override void Draw(Box all)
    {
        if (_data.Me is not { } me)
        {
            Title("Profile");
            Wait(all, "me", "Loading your profile…");
            return;
        }
        var (view, about) = View.IndexOf(':') is > 0 and var at ? (View[..at], View[(at + 1)..]) : (View, "");
        // Juniors have no bio, portfolio or phone, wherever a link to them came from.
        if (me.Junior && view is ("bio" or "portfolio" or "phone" or "countries" or "list" or "banner" or "try-banner" or "photo" or "subscribers" or "subscriptions"))
        {
            Go("profile");
            view = "profile";
        }
        switch (view)
        {
            case "bio": Bio(Tabbed(all, me), me); break;
            case "portfolio": Portfolio(Tabbed(all, me), me); break;
            case "list": List(all, me, Kinds.First(k => k.Id == about)); break;
            case "subscribers" or "subscriptions": PeopleList(all, view); break;
            case "sort": Sort(all, about); break;
            case "picture": PickPhoto(all, me, false); break;
            case "banner": PickPhoto(all, me, true); break;
            case "try-picture" or "try-banner" or "photo": Photo(all, about, view); break;
            case "customize": Customize(all, me); break;
            case "emoji": Emoji(all, me); break;
            case "pronouns": Flags(all, "Pronouns", "Choose your pronouns. They are displayed on your profile.", Pronouns, me.Pronouns, 3, _data.SetPronouns); break;
            case "pride": Flags(all, "Pride badge", "Show your pride on your profile. Pick what you want to show.", Pride, me.Pride, 5, _data.SetPride); break;
            case "partner": Partner(all, me); break;
            case "league": League(all, me); break;
            case "online": Online(all, me); break;
            case "account": Account(all, me); break;
            case "age": Age(all); break;
            case "delete": Delete(all, me); break;
            case "email": Email(all, me); break;
            case "phone": Phone(all, me); break;
            case "countries": DialCodes(all); break;
            default: Profile(Tabbed(all, me), me); break;
        }
    }

    // ── Helpers ──

    private Box Tabbed(Box all, OldMeAccount me)
    {
        Title("Profile");
        const float height = 80;
        var row = all.Top(height);
        void Tab(int i, string name, string view, Action press) => B.Key("tab " + view, row.Part(i, 4, 50), name, press, view == View ? OldPaint.Main : OldPaint.Go);
        Tab(0, "Profile", "profile", () => Go("profile"));
        if (!me.Junior)
        {
            Tab(1, "Bio", "bio", () => Go("bio"));
            Tab(2, "Portfolio", "portfolio", () => Go("portfolio"));
            Tab(3, "Wishlist", "wishlist", () => OldMenus.Open("store", "wishlist"));
        }
        return all.Below(height, 22);
    }

    /// <summary>Does something that takes a while, and says how it went.</summary>
    private void Act(string what, Action<Action<string?>> call, string worked, Action? then = null)
    {
        (_busy, _busyUntil) = (what, Now + BusySeconds);
        var from = View;
        call(problem =>
        {
            if (_busy == what) _busy = "";
            if (problem is null && View == from) then?.Invoke(); // they may have moved on
            Say(problem ?? worked);
        });
    }

    private bool Busy => _busy.Length > 0 && Now < _busyUntil;
    private bool Doing(string what) => Busy && _busy == what;

    /// <summary>A field that starts out with what is saved.</summary>
    private string Typed(string id, Box at, string hint, string saved, int limit = 0, bool lines = false)
    {
        var text = B.Field("field " + id, at, hint, saved, limit, lines);
        if (_filled.TryGetValue(id, out var filled) && filled == saved) return text;
        _filled[id] = saved;
        B.SetField("field " + id, saved);
        return saved;
    }

    private void EnterFresh(string view, params string[] emptied)
    {
        foreach (var id in emptied) _filled.Remove(id);
        Enter(view);
    }

    /// <summary>Opens a page of the game's own.</summary>
    private void Leave(OldMePage page) => _data.Open(page, problem => { if (problem is not null) Say(problem); });

    /// <summary>Loading, or what went wrong with it and a way to try again.</summary>
    private void Wait(Box at, string what, string loading)
    {
        if (_data.Trouble(what) is not { } trouble) { Middle(at, loading); return; }
        Offer(at, trouble, "Try again", () => _data.Retry(what), OldIcons.Refresh);
    }

    /// <summary>A line in the middle with one thing to do below it.</summary>
    private void Offer(Box at, string text, string name, Action press, object? icon = null)
    {
        var middle = at.Y + at.H / 2;
        B.Word("message", at.Inset(120, 0) with { Y = middle - 150, H = 130 }, text, 36, OldWatchUi.Align.Middle, wrap: true, shrink: 26);
        B.Key("offer", at.Inset((at.W - 440) / 2, 0) with { Y = middle + 10, H = 90 }, name, press, OldPaint.Main, icon: icon);
    }

    private static string Names((int Flag, string Name)[] all, int flags, string none)
    {
        var picked = all.Where(f => (flags & f.Flag) != 0).Select(f => f.Name).ToList();
        if (picked.Count == 0) return none;
        const int most = 6;
        return string.Join(", ", picked.Take(most)) + (picked.Count > most ? $" and {picked.Count - most} more" : "");
    }

    private static string Seen(OldMeVisible who) => who switch { OldMeVisible.Friends => "Friends", OldMeVisible.Favorites => "Favorites", OldMeVisible.NoOne => "No One", _ => "All" };

    // ── Profile, as it was ──

    private void Profile(Box all, OldMeAccount me)
    {
        const float ring = 144, badges = 66;
        var top = all.Top(ring);
        B.Icon("ring", top.Left(ring), Ring(me.Progress));
        B.Word("level", top.Left(ring).Inset(30, 30), $"{me.Level}", 50, OldWatchUi.Align.Middle, shrink: 28);
        NameRows(top.RightOf(ring, 40), me);

        var info = all.Below(ring, 20);
        var left = info.Left(472);
        var side = Math.Min(me.Junior ? 400 : 430, info.H - badges - 24);
        B.Tile("picture", left.Top(side).Left(side), me.Picture, "Add a picture", () => EnterFresh("picture"));
        if (me.Junior) B.Word("junior", left.RightOf(side, 12).Top(44), "Jr.", 32);
        BadgeRow(left.Foot(badges), me);

        var right = info.RightOf(472, 28);
        TokenBar(right.Top(80), me);
        var below = right.Below(80, 18);
        var row = below.Top(76);
        Stats(row.Part(0, 2, 22), me);
        B.Key("online", row.Part(1, 2, 22), "Online status", () => Enter("online"), OldPaint.Go, size: 28, detail: "Visible to: " + Seen(me.VisibleTo));
        Buttons(below.Below(76, 18), me);
    }

    /// <summary>The progress around the level. In steps, as each is an icon
    /// of its own.</summary>
    private static object Ring(float progress)
    {
        const int steps = 20;
        var step = (int)(Math.Clamp(progress, 0, 1) * steps);
        return OldIcons.Draw("me ring " + step, (x, y) =>
        {
            var around = (Math.Atan2(x - .5, .5 - y) / (2 * Math.PI) + 1) % 1; // from the top, clockwise
            var thin = OldIcons.Ring(x, y, .5, .5, .43, .025);
            return around * steps < step ? Math.Min(thin, OldIcons.Ring(x, y, .5, .5, .43, .11)) : thin;
        });
    }

    private void Stats(Box at, OldMeAccount me)
    {
        B.Panel("stats", at, Orange, 0.8f);
        B.Word("subscribers", at.Inset(16, 3).Row(0, 2, 0), $"Subscribers: {me.Subscribers:N0}", 30, shrink: 22);
        B.Word("friends", at.Inset(16, 3).Row(1, 2, 0), $"Friends: {me.Friends:N0}", 30, shrink: 22);
    }

    private void NameRows(Box at, OldMeAccount me)
    {
        var (first, second) = (at.Row(0, 2, 18), at.Row(1, 2, 18));
        const float end = 400;
        if (me.Junior || !me.CanChangeUsername) B.Word("username plain", first.LeftOf(end), "@" + me.Username, 36, shrink: 22);
        if (!me.Junior)
        {
            var typed = me.CanChangeUsername ? Typed("username", first.LeftOf(end), "Username", me.Username).Trim() : me.Username;
            if (typed == me.Username || typed.Length == 0) B.Word("username rule", first.End(end), me.CanChangeUsername ? "Your username. Friends can find you by it." : "Your username. You can't change it again yet.", 24, wrap: true, shrink: 20);
            else SaveOrUndo("username", first.End(end), () => SaveUsername(typed));
        }
        if (me.Junior) B.Key("junior name", second.LeftOf(end), me.DisplayName, () => Leave(OldMePage.JuniorName), Name, size: 40);
        else
        {
            var typed = Typed("name", second.LeftOf(end), "Display Name", me.DisplayName).Trim();
            if (typed != me.DisplayName && typed.Length > 0) { SaveOrUndo("name", second.End(end), () => SaveName(typed)); return; }
        }
        B.Key("customize", second.End(end).Part(0, 2), "Customize", () => Enter("customize"), OldPaint.Go, size: 30);
        B.Key("account", second.End(end).Part(1, 2), "Account", () => Enter("account"), OldPaint.Go, size: 30);
    }

    private void SaveOrUndo(string field, Box at, Action save)
    {
        B.Key(field + " save", at.Part(0, 2), Doing(field) ? "Saving…" : "Save", save, OldPaint.Main, usable: !Busy);
        B.Key(field + " undo", at.Part(1, 2), "Undo", () => _filled.Remove(field), usable: !Busy);
    }

    private void SaveUsername(string name)
    {
        if (name.StartsWith('@')) name = name[1..];
        if (name.Length > UsernameLimit) Say($"That's too long. A username has at most {UsernameLimit} characters.");
        else if (!Regex.IsMatch(name, "^[a-zA-Z0-9_.-]+$")) Say("A username can only have letters, numbers, dots, dashes and underscores.");
        else Confirm($"Change your username to @{name}?", "Change", () => Act("username", done => _data.SetUsername(name, done), "Username changed"));
    }

    private void SaveName(string name)
    {
        if (name.Length < 2) Say("Your display name must be at least two characters.");
        else if (name.Length > NameLimit) Say($"That's too long. A display name has at most {NameLimit} characters.");
        else Confirm($"Change your display name to {name}? You can change it up to 3 times a week.", "Change", () => Act("name", done => _data.SetDisplayName(name, done), "Name updated"));
    }

    private void BadgeRow(Box row, OldMeAccount me)
    {
        if (me.EarnedBadges.Count == 0)
        {
            B.Word("no badges", row, "When players cheer you, you get badges for your nametag.", 24, wrap: true, shrink: 20);
            return;
        }
        var shown = Badges.Where(b => b.Id != DeveloperBadge || me.EarnedBadges.Contains(b.Id)).ToList();
        for (var i = 0; i < shown.Count; i++)
        {
            var (id, name) = shown[i];
            var picked = me.Badge == id;
            B.Key("badge " + id, row.Left(row.H) with { X = row.X + i * (row.H + 15) }, "",
                () => Act("badge", done => _data.SetBadge(picked ? -1 : id, done), picked ? "Your nametag has no badge now" : $"Your nametag now shows {name}"),
                picked ? OldPaint.Main : OldPaint.Tool, icon: _data.BadgeIcon(id) ?? OldIcons.Star, usable: !Busy && me.EarnedBadges.Contains(id));
        }
    }

    private void TokenBar(Box bar, OldMeAccount me)
    {
        B.Panel("bar", bar, Orange, 0.8f);
        var inside = bar.Inset(16, 10);
        B.Icon("token", inside.Left(inside.H), OldIcons.Token);
        B.Word("tokens", inside.RightOf(inside.H, 12).LeftOf(312, 12), $"{me.Tokens:N0}", 36, shrink: 22);
        B.Key("plus", inside.End(312).Left(130), "RR+", () => Leave(OldMePage.Membership), size: 28, detail: me.Plus ? "Member" : "Join");
        B.Key("get tokens", inside.End(154), "Get Tokens", () => OldMenus.Open("store", "tokens"), size: 24);
    }

    private void Buttons(Box grid, OldMeAccount me)
    {
        var second = grid.Row(0, 4, 18).H >= 64; // no room for second lines while there is a notice
        var n = 0;
        void Add(string id, string name, Action press, int color = OldPaint.Tool, string detail = "", bool usable = true) =>
            B.Key(id, grid.Row(n / 2, 4, 18).Part(n++ % 2, 2, 22), name, press, color, size: 27.5f, detail: second ? detail : "", usable: usable);
        Add("block list", "Manage\nBlock List", () => Leave(OldMePage.BlockList));
        Add("outfits", "Saved Outfits", () => Leave(OldMePage.SavedOutfits));
        Add("logout", "Logout", () => Confirm("Are you sure you want to logout?", "Logout", () => Leave(OldMePage.Logout)), Pink);
        Add("email", "Email", () => EnterFresh("email", "email"), detail: me.Email.Length > 0 ? "Added" : "Not added yet");
        if (me.InParty) Add("leave party", "Leave Party", () => Confirm("Are you sure you want to leave your current party?", "Leave Party", () => Act("party", _data.LeaveParty, "You left the party")));
        Add("password", me.HasPassword == false ? "Create\nPassword" : "Change\nPassword", () => Leave(me.HasPassword == false ? OldMePage.CreatePassword : OldMePage.ChangePassword), usable: me.HasPassword is not null);
        Add("enter code", "Enter Code", () => OldMenus.Open("codes", ""));
        if (!me.Junior) Add("phone", "Phone", () => EnterFresh("phone", "phone"), detail: me.Phone.Length > 0 ? "Added" : "Not added yet");
        if (n < 8) Add("wardrobe", "Wardrobe", () => OldMenus.Open("wardrobe", ""), OldPaint.Go);
    }

    // ── Bio, as it was ──

    private void Bio(Box all, OldMeAccount me)
    {
        var inside = all.Inset(50, 0);
        var box = inside.Below(34, 10).Above(100, 28);
        box = box.Top(Math.Min(box.H, 340));
        var saved = Lines(me.Bio);
        var typed = Lines(Typed("bio", box, "Tell folks a little about yourself", saved, BioLimit, true));
        var changed = typed != saved;
        B.Word("bio hint", inside.Top(34).LeftOf(140), "My bio", 28);
        B.Word("bio left", inside.Top(34).End(120), $"{BioLimit - typed.Length}", 28, OldWatchUi.Align.Right);
        var save = (all with { Y = box.Bottom + 28 }).Top(100);
        B.Key("bio save", save.Inset((all.W - 200) / 2, 0), Doing("bio") ? "Saving…" : "Save", () => SaveBio(typed), changed ? OldPaint.Main : OldPaint.Tool, size: 40, usable: changed && !Busy);
    }

    /// <summary>One kind of line break, whatever the field or the server uses.</summary>
    private static string Lines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\v', '\n').Trim();

    private void SaveBio(string bio)
    {
        if (bio.Length is > 0 and < 2) Say("Your bio must be at least two characters.");
        else Act("bio", done => _data.SetBio(bio, done), "Successfully updated bio!");
    }

    // ── Portfolio ──

    private void Portfolio(Box all, OldMeAccount me)
    {
        var top = all.Top(188);
        B.Tile("banner", top.Left(334), me.Banner, "No banner image yet", () => Enter("banner"));
        var words = top.RightOf(334, 34);
        B.Word("who", words.Top(48).LeftOf(300), me.DisplayName, 40, shrink: 26);
        B.Word("who level", words.Below(48, 0).Top(34).LeftOf(300), $"Lv. {me.Level}   @{me.Username}", 26, shrink: 20);
        B.Key("set banner", words.End(280).Top(66), me.Banner is null ? "Set Banner Image" : "Change Banner", () => Enter("banner"), OldPaint.Go, size: 28);
        B.Word("who bio", words.Below(82, 8), me.Bio.Length > 0 ? me.Bio : "You haven't written a bio yet. You can do that on the Bio tab.", 27, OldWatchUi.Align.TopLeft, wrap: true, shrink: 20);

        var shown = Kinds.Where(k => me.Creations || k.Id is not ("inventions" or "clothing")).ToList();
        var grid = all.Below(188, 28);
        var (columns, n) = ((shown.Count + 3) / 2, 0);
        void Part(string id, string name, string? picture, int? count, string empty, Action press)
        {
            var at = grid.Cell(n++, columns, 2, 26);
            B.Tile("part " + id, at.Above(74, 14), picture, count switch { null => _data.Trouble(id) is null ? "Loading…" : "Couldn't be loaded", 0 => empty, _ => name }, press);
            B.Word("part " + id + " name", at.Foot(74).Top(40), name, 28, OldWatchUi.Align.Middle, shrink: 20);
            B.Word("part " + id + " count", at.Foot(32), count > 0 ? $"{count:N0}" : "", 23, OldWatchUi.Align.Middle, shrink: 20);
        }
        foreach (var kind in shown) Part(kind.Id, kind.Name, _data.Things(kind.Id, kind.Id == "photos" ? "recent" : "all", "")?.FirstOrDefault()?.Picture, _data.Count(kind.Id), "None yet", () => OpenList(kind.Id));
        foreach (var (list, name) in new[] { ("subscribers", "Subscribers"), ("subscriptions", "Subscriptions") })
            Part(list, name, _data.People(list, Sorts(list)[0].Id, "")?.FirstOrDefault()?.Picture, _data.Count(list), "No one yet", () => EnterFresh(list, "people search"));
    }

    private void OpenList(string kind)
    {
        _searched.Remove(kind);
        EnterFresh("list:" + kind, "list search");
    }

    private void Add(Kind kind, OldMeAccount me)
    {
        switch (kind.Id)
        {
            case "rooms": OldMenus.Open("create", ""); break;
            case "inventions": Leave(OldMePage.MakerPen); break;
            case "clothing": Leave(OldMePage.Customizer); break;
            case "photos": Leave(OldMePage.Camera); break;
            case "announcements": OldMenus.Open("announcements", me.CreatorClub > 0 ? $"create:club:{me.CreatorClub}" : "create"); break;
            default: OldMenus.Open("clubs", ""); break;
        }
    }

    private void OpenThing(string kind, OldMeThing thing)
    {
        switch (kind)
        {
            case "rooms": OldMenus.Open("room", thing.Id); break;
            case "inventions": OldMenus.Open("creations", "invention:" + thing.Id); break;
            case "clothing": OldMenus.Open("creations", "clothing:" + thing.Id); break;
            case "photos": Enter("photo:" + thing.Id); break;
            default: OldMenus.Open("clubs", thing.Id); break;
        }
    }

    private void List(Box all, OldMeAccount me, Kind kind)
    {
        Title("My " + kind.Name.ToLowerInvariant());
        var tools = all.Top(ToolHeight);
        var search = "";
        if (kind.Id != "photos")
        {
            search = Typed("list search", tools.Left(480), kind.Id == "clothing" ? "Search clothing" : $"Search {kind.Name.ToLowerInvariant()}", "").Trim();
            Searched(kind.Id, search, kind.Id);
        }
        else Picks(tools.Left(530), kind.Id, PhotoSorts);
        var rest = all.Below(ToolHeight, 24);
        if (kind.Id == "rooms")
        {
            Picks(rest.Top(ToolHeight), kind.Id, RoomFilters);
            rest = rest.Below(ToolHeight, 24);
        }

        var filter = _filter.GetValueOrDefault(kind.Id, kind.Id == "photos" ? "recent" : "all");
        if (_data.Things(kind.Id, filter, search) is not { } things) { Wait(rest, kind.Id, $"Loading your {kind.Name.ToLowerInvariant()}…"); return; }
        if (things.Count == 0)
        {
            if (search.Length > 0) Middle(rest, "Nada! Looks like nothing matches what you're looking for. Try some other keywords.");
            else if (kind.Id == "rooms" && filter == "showcase") Middle(rest, "You don't have any rooms in your showcase yet.");
            else if (kind.Id == "rooms" && filter == "co-owned") Middle(rest, "You aren't a co-owner of anyone's room.");
            else Offer(rest, kind.Empty, kind.Add, () => Add(kind, me));
            return;
        }
        B.Key("add", tools.LeftOf(300).End(320), kind.Add, () => Add(kind, me), OldPaint.Main, size: 30);

        if (kind.Id == "announcements") { Announcements(rest, tools, things); return; }
        const int columns = 4, rows = 2;
        var page = Pages(kind.Id, tools, things.Count, columns * rows, _data.HasMore(kind.Id), () => _data.LoadMore(kind.Id));
        for (var i = 0; i < columns * rows && page * columns * rows + i < things.Count; i++)
        {
            var thing = things[page * columns * rows + i];
            RoomCard("thing " + i, rest.Cell(i, columns, rows), thing.Picture, thing.Name, thing.Detail, () => OpenThing(kind.Id, thing));
        }
    }

    private void Announcements(Box at, Box tools, IReadOnlyList<OldMeThing> things)
    {
        const int rows = 6;
        var page = Pages("announcements", tools, things.Count, rows, _data.HasMore("announcements"), () => _data.LoadMore("announcements"));
        for (var i = 0; i < rows && page * rows + i < things.Count; i++)
        {
            var thing = things[page * rows + i];
            PersonRow("thing " + i, at.Row(i, rows, 22), thing.Picture, thing.Name, thing.Detail, () => OldMenus.Open("clubs", thing.Id));
        }
    }

    /// <summary>Back to the first page when other words are looked for.</summary>
    private void Searched(string list, string words, string pages)
    {
        if (_searched.GetValueOrDefault(list, "") == words) return;
        _searched[list] = words;
        FirstPage(pages);
    }

    /// <summary>Which part of a list to see, or its order.</summary>
    private void Picks(Box row, string list, (string Id, string Name)[] picks)
    {
        var now = _filter.GetValueOrDefault(list, picks[0].Id);
        for (var i = 0; i < picks.Length; i++)
        {
            var id = picks[i].Id;
            B.Key("pick " + id, row.Part(i, picks.Length), picks[i].Name, () => { _filter[list] = id; FirstPage(list); }, id == now ? OldPaint.Main : OldPaint.Go, size: 28);
        }
    }

    private void PeopleList(Box all, string list)
    {
        Title(list == "subscribers" ? "Subscribers" : "Subscriptions");
        var tools = all.Top(ToolHeight);
        var news = list == "subscriptions";
        var search = Typed("people search", tools.Left(news ? 262 : 480), "Search", "").Trim();
        if (news) B.Key("announcements", tools.RightOf(262, Gap).Left(234), "Announcements", () => OldMenus.Open("announcements", ""), OldPaint.Go, size: 28);
        Searched(list, search, list);
        var order = SortOf(list);
        B.Key("sort", tools.LeftOf(300).End(320), "Sort by", () => Enter("sort:" + list), OldPaint.Go, size: 28, detail: Sorts(list).First(s => s.Id == order).Name);
        var rest = all.Below(ToolHeight, 24);
        if (_data.People(list, order, search) is not { } people) { Wait(rest, list, "Loading…"); return; }
        if (people.Count == 0)
        {
            if (search.Length > 0) Middle(rest, $"No one here is called \"{Short(search)}\". Try a shorter name.");
            else if (list == "subscribers") Middle(rest, "You don't have any subscribers yet. Players who subscribe to you hear about your new rooms and announcements.");
            else Offer(rest, "You aren't subscribed to anyone yet. Subscribe to a player on their profile to hear about what they make.", "Find people", () => OldMenus.Open("people", ""), OldIcons.People);
            return;
        }
        const int columns = 2, rows = 6;
        var page = Pages(list, tools, people.Count, columns * rows, _data.HasMore(list), () => _data.LoadMore(list));
        for (var i = 0; i < columns * rows && page * columns * rows + i < people.Count; i++)
        {
            var person = people[page * columns * rows + i];
            PersonRow("person " + i, rest.Cell(i, columns, rows, 24), person.Picture, person.Name, person.Detail, () => OldMenus.Open("profile", person.Id));
        }
    }

    private static string Short(string text) => text.Length <= 30 ? text : text[..29] + "…";
    private static (int Id, string Name)[] Sorts(string list) => list == "subscribers" ? SubscriberSorts.Select((name, i) => (i, name)).ToArray() : SubscriptionSorts;
    /// <summary>The one last picked, or the first.</summary>
    private int SortOf(string list) => _sort.GetValueOrDefault(list, Sorts(list)[0].Id);

    private void Sort(Box all, string list)
    {
        Title("Sort by");
        var sorts = Sorts(list);
        var now = SortOf(list);
        for (var i = 0; i < sorts.Length; i++)
        {
            var id = sorts[i].Id;
            B.Key("sort " + id, all.Inset(300, 60).Row(i, sorts.Length), sorts[i].Name, () => { _sort[list] = id; Back(); FirstPage(list); }, id == now ? OldPaint.Main : OldPaint.Go);
        }
    }

    // ── Pictures ──

    private void PickPhoto(Box all, OldMeAccount me, bool banner)
    {
        Title(banner ? "Banner image" : "Profile picture");
        var side = all.Left(300);
        var now = banner ? me.Banner : me.Picture;
        var height = banner ? 169f : 300f;
        B.Word("now", side.Top(36), "Now", 28, color: OldPaint.Heading);
        if (now is null) B.Word("now none", side.Below(36, 8).Top(height), banner ? "No banner image yet" : "No picture yet", 28, OldWatchUi.Align.Middle, wrap: true);
        else B.Picture("now picture", side.Below(36, 8).Top(height), now);
        B.Key("take", side.Foot(90), "Take a photo", () => Leave(OldMePage.Camera), OldPaint.Main, icon: OldIcons.Camera, size: 30);
        B.Word("take hint", side.Below(44 + height, 20).Top(150), banner ? "Pick one of your photos, or take a new one with the Share Camera." : "Pick one of your photos, or have your picture taken with the Share Camera.", 26, OldWatchUi.Align.TopLeft, wrap: true, shrink: 22);

        var right = all.RightOf(300, 44);
        var tools = right.Top(ToolHeight);
        Picks(tools.Left(500), "photos", PhotoSorts);
        var rest = right.Below(ToolHeight, 24);
        if (_data.Things("photos", _filter.GetValueOrDefault("photos", "recent"), "") is not { } photos) { Wait(rest, "photos", "Loading your photos…"); return; }
        if (photos.Count == 0) { Middle(rest, "You haven't taken any photos yet. Take one, save it, and it shows up here."); return; }
        const int columns = 3, rows = 3;
        var page = Pages("photos", tools, photos.Count, columns * rows, _data.HasMore("photos"), () => _data.LoadMore("photos"));
        for (var i = 0; i < columns * rows && page * columns * rows + i < photos.Count; i++)
        {
            var photo = photos[page * columns * rows + i];
            B.Tile("photo " + i, rest.Cell(i, columns, rows), photo.Picture, "Photo", () => Enter((banner ? "try-banner:" : "try-picture:") + photo.Id));
        }
    }

    /// <summary>One photo big: to look at, or before it's used.</summary>
    private void Photo(Box all, string id, string view)
    {
        Title(view switch { "try-banner" => "Banner image", "try-picture" => "Profile picture", _ => "Photo" });
        var at = all.Above(96, 34);
        if (_data.Things("photos", _filter.GetValueOrDefault("photos", "recent"), "") is not { } photos) { Wait(at, "photos", "Loading your photos…"); return; }
        if (photos.FirstOrDefault(p => p.Id == id) is not { } photo) { Middle(at, "This photo isn't there any more."); return; }
        var width = Math.Min(all.W, at.H * 16 / 9);
        B.Picture("try", at.Inset((all.W - width) / 2, 0), photo.Picture);
        var row = all.Foot(96).Inset(260, 0);
        if (view == "photo")
        {
            B.Key("as picture", row.Part(0, 2), Doing("picture") ? "Saving…" : "Use as profile picture", () => UsePhoto(photo, false, null), size: 30, usable: !Busy);
            B.Key("as banner", row.Part(1, 2), Doing("banner") ? "Saving…" : "Use as banner image", () => UsePhoto(photo, true, null), size: 30, usable: !Busy);
            return;
        }
        var banner = view == "try-banner";
        B.Key("no", row.Part(0, 2), "Pick another", Back, OldPaint.Go);
        B.Key("use", row.Part(1, 2), Doing(banner ? "banner" : "picture") ? "Saving…" : "Use this photo", () => UsePhoto(photo, banner, Back), OldPaint.Main, usable: !Busy);
    }

    private void UsePhoto(OldMeThing photo, bool banner, Action? then)
    {
        if (banner) Act("banner", done => _data.SetBanner(photo, done), "Portfolio updated!", then);
        else Act("picture", done => _data.SetPicture(photo, done), "Profile updated!", then);
    }

    // ── Customize ──

    /// <summary>One thing to set: what it's called, how it is now, and a button.</summary>
    private void Line(string id, Box row, string name, string detail, string button, Action press, int color = OldPaint.Go, bool usable = true)
    {
        B.Panel(id + " plate", row);
        var inside = row.Inset(24, 10);
        var words = inside.LeftOf(260, 24);
        B.Word(id + " name", words.Top(words.H * 0.52f), name, 32, shrink: 24);
        B.Word(id + " detail", words.Foot(words.H * 0.46f), detail, 25, shrink: 20);
        var height = Math.Min(inside.H, 70);
        B.Key(id, inside.End(250) with { Y = inside.Y + (inside.H - height) / 2, H = height }, button, press, color, size: 30, usable: usable);
    }

    private void Customize(Box all, OldMeAccount me)
    {
        Title("Customize");
        var lines = new List<Action<Box>>
        {
            at => Line("emoji", at, "Emoji", !me.Plus ? "RR+ members can put an emoji at the end of their nametags" : me.Emoji.Length > 0 ? $"At the end of your nametag: {me.Emoji}" : "Put one at the end of your nametag",
                me.Plus ? "Change" : "Join RR+", me.Plus ? () => Enter("emoji") : () => Leave(OldMePage.Membership)),
            at => Line("shiny", at, "Shiny nametag", !me.Plus ? "RR+ members can get shiny nametags" : me.ShinyNametag ? "Everyone sees that you have Rec Room Plus" : "Your nametag looks like everyone else's",
                !me.Plus ? "Join RR+" : me.ShinyNametag ? "Turn off" : "Turn on",
                me.Plus ? () => Act("shiny", done => _data.SetShinyNametag(!me.ShinyNametag, done), me.ShinyNametag ? "Shiny nametag is off" : "Shiny nametag is on") : () => Leave(OldMePage.Membership), me.Plus ? OldPaint.Tool : OldPaint.Go, !Busy),
            at => Line("pronouns", at, "Pronouns", Names(Pronouns, me.Pronouns, "Displayed on your profile"), "Change", () => PickFlags("pronouns", me.Pronouns)),
            at => Line("pride", at, "Pride badge", Names(Pride, me.Pride, "Show your pride on your profile"), "Change", () => PickFlags("pride", me.Pride)),
            at => Line("partner", at, "Video Partner", me.Supports is { } s ? $"You support {s.Name}" : me.Partner ? "You are a Video Partner" : "Support a creator with their code", me.Supports is null ? "Support" : "Change", () => { _partner = null; EnterFresh("partner", "partner code"); }),
        };
        if (me.League is { } league) lines.Add(at => Line("league", at, "League", league.Name, "About", () => Enter("league")));
        for (var i = 0; i < lines.Count; i++) lines[i](all.Row(i, 6, 18));
    }

    private void PickFlags(string view, int now)
    {
        _picked = now;
        Enter(view);
    }

    private void Flags(Box all, string title, string text, (int Flag, string Name)[] flags, int now, int rows, Action<int, Action<string?>> set)
    {
        Title(title);
        B.Word("flags text", all.Top(80), text, 32, OldWatchUi.Align.Middle, wrap: true, shrink: 24);
        var grid = all.Below(80, 16).Above(96, 34).Inset(120, 0);
        grid = grid.Top(Math.Min(grid.H, rows * 130));
        for (var i = 0; i < flags.Length; i++)
        {
            var (flag, name) = flags[i];
            var on = (_picked & flag) != 0;
            B.Key("flag " + flag, grid.Cell(i, 2, rows), name, () => _picked ^= flag, on ? OldPaint.Main : OldPaint.Go, icon: on ? OldIcons.Check : null);
        }
        var foot = all.Foot(96).Inset(120, 0);
        B.Key("none", foot.Part(0, 2), "Show none", () => _picked = 0, usable: _picked != 0);
        B.Key("flags save", foot.Part(1, 2), Doing("flags") ? "Saving…" : "Save", () => { var picked = _picked; Act("flags", done => set(picked, done), "Saved. It's on your profile now.", Back); }, OldPaint.Main, usable: _picked != now && !Busy);
    }

    private void Emoji(Box all, OldMeAccount me)
    {
        Title("Emoji");
        var tools = all.Top(ToolHeight);
        B.Word("emoji now", tools.Left(420), me.Emoji.Length > 0 ? $"Now: {me.DisplayName} {me.Emoji}" : "Pick one for your nametag", 30, shrink: 22);
        void Set(string emoji) => Act("emoji", done => _data.SetEmoji(emoji, done), emoji.Length > 0 ? "It's on your nametag now" : "No emoji on your nametag now", Back);
        if (me.Emoji.Length > 0) B.Key("no emoji", tools.LeftOf(300).End(320), "No emoji", () => Set(""), usable: !Busy);
        var rest = all.Below(ToolHeight, 28);
        if (_data.Emojis is not { } emojis) { Wait(rest, "emojis", "Loading…"); return; }
        if (emojis.Count == 0) { Middle(rest, "There are no emojis to pick from right now."); return; }
        const int columns = 10, rows = 6;
        var page = Pages("emoji", tools, emojis.Count, columns * rows);
        for (var i = 0; i < columns * rows && page * columns * rows + i < emojis.Count; i++)
        {
            var emoji = emojis[page * columns * rows + i];
            B.Key("emoji " + i, rest.Cell(i, columns, rows, 24), emoji, () => Set(emoji), emoji == me.Emoji ? OldPaint.Main : OldPaint.Go, size: 48, usable: !Busy);
        }
    }

    private void Partner(Box all, OldMeAccount me)
    {
        Title("Support Video Partner");
        var at = all.Inset(120, 20);
        if (me.Supports is { } now) PersonRow("supported", at.Top(100), now.Picture, now.Name, "You support them now", () => OldMenus.Open("profile", now.Id));
        else B.Word("supported none", at.Top(100), "You don't support a Video Partner yet. Type the code of one you like.", 28, wrap: true, shrink: 24);
        var row = at.Below(100, 40).Top(80);
        var code = Typed("partner code", row.LeftOf(240), "Video Partner code", "").Trim();
        B.Key("find", row.End(240), Doing("find") ? "Looking…" : "Find", () => FindPartner(code), _partner is null ? OldPaint.Main : OldPaint.Tool, icon: OldIcons.Search, usable: code.Length > 0 && !Busy);
        if (_partner is { } found)
        {
            var result = at.Below(220, 40).Top(110);
            PersonRow("found", result, found.Picture, found.Name, found.Detail, () => OldMenus.Open("profile", found.Id), end: 270);
            B.Key("support", result.End(240).Inset(0, 14), Doing("support") ? "Saving…" : "Support", () => Act("support", done => _data.SupportPartner(found, done), $"You support {found.Name} now", Back), OldPaint.Main, usable: !Busy);
        }
        B.Key("partner info", at.Foot(80).Inset(320, 0), "More Info", () => Leave(OldMePage.PartnerInfo), OldPaint.Go);
    }

    private void FindPartner(string code)
    {
        (_busy, _busyUntil, _partner) = ("find", Now + BusySeconds, null);
        _data.FindPartner(code, (found, problem) =>
        {
            if (_busy == "find") _busy = "";
            _partner = found;
            if (found is null) Say(problem ?? "Invalid Video Partner code");
        });
    }

    private void League(Box all, OldMeAccount me)
    {
        Title("League");
        if (me.League is not { } league) { Middle(all, "You aren't in a league."); return; }
        var at = all.Inset(120, 130);
        B.Word("league name", at.Top(70), league.Name, 52, OldWatchUi.Align.Middle, shrink: 32);
        B.Word("league about", at.Below(150, 20).Top(260), league.About, 34, OldWatchUi.Align.Top, wrap: true, shrink: 26);
        B.Word("league traits", at.Below(70, 10).Top(50), league.Traits, 32, OldWatchUi.Align.Middle, shrink: 24, color: OldPaint.Heading);
    }

    // ── Online status ──

    private void Online(Box all, OldMeAccount me)
    {
        Title("Online status");
        B.Word("online text", all.Top(44), "Who can see that you're online?", 34);
        var row = all.Below(44, 14).Top(96);
        for (var i = 0; i < 4; i++)
        {
            var who = (OldMeVisible)i;
            B.Key("visible " + i, row.Part(i, 4), Seen(who), () => Act("visible", done => _data.SetVisibleTo(who, done), who == OldMeVisible.NoOne ? "You appear offline to everyone" : "You appear online to: " + Seen(who)),
                who == me.VisibleTo ? OldPaint.Main : OldPaint.Go, usable: !Busy || who == me.VisibleTo);
        }
        var rest = all.Below(154, 40);
        rest = rest.Top(Math.Min(rest.H, 420));
        B.Panel("online plate", rest);
        var rows = rest.Inset(28, 22);
        Toggle("tells friends", rows.Row(0, 3), "Notify friends when you come online", me.TellsFriends, on => Act("tells", done => _data.SetTellsFriends(on, done), on ? "Your friends will be notified" : "Your friends won't be notified"), "Only friends who can see your online status will be notified", !Busy);
        Toggle("shows activity", rows.Row(1, 3), "Display recent activity to friends", me.ShowsActivity, on => Act("activity", done => _data.SetShowsActivity(on, done), on ? "Friends can see your recent activity" : "Your recent activity is hidden"), "The rooms you've been to lately, on your profile", !Busy);
        var last = rows.Row(2, 3);
        B.Word("import name", last.LeftOf(260).Top(last.H * 0.56f), "Import friends", 32);
        B.Word("import detail", last.LeftOf(260).Foot(last.H * 0.44f), "Share a link that adds you as a friend", 24, shrink: 20);
        B.Key("import", last.End(250).Inset(0, (last.H - 70) / 2), "Share link", () => Act("import", _data.ImportFriends, "Your link is ready to share"), usable: !Busy);
    }

    // ── Account ──

    private void Account(Box all, OldMeAccount me)
    {
        Title("Account");
        var lines = new List<Action<Box>>();
        if (me.Linked is { } linked) lines.Add(at => Line("linked", at, linked.Platform, linked.Name, "Open", () => Leave(OldMePage.LinkedAccount)));
        if (me.Junior) lines.Add(at => Line("age", at, "Verify age", "Is your account a junior account by mistake?", "Verify", () => { _ageCode = null; Enter("age"); }));
        // The server only forgets an account that can be opened with a password.
        lines.Add(me.HasPassword == false
            ? at => Line("unlink", at, "Unlink account", "Create a password first, or you could never log in to it again", "Create", () => Leave(OldMePage.CreatePassword), usable: !Busy)
            : at => Line("unlink", at, "Unlink account", "Every device forgets your account", "Unlink",
                () => Confirm("Are you sure you want to unlink this account? You will be logged out after this session. To log in again you need your username and password.", "Unlink", () => Act("unlink", _data.UnlinkDevice, "Your account is forgotten when you leave the game"), danger: true), OldPaint.Danger, !Busy));
        if (me.CanDelete) lines.Add(at => Line("delete", at, "Delete account", "You have 30 days to change your mind", "Delete", () => EnterFresh("delete", "delete name"), OldPaint.Danger));
        if (me.CanQuit) lines.Add(at => Line("quit", at, "Quit Rec Room", "Close the game", "Quit", () => Confirm("Are you sure you would like to quit Rec Room?", "Quit", () => Leave(OldMePage.Quit)), OldPaint.Tool));
        for (var i = 0; i < lines.Count; i++) lines[i](all.Row(i, 6, 18));
    }

    private void Age(Box all)
    {
        Title("Verify age");
        var at = all.Inset(120, 30);
        B.Word("age text", at.Top(260), "If you believe your account is mistakenly marked as a junior account, you can verify your age. That gives your account full access to all of Rec Room's features.\nGet a code here, then use it on the website.", 32, OldWatchUi.Align.TopLeft, wrap: true, shrink: 26);
        var below = at.Below(260, 30);
        if (_ageCode is not { } code)
        {
            B.Key("get code", below.Top(96).Inset(300, 0), Doing("age") ? "Getting it…" : "Get Code", GetAgeCode, OldPaint.Main, usable: !Busy);
            return;
        }
        B.Word("age code", below.Top(110), code, 64, OldWatchUi.Align.Middle, shrink: 30);
        var row = below.Below(110, 30).Top(90);
        B.Key("copy link", row.Part(0, 2), "Copy Link", () => { _data.CopyAgeLink(); Say("Link copied"); });
        B.Key("open link", row.Part(1, 2), "Go To Link", () => Leave(OldMePage.AgeWebsite), OldPaint.Go);
    }

    private void GetAgeCode()
    {
        (_busy, _busyUntil) = ("age", Now + BusySeconds);
        _data.GetAgeCode((code, problem) =>
        {
            if (_busy == "age") _busy = "";
            _ageCode = code;
            if (code is null) Say(problem ?? "Couldn't get a code. Try again in a minute.");
        });
    }

    private void Delete(Box all, OldMeAccount me)
    {
        Title("Delete account");
        var at = all.Inset(120, 40);
        B.Word("delete text", at.Top(230), $"This will flag @{me.Username} for deletion and log you out. If you log back in within the next 30 days, this is cancelled.\nAfter that, your account and everything in it is gone.", 34, OldWatchUi.Align.TopLeft, wrap: true, shrink: 26);
        B.Word("delete how", at.Below(230, 20).Top(40), "Type your username to go on:", 30, color: OldPaint.Heading);
        var typed = Typed("delete name", at.Below(290, 14).Top(76), me.Username, "").Trim();
        var same = string.Equals(typed.TrimStart('@'), me.Username, StringComparison.OrdinalIgnoreCase);
        var row = at.Below(380, 40).Top(96);
        B.Key("keep", row.Part(0, 2), "Keep my account", Back, OldPaint.Go);
        B.Key("delete now", row.Part(1, 2), Doing("delete") ? "Deleting…" : "Delete account", () => Act("delete", done => _data.DeleteAccount(me.Username, done), "Your account will be deleted in 30 days"), OldPaint.Danger, usable: same && !Busy);
    }

    // ── Email and phone ──

    private void Email(Box all, OldMeAccount me)
    {
        Title("Email");
        var at = all.Inset(120, 40);
        B.Word("email text", at.Top(130), "Get monthly stats about your rooms and gain the ability to play from any device!", 34, OldWatchUi.Align.TopLeft, wrap: true, shrink: 26);
        B.Word("email now", at.Below(130, 10).Top(44), me.Email.Length > 0 ? $"Now: {me.Email}" : "You haven't added an email yet.", 30, shrink: 20, color: OldPaint.Heading);
        var typed = Typed("email", at.Below(184, 20).Top(80), "Your email", "").Trim();
        Submit("email", at.Below(284, 40).Top(96), typed.Length > 0, () =>
        {
            if (!Regex.IsMatch(typed, @"^[^@\s]+@[^@\s]+\.[^@\s]+$")) Say("That doesn't look like an email address. Check it for typos.");
            else Act("email", done => _data.SetEmail(typed, done), "Successfully added email!", () => _filled.Remove("email"));
        });
    }

    private void Phone(Box all, OldMeAccount me)
    {
        Title("Phone");
        var at = all.Inset(120, 40);
        B.Word("phone text", at.Top(130), "Your phone number is used for account recovery. We send a code to it, to see that it's yours.", 34, OldWatchUi.Align.TopLeft, wrap: true, shrink: 26);
        B.Word("phone now", at.Below(130, 10).Top(44), me.Phone.Length > 0 ? $"Now: {me.Phone}" : "You haven't added a phone number yet.", 30, shrink: 20, color: OldPaint.Heading);
        var row = at.Below(184, 20).Top(80);
        B.Key("dial code", row.Left(220), $"{_dialCode}", () => EnterFresh("countries", "country search"), OldPaint.Go, size: 28, detail: _dialCountry);
        var typed = Typed("phone", row.RightOf(220), "Phone number", "").Trim();
        Submit("phone", at.Below(284, 40).Top(96), typed.Length > 0, () =>
        {
            var digits = new string(typed.Where(char.IsDigit).ToArray());
            if (digits.Length is < 5 or > 15) Say("That doesn't look like a phone number. Type it without the country code.");
            else Act("phone", done => _data.SetPhone(_dialCode, digits, done), "Successfully added phone!", () => _filled.Remove("phone"));
        });
    }

    private void Submit(string what, Box row, bool ready, Action press)
    {
        B.Key("privacy", row.Part(0, 2), "Privacy Policy", () => Leave(OldMePage.PrivacyPolicy), OldPaint.Go);
        B.Key(what + " submit", row.Part(1, 2), Doing(what) ? "Sending…" : "Submit", press, OldPaint.Main, usable: ready && !Busy);
    }

    private void DialCodes(Box all)
    {
        Title("Select country code");
        var tools = all.Top(ToolHeight);
        var search = Typed("country search", tools.Left(480), "Search countries", "").Trim();
        Searched("countries", search, "countries");
        var rest = all.Below(ToolHeight, 28);
        if (_data.DialCodes is not { } codes) { Wait(rest, "countries", "Loading…"); return; }
        var found = codes.Where(c => c.Country.Contains(search, StringComparison.OrdinalIgnoreCase) || c.Code.Contains(search)).ToList();
        if (found.Count == 0) { Middle(rest, $"No country called \"{Short(search)}\". Try a shorter name."); return; }
        const int columns = 3, rows = 7;
        var page = Pages("countries", tools, found.Count, columns * rows);
        for (var i = 0; i < columns * rows && page * columns * rows + i < found.Count; i++)
        {
            var (country, code) = found[page * columns * rows + i];
            B.Key("country " + i, rest.Cell(i, columns, rows, 26), $"{country} {code}", () => { (_dialCountry, _dialCode) = (country, code); Back(); }, code == _dialCode && country == _dialCountry ? OldPaint.Main : OldPaint.Go, size: 28);
        }
    }
}
