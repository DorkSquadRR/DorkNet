using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DorkNet.Server.Services;

/// <summary>One value forced on a client A/B test. <paramref name="Parameter"/>
/// is empty for a gate, which is a single on/off switch.</summary>
public sealed record SplitTestOverride(string Test, string? Parameter, JsonElement Value);

public sealed record SplitTestSettings(IReadOnlyList<SplitTestOverride> Overrides, DateTime UpdatedAt);

/// <summary>A setting the client reads from a test. <paramref name="Type"/> is
/// bool, int, float, string or list (of strings). <paramref name="Default"/> is
/// what the client uses when no value is sent, or null when it computes one.</summary>
public sealed record SplitTestParameter(
    string Name,
    string Type,
    string? Default,
    IReadOnlyList<string>? Options = null,
    int? Min = null,
    int? Max = null);

/// <summary>A test or gate the 2023-03-21 client looks up by name.
/// <paramref name="AdminOnly"/> keeps it out of the players' own menu.</summary>
public sealed record SplitTestDefinition(
    string Name,
    string Area,
    string Title,
    bool IsGate,
    IReadOnlyList<SplitTestParameter> Parameters,
    string? Note = null,
    bool AdminOnly = false);

/// <summary>An override the client could not read.</summary>
public sealed class SplitTestValueException(string message) : Exception(message);

/// <summary>
/// The client's A/B tests. Rec Room ran them on Statsig: the client sends the
/// player to <c>/initialize</c>, gets back every gate, experiment and layer, and
/// looks values up by name as it draws each screen. Anything missing keeps the
/// default compiled into the game, so only overridden values are sent.
///
/// The names, types and defaults in the catalog were read from the client. The contract
/// is in docs/recroom-2023-split-tests.md.
/// </summary>
public static class SplitTests
{
    private const int MaxOverrides = 500;
    private const int MaxNameLength = 128;
    private const int MaxTextLength = 2000;
    private const int MaxListItems = 64;

    /// <summary>From split-tests.json next to this file, which the client mod
    /// embeds too, for the players' own menu.</summary>
    public static IReadOnlyList<SplitTestDefinition> Catalog { get; } = ReadCatalog();

    private static IReadOnlyList<SplitTestDefinition> ReadCatalog()
    {
        using var file = typeof(SplitTests).Assembly.GetManifestResourceStream("split-tests.json")
            ?? throw new InvalidOperationException("split-tests.json is not in the assembly");
        return JsonSerializer.Deserialize<List<SplitTestDefinition>>(file, JsonSerializerOptions.Web)!;
    }

    private static readonly Dictionary<string, SplitTestDefinition> ByName =
        Catalog.ToDictionary(t => t.Name, StringComparer.Ordinal);

    /// <summary>Checks the overrides and puts them in a fixed order. A test
    /// or parameter outside the catalog is allowed, so a name found later can
    /// be set without a new server build. A known one must have its type: the
    /// client would drop the value and quietly keep its default.</summary>
    public static List<SplitTestOverride> Normalize(IReadOnlyList<SplitTestOverride> overrides)
    {
        if (overrides.Count > MaxOverrides)
            throw new SplitTestValueException($"There can be at most {MaxOverrides} values.");

        var seen = new HashSet<(string, string)>();
        var result = new List<SplitTestOverride>(overrides.Count);
        foreach (var entry in overrides)
        {
            if (entry is null) throw new SplitTestValueException("A value is empty.");
            var test = CheckName(entry.Test, "test");
            var isGate = string.IsNullOrWhiteSpace(entry.Parameter);
            var parameter = isGate ? "" : CheckName(entry.Parameter, "setting");
            var label = isGate ? test : $"{test} / {parameter}";

            SplitTestParameter? known = null;
            if (ByName.TryGetValue(test, out var definition))
            {
                if (definition.IsGate != isGate)
                    throw new SplitTestValueException(definition.IsGate
                        ? $"{test} is a single on/off switch and has no settings."
                        : $"{test} needs a setting name.");
                known = definition.Parameters.FirstOrDefault(p => p.Name == parameter);
            }

            CheckValue(label, entry.Value, isGate ? "bool" : known?.Type, known);
            if (!seen.Add((test, parameter)))
                throw new SplitTestValueException($"{label} is set twice.");
            result.Add(new SplitTestOverride(test, parameter, entry.Value.Clone()));
        }

        return [.. result.OrderBy(o => o.Test, StringComparer.Ordinal).ThenBy(o => o.Parameter, StringComparer.Ordinal)];
    }

