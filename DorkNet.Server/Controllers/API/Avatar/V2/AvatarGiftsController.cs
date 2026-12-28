using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DorkNet.Models.Notification;
using DorkNet.Server.Auth;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;

namespace DorkNet.Server.Controllers.API.Avatar.V2;

/// <summary>
/// api.rec.net/api/avatar/v2/gifts — wardrobe gift inbox. Mirrors
/// the client's <c>RecNet.Avatars.DowloadGiftPackages</c> +
/// <c>LocalRequestGiftPackage</c> + <c>LocalConsumeGiftPackage</c>
/// flow. Wire DTO matches <c>RecNet.Avatars+GiftPackage</c>
/// (<c>Cpp2IL_CS/.../RecNet/Avatars.cs:192-555</c>) field-for-field
/// so the watch's deserialiser doesn't crash.
///
/// Server semantics:
/// - <c>GET v2/gifts</c> returns unconsumed gifts for caller.
/// - <c>POST v2/gifts/generate</c> rolls a random unlocked-avatar
///   item and stamps a <see cref="GiftPackageEntity"/> for caller —
///   used by drop tiles and "free daily" prompts.
/// - <c>POST v2/gifts/consume/{id}</c> marks consumed and appends
///   the <see cref="GiftPackageEntity.AvatarItemDescOrHairDyeDesc"/>
///   to the player's <see cref="AvatarEntity.InventoryJson"/> so it
///   shows up in their backpack on next load.
/// </summary>
[ApiController]
[Authorize]
public class AvatarGiftsController(
    DorkNetDbContext db,
    NotificationService notifications,
    LevelService level,
    StoreService store,
    QuestRewardService questRewards,
    PlayerPresenceService presence) : ControllerBase
{
    [HttpGet("api/avatar/v2/gifts")]
    [HttpGet("api/avatar/v3/gifts")]
    [HttpGet("api/avatar/v4/gifts")]
    public async Task<IActionResult> List()
    {
        var pid = this.RequireCurrentPlayerId();
        var rows = await db.GiftPackages
            .Where(g => g.RecipientPlayerId == pid && !g.Consumed)
            .OrderByDescending(g => g.CreatedAt)
            .ToListAsync();
        return Ok(rows.Select(ToWire));
    }

    /// <summary>The box shows the text the game sent for it; without one it
    /// keeps the server's own.</summary>
    private static void ApplyMessage(GiftPackageEntity gift, string? message)
    {
        message = message?.Trim();
        if (string.IsNullOrEmpty(message)) return;
        gift.Message = message.Length <= 256 ? message : message[..256];
    }

    /// <summary>Body keys are the client's AFGEDDANEKP param literals
    /// (GiftContext / IsGameGift / AlternateGiftContext / Message). A class
    /// with settable properties, not a positional record, because
    /// <see cref="Binding.FormOrJsonModelBinder"/> constructs it empty and
    /// fills it.</summary>
    public sealed class GenerateGiftRequest
    {
        public int? GiftContext { get; set; }
        public bool? IsGameGift { get; set; }
        public int? AlternateGiftContext { get; set; }
        public string? Message { get; set; }
    }

    /// <summary>POST <c>api/avatar/v2/gifts/generate</c> — the end-of-
    /// activity gift box (chest). For a game/quest gift (IsGameGift) the
    /// server first tries the quest's configured item pool, keyed by the
    /// RRO room the player is in (the request carries no quest id). If
    /// that room has no pool — or for non-game free-gift tiles — it falls
    /// back to a random wardrobe item. The rolled item is stamped as a
    /// gift package; opening the box (<c>gifts/consume</c>) grants it.</summary>
    // The 2023 client posts the gift-chest generate to v3 (GET gifts is
    // already fanned across v2/v3/v4, but generate only routed v2 — the v3
    // POST 404'd, breaking reward chests on that path). Same request body.
    [HttpPost("api/avatar/v2/gifts/generate")]
    [HttpPost("api/avatar/v3/gifts/generate")]
    // The client adds each field with AFGEDDANEKP (FFFIMAGLKEG.txt:1930-2013,
    // POST = ordinal 2), which goes out form-urlencoded: a live trace showed
    // `GiftContext=12000&IsGameGift=True&Message=…` answered 415 while this
    // was [FromBody]. The form-or-JSON binder accepts either encoding.
    [Consumes("application/json", "application/x-www-form-urlencoded", "multipart/form-data")]
    public async Task<IActionResult> Generate(
        [ModelBinder(typeof(DorkNet.Server.Binding.FormOrJsonModelBinder))] GenerateGiftRequest? req)
    {
        var pid = this.RequireCurrentPlayerId();
        var isGameGift = req?.IsGameGift ?? false;
        var rng = new Random();

        // Quest chest: pick from this room's configured reward pool.
        if (isGameGift && presence.GetRoom(pid) is { RoomId: > 0 } room
            && await questRewards.PickForRoomAsync(room.RoomId, rng.Next()) is { } questItem)
        {
            var gift = BuildGiftFromItem(pid, questItem, req?.GiftContext ?? 0, rng);
            gift.SourceStoreItemId = questItem.Id;
            ApplyMessage(gift, req?.Message);
            db.GiftPackages.Add(gift);
            await db.SaveChangesAsync();
            await notifications.NotifyAsync(pid, PushNotificationId.GiftPackageReceived, ToWire(gift));
            return Ok(ToWire(gift));
        }

        var randomGift = await RandomWardrobeGiftAsync(db, pid, req?.GiftContext ?? 0, rng);
        if (randomGift is null) return StatusCode(503, "no wardrobe items in catalogue");
        ApplyMessage(randomGift, req?.Message);
        db.GiftPackages.Add(randomGift);
        await db.SaveChangesAsync();

        // Push so the watch shows the new-gift toast.
        await notifications.NotifyAsync(pid,
            PushNotificationId.GiftPackageReceived, ToWire(randomGift));
        return Ok(ToWire(randomGift));
    }

    /// <summary>An unsaved gift box holding a random wardrobe StoreItem (Slug
    /// "wardrobe-{guid}"); null when the catalogue has none.</summary>
    public static async Task<GiftPackageEntity?> RandomWardrobeGiftAsync(
        DorkNetDbContext db, long recipient, int giftContext, Random rng)
    {
        var pool = db.StoreItems.Where(s => s.IsActive && s.Slug.StartsWith("wardrobe-"));
        var count = await pool.CountAsync();
        if (count == 0) return null;
        var pick = await pool.OrderBy(s => s.Id).Skip(rng.Next(count))
            .Select(s => new { s.Slug, s.DisplayName }).FirstAsync();

        return new GiftPackageEntity
        {
            RecipientPlayerId = recipient,
            FromPlayerId = null,
            AvatarItemType = 0, // Outfit
            // Bare GUIDs crash AvatarItem.FromRecNetString — append `,,,`
            // so the watch's parse-and-iterate doesn't blow up in
            // GiftManager.DequeueGift. See AvatarItemsController.cs:31-40
            // for the canonical wire-format note.
            AvatarItemDescOrHairDyeDesc = pick.Slug["wardrobe-".Length..] + ",,,",
            CurrencyType = 0, // Invalid (no currency in this gift)
            GiftContext = giftContext,
            GiftRarity = RollRarity(rng),
            Message = $"Enjoy your new {pick.DisplayName}!",
            Platform = -1,
            PackageVariant = "Standard",
            PackageMaterial = string.Empty,
            IsValid = true,
            SupportsCurrentPlatform = true,
        };
    }

    /// <summary>Build a gift package for a specific store item, filling
    /// the wire payload that matches its kind (avatar item vs equipment
    /// vs consumable) so <c>gifts/consume</c> grants the right thing.</summary>
    private static GiftPackageEntity BuildGiftFromItem(long pid, GiftPackageItem item, int giftContext, Random rng)
    {
        var gift = new GiftPackageEntity
        {
            RecipientPlayerId = pid,
            FromPlayerId = null,
            CurrencyType = 0,
            GiftContext = giftContext,
            GiftRarity = RollRarity(rng),
            Message = $"You earned {item.DisplayName}!",
            Platform = -1,
            PackageVariant = "Standard",
            PackageMaterial = string.Empty,
            IsValid = true,
            SupportsCurrentPlatform = true,
        };

        if (StoreService.TryGetAvatarItemPayload(item.Slug, out var avatarItemType, out var avatarItemDesc))
        {
            gift.AvatarItemType = avatarItemType;
            gift.AvatarItemDescOrHairDyeDesc = avatarItemDesc;
        }
        else if (StoreService.TryGetEquipmentPayload(item.Slug, out var prefab, out var modGuid, out _))
        {
            gift.EquipmentPrefabName = prefab;
            gift.EquipmentModificationGuid = modGuid;
        }
        else if (StoreService.TryGetConsumableItemDesc(item.Slug, out var consumableDesc))
        {
            gift.ConsumableItemDesc = consumableDesc;
        }
        return gift;
    }

    private static GiftPackageEntity BuildGiftFromItem(long pid, StoreItemEntity item, int giftContext, Random rng) =>
        BuildGiftFromItem(pid, new GiftPackageItem(item.Slug, item.DisplayName), giftContext, rng);

    private readonly record struct GiftPackageItem(string Slug, string DisplayName);

    [HttpPost("api/avatar/v2/gifts/consume/{id:long}")]
    public Task<IActionResult> ConsumeViaPath(long id) => ConsumeImpl(id);

    /// <summary>POST <c>/api/avatar/v2/gifts/consume/</c> (note trailing
    /// slash, no id in path). The watch's <c>LocalConsumeGiftPackage</c>
    /// (verified at <c>Cpp2IL_ISIL/.../RecNet/Avatars_NestedType__LocalConsumeGiftPackage_d__19.txt:276-301</c>)
    /// posts to this exact URL with a form-urlencoded body containing
    /// <c>Id</c> and <c>UnlockedLevel</c> fields. The previous
    /// implementation took <c>[FromBody] ConsumeGiftRequest</c> which
    /// only accepts <c>application/json</c> — the watch's form-encoded
    /// body got 415 Unsupported Media Type
    /// (<c>output_log.txt:'Failed to consume gift … HTTP Error 415'</c>),
    /// which left the gift unconsumed → the avatar item never landed
    /// in the player's inventory → mirror-unequip rendered a missing
    /// item and crashed.
    ///
    /// Accept both JSON and form-urlencoded by reading the raw body
    /// and pulling <c>Id</c> from whichever container we got.</summary>
    [HttpPost("api/avatar/v2/gifts/consume")]
    [Consumes("application/json", "application/x-www-form-urlencoded", "multipart/form-data", "text/plain")]
    public async Task<IActionResult> ConsumeViaBody()
    {
        long id = 0;
        if (Request.HasFormContentType)
        {
            var form = await Request.ReadFormAsync();
            var raw = form["Id"].ToString();
            if (string.IsNullOrWhiteSpace(raw)) raw = form["id"].ToString();
            long.TryParse(raw, out id);
        }
        else
        {
            using var reader = new System.IO.StreamReader(Request.Body);
            var body = await reader.ReadToEndAsync();
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("Id", out var v) ||
                        doc.RootElement.TryGetProperty("id", out v))
                    {
                        if (v.ValueKind == System.Text.Json.JsonValueKind.Number)
                            v.TryGetInt64(out id);
                        else if (v.ValueKind == System.Text.Json.JsonValueKind.String)
                            long.TryParse(v.GetString(), out id);
                    }
                }
                catch (System.Text.Json.JsonException) { /* fall through; id stays 0 */ }
            }
        }
        if (id == 0)
        {
            var raw = Request.Query["Id"].ToString();
            if (string.IsNullOrWhiteSpace(raw)) raw = Request.Query["id"].ToString();
            long.TryParse(raw, out id);
        }
        if (id == 0) return BadRequest("missing Id");
        return await ConsumeImpl(id);
    }

    private async Task<IActionResult> ConsumeImpl(long id)
    {
        var pid = this.RequireCurrentPlayerId();
        var gift = await db.GiftPackages.FirstOrDefaultAsync(g => g.Id == id);
        if (gift is null) return NotFound();
        if (gift.RecipientPlayerId != pid) return Forbid();
        if (gift.Consumed) return Ok(ToWire(gift)); // idempotent

        // Quest-reward chest: grant the exact backing store item (handles
        // avatar / equipment / consumable uniformly, idempotently). The
        // per-kind wire-derivation below is skipped for these — the wire
        // fields are still populated for the client to render the box.
        if (gift.SourceStoreItemId > 0)
        {
            await store.GrantItemAsync(pid, gift.SourceStoreItemId);
            gift.Consumed = true;
            gift.ConsumedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Ok(ToWire(gift));
        }

        // Append avatar item to player's inventory list (JSON list of
        // GUID strings). Defensive parse — corrupted JSON resets to
        // empty list rather than 500.
        if (!string.IsNullOrEmpty(gift.AvatarItemDescOrHairDyeDesc))
        {
            // Inventory stores the BARE guid ("guid"), but a gift now carries
            // the 4-part wire desc ("guid,,,") so its post-consume unlock
            // matches api/avatar/v4/items. Normalise to the inventory form
            // here or we'd store "guid,,," alongside the bare "guid" a direct
            // purchase already added → a duplicate wardrobe row.
            var invDesc = StoreService.InventoryAvatarItemDesc(gift.AvatarItemDescOrHairDyeDesc);
            var avatar = await db.Avatars.FirstOrDefaultAsync(a => a.PlayerId == pid);
            if (avatar is null)
            {
                avatar = new AvatarEntity { PlayerId = pid };
                db.Avatars.Add(avatar);
            }
            try
            {
                var list = System.Text.Json.JsonSerializer
                    .Deserialize<List<string>>(avatar.InventoryJson) ?? new();
                if (!list.Contains(invDesc))
                {
                    list.Add(invDesc);
                    avatar.InventoryJson = System.Text.Json.JsonSerializer.Serialize(list);
                    avatar.UpdatedAt = DateTime.UtcNow;
                }
            }
            catch
            {
                avatar.InventoryJson = System.Text.Json.JsonSerializer.Serialize(new[] { invDesc });
                avatar.UpdatedAt = DateTime.UtcNow;
            }
        }

        if (!string.IsNullOrWhiteSpace(gift.EquipmentPrefabName) ||
            !string.IsNullOrWhiteSpace(gift.EquipmentModificationGuid))
        {
            var itemSlug = !string.IsNullOrWhiteSpace(gift.EquipmentModificationGuid)
                ? StoreService.EquipmentSkinSlug(gift.EquipmentPrefabName, gift.EquipmentModificationGuid)
                : gift.EquipmentPrefabName;
            if (!string.IsNullOrWhiteSpace(itemSlug))
            {
                var row = await db.PlayerInventory
                    .FirstOrDefaultAsync(p => p.PlayerId == pid && p.ItemSlug == itemSlug);
                if (row is null)
                {
                    db.PlayerInventory.Add(new PlayerInventoryEntity
                    {
                        PlayerId = pid,
                        ItemSlug = itemSlug,
                        Quantity = 1,
                    });
                }
                else
                {
                    row.Quantity = Math.Max(row.Quantity, 1);
                }
            }
        }

        // Apply currency / XP / level rewards bundled with the gift.
        // The previous implementation only handled the avatar item path,
        // so token gifts from the admin SPA marked themselves consumed
        // but never moved the player's wallet — the player tapped the
        // gift, the box played its animation, and the balance stayed
        // unchanged. CurrencyType is the canonical RecNet enum
        // (1 = Tokens, 2 = Coins; 0 means "no currency in this gift").
        if (gift.CurrencyType > 0 && gift.Currency > 0)
        {
            await level.GrantCurrencyAsync(pid, gift.CurrencyType, gift.Currency,
                $"gift_consumed:{gift.Id}");
        }
        if (gift.Xp > 0)
        {
            await level.AwardXpAsync(pid, gift.Xp, $"gift_consumed:{gift.Id}");
        }
        // Direct level grants bypass XP curves — same pattern
        // /api/admin/v1/players/{id}/levelup uses. We don't surface
        // that as a separate helper; bump the column inline.
        if (gift.Level > 0)
        {
            var player = await db.Players.FirstOrDefaultAsync(p => p.Id == pid);
            if (player is not null) player.Level += gift.Level;
        }

        gift.Consumed = true;
        gift.ConsumedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();

        // The wallet readout refreshes off the StorefrontBalanceUpdate that
        // GrantCurrencyAsync (above) already pushes for currency gifts. Do
        // NOT also push SubscriptionUpdateProfile ("AccountUpdate") with a
        // {Reason,Currency,…} blob: the 2023 client deserialises that channel
        // as its Account DTO, so a non-account payload decodes to a blank
        // account (accountId 0) → "Orphan player account (0) found" spam
        // (audited 2026-07-12).
        return Ok(ToWire(gift));
    }

    /// <summary>Weighted rarity roll — Common 65, Uncommon 25,
    /// Rare 8, Epic 1.8, Legendary 0.2 percent.</summary>
    private static int RollRarity(Random rng) => rng.NextDouble() switch
    {
        < 0.65 => 0,    // Common
        < 0.90 => 10,   // Uncommon
        < 0.98 => 20,   // Rare
        < 0.998 => 30,  // Epic
        _ => 50,        // Legendary
    };

    // Wire shape verified against the 2020.12 watch's
    // NLEKGNENMCO+LOCNECLOHCA gift DTO deserializer (Cpp2IL ISIL
    // NLEKGNENMCO_NestedType_LOCNECLOHCA.txt:792-946). All keys read
    // via Util.GetKey<T> (mandatory): Id, Message, FromPlayerId,
    // AvatarItemType, AvatarItemDesc, ConsumableItemDesc,
    // EquipmentPrefabName, EquipmentModificationGuid, Platform,
    // PlatformsToSpawnOn, BalanceType, CurrencyType, Currency, Xp,
    // GiftRarity, GiftContext. Missing any one → KeyNotFoundException
    // surfaces as "Failed to download gifts: Malformed Response" from
    // BootSequence and BLOCKS LOGIN.
    /// <summary>The desc the client matches against api/avatar/v4/items in
    /// OutfitManager.UnlockAvatarItemAndMarkNew after the gift box is
    /// consumed. That endpoint emits outfit items as the 4-part "{guid},,,"
    /// form (a bare guid crashes the client's AvatarItem parser), and the
    /// match is an EXACT string compare — so an outfit gift whose desc has
    /// fewer than 4 comma-parts (legacy rows stored the bare guid) makes
    /// Find() miss and NRE, which strips the item on consume. Pad outfit
    /// descs to 4 parts here so BOTH new and already-persisted gifts match.
    /// Hair dyes (AvatarItemType 1) match by bare colour guid — leave them;
    /// currency-only gifts have an empty desc.</summary>
    private static string NormalizeAvatarWireDesc(GiftPackageEntity g)
    {
        var d = g.AvatarItemDescOrHairDyeDesc ?? string.Empty;
        if (d.Length == 0 || g.AvatarItemType == 1) return d;
        var parts = d.Split(',').Length;
        return parts >= 4 ? d : d + new string(',', 4 - parts);
    }

    public static object ToWire(GiftPackageEntity g)
    {
        var avatarDesc = NormalizeAvatarWireDesc(g);
        return new
        {
        g.Id,
        g.FromPlayerId,
        g.ConsumableItemDesc,
        g.AvatarItemType,
        AvatarItemDesc = avatarDesc,
        AvatarItemDescOrHairDyeDesc = avatarDesc,
        g.EquipmentPrefabName,
        g.EquipmentModificationGuid,
        g.CurrencyType,
        g.Currency,
        g.Xp,
        g.Level,
        g.GiftContext,
        g.GiftRarity,
        g.Message,
        g.Platform,
        // PlatformsToSpawnOn — required by the watch's gift DTO
        // deserializer. This is a SINGLE int (4-byte field at offset
        // 0x6C in LOCNECLOHCA, separate enum from Platform itself).
        // The watch reads it with strict Util.GetKey<int>, so sending
        // an empty array crashes Convert.ChangeType([], typeof(int))
        // with "Object must implement IConvertible". -1 mirrors the
        // sibling Platform field's "every platform" sentinel — no
        // platform-gated gift restrictions on a private server.
        PlatformsToSpawnOn = -1,
        // BalanceType — required mandatory key on the gift DTO. The
        // enum identifies whether the gift's payload is a Currency
        // balance update (0) vs Inventory item (1) vs XP (2). For
        // currency-bearing gifts we'd send 0; the safe default for
        // our seed gifts (which are item-only) is 0 too since the
        // watch only reads it to dispatch the balance-update side
        // and we never carry one. Wrong type doesn't crash.
        BalanceType = 0,
        g.PackageMaterial,
        g.PackageVariant,
        g.Consumed,
        g.IsValid,
        g.ErrorMessage,
        g.SupportsCurrentPlatform,
        g.IsGifted,
        };
    }
}
