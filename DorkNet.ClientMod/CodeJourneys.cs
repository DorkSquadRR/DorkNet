// Friend codes, and every other code or link that takes the player somewhere
// without loading anything first, never did anything once the game was running.
//
// The game tells a journey to get ready, and only then starts to listen for
// "I am ready". A room says that later, when its details have come. A friend has
// nothing to load and says it at once, and only once, so the game waits forever
// and the page keeps checking the code. Whoever starts to listen too late is
// told again here, a frame later: the listener isn't finished before.
//
// Game types go through reflection: this project never references game assemblies.
using System.Collections.Generic;

namespace DorkNet.ClientMod;

internal static class CodeJourneys
{
    public const string Journey = "EJIBPLOOHMG", Listen = "OKJDHGNJFBP";
    private const string IsReady = "ENIJOPHEOJG";

    private static readonly List<object> Late = new();

    /// <summary>Runs before the game adds a listener for "ready".</summary>
    public static void CodeJourneyReady_Prefix(object __instance, object? __0)
    {
        if (__0 is null) return;
        OldGame.Or("codes: a journey that is ready", 0, () =>
        {
            if (OldGame.Get(__instance, IsReady) is true) Late.Add(__0);
            return 0;
        });
    }

    public static void Tick()
    {
        if (Late.Count == 0) return;
        var told = Late.ToArray();
        Late.Clear();
        foreach (var listener in told) OldGame.Or("codes: going on", 0, () => { OldGame.Call(listener, "Invoke"); return 0; });
    }
}
