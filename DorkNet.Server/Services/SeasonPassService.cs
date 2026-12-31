using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Services;

/// <summary>
/// The season page of Rec Royale: a row of tiers a player unlocks one after the
/// other with acorns, each with an item and, for players with the Elite
/// upgrade, a second one.
///
/// The game (<c>RecRoyaleUI</c>) unlocks the next tier by itself as soon as the
/// player has the acorns for it, and offers to skip one with tokens. Its acorn
/// bar has ten acorns, so a tier can't cost more than that.
///
/// The tiers are the store items on the shelf <c>season:{season}</c>, cheapest
/// first. Rec Royale has its own list for a server whose admin put nothing
/// there.
/// </summary>
public sealed class SeasonPassService(DorkNetDbContext db, StoreService store)
{
    /// <summary>The season, its shop and its acorns all have this number.</summary>
    public const int RecRoyale = 200;
    public const int Acorns = RecRoyale;
    public const int TierAcorns = 10;
    private const int Tokens = 2;
    private const int TierTokens = 1_000;
    private const int EliteTokens = 10_000;

    /// <summary>Sent as the Elite upgrade's item number, far above the store's
    /// own ones.</summary>
    public const int EliteItemId = 2_000_000_000;

    /// <summary>The outfits the ranks are named after, up to the beekeeper.
    /// None of these is in the wardrobe a new player starts with.</summary>
    private static readonly (string Basic, string Elite)[] RecRoyaleTiers =
    [
        // Rec Royale Shirt; Backpack (Camping Pattern)
        ("wardrobe-colored-1940c740-695d-4481-a802-bb11b6561635-recroyale", "equipment-skin:[RecRoyale_Backpack]:6c3b26cd-b38e-492b-a124-759cbcec1396"),
        // Lumberjack Cap, red and green
        ("wardrobe-b537c30c-faef-4649-9a1f-be3985936f93", "wardrobe-colored-b537c30c-faef-4649-9a1f-be3985936f93-shirt_green"),
        // Lumberjack Shirt, red and green
        ("wardrobe-350c5c1e-318b-4233-a7e5-1f49909d8e65", "wardrobe-colored-350c5c1e-318b-4233-a7e5-1f49909d8e65-green"),
        // Scout Cap, tan and blue
        ("wardrobe-f60e093f-33be-4527-b827-060adc77b1f4", "wardrobe-colored-f60e093f-33be-4527-b827-060adc77b1f4-blue"),
        // Scout Shirt, tan and blue
        ("wardrobe-a96e168c-0c4d-4c70-9f8a-c8f07164ce99", "wardrobe-colored-a96e168c-0c4d-4c70-9f8a-c8f07164ce99-scoutgarrison_hat_blue"),
        // Scout Skirt, green and red
        ("wardrobe-35f60d27-22cf-4e17-8f39-c9e3a9fa2291", "wardrobe-colored-35f60d27-22cf-4e17-8f39-c9e3a9fa2291-red"),
        // Scout Sash, green and blue
        ("wardrobe-bf9dc196-5727-4752-8126-7ad5fcd96d55", "wardrobe-colored-bf9dc196-5727-4752-8126-7ad5fcd96d55-shoulder_blue"),
        // KO - Ranger; Backpack (Camo)
        ("consumable-koconsumable-ranger", "equipment-skin:[RecRoyale_Backpack]:523e3615-4633-41a3-9b2d-17d3207a684b"),
        // Safari Gloves, tan and green
        ("wardrobe-74365234-cb72-409d-8cf5-9a7209f707e1", "wardrobe-colored-74365234-cb72-409d-8cf5-9a7209f707e1-safari_hat_green"),
        // Safari Hat, tan and green
        ("wardrobe-418ed21e-766f-4c69-9d57-6f866dcc7feb", "wardrobe-colored-418ed21e-766f-4c69-9d57-6f866dcc7feb-green"),
        // Safari Shirt, tan and green
        ("wardrobe-1041d745-c5e9-4218-a3e1-198f5c9c418c", "wardrobe-colored-1041d745-c5e9-4218-a3e1-198f5c9c418c-hat_green"),
        // Hiker Hat; Backpack (Tiger)
        ("wardrobe-d52ff2bb-d396-478d-8153-2aa845feb306", "equipment-skin:[RecRoyale_Backpack]:12b54ad2-3847-41db-9ed4-88e8dad63024"),
        // Hiker Shirt; Zombie Boyscout Shirt
        ("wardrobe-32cdcbc0-6a9e-4245-980f-6888f12fe065", "wardrobe-colored-a96e168c-0c4d-4c70-9f8a-c8f07164ce99-zombie"),
        // Hiker Backpack; Frontier Forest hair dye
        ("wardrobe-3916a22b-ef4b-4ecc-9945-fd57867af597", "hairdye-pastel-green"),
        // Backpack (Denim) and (Gold)
        ("equipment-skin:[RecRoyale_Backpack]:5c848a04-f528-423b-8be1-4b5cd43a75c2", "equipment-skin:[RecRoyale_Backpack]:ujZ4Hl0HO06OysqZcqHhmg"),
        // Ranger Hat, tan and green
        ("wardrobe-f277af6a-0807-4716-8948-1bee236ffb74", "wardrobe-colored-f277af6a-0807-4716-8948-1bee236ffb74-green"),
        // Ranger Uniform, tan and green
        ("wardrobe-fb907eb2-91c8-45ff-84a5-462bb86ea7de", "wardrobe-colored-fb907eb2-91c8-45ff-84a5-462bb86ea7de-green"),
        // Beekeeper Gloves, white and gold
        ("wardrobe-4025e4c4-abaa-4729-a2a3-a7175313e5ed", "wardrobe-colored-4025e4c4-abaa-4729-a2a3-a7175313e5ed-gold"),
        // Beekeeper Suit, white and gold
        ("wardrobe-1ebbfdfc-f72b-4d70-99d4-4d527f896aa7", "wardrobe-colored-1ebbfdfc-f72b-4d70-99d4-4d527f896aa7-wrist_gold"),
        // Beekeeper Veil, white and gold
        ("wardrobe-96bc2f9f-ce3a-4c4c-b92c-cfed4ed4594f", "wardrobe-colored-96bc2f9f-ce3a-4c4c-b92c-cfed4ed4594f-wrist_gold"),
    ];

