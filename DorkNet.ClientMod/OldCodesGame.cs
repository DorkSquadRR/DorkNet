// Codes in the game. Its LinkManager has a handler for each kind, with the
// words about it, how to make one and what using one does; when a code needs a
// question or an answer, the handler shows the old watch's own dialog.
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DorkNet.ClientMod;

internal sealed class OldCodesGame : IOldCodesData
{
    private const string Service = "CKBKHENHCAN", Links = "RecRoom.Sharing.LinkManager", Codes = "RecRoom.Sharing.ActionCode", Made_ = Codes + "+JHFINLIBHEG";
    private const string Trouble = "Your code couldn't be made. Try again in a moment.";
    private const string GameSite = "rec.net"; // closed, and what the game falls back to
    private const float Patience = 20;
    private const int Friends = 3; // how two players know each other: not, asked, was asked, friends

    private readonly OldWatchUi _ui;
    private readonly Dictionary<OldCodesKind, string> _about = new();
    /// <summary>What was made on this and other pages of this menu.</summary>
    private static readonly Dictionary<string, OldCodesOwn> Own = new();
    /// <summary>What the game calls back stays here until it did.</summary>
    private readonly List<object> _waits = new();

    private OldCodesGame(OldWatchUi ui) => _ui = ui;

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register()
    {
        OldMenusInGame.Add("codes", ui => new OldCodesMenu(new OldCodesGame(ui)));
        OldMenusInGame.Lead("ShowScreenAndGoToActionCode", "codes", a => $"made:{Convert.ToInt32(a[0])}");
    }

    private static object Manager => OldGame.Static(Links, "get_Instance") ?? throw new InvalidOperationException("the game has no codes yet");
    private static object Handler(OldCodesKind kind) => OldGame.Static(Links, "GetHandler", (int)kind) ?? throw new InvalidOperationException($"the game has no {kind} codes");

    // ── Making ──

    public string About(OldCodesKind kind)
    {
        if (_about.TryGetValue(kind, out var known)) return known;
        var text = OldGame.Or($"codes: words about {kind}", "", () =>
        {
            var config = OldGame.Get(Handler(kind), "Config");
            return config is null ? "" : Plain(OldGame.Get(config, "DescriptionRTF")) is { Length: > 0 } words ? words : Plain(OldGame.Get(config, "ShareDescription"));
        });
        return _about[kind] = text.Length > 0 ? text : kind switch
        {
            OldCodesKind.Friend => "A Friend Code adds whoever uses it to your friends.",
            OldCodesKind.Meetup => "A Meetup Code brings whoever uses it right to where you are.",
            OldCodesKind.Referral => "A Referral Code is for friends who are new to Rec Room. You both earn rewards when they join!",
            _ => $"A {kind} Code takes whoever uses it straight to your {kind.ToString().ToLowerInvariant()}.",
        };
    }

    /// <summary>The game's own words, which say "A Event Code".</summary>
    private static string Plain(object? text) => Regex.Replace(text as string ?? "", "<[^>]*>", "").Replace("A Event", "An Event").Trim();

    public string? WhyNot(OldCodesKind kind) => kind == OldCodesKind.Influencer ? "Sorry, this is an invite only program." : null;

    public void Create(OldCodesKind kind, Action<OldCodesOwn?, string?> done)
    {
        if (OldGame.Or($"codes: making one for {kind}", false, () => { Make(kind, done); return true; })) return;
        done(null, Trouble);
    }

