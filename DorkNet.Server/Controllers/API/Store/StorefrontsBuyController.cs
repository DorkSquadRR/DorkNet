using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DorkNet.Models.Notification;
using DorkNet.Server.Auth;
using DorkNet.Server.Controllers.API.RoomKeys;
using DorkNet.Server.Controllers.API.ProgressionEvents;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;

namespace DorkNet.Server.Controllers.API.Store;

/// <summary>
/// api.rec.net/api/storefronts/v2/{buyItem,buyTier,buyElite} — the
/// secondary purchase URL family used by the watch's gift-drop
/// tiles and season-pass tier buttons. Wire request matches
/// <c>RecNet.RequestPurchaseItemDTO</c>:
/// <c>StorefrontType, PurchasableItemId, CurrencyType,
/// CouponConsumablePlayerMappingId, Gift</c>.
///
/// Response is <c>PurchaseBalanceUpdateResponseDTO</c>:
/// <c>BalanceUpdates: List&lt;BalanceUpdateDTO&gt;</c>. The client
/// applies these balance deltas optimistically + reads the optional
/// gift package from inventory after.
///
/// The primary purchase URL (<c>api/purchase/v1/*</c>) is handled
/// elsewhere by PurchaseController; this just covers the v2 surface.
/// </summary>
[ApiController]
[Authorize]
public class StorefrontsBuyController(
    DorkNetDbContext db,
    LevelService level,
    NotificationService notifications,
    StoreService store,
    SeasonPassService seasons,
    RoomEarningsService earnings,
    IConfiguration config) : ControllerBase
{
    private const int Tokens = 2;

    private long Me => this.RequireCurrentPlayerId();

    public sealed class RequestPurchaseItemDto
    {
        public int StorefrontType { get; set; }
        public int PurchasableItemId { get; set; }
        public int CurrencyType { get; set; } = 2;

        /// <summary>The price the tile displayed, sent as a stale-price guard.
        /// Verified on the
        /// 2023-03-21 build: <c>Nullable&lt;Int64&gt;</c> at +32 in
        /// <c>RecNet.Runtime/DCFKEFHJAGC_NestedType_RequestPurchaseItemDTO.txt:123-137</c>,
        /// wire key <c>"RequestedPrice"</c> in the generated JSON contract
        /// <c>RecNet.Runtime/FPLGJGDJIJG.txt:534</c>.</summary>
        public long? RequestedPrice { get; set; }

        public long? CouponConsumablePlayerMappingId { get; set; }
        public GiftDto? Gift { get; set; }
    }

    public sealed class GiftDto
    {
        public long ToPlayerId { get; set; }
        public string? Message { get; set; }
        public bool Anonymous { get; set; }
        public int GiftContext { get; set; }
    }

    /// <summary>What the shop, inventions and season tiers cost. Which currency
    /// a purchase takes is never up to the request: laser tag tickets are paid
    /// out on the game's word.</summary>

    /// <summary>Why a purchase went through or didn't (client enum
    /// <c>DCFKEFHJAGC/CABBDKFODEC</c>). The shop screens read it from the
    /// first balance update and show the matching message for anything but
    /// <see cref="Ok"/> (<c>DCFKEFHJAGC.PCILDBKAFPK</c>), so a refusal sent as
    /// Ok looks like a purchase that did nothing.</summary>
    private enum PurchaseResult { Ok = 0, NotEnoughCredit = 2, AlreadyOwned = 3, NotAvailable = 4, PriceChanged = 6 }

    private static object Refused(long balance, int currencyType, PurchaseResult why) =>
        BalanceUpdateResponse(balance, currencyType, result: why);

    [HttpPost("api/storefronts/v2/buyItem")]
    public async Task<IActionResult> BuyItem([FromBody] RequestPurchaseItemDto req)
    {
        if (req is null) return BadRequest("missing body");
        var pid = Me;
        var item = await db.StoreItems.FirstOrDefaultAsync(s => s.Id == req.PurchasableItemId && s.IsActive);
        if (item is null || item.AvailableUntil <= DateTime.UtcNow)
            return Ok(Refused(await level.GetBalanceAsync(pid, 2), 2, PurchaseResult.NotAvailable));
        // The item says what it costs, not the request.
        req.CurrencyType = item.CurrencyType;
        var price = RecRoomPlus.PriceFor(item.Price, item.CurrencyType);

        // Paying and packing the box go together or not at all. Two purchases
        // at once wait for each other here, so the second one sees the first
        // one's box and the balance it left.
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.CurrencyBalances.Where(c => c.PlayerId == pid && c.CurrencyType == item.CurrencyType)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.UpdatedAt, DateTime.UtcNow));
        var balance = await level.GetBalanceAsync(pid, req.CurrencyType);
        // A shop loaded before the price went up still shows the old one:
        // never charge more than the player saw. (A coupon lowers the
        // requested price by itself.)
        var priceWentUp = req.CouponConsumablePlayerMappingId is null
            && req.RequestedPrice is > 0 and var shown && shown < price;
        if (priceWentUp) return Ok(Refused(balance, req.CurrencyType, PurchaseResult.PriceChanged));

        // Gift block (when present) means the BUYER spends the tokens but
        // the ITEM goes to Gift.ToPlayerId. Self-gifting is disallowed —
        // the watch's gift UI prevents it, but guard server-side too.
        var giftTarget = req.Gift is { ToPlayerId: > 0 } g && g.ToPlayerId != pid
            ? g
            : null;
        var recipient = giftTarget?.ToPlayerId ?? pid;
        var isGift = giftTarget is not null;

        // An item in a box that isn't opened yet counts as well.
        if (await store.HasOrAwaitsAsync(recipient, item, isGift))
            return Ok(Refused(balance, req.CurrencyType, PurchaseResult.AlreadyOwned));
        if (balance < price) return Ok(Refused(balance, req.CurrencyType, PurchaseResult.NotEnoughCredit));

        var newBalance = price == 0 ? balance : await level.GrantCurrencyAsync(pid, req.CurrencyType, -price,
            isGift ? $"giftItem:{item.Slug}->{recipient}" : $"buyItem:{item.Slug}");

        // What was bought is in this box. The recipient gets the item when the
        // game reports the box as opened (api/avatar/v2/gifts/consume with the
        // Id from this answer); until then it stays in their gift list.
        var gift = StoreService.BoxWith(item, recipient);
        if (isGift)
        {
            if (!giftTarget!.Anonymous) gift.FromPlayerId = (int)pid;
            gift.GiftContext = giftTarget.GiftContext;
            gift.Message = giftTarget.Message ?? string.Empty;
        }
        db.GiftPackages.Add(gift);
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        // Push the buyer's balance update so their wallet UI refreshes.
        await PushPurchaseAsync(pid, req.CurrencyType, -price, newBalance);

        if (isGift) await notifications.GiftArrivedAsync(gift);

        // For gift purchases the buyer doesn't get a box — their flow
        // ends with the balance update. Returning an empty Data array
        //  makes the watch's BuyItem callback
        // skip the gift-receive animation on the sender's screen.
        return Ok(BalanceUpdateResponse(newBalance, req.CurrencyType,
            isGift ? null : [gift]));
    }

    /// <summary>POST <c>api/storefronts/v2/buyTier</c> — the next tier of a
    /// season (<see cref="SeasonPassService"/>). The game sends this by itself
    /// when the player has the acorns, and from "skip a tier" with tokens. The
    /// answer's Data is the list of boxes it drops in front of the player.</summary>
    [HttpPost("api/storefronts/v2/buyTier")]
    public Task<IActionResult> BuyTier([FromBody] RequestPurchaseItemDto req) =>
        BuyFromSeasonAsync(req, "buyTier", (tiers, progress) =>
        {
            // One after the other: only the tier after the player's last one.
            var next = tiers.ElementAtOrDefault(progress.Tier);
            return next?.ItemId != req.PurchasableItemId ? null
                : (SeasonPassService.PriceOf(next, req.CurrencyType),
                    () => seasons.UnlockAsync(Me, req.StorefrontType, next, progress.HasElite));
        });

    /// <summary>POST <c>api/storefronts/v2/buyElite</c> — the upgrade that adds
    /// a second item to every tier, for tokens. The player gets the ones of the
    /// tiers they already have right away.</summary>
    [HttpPost("api/storefronts/v2/buyElite")]
    public Task<IActionResult> BuyElite([FromBody] RequestPurchaseItemDto req) =>
        BuyFromSeasonAsync(req, "buyElite", (tiers, progress) =>
            progress.HasElite || req.PurchasableItemId != SeasonPassService.EliteItemId || tiers.All(t => t.Elite is null) ? null
                : (SeasonPassService.ElitePrice(req.CurrencyType),
                    () => seasons.UpgradeAsync(Me, req.StorefrontType, tiers.Take(progress.Tier))));

    /// <summary>Checks, charges and hands out in one go. <paramref name="offer"/>
    /// gives the price and what paying it does, or null when the player can't
    /// buy this now.</summary>
    private async Task<IActionResult> BuyFromSeasonAsync(RequestPurchaseItemDto req, string reason,
        Func<List<SeasonPassService.Tier>, SeasonPassService.Progress, (long? Price, Func<Task<List<GiftPackageEntity>>> Hand)?> offer)
    {
        if (req is null) return BadRequest("missing body");
        var pid = Me;
        var tiers = await seasons.TiersAsync(req.StorefrontType);

        // As in BuyItem: two of these at once wait for each other here.
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.CurrencyBalances.Where(c => c.PlayerId == pid && c.CurrencyType == req.CurrencyType)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.UpdatedAt, DateTime.UtcNow));
        var balance = await level.GetBalanceAsync(pid, req.CurrencyType);
        if (offer(tiers, await seasons.ProgressAsync(pid, req.StorefrontType)) is not ({ } listed, var hand))
            return Ok(Refused(balance, req.CurrencyType, PurchaseResult.NotAvailable));
        var price = RecRoomPlus.PriceFor(listed, req.CurrencyType);
        if (req.RequestedPrice is { } shown && shown < price)
            return Ok(Refused(balance, req.CurrencyType, PurchaseResult.PriceChanged));
        if (balance < price) return Ok(Refused(balance, req.CurrencyType, PurchaseResult.NotEnoughCredit));

        var newBalance = await level.GrantCurrencyAsync(pid, req.CurrencyType, -price, $"{reason}:{req.PurchasableItemId}");
        var boxes = await hand();
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        await PushPurchaseAsync(pid, req.CurrencyType, -price, newBalance);
        return Ok(BalanceUpdateResponse(newBalance, req.CurrencyType, boxes));
    }

    /// <summary>StorefrontBalancePurchase "62" is PurchaseBalanceModificationDTO
    /// {BalanceAddType, Delta, Balance, Platform, CurrencyType}; Balance is the
    /// absolute new balance, Delta only feeds the client's log.</summary>
    private Task PushPurchaseAsync(long pid, int currencyType, long delta, long balance) =>
        notifications.NotifyAsync(pid, PushNotificationId.StorefrontBalancePurchase, new
        {
            BalanceAddType = 0,
            Delta = (int)delta,
            Balance = balance,
            Platform = 0,
            CurrencyType = currencyType,
        });

    /// <summary>GET <c>api/storefronts/v1/buyRoomKey</c> — purchase a
    /// persisted room key. The 2020.12 client sends roomKeyId and the
    /// price it displayed so we reject stale-price purchases.</summary>
    [HttpGet("api/storefronts/v1/buyRoomKey")]
    public async Task<IActionResult> BuyRoomKey(
        [FromQuery] long roomKeyId,
        [FromQuery] int requestedPrice)
    {
        var pid = Me;
        var key = await db.RoomKeys.FirstOrDefaultAsync(k => k.Id == roomKeyId && !k.IsDeleted);
        if (key is null)
            return Ok(RoomKeyPurchaseResponse(RoomKeyStatus.DoesNotExist, null, await level.GetBalanceAsync(pid, 2)));
        if (key.CreatorPlayerId == pid)
            return Ok(RoomKeyPurchaseResponse(RoomKeyStatus.PlayerAlreadyOwns, key, await level.GetBalanceAsync(pid, 2)));
        // A key priced in a room currency can't be had for the same number of
        // tokens; it goes through PurchaseRoomKeyWithCurrency.
        if (key.PurchaseCurrencyId is not null
            || await earnings.PriceForAsync(key.RoomId, pid, key.Price, requestedPrice) is not long toPay)
            return Ok(RoomKeyPurchaseResponse(RoomKeyStatus.InvalidParameters, key, await level.GetBalanceAsync(pid, 2)));

        var existing = await db.RoomKeyPurchases
            .FirstOrDefaultAsync(p => p.RoomKeyId == key.Id && p.PlayerId == pid);
        if (existing is not null)
            return Ok(RoomKeyPurchaseResponse(RoomKeyStatus.PlayerAlreadyOwns, key, await level.GetBalanceAsync(pid, 2)));

        var balance = await level.GetBalanceAsync(pid, 2);
        if (balance < toPay)
            return Ok(RoomKeyPurchaseResponse(RoomKeyStatus.PurchaseFailed, key, balance));

        var newBalance = await level.GrantCurrencyAsync(pid, 2, -toPay, $"buyRoomKey:{key.Id}");
        db.RoomKeyPurchases.Add(new RoomKeyPurchaseEntity
        {
            RoomKeyId = key.Id,
            PlayerId = pid,
            PaidPrice = (int)toPay,
        });
        await db.SaveChangesAsync();

        await earnings.PayOutAsync(key.RoomId, toPay, $"sellRoomKey:{key.Id}");

        return Ok(RoomKeyPurchaseResponse(RoomKeyStatus.Success, key, newBalance));
    }

    public sealed class PurchaseRoomKeyWithCurrencyRequest
    {
        public long RoomKeyId { get; set; }
        public long RequestedPrice { get; set; }
        public Guid RequestedPurchaseCurrencyId { get; set; }
    }

    /// <summary>POST <c>api/storefronts/v1/PurchaseRoomKeyWithCurrency</c> —
    /// buying a room key with a ROOM currency instead of tokens.
    ///
    /// This was only registered as a <c>[HttpGet]</c> alias of BuyRoomKey, so
    /// every attempt 405'd. The 2023-03-21 client issues it with verb 2 (POST —
    /// <c>RecNet.Runtime/DCFKEFHJAGC.txt:7426</c>) and three form fields,
    /// <c>RoomKeyId</c> (Int64, :7439), <c>RequestedPrice</c> (Int64, :7451) and
    /// <c>RequestedPurchaseCurrencyId</c> (Guid, :7464); the DTO signature is
    /// <c>INBGDNMFJBP(Int64, Int64, Guid)</c> at :7206.
    ///
    /// The response is <c>RoomKeyPurchaseWithCurrencyResponseDTO</c>, whose
    /// generated contract has exactly two members — <c>Balance</c> and
    /// <c>RoomKeyResponse</c> (<c>RecNet.Runtime/EDMKBBPGJAB.txt:203/222</c>) —
    /// where Balance is the ROOM-currency balance row
    /// {AccountId, CurrencyId, Balance, ModifiedAt}
    /// (<c>RecNet.Runtime/DPNLANKOHON.txt:331-414</c>), NOT the token
    /// BalanceUpdateResponse that the GET alias returned.</summary>
    [HttpPost("api/storefronts/v1/PurchaseRoomKeyWithCurrency")]
    public async Task<IActionResult> PurchaseRoomKeyWithCurrency(
        [ModelBinder(typeof(DorkNet.Server.Binding.FormOrJsonModelBinder))]
        PurchaseRoomKeyWithCurrencyRequest req)
    {
        var pid = Me;
        var currency = await db.RoomCurrencies.FirstOrDefaultAsync(
            c => c.PublicId == req.RequestedPurchaseCurrencyId && !c.IsDeleted);
        var key = await db.RoomKeys.FirstOrDefaultAsync(
            k => k.Id == req.RoomKeyId && !k.IsDeleted);

        RoomCurrencyBalanceEntity? row = null;
        if (currency is not null)
        {
            var currencyRowId = currency.Id;
            row = await db.RoomCurrencyBalances.FirstOrDefaultAsync(
                b => b.PlayerId == pid && b.RoomCurrencyId == currencyRowId);
        }

        if (currency is null)
            return Ok(RoomKeyCurrencyPurchaseResponse(
                RoomKeyStatus.InvalidParameters, key, pid, req.RequestedPurchaseCurrencyId, null));
        if (key is null)
            return Ok(RoomKeyCurrencyPurchaseResponse(
                RoomKeyStatus.DoesNotExist, null, pid, currency.PublicId, row));
        if (key.CreatorPlayerId == pid)
            return Ok(RoomKeyCurrencyPurchaseResponse(
                RoomKeyStatus.PlayerAlreadyOwns, key, pid, currency.PublicId, row));
        var roomKeyRowId = key.Id;
        if (await db.RoomKeyPurchases.AnyAsync(p => p.RoomKeyId == roomKeyRowId && p.PlayerId == pid))
            return Ok(RoomKeyCurrencyPurchaseResponse(
                RoomKeyStatus.PlayerAlreadyOwns, key, pid, currency.PublicId, row));
        // The buyer names the currency, so check it is the one the key is
        // priced in: anyone can mint a currency of their own.
        if (key.PurchaseCurrencyId != currency.PublicId
            || await earnings.PriceForAsync(key.RoomId, pid, key.Price, req.RequestedPrice) is not long toPay)
            return Ok(RoomKeyCurrencyPurchaseResponse(
                RoomKeyStatus.InvalidParameters, key, pid, currency.PublicId, row));

        var balance = row?.Balance ?? 0;
        if (balance < toPay)
            return Ok(RoomKeyCurrencyPurchaseResponse(
                RoomKeyStatus.PurchaseFailed, key, pid, currency.PublicId, row));

        if (row is null)
        {
            row = new RoomCurrencyBalanceEntity
            {
                PlayerId = pid,
                RoomCurrencyId = currency.Id,
                Balance = 0,
            };
            db.RoomCurrencyBalances.Add(row);
        }
        row.Balance = Math.Max(0, row.Balance - toPay);
        row.UpdatedAt = DateTime.UtcNow;
        db.RoomKeyPurchases.Add(new RoomKeyPurchaseEntity
        {
            RoomKeyId = key.Id,
            PlayerId = pid,
            PaidPrice = (int)toPay,
        });
        await db.SaveChangesAsync();

        return Ok(RoomKeyCurrencyPurchaseResponse(
            RoomKeyStatus.Success, key, pid, currency.PublicId, row));
    }

    /// <summary>GET <c>api/storefronts/v2/buyInvention</c> — MakerPen store
    /// purchase of a paid invention. Verb is 0/GET
    /// (<c>RecNet.Runtime/DCFKEFHJAGC.txt:6772</c>) with query fields
    /// <c>inventionId</c> (Int64, :6785) and <c>requestedPrice</c> (Int32,
    /// :6797) — the latter was being ignored.
    ///
    /// The response type is <c>InventionPurchaseResponseDTO</c>, whose contract
    /// is {<c>InventionResponse</c>, <c>BalanceUpdateResponse</c>}
    /// (<c>RecNet.Runtime/MAHHAAEGEEP.txt:215/242</c>). The handler used to
    /// return the bare token-balance wrapper, so <c>InventionResponse</c> was
    /// absent and the client got Status/Invention/InventionVersion = null —
    /// it could never confirm the purchase or spawn what it just bought.
    /// InventionResponse itself is {Status, Invention, InventionVersion}
    /// (<c>RecNet.Runtime/GMBGBPNMGBA.txt:255/274/290</c>) — the same triple
    /// InventionsController already returns from addversion.</summary>
    [HttpGet("api/storefronts/v2/buyInvention")]
    [HttpPost("api/storefronts/v2/buyInvention")]
    public async Task<IActionResult> BuyInvention(
        [FromQuery] long inventionId,
        [FromQuery] long? requestedPrice = null)
    {
        const int currencyType = Tokens;
        var pid = Me;
        // Two clicks wait for each other here, so the second one sees that
        // it is paid for already.
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.CurrencyBalances.Where(c => c.PlayerId == pid && c.CurrencyType == currencyType)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.UpdatedAt, DateTime.UtcNow));
        var balance = await level.GetBalanceAsync(pid, currencyType);
        var inv = await db.Inventions.FirstOrDefaultAsync(i => i.Id == inventionId && !i.IsDeleted);
        var owned = inv is not null && await db.OwnsInventionAsync(pid, inv);
        if (inv is null || !(inv.IsPublished || owned))
            return Ok(InventionPurchaseResponse(
                InventionStatusDoesNotExist, null, null, balance, currencyType));

        var version = await db.InventionVersions
            .Where(v => v.InventionId == inv.Id)
            .OrderByDescending(v => v.VersionNumber)
            .FirstOrDefaultAsync();
        var price = Math.Max(0, inv.Price);

        if (owned)
        {
            // Deliberately Success rather than PlayerAlreadyOwns (=19): the
            // MakerPen re-issues this call on every spawn of a paid creation,
            // and a non-zero status blocks the spawn.
            return Ok(InventionPurchaseResponse(
                InventionStatusSuccess, inv, version, balance, currencyType));
        }

        // Stale-price guard — the MakerPen tile sends the price it rendered.
        if (requestedPrice is long asked && asked != price)
            return Ok(InventionPurchaseResponse(
                InventionStatusInvalidParameters, inv, version, balance, currencyType));

        if (balance < price)
            return Ok(InventionPurchaseResponse(
                InventionStatusPurchaseFailed, inv, version, balance, currencyType));

        var newBalance = price == 0
            ? balance
            : await level.GrantCurrencyAsync(pid, currencyType, -price, $"buyInvention:{inv.Id}");
        db.ObjectiveProgress.Add(InventionOwnership.Bought(pid, inv.Id));
        await db.SaveChangesAsync();

        if (price > 0)
            await level.GrantCurrencyAsync(inv.CreatorPlayerId, currencyType, price,
                $"sellInvention:{inv.Id}");
        await tx.CommitAsync();

        return Ok(InventionPurchaseResponse(
            InventionStatusSuccess, inv, version, newBalance, currencyType));
    }

    /// <summary>Body of <c>buyForFreeGiftButton</c>. Unlike its siblings this
    /// route does NOT use form fields: the client serialises a
    /// <c>RequestPurchaseForFreeGiftButtonDTO</c> and posts it as the whole
    /// body (<c>RecNet.Runtime/DCFKEFHJAGC.txt:5910-5924</c>, verb 2 at :5912).
    /// Field offsets +16/+24/+40/+44/+48 in
    /// <c>DCFKEFHJAGC_NestedType_RequestPurchaseForFreeGiftButtonDTO.txt</c>,
    /// wire keys PurchasableItemId / CouponConsumablePlayerMappingId / Count /
    /// CreatorPlayerId / RequestedPrice in <c>RecNet.Runtime/IAPMDDFENDD.txt:395-502</c>.
    /// </summary>
    public sealed class FreeGiftButtonRequest
    {
        public int PurchasableItemId { get; set; }
        public long? CouponConsumablePlayerMappingId { get; set; }
        public int Count { get; set; } = 1;
        public int CreatorPlayerId { get; set; }
        public long? RequestedPrice { get; set; }
    }

    /// <summary>POST <c>api/storefronts/v1/buyForFreeGiftButton</c> — a room
    /// creator (or a co-owner) fills the Free Gift Buttons of
    /// <c>CreatorPlayerId</c>. The caller pays <c>Count</c> times the shop
    /// price; <c>RequestedPrice</c> is that total as the dialog showed it.
    /// Visitors take from the stock with <c>api/consumables/v1/transfer</c>.
    ///
    /// The value is the plain <c>BalanceResponseDTO</c>
    /// (<c>DCFKEFHJAGC.txt:6008/6055</c>) whose contract is exactly
    /// {Balance, CurrencyType, Platform} — <c>RecNet.Runtime/PECGEJAAMHB.txt:255/274/298</c>.</summary>
    [HttpPost("api/storefronts/v1/buyForFreeGiftButton")]
    [RecNetEnvelope(Noun = "item")]
    public async Task<IActionResult> BuyForFreeGiftButton(
        [ModelBinder(typeof(DorkNet.Server.Binding.FormOrJsonModelBinder))]
        FreeGiftButtonRequest req)
    {
        const int maxAtOnce = 1000;
        var pid = Me;
        var item = await db.StoreItems.FirstOrDefaultAsync(s => s.Id == req.PurchasableItemId && s.IsActive);
        // Only food and potions: a hair dye or a shirt can't be taken twice.
        if (item is null || item.AvailableUntil <= DateTime.UtcNow || item.CurrencyType != Tokens
            || !StoreService.TryGetConsumableItemDesc(item.Slug, out _) || StoreService.TryGetHairDyePayload(item.Slug, out _)
            || !await db.Players.AnyAsync(p => p.Id == req.CreatorPlayerId))
            return NotFound();
        if (req.Count is < 1 or > maxAtOnce) return BadRequest(new { Error = "invalid_count" });

        // As in BuyItem: two of these at once wait for each other here.
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.CurrencyBalances.Where(c => c.PlayerId == pid && c.CurrencyType == Tokens)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.UpdatedAt, DateTime.UtcNow));
        var price = RecRoomPlus.PriceFor(item.Price, Tokens) * req.Count;
        if (req.RequestedPrice is { } shown && shown < price) return Conflict(new { Error = "price_changed" });
        var balance = await level.GetBalanceAsync(pid, Tokens);
        if (balance < price) return Conflict(new { Error = "insufficient_funds" });

        var added = await db.FreeGiftStock.Where(s => s.PlayerId == req.CreatorPlayerId && s.ItemSlug == item.Slug)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.Quantity, s => s.Quantity + req.Count));
        if (added == 0)
        {
            db.FreeGiftStock.Add(new FreeGiftStockEntity { PlayerId = req.CreatorPlayerId, ItemSlug = item.Slug, Quantity = req.Count });
            await db.SaveChangesAsync();
        }
        var newBalance = await level.GrantCurrencyAsync(pid, Tokens, -price, $"freeGiftButton:{item.Slug}");
        await tx.CommitAsync();
        return Ok(BalanceResponse(newBalance, Tokens));
    }

    /// <summary>Form body of <c>buyProgressionEventXpBoost</c>, verified at
    /// <c>RecNet.Runtime/DCFKEFHJAGC.txt:12431</c> (progressionEventId, Int64),
    /// :12444 (purchasableXpBoostId, Guid), :12456 (requestedPrice, Int32) and
    /// :12468 (expectedXp, Int32).</summary>
    public sealed class ProgressionEventXpBoostRequest
    {
        public long ProgressionEventId { get; set; }
        public Guid PurchasableXpBoostId { get; set; }
        public int RequestedPrice { get; set; }
        public int ExpectedXp { get; set; }
    }

    /// <summary>POST <c>api/storefronts/v1/buyProgressionEventXpBoost</c>.
    ///
    /// Two defects: the handler bound <c>[FromQuery] currencyType/price</c> so
    /// none of the four form fields arrived (nothing charged, no XP granted),
    /// and it reused the shared BalanceUpdateResponse whose
    /// <c>BalanceUpdates[].Data</c> is a LIST. This route's response is
    /// <c>BalanceUpdateResponseDTO`1&lt;PurchasedProgressionEventXpBoostDTO&gt;</c>
    /// (signature at <c>DCFKEFHJAGC.txt:12118</c>) and that family's inner Data
    /// is a SINGLE object — <c>get_Data</c> returns <c>DataTypeDTO</c>, not
    /// <c>List&lt;DataTypeDTO&gt;</c>, in
    /// <c>DCFKEFHJAGC_NestedType_BalanceUpdateResponseDTO`1_NestedType_DEJIAFEKFCK.txt:83</c>
    /// (contrast the Purchase* variant at
    /// <c>..._PurchaseBalanceUpdateResponseDTO`1_NestedType_PKKNEGNNABE.txt:83</c>,
    /// which IS a List). An array there makes the reader throw.
    /// The payload object is {Xp:Int32} — <c>RecNet.Runtime/NNEJHCKLOHL.txt:139</c>.</summary>
    [HttpPost("api/storefronts/v1/buyProgressionEventXpBoost")]
    [HttpGet("api/storefronts/v1/buyProgressionEventXpBoost")]
    public async Task<IActionResult> BuyProgressionEventXpBoost(
        [ModelBinder(typeof(DorkNet.Server.Binding.FormOrJsonModelBinder))]
        ProgressionEventXpBoostRequest req)
    {
        const int currencyType = Tokens;
        var pid = Me;
        // Price and XP come from the catalogue the sheet was built from. The
        // client's figures only tell us whether its sheet is out of date.
        var offer = ProgressionEventsController.BoostCatalogue(config, req.ProgressionEventId)
            .FirstOrDefault(b => b.Id == req.PurchasableXpBoostId);
        if (offer is null) return NotFound();
        if (await ProgressionEventsController.BoostIsCoolingDownAsync(db, pid, req.ProgressionEventId, offer))
            return Conflict(new { Error = "boost_on_cooldown" });
        var price = RecRoomPlus.PriceFor(offer.Cost, currencyType);
        if (req.RequestedPrice < price || req.ExpectedXp != offer.XpCap)
            return Conflict(new { Error = "price_changed" });
        var balance = await level.GetBalanceAsync(pid, currencyType);
        if (balance < price) return Conflict(new { Error = "insufficient_funds" });

        var newBalance = price == 0
            ? balance
            : await level.GrantCurrencyAsync(pid, currencyType, -price,
                $"progressionEventXpBoost:{req.ProgressionEventId}");

        var xp = offer.XpCap;
        if (xp > 0)
            await level.AwardXpAsync(pid, xp, $"progressionEventXpBoost:{req.ProgressionEventId}");

        // Upsert: (PlayerId, Key) is unique, and a boost can legitimately be
        // bought more than once — a blind Add threw
        // "UNIQUE constraint failed" and turned the second purchase into a 500
        // AFTER the currency had already been taken.
        var progressKey = ProgressionEventsController.BoostPurchaseKey(req.ProgressionEventId, offer.Id);
        var progress = await db.ObjectiveProgress
            .FirstOrDefaultAsync(o => o.PlayerId == pid && o.Key == progressKey);
        if (progress is null)
        {
            db.ObjectiveProgress.Add(new ObjectiveProgressEntity
            {
                PlayerId = pid,
                Key = progressKey,
                IsCompleted = true,
                ClearedAt = DateTime.UtcNow,
            });
        }
        else
        {
            progress.IsCompleted = true;
            progress.ClearedAt = DateTime.UtcNow;
        }
        await db.SaveChangesAsync();

        return Ok(XpBoostResponse(newBalance, currencyType, xp));
    }

    /// <summary>Form body of <c>buyPurchaseReminder</c>, verified at
    /// <c>RecNet.Runtime/DCFKEFHJAGC.txt:10203</c> (purchaseReminderId, Int32)
    /// and :10215 (requestedPrice, Int64).</summary>
    public sealed class PurchaseReminderRequest
    {
        public int PurchaseReminderId { get; set; }
        public long RequestedPrice { get; set; }
    }

    /// <summary>POST <c>api/storefronts/v1/buyPurchaseReminder</c> — buying the
    /// item a "you were looking at this" reminder popup advertises.
    ///
    /// Was a stub returning <c>{Success:true}</c>; the client deserialises
    /// <c>JNPGKDJJPPM</c> = {Balance:Int64, CurrencyType, BalanceType, Data:
    /// List&lt;GiftPackage&gt;} (signature at <c>DCFKEFHJAGC.txt:9928</c>, keys at
    /// <c>RecNet.Runtime/OLIHBGPDPHF.txt:319/338/362/386</c>), so every field
    /// defaulted and the wallet read 0. Note this DTO really does spell its
    /// third member <c>BalanceType</c>, unlike the BalanceUpdateResponse family
    /// which renames the same property to <c>Platform</c>.
    ///
    /// There is no reminder catalogue on a private server — the offer feed
    /// (<c>reminder/currentTokenBundles/v2</c>) is genuinely empty — so the
    /// reminder id is resolved as the StoreItems row it points at. Unknown ids
    /// charge nothing and are refused.</summary>
    [HttpPost("api/storefronts/v1/buyPurchaseReminder")]
    [HttpGet("api/storefronts/v1/buyPurchaseReminder")]
    [RecNetEnvelope(Noun = "item")]
    public async Task<IActionResult> BuyPurchaseReminder(
        [ModelBinder(typeof(DorkNet.Server.Binding.FormOrJsonModelBinder))]
        PurchaseReminderRequest req)
    {
        const int currencyType = Tokens;
        var pid = Me;
        var balance = await level.GetBalanceAsync(pid, currencyType);
        var item = await db.StoreItems
            .FirstOrDefaultAsync(s => s.Id == req.PurchaseReminderId && s.IsActive && s.CurrencyType == Tokens);
        if (item is null) return NotFound();
        // Stale-price guard; 0 means the popup didn't quote a price.
        if (req.RequestedPrice > 0 && req.RequestedPrice != item.Price)
            return Conflict(new { Error = "price_changed" });
        if (await store.HasOrAwaitsAsync(pid, item))
            return Conflict(new { Error = "already_owned" });
        if (balance < item.Price)
            return Conflict(new { Error = "insufficient_funds" });

        var newBalance = item.Price == 0
            ? balance
            : await level.GrantCurrencyAsync(pid, currencyType, -item.Price,
                $"buyPurchaseReminder:{item.Slug}");
        var gift = StoreService.BoxWith(item, pid); // as in BuyItem
        db.GiftPackages.Add(gift);

        // Upsert: (PlayerId, Key) is unique and the same reminder can be
        // bought again — a blind Add threw "UNIQUE constraint failed" and
        // turned the second purchase into a 500 AFTER the currency had
        // already been taken and the gift saved.
        var progressKey = $"purchaseReminder:{req.PurchaseReminderId}";
        var progress = await db.ObjectiveProgress
            .FirstOrDefaultAsync(o => o.PlayerId == pid && o.Key == progressKey);
        if (progress is null)
        {
            db.ObjectiveProgress.Add(new ObjectiveProgressEntity
            {
                PlayerId = pid,
                Key = progressKey,
                IsCompleted = true,
                ClearedAt = DateTime.UtcNow,
            });
        }
        else
        {
            progress.IsCompleted = true;
            progress.ClearedAt = DateTime.UtcNow;
        }
        await db.SaveChangesAsync();

        return Ok(PurchaseReminderResponse(newBalance, currencyType, gift));
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    private static object BalanceUpdateResponse(long balance, int currencyType,
        IEnumerable<GiftPackageEntity>? boxes = null, PurchaseResult result = PurchaseResult.Ok)
    {
        // PurchaseBalanceUpdateResponseDTO<GiftPackage> wire shape, verified
        // against Cpp2IL_ISIL/.../RecNet/Avatars_NestedType_GiftPackage.txt:
        //
        //   PurchaseBalanceUpdateResponseDTO EXTENDS BalanceResponseDTO,
        //   so the watch first runs BalanceResponseDTO.Deserialize which
        //   does Util.GetKey<long>("Balance") / GetKey<int>("CurrencyType")
        //   / GetKey<int>("BalanceType") — REQUIRED, KeyNotFoundException
        //   on miss. Mirror the trio on the OUTER object.
        //
        //   Then it reads BalanceUpdates: List<BalanceUpdateDTO<GiftPackage>>.
        //   Each inner BalanceUpdateDTO has UpdateResponse + Data, where
        //   Data is List<GiftPackage>. GiftPackage.Deserialize REQUIRES:
        //     "Id" (long)         | Util.GetKey
        //     "Platform" (int)    | Util.GetKey
        //     "Xp" (int)          | Util.GetKey
        //     "Level" (int)       | Util.GetKey
        //     "GiftRarity" (int)  | Util.GetKey
        //     "GiftContext" (int) | Util.GetKey
        //   Plus optional FromPlayerId / AvatarItemType / AvatarItemDesc /
        //   ConsumableItemDesc / EquipmentPrefabName / EquipmentModificationGuid /
        //   CurrencyType / Currency / Message.
        //
        // The game follows up with POST /api/avatar/v2/gifts/consume/ and the
        // box's Id, so <paramref name="boxes"/> have to be saved already.
        return new
        {
            // BalanceResponseDTO required trio.
            Balance = balance,
            CurrencyType = currencyType,
            // The 2023-03-21 build renames the base DTO's third member to
            // "Platform" on the whole BalanceUpdateResponse family — its
            // generated contract table lists exactly BalanceUpdates / Balance /
            // CurrencyType / Platform and has NO "BalanceType"
            // (RecNet.Runtime/KILGEFOENFN.txt:319/346/362/386, identical in
            // BBEFAELEANL/IBAPHBCOBHL/ALGKCAKCFAJ/AIEJFLGKIGN). Emitting only
            // BalanceType left Platform defaulted to 0 on the client. Both are
            // shipped: the 2020.12 watch reads BalanceType and unknown members
            // are ignored on both readers.
            Platform = 0,
            BalanceType = 0,
            // PurchaseBalanceUpdateResponseDTO.BalanceUpdates =
            // List<BalanceUpdateDTO<GiftPackage>>. Note the Data member here is
            // a LIST (…_PurchaseBalanceUpdateResponseDTO`1_NestedType_PKKNEGNNABE.txt:83)
            // — the plain BalanceUpdateResponseDTO family uses a single object.
            BalanceUpdates = new[]
            {
                new
                {
                    UpdateResponse = (int)result,
                    Data           = (boxes ?? []).SelectMany(Wire),
                },
            },
        };
    }

    /// <summary>The box as <c>GET api/avatar/v2/gifts</c> lists it (client type
    /// <c>FFFIMAGLKEG/FHMABOHAEED</c>), in the list the answers want.</summary>
    private static object[] Wire(GiftPackageEntity? box) =>
        box is null ? [] : [DorkNet.Server.Controllers.API.Avatar.V2.AvatarGiftsController.ToWire(box)];

    /// <summary>Bare <c>BalanceResponseDTO</c> — {Balance, CurrencyType,
    /// Platform} and nothing else, per the generated contract at
    /// <c>RecNet.Runtime/PECGEJAAMHB.txt:255/274/298</c>. BalanceType is kept
    /// alongside Platform for the 2020.12 watch, which reads that spelling.
    /// </summary>
    private static object BalanceResponse(long balance, int currencyType) => new
    {
        Balance = balance,
        CurrencyType = currencyType,
        Platform = 0,
        BalanceType = 0,
    };

    /// <summary><c>BalanceUpdateResponseDTO`1&lt;PurchasedProgressionEventXpBoostDTO&gt;</c>.
    /// Data is a SINGLE object here, not a list — see the BuyProgressionEventXpBoost
    /// remarks for the ISIL citation.</summary>
    private static object XpBoostResponse(long balance, int currencyType, int xp) => new
    {
        Balance = balance,
        CurrencyType = currencyType,
        Platform = 0,
        BalanceType = 0,
        BalanceUpdates = new[]
        {
            new
            {
                UpdateResponse = 0, // UpdateResponseTypes.Success
                Data = new { Xp = xp },
            },
        },
    };

    /// <summary><c>JNPGKDJJPPM</c> — the buyPurchaseReminder response.
    /// {Balance, CurrencyType, BalanceType, Data:List&lt;GiftPackage&gt;}
    /// (<c>RecNet.Runtime/OLIHBGPDPHF.txt:319/338/362/386</c>). "Platform" is
    /// emitted as an inert alias because this one DTO is the odd one out that
    /// really does use "BalanceType".</summary>
    private static object PurchaseReminderResponse(long balance, int currencyType,
        GiftPackageEntity box) => new
    {
        Balance = balance,
        CurrencyType = currencyType,
        BalanceType = 0,
        Platform = 0,
        Data = Wire(box),
    };

    // InventionResponse.Status values, from the name-preserved enum
    // ENOCILAAKGN in the 2023.06.21 dump
    // (Recnet-old/dist/RecRoom-2023.06.21-steam/il2cppdump/dump.cs:1268793-1268840).
    private const int InventionStatusSuccess = 0;
    private const int InventionStatusInvalidParameters = 1;
    private const int InventionStatusDoesNotExist = 7;
    private const int InventionStatusPurchaseFailed = 30;

    private static object InventionPurchaseResponse(int status,
        InventionEntity? inv, InventionVersionEntity? version,
        long balance, int currencyType)
    {
        object? inventionWire = inv is null ? null : InventionWire(inv);
        object? versionWire = version is null ? null : InventionVersionWire(version);
        return new
        {
            InventionResponse = new
            {
                Status = status,
                Invention = inventionWire,
                InventionVersion = versionWire,
            },
            // InventionPurchaseResponseDTO/EPFIAEMPKJK is
            // BalanceUpdateResponseDTO`1<Invention> — it extends
            // BalanceResponseDTO (BalanceUpdates at +32) and its inner Data is
            // an Invention, not a balance delta, so the list is left empty and
            // the client takes the balance off the outer trio.
            BalanceUpdateResponse = new
            {
                Balance = balance,
                CurrencyType = currencyType,
                Platform = 0,
                BalanceType = 0,
                BalanceUpdates = Array.Empty<object>(),
            },
        };
    }

    /// <summary>Local copy of InventionsController's invention wire shape —
    /// that builder is private to its own controller, and the buyInvention
    /// response has to carry the same object. Keep the two in sync; the field
    /// list is documented there (RecNet.Runtime/IOEPPCKGBFL.txt:1447-1939 is the
    /// 2023-03-21 key table).</summary>
    private static object InventionWire(InventionEntity i) => new
    {
        InventionId = i.Id,
        ReplicationId = string.IsNullOrEmpty(i.ReplicationId)
            ? Guid.Empty.ToString("D") : i.ReplicationId,
        CreatorPlayerId = (int)i.CreatorPlayerId,
        i.Name,
        i.Description,
        i.ImageName,
        i.CurrentVersionNumber,
        i.IsPublished,
        AllowTrial = true,
        ModifiedAt = i.UpdatedAt,
        i.CreatedAt,
        i.FirstPublishedAt,
        i.CreationRoomId,
        i.NumPlayersHaveUsedInRoom,
        NumDownloads = i.SpawnCount,
        i.CheerCount,
        i.CreatorPermission,
        i.GeneralPermission,
        IsAGInvention = i.IsAgInvention,
        Accessibility = i.Accessibility ?? (i.IsPublished ? 1 : 0),
        IsCertifiedInvention = false,
        i.Price,
        HideFromPlayer = false,
    };

    /// <summary>Local copy of InventionsController's version wire shape.
    /// The 2023-03-21 reader also looks for ChipsCost, CloudVariablesCost and
    /// BlobHash (RecNet.Runtime/OLPHKLCPFEF.txt:786/810/858); none has a column
    /// on InventionVersionEntity, so they are omitted rather than emitted as
    /// permanent zeros/nulls.</summary>
    private static object InventionVersionWire(InventionVersionEntity v) => new
    {
        v.InventionId,
        ReplicationId = string.IsNullOrEmpty(v.ReplicationId)
            ? Guid.Empty.ToString("D") : v.ReplicationId,
        v.VersionNumber,
        v.InstantiationCost,
        v.LightsCost,
        v.BlobName,
    };

    private static object RoomKeyPurchaseResponse(RoomKeyStatus status, RoomKeyEntity? key, long balance) => new
    {
        RoomKeyResponse = RoomKeysController.RoomKeyResponse(status, key),
        BalanceUpdateResponse = new
        {
            Balance = balance,
            CurrencyType = 2,
            Platform = 0,
            BalanceType = 0,
            BalanceUpdates = Array.Empty<object>(),
        },
    };

    /// <summary><c>RoomKeyPurchaseWithCurrencyResponseDTO</c> — {Balance,
    /// RoomKeyResponse} where Balance is the ROOM-currency balance row
    /// (<c>RecNet.Runtime/EDMKBBPGJAB.txt:203/222</c>, member shape at
    /// <c>DPNLANKOHON.txt:331-414</c>), matching what
    /// RoomCurrenciesController already emits for the same row.</summary>
    private static object RoomKeyCurrencyPurchaseResponse(
        RoomKeyStatus status, RoomKeyEntity? key, long playerId, Guid currencyId,
        RoomCurrencyBalanceEntity? row) => new
    {
        Balance = new
        {
            AccountId = (int)playerId,
            CurrencyId = currencyId,
            Balance = row?.Balance ?? 0L,
            ModifiedAt = row is null
                ? DateTime.UtcNow
                : DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc),
        },
        RoomKeyResponse = RoomKeysController.RoomKeyResponse(status, key),
    };
}
