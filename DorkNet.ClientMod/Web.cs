using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;

namespace DorkNet.ClientMod;

/// <summary>Requests to the game's server, away from the main thread. The
/// Quest build has its own version, which uses the game's HTTP client.</summary>
internal static class Web
{
    private static HttpClient? _http;

    /// <summary>A body makes it a POST; a picture needs no token. <paramref name="done"/> gets the
    /// status, or 0 with the problem, on any thread.</summary>
    public static void Send(string url, string? token, string? body, Action<int, byte[], string?> done)
    {
        var http = _http ??= Create();
        Task.Run(async () =>
        {
            var (status, content, problem) = (0, Array.Empty<byte>(), (string?)null);
            try
            {
                using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, url);
                if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                foreach (var (name, value) in AccessKey.For(request.RequestUri?.Scheme, request.RequestUri?.Host))
                    request.Headers.TryAddWithoutValidation(name, value);
                if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using var response = await http.SendAsync(request).ConfigureAwait(false);
                content = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                status = (int)response.StatusCode;
            }
            catch (Exception ex) { problem = ex.Message; }
            done(status, content, problem);
        });
    }

    private static HttpClient Create()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false }; // the session goes to its own server only
        if (Mod.Cfg.EnableTlsTrustBypass) handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    }
}
