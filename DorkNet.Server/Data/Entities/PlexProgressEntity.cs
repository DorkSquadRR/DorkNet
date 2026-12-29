using System.ComponentModel.DataAnnotations;

namespace DorkNet.Server.Data.Entities;

/// <summary>
/// How far a player is in a Plex title. Kept here because the whole server
/// shares one Plex account, which can remember only one place per title.
/// One row per (PlayerId, Library, Title), written while the title plays on a Remote
/// Video Player near them (<c>POST api/plex/v1/room/report</c>).
/// </summary>
public class PlexProgressEntity
{
    public long Id { get; set; }

    public long PlayerId { get; set; }

    /// <summary>The Plex server the title is on: its machine identifier, or
    /// empty for the one from the environment.</summary>
    [MaxLength(128)]
    public string Library { get; set; } = string.Empty;

    /// <summary>The Plex ratingKey of the film or episode.</summary>
    public long Title { get; set; }

    /// <summary>The ratingKey of the show an episode is from; null for films.</summary>
    public long? Show { get; set; }

    /// <summary>Seconds from the start.</summary>
    public int Position { get; set; }

    /// <summary>Seen to the end, give or take the credits. A show goes on
    /// with its next episode then.</summary>
    public bool Watched { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
