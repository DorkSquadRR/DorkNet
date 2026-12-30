// What the photo and announcement menus share: asking the game's services,
// and keeping what came. Nothing is called back: a list is looked at while
// it's on show, and what was there stays while it loads anew.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace DorkNet.ClientMod;

/// <summary>Something the server was asked for: a list with its parts, or one
/// thing.</summary>
internal abstract class OldPhotosHeld
{
    /// <summary>When it was last on show, and when it last came.</summary>
    public float Seen, Came = float.MinValue;
    /// <summary>Goes up with every change.</summary>
    public int Version { get; protected set; }
    /// <summary>Why there is nothing.</summary>
    public string? Problem { get; protected set; }
    /// <summary>One of many small ones, which wait for their turn.</summary>
    public bool Small;
    public abstract bool Asking { get; }

    /// <summary>Asks again the next time it's on show.</summary>
    public abstract void Again();
    public abstract void Look(float now, bool mayAsk);
}

internal sealed class OldPhotosHeld<T> : OldPhotosHeld
{
    private const float Patience = 20, LookSeconds = .2f;

    private readonly Func<string?, object> _ask;
    private readonly Func<OldAnswer, (List<T> Items, string? Next)> _read;
    private readonly Action<int, float> _tell;
    private readonly Action<Exception> _log;
    private OldAnswer? _answer;
    private bool _old, _wantsMore, _asksMore;
    private string? _next;
    private float _asked, _look = float.MinValue;
    private (string Order, int Version, List<T> Items) _arranged = ("", -1, new());

    /// <param name="ask">Gets where the next part starts, or null for the first.</param>
    /// <param name="read">What is in an answer, and where the next part starts.</param>
    /// <param name="tell">Hears how many came after how long; -1 if it failed.</param>
    public OldPhotosHeld(Func<string?, object> ask, Func<OldAnswer, (List<T>, string?)> read, Action<int, float> tell, Action<Exception> log) =>
        (_ask, _read, _tell, _log) = (ask, read, tell, log);

    /// <summary>Null while loading, and when it couldn't be loaded.</summary>
    public List<T>? Items { get; private set; }
    /// <summary>It has come, or it won't.</summary>
    public bool Known => Items is not null || Problem is not null;
    public bool HasMore => _next is not null;
    public override bool Asking => _answer is not null;

    public override void Again()
    {
        _old = true;
        Problem = null;
    }

    public void More() => _wantsMore = HasMore;

    public void Change(Action<List<T>> change)
    {
        if (Items is null) return;
        change(Items);
        Version++;
    }

    public override void Look(float now, bool mayAsk)
    {
        if (now < _look) return;
        _look = now + LookSeconds;
        if (_answer is { } answer)
        {
            var done = answer.Done;
            if (!done && now - _asked < Patience) return;
            _answer = null;
            if (!done) Fail(OldPhotosService.NoAnswer);
            else if (answer.Failed) Fail(OldPhotosService.Why(answer.Problem, OldPhotosService.NotLoaded));
            else Attempt(() => Take(_read(answer), now));
            return;
        }
        var first = _old || !Known;
        if (!mayAsk || !first && !_wantsMore) return;
        (_asksMore, _old, _wantsMore, _asked) = (!first, false, false, now);
        Attempt(() => _answer = new OldAnswer(_ask(first ? null : _next)));
    }

    private void Attempt(Action act)
    {
        try { act(); }
        catch (Exception ex)
        {
            _log(ex);
            Fail(OldPhotosService.NotLoaded);
        }
    }

    private void Take((List<T> Items, string? Next) came, float now)
    {
        var next = string.IsNullOrEmpty(came.Next) || _asksMore && came.Next == _next ? null : came.Next;
        Items = _asksMore && Items is not null ? Items.Concat(came.Items).ToList() : came.Items;
        (_next, Problem, Came) = (next, null, now);
        Version++;
        _tell(came.Items.Count, now - _asked);
    }

