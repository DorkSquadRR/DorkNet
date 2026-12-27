namespace DorkNet.Server.Data.Entities;

/// <summary>One player's vote on kicking another out of a room instance
/// (<c>POST api/PlayerReporting/v3/voteToKick</c>). The rows for one
/// (instance, target) are the running vote; they are dropped when it is
/// decided or has gone stale.</summary>
public class KickVoteEntity
{
    public long Id { get; set; }
    public long RoomInstanceId { get; set; }
    public long TargetPlayerId { get; set; }
    public long VoterPlayerId { get; set; }

    /// <summary>True for "kick them".</summary>
    public bool Response { get; set; }

    /// <summary>The player who opened the vote. Told when it fails.</summary>
    public long StartedByPlayerId { get; set; }

    [System.ComponentModel.DataAnnotations.MaxLength(256)]
    public string Reason { get; set; } = string.Empty;

    /// <summary>When the vote was opened, the same on every row of it.</summary>
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
}
