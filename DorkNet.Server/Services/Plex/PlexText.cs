namespace DorkNet.Server.Services.Plex;

/// <summary>How titles are written, the same on the panel and the watch.</summary>
public static class PlexText
{
    /// <summary>The first line under a picture. Among posters an episode goes
    /// by its show; <paramref name="inSeason"/> it has a number.</summary>
    public static string Name(PlexItem item, bool inSeason = false) =>
        item.Type != "episode" ? item.Title
        : !inSeason ? item.GrandparentTitle ?? item.Title
        : item.Index is int n ? $"{n}. {item.Title}" : item.Title;

    /// <summary>The second line; may be empty.</summary>
    public static string Detail(PlexItem item, bool inSeason = false) => item.Type switch
    {
        "episode" when inSeason => item.Duration is TimeSpan d ? Length(d) : "",
        "episode" => string.Join(" ", new[] { item.EpisodeCode, item.Title }.Where(s => !string.IsNullOrEmpty(s))),
        "season" => item.LeafCount is int n ? n == 1 ? "1 episode" : $"{n} episodes" : item.ParentTitle ?? "",
        _ => item.Year?.ToString() ?? "",
    };

    public static string Length(TimeSpan d) =>
        d.TotalHours >= 1 ? $"{(int)d.TotalHours} h {d.Minutes} min" : $"{Math.Max(1, (int)Math.Round(d.TotalMinutes))} min";
}
