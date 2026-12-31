// The Create page's rooms and copies, from the game's own models.
//
// The lists are what the new Create page shows. A copy is made by the method
// behind the new watch's own question: it checks the name and the account,
// asks the server, goes to the new room and hands out the Maker Pen.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Il2CppInterop.Runtime.InteropTypes;

namespace DorkNet.ClientMod;

internal sealed class OldCreateGame : IOldCreateData
{
    private const string Trouble = "That didn't work. Try again in a moment.", NoConnection = "Check your connection, then try again.";
    private const float ListSeconds = 20, LookSeconds = 0.25f, LoadPatience = 12, CopyPatience = 60, ConfigSeconds = 20, SwitchSeconds = 5;
    private const int CoOwner = 30, NoList = 6, AcademyOnWatch = 200;

    private readonly OldWatchUi _ui;
    private readonly OldModels _models;
    private readonly Dictionary<OldCreateList, OldReading<IReadOnlyList<OldCreateRoom>>> _lists = new();
    private readonly Dictionary<OldCreateList, float> _unnamed = new(); // lists whose makers weren't known yet, and when to look again
    private readonly HashSet<OldCreateList> _broken = new();
    private readonly HashSet<string> _told = new();
    private readonly Dictionary<long, OldCreateRoom> _known = new();
    private readonly HashSet<long> _bases = new();

    private long _copied; // the room that is on the copy page
    private OldReading<string> _cant = new();
    private string _suggested = "";
    private string? _message;

    private bool _academy, _asking;
    private float _nextSwitch, _nextConfig;
    private long? _campus;
    private string? _campusProblem;
    private OldReading<string> _cantGo = new();

    /// <summary>A copy that is being made. One for all pages: several can be
    /// open at once, and the game would make a room for each press.</summary>
    private sealed class Making
    {
        public OldCreateGame By = null!;
        public long From;
        public string Name = "";
        public float Since;
        public object? Task; // null until the room it's made from has loaded
        public Action<string?, long, string> Done = null!;
    }

    private static Making? _making;
    private static float _nextLook;

    private OldCreateGame(OldWatchUi ui) => (_ui, _models) = (ui, new(ui, text => _message = text));

    /// <summary>Switches the menu on; before OldMenusInGame.Prepare.</summary>
    public static void Register() => OldMenusInGame.Add("create", ui => new OldCreateMenu(new OldCreateGame(ui)));

    /// <summary>For what the page can do without.</summary>
    private static T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or("create: " + what, otherwise, read);

    private float Now => Plex.Now(_ui);

    public string? Update()
    {
        Look();
        var message = _message;
        _message = null;
        return message;
    }

    public void Close()
    {
        if (_making is { Task: null } waiting && waiting.By == this) End("The room wasn't made, because the page was closed.");
        _models.Drop();
        _copied = 0;
        // What was read stays on show, and is looked at anew when it's back.
        foreach (var list in _lists.Values) list.Again();
    }

    // ── The lists ──

    public IReadOnlyList<OldCreateRoom>? Rooms(OldCreateList list)
    {
        if (!_lists.TryGetValue(list, out var reading)) _lists[list] = reading = new(ListSeconds);
        if (_unnamed.TryGetValue(list, out var at) && Now >= at)
        {
            _unnamed.Remove(list);
            reading.Again();
        }
        return reading.Get(Now, () =>
        {
            if (_broken.Contains(list)) return null;
            var worked = false;
            var rooms = Or(list.ToString(), null, () => { var read = Read(list); worked = true; return read; });
            if (!worked) _broken.Add(list);
            return rooms;
        });
    }

    public string? Problem(OldCreateList list) => _broken.Contains(list) || _models.Known(list.ToString())?.Failed == true ? NoConnection : null;

    public void Refresh(OldCreateList list)
    {
        _broken.Remove(list);
        _models.Forget(list.ToString());
        if (_lists.TryGetValue(list, out var reading)) reading.Again();
    }

