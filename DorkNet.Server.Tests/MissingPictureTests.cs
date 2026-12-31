using System.Text;

namespace DorkNet.Server.Tests;

/// <summary>What the image host sends for a picture it doesn't have. The game
/// shows a red question mark for one it can't read.</summary>
public sealed class MissingPictureTests(DorkNetServerFactory factory) : IClassFixture<DorkNetServerFactory>
{
    [Fact]
    public async Task It_is_an_empty_picture_the_game_can_read()
    {
        using var client = factory.CreateClient();
        client.BaseAddress = new Uri($"http://img.{factory.ApexDomain}");

        var png = await client.GetByteArrayAsync("/not-there.png");

        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], png[..8]);
        var parts = new List<string>();
        for (var at = 8; at < png.Length;)
        {
            var length = (png[at] << 24) | (png[at + 1] << 16) | (png[at + 2] << 8) | png[at + 3];
            var body = png.AsSpan(at + 4, 4 + length);
            parts.Add(Encoding.ASCII.GetString(body[..4]));
            var sum = png.AsSpan(at + 8 + length, 4);
            Assert.Equal(Crc32(body), ((uint)sum[0] << 24) | ((uint)sum[1] << 16) | ((uint)sum[2] << 8) | sum[3]);
            at += 12 + length;
        }
        Assert.Equal(["IHDR", "IDAT", "IEND"], parts);
    }

    /// <summary>The names the game itself puts on a club or room without a picture.</summary>
    [Theory]
    [InlineData("DefaultClubImage2k.jpg")]
    [InlineData("DefaultRoomImage.jpg")]
    public async Task The_games_default_pictures_are_real_ones(string name)
    {
        using var client = factory.CreateClient();
        client.BaseAddress = new Uri($"http://img.{factory.ApexDomain}");

        var answer = await client.GetAsync($"/{name}");

        Assert.Equal("image/jpeg", answer.Content.Headers.ContentType?.MediaType);
        Assert.True((await answer.Content.ReadAsByteArrayAsync()).Length > 1000);
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }
}
