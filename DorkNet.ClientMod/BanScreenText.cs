// The ban screen and the board in the dorm send a banned player to Rec Room's
// own support site, which knows nothing about this server.
using System.Linq;

namespace DorkNet.ClientMod;

internal static class BanScreenText
{
    public const string Manager = "ModerationManager", Contact = "GetBannedSubTitle";
    public const string Title = "RRUI.Data.ModerationModelController+BanScreenTitleImpl", Show = "DGFIJKPCBLK";
    private const string Appeal = "If you think this is wrong, press the ban appeal button on the board in your dorm.";

    public static void BanBoard_Postfix(ref string __result)
    {
        if (IsSupport(__result)) __result = Appeal;
    }

    /// <summary>On the watch that line is a label of its own, a few steps away
    /// from the title.</summary>
    public static void BanScreen_Postfix(object __instance) => OldGame.Or("the text of the ban screen", false, () =>
    {
        var title = __instance.GetType().GetProperty("textMeshProUGUI")!.GetValue(__instance)!;
        var near = OldGame.Get(title, "transform");
        for (var step = 0; step < 4 && near is not null; step++, near = OldGame.Get(near, "parent"))
        {
            var labels = OldGame.Items(OldGame.Call(OldGame.Get(near, "gameObject")!, "GetComponentsInChildren", Game.TypeOf(OldGame.Type("TMPro.TMP_Text")), true));
            if (labels.Select(l => OldGame.As(l, "TMPro.TMP_Text")).FirstOrDefault(l => IsSupport(OldGame.Get(l, "text") as string)) is not { } label) continue;
            OldGame.Set(label, "text", Appeal);
            return true;
        }
        return false;
    });

    private static bool IsSupport(string? text) => text?.Contains("zendesk") == true;
}
