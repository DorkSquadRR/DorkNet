// The game's own models for our menus: the components its new pages read from
// (RRUI.Data.AccountModel, RoomListModel...). They ask the server, keep what
// they got, know who may do what and follow what changes.
//
// A model only loads below a canvas that is on show, so each gets a node of
// its own on our page. Nothing here is called back by the game: what loads is
// looked at, a few times a second.
using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppInterop.Runtime;

namespace DorkNet.ClientMod;

/// <summary>One model of the game's.</summary>
internal sealed class OldModel
{
    private const float Patience = 8, Settles = 1.5f;

    public readonly object It;
    private readonly float _since;
    private readonly OldWatchUi _ui;

    public OldModel(OldWatchUi ui, object it) => (_ui, It, _since) = (ui, it, Plex.Now(ui));

    public bool Alive => _ui.Alive(It);
    /// <summary>It has loaded at least once.</summary>
    public bool Ready => OldGame.Get(It, "HasRefreshed") is true;
    /// <summary>It gave up; the game doesn't say why. Making it anew tries again.</summary>
    public bool Failed => Late && !Ready && OldGame.Get(It, "IsRefreshing") is not true;
    /// <summary>It had more than enough time to load.</summary>
    public bool Late => Age > Patience;
    /// <summary>Seconds since it was made.</summary>
    public float Age => Plex.Now(_ui) - _since;

    public object? Get(string property) => OldGame.Get(It, property);
    public bool Is(string property) => Get(property) is true;
    public string Text(string property) => Get(property) as string ?? "";

    /// <summary>For a list model: what it shows, in its order. Null while loading.</summary>
    public List<object>? Shown()
    {
        if (!Ready) return null;
        // The ids went through its filters and order; the items are as they came.
        var all = OldGame.Items(OldGame.Call(It, "PEDCIMGMMOL")).ToList();
        var items = new Dictionary<object, object>();
        foreach (var item in all)
            if (OldGame.Call(It, "DDMGHEBMEHP", item) is { } id) items[Key(id)] = item;
        var shown = OldGame.Items(Get("Ids")).Select(Key).Where(items.ContainsKey).Select(id => items[id]).ToList();
        // Ids that are a value of the game's own can't be told apart from here.
        if (shown.Count == 0 && Get("IsEmpty") is not true) shown = all;
        // Some say they are done before they have asked for anything.
        return shown.Count > 0 || Age > Settles ? shown : null;
    }

    /// <summary>Two wrappers of the same thing aren't equal; what they wrap is.</summary>
    private static object Key(object id) => id is ValueType ? id : Game.Pointer(id);
}

/// <summary>The models of one menu. Made when they are first needed, gone
/// with <see cref="Drop"/>, and made anew when they are needed again.</summary>
internal sealed class OldModels
{
    /// <summary>Those that are listening for the game's messages.</summary>
    private static readonly List<OldModels> Listening = new();

    private readonly OldWatchUi _ui;
    private readonly Action<string> _says;
    private readonly Dictionary<string, (OldModel Model, object Node)> _made = new();
    private readonly object? _on;
    private object? _place, _toasts;

    /// <param name="says">Hears the short messages the models want to show,
    /// such as "Muted Someone". May be long after what caused them.</param>
    /// <param name="on">What they belong to, if that isn't a page of the watch.</param>
    public OldModels(OldWatchUi ui, Action<string> says, object? on = null) => (_ui, _says, _on) = (ui, says, on);

    /// <summary>The model by that name; the first time, one is made.</summary>
    /// <param name="set">Points it at something. It starts loading right after.</param>
    public OldModel Need(string name, string type, Action<object> set)
    {
        if (Known(name) is { } known) return known;
        var node = _ui.NewNode(Place(), name);
        var model = new OldModel(_ui, OldGame.Add(_ui.Go(node), type));
        _made[name] = (model, node);
        try { set(model.It); }
        catch
        {
            Forget(name); // half set up it would never load
            throw;
        }
        return model;
    }

    /// <summary>The model by that name, if there is one.</summary>
    public OldModel? Known(string name) => _made.TryGetValue(name, out var known) && known.Model.Alive ? known.Model : null;

    /// <summary>So that the next Need makes it anew.</summary>
    public void Forget(string name)
    {
        if (_made.Remove(name, out var made) && _ui.Alive(made.Node)) _ui.Remove(made.Node);
    }

    /// <summary>Call this in the menu's Closed.</summary>
    public void Drop()
    {
        Listening.Remove(this);
        if (_ui.Alive(_place)) _ui.Remove(_place!);
        (_place, _toasts) = (null, null);
        _made.Clear();
    }

    private object Place()
    {
        if (_ui.Alive(_place)) return _place!;
        _made.Clear();
        _place = _ui.NewNode(_on ?? OldMenusInGame.Page ?? throw new InvalidOperationException("no menu is on show"), "Models");
        // A model looks for the list its messages go to in what it is in.
        _toasts = OldGame.Add(_ui.Go(_place), "RRUI.Data.ToastListModel");
        AddBrowser(_ui.Go(_place));
        Listening.RemoveAll(other => !_ui.Alive(other._place));
        if (!Listening.Contains(this)) Listening.Add(this);
        return _place;
    }

