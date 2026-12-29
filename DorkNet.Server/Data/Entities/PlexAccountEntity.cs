using System.ComponentModel.DataAnnotations;

namespace DorkNet.Server.Data.Entities;

/// <summary>
/// The Plex account an admin signed in with, the server picked from it, and
/// the user whose history gets what rooms watch. One row (<see cref="OnlyId"/>);
/// none means nobody signed in. Tokens are encrypted with the data-protection
/// keys, whose own key is derived from the server secret, so a database backup
/// alone opens nothing.
/// </summary>
public class PlexAccountEntity
{
    public const int OnlyId = 1;

    public int Id { get; set; } = OnlyId;

    [MaxLength(128)] public string AccountId { get; set; } = string.Empty;
    [MaxLength(128)] public string AccountName { get; set; } = string.Empty;
    public string AccountToken { get; set; } = string.Empty;

    /// <summary>Plex's machine identifier; null until a server is picked.</summary>
    [MaxLength(128)] public string? ServerId { get; set; }
    [MaxLength(128)] public string? ServerName { get; set; }
    /// <summary>The address that worked last; it's looked up again when it stops.</summary>
    [MaxLength(512)] public string? ServerUrl { get; set; }
    /// <summary>Reached through Plex's relay, which is slow.</summary>
    public bool ServerRelay { get; set; }
    public string? ServerToken { get; set; }

    /// <summary>Ids of the libraries players see, comma separated; null for all.</summary>
    public string? Libraries { get; set; }

    [MaxLength(128)] public string? WatcherId { get; set; }
    [MaxLength(128)] public string? WatcherName { get; set; }
    /// <summary>That user's own token for the server. Their PIN isn't kept.</summary>
    public string? WatcherToken { get; set; }
    /// <summary>Why the last recording failed; null when it didn't.</summary>
    [MaxLength(256)] public string? WatcherError { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
