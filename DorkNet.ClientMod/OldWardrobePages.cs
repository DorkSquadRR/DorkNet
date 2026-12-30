// What there is to choose, and what stands next to what.
using System;
using System.Collections.Generic;
using System.Linq;

namespace DorkNet.ClientMod;

/// <summary>One thing to choose. Its <paramref name="View"/> is also how other
/// menus ask for it.</summary>
/// <param name="Tab">Its name among the others of its group.</param>
/// <param name="Many">What one owns none of, when the list is empty.</param>
/// <param name="Bare">What to say when nothing is worn there.</param>
internal sealed record OldWardrobePage(string View, string Group, string Title, string Tab, string Many = "", string Bare = "")
{
    public OldWardrobeSlot? Slot { get; init; }
    public OldWardrobeDye? Dye { get; init; }
    public OldWardrobeShaped? Shaped { get; init; }
}

internal static class OldWardrobePages
{
    private static OldWardrobePage Worn(string view, string group, string title, string tab, string many, string bare, OldWardrobeSlot slot) => new(view, group, title, tab, many, bare) { Slot = slot };
    private static OldWardrobePage Dyed(string view, string group, string title, string tab, OldWardrobeDye dye) => new(view, group, title, tab) { Dye = dye };
    private static OldWardrobePage Formed(string view, string group, string title, string tab, OldWardrobeShaped shaped) => new(view, group, title, tab) { Shaped = shaped };

    public static readonly OldWardrobePage[] All =
    {
        Worn("hats", "head", "Hats", "Hats", "hats", "You're not wearing a hat.", OldWardrobeSlot.Hat),
        Worn("glasses", "head", "Glasses", "Glasses", "glasses", "You're not wearing glasses.", OldWardrobeSlot.Glasses),
        Worn("earrings", "head", "Earrings", "Earrings", "earrings", "You're not wearing earrings.", OldWardrobeSlot.Earrings),
        Worn("hair", "hair", "Hair", "Styles", "hair styles", "You have no hair right now.", OldWardrobeSlot.Hair),
        Dyed("hair color", "hair", "Hair Color", "Color", OldWardrobeDye.Hair),
        Dyed("hair highlight", "hair", "Hair Highlight", "Highlight", OldWardrobeDye.HairHighlight),
        Formed("hair pattern", "hair", "Hair Pattern", "Pattern", OldWardrobeShaped.HairPattern),
        Worn("beard", "beard", "Beard", "Styles", "beards", "You have no beard right now.", OldWardrobeSlot.Beard),
        Dyed("beard color", "beard", "Beard Color", "Color", OldWardrobeDye.Beard),
        Dyed("beard highlight", "beard", "Beard Highlight", "Highlight", OldWardrobeDye.BeardHighlight),
        Formed("beard pattern", "beard", "Beard Pattern", "Pattern", OldWardrobeShaped.BeardPattern),
        Worn("shirts", "clothes", "Shirts", "Shirts", "shirts", "You're not wearing one of these.", OldWardrobeSlot.Shirt),
        Worn("custom", "clothes", "Custom Shirts", "Custom", "custom shirts", "You're not wearing one of these.", OldWardrobeSlot.CustomShirt),
        Worn("shoulder", "clothes", "Shoulder", "Shoulder", "things for your shoulders", "You have nothing on your shoulders.", OldWardrobeSlot.Shoulder),
        Worn("necklaces", "clothes", "Necklaces", "Neck", "necklaces", "You have nothing around your neck.", OldWardrobeSlot.Neck),
        Worn("belts", "clothes", "Belts", "Belts", "belts", "You're not wearing a belt.", OldWardrobeSlot.Belt),
        Worn("hands", "hands", "Hands", "Both Hands", "gloves or bracelets", "You have nothing on your hands.", OldWardrobeSlot.BothHands),
        Worn("left hand", "hands", "Left Hand", "Left Hand", "gloves or bracelets", "You have nothing on this hand.", OldWardrobeSlot.LeftHand),
        Worn("right hand", "hands", "Right Hand", "Right Hand", "gloves or bracelets", "You have nothing on this hand.", OldWardrobeSlot.RightHand),
        Dyed("skin", "body", "Skin Color", "Skin Color", OldWardrobeDye.Skin),
        Formed("body", "body", "Body Shape", "Body Shape", OldWardrobeShaped.Body),
        Formed("face", "face", "Face Shape", "Face", OldWardrobeShaped.Face),
        Formed("eyes", "face", "Eyes", "Eyes", OldWardrobeShaped.Eyes),
        Formed("mouth", "face", "Mouth", "Mouth", OldWardrobeShaped.Mouth),
        new("ears", "face", "Ears", "Ears"),
    };

    private static readonly Dictionary<string, string> AlsoCalled = new()
    {
        ["hat"] = "hats", ["head"] = "hats", ["shirt"] = "shirts", ["clothes"] = "shirts", ["torso"] = "shirts", ["custom shirts"] = "custom", ["neck"] = "necklaces", ["necklace"] = "necklaces",
        ["belt"] = "belts", ["hand"] = "hands", ["gloves"] = "hands", ["skin color"] = "skin", ["body shape"] = "body", ["colors"] = "hair color",
    };

    public static OldWardrobePage? Find(string name)
    {
        name = name.Trim().ToLowerInvariant();
        name = AlsoCalled.GetValueOrDefault(name, name);
        return Array.Find(All, page => page.View == name);
    }

    public static OldWardrobePage Of(OldWardrobeSlot slot) => All.First(page => page.Slot == slot);

    /// <summary>The first page of the wardrobe, row by row: the head, the
    /// clothes, and what one can't take off.</summary>
    public static readonly (string Name, string View)[] Home =
    {
        ("Hat", "hats"), ("Glasses", "glasses"), ("Earrings", "earrings"), ("Hair", "hair"), ("Hair Color", "hair color"), ("Beard", "beard"),
        ("Shirt", "shirts"), ("Custom Shirt", "custom"), ("Shoulder", "shoulder"), ("Necklace", "necklaces"), ("Belt", "belts"), ("Hands", "hands"),
        ("Skin", "skin"), ("Body", "body"), ("Face", "face"), ("Eyes", "eyes"), ("Mouth", "mouth"), ("Ears", "ears"),
    };

    public static readonly (OldWardrobeSort Sort, string Name)[] Sorts =
    {
        (OldWardrobeSort.Featured, "Featured"), (OldWardrobeSort.NameAToZ, "Name (A to Z)"), (OldWardrobeSort.NameZToA, "Name (Z to A)"),
        (OldWardrobeSort.StarsHigh, "Stars (5 to 1)"), (OldWardrobeSort.StarsLow, "Stars (1 to 5)"),
        (OldWardrobeSort.PriceLow, "Price (Low to High)"), (OldWardrobeSort.PriceHigh, "Price (High to Low)"),
    };
}
