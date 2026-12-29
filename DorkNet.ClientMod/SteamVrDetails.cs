// What SteamVR's dashboard shows about the game: a name, a description, and a
// wide and a tall picture. Started outside Steam the game has none of them,
// only an entry SteamVR makes up from the exe's name ("system.generated...").
//
// We describe that same entry in an application manifest, so the player's
// SteamVR settings for the game stay with it. It's a temporary one: SteamVR
// forgets it when it closes. An entry of any other kind, like the one of a game
// Steam started, isn't ours to change.
// (2023-03-21: Valve.VR.OpenVR.Applications; tried with SteamVR 2.x)
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace DorkNet.ClientMod;

internal static class SteamVrDetails
{
    private const string MadeUp = "system.generated.", Wide = "steamvr-wide.png", Tall = "steamvr-tall.png";
    private const string Name = "DorkNet", About = "Rec Room on a DorkNet server.";

    private static string? _folder;

    /// <summary>Where the pictures go: SteamVR reads them itself.</summary>
    public static void Prepare(string folder) => _folder = folder;

    /// <summary>Tells SteamVR, once. For when the game is connected to it.</summary>
    public static void Tell()
    {
        if (_folder is not { } folder) return;
        _folder = null; // once
        try
        {
            var b = new Bindings(Mod.ResolveType);
            if (b.Missing.Count > 0) throw new MissingMemberException("this game version lacks " + string.Join(", ", b.Missing));
            var applications = b.Applications.Invoke(null, null) ?? throw new InvalidOperationException("SteamVR has no list of games");
            var key = b.KeyOf(applications, Environment.ProcessId);
            if (!key.StartsWith(MadeUp, StringComparison.Ordinal))
            {
                Mod.Log.Msg($"[logo] SteamVR knows this game as {key}; its name and pictures stay");
                return;
            }

            Directory.CreateDirectory(folder);
            foreach (var picture in new[] { Wide, Tall }) File.WriteAllBytes(Path.Combine(folder, picture), TitleLogo.File(picture));
            var manifest = Path.Combine(folder, "dorknet.vrmanifest");
            File.WriteAllText(manifest, Manifest(key, Environment.ProcessPath!, folder));
            var problem = Convert.ToInt32(b.Add.Invoke(applications, new object[] { manifest, true }));
            Mod.Log.Msg(problem == 0 ? "[logo] SteamVR shows DorkNet's name and pictures for the game" : $"[logo] SteamVR didn't take our name and pictures (error {problem})");
        }
        catch (Exception ex)
        {
            var cause = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
            Mod.Log.Warning($"[logo] SteamVR's details about the game stay as they were: {cause.GetType().Name}: {cause.Message}");
        }
    }

    internal static string Manifest(string key, string game, string pictures)
    {
        var entry = new Dictionary<string, object>
        {
            ["app_key"] = key,
            ["launch_type"] = "binary",
            ["binary_path_windows"] = game,
            ["image_path"] = Path.Combine(pictures, Wide),
            ["image_path_capsule"] = Path.Combine(pictures, Tall),
            ["strings"] = new Dictionary<string, object> { ["en_us"] = new Dictionary<string, string> { ["name"] = Name, ["description"] = About } },
        };
        // Without it SteamVR would lose track of the game's controls.
        var actions = Path.Combine(Path.GetDirectoryName(game)!, Path.GetFileNameWithoutExtension(game) + "_Data", "StreamingAssets", "SteamVR", "actions.json");
        if (File.Exists(actions)) entry["action_manifest_path"] = actions;
        return JsonSerializer.Serialize(new Dictionary<string, object> { ["source"] = "builtin", ["applications"] = new[] { entry } },
            new JsonSerializerOptions { WriteIndented = true });
    }

    internal sealed class Bindings : WatchUi
    {
        private const int Longest = 128; // k_unMaxApplicationKeyLength

        public readonly MethodInfo Applications, Add;
        private readonly MethodInfo _keyOf, _read;
        private readonly Type _text;

        public Bindings(Func<string, Type?> resolve) : base(resolve)
        {
            Applications = M(T("Valve.VR.OpenVR"), "get_Applications");
            var applications = T("Valve.VR.CVRApplications");
            Add = M(applications, "AddApplicationManifest", "String", "Boolean");
            var keyOf = M(applications, "GetApplicationKeyByProcessId", "UInt32", "StringBuilder", "UInt32");
            _text = keyOf?.GetParameters()[1].ParameterType!; // the game's own StringBuilder
            _read = M(_text, "ToString"); // C#'s own would give the type's name
            _keyOf = keyOf!;
        }

        public string KeyOf(object applications, int process)
        {
            var key = Activator.CreateInstance(_text, Longest)!;
            var problem = Convert.ToInt32(_keyOf.Invoke(applications, new[] { (uint)process, key, (uint)Longest }));
            return problem == 0 ? (string)_read.Invoke(key, null)! : throw new InvalidOperationException($"SteamVR doesn't know this game (error {problem})");
        }
    }
}
