using System.Text.Json;
using DorkNet.Server.Data.Entities;
using Microsoft.AspNetCore.Hosting;

namespace DorkNet.Server.Tests;

/// <summary>The website can't tell from its own address whether the server
/// names its hosts <c>img.{apex}</c> or <c>img-{apex}</c>, so the API sends
/// whole picture addresses.</summary>
public sealed class PublicSitePicturesTests : IClassFixture<DorkNetServerFactory>
{
    private readonly DorkNetServerFactory _factory;

    public PublicSitePicturesTests(DorkNetServerFactory factory) => _factory = factory;

    [Theory]
    [InlineData("dot", "https://img.dork.test/", 9_700_001)]
    [InlineData("hyphen", "https://img-dork.test/", 9_700_002)]
    public async Task Pictures_are_on_the_servers_own_image_host(string hostStyle, string images, long id)
    {
        var name = $"pics{Guid.NewGuid():N}"[..16];
        await using var server = _factory.WithWebHostBuilder(b => b.UseSetting("Domain:HostStyle", hostStyle));
        using var site = server.CreateClient(new() { BaseAddress = new Uri($"http://{_factory.ApexDomain}") });
        await _factory.AddAsync(
            new PlayerEntity { Id = id, Username = name, DisplayName = name, ProfileImageName = "face 1.jpg" },
            new PlayerEntity { Id = id + 50_000, Username = name + "b", DisplayName = name + "b", ProfileImageName = "" },
            new RoomEntity
            {
                Name = name, Description = "", CreatorPlayerId = id, ImageName = "room.jpg",
                Accessibility = 1, VisitorCount = 2,
            },
            new PhotoEntity { UploaderPlayerId = id, BlobName = $"{name}.jpg", IsPublic = true, TaggedPlayerIdsCsv = $"{id}" });

        var player = await GetAsync($"players/{id}");
        Assert.Equal(images + "face%201.jpg", player.GetProperty("profileImageUrl").GetString());

        var found = (await GetAsync($"players/search?q={name}")).EnumerateArray()
            .ToDictionary(p => p.GetProperty("id").GetInt64(), p => p.GetProperty("profileImageUrl").GetString());
        Assert.Equal(images + "face%201.jpg", found[id]);
        Assert.Null(found[id + 50_000]);

        Assert.Equal(images + "room.jpg", Assert.Single((await GetAsync($"rooms/search?q={name}")).EnumerateArray()).GetProperty("imageUrl").GetString());
        Assert.Equal(images + "room.jpg", Assert.Single((await GetAsync($"players/{id}/rooms")).EnumerateArray()).GetProperty("imageUrl").GetString());

        var photo = Assert.Single((await GetAsync($"players/{id}/photos")).EnumerateArray());
        Assert.Equal(images + $"{name}.jpg", photo.GetProperty("imageUrl").GetString());
        Assert.Equal(images + "face%201.jpg", photo.GetProperty("uploaderProfileImageUrl").GetString());
        Assert.Equal(images + "face%201.jpg", Assert.Single(photo.GetProperty("taggedPlayers").EnumerateArray()).GetProperty("profileImageUrl").GetString());

        async Task<JsonElement> GetAsync(string path) =>
            JsonDocument.Parse(await site.GetStringAsync($"/api/site/v1/{path}")).RootElement;
    }
}