    private void Make(OldCodesKind kind, Action<OldCodesOwn?, string?> done)
    {
        if (kind == OldCodesKind.Meetup)
        {
            // It may have to move everyone to a private room first, and asks for that.
            OldWaiting.Then(_ui, new OldAnswer(OldGame.Call(Manager, "CreateAndShare", (int)kind, false, null)!), answer =>
                done(null, answer is { Failed: true } ? Said(answer.Problem) : null));
            return;
        }
        object? about = null;
        if (kind == OldCodesKind.Room && (about = OldGame.Static("RecNet.Matchmaking", "PLJAKMDEAEG")) is null) { done(null, "You aren't in a room that can be shared."); return; }
        OldWaiting.Then(_ui, new OldAnswer(OldGame.Call(Handler(kind), "Create", about)!), answer =>
        {
            if (answer?.As(OldGame.Type(Made_)) is not { } made || Code(made) is not { Length: > 0 } code) { done(null, Said(answer?.Problem)); return; }
            var name = kind == OldCodesKind.Room ? OldGame.Or("codes: the room's name", "", () => OldGame.Static(Links, "get_ShareableRoomName") as string ?? "") : "";
            Mod.Log.Msg($"[menus] codes: made one for {kind}");
            done(Own[code] = new(code, kind, name.Length == 0 || name[0] == '^' ? name : "^" + name), null);
        });
    }

    private static string? Code(object made) => OldGame.Call(made, "PPOIFEDKECL") as string;

    /// <summary>A problem in words; what the game only means for itself isn't.</summary>
    private static string Said(string? problem) => string.IsNullOrWhiteSpace(problem) || problem[0] == '<' ? Trouble : Readable(problem);

    private static string Readable(string problem) => OldGame.Or("codes: a problem in words", problem, () => OldGame.Static(Links + "+CADGAAHIDHP", "MIEMBJIEHCF", problem) as string is { Length: > 0 } text ? Plain(text) : problem);

    public OldCodesOwn? Made(OldCodesKind? kind) => OldGame.Or<OldCodesOwn?>("codes: the last one made", null, () =>
        OldGame.Static(Codes, "get_MostRecentCreatedLink") is { } made && Code(made) is { Length: > 0 } code ? Own[code] = new(code, kind, Own.TryGetValue(code, out var known) ? known.For : "") : null);

    public OldCodesOwn? Find(string code) => Own.GetValueOrDefault(code);

    // ── Using ──

    public string LastMeetup => OldGame.Or("codes: the last meetup", "", () => OldGame.Static(Links, "get_LastSuccessfulMeetupCode") as string ?? "");

    public void Use(string code, Action<OldCodesUsed> done)
    {
        if (OldGame.Or("codes: using one", false, () => { Send(code, done); return true; })) return;
        done(new(false, "Your code couldn't be used. Try again in a moment."));
    }

    private void Send(string code, Action<OldCodesUsed> done)
    {
        if (OldGame.Static(Links, "GetWellFormattedActionCode", code) is not string { Length: > 0 } fine) { done(new(false, "This isn't a code. Check it and try again.")); return; }
        // The game shows an event on its new watch, where nobody sees it from
        // here; so events are shown on this one.
        OldWaiting.Then(_ui, new OldAnswer(OldGame.Static(Service, "CGIEJDIHJBD", fine)!), answer =>
        {
            if (OldGame.Or("codes: what one is for", "", () => EventOf(answer)) is not { Length: > 0 } id)
            {
                if (!OldGame.Or("codes: using one", false, () => { Handle(fine, FriendOf(answer), done); return true; })) done(new(false, "Your code couldn't be used. Try again in a moment."));
                return;
            }
            OldGame.Or("codes: counting one", false, () => OldGame.Static(Service, "MKAKECJOKDG", fine, OldGame.Nothing(typeof(int)), (int)OldCodesKind.Event, false, false) is not null);
            done(new(true, "", Menu: "events", Arg: id));
        });
    }

    /// <summary>The event a code is for, or nothing.</summary>
    private static string EventOf(OldAnswer? answer)
    {
        if (answer?.As(OldGame.Type("NBAFGFFIOLK")) is not { } link || OldGame.Plain(OldGame.Call(link, "DBOODJALOMO")) is not true) return "";
        using var about = JsonDocument.Parse(OldGame.Call(link, "JJCGAFHHJGA") as string ?? "{}");
        if (!about.RootElement.TryGetProperty("Type", out var kind) || kind.GetInt32() != (int)OldCodesKind.Event) return "";
        using var more = JsonDocument.Parse(about.RootElement.GetProperty("ExtraJson").GetString() ?? "{}");
        return more.RootElement.TryGetProperty("PlayerEventId", out var id) ? id.GetInt64().ToString() : "";
    }

