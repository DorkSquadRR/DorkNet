using System.Security.Cryptography;
using Microsoft.Extensions.Caching.Memory;
using SkiaSharp;

namespace DorkNet.Server.Services;

/// <summary>
/// Pictures for the website, no wider than the page shows them
/// (<c>?fit=480</c> on the image host). The game's own
/// <c>?width=N</c> stays without effect, see <see cref="ImageTransformService"/>.
/// </summary>
public sealed class SmallPictures : IDisposable
{
    /// <summary>A request gets the next of these widths, so nobody can make
    /// the server draw one picture in a thousand sizes.</summary>
    private static readonly int[] Widths = [64, 128, 192, 320, 480, 640, 960, 1280];

    /// <summary>Drawing one takes four bytes per pixel.</summary>
    private const long MaxPixels = 40_000_000;

    private readonly MemoryCache _made = new(new MemoryCacheOptions { SizeLimit = 64 * 1024 * 1024 });

    /// <summary>A page asks for dozens at once; leave the game some processors.</summary>
    private readonly SemaphoreSlim _drawing = new(Math.Max(1, Environment.ProcessorCount / 2));

    /// <summary>The picture as WebP, or null when the original is the better
    /// answer: already small, moving, turned by its camera data, or not a
    /// picture at all.</summary>
    public async Task<byte[]?> GetAsync(byte[] source, int width, CancellationToken ct = default)
    {
        width = Widths.FirstOrDefault(w => w >= width, Widths[^1]);
        // By content: a file can be replaced under the same name.
        var key = (Convert.ToHexString(SHA256.HashData(source)), width);
        if (_made.TryGetValue(key, out byte[]? made)) return made;

        await _drawing.WaitAsync(ct);
        try
        {
            if (_made.TryGetValue(key, out made)) return made;
            made = await Task.Run(() => Draw(source, width), ct);
            _made.Set(key, made, new MemoryCacheEntryOptions
            {
                Size = 256 + (made?.Length ?? 0),
                SlidingExpiration = TimeSpan.FromHours(6),
            });
            return made;
        }
        finally
        {
            _drawing.Release();
        }
    }

    private static byte[]? Draw(byte[] source, int width)
    {
        using var data = SKData.CreateCopy(source);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.FrameCount > 1 || codec.EncodedOrigin != SKEncodedOrigin.TopLeft) return null;
        var size = codec.Info;
        if (size.Width <= width || (long)size.Width * size.Height > MaxPixels) return null;

        using var full = SKBitmap.Decode(codec);
        if (full is null) return null;
        var height = Math.Max(1, (int)Math.Round((double)size.Height * width / size.Width));
        using var small = full.Resize(new SKImageInfo(width, height, full.ColorType, full.AlphaType),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        if (small is null) return null;
        using var encoded = small.Encode(SKEncodedImageFormat.Webp, 82);
        return encoded is null || encoded.Size >= source.Length ? null : encoded.ToArray();
    }

    public void Dispose()
    {
        _made.Dispose();
        _drawing.Dispose();
    }
}
