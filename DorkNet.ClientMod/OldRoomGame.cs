// This Room and Room Details, from the game's own models.
//
// RoomModel is what the new page is made of: it loads one room, knows who may
// do what and does what the buttons do. It was made to ask in dialogs of the
// new watch, which aren't here; where it would, our menu has asked already and
// the method behind the dialog is called.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;

namespace DorkNet.ClientMod;

internal sealed class OldRoomGame : IOldRoomData
{
    private const string Trouble = "That didn't work. Try again in a moment.", From = "RoomDetails";
    private const float Patience = 12, ListSeconds = 5, LookSeconds = 0.25f;
    private const int Host = 10, Moderator = 20, CoOwner = 30, TemporaryCoOwner = 31, PhotosAtOnce = 40;

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly HashSet<string> _told = new(), _broken = new();
    private readonly Dictionary<string, OldReading<IReadOnlyList<Raw>>> _raw = new();
    private readonly Dictionary<string, OldReading<IReadOnlyList<OldRoomEntry>>> _named = new();
    private readonly Dictionary<(bool Newest, bool OnlyMe), Roll> _rolls = new();
    private OldReading<OldRoom> _room = new();
    private OldReading<OldRoomPlay> _play = new();
    private OldReading<OldRoomSaves> _saves = new(2);
    private IReadOnlyList<object> _kept = Array.Empty<object>(); // the saves as the game has them, in the order shown

    private long _id, _here;
    private float _since, _nextHere, _nextLook;
    private string? _problem;
    private bool? _royale;
    private (bool Game, bool Golf, bool Bowling)? _has;
    private Doing? _doing;
    private Action<string?>? _hears; // whoever pressed last gets the game's messages

    /// <summary>One line of a list before the names of the players are there.</summary>
    /// <param name="Who">Whose name and picture it takes, or who made it.</param>
    private sealed record Raw(string Id, string Name, string? Picture, string Detail, long Who = 0);

    /// <summary>The photos of the room in one order; more come when asked.</summary>
    private sealed class Roll
    {
        public readonly List<(string Name, long Taker, int Cheers)> Photos = new();
        public readonly OldReading<IReadOnlyList<OldRoomPhoto>> Shown = new();
        public OldAnswer? Asked;
        public float AskedAt;
        public bool More = true, Wanted = true, Failed;
    }

    /// <summary>Something that was asked for and isn't done yet.</summary>
    private sealed class Doing
    {
        /// <summary>Null while it isn't done, "" once it is, or what went wrong.</summary>
        public Func<string?>? Look;
        /// <summary>How the game's message starts when it worked.</summary>
        public string Good = "";
        public float Until;
        public string Late = Trouble, Gone = "";
        public Action<string?> Done = _ => { };
        public string? Said;
        public float SaidAt;
    }

    private OldRoomGame(OldWatchUi ui)
    {
        _ui = ui;
        _models = new(ui, Heard);
    }

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register() => OldMenusInGame.Add("room", ui => new OldRoomMenu(new OldRoomGame(ui)));

    private float Now => Plex.Now(_ui);

    // ── The room ──

    public OldRoom? Room(string id)
    {
        At(id);
        Look();
        return _id == 0 ? null : _room.Get(Now, Read);
    }

    public string? Problem(string id)
    {
        At(id);
        return _id == 0 && Now - _since > 8 ? "You're not in a room right now." : _problem;
    }

    public void Reload(string id) => Forget();

    public void Close()
    {
        // The game's list of subrooms covers our page and then goes on with our model.
        if (!_choosing) _models.Drop();
        _choosing = false;
        _kept = Array.Empty<object>();
        // What was read stays, so the page isn't empty when it's back on show.
        _room.Again();
        _saves = new(2);
        if (_doing is not { } doing) return;
        _doing = null;
        doing.Done(doing.Gone);
    }

    public bool Leads(string menu) => menu is not ("room-settings" or "room-shop" or "report" or "photos") || OldMenusInGame.Has(menu);

