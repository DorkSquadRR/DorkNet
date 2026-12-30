// Room Settings, from the game's own models.
//
// RoomModel and SubroomModel are what the new pages are made of: they load one
// room, know who may change what, and change it. Where they would ask first,
// in a dialog of the new watch that isn't here, our menu has asked already and
// what is behind the dialog is done instead. Everything shown is read from the
// game, so what couldn't be saved shows as it was.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;

namespace DorkNet.ClientMod;

internal sealed class OldRoomSettingsGame : IOldRoomSettingsData
{
    private const string Trouble = "That didn't work. Try again in a moment.", NotLoaded = "This couldn't be loaded. Try again in a moment.",
        GoThere = "Go to this room first", ComeIn = "Go to this subroom to change it.";
    private const float Patience = 12, LookSeconds = 0.25f, ListSeconds = 2, SettleSeconds = 5;
    private const int Host = 10, CoOwner = 30, Creator = 255, PhotosAtOnce = 40;

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly HashSet<string> _told = new(), _broken = new();
    private readonly List<string> _photos = new();
    private OldReading<OldRoomSettingsInfo> _room = new();
    private OldReading<IReadOnlyList<OldRoomSettingsSubroom>> _subrooms = new();
    private OldReading<IReadOnlyList<OldRoomSettingsSave>> _saves = new(ListSeconds);
    private OldReading<OldRoomSettingsCloud> _cloud = new(ListSeconds);
    private IReadOnlyList<OldRoomSettingsRoom>? _targets;
    private OldAnswer? _targetsAsked, _photosAsked;
    private bool _morePhotos = true, _wantPhotos = true;
    private float _targetsAt, _photosAt;

    private long _id, _here, _looked;
    private float _since, _nextHere, _nextLook;
    private string? _problem;
    private Doing? _doing;

    // The settings of the scene that were changed here and aren't saved yet,
    // as they were. They belong to the room, whichever page changed them.
    private static readonly Dictionary<string, object> Touched = new();
    private static long _touchedIn;
    private static bool? _hasAi;

    /// <summary>Something that was asked for and isn't done yet.</summary>
    private sealed class Doing
    {
        /// <summary>Null while it isn't done, "" once it is, or what went wrong.</summary>
        public Func<string?>? Look;
        /// <summary>How the game's message starts when it worked.</summary>
        public string Good = "";
        /// <summary>It's done, only the room here doesn't show it yet.</summary>
        public bool Settling;
        public float Until;
        /// <summary>What to say when nothing came; "" is as good as done.</summary>
        public string Late = Trouble;
        /// <summary>What to say when the page was left.</summary>
        public string Gone = "";
        public Action<string?> Done = _ => { };
        public string? Said;
        public float SaidAt;
    }

    private OldRoomSettingsGame(OldWatchUi ui)
    {
        _ui = ui;
        _models = new(ui, Heard);
    }

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register()
    {
        OldMenusInGame.Add("room-settings", ui => new OldRoomSettingsMenu(new OldRoomSettingsGame(ui)));
        OldMenusInGame.Direct["room-settings"] = Straight;
    }

    private float Now => Plex.Now(_ui);
    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("room settings: " + what, otherwise, read);

    // ── Pages the old watch still has ──

    /// <summary>For a link such as "12:permissions": opens the old page without
    /// ours below it, so that Back leads to where the link was. False if it's no
    /// such link, or if our page has to tell why it can't be opened.</summary>
    public static bool Straight(object watch, string arg) => OldRoomSettingsMenu.Direct(arg) is { Page: { } page, Room: var room }
        && Or("a link", false, () => long.TryParse(room, out var id) | room.Length == 0 && Page(watch, page, id));

    /// <summary>The room I'm in is loaded already, so it can be opened at once.</summary>
    private static bool Page(object watch, OldRoomSettingsPage page, long id)
    {
        if (Here() is not { } details || id != 0 && id != RoomId(details)) return false;
        if (Role(details) < (page == OldRoomSettingsPage.Bans ? Creator : CoOwner)) return false;
        if (page == OldRoomSettingsPage.Ai && !HasAi(watch)) return false;
        Show(watch, page, details);
        return true;
    }

    private static void Show(object watch, OldRoomSettingsPage page, object details)
    {
        if (page == OldRoomSettingsPage.Bans)
        {
            OldGame.Call(OldMenusInGame.Flow(watch, "RoomBanListScreen"), "ShowScreen", details);
            return;
        }
        var flow = OldMenusInGame.Flow(watch, page switch
        {
            OldRoomSettingsPage.Permissions => "RecRoom.Systems.PlayerRoles.UI.Room.EditRoomRoleOrdersWatchUIFlow",
            OldRoomSettingsPage.Roles => "RecRoom.Systems.PlayerRoles.UI.Game.EditGameRoleOrdersWatchUIFlow",
            _ => "AGUI.StackedUI.AISettingsScreen",
        });
        if (page != OldRoomSettingsPage.Ai) OldGame.Set(flow, "TargetRoomDetails", details);
        OldGame.Call(watch, "PushFlow", flow, null);
    }

    /// <summary>Nothing in the game opens this one, so the watch may not have it.</summary>
    private static bool HasAi(object watch) => _hasAi ??= Or("the AI page", false, () => OldMenusInGame.Flow(watch, "AGUI.StackedUI.AISettingsScreen") is not null);

    public bool OpenAtOnce(OldRoomSettingsPage page, string id)
    {
        At(id);
        return _id != 0 && _ui.AnyWatch() is { } watch && Or("opening a page", false, () => Page(watch, page, _id));
    }

    public string? OpenPage(OldRoomSettingsPage page, string id)
    {
        string? problem = null;
        Attempt(why => problem = why, () =>
        {
            if (_ui.AnyWatch() is { } watch) Show(watch, page, Details());
            else problem = Trouble;
        });
        return problem;
    }

    // ── The room ──

    public OldRoomSettingsInfo? Room(string id)
    {
        At(id);
        Look();
        return _id == 0 ? null : _room.Get(Now, Read);
    }

    public string? Problem(string id, OldRoomSettingsList list = OldRoomSettingsList.None)
    {
        At(id);
        if (_problem is not null) return _problem;
        if (_id == 0) return Now - _since > 8 ? "You're not in a room right now." : null;
        var failed = _broken.Contains($"{list}") || list switch
        {
            OldRoomSettingsList.None => _broken.Contains("subrooms"),
            OldRoomSettingsList.Saves => _models.Known(SavesName(_looked))?.Failed == true,
            OldRoomSettingsList.Cloud => _models.Known("Cloud")?.Failed == true,
            _ => false,
        };
        return failed ? NotLoaded : null;
    }

    public void Reload(string id) => Forget();

