// The game's A/B tests, answered by the DorkNet server and by the player.
//
// Rec Room ran its tests on Statsig, and the whole Statsig SDK ships in the
// client. At startup (and again after sign-in) it posts the player to
// <base>/initialize and gets back every test's values; screens then look them
// up by name. The SDK stays off as long as the server sends no StatSigKey in
// api/config/v1/amplitude, and every test keeps the default built into the game.
//
// The server must never send that key: a client without this mod would then
// contact the real statsigapi.net with the player's id. So the key comes from
// here, together with the address:
//   • The game asks the API server for api/config/v1/amplitude right before it
//     starts the SDK. That request gives us the server's address, whatever its
//     host names look like (HttpSendOrigin_Prefix).
//   • Just before the SDK starts, its base address (a static string) is pointed
//     at that server, and only once that is confirmed does it get a key
//     (StatsigInit_Prefix).
// If any of that fails the key stays as it was and the tests stay off.
//
// The server's values are set in the admin panel. A player can have their own
// on top, from the watch's settings (SplitTestsPage). The SDK reads every
// answer, saved or fresh, with one method (NJHMIDKCDBL.IEBGNNIGACJ), so that's
// where they go in, and calling it again brings a change into the running game.
// What the SDK saves is still the server's answer, without them.
//
// Open pages have to be told (Tick). A page has a part for each choice, and each
// part hides or shows itself; but it looks only when it appears, so the hidden
// ones would never notice, and the page ended up with neither.
//
// See docs/recroom-2023-split-tests.md. Game types go through reflection: this
// project never references game assemblies.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DorkNet.ClientMod;

internal static class SplitTests
{
    // Requested by the game just before it starts Statsig.
    private const string ConfigPath = "/api/config/v1/amplitude";

    // The SDK refuses a key that doesn't start with "client-" or "test-".
    // Not a secret: the server doesn't check it.
    private const string Key = "client-dorknet";

    private static string? _origin;
    private static bool _off;

    // The player's own values, and what they go on top of.
    private static string? _file;
    private static JsonObject _own = new();
    private static string _atStart = "{}";
    private static object? _store; // the SDK's; a new one after sign-in
    private static MethodInfo? _parse;
    private static string? _answer;
    private static bool _parsing;

    // What tells the open pages.
    private static int _told;
    private static Type? _model;
    private static MethodInfo? _find, _refresh;

    /// <summary>Whether the SDK runs, so that a value has any effect.</summary>
    public static bool Running => _store is not null;

    /// <summary>Goes up when a value changes, here or on the server.</summary>
    public static int Version { get; private set; }

    /// <summary>Reads the player's own values from last time, and loads the
    /// game's types: they are looked up in the assemblies loaded so far, and
    /// nothing else in the mod needs these.</summary>
    public static void Prepare(string file)
    {
        _file = file;
        try
        {
            if (File.Exists(file)) _own = JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? throw new JsonException("not an object");
            _atStart = _own.ToJsonString();
            if (_own.Count > 0) Mod.Log.Msg($"[tests] {_own.Count} of your own, from {Path.GetFileName(file)}");
        }
        catch (Exception ex)
        {
            // Kept for the player: the next change would write over it.
            Mod.Log.Warning($"[tests] can't read {Path.GetFileName(file)}, so none of your own: {ex.Message}");
            try { File.Copy(file, file + ".broken", overwrite: true); }
            catch (Exception copy) { Mod.Log.Warning($"[tests] can't keep a copy of it: {copy.Message}"); }
        }
        foreach (var name in new[] { "Il2CppStatsigUnity.Runtime", "Il2CppRecRoom.Analytics.Runtime" })
        {
            try { Assembly.Load(name); }
            catch (Exception ex) { Mod.Log.Warning($"[tests] {name} could not be loaded: {ex.Message}"); }
        }
    }

    // ── The server's values ───────────────────────────────────────────────

