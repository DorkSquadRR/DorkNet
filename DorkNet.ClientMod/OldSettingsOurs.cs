// DorkNet's own settings on the old watch: the theme of the new menus and the
// A/B tests.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace DorkNet.ClientMod;

internal static class OldSettingsOurs
{
    /// <summary>What a test's setting takes, for the buttons that change it.</summary>
    private sealed record Kind(string Test, string Name, string Type, string? Default, int? Min, int? Max);

    private static readonly Dictionary<string, Kind> Kinds = new();
    private static readonly Dictionary<string, OldSettingsTestValue> Values = new();
    private static IReadOnlyList<OldSettingsTest>? _tests;
    private static int _version = -1;
    private static bool _wantRestart;

    // ── Theme ──

    public static bool HasThemes => DarkMode.CanPick;

    /// <summary>In the order the page has them: light, dark, DorkNet, DorkNet Light.</summary>
    public static int Theme
    {
        get => DarkMode.Picked;
        set => DarkMode.Picked = value;
    }

    // ── A/B tests ──

    public static IReadOnlyList<OldSettingsTest> Tests => _tests ??= OldGame.Or("settings: tests", new List<OldSettingsTest>(), ReadTests);

    private static List<OldSettingsTest> ReadTests()
    {
        var tests = new List<OldSettingsTest>();
        foreach (var test in SplitTestsPage.ReadTests())
            foreach (var setting in test.Parameters)
            {
                var kind = new Kind(test.Name, setting.Name, setting.Type, setting.Default, setting.Min, setting.Max);
                var options = kind.Type is "int" or "float" ? Array.Empty<string>() : setting.Options ?? new[] { "true", "false" };
                var id = $"{kind.Test}/{kind.Name}";
                Kinds[id] = kind;
                tests.Add(new(id, test.Area, test.Title, test.Note ?? "", SplitTestsPage.Words(kind.Name), options.Select(o => (o, Shown(o))).ToList()));
            }
        return tests;
    }

    public static bool IsOwn(OldSettingsTest test) => Kinds[test.Id] is var kind && SplitTests.Own(kind.Test, kind.Name) is not null;

    /// <summary>The server's answer is read anew for every question, so each
    /// is asked once per change.</summary>
    public static OldSettingsTestValue Value(OldSettingsTest test)
    {
        Fresh();
        if (Values.TryGetValue(test.Id, out var known)) return known;
        var kind = Kinds[test.Id];
        var server = Text(SplitTests.FromServer(kind.Test, kind.Name));
        return Values[test.Id] = new(Text(SplitTests.Own(kind.Test, kind.Name)), Shown(server ?? kind.Default), server is not null);
    }

    public static bool WantRestart
    {
        get
        {
            Fresh();
            return _wantRestart;
        }
    }

    private static void Fresh()
    {
        if (_version == SplitTests.Version) return;
        (_version, _wantRestart) = (SplitTests.Version, SplitTests.NeedsRestart);
        Values.Clear();
    }

    public static void Set(OldSettingsTest test, string? value)
    {
        var kind = Kinds[test.Id];
        SplitTests.Set(kind.Test, kind.Name, value is null ? null : kind.Type == "bool" ? JsonValue.Create(value == "true") : JsonValue.Create(value));
    }

    public static void Step(OldSettingsTest test, int by)
    {
        var kind = Kinds[test.Id];
        var from = Number(Text(SplitTests.Own(kind.Test, kind.Name))) ?? Number(Text(SplitTests.FromServer(kind.Test, kind.Name))) ?? Number(kind.Default) ?? 0;
        var to = Math.Clamp(from + by * (kind.Type == "int" ? 1 : 0.1), kind.Min ?? int.MinValue, kind.Max ?? int.MaxValue);
        SplitTests.Set(kind.Test, kind.Name, kind.Type == "int" ? JsonValue.Create((int)to) : JsonValue.Create(Math.Round(to, 2)));
    }

    private static double? Number(string? text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
    private static string Shown(string? value) => SplitTestsPage.Shown(value);
    private static string? Text(JsonNode? value) => SplitTestsPage.Text(value);
}
