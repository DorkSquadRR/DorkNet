namespace DorkNet.Server.Data.Entities;

/// <summary>One player having saved an invention into one room. The client
/// sends the counts with every room save (<c>InventionUsage</c>).</summary>
public class InventionUsageEntity
{
    public long Id { get; set; }
    public long InventionId { get; set; }
    public long RoomId { get; set; }
    public long PlayerId { get; set; }

    /// <summary>Copies of it in that player's latest save of the room.</summary>
    public int Count { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
