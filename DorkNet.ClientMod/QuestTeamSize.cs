// Raise RRO quest party size past the baked 4 — precisely, only for the
// allowlisted quests (Cfg.QuestMaxTeamSizeRooms).
//
// HOW THE CAP IS REALLY BUILT (cracked from the December dump/ISIL; names
// re-verified against the March-2023 dump — 2023 obfuscated names below):
//   GameConfigurationTool.Awake()
//     → reads its baked `defaultGameConfiguration` (GameConfigurationAsset,
//       a Unity ScriptableObject)
//     → calls GameConfigurationAsset.FIFOMGAOOHH()  ← builds the runtime
//       protobuf GameConfigurationData (GPIGCAJICEF) FROM the asset
//     → stores and applies it to the team manager.
//   Inside FIFOMGAOOHH the build loop reads asset.TeamConfigurations[i]
//   .MaxTeamSize (a typed int struct-array) and writes each straight into a
//   new GameTeamConfigurationData.TeamSize.
//
// So the runtime cap originates from the asset's `TeamConfiguration[]` — a
// READABLE, typed struct array — NOT from anything that needs the obfuscated
// protobuf. Earlier attempts failed because:
//   • bumping the asset on a 2s poll happened AFTER the builder already built &
//     cached the protobuf (timing, not the wrong field);
//   • patching the protobuf getters is impossible — Il2CppInterop doesn't emit
//     the generic RepeatedField<T> getter, and the simple int getter wasn't
//     emitted either.
//
// THE FIX: Harmony-PREFIX GameConfigurationAsset.FIFOMGAOOHH() and bump the
// asset's TeamConfigurations[i].MaxTeamSize to the target IN PLACE, right
// before it builds the protobuf. The built config then carries the new cap and
// the team manager / pre-game roster / open-slots all honour it. Scoped by
// asset.Name to the allowlist (PvP/sandbox configs are left alone).
//
// HOST-AUTHORITATIVE: the quest host builds the config it networks to joiners
// (RpcDeserializeConfig), so the host must run this mod for everyone to see the
// raised cap. (A joiner can't override — that would need the unreachable
// protobuf path.)
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace DorkNet.ClientMod;

internal static class QuestTeamSize
{
    private const BindingFlags BF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    // ── 2023 spawn path (March-2023 ISIL) ───────────────────────────────────
    // GameSpawnManager.HCPLAILIHEL picks a player's spawn point. Only the
    // master calls it (MasterRespawnPlayer / RpcMasterRequestPlayerRespawn),
    // so this half of the fix is host-side too. It reads the
    // player's team and team-player index from the roster entry
    // (GameTeamManager.APPIMMDJDGL → BNBIBPFPJPJ.OJKKEHPBIHD / .JPIHHGBLLNG)
    // and hands them to the filter
    //   KMPAOJGOOCH(IReadOnlyList<GameSpawnPoint> source, KHEIDCNDMDM team,
    //               NBCOFGIKKHM index, EGGHLCBFBBC tag, bool useTag,
    //               bool spectator, HNNPBGDBEIE mode, List<GameSpawnPoint> output)
    // which clears `output`, then keeps each point that passes ALL of:
    //   • the point's own active/state check (pre-game lobby vs playing),
    //   • SupportsGameMode(mode),
    //   • spectator flag == spectator,
    //   • team    == -1 or point.team  (@0x8C) == -1 or point.team  == team,
    //   • index   == -1 or point.index (@0x90) == -1 or point.index == index,
    //   • the custom tag (@0x94) when useTag is set.
    // If the output is empty, HCPLAILIHEL logs "Filtered out all possible
    // spawn points for player … due to spawn point requirement tests. Falling
    // back to arbitrary spawn point." and picks from the RAW source list —
    // which still holds the pre-game lobby points.
    //
    // RRO quest maps only carry start points for index 0-3. With the team cap
    // raised, player 5+ gets INDEX_4+, every quest start point fails the index
    // test, and the arbitrary fallback can drop them back in the lobby when
    // the quest starts. (The earlier backstop copied the raw source into the
    // output, which had the same lobby problem.)
    //
    // FIX: POSTFIX the filter. When the output came back empty for an index
    // ≥ 4, run the client's own filter again with ANY_INDEX (-1). That skips
    // ONLY the index test — state, game mode, spectator, team and tag still
    // apply — so the extra players get the real quest start points and the
    // normal overlap pass/selection mode carries on from there.
    private const int AnyIndex = -1;           // NBCOFGIKKHM.ANY_INDEX
    private const int BakedQuestSpawnSlots = 4; // INDEX_0 … INDEX_3
    private const int SpawnIndexArg = 2;
    private const int SpawnOutputArg = 7;