    private void Fail(string problem)
    {
        _tell(-1, 0);
        if (_asksMore) { _next = null; return; }
        if (Items is not null) return; // better old than nothing
        Problem = problem;
        Version++;
    }

    /// <summary>The items in some order or without some, put together only
    /// when that or they changed.</summary>
    public List<T> Arranged(string order, Func<IEnumerable<T>, IEnumerable<T>> arrange)
    {
        if (Items is null) return new();
        if (_arranged.Version != Version || _arranged.Order != order) _arranged = (order, Version, arrange(Items).ToList());
        return _arranged.Items;
    }
}

/// <summary>A list whose items are only put together when they are on show:
/// the name of each player in it would be a request.</summary>
internal sealed class OldPhotosShown<T> : IReadOnlyList<T>
{
    private readonly Func<int, T> _at;
    public OldPhotosShown(int count, Func<int, T> at) => (Count, _at) = (count, at);
    public int Count { get; }
    public T this[int i] => _at(i);
    public IEnumerator<T> GetEnumerator() { for (var i = 0; i < Count; i++) yield return _at(i); }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

internal abstract class OldPhotosService
{
    public const string NoAnswer = "The server didn't answer. Try again in a moment.", NotLoaded = "This couldn't be loaded. Try again in a moment.", Trouble = "That didn't work. Try again in a moment.";
    protected const string ImageService = "KLJOGJHBONK", RoomService = "IBEOONPEELF", ClubService = "IKMMOCKDKAF", Image_ = "KLJOGJHBONK+ICOFKEGOGOD", Room_ = "NEMINAEBALC";
    private const int AtOnce = 8, MostHeld = 200;
    /// <summary>After this long, what is there loads anew when the menu opens.</summary>
    private const float Fresh = 60;

    protected static readonly CultureInfo Words = CultureInfo.InvariantCulture;

    protected readonly OldWatchUi Ui;
    protected readonly OldModels Models;
    private readonly string _menu;
    private readonly Dictionary<string, OldPhotosHeld> _held = new();
    private readonly HashSet<string> _told = new(), _doing = new();
    private bool _away;

    protected OldPhotosService(OldWatchUi ui, string menu, Action<string> says) => (Ui, _menu, Models) = (ui, menu, new(ui, says));

    protected float Now => Plex.Now(Ui);
    protected static long Me => OldPlayers.Me;

    public virtual void Close()
    {
        Models.Drop();
        _away = true;
    }

    // ── What is kept ──

    /// <summary>A list by its name, asked for the first time it's looked at.</summary>
    /// <param name="kind">What it is, for the log.</param>
    protected OldPhotosHeld<T> Keep<T>(string key, string kind, Func<string?, object> ask, Func<OldAnswer, (List<T>, string?)> read, bool small = false)
    {
        var now = Now;
        if (_away)
        {
            _away = false;
            foreach (var old in _held.Values.Where(h => now - h.Came > Fresh)) old.Again();
        }
        if (_held.GetValueOrDefault(key) is not OldPhotosHeld<T> held)
        {
            if (_held.Count >= MostHeld)
                foreach (var gone in _held.Where(h => now - h.Value.Seen > 30 && !h.Value.Asking).Select(h => h.Key).ToList()) _held.Remove(gone);
            _held[key] = held = new(ask, read, (count, seconds) => Tell(kind, count, seconds), ex => Log(kind, ex)) { Small = small };
        }
        held.Seen = now;
        held.Look(now, !small || HasTurn());
        return held;
    }

    private bool HasTurn()
    {
        var now = Now;
        var on = 0;
        foreach (var held in _held.Values)
        {
            if (!held.Small || !held.Asking) continue;
            if (now - held.Seen > 1) held.Look(now, false); // nobody else looks at it any more
            if (held.Asking) on++;
        }
        return on < AtOnce;
    }

    /// <summary>One thing, as a list of one; empty if there is none.</summary>
    protected OldPhotosHeld<T> KeepOne<T>(string key, string kind, Func<object> ask, string type, Func<object, T> read) =>
        Keep<T>(key, kind, _ => ask(), answer => (answer.As(OldGame.Type(type)) is { } it ? new List<T> { read(it) } : new(), null), true);

