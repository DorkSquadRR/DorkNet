// What the pages about inventions and custom clothing need from the game.
using System;
using System.Collections.Generic;

namespace DorkNet.ClientMod;

/// <summary>What others may do with an invention, from least to most.</summary>
internal enum OldCreationsLeave { UseOnly, EditAndSave, Publish }

internal enum OldCreationsKind { Inventions, Clothing }

internal sealed record OldCreationsPerson(string Id, string Name, string? Picture);

/// <summary>One in a list. No <paramref name="Price"/>: it isn't out yet.</summary>
internal sealed record OldCreationsCard(string Id, string Name, string? Picture, int? Price, bool Owned = false, bool Certified = false);

/// <summary>Somebody's list, as far as it is loaded.</summary>
internal sealed class OldCreationsList
{
    public string Owner = "";
    public bool Mine;
    public IReadOnlyList<OldCreationsCard> Cards = Array.Empty<OldCreationsCard>();
    public bool HasMore;
}

internal sealed class OldCreationsInvention
{
    public string Id = "", Name = "", Description = "";
    public string? Picture;
    public OldCreationsPerson Creator = new("", "", null);
    /// <summary>The player's own words for it, and those the game adds.</summary>
    public IReadOnlyList<string> Tags = Array.Empty<string>(), AutoTags = Array.Empty<string>();
    public bool IsMine, IsPublished = true, IsUnlisted, IsCertified, IsDormSkin;
    public int Price;
    /// <summary>In percent of what a room may hold; null while it loads.</summary>
    public float? Ink;
    /// <summary>Low, Medium or High.</summary>
    public string InkLevel = "";
    public OldCreationsLeave Leave;
    public bool HasKeyLock = true;
    public long Owners, Rooms, Cheers;
    /// <summary>Less than nothing while it isn't known.</summary>
    public long Subscribers;
    public bool IsCheered, IsSubscribed, IsOwned, IsSpawned, IsTrying;
    public bool MaySubscribe, MayReport, MayShare, MayEdit, MayUpdate, MayUnpublish, MayDelete;
    /// <summary>Whether what others may do can be changed before publishing.</summary>
    public bool MaySetLeave;
    /// <summary>Why it can't be spawned or tried here; empty when it can.</summary>
    public string WhyNot = "";
}

internal sealed class OldCreationsClothing
{
    public string Id = "", Name = "", Description = "";
    public string? Picture;
    public OldCreationsPerson Creator = new("", "", null);
    public bool IsMine, IsPublic, IsOwned, IsSubscribed, MaySubscribe, MayReport;
    public int Price;
    public long Subscribers;
    /// <summary>Why it can't be bought although it's for sale, or a warning
    /// that the wardrobe is nearly full.</summary>
    public string WhyNot = "", Warning = "";
}

/// <summary>The lengths and prices the game accepts.</summary>
internal sealed class OldCreationsLimits
{
    public int InventionPriceLeast = 250, InventionPriceMost = 10_000, InventionPriceStep = 250, Tags = 5;
    public int ClothingNameLeast = 3, ClothingNameMost = 40, ClothingAboutLeast = 10, ClothingAboutMost = 174, ClothingPriceLeast = 1_000, ClothingPriceMost = 10_000;
}

/// <summary>What is null is still loading. An action calls back with null when
/// it worked, otherwise with what went wrong, in words for the player.</summary>
internal interface IOldCreationsData
{
    OldCreationsLimits Limits { get; }
    long? Tokens { get; }
    bool HasPlus { get; }
    void JoinPlus();
    /// <summary>Whether there is a page to try clothing on.</summary>
    bool HasWardrobe { get; }

    /// <param name="account">Whose; empty for the player's own.</param>
    /// <param name="filter">A tag from <see cref="Filters"/>, or empty.</param>
    OldCreationsList? List(OldCreationsKind kind, string account, string search, string filter);
    void LoadMore(OldCreationsKind kind, string account, string search, string filter);
    IReadOnlyList<string> Filters(OldCreationsKind kind, string account);
    /// <summary>Takes out the Maker Pen and closes the watch.</summary>
    void MakeInvention(Action<string?> done);
    void MakeClothing(Action<string?> done);

    OldCreationsInvention? Invention(string id);
    OldCreationsClothing? Clothing(string id);
    /// <summary>What went wrong while loading; the key is that of the view,
    /// such as "invention:12". Null when nothing did.</summary>
    string? Problem(string key);
    void Reload(string key);
    void SetSubscribed(string account, bool on, Action<string?> done);

    // Inventions
    void SetCheered(string id, bool on, Action<string?> done);
    /// <summary>Gets a free one, or pays for it. <paramref name="price"/> is
    /// what the player saw; if it changed since, this fails.</summary>
    void GetInvention(string id, int price, Action<string?> done);
    void Try(string id, Action<string?> done);
    void Spawn(string id, Action<string?> done);
    void Despawn(string id, Action<string?> done);
    int TrialMinutes { get; }
    bool WarnsBeforeDespawn { get; set; }
    /// <summary>The dorm skin that a new one would replace; empty for none.</summary>
    string DormSkin { get; }
    void Share(string id, Action<string?> done);

    // Your own inventions
    void ChangePicture(string id, Action<string?> done);
    void SetName(string id, string name, Action<string?> done);
    void SetDescription(string id, string description, Action<string?> done);
    void SetTags(string id, IReadOnlyList<string> tags, Action<string?> done);
    IReadOnlyList<string> SuggestedTags(string id);
    void SetLeave(string id, OldCreationsLeave leave, bool keyLock, Action<string?> done);
    void SetPrice(string id, int price, Action<string?> done);
    /// <summary>Takes out the Maker Pen and closes the watch: what is in an
    /// invention can only be changed on the pen's own page.</summary>
    void Update(string id, Action<string?> done);
    void Publish(string id, int price, OldCreationsLeave leave, bool keyLock, bool listed, Action<string?> done);
    bool MayPublishUnlisted { get; }
    void Unpublish(string id, Action<string?> done);
    void DeleteInvention(string id, Action<string?> done);
    void ShowCodeOfConduct();
    bool MayAnnounce { get; }
    /// <summary>The page to write one for the subscribers.</summary>
    void Announce(OldCreationsInvention made);

    // Clothing
    void BuyClothing(string id, int price, Action<string?> done);
    void SaveClothing(string id, string name, string description, int price, bool isPublic, Action<string?> done);
    void DeleteClothing(string id, Action<string?> done);
    /// <summary>What was just drawn on the clothing board, still without a
    /// name; null while its picture is being made.</summary>
    OldCreationsClothing? NewClothing();
    void CreateClothing(string name, string description, int price, bool isPublic, Action<string?> done);
    /// <summary>The id of what <see cref="CreateClothing"/> made last.</summary>
    string Created { get; }

    /// <summary>The menu went out of sight.</summary>
    void Close();
}