    [ThreadStatic] private static bool _refiltering;
    private static MethodInfo? _spawnFilter;
    private static Type? _spawnIndexType;
    private static bool _spawnFilterResolved;

    // POSTFIX on GameSpawnManager.KMPAOJGOOCH. `__args` (boxed, by position)
    // is used instead of named/indexed parameters: the obfuscated names are
    // unreliable in the generated interop metadata and the index argument is
    // an interop enum.
    public static void RefilterExtraPlayerSpawn_Postfix(object __instance, object[] __args)
    {
        if (_refiltering) return;
        try
        {
            if (Mod.Cfg.QuestMaxTeamSize <= BakedQuestSpawnSlots) return;
            if (__instance is null || __args is null || __args.Length <= SpawnOutputArg) return;

            var output = __args[SpawnOutputArg];
            if (output is null || Count(output) > 0) return;

            var index = Convert.ToInt32(__args[SpawnIndexArg]);
            if (index < BakedQuestSpawnSlots) return;

            if (!ResolveSpawnFilter()) return;

            var retry = (object[])__args.Clone();
            retry[SpawnIndexArg] = Enum.ToObject(_spawnIndexType!, AnyIndex);
            _refiltering = true;
            try { _spawnFilter!.Invoke(__instance, retry); }
            finally { _refiltering = false; }

            var found = Count(output);
            Mod.Log.Msg(found > 0
                ? $"[questsize] spawn index {index} matched no quest spawn point; re-filtered with ANY_INDEX -> {found} point(s)"
                : $"[questsize] spawn index {index} matched no quest spawn point and ANY_INDEX found none either (game falls back to an arbitrary point)");
        }
        catch (Exception ex)
        {
            Mod.Log.Warning($"[questsize] spawn re-filter failed: {ex.Message}");
        }
    }

    private static bool ResolveSpawnFilter()
    {
        if (_spawnFilterResolved) return _spawnFilter is not null && _spawnIndexType is not null;
        _spawnFilterResolved = true;
        var spawnType = Mod.ResolveType("GameSpawnManager");
        _spawnIndexType = Mod.ResolveType("NBCOFGIKKHM");
        _spawnFilter = spawnType is null ? null : AccessTools.Method(spawnType, "KMPAOJGOOCH");
        if (_spawnFilter is null || _spawnIndexType is null || !_spawnIndexType.IsEnum)
        {
            Mod.Log.Warning("[questsize] spawn re-filter unavailable: GameSpawnManager.KMPAOJGOOCH / NBCOFGIKKHM not found");
            _spawnFilter = null;
            return false;
        }
        return true;
    }

    // PREFIX on GameConfigurationAsset.FIFOMGAOOHH()  (asset → protobuf builder).
    // Logs every config it sees once (name + team sizes) so a test session
    // shows whether the quest's config name matched the allowlist.
    private static readonly HashSet<string> _loggedConfigs = new();

