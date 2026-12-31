using System.Net;
using DorkNet.Server.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SkiaSharp;

namespace DorkNet.Server.Tests;

/// <summary>The website asks for pictures no wider than it shows them
/// (<c>?fit=N</c>); the game's <c>?width=N</c> still gets the whole picture.</summary>
public sealed class SmallPicturesTests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    private static byte[] Picture(int width, int height, SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        using var bitmap = new SKBitmap(width, height);
        var random = new Random(1);
        // Some noise, or it would compress to nothing.
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                bitmap.SetPixel(x, y, new SKColor((byte)(x * 255 / width), (byte)(y * 255 / height), (byte)random.Next(256)));
        using var data = bitmap.Encode(format, 95);
        return data.ToArray();
    }

    private static (int Width, int Height) SizeOf(byte[] bytes)
    {
        using var bitmap = SKBitmap.Decode(bytes);
        return (bitmap.Width, bitmap.Height);
    }

    [Fact]
    public async Task The_website_gets_small_pictures_and_the_game_the_whole_ones()
    {
        var storage = new InMemoryObjectStorage();
        await using var server = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<IObjectStorage>();
            s.AddSingleton<IObjectStorage>(storage);
        }));
        using var client = server.CreateClient(new() { BaseAddress = new Uri($"http://img.{factory.ApexDomain}") });
        var original = Picture(1000, 500);
        await PutAsync("room.png", original);

        async Task PutAsync(string name, byte[] bytes)
        {
            var (bucket, key) = BlobRouter.Route(name);
            await storage.PutAsync(bucket, key, bytes, "image/png");
        }

        async Task<(string? Type, byte[] Bytes)> GetAsync(string query)
        {
            using var response = await client.GetAsync($"/room.png{query}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.Contains("Content-Signature"));
            Assert.True(response.Headers.CacheControl!.Public);
            return (response.Content.Headers.ContentType?.MediaType, await response.Content.ReadAsByteArrayAsync());
        }

        var small = await GetAsync("?fit=320");
        Assert.Equal("image/webp", small.Type);
        Assert.Equal((320, 160), SizeOf(small.Bytes));
        Assert.True(small.Bytes.Length < original.Length / 4);
        // Rounded up to one of a few sizes, never wider than the picture.
        Assert.Equal((320, 160), SizeOf((await GetAsync("?fit=200")).Bytes));
        Assert.Equal(original, (await GetAsync("?fit=99999")).Bytes);

        foreach (var query in new[] { "", "?width=320", "?width=320&sig=p1", "?fit=0", "?fit=big" })
            Assert.Equal(original, (await GetAsync(query)).Bytes);

        // Another picture under the same name.
        await PutAsync("room.png", Picture(800, 800));
        Assert.Equal((320, 320), SizeOf((await GetAsync("?fit=320")).Bytes));
    }

    [Fact]
    public async Task The_website_waits_for_a_slow_storage()
    {
        var picture = Picture(100, 100);
        await using var server = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<IObjectStorage>();
            s.AddSingleton<IObjectStorage>(new SlowStorage(picture));
        }));
        using var client = server.CreateClient(new() { BaseAddress = new Uri($"http://img.{factory.ApexDomain}") });
        var website = client.GetByteArrayAsync("/slow.png?fit=640");
        var game = client.GetByteArrayAsync("/slow.png");
        Assert.Equal(picture, await website);
        Assert.NotEqual(picture, await game);
    }

    /// <summary>Needs longer than the game waits.</summary>
    private sealed class SlowStorage(byte[] bytes) : IObjectStorage
    {
        public bool IsS3Configured => true;
        public Task<long> PutAsync(string bucket, string key, byte[] data, string contentType, CancellationToken ct = default) => Task.FromResult((long)data.Length);
        public Task<bool> ExistsAsync(string bucket, string key, CancellationToken ct = default) => Task.FromResult(true);
        public async Task<byte[]?> GetAsync(string bucket, string key, CancellationToken ct = default)
        {
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            return bytes;
        }
    }

    [Fact]
    public async Task What_cannot_be_made_smaller_stays_as_it_is()
    {
        using var pictures = new SmallPictures();
        Assert.Null(await pictures.GetAsync([1, 2, 3], 64));
        Assert.Null(await pictures.GetAsync(Picture(64, 64), 64));
        Assert.NotNull(await pictures.GetAsync(Picture(65, 65), 64));
        Assert.NotNull(await pictures.GetAsync(Picture(400, 300, SKEncodedImageFormat.Jpeg), 128));
    }
}
