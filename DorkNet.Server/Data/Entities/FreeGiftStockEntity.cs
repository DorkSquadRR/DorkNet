using System.ComponentModel.DataAnnotations;

namespace DorkNet.Server.Data.Entities;

/// <summary>What a room creator has put into their Free Gift Buttons: one row
/// per item, shared by all their rooms. Visitors take from it one at a
/// time.</summary>
public class FreeGiftStockEntity
{
    public long Id { get; set; }

    /// <summary>The creator whose buttons give this out, not who paid.</summary>
    public long PlayerId { get; set; }

    [MaxLength(128)]
    public string ItemSlug { get; set; } = string.Empty;

    public int Quantity { get; set; }

    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}