    public void Close()
    {
        _models.Drop();
        // What was read stays, so the page isn't empty when it's back on show.
        Again();
        End();
    }

    private void At(string id)
    {
        if (!long.TryParse(id, out var to))
        {
            if (Now >= _nextHere)
            {
                _nextHere = Now + 0.5f;
                _here = Or("where I am", 0L, () => Here() is { } room ? RoomId(room) : 0);
            }
            to = _here;
        }
        if (to == _id && _since > 0) return;
        _id = to;
        Forget();
    }

    private void Forget()
    {
        _models.Drop();
        _told.Clear();
        _broken.Clear();
        _photos.Clear();
        (_room, _subrooms, _saves, _cloud) = (new(), new(), new(ListSeconds), new(ListSeconds));
        (_targets, _targetsAsked, _photosAsked, _morePhotos, _wantPhotos) = (null, null, null, true, true);
        (_problem, _looked, _since) = (null, 0, Now);
        End();
    }

    /// <summary>What was going on isn't waited for any longer.</summary>
    private void End()
    {
        if (_doing is not { } doing) return;
        _doing = null;
        doing.Done(doing.Gone);
    }

    private void Again()
    {
        _room.Again();
        _subrooms.Again();
        _saves.Again();
        _cloud.Again();
    }

    private static object? Here() => OldGame.Static("RecNet.Matchmaking", "PLJAKMDEAEG");
    private static object? Instance() => OldGame.Static("RecNet.Matchmaking", "JHCBBGAFJEB");
    private static long InstanceId() => Instance() is { } here ? Long(OldGame.Call(here, "BENNFKJBEPG")) : 0;
    private static long RoomId(object room) => Long(OldGame.Call(room, "JDMFAGDAABC"));
    private static int Role(object details) => Whole(OldGame.Call(details, "BIBIBNPPPFN"));
    private static bool Running() => OldGame.Static("GameManager", "get_Instance") is { } games && OldGame.Get(games, "IsGameRunning") is true;

    private OldModel Model() => _models.Need("Room", "RRUI.Data.RoomModel", it =>
    {
        // Its Set wants an empty Nullable, which can't be handed over. This is
        // what that does.
        OldGame.Set(it, "JJLMFNAIAED", _id);
        OldGame.Set(it, "PDDFNPJMPFD", true); // everything about it, not only what a card shows
        OldGame.Set(it, "showSaveLoadFeedback", true);
        CameFromHere(it, "PDDFNPJMPFD");
        OldGame.Call(it, "LNPEMMMGCPC");
    });

    /// <summary>Going to a room tells the server where one came from. A new
    /// model doesn't know, and looks for the new watch to find out, which
    /// isn't there. All zero means "not said".</summary>
    /// <param name="follows">The field after it, which shows that the size is right.</param>
    private static void CameFromHere(object model, string follows)
    {
        const int size = 64;
        var it = ClientMod.Game.Pointer(model);
        var type = IL2CPP.il2cpp_object_get_class(it);
        var (from, next) = (Offset("<KIKJDPJBOEN>k__BackingField"), Offset(follows));
        if (next - from != size + 8) throw new InvalidOperationException($"where one came from takes {next - from} bytes");
        Marshal.WriteByte(it + from + size, 1); // it has a value

        int Offset(string name) => IL2CPP.il2cpp_class_get_field_from_name(type, name) is var field && field != IntPtr.Zero
            ? (int)IL2CPP.il2cpp_field_get_offset(field) : throw new MissingFieldException($"{model.GetType().Name} has no {name}");
    }

    private object Details() => Model().Get("RoomDetails") ?? throw new InvalidOperationException("the room isn't loaded");

    private OldRoomSettingsInfo? Read()
    {
        var model = Model();
        if (!model.Ready || model.Get("RoomDetails") is not { } details)
        {
            if (model.Failed || model.Late && model.Ready) _problem = "This room couldn't be loaded. It may be private, or you're offline.";
            return null;
        }
        _problem = null;
        Tell("the room", "loaded", model);

        var role = Role(details);
        var here = model.Is("RoomIsLocal");
        var dorm = OldGame.Plain(OldGame.Call(details, "EMEGFDGMCAP")) is true;
        var may = model.Is("CanChangeRoomSetting");
        var beta = OldGame.Call(details, "INKACCFGHFA") is true;
        var creator = OldPlayers.Find(Long(OldGame.Call(details, "DPJMMBLGKGF")));
        var parts = Subrooms(details).ToList();
        var loading = Loading(details);
        return new()
        {
            Id = $"{_id}",
            Name = Words(details, "PBPGPHMFGHP").TrimStart('^'),
            Creator = creator?.Name ?? "…",
            IsHere = here,
            GameRunning = here && Or("a game", false, Running),
            MayStopGame = here && Or("may stop a game", false, () => model.Is("CanEndGame")),
            WhyHidden = role >= Host ? "" : "You can't see the settings of this room.",
            WhyNot = may ? "" : role < CoOwner ? "Only the creator and co-owners can change these settings." : "The settings of this room can't be changed.",
            Switches = Switches(model, details, here, beta),
            Warnings = (OldRoomSettingsWarning)Whole(OldGame.Call(details, "JIMMCADBCLM")),
            WarningNote = Words(details, "ECMJBEJMAFI"),
            ListensToVoice = Or("voice", false, () => model.Is("RoomIsVoiceModerated")),
            ShowsEntryCapacity = Whole(OldGame.Call(details, "PDCHEOOKDPL")) == 1,
            SmallestCapacity = parts.Count < 2 ? 0 : parts.Min(Capacity),
            EntryCapacity = parts.Where(IsEntry).Select(Capacity).DefaultIfEmpty(0).Min(),
            Loading = loading is not null || Or("loading screen", false, () => model.Is("CanChangeLoadingScreen")) ? loading ?? new(null, "", "") : null,
            MayAddSubroom = Or("may add", false, () => model.Is("CanCreateNewSubroom")),
            MayCopy = OldMenusInGame.Has("create") && Or("may copy", false, () => model.Is("CanCopyRoom") && !model.Is("IsRoomLinkedToRecRoomStudio")),
            HasShop = OldMenusInGame.Has("room-shop"),
            WhyNoCloud = role < CoOwner ? null : !here ? GoThere : beta || Or("cloud data", false, () => model.Is("CanUseCloudData")) ? "" : null,
            WhyNoPermissions = Page("permissions", "CanChangeRoomPermissions"),
            WhyNoRoles = Page("roles", "CanChangeGameRoles"),
            // The server shows the list to nobody else.
            WhyNoBans = dorm ? null : role == Creator ? "" : role >= CoOwner ? "Only the creator can" : null,
            WhyNoAi = role < CoOwner || _ui.AnyWatch() is not { } watch || !HasAi(watch) ? null : here ? "" : GoThere,
            WhyNoNewCreator = Only("CanChangeRoomCreator"),
            WhyNoDelete = Only("CanDeleteRoom"),
        };

        string? Page(string what, string allowed) => role < CoOwner && !here ? null : !here ? GoThere : Or(what, false, () => model.Is(allowed)) ? "" : role < CoOwner ? null : "Not in this room";
        string? Only(string allowed) => role < CoOwner || dorm ? null : Or(allowed, false, () => model.Is(allowed)) ? "" : role < Creator ? "Only the creator can" : null;
    }