    /// <summary>Who made it, if it is a friend code.</summary>
    private static int? FriendOf(OldAnswer? answer) => OldGame.Or<int?>("codes: whose one is", null, () =>
    {
        if (answer?.As(OldGame.Type("NBAFGFFIOLK")) is not { } link || OldGame.Plain(OldGame.Call(link, "DBOODJALOMO")) is not true) return null;
        using var about = JsonDocument.Parse(OldGame.Call(link, "JJCGAFHHJGA") as string is { Length: > 0 } json ? json : "{}");
        return about.RootElement.TryGetProperty("Type", out var kind) && kind.GetInt32() == (int)OldCodesKind.Friend ? Convert.ToInt32(OldGame.Plain(OldGame.Call(link, "DBPMOJHBJJO"))) : null;
    });

    /// <param name="friend">Whose friend code it is. The game tells about that
    /// in a message of its own and to nobody else.</param>
    private void Handle(string fine, int? friend, Action<OldCodesUsed> done)
    {
        var answered = false;
        void Hear(OldCodesUsed used)
        {
            if (answered) return;
            answered = true;
            Plex.Later(() =>
            {
                _waits.Clear();
                done(used);
            });
        }
        var until = Plex.Now(_ui) + Patience;
        void Late()
        {
            var friends = friend is { } id && OldGame.Or("codes: friends by now", false, () => Convert.ToInt32(OldGame.Static("EEGNOHOELBG", "ENBEDBGFHEL", id)) == Friends);
            if (!answered && !friends && Plex.Now(_ui) < until) return;
            OldMenusInGame.Always -= Late;
            if (friends) Hear(new(true, "You're friends!"));
            Hear(new(false, "There's no answer yet. If the game asks you something, answer that first."));
        }
        // The game calls these; nothing may go wrong in there.
        Action worked = () => Hear(new(true, "Your code worked!"));
        Action<string> failed = problem => Hear(new(false, Plain(problem) is { Length: > 0 } why ? why : "This code is wrong or has expired."));
        var (ok, no) = (Theirs("Il2CppSystem.Action", worked), Theirs("Il2CppSystem.Action`1", failed));
        _waits.Add(ok);
        _waits.Add(no);
        OldGame.Call(Manager, "HandleActionCode", fine, ok, -1, null, no, true);
        OldMenusInGame.Always += Late;
    }

    /// <summary>A method of ours as a delegate of the game's.</summary>
    private static object Theirs(string type, Delegate ours)
    {
        var theirs = OldGame.Type(type);
        if (theirs.IsGenericTypeDefinition) theirs = theirs.MakeGenericType(ours.GetType().GetGenericArguments());
        return theirs.GetMethod("op_Implicit", new[] { ours.GetType() })?.Invoke(null, new object[] { ours }) ?? throw new MissingMethodException($"{type} can't be made");
    }

    // ── Sharing ──

    public bool CanChat => false; // the chat menu can't be handed a code to send yet
    public string? SendToChat(string code) => "Codes can't be sent to a chat yet. Copy it instead.";

    public bool CanCopy => OldGame.Or("codes: copying", false, () => OldGame.Static(Links, "get_PlatformCanCopy") is true);

    private static string Link(string code) => OldGame.Static(Codes, "ActionCodeToUrl", code) as string ?? "";

    public bool HasLink(string code) => OldGame.Or("codes: links", false, () => Uri.TryCreate(Link(code), UriKind.Absolute, out var at) && at.Host != GameSite && !at.Host.EndsWith("." + GameSite, StringComparison.OrdinalIgnoreCase));

    public string? Copy(string code, bool link) => OldGame.Or<string?>("codes: copying one", "That couldn't be copied. Write it down instead.", () =>
    {
        OldGame.Static("UnityEngine.GUIUtility", "set_systemCopyBuffer", link ? Link(code) : code);
        return null;
    });

    public void Close() => _about.Clear();
}
