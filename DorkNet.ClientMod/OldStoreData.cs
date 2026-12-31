// What the store needs from the game.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

/// <summary>What to show; the game's own numbers.</summary>
[Flags]
internal enum OldStoreFilter
{
    None = 0, ForSale = 1, Owned = 2, Film = 4, Potions = 8, Food = 16, Boxes = 32, Hats = 64, Hair = 128, Accessories = 256, Torso = 512,
    Gloves = 1024, OneStar = 2048, TwoStars = 4096, ThreeStars = 8192, FourStars = 16384, FiveStars = 32768, KoIcons = 65536,
    HairDyes = 131072, Skins = 262144, Featured = 524288, New = 1048576, Members = 2097152, More = 4194304,
}

/// <summary>In the order the game lists them.</summary>
internal enum OldStoreSort { New, NameAToZ, NameZToA, StarsHigh, StarsLow, CostHigh, CostLow }

/// <summary>Which things: a list by its name, and what narrows it down.</summary>
internal sealed record OldStoreAsk(string List, OldStoreFilter Filters = 0, OldStoreSort Sort = OldStoreSort.New, string Words = "", string Tag = "");

/// <summary>What there is so far. Items null while it's loading; a problem if
/// it didn't load, in words for the player.</summary>
internal sealed record OldStoreList<T>(IReadOnlyList<T>? Items, bool More = false, string? Problem = null);

/// <summary>One thing: null while it's loading, or a problem.</summary>
internal sealed record OldStoreOne<T>(T? Value, string? Problem = null) where T : class;

internal sealed record OldStorePerson(string Id, string Name, string? Picture, string Detail = "");

/// <summary>Something the game itself sells. No price: it isn't sold here.</summary>
internal sealed record OldStoreItem(long Id, string Name, int Stars, int? Price, string? Picture)
{
    public string About { get; init; } = "";
    /// <summary>The price without the discount, when there is one.</summary>
    public int? Was { get; init; }
    /// <summary>Why it costs less, such as "Sale", "Rec Room Plus" or both.</summary>
    public string Discount { get; init; } = "";
    public TimeSpan? SaleLeft { get; init; }
    /// <summary>How long it's still sold; zero or less: no longer.</summary>
    public TimeSpan? Left { get; init; }
    public bool MembersOnly { get; init; }
    public bool Owned { get; init; }
    /// <summary>In a gift box that isn't opened yet: theirs once it is, and not
    /// for sale to them until then.</summary>
    public bool InBox { get; init; }
    /// <summary>Clothing can be tried on; a pizza can't.</summary>
    public bool Wearable { get; init; }
    public bool Trying { get; init; }
    public bool Wished { get; init; }
}

/// <summary>Something a player made; its own page belongs to another menu.</summary>
internal sealed record OldStoreInvention(long Id, string Name, int Price, string? Picture, string By, int Cheers = 0);

internal sealed record OldStoreClothing(string Id, string Name, int Price, string? Picture, string By);

/// <summary>The player, as the store sees them.</summary>
internal sealed record OldStoreMe
{
    /// <summary>Null while it isn't known.</summary>
    public long? Tokens { get; init; }
    /// <summary>A member of Rec Room Plus.</summary>
    public bool Plus { get; init; }
    /// <summary>What members pay less in the store, in percent; 0 when the server gives nothing off.</summary>
    public int PlusPercent { get; init; }
    public bool Junior { get; init; }
    /// <summary>Restricted accounts see no inventions or clothing by players.</summary>
    public bool SeesCreations { get; init; } = true;
    public bool InDorm { get; init; }
    /// <summary>The watch at its big size, where the store had no front page.</summary>
    public bool BigWatch { get; init; }
}

/// <summary>Today's free gift. <paramref name="Sent"/>: it's gone already.</summary>
internal sealed record OldStoreFriendotron(bool Sent, int People = 1);

/// <summary>What the store needs. Asking again costs nothing: the first time
/// loads it, after that it's what came. Actions report a problem in words, or
/// null when it worked.</summary>
internal interface IOldStoreData
{
    OldStoreMe Me { get; }
    /// <summary>Null while it isn't known.</summary>
    int? Level { get; }
    /// <summary>From which level on one may give gifts.</summary>
    int GiftLevel { get; }

    /// <summary>Lists: all, featured, clothing, other, members, new, fivestar,
    /// skins, ko, dyes; "wishlist:" with an account id or "me"; "worn" (tried
    /// on and not owned).</summary>
    OldStoreList<OldStoreItem> Items(OldStoreAsk ask);
    /// <summary>Lists: all, featured, trending, subscriptions, popular,
    /// skins-featured, skins-owned, skins-subscriptions, trial.</summary>
    OldStoreList<OldStoreInvention> Inventions(OldStoreAsk ask);
    /// <summary>Lists: all, featured, trending.</summary>
    OldStoreList<OldStoreClothing> Clothing(OldStoreAsk ask);
    void LoadMore(string kind, OldStoreAsk ask);
    /// <summary>After a problem.</summary>
    void Reload(string kind);

    OldStoreOne<OldStoreItem> Item(long id);
    IReadOnlyList<string>? InventionTags { get; }
    OldStoreOne<OldStoreFriendotron> Friendotron { get; }

    /// <summary>Whether items without a picture get one from the game, which
    /// draws them itself.</summary>
    bool DrawsItems { get; }
    /// <summary>Puts the item's picture into an empty place. Call it as long
    /// as the place is on show.</summary>
    void DrawItem(object place, long id);

    /// <param name="group">nearby, close or all.</param>
    OldStoreList<OldStorePerson> People(string group);
    OldStorePerson? Person(string id);

    /// <param name="price">What the player was shown; it is never more.</param>
    void BuyItem(long id, int price, Action<string?> done);
    /// <summary>What was bought last stands in front of the player in a gift
    /// box.</summary>
    bool Boxed { get; }
    void GiveItem(long id, int price, string to, string message, Action<string?> done);
    /// <summary>Puts it on, or takes it off again.</summary>
    void TryItem(long id, Action<string?> done);
    void Wish(long id, bool on, Action<string?> done);
    void SendFree(IReadOnlyList<string> to, string message, Action<string?> done);
    /// <summary>Takes an invention on trial out of the room.</summary>
    void RemoveTrial(long id, Action<string?> done);

    /// <summary>The menu is no longer on show.</summary>
    void Close();
}