    private IReadOnlyList<OldCreateRoom>? Read(OldCreateList list)
    {
        var model = _models.Need(list.ToString(), "RRUI.Data.RoomListModel", it => OldGame.Set(it, "source", list switch
        {
            OldCreateList.Base => 20,
            OldCreateList.Mine => 4, // also those I'm a co-owner of; not my dorm
            OldCreateList.Learn => 27,
            OldCreateList.Tutorials => 28,
            OldCreateList.Building => 29,
            _ => 30,
        }));
        if (model.Shown() is not { } items) return null;
        var (rooms, waiting) = (new List<OldCreateRoom>(items.Count), false);
        Func<object, bool>? works = list == OldCreateList.Base ? Or("this device", null, Works) : null;
        foreach (var item in items)
        {
            var room = From(item, out var unnamed);
            waiting |= unnamed;
            if (works is not null) room = room with { Works = Or("a room on this device", true, () => works(item)) };
            if (list == OldCreateList.Mine) room = room with { Friends = Or("friends in a room", 0, () => FriendsIn(room.Id)) };
            if (list == OldCreateList.Base) _bases.Add(room.Id);
            rooms.Add(_known[room.Id] = room);
        }
        if (waiting) _unnamed[list] = Now + 1;
        if (_told.Add(list.ToString())) Mod.Log.Msg($"[menus] create: {list}: {rooms.Count} rooms, {model.Age:0.0} s after asking");
        return rooms;
    }

    private static OldCreateRoom From(object room, out bool unnamed)
    {
        var maker = OldPlayers.Find(Whole(OldGame.Call(room, "DPJMMBLGKGF")), out unnamed);
        return new(Whole(OldGame.Call(room, "JDMFAGDAABC")), Words(room, "PBPGPHMFGHP"), Words(room, "LBODOGDPCIG") is { Length: > 0 } picture ? picture : null,
            maker?.Username ?? "", Or("state", OldCreateState.Private, () => State(room)), OldGame.Time(OldGame.Call(room, "KNFOANAFIFN")) ?? default);
    }

    private static OldCreateState State(object room) => (Whole(OldGame.Call(room, "IEKHGOCCPML")), Whole(OldGame.Call(room, "DPBLLFOLCEA"))) switch
    {
        (11, _) => OldCreateState.Pending,
        (100, _) => OldCreateState.InReview,
        (101 or 102, _) => OldCreateState.Closed,
        (255, _) => OldCreateState.Deleting,
        (_, 1) => OldCreateState.Public,
        (_, 2) => OldCreateState.Unlisted,
        _ => OldCreateState.Private,
    };

    private static int FriendsIn(long room) =>
        OldGame.Static("RecNet.Matchmaking", "JDGCCKHNGGC", room) is { } friends ? Whole(OldGame.Call(friends, "get_Count")) is var count ? (int)count : 0 : 0;

    /// <summary>The old base room button's test: three kinds of device, each
    /// with a mark on the rooms that run on it, and rooms that need too much
    /// memory.</summary>
    private static Func<object, bool> Works()
    {
        static bool Device(string kind) => OldGame.Static("PAPLNIPKAMG", kind) is true;
        var needs = new[] { ("BNDMJPLPBHH", "ECGKACOCHHP"), ("BFMBEFFGDCI", "KDKIHFMHFAI"), ("LLIANCBODGN", "BJNEODEPBEE") }
            .Where(kind => Device(kind.Item1)).Select(kind => kind.Item2).ToArray();
        var small = Device("GCKGLJCBCHP");
        return room => needs.All(mark => OldGame.Plain(OldGame.Call(room, mark)) is true)
            && (!small || OldGame.Static("IPNCAIGNFHM", "NOBNHJKDFNL", room) is true); // true: it does fit
    }

    // ── The room to copy ──

    public OldCreateRoom? Room(long id)
    {
        if (_known.TryGetValue(id, out var known)) return known;
        if (Source(id) is not { Ready: true } model || model.Get("Room") is not { } room) return null;
        return _known[id] = From(room, out _);
    }

    public string? RoomProblem(long id) => !_known.ContainsKey(id) && Lost(Source(id)) ? NoConnection : null;

    public void RetryRoom(long id) => _copied = 0;

    private static bool Lost(OldModel model) => model.Failed || model.Late && model.Ready && model.Get("Room") is null;

    /// <summary>The game's model of the room that is on the copy page.</summary>
    private OldModel Source(long id)
    {
        if (_copied != id)
        {
            _models.Forget("Room");
            (_copied, _cant) = (id, new());
        }
        return _models.Need("Room", "RRUI.Data.RoomModel", it =>
            OldGame.Call(it, "Set", id, Activator.CreateInstance(OldGame.Type("KKEKOENIPPK")), true, -1L, NoNumber(), null, NoList, null));
    }

    /// <summary>An empty Nullable. The game's wrappers don't take null for one.</summary>
    private static object NoNumber() => OldGame.Nothing(typeof(int));

    public string? CantCopy(long id)
    {
        if (id != _copied) _cant = new();
        return _cant.Get(Now, () => Or("may copy", "", () => WhyNot(id))) is { Length: > 0 } why ? why : null;
    }