    /// <summary>Whatever a model does, the game notes the page the player was
    /// on, which it asks the new watch's browser above the model for. Without
    /// one it fails, and often leaves out what comes next, such as going to a
    /// room that was just made. This browser is on a page without a name.</summary>
    private static void AddBrowser(object node)
    {
        var address = OldGame.Type("RRUI.Navigation.Uri").GetConstructors().First(c => c.GetParameters() is [{ ParameterType.Name: "Il2CppReferenceArray`1" }]);
        var nowhere = address.Invoke(new[] { Activator.CreateInstance(address.GetParameters()[0].ParameterType, 0L) });
        OldGame.Set(OldGame.Add(node, "RRUI.Data.BrowserModel"), "History",
            Activator.CreateInstance(OldGame.Type("RRUI.Data.BrowserModel+APOOBMEHAAG"), nowhere));
    }

    /// <summary>A message for one of the game's lists; true if it was ours.</summary>
    public static bool Heard(object list, object? message)
    {
        if (Listening.Find(m => m._toasts is { } ours && WatchUi.Same(ours, list)) is not { } models) return false;
        var text = message as string ?? (message is null ? null : OldGame.Call(message, "ALBDLAJDLHM") as string);
        if (!string.IsNullOrEmpty(text)) Plex.Later(() => models._says(text));
        return true;
    }
}

/// <summary>Something read from the game, kept for a while however often
/// it's drawn. While there is nothing yet, it looks twice a second; and what
/// there was stays while a model loads anew.</summary>
internal sealed class OldReading<T> where T : class
{
    private const float Soon = 0.5f;
    private readonly float _seconds;
    private float _until;
    private T? _value;

    /// <param name="seconds">How long it's kept: short for a few values, long for a list of hundreds.</param>
    public OldReading(float seconds = Soon) => _seconds = seconds;

    public T? Get(float now, Func<T?> read)
    {
        if (now < _until) return _value;
        _until = now + Soon; // also after a mistake
        if (read() is not { } value) return _value;
        _until = now + _seconds;
        return _value = value;
    }

    /// <summary>After doing something, so that it shows at once.</summary>
    public void Again() => _until = 0;
}

/// <summary>An answer the game is still waiting for. Look at it now and then;
/// letting go of it costs nothing.</summary>
internal sealed class OldAnswer
{
    private readonly object _promise, _state;
    /// <summary>The game's newer code promises with .NET's tasks.</summary>
    private readonly bool _task;

    public OldAnswer(object promise)
    {
        _task = promise.GetType().Namespace == "Il2CppSystem.Threading.Tasks";
        (_promise, _state) = (promise, _task ? promise : OldGame.As(promise, "LDGADANDBIO"));
    }

    public bool Done => OldGame.Call(_state, _task ? "get_IsCompleted" : "OBICIJPMINP") is true;
    /// <summary>It was refused, or never got there.</summary>
    public bool Failed => _task ? OldGame.Get(_state, "IsFaulted") is true || OldGame.Get(_state, "IsCanceled") is true : OldGame.Call(_state, "OCHKMJDJIFP") is true;
    /// <summary>Why, in the server's words.</summary>
    public string Problem => !_task && Failed && OldGame.Field(_promise, "EMPPPODHBFE") is { } text && text != IntPtr.Zero ? IL2CPP.Il2CppStringToManaged(text) ?? "" : "";

    /// <summary>What came, as this type; null if nothing did.</summary>
    public object? As(Type type) => Value is { } it ? Activator.CreateInstance(type, it) : null;

    /// <summary>What came, if that is a whole number.</summary>
    public long? Number => Value is { } it ? OldGame.Unboxed(it) as long? : null;

    private IntPtr? Value => Done && !Failed && OldGame.Field(_promise, _task ? "m_result" : "KGFIMLECODA") is var it && it != IntPtr.Zero ? it : null;
}

/// <summary>What to do once an answer is there. For what must happen even if
/// the menu that asked isn't on show any more.</summary>
internal static class OldWaiting
{
    private const float Patience = 20;
    private static readonly List<(OldAnswer Answer, float Until, Action<OldAnswer?> Then)> For = new();

    /// <param name="then">Gets null if no answer came.</param>
    public static void Then(OldWatchUi ui, OldAnswer answer, Action<OldAnswer?> then) => For.Add((answer, Plex.Now(ui) + Patience, then));

    public static void Tick(float now)
    {
        for (var i = For.Count - 1; i >= 0; i--)
        {
            var (answer, until, then) = For[i];
            var done = answer.Done;
            if (!done && now < until) continue;
            For.RemoveAt(i);
            then(done ? answer : null);
        }
    }
}
