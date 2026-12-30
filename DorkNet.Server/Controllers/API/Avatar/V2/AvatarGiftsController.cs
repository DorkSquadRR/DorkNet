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
/// - <c>POST v2/gifts/consume/{id}</c> opens the box: only now does the
///   player get what is in it, and only once. A box from the store works
///   the same way.
/// </summary>
[ApiController]
[Authorize]
public class AvatarGiftsController(
    DorkNetDbContext db,
    NotificationService notifications,
    LevelService level,
    StoreService store,
    GameRewardLimit limit,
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
    /// back to a random item the player doesn't have yet. The rolled item is stamped as a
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
        if (!limit.Allows(pid)) return StatusCode(StatusCodes.Status429TooManyRequests);
        var isGameGift = req?.IsGameGift ?? false;

        // Quest chest: pick from this room's configured reward pool.
        if (isGameGift && presence.GetRoom(pid) is { RoomId: > 0 } room
            && await questRewards.PickForRoomAsync(room.RoomId, Random.Shared.Next()) is { } questItem)
        {
            var gift = StoreService.BoxWith(questItem, pid);
            gift.GiftContext = req?.GiftContext ?? 0;
            gift.GiftRarity = StoreService.RarityOf(questItem.Slug, questItem.Category);
            gift.Message = $"You earned {questItem.DisplayName}!";
            ApplyMessage(gift, req?.Message);
            db.GiftPackages.Add(gift);
            await db.SaveChangesAsync();
            await notifications.NotifyAsync(pid, PushNotificationId.GiftPackageReceived, ToWire(gift));
            return Ok(ToWire(gift));
        }

        var randomGift = await store.RandomBoxAsync(pid, req?.GiftContext ?? 0);
        if (randomGift is null) return StatusCode(503, "no items in catalogue");
        ApplyMessage(randomGift, req?.Message);
        db.GiftPackages.Add(randomGift);
        await db.SaveChangesAsync();

        // Push so the watch shows the new-gift toast.
        await notifications.NotifyAsync(pid,
            PushNotificationId.GiftPackageReceived, ToWire(randomGift));
        return Ok(ToWire(randomGift));
    }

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

    /// <summary>Opening the box is what gives the player its contents. Only
    /// the request that marks it opened hands them out, so a repeated or
    /// simultaneous one gives nothing twice.</summary>
    private async Task<IActionResult> ConsumeImpl(long id)
    {
        var pid = this.RequireCurrentPlayerId();
        var gift = await db.GiftPackages.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id);
        if (gift is null) return NotFound();
        if (gift.RecipientPlayerId != pid) return Forbid();

        await using var tx = await db.Database.BeginTransactionAsync();
        var now = DateTime.UtcNow;
        var opened = await db.GiftPackages.Where(g => g.Id == id && !g.Consumed)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.Consumed, true).SetProperty(g => g.ConsumedAt, now));
        gift.Consumed = true;
        if (opened == 0) return Ok(ToWire(gift));

        if (!GivenWhenBought(gift))
        {
            if (gift.SourceStoreItemId <= 0 || !(await store.GrantItemAsync(pid, gift.SourceStoreItemId)).Success)
                await store.GiveContentsAsync(gift);
            // CurrencyType 0 means there is no currency in this gift.
            if (gift.CurrencyType > 0 && gift.Currency > 0)
                await level.GrantCurrencyAsync(pid, gift.CurrencyType, gift.Currency, $"gift_consumed:{gift.Id}");
            if (gift.Xp > 0)
                await level.AwardXpAsync(pid, gift.Xp, $"gift_consumed:{gift.Id}");
            await level.GiveLevelsAsync(pid, gift.Level);
        }
        await tx.CommitAsync();

        // The wallet readout refreshes off the StorefrontBalanceUpdate that
        // GrantCurrencyAsync (above) already pushes for currency gifts. Do
        // NOT also push SubscriptionUpdateProfile ("AccountUpdate") with a
        // {Reason,Currency,…} blob: the 2023 client deserialises that channel
        // as its Account DTO, so a non-account payload decodes to a blank
        // account (accountId 0) → "Orphan player account (0) found" spam
        // (audited 2026-07-12).
        return Ok(ToWire(gift));
    }

    /// <summary>A box from a purchase made while the store still handed the item
    /// out at once: it holds nothing the player doesn't have already. Those name
    /// a currency without an amount and level 1, which no other gift does.</summary>
    private static bool GivenWhenBought(GiftPackageEntity gift) =>
        gift is { SourceStoreItemId: 0, CurrencyType: > 0, Currency: 0, Xp: 0, Level: 1, RequestId: null };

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
    /// OutfitManager.UnlockAvatarItemAndMarkNew after the box is opened. The
    /// match is an EXACT string compare: a desc that differs from the list,
    /// by commas too, makes Find() miss and strips the item again. So this is
    /// what that list says: a colour as it was dumped ("{guid},{combination}"
    /// with or without more parts) and a plain item, which older rows saved as
    /// its bare guid, as "{guid},,,". Hair dyes (AvatarItemType 1) match by
    /// their bare colour; a box with only tokens has an empty desc.</summary>
    private static string AvatarWireDesc(GiftPackageEntity g) =>
        g.AvatarItemType == 1 ? g.AvatarItemDescOrHairDyeDesc ?? string.Empty
        : StoreService.BoxedAvatarItemDesc(g.AvatarItemDescOrHairDyeDesc);

    public static object ToWire(GiftPackageEntity g)
    {
        var avatarDesc = AvatarWireDesc(g);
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
