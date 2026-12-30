using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using DorkNet.Server.Auth;
using DorkNet.Server.Binding;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;

namespace DorkNet.Server.Controllers.API.GameRewards;

/// <summary>
/// api.rec.net/api/gamerewards/v1/* — the post-activity "choose 1 of 3"
/// item reward the client's <c>RewardManager</c> shows after a Stunt
/// Runner run (RewardType <c>PostGameActivity=2</c>) or an RRO quest
/// (<c>PostQuestActivity=3</c>). The client POSTs <c>/request</c> with a
/// rewardType + giftContext (no score/rank on the wire — the rank scales
/// the separate <b>currency</b> reward, which arrives via
/// <c>storefronts/v2/balance</c> as a rank-derived multiplier that
/// <see cref="Store.StorefrontsController.ModifyBalance"/> honours), which
/// answers with a <c>RewardSelectionReceived</c> push, and picks one via
/// <c>/select</c>. It reads <c>/pending</c> only when it starts.
///
/// Each of GiftDrop1/2/3 is a real store item built through
/// <see cref="StoreService.BuildGiftDrop"/> — the SAME wire-verified
/// EFFIEFEFHHB shape the storefront uses (notably AvatarItemId is an
/// Int32), so the strict 2023 reader doesn't reject the selection. On
/// <c>/select</c> the chosen item arrives as a gift box.
/// </summary>
[ApiController]
[Authorize]
public class GameRewardsController(DorkNetDbContext db, LevelService level, StoreService store, GameRewardLimit limit,
    NotificationService notifications) : ControllerBase
{
    private long Me => this.RequireCurrentPlayerId();

    private const int OfferCount = 3;

    [HttpGet("api/gamerewards/v1/pending")]
    public async Task<IActionResult> Pending()
    {
        var pid = Me;
        var rows = await db.GameRewardSelections
            .Where(r => r.PlayerId == pid && r.SelectedAt == null)
            .OrderBy(r => r.CreatedAt)
            .Take(20)
            .ToListAsync();
        var items = await LoadOfferedItemsAsync(rows);
        return Ok(rows.Select(r => ToWire(r, items)));
    }

    [HttpPost("api/gamerewards/v1/request")]
    [Consumes("application/json", "application/x-www-form-urlencoded", "multipart/form-data")]
    public async Task<IActionResult> RequestReward()
    {
        var req = await ReadRewardRequestAsync();
        var pid = Me;
        if (!limit.Allows(pid)) return RecNetResults.Fail("You have had enough rewards for now.");
        var row = new GameRewardSelectionEntity
        {
            PlayerId = pid,
            RewardType = req.RewardType,
            GiftContext = req.GiftContext,
            Message = string.IsNullOrWhiteSpace(req.Message)
                ? "Choose a reward"
                : req.Message[..Math.Min(req.Message.Length, 256)],
        };
        db.GameRewardSelections.Add(row);
        await db.SaveChangesAsync();

        // Pick the three offered items now that the row has an id (used as
        // the deterministic seed) and persist them so /pending is stable
        // and /select grants exactly what was shown.
        var offered = await store.PickRewardItemsAsync(OfferCount, unchecked((int)row.Id), pid);
        if (offered.Count > 0) row.Offer1ItemId = offered[0].Id;
        if (offered.Count > 1) row.Offer2ItemId = offered[1].Id;
        if (offered.Count > 2) row.Offer3ItemId = offered[2].Id;
        await db.SaveChangesAsync();
        await notifications.NotifyTypedAsync(pid, "RewardSelectionReceived",
            ToWire(row, offered.ToDictionary(i => i.Id)));
        return Ok(new { Success = true, Error = string.Empty });
    }

    [HttpPost("api/gamerewards/v1/select")]
    [Consumes("application/json", "application/x-www-form-urlencoded", "multipart/form-data")]
    public async Task<IActionResult> SelectReward()
    {
        var req = await ReadRewardSelectAsync();
        var pid = Me;
        var row = await db.GameRewardSelections
            .FirstOrDefaultAsync(r => r.Id == req.RewardSelectionId && r.PlayerId == pid && r.SelectedAt == null);
        if (row is null) return Ok(new { Success = false, Error = "reward_not_found" });

        // Map the client's chosen GiftDropId back to one of the offered
        // store items. The GiftDropId is the item's PurchasableItemId.
        var offeredIds = new[] { row.Offer1ItemId, row.Offer2ItemId, row.Offer3ItemId }
            .Where(id => id > 0)
            .ToList();
        var items = await db.StoreItems.Where(i => offeredIds.Contains(i.Id)).ToListAsync();
        var chosen = items.FirstOrDefault(i => StoreService.PurchasableItemIdFor(i) == req.GiftDropId)
                     ?? items.FirstOrDefault();

        // The game ignores the answer, so the item comes as a gift box: that
        // is what makes it show up without a restart.
        GiftPackageEntity? box = null;
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            var (now, giftDropId, itemId) = (DateTime.UtcNow, req.GiftDropId, chosen?.Id ?? 0);
            var claimed = await db.GameRewardSelections
                .Where(r => r.Id == row.Id && r.SelectedAt == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.SelectedAt, now)
                    .SetProperty(r => r.SelectedGiftDropId, giftDropId)
                    .SetProperty(r => r.GrantedItemId, itemId));
            if (claimed == 0) return Ok(new { Success = false, Error = "reward_not_found" });
            if (chosen is not null)
            {
                box = StoreService.BoxWith(chosen, pid);
                box.GiftContext = row.GiftContext;
                box.GiftRarity = StoreService.RarityOf(chosen.Slug, chosen.Category);
                box.Message = $"Enjoy your new {chosen.DisplayName}!";
                db.GiftPackages.Add(box);
                await db.SaveChangesAsync();
            }
            await tx.CommitAsync();
        }
        if (box is not null) await notifications.GiftArrivedAsync(box);
        await level.AwardXpAsync(pid, 25, $"gameReward:{row.Id}");
        await db.SaveChangesAsync();
        return Ok(new { Success = true, Error = string.Empty });
    }

    private async Task<Dictionary<long, StoreItemEntity>> LoadOfferedItemsAsync(
        IEnumerable<GameRewardSelectionEntity> rows)
    {
        var ids = rows
            .SelectMany(r => new[] { r.Offer1ItemId, r.Offer2ItemId, r.Offer3ItemId })
            .Where(id => id > 0)
            .Distinct()
            .ToList();
        if (ids.Count == 0) return new();
        return await db.StoreItems
            .Where(i => ids.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id);
    }

    internal static object ToWire(GameRewardSelectionEntity row, IReadOnlyDictionary<long, StoreItemEntity> items) => new
    {
        RewardSelectionId = row.Id,
        row.Message,
        row.GiftContext,
        row.RewardType,
        GiftDrop1 = OfferDrop(row.Offer1ItemId, items),
        GiftDrop2 = OfferDrop(row.Offer2ItemId, items),
        GiftDrop3 = OfferDrop(row.Offer3ItemId, items),
        row.CreatedAt,
    };

    private static object? OfferDrop(long itemId, IReadOnlyDictionary<long, StoreItemEntity> items)
    {
        if (itemId <= 0 || !items.TryGetValue(itemId, out var item)) return null;
        return StoreService.BuildGiftDrop(item, StoreService.PurchasableItemIdFor(item));
    }

    private async Task<RewardRequest> ReadRewardRequestAsync()
    {
        if (Request.HasFormContentType)
        {
            var form = await Request.ReadFormAsync();
            return new RewardRequest
            {
                RewardType = WireEnum.Parse<WireGameRewardType>(form["rewardType"].FirstOrDefault()) ?? 0,
                GiftContext = WireEnum.Parse<WireGiftContext>(form["giftContext"].FirstOrDefault()) ?? 0,
                Message = form["Message"].FirstOrDefault() ?? form["message"].FirstOrDefault(),
            };
        }
        try
        {
            return await JsonSerializer.DeserializeAsync<RewardRequest>(
                Request.Body,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new RewardRequest();
        }
        catch (JsonException) { return new RewardRequest(); }
    }

    private async Task<RewardSelect> ReadRewardSelectAsync()
    {
        if (Request.HasFormContentType)
        {
            var form = await Request.ReadFormAsync();
            return new RewardSelect
            {
                RewardSelectionId = long.TryParse(form["rewardSelectionId"].FirstOrDefault(), out var id) ? id : 0,
                GiftDropId = int.TryParse(form["giftDropId"].FirstOrDefault(), out var giftDropId) ? giftDropId : 0,
            };
        }
        try
        {
            return await JsonSerializer.DeserializeAsync<RewardSelect>(
                Request.Body,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new RewardSelect();
        }
        catch (JsonException) { return new RewardSelect(); }
    }

    private sealed class RewardRequest
    {
        public int RewardType { get; set; }
        public int GiftContext { get; set; }
        public string? Message { get; set; }
    }

    private sealed class RewardSelect
    {
        public long RewardSelectionId { get; set; }
        public int GiftDropId { get; set; }
    }
}
