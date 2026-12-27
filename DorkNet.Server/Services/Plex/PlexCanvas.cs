using SkiaSharp;

namespace DorkNet.Server.Services.Plex;

/// <summary>A tappable part of the panel image, in panel units.</summary>
public sealed record PlexRegion(float X, float Y, float W, float H, string Action);

/// <summary>
/// The drawing surface for the in-game panel. Everything is laid out in
/// <see cref="Width"/> × <see cref="Height"/> units and drawn at
/// <see cref="Scale"/> times that, so text stays sharp up close in VR.
/// The runtime image has no system fonts, so the two faces are embedded.
/// </summary>
public sealed class PlexCanvas : IDisposable
{
    public const int Width = 1280;
    public const int Height = 720;
    public const float Scale = 1.5f;

    public static readonly SKColor Background = new(0x15, 0x17, 0x1C);
    public static readonly SKColor Surface = new(0x23, 0x27, 0x30);
    public static readonly SKColor Raised = new(0x33, 0x39, 0x46);
    public static readonly SKColor Text = new(0xF2, 0xF4, 0xF8);
    public static readonly SKColor Muted = new(0xA6, 0xAE, 0xBC);
    public static readonly SKColor Accent = new(0xF0, 0xB4, 0x29);
    public static readonly SKColor OnAccent = new(0x1B, 0x15, 0x04);

    private static readonly Lazy<SKTypeface> Regular = new(() => Load("NotoSans-Regular.ttf"));
    private static readonly Lazy<SKTypeface> SemiBold = new(() => Load("NotoSans-SemiBold.ttf"));

    private readonly SKSurface _surface;
    private readonly SKCanvas _canvas;

    public PlexCanvas()
    {
        _surface = SKSurface.Create(new SKImageInfo((int)(Width * Scale), (int)(Height * Scale), SKColorType.Rgba8888, SKAlphaType.Premul))
                   ?? throw new InvalidOperationException("Couldn't create the panel surface.");
        _canvas = _surface.Canvas;
        _canvas.Scale(Scale);
        _canvas.Clear(Background);
    }

    public List<PlexRegion> Regions { get; } = [];

    public void Tap(SKRect r, string action) => Regions.Add(new(r.Left, r.Top, r.Width, r.Height, action));

    public void Box(SKRect r, SKColor color, float radius = 10)
    {
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        _canvas.DrawRoundRect(r, radius, radius, paint);
    }

    /// <summary>One line of text, cut with "…" to fit. Returns its width.</summary>
    public float Line(string text, float x, float baseline, float size, SKColor color,
        float maxWidth = float.MaxValue, bool bold = false, SKTextAlign align = SKTextAlign.Left)
    {
        using var font = Font(size, bold);
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        var line = Fit(font, text.ReplaceLineEndings(" "), maxWidth);
        _canvas.DrawText(line, x, baseline, align, font, paint);
        return font.MeasureText(line);
    }

