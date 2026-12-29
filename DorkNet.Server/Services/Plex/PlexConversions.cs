namespace DorkNet.Server.Services.Plex;

/// <summary>Every slot is taken by a title someone is watching.</summary>
public sealed class PlexBusyException() : Exception("Too many titles are being converted.");

/// <summary>
/// The conversions in progress, one per title and quality however many rooms
/// and players watch it. One that nobody reads for a while (stopped, or paused for long)
/// is closed; reading on starts a new one with the same layout, so a
/// paused video carries on.
/// </summary>
public sealed class PlexConversions(PlexService plex, ILogger<PlexConversions> log) : BackgroundService
{
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(5);
    // A slot may be taken from a title that has gone quiet for this long.
    private static readonly TimeSpan IdleWhenBusy = TimeSpan.FromSeconds(45);
    // Sooner from the same title in another quality: a room that switches has
    // just left that one behind.
    private static readonly TimeSpan IdleAfterSwitch = TimeSpan.FromSeconds(10);

    private readonly Lock _lock = new();
    private readonly Dictionary<(string Library, long Title, int Kbps), Task<PlexConversion>> _open = [];

    public Task<PlexConversion> GetAsync(long ratingKey, CancellationToken ct) => GetAsync(ratingKey, 0, ct);

    /// <param name="kbps">0 for the usual bitrate.</param>
    public async Task<PlexConversion> GetAsync(long ratingKey, int kbps, CancellationToken ct)
    {
        if (kbps <= 0) kbps = plex.ConvertBitrate;
        var wanted = (plex.Library, ratingKey, kbps);
        Task<PlexConversion> task;
        PlexConversion? evicted = null;
        lock (_lock)
        {
            foreach (var (key, failed) in _open.Where(p => p.Value.IsFaulted || p.Value.IsCanceled).ToList()) _open.Remove(key);
            if (!_open.TryGetValue(wanted, out task!))
            {
                if (_open.Count >= plex.MaxConversions)
                {
                    var idle = _open.Where(p => p.Value.IsCompletedSuccessfully && p.Value.Result.IdleFor > (p.Key.Title == ratingKey ? IdleAfterSwitch : IdleWhenBusy))
                        .OrderByDescending(p => p.Value.Result.IdleFor).FirstOrDefault();
                    if (idle.Value is null) throw new PlexBusyException();
                    evicted = idle.Value.Result;
                    _open.Remove(idle.Key);
                }
                // Not tied to this request: others may be waiting on it.
                task = Task.Run(() => PlexConversion.StartAsync(plex, ratingKey, kbps, log, CancellationToken.None), CancellationToken.None);
                _ = task.ContinueWith(t => log.LogWarning(t.Exception!.GetBaseException(), "[plex] couldn't convert title {Title}", ratingKey),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                _open[wanted] = task;
            }
        }
        if (evicted is not null) await evicted.CloseAsync();
        return await task.WaitAsync(ct);
    }

    /// <summary>Writes bytes [<paramref name="from"/>, <paramref name="to"/>)
    /// of a title, also when its conversion is closed on the way: a viewer can
    /// pause for longer than one is kept.</summary>
    public async Task CopyToAsync(PlexConversion conversion, long ratingKey, int kbps, Stream output, long from, long to, CancellationToken ct)
    {
        for (var (length, stuck) = (conversion.Length, 0); ;)
        {
            var at = await conversion.CopyToAsync(output, from, to, ct);
            if (at >= to) return;
            stuck = at > from ? 0 : stuck + 1;
            from = at;
            if (stuck > 2) throw new PlexUnavailableException("The conversion keeps being closed.");
            conversion = await GetAsync(ratingKey, kbps, ct);
            if (conversion.Length != length) throw new PlexUnavailableException("The title changed on the Plex server.");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken)) await CloseAsync(c => c.IdleFor > IdleLimit);
        }
        catch (OperationCanceledException) { }
        await CloseAsync(_ => true);
    }

    private async Task CloseAsync(Func<PlexConversion, bool> which)
    {
        List<PlexConversion> closing;
        lock (_lock)
        {
            var found = _open.Where(p => p.Value.IsCompletedSuccessfully && which(p.Value.Result)).ToList();
            foreach (var (key, _) in found) _open.Remove(key);
            closing = found.Select(p => p.Value.Result).ToList();
        }
        await Task.WhenAll(closing.Select(c => c.CloseAsync()));
    }
}