    private static string CheckName(string? name, string what)
    {
        var clean = (name ?? "").Trim();
        if (clean.Length is 0 or > MaxNameLength
            || !clean.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or ':'))
            throw new SplitTestValueException(
                $"\"{(clean.Length > MaxNameLength ? clean[..MaxNameLength] + "…" : clean)}\" is not a valid {what} name.");
        return clean;
    }

    private static void CheckValue(string label, JsonElement value, string? type, SplitTestParameter? known)
    {
        var actual = value.ValueKind switch
        {
            JsonValueKind.True or JsonValueKind.False => "bool",
            JsonValueKind.Number when value.TryGetInt32(out _) => "int",
            // Single precision: a larger number reads as infinity in the client.
            JsonValueKind.Number when value.TryGetSingle(out var f) && float.IsFinite(f) => "float",
            JsonValueKind.String when value.GetString()!.Length <= MaxTextLength => "string",
            JsonValueKind.Array when value.GetArrayLength() <= MaxListItems
                && value.EnumerateArray().All(i => i.ValueKind == JsonValueKind.String
                    && i.GetString()!.Length <= MaxTextLength) => "list",
            _ => null,
        };
        if (actual is null)
            throw new SplitTestValueException($"{label} has a value the game can't read.");
        if (type is not null && actual != type && !(type == "float" && actual == "int"))
            throw new SplitTestValueException($"{label} must be {Describe(type)}.");
        if (known is not null && actual == "int" && value.GetInt32() is var number
            && (number < known.Min || number > known.Max))
            throw new SplitTestValueException(known.Max is null
                ? $"{label} must be at least {known.Min}."
                : $"{label} must be from {known.Min} to {known.Max}.");
    }

    private static string Describe(string type) => type switch
    {
        "bool" => "on or off",
        "int" => "a whole number",
        "float" => "a number",
        "list" => "a list of names",
        _ => "text",
    };

    /// <summary>The body of Statsig's <c>/initialize</c>. Names are sent as
    /// Base64(SHA-256(name)), the form the client looks them up in.</summary>
    public static Dictionary<string, object> ToStatsig(IReadOnlyList<SplitTestOverride> overrides)
    {
        var gates = new Dictionary<string, object>(StringComparer.Ordinal);
        var configs = new Dictionary<string, object>(StringComparer.Ordinal);
        var layers = new Dictionary<string, object>(StringComparer.Ordinal);

        foreach (var gate in overrides.Where(o => string.IsNullOrEmpty(o.Parameter)))
        {
            var key = Hash(gate.Test);
            gates[key] = new Dictionary<string, object>
            {
                ["name"] = key,
                ["value"] = gate.Value.GetBoolean(),
                ["rule_id"] = RuleId,
                ["secondary_exposures"] = Array.Empty<object>(),
            };
        }

        foreach (var test in overrides.Where(o => !string.IsNullOrEmpty(o.Parameter))
                     .GroupBy(o => o.Test, StringComparer.Ordinal))
        {
            var key = Hash(test.Key);
            var values = test.ToDictionary(o => o.Parameter!, o => o.Value, StringComparer.Ordinal);
            // The client asks for some names as an experiment and others as a
            // layer. A name is only ever one of them, so both maps get it.
            configs[key] = new Dictionary<string, object>
            {
                ["name"] = key,
                ["value"] = values,
                ["rule_id"] = RuleId,
                ["group"] = RuleId,
                ["is_user_in_experiment"] = true,
                ["is_in_layer"] = false,
                ["explicit_parameters"] = Array.Empty<string>(),
                ["secondary_exposures"] = Array.Empty<object>(),
            };
            layers[key] = new Dictionary<string, object>
            {
                ["name"] = key,
                ["value"] = values,
                ["rule_id"] = RuleId,
                ["allocated_experiment_name"] = "",
                ["explicit_parameters"] = Array.Empty<string>(),
                ["secondary_exposures"] = Array.Empty<object>(),
                ["undelegated_secondary_exposures"] = Array.Empty<object>(),
            };
        }

        return new Dictionary<string, object>
        {
            ["feature_gates"] = gates,
            ["dynamic_configs"] = configs,
            ["layer_configs"] = layers,
        };
    }

    private const string RuleId = "dorknet";

    private static string Hash(string name) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(name)));
}