    public sealed record Tier(int Number, StoreItemEntity Basic, StoreItemEntity? Elite, long TokenPrice)
    {
        public int ItemId => StoreService.PurchasableItemIdFor(Basic);
    }

    public sealed record Progress(int Tier, bool HasElite, DateTime? ModifiedAt);

    /// <summary>What a tier or the Elite upgrade costs in a currency, before
    /// the member discount; null when it isn't sold for that one.</summary>
    public static long? PriceOf(Tier tier, int currencyType) => currencyType switch
    {
        Acorns => TierAcorns,
        Tokens => tier.TokenPrice,
        _ => null,
    };

    public static long? ElitePrice(int currencyType) => currencyType == Tokens ? EliteTokens : null;

    public static string ShelfFor(int season) => $"season:{season}";

    public async Task<List<Tier>> TiersAsync(int season)
    {
        var shelf = ShelfFor(season);
        var items = await db.StoreItems.AsNoTracking().Where(s => s.IsActive && s.Storefront == shelf)
            .OrderBy(s => s.Price).ThenBy(s => s.Id).ToListAsync();
        if (items.Count > 0)
            return items.Select((item, i) => new Tier(i + 1, item, null,
                item.CurrencyType == Tokens ? item.Price : TierTokens)).ToList();
        if (season != RecRoyale) return [];

        var slugs = RecRoyaleTiers.SelectMany(t => new[] { t.Basic, t.Elite }).ToList();
        var bySlug = await db.StoreItems.AsNoTracking().Where(s => slugs.Contains(s.Slug)).ToDictionaryAsync(s => s.Slug);
        return RecRoyaleTiers.Where(t => bySlug.ContainsKey(t.Basic))
            .Select((t, i) => new Tier(i + 1, bySlug[t.Basic], bySlug.GetValueOrDefault(t.Elite), TierTokens)).ToList();
    }

    /// <summary>A player's season is kept in the progress table: one
    /// <c>seasonTier:{season}:{number}</c> for each tier and
    /// <c>seasonElite:{season}</c>.</summary>
    public async Task<Progress> ProgressAsync(long playerId, int season)
    {
        var (tiers, elite) = (TierKey(season), EliteKey(season));
        var rows = await db.ObjectiveProgress.AsNoTracking()
            .Where(o => o.PlayerId == playerId && (o.Key == elite || o.Key.StartsWith(tiers)))
            .Select(o => new { o.Key, o.ClearedAt }).ToListAsync();
        return new Progress(rows.Count(r => r.Key != elite), rows.Any(r => r.Key == elite), rows.Max(r => r.ClearedAt));
    }

    /// <summary>Notes that the player reached a tier and packs its items. The
    /// caller saves.</summary>
    public async Task<List<GiftPackageEntity>> UnlockAsync(long playerId, int season, Tier tier, bool hasElite)
    {
        Record(playerId, TierKey(season) + tier.Number);
        return await PackAsync(playerId, hasElite && tier.Elite is { } elite ? [tier.Basic, elite] : [tier.Basic]);
    }

    /// <summary>Notes the Elite upgrade and packs the Elite items of the tiers
    /// the player already has. The caller saves.</summary>
    public async Task<List<GiftPackageEntity>> UpgradeAsync(long playerId, int season, IEnumerable<Tier> reached)
    {
        Record(playerId, EliteKey(season));
        return await PackAsync(playerId, reached.Select(t => t.Elite).OfType<StoreItemEntity>());
    }

    /// <summary>One gift box for each item, with something else in it when the
    /// player already has the item.</summary>
    private async Task<List<GiftPackageEntity>> PackAsync(long playerId, IEnumerable<StoreItemEntity> items)
    {
        const int recRoyaleGift = 1200; // the game's gift context, for the look of the box
        var boxes = new List<GiftPackageEntity>();
        foreach (var item in items)
        {
            var box = await store.HasOrAwaitsAsync(playerId, item) ? await store.RandomBoxAsync(playerId, recRoyaleGift) : null;
            box ??= StoreService.BoxWith(item, playerId);
            box.GiftContext = recRoyaleGift;
            boxes.Add(box);
        }
        db.GiftPackages.AddRange(boxes);
        return boxes;
    }

    private void Record(long playerId, string key) => db.ObjectiveProgress.Add(new ObjectiveProgressEntity
    {
        PlayerId = playerId,
        Key = key,
        IsCompleted = true,
        ClearedAt = DateTime.UtcNow,
    });

    private static string TierKey(int season) => $"seasonTier:{season}:";

    private static string EliteKey(int season) => $"seasonElite:{season}";
}