    /// <summary>Harmony prefix on BestHTTP.HTTPRequest.Send. Registered after
    /// the host rewrite, so it sees the address the request really goes to.</summary>
    public static void HttpSendOrigin_Prefix(object __instance)
    {
        if (_off || _origin is not null) return;
        try
        {
            var uri = Get(__instance, "Uri");
            if (uri is null || Get(uri, "AbsolutePath") is not string path
                || !path.EndsWith(ConfigPath, StringComparison.OrdinalIgnoreCase)) return;
            var host = Get(uri, "Host") as string;
            // Still Rec Room's own host: not a DorkNet server.
            if (string.IsNullOrEmpty(host) || host.EndsWith(".rec.net", StringComparison.OrdinalIgnoreCase)) return;
            _origin = $"{Get(uri, "Scheme")}://{host}:{Get(uri, "Port")}";
        }
        catch (Exception ex) { TurnOff("reading the server's address", ex); }
    }

    /// <summary>Harmony prefix on the game's Statsig wrapper,
    /// OAJFPCDMCGN.ODGJJHFNDHJ(key, environment, user).</summary>
    public static void StatsigInit_Prefix(ref string __0)
    {
        if (_off) return;
        try
        {
            if (_origin is null)
            {
                Mod.Log.Warning("[tests] the server's address is not known; the game's A/B tests stay off");
                return;
            }
            // StatsigUnity's constants. Touching the type runs its static
            // constructor, so the default can't overwrite ours later.
            var address = Mod.ResolveType("LOOMMFFDJCJ")?.GetProperty("PNHPNFGKOKB", BindingFlags.Public | BindingFlags.Static)
                ?? throw new MissingMemberException("Statsig's base address was not found");
            var target = _origin + "/statsig/v1";
            address.SetValue(null, target);
            if (address.GetValue(null) as string != target)
                throw new InvalidOperationException("Statsig's base address did not change");
            __0 = Key;
            Mod.Log.Msg("[tests] the game's A/B tests come from the server");
        }
        catch (Exception ex) { TurnOff("starting them", ex); }
    }

    // ── The player's own ──────────────────────────────────────────────────

    /// <summary>Harmony prefix on the SDK's NJHMIDKCDBL.IEBGNNIGACJ(answer),
    /// which replaces every value it has by the ones in there.</summary>
    public static void AnswerParsed_Prefix(object __instance, ref string __0, MethodBase __originalMethod)
    {
        if (_parsing) return; // our own call, with them in it
        try
        {
            (_store, _answer, _parse) = (__instance, __0, __originalMethod as MethodInfo);
            Version++;
            if (_own.Count > 0) __0 = SplitTestValues.Merge(__0, _own);
        }
        catch (Exception ex) { Mod.Log.Warning($"[tests] your own are left out: {ex.Message}"); }
    }

    public static JsonNode? Own(string test, string setting) => SplitTestValues.Get(_own, test, setting);
    public static JsonNode? FromServer(string test, string setting) => SplitTestValues.FromServer(_answer, test, setting);
    public static bool AnyOwn => _own.Count > 0;

    /// <summary>Whether they're others than the game started with. It looks
    /// some up only then, such as which kind of watch to make.</summary>
    public static bool NeedsRestart => _own.ToJsonString() != _atStart;

    /// <summary>Null goes back to the server's value, or the game's.</summary>
    public static void Set(string test, string setting, JsonNode? value)
    {
        SplitTestValues.Set(_own, test, setting, value);
        Changed();
    }

    /// <summary>Several at once, all of the same test.</summary>
    public static void Set(string test, IEnumerable<(string Setting, JsonNode? Value)> values)
    {
        foreach (var (setting, value) in values) SplitTestValues.Set(_own, test, setting, value);
        Changed();
    }

    public static WatchStyle.Style Watch => WatchStyle.Of(_own);

    /// <summary>Whether the game runs with the old watch.</summary>
    public static bool OldWatch => WatchStyle.IsOld(_own);

    public static void Reset()
    {
        _own = new JsonObject();
        Changed();
    }