    private static readonly (OldRoomSettingsSwitch What, string Reads, string Changes)[] RoomSwitches =
    {
        (OldRoomSettingsSwitch.Copying, "EKFHGGOEFDH", "TryToggleCloningAllowed"),
        (OldRoomSettingsSwitch.WalkVr, "BNJKCBBJHJK", "TryToggleSupportsWalkVR"),
        (OldRoomSettingsSwitch.TeleportVr, "GFPMAPADHJE", "TryToggleSupportTeleportVR"),
        (OldRoomSettingsSwitch.Screens, "MAHNLOKKIJD", "TryToggleSupportsScreens"),
        (OldRoomSettingsSwitch.Juniors, "MIBDGMFJHEB", "TryToggleSupportsJuniors"),
        (OldRoomSettingsSwitch.NoAutoMuting, "MACFGHJNDDJ", "TryToggleDisableMicAutoMute"),
        (OldRoomSettingsSwitch.NoComments, "FHGJLGAIFBE", "TryToggleDisableRoomComments"),
        (OldRoomSettingsSwitch.EncryptVoice, "INJBHCNNGKK", "TryToggleEncryptVoiceChat"),
        (OldRoomSettingsSwitch.NewPlayers, "OHHONCDMDFF", "TryToggleAllowNewUsers"),
    };

    private static Dictionary<OldRoomSettingsSwitch, OldRoomSettingsState> Switches(OldModel model, object details, bool here, bool beta)
    {
        var all = RoomSwitches.ToDictionary(one => one.What, one => new OldRoomSettingsState(On(details, one.Reads)));
        var roles = here && Or("creation roles", false, () => model.Is("IsCreativeRolesActive"));
        var levels = here && Or("hierarchical building", false, () => model.Is("ObjectModelEnabled"));
        all[OldRoomSettingsSwitch.Beta] = new(beta, !here ? "Go to this room to change it."
            : beta && roles ? "Turn off Creation Restrictions in Roles first."
            : beta && levels ? "Hierarchical Building needs it." : "");
        if (!here || !beta) return all;
        all[OldRoomSettingsSwitch.CreationRoles] = new(roles, levels ? "This doesn't work with Hierarchical Building."
            : Or("may change creation roles", false, () => model.Is("CanChangeCreativeRoles")) ? "" : "Your role can't change this.");
        all[OldRoomSettingsSwitch.AlwaysMakerPen] = new(Or("always a maker pen", false, () => model.Is("HasMakerPenPermissionOverride")));
        if (levels || Or("may build in levels", false, () => model.Is("IsObjectModelAllowed")))
            all[OldRoomSettingsSwitch.Hierarchical] = new(levels, roles && !levels ? "This doesn't work with Creation Restrictions in Roles." : "");
        return all;
    }

    private static bool On(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) is true;

    /// <summary>The game shows the first one.</summary>
    private static OldRoomSettingsLoading? Loading(object details) => Or<OldRoomSettingsLoading?>("the loading screen", null, () =>
        OldGame.Items(OldGame.Call(details, "HGIMNICDLAI")).FirstOrDefault() is { } one ? new(Image(one, "LBODOGDPCIG"), Words(one, "HGPFNGJDAKM"), Words(one, "MFPICGOIKHK")) : null);

    // ── Doing something ──

    /// <summary>A message of the game's. It often comes just before the room
    /// shows what changed, so that is given a moment.</summary>
    private void Heard(string text)
    {
        if (_doing is not { Settling: false } doing) return;
        if (doing.Good.Length > 0 && text.StartsWith(doing.Good, StringComparison.OrdinalIgnoreCase)) Finish(doing, "");
        else (doing.Said, doing.SaidAt) = (text, Now);
    }

    /// <param name="end">"" if it worked, or what went wrong.</param>
    private void Finish(Doing doing, string end)
    {
        _doing = null;
        Again();
        doing.Done(end.Length == 0 ? null : end);
    }

    private void Wait(Doing doing, Action<string?> done, float seconds = Patience)
    {
        End();
        (doing.Done, doing.Until) = (done, Now + seconds);
        _doing = doing;
    }

    private void Look()
    {
        if (_doing is not { } doing || Now < _nextLook) return;
        _nextLook = Now + LookSeconds;
        string? state;
        try { state = doing.Look?.Invoke(); }
        catch (Exception ex)
        {
            Log(ex);
            state = doing.Settling ? "" : Trouble;
        }
        if (_doing != doing) return;
        if (state is not null) Finish(doing, state);
        else if (doing.Said is { } said && Now > doing.SaidAt + 1.5f) Finish(doing, said);
        else if (Now > doing.Until) Finish(doing, doing.Late);
    }

    /// <summary>A button that fails says so, and the page stays as it is.</summary>
    private void Attempt(Action<string?> done, Action act)
    {
        try { act(); }
        catch (Exception ex)
        {
            Log(ex);
            _doing = null;
            done(Trouble);
        }
    }

    private static void Log(Exception ex)
    {
        while (ex is TargetInvocationException { InnerException: { } inner }) ex = inner;
        Mod.Log.Warning($"[menus] room settings: a button failed: {ex.GetType().Name}: {ex.Message}");
    }

    /// <summary>Waits for the server's answer, and then for the room here to
    /// show it. That it doesn't yet is no failure.</summary>
    private void Ask(object promise, Func<bool>? shows, Action<string?> done) => OldWaiting.Then(_ui, new OldAnswer(promise), answer =>
    {
        if (answer is not { Failed: false })
        {
            Again();
            done(Why(answer));
            return;
        }
        Refresh();
        Again();
        if (shows is null || _models.Known("Room") is null) { done(null); return; }
        Wait(new() { Settling = true, Late = "", Look = () => shows() ? "" : null }, done, SettleSeconds);
    });

    private static string Why(OldAnswer? answer) => answer is not null && Or("the server's reason", "", () => answer.Problem) is { Length: > 0 } why ? why : Trouble;

    /// <summary>Has the game read the room anew.</summary>
    private void Refresh() => Or("reading the room anew", 0, () =>
    {
        if (_models.Known("Room") is { } model) OldGame.Call(model.It, "LNPEMMMGCPC");
        return 0;
    });

