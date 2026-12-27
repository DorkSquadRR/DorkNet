namespace DorkNet.Server.Services.Plex;

/// <summary>How titles are written, the same on the panel and the watch.</summary>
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
        "season" => string.Join(" · ", new[]
        {
            inside ? null : item.Title,
            item.LeafCount is int n ? n == 1 ? "1 episode" : $"{n} episodes" : null,
        }.OfType<string>()),
        _ => item.Year?.ToString() ?? "",
    };

    public static string Length(TimeSpan d) =>
        d.TotalHours >= 1 ? $"{(int)d.TotalHours} h {d.Minutes} min" : $"{Math.Max(1, (int)Math.Round(d.TotalMinutes))} min";
}
