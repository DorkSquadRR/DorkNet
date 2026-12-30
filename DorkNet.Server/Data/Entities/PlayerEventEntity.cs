using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace DorkNet.Server.Data.Entities;

/// <summary>
/// A player-scheduled gathering ("event") in a specific room. Backs
/// the watch's Events tab — players can RSVP via
/// <see cref="PlayerEventResponseEntity"/>.
/// </summary>
public class PlayerEventEntity
{
    public long Id { get; set; }

    public long CreatorPlayerId { get; set; }
    public long RoomId { get; set; }

    /// <summary>The sub-room it is in, as the client counts them (from 1). Null
    /// is wherever the room lets players in.</summary>
    public long? SubRoomId { get; set; }

    /// <summary>The club it is an event of.</summary>
    public long? ClubId { get; set; }

    [MaxLength(128)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(2000)]
    public string Description { get; set; } = string.Empty;

    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }

    public int Capacity { get; set; } = 0;

    [MaxLength(128)]
    public string ImageName { get; set; } = string.Empty;

    /// <summary>Who can find and join it
    /// (<see cref="Binding.WireAccessibility"/>, <see cref="Services.PlayerEventService"/>).</summary>
    public int Accessibility { get; set; } = (int)Binding.WireAccessibility.Public;

    /// <summary>A full event opens another instance instead of turning players away.</summary>
    public bool IsMultiInstance { get; set; }
    public bool SupportMultiInstanceRoomChat { get; set; }
    public int DefaultBroadcastPermissions { get; set; }
    public int CanRequestBroadcastPermissions { get; set; }
    /// <summary>The instance its other instances are watching.</summary>
    public long? BroadcastingRoomInstanceId { get; set; }

    [MaxLength(512)]
    public string TagsCsv { get; set; } = string.Empty;

    [NotMapped]
    public List<string> Tags
    {
        get => TagsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
        set => TagsCsv = string.Join(',', value
            .Select(t => t.Replace(",", string.Empty).Trim().TrimStart('#'))
            .Where(t => t.Length > 0)
            .Select(t => t.Length <= 32 ? t : t[..32])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12));
    }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>One row per player who answered or was invited, and event.</summary>
public class PlayerEventResponseEntity
{
    public long Id { get; set; }
    public long EventId { get; set; }
    public long PlayerId { get; set; }
    /// <summary>The client's answers, and 3 for invited but not answered yet.</summary>
    public int Response { get; set; }

    public const int Going = 0;
    public const int Interested = 1;
    public const int NotGoing = 2;
    public const int Pending = 3;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
