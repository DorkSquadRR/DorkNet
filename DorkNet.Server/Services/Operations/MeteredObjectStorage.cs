using System.Diagnostics;

namespace DorkNet.Server.Services.Operations;

/// <summary>Counts how often object storage works, how often it fails and how
/// long it takes, so the admin dashboard can say "uploads are failing" from
/// what players actually experienced.</summary>
public sealed class MeteredObjectStorage(ObjectStorageService inner, OperationsRecorder recorder) : IObjectStorage
{
    public bool IsS3Configured => inner.IsS3Configured;

    public Task<long> PutAsync(string bucket, string key, byte[] bytes, string contentType, CancellationToken ct = default) =>
        // Callers put their own time limit on uploads through ct, so a
        // cancelled write is a write that failed.
        MeterAsync(write: true, () => inner.PutAsync(bucket, key, bytes, contentType, ct), CancellationToken.None);

    public Task<byte[]?> GetAsync(string bucket, string key, CancellationToken ct = default) =>
        // A cancelled read is a player who stopped waiting, not a fault.
        MeterAsync(write: false, () => inner.GetAsync(bucket, key, ct), ct);

    public Task<bool> ExistsAsync(string bucket, string key, CancellationToken ct = default) =>
        inner.ExistsAsync(bucket, key, ct);

    private async Task<T> MeterAsync<T>(bool write, Func<Task<T>> call, CancellationToken abandoned)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var result = await call();
            recorder.Storage(write, ok: true, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return result;
        }
        catch (Exception ex) when (!abandoned.IsCancellationRequested)
        {
            recorder.Storage(write, ok: false, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                $"{ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }
}
