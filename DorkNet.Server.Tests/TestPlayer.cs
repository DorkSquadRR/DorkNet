using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using DorkNet.Server.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace DorkNet.Server.Tests;

/// <summary>A signed-in player who sends requests the way the 2023 client does:
/// form fields, or a JSON body.</summary>
public sealed class TestPlayer(HttpClient client, GameClientSession session, string apex) : IDisposable
{
    public long Id => session.PlayerId;

    public static Task<TestPlayer> SignInAsync(DorkNetServerFactory factory) =>
        SignInAsync(factory, factory.ApexDomain);

    public static async Task<TestPlayer> SignInAsync(WebApplicationFactory<Program> server, string apex)
    {
        var client = server.CreateClient(new() { AllowAutoRedirect = false });
        var session = await GameClientSessionFactory.CreateAsync(client, apex);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return new TestPlayer(client, session, apex);
    }

    public Task<(int Status, JsonElement Body)> GetAsync(string host, string path) =>
        SendAsync(HttpMethod.Get, host, path, null);

    public Task<(int Status, JsonElement Body)> FormAsync(
        HttpMethod method, string host, string path, params (string Key, object? Value)[] fields) =>
        SendAsync(method, host, path, new FormUrlEncodedContent(
            fields.Select(f => KeyValuePair.Create(f.Key, f.Value?.ToString() ?? string.Empty))));

    public Task<(int Status, JsonElement Body)> JsonAsync(HttpMethod method, string host, string path, object body) =>
        SendAsync(method, host, path, new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));

    public async Task<(int Status, JsonElement Body)> SendAsync(HttpMethod method, string host, string path, HttpContent? content)
    {
        using var request = new HttpRequestMessage(method, $"http://{host}.{apex}/{path}") { Content = content };
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode < 500, $"{method} {path} -> {(int)response.StatusCode}: {text}");
        try
        {
            return ((int)response.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
        }
        catch (JsonException)
        {
            return ((int)response.StatusCode, default);
        }
    }

    public void Dispose() => client.Dispose();
}

public static class TestHelpers
{
    /// <summary>The value of an answer that must be a success.</summary>
    public static JsonElement Value((int Status, JsonElement Body) answer)
    {
        Assert.Equal(200, answer.Status);
        Assert.True(Prop(answer.Body, "success").GetBoolean(), answer.Body.ToString());
        return Prop(answer.Body, "value");
    }

    /// <summary>A property by name, ignoring case: the client's readers accept
    /// more than one casing.</summary>
    public static JsonElement Prop(JsonElement element, string name) => element.EnumerateObject()
        .First(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    public static async Task<T> DbAsync<T>(this DorkNetServerFactory factory, Func<DorkNetDbContext, Task<T>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<DorkNetDbContext>());
    }

    /// <summary>Add rows and save them. Returns the first one.</summary>
    public static Task<T> AddAsync<T>(this DorkNetServerFactory factory, T first, params object[] more) where T : class =>
        factory.DbAsync(async db =>
        {
            db.Add(first);
            db.AddRange(more);
            await db.SaveChangesAsync();
            return first;
        });
}
