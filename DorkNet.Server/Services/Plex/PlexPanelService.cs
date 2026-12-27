using SkiaSharp;

namespace DorkNet.Server.Services.Plex;

/// <summary>What the video player the panel belongs to is doing.</summary>
public enum PlexPlayback { Stopped = 0, Paused = 1, Playing = 2 }

/// <summary>A pick: the value for the player's "Video Url", and its title.</summary>
public sealed record PlexPlay(string Url, string Title);

/// <summary>A drawn panel, its tappable parts, and the state to send back.</summary>
public sealed record PlexPanel(string State, byte[] Image, IReadOnlyList<PlexRegion> Regions, PlexPlay? Play);

/// <summary>
/// Draws the Plex panel players open beside a Remote Video Player. The whole
/// interface lives here: the client mod shows the picture, highlights the
/// region under the pointer and sends its action back, so screens can change
/// without a client update. Actions the server handles are listed in
/// <see cref="PlexPanelState.Apply"/>; "close", "pause", "resume", "stop" and
/// "seek:N" (seconds) are carried out by the mod on the video player itself.
/// The mod sends "refresh" when the player changed, and "blocked" when the
/// room didn't let it change the player.
/// </summary>
public sealed class PlexPanelService(PlexService plex, PlexLinks links)
{
    private const float Margin = 32;
    private const float HeaderHeight = 80;
    private const float BarHeight = 76;
    private const float BarTop = PlexCanvas.Height - BarHeight;

    public async Task<PlexPanel> RenderAsync(
        string? stateText, string? action, PlexPlayback playback, string? videoUrl, CancellationToken ct)
    {
        var state = PlexPanelState.Parse(stateText);
        var playId = state.Apply(action);
        PlexPlay? play = null;
        using var canvas = new PlexCanvas();
        try
        {
            if (playId is long id && await plex.GetItemAsync(id, ct) is { } picked && plex.CanPlay(picked))
            {
                play = new(links.Create(id), picked.FullTitle);
                (playback, videoUrl) = (PlexPlayback.Playing, play.Url);
            }
            await (state.Current.Kind switch
            {
                PlexViewKind.Section => SectionAsync(canvas, state, ct),
                PlexViewKind.Item => ItemAsync(canvas, state, ct),
                PlexViewKind.Search => SearchAsync(canvas, state, ct),
                _ => HomeAsync(canvas, state, ct),
            });
            await PlaybackBarAsync(canvas, playback, videoUrl, ct);
            if (action == "blocked")
                Notice(canvas, "This video player can't be changed. You may need permission to edit in this room.");
        }
        catch (PlexUnavailableException)
        {
            return Unavailable(state, playback);
        }
        return new(state.ToString(), canvas.Encode(), canvas.Regions, play);
    }

    private static PlexPanel Unavailable(PlexPanelState state, PlexPlayback playback)
    {
        using var c = new PlexCanvas();
        Header(c, state, "Plex");
        Message(c, "Can't reach Plex right now.", "The Plex server didn't answer. It may be off or busy.");
        c.Button(SKRect.Create(PlexCanvas.Width / 2f - 110, 420, 220, 60), "Try again", "refresh", primary: true);
        if (playback != PlexPlayback.Stopped) Controls(c, playback);
        return new(state.ToString(), c.Encode(), c.Regions, null);
    }

    // ── Screens ──────────────────────────────────────────────────────────

