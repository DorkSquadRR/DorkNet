// What the wardrobe needs from the game.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

/// <summary>A place to wear something. Everything: a search looks at all of them.</summary>
internal enum OldWardrobeSlot { Hat, Glasses, Earrings, Hair, Beard, Shirt, CustomShirt, Shoulder, Neck, Belt, BothHands, LeftHand, RightHand, Everything }

/// <summary>What has a color to choose.</summary>
internal enum OldWardrobeDye { Skin, Hair, HairHighlight, Beard, BeardHighlight }

/// <summary>What has a shape to choose.</summary>
internal enum OldWardrobeShaped { Face, Eyes, Mouth, Body, HairPattern, BeardPattern }

/// <summary>In the order the game lists them; Featured is what it begins with.</summary>
internal enum OldWardrobeSort { Featured, NameAToZ, NameZToA, StarsHigh, StarsLow, PriceLow, PriceHigh }

/// <summary>What Undo, Redo and Reset work on: the game keeps a list of
/// steps for each.</summary>
internal enum OldWardrobeSteps { Look, Eyes, Mouth, Hat }

/// <summary>What Random changes.</summary>
internal enum OldWardrobeRandom { Outfit, Hair, Beard }

/// <summary>A slider of the pages that move things.</summary>
internal enum OldWardrobeMove
{
    EyesHeight, EyesSpacing, EyesSize, MouthHeight, MouthSide, MouthSize,
    HatAroundUp, HatAroundSide, HatSide, HatUp, HatDepth, HatTilt, HatTurn, HatLean,
}

/// <summary>Which clothes. <paramref name="Of"/>: only what this account wears.</summary>
internal sealed record OldWardrobeAsk(OldWardrobeSlot Slot, OldWardrobeSort Sort = OldWardrobeSort.Featured, bool OwnedOnly = false, string Words = "", string Of = "");

/// <summary>What there is so far: null while it loads, or a problem in words
/// for the player.</summary>
internal sealed record OldWardrobeList<T>(IReadOnlyList<T>? Items, bool More = false, string? Problem = null);

/// <summary>Something to wear, in one color. In a list it stands for all its
/// colors: the one that's worn, else one that's owned.</summary>
/// <param name="Id">The game's own words for item and color, as they are.</param>
internal sealed record OldWardrobeItem(string Id, string Name, OldWardrobeSlot Slot, string? Picture)
{
    /// <summary>How many colors it comes in, and this one's name.</summary>
    public int Colors { get; init; } = 1;
    public string Color { get; init; } = "";
    /// <summary>0 when the game gives it none.</summary>
    public int Stars { get; init; }
    public bool Owned { get; init; } = true;
    /// <summary>On the player now, whether it's theirs or they're trying it.</summary>
    public bool Worn { get; init; }
    /// <summary>In tokens; null: it isn't for sale.</summary>
    public int? Price { get; init; }
    public int PercentOff { get; init; }
    public bool MembersOnly { get; init; }
    /// <summary>The store's number for it.</summary>
    public long StoreId { get; init; }
    /// <summary>A hat that can be moved; known once it's worn.</summary>
    public bool CanAdjust { get; init; }
    /// <summary>A custom shirt's number, which other menus know it by.</summary>
    public string Creation { get; init; } = "";
}

/// <summary>A skin color or a dye. They have no names in the game.</summary>
internal sealed record OldWardrobeColor(string Id, int Rgb)
{
    public bool Owned { get; init; } = true;
    public bool Worn { get; init; }
    public int? Price { get; init; }
    public long StoreId { get; init; }
}

internal sealed record OldWardrobeShape(string Id, string? Picture, bool Worn = false)
{
    /// <summary>The game has a drawing of it: see DrawShape.</summary>
    public bool Drawn { get; init; }
}

/// <summary>What the player is trying on without owning it.</summary>
internal sealed record OldWardrobeTrying(int Count, int Price)
{
    /// <summary>Without what's off, when there is a sale.</summary>
    public int? Was { get; init; }
    /// <summary>The store's name for the bundle they came to try, if any.</summary>
    public string Bundle { get; init; } = "";
}

