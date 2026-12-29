using DorkNet.Server.Startup;

namespace DorkNet.Server.Tests;

/// <summary>Request bodies go to the server log and the admin panel's
/// request log. Nothing that lets someone sign in may be readable there.</summary>
public class RequestLogRedactionTests
{
    [Theory]
    [InlineData("{\"NewPassword\":\"hunter2\"}")]
    [InlineData("{\"Password\": \"hunter2\"}")]
    [InlineData("{\"User\":\"12\",\"Pin\":\"hunter2\"}")]
    [InlineData("{\"refresh_token\":\"hunter2\"}")]
    [InlineData("{\"User\":\"\\u0061\",\"P\\u0069n\":\"hunter2\"}")]
    [InlineData("{\"N\\u0065wPassw\\u006frd\" : \"a\\\"hunter2\"}")]
    [InlineData("\"{ \"P\\u0069n\":\"hunter2\"}")] // no JSON, but still a PIN
    [InlineData("{\"User\":\"a\\\\\",\"P\\u0069n\":\"hunter2\"}")]
    [InlineData("{\"X-Plex-Token\":\"hunter2\"}")]
    [InlineData("{\"Password\":\"a\\\"hunter2\"}")]
    [InlineData("oldPassword=hunter2&newPassword=hunter2")]
    [InlineData("grant_type=refresh_token&refresh_token=hunter2&platform=0")]
    [InlineData("login_token=hunter2")]
    public void Secrets_are_masked(string body)
    {
        var logged = RequestTracingExtensions.RedactSecrets(body)!;
        Assert.DoesNotContain("hunter2", logged);
        Assert.Contains("***", logged);
    }

    [Fact]
    public void A_pin_sent_as_a_number_is_masked() =>
        Assert.Equal("{\"Pin\":\"***\",\"User\":\"12\"}",
            RequestTracingExtensions.RedactSecrets("{\"Pin\":1234,\"User\":\"12\"}"));

    [Theory]
    [InlineData("\"]}")]
    [InlineData("")] // cut off
    public void Long_texts_full_of_quotes_take_no_time(string end)
    {
        var body = "{\"items\":[\"" + string.Concat(Enumerable.Repeat("\\\"", 200_000)) + end;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(body, RequestTracingExtensions.RedactSecrets(body));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 5);
    }

    [Theory]
    [InlineData("{\"Pinned\":\"yes\",\"Tokens\":500,\"password_confirmed_at\":\"today\"}")]
    [InlineData("{\"N\\u0061me\":\"P\\u0069n\",\"Tags\":[\"a\\\\\",\"pin\"]}")]
    [InlineData("shipping=1&spin=2&grant_type=password&username=sam")]
    public void Everything_else_stays_readable(string body) =>
        Assert.Equal(body, RequestTracingExtensions.RedactSecrets(body));
}