    private async Task HomeAsync(PlexCanvas c, PlexPanelState state, CancellationToken ct)
    {
        Header(c, state, "Plex");
        var sections = await plex.GetSectionsAsync(ct);
        if (sections.Count == 0)
        {
            Message(c, "No movie or TV libraries are shared.", "Ask the server's admin to check the Plex settings.");
            return;
        }

        // Libraries as one row of tabs; pages when there are many.
        const int perPage = 5;
        var pages = Pages(sections.Count, perPage);
        var page = Math.Min(state.Current.Page, pages - 1);
        state.SetPage(page);
        var x = Margin;
        var right = PlexCanvas.Width - Margin - (pages > 1 ? 128 : 0);
        var width = Math.Min(230, (right - x - 16 * (perPage - 1)) / perPage);
        foreach (var s in sections.Skip(page * perPage).Take(perPage))
        {
            c.Button(SKRect.Create(x, HeaderHeight + 8, width, 64), s.Title, $"section:{s.Id}");
            x += width + 16;
        }
        if (pages > 1) Pager(c, PlexCanvas.Width - Margin - 116, HeaderHeight + 12, page, pages, label: false);

        c.Line("Recently added", Margin, HeaderHeight + 118, 24, PlexCanvas.Text, bold: true);
        var recent = (await plex.GetRecentlyAddedAsync(40, ct)).Items.Take(6).ToList();
        if (recent.Count == 0) c.Line("Nothing yet.", Margin, HeaderHeight + 160, 22, PlexCanvas.Muted);
        await PostersAsync(c, recent, Margin, HeaderHeight + 138, columns: 6, posterWidth: 184, gap: 22.4f, rowHeight: 0, ct);
    }

    private async Task SectionAsync(PlexCanvas c, PlexPanelState state, CancellationToken ct)
    {
        var view = state.Current;
        var title = (await plex.GetSectionsAsync(ct)).FirstOrDefault(s => s.Id == view.Id)?.Title;
        if (title is null) { Gone(c, state); return; }
        await GridAsync(c, state, title, (offset, count) => plex.GetSectionItemsAsync(view.Id, offset, count, ct), "This library is empty.", ct);
    }

    private async Task ItemAsync(PlexCanvas c, PlexPanelState state, CancellationToken ct)
    {
        var item = await plex.GetItemAsync(state.Current.Id, ct);
        if (item is null) { Gone(c, state); return; }
        switch (item.Type)
        {
            case "show":
                await GridAsync(c, state, item.Title, (o, n) => plex.GetChildrenAsync(item.Id, o, n, ct), "No seasons.", ct);
                break;
            case "season":
                await EpisodesAsync(c, state, item, ct);
                break;
            default:
                await DetailsAsync(c, state, item, ct);
                break;
        }
    }

    private async Task GridAsync(PlexCanvas c, PlexPanelState state, string title,
        Func<int, int, Task<PlexPage>> load, string empty, CancellationToken ct)
    {
        const int perPage = 14;
        var (items, page, pages) = await LoadPageAsync(state, perPage, load);
        Header(c, state, title, pages > 1 ? (page, pages) : null);
        if (items.Count == 0) { Message(c, empty, null); return; }
        await PostersAsync(c, items, Margin, HeaderHeight + 4, columns: 7, posterWidth: 144, gap: 34.6f, rowHeight: 281, ct);
    }

    private async Task EpisodesAsync(PlexCanvas c, PlexPanelState state, PlexItem season, CancellationToken ct)
    {
        const int perPage = 5;
        const float rowHeight = 109;
        var (items, page, pages) = await LoadPageAsync(state, perPage, (o, n) => plex.GetChildrenAsync(season.Id, o, n, ct));
        Header(c, state, season.FullTitle, pages > 1 ? (page, pages) : null);
        if (items.Count == 0) { Message(c, "No episodes.", null); return; }

        var stills = await Task.WhenAll(items.Select(i => ImageAsync(i.Still, 320, 180, ct)));
        for (var i = 0; i < items.Count; i++)
        {
            var e = items[i];
            var row = SKRect.Create(Margin, HeaderHeight + 6 + i * (rowHeight + 3), PlexCanvas.Width - 2 * Margin, rowHeight - 3);
            c.Box(row, PlexCanvas.Surface);
            var still = SKRect.Create(row.Left + 8, row.Top + 8, 160, 90);
            if (!c.Picture(stills[i], still, 6)) c.Box(still, PlexCanvas.Raised, 6);
            var x = still.Right + 20;
            var width = row.Right - x - 150;
            c.Line(e.Index is int n ? $"{n}. {e.Title}" : e.Title, x, row.Top + 34, 23, PlexCanvas.Text, width, bold: true);
            if (!string.IsNullOrWhiteSpace(e.Summary)) c.Paragraph(e.Summary, x, row.Top + 62, 17, PlexCanvas.Muted, width, 2);
            if (e.Duration is TimeSpan d) c.Line(Length(d), row.Right - 20, row.Top + 34, 20, PlexCanvas.Muted, align: SKTextAlign.Right);
            c.Tap(row, $"item:{e.Id}");
        }
    }

