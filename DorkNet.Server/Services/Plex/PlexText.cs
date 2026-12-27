namespace DorkNet.Server.Services.Plex;

/// <summary>How titles are written.</summary>
public static class PlexText
{
    /// <summary>The first line under a picture. Among other things a season
    /// or episode goes by its show; <paramref name="inside"/> what it's part
    /// of by its own name, episodes with their number.</summary>
    public static string Name(PlexItem item, bool inside = false) => item.Type switch
    {
        "season" when !inside => item.ParentTitle ?? item.Title,
        "episode" when !inside => item.GrandparentTitle ?? item.Title,
        "episode" when item.Index is int n => $"{n}. {item.Title}",
        _ => item.Title,
    };

    /// <summary>The second line; may be empty.</summary>
    public static string Detail(PlexItem item, bool inside = false) => item.Type switch
    {
        "episode" when inside => item.Duration is TimeSpan d ? Length(d) : "",
        "episode" => string.Join(" ", new[] { item.EpisodeCode, item.Title }.Where(s => !string.IsNullOrEmpty(s))),
        "season" when !inside => item.Title,
        "season" => item.LeafCount is int n ? n == 1 ? "1 episode" : $"{n} episodes" : "",
        _ => item.Year?.ToString() ?? "",
    };

    /// <summary>The second line under "Continue watching".</summary>
    /// <param name="left">Null for an episode not begun.</param>
    public static string Continue(PlexItem item, TimeSpan? left) =>
        left is not TimeSpan rest ? $"Next: {item.EpisodeCode ?? item.Title}"
            : item.EpisodeCode is { } code ? $"{code}, {Length(rest)} left" : $"{Length(rest)} left";

    /// <summary>The second line in a player's history.</summary>
    /// <param name="left">Null for a title seen to the end.</param>
    public static string History(PlexItem item, TimeSpan? left) =>
        left is not null ? Continue(item, left)
            : item.EpisodeCode is { } code ? $"{code}, watched" : "Watched";

    public static string Length(TimeSpan d) =>
        d.TotalHours >= 1 ? $"{(int)d.TotalHours} h {d.Minutes} min" : $"{Math.Max(1, (int)Math.Round(d.TotalMinutes))} min";
}
