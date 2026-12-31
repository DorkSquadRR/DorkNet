// The new Challenges page shows a picture of each reward of a limited time
// event, one the server names. DorkNet's rewards are whatever the server owner
// sets, so there is no picture of them; the tile was a white hole. It gets the
// game's own picture of a present.
using System;
using System.Linq;

namespace DorkNet.ClientMod;

internal static class RewardPicture
{
    public const string Tile = "RRUI.Data.ProgressionEventRewardModelController+RewardImageImpl", Show = "DGFIJKPCBLK";
    private const string Present = "Illustration_GiftBox_1";

    private static object? _present;

    public static void RewardPicture_Postfix(object __instance) => OldGame.Or("the picture of a reward", false, () =>
    {
        var held = __instance.GetType().GetProperties().First(p => p.PropertyType.Name == "RecNetRawImage");
        if (held.GetValue(__instance) is not { } image) return false;
        var named = !string.IsNullOrEmpty(OldGame.Get(image, "ImageName") as string);
        if (named || Sprite() is not { } sprite)
        {
            OldGame.Set(image, "uvRect", Rect(0, 0, 1, 1));
            return false;
        }
        var sheet = OldGame.Get(sprite, "texture")!;
        var part = OldGame.Get(sprite, "textureRect")!;
        float Of(object from, string what) => Convert.ToSingle(OldGame.Get(from, what));
        var (w, h) = (Of(sheet, "width"), Of(sheet, "height"));
        OldGame.Set(image, "texture", sheet);
        OldGame.Set(image, "uvRect", Rect(Of(part, "x") / w, Of(part, "y") / h, Of(part, "width") / w, Of(part, "height") / h));
        return true;
    });

    private static object Rect(float x, float y, float w, float h) => Activator.CreateInstance(OldGame.Type("UnityEngine.Rect"), x, y, w, h)!;

    private static object? Sprite()
    {
        if (_present is not null && OldGame.Static("UnityEngine.Object", "op_Implicit", _present) is true) return _present;
        return _present = OldGame.Items(OldGame.Static("UnityEngine.Resources", "FindObjectsOfTypeAll", Game.TypeOf(OldGame.Type("UnityEngine.Sprite"))))
            .FirstOrDefault(s => OldGame.Get(s, "name") as string == Present) is { } found ? OldGame.As(found, "UnityEngine.Sprite") : null;
    }
}
