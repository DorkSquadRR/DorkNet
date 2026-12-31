using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using DorkNet.Server.Controllers.API.Avatar.V4;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Services;

/// <summary>
/// Owns the in-game store catalog, the storefronts API shaping, and
/// the purchase flow (verify balance → deduct currency → grant item to
/// inventory). The watch's "Shop" tab fetches this via
/// <c>GET api/storefronts/v3/all</c> and friends; the purchase flow
/// runs through <c>POST api/purchase/v1/{initiate|process|complete}</c>.
///
/// Currency: items are priced in tokens (CurrencyType=2), the same
/// currency the level-up + cheer-receive flow grants. Real-money
/// purchases (CurrencyType=1) are intentionally not wired up — this is
/// a private server.
/// </summary>
public class StoreService(
    DorkNetDbContext db, LevelService level, IConfiguration config, NotificationService notifications)
{
    public const long StoreItemPrice = 1;
    public const string AllStorefrontKey = "all";
    public const string RroStorefrontKey = "rro";
    private const int StoreAvatarItemTypeOutfit = 0;
    private const int StoreAvatarItemTypeHairDye = 1;
    private const int GiftBoxContentHairDye = 6;
    private const string WardrobePrefix = "wardrobe-";
    public const string EquipmentSkinPrefix = "equipment-skin:";

    public sealed record StorefrontDefinition(
        string Key,
        int? StorefrontType,
        string DisplayName,
        string Scope);

    private static readonly StorefrontDefinition[] StorefrontDefinitions =
    {
        new("main", null, "Main watch catalog", "watch"),
        new("watch", 3, "Watch gift-drop shelf", "watch"),
        new(AllStorefrontKey, null, "All storefront shelves", "shared"),
        new(RroStorefrontKey, null, "All RRO and Rec Center shelves", "shared"),
        new("season:200", null, "Rec Royale season tiers", "season"),
        new("giftdrop:1", 1, "Laser Tag", "room"),
        new("giftdrop:2", 2, "Rec Center", "room"),
        new("giftdrop:100", 100, "Quest - Lost Skulls", "room"),
        new("giftdrop:101", 101, "Quest - Dracula", "room"),
        new("giftdrop:102", 102, "Quest - Golden Trophy", "room"),
        new("giftdrop:103", 103, "Quest - Crimson Cauldron", "room"),
        new("giftdrop:200", 200, "Rec Royale", "room"),
        new("giftdrop:300", 300, "Cafe", "room"),
        new("giftdrop:400", 400, "Paintball", "room"),
        new("giftdrop:401", 401, "Paintball - River", "room"),
        new("giftdrop:402", 402, "Paintball - Homestead", "room"),
        new("giftdrop:403", 403, "Paintball - Quarry", "room"),
        new("giftdrop:404", 404, "Paintball - Clear Cut", "room"),
        new("giftdrop:405", 405, "Paintball - Spillway", "room"),
        new("giftdrop:406", 406, "Paintball - Sunset Drive-In", "room"),
        new("giftdrop:500", 500, "Bowling", "room"),
        new("giftdrop:600", 600, "Stunt Runner", "room"),
        new("giftdrop:700", 700, "Dorm Mirror", "room"),
    };

    public static IReadOnlyList<StorefrontDefinition> GetStorefrontDefinitions() =>
        StorefrontDefinitions;

    public static string StorefrontKeyForType(int storefrontType) =>
        storefrontType == 3 ? "watch" : $"giftdrop:{storefrontType}";

    private static readonly (string Slug, string Name, string HairColorGuid)[] PermanentHairDyes =
    {
        ("hairdye-red", "Permanent KREQ Red Hair Dye", "xyHGGFKNWEOTnXloDFahPQ"),
        ("hairdye-dark-red", "Permanent Cauldron Crimson Hair Dye", "XCwNFMT1i0i9Q9gJYTLPUQ"),
        ("hairdye-orange", "Permanent Bucket Orange Hair Dye", "1I8AD333gku-iOQlS6WWlw"),
        ("hairdye-yellow", "Permanent Pirate Gold Hair Dye", "pQNfh-3DsEGWfiIls6Qf6g"),
        ("hairdye-green", "Permanent Goblin Green Hair Dye", "TylV8M6zjUaadhxHPWAS-w"),
        ("hairdye-teal", "Permanent EDM Emerald Hair Dye", "wXJZbYCkZE-NMbPVf2YuFA"),
        ("hairdye-cyan", "Permanent H2Oasis Blue Hair Dye", "Bjsgo9ddeUCk3zW1-DdJbw"),
        ("hairdye-blue", "Permanent Butterfly Blue Hair Dye", "yTdx1nVVtECU8Vh7EC8dGA"),
        ("hairdye-dark-blue", "Permanent Ranger Roy-Al Blue Hair Dye", "3ksu_FLaukeJ-YE90jb4Ow"),
        ("hairdye-purple", "Permanent Propulsion Purple Hair Dye", "53y1prYATU2drZDS-jpaqg"),
        ("hairdye-dark-purple", "Permanent Gizmo Grape Hair Dye", "QmgjYhH_L0q58eF5SWeDhQ"),
        ("hairdye-pink", "Permanent Mousebot Magenta Hair Dye", "8k_gZA_lrEyJxI19GrcAZg"),
        ("hairdye-dark-pink", "Permanent Recreational Raspberry Hair Dye", "yejur5BbR0mevbH-rzgXYA"),
        ("hairdye-pastel-red", "Permanent Rebel Rose Hair Dye", "aziIarpSREmcT6vihduPwA"),
        ("hairdye-pastel-orange", "Permanent PVPeach Hair Dye", "0RUmjv2bL0ydbKU61dlqlg"),
        ("hairdye-pastel-yellow", "Permanent Standee Sandy Hair Dye", "H65ddsxAY0m2sccMrF48Aw"),
        ("hairdye-pastel-green", "Permanent Frontier Forest Hair Dye", "LBz3a9520kiOOMMOwsTExg"),
        ("hairdye-pastel-teal", "Permanent Jungle Jade Hair Dye", "Sc8S3QiTIUuXNJZD6geY1Q"),
        ("hairdye-pastel-cyan", "Permanent Circuit Cerulean Hair Dye", "W5E2gDCKY0SXaKytP89-OA"),
        ("hairdye-pastel-blue", "Permanent Paula's Periwinkle Hair Dye", "_2QGtfHzuUSq0eyI84rImw"),
        ("hairdye-pastel-purple", "Permanent Lounge Lavender Hair Dye", "qp_vRXZQPU2rlx_IU1Vr8Q"),
        ("hairdye-pastel-pink", "Permanent Maker Mauve Hair Dye", "G129V_kVXkSLN2OG8EjSqQ"),
    };

    /// <summary>Every permanent hair-dye store slug — used by the admin
    /// "unlock all items" action to drop the whole hair-dye set into a
    /// player's <see cref="PlayerInventoryEntity"/> (hair dyes are owned as
    /// consumable slugs, not avatar GUIDs).</summary>
    public static IEnumerable<string> AllHairDyeSlugs =>
        PermanentHairDyes.Select(d => d.Slug);

    private bool EnableWatchGiftDrops =>
        config.GetValue("Store:EnableWatchGiftDrops", true);

    private int MaxWatchGiftDrops =>
        // 0 means no cap. Keep the switch configurable in case a
        // deployment needs to temporarily reduce the shelf size while
        // debugging a bad catalog row.
        config.GetValue("Store:MaxWatchGiftDrops", 0);

    /// <summary>Sample rows from before the catalogue came from the game. The
    /// client has no item behind them, so it never lists them.</summary>
    private static readonly (string Slug, string Name, string Desc, string Category, long Price, string Image, string Storefront)[] StarterItems =
    {
        // Hats / heads
        ("dorknet-cap-classic",   "Classic Cap",         "A simple cap. Comfortable, unremarkable.",                  "head",       150,  "store_classic_cap.png", "main"),
        ("dorknet-bowler-hat",    "Bowler Hat",          "Tipped at a jaunty angle. Goes with everything.",           "head",       400,  "store_bowler_hat.png",  "main"),
        ("dorknet-witch-hat",     "Witch Hat",           "Pointy. Definitely magical.",                               "head",       650,  "store_witch_hat.png",   "main"),
        // Torso
        ("dorknet-tee-server",    "Server Crew Tee",     "Sworn to defend the JWT secret.",                           "torso",      300,  "store_tee_server.png",  "main"),
        ("dorknet-hoodie-cyber",  "Cyber Hoodie",        "Glowing accents. Optimised for late-night coding.",         "torso",      900,  "store_hoodie_cyber.png","main"),
        ("dorknet-jacket-bomber", "Bomber Jacket",       "Sleek, bomber-style — for laser tag and lurking.",          "torso",      850,  "store_jacket_bomber.png","main"),
        // Legs
        ("dorknet-jeans-classic", "Blue Jeans",          "Standard issue. Goes with anything.",                        "legs",       200,  "store_jeans.png",       "main"),
        ("dorknet-cargo-pants",   "Cargo Pants",         "Lots of pockets — for inventions, snacks, secrets.",         "legs",       450,  "store_cargo_pants.png", "main"),
        // Feet
        ("dorknet-sneakers",      "Sneakers",            "Soft soles. Quiet on the dorm floor.",                       "feet",       250,  "store_sneakers.png",    "main"),
        ("dorknet-boots-combat",  "Combat Boots",        "Polished. Heavy. Great for stomping.",                       "feet",       550,  "store_boots_combat.png","main"),
        // Accessories
        ("dorknet-shades",        "Sunglasses",          "Maximum chill. Slightly inappropriate indoors.",             "accessory",  300,  "store_shades.png",      "main"),
        ("dorknet-watch-rgb",     "RGB Smartwatch",      "Glowing wrist accessory. Cycles through every colour.",      "accessory",  700,  "store_watch_rgb.png",   "main"),
        ("dorknet-cape-velvet",   "Velvet Cape",         "Floor-length. Suitable for entering a room dramatically.",   "accessory",  1200, "store_cape_velvet.png", "main"),
        // Hair
        ("dorknet-hair-mohawk",   "Mohawk",              "Sharp. Loud. Possibly aerodynamic.",                         "hair",       800,  "store_hair_mohawk.png", "main"),
        ("dorknet-hair-flowing",  "Flowing Locks",       "Long. Glossy. Definitely waving in some imaginary breeze.",   "hair",       650,  "store_hair_flowing.png","main"),
        // Face
        ("dorknet-face-grin",     "Permanent Grin",      "A confident, slightly unsettling smile.",                    "face",       350,  "store_face_grin.png",   "main"),
        ("dorknet-face-monocle",  "Monocle & Mustache",  "Distinguished. Possibly inherited.",                         "face",       550,  "store_face_monocle.png","main"),
        // Consumables
        ("dorknet-firework",      "Firework",            "One-shot launch. Spectacular. Not edible.",                  "consumable", 50,   "store_firework.png",    "main"),
        ("dorknet-pizza-slice",   "Pizza Slice",         "Looks great on the watch. Also restores 5 imaginary HP.",    "consumable", 25,   "store_pizza.png",       "main"),
        // Room templates
        ("dorknet-template-cozy", "Cozy Cabin Template", "A wood-cabin starter for new rooms — fireplace included.",   "roomtemplate", 1500, "store_template_cozy.png", "main"),
        // Limited-time items in the gift drop storefront
        ("dorknet-gift-mystery1", "Mystery Box (Tier 1)","Contains a randomised cosmetic. Open with caution.",         "consumable", 100,  "store_mystery_t1.png",  "giftdrop:1"),
        ("dorknet-gift-mystery2", "Mystery Box (Tier 2)","A heftier mystery box. More chance of rare drops.",          "consumable", 500,  "store_mystery_t2.png",  "giftdrop:1"),
        ("dorknet-gift-aura",     "Golden Aura",         "Limited-time aura cosmetic — radiates while you're nearby.","accessory",  2500, "store_gift_aura.png",   "giftdrop:2"),
    };

    /// <summary>Idempotent seed of a starter catalog so the store is
    /// non-empty on first boot. Only inserts items whose Slug isn't
    /// already in the DB; safe to call repeatedly.</summary>
    public async Task SeedAsync()
    {
        var existing = await db.StoreItems
            .Select(i => i.Slug)
            .ToListAsync();
        var existingSet = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);

        // Drop stale wardrobe-* rows whose embedded GUID isn't in the
        // current avatar_item_lookup.json safelist. The previous seed
        // pulled GUIDs from outfits_assets_*.bundle MonoBehaviours
        // (mask/swatch ASSET GUIDs, not AvatarItem GUIDs); those tiles
        // can't render their 3D preview because the watch's
        // avatarItemPrefabLookup doesn't have those keys. Removing
        // them prevents broken tiles from cluttering the store.
        var safe = DorkNet.Server.Controllers.API.Avatar.V4.AvatarItemsController.SafeGuids;
        if (safe.Count > 0)
        {
            // Skip wardrobe-colored-* — those resolve through the color
            // variant catalog, not the safe-GUID set, and the substring
            // after "wardrobe-" is never a bare GUID anyway.
            var stale = await db.StoreItems
                .Where(i => i.Slug.StartsWith("wardrobe-")
                            && !i.Slug.StartsWith(WardrobeColoredPrefix))
                .Select(i => new { i.Id, i.Slug })
                .ToListAsync();
            var toDelete = new List<long>();
            foreach (var row in stale)
            {
                var guid = row.Slug.Substring("wardrobe-".Length);
                // Custom-clothing templates and the clothes everybody has
                // from the start aren't sold; drop rows seeded before they
                // were excluded.
                if (!safe.Contains(guid) || AvatarItemsController.IsBaseAvatarItemGuid(guid)
                    || AvatarItemsController.IsDefaultUnlocked(guid))
                    toDelete.Add(row.Id);
            }
            if (toDelete.Count > 0)
            {
                await db.StoreItems
                    .Where(i => toDelete.Contains(i.Id))
                    .ExecuteDeleteAsync();
                // Re-pull the existing-slug set so the new seed below
                // re-inserts with the correct GUIDs.
                existing = await db.StoreItems.Select(i => i.Slug).ToListAsync();
                existingSet = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
            }
        }

        // Drop orphan wardrobe-colored-* rows whose slug isn't in the
        // current color-variant catalog. When we remove an entry from
        // data/color_variants.json (e.g. because the asset's swatch
        // colors look wrong in-game), the corresponding StoreItems row
        // would otherwise linger as a broken tile.
        if (_variantCatalog.Value.Count > 0)
        {
            var validColored = new HashSet<string>(_variantCatalog.Value.Keys,
                StringComparer.OrdinalIgnoreCase);
            var orphanColored = await db.StoreItems
                .Where(i => i.Slug.StartsWith(WardrobeColoredPrefix))
                .Select(i => new { i.Id, i.Slug })
                .ToListAsync();
            var coloredToDelete = orphanColored
                .Where(r => !validColored.Contains(r.Slug) || IsFree(r.Slug))
                .Select(r => r.Id)
                .ToList();
            if (coloredToDelete.Count > 0)
            {
                await db.StoreItems
                    .Where(i => coloredToDelete.Contains(i.Id))
                    .ExecuteDeleteAsync();
                existing = await db.StoreItems.Select(i => i.Slug).ToListAsync();
                existingSet = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
            }
        }

        var added = false;
        foreach (var entry in StarterItems)
        {
            if (existingSet.Contains(entry.Slug)) continue;
            db.StoreItems.Add(new StoreItemEntity
            {
                Slug = entry.Slug,
                DisplayName = entry.Name,
                Description = entry.Desc,
                Category = entry.Category,
                Price = StoreItemPrice,
                CurrencyType = 2,
                ImageName = entry.Image,
                Storefront = entry.Storefront,
                IsActive = true,
                IsLimitedTime = entry.Storefront.StartsWith("giftdrop:"),
            });
            added = true;
        }
        if (added) await db.SaveChangesAsync();

        await SeedGameCatalogAdditionsAsync(existingSet);
        await SeedEquipmentSkinsAsync(existingSet);
        await SeedClothingFromGameAsync(existingSet);
        await SeedColorVariantsAsync(existingSet);
        await ApplyCatalogAsync();
    }

    // ── Names, prices and rarities ─────────────────────────────────────
    // Source: data/store_catalog.json (tools/build-store-catalog.py), what
    // the real shop called each item and what it charged. The game's own
    // files only have asset names ("Shirt_50sDress") and no prices.
    // Free: every player has it from the start.
    public sealed record CatalogInfo(string Name, long Price, int Rarity, bool Free = false);

    private static readonly Lazy<Dictionary<string, CatalogInfo>> _catalogInfo = new(() =>
    {
        var path = new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() }
            .SelectMany(root => new[] { "data", "Data" }.Select(dir => Path.Combine(root, dir, "store_catalog.json")))
            .FirstOrDefault(File.Exists);
        if (path is null) return new();
        using var fs = File.OpenRead(path);
        return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, CatalogInfo>>(fs,
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
    });

    public static bool TryGetCatalogInfo(string slug, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out CatalogInfo? info) =>
        _catalogInfo.Value.TryGetValue(slug, out info);

    private static bool IsFree(string slug) => TryGetCatalogInfo(slug, out var info) && info.Free;

    /// <summary>The colours every player has from the start, by the id the
    /// game knows them by. The plain items are in the game's own list, which
    /// doesn't say which colours belong to it.</summary>
    public static IEnumerable<string> FreeColours() =>
        _variantCatalog.Value.Where(v => IsFree(v.Key)).Select(v => v.Value.descriptor);

    /// <summary>Skins seeded earlier that this build of the game doesn't have.</summary>
    private static readonly string[] MissingSkins =
    [
        EquipmentSkinSlug("[Arrow]", "b862383e-0de3-492d-8f72-25e756287687"),
        EquipmentSkinSlug("[CrossbowBolt]", "17fe7b44-3169-4bbc-b176-c104b8c2c167"),
    ];

    /// <summary>Gives every built-in row its real name and price, also rows a
    /// running server already had. A row an admin changed keeps its values;
    /// only one that still has its old asset name gets the real name, and the
    /// real price if it was never priced.</summary>
    private async Task ApplyCatalogAsync()
    {
        await db.StoreItems.Where(i => MissingSkins.Contains(i.Slug)).ExecuteDeleteAsync();

        foreach (var item in await db.StoreItems.ToListAsync())
        {
            if (!TryGetCatalogInfo(item.Slug, out var info)) continue;
            // Both dates are set together when a row is made.
            var edited = item.UpdatedAt - item.CreatedAt > TimeSpan.FromSeconds(1);
            if (edited && (item.DisplayName == info.Name || item.DisplayName != AssetName(item.Slug))) continue;
            item.DisplayName = info.Name;
            item.Description = string.Empty;
            if (!edited || (item.Price == StoreItemPrice && item.CurrencyType == 2)) item.Price = info.Price;
        }

        // Gift boxes saved with the old food ids, which the game can't look up.
        foreach (var gift in await db.GiftPackages.Where(g => g.ConsumableItemDesc.StartsWith("[")).ToListAsync())
            gift.ConsumableItemDesc = ConsumableIdFor(gift.ConsumableItemDesc);
        await db.SaveChangesAsync();
    }

    /// <summary>The name a row was seeded with, made from the asset name.</summary>
    private static string AssetName(string slug)
    {
        if (_variantCatalog.Value.TryGetValue(slug, out var variant)) return $"{VariantItemName(variant)} — {variant.color}";
        if (_equipmentSkinCatalog.Value.TryGetValue(slug, out var skin)) return skin.display_name;
        if (ConsumableCatalog.TryGetValue(slug, out var food)) return food.name;
        if (PermanentHairDyes.FirstOrDefault(d => d.Slug == slug).Name is { } dye) return dye;
        return slug.StartsWith(WardrobePrefix, StringComparison.Ordinal)
            && AvatarItemsController.Catalog.TryGetValue(slug[WardrobePrefix.Length..], out var item)
            ? item.FriendlyName : string.Empty;
    }

    private static string VariantItemName(ColorVariantEntry entry)
    {
        var name = (entry.item_name ?? string.Empty).Trim('(', ')');
        foreach (var slot in new[] { "Hat_", "Shirt_", "Head_", "Hair_", "Eye_", "Wrist_",
                                     "Neck_", "Beard_", "Pants_", "Feet_", "Accessory_",
                                     "Belt_", "Hand_" })
        {
            if (name.StartsWith(slot)) { name = name[slot.Length..]; break; }
        }
        return name.Replace('_', ' ').Trim();
    }

    private async Task SeedGameCatalogAdditionsAsync(HashSet<string> existingSlugs)
    {
        var added = false;

        foreach (var dye in PermanentHairDyes)
        {
            if (existingSlugs.Contains(dye.Slug)) continue;
            db.StoreItems.Add(new StoreItemEntity
            {
                Slug = dye.Slug,
                DisplayName = dye.Name,
                Category = "consumable",
                Price = StoreItemPrice,
                CurrencyType = 2,
                ImageName = string.Empty,
                Storefront = "main",
                IsActive = true,
                IsLimitedTime = false,
            });
            existingSlugs.Add(dye.Slug);
            added = true;
        }

        // Food / KO / camera-film / potion consumables from the client's
        // baked ConsumableCollectionRuntimeConfig (data/consumables.json).
        // These populate the watch Shop's Consumables tab.
        foreach (var c in ConsumableCatalog.Values)
        {
            if (existingSlugs.Contains(c.slug)) continue;
            db.StoreItems.Add(new StoreItemEntity
            {
                Slug = c.slug,
                DisplayName = c.name,
                Category = "consumable",
                Price = StoreItemPrice,
                CurrencyType = 2,
                ImageName = string.Empty,
                Storefront = "main",
                IsActive = true,
                IsLimitedTime = false,
            });
            existingSlugs.Add(c.slug);
            added = true;
        }

        if (added) await db.SaveChangesAsync();
    }

    // ── Consumables (food / potions / KO / camera film) ────────────────
    // Source: data/consumables.json, extracted offline from the client's
    // ConsumableCollectionRuntimeConfig MonoBehaviour (resources.assets).
    // The client looks a consumable up by its guid (the dictionary
    // EDLDOHCMJNI builds), so that is what ConsumableItemDesc carries;
    // <c>consumable_desc</c> is the prefab name.
    public sealed class ConsumableEntry
    {
        public string slug { get; set; } = string.Empty;
        public string name { get; set; } = string.Empty;
        public string consumable_desc { get; set; } = string.Empty;
        public string guid { get; set; } = string.Empty;
        public string family { get; set; } = string.Empty;
        public string family_label { get; set; } = "Consumable";
        /// <summary>LimitType / LimitCount of the game's ConsumableInfo: what
        /// one of it holds, "uses" (LimitType Usage) or "seconds" (Time).
        /// The game takes our Count as exactly that.</summary>
        public string limit_type { get; set; } = "uses";
        public int limit_count { get; set; } = 1;
        public bool InSeconds => limit_type == "seconds";
    }

    /// <summary>What one of an item holds; null for what is counted one by
    /// one.</summary>
    private static ConsumableEntry? LimitOf(string slug) =>
        ConsumableCatalog.TryGetValue(slug, out var item) && item.limit_count > 1 ? item : null;

    /// <summary>Whether the game keeps every single one of this item apart,
    /// each with its own time left.</summary>
    public static bool IsBottle(string slug, out int seconds)
    {
        var limit = LimitOf(slug);
        seconds = limit?.limit_count ?? 0;
        return limit is { InSeconds: true };
    }

    /// <summary>An unsaved full one of an item the player has none of.</summary>
    public static PlayerInventoryEntity FirstOf(long playerId, string slug)
    {
        var limit = LimitOf(slug);
        return new() { PlayerId = playerId, ItemSlug = slug, Quantity = limit?.limit_count ?? 1, Bottle = limit is null ? 0 : 1 };
    }

    /// <summary>Items from before uses and seconds were counted: a film gave
    /// one photo, a potion one second. Each becomes a full one. Such a row has
    /// no bottle number yet, so this changes it only once.</summary>
    public static async Task CountOldItemsInUsesAsync(DorkNetDbContext db)
    {
        var slugs = ConsumableCatalog.Keys.Where(s => LimitOf(s) is not null).ToList();
        foreach (var row in await db.PlayerInventory.Where(p => p.Bottle == 0 && slugs.Contains(p.ItemSlug)).ToListAsync())
        {
            var limit = LimitOf(row.ItemSlug)!;
            var had = Math.Max(1, row.Quantity);
            row.Bottle = 1;
            row.Quantity = limit.InSeconds ? limit.limit_count : had * limit.limit_count;
            if (!limit.InSeconds) continue;
            for (var bottle = 2; bottle <= had; bottle++)
                db.PlayerInventory.Add(new() { PlayerId = row.PlayerId, ItemSlug = row.ItemSlug, Quantity = limit.limit_count, Bottle = bottle, AcquiredAt = row.AcquiredAt });
        }
        await db.SaveChangesAsync();
    }

    private static readonly Lazy<Dictionary<string, ConsumableEntry>> _consumableCatalog =
        new(LoadConsumableCatalog);

    public static IReadOnlyDictionary<string, ConsumableEntry> ConsumableCatalog =>
        _consumableCatalog.Value;

    private static Dictionary<string, ConsumableEntry> LoadConsumableCatalog()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "data", "consumables.json"),
            Path.Combine(AppContext.BaseDirectory, "Data", "consumables.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "data", "consumables.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "DorkNet.Server", "Data", "consumables.json"),
        };
        var path = candidates.FirstOrDefault(File.Exists);
        if (path is null) return new();

        try
        {
            using var fs = File.OpenRead(path);
            var rows = System.Text.Json.JsonSerializer.Deserialize<List<ConsumableEntry>>(fs,
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? new List<ConsumableEntry>();
            var bySlug = new Dictionary<string, ConsumableEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                if (string.IsNullOrWhiteSpace(row.slug) || string.IsNullOrWhiteSpace(row.guid))
                    continue;
                bySlug[row.slug] = row;
            }
            return bySlug;
        }
        catch
        {
            return new();
        }
    }

    // ── Equipment skins ────────────────────────────────────────────
    // Source: data/equipment_skins.json. The old client does not infer
    // equipment reward payloads from a store slug; it expects the exact
    // PrefabName + ModificationGuid pair from the equipment skin runtime
    // config. Keep those values data-driven so new verified skin rows can
    // be added without changing controller code.
    public sealed class EquipmentSkinEntry
    {
        public string prefab_name { get; set; } = string.Empty;
        public string modification_guid { get; set; } = string.Empty;
        public string display_name { get; set; } = string.Empty;
    }

    private sealed class EquipmentSkinFile
    {
        public List<EquipmentSkinEntry> items { get; set; } = new();
    }

    private static readonly Lazy<Dictionary<string, EquipmentSkinEntry>> _equipmentSkinCatalog =
        new(LoadEquipmentSkinCatalog);

    public static IReadOnlyDictionary<string, EquipmentSkinEntry> EquipmentSkinCatalog =>
        _equipmentSkinCatalog.Value;

    private static Dictionary<string, EquipmentSkinEntry> LoadEquipmentSkinCatalog()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "data", "equipment_skins.json"),
            Path.Combine(AppContext.BaseDirectory, "Data", "equipment_skins.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "data", "equipment_skins.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "DorkNet.Server", "Data", "equipment_skins.json"),
        };
        var path = candidates.FirstOrDefault(File.Exists);
        if (path is null) return new();

        try
        {
            using var fs = File.OpenRead(path);
            var data = System.Text.Json.JsonSerializer.Deserialize<EquipmentSkinFile>(fs,
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? new EquipmentSkinFile();

            var bySlug = new Dictionary<string, EquipmentSkinEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in data.items)
            {
                if (string.IsNullOrWhiteSpace(item.prefab_name) ||
                    string.IsNullOrWhiteSpace(item.modification_guid))
                    continue;

                bySlug[EquipmentSkinSlug(item.prefab_name, item.modification_guid)] = item;
            }
            return bySlug;
        }
        catch
        {
            return new();
        }
    }

    public static string EquipmentSkinSlug(string prefabName, string modificationGuid)
    {
        prefabName = (prefabName ?? string.Empty).Trim();
        modificationGuid = (modificationGuid ?? string.Empty).Trim();
        return $"{EquipmentSkinPrefix}{prefabName}:{modificationGuid}";
    }

    public static bool TryGetEquipmentPayload(
        string? slug,
        out string prefabName,
        out string modificationGuid,
        out EquipmentSkinEntry? entry)
    {
        prefabName = string.Empty;
        modificationGuid = string.Empty;
        entry = null;
        if (string.IsNullOrWhiteSpace(slug)) return false;

        if (_equipmentSkinCatalog.Value.TryGetValue(slug, out entry))
        {
            prefabName = entry.prefab_name;
            modificationGuid = entry.modification_guid;
            return true;
        }

        if (!slug.StartsWith(EquipmentSkinPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var payload = slug[EquipmentSkinPrefix.Length..];
        var split = payload.IndexOf(':');
        if (split <= 0 || split >= payload.Length - 1) return false;
        prefabName = payload[..split];
        modificationGuid = payload[(split + 1)..];
        return !string.IsNullOrWhiteSpace(prefabName)
            && !string.IsNullOrWhiteSpace(modificationGuid);
    }

    public static bool TryGetEquipmentPayload(
        string? slug,
        out string prefabName,
        out string modificationGuid) =>
        TryGetEquipmentPayload(slug, out prefabName, out modificationGuid, out _);

    private async Task SeedEquipmentSkinsAsync(HashSet<string> existingSlugs)
    {
        var catalog = _equipmentSkinCatalog.Value;
        if (catalog.Count == 0) return;

        var added = false;
        foreach (var (slug, entry) in catalog)
        {
            if (existingSlugs.Contains(slug)) continue;
            db.StoreItems.Add(new StoreItemEntity
            {
                Slug = slug,
                DisplayName = entry.display_name,
                Category = "weapon",
                Price = StoreItemPrice,
                CurrencyType = 2,
                Storefront = "main",
                IsActive = true,
            });
            existingSlugs.Add(slug);
            added = true;
        }

        if (added) await db.SaveChangesAsync();
    }

    // ── Color variants ──────────────────────────────────────────────
    // Source: data/color_variants.json — generated from a static walk
    // of the 2020 game's outfits_assets_*.bundle files (Python script
    // at tools/build-color-variants.py). Each entry maps a swatch
    // (with item GUID + mask GUID) to a color name. We seed one
    // StoreItem per (item, swatch) with slug
    //   wardrobe-colored-{itemGuid}-{colorLower}
    // so TryGetAvatarItemPayload can recover the desc on demand.
    //
    // The pure wardrobe-{itemGuid} slugs (no color) keep working for
    // items without color variants, and for legacy single-color SKUs
    // — those still emit "<itemGuid>,,," and the watch picks a default.
    public const string WardrobeColoredPrefix = "wardrobe-colored-";

    public sealed class ColorVariantEntry
    {
        public string swatch_name { get; set; } = string.Empty;
        public string swatch_guid { get; set; } = string.Empty;
        public string color { get; set; } = string.Empty;
        public string item_name { get; set; } = string.Empty;
        public string item_guid { get; set; } = string.Empty;
        public int? item_outfit_type { get; set; }
        public string mask_guid { get; set; } = string.Empty;
        // 2023 colored-variant identity + equip string. A variant is
        // identified by its COMBINATION guid (not the swatch — one swatch
        // material is shared across many colorways), and the client equips
        // the descriptor VERBATIM as an opaque combinationLookup key. See
        // color_variants.json (schema v2, dumped from allPossibleCombinations).
        public string combination_id { get; set; } = string.Empty;
        public string descriptor { get; set; } = string.Empty;
    }
    private sealed class ColorVariantFile
    {
        public List<ColorVariantEntry> matches { get; set; } = new();
    }

    private static readonly Lazy<Dictionary<string, ColorVariantEntry>> _variantCatalog =
        new(LoadColorVariantCatalog);

    private static Dictionary<string, ColorVariantEntry> LoadColorVariantCatalog()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "data", "color_variants.json"),
            Path.Combine(AppContext.BaseDirectory, "Data", "color_variants.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "data", "color_variants.json"),
        };
        var path = candidates.FirstOrDefault(File.Exists);
        if (path is null) return new();
        try
        {
            using var fs = File.OpenRead(path);
            var data = System.Text.Json.JsonSerializer.Deserialize<ColorVariantFile>(fs,
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? new ColorVariantFile();
            var byKey = new Dictionary<string, ColorVariantEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in data.matches)
            {
                // A variant is valid if it has an item + a descriptor (the
                // verbatim equip string). swatch_guid is now informational
                // only — it is NOT the identity (shared across colorways).
                if (string.IsNullOrEmpty(m.item_guid) || string.IsNullOrEmpty(m.descriptor)) continue;
                var key = $"{WardrobeColoredPrefix}{m.item_guid}-{m.color}".ToLowerInvariant();
                byKey[key] = m;
            }
            return byKey;
        }
        catch { return new(); }
    }

    public static IReadOnlyDictionary<string, ColorVariantEntry> ColorVariantCatalog => _variantCatalog.Value;

    /// <summary>Item GUIDs that have at least one color-variant SKU. The
    /// generic <c>wardrobe-{guid}</c> tile is suppressed for these
    /// because the colored tiles render the correct swatch; the bare
    /// tile would emit <c>{guid},,,</c> and fall back to the default
    /// swatch (often a placeholder colour the player didn't pick).
    /// </summary>
    private static readonly Lazy<HashSet<string>> _itemsWithColorVariants =
        new(() => new HashSet<string>(
            _variantCatalog.Value.Values.Select(e => e.item_guid),
            StringComparer.OrdinalIgnoreCase));

    private async Task SeedColorVariantsAsync(HashSet<string> existingSlugs)
    {
        var catalog = _variantCatalog.Value;
        if (catalog.Count == 0) return;

        var added = false;
        foreach (var (slug, entry) in catalog)
        {
            if (existingSlugs.Contains(slug) || IsFree(slug)) continue;

            db.StoreItems.Add(new StoreItemEntity
            {
                Slug = slug,
                DisplayName = AssetName(slug),
                Category = ColorVariantCategory(entry.item_outfit_type),
                Price = StoreItemPrice,
                CurrencyType = 2,
                ImageName = string.Empty,
                Storefront = "main",
                IsActive = true,
                IsLimitedTime = false,
            });
            existingSlugs.Add(slug);
            added = true;
        }
        if (added) await db.SaveChangesAsync();
    }

    /// <summary>Map outfit_type (per <c>avatar_item_lookup.json</c>) to the
    /// store Category column. Outfit types: 0=Hat, 2=Hair, 10=Eye,
    /// 20=Beard, 100=Neck, 101=Torso, 200=Wrist (others fall through).</summary>
    private static string ColorVariantCategory(int? outfitType) => outfitType switch
    {
        0 => "head",
        2 => "hair",
        10 or 20 => "head",
        100 or 101 => "torso",
        200 => "accessory",
        _ => "accessory",
    };

    /// <summary>
    /// Seed the storefront from
    /// <see cref="DorkNet.Server.Controllers.API.Avatar.V4.AvatarItemsController.Catalog"/>
    /// — every AvatarItem GUID in the watch's bundled
    /// <c>AvatarItemWardrobeRuntimeConfig.avatarItemDataLookup</c>
    /// becomes one tile. Slug format <c>wardrobe-{avatarItemGuid}</c>
    /// so the watch's `PurchasableGiftDrop` flow can extract the GUID
    /// from the slug at <see cref="BuildPurchasableGiftDrop"/> time
    /// and put it in <c>AvatarItemDesc</c> for the watch to render
    /// the 3D preview prefab in the tile.
    ///
    /// The previous implementation pulled from
    /// <c>data/wardrobe_items.json</c> (Swatch/Mask MonoBehaviour
    /// GUIDs extracted from <c>outfits_assets_*.bundle</c>). Those
    /// were ASSET GUIDs, not AvatarItem GUIDs, so the watch couldn't
    /// resolve them in <c>avatarItemPrefabLookup</c> → tiles came
    /// out blank. The new source uses the same dump
    /// <c>AvatarItemsController</c> validates against, so every
    /// store tile is guaranteed to render.
    /// </summary>
    private async Task SeedClothingFromGameAsync(HashSet<string> existingSlugs)
    {
        var catalog = DorkNet.Server.Controllers.API.Avatar.V4.AvatarItemsController.Catalog;
        if (catalog.Count == 0) return;

        var added = false;
        foreach (var (guid, dto) in catalog)
        {
            // The UGC templates are the base of custom clothing, not shop
            // items (the real store never listed them), and nobody has to
            // buy what every player has from the start.
            if (dto.IsBaseAvatarItem || AvatarItemsController.IsDefaultUnlocked(guid)) continue;
            var slug = $"wardrobe-{guid}";
            if (existingSlugs.Contains(slug)) continue;
            existingSlugs.Add(slug);
            db.StoreItems.Add(new StoreItemEntity
            {
                Slug         = slug,
                DisplayName  = string.IsNullOrEmpty(dto.FriendlyName) ? guid : dto.FriendlyName,
                // Category just routes the tile to a tab in the Shop
                // UI; we map AvatarItemsController.Slot codes to
                // human-readable category labels.
                Category     = CategoryFromFriendlyName(dto.FriendlyName),
                Price        = StoreItemPrice,
                CurrencyType = 2,
                ImageName    = string.Empty,
                Storefront   = "main",
                IsActive     = true,
                IsLimitedTime = false,
            });
            added = true;
        }
        if (added) await db.SaveChangesAsync();
    }

    private static int SumCharCodes(string s)
    {
        int sum = 0;
        for (int i = 0; i < s.Length; i++) sum = unchecked(sum * 31 + s[i]);
        return sum;
    }

    private static string CategoryFromFriendlyName(string name)
    {
        // Names from the bundled AvatarItemData arrive as e.g. "Hat
        // Wizard", "Hair AngledBob", "Beard Close", "Eye 2020Glasses",
        // "Belt PaintballBelt" — the FIRST word is the slot label.
        // Map to the same bucket strings the previous catch-all used
        // so any UI code still grouping by category keeps working.
        var space = name.IndexOf(' ');
        var head = (space < 0 ? name : name[..space]).ToLowerInvariant();
        return head switch
        {
            "hat" or "helmet" or "cap" or "crown" or "beanie" or "mask" => "head",
            "hair" => "hair",
            "eye" or "glass" or "glasses" or "goggle" or "goggles" => "face",
            "mouth" or "beard" or "stache" or "moustache" or "mustache"
                or "copstache" or "seventiesstache" => "face",
            "shirt" or "jacket" or "hoodie" or "jumpsuit" or "tshirt" or "blouse"
                or "dress" or "vest" or "torso" or "babydolldress" => "torso",
            "pant" or "short" or "skirt" or "trouser" => "legs",
            "shoe" or "boot" or "sock" or "sneaker" => "feet",
            "neck" or "tie" or "bowtie" or "businesstie" or "cowboyscarf"
                or "archerquiver" or "quiver" => "neck",
            "belt" => "belt",
            "wrist" or "glove" or "watch" or "partyband" => "wrist",
            _ => "accessory",
        };
    }

    public async Task<List<StoreItemEntity>> GetActiveByStorefrontAsync(string storefront) =>
        await db.StoreItems
            .Where(i => i.IsActive && i.Storefront == storefront &&
                (i.AvailableUntil == null || i.AvailableUntil > DateTime.UtcNow))
            .OrderBy(i => i.Category).ThenBy(i => i.Price)
            .ToListAsync();

    public async Task<List<StoreItemEntity>> GetRoomStorefrontItemsAsync(int storefrontType)
    {
        var key = StorefrontKeyForType(storefrontType);
        var keys = new[] { key, RroStorefrontKey, AllStorefrontKey };
        var rows = await db.StoreItems
            .Where(i => i.IsActive && keys.Contains(i.Storefront) &&
                (i.AvailableUntil == null || i.AvailableUntil > DateTime.UtcNow))
            .OrderBy(i => i.Storefront == key ? 0 :
                i.Storefront == RroStorefrontKey ? 1 : 2)
            .ThenBy(i => i.Category)
            .ThenBy(i => i.Price)
            .ToListAsync();

        if (rows.Any(IsRenderableGiftDrop) ||
            !config.GetValue("Store:FallbackEmptyRoomStorefrontsToWatch", true))
        {
            return rows;
        }

        return await GetRenderableGiftDropItemsAsync();
    }

    public async Task<List<StoreItemEntity>> GetAllActiveAsync() =>
        await db.StoreItems
            .Where(i => i.IsActive &&
                (i.AvailableUntil == null || i.AvailableUntil > DateTime.UtcNow))
            .OrderBy(i => i.Storefront).ThenBy(i => i.Category).ThenBy(i => i.Price)
            .ToListAsync();

    public async Task<List<StoreItemEntity>> GetRenderableGiftDropItemsAsync()
    {
        // The March 2020 client imports Watch storefront gift drops into
        // RRUI.Cache.AvatarItemCache and binds them through
        // DynamicAvatarItemImposter. Only publish slots that the decompiled
        // watch/store filters handle; unsupported OutfitTypes can enter the
        // avatar cache and crash during tile preview binding.
        if (!EnableWatchGiftDrops) return new List<StoreItemEntity>();

        var rows = await db.StoreItems
            .Where(i => i.IsActive &&
                (i.AvailableUntil == null || i.AvailableUntil > DateTime.UtcNow))
            .OrderBy(i => i.Category).ThenBy(i => i.DisplayName)
            .ToListAsync();

        var filtered = rows
            .Where(IsRenderableGiftDrop)
            .ToList();

        var max = MaxWatchGiftDrops;
        return max > 0 ? filtered.Take(max).ToList() : filtered;
    }

    public Task<StoreItemEntity?> GetBySlugAsync(string slug) =>
        db.StoreItems.FirstOrDefaultAsync(i => i.Slug == slug);

    public Task<StoreItemEntity?> GetByIdAsync(long id) =>
        db.StoreItems.FirstOrDefaultAsync(i => i.Id == id);

    public sealed record PurchaseResult(bool Success, string? Error, long? Balance, string? Slug);

    /// <summary>Atomic purchase: re-checks balance, deducts currency,
    /// appends the item to the player's inventory. Idempotent on
    /// already-owned items (returns Success=true without re-charging).
    /// Returns the resulting balance and the slug granted.</summary>
    public async Task<PurchaseResult> PurchaseAsync(long playerId, long itemId)
    {
        var item = await GetByIdAsync(itemId);
        if (item is null || !item.IsActive)
            return new(false, "item_not_available", null, null);
        if (item.AvailableUntil is { } until && until <= DateTime.UtcNow)
            return new(false, "item_expired", null, null);

        var price = RecRoomPlus.PriceFor(item.Price, item.CurrencyType);
        await using var tx = await db.BeginForPlayerAsync(playerId);
        var balance = await level.GetBalanceAsync(playerId, item.CurrencyType);
        if (balance < price)
            return new(false, "insufficient_funds", balance, null);

        // A stackable item can be bought again; anything else only once.
        if (!IsStackable(item) && await OwnsAsync(playerId, item.Slug))
            return new(true, "already_owned", balance, item.Slug);

        var newBalance = await level.GrantCurrencyAsync(
            playerId, item.CurrencyType, -price, $"purchase:{item.Slug}");
        await GiveAsync(playerId, item.Slug);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return new(true, null, newBalance, item.Slug);
    }

    /// <summary>Grant a store item to a player WITHOUT charging currency —
    /// what is in a gift box or a game reward. Skips the balance check and the
    /// debit, and also gives what has left the store since: it was paid for or
    /// won before. Unique items are given once; consumables stack.</summary>
    public async Task<PurchaseResult> GrantItemAsync(long playerId, long itemId)
    {
        var item = await GetByIdAsync(itemId);
        if (item is null)
            return new(false, "item_not_available", null, null);

        if (!IsStackable(item) && await OwnsAsync(playerId, item.Slug))
            return new(true, "already_owned", null, item.Slug);
        await GiveAsync(playerId, item.Slug);
        return new(true, null, null, item.Slug);
    }

    /// <summary>Whether the player can't get this item (again) now: it waits in
    /// a gift box they haven't opened, or they own it. Food and potions stack,
    /// so only an unopened box stands in the way of buying more; somebody else
    /// can still give them one.</summary>
    public async Task<bool> HasOrAwaitsAsync(long playerId, StoreItemEntity item, bool asGift = false)
    {
        var stacks = IsStackable(item);
        if (stacks && asGift) return false;
        return await db.GiftPackages.AnyAsync(g => g.RecipientPlayerId == playerId && !g.Consumed && g.SourceStoreItemId == item.Id)
            || (!stacks && await OwnsAsync(playerId, item.Slug));
    }

    /// <summary>An unsaved gift box with a store item in it. The player gets the
    /// item when they open the box (<c>gifts/consume</c>), not before; until
    /// then the box is in their gift list, also after a restart.</summary>
    public static GiftPackageEntity BoxWith(StoreItemEntity item, long recipientId)
    {
        var box = new GiftPackageEntity
        {
            RecipientPlayerId = recipientId,
            SourceStoreItemId = item.Id,
            Platform = -1,
            PackageVariant = "Standard",
        };
        // The game matches clothes against api/avatar/v4/items by the EXACT
        // text after opening, so this is the 4-part "{guid},,," and never the
        // bare guid; a hair dye is matched by its colour.
        if (TryGetAvatarItemPayload(item.Slug, out var avatarItemType, out var avatarItemDesc))
            (box.AvatarItemType, box.AvatarItemDescOrHairDyeDesc) = (avatarItemType, avatarItemDesc);
        else if (TryGetHairDyePayload(item.Slug, out var hairColor))
            (box.AvatarItemType, box.AvatarItemDescOrHairDyeDesc) = (1, hairColor);
        else if (TryGetEquipmentPayload(item.Slug, out var prefab, out var modification))
            (box.EquipmentPrefabName, box.EquipmentModificationGuid) = (prefab, modification);
        else if (TryGetConsumableItemDesc(item.Slug, out var consumable))
            box.ConsumableItemDesc = consumable;
        return box;
    }

    /// <summary>Gives what a box says is in it, for one that doesn't name a
    /// store item or whose store item is gone.</summary>
    public async Task GiveContentsAsync(GiftPackageEntity box)
    {
        var playerId = box.RecipientPlayerId;
        if (box.AvatarItemDescOrHairDyeDesc is { Length: > 0 } worn)
        {
            if (PermanentHairDyes.FirstOrDefault(d => d.HairColorGuid == worn).Slug is { } dye) await GiveOnceAsync(dye);
            else await AddToWardrobeAsync(playerId, InventoryAvatarItemDesc(BoxedAvatarItemDesc(worn)));
        }
        if (!string.IsNullOrWhiteSpace(box.EquipmentModificationGuid))
            await GiveOnceAsync(EquipmentSkinSlug(box.EquipmentPrefabName, box.EquipmentModificationGuid));
        else if (!string.IsNullOrWhiteSpace(box.EquipmentPrefabName))
            await GiveOnceAsync(box.EquipmentPrefabName);
        if (box.ConsumableItemDesc is { Length: > 0 } food
            && ConsumableCatalog.FirstOrDefault(c => c.Value.guid == food).Key is { } slug)
            await AddToInventoryAsync(playerId, slug);

        async Task GiveOnceAsync(string slug)
        {
            if (!await OwnsAsync(playerId, slug)) await AddToInventoryAsync(playerId, slug);
        }
    }

    /// <summary>Hair dyes are in the consumables category too, but one is
    /// enough: it stays in the wardrobe.</summary>
    private static bool IsStackable(StoreItemEntity item) =>
        string.Equals(item.Category, "consumable", StringComparison.OrdinalIgnoreCase)
        && !TryGetHairDyePayload(item.Slug, out _);

    private async Task<bool> OwnsAsync(long playerId, string slug)
    {
        if (!TryGetAvatarItemPayload(slug, out _, out var avatarItemDesc))
            return await db.PlayerInventory.AnyAsync(p => p.PlayerId == playerId && p.ItemSlug == slug && p.Quantity > 0);
        var worn = InventoryAvatarItemDesc(avatarItemDesc);
        if (AvatarItemsController.IsDefaultUnlocked(worn)) return true;
        var json = await db.Avatars.Where(a => a.PlayerId == playerId).Select(a => a.InventoryJson).FirstOrDefaultAsync();
        return ParseWardrobeInventory(json).Contains(worn, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Puts a store item where the game looks for it: clothes in the
    /// wardrobe list, everything else (skins, food, potions, hair dyes) in
    /// <see cref="PlayerInventoryEntity"/>. The one way to hand out an item;
    /// writing a skin or food into the wardrobe list loses the clothes in
    /// it.</summary>
    public async Task GiveAsync(long playerId, string slug, int count = 1)
    {
        if (TryGetAvatarItemPayload(slug, out _, out var avatarItemDesc))
            await AddToWardrobeAsync(playerId, InventoryAvatarItemDesc(avatarItemDesc));
        else
            await AddToInventoryAsync(playerId, slug, count);
    }

    /// <summary>The clothes or the hair dye in a gift box.</summary>
    public async Task GiveClothesOrDyeAsync(long playerId, string desc)
    {
        if (HairDyeSlug(desc) is not { } dye)
            await AddToWardrobeAsync(playerId, InventoryAvatarItemDesc(desc));
        else if (!await OwnsAsync(playerId, dye))
            await AddToInventoryAsync(playerId, dye, 1);
    }

    private static string? HairDyeSlug(string desc) =>
        PermanentHairDyes.FirstOrDefault(d => d.HairColorGuid == desc).Slug;

    public async Task AddToWardrobeAsync(long playerId, string avatarItemDesc)
    {
        await db.SaveChangesAsync();
        while (true)
        {
            var before = await db.Avatars.Where(a => a.PlayerId == playerId).Select(a => a.InventoryJson).FirstOrDefaultAsync();
            var owned = ParseWardrobeInventory(before);
            if (owned.Contains(avatarItemDesc, StringComparer.OrdinalIgnoreCase)) return;
            owned.Add(avatarItemDesc);
            var after = System.Text.Json.JsonSerializer.Serialize(owned);
            if (before is null)
            {
                db.Avatars.Add(new AvatarEntity { PlayerId = playerId, InventoryJson = after, UpdatedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
                return;
            }
            // The list is one text. Whoever changed it since it was read added
            // something of their own, so read it again instead of losing that.
            if (await db.Avatars.Where(a => a.PlayerId == playerId && a.InventoryJson == before)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.InventoryJson, after).SetProperty(a => a.UpdatedAt, DateTime.UtcNow)) > 0)
                break;
        }
        if (db.Avatars.Local.FirstOrDefault(a => a.PlayerId == playerId) is { } known) await db.Entry(known).ReloadAsync();
    }

    /// <summary>Repairs the wardrobes that rewards, the admin "Give item" and
    /// the old purchase route damaged. They kept a list of store items in
    /// place of the clothes, so the clothes were lost and the skins, food and
    /// dyes in it never showed up in the game. A damaged wardrobe is a list of
    /// { itemId, quantity }, or one without a single starter item, which every
    /// account begins with. It gets back the starter items and the clothes
    /// from the player's opened boxes; what is not clothing moves to
    /// <see cref="PlayerInventoryEntity"/>. Each is saved as a whole, so a
    /// repaired one is left alone at the next start.</summary>
    public async Task<int> RepairWardrobesAsync()
    {
        var starters = ParseWardrobeInventory(PlayerService.StarterInventoryJson);
        var first = starters[0];
        var avatars = await db.Avatars
            .Where(a => a.InventoryJson.Contains("\"itemId\"") || !a.InventoryJson.Contains(first))
            .ToListAsync();
        var repaired = 0;
        foreach (var avatar in avatars)
        {
            var entries = ParseInventory(avatar.InventoryJson);
            var owned = entries.Count > 0 ? [] : ParseWardrobeInventory(avatar.InventoryJson);
            if (entries.Count == 0 && owned.Intersect(starters, StringComparer.OrdinalIgnoreCase).Any()) continue;

            await using var tx = await db.Database.BeginTransactionAsync();
            var slugs = entries.Select(e => e.ItemId).ToList();
            var storeItems = await db.StoreItems.Where(s => slugs.Contains(s.Slug)).ToDictionaryAsync(s => s.Slug);
            foreach (var entry in entries.Where(e => !string.IsNullOrWhiteSpace(e.ItemId)))
            {
                if (TryGetAvatarItemPayload(entry.ItemId, out _, out var desc))
                    owned.Add(InventoryAvatarItemDesc(desc));
                else if (storeItems.TryGetValue(entry.ItemId, out var item) ? IsStackable(item) : entry.ItemId.StartsWith("consumable-"))
                    await AddToInventoryAsync(avatar.PlayerId, entry.ItemId, entry.Quantity);
                else if (item is null && !IsBuiltIn(entry.ItemId) && !entry.ItemId.StartsWith(EquipmentSkinPrefix))
                    owned.Add(InventoryAvatarItemDesc(entry.ItemId));
                else if (!await OwnsAsync(avatar.PlayerId, entry.ItemId))
                    await AddToInventoryAsync(avatar.PlayerId, entry.ItemId, 1);
            }

            var fromBoxes = await db.GiftPackages
                .Where(g => g.RecipientPlayerId == avatar.PlayerId && g.Consumed && g.AvatarItemDescOrHairDyeDesc != "")
                .OrderBy(g => g.Id)
                .Select(g => g.AvatarItemDescOrHairDyeDesc)
                .ToListAsync();
            avatar.InventoryJson = System.Text.Json.JsonSerializer.Serialize(starters
                .Concat(owned)
                .Concat(fromBoxes.Where(d => HairDyeSlug(d) is null).Select(InventoryAvatarItemDesc))
                .Distinct(StringComparer.OrdinalIgnoreCase));
            avatar.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            foreach (var dye in fromBoxes.Where(d => HairDyeSlug(d) is not null))
                await GiveClothesOrDyeAsync(avatar.PlayerId, dye);
            await tx.CommitAsync();
            repaired++;
        }
        return repaired;
    }

    public async Task AddToInventoryAsync(long playerId, string slug, int count = 1)
    {
        count = Math.Max(1, count);
        await db.SaveChangesAsync();
        if (IsBottle(slug, out _))
        {
            var bottles = new List<PlayerInventoryEntity>();
            for (var attempt = 1; bottles.Count == 0; attempt++)
            {
                var last = await db.PlayerInventory.Where(p => p.PlayerId == playerId && p.ItemSlug == slug)
                    .MaxAsync(p => (int?)p.Bottle) ?? 0;
                bottles = Enumerable.Range(last + 1, count).Select(number =>
                {
                    var bottle = FirstOf(playerId, slug);
                    bottle.Bottle = number;
                    return bottle;
                }).ToList();
                db.PlayerInventory.AddRange(bottles);
                try
                {
                    await db.SaveChangesAsync();
                }
                catch (DbUpdateException) when (attempt < 10)
                {
                    // Another box opened at the same moment took the number.
                    foreach (var bottle in bottles) db.Entry(bottle).State = EntityState.Detached;
                    bottles = [];
                }
            }
            foreach (var bottle in bottles) await notifications.ConsumableStackChanged(bottle, isNew: true);
            return;
        }

        var row = await db.PlayerInventory
            .FirstOrDefaultAsync(p => p.PlayerId == playerId && p.ItemSlug == slug);
        var isNew = row is null;
        var more = count * (LimitOf(slug)?.limit_count ?? 1);
        if (row is null)
        {
            row = FirstOf(playerId, slug);
            row.Quantity = more;
            db.PlayerInventory.Add(row);
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // The first two of an item at the same moment: the other one
                // made the row. Without it this was a different error.
                db.Entry(row).State = EntityState.Detached;
                row = await db.PlayerInventory.FirstOrDefaultAsync(p => p.PlayerId == playerId && p.ItemSlug == slug);
                if (row is null) throw;
                // A dye or a skin is owned or not; only food and potions add up.
                if (TryGetHairDyePayload(slug, out _) || slug.StartsWith(EquipmentSkinPrefix)) return;
                isNew = false;
            }
        }
        if (!isNew)
        {
            // Added in the database: another box may be opened at the same time.
            await db.PlayerInventory.Where(p => p.Id == row.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Quantity, p => p.Quantity + more));
            await db.Entry(row).ReloadAsync();
        }

        // Food and potions show up in the backpack right away. A hair dye is
        // in the wardrobe instead.
        if (TryGetConsumableItemDesc(slug, out _) && !TryGetHairDyePayload(slug, out _))
            await notifications.ConsumableStackChanged(row, isNew);
    }

    /// <summary>Picks <paramref name="count"/> different items to offer as a
    /// reward, the same ones for the same seed. With a player, only items they
    /// don't have yet (unless they have them all).</summary>
    public async Task<List<StoreItemEntity>> PickRewardItemsAsync(
        int count, int seed, long? playerId = null, Func<StoreItemEntity, bool>? ofKind = null)
    {
        var items = await RewardItemsAsync();
        if (ofKind is not null) items = items.Where(ofKind).ToList();
        if (playerId is { } id && await WithoutOwnedAsync(id, items) is { Count: > 0 } missing) items = missing;
        var picked = items.ToArray();
        new Random(seed).Shuffle(picked);
        return picked.Take(count).ToList();
    }

    /// <summary>An unsaved gift box with a random item for the end of a game or
    /// from a friend: something to eat when the game asks for that
    /// (<see cref="GivesFood"/>), otherwise clothes the player doesn't have
    /// yet. Whoever has all of them gets food. Null when the shop is
    /// empty.</summary>
    public async Task<GiftPackageEntity?> RandomBoxAsync(long playerId, int giftContext)
    {
        var items = await RewardItemsAsync();
        var clothes = GivesFood(giftContext) ? [] : await WithoutOwnedAsync(playerId,
            items.Where(i => i.Slug.StartsWith(WardrobePrefix, StringComparison.Ordinal)).ToList());
        var pool = clothes.Count > 0 ? clothes : items.Where(IsStackable).ToList();
        if (pool.Count == 0) return null;

        var rarity = RollRarity();
        var ofRarity = pool.Where(i => RarityOf(i.Slug, i.Category) == rarity).ToList();
        if (ofRarity.Count > 0) pool = ofRarity;
        var item = pool[Random.Shared.Next(pool.Count)];
        var box = BoxWith(item, playerId);
        box.GiftContext = giftContext;
        box.GiftRarity = RarityOf(item.Slug, item.Category);
        box.Message = $"Enjoy your new {item.DisplayName}!";
        return box;
    }

    /// <summary>The game's gift contexts that name a consumable: any
    /// (Unassigned_Consumable, Consumable) and the one each quest and Stunt
    /// Runner has (Quest_Goblin_Consumable and so on).</summary>
    private static bool GivesFood(int giftContext) =>
        giftContext is 12 or 110000 or 4004 or 4014 or 4105 or 4205 or 4504 or 11006;

    /// <summary>Common 65, Uncommon 25, Rare 8, Epic 1.8, Legendary 0.2
    /// percent.</summary>
    private static int RollRarity() => Random.Shared.NextDouble() switch
    {
        < 0.65 => 0,
        < 0.90 => 10,
        < 0.98 => 20,
        < 0.998 => 30,
        _ => 50,
    };

    private async Task<List<StoreItemEntity>> RewardItemsAsync() =>
        (await db.StoreItems.AsNoTracking()
            .Where(i => i.IsActive && (i.AvailableUntil == null || i.AvailableUntil > DateTime.UtcNow))
            .OrderBy(i => i.Id)
            .ToListAsync())
        .Where(IsRenderableGiftDrop).ToList();

    /// <summary>The items <see cref="HasOrAwaitsAsync"/> says no to, for many
    /// at once.</summary>
    private async Task<List<StoreItemEntity>> WithoutOwnedAsync(long playerId, List<StoreItemEntity> items)
    {
        var awaited = (await db.GiftPackages.Where(g => g.RecipientPlayerId == playerId && !g.Consumed)
            .Select(g => g.SourceStoreItemId).ToListAsync()).ToHashSet();
        var slugs = (await db.PlayerInventory.Where(p => p.PlayerId == playerId && p.Quantity > 0)
            .Select(p => p.ItemSlug).ToListAsync()).ToHashSet();
        var json = await db.Avatars.Where(a => a.PlayerId == playerId).Select(a => a.InventoryJson).FirstOrDefaultAsync();
        var clothes = ParseWardrobeInventory(json).Concat(AvatarItemsController.DefaultUnlockedGuids)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return items.Where(i => !awaited.Contains(i.Id) && (IsStackable(i)
            || !(TryGetAvatarItemPayload(i.Slug, out _, out var desc)
                ? clothes.Contains(InventoryAvatarItemDesc(desc))
                : slugs.Contains(i.Slug)))).ToList();
    }

    private static List<string> ParseWardrobeInventory(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "[]") return new();
        try
        {
            var strings = System.Text.Json.JsonSerializer.Deserialize<List<string>>(json);
            if (strings is not null) return strings;
        }
        catch { }

        try
        {
            var entries = ParseInventory(json);
            return entries
                .Select(e => e.ItemId.StartsWith("wardrobe-", StringComparison.Ordinal)
                    ? e.ItemId["wardrobe-".Length..]
                    : e.ItemId)
                .Select(InventoryAvatarItemDesc)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch { return new(); }
    }

    public sealed class InventoryEntry
    {
        [System.Text.Json.Serialization.JsonPropertyName("itemId")]
        public string ItemId { get; set; } = string.Empty;
        [System.Text.Json.Serialization.JsonPropertyName("quantity")]
        public int Quantity { get; set; }
    }

    public static List<InventoryEntry> ParseInventory(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "[]") return new();
        try
        {
            return System.Text.Json.JsonSerializer
                .Deserialize<List<InventoryEntry>>(json) ?? new();
        }
        catch { return new(); }
    }

    /// <summary>
    /// GiftDropStorefront wire shape, verified against ISIL:
    ///   GiftDropStorefront.Deserialize    → reads "StoreItems"
    ///     (Cpp2IL_ISIL/.../GiftDropStorefront.txt:98)
    ///   StoreItems is List&lt;PurchasableGiftDrop&gt;
    ///   PurchasableGiftDrop.Deserialize   → calls PurchasableItem.Deserialize
    ///     then reads "GiftDrops" as List&lt;StorefrontGiftDrop&gt;
    ///     (PurchasableGiftDrop.txt:118)
    ///   PurchasableItem.Deserialize       → REQUIRED keys
    ///     PurchasableItemId / Type / IsFeatured / Prices / SubscriberPrices
    ///     (PurchasableItem.txt:592-654)
    ///   PurchasablePrice.Deserialize      → CurrencyType / Price
    ///     (PurchasablePrice.txt:87-94)
    ///   StorefrontGiftDrop.Deserialize    → REQUIRED GiftDropId / Rarity
    ///     plus optional FriendlyName / Tooltip / AvatarItemDesc /
    ///     AvatarItemType / ConsumableItemDesc / EquipmentPrefabName /
    ///     EquipmentModificationGuid / IsQuery / Unique / SubscribersOnly /
    ///     Level / Context (StorefrontGiftDrop.txt:829-924).
    ///
    /// Each StoreItemEntity becomes one PurchasableGiftDrop holding a
    /// single StorefrontGiftDrop pointing at the associated wardrobe
    /// AvatarItem GUID. Only <c>wardrobe-{guid}</c>-prefixed slugs are
    /// emitted because the 2020 watch storefront binds every gift-drop
    /// tile through <c>BrowsableAvatarItem</c>. Sending a gift drop with
    /// AvatarItemType=Outfit and an empty AvatarItemDesc leaves that
    /// binding half-populated and can crash the client while rendering
    /// the shop grid.
    /// </summary>
    public static object ToStorefrontDto(string name, IEnumerable<StoreItemEntity> items, string apex = "rec.net", int storefrontType = 3)
    {
        var storeItems = items
            .Where(IsRenderableGiftDrop)
            .Select((i, idx) => BuildPurchasableGiftDrop(i, idx))
            .ToArray();
        return new
        {
            StorefrontType = storefrontType,
            StorefrontName = name,
            SubscriberDiscountPercent = RecRoomPlus.DiscountPercent,
            // NOT year 9999: that overflows the watch's local-timezone date
            // parse in some DST timezones → "malformed RecNet response" and a
            // broken store for that player only. See WireDates.
            NextUpdate = WireDates.FarFutureIso,
            NewUntil = WireDates.FarFutureIso,
            StoreItems = storeItems,
        };
    }

    /// <summary>Whether the seed puts this row back when it is missing, so an
    /// admin can hide it but not delete it for good.</summary>
    public static bool IsBuiltIn(string slug) =>
        StarterItems.Any(i => string.Equals(i.Slug, slug, StringComparison.OrdinalIgnoreCase))
        || TryGetConsumableItemDesc(slug, out _)
        || TryGetHairDyePayload(slug, out _)
        || TryGetEquipmentPayload(slug, out _, out _)
        || TryGetAvatarItemPayload(slug, out _, out _);

    /// <summary>What the colours of one item share, and this row's colour
    /// (null for an item without colours).</summary>
    public static (string Group, string? Color) VariantOf(string slug)
    {
        if (_variantCatalog.Value.TryGetValue(slug, out var variant))
            return (WardrobePrefix + variant.item_guid.ToLowerInvariant(), variant.color);
        return (slug.ToLowerInvariant(), null);
    }

    /// <summary>Whether the game can show this row: it draws shop tiles from
    /// its own items, so a row it has no item for never appears.</summary>
    public static bool IsRenderableGiftDrop(StoreItemEntity item)
    {
        if (TryGetHairDyePayload(item.Slug, out _)) return true;
        if (TryGetConsumableItemDesc(item.Slug, out _)) return true;
        if (TryGetEquipmentPayload(item.Slug, out _, out _)) return true;

        if (!TryGetAvatarItemPayload(item.Slug, out var avatarItemType, out var avatarItemDesc))
            return false;
        if (avatarItemType != StoreAvatarItemTypeOutfit) return false;

        var guid = avatarItemDesc.Split(',', 2)[0];
        return AvatarItemsController.TryGetOutfitType(guid, out var outfitType)
            && IsWatchStorefrontOutfitType(outfitType);
    }

    private static bool IsWatchStorefrontOutfitType(int outfitType) => outfitType is
        AvatarItemsController.Slot.Hat or
        AvatarItemsController.Slot.BackHead or
        AvatarItemsController.Slot.Hair or
        AvatarItemsController.Slot.Eye or
        AvatarItemsController.Slot.Mouth or
        AvatarItemsController.Slot.Neck or
        AvatarItemsController.Slot.Shirt or
        AvatarItemsController.Slot.Belt or
        AvatarItemsController.Slot.Pocket or
        AvatarItemsController.Slot.Wrist or
        AvatarItemsController.Slot.Glove or
        AvatarItemsController.Slot.Watch or
        AvatarItemsController.Slot.TeamShirt or
        AvatarItemsController.Slot.TeamWrist;

    /// <summary>One PurchasableGiftDrop carrying one StorefrontGiftDrop.
    /// PurchasableGiftDrop inherits PurchasableItem so we ship the
    /// PurchasableItem keys plus the GiftDrops list in the same
    /// object.</summary>
    private static object BuildPurchasableGiftDrop(StoreItemEntity i, int positionalIndex)
    {
        // PurchasableItemId is an int and must be unique within the
        // storefront — we use the StoreItem row id, capped to int range.
        var itemId = PurchasableItemIdFor(i);
        var giftDrop = BuildGiftDrop(i, itemId);

        var price = new
        {
            CurrencyType = i.CurrencyType,
            Price        = (int)i.Price,
        };

        return new
        {
            // Base PurchasableItem keys.
            PurchasableItemId = itemId,
            Type              = 0,                       // PurchasableItemType.GiftDrop
            IsFeatured        = positionalIndex < 12,    // first dozen show in Featured tab
            Prices            = new[] { price },
            SubscriberPrices  = Array.Empty<object>(),
            // 2020 PurchasableGiftDrop carries a GiftDrops LIST; the 2023
            // row (POGBAGAHGIA formatter) reads a single "GiftDrop" object
            // instead. Ship both: whichever formatter parses the row skips
            // the key it doesn't know.
            GiftDrop          = giftDrop,
            GiftDrops         = new[] { giftDrop },
        };
    }

    /// <summary>Build one StorefrontGiftDrop (EFFIEFEFHHB) object for a
    /// store row. Shared by the storefront rows and the game-reward
    /// selection so both go through the same, wire-verified 2023 shape —
    /// notably <c>AvatarItemId</c> is an <b>Int32</b> (the descriptor
    /// string lives in <c>AvatarItemDesc</c>); a string there makes the
    /// strict reader throw "Malformed Response" for the whole
    /// payload.</summary>
    public static object BuildGiftDrop(StoreItemEntity i, int giftDropId)
    {
        // Pull the AvatarItem GUID out of the slug for wardrobe-imported
        // entries. Hand-curated <c>dorknet-*</c> SKUs leave AvatarItemDesc
        // empty — they're cosmetic store tiles only.
        //
        // CRITICAL: the watch's AvatarItem.FromRecNetString does
        // String.Split(',') and indexes customization[0..2] via
        // ArraySegmentEnumerator.get_Current — anything shorter than
        // four comma-separated parts throws ArgumentException ("Offset
        // and length were out of bounds…") AND, because that exception
        // bubbles up through OutfitManager.IsAvatarItemAlreadyPurchased
        // → WatchStoreItemButton.UpdateButtonInteractability → the
        // store's UI grid render path, the watch crashes mid-tile. Bare
        // <c>{guid}</c> = 1 part → instant crash on first store-tile
        // hover; <c>{guid},,,</c> = 4 parts (guid + 3 empty
        // customizations) → safe. AvatarItemsController.Get() applies
        // the same suffix to /api/avatar/v4/items entries; we apply it
        // here too.
        TryGetAvatarItemPayload(i.Slug, out var avatarItemType, out var avatarItemDesc);
        TryGetConsumableItemDesc(i.Slug, out var consumableItemDesc);
        TryGetEquipmentPayload(i.Slug, out var equipmentPrefabName, out var equipmentModificationGuid);
        var isHairDye = TryGetHairDyePayload(i.Slug, out var hairDyeColorGuid);
        var rarity = RarityOf(i.Slug, i.Category);
        if (isHairDye)
        {
            avatarItemType = StoreAvatarItemTypeHairDye;
            avatarItemDesc = hairDyeColorGuid;
        }

        return new
        {
            // REQUIRED.
            GiftDropId   = giftDropId,
            Rarity       = rarity,
            // 2023 additions (EMBCEDNHFLB formatter): TagList is a CSV
            // string, Currency is the CurrencyType enum repeated, ItemSet*
            // group multi-part outfits (we don't sell sets).
            TagList      = "",
            Currency     = i.CurrencyType,
            ItemSetId    = (int?)null,
            ItemSetFriendlyName = "",
            // Optional / nullable string fields the watch reads.
            FriendlyName              = i.DisplayName,
            Tooltip                   = i.Description,
            AvatarItemDesc            = avatarItemDesc,
            AvatarItemDescOrHairDyeDesc = avatarItemDesc,
            // AvatarItemId is an Int32 on the 2023 wire (EMBCEDNHFLB
            // serialiser writes field +0x60 with the same int writer as
            // GiftDropId; the descriptor string lives in AvatarItemDesc
            // +0x38). Shipping the {guid},,, descriptor here made the
            // strict Utf8Json reader throw "Malformed Response" on the
            // whole giftdropstore payload, so the Shop tab loaded nothing.
            AvatarItemId              = giftDropId,
            AvatarItemType            = string.IsNullOrEmpty(avatarItemDesc) ? (int?)null : avatarItemType,
            ConsumableItemDesc        = consumableItemDesc,
            EquipmentPrefabName       = equipmentPrefabName,
            EquipmentModificationGuid = equipmentModificationGuid,
            IsQuery                   = false,
            Unique                    = true,
            SubscribersOnly           = false,
            Level                     = 1,
            Context                   = 0,
            Content                   = isHairDye ? GiftBoxContentHairDye : 0,
            EquipmentRarity           = string.IsNullOrEmpty(equipmentPrefabName) ? 0 : rarity,
        };
    }

    /// <summary>The wire PurchasableItemId for a store row — must match
    /// what <see cref="BuildPurchasableGiftDrop"/> puts on the row so
    /// id-lists (toptoday) resolve against the gift-drop cache.</summary>
    public static int PurchasableItemIdFor(StoreItemEntity i) => (int)(i.Id & 0x7fffffff);

    /// <summary>Shop metadata for an avatar item, keyed by the exact
    /// AvatarItemDesc a shop tile carries.</summary>
    public sealed record AvatarItemStoreInfo(string FriendlyName, string Tooltip, int Rarity);

    /// <summary>FriendlyName / Tooltip / Rarity of every avatar-item and
    /// hair-dye shop tile, keyed by the same AvatarItemDesc
    /// <see cref="BuildGiftDrop"/> sends (ordinal: colour-variant
    /// combination ids are case-sensitive). The owned-items list uses it so
    /// an item reads the same in the wardrobe as in the shop.</summary>
    public static async Task<Dictionary<string, AvatarItemStoreInfo>> LoadAvatarItemStoreInfoAsync(DorkNetDbContext db)
    {
        var rows = await db.StoreItems.AsNoTracking()
            .Select(i => new { i.Slug, i.DisplayName, i.Description, i.Category })
            .ToListAsync();
        var info = new Dictionary<string, AvatarItemStoreInfo>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            string desc;
            if (TryGetHairDyePayload(row.Slug, out var hairColorGuid)) desc = hairColorGuid;
            else if (!TryGetAvatarItemPayload(row.Slug, out _, out desc)) continue;
            if (string.IsNullOrEmpty(desc)) continue;
            info.TryAdd(desc, new AvatarItemStoreInfo(row.DisplayName ?? string.Empty, row.Description ?? string.Empty, RarityOf(row.Slug, row.Category)));
        }
        // What isn't for sale, such as the clothes everybody starts with, has
        // a name too.
        foreach (var (desc, named) in _namedClothes.Value) info.TryAdd(desc, named);
        return info;
    }

    private static readonly Lazy<Dictionary<string, AvatarItemStoreInfo>> _namedClothes = new(() =>
    {
        var named = new Dictionary<string, AvatarItemStoreInfo>(StringComparer.Ordinal);
        foreach (var (slug, item) in _catalogInfo.Value)
            if (TryGetAvatarItemPayload(slug, out _, out var desc) && desc.Length > 0)
                named.TryAdd(desc, new AvatarItemStoreInfo(item.Name, string.Empty, item.Rarity));
        return named;
    });

    public static int RarityOf(string slug, string? category) =>
        TryGetCatalogInfo(slug, out var info) ? info.Rarity : MapRarity(category);

    /// <summary>GiftManager.GiftRarity wire values:
    /// None=-1, Common=0, Uncommon=10, Rare=20, Epic=30, Legendary=50.</summary>
    private static int MapRarity(string? category) => category?.ToLowerInvariant() switch
    {
        "consumable" => 0,
        "head" or "hair" or "face" => 10,
        "torso" or "neck" or "belt" or "wrist" => 20,
        "accessory" => 30,
        "roomtemplate" => 50,
        _ => 0,
    };

    public static bool TryGetAvatarItemPayload(string? slug, out int avatarItemType, out string avatarItemDesc)
    {
        avatarItemType = StoreAvatarItemTypeOutfit;
        avatarItemDesc = string.Empty;
        if (string.IsNullOrWhiteSpace(slug)) return false;

        // Colored variant slug (wardrobe-colored-<itemGuid>-<color>) —
        // resolve via the static catalog and return its descriptor
        // VERBATIM. The 2023 client identifies a colorway by its COMBINATION
        // guid, not the swatch: one swatch material is shared across many
        // colorways (e.g. Angler hat's swatch renders Blue/Gray/Tan), so a
        // {item},{swatch},{mask} string collapses distinct colors and renders
        // the wrong one. The descriptor ({item},{combinationGuid…}, byte-for-
        // byte from the dumped allPossibleCombinations) is fed straight into
        // the client's combinationLookup.TryGetValue as an opaque key.
        if (slug.StartsWith(WardrobeColoredPrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (_variantCatalog.Value.TryGetValue(slug.ToLowerInvariant(), out var entry)
                && !string.IsNullOrEmpty(entry.descriptor))
            {
                avatarItemDesc = entry.descriptor;
                return true;
            }
            // Fall through to wardrobe- handling if not in catalog.
        }

        if (slug.StartsWith(WardrobePrefix, StringComparison.Ordinal))
        {
            avatarItemDesc = slug[WardrobePrefix.Length..] + ",,,";
            return true;
        }

        return false;
    }

    /// <summary>The full id of the clothes in a saved box. Boxes from the end
    /// of a game used to name a colour by its shop slug
    /// ("colored-{guid}-blue,,,").</summary>
    public static string BoxedAvatarItemDesc(string? saved)
    {
        if (string.IsNullOrWhiteSpace(saved)) return string.Empty;
        if (saved.StartsWith("colored-", StringComparison.OrdinalIgnoreCase)
            && TryGetAvatarItemPayload(WardrobePrefix + saved.TrimEnd(','), out _, out var desc))
            return desc;
        return saved.Contains(',') ? saved : saved + ",,,";
    }

    public static string InventoryAvatarItemDesc(string avatarItemDesc)
    {
        if (string.IsNullOrWhiteSpace(avatarItemDesc)) return string.Empty;
        return avatarItemDesc.EndsWith(",,,", StringComparison.Ordinal)
            ? avatarItemDesc[..^3]
            : avatarItemDesc;
    }

    public static bool TryGetConsumableItemDesc(string? slug, out string consumableItemDesc)
    {
        consumableItemDesc = string.Empty;
        if (string.IsNullOrWhiteSpace(slug)) return false;

        if (!ConsumableCatalog.TryGetValue(slug, out var entry)) return false;
        consumableItemDesc = entry.guid;
        return true;
    }

    /// <summary>The id for a consumable saved under its prefab name
    /// ("[FoodConsumable_RootBeer]"); anything else comes back as it is, and
    /// a hair dye, which is an avatar item, as nothing.</summary>
    public static string ConsumableIdFor(string saved) =>
        saved.StartsWith("[hairdye", StringComparison.OrdinalIgnoreCase) ? string.Empty
        : ConsumableCatalog.Values.FirstOrDefault(c => c.consumable_desc == saved)?.guid ?? saved;

    /// <summary>Whether an avatar item id is a hair dye's colour.</summary>
    public static bool IsHairDyeColor(string avatarItemDesc) =>
        PermanentHairDyes.Any(d => d.HairColorGuid == avatarItemDesc);

    public static bool TryGetHairDyeName(string? slug, out string name)
    {
        name = string.Empty;
        if (string.IsNullOrWhiteSpace(slug)) return false;

        foreach (var dye in PermanentHairDyes)
        {
            if (!string.Equals(slug, dye.Slug, StringComparison.OrdinalIgnoreCase)) continue;
            name = TryGetCatalogInfo(dye.Slug, out var info) ? info.Name : dye.Name;
            return true;
        }

        return false;
    }

    /// <summary>A permanent hair dye is an avatar item (type HairDye) whose
    /// id is the hair colour.</summary>
    public static bool TryGetHairDyePayload(string? slug, out string hairColorGuid)
    {
        hairColorGuid = string.Empty;
        if (string.IsNullOrWhiteSpace(slug)) return false;

        foreach (var dye in PermanentHairDyes)
        {
            if (!string.Equals(slug, dye.Slug, StringComparison.OrdinalIgnoreCase)) continue;
            hairColorGuid = dye.HairColorGuid;
            return true;
        }

        return false;
    }

    public static object ToItemDto(StoreItemEntity i, string apex = "rec.net") => new
    {
        ItemId = i.Id,
        Slug = i.Slug,
        Name = i.DisplayName,
        DisplayName = i.DisplayName,
        Description = i.Description,
        Category = i.Category,
        ImageName = i.ImageName,
        ImageUrl = string.IsNullOrEmpty(i.ImageName) ? "" : $"https://cdn.{apex}/{i.ImageName}",
        // Price block — both flat and nested forms so whichever shape
        // the watch's deserialiser reads, it sees a price.
        Price = i.Price,
        CurrencyType = i.CurrencyType,
        Cost = new { Amount = i.Price, CurrencyType = i.CurrencyType },
        IsActive = i.IsActive,
        IsLimitedTime = i.IsLimitedTime,
        AvailableUntil = i.AvailableUntil,
    };
}