    private async Task DetailsAsync(PlexCanvas c, PlexPanelState state, PlexItem item, CancellationToken ct)
    {
        Header(c, state, item.Type == "episode" ? item.GrandparentTitle ?? "" : "");
        var episode = item.Type == "episode";
        var art = episode ? SKRect.Create(Margin, HeaderHeight + 16, 480, 270) : SKRect.Create(Margin, HeaderHeight + 16, 320, 480);
        var picture = episode ? item.Still : item.Poster;
        if (!c.Picture(await ImageAsync(picture, (int)(art.Width * PlexCanvas.Scale), (int)(art.Height * PlexCanvas.Scale), ct), art))
            Placeholder(c, art, item.Title, 26);

        var x = art.Right + 36;
        var width = PlexCanvas.Width - Margin - x;
        var y = c.Paragraph(item.Title, x, art.Top + 34, 36, PlexCanvas.Text, width, 2, bold: true);
        var facts = string.Join("   ", new[]
        {
            item.EpisodeCode, item.Year?.ToString(), item.Duration is TimeSpan d ? Length(d) : null, item.ContentRating,
        }.Where(s => !string.IsNullOrEmpty(s)));
        c.Line(facts, x, y, 22, PlexCanvas.Muted, width);
        y += 24;

        if (plex.CanPlay(item))
        {
            var button = SKRect.Create(x, y, 200, 64);
            c.Box(button, PlexCanvas.Accent);
            c.Icon(PlexIcon.Play, button.Left + 52, button.MidY, 12, PlexCanvas.OnAccent);
            c.Line("Play", button.Left + 82, button.MidY + 9, 25, PlexCanvas.OnAccent, bold: true);
            c.Tap(button, $"play:{item.Id}");
            c.Line("Plays for everyone in the room", button.Right + 22, button.MidY + 7, 19, PlexCanvas.Muted, width - 222);
        }
        else
        {
            c.Line("This one can't be played here.", x, y + 26, 22, PlexCanvas.Accent, width, bold: true);
            c.Line("Its file isn't one the game can open, and converting is off or not possible.", x, y + 54, 18, PlexCanvas.Muted, width);
        }
        y += 106;
        if (!string.IsNullOrWhiteSpace(item.Summary))
            c.Paragraph(item.Summary, x, y, 21, PlexCanvas.Text, width, (int)((BarTop - 14 - y) / 29.4f) + 1);
    }

    private async Task SearchAsync(PlexCanvas c, PlexPanelState state, CancellationToken ct)
    {
        Header(c, state, "Search");
        var query = state.Current.Query;

        // Keyboard on the left, results next to it as they're typed.
        const float key = 62, gap = 6;
        const float left = Margin;
        var field = SKRect.Create(left, HeaderHeight + 8, 6 * key + 5 * gap, 58);
        c.Box(field, PlexCanvas.Surface);
        var shown = c.Line(query.Length > 0 ? Tail(query, 24) : "Title", field.Left + 16, field.MidY + 9, 25,
            query.Length > 0 ? PlexCanvas.Text : PlexCanvas.Muted, field.Width - 32);
        if (query.Length > 0) c.Box(SKRect.Create(field.Left + 20 + shown + (query[^1] == ' ' ? 6 : 0), field.Top + 14, 3, 30), PlexCanvas.Accent, 1);
        const string keys = "abcdefghijklmnopqrstuvwxyz1234567890";
        var top = field.Bottom + 12;
        for (var i = 0; i < keys.Length; i++)
            c.Button(SKRect.Create(left + i % 6 * (key + gap), top + i / 6 * (key + gap), key, key),
                keys[i].ToString().ToUpperInvariant(), $"key:{keys[i]}", size: 25);
        top += 6 * (key + gap);
        c.Button(SKRect.Create(left, top, 2 * key + gap, 54), "Space", "key:space", size: 20);
        c.Button(SKRect.Create(left + 2 * (key + gap), top, 2 * key + gap, 54), "Delete", query.Length > 0 ? "key:bksp" : null, size: 20);
        c.Button(SKRect.Create(left + 4 * (key + gap), top, 2 * key + gap, 54), "Clear", query.Length > 0 ? "key:clear" : null, size: 20);

        var x = field.Right + 40;
        if (query.Trim().Length < 2)
        {
            c.Line("Type at least two letters.", x, HeaderHeight + 46, 22, PlexCanvas.Muted);
            return;
        }
        const int perPage = 8;
        var found = await plex.SearchAsync(query.Trim(), 40, ct);
        if (found.Count == 0)
        {
            c.Line($"Nothing found for \"{query.Trim()}\".", x, HeaderHeight + 46, 22, PlexCanvas.Muted, PlexCanvas.Width - Margin - x);
            return;
        }
        var pages = Pages(found.Count, perPage);
        var page = Math.Min(state.Current.Page, pages - 1);
        state.SetPage(page);
        if (pages > 1) Pager(c, PlexCanvas.Width - Margin - 116 - 190, 14, page, pages, label: true);
        await PostersAsync(c, found.Skip(page * perPage).Take(perPage).ToList(), x, HeaderHeight + 4,
            columns: 4, posterWidth: 144, gap: 44, rowHeight: 281, ct);
    }

