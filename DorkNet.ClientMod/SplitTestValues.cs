// The player's own values for the game's A/B tests, on top of the server's.
//
// Plain JSON in and out, nothing of the game: the server's tests compile this
// file too. What the answer looks like is in docs/recroom-2023-split-tests.md.
//
// A player's values are kept as {"test": {"setting": value}, "gate": true}.
using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DorkNet.ClientMod;

internal static class SplitTestValues
{
    private const string Gates = "feature_gates", Configs = "dynamic_configs", Layers = "layer_configs";
    private const string Rule = "own";

    /// <summary>The server's answer with the player's own values in it.</summary>
    public static string Merge(string? answer, JsonObject own)
    {
        if (own.Count == 0) return answer ?? "{}";
        var merged = Parse(answer);
        foreach (var (test, value) in own)
        {
            var key = Key(test);
            if (value is JsonObject settings)
                // The game asks for some tests as one and for some as the other.
                foreach (var map in new[] { Configs, Layers })
                {
                    var entry = Child(Child(merged, map), key, () => Test(key));
                    var values = Child(entry, "value");
                    foreach (var (name, setting) in settings) values[name] = Copy(setting);
                }
            else if (value is JsonValue single && single.TryGetValue(out bool on))
                Child(merged, Gates)[key] = Gate(key, on);
        }
        return merged.ToJsonString();
    }

    /// <summary>What the server set, or null when it left it to the game.
    /// A gate has no setting name.</summary>
    public static JsonNode? FromServer(string? answer, string test, string setting)
    {
        var (all, key) = (Parse(answer), Key(test));
        return setting.Length == 0
            ? (all[Gates]?[key] as JsonObject)?["value"]
            : ((all[Configs]?[key] as JsonObject)?["value"] as JsonObject)?[setting];
    }

    public static JsonNode? Get(JsonObject own, string test, string setting) =>
        setting.Length == 0 ? own[test] as JsonValue : (own[test] as JsonObject)?[setting];

    /// <summary>Null goes back to the default.</summary>
    public static void Set(JsonObject own, string test, string setting, JsonNode? value)
    {
        if (setting.Length == 0)
        {
            if (value is null) own.Remove(test);
            else own[test] = value;
            return;
        }
        if (own[test] is not JsonObject settings)
        {
            if (value is null) return;
            own[test] = settings = new JsonObject();
        }
        if (value is null) settings.Remove(setting);
        else settings[setting] = value;
        if (settings.Count == 0) own.Remove(test);
    }

    public static JsonNode? Copy(JsonNode? node) => node is null ? null : JsonNode.Parse(node.ToJsonString());

    private static string Key(string name)
    {
        using var sha = SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(name)));
    }

    private static JsonObject Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new JsonObject();
        try { return JsonNode.Parse(json) as JsonObject ?? new JsonObject(); }
        catch (JsonException) { return new JsonObject(); }
    }

    private static JsonObject Child(JsonObject parent, string name, Func<JsonObject>? make = null)
    {
        if (parent[name] is JsonObject there) return there;
        var made = make?.Invoke() ?? new JsonObject();
        parent[name] = made;
        return made;
    }

    // The SDK wants all of these to be there.
    private static JsonObject Gate(string key, bool on) => new()
    {
        ["name"] = key, ["value"] = on, ["rule_id"] = Rule, ["secondary_exposures"] = new JsonArray(),
    };

    private static JsonObject Test(string key) => new()
    {
        ["name"] = key, ["value"] = new JsonObject(), ["rule_id"] = Rule, ["group"] = Rule,
        ["is_user_in_experiment"] = true, ["is_in_layer"] = false, ["allocated_experiment_name"] = "",
        ["explicit_parameters"] = new JsonArray(),
        ["secondary_exposures"] = new JsonArray(), ["undelegated_secondary_exposures"] = new JsonArray(),
    };
}