    public void Set(string id, OldRoomSettingsSwitch what, bool on, bool stopGame, Action<string?> done) => Attempt(done, () =>
    {
        var model = Model();
        switch (what)
        {
            case OldRoomSettingsSwitch.Beta: SetBeta(on, stopGame, done); break;
            case OldRoomSettingsSwitch.CreationRoles: SetCreationRoles(on, stopGame, done); break;
            case OldRoomSettingsSwitch.AlwaysMakerPen: Toggle("TryToggleMakerPenPermissionOverride", () => model.Is("HasMakerPenPermissionOverride")); break;
            case OldRoomSettingsSwitch.Hierarchical: Toggle("DNPGNNKBCMK", () => model.Is("ObjectModelEnabled")); break; // what its question leads to
            default:
                var (_, reads, changes) = RoomSwitches.First(one => one.What == what);
                Toggle(changes, () => On(Details(), reads));
                break;
        }

        void Toggle(string method, Func<bool> shows)
        {
            if (shows() == on) { done(null); return; }
            var again = Now + 3;
            Wait(new()
            {
                Look = () =>
                {
                    if (shows() == on) return "";
                    if (Now > again) { again = float.MaxValue; Refresh(); }
                    return null;
                },
            }, done);
            OldGame.Call(model.It, method);
        }
    });

    /// <summary>It is a tag of the room. The game would go on to its dialog for
    /// saving, so this does both steps by itself.</summary>
    private void SetBeta(bool on, bool stopGame, Action<string?> done) => AfterGame(stopGame, done, () =>
    {
        const string tag = "beta";
        var details = Details();
        if (On(details, "INKACCFGHFA") == on) { done(null); return; }
        var auto = Texts(OldGame.Call(details, "APGPKEKFFFM")).Where(one => one != tag);
        if (on) auto = auto.Append(tag);
        else OldGame.Static("RecRoom.Tools.MakerPen", "ClearClipboards"); // beta tools may be in there
        Ask(OldGame.Static("IBEOONPEELF", "KJMFFIKMCOC", _id, Strings(auto), Strings(Texts(OldGame.Call(details, "CPIGJBCPCLE"))))!,
            () => On(Details(), "INKACCFGHFA") == on, problem =>
            {
                if (problem is not null) done(problem);
                else Save(done, "It is changed, but the room wasn't saved.");
            });
    });

    private static object Strings(IEnumerable<string> texts)
    {
        var list = Activator.CreateInstance(OldGame.ListOf(typeof(string)))!;
        foreach (var text in texts) OldGame.Call(list, "Add", text);
        return ClientMod.Game.As(list, OldGame.ListOf(typeof(string), "IReadOnlyList"));
    }

    private void SetCreationRoles(bool on, bool stopGame, Action<string?> done) => AfterGame(stopGame, done, () =>
    {
        var model = Model();
        if (model.Is("IsCreativeRolesActive") == on) { done(null); return; }
        var roles = OldGame.Static("RecRoom.Systems.PlayerRoles.PlayerGameRoleManager", "get_Instance") ?? throw new InvalidOperationException("the room has no roles");
        Ask(OldGame.Call(roles, "RequestEnableCreationRestrictedRoles", on)!, () => model.Is("IsCreativeRolesActive") == on, problem =>
        {
            if (problem is not null) done(problem);
            else Save(done, "It is changed, but the room wasn't saved.");
        });
    });

    public void SetWarnings(string id, OldRoomSettingsWarning warnings, string note, Action<string?> done) => Attempt(done, () =>
        Ask(OldGame.Static("IBEOONPEELF", "PIHANHHHJKL", _id, (int)warnings, note)!,
            () => Whole(OldGame.Call(Details(), "JIMMCADBCLM")) == (int)warnings && Words(Details(), "ECMJBEJMAFI") == note, done));

    public void SetShowsEntryCapacity(string id, bool entry, Action<string?> done) => Attempt(done, () =>
    {
        var wanted = entry ? 1 : 0;
        Wait(new() { Look = () => Whole(OldGame.Call(Details(), "PDCHEOOKDPL")) == wanted ? "" : null }, done);
        OldGame.Call(Model().It, "TryChangeRoomCountForMaxPlayers", wanted);
    });

    public void SetLoading(string id, OldRoomSettingsLoading screen, Action<string?> done) => Attempt(done, () =>
        Ask(OldGame.Static("IBEOONPEELF", "BBDGGIFLNFH", _id, screen.Picture, screen.Title, screen.Subtitle)!, () => Loading(Details()) == screen, done));

    // ── Saving the room ──

    public void SaveRoom(string id, bool stopGame, Action<string?> done) => Attempt(done, () => AfterGame(stopGame, done, () => Save(done, "The room wasn't saved.")));

    private void AfterGame(bool stop, Action<string?> done, Action then)
    {
        if (!Running()) { then(); return; }
        // It may have started since the menu asked.
        if (!stop) { done("A game is running. Wait until it's over, or stop it."); return; }
        if (!Model().Is("CanEndGame")) { done("You don't have permission to end this game."); return; }
        Wait(new() { Gone = "Nothing was saved, because you left this page.", Late = "The game didn't stop. Try again when it's over.", Look = () => Running() ? null : "" },
            problem =>
            {
                if (problem is null) Attempt(done, then);
                else done(problem);
            }, 20);
        OldGame.Call(Model().It, "EndGame");
    }

    /// <param name="not">What to say if it wasn't, before the reason.</param>
    private void Save(Action<string?> done, string not) => Attempt(done, () =>
    {
        // Inventions on trial have to be paid for or taken out first; the old
        // watch still has that question.
        var trial = OldGame.Call(OldGame.Static("RecRoom.Core.Creation.TrialInventionManager", "get_Instance")!, "PreSaveTrialInventionProcess")!;
        OldWaiting.Then(_ui, new OldAnswer(trial), answer => Attempt(done, () =>
        {
            if (answer is null) { done(not + " Try again in a moment."); return; }
            if (answer.Failed || OldGame.Unboxed(OldGame.Field(trial, "KGFIMLECODA")) is not true) { done(not + " There are inventions on trial in it."); return; }
            var model = Model();
            var studio = model.Is("IsRoomLinkedToRecRoomStudio");
            var saved = SavesName(Subroom());
            Wait(new() { Good = "Room saved", Late = "The game hasn't said whether the room was saved. Look at its saves in a moment." }, problem =>
            {
                if (problem is null) Touched.Clear();
                _models.Forget(saved); // it only learns of a new one when it loads
                _saves.Again();
                done(problem);
            }, 60);
            OldGame.Call(model.It, "JAKBLFBFMLN", studio ? "Send To Studio" : "", false);
        }));
    });

