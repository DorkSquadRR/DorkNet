using DorkNet.Server.Startup;

namespace DorkNet.Server.Tests;

public sealed class StaticHostTests
{
    [Theory]
    [InlineData("/", "./")]
    [InlineData("/players", "./")]
    [InlineData("/players/12", "../")]
    [InlineData("/players/", "../")]
    [InlineData("/a/b/c", "../../")]
    public void A_page_opened_at_a_deeper_address_still_finds_its_files(string path, string prefix)
    {
        const string html = """<link href="./brand/x.svg"><link href="https://example.com/a.css"><script src="./assets/a.js"></script>""";
        Assert.Equal(html.Replace("\"./", $"\"{prefix}"), StaticHostExtensions.IndexFor(path, html));
    }
}
