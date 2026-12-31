using System;

namespace DorkNet.ClientMod;

/// <summary>
/// The game's texts say "RecNet" for the server it plays on. Here that is DorkNet, in every language.
/// Goes with the logo ("DorkNetLogo" in the settings file).
/// </summary>
internal static class DorkNetName
{
    /// <summary>A text as the player should read it.</summary>
    public static string In(string text) => text.Replace("RecNet", "DorkNet", StringComparison.Ordinal).Replace("Rec Net", "DorkNet", StringComparison.Ordinal);

    /// <summary>The game has loaded a table of texts and looked it over; nothing shows them yet.</summary>
    public static void TextsLoaded_Postfix(object __0)
    {
        try
        {
            if (__0 is null || !OldGame.Name(__0).Contains("String", StringComparison.Ordinal)) return;
            var changed = 0;
            foreach (var text in OldGame.Items(OldGame.Get(__0, "TableData")))
            {
                if (OldGame.Get(text, "Localized") is not string says || In(says) is var better && better == says) continue;
                OldGame.Set(text, "Localized", better);
                changed++;
            }
            if (changed > 0) Mod.Log.Msg($"[name] {changed} texts now say DorkNet");
        }
        catch (Exception ex) { Mod.Log.Warning($"[name] a table of texts stays as it is: {ex.GetType().Name}: {ex.Message}"); }
    }

    /// <summary>Why the game could not start: these texts are not in any table.</summary>
    public static void StartFailed_Prefix(ref string __0)
    {
        if (__0 is not null) __0 = In(__0);
    }
}
