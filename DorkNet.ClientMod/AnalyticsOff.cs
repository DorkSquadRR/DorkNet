// Turns off everything in the game that only counts what the player does.
//
// Nobody reads any of it on a DorkNet server, and it costs time: the queue of
// usage statistics alone had grown to 8 MB after half a year, and the game wrote
// all of it to disk again each time a button counted something, which held the
// game still for half a second. Each part is stopped where it starts:
//   • Usage statistics (Amplitude, with a copy to RudderStack). The game has its
//     own switch for them, which it uses after too many failed uploads. With it
//     off nothing is queued, sent or written, and whoever waits for a statistic
//     is told at once that it is done, so login and quitting don't wait.
//     The queue's save and load are blocked too, in case the switch is missing.
//     A file from before is neither read nor changed.
//   • Statsig's record of which A/B tests the player saw. The tests themselves
//     (SplitTests) get their values another way and are not touched.
//   • The game's own reports to data/event and data/heartbeat, with the frame
//     and memory measurements made only for the latter. The heartbeat that shows
//     a player as online is a different one.
//   • The count of the room's circuits that goes with every new or saved room. In a
//     room whose circuits didn't load the count fails, and with it the game took
//     a room it had just made for a failure.
//   • Gamesight, which told advertisers about new players.
//   • Unity's statistics, performance and crash reports. Unity starts these on
//     its own time and can turn them on again, so they are watched for a while
//     after the start (Tick).
//
// Game types go through reflection: this project never references game assemblies.
using System;
using System.Collections.Generic;
using System.Reflection;

namespace DorkNet.ClientMod;

internal static class AnalyticsOff
{
    public const string Client = "AmplitudeAnalytics.AmplitudeAnalyticsClient", Switch = "JBHEEHEBNGL";
    public const string Queue = Client + "+AGKCMOPDFEG", Save = "BDBIMGGMAKJ", Load = "OOBPLMJIBAD";
    public const string TestLog = "StatsigUnity.EventLogger", TestLogAdd = "EHIBNOBKILC";
    public const string Report = "AECHFFAPJAO+CGOMGMFAIIP", ReportSend = "PBBKFBGHPNI";
    public const string Heartbeat = "AECHFFAPJAO+FFIKCDLJDHC", HeartbeatStart = "NNCGDPFDHEO";
    public const string Metrics = "RecRoom.Metrics.MetricsTracker", MetricsStart = "StartRecorders";
    public const string Circuits = "RecRoom.CircuitsV2.CircuitsV2Manager", CircuitsCount = "AddRoomSaveProperties";
    public const string Gamesight = "PHAGCKNFLJJ", GamesightEvent = "INICNMHNEKG", GamesightPurchase = "NDDEBLLIADL";

    // The game's promise that is already kept.
    private const string Promise = "MAMJDBJDFAF", Kept = "MJFDJMCCGDA";
    private static MethodInfo? _kept;

    private static readonly List<(string Type, string Property)> _unity = new()
    {
        ("UnityEngine.Analytics.Analytics", "enabled"),
        ("UnityEngine.Analytics.Analytics", "deviceStatsEnabled"),
        ("UnityEngine.Analytics.PerformanceReporting", "enabled"),
        ("UnityEngine.CrashReportHandler.CrashReportHandler", "enableCaptureExceptions"),
    };
    private const int LookEvery = 5_000, LookFor = 300_000; // ms
    private static long _started, _nextLook;
    private static readonly HashSet<string> _refused = new();

    /// <summary>Loads the game's types: they are looked up in the assemblies
    /// loaded so far.</summary>
    public static void Prepare()
    {
        foreach (var name in new[]
        {
            "Il2CppRecRoom.Analytics.Runtime", "Il2CppStatsigUnity.Runtime", "Il2CppRecNet.Runtime", "Il2CppRecRoom.Promises.Runtime",
            "UnityEngine.UnityAnalyticsModule", "UnityEngine.PerformanceReportingModule", "UnityEngine.CrashReportingModule",
        })
        {
            try { Assembly.Load(name); }
            catch (Exception ex) { Mod.Log.Warning($"[analytics] {name}: {ex.Message}"); }
        }
    }

    /// <summary>Uses the game's own switch for its usage statistics. It has to
    /// happen before the game starts them.</summary>
    public static bool SwitchOff()
    {
        try
        {
            if (Property(Client, Switch) is not { } on)
            {
                Mod.Log.Warning("[analytics] the switch for usage statistics is missing");
                return false;
            }
            var before = on.GetValue(null);
            on.SetValue(null, false);
            if (before is true && on.GetValue(null) is false) return true;
            Mod.Log.Warning($"[analytics] the switch for usage statistics went from {before} to {on.GetValue(null)}");
        }
        catch (Exception ex) { Mod.Log.Warning($"[analytics] usage statistics stay on: {(ex.InnerException ?? ex).Message}"); }
        return false;
    }

    /// <summary>Turns Unity's own reports off whenever they are on, during the
    /// first minutes.</summary>
    public static void Tick()
    {
        var now = Environment.TickCount64;
        if (_unity.Count == 0 || now < _nextLook) return;
        _nextLook = now + LookEvery;
        if (_started == 0) _started = now;
        if (now - _started > LookFor)
        {
            foreach (var (type, property) in _unity)
                if (_refused.Contains(type + property)) Mod.Log.Warning($"[analytics] Unity's {type.Substring(type.LastIndexOf('.') + 1)}.{property} stayed on");
            _unity.Clear();
            return;
        }

        for (var i = _unity.Count - 1; i >= 0; i--)
        {
            var (type, property) = _unity[i];
            var name = $"{type.Substring(type.LastIndexOf('.') + 1)}.{property}";
            try
            {
                var on = Property(type, property) ?? throw new MissingMemberException("not found");
                if (on.GetValue(null) is not true) continue; // off, or Unity hasn't started it yet
                on.SetValue(null, false);
                // Unity may not take it while it is still starting: again next time.
                if (on.GetValue(null) is not false) { _refused.Add(type + property); continue; }
                _refused.Remove(type + property);
                Mod.Log.Msg($"[analytics] off: Unity's {name}");
            }
            catch (Exception ex)
            {
                Mod.Log.Warning($"[analytics] Unity's {name}: {(ex.InnerException ?? ex).Message}");
                _unity.RemoveAt(i);
            }
        }
    }

    private static PropertyInfo? Property(string type, string name) =>
        Mod.ResolveType(type)?.GetProperty(name, BindingFlags.Public | BindingFlags.Static);

    /// <summary>Harmony prefix on what returns nothing and only counts.</summary>
    public static bool AnalyticsOff_Prefix() => false;

    /// <summary>Harmony prefix on sending a report. The caller gets the same
    /// answer as when the server has turned these reports off.</summary>
    public static bool AnalyticsReport_Prefix(ref object __result)
    {
        try
        {
            _kept ??= Mod.ResolveType(Promise)?.GetMethod(Kept, BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
            if (_kept?.Invoke(null, null) is not { } kept) return true;
            __result = kept;
            return false;
        }
        catch { return true; } // no answer to give, so let it be sent
    }
}
