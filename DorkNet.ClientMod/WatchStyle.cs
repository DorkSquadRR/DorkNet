// The old watch or the new one, as one choice.
//
// The game has two sets of watch menus: the old ones in 3D (AGUI) and the new
// ones that look like an app (RRUI). Several settings of the "watch_layer" test
// pick between them, and the new home page is only whole with a few of them on
// together: without "in_icons_or_layout_experiment" it takes another row of
// buttons, and without "play_tab_enabled" it has no tab for Play.
//
// Nothing of the game in here: the server's tests compile this file too.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace DorkNet.ClientMod;

internal static class WatchStyle
{
    public const string Test = "watch_layer";

    public enum Style { Default, Old, New, Mixed }

    /// <summary>What picks an old page or a new one.</summary>
    private static readonly string[] Pages = { "new_watch_architecture_enabled", "rrui_notifications_enabled", "rrui_people_menu_enabled" };

    /// <summary>What the new home page needs besides.</summary>
    private static readonly string[] NewHome =
    {
        "in_icons_or_layout_experiment", "new_home_icons_enabled", "new_home_layout_enabled", "play_button_enabled", "play_tab_enabled",
    };

    /// <summary>The settings a style sets. Null goes back to the default.</summary>
    public static IEnumerable<(string Setting, JsonNode? Value)> Settings(Style style) =>
        Pages.Select(name => (name, style switch { Style.New => (JsonNode?)true, Style.Old => false, _ => null }))
            .Concat(NewHome.Select(name => (name, style == Style.New ? (JsonNode?)true : null)));

    /// <summary>Which one a player's own values are.</summary>
    public static Style Of(JsonObject own)
    {
        var values = Pages.Concat(NewHome).Select(name => IsOn(own, name)).ToArray();
        if (values.All(v => v is null)) return Style.Default;
        if (values.All(v => v == true)) return Style.New;
        return IsOld(own) && values.Skip(Pages.Length).All(v => v is null) ? Style.Old : Style.Mixed;
    }

    /// <summary>Whether every page that still has an old version uses it.</summary>
    public static bool IsOld(JsonObject own) => Pages.All(name => IsOn(own, name) == false);

    private static bool? IsOn(JsonObject own, string setting) =>
        SplitTestValues.Get(own, Test, setting) is JsonValue value && value.TryGetValue(out bool on) ? on : null;
}