    // ── Subrooms ──

    private static IEnumerable<object> Subrooms(object details) => OldGame.Items(OldGame.Call(details, "LPNBJIBJJKF"));
    private static long SubroomId(object part) => Long(OldGame.Call(part, "HBLMFIADMCD"));
    private static int Capacity(object part) => Whole(OldGame.Call(part, "PMACNGODDHI"));
    private static bool IsEntry(object part) => Whole(OldGame.Call(part, "DPBLLFOLCEA")) == 1;

    private object Part(long id) => Subrooms(Details()).FirstOrDefault(part => SubroomId(part) == id) ?? throw new InvalidOperationException("the subroom is gone");

    /// <summary>The subroom I'm in, if it is one of this room; else 0.</summary>
    private long Subroom() => Instance() is { } here && Here() is { } room && RoomId(room) == _id ? Long(OldGame.Call(here, "HBLMFIADMCD")) : 0;

    /// <summary>For the subroom I'm in; from outside any will do, because it
    /// only has to take me to one.</summary>
    private OldModel Scene()
    {
        var part = Subroom() is not 0 and var here ? here : SubroomId(Subrooms(Details()).First());
        return _models.Need($"Subroom {part}", "RRUI.Data.SubroomModel", it =>
        {
            OldGame.Call(it, "MHNFKLMAGGP", _id);
            OldGame.Call(it, "DGLMLIEMFMH", part);
            CameFromHere(it, "LMHLEHNJGDA");
            OldGame.Call(it, "LNPEMMMGCPC");
        });
    }

    public IReadOnlyList<OldRoomSettingsSubroom>? Subrooms(string id)
    {
        At(id);
        return _id == 0 ? null : _subrooms.Get(Now, () => Listing<IReadOnlyList<OldRoomSettingsSubroom>>("subrooms", () =>
        {
            if (_models.Known("Room") is not { Ready: true } model || model.Get("RoomDetails") is not { } details) return null;
            var parts = Subrooms(details).ToList();
            var (here, owner, published) = (Subroom(), Role(details) >= CoOwner, IsEntry(details));
            return parts.Select(part => Read(part, here, parts, owner, published)).ToList();
        }));
    }

    private OldRoomSettingsSubroom Read(object part, long here, List<object> all, bool owner, bool published)
    {
        var id = SubroomId(part);
        var switches = new Dictionary<OldRoomSettingsSubroomSwitch, OldRoomSettingsState>();
        var entry = IsEntry(part);
        if (all.Count > 1 || !entry)
            switches[OldRoomSettingsSubroomSwitch.Entry] = new(entry, entry && all.Count(IsEntry) == 1 ? "Players need at least one subroom to start in." : "");
        var one = new OldRoomSettingsSubroom
        {
            Id = $"{id}",
            Name = Words(part, "PBPGPHMFGHP"),
            IsHere = id == here,
            Capacity = Capacity(part),
            MostPlayers = Or("most players", 40, () => Whole(OldGame.Static("PNPLLCBBMJP", "ALLIPJNNKKL", OldGame.Call(part, "AALDKFBBGFD")))),
            Switches = switches,
            WhyNoPublicSave = published ? "" : "Publish the room first",
            WhyNoMood = ComeIn,
            WhyNoDelete = all.Count > 1 ? "" : "A room needs at least one",
        };
        if (id == _looked && owner) one = WithPublicSave(one, part);
        return one.IsHere ? Or("the scene", one, () => WithScene(one, switches)) : one;
    }

    private OldRoomSettingsSubroom WithPublicSave(OldRoomSettingsSubroom one, object part)
    {
        if (Words(part, "LJFGIJNBPCO").Length == 0) return one; // it was never saved
        if (Saves($"{_id}", one.Id) is not { } saves) return one with { PublicSaveLoading = !_broken.Contains($"{OldRoomSettingsList.Saves}") && _models.Known(SavesName(_looked))?.Failed != true };
        var model = SavesOf(_looked);
        var at = Or("the public save", -1, () => OldGame.Items(model.Get("RoomSaves")).ToList().FindIndex(save => OldGame.Call(save, "EEELFOIIPIC", part) is true));
        return one with { PublicSave = at >= 0 && at < saves.Count ? saves[at] : new("", "", "", false) };
    }

    private static readonly (OldRoomSettingsSubroomSwitch What, string Reads, string Changes)[] SceneSwitches =
    {
        (OldRoomSettingsSubroomSwitch.HostAreas, "HostOnlyAreasEnabled", "TryToggleHostOnlyAreasEnabled"),
        (OldRoomSettingsSubroomSwitch.InvisibleWalls, "InvisibleWallsEnabled", "TryToggleInvisibleWallsEnabled"),
        (OldRoomSettingsSubroomSwitch.ShowCircuits, "GadgetsToAllEnabled", "TryToggleGadgetsToAllEnabled"),
        (OldRoomSettingsSubroomSwitch.DirectionalVoice, "DirectionalVoiceChatEnabled", "TryToggleDirectionalVoiceChatEnabled"),
        (OldRoomSettingsSubroomSwitch.NewMaterials, "UseNewMaterialsEnabled", "TryToggleUseNewMaterials"),
        (OldRoomSettingsSubroomSwitch.NoGriefing, "RemoveGriefableChips", ""),
    };

    /// <summary>What belongs to the scene I'm in: nobody else's is loaded.</summary>
    private OldRoomSettingsSubroom WithScene(OldRoomSettingsSubroom one, Dictionary<OldRoomSettingsSubroomSwitch, OldRoomSettingsState> switches)
    {
        if (SceneManager() is not { } scene) return one with { WhyNoMood = "" };
        var model = Scene();
        if (!model.Ready) return one with { WhyNoMood = "" };
        Tell("the subroom", "loaded", model);
        ForgetTouched();
        var why = model.Is("CanToggleSubroomSetting") ? "" : "You can't change this right now.";
        var made = model.Is("IsMakerPenRoomScene"); // it has no areas or walls of its own
        foreach (var (what, reads, _) in SceneSwitches)
            if (!made || what is not (OldRoomSettingsSubroomSwitch.HostAreas or OldRoomSettingsSubroomSwitch.InvisibleWalls))
                switches[what] = new(model.Is(reads), why);
        var (moods, mood) = Or<(IReadOnlyList<object>, int)>("moods", (Array.Empty<object>(), -1), () => Moods(model, scene));
        var changed = SceneSwitches.Any(part => Touched.TryGetValue(part.Reads, out var was) && !was.Equals(model.Is(part.Reads))) || Touched.TryGetValue("mood", out var before) && !before.Equals(mood);
        return one with { Moods = moods.Select(name => OldGame.Get(name, "FriendlyName") as string ?? "").ToList(), Mood = mood, WhyNoMood = "", Changed = changed };
    }

