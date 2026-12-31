using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DorkNet.Models.Notification;
using DorkNet.Server.Auth;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;

namespace DorkNet.Server.Controllers.API.Inventory;

/// <summary>
/// api.rec.net/api/{equipment,consumables}/* — backs the watch's
/// Backpack tab. Wire DTOs match the decompiled client classes:
///
/// • <c>RecNet.Equipment</c> — fields: <c>PrefabName, ModificationGuid,
///   PlatformMask, IsPlatformLocked, FriendlyName, Tooltip, Rarity,
///   Favorited</c>.
/// • <c>RecNet.Consumable</c> — fields: <c>Id(long), ConsumableType,
///   PlatformMask, Count, InitialCount, UnlockedLevel, CreatedAt,
///   ActiveDurationMinutes(int?), ConsumableItem(nested), Category,
///   IsActive, IsPlatformLocked</c>.
///
/// Persistence: one <see cref="PlayerInventoryEntity"/> row per
/// (player, item). For equipment, Quantity=1 + IsActive tracks
/// favourite. For consumables, Quantity is the stack count + IsActive
/// tracks "currently activated".
/// </summary>
[ApiController]
[Authorize]
public class InventoryController(
    DorkNetDbContext db,
    StoreService store,
    PlayerPresenceService presence,
    NotificationService notifications) : ControllerBase
{
    private long Me => this.RequireCurrentPlayerId();

    // Categories the StoreItem table uses for equipment vs
    // consumables. The seed data tags items per these strings.
    private static readonly HashSet<string> EquipmentCategories = new()
    {
        "equipment", "tool", "maker_pen", "weapon",
    };
    private static readonly HashSet<string> ConsumableCategories = new()
    {
        "consumable",
    };

    // ── Equipment ────────────────────────────────────────────────────────

    [HttpGet("api/equipment/v1/getUnlocked")]
    [HttpGet("api/equipment/v2/getUnlocked")]
    [HttpGet("api/equipment/v3/getUnlocked")]
    public async Task<IActionResult> GetUnlockedEquipment()
    {
        var pid = Me;
        var rows = await (from inv in db.PlayerInventory
                          join item in db.StoreItems on inv.ItemSlug equals item.Slug
                          where inv.PlayerId == pid
                                && EquipmentCategories.Contains(item.Category)
                          select new { inv, item }).ToListAsync();
        return Ok(rows.Select(r => ToEquipmentWire(r.inv, r.item)));
    }

    public sealed class EquipmentUpdateRequest
    {
        public string PrefabName { get; set; } = string.Empty;
        public string ModificationGuid { get; set; } = string.Empty;
        public bool Favorited { get; set; }
        // The 2023 client sends Equipped/IsEquipped when a weapon skin is
        // equipped (distinct from Favorited). We only have one IsActive flag,
        // and for skins "active" == "equipped", so honor whichever the client
        // sent. Without this the equip was dropped (only Favorited was read)
        // and the skin never stuck.
        public bool? Equipped { get; set; }
        public bool? IsEquipped { get; set; }
    }

    /// <summary>POST <c>api/equipment/v1/update</c> — toggle the
    /// "favorited" flag on a piece of equipment (the watch lets the
    /// player pin commonly-used tools).</summary>
    /// <remarks>The 2023-03-21 client sends a JSON <b>array</b> of equipment
    /// updates here, not a single object (it serialises a
    /// <c>List&lt;BCINJINBBHG&gt;</c>). Binding <c>[FromBody]</c> onto one
    /// object failed model binding and returned an automatic 400, so equip and
    /// favourite changes never persisted for that build. The body is now read
    /// leniently and both shapes are applied through the same per-item path.
    /// </remarks>
    [HttpPost("api/equipment/v1/update")]
    [Consumes("application/json", "application/x-www-form-urlencoded", "multipart/form-data")]
    public async Task<IActionResult> UpdateEquipment()
    {
        var requests = await ReadEquipmentUpdatesAsync();
        if (requests.Count == 0) return BadRequest("missing prefab/mod identifier");

        IActionResult last = Ok();
        foreach (var req in requests)
        {
            last = await ApplyEquipmentUpdateAsync(req);
            // Surface the first rejection rather than pretending the whole
            // batch succeeded.
            if (last is not OkObjectResult and not OkResult) return last;
        }
        return last;
    }

    /// <summary>Accepts a single object, an array of objects, or a form post.</summary>
    private async Task<List<EquipmentUpdateRequest>> ReadEquipmentUpdatesAsync()
    {
        var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var result = new List<EquipmentUpdateRequest>();

        if (Request.HasFormContentType)
        {
            var form = await Request.ReadFormAsync();
            string? S(params string[] keys)
            {
                foreach (var k in keys)
                    if (form.TryGetValue(k, out var v) && !string.IsNullOrEmpty(v)) return v.ToString();
                return null;
            }
            bool? B(params string[] keys)
                => bool.TryParse(S(keys), out var b) ? b : null;
            result.Add(new EquipmentUpdateRequest
            {
                PrefabName = S("PrefabName", "prefabName"),
                ModificationGuid = S("ModificationGuid", "modificationGuid"),
                Favorited = B("Favorited", "favorited") ?? false,
                Equipped = B("Equipped", "equipped"),
                IsEquipped = B("IsEquipped", "isEquipped"),
            });
            return result;
        }

        try
        {
            Request.EnableBuffering();
            Request.Body.Position = 0;
            using var doc = await JsonDocument.ParseAsync(Request.Body);
            Request.Body.Position = 0;
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in root.EnumerateArray())
                {
                    var one = el.Deserialize<EquipmentUpdateRequest>(opts);
                    if (one is not null) result.Add(one);
                }
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                var one = root.Deserialize<EquipmentUpdateRequest>(opts);
                if (one is not null) result.Add(one);
            }
        }
        catch (JsonException) { /* unparseable body → treated as empty */ }
        return result;
    }

    private async Task<IActionResult> ApplyEquipmentUpdateAsync(EquipmentUpdateRequest req)
    {
        var pid = Me;
        // Catalog-backed skins use a compound slug so we can round-trip
        // the client's separate PrefabName + ModificationGuid fields.
        var slug = !string.IsNullOrWhiteSpace(req.ModificationGuid)
            ? StoreService.EquipmentSkinSlug(req.PrefabName, req.ModificationGuid)
            : req.PrefabName;
        if (string.IsNullOrWhiteSpace(slug)) return BadRequest("missing prefab/mod identifier");

        var row = await db.PlayerInventory
            .FirstOrDefaultAsync(p => p.PlayerId == pid && p.ItemSlug == slug);
        if (row is null && !string.IsNullOrWhiteSpace(req.ModificationGuid))
        {
            // Legacy rows created before catalog-backed equipment skins
            // used the raw modification GUID as ItemSlug.
            row = await db.PlayerInventory
                .FirstOrDefaultAsync(p => p.PlayerId == pid && p.ItemSlug == req.ModificationGuid);
        }
        if (row is null && !string.IsNullOrWhiteSpace(req.PrefabName))
        {
            row = await db.PlayerInventory
                .FirstOrDefaultAsync(p => p.PlayerId == pid && p.ItemSlug == req.PrefabName);
        }
        if (row is null)
        {
            // Player doesn't own this; reject rather than silently
            // creating ownership (avoids letting clients grant items
            // to themselves).
            return Forbid();
        }
        // "equipped" is the meaningful state for weapon skins; prefer it,
        // fall back to Favorited for plain tool-pin updates.
        var active = req.Equipped ?? req.IsEquipped ?? req.Favorited;

        // One skin equipped per weapon: when equipping a catalog-backed skin,
        // clear the equipped flag on the player's OTHER skins for the SAME
        // prefab (slugs share the "{prefix}{prefab}:" head) so the weapon
        // doesn't end up with two "equipped" skins.
        if (active && !string.IsNullOrWhiteSpace(req.ModificationGuid)
            && !string.IsNullOrWhiteSpace(req.PrefabName))
        {
            var prefabPrefix = StoreService.EquipmentSkinSlug(req.PrefabName, string.Empty);
            var siblings = await db.PlayerInventory
                .Where(inv => inv.PlayerId == pid && inv.IsActive
                              && inv.ItemSlug != slug
                              && inv.ItemSlug.StartsWith(prefabPrefix))
                .ToListAsync();
            foreach (var sib in siblings) sib.IsActive = false;
        }

        row.IsActive = active;
        await db.SaveChangesAsync();
        return Ok(new { Updated = true });
    }

    // ── Consumables ──────────────────────────────────────────────────────

    // 2020.12 client bumped the URL to v2 AND changed the response shape from
    // per-item to BulkConsumable: each entry groups N instances of the same
    // ConsumableItemDesc with parallel Ids[] / CreatedAts[] arrays. Deserializer
    // is PLHFAEBLDAE.PPGFHEDFBEA reading PASCALCASE keys: Ids, CreatedAts,
    // ConsumableItemDesc, Count, InitialCount, IsActive, ActiveDurationMinutes,
    // IsTransferable. Returning the v1 per-item shape on v2 throws "Malformed
    // Response" and the chain calls BootSequence.OINIBKFNFAJ — fatal kick.
    [HttpGet("api/consumables/v1/getUnlocked")]
    public async Task<IActionResult> GetUnlockedConsumablesV1()
    {
        var pid = Me;
        var rows = await (from inv in db.PlayerInventory
                          join item in db.StoreItems on inv.ItemSlug equals item.Slug
                          where inv.PlayerId == pid
                                && ConsumableCategories.Contains(item.Category)
                          select new { inv, item }).ToListAsync();
        return Ok(rows.Select(r => ToConsumableWire(r.inv, r.item)));
    }

    [HttpGet("api/consumables/v2/getUnlocked")]
    public async Task<IActionResult> GetUnlockedConsumablesV2() =>
        Ok(await BulkConsumablesAsync(Me));

    /// <summary>The player's consumables as the client's BulkConsumable
    /// (reader APOJHADGCNA): one entry per consumable type, and one for every
    /// bottle of a potion. The backpack adds up Count for what is counted in
    /// uses and the entries for what is counted in seconds
    /// (<c>ConsumableModel.get_Count</c>).</summary>
    private async Task<List<object>> BulkConsumablesAsync(long playerId)
    {
        var rows = await (from inv in db.PlayerInventory
                          join item in db.StoreItems on inv.ItemSlug equals item.Slug
                          where inv.PlayerId == playerId
                                && inv.Quantity > 0
                                && ConsumableCategories.Contains(item.Category)
                          select new { inv, item }).ToListAsync();
        return rows
            .Where(r => !StoreService.TryGetHairDyePayload(r.item.Slug, out _)) // in the wardrobe, not the backpack
            .GroupBy(r => (Item: StoreService.TryGetConsumableItemDesc(r.item.Slug, out var d) ? d : r.item.Slug, r.inv.Bottle))
            .Select(g => (object)new
            {
                Ids                   = g.Select(r => r.inv.Id).ToArray(),
                CreatedAts            = g.Select(r => r.inv.AcquiredAt).ToArray(),
                ConsumableItemDesc    = g.Key.Item,
                Count                 = g.Sum(r => r.inv.Quantity),
                InitialCount          = g.Sum(r => InitialCount(r.inv)),
                IsActive              = g.Any(r => r.inv.IsActive),
                ActiveDurationMinutes = 0,
                IsTransferable        = false,
            })
            .ToList();
    }

    public sealed class ConsumableItemRequest
    {
        public long Id { get; set; }
        public int DeltaCount { get; set; }
    }

    [HttpPost("api/consumables/v1/consume")]
    public async Task<IActionResult> Consume([FromBody] ConsumableItemRequest req)
    {
        var pid = Me;
        var row = await db.PlayerInventory
            .FirstOrDefaultAsync(p => p.PlayerId == pid && p.Id == req.Id);
        if (row is null) return NotFound();
        var delta = Math.Max(1, Math.Abs(req.DeltaCount));
        row.Quantity = Math.Max(0, row.Quantity - delta);
        if (row.Quantity == 0) db.PlayerInventory.Remove(row);
        await db.SaveChangesAsync();

        // The client lowered the count itself before asking
        // (DNNDEMBIDKJ.NNLKHEFFPIE) but keeps an empty stack until it is told
        // to drop it. While some is left it must hear nothing: any
        // ConsumableMappingRemoved takes the whole stack out of the backpack.
        if (row.Quantity == 0) await notifications.ConsumableStackChanged(row);
        return Ok(new { row.Id, Count = row.Quantity });
    }

    public sealed class TakeFreeGiftRequest
    {
        public long CreatorPlayerId { get; set; }
        public string? ConsumableItemDesc { get; set; }
    }

    /// <summary>POST <c>api/consumables/v1/transfer</c> — a visitor presses a
    /// Free Gift Button: one item goes from the stock of the room's creator
    /// (<c>CreatorPlayerId</c>) to the caller's backpack. The wait between two
    /// gifts is kept by the game.</summary>
    [HttpPost("api/consumables/v1/transfer")]
    [Consumes("application/json", "application/x-www-form-urlencoded", "multipart/form-data")]
    public async Task<IActionResult> TakeFreeGift(
        [ModelBinder(typeof(DorkNet.Server.Binding.FormOrJsonModelBinder))] TakeFreeGiftRequest req)
    {
        var pid = Me;
        // Only from a button that can be in front of them, or anybody could
        // empty everybody's stock from home.
        var roomId = presence.GetRoom(pid)?.RoomId ?? 0;
        if (!await db.Rooms.AnyAsync(r => r.Id == roomId && (r.CreatorPlayerId == req.CreatorPlayerId
                || db.RoomRoles.Any(x => x.RoomId == roomId && x.PlayerId == req.CreatorPlayerId && x.Role == 0 && x.Accepted))))
            return RecNetResults.Fail("You are not in one of their rooms.");

        var stock = (await db.FreeGiftStock.AsNoTracking()
                .Where(s => s.PlayerId == req.CreatorPlayerId && s.Quantity > 0).ToListAsync())
            .FirstOrDefault(s => (StoreService.TryGetConsumableItemDesc(s.ItemSlug, out var desc) ? desc : s.ItemSlug) == req.ConsumableItemDesc);
        // Two visitors at once can't both take the last one.
        await using var tx = await db.Database.BeginTransactionAsync();
        if (stock is null || await db.FreeGiftStock.Where(s => s.Id == stock.Id && s.Quantity > 0)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.Quantity, s => s.Quantity - 1)) == 0)
            return RecNetResults.Fail("There are none left.");
        await store.AddToInventoryAsync(pid, stock.ItemSlug);
        await tx.CommitAsync();
        return RecNetResults.Ok();
    }

    /// <summary>GET <c>api/consumables/v1/getTransferable/{playerId}</c> — what
    /// is left in the Free Gift Buttons of the creator <c>playerId</c>, in the
    /// shape of <c>v2/getUnlocked</c>.</summary>
    [HttpGet("api/consumables/v1/getTransferable/{playerId:long}")]
    public async Task<IActionResult> GetFreeGiftStock(long playerId)
    {
        var rows = await db.FreeGiftStock.AsNoTracking().Where(s => s.PlayerId == playerId && s.Quantity > 0).ToListAsync();
        return Ok(rows.Select(s => new
        {
            // The button counts these, not Count: one for every single item.
            Ids                   = Enumerable.Range(0, s.Quantity).Select(i => s.Id * 1_000_000 + i).ToArray(),
            CreatedAts            = Enumerable.Repeat(s.AddedAt, s.Quantity).ToArray(),
            ConsumableItemDesc    = StoreService.TryGetConsumableItemDesc(s.ItemSlug, out var desc) ? desc : s.ItemSlug,
            Count                 = 1,
            InitialCount          = 1,
            IsActive              = false,
            ActiveDurationMinutes = 0,
            IsTransferable        = true,
        }));
    }

    public sealed class ActivateConsumableRequest
    {
        public long Id { get; set; }
        public bool IsActive { get; set; }
    }

    [HttpPost("api/consumables/v1/updateActive")]
    public async Task<IActionResult> UpdateActive([FromBody] ActivateConsumableRequest req)
    {
        var pid = Me;
        var row = await db.PlayerInventory
            .FirstOrDefaultAsync(p => p.PlayerId == pid && p.Id == req.Id);
        // An empty potion is switched off after it is gone.
        if (row is null) return req.IsActive ? NotFound() : Ok(new { req.Id, req.IsActive });
        row.IsActive = req.IsActive;
        await db.SaveChangesAsync();
        return Ok(new { row.Id, row.IsActive });
    }

    // ── Wire serializers ─────────────────────────────────────────────────

    private static object ToEquipmentWire(PlayerInventoryEntity inv, StoreItemEntity item)
    {
        var prefabName = item.Slug;
        var modificationGuid = inv.ItemSlug;
        var rarity = StoreService.RarityOf(item.Slug, item.Category);
        if (StoreService.TryGetEquipmentPayload(item.Slug, out var prefab, out var mod))
        {
            prefabName = prefab;
            modificationGuid = mod;
        }

        return new
        {
            PrefabName = prefabName,
            ModificationGuid = modificationGuid,
            PlatformMask = -1, // All
            IsPlatformLocked = false,
            FriendlyName = item.DisplayName,
            Tooltip = item.Description,
            Rarity = rarity,
            // IsActive is the equipped/active flag; surface it under every key
            // the 2023 client reads so the equipped skin shows on reload.
            Favorited = inv.IsActive,
            Equipped = inv.IsActive,
            IsEquipped = inv.IsActive,
        };
    }

    /// <summary>ConsumableMapping push payload ("70" Added / "71" Removed):
    /// exactly the client's mapping DTO <c>CGCALDBHLGD</c> (formatter
    /// <c>JICIOMDBPDO</c>) — Id (Int64), ConsumableItemDesc (STRING, not an
    /// object), Count, InitialCount, CreatedAt, ActiveDurationMinutes (Int32?),
    /// IsActive, IsTransferable. The old <c>{Id, ItemSlug, Quantity}</c> parsed
    /// as a mapping with no item and a count of 0.</summary>
    public static object ConsumableMappingWire(PlayerInventoryEntity inv) => new
    {
        inv.Id,
        ConsumableItemDesc = StoreService.TryGetConsumableItemDesc(inv.ItemSlug, out var desc) ? desc : inv.ItemSlug,
        Count = inv.Quantity,
        InitialCount = InitialCount(inv),
        CreatedAt = inv.AcquiredAt,
        ActiveDurationMinutes = (int?)null,
        inv.IsActive,
        // The backpack shows only non-transferable consumables: a pushed
        // stack marked transferable is filed with the ones to give away
        // (ConsumableManager.PBCFOBKFPHK) and never appears.
        IsTransferable = false,
    };

    /// <summary>A full bottle; the original count of a stack isn't kept.</summary>
    private static int InitialCount(PlayerInventoryEntity inv) =>
        StoreService.IsBottle(inv.ItemSlug, out var seconds) ? seconds : inv.Quantity;

    private static object ToConsumableWire(PlayerInventoryEntity inv, StoreItemEntity item)
    {
        var type = StoreService.TryGetConsumableItemDesc(item.Slug, out var consumableDesc)
            ? consumableDesc
            : item.Slug;
        var category = StoreService.TryGetHairDyePayload(item.Slug, out _)
            ? 6
            : 0;

        return new
        {
            inv.Id,
            ConsumableItemDesc = type,
            ConsumableType = type,
            PlatformMask = -1,
            Count = inv.Quantity,
            InitialCount = InitialCount(inv),
            UnlockedLevel = 0,
            CreatedAt = inv.AcquiredAt,
            ActiveDurationMinutes = (int?)null,
            ConsumableItem = new
            {
                Id = inv.Id,
                Type = type,
                FriendlyName = item.DisplayName,
                Tooltip = item.Description,
                ImageName = item.ImageName,
            },
            Category = category,
            inv.IsActive,
            IsPlatformLocked = false,
        };
    }
}