    private string WhyNot(long id)
    {
        var model = Source(id);
        // Base rooms are there to be copied, whatever their own setting says; the new watch doesn't ask either.
        if (_bases.Contains(id) || !model.Ready || model.Is("CanCopyRoom") || model.Get("RoomDetails") is not { } room) return "";
        if (OldGame.Plain(OldGame.Call(room, "EMEGFDGMCAP")) is true) return "Dorm rooms can't be copied.";
        var mayAnyone = OldGame.Plain(OldGame.Call(room, "EKFHGGOEFDH")) is true;
        return mayAnyone || Whole(OldGame.Call(room, "BIBIBNPPPFN")) >= CoOwner ? "You are not able to create rooms." : "The owner of this room doesn't let others copy it.";
    }

    public string SuggestName(long id) => _suggested = Or("a name", "", () =>
    {
        if (!_known.TryGetValue(id, out var room)) return "";
        // It gives the name back through one of its values, which Call drops.
        var make = OldGame.Type("EMKMMMBOLNN").GetMethods(BindingFlags.Public | BindingFlags.Static).First(m => m.Name == "MBFOKALBIFJ" && m.GetParameters().Length == 4);
        var values = new object?[] { room.Name, null, null, NoNumber() };
        return make.Invoke(null, values) is true ? (values[1] as string ?? "").TrimStart('^') : "";
    });

    // ── Making the copy ──

    public void Create(long from, string name, Action<string?, long, string> done)
    {
        if (_making is not null)
        {
            done("Your last room is still being made. Give it a moment.", 0, "");
            return;
        }
        (_making, _nextLook) = (new() { By = this, From = from, Name = name, Since = Now, Done = done }, 0);
        Look();
    }

    /// <summary>What became of the copy; whichever page is on show looks.</summary>
    private void Look()
    {
        if (_making is not { } making || Now < _nextLook) return;
        _nextLook = Now + LookSeconds;
        try
        {
            if (making.Task is null) Begin(making);
            else if (OldGame.Call(making.Task, "get_IsCompleted") is true) Finish(making);
            else if (Now - making.Since > CopyPatience) End("This takes longer than it should. Look in My Rooms before you try again: the copy may be there.");
        }
        catch (Exception ex)
        {
            while (ex is TargetInvocationException { InnerException: { } inner }) ex = inner;
            Mod.Log.Warning($"[menus] create: copying a room failed: {ex.GetType().Name}: {ex.Message}");
            End(making.Task is null ? Trouble : "Something went wrong. Look in My Rooms before you try again: the copy may be there.");
        }
    }

    private void Begin(Making making)
    {
        var model = Source(making.From);
        if (!model.Ready)
        {
            if (model.Failed || Now - making.Since > LoadPatience) End("The room to copy couldn't be loaded. " + NoConnection);
            return;
        }
        making.Since = Now;
        making.Task = OldGame.Call(model.It, "GDHIIAHCBMN", making.Name, Sample(), OldGame.Static("Il2CppSystem.Threading.CancellationToken", "get_None"), making.Name == _suggested)
            ?? throw new InvalidOperationException("the game gave no task");
        Mod.Log.Msg("[menus] create: copying a room");
    }

    /// <summary>What the game counts copies by; a new one for each.</summary>
    private static object Sample()
    {
        var type = OldGame.Type("RRUI.Data.RoomModel+FNJPDHDINPG");
        var sample = Activator.CreateInstance(type)!;
        (type.GetField("DGAKMIPDGPN") ?? throw new MissingFieldException("the copy's id")).SetValue(sample, OldGame.Static("Il2CppSystem.Guid", "NewGuid"));
        return sample;
    }

    private void Finish(Making making)
    {
        var task = making.Task!;
        if (OldGame.Call(task, "get_IsFaulted") is true)
        {
            End(Said(OldGame.Call(task, "get_Exception")));
            return;
        }
        if (OldGame.Call(task, "get_IsCanceled") is true)
        {
            End("The room wasn't made. Try again.");
            return;
        }
        Mod.Log.Msg($"[menus] create: copied in {Now - making.Since:0.0} s");
        var (id, name) = Or("the new room", (0L, making.Name), () => OldGame.Field(task, "m_result") is var it && it != IntPtr.Zero
            && Activator.CreateInstance(OldGame.Type("FGCPNAACHIK"), it) is { } room ? (Whole(OldGame.Call(room, "JDMFAGDAABC")), Words(room, "PBPGPHMFGHP")) : (0L, making.Name));
        End(null, id, name);
    }

