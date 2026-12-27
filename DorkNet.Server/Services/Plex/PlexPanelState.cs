using System.Globalization;

namespace DorkNet.Server.Services.Plex;

public enum PlexViewKind { Home, Section, Item, Search }

/// <summary>One screen of the panel.</summary>
public readonly record struct PlexView(PlexViewKind Kind, long Id = 0, int Page = 0, string Query = "");

/// <summary>
/// Where one player is in the panel: the screens they came through, the
/// current one last. The server keeps nothing between requests; the client
/// mod hands this back with every tap, as text it doesn't interpret. It is
/// player input, so reading it never trusts it: anything malformed is
/// dropped, and what a view may show is decided by <see cref="PlexService"/>.
/// </summary>
public sealed class PlexPanelState
{
    public const int MaxQueryLength = 64;
    public const int MaxTextLength = 2048;
    private const int MaxDepth = 12;
    private const int MaxPage = 100_000;

    private readonly List<PlexView> _views;

    private PlexPanelState(List<PlexView> views) => _views = views;

    public PlexView Current => _views[^1];
    public bool CanGoBack => _views.Count > 1;

    /// <summary>Reads "home:0:0/section:2:1/item:123:0" (search adds its text).</summary>
    public static PlexPanelState Parse(string? text)
    {
        var views = new List<PlexView> { new(PlexViewKind.Home) };
        if (text is { Length: > 0 and <= MaxTextLength })
        {
            foreach (var part in text.Split('/'))
            {
                var f = part.Split(':');
                if (f.Length < 3
                    || !long.TryParse(f[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                    || !int.TryParse(f[2], NumberStyles.None, CultureInfo.InvariantCulture, out var page)
                    || page > MaxPage)
                    continue;
                switch (f[0])
                {
                    case "home": views[0] = new(PlexViewKind.Home, 0, page); break;
                    case "section": views.Add(new(PlexViewKind.Section, id, page)); break;
                    case "item": views.Add(new(PlexViewKind.Item, id, page)); break;
                    case "search":
                        views.Add(new(PlexViewKind.Search, 0, page, CleanQuery(f.Length > 3 ? Uri.UnescapeDataString(f[3]) : "")));
                        break;
                }
            }
        }
        var state = new PlexPanelState(views);
        state.Trim();
        return state;
    }

    public override string ToString() => string.Join('/', _views.Select(v => v.Kind switch
    {
        PlexViewKind.Section => $"section:{v.Id}:{v.Page}",
        PlexViewKind.Item => $"item:{v.Id}:{v.Page}",
        PlexViewKind.Search => $"search:0:{v.Page}:{Uri.EscapeDataString(v.Query)}",
        _ => $"home:0:{v.Page}",
    }));

    /// <summary>Applies a tap. Returns the title to play for "play:N", else null.</summary>
    public long? Apply(string? action)
    {
        if (string.IsNullOrEmpty(action)) return null;
        var colon = action.IndexOf(':');
        var verb = colon < 0 ? action : action[..colon];
        var arg = colon < 0 ? "" : action[(colon + 1)..];
        var isId = long.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out var id);
        switch (verb)
        {
            case "home":
                _views.Clear();
                _views.Add(new(PlexViewKind.Home));
                break;
            case "back" when CanGoBack:
                _views.RemoveAt(_views.Count - 1);
                break;
            case "section" when isId:
                Open(new(PlexViewKind.Section, id));
                break;
            case "item" when isId:
                Open(new(PlexViewKind.Item, id));
                break;
            case "search" when Current.Kind != PlexViewKind.Search:
                Open(new(PlexViewKind.Search));
                break;
            case "page" when arg is "next" or "prev":
                _views[^1] = Current with { Page = Math.Clamp(Current.Page + (arg == "next" ? 1 : -1), 0, MaxPage) };
                break;
            case "key" when Current.Kind == PlexViewKind.Search:
                _views[^1] = Current with { Page = 0, Query = Type(Current.Query, arg) };
                break;
            case "play" when isId:
                return id;
        }
        return null;
    }

    /// <summary>Corrects the page once the number of pages is known.</summary>
    public void SetPage(int page) => _views[^1] = Current with { Page = page };

    private void Open(PlexView view)
    {
        if (Current.Kind == view.Kind && Current.Id == view.Id && view.Kind != PlexViewKind.Search) return;
        _views.Add(view);
        Trim();
    }

    private void Trim()
    {
        // Keep Home at the bottom and drop the oldest steps above it.
        if (_views.Count > MaxDepth) _views.RemoveRange(1, _views.Count - MaxDepth);
    }

    private static string Type(string query, string key) => key switch
    {
        "bksp" => query.Length > 0 ? query[..^1] : query,
        "clear" => "",
        "space" => query.Length > 0 && query[^1] != ' ' ? CleanQuery(query + " ") : query,
        { Length: 1 } when char.IsAsciiLetterOrDigit(key[0]) => CleanQuery(query + key.ToLowerInvariant()),
        _ => query,
    };

    private static string CleanQuery(string s)
    {
        s = new string(s.Where(c => !char.IsControl(c) && !char.IsSurrogate(c)).ToArray());
        return s.Length > MaxQueryLength ? s[..MaxQueryLength] : s;
    }
}
