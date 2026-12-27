using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace DorkNet.Server.Services.Plex;

/// <summary>plex.tv doesn't accept the account's token any more.</summary>
public sealed class PlexSignedOutException() : Exception("Plex no longer accepts this sign-in.");

/// <summary>
/// The parts of plex.tv behind signing in: the account, its servers, and the
/// users of its Plex Home. An admin signs in on Plex's own page; this server
/// only ever sees the token that comes back.
/// </summary>
public sealed class PlexTv
{
    public const string HttpClientName = "plex.tv";
    private const string Product = "DorkNet";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly IHttpClientFactory _http;

    public PlexTv(IConfiguration config, IHttpClientFactory http)
    {
        _http = http;
        // The same for every replica and after a restart, as Plex lists each
        // one it hasn't seen as another device.
        ClientId = "dorknet-" + Convert.ToHexStringLower(HKDF.DeriveKey(HashAlgorithmName.SHA256,
            Encoding.UTF8.GetBytes(AuthService.ConfiguredSecret(config) ?? ""), 12, salt: null, info: "DorkNet.PlexClient.v1"u8.ToArray()));
    }

    public string ClientId { get; }

    public sealed record Pin(long Id, string Code, DateTimeOffset ExpiresAt);
    public sealed record Account(string Id, string Name);
    public sealed record Address(Uri Url, bool Local, bool Relay);
    public sealed record Server(string Id, string Name, bool Owned, string Token, IReadOnlyList<Address> Addresses);
    public sealed record HomeUser(string Id, string Name, bool HasPin);

    /// <summary>A sign-in to finish at <see cref="SignInPage"/>.</summary>
    public async Task<Pin> NewPinAsync(CancellationToken ct)
    {
        using var doc = await JsonAsync(HttpMethod.Post, "api/v2/pins?strong=true", null, ct) ?? throw Odd();
        var pin = doc.RootElement;
        return new(pin.GetProperty("id").GetInt64(), Text(pin, "code") ?? throw Odd(),
            DateTimeOffset.UtcNow.AddSeconds(pin.TryGetProperty("expiresIn", out var s) && s.TryGetInt32(out var left) ? left : 900));
    }

    public string SignInPage(string code) =>
        $"https://app.plex.tv/auth#?clientID={ClientId}&code={Uri.EscapeDataString(code)}&context%5Bdevice%5D%5Bproduct%5D={Product}";

    /// <returns>Known is false once Plex forgot it; Token is null until
    /// somebody signed in.</returns>
    public async Task<(bool Known, string? Token)> CheckPinAsync(long id, string code, CancellationToken ct)
    {
        using var doc = await JsonAsync(HttpMethod.Get, string.Create(CultureInfo.InvariantCulture, $"api/v2/pins/{id}?code={Uri.EscapeDataString(code)}"), null, ct);
        return doc is null ? (false, null) : (true, Text(doc.RootElement, "authToken"));
    }

    public async Task<Account> GetAccountAsync(string token, CancellationToken ct)
    {
        using var doc = await JsonAsync(HttpMethod.Get, "api/v2/user", token, ct) ?? throw Odd();
        var user = doc.RootElement;
        return new(Text(user, "id") ?? throw Odd(), Text(user, "title") ?? Text(user, "username") ?? "Plex");
    }