    public static void Build_Prefix(object __instance)
    {
        try
        {
            var target = Mod.Cfg.QuestMaxTeamSize;
            if (target <= 0 || __instance is null) return;

            var name = GetMember(__instance, "Name") as string ?? "";
            var arr = GetMember(__instance, "TeamConfigurations");
            int len = ArrLen(arr);
            var before = new List<int>(len);
            for (int i = 0; i < len; i++) before.Add(ReadInt(ArrItem(arr, i), "MaxTeamSize"));

            var allowed = IsAllowed(name);
            int bumped = 0;
            if (allowed)
            {
                for (int i = 0; i < len; i++)
                {
                    var elem = ArrItem(arr, i);     // boxed TeamConfiguration struct (copy)
                    if (elem is null) continue;
                    int cur = ReadInt(elem, "MaxTeamSize");
                    if (cur > 0 && cur < target &&
                        WriteInt(elem, "MaxTeamSize", target) &&
                        SetArrItem(arr!, i, elem))   // write the mutated struct back
                        bumped++;
                }
            }

            var key = $"{name}|{string.Join(",", before)}";
            if (_loggedConfigs.Add(key))
            {
                var outcome = !allowed ? "not in QuestMaxTeamSizeRooms, left alone"
                    : bumped > 0 ? $"bumped {bumped} team(s) to {target}"
                    : "allowlisted, nothing below target";
                Mod.Log.Msg($"[questsize] config '{name}' teams=[{string.Join(",", before)}]: {outcome}");
            }
        }
        catch (Exception ex) { Mod.Log.Warning($"[questsize] build prefix failed: {ex.Message}"); }
    }

    // ── allowlist matching (normalize: lowercase-alnum, strip filler) ──────
    private static List<string>? _wanted;

    private static bool IsAllowed(string configName)
    {
        _wanted ??= BuildWanted();
        if (_wanted.Count == 0) return false;
        var have = Norm(configName);
        foreach (var w in _wanted)
            if (have.Contains(w)) return true;
        return false;
    }

    private static List<string> BuildWanted()
    {
        var list = new List<string>();
        foreach (var entry in Mod.Cfg.QuestMaxTeamSizeRooms)
        {
            var nrm = Norm(entry);
            if (nrm.Length > 0) list.Add(nrm);
        }
        return list;
    }

    private static string Norm(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var c in s)
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString().Replace("the", "").Replace("for", "").Replace("of", "");
    }

    // ── reflection helpers (Il2CppInterop exposes il2cpp members as either a
    //    property or a field depending on version — try both) ────────────────
    private static object? GetMember(object o, string name)
    {
        var t = o.GetType();
        var p = t.GetProperty(name, BF);
        if (p != null && p.CanRead && p.GetIndexParameters().Length == 0)
            { try { return p.GetValue(o); } catch { } }
        var f = t.GetField(name, BF);
        if (f != null) { try { return f.GetValue(o); } catch { } }
        return null;
    }

    private static int ReadInt(object? o, string name)
    {
        if (o is null) return 0;
        var v = GetMember(o, name);
        if (v is int n) return n;
        return v != null && int.TryParse(v.ToString(), out var p) ? p : 0;
    }

    private static bool WriteInt(object o, string name, int val)
    {
        var t = o.GetType();
        var p = t.GetProperty(name, BF);
        if (p != null && p.CanWrite) { try { p.SetValue(o, val); return true; } catch { } }
        var f = t.GetField(name, BF);
        if (f != null) { try { f.SetValue(o, val); return true; } catch { } }
        return false;
    }

    private static int ArrLen(object? arr)
    {
        if (arr is null) return 0;
        if (arr is Array a) return a.Length;
        var lp = arr.GetType().GetProperty("Length") ?? arr.GetType().GetProperty("Count");
        return (lp?.GetValue(arr) as int?) ?? 0;
    }

    private static int Count(object? collection) => ArrLen(collection);

    private static object? ArrItem(object? arr, int i)
    {
        if (arr is null) return null;
        if (arr is Array a) return a.GetValue(i);
        var gi = arr.GetType().GetMethod("get_Item", new[] { typeof(int) });
        return gi?.Invoke(arr, new object[] { i });
    }

    // Write a (boxed) struct element back into an Il2CppStructArray via its
    // set_Item(int, T) indexer. Reflection unboxes to T on invoke.
    private static bool SetArrItem(object arr, int i, object val)
    {
        if (arr is Array a) { try { a.SetValue(val, i); return true; } catch { return false; } }
        foreach (var m in arr.GetType().GetMethods())
        {
            if (m.Name != "set_Item") continue;
            var ps = m.GetParameters();
            if (ps.Length == 2 && ps[0].ParameterType == typeof(int))
            {
                try { m.Invoke(arr, new[] { i, val }); return true; } catch { }
            }
        }
        return false;
    }
}
