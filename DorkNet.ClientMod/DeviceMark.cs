// After a long ban the game leaves a mark with the computer's id behind. It
// scrambles the id first, and where a digit meets the same digit of the
// scramble key the text gets an end mark: only the part before it is kept. That
// happens on most computers. The game then takes its own computer for another
// one, and "Create Account" waits forever, also after the ban is over. An id
// that starts the same way is the same computer.
using System;

namespace DorkNet.ClientMod;

internal static class DeviceMark
{
    public const string Holder = "CheatManager", Check = "CheckForDUIDMismatch";

    /// <param name="__0">The id in the mark.</param>
    public static void DeviceMark_Postfix(ref bool __result, ref string __0)
    {
        if (!__result) return;
        var mark = __0 ?? "";
        __result = OldGame.Or("the mark of a banned computer", true, () =>
            !(OldGame.Static("UnityEngine.SystemInfo", "get_deviceUniqueIdentifier") is string id && id.StartsWith(mark, StringComparison.Ordinal)));
    }
}