    private static void Changed()
    {
        Version++;
        if (_file is not null)
        {
            // Never half a file, also when the game is killed.
            var made = _file + ".new";
            File.WriteAllText(made, _own.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(made, _file, overwrite: true);
        }
        if (_store is null || _parse is null) return;
        _parsing = true;
        try { _parse.Invoke(_store, new object[] { SplitTestValues.Merge(_answer, _own) }); }
        finally { _parsing = false; }
    }

    // ── The open pages ────────────────────────────────────────────────────

    /// <summary>After a change, has every page look at the tests again. One
    /// that isn't showing does it when it's next opened.</summary>
    public static void Tick()
    {
        if (_told == Version || _off) return;
        _told = Version;
        try
        {
            if (_find is null)
            {
                _model = Mod.ResolveType("RRUI.Models.Statsig.StatsigModel") ?? throw new MissingMemberException("the pages' tests were not found");
                _refresh = _model.GetMethod("LNPEMMMGCPC", Type.EmptyTypes) ?? throw new MissingMemberException("the pages can't be told");
                _find = Mod.ResolveType("UnityEngine.Object")?.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "FindObjectsOfType" && !m.IsGenericMethodDefinition
                                         && m.GetParameters() is { Length: 2 } ps && ps[1].ParameterType == typeof(bool))
                    ?? throw new MissingMemberException("the pages can't be looked for");
            }
            var pages = _find.Invoke(null, new[] { Game.TypeOf(_model!), true })!;
            for (var i = 0; i < Game.Count(pages); i++)
                if (Game.Item(pages, i) is { } page) _refresh!.Invoke(Game.As(page, _model!), null);
        }
        catch (Exception ex) { Mod.Log.Warning($"[tests] open pages don't show the change: {(ex.InnerException ?? ex).Message}"); }
    }

    // ── The old backpack ──────────────────────────────────────────────────

    // A setting of the game picks it, not a test. These do what the game does
    // when that setting is off.

    /// <summary>Harmony prefix on AGUI.StackedUI.RRUIRootScreen
    /// .ShowScreenAndGoToBackpack(newHistory).</summary>
    public static bool Backpack_Prefix(object __instance) => !OpenOldBackpack(__instance, null);

    /// <summary>Harmony prefix on its .ShowScreenAndGoToBackpackOther.</summary>
    public static bool BackpackOther_Prefix(object __instance) => !OpenOldBackpack(__instance, "Button_SetOtherDisplayMode");

    private static bool OpenOldBackpack(object screen, string? tab)
    {
        if (!WatchStyle.IsOld(_own)) return false;
        try
        {
            var type = Mod.ResolveType("AGUI.StackedUI.BackpackScreen");
            // The property itself has another name in this version.
            if (type is null || screen.GetType().GetMethod("get_UIBase", Type.EmptyTypes)?.Invoke(screen, null) is not { } watch) return false;
            var page = watch.GetType().GetMethod("GetFlowByType", Type.EmptyTypes)?.MakeGenericMethod(type).Invoke(watch, null);
            var open = watch.GetType().GetMethods().FirstOrDefault(m => m.Name == "PushFlow" && !m.IsGenericMethodDefinition);
            if (page is null || open is null) return false;
            open.Invoke(watch, new[] { page, null });
            if (tab is not null) type.GetMethod(tab, Type.EmptyTypes)?.Invoke(page, null);
            return true;
        }
        catch (Exception ex)
        {
            Mod.Log.Warning($"[tests] the old backpack can't be opened: {(ex.InnerException ?? ex).Message}");
            return false;
        }
    }

    private static object? Get(object target, string property)
        => target.GetType().GetProperty(property, BindingFlags.Public | BindingFlags.Instance)?.GetValue(target);

    private static void TurnOff(string what, Exception ex)
    {
        _off = true;
        var cause = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
        Mod.Log.Warning($"[tests] {what} failed; the game's A/B tests stay off: {cause.GetType().Name}: {cause.Message}");
    }
}
