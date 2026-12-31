// What the room shop needs from the game. Lists are null while they load; an
// action tells what went wrong in words for the player, or null. Always answer
// an action, also when it timed out: the next one waits for it. Answer once
// the lists here show the change, not before.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

/// <summary>Pack: an amount of a room's currency. Clothing: a custom shirt,
/// which only a storefront in the room can offer.</summary>
internal enum OldRoomShopKind { Key, Consumable, Currency, Pack, Clothing }

internal enum OldRoomShopPart { Room, Keys, Consumables, Currencies, Storefronts, Earnings, Pictures }

internal enum OldRoomShopUse { Ready, Waiting, Active }

internal sealed record OldRoomShopRoom
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsHere { get; init; }
    public bool CoOwner { get; init; }
    public bool Creator { get; init; }
    /// <summary>The player has Rec Room Plus.</summary>
    public bool Plus { get; init; }
    /// <summary>Why nothing can be added or changed right now, such as a
    /// running game, or empty.</summary>
    public string WhyNoChanges { get; init; } = "";
    /// <summary>The player may make currencies here.</summary>
    public bool MakesCurrencies { get; init; }
    public bool HasStorefronts { get; init; }
    public int MostKeys { get; init; } = 100;
    public int MostConsumables { get; init; } = 50;
    public int MostCurrencies { get; init; } = 20;
}

internal sealed record OldRoomShopItem
{
    public string Id { get; init; } = "";
    /// <summary>The id it has in the room's gadgets, which links may use.</summary>
    public string Alias { get; init; } = "";
    public string Name { get; init; } = "";
    public string About { get; init; } = "";
    public string? Picture { get; init; }
    public long Price { get; init; }
    /// <summary>The currency it's sold for, or null for tokens.</summary>
    public string? Currency { get; init; }
    /// <summary>How many the player has; a key is 0 or 1.</summary>
    public int Owned { get; init; }
    /// <summary>Why it can't be bought by this player, or empty.</summary>
    public string WhyNotBuy { get; init; } = "";
    /// <summary>It takes Rec Room Plus to buy it.</summary>
    public bool ForPlus { get; init; }

    // A consumable the player has.
    public OldRoomShopUse Use { get; init; }
    /// <summary>The last time didn't work.</summary>
    public bool UseFailed { get; init; }
    public bool MayRetry { get; init; } = true;
}

/// <summary>What a coupon the player has switched on takes off.</summary>
/// <param name="Price">What is left to pay.</param>
/// <param name="With">The coupon's name.</param>
internal sealed record OldRoomShopSaving(long Price, string With);

/// <param name="Id">Empty while it isn't saved.</param>
internal sealed record OldRoomShopPack(string Id, long Amount, long Price);

internal sealed record OldRoomShopCurrency
{
    public string Id { get; init; } = "";
    public string Alias { get; init; } = "";
    public string Name { get; init; } = "";
    public string About { get; init; } = "";
    public string? Picture { get; init; }
    /// <summary>What the player has of it, or null while it loads.</summary>
    public long? Balance { get; init; }
    /// <summary>The most a player can be awarded in a day.</summary>
    public long DailyLimit { get; init; }
    public IReadOnlyList<OldRoomShopPack>? Packs { get; init; }
    public string WhyNotBuy { get; init; } = "";
}

/// <param name="Of">For a pack, the currency it's from.</param>
internal sealed record OldRoomShopOffer(OldRoomShopKind Kind, string Id, string Of, string Name, string? Picture, long Price, string? Currency);
internal sealed record OldRoomShopShelf(string Id, string Name, IReadOnlyList<OldRoomShopOffer> Offers);

internal sealed record OldRoomShopPerson(string Id, string Name, string? Picture, string Role, int Percent);
/// <param name="Note">What this server does with the shares, in words, or empty.</param>
internal sealed record OldRoomShopEarnings(bool Equal, IReadOnlyList<OldRoomShopPerson> People, string Note = "");

/// <param name="Id">Empty for a new one.</param>
internal sealed record OldRoomShopEdit(OldRoomShopKind Kind, string Id, string Name, string About, string? Picture, long Price, string? Currency);
/// <param name="Packs">All it should have in the end; what isn't in here is deleted.</param>
internal sealed record OldRoomShopCurrencyEdit(string Id, string Name, string About, string? Picture, long DailyLimit, IReadOnlyList<OldRoomShopPack> Packs);

internal interface IOldRoomShopData
{
    /// <summary>Null while it loads.</summary>
    long? Tokens { get; }

    /// <summary>The room, or the one the player is in for "".</summary>
    OldRoomShopRoom? Room(string id);
    IReadOnlyList<OldRoomShopItem>? Keys(string room);
    IReadOnlyList<OldRoomShopItem>? Consumables(string room);
    IReadOnlyList<OldRoomShopCurrency>? Currencies(string room);
    /// <summary>The ids of the storefronts that stand in the room.</summary>
    IReadOnlyList<string>? Storefronts(string room);
    /// <summary>What is in one of them.</summary>
    IReadOnlyList<OldRoomShopShelf>? Shelves(string room, string storefront);
    OldRoomShopEarnings? Earnings(string room);
    /// <summary>Why a part isn't there, or null.</summary>
    string? Problem(OldRoomShopPart part, string room);
    void Reload(OldRoomShopPart part, string room);

    /// <summary>The line that explains keys, consumables or currencies is
    /// shown until the player hides it for good.</summary>
    bool Explains(OldRoomShopKind kind);
    void StopExplaining(OldRoomShopKind kind);
    void OpenCodeOfConduct();

    /// <summary>Null if it costs the usual price.</summary>
    OldRoomShopSaving? Saving(string room, OldRoomShopKind kind, string id);
    /// <param name="price">What the player agreed to; if it costs something
    /// else by now, nothing is bought.</param>
    void Buy(string room, OldRoomShopKind kind, string id, long price, Action<string?> done);
    /// <summary>Answers once it's on its way; what comes of it is in the item.</summary>
    void Use(string room, string id, Action<string?> done);

    /// <summary>The photos taken in the room, which its goods can have, newest first.</summary>
    IReadOnlyList<string>? Pictures(string room);
    void Save(string room, OldRoomShopEdit edit, Action<string?> done);
    /// <param name="done">The problem, if any, and whether the currency was
    /// saved in spite of it: then only its packages are missing.</param>
    void SaveCurrency(string room, OldRoomShopCurrencyEdit edit, Action<string?, bool> done);
    /// <summary>Whether players have bought it; null and a problem if that isn't known.</summary>
    void WasBought(string room, OldRoomShopKind kind, string id, Action<bool?, string?> done);
    /// <summary>Deletes it and saves the room.</summary>
    void Delete(string room, OldRoomShopKind kind, string id, Action<string?> done);
    void SaveEarnings(string room, bool equal, IReadOnlyDictionary<string, int> percents, Action<string?> done);

    /// <summary>The menu isn't on show any more: stop listening.</summary>
    void Close();
}
