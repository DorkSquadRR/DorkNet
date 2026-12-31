using System.Text.Json;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Controllers.API.UgcPurchasables;

/// <summary>What a room can sell, as the one list the Maker Pen's Storefront
/// and store buttons are filled from: room keys, consumables, packs of a room
/// currency and custom shirts. Nothing is stored for it; every line comes from
/// the thing's own table.</summary>
[ApiController]
public class UgcPurchasablesController(DorkNetDbContext db) : ControllerBase
{
    /// <summary>The client's IPKFBOFLPAH.</summary>
    private enum ItemType
    {
        RoomKey = 0,
        RoomConsumable = 1,
        RoomCurrencyPurchaseOffer = 2,
        CustomAvatarItem = 3,
    }

    private const int MaxIds = 200;

    /// <summary>GET <c>api/ugcPurchasables/v1/items/room/{roomId}</c>, asked
    /// when somebody chooses the items of a Storefront. The shirts are the
    /// public ones of the room's owners.</summary>
    [HttpGet("api/ugcPurchasables/v1/items/room/{roomId:long}")]
    public async Task<IActionResult> ForRoom(long roomId)
    {
        var owners = db.Rooms.Where(r => r.Id == roomId).Select(r => r.CreatorPlayerId)
            .Union(db.RoomRoles
                .Where(r => r.RoomId == roomId && r.Accepted && r.Role == RoomRoleRules.StoredCoOwner)
                .Select(r => r.PlayerId));
        return Ok(await WireAsync(roomId,
            db.RoomKeys.Where(k => k.RoomId == roomId),
            db.RoomConsumables.Where(c => c.RoomId == roomId),
            db.RoomCurrencies.Where(c => c.RoomId == roomId)
                .Join(db.RoomCurrencyPurchaseOffers, c => c.Id, o => o.RoomCurrencyId, (c, o) => o),
            db.CustomAvatarItems.Where(i => i.IsPublic && owners.Contains(i.CreatorPlayerId))));
    }

    /// <summary>POST <c>api/ugcPurchasables/v1/items/bulk</c>
    /// <c>{RoomId, Ids:[{itemType, itemId}]}</c>, asked for the items the
    /// gadgets of the room show. What no longer exists is left out.</summary>
    [HttpPost("api/ugcPurchasables/v1/items/bulk")]
    public async Task<IActionResult> Bulk([FromBody] JsonElement body)
    {
        var (roomId, wanted) = Read(body);
        List<Guid> Ids(ItemType type) => wanted.Where(w => w.Type == type).Select(w => w.Id).ToList();
        var keys = Ids(ItemType.RoomKey).Select(id => id.ToString("D")).ToList();
        var consumables = Ids(ItemType.RoomConsumable);
        var offers = Ids(ItemType.RoomCurrencyPurchaseOffer);
        var shirts = Ids(ItemType.CustomAvatarItem);

        return Ok(await WireAsync(roomId,
            db.RoomKeys.Where(k => keys.Contains(k.ReplicationId)),
            db.RoomConsumables.Where(c => consumables.Contains(c.PublicId)),
            db.RoomCurrencyPurchaseOffers.Where(o => offers.Contains(o.PublicId)),
            db.CustomAvatarItems.Where(i => shirts.Contains(i.PublicId))));
    }

    private static (long RoomId, List<(ItemType Type, Guid Id)> Ids) Read(JsonElement body)
    {
        var ids = new List<(ItemType, Guid)>();
        if (body.ValueKind != JsonValueKind.Object) return (0, ids);
        if (body.TryGetProperty("Ids", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var entry in list.EnumerateArray())
                if (entry.ValueKind == JsonValueKind.Object
                    && entry.TryGetProperty("itemType", out var type) && type.TryGetInt32(out var number)
                    && entry.TryGetProperty("itemId", out var id) && id.ValueKind == JsonValueKind.String
                    && Guid.TryParse(id.GetString(), out var guid))
                    ids.Add(((ItemType)number, guid));
        var roomId = body.TryGetProperty("RoomId", out var room) && room.ValueKind == JsonValueKind.Number
            && room.TryGetInt64(out var value) ? value : 0;
        return (roomId, ids.Distinct().Take(MaxIds).ToList());
    }

    private async Task<List<object>> WireAsync(long roomId, IQueryable<RoomKeyEntity> keys,
        IQueryable<RoomConsumableEntity> consumables, IQueryable<RoomCurrencyPurchaseOfferEntity> offers,
        IQueryable<CustomAvatarItemEntity> shirts)
    {
        var lines = new List<object>();
        foreach (var key in await keys.Where(k => !k.IsDeleted).OrderBy(k => k.Id).ToListAsync())
            if (Guid.TryParse(key.ReplicationId, out var id))
                lines.Add(Wire(ItemType.RoomKey, id, key.Name, key.Description, key.ImageName, key.RoomId,
                    key.Price, key.PurchaseCurrencyId, key.CreatedAt, key.UpdatedAt));

        foreach (var item in await consumables.Where(c => !c.IsDeleted).OrderBy(c => c.Id).ToListAsync())
            lines.Add(Wire(ItemType.RoomConsumable, item.PublicId, item.Name, item.Description, item.ImageName,
                item.RoomId, item.Price, item.CurrencyId, item.CreatedAt, item.UpdatedAt));

        var packs = await offers.Where(o => !o.IsDeleted)
            .Join(db.RoomCurrencies.Where(c => !c.IsDeleted), o => o.RoomCurrencyId, c => c.Id, (Offer, Currency) => new { Offer, Currency })
            .OrderBy(p => p.Currency.Id).ThenBy(p => p.Offer.Order).ThenBy(p => p.Offer.Id).ToListAsync();
        foreach (var (offer, currency) in packs.Select(p => (p.Offer, p.Currency)))
        {
            // The game makes up a guid as the name of a pack.
            var name = string.IsNullOrWhiteSpace(offer.Name) || Guid.TryParse(offer.Name, out _)
                ? $"{offer.Amount} {currency.Name}" : offer.Name;
            lines.Add(Wire(ItemType.RoomCurrencyPurchaseOffer, offer.PublicId, name, currency.Description,
                currency.ImageName, currency.RoomId, offer.Price, null, offer.CreatedAt, offer.UpdatedAt));
        }

        // The client drops every line of another room (IPKHGLPIBBG.KMHIMHLKJAC),
        // so a shirt, which has no room, is given the one it is asked for.
        foreach (var shirt in await shirts.OrderByDescending(i => i.UpdatedAt).Take(MaxIds).ToListAsync())
            lines.Add(Wire(ItemType.CustomAvatarItem, shirt.PublicId, shirt.Name, shirt.Description, shirt.ImageName,
                roomId, shirt.Price, null, shirt.CreatedAt, shirt.UpdatedAt));
        return lines;
    }

    /// <summary>The ten keys of the client's GPJLHHEELMP (KFPHOKPEMOF).</summary>
    private static object Wire(ItemType type, Guid id, string name, string description, string imageName,
        long roomId, long price, Guid? currencyId, DateTime createdAt, DateTime modifiedAt) => new
    {
        ItemType = (int)type,
        ItemId = id,
        Name = name,
        Description = description,
        ImageName = imageName,
        RoomId = roomId,
        Price = price,
        PurchaseCurrencyId = currencyId,
        CreatedAt = createdAt,
        ModifiedAt = modifiedAt,
    };
}