    protected OldPhotosHeld<T> KeepAll<T>(string key, string kind, Func<object> ask, string type, Func<object, T> read, string list = "List") =>
        Keep<T>(key, kind, _ => ask(), answer => (All(answer, type, list).Select(read).ToList(), null));

    protected static IEnumerable<object> All(OldAnswer answer, string type, string list = "List") => OldGame.Items(answer.As(OldGame.ListOf(OldGame.Type(type), list)));

    protected void Renew(string start)
    {
        foreach (var (key, held) in _held)
            if (key.StartsWith(start, StringComparison.Ordinal)) held.Again();
    }

    /// <summary>The lists there are whose names start like this.</summary>
    protected List<OldPhotosHeld<T>> Kept<T>(string start) => _held.Where(h => h.Key.StartsWith(start, StringComparison.Ordinal)).Select(h => h.Value).OfType<OldPhotosHeld<T>>().ToList();

    // ── Doing things ──

    /// <summary>One request, and what comes of it, even if the menu is closed
    /// by then.</summary>
    /// <param name="ended">Gets the problem, or null and the answer.</param>
    protected void Send(string what, Func<object> start, Action<string?, OldAnswer?> ended)
    {
        OldAnswer answer;
        try { answer = new OldAnswer(start()); }
        catch (Exception ex)
        {
            Log(what, ex);
            ended(Trouble, null);
            return;
        }
        OldWaiting.Then(Ui, answer, a =>
        {
            // Nothing may escape from here: others are waiting in the same list.
            try { ended(a is null ? NoAnswer : a.Failed ? Why(a.Problem) : null, a); }
            catch (Exception ex) { Log(what, ex); }
        });
    }

    /// <summary>Does something once at a time.</summary>
    /// <param name="worked">Puts right what is known already.</param>
    protected void Do(string what, Action<string?> done, Func<object> start, Action? worked = null)
    {
        if (!_doing.Add(what)) { done("One moment. The last thing isn't done yet."); return; }
        Send(what, start, (problem, _) =>
        {
            _doing.Remove(what);
            if (problem is null)
            {
                try { worked?.Invoke(); }
                catch (Exception ex) { Log(what, ex); }
            }
            done(problem);
        });
    }

    /// <summary>For what answers at once.</summary>
    protected void Attempt(string what, Action<string?> done, Action act)
    {
        try { act(); }
        catch (Exception ex)
        {
            Log(what, ex);
            done(Trouble);
        }
    }

    /// <summary>The server's words if they are meant for people.</summary>
    internal static string Why(string problem, string otherwise = Trouble)
    {
        var text = problem.Trim(' ', ';', '\n');
        return text.Length is > 3 and < 140 && text.Contains(' ') && !char.IsDigit(text[0]) && !text.Contains("Exception") && !text.Contains("HTTP") && text.IndexOfAny(new[] { '{', '<', '/', '\n' }) < 0 ? text : otherwise;
    }

    protected void Tell(string kind, int count, float seconds)
    {
        if (!_told.Add(count < 0 ? kind + " failed" : kind)) return;
        if (count < 0) Mod.Log.Warning($"[menus] {_menu}: {kind} couldn't be loaded");
        else Mod.Log.Msg($"[menus] {_menu}: {kind}: {count} in {seconds.ToString("0.0", Words)} s");
    }

    protected void Log(string what, Exception ex)
    {
        while (ex is TargetInvocationException { InnerException: { } inner }) ex = inner;
        if (_told.Add($"{what} {ex.GetType().Name}")) Mod.Log.Warning($"[menus] {_menu}: {what}: {ex.GetType().Name}: {ex.Message}");
    }

    protected T Or<T>(string what, T otherwise, Func<T> read) => OldGame.Or($"{_menu}: {what}", otherwise, read);

    // ── Reading the game's things ──

    protected static object Ask(string service, string method, params object?[] args) =>
        OldGame.Static(service, method, args) ?? throw new InvalidOperationException($"{method} gave nothing to wait for");