    private static object? SceneManager() => OldGame.Static("RecRoomSceneManager", "get_IsInitialized") is true ? OldGame.Static("RecRoomSceneManager", "get_Instance") : null;

    private static (IReadOnlyList<object> All, int Now) Moods(OldModel model, object scene)
    {
        if (!model.Is("RoomMoodSettingsEnabled") || OldGame.Get(scene, "SceneMoodSettings") is not { } settings) return (Array.Empty<object>(), -1);
        var all = OldGame.Items(OldGame.Get(settings, "availableMoods")).ToList();
        var now = OldGame.Get(settings, "CurrentMood") is { } current ? all.FindIndex(one => WatchUi.Same(one, current)) : -1;
        return (all, now);
    }

    /// <summary>What was changed in another room, or before it loaded anew, is gone.</summary>
    private static void ForgetTouched()
    {
        var now = InstanceId();
        if (now == _touchedIn) return;
        _touchedIn = now;
        Touched.Clear();
    }

    public void SetSubroom(string id, string subroom, OldRoomSettingsSubroomSwitch what, bool on, bool stopGame, Action<string?> done) => Attempt(done, () =>
    {
        var part = Number(subroom);
        if (what == OldRoomSettingsSubroomSwitch.Entry)
        {
            Ask(OldGame.Static("IBEOONPEELF", "OAINKEAFPGE", _id, part, on ? 1 : 0)!, () => IsEntry(Part(part)) == on, done);
            return;
        }
        if (part != Subroom()) { done(ComeIn); return; }
        if (what == OldRoomSettingsSubroomSwitch.NoGriefing) { AfterGame(stopGame, done, () => SetNoGriefing(on, done)); return; }
        var (_, reads, changes) = SceneSwitches.First(one => one.What == what);
        var model = Scene();
        var was = model.Is(reads);
        if (was == on) { done(null); return; }
        ForgetTouched();
        Touched.TryAdd(reads, was);
        Wait(new() { Look = () => model.Is(reads) == on ? "" : null }, done);
        OldGame.Call(model.It, changes);
    });

    /// <summary>Its question leads to the game's dialog for saving, so this
    /// does both steps by itself.</summary>
    private void SetNoGriefing(bool on, Action<string?> done)
    {
        Turn(on);
        Save(problem =>
        {
            if (problem is not null) Or("undoing a setting", 0, () => { Turn(!on); return 0; });
            Again();
            done(problem);
        }, "The room wasn't saved.");

        static void Turn(bool to) => OldGame.Set(OldGame.Get(SceneManager() ?? throw new InvalidOperationException("no scene is loaded"), "CircuitsV2Settings")
            ?? throw new InvalidOperationException("the scene has no circuits"), "RemoveGriefableChips", to);
    }

    public void SetMood(string id, string subroom, int mood) => Attempt(_ => { }, () =>
    {
        if (Number(subroom) != Subroom() || SceneManager() is not { } scene) return;
        var model = Scene();
        var (all, now) = Moods(model, scene);
        if (mood < 0 || mood >= all.Count) return;
        ForgetTouched();
        Touched.TryAdd("mood", now);
        OldGame.Call(model.It, "TrySetSubroomMood", all[mood]);
        _subrooms.Again();
    });

    public void Apply(string id, string subroom, OldRoomSettingsChanges changes, bool stopGame, Action<string?> done) => Attempt(done, () =>
    {
        var part = Number(subroom);
        var scene = part == Subroom() && Subrooms(id)?.FirstOrDefault(one => one.Id == subroom)?.Changed == true;
        if (scene) AfterGame(stopGame, done, PublicSave);
        else PublicSave();

        void PublicSave()
        {
            if (changes.PublicSave is not { } save) { NameAndPlayers(null); return; }
            Ask(OldGame.Static("IBEOONPEELF", "JENJAPOJHAH", _id, part, Number(save))!, null, problem =>
            {
                _models.Forget(SavesName(part));
                NameAndPlayers(problem);
            });
        }

        void NameAndPlayers(string? problem)
        {
            if (problem is not null || changes.Name is null && changes.Capacity is null) { Scene(problem); return; }
            Attempt(done, () =>
            {
                var now = Part(part);
                var (name, players) = (changes.Name ?? Words(now, "PBPGPHMFGHP"), changes.Capacity ?? Capacity(now));
                Ask(OldGame.Static("IBEOONPEELF", "FHEILDLKCCC", _id, part, name, OldGame.Call(now, "DPBLLFOLCEA"), players)!,
                    () => Part(part) is var it && Words(it, "PBPGPHMFGHP") == name && Capacity(it) == players, Scene);
            });
        }

        void Scene(string? problem)
        {
            if (problem is null && scene) Save(done, "What you changed in the subroom wasn't saved.");
            else done(problem);
        }
    });

    public void GoTo(string id, string subroom, Action<string?> done) => Attempt(done, () =>
    {
        var model = Scene();
        var (part, before, asked) = (Part(Number(subroom)), InstanceId(), false);
        Wait(new()
        {
            Late = "You couldn't get there. Try again in a moment.",
            Look = () =>
            {
                if (InstanceId() is not 0 and var now && now != before) return "";
                if (asked || !model.Ready) return null;
                asked = true;
                OldGame.Call(model.It, "TryGoToSubroom", part);
                return null;
            },
        }, done, 40);
    });

    public void AddSubroom(string id, string name, Action<string?> done) => Attempt(done, () =>
        Ask(OldGame.Static("IBEOONPEELF", "CMHBCOIBDME", _id, name)!, () => Subrooms(Details()).Any(part => Words(part, "PBPGPHMFGHP") == name), done));

    public void CopySubroom(string id, string subroom, Action<string?> done) => Attempt(done, () =>
    {
        var before = Subrooms(Details()).Count();
        Ask(OldGame.Static("IBEOONPEELF", "EGELAAOCFCE", _id, Number(subroom))!, () => Subrooms(Details()).Count() > before, done);
    });

    public void DeleteSubroom(string id, string subroom, Action<string?> done) => Attempt(done, () =>
    {
        var part = Number(subroom);
        // The game takes whoever is in it to the first one that's left.
        var next = part != Subroom() ? null : Subrooms(Details()).Where(one => SubroomId(one) != part).OrderByDescending(IsEntry).FirstOrDefault();
        var model = next is null ? null : Scene();
        Ask(OldGame.Static("IBEOONPEELF", "HGNGMIMJFJL", _id, part)!, () => Subrooms(Details()).All(one => SubroomId(one) != part), problem =>
        {
            if (problem is null && model is { Alive: true }) Or("leaving a deleted subroom", 0, () => { OldGame.Call(model.It, "TryGoToSubroom", next); return 0; });
            done(problem);
        });
    });