    // ── Pieces ───────────────────────────────────────────────────────────

    private static void Header(PlexCanvas c, PlexPanelState state, string title, (int Page, int Pages)? pager = null)
    {
        var x = Margin;
        if (state.CanGoBack)
        {
            c.IconButton(SKRect.Create(x, 14, 56, 52), PlexIcon.Back, "back");
            c.IconButton(SKRect.Create(x + 64, 14, 56, 52), PlexIcon.Home, "home");
            x += 140;
        }
        var right = PlexCanvas.Width - Margin - 56;
        c.IconButton(SKRect.Create(right, 14, 56, 52), PlexIcon.Close, "close");
        if (state.Current.Kind != PlexViewKind.Search)
        {
            right -= 64;
            c.IconButton(SKRect.Create(right, 14, 56, 52), PlexIcon.Search, "search");
        }
        if (pager is var (page, pages))
        {
            right -= 206;
            Pager(c, right, 14, page, pages, label: true);
        }
        c.Line(title, x, 51, 31, PlexCanvas.Text, right - x - 20, bold: true);
    }

    /// <summary>Previous / next, 116 wide, or 190 with "2 / 9" in between.</summary>
    private static void Pager(PlexCanvas c, float x, float y, int page, int pages, bool label)
    {
        c.IconButton(SKRect.Create(x, y, 54, 52), PlexIcon.Previous, page > 0 ? "page:prev" : null);
        if (label) c.Line($"{page + 1} / {pages}", x + 95, y + 33, 19, PlexCanvas.Muted, 76, align: SKTextAlign.Center);
        c.IconButton(SKRect.Create(x + (label ? 136 : 62), y, 54, 52), PlexIcon.Next, page + 1 < pages ? "page:next" : null);
    }

