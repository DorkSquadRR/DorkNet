using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Services.Plex;

/// <summary>
/// Tells Plex what rooms watch, in the name of the user an admin picked, so
/// it's in that user's history and "Continue watching", and shows as playing
/// on the Plex server. Once per room, however many watch there. Without such
/// a user nothing is sent.
/// </summary>
public sealed class PlexWatching(
    PlexService plex, PlexRooms rooms, PlexConnections connections, IServiceScopeFactory scopes, TimeProvider time,
    ILogger<PlexWatching> log) : BackgroundService
{
    /// <summary>Farther than this from the room's time says nothing about it.</summary>
    private const double MaxDrift = 5;
    private static readonly TimeSpan Gone = TimeSpan.FromSeconds(30);

    private sealed record Session(PlexConnection On, PlexItem Item, string Instance, double Position, DateTimeOffset At);

    private readonly ConcurrentDictionary<(string Instance, long Title), Session> _sessions = new();
    private (int Connection, string? Error)? _told;

    /// <summary>One viewer's report. Doesn't wait for Plex.</summary>
    public async Task HeardAsync(string instance, long title, PlexViewing viewing, CancellationToken ct)
    {
        if (connections.Current is not { WatcherToken: not null } on || viewing.State is not ("playing" or "paused")
            || viewing.Position < PlexHistory.LeastSeconds || Math.Abs(viewing.Drift) > MaxDrift
            || !rooms.TakeRecording(instance, title, viewing.State)
            || await plex.GetItemAsync(title, ct) is not { } item) return;
        _sessions[(instance, title)] = new(on, item, instance, viewing.Position, time.GetUtcNow());
        _ = SendAsync(on, item, instance, viewing.State, viewing.Position);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken)) await CloseAsync();
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Ends what no report came for in a while, unless another
    /// replica got the later ones.</summary>
    public async Task CloseAsync()
    {
        foreach (var (key, session) in _sessions.Where(s => time.GetUtcNow() - s.Value.At >= Gone).ToList())
            if (_sessions.TryRemove(new(key, session)) && !(rooms.Recorded(key.Instance, key.Title) > session.At))
                await SendAsync(session.On, session.Item, session.Instance, "stopped", session.Position);
    }

    private async Task SendAsync(PlexConnection on, PlexItem item, string instance, string state, double position)
    {
        try
        {
            var room = "room-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(instance)).AsSpan(0, 8));
            var status = await plex.SendTimelineAsync(on, item, state, position, room);
            await TellAsync(on, status switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Plex no longer accepts this user. Pick them again.",
                _ when (int)status >= 400 => string.Create(CultureInfo.InvariantCulture, $"Plex answered {(int)status} to what was watched last."),
                _ => null,
            });
        }
        catch (PlexUnavailableException) { /* the server's own state says so */ }
        catch (Exception ex) { log.LogWarning(ex, "[plex] couldn't record what a room watches"); }
    }

    /// <summary>Keeps how it went for the admin page.</summary>
    private async Task TellAsync(PlexConnection on, string? error)
    {
        if (_told == (on.Number, error) || connections.Current?.Number != on.Number) return;
        if (error is not null) log.LogWarning("[plex] watching isn't recorded: {Error}", error);
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DorkNetDbContext>().PlexAccount
            .Where(a => a.Id == PlexAccountEntity.OnlyId && a.WatcherId != null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.WatcherError, error));
        _told = (on.Number, error); // or the next answer tries again
    }
}
