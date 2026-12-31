using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;

namespace DorkNet.Server.Services.RoomImport;

/// <summary>
/// The room converter: a separate service that turns a room saved by a later
/// game into one the 2023 client opens. It isn't part of this project (it
/// needs pieces of the game's files). What it has to answer is in
/// <c>docs/room-archive.md</c>.
/// </summary>
public sealed class RoomConverter(RoomArchiveSettings settings, IHttpClientFactory clients)
{
    public const string HttpClientName = "room-converter";
    private const string Report = "conversion.json";
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(30);

    public bool Configured => settings.Converter is not null;

    public sealed record Conversion(int Problems, List<string> Lines);

    /// <summary>Whether it answers. Never throws.</summary>
    public async Task<bool> AnswersAsync(CancellationToken ct)
    {
        if (settings.Converter is not { } at) return false;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            using var response = await clients.CreateClient(HttpClientName).GetAsync(new Uri(at, "healthz"), limit.Token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) { return false; }
    }

    /// <summary>Sends the zip of one room and writes the converted one to <paramref name="target"/>.</summary>
    public async Task<Conversion> ConvertAsync(string zip, string target, bool olderSaves, CancellationToken ct)
    {
        var at = settings.Converter ?? throw new ArchiveException("No converter is set up.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Longest);
        try
        {
            await using var file = File.OpenRead(zip);
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(at, olderSaves ? "convert?history=1" : "convert"))
            {
                Content = new StreamContent(file, 1 << 20) { Headers = { ContentType = new MediaTypeHeaderValue("application/zip") } },
            };
            using var response = await clients.CreateClient(HttpClientName)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode)
                throw new ArchiveException($"The converter couldn't convert it: {await WhyAsync(response, limit.Token)}");
            await using (var to = File.Create(target)) await response.Content.CopyToAsync(to, limit.Token);
        }
        catch (HttpRequestException e) { throw new ArchiveException("The converter can't be reached.", e); }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested) { throw new ArchiveException("The converter took too long.", e); }

        try
        {
            using var made = ZipFile.OpenRead(target);
            if (made.GetEntry(Report) is not { } entry) return new Conversion(0, []);
            await using var report = await entry.OpenAsync(ct);
            return await JsonSerializer.DeserializeAsync<Conversion>(report, JsonSerializerOptions.Web, ct) is { } c
                ? c with { Lines = c.Lines ?? [] } : new Conversion(0, []);
        }
        catch (Exception e) when (e is InvalidDataException or JsonException)
        {
            throw new ArchiveException("The converter answered with something that isn't a room.", e);
        }
    }

    private static async Task<string> WhyAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (body.RootElement.TryGetProperty("error", out var error) && error.GetString() is { Length: > 0 } why)
                return why.Length > 300 ? why[..300] : why;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { /* no reason given */ }
        return $"it answered {(int)response.StatusCode}.";
    }
}