    private async Task PostersAsync(PlexCanvas c, IReadOnlyList<PlexItem> items, float left, float top,
        int columns, float posterWidth, float gap, float rowHeight, CancellationToken ct)
    {
        var posterHeight = posterWidth * 1.5f;
        var art = await Task.WhenAll(items.Select(i =>
            ImageAsync(i.Poster, (int)(posterWidth * PlexCanvas.Scale), (int)(posterHeight * PlexCanvas.Scale), ct)));
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var r = SKRect.Create(left + i % columns * (posterWidth + gap), top + i / columns * rowHeight, posterWidth, posterHeight);
            var name = item.Type == "episode" ? item.GrandparentTitle ?? item.Title : item.Title;
            if (!c.Picture(art[i], r)) Placeholder(c, r, name, 20);
            c.Line(name, r.Left, r.Bottom + 24, 18, PlexCanvas.Text, posterWidth, bold: true);
            var detail = item.Type switch
            {
                "episode" => string.Join(" ", new[] { item.EpisodeCode, item.Title }.Where(s => !string.IsNullOrEmpty(s))),
                "season" => item.LeafCount is int n ? n == 1 ? "1 episode" : $"{n} episodes" : item.ParentTitle ?? "",
                _ => item.Year?.ToString() ?? "",
            };
            c.Line(detail, r.Left, r.Bottom + 46, 16, PlexCanvas.Muted, posterWidth);
            c.Tap(SKRect.Create(r.Left - 6, r.Top - 4, posterWidth + 12, posterHeight + 58), $"item:{item.Id}");
        }
    }

    private static void Placeholder(PlexCanvas c, SKRect r, string title, float size)
    {
        c.Box(r, PlexCanvas.Raised, 8);
        c.Paragraph(title, r.MidX, r.MidY - size, size, PlexCanvas.Muted, r.Width - 20, 4, align: SKTextAlign.Center);
    }

    private async Task PlaybackBarAsync(PlexCanvas c, PlexPlayback playback, string? videoUrl, CancellationToken ct)
    {
        if (playback == PlexPlayback.Stopped) return;
        var title = links.Read(videoUrl, allowExpired: true) is long id ? (await plex.GetItemAsync(id, ct))?.FullTitle : null;
        Controls(c, playback);
        c.Line(playback == PlexPlayback.Paused ? "Paused" : "Now playing", Margin, BarTop + 30, 16, PlexCanvas.Accent, bold: true);
        c.Line(title ?? "Another video", Margin, BarTop + 57, 21, PlexCanvas.Text, 720, bold: true);
    }

    private static void Controls(PlexCanvas c, PlexPlayback playback)
    {
        c.Box(SKRect.Create(0, BarTop, PlexCanvas.Width, BarHeight), PlexCanvas.Surface, 0);
        var x = PlexCanvas.Width - Margin - 4 * 88 - 3 * 10;
        var y = BarTop + 12;
        c.Button(SKRect.Create(x, y, 88, 52), "-30 s", "seek:-30", size: 20);
        c.IconButton(SKRect.Create(x + 98, y, 88, 52), playback == PlexPlayback.Paused ? PlexIcon.Play : PlexIcon.Pause,
            playback == PlexPlayback.Paused ? "resume" : "pause", primary: true);
        c.Button(SKRect.Create(x + 196, y, 88, 52), "+30 s", "seek:30", size: 20);
        c.IconButton(SKRect.Create(x + 294, y, 88, 52), PlexIcon.Stop, "stop");
    }

    private static void Notice(PlexCanvas c, string text)
    {
        var r = SKRect.Create(140, BarTop - 84, PlexCanvas.Width - 280, 64);
        c.Box(r, PlexCanvas.Accent);
        c.Line(text, r.MidX, r.MidY + 8, 21, PlexCanvas.OnAccent, r.Width - 32, bold: true, align: SKTextAlign.Center);
    }

    private static void Message(PlexCanvas c, string title, string? detail)
    {
        c.Line(title, PlexCanvas.Width / 2f, 320, 30, PlexCanvas.Text, 1100, bold: true, align: SKTextAlign.Center);
        if (detail is not null) c.Line(detail, PlexCanvas.Width / 2f, 362, 21, PlexCanvas.Muted, 1100, align: SKTextAlign.Center);
    }

    private static void Gone(PlexCanvas c, PlexPanelState state)
    {
        Header(c, state, "Plex");
        Message(c, "This isn't in the library any more.", null);
    }

    private static async Task<(IReadOnlyList<PlexItem> Items, int Page, int Pages)> LoadPageAsync(
        PlexPanelState state, int perPage, Func<int, int, Task<PlexPage>> load)
    {
        var page = state.Current.Page;
        var result = await load(page * perPage, perPage);
        var pages = Pages(result.Total, perPage);
        if (page >= pages)
        {
            page = pages - 1;
            result = await load(page * perPage, perPage);
        }
        state.SetPage(page);
        return (result.Items, page, pages);
    }

    private async Task<byte[]?> ImageAsync(string? path, int width, int height, CancellationToken ct) =>
        path is null ? null : await plex.GetImageAsync(path, width, height, ct);

    private static int Pages(int count, int perPage) => Math.Max(1, (count + perPage - 1) / perPage);

    private static string Length(TimeSpan d) =>
        d.TotalHours >= 1 ? $"{(int)d.TotalHours} h {d.Minutes} min" : $"{Math.Max(1, (int)Math.Round(d.TotalMinutes))} min";

    private static string Tail(string s, int length) => s.Length <= length ? s : "…" + s[^length..];
}
