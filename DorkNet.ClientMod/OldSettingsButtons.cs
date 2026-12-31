// The game's names for keys and buttons (LEFT_SHIFT, DPAD_NORTH), for people.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

internal static class OldSettingsButtons
{
    private static readonly Dictionary<string, string> Names = new()
    {
        ["MOUSE_MICKEYS"] = "Mouse", ["MOUSE_LEFT_BUTTON"] = "Left mouse", ["MOUSE_RIGHT_BUTTON"] = "Right mouse",
        ["MOUSE_MIDDLE_BUTTON"] = "Middle mouse", ["MOUSE_SCROLL"] = "Mouse wheel", ["WASD"] = "W A S D", ["ESC"] = "Esc",
        ["MINUS"] = "-", ["PLUS"] = "+",
        ["BUTTON_NORTH"] = "Y / Triangle", ["BUTTON_SOUTH"] = "A / Cross", ["BUTTON_EAST"] = "B / Circle", ["BUTTON_WEST"] = "X / Square",
        ["BUTTON_START"] = "Start", ["BUTTON_SELECT"] = "Select", ["BUTTON_SYSTEM"] = "System",
        ["LEFT_SHOULDER"] = "Left bumper", ["RIGHT_SHOULDER"] = "Right bumper", ["BOTH_SHOULDERS"] = "Both bumpers", ["BOTH_STICKS_CLICK"] = "Both sticks click",
        ["DPAD_NORTH"] = "D-pad up", ["DPAD_SOUTH"] = "D-pad down", ["DPAD_EAST"] = "D-pad right", ["DPAD_WEST"] = "D-pad left",
    };

    /// <summary>Empty for none.</summary>
    public static string Name(string button)
    {
        if (button is "" or "NONE" or "COUNT") return "";
        if (Names.TryGetValue(button, out var name)) return name;
        if (button.StartsWith("ALPHA", StringComparison.Ordinal)) return button[5..];
        // LEFT_SHIFT, UP_ARROW, RIGHT_STICK_CLICK, or a letter.
        return char.ToUpperInvariant(button[0]) + button[1..].Replace('_', ' ').ToLowerInvariant();
    }
}