    /// <summary>A service the game keeps in its container, by its interface.</summary>
    protected static object Service(string type)
    {
        var container = OldGame.Static("GOBKBBJHBCO", "OICLHHKAKJL") ?? throw new InvalidOperationException("the game has no services yet");
        var find = container.GetType().GetMethods().First(m => m.Name == "HEJAGBNBHFE" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
        return find.MakeGenericMethod(OldGame.Type(type)).Invoke(container, new object?[] { null }) ?? throw new InvalidOperationException($"there is no {type} yet");
    }

    /// <summary>The wrappers don't take null for an empty Nullable.</summary>
    protected static object None(Type of) => OldGame.Nothing(of);
    protected static object Some(int number) => OldGame.Some(typeof(int), number);

    protected static object Longs(IEnumerable<long> numbers, string kind)
    {
        var list = Activator.CreateInstance(OldGame.ListOf(typeof(long)))!;
        foreach (var number in numbers) OldGame.Call(list, "Add", number);
        return Game.As(list, OldGame.ListOf(typeof(long), kind));
    }

    protected static long Long(object it, string getter) => Convert.ToInt64(OldGame.Plain(OldGame.Call(it, getter)) ?? 0);
    protected static long LongOrNone(object it, string getter) => OldGame.Maybe(OldGame.Call(it, getter)) is { } n ? Convert.ToInt64(n) : 0;
    protected static string Text(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) as string ?? "";
    protected static bool Yes(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) is true;
    protected static string? Image(object it, string getter) => Text(it, getter) is { Length: > 0 } name ? name : null;
    protected static DateTime? Time(object it, string getter) => OldGame.Time(OldGame.Call(it, getter)) is { Year: > 1 } time ? time : null;
    protected static string Day(DateTime? at) => at?.ToString("M/d/yyyy", Words) ?? "";

    /// <summary>Whether the account may see what other players made.</summary>
    protected bool SeesCreations => _sees ??= Or("what may be seen", true, () => OldGame.Static("JELENGCOCLA", "BIPMIENEACF") is not false);
    private bool? _sees;

    /// <summary>The room the player is in; 0 without one.</summary>
    protected static long Here => OldGame.Static("RecNet.Matchmaking", "PLJAKMDEAEG") is { } room ? Long(room, "JDMFAGDAABC") : 0;

    /// <summary>A photo as a list has it.</summary>
    protected sealed record Shot(long Id, string Name, long Taker, int Cheers, int Access, DateTime? Taken);

    protected static Shot ReadShot(object it) => new(Long(it, "ECKNNMEEKDJ"), Text(it, "LBODOGDPCIG"), Long(it, "JIMFICDIGGM"), (int)Long(it, "DIOBGJLKJKI"), (int)Long(it, "DPBLLFOLCEA"), Time(it, "KNFOANAFIFN"));

    protected const int Public = 1, PublicWithMe = 2, NewestFirst = 0, MostCheers = 1, OldestFirst = 2, PartSize = 40;

    /// <summary>One's own photos, newest first. The game would keep what it
    /// has for an hour; it's kept here already, for less.</summary>
    protected OldPhotosHeld<Shot> MyShots() => KeepAll("photos mine", "my photos", () =>
    {
        OldGame.Static(ImageService, "DEEKFKAFGFO");
        return Ask(ImageService, "JENIAPNJOFC", NewestFirst);
    }, Image_, ReadShot);

    protected OldPhotosHeld<Shot> RoomShots(long room, int sort, int which = Public)
    {
        var from = 0;
        return Keep<Shot>($"photos room {room} {sort} {which}", "photos of a room", next =>
            Ask(ImageService, "GDOJILIOCMJ", room, sort, which, Some(from = int.Parse(next ?? "0", Words)), Some(PartSize)), answer =>
        {
            var shots = All(answer, Image_).Select(ReadShot).ToList();
            return (shots, shots.Count < PartSize ? null : (from + shots.Count).ToString(Words));
        });
    }
}