    /// <summary>The servers an account can use, each with its own token.</summary>
    public async Task<IReadOnlyList<Server>> GetServersAsync(string token, CancellationToken ct)
    {
        using var doc = await JsonAsync(HttpMethod.Get, "api/v2/resources?includeHttps=1&includeRelay=1", token, ct) ?? throw Odd();
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw Odd();
        return doc.RootElement.EnumerateArray()
            .Where(r => (Text(r, "provides") ?? "").Split(',').Contains("server"))
            .Select(r => (Id: Text(r, "clientIdentifier"), Token: Text(r, "accessToken"), Entry: r))
            .Where(r => r is { Id: not null, Token: not null })
            .Select(r => new Server(r.Id!, Text(r.Entry, "name") ?? "Plex", Flag(r.Entry, "owned"), r.Token!, PlexItem.Array(r.Entry, "connections")
                .Select(c => (Url: Text(c, "uri"), Local: Flag(c, "local"), Relay: Flag(c, "relay")))
                .Where(c => Uri.TryCreate(c.Url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                .Select(c => new Address(new Uri(c.Url!.TrimEnd('/') + "/"), c.Local, c.Relay)).ToList()))
            .ToList();
    }

    /// <summary>Everyone in the account's Plex Home; empty without one.</summary>
    public async Task<IReadOnlyList<HomeUser>> GetHomeUsersAsync(string token, CancellationToken ct)
    {
        using var res = await SendAsync(HttpMethod.Get, "api/home/users", token, "application/xml", ct);
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new PlexSignedOutException();
        if (res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return [];
        if (!res.IsSuccessStatusCode) throw new PlexUnavailableException($"plex.tv answered {(int)res.StatusCode}.");
        return (await XmlAsync(res, ct)).Elements()
            .Where(u => (string?)u.Attribute("id") is { Length: > 0 })
            .Select(u => new HomeUser((string)u.Attribute("id")!, (string?)u.Attribute("title") ?? (string?)u.Attribute("username") ?? "?",
                (string?)u.Attribute("protected") is "1" or "true"))
            .ToList();
    }

    /// <summary>Acts as someone in the Home. Null when Plex refuses, which is
    /// how it answers to a wrong PIN.</summary>
    public async Task<string?> SwitchAsync(string token, string userId, string? pin, CancellationToken ct)
    {
        using var res = await SendAsync(HttpMethod.Post, $"api/home/users/{Uri.EscapeDataString(userId)}/switch{(pin is null ? "" : "?pin=" + Uri.EscapeDataString(pin))}",
            token, "application/xml", ct);
        if (res.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.UnprocessableEntity) return null;
        if (!res.IsSuccessStatusCode) throw new PlexUnavailableException($"plex.tv answered {(int)res.StatusCode}.");
        return (string?)(await XmlAsync(res, ct)).Attribute("authenticationToken") is { Length: > 0 } theirs ? theirs : throw Odd();
    }

    public async Task SignOutAsync(string token, CancellationToken ct)
    {
        using var _ = await SendAsync(HttpMethod.Delete, "api/v2/users/signout", token, "application/json", ct);
    }

    /// <returns>Null for 404.</returns>
    private async Task<JsonDocument?> JsonAsync(HttpMethod method, string path, string? token, CancellationToken ct)
    {
        using var res = await SendAsync(method, path, token, "application/json", ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        if (res.StatusCode == HttpStatusCode.Unauthorized && token is not null) throw new PlexSignedOutException();
        if (!res.IsSuccessStatusCode) throw new PlexUnavailableException($"plex.tv answered {(int)res.StatusCode}.");
        try { return JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct)); }
        catch (JsonException ex) { throw new PlexUnavailableException("plex.tv sent an unexpected answer.", ex); }
    }

    private static async Task<XElement> XmlAsync(HttpResponseMessage res, CancellationToken ct)
    {
        try { return XElement.Parse(await res.Content.ReadAsStringAsync(ct)); }
        catch (XmlException ex) { throw new PlexUnavailableException("plex.tv sent an unexpected answer.", ex); }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, string accept, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, "https://plex.tv/" + path);
        if (token is not null) req.Headers.TryAddWithoutValidation(PlexService.TokenHeader, token);
        req.Headers.TryAddWithoutValidation("X-Plex-Client-Identifier", ClientId);
        req.Headers.TryAddWithoutValidation("X-Plex-Product", Product);
        req.Headers.Accept.ParseAdd(accept);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try { return await _http.CreateClient(HttpClientName).SendAsync(req, HttpCompletionOption.ResponseContentRead, timeout.Token); }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new PlexUnavailableException("plex.tv didn't answer.", ex);
        }
    }

    private static PlexUnavailableException Odd() => new("plex.tv sent an unexpected answer.");

    /// <summary>A string or number, as Plex uses both for ids.</summary>
    private static string? Text(JsonElement e, string name) => !e.TryGetProperty(name, out var v) ? null : v.ValueKind switch
    {
        JsonValueKind.String when v.GetString() is { Length: > 0 } s => s,
        JsonValueKind.Number => v.GetRawText(),
        _ => null,
    };

    private static bool Flag(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.Number && v.GetRawText() == "1");
}
