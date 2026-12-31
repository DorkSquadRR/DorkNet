// Reports, warnings and bans through the game's own calls. Everything here
// ends at our server.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal sealed class OldReportGame : IOldReportData
{
    private static readonly OldReportReason[] ClubReasons =
    {
        new("101", "Public club with sexual themes"), new("103", "Disruptive trolling"), new("102", "Racist or discriminatory content"),
        new("104", "Inappropriate name, description, or photos"), new("6", "Other"),
    };
    private static readonly OldReportReason[] CreationReasons =
    {
        new("0", "Discriminatory content"), new("1", "Sexual content"), new("2", "Trolling"), new("3", "Misleading"), new("4", "Other"),
    };
    /// <summary>What a moderator can warn for, and how it's called if the game has no name for it.</summary>
    private static readonly (int Kind, string Name)[] Warnings =
    {
        (2, "Harassment"), (3, "Cheating"), (100, "Underage"), (101, "Sexual behavior"), (102, "Discrimination"), (103, "Trolling"),
        (104, "Name or profile"), (200, "Clothing"), (11, "Misleading purchases"), (6, "Other"),
    };

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly OldReading<OldReportThing> _thing = new(5);
    private readonly OldReading<State> _state = new(1);
    private readonly Dictionary<string, IReadOnlyList<string>> _details = new();
    private readonly Dictionary<string, IReadOnlyList<OldReportReason>> _reasons = new();
    private string _asked = "";
    private OldAnswer? _answer;
    /// <summary>What it is to the game, for sending.</summary>
    private object? _loaded;
    /// <summary>The game keeps a warning until it asks again.</summary>
    private string? _acknowledged;

    private sealed record State(string? Warning, string? Ban, string BanTitle);

    private OldReportGame(OldWatchUi ui)
    {
        _ui = ui;
        _models = new(ui, _ => { });
    }

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register() => OldMenusInGame.Add("report", ui => new OldReportMenu(new OldReportGame(ui)));

    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("report: " + what, otherwise, read);
    private static void Attempt(Action<string?> done, Action act) => OldPeopleShared.Attempt("report", done, act);

    public string? Problem { get; private set; }

    public void Close()
    {
        _models.Drop();
        _asked = "";
        _thing.Again();
    }

    // ── The game's own pages ──

    public void OpenGames(string kind, string id, Action<string?> done) => Attempt(done, () =>
    {
        var number = long.Parse(id);
        var (request, type) = kind switch
        {
            "player" => (OldGame.Static("OPMAPIOEIFG", "EJPJEPOLEEA", (int)number), "MIMFEOHELNC"),
            "event" => (OldGame.Static("EMMAMFINMMJ", "NJOLHJIEIBD", number), "MDCBEPJCJPO"),
            _ => (OldGame.Static("IBEOONPEELF", "GCDEEOBDKHA", number), "NEMINAEBALC"),
        };
        OldWaiting.Then(_ui, new OldAnswer(request!), answer => Attempt(done, () =>
        {
            if (answer?.As(OldGame.Type(type)) is not { } what || _ui.AnyWatch() is not { } watch) { done($"This {kind} couldn't be loaded. Go back and try again."); return; }
            switch (kind)
            {
                case "player": OldGame.Call(watch, "ShowPlayerReportScreen", what, "PlayerProfile"); break;
                case "event": OldGame.Call(watch, "ShowEventReportDialog", what); break;
                default: RoomDialog(watch, what); break;
            }
            done(null);
        }));
    });

    /// <summary>What the button on the room's page does.</summary>
    private static void RoomDialog(object watch, object room)
    {
        var dialog = OldMenusInGame.Flow(watch, "AGUI.StackedUI.Dialog.UIReportRoomDialog");
        var show = watch.GetType().GetMethods().First(m => m.Name == "ShowTemporaryConfirmationDialog" && m.GetGenericArguments().Length == 1).MakeGenericMethod(room.GetType());
        var takes = show.GetParameters();
        show.Invoke(watch, new[] { Game.As(dialog, takes[0].ParameterType), room, Enum.ToObject(takes[2].ParameterType, 0), null });
    }

    // ── What is reported ──

    public OldReportThing? Thing(string kind, string id)
    {
        if (_asked != kind + id)
        {
            (_asked, _loaded, Problem) = (kind + id, null, null);
            _thing.Again();
            _answer = Or("asking for it", null, () => new OldAnswer(Ask(kind, id)));
            if (_answer is null) Problem = Lost;
        }
        if (_loaded is null && Problem is null && _answer is { Done: true })
        {
            _loaded = Or("loading it", null, () => _answer.As(OldGame.Type(Kinds[kind])));
            if (_loaded is null) Problem = Lost;
        }
        if (_loaded is not { } it) return null;
        return _thing.Get(Plex.Now(_ui), () => Or("what it is", null, () => Describe(kind, it)));
    }

    private const string Lost = "This couldn't be loaded. Go back and try again.";

    private static readonly Dictionary<string, string> Kinds = new()
    {
        ["photo"] = "KLJOGJHBONK+ICOFKEGOGOD", ["club"] = "FOIJDINBPFG", ["clothing"] = "NOAAFNFJPFB", ["invention"] = "IFJONDCAKKM", ["warn"] = "MIMFEOHELNC",
    };

    private static object Ask(string kind, string id) => (kind switch
    {
        // By its number, or by the name of its picture.
        "photo" => long.TryParse(id, out var number) ? OldGame.Static("KLJOGJHBONK", "OEMJLNIHPGC", number) : OldGame.Static("KLJOGJHBONK", "INHMKKAJJKO", id),
        "club" => OldGame.Static("IKMMOCKDKAF", "IBHIAIFDBLJ", long.Parse(id), true),
        "clothing" => OldGame.Call(OldPeopleShared.Service("ABPFKMIEMBA"), "DDKHLHAFDJG", OldGame.Static("Il2CppSystem.Guid", "Parse", id)!),
        "invention" => OldGame.Static("OEGFNFEAAGO", "DNGMHJMANGP", long.Parse(id)),
        _ => OldGame.Static("OPMAPIOEIFG", "EJPJEPOLEEA", int.Parse(id)),
    })!;

    private static OldReportThing Describe(string kind, object it)
    {
        bool Mine(string maker) => OldPeopleShared.Whole(OldGame.Call(it, maker)) == OldPlayers.Me;
        switch (kind)
        {
            case "photo":
                var taker = OldPlayers.Find(OldPeopleShared.Whole(OldGame.Call(it, "JIMFICDIGGM")));
                return new(taker is null ? "" : "Taken by " + taker.Name, OldPeopleShared.Image(it, "LBODOGDPCIG"), Mine("JIMFICDIGGM"));
            case "club": return new(OldPeopleShared.Words(it, "PBPGPHMFGHP"), OldPeopleShared.Image(it, "MFCEAGJKKJL"), Mine("DPJMMBLGKGF"));
            case "clothing": return new(OldPeopleShared.Words(it, "PBPGPHMFGHP"), OldPeopleShared.Image(it, "BFMACPKMHKG"), Mine("DPJMMBLGKGF"));
            case "invention": return new(OldPeopleShared.Words(it, "PBPGPHMFGHP"), OldPeopleShared.Image(it, "LBODOGDPCIG"), Mine("DBPMOJHBJJO"));
            default:
                var player = OldPlayers.From(it);
                return new(player.Name, player.Picture, player.Id == OldPlayers.Me);
        }
    }

    // ── Why ──

    public IReadOnlyList<OldReportReason> Reasons(string kind)
    {
        if (!_reasons.TryGetValue(kind, out var reasons))
            _reasons[kind] = reasons = kind switch
            {
                "club" => ClubReasons,
                "clothing" => Or("reasons for clothing", CreationReasons, Clothing),
                "warn" => Warnings.Select(w => new OldReportReason($"{w.Kind}", Or("name of a reason", w.Name, () => Look(w.Kind) is { } look && OldGame.Get(look, "text") is string { Length: > 0 } name ? name : w.Name))).ToArray(),
                _ => CreationReasons,
            };
        return reasons;
    }

    private static object? Look(int kind) => OldGame.Call(OldPeopleShared.One("ModerationManager"), "GetReportReasonVisual", kind);

    private static OldReportReason[] Clothing()
    {
        var config = OldGame.Static("RRUI.CustomAvatarItemsConfig", "get_Instance")!;
        var reasons = OldGame.Items(OldGame.Get(config, "ugcReportCategoryList"))
            .Select(reason => new OldReportReason($"{OldPeopleShared.Whole(OldGame.Get(reason, "EnumValue"))}", OldGame.Get(reason, "FriendlyName") as string ?? "")).Where(reason => reason.Name.Length > 0).ToArray();
        return reasons.Length > 0 ? reasons : CreationReasons;
    }

    public IReadOnlyList<string> Details(string kind, string reason)
    {
        if (kind != "warn") return Array.Empty<string>();
        if (!_details.TryGetValue(reason, out var details))
            _details[reason] = details = Or("ready-made details", new List<string>(), () =>
            {
                var number = int.Parse(reason);
                var server = Texts(OldGame.Static("FPIBGPIAOBI", "IMGCJDMGCIA", number));
                return server.Count > 0 || Look(number) is not { } look ? server : Texts(OldGame.Get(look, "cannedMessages"));
            });
        return details;

        static List<string> Texts(object? list) => OldGame.Items(list).OfType<string>().Where(text => text.Length > 0).ToList();
    }

    // ── Sending ──

    public void Send(string kind, string id, string reason, string details, Action<string?> done) => Attempt(done, () =>
    {
        if (_loaded is not { } it) { done(OldPeopleShared.Trouble); return; }
        var why = reason.Length > 0 ? int.Parse(reason) : 0;
        void Sent(string? problem)
        {
            if (problem is null) Mod.Log.Msg($"[menus] report: a {kind} report was sent");
            done(problem);
        }
        switch (kind)
        {
            case "photo": OldPeopleShared.Then(_ui, OldGame.Static("KLJOGJHBONK", "IDAJEMBKAGF", Convert.ToInt64(OldGame.Call(it, "ECKNNMEEKDJ"))), Sent); break;
            case "club": OldPeopleShared.Then(_ui, OldGame.Static("IKMMOCKDKAF", "DANCLAKMAGP", long.Parse(id), why, details), Sent); break;
            case "clothing":
                OldPeopleShared.Then(_ui, OldGame.Call(OldPeopleShared.Service("ABPFKMIEMBA"), "IALGIAGBJMA", OldGame.Call(it, "JNDOKABABBB"), why, details, NoNumber(), false), Sent);
                break;
            case "invention": Verdict(OldGame.Static("OEGFNFEAAGO", "CIPCLILFEBI", long.Parse(id), why, details), "PHMHCPEMABG", "ABGLLJPIMIO", Sent); break;
            case "warn": Verdict(OldGame.Static("FPIBGPIAOBI", "OEJIMKKDMBI", int.Parse(id), why, details, ""), "DJMHAFPGLLN", "BGKMGILIJCM", Sent); break;
            default: done(OldPeopleShared.Trouble); break;
        }
    });

    /// <summary>These arrive even when the server says no, with its reason in them.</summary>
    private void Verdict(object? promise, string type, string reason, Action<string?> done) => OldWaiting.Then(_ui, new OldAnswer(promise!), answer => Attempt(done, () =>
    {
        if (answer?.As(OldGame.Type(type)) is not { } said) { done(answer is null ? "No answer came. Try again in a moment." : OldPeopleShared.Why(answer.Problem)); return; }
        done(OldGame.Call(said, "GJLFIFEJDEH") is true ? null : OldPeopleShared.Why(OldPeopleShared.Words(said, reason)));
    }));

    /// <summary>An empty Nullable. The game's wrappers don't take null for one.</summary>
    private static object NoNumber() => OldGame.Nothing(typeof(int));

    // ── What moderators did about me ──

    private State Now => _state.Get(Plex.Now(_ui), () => Or("my status", new State(null, null, ""), () =>
    {
        if (OldGame.Static("FPIBGPIAOBI", "AJCCFFFKGAK") is not { } block) return new State(null, null, "");
        if (OldGame.Call(block, "LEOAENBMEBN") is true)
        {
            var warning = OldPeopleShared.Words(block, "ABGLLJPIMIO") is { Length: > 0 } text ? text : "The moderator left no message.";
            return new State(warning == _acknowledged ? null : warning, null, "");
        }
        if (OldGame.Static("FPIBGPIAOBI", "BJHNMFCKCDF") is not true) return new State(null, null, "");
        var it = _models.Need("Moderation", "RRUI.Data.ModerationModel", _ => { }).It;
        string Said(string method, string otherwise) => OldGame.Call(it, method) is string { Length: > 0 } words ? words : otherwise;
        return new State(null, Said("GetBanScreenDetails", "The moderator left no message."), Said("GetBanScreenTitle", "You are banned"));
    }))!;

    public string? Warning => Now.Warning;
    public string? Ban => Now.Ban;
    public string BanTitle => Now.BanTitle;

    public void Acknowledge(Action<string?> done) => Attempt(done, () =>
    {
        var warning = Warning;
        Verdict(OldGame.Static("FPIBGPIAOBI", "DOFADJPFBMK"), "DJMHAFPGLLN", "BGKMGILIJCM", problem =>
        {
            if (problem is null) _acknowledged = warning;
            _state.Again();
            done(problem);
        });
    });
}