    private void At(string id)
    {
        if (!long.TryParse(id, out var to))
        {
            if (Now >= _nextHere)
            {
                _nextHere = Now + 0.5f;
                _here = Or("where I am", 0L, () => Here() is { } room ? Long(OldGame.Call(room, "JDMFAGDAABC")) : 0);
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
        _raw.Clear();
        _named.Clear();
        _rolls.Clear();
        (_room, _play, _saves) = (new(), new(), new(2));
        _kept = Array.Empty<object>();
        (_problem, _royale, _has, _hears, _since) = (null, null, null, null, Now);
        if (_doing is not { } doing) return;
        _doing = null;
        doing.Done(doing.Gone);
    }

    private static object? Here() => OldGame.Static("RecNet.Matchmaking", "PLJAKMDEAEG");
    private static object? Instance() => OldGame.Static("RecNet.Matchmaking", "JHCBBGAFJEB");
    private static long InstanceId() => Instance() is { } here ? Long(OldGame.Call(here, "BENNFKJBEPG")) : 0;

    private OldModel Model() => _models.Need("Room", "RRUI.Data.RoomModel", it =>
    {
        // Its Set wants an empty Nullable, which can't be handed over. This is
        // what that does.
        OldGame.Set(it, "JJLMFNAIAED", _id);
        OldGame.Set(it, "PDDFNPJMPFD", true); // everything about it, not only what a card shows
        OldGame.Set(it, "showSaveLoadFeedback", true);
        CameFromHere(it);
        OldGame.Call(it, "LNPEMMMGCPC");
    });

    /// <summary>Going to a room tells the server where one came from. A new
    /// model doesn't know, and looks for the new watch to find out, which
    /// isn't there. All zero means "not said".</summary>
    private static void CameFromHere(object model)
    {
        const int size = 64;
        var it = ClientMod.Game.Pointer(model);
        var type = IL2CPP.il2cpp_object_get_class(it);
        var (from, next) = (Offset("<KIKJDPJBOEN>k__BackingField"), Offset("PDDFNPJMPFD"));
        if (next - from != size + 8) throw new InvalidOperationException($"where one came from takes {next - from} bytes");
        Marshal.WriteByte(it + from + size, 1); // it has a value

        int Offset(string name) => IL2CPP.il2cpp_class_get_field_from_name(type, name) is var field && field != IntPtr.Zero
            ? (int)IL2CPP.il2cpp_field_get_offset(field) : throw new MissingFieldException($"RoomModel has no {name}");
    }

    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("room: " + what, otherwise, read);

    private OldRoom? Read()
    {
        var model = Model();
        if (!model.Ready || model.Get("RoomDetails") is not { } details)
        {
            if (model.Failed || model.Late && model.Ready) _problem = "This room couldn't be loaded. It may be private, or you're offline.";
            return null;
        }
        _problem = null;
        Tell("the room", "loaded", model);

        var stats = OldGame.Call(details, "NHNPKMPKNGE");
        var role = Role(details);
        var here = model.Is("RoomIsLocal");
        var published = Whole(OldGame.Call(details, "DPBLLFOLCEA")) == 1;
        var dorm = OldGame.Plain(OldGame.Call(details, "EMEGFDGMCAP")) is true;
        var studio = Or("made in Studio", false, () => model.Is("IsRoomLinkedToRecRoomStudio"));
        var creatorId = Long(OldGame.Call(details, "DPJMMBLGKGF"));
        var creator = OldPlayers.Find(creatorId);
        var fans = Creator(creatorId);
        var likes = model.Get("UserInteractionDetails");
        var walks = Or("walking", false, () => model.Is("JoiningRequiresSwitchToWalk"));
        // Hidden also where the game doesn't allow it; not only because a game
        // is running, which our menu can stop.
        var mayKeep = here && role >= CoOwner && Or("may keep", false, () => OldGame.Call(model.It, "CalculateShouldHideSaveRestoreButtons") is false);
        return new()
        {
            Id = $"{_id}",
            Name = Words(details, "PBPGPHMFGHP").TrimStart('^'),
            Description = Words(details, "MNALFFFBMOP"),
            Picture = Image(details, "LBODOGDPCIG"),
            Subroom = here ? Or("subroom", "", () => Subroom(details) is { } part ? Words(part, "PBPGPHMFGHP") : "") : "",
            Tags = Or("tags", Array.Empty<string>(), () => Texts(OldGame.Call(details, "OAFEIGOEJEK"))),
            OwnTags = Or("own tags", Array.Empty<string>(), () => OwnTags(details)),
            Visits = stats is null ? 0 : Long(OldGame.Call(stats, "NDMBGBLHFFO")),
            Cheers = stats is null ? 0 : Long(OldGame.Call(stats, "DIOBGJLKJKI")),
            Favorites = stats is null ? 0 : Long(OldGame.Call(stats, "OEFFHAACLGP")),
            Capacity = Or("capacity", 0, () => Whole(OldGame.Call(model.It, "GetRoomDisplayCapacity"))),

            Creator = new($"{creatorId}", creator?.Name ?? "", creator?.Picture),
            Subscribers = fans is null ? 0 : Or("subscribers", 0L, () => OldGame.Maybe(fans.Get("SubscriberCount")) as long? ?? 0),
            Subscribed = fans?.Is("IsLocalSubscribedTo") == true,
            MaySubscribe = fans is not null,

            IsHere = here,
            IsHerePrivately = here && model.Is("RoomInstanceIsPrivate"),
            IsDorm = dorm,
            IsRecRoyale = here && Royale(),
            IsPublished = published,
            IsMadeInStudio = studio,

            Warnings = (OldRoomWarning)Or("warnings", 0, () => Whole(OldGame.Call(details, "JIMMCADBCLM"))),
            WarningNote = Or("creator's note", "", () => Words(details, "ECMJBEJMAFI")),
            ListensToVoice = Or("voice", false, () => model.Is("RoomIsVoiceModerated")),
            SwitchesToWalking = walks,
            WhyNot = here ? "" : Or("why not", "", () => WhyNot(model, walks)),
            ForMembers = Or("members", false, () => model.Is("HasRRPlusRoomRestriction")),

            Cheered = likes is not null && OldGame.Call(likes, "JCEKCAKAKFK") is true,
            Favorited = likes is not null && OldGame.Call(likes, "NPPHKEKBLGL") is true,
            MayCheer = likes is not null && Or("may cheer", false, () => OldGame.Call(model.It, "CanCheer") is true),
            MayFavorite = likes is not null && Or("may favorite", false, () => OldGame.Call(model.It, "CanFavorite") is true),
            MayReport = role < CoOwner,
            MayCopy = !studio && Or("may copy", false, () => model.Is("CanCopyRoom")),
            MayEdit = role >= CoOwner,
            MaySave = mayKeep && Or("may save", false, () => model.Is("CanSaveRoom") || Running()),
            MayRestore = mayKeep && !studio,
            MaySeeSettings = role >= Host,
            MaySetPermissions = here && Or("permissions", false, () => model.Is("CanChangeRoomPermissions")),
            MaySetRoles = here && Or("roles", false, () => model.Is("CanChangeGameRoles")),
            MaySeeInstances = Or("instances", false, () => model.Is("CanBrowseRoomInstances")),
            MaySeeComments = Or("comments", false, () => model.Is("CanViewRoomComments")),
            MayChooseSubroom = Or("subrooms", false, () => model.Is("CanChooseSubroom")),
            HasNewerSave = published && role >= CoOwner && !dorm && !here && Or("newer save", false, () => Newest(details) is not null),
            MayShare = Or("may share", false, () => OldGame.Call(model.It, "CanShareRoom") is true),
            MayMeetUp = here && Or("may meet", false, () => OldGame.Call(model.It, "CanCreateMeetupCodeForRoom") is true),
            HasShop = OldMenusInGame.Has("room-shop"), // which says so if there is nothing in it
            ShowsPhotos = Or("may see photos", true, () => OldGame.Static("JELENGCOCLA", "BIPMIENEACF") is true),
            ShowsSimilar = Or("similar", false, () => model.Is("CanShowSimilarRooms")),
            Gallery = Or("gallery", Array.Empty<string>(), () => Texts(model.Get("RoomImageNames"))),
            FriendsHere = Or<IReadOnlyList<OldRoomEntry>>("friends", Array.Empty<OldRoomEntry>(), () => OldGame.Items(model.Get("FriendsInRoomAccountIds"))
                .Select(friend => OldPlayers.Find(Long(friend))).OfType<OldPlayer>().Select(friend => new OldRoomEntry($"{friend.Id}", friend.Name, friend.Picture)).ToList()),
            Event = here ? Or("event", null, Event) : null,
        };
    }

    private static string WhyNot(OldModel model, bool walks)
    {
        if (walks || model.Get("CanLocalPlayerJoinRoom") is { } may && OldGame.Call(may, "GADGPGENCLP") is true) return "";
        if (model.Get("HasSufficientVersion") is false) return "This room needs a newer version of the game.";
        return model.Text("CanLocalPlayerJoinRoomText") is { Length: > 0 } why && why != "None" ? why.Replace('\n', ' ') : "You can't go to this room.";
    }

    private static int Role(object details) => Whole(OldGame.Call(details, "BIBIBNPPPFN"));

    private static string[] OwnTags(object details) => Texts(OldGame.Call(details, "CPIGJBCPCLE"));

    /// <summary>The part of the room I'm in.</summary>
    private static object? Subroom(object details)
    {
        if (Instance() is not { } instance) return null;
        var id = Long(OldGame.Call(instance, "HBLMFIADMCD"));
        return Subrooms(details).FirstOrDefault(part => SubroomId(part) == id);
    }

    private static IEnumerable<object> Subrooms(object details) => OldGame.Items(OldGame.Call(details, "LPNBJIBJJKF"));
    private static long SubroomId(object part) => Long(OldGame.Call(part, "HBLMFIADMCD"));

    /// <summary>The creator's subscribers; null for myself, and while loading.</summary>
    private OldModel? Creator(long id) => id <= 0 || id == OldPlayers.Me ? null : Or("creator", null, () =>
    {
        var model = _models.Need("Creator", "RRUI.Data.AccountModel", it =>
            OldGame.Call(it, "Set", (int)id, false, false, false, true, false, false, false, false, false, false, false)); // only the subscribers
        return model.Ready ? model : null;
    });

    /// <summary>Whether the watch has a page of its own for this room.</summary>
    private bool Royale() => _royale ??= Or("page of its own", false, () =>
        _ui.AnyWatch() is { } watch && OldGame.Get(OldMenusInGame.Flow(watch, "ThisRoomWatchUIFlow"), "CanShowRoomSpecificSubscreen") is true);

    private OldRoomEntry? Event()
    {
        if (Instance() is not { } here || Long(OldGame.Call(here, "OHEHFPJMOFI")) is not (> 0 and var id)) return null;
        var known = Raws("events")?.FirstOrDefault(one => one.Id == $"{id}");
        return new($"{id}", known?.Name ?? "", known?.Picture);
    }

    // ── Doing something ──

    /// <summary>A message of the game's. It often comes just before the room
    /// shows what changed, so that is given a moment.</summary>
    private void Heard(string text)
    {
        if (_doing is not { } doing) { _hears?.Invoke(text); return; }
        if (doing.Good.Length > 0 && text.StartsWith(doing.Good, StringComparison.OrdinalIgnoreCase)) Finish(doing, null);
        else (doing.Said, doing.SaidAt) = (text, Now);
    }

    private void Finish(Doing doing, string? problem)
    {
        _doing = null;
        _room.Again();
        doing.Done(problem);
    }

    private void Wait(Doing doing, Action<string?> done, float seconds = Patience)
    {
        // Only a quick thing such as a cheer can still be going on here.
        doing.Done = done;
        doing.Until = Now + seconds;
        (_doing, _hears) = (doing, done);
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
            state = Trouble;
        }
        if (state is not null) Finish(doing, state.Length == 0 ? null : state);
        else if (doing.Said is { } said && (doing.Look is null || Now > doing.SaidAt + 1.5f)) Finish(doing, said);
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
        Mod.Log.Warning($"[menus] room: a button failed: {ex.GetType().Name}: {ex.Message}");
    }

    /// <summary>For the server's answer; the room is read anew after it.</summary>
    private void Ask(object promise, Action<string?> done) => OldWaiting.Then(_ui, new OldAnswer(promise), answer =>
    {
        var worked = answer is { Failed: false };
        if (worked && _models.Known("Room") is { } model) Attempt(_ => { }, () => OldGame.Call(model.It, "LNPEMMMGCPC"));
        _room.Again();
        done(worked ? null : answer?.Problem is { Length: > 0 } why ? why : Trouble);
    });

    private object Details() => Model().Get("RoomDetails") ?? throw new InvalidOperationException("the room isn't loaded");

    // ── Going there ──

    public void GoTo(string id, bool alone, bool latest, bool comfort, Action<string?> done) => Attempt(done, () =>
    {
        const string late = "You couldn't get there. Try again in a moment.";
        var model = Model();
        if (model.Is("JoiningRequiresSwitchToWalk"))
        {
            OldGame.Set(model.It, "ComfortModeToggle", comfort);
            OldGame.Call(model.It, "UpdateComfortModeEnabled");
        }
        var (before, asked, over) = (InstanceId(), false, 0f);
        Wait(new()
        {
            Late = late,
            Look = () =>
            {
                if (InstanceId() is not 0 and var now && now != before) return "";
                if (model.Is("HasActiveRoomJoinRequest")) { (asked, over) = (true, 0); return null; }
                if (!asked) return null;
                // It's also over just before the new room starts to load.
                if (over == 0) over = Now;
                return Now - over > 4 ? late : null;
            },
        }, done, 40);
        if (latest && Newest(Details()) is { } newest)
        {
            // Our menu showed them; without this the game asks once more.
            Or("accept warnings", 0, () =>
            {
                OldGame.Static("SessionManager", "ForceAcceptRoomWarnings", Details());
                return 0;
            });
            OldGame.Call(model.It, "JFGJHBDHPHN", alone, newest.Subroom, newest.Save);
        }
        else OldGame.Call(model.It, "KOFCPMGHMMK", alone, true); // after its questions; true: don't ask for the subroom
    });

    /// <summary>The latest save an owner could load, if it isn't what everyone
    /// else gets already. The game looks at the first public subroom.</summary>
    private (object Subroom, object Save)? Newest(object details)
    {
        if (Subrooms(details).FirstOrDefault(part => Whole(OldGame.Call(part, "DPBLLFOLCEA")) == 1) is not { } first) return null;
        if (SavesOf(SubroomId(first)) is not { Ready: true } model) return null;
        var saves = OldGame.Items(model.Get("RoomSaves")).ToList();
        var at = Enumerable.Range(0, saves.Count).FirstOrDefault(i => OldGame.Call(model.It, "IsValidRoomSave", i) is true, -1);
        return at < 0 || OldGame.Call(saves[at], "EEELFOIIPIC", first) is true ? null : (first, saves[at]);
    }

    public void ChooseSubroom(string id, bool alone) => Attempt(_ => { }, () =>
    {
        OldGame.Call(Model().It, "KOFCPMGHMMK", alone, false);
        _choosing = true;
    });

    private bool _choosing;

    public void OpenPage(OldRoomPage page, string id) => Attempt(_ => { }, () =>
    {
        const int fromThisRoom = 60;
        if (_ui.AnyWatch() is not { } watch) return;
        switch (page)
        {
            case OldRoomPage.Comments:
                var comments = OldMenusInGame.Flow(watch, "AGUI.StackedUI.RoomCommentsScreen");
                OldGame.Call(watch, "PushFlow", comments, null);
                OldGame.Call(comments, "ShowForRoom", _id);
                break;
            case OldRoomPage.Instances: OldGame.Call(OldMenusInGame.Flow(watch, "AGUI.StackedUI.RoomInstanceBrowserScreen"), "ShowScreen", _id); break;
            case OldRoomPage.Scoreboard: OldGame.Call(OldMenusInGame.Flow(watch, "ThisRoomWatchUIFlow"), "ShowScoreboardSubscreen", _id, fromThisRoom); break;
            case OldRoomPage.RecRoyale: OldGame.Call(OldMenusInGame.Flow(watch, "ThisRoomWatchUIFlow"), "ShowLocalRoomSpecificSubscreen", _id, fromThisRoom); break;
        }
    });

    // ── Cheer, favorite, subscribe, share ──

    public void SetCheered(string id, bool on, Action<string?> done) => Like("ToggleIsCheered", "JCEKCAKAKFK", on, on ? "Cheered" : "Uncheered", done);
    public void SetFavorited(string id, bool on, Action<string?> done) => Like("ToggleIsFavorited", "NPPHKEKBLGL", on, on ? "Favorited" : "Unfavorited", done);

    private void Like(string toggle, string isOn, bool on, string good, Action<string?> done) => Attempt(done, () =>
    {
        var model = Model();
        bool Shows() => model.Get("UserInteractionDetails") is { } likes && OldGame.Call(likes, isOn) is true;
        if (Shows() == on) { done(null); return; }
        Wait(new() { Good = good, Look = () => Shows() == on ? "" : null }, done);
        OldGame.Call(model.It, toggle, From);
    });

    public void SetSubscribed(string account, bool on, Action<string?> done) => Attempt(done, () =>
    {
        if (Creator(long.Parse(account, CultureInfo.InvariantCulture)) is not { } model) { done(Trouble); return; }
        Wait(new() { Look = () => model.Is("IsLocalSubscribedTo") == on ? "" : null }, done);
        OldGame.Call(model.It, "ToggleIsSubscribed", From);
    });

    public void Share(string id, Action<string?> done) => Attempt(done, () => ShareAs(5, done));
    public void CreateMeetup(Action<string?> done) => Attempt(done, () => ShareAs(2, done));

    /// <summary>The game makes the link and copies it.</summary>
    /// <param name="kind">5 is a room, 2 a meetup in it.</param>
    private void ShareAs(int kind, Action<string?> done) =>
        Ask(OldGame.Call(OldGame.Static("RecRoom.Sharing.LinkManager", "get_Instance")!, "CreateAndShare", kind, false, Details())!, done);

    // ── Save and restore ──

    public void SaveRoom(bool stopGame, bool publish, Action<string?> done) => Attempt(done, () => AfterGame(stopGame, "The room wasn't saved, because you left this page.", done, () =>
    {
        // Inventions on trial have to be paid for or taken out first; the old
        // watch still has that question.
        var trial = OldGame.Call(OldGame.Static("RecRoom.Core.Creation.TrialInventionManager", "get_Instance")!, "PreSaveTrialInventionProcess")!;
        OldWaiting.Then(_ui, new OldAnswer(trial), answer => Attempt(done, () =>
        {
            if (answer is null) { done("The room wasn't saved. Try again in a moment."); return; }
            if (answer.Failed || OldGame.Unboxed(OldGame.Field(trial, "KGFIMLECODA")) is not true) { done("The room wasn't saved. There are inventions on trial in it."); return; }
            var model = Model();
            var studio = model.Is("IsRoomLinkedToRecRoomStudio");
            Wait(new() { Good = "Room saved", Late = "The game hasn't said whether the room was saved. Look at Restore for the latest save." }, problem =>
            {
                if (problem is null) (_saves, _kept) = (new(2), Array.Empty<object>());
                foreach (var part in _savesOf) _models.Forget(part); // they only learn of a new one when they load
                done(problem);
            }, 60);
            OldGame.Call(model.It, "JAKBLFBFMLN", studio ? "Send To Studio" : "", publish && !studio);
        }));
    }));

    private void AfterGame(bool stop, string gone, Action<string?> done, Action then)
    {
        if (!stop || !Running()) { then(); return; }
        if (!Model().Is("CanEndGame")) { done("You don't have permission to end this game."); return; }
        Wait(new() { Gone = gone, Late = "The game didn't stop. Try again when it's over.", Look = () => Running() ? null : "" },
            problem =>
            {
                if (problem is null) Attempt(done, then);
                else done(problem);
            }, 20);
        OldGame.Call(Model().It, "EndGame");
    }

    private readonly HashSet<string> _savesOf = new();

    private OldModel SavesOf(long subroom)
    {
        var name = $"Saves {subroom}";
        _savesOf.Add(name);
        return _models.Need(name, "AGUI.StackedUI.Dialog.LoadRoomSaveModel", it => OldGame.Call(it, "Set", _id, subroom));
    }

    public OldRoomSaves? Saves(string id)
    {
        At(id);
        return _saves.Get(Now, () => Listing<OldRoomSaves>("saves", () =>
        {
            if (Subroom(Details()) is not { } part) return null;
            var model = SavesOf(SubroomId(part));
            if (!model.Ready) return null;
            var saves = OldGame.Items(model.Get("RoomSaves")).ToList();
            Tell("saves", $"{saves.Count}", model);
            _kept = saves;
            var (one, other) = Or("loaded version", ("", ""), () => OldGame.Call(Loader(), "OENBJBLADJF") is { } loaded
                ? (Words(loaded, "PKBGCEOIBJM"), Words(loaded, "CNJHBNKJGKK")) : ("", ""));
            return new(saves.Count > 0 ? When(saves[0]) : "", Or("auto save", "", () => model.Get("AutoSaveRecord") is { } auto ? Clock(OldGame.Time(OldGame.Call(auto, "GCLJMJAIGKJ"))) : ""),
                saves.Select((save, i) => new OldRoomSave("#" + Long(OldGame.Call(save, "GHNIHAGABMB")), When(save),
                    OldGame.Maybe(OldGame.Call(save, "CLDNLDPAOPJ")) is long by ? OldPlayers.Find(by)?.Name ?? "…" : "the game",
                    one.Length > 0 && OldGame.Call(save, "NCPCCAJNEPI", one, other) is true, OldGame.Call(save, "EEELFOIIPIC", part) is true,
                    OldGame.Call(model.It, "IsValidRoomSave", i) is true)).ToList());
        }));

        static string When(object save) => Clock(OldGame.Time(OldGame.Call(save, "KNFOANAFIFN")));
    }

    private static string Clock(DateTime? time) => time is { } at ? at.ToString("h:mm tt 'on' M/d/yyyy", CultureInfo.InvariantCulture) : "";

    public void Restore(string id, int save, bool stopGame, Action<string?> done) => Attempt(done, () =>
    {
        // Held now: the list may load anew while the game stops.
        var chosen = save >= 0 && save < _kept.Count ? _kept[save] : null;
        var auto = save < 0 && Subroom(Details()) is { } part ? SavesOf(SubroomId(part)).Get("AutoSaveRecord") : null;
        if (chosen is null && auto is null) { done("This save isn't there any more."); return; }
        AfterGame(stopGame, "Nothing was restored, because you left this page.", done, () =>
        {
            var loader = Loader();
            object work;
            if (auto is not null) work = OldGame.Call(loader, "NHNCDIBJJHI", auto)!;
            else
            {
                var now = OldGame.Call(OldGame.Call(loader, "OENBJBLADJF") ?? throw new InvalidOperationException("no room is loaded"), "ABKECNLABLB");
                var wanted = OldGame.Static("NCKFKEBPOME", "JEFNIFOONHO", now, chosen);
                work = OldGame.Call(OldGame.Call(OldGame.Call(loader, "KMIKCAIGKFK")!, "CKIGHCLECPI", wanted)!, "DKHNFADPJBB")!;
            }
            Wait(new()
            {
                Late = "Restoring takes unusually long. The room changes once it's done.",
                Look = () =>
                {
                    const int good = 1, notAllowed = 11;
                    if (OldGame.Get(work, "IsCompleted") is not true) return null;
                    if (OldGame.Get(work, "IsFaulted") is true || OldGame.Get(work, "IsCanceled") is true || OldGame.Get(work, "Result") is not { } end) return Trouble;
                    var code = Whole(OldGame.Call(end, "MKDJAFJMMOL"));
                    if (_told.Add("restored")) Mod.Log.Msg($"[menus] room: restoring ended with {code}");
                    return code switch { good => "", notAllowed => "You're not allowed to do that.", _ => "The room couldn't be restored." };
                },
            }, done, 60);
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

    // ── Editing ──

    public void SetName(string id, string name, Action<string?> done) => Edit(done, "NameBackingField", name, "TryChangeRoomName", "PBPGPHMFGHP");
    public void SetDescription(string id, string text, Action<string?> done) => Edit(done, "DescriptionBackingField", text, "TryChangeRoomDescription", "MNALFFFBMOP");

    /// <summary>The model checks it and tells what's wrong with it.</summary>
    private void Edit(Action<string?> done, string field, string text, string change, string shows) => Attempt(done, () =>
    {
        var model = Model();
        if (Words(Details(), shows).TrimStart('^') == text) { done(null); return; }
        Wait(new() { Look = () => Words(Details(), shows).TrimStart('^') == text ? "" : null }, done);
        OldGame.Set(model.It, field, text);
        OldGame.Call(model.It, change);
    });

    public void SetTags(string id, IReadOnlyList<string> tags, Action<string?> done) => Attempt(done, () =>
    {
        var wanted = tags.Select(tag => tag.ToLowerInvariant()).Distinct().ToList();
        bool Shows() => OwnTags(Details()).Select(tag => tag.ToLowerInvariant()).ToHashSet().SetEquals(wanted);
        if (Shows()) { done(null); return; }
        var list = Activator.CreateInstance(OldGame.ListOf(typeof(string)))!;
        foreach (var tag in wanted) OldGame.Call(list, "Add", tag);
        void Send()
        {
            Wait(new() { Look = () => Shows() ? "" : null }, done);
            OldGame.Call(Model().It, "TryChangeRoomTags", ClientMod.Game.As(list, OldGame.ListOf(typeof(string), "IReadOnlyList")));
        }
        // It allows one popular tag, and fails before it knows which those are.
        if (Model().Get("PopularTags") is not null) Send();
        else OldWaiting.Then(_ui, new OldAnswer(OldGame.Call(Model().It, "UpdateAndGetPopularTagCount")!), _ => Attempt(done, Send));
    });

    /// <summary>What the game does after its own picker.</summary>
    public void SetPicture(string id, string photo, Action<string?> done) =>
        Attempt(done, () => Ask(OldGame.Static("IBEOONPEELF", "IJCOPLDHAMK", _id, photo)!, done));

    public void SetPublished(string id, bool on, Action<string?> done) => Attempt(done, () =>
    {
        var model = Model();
        if (on)
        {
            // OldGame doesn't hand back what comes through an out.
            var check = model.It.GetType().GetMethod("IMEMCCPEAMN") ?? throw new MissingMethodException("IMEMCCPEAMN");
            var says = new object?[] { null };
            if (check.Invoke(model.It, says) is not true) { done(says[0] as string is { Length: > 0 } why ? why : "This room can't be published."); return; }
        }
        Wait(new() { Look = () => Whole(OldGame.Call(Details(), "DPBLLFOLCEA")) == 1 == on ? "" : null }, done);
        OldGame.Call(model.It, on ? "LOOAEHEOBGG" : "GBAKANOGOMC"); // what its questions lead to
    });

    // ── Lists ──

    public bool Failed(string id, string list)
    {
        At(id);
        if (list == "photos") return _broken.Contains(list) || _rolls.Values.Any(roll => roll.Failed);
        if (list == "inventors" && !_broken.Contains(list)) list = "inventions";
        if (list == "saves") return _broken.Contains(list) || _savesOf.Any(name => _models.Known(name)?.Failed == true);
        return _broken.Contains(list) || _models.Known(list)?.Failed == true;
    }

    public void Retry(string id, string list)
    {
        _broken.Remove(list);
        if (list == "inventors") _broken.Remove(list = "inventions");
        _raw.Remove(list);
        _models.Forget(list);
        if (list == "photos") _rolls.Clear();
        if (list == "saves") foreach (var name in _savesOf) _models.Forget(name);
    }

    /// <summary>A mistake in one list costs that list.</summary>
    private T? Listing<T>(string list, Func<T?> read) where T : class
    {
        if (_broken.Contains(list)) return null;
        var worked = false;
        var value = Or(list, null, () => { var it = read(); worked = true; return it; });
        if (!worked) _broken.Add(list);
        return value;
    }

    public IReadOnlyList<OldRoomEntry>? People(string id, string which) => Named(id, which);
    public IReadOnlyList<OldRoomEntry>? Events(string id) => Named(id, "events");
    public IReadOnlyList<OldRoomEntry>? Similar(string id) => Named(id, "similar");

    private IReadOnlyList<OldRoomEntry>? Named(string id, string list)
    {
        At(id);
        if (!_named.TryGetValue(list, out var reading)) _named[list] = reading = new();
        return reading.Get(Now, () => Raws(list)?.Select(one =>
        {
            if (one.Who == 0) return new(one.Id, one.Name, one.Picture, one.Detail);
            var player = OldPlayers.Find(one.Who, out var loading);
            var name = player?.Name ?? (loading ? "…" : "Someone");
            return one.Name.Length > 0 ? new OldRoomEntry(one.Id, one.Name, one.Picture, "by " + name) : new(one.Id, name, player?.Picture, one.Detail);
        }).ToList());
    }

    private IReadOnlyList<Raw>? Raws(string list)
    {
        if (!_raw.TryGetValue(list, out var reading)) _raw[list] = reading = new(ListSeconds);
        return reading.Get(Now, () => Listing<IReadOnlyList<Raw>>(list, () => list switch
        {
            "owners" => Owners(),
            "moderators" => WithRole(role => role == Moderator).Select(who => new Raw($"{who}", "", null, "Moderator", who)).ToList(),
            "inventors" => Raws("inventions")?.GroupBy(one => one.Who).Where(by => by.Key > 0)
                .Select(by => new Raw($"{by.Key}", "", null, by.Count() == 1 ? "1 invention here" : $"{by.Count()} inventions here", by.Key)).ToList(),
            "inventions" => Loaded(list, "RRUI.Data.InventionListModel", it =>
            {
                OldGame.Set(it, "source", 3); // in a room
                OldGame.Set(it, "RoomId", _id);
            }, it => new(Key(it, "FDANFCJIOOC"), Words(it, "PBPGPHMFGHP"), Image(it, "LBODOGDPCIG"), "", Long(OldGame.Call(it, "DBPMOJHBJJO")))),
            "events" => Loaded(list, "RRUI.Data.EventListModel", it =>
            {
                OldGame.Set(it, "source", 4); // in a room
                OldGame.Call(it, "MHNFKLMAGGP", _id);
            }, it => new(Key(it, "GKPJOHLCEIB"), Words(it, "PBPGPHMFGHP"), Image(it, "LBODOGDPCIG"),
                Times(OldGame.Time(OldGame.Call(it, "CNBPCNBBLLM")), OldGame.Time(OldGame.Call(it, "LAHGHMKCMDM"))))),
            "similar" => Loaded(list, "RRUI.Data.RoomListModel", it =>
            {
                OldGame.Set(it, "source", 18); // similar to one
                OldGame.Set(it, "SimilarSeedRoomId", _id);
            }, it => new(Key(it, "JDMFAGDAABC"), Words(it, "PBPGPHMFGHP").TrimStart('^'), Image(it, "LBODOGDPCIG"),
                OldGame.Call(it, "NHNPKMPKNGE") is { } stats ? Cheers(Long(OldGame.Call(stats, "DIOBGJLKJKI"))) : "")),
            _ => null,
        }));
    }

    private static string Cheers(long count) => count == 1 ? "1 cheer" : count.ToString("N0", CultureInfo.InvariantCulture) + " cheers";

    private static string Times(DateTime? from, DateTime? to)
    {
        if (from is not { } start) return "";
        var now = DateTime.Now;
        if (start <= now && now < to) return "Now";
        var day = (start.Date - now.Date).Days switch { 0 => "Today", 1 => "Tomorrow", _ => start.ToString("dddd, MMMM d", CultureInfo.InvariantCulture) };
        return $"{day} at {start.ToString("h:mm tt", CultureInfo.InvariantCulture)}";
    }

    private List<Raw>? Loaded(string list, string type, Action<object> set, Func<object, Raw> read)
    {
        var model = _models.Need(list, type, set);
        if (model.Shown() is not { } items) return null;
        Tell(list, $"{items.Count}", model);
        return items.Select(read).ToList();
    }

    private List<Raw> Owners()
    {
        var creator = Long(OldGame.Call(Details(), "DPJMMBLGKGF"));
        return WithRole(role => role is CoOwner or TemporaryCoOwner).Where(who => who != creator).Select(who => new Raw($"{who}", "", null, "Co-owner", who))
            .Prepend(new Raw($"{creator}", "", null, "Creator", creator)).ToList();
    }

    private IEnumerable<long> WithRole(Func<int, bool> wanted) => OldGame.Items(OldGame.Call(Details(), "AJPDJFIDPKC"))
        .Where(one => wanted(Whole(OldGame.Call(one, "ELKGDPOBLNN")))).Select(one => Long(OldGame.Call(one, "ADDIBBGJMJO")));

    // ── Photos ──

    public IReadOnlyList<OldRoomPhoto>? Photos(string id, bool newest, bool onlyMe)
    {
        At(id);
        var roll = RollOf(newest, onlyMe);
        return roll.Shown.Get(Now, () => Listing<IReadOnlyList<OldRoomPhoto>>("photos", () =>
        {
            Fetch(roll, newest, onlyMe);
            if (roll.Photos.Count == 0 && roll.More) return null;
            return roll.Photos.Where(photo => !OldPhotosGame.Deleted.Contains(photo.Name)).Select(photo => new OldRoomPhoto(photo.Name, OldPlayers.Find(photo.Taker)?.Name ?? "", photo.Cheers)).ToList();
        }));
    }

    public bool HasMorePhotos(string id, bool newest, bool onlyMe) => RollOf(newest, onlyMe).More;
    public void MorePhotos(string id, bool newest, bool onlyMe) => RollOf(newest, onlyMe).Wanted = true;

    private Roll RollOf(bool newest, bool onlyMe)
    {
        if (!_rolls.TryGetValue((newest, onlyMe), out var roll)) _rolls[(newest, onlyMe)] = roll = new();
        return roll;
    }

    private void Fetch(Roll roll, bool newest, bool onlyMe)
    {
        if (roll.Asked is null)
        {
            if (!roll.Wanted || !roll.More || roll.Failed) return;
            // Newest or most cheered first; public ones, or public ones I'm in.
            roll.Asked = new(OldGame.Static("KLJOGJHBONK", "GDOJILIOCMJ", _id, newest ? 0 : 1, onlyMe ? 2 : 1, Number(roll.Photos.Count), Number(PhotosAtOnce))!);
            (roll.Wanted, roll.AskedAt) = (false, Now);
            return;
        }
        if (!roll.Asked.Done)
        {
            if (Now - roll.AskedAt > 20) (roll.Failed, roll.Asked) = (true, null);
            return;
        }
        var came = roll.Asked.Failed ? null : roll.Asked.As(OldGame.ListOf(OldGame.Type("KLJOGJHBONK+ICOFKEGOGOD")));
        roll.Asked = null;
        if (came is null) { roll.Failed = true; return; }
        var photos = OldGame.Items(came).ToList();
        roll.More = photos.Count >= PhotosAtOnce;
        // A photo taken meanwhile moves the others on by one.
        var known = roll.Photos.Select(photo => photo.Name).ToHashSet();
        foreach (var photo in photos)
            if (Image(photo, "LBODOGDPCIG") is { } name && known.Add(name))
                roll.Photos.Add((name, Long(OldGame.Call(photo, "JIMFICDIGGM")), Whole(OldGame.Call(photo, "DIOBGJLKJKI"))));
        if (_told.Add("photos")) Mod.Log.Msg($"[menus] room: photos: {photos.Count}, {Now - roll.AskedAt:0.0} s after asking");
    }

    private static object Number(int number) => OldGame.Some(typeof(int), number);

    // ── Our videos ──

    public int? VideoSuggestions() => VideoWatchPage.SuggestionsHere;

    public void OpenVideo() => Attempt(_ => { }, () =>
    {
        if (!VideoWatchPage.OpenOnOldWatch()) Mod.Log.Warning("[menus] room: the videos page didn't open");
    });

    // ── The game in the room ──

    private static bool Running() => OldGame.Static("GameManager", "get_Instance") is { } games && OldGame.Get(games, "IsGameRunning") is true;

    public OldRoomPlay? Game() => _play.Get(Now, () => Or<OldRoomPlay?>("game", null, () =>
    {
        if (_models.Known("Room") is not { Ready: true } model || !model.Is("RoomIsLocal")) return null;
        _has ??= (Or("games", false, () => OldGame.Items(OldGame.Static("RecRoom.Core.GameManagement.GameConfigurationTool", "get_AllGameConfigurations")).Any()),
            Or("disc golf", false, () => _ui.Alive(OldGame.Static("DiscGolfManager", "get_Instance"))),
            Or("bowling", false, () => _ui.Alive(OldGame.Static("RecRoom.Activities.Bowling.BowlingManager", "get_Instance"))));
        if (_has is not { Game: true } has) return null;
        return new(Running(), model.Is("CanStartGame"), model.Is("CanEndGame"),
            model.Is("SwitchTeamsSupported") ? model.Is("CanSwitchTeams") : null,
            model.Is("HasSelfRevivePermissions") ? model.Is("CanCurrentlyReviveSelf") : null,
            has.Golf ? OldGame.Call(model.It, "CanTriggerDiscGolfHazard") is true : null,
            has.Bowling ? true : null);
    }));

    public void StartGame(Action<string?> done) => Match("StartGame", true, done);
    public void EndGame(Action<string?> done) => Match("EndGame", false, done);

    private void Match(string method, bool on, Action<string?> done) => Attempt(done, () =>
    {
        Wait(new() { Look = () => Running() == on ? "" : null }, problem => { _play.Again(); done(problem); }, 20);
        OldGame.Call(Model().It, method);
    });

    public void SwitchTeam() => Press("SwitchTeam");
    public void Revive() => Press("ReviveSelf");
    public void Hazard() => Press("TriggerDiscGolfHazard");
    public void Bumpers() => Press("ToggleBowlingBumpers");

    private void Press(string method) => Attempt(_ => { }, () =>
    {
        OldGame.Call(Model().It, method);
        _play.Again();
    });

    // ── Small things ──

    private static int Whole(object? number) => Convert.ToInt32(OldGame.Plain(number) ?? 0);
    private static long Long(object? number) => Convert.ToInt64(OldGame.Plain(number) ?? 0L);
    private static string Key(object it, string getter) => $"{OldGame.Plain(OldGame.Call(it, getter))}";
    private static string Words(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) as string ?? "";
    private static string? Image(object it, string getter) => Words(it, getter) is { Length: > 0 } name ? name : null;
    private static string[] Texts(object? list) => OldGame.Items(list).OfType<string>().Where(text => text.Length > 0).ToArray();

    /// <summary>Once per room and list, for the log. No names in there.</summary>
    private void Tell(string what, string came, OldModel by)
    {
        if (_told.Add(what)) Mod.Log.Msg($"[menus] room: {what}: {came}, {by.Age:0.0} s after asking");
    }
}