internal sealed record OldWardrobeMe
{
    /// <summary>Null while it isn't known.</summary>
    public long? Tokens { get; init; }
    public bool Plus { get; init; }
    /// <summary>False for accounts that don't see what players make.</summary>
    public bool SeesCreations { get; init; } = true;
    /// <summary>Things can only be tried on there.</summary>
    public bool InDorm { get; init; }
    /// <summary>Whether the board that makes shirts is out.</summary>
    public bool CustomizerIsOut { get; init; }
    public OldWardrobeTrying? Trying { get; init; }
}

/// <summary>What the wardrobe needs. Asking again costs nothing: the first
/// time starts the loading, and each answer is what there is so far. Actions
/// tell <c>done</c> null, or a problem in words for the player.</summary>
internal interface IOldWardrobeData
{
    OldWardrobeMe Me { get; }

    /// <summary>Hears what comes up long after a button was pressed, such as
    /// a look that wasn't saved.</summary>
    Action<string>? Says { get; set; }

    /// <summary>Why there is nothing to dress at all, or null.</summary>
    string? Problem { get; }

    OldWardrobeList<OldWardrobeItem> Items(OldWardrobeAsk ask);
    void LoadMore(OldWardrobeAsk ask);
    /// <summary>All colors of a thing, by the id of any of them.</summary>
    OldWardrobeList<OldWardrobeItem> ColorsOf(string id);
    /// <summary>A thing as it is now; null while it isn't known.</summary>
    OldWardrobeItem? Item(string id);
    /// <summary>What is worn there, or null for nothing. For both hands: only
    /// if they wear the same.</summary>
    OldWardrobeItem? Worn(OldWardrobeSlot slot);
    /// <summary>A name for an account's outfit, such as "Sarriest".</summary>
    string? NameOf(string account);

    OldWardrobeList<OldWardrobeColor> Colors(OldWardrobeDye dye);
    OldWardrobeList<OldWardrobeShape> Shapes(OldWardrobeShaped shaped);
    /// <summary>After a problem: load it all again.</summary>
    void Reload();

    /// <summary>Puts it on; what isn't owned is tried on.</summary>
    void Wear(string id, OldWardrobeSlot slot, Action<string?> done);
    /// <summary>The same for a custom shirt, by the number others know it by.</summary>
    void WearCreation(string id, Action<string?> done);
    void TakeOff(string id, OldWardrobeSlot slot, Action<string?> done);
    void Pick(OldWardrobeDye dye, string id, Action<string?> done);
    void Pick(OldWardrobeShaped shaped, string id, Action<string?> done);
    bool Ears { get; set; }
    void Random(OldWardrobeRandom what);

    bool CanUndo(OldWardrobeSteps steps);
    bool CanRedo(OldWardrobeSteps steps);
    void Undo(OldWardrobeSteps steps);
    void Redo(OldWardrobeSteps steps);
    void Reset(OldWardrobeSteps steps);

    /// <summary>Where a slider is, from 0 to 1.</summary>
    float Moved(OldWardrobeMove move);
    /// <summary>False: the hat that's worn can't be moved this way.</summary>
    bool CanMove(OldWardrobeMove move);
    /// <summary>Called once the slider is let go: each call is saved, and a
    /// step for Undo.</summary>
    void Move(OldWardrobeMove move, float to);
    /// <summary>The hat's place from before hats could be moved.</summary>
    bool LegacyHat { get; }
    void SetLegacyHat();
    /// <summary>Null: no helmet is worn, so there is nothing to choose.</summary>
    bool? HelmetHair { get; }
    void SetHelmetHair(bool on);

    /// <summary>Shows the game's own figure of the player in this place of
    /// the kit's; called as long as it is on show.</summary>
    /// <returns>What to say there instead, or null when it's shown.</returns>
    string? Figure(object place);
    void TurnFigure(float degrees);
    bool ZoomedIn { get; set; }

    /// <summary>The game has no pictures of most clothes, it draws them in 3D.
    /// False: it can't do that here either.</summary>
    bool DrawsItems { get; }
    void DrawItem(object place, string id);
    void DrawShape(object place, OldWardrobeShaped shaped, string id);

    /// <summary>The game's own page: it is still the old one and complete.</summary>
    void OpenSavedOutfits(Action<string?> done);
    void TakeOutCustomizer(Action<string?> done);
    void CloseWatch();
    /// <summary>The page is gone.</summary>
    void Close();
}
