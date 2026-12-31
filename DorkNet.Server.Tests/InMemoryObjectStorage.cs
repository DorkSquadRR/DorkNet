using System.Collections.Concurrent;
using DorkNet.Server.Services;

namespace DorkNet.Server.Tests;

/// <summary>Object storage kept in memory. The suite runs with S3 unconfigured,
/// so tests that read or copy stored files swap this in.</summary>
internal sealed class InMemoryObjectStorage : IObjectStorage
{
    private readonly ConcurrentDictionary<string, byte[]> _objects = new(StringComparer.Ordinal);

    public bool IsS3Configured => true;

    /// <summary>Lets writes fail, like a storage server that is down.</summary>
    public bool Down { get; set; }

    /// <summary>Lets the writes of some keys fail.</summary>
    public Func<string, bool>? Refuses { get; set; }

    public Task<long> PutAsync(
        string bucket, string key, byte[] bytes, string contentType, CancellationToken ct = default)
    {
        if (Down || Refuses?.Invoke(key) == true) throw new IOException("The storage is down.");
        _objects[$"{bucket}/{key}"] = bytes;
        return Task.FromResult((long)bytes.Length);
    }

    public Task<byte[]?> GetAsync(string bucket, string key, CancellationToken ct = default) =>
        Task.FromResult(_objects.TryGetValue($"{bucket}/{key}", out var bytes) ? bytes : null);

    public Task<bool> ExistsAsync(string bucket, string key, CancellationToken ct = default) =>
        Task.FromResult(_objects.ContainsKey($"{bucket}/{key}"));
}