    public IReadOnlyList<OldRoomSettingsRoom>? RoomsToMoveTo(string id)
    {
        At(id);
        const string list = nameof(OldRoomSettingsList.Rooms);
        return _targets ??= Listing<IReadOnlyList<OldRoomSettingsRoom>>(list, () =>
        {
            if (_targetsAsked is null) (_targetsAsked, _targetsAt) = (new(OldGame.Static("IBEOONPEELF", "OMFEPJHBKBC")!), Now);
            if (!_targetsAsked.Done && Now - _targetsAt < 20) return null;
            var mine = _targetsAsked.As(OldGame.ListOf(OldGame.Type("NEMINAEBALC"), "IReadOnlyList"));
            if (mine is null) { _broken.Add(list); return null; }
            var rooms = OldGame.Items(mine).Where(room => RoomId(room) != _id && !On(room, "MNCCCJKJIPD") && !On(room, "EMEGFDGMCAP"))
                .Select(room => new OldRoomSettingsRoom($"{RoomId(room)}", Words(room, "PBPGPHMFGHP").TrimStart('^'), Image(room, "LBODOGDPCIG"))).ToList();
            if (_told.Add(list)) Mod.Log.Msg($"[menus] room settings: rooms to move to: {rooms.Count}, {Now - _targetsAt:0.0} s after asking");
            return rooms;
        });
    }

    public void MoveSubroom(string id, string subroom, string toRoom, Action<string?> done) => Attempt(done, () =>
    {
        var part = Number(subroom);
        var (inside, last) = (part == Subroom(), Subrooms(Details()).Count() == 1);
        var to = OldGame.Some(typeof(long), Number(toRoom));
        var answer = OldGame.Static("IBEOONPEELF", "MGGALMIAMBG", _id, part, to)!;
        Ask(answer, last ? null : () => Subrooms(Details()).All(one => SubroomId(one) != part), problem =>
        {
            // The scene stays where it is; only the room around it is another.
            if (problem is null && inside) Or("following a moved subroom", 0, () =>
            {
                var room = new OldAnswer(answer).As(OldGame.Type("FGCPNAACHIK")) ?? throw new InvalidOperationException("the new room wasn't told");
                var loader = Loader();
                var now = OldGame.Call(OldGame.Call(loader, "OENBJBLADJF") ?? throw new InvalidOperationException("no room is loaded"), "ABKECNLABLB");
                var wanted = OldGame.Static("NCKFKEBPOME", "GIIJNHJIEPO", now, room);
                OldGame.Call(OldGame.Call(OldGame.Call(loader, "KMIKCAIGKFK")!, "CKIGHCLECPI", wanted)!, "DKHNFADPJBB");
                return 0;
            });
            done(problem);
        });
    });

    /// <summary>What loads rooms. The game keeps its services in a container,
    /// by their interface.</summary>
    private static object Loader()
    {
        var container = OldGame.Static("GOBKBBJHBCO", "OICLHHKAKJL")!;
        var find = container.GetType().GetMethods().First(m => m.Name == "HEJAGBNBHFE" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
        return find.MakeGenericMethod(OldGame.Type("BMDJCKFDFNK")).Invoke(container, new object?[] { null }) ?? throw new InvalidOperationException("nothing loads rooms");
    }

    // ── Saves ──

    public void Look(string id, string subroom)
    {
        if (!long.TryParse(subroom, out var part) || part == _looked) return;
        _looked = part;
        _saves = new(ListSeconds);
        _broken.Remove($"{OldRoomSettingsList.Saves}");
        _subrooms.Again();
    }

    private static string SavesName(long subroom) => $"Saves {subroom}";
    private OldModel SavesOf(long subroom) => _models.Need(SavesName(subroom), "AGUI.StackedUI.Dialog.LoadRoomSaveModel", it => OldGame.Call(it, "Set", _id, subroom));

    public IReadOnlyList<OldRoomSettingsSave>? Saves(string id, string subroom)
    {
        At(id);
        Look(id, subroom);
        return _saves.Get(Now, () => Listing<IReadOnlyList<OldRoomSettingsSave>>($"{OldRoomSettingsList.Saves}", () =>
        {
            var model = SavesOf(_looked);
            if (!model.Ready) return null;
            var saves = OldGame.Items(model.Get("RoomSaves")).ToList();
            Tell("saves", $"{saves.Count}", model);
            return saves.Select((save, i) =>
            {
                var by = OldGame.Maybe(OldGame.Call(save, "CLDNLDPAOPJ")) is long who ? OldPlayers.Find(who)?.Name ?? "…" : "the game";
                var comment = Words(save, "MNALFFFBMOP");
                return new OldRoomSettingsSave($"{Long(OldGame.Call(save, "GHNIHAGABMB"))}", Clock(OldGame.Time(OldGame.Call(save, "KNFOANAFIFN"))),
                    comment.Length > 0 ? $"By {by}: {comment}" : $"By {by}", OldGame.Call(model.It, "IsValidRoomSave", i) is true);
            }).ToList();
        }));
    }

    private static string Clock(DateTime? time) => time is { } at ? at.ToString("h:mm tt 'on' M/d/yyyy", CultureInfo.InvariantCulture) : "";

    // ── Photos of the room, for its loading screen ──

    public IReadOnlyList<string>? Photos(string id)
    {
        At(id);
        const string list = nameof(OldRoomSettingsList.Photos);
        return Listing<IReadOnlyList<string>>(list, () =>
        {
            if (_photosAsked is null && _wantPhotos && _morePhotos)
            {
                const int newest = 0, everyones = 1;
                _photosAsked = new(OldGame.Static("KLJOGJHBONK", "GDOJILIOCMJ", _id, newest, everyones, Amount(_photos.Count), Amount(PhotosAtOnce))!);
                (_wantPhotos, _photosAt) = (false, Now);
            }
            if (_photosAsked is { } asked && (asked.Done || Now - _photosAt > 20))
            {
                _photosAsked = null;
                if (asked.As(OldGame.ListOf(OldGame.Type("KLJOGJHBONK+ICOFKEGOGOD"))) is not { } came)
                {
                    _morePhotos = false;
                    if (_photos.Count == 0) { _broken.Add(list); return null; }
                    return _photos;
                }
                var photos = OldGame.Items(came).ToList();
                _morePhotos = photos.Count >= PhotosAtOnce;
                foreach (var photo in photos)
                    if (Image(photo, "LBODOGDPCIG") is { } name && !_photos.Contains(name)) _photos.Add(name);
                if (_told.Add(list)) Mod.Log.Msg($"[menus] room settings: photos: {photos.Count}, {Now - _photosAt:0.0} s after asking");
            }
            return _photos.Count == 0 && _morePhotos ? null : _photos.Where(name => !OldPhotosGame.Deleted.Contains(name)).ToList();
        });

        static object Amount(int number) => OldGame.Some(typeof(int), number);
    }

