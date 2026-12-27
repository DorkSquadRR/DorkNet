using System.ComponentModel.DataAnnotations;

namespace DorkNet.Server.Data.Entities;

/// <summary>How many players were online and rooms open at one moment.
/// One row per five minutes for the whole deployment (<see cref="At"/> is
/// unique, so replicas racing for the same slot keep one row). Backs the
/// admin dashboard's players-online chart.</summary>
public class ServerSampleEntity
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public int PlayersOnline { get; set; }
    public int RoomsOpen { get; set; }
}

/// <summary>Request counts for one route in one five-minute slot, as seen by
/// one server process. Several rows can share a (slot, route): each replica
/// writes its own and readers add them up. Answer times are kept as a
/// histogram because medians can't be merged across rows but counts can.</summary>
public class RequestMetricEntity
{
    public long Id { get; set; }
    public DateTime At { get; set; }

    /// <summary>Verb and route template (<c>POST /api/images/v4/uploadsaved</c>),
    /// never the raw path, so ids don't create a row each. Object storage
    /// calls are recorded here too, as <c>storage write</c> / <c>storage read</c>.</summary>
    [MaxLength(200)]
    public string Route { get; set; } = string.Empty;

    public int Count { get; set; }

    /// <summary>Answered with 5xx, or threw.</summary>
    public int Failed { get; set; }

    /// <summary>Answered with 4xx.</summary>
    public int Refused { get; set; }

    // Requests that took up to N ms (and longer than the previous bound).
    public int Ms10 { get; set; }
    public int Ms25 { get; set; }
    public int Ms50 { get; set; }
    public int Ms75 { get; set; }
    public int Ms100 { get; set; }
    public int Ms150 { get; set; }
    public int Ms250 { get; set; }
    public int Ms500 { get; set; }
    public int Ms1000 { get; set; }
    public int Ms2500 { get; set; }
    public int MsOver { get; set; }
}

/// <summary>One request that failed (5xx or an exception), kept for a week so
/// an admin can see what went wrong without reading server logs. The error
/// text is redacted and trimmed before it gets here.</summary>
public class RequestFailureEntity
{
    public long Id { get; set; }
    public DateTime At { get; set; }

    [MaxLength(200)]
    public string Route { get; set; } = string.Empty;

    public int Status { get; set; }
    public long? PlayerId { get; set; }

    [MaxLength(500)]
    public string Error { get; set; } = string.Empty;
}

/// <summary>Something a player did, for the history on their admin page.
/// Reports and admin actions have their own tables and are merged in on read.</summary>
public class PlayerActivityEntity
{
    public const string Online = "online";
    public const string Offline = "offline";
    public const string Room = "room";
    public const string Purchase = "purchase";

    public long Id { get; set; }
    public long PlayerId { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;

    /// <summary>One of the constants above.</summary>
    [MaxLength(16)]
    public string Kind { get; set; } = string.Empty;

    /// <summary>Room: the room id. Purchase: the currency type.</summary>
    public long RefId { get; set; }

    /// <summary>Room: the instance joined, which also dates how long a live
    /// instance has been open.</summary>
    public long InstanceId { get; set; }

    /// <summary>Purchase: what was paid.</summary>
    public long Amount { get; set; }

    /// <summary>Room: its name at the time. Purchase: the wallet reason,
    /// e.g. <c>buyItem:{slug}</c>.</summary>
    [MaxLength(200)]
    public string Detail { get; set; } = string.Empty;
}

/// <summary>A note admins left about a player. Only admins see it.</summary>
public class PlayerNoteEntity
{
    public long Id { get; set; }
    public long PlayerId { get; set; }
    public long AdminPlayerId { get; set; }

    [MaxLength(1000)]
    public string Text { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
