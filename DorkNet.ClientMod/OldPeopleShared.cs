// What the People, More, Notifications and Report pages need of the game alike.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace DorkNet.ClientMod;

internal static class OldPeopleShared
{
    public const string Trouble = "That didn't work. Try again in a moment.";

    /// <summary>A button that fails says so, and the page stays as it is.</summary>
    public static void Attempt(string menu, Action<string?> done, Action act)
    {
        try { act(); }
        catch (Exception ex)
        {
            while (ex is TargetInvocationException { InnerException: { } inner }) ex = inner;
            Mod.Log.Warning($"[menus] {menu}: a button failed: {ex.GetType().Name}: {ex.Message}");
            done(Trouble);
        }
    }

    /// <summary>Tells the page how a request of the game's ended.</summary>
    public static void Then(OldWatchUi ui, object? promise, Action<string?> done)
    {
        if (promise is null) { done(null); return; }
        OldWaiting.Then(ui, new OldAnswer(promise), end => done(end is null ? "No answer came. Try again in a moment." : end.Failed ? Why(end.Problem) : null));
    }

    /// <summary>The server's words if they are meant for people.</summary>
    public static string Why(string problem) => problem.Length is > 0 and < 120 && problem.Contains(' ') && !problem.Contains("Exception") && !problem.Contains('{') ? problem : Trouble;

    public static int Whole(object? number) => Convert.ToInt32(OldGame.Plain(number) ?? 0);
    public static string Words(object it, string getter) => OldGame.Plain(OldGame.Call(it, getter)) as string ?? "";
    public static string? Image(object it, string getter) => Words(it, getter) is { Length: > 0 } name ? name : null;

    /// <summary>One of the game's managers.</summary>
    public static object One(string type) => OldGame.Static(type, "get_Instance") ?? throw new InvalidOperationException($"there is no {type} yet");

    /// <summary>A service the game keeps in its container, by its interface.</summary>
    public static object Service(string type)
    {
        var container = OldGame.Static("GOBKBBJHBCO", "OICLHHKAKJL")!;
        var find = container.GetType().GetMethods().First(m => m.Name == "HEJAGBNBHFE" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
        return find.MakeGenericMethod(OldGame.Type(type)).Invoke(container, new object?[] { null }) ?? throw new InvalidOperationException($"there is no {type} yet");
    }

    /// <summary>My party; null between rooms. I have one even when I'm alone in it.</summary>
    public static object? Party() =>
        OldGame.Static("Player", "get_LocalPlayerExists") is true && OldGame.Static("Player", "get_LocalPlayer") is { } me ? OldGame.Get(me, "PlayerParty") : null;

    /// <summary>Whether someone's presence is in the very room I am in. (The
    /// game's own comparison of two rooms, DCIJHIPJHOB, answers whether they differ.)</summary>
    public static bool InMyRoom(object? presence)
    {
        static long Number(object? room) => room is null ? 0 : Convert.ToInt64(OldGame.Plain(OldGame.Call(room, "BENNFKJBEPG")) ?? 0);
        var here = Number(OldGame.Static("RecNet.Matchmaking", "JHCBBGAFJEB"));
        return here != 0 && presence is not null && Number(OldGame.Call(presence, "BICDEJKNNKA")) == here;
    }

    /// <summary>Under 13; null while that isn't known yet.</summary>
    public static bool? Junior() => OldPlayers.Find(OldPlayers.Me)?.Junior;

    /// <summary>A list of players from the game's own model. Its source goes
    /// in last: that is what starts it, and a source of 0 would search.</summary>
    public static OldModel Accounts(OldModels models, string name, int source, int order) => models.Need(name, "RRUI.Data.AccountListModel", it =>
    {
        OldGame.Set(it, "includeJuniors", true);
        OldGame.Set(it, "includeOffline", true);
        OldGame.Set(it, "includeLocalPlayerPartyMembers", true);
        OldGame.Set(it, "sortCriteria", order);
        OldGame.Set(it, "Source", source);
    });
}

/// <summary>What was asked for and has no answer of its own: it's done once
/// it shows in the game, and went wrong if it doesn't for a while.</summary>
internal sealed class OldPeopleDoings
{
    private const float Patience = 8, LookSeconds = 0.25f;
    private readonly List<(Func<bool> Shows, float Until, Action<string?> Done)> _all = new();
    private float _next;

    public void Add(float now, Func<bool> shows, Action<string?> done) => _all.Add((shows, now + Patience, done));

    /// <summary>When the page closes. Whoever waits is told, or a button
    /// would stay switched off.</summary>
    public void Clear()
    {
        var left = _all.ToList();
        _all.Clear();
        foreach (var doing in left) doing.Done("The page closed before this was done. Look whether it worked.");
    }

    /// <summary>Call this whenever the page reads something; true a few times
    /// a second.</summary>
    public bool Look(float now)
    {
        if (now < _next) return false;
        _next = now + LookSeconds;
        foreach (var doing in _all.ToList())
        {
            var shows = OldGame.Or("what a button did", false, doing.Shows);
            if (!shows && now < doing.Until) continue;
            _all.Remove(doing);
            doing.Done(shows ? null : OldPeopleShared.Trouble);
        }
        return true;
    }
}
