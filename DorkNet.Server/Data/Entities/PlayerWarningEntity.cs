using System.ComponentModel.DataAnnotations;

namespace DorkNet.Server.Data.Entities;

/// <summary>A warning a moderator gave a player. The game shows it the next
/// time the player starts, until they confirm it.</summary>
public class PlayerWarningEntity
{
    public long Id { get; set; }

    public long PlayerId { get; set; }

    public long ModeratorId { get; set; }

    /// <summary>The game's report category (0 = not given).</summary>
    public int ReportCategory { get; set; }

    /// <summary>What the player reads.</summary>
    [MaxLength(1000)]
    public string DisplayReason { get; set; } = string.Empty;

    /// <summary>For other moderators; never sent to the player.</summary>
    [MaxLength(1000)]
    public string ModeratorNote { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? AcknowledgedAt { get; set; }
}