    public bool HasMorePhotos(string id) => _morePhotos;
    public void MorePhotos(string id) => _wantPhotos = true;

    // ── The creator, and the end of the room ──

    public IReadOnlyList<OldRoomSettingsPerson>? CoOwners(string id) => Listing<IReadOnlyList<OldRoomSettingsPerson>>("co-owners", () =>
    {
        if (_models.Known("Room") is not { Ready: true }) return null;
        var ids = OldGame.Items(OldGame.Call(Details(), "AJPDJFIDPKC")).Where(one => Whole(OldGame.Call(one, "ELKGDPOBLNN")) == CoOwner)
            .Select(one => Long(OldGame.Call(one, "ADDIBBGJMJO"))).Where(who => who != OldPlayers.Me);
        // One whose name isn't there yet can't be confirmed by name.
        return ids.Select(who => OldPlayers.Find(who)).OfType<OldPlayer>().Select(who => new OldRoomSettingsPerson($"{who.Id}", who.Name, who.Picture)).ToList();
    });

    public void SetCreator(string id, string person, Action<string?> done) => Attempt(done, () =>
    {
        var who = Number(person);
        Ask(OldGame.Static("IBEOONPEELF", "PANOIHLBGDO", _id, (int)who)!, () => Long(OldGame.Call(Details(), "DPJMMBLGKGF")) == who, done);
    });

    public void Delete(string id, Action<string?> done) => Attempt(done, () =>
        OldWaiting.Then(_ui, new OldAnswer(OldGame.Static("IBEOONPEELF", "FPDBNHOHIAO", _id)!), answer => done(answer is { Failed: false } ? null : Why(answer))));

    // ── Cloud variables ──

    public OldRoomSettingsCloud? Cloud(string id)
    {
        At(id);
        return _cloud.Get(Now, () => Listing<OldRoomSettingsCloud>($"{OldRoomSettingsList.Cloud}", () =>
        {
            var model = _models.Need("Cloud", "CircuitsV2.Utilities.CloudDataLedgerModel", it => OldGame.Call(it, "PDBBEIEPIPF"));
            if (!model.Ready) return null;
            var all = Variables(model).ToList();
            Tell("cloud variables", $"{all.Count}", model);
            return new(Whole(model.Get("MaxVariableCount")), all.Select(one => (Name: Words(one, "PBPGPHMFGHP"), One: one)).OrderBy(one => one.Name, StringComparer.OrdinalIgnoreCase)
                .Select(one => new OldRoomSettingsVariable(one.Name, one.Name, $"{OldGame.Call(one.One, "MCDNMDAGOHG")}".ToLowerInvariant(), OldGame.Call(one.One, "PJMFONEKMEL") is not true,
                    OldGame.Items(OldGame.Call(one.One, "IADPJMEIJHH")).Select(part => $"{Long(part)}").ToList())).ToList());
        }));
    }

    private static IEnumerable<object> Variables(OldModel model) => OldGame.Items(OldGame.Call(model.It, "PEDCIMGMMOL"));

    public void ResetVariable(string id, string variable, Action<string?> done)
    {
        // Nothing shows that it worked; a refusal comes at once.
        var asked = 0f;
        OnVariable(variable, "NJFAEKCOMEE", () => { if (asked == 0) asked = Now; return Now - asked > 1; }, done);
    }

    public void DeleteVariable(string id, string variable, Action<string?> done) =>
        OnVariable(variable, "HEJADPEDDLJ", () => _models.Known("Cloud") is not { } all || Variables(all).All(one => Words(one, "PBPGPHMFGHP") != variable), done);

    /// <param name="method">What the game's question leads to.</param>
    private void OnVariable(string variable, string method, Func<bool> shows, Action<string?> done) => Attempt(done, () =>
    {
        var name = "Variable " + variable;
        _models.Forget(name);
        var model = _models.Need(name, "CircuitsV2.Utilities.CloudDataLedgerEntryModel", it => OldGame.Call(it, "Set", variable));
        var (asked, again) = (false, 0f);
        Wait(new()
        {
            Late = "The game hasn't said whether that worked. Look again in a moment.",
            Look = () =>
            {
                if (asked)
                {
                    if (shows()) return "";
                    if (Now > again && _models.Known("Cloud") is { } all) { again = Now + 2; OldGame.Call(all.It, "PDBBEIEPIPF"); }
                    return null;
                }
                if (!model.Ready) return model.Failed ? Trouble : null;
                var me = OldGame.As(OldGame.Static("MPNLCKJPJHL", "HCJDNKILOHB") ?? throw new InvalidOperationException("I'm nobody here"), "CPHBKIKDFMP");
                var may = OldGame.Call(model.Get("AJKJGDPJDEJ")!, "HJAKCCPJPBC", me);
                if (OldGame.Static("MFEMMGNOBIN", "DKONPHOJCLK", may) is not true)
                    return Or("why not a variable", "", () => OldGame.Call(model.Get("JEKLJEALGDB")!, "AFNDMMKICPM", may) as string ?? "") is { Length: > 0 } why ? why : "You're not allowed to do that.";
                (asked, again) = (true, Now + 1);
                OldGame.Call(model.It, method);
                return null;
            },
        }, problem =>
        {
            _models.Forget(name);
            _cloud.Again();
            done(problem);
        });
    });

    // ── Small things ──

    /// <summary>A mistake in one list costs that list.</summary>
    private T? Listing<T>(string list, Func<T?> read) where T : class
    {
        if (_broken.Contains(list)) return null;
        var worked = false;
        var value = Or(list, null, () => { var it = read(); worked = true; return it; });
        if (!worked) _broken.Add(list);
        return value;
    }

    private static long Number(string id) => long.Parse(id, CultureInfo.InvariantCulture);
    private static int Whole(object? number) => Convert.ToInt32(OldGame.Plain(number) ?? 0);
    private static long Long(object? number) => Convert.ToInt64(OldGame.Plain(number) ?? 0L);
    private static string Words(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) as string ?? "";
    private static string? Image(object it, string getter) => Words(it, getter) is { Length: > 0 } name ? name : null;
    private static string[] Texts(object? list) => OldGame.Items(list).OfType<string>().Where(text => text.Length > 0).ToArray();

    /// <summary>Once per room and list, for the log. No names in there.</summary>
    private void Tell(string what, string came, OldModel by)
    {
        if (_told.Add(what)) Mod.Log.Msg($"[menus] room settings: {what}: {came}, {by.Age:0.0} s after asking");
    }
}
