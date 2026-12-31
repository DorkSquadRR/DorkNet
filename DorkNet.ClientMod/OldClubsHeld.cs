// What the clubs menu has asked the server for and keeps: a list with its
// parts, or one thing. Nothing is called back: it is looked at while it's on
// show, and what was there stays while it loads anew.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace DorkNet.ClientMod;

internal abstract class OldClubsHeld
{
    public const string NoAnswer = "No answer came. Try again in a moment.";
    protected const float Patience = 20, LookSeconds = .2f;

    /// <summary>What it is, for the log.</summary>
    public string Kind { get; init; } = "";
    /// <summary>Being told no is an answer too, such as for what someone is
    /// in a club they aren't in.</summary>
    public bool MayBeNone { get; init; }
    /// <summary>When it was last on show, and when it last came.</summary>
    public float Seen, Came = float.MinValue;
    /// <summary>Goes up with every change.</summary>
    public int Version { get; protected set; }
    /// <summary>Why there is nothing.</summary>
    public string? Problem { get; protected set; }
    public abstract bool Asking { get; }
    public abstract bool LongList { get; }

    /// <summary>Asks again the next time it's on show.</summary>
    public abstract void Again();
    /// <param name="free">Whether there's room for another request.</param>
    public abstract void Look(float now, Func<bool> free);
}

internal sealed class OldClubsHeld<T> : OldClubsHeld where T : class
{
    private readonly Func<string?, object> _ask;
    private readonly Func<OldAnswer, (List<T> Items, string? Next)> _read;
    private OldAnswer? _answer;
    private bool _old, _wantsMore, _asksMore;
    private string? _next;
    private float _asked, _look = float.MinValue;
    private int _parts;
    private (string Order, int Version, List<T> Items) _arranged = ("", -1, new());

    /// <param name="ask">Gets where the next part starts, or null for the first.</param>
    /// <param name="read">What is in an answer, and where the next part starts.</param>
    public OldClubsHeld(Func<string?, object> ask, Func<OldAnswer, (List<T>, string?)> read) => (_ask, _read) = (ask, read);

    /// <summary>Null while loading, and when it couldn't be loaded.</summary>
    public List<T>? Items { get; private set; }
    public T? One => Items is { Count: > 0 } items ? items[0] : null;
    public bool HasMore => _next is not null;
    public override bool Asking => _answer is not null;
    public override bool LongList => _parts > 1;

    public override void Again()
    {
        _old = true;
        if (Items is null) Problem = null;
    }

    public void More() => _wantsMore = HasMore;

    /// <summary>What it is now, known without asking.</summary>
    public void Put(T one, float now)
    {
        (Items, Problem, Came, _old, _next) = (new() { one }, null, now, false, null);
        _answer = null; // it was asked before this and would undo it
        Version++;
    }

    /// <summary>Changes what is there; nothing if nothing is.</summary>
    public void Change(Action<List<T>> change)
    {
        if (Items is null) return;
        change(Items);
        Version++;
    }

    public override void Look(float now, Func<bool> free)
    {
        if (now < _look) return;
        _look = now + LookSeconds;
        if (_answer is { } answer)
        {
            var done = answer.Done;
            if (!done && now - _asked < Patience) return;
            _answer = null;
            if (!done) Fail(NoAnswer, false);
            else if (answer.Failed) Fail(OldClubsGame.Why(answer.Problem, "This couldn't be loaded. Try again in a moment."), true);
            else Attempt(() => Take(_read(answer), now));
            return;
        }
        var first = _old || Items is null && Problem is null;
        if (!first && !_wantsMore || !free()) return;
        if (_old) OldClubsGame.Forget();
        (_asksMore, _old, _wantsMore, _asked) = (!first, false, false, now);
        Attempt(() => _answer = new OldAnswer(_ask(first ? null : _next)));
    }

    private void Attempt(Action act)
    {
        try { act(); }
        catch (Exception ex)
        {
            while (ex is TargetInvocationException { InnerException: { } inner }) ex = inner;
            OldClubsGame.Log(Kind, ex);
            Fail("This couldn't be loaded. Try again in a moment.", false);
        }
    }

    private void Take((List<T> Items, string? Next) came, float now)
    {
        var next = string.IsNullOrEmpty(came.Next) || _asksMore && came.Next == _next ? null : came.Next;
        Items = _asksMore && Items is not null ? Items.Concat(came.Items).ToList() : came.Items;
        _parts = _asksMore ? _parts + 1 : 1;
        (_next, Problem, Came) = (next, null, now);
        Version++;
        if (!MayBeNone) OldClubsGame.Tell(Kind, came.Items.Count, now - _asked);
    }

    /// <param name="told">The server said no, and not just nothing.</param>
    private void Fail(string problem, bool told)
    {
        if (_asksMore) { _next = null; return; }
        if (MayBeNone && told) Items = null;
        if (Items is not null) return; // better old than nothing
        Problem = problem;
        Version++;
        if (!MayBeNone) OldClubsGame.Tell(Kind, -1, 0);
    }

    /// <summary>The items in some order or without some, put together only
    /// when that or they changed.</summary>
    public List<T> Arranged(string order, Func<IEnumerable<T>, IEnumerable<T>>? arrange)
    {
        if (Items is null) return new();
        if (arrange is null) return Items;
        if (_arranged.Version != Version || _arranged.Order != order) _arranged = (order, Version, arrange(Items).ToList());
        return _arranged.Items;
    }
}

/// <summary>A list whose items are only put together when they are on show:
/// the name of each player in it would be a request.</summary>
internal sealed class OldClubsShown<T> : IReadOnlyList<T>
{
    private readonly Func<int, T> _at;
    public OldClubsShown(int count, Func<int, T> at) => (Count, _at) = (count, at);
    public int Count { get; }
    public T this[int i] => _at(i);
    public IEnumerator<T> GetEnumerator() { for (var i = 0; i < Count; i++) yield return _at(i); }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
