using DorkNet.Server.Auth;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Controllers.Admin;

/// <summary>
/// The admin Store page: the whole catalogue with what each row is to the
/// game (which item it is a colour of, whether the game can show it) and how
/// often it was bought, and one call that changes many rows together.
/// Creating, renaming and deleting a single row stay in
/// <see cref="AdminController"/>.
/// </summary>
[ApiController]
[Route("api/admin/v1/store")]
[Authorize]
[AdminOnly]
public class AdminStoreController(DorkNetDbContext db) : ControllerBase
{
    private const int SalesDays = 30;
    private const long MaxPrice = 10_000_000;
    private static readonly int[] Currencies = [1, 2, 100, 101];

    [HttpGet]
    public async Task<ActionResult> Catalogue(CancellationToken ct)
    {
        var rows = await db.StoreItems.AsNoTracking().OrderBy(i => i.DisplayName).ToListAsync(ct);
        var bought = await SalesAsync(ct);
        return Ok(new
        {
            SalesDays,
            Items = rows.Select(i =>
            {
                var (group, color) = StoreService.VariantOf(i.Slug);
                return new
                {
                    i.Id, i.DisplayName, i.Description, i.Category, i.CurrencyType, i.Price, i.IsActive, i.Storefront,
                    AvailableUntil = Utc(i.AvailableUntil),
                    UpdatedAt = Utc(i.UpdatedAt),
                    Group = group,
                    Color = color,
                    InGame = StoreService.IsRenderableGiftDrop(i),
                    BuiltIn = StoreService.IsBuiltIn(i.Slug),
                    Bought = bought.GetValueOrDefault(i.Slug),
                };
            }),
        });
    }

    /// <summary>How often each slug was bought, from the purchases the server
    /// records under <c>buyItem:{slug}</c>, <c>giftItem:{slug}->{player}</c>, ….</summary>
    private async Task<Dictionary<string, int>> SalesAsync(CancellationToken ct)
    {
        var since = DateTime.UtcNow.AddDays(-SalesDays);
        var reasons = await db.PlayerActivity.AsNoTracking()
            .Where(a => a.Kind == PlayerActivityEntity.Purchase && a.At >= since)
            .GroupBy(a => a.Detail)
            .Select(g => new { Reason = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        var bought = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in reasons)
        {
            var split = row.Reason.IndexOf(':');
            if (split < 0) continue;
            var slug = row.Reason[(split + 1)..];
            switch (row.Reason[..split])
            {
                case "buyItem" or "purchase" or "freeGiftButton" or "buyPurchaseReminder": break;
                case "giftItem" when slug.LastIndexOf("->", StringComparison.Ordinal) is > 0 and var arrow: slug = slug[..arrow]; break;
                default: continue;
            }
            bought[slug] = bought.GetValueOrDefault(slug) + row.Count;
        }
        return bought;
    }

    /// <param name="Name">What the change is about, for the activity log.</param>
    /// <param name="NoEnd">Takes the end date away; a missing
    /// <paramref name="AvailableUntil"/> leaves it as it is.</param>
    public sealed record StoreChange(
        long[]? Ids, long? Price, int? CurrencyType, bool? IsActive, string? Storefront,
        DateTime? AvailableUntil, bool NoEnd = false, string? Name = null);

    /// <summary>Changes the given rows together, or none of them. Fields left
    /// out stay as they are.</summary>
    [HttpPost("change")]
    public async Task<ActionResult> Change([FromBody] StoreChange body, CancellationToken ct)
    {
        var ids = (body.Ids ?? []).Distinct().ToArray();
        if (ids.Length is 0 or > 5000) return BadRequest("Choose between 1 and 5,000 items.");
        if (body.Price is < 0 or > MaxPrice) return BadRequest($"A price is between 0 and {MaxPrice:N0}.");
        if (body.CurrencyType is int currency && !Currencies.Contains(currency)) return BadRequest("The game has no such currency.");
        if (body.Storefront is string key && StoreService.GetStorefrontDefinitions().All(s => s.Key != key)) return BadRequest("There is no such shelf.");

        var rows = await db.StoreItems.Where(i => ids.Contains(i.Id)).ToListAsync(ct);
        if (rows.Count != ids.Length) return NotFound("Some of these items are gone. Load the page again.");
        var until = body.AvailableUntil?.ToUniversalTime();
        foreach (var item in rows)
        {
            item.Price = body.Price ?? item.Price;
            item.CurrencyType = body.CurrencyType ?? item.CurrencyType;
            item.IsActive = body.IsActive ?? item.IsActive;
            item.Storefront = body.Storefront ?? item.Storefront;
            item.AvailableUntil = body.NoEnd ? null : until ?? item.AvailableUntil;
            item.UpdatedAt = DateTime.UtcNow;
        }

        var parts = new List<string> { $"count={rows.Count}" };
        if (body.IsActive is bool active) parts.Add($"active={(active ? 1 : 0)}");
        if (body.Price is long price) parts.Add($"price={price}");
        if (body.Price is not null || body.CurrencyType is not null) parts.Add($"currency={rows[0].CurrencyType}");
        if (body.Storefront is not null) parts.Add($"shelf={body.Storefront}");
        if (body.NoEnd) parts.Add("until=none");
        else if (until is DateTime end) parts.Add($"until={end:yyyy-MM-ddTHH:mm:ssZ}");
        var name = body.Name?.Trim() is { Length: > 0 } given ? given : rows[0].DisplayName;
        parts.Add($"name={(name.Length > 200 ? name[..200] : name)}");
        db.AdminActions.Add(new AdminActionEntity
        {
            AdminPlayerId = this.RequireCurrentPlayerId(),
            Action = "change_store_items",
            TargetType = "storeitem",
            TargetId = rows.Count == 1 ? rows[0].Id : 0,
            Reason = string.Join(' ', parts),
        });
        await db.SaveChangesAsync(ct);
        return Ok(new { Changed = rows.Count });
    }

    // Stored as UTC; SQLite reads them back without saying so.
    private static DateTime? Utc(DateTime? at) => at is DateTime t ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : null;
}
