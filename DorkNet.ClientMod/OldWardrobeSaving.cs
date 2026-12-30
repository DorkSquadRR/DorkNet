// Whether what the player wears was saved.
//
// The game saves by itself after each change: it sends the whole look, and
// changes made while that is under way go out together in one more. When it
// fails it only writes that down in its log, and the player goes on wearing
// something nobody has saved. So a moment after the last change the server is
// asked what it has. Only if it still has a look from before is that put back
// on, and the player told. This goes on when the watch is closed: Done closes
// it right after the last change.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

internal static class OldWardrobeSaving
{
    private const string Account = "FFFIMAGLKEG";
    private const float Settles = 2.5f, Patience = 20;
    // The parts of a look in what is sent: clothes, face, skin, hair and the rest.
    private static readonly string[] Parts = { "MJDFHAJMKGB", "ABJLIBAOJEP", "FAJIOBFIALD", "LLKDPNDHJPG", "EDGALLOOIBP" };

    /// <summary>The looks that were saved, or on their way, before the changes.</summary>
    private static readonly List<string[]> Earlier = new();
    private static OldWatchUi? _ui;
    private static Action<string>? _says;
    private static OldAnswer? _asked;
    private static float _next, _until;
    private static bool _doubt, _listening;

    /// <summary>Call this right before changing anything.</summary>
    public static void Before()
    {
        if (Or(Sent) is { } look && !Earlier.Any(e => e.SequenceEqual(look))) Earlier.Add(look);
    }

    /// <summary>And this right after.</summary>
    /// <param name="says">Hears that it wasn't saved; may be long after the menu is closed.</param>
    public static void After(OldWatchUi ui, Action<string> says)
    {
        (_ui, _says, _asked, _doubt) = (ui, says, null, false);
        _next = Plex.Now(ui) + Settles;
        _until = _next + Patience;
        if (_listening) return;
        _listening = true;
        OldMenusInGame.Always += Tick;
    }

    private static void Tick()
    {
        if (_ui is null || Earlier.Count == 0) return;
        var now = Plex.Now(_ui);
        if (now < _next) return;
        _next = now + 0.5f;
        try { Look(now); }
        catch (Exception ex)
        {
            Enough();
            OldGame.Or<object?>("wardrobe: whether the look was saved", null, () => throw ex);
        }
    }

    private static void Look(float now)
    {
        if (now > _until) { Enough(); return; }
        if (_asked is null)
        {
            // Still sending, or about to send again.
            if (OldGame.Static(Account, "get_DPFMDOGLLHB") is true || OldGame.Static(Account, "get_GMJFBNHKJFC") is true) return;
            // Nothing is saved while something is only tried on.
            if (OldGame.Static("NIHBBNBICPH", "DIENBCLOAIH") is not { } me || OldGame.Call(me, "ODPJFMEMAPP") is true) { Enough(); return; }
            if (Sent() is not { } last || Earlier.All(e => e.SequenceEqual(last))) { Enough(); return; }
            // The game keeps this answer for 5 minutes: ask the server, not the copy.
            OldGame.Static("LBIIOPNIDAC", "PBGNNIJLBDG", 26, $"api/avatar/v2/{(int)OldPlayers.Me}");
            _asked = new OldAnswer(OldGame.Static(Account, "KAFJNMDBKDB", (int)OldPlayers.Me)!);
            return;
        }
        if (!_asked.Done) return;
        var answer = _asked;
        _asked = null;
        if (answer.Failed || answer.As(OldGame.Type("HHDLNAPEMGP")) is not { } there || Sent() is not { } sent) { Enough(); return; }
        var has = Read(there);
        if (!Earlier.Any(e => IsStill(e, sent, has))) { Enough(); return; }
        if (!_doubt)
        {
            // It may only be slow: once more before anything is taken off.
            (_doubt, _next, _until) = (true, now + Settles, now + Patience);
            return;
        }
        var says = _says;
        Enough();
        OldGame.Static("NIHBBNBICPH", "DDBJJJCPHCN", there);
        Mod.Log.Warning("[menus] wardrobe: the look wasn't saved; the saved one is back on");
        says?.Invoke("That wasn't saved. You're wearing your last saved look again.");
    }

    /// <summary>All that was changed since is as it was in that look.</summary>
    private static bool IsStill(string[] before, string[] sent, string[] has)
    {
        var changed = Enumerable.Range(0, Parts.Length).Where(i => before[i] != sent[i]).ToList();
        return changed.Count > 0 && changed.All(i => has[i] == before[i]);
    }

    private static void Enough()
    {
        Earlier.Clear();
        (_asked, _says, _doubt) = (null, null, false);
    }

    private static string[]? Sent() => OldGame.Static(Account, "get_MGOFIBOMCMN") is { } sent ? Read(sent) : null;
    private static string[] Read(object look) => Parts.Select(part => OldGame.Call(look, part) as string ?? "").ToArray();
    private static T? Or<T>(Func<T?> read) where T : class => OldGame.Or("wardrobe: the look that was saved", null, read);
}