    /// <summary>Word-wrapped text of at most <paramref name="maxLines"/>
    /// lines. Returns the baseline after the last one.</summary>
    public float Paragraph(string text, float x, float baseline, float size, SKColor color,
        float maxWidth, int maxLines, bool bold = false, SKTextAlign align = SKTextAlign.Left)
    {
        using var font = Font(size, bold);
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        var words = new Queue<string>(text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        for (var n = 1; n <= maxLines && words.Count > 0; n++)
        {
            string line;
            if (n == maxLines)
            {
                line = Fit(font, string.Join(' ', words), maxWidth);
                words.Clear();
            }
            else
            {
                line = words.Dequeue();
                while (words.Count > 0 && font.MeasureText($"{line} {words.Peek()}") <= maxWidth)
                    line += " " + words.Dequeue();
                line = Fit(font, line, maxWidth);
            }
            _canvas.DrawText(line, x, baseline, align, font, paint);
            baseline += size * 1.4f;
        }
        return baseline;
    }

    /// <summary>A labelled button; a null action draws it disabled.</summary>
    public void Button(SKRect r, string label, string? action, bool primary = false, float size = 22)
    {
        Box(r, action is null ? Surface : primary ? Accent : Raised);
        Line(label, r.MidX, r.MidY + size * 0.36f, size,
            action is null ? Muted : primary ? OnAccent : Text, r.Width - 16, bold: true, align: SKTextAlign.Center);
        if (action is not null) Tap(r, action);
    }

    /// <summary>A button with a drawn symbol instead of a label.</summary>
    public void IconButton(SKRect r, PlexIcon icon, string? action, bool primary = false)
    {
        Box(r, action is null ? Surface : primary ? Accent : Raised);
        Icon(icon, r.MidX, r.MidY, 11, action is null ? new SKColor(0x5A, 0x61, 0x6F) : primary ? OnAccent : Text);
        if (action is not null) Tap(r, action);
    }

    /// <summary>A symbol about 2×<paramref name="s"/> across.</summary>
    public void Icon(PlexIcon icon, float cx, float cy, float s, SKColor color)
    {
        using var fill = new SKPaint { Color = color, IsAntialias = true };
        using var stroke = new SKPaint
        {
            Color = color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = s * 0.32f,
            StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round,
        };
        using var path = new SKPath();
        switch (icon)
        {
            case PlexIcon.Play:
                path.AddPoly([new(cx - s * 0.7f, cy - s), new(cx + s, cy), new(cx - s * 0.7f, cy + s)]);
                _canvas.DrawPath(path, fill);
                break;
            case PlexIcon.Pause:
                _canvas.DrawRect(cx - s * 0.75f, cy - s * 0.9f, s * 0.5f, s * 1.8f, fill);
                _canvas.DrawRect(cx + s * 0.25f, cy - s * 0.9f, s * 0.5f, s * 1.8f, fill);
                break;
            case PlexIcon.Stop:
                _canvas.DrawRect(cx - s * 0.8f, cy - s * 0.8f, s * 1.6f, s * 1.6f, fill);
                break;
            case PlexIcon.Back or PlexIcon.Previous:
                path.AddPoly([new(cx + s * 0.4f, cy - s * 0.8f), new(cx - s * 0.4f, cy), new(cx + s * 0.4f, cy + s * 0.8f)], close: false);
                _canvas.DrawPath(path, stroke);
                break;
            case PlexIcon.Next:
                path.AddPoly([new(cx - s * 0.4f, cy - s * 0.8f), new(cx + s * 0.4f, cy), new(cx - s * 0.4f, cy + s * 0.8f)], close: false);
                _canvas.DrawPath(path, stroke);
                break;
            case PlexIcon.Close:
                _canvas.DrawLine(cx - s * 0.7f, cy - s * 0.7f, cx + s * 0.7f, cy + s * 0.7f, stroke);
                _canvas.DrawLine(cx - s * 0.7f, cy + s * 0.7f, cx + s * 0.7f, cy - s * 0.7f, stroke);
                break;
            case PlexIcon.Search:
                _canvas.DrawCircle(cx - s * 0.2f, cy - s * 0.2f, s * 0.65f, stroke);
                _canvas.DrawLine(cx + s * 0.3f, cy + s * 0.3f, cx + s * 0.85f, cy + s * 0.85f, stroke);
                break;
            case PlexIcon.Home:
                path.AddPoly([new(cx - s, cy), new(cx, cy - s * 0.9f), new(cx + s, cy)], close: false);
                path.AddPoly([new(cx - s * 0.7f, cy - s * 0.1f), new(cx - s * 0.7f, cy + s * 0.85f),
                              new(cx + s * 0.7f, cy + s * 0.85f), new(cx + s * 0.7f, cy - s * 0.1f)], close: false);
                _canvas.DrawPath(path, stroke);
                break;
        }
    }

    /// <summary>A picture filling the box, cropped to it. False when the
    /// bytes aren't a readable image.</summary>
    public bool Picture(byte[]? bytes, SKRect r, float radius = 8)
    {
        if (bytes is null) return false;
        using var image = SKImage.FromEncodedData(bytes);
        if (image is null || image.Width == 0 || image.Height == 0) return false;
        var scale = Math.Max(r.Width / image.Width, r.Height / image.Height);
        var (w, h) = (r.Width / scale, r.Height / scale);
        var src = SKRect.Create((image.Width - w) / 2, (image.Height - h) / 2, w, h);
        _canvas.Save();
        using (var clip = new SKRoundRect(r, radius))
            _canvas.ClipRoundRect(clip, antialias: true);
        _canvas.DrawImage(image, src, r, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        _canvas.Restore();
        return true;
    }

    public byte[] Encode()
    {
        using var image = _surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 88);
        return data.ToArray();
    }

    /// <summary>The button shown by a video player that opens the panel: a
    /// 400 × 160 PNG with transparent corners.</summary>
    public static byte[] LauncherButton()
    {
        const int width = 400, height = 160;
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul))
                            ?? throw new InvalidOperationException("Couldn't create the button surface.");
        surface.Canvas.Clear(SKColors.Transparent);
        using (var paint = new SKPaint { Color = Background, IsAntialias = true })
            surface.Canvas.DrawRoundRect(SKRect.Create(4, 4, width - 8, height - 8), 40, 40, paint);
        using (var paint = new SKPaint { Color = Accent, IsAntialias = true })
        using (var path = new SKPath())
        using (var font = Font(72, bold: true))
        {
            path.AddPoly([new(72, 44), new(128, 80), new(72, 116)]);
            surface.Canvas.DrawPath(path, paint);
            paint.Color = Text;
            surface.Canvas.DrawText("Plex", 160, 106, SKTextAlign.Left, font, paint);
        }
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public void Dispose() => _surface.Dispose();

    private static SKFont Font(float size, bool bold) =>
        new((bold ? SemiBold : Regular).Value, size) { Subpixel = true, Edging = SKFontEdging.Antialias };

    private static string Fit(SKFont font, string text, float maxWidth)
    {
        if (font.MeasureText(text) <= maxWidth) return text;
        var length = text.Length;
        while (length > 0 && font.MeasureText(text[..length].TrimEnd() + "…") > maxWidth) length--;
        if (length > 0 && char.IsHighSurrogate(text[length - 1])) length--;
        return text[..length].TrimEnd() + "…";
    }

    private static SKTypeface Load(string file)
    {
        using var stream = typeof(PlexCanvas).Assembly.GetManifestResourceStream($"DorkNet.Fonts.{file}")
                           ?? throw new InvalidOperationException($"Embedded font {file} is missing.");
        using var data = SKData.Create(stream);
        return SKTypeface.FromData(data) ?? throw new InvalidOperationException($"Embedded font {file} can't be read.");
    }
}

public enum PlexIcon { Play, Pause, Stop, Back, Previous, Next, Close, Search, Home }