    private void End(string? problem, long id = 0, string name = "")
    {
        if (_making is not { } making) return;
        _making = null;
        making.By.Refresh(OldCreateList.Mine); // also when it failed: only the way there may have
        making.Done(problem, id, name);
    }

    /// <summary>The game's words for what went wrong. It has an exception of
    /// its own for what the player should read.</summary>
    private static string Said(object? errors)
    {
        var error = errors is null ? null : OldGame.Call(errors, "get_InnerException") ?? errors;
        if (error is null) return Trouble;
        var forPlayer = typeof(Il2CppObjectBase).GetMethod("TryCast")!.MakeGenericMethod(OldGame.Type("RRUI.Data.RoomModel+MMPKOPCHACP")).Invoke(error, null);
        var text = forPlayer is null ? null : OldGame.Call(forPlayer, "get_NDDHGBAJMIL") as string;
        if (string.IsNullOrEmpty(text) && forPlayer is not null) text = OldGame.Call(forPlayer, "get_Message") as string;
        Mod.Log.Msg($"[menus] create: the game didn't copy the room: {text ?? OldGame.Call(error, "get_Message") as string}{(OldGame.Call(error, "get_InnerException") is { } cause ? $" ({OldGame.Call(cause, "ToString")})" : "")}");
        return string.IsNullOrEmpty(text) ? Trouble : text;
    }

    // ── Creator Academy ──

    public bool HasRoomSettings => OldMenusInGame.Has("room-settings");

    public bool Academy
    {
        get
        {
            if (Now < _nextSwitch) return _academy;
            _nextSwitch = Now + SwitchSeconds;
            const string test = "cct_q1_creator_academy_in_watch", setting = "create_menu_tab_enabled";
            return _academy = Or("creator academy", false, () => (SplitTests.Own(test, setting) ?? SplitTests.FromServer(test, setting)) is JsonValue value && value.TryGetValue<bool>(out var on) && on);
        }
    }

    public string? CantGoToAcademy
    {
        get
        {
            if (_campus is null) FindCampus();
            if (_campus is not { } campus) return _campusProblem ?? "Looking for the Creator Academy...";
            return _cantGo.Get(Now, () => Or("way to the academy", "", () => OldGame.Call(Session().It, "CanGoToRoom", campus) is true ? "" : "You're in the Creator Academy right now.")) is { Length: > 0 } why ? why : null;
        }
    }

    private OldModel Session() => _models.Need("Session", "RRUI.Data.SessionModel", _ => { });

    /// <summary>The academy's room is one of the server's settings. The game
    /// has them too, but only gives them out in a way that isn't safe here.</summary>
    private void FindCampus()
    {
        if (_asking || Now < _nextConfig || Plex.HostOf("api") is not { } server) return;
        (_asking, _nextConfig) = (true, Now + ConfigSeconds);
        Web.Send(server + "api/gameconfigs/v1/all", null, null, (status, content, _) =>
        {
            var (campus, came) = ((long?)null, false);
            try
            {
                if (status is >= 200 and < 300) (campus, came) = (Campus(content), true);
            }
            catch (Exception ex) { Mod.Log.Warning($"[menus] create: the server's settings: {ex.GetType().Name}"); }
            Plex.Later(() =>
            {
                (_asking, _campus) = (false, campus);
                _campusProblem = came ? "The Creator Academy isn't open right now." : "The Creator Academy couldn't be found. Check your connection.";
            });
        });
    }

    private static long? Campus(byte[] settings)
    {
        static DateTimeOffset? At(JsonNode? time) => DateTimeOffset.TryParse(time?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
        var now = DateTimeOffset.UtcNow;
        foreach (var setting in JsonNode.Parse(settings) as JsonArray ?? new())
            if (setting?["Key"]?.ToString() == "CCT.RRCA.CampusRoomId" && !(At(setting["StartTime"]) > now) && !(At(setting["EndTime"]) < now)
                && long.TryParse(setting["Value"]?.ToString(), out var id) && id > 0) return id;
        return null;
    }

    public void GoToAcademy(Action<string?> done)
    {
        try
        {
            if (_campus is not { } campus) { done(CantGoToAcademy); return; }
            OldGame.Call(Session().It, "GoToRoom", campus, AcademyOnWatch);
            done(null);
        }
        catch (Exception ex)
        {
            while (ex is TargetInvocationException { InnerException: { } inner }) ex = inner;
            Mod.Log.Warning($"[menus] create: going to the academy failed: {ex.GetType().Name}: {ex.Message}");
            done(Trouble);
        }
    }

    private static long Whole(object? number) => Convert.ToInt64(OldGame.Plain(number) ?? 0);
    private static string Words(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) as string ?? "";
}
