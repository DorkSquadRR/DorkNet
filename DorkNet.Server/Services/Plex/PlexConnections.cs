using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Services.Plex;

/// <summary>A Plex server and how to use it.</summary>
/// <param name="Library">Whose titles these are: the server's id, or empty
/// for the one from the environment. Title numbers mean nothing without it.</param>
/// <param name="Shared">Whether players see a library; null for all.</param>
/// <param name="WatcherToken">For the user whose history gets what rooms
/// watch; null when nobody's does.</param>
public sealed record PlexConnection(
    Uri BaseUri, string Token, string Library, Func<PlexSection, bool>? Shared, string? WatcherToken = null)
{
    private static int _made;

    /// <summary>Different for each one, for what is cached from it.</summary>
    public int Number { get; } = Interlocked.Increment(ref _made);
}

/// <summary>
/// The Plex server in use: the one an admin signed in to
/// (<see cref="PlexAccounts"/>), else <c>DorkNet:Plex:BaseUrl</c>,
/// <c>Token</c> and <c>Libraries</c> from the environment, else none.
///
/// Another replica's change is picked up within <see cref="Interval"/>. When
/// the server stops answering at its address, a new one is looked up.
/// </summary>
public sealed class PlexConnections : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    private const int RoundsPerCheck = 8;

    private readonly IServiceScopeFactory? _scopes;
    private readonly IDataProtector? _protector;
    private readonly ILogger<PlexConnections> _log;
    private readonly SemaphoreSlim _loading = new(1);
    private volatile PlexConnection? _current;
    private DateTime? _loaded;

    public PlexConnections(IConfiguration config, ILogger<PlexConnections> log,
        IServiceScopeFactory? scopes = null, IDataProtectionProvider? protection = null)
    {
        (_log, _scopes) = (log, scopes);
        _protector = protection?.CreateProtector("DorkNet.Plex.Tokens.v1");
        _current = Environment = FromEnvironment(config, log);
    }

    public PlexConnection? Environment { get; }
    public PlexConnection? Current => _current;

    public string Protect(string token) => _protector!.Protect(token);

    /// <summary>Null when there is none, or when the server secret changed
    /// since: then it's as if nobody signed in.</summary>
    public string? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return null;
        try { return _protector!.Unprotect(stored); }
        catch (CryptographicException) { return null; }
    }

    /// <summary>Uses what is stored now. One at a time, or an older answer
    /// could replace a newer one.</summary>
    public async Task ReloadAsync(CancellationToken ct)
    {
        await _loading.WaitAsync(ct);
        try { await LoadAsync(ct); }
        finally { _loading.Release(); }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        await using var scope = _scopes!.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<DorkNetDbContext>()
            .PlexAccount.AsNoTracking().FirstOrDefaultAsync(a => a.Id == PlexAccountEntity.OnlyId, ct);
        if (_loaded == row?.UpdatedAt) return;
        _current = Stored(row) ?? Environment;
        _loaded = row?.UpdatedAt;
        if (row is { ServerId: not null } && _current == Environment)
            _log.LogWarning("[plex] the stored sign-in can't be read (was the server secret changed?); an admin has to sign in to Plex again");
        else _log.LogInformation("[plex] using {Server}", _current is null ? "no server" : _current.BaseUri.Authority);
    }

    private PlexConnection? Stored(PlexAccountEntity? row)
    {
        if (row is not { ServerId: { } id } || Unprotect(row.ServerToken) is not { } token
            || !Uri.TryCreate(row.ServerUrl, UriKind.Absolute, out var url)) return null;
        var shared = row.Libraries?.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => long.Parse(l, CultureInfo.InvariantCulture)).ToHashSet();
        return new(url, token, id, shared is null ? null : s => shared.Contains(s.Id), Unprotect(row.WatcherToken));
    }

    private static PlexConnection? FromEnvironment(IConfiguration config, ILogger log)
    {
        var (baseUrl, token) = (config["DorkNet:Plex:BaseUrl"]?.Trim(), config["DorkNet:Plex:Token"]?.Trim());
        if (string.IsNullOrEmpty(baseUrl) && string.IsNullOrEmpty(token)) return null;
        if (string.IsNullOrEmpty(token) || !Uri.TryCreate(baseUrl?.TrimEnd('/') + "/", UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps)
        {
            log.LogWarning("[plex] ignored: DorkNet:Plex:BaseUrl (http/https) and DorkNet:Plex:Token must both be set");
            return null;
        }
        var names = (config["DorkNet:Plex:Libraries"] ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(url, token, "", names.Count == 0 ? null : s => names.Contains(s.Title));
    }

    /// <summary>Before the first request, so nobody is told there is no Plex.</summary>
    public override async Task StartAsync(CancellationToken ct)
    {
        await RoundAsync(check: false, ct);
        await base.StartAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            for (var round = 1; await timer.WaitForNextTickAsync(stoppingToken); round++)
                await RoundAsync(check: round % RoundsPerCheck == 0, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task RoundAsync(bool check, CancellationToken ct)
    {
        try
        {
            await ReloadAsync(ct);
            if (!check || Current is not { Library.Length: > 0 }) return;
            await using var scope = _scopes!.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PlexAccounts>().FindAgainAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "[plex] couldn't check the connection");
        }
    }
}
