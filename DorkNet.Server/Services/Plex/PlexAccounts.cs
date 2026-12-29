using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Services.Plex;

/// <summary>Something the admin can put right.</summary>
/// <param name="error">A fixed word for the page.</param>
public sealed class PlexProblemException(string error, string message) : Exception(message)
{
    public string Error { get; } = error;
}

/// <summary>
/// What an admin does with the Plex sign-in: signs in or out, picks the
/// server, the libraries players see, and the user whose history gets what
/// rooms watch. Every change is stored, noted in the audit log and in use at
/// once (<see cref="PlexConnections"/>).
///
/// The server is only looked for at the addresses Plex lists for it, and the
/// one from the environment. An address gets the token after it has named
/// itself as that server.
/// </summary>
public sealed partial class PlexAccounts(
    DorkNetDbContext db, PlexTv tv, PlexConnections connections, PlexService plex, IHttpClientFactory http,
    IDataProtectionProvider protection)
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);
    private const int MaxReason = 512; // as the audit log keeps

    private readonly ITimeLimitedDataProtector _signIns = protection.CreateProtector("DorkNet.Plex.SignIn.v1").ToTimeLimitedDataProtector();

    public sealed record Named(string Id, string Name, string? Error);
    public sealed record AccountView(string Name);
    public sealed record View(string Source, AccountView? Account, Named? Server, Named? Watcher);
    public sealed record SignIn(string Id, string Url, DateTimeOffset ExpiresAt);

    public async Task<View> ViewAsync(CancellationToken ct)
    {
        if (await RowAsync(ct) is { } row && connections.Unprotect(row.AccountToken) is not null)
            return new("account", new(row.AccountName),
                row.ServerId is null ? null : new(row.ServerId, row.ServerName ?? "", await TroubleAsync(row, ct)),
                row.WatcherId is null ? null : new(row.WatcherId, row.WatcherName ?? "", row.WatcherError));
        return connections.Environment is { } env
            ? new("environment", null, new("", env.BaseUri.Host, await TroubleAsync(null, ct)), null)
            : new("none", null, null, null);
    }

    private async Task<string?> TroubleAsync(PlexAccountEntity? row, CancellationToken ct)
    {
        try { await plex.GetAllSectionsAsync(ct); }
        catch (PlexUnavailableException ex) { return ex.Message; }
        return row is { ServerRelay: true }
            ? "Only reachable through Plex's relay, which is too slow for most videos. Turn on Remote Access on the Plex server." : null;
    }

    // ── Signing in ───────────────────────────────────────────────────────

    public async Task<SignIn> StartAsync(long adminId, CancellationToken ct)
    {
        var pin = await tv.NewPinAsync(ct);
        // Any replica can finish it, and nobody but the admin who began it.
        var id = _signIns.Protect(string.Create(CultureInfo.InvariantCulture, $"{adminId}:{pin.Id}:{pin.Code}"), pin.ExpiresAt);
        return new(id, tv.SignInPage(pin.Code), pin.ExpiresAt);
    }

    /// <returns>"waiting", "done" or "expired".</returns>
    public async Task<string> FinishAsync(long adminId, string? id, CancellationToken ct)
    {
        string[] parts;
        try { parts = _signIns.Unprotect(id ?? "").Split(':', 3); }
        catch (CryptographicException) { return "expired"; }
        if (parts[0] != adminId.ToString(CultureInfo.InvariantCulture)) return "expired";
        var (known, token) = await tv.CheckPinAsync(long.Parse(parts[1], CultureInfo.InvariantCulture), parts[2], ct);
        if (!known) return "expired";
        if (token is null) return "waiting";

        var row = await RowAsync(ct);
        if (row is not null && connections.Unprotect(row.AccountToken) == token) return "done"; // asked again
        PlexTv.Account account;
        IReadOnlyList<PlexTv.Server> servers;
        try { (account, servers) = (await tv.GetAccountAsync(token, ct), await tv.GetServersAsync(token, ct)); }
        catch (PlexSignedOutException) { return "expired"; }

        // The same account again keeps what was picked. Another one takes
        // the row over in one step, once its server has been looked for.
        if (row is null) db.PlexAccount.Add(row = new PlexAccountEntity());
        else if (row.AccountId != account.Id)
        {
            (row.ServerId, row.ServerName, row.ServerUrl, row.ServerRelay, row.ServerToken) = (null, null, null, false, null);
            Forget(row);
        }
        row.AccountId = account.Id;
        (row.AccountName, row.AccountToken) = (Short(account.Name), connections.Protect(token));
        var server = row.ServerId is null ? servers.Count == 1 ? servers[0] : null : servers.FirstOrDefault(s => s.Id == row.ServerId);
        if (server is not null && await FindAsync(server, ct) is { } address) Use(row, server, address);
        try { await SaveAsync(row, adminId, "plex_sign_in", row.AccountName, ct); }
        catch (DbUpdateConcurrencyException) { return "waiting"; } // the page asks again, and gets it from what is stored then
        return "done";
    }

    public async Task SignOutAsync(long adminId, CancellationToken ct)
    {
        if (await RowAsync(ct) is not { } row) return;
        var token = connections.Unprotect(row.AccountToken);
        db.PlexAccount.Remove(row);
        await SaveAsync(null, adminId, "plex_sign_out", row.AccountName, ct);
        if (token is null) return;
        try { await tv.SignOutAsync(token, ct); }
        catch (PlexUnavailableException) { /* forgotten here all the same */ }
    }

    // ── The server and its libraries ─────────────────────────────────────

    public async Task<IReadOnlyList<PlexTv.Server>> ServersAsync(CancellationToken ct) =>
        await tv.GetServersAsync((await SignedInAsync(ct)).Token, ct);

    public async Task PickServerAsync(long adminId, string? id, CancellationToken ct)
    {
        var (row, token) = await SignedInAsync(ct);
        var server = (await tv.GetServersAsync(token, ct)).FirstOrDefault(s => s.Id == id)
            ?? throw new PlexProblemException("no-access", "This account can't use that server any more.");
        var address = await FindAsync(server, ct)
            ?? throw new PlexProblemException("unreachable", $"{server.Name} can't be reached from here. Check that it's on and that Remote Access works.");
        Use(row, server, address);
        await SaveAsync(row, adminId, "plex_server", server.Name, ct);
    }

    public async Task<(string Server, bool All, IReadOnlyList<(PlexSection Section, bool Shared)> Items)> LibrariesAsync(CancellationToken ct)
    {
        var server = connections.Current ?? throw NoServer();
        var shared = server.Shared;
        var sections = await plex.GetAllSectionsAsync(ct);
        if (connections.Current?.Library != server.Library) throw ServerChanged(); // these may be of either
        return (server.Library, shared is null, sections.Select(s => (s, shared?.Invoke(s) ?? true)).ToList());
    }

    /// <param name="ids">Null for all, also ones added later.</param>
    /// <param name="serverId">The server the ids are of, if the caller says.</param>
    public async Task PickLibrariesAsync(long adminId, IReadOnlyCollection<string>? ids, string? serverId, CancellationToken ct)
    {
        var (row, _) = await SignedInAsync(ct);
        if (serverId is not null && row.ServerId is not null && serverId != row.ServerId)
            throw ServerChanged();
        if (row.ServerId is null || connections.Current?.Library != row.ServerId) throw NoServer();
        IReadOnlyList<PlexSection>? picked = null;
        if (ids is not null)
        {
            picked = (await plex.GetAllSectionsAsync(ct)).Where(s => ids.Contains(s.Id.ToString(CultureInfo.InvariantCulture))).ToList();
            if (picked.Count == 0) throw new PlexProblemException("none-selected", "Pick at least one library.");
        }
        row.Libraries = picked is null ? null : string.Join(',', picked.Select(s => s.Id.ToString(CultureInfo.InvariantCulture)));
        await SaveAsync(row, adminId, "plex_libraries", picked is null ? "" : string.Join(", ", picked.Select(s => s.Title)), ct);
    }

    private static PlexProblemException ServerChanged() => new("server-changed", "The Plex server was changed meanwhile. Pick the libraries again.");
    private static PlexProblemException NoServer() => new("not-signed-in", "Sign in to Plex and pick a server first.");

    /// <summary>Another server has other libraries, and its own tokens.</summary>
    private void Use(PlexAccountEntity row, PlexTv.Server server, PlexTv.Address address)
    {
        if (row.ServerId != server.Id) Forget(row);
        (row.ServerId, row.ServerName, row.ServerToken) = (server.Id, Short(server.Name), connections.Protect(server.Token));
        (row.ServerUrl, row.ServerRelay) = (address.Url.AbsoluteUri, address.Relay);
    }

    /// <summary>What was picked on one server.</summary>
    private static void Forget(PlexAccountEntity row) =>
        (row.Libraries, row.WatcherId, row.WatcherName, row.WatcherToken, row.WatcherError) = (null, null, null, null, null);

    /// <summary>Looks the server up again when it stopped answering, or when
    /// only the relay worked last time.</summary>
    public async Task FindAgainAsync(CancellationToken ct)
    {
        if (await db.PlexAccount.AsNoTracking().FirstOrDefaultAsync(a => a.Id == PlexAccountEntity.OnlyId, ct) is not { ServerId: not null } row
            || connections.Unprotect(row.AccountToken) is not { } token) return;
        if (!row.ServerRelay)
            try
            {
                await plex.GetAllSectionsAsync(ct);
                return;
            }
            catch (PlexUnavailableException) { }
        if ((await tv.GetServersAsync(token, ct)).FirstOrDefault(s => s.Id == row.ServerId) is not { } server
            || await FindAsync(server, ct) is not { } address
            || address.Url.AbsoluteUri == row.ServerUrl && server.Token == connections.Unprotect(row.ServerToken)) return;
        var (url, relay, access, now) = (address.Url.AbsoluteUri, address.Relay, connections.Protect(server.Token), DateTime.UtcNow);
        // Not over an admin's change, or another replica's find.
        await db.PlexAccount.Where(a => a.Id == row.Id && a.UpdatedAt == row.UpdatedAt).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.ServerUrl, url).SetProperty(a => a.ServerRelay, relay)
            .SetProperty(a => a.ServerToken, access).SetProperty(a => a.UpdatedAt, now), ct);
        await connections.ReloadAsync(ct);
    }

    /// <summary>The best address the server answers at, or null.</summary>
    private async Task<PlexTv.Address?> FindAsync(PlexTv.Server server, CancellationToken ct)
    {
        var known = server.Addresses.OrderBy(a => a.Relay).ThenBy(a => a.Url.Scheme != Uri.UriSchemeHttps).ThenBy(a => !a.Local);
        // The admin's own address first, which may be a private one.
        var tries = (connections.Environment is { } env ? known.Prepend(new(env.BaseUri, true, false)) : known)
            .Select(a => (Address: a, Answers: IsAtAsync(a.Url, server.Id, ct))).ToList();
        PlexTv.Address? found = null;
        foreach (var (address, answers) in tries)
            if (await answers) found ??= address;
        return found;
    }

    private async Task<bool> IsAtAsync(Uri address, string serverId, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ProbeTimeout);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(address, "identity"));
            req.Headers.Accept.ParseAdd("application/json");
            using var res = await http.CreateClient(PlexService.HttpClientName).SendAsync(req, timeout.Token);
            if (!res.IsSuccessStatusCode) return false;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(timeout.Token));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("MediaContainer", out var c)
                && c.ValueKind == JsonValueKind.Object && PlexItem.Str(c, "machineIdentifier") == serverId;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException
                                   || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    // ── Whose history ────────────────────────────────────────────────────

    public async Task<IReadOnlyList<PlexTv.HomeUser>> UsersAsync(CancellationToken ct)
    {
        var (row, token) = await SignedInAsync(ct);
        return await UsersAsync(row, token, ct);
    }

    private async Task<IReadOnlyList<PlexTv.HomeUser>> UsersAsync(PlexAccountEntity row, string token, CancellationToken ct) =>
        await tv.GetHomeUsersAsync(token, ct) is { Count: > 0 } home ? home : [new(row.AccountId, row.AccountName, false)];

    /// <param name="userId">Null for nobody.</param>
    /// <param name="pin">Used once, and neither stored nor logged.</param>
    public async Task PickWatcherAsync(long adminId, string? userId, string? pin, CancellationToken ct)
    {
        var (row, token) = await SignedInAsync(ct);
        (string? id, string? name, string? access) = (null, null, null);
        if (userId is not null)
        {
            if (row.ServerId is null) throw NoServer();
            var home = await tv.GetHomeUsersAsync(token, ct);
            if (home.Count == 0 && userId == row.AccountId) (id, name, access) = (row.AccountId, row.AccountName, connections.Unprotect(row.ServerToken));
            else
            {
                var user = home.FirstOrDefault(u => u.Id == userId) ?? throw new PlexProblemException("no-access", "That user isn't in this Plex Home any more.");
                (id, name, access) = (user.Id, Short(user.Name), await ServerTokenAsync(row, token, user, pin?.Trim(), ct));
            }
        }
        (row.WatcherId, row.WatcherName, row.WatcherError) = (id, name, null);
        row.WatcherToken = access is null ? null : connections.Protect(access);
        await SaveAsync(row, adminId, "plex_watcher", name ?? "", ct);
    }

    /// <summary>A Home user's own token only works on plex.tv; their list of
    /// servers has the one for the server.</summary>
    private async Task<string> ServerTokenAsync(PlexAccountEntity row, string token, PlexTv.HomeUser user, string? pin, CancellationToken ct)
    {
        if (user.HasPin && string.IsNullOrEmpty(pin)) throw new PlexProblemException("pin-required", $"Enter {user.Name}'s Plex PIN.");
        var theirs = user.HasPin && !Pin().IsMatch(pin!) ? null : await tv.SwitchAsync(token, user.Id, user.HasPin ? pin : null, ct);
        if (theirs is null)
            throw user.HasPin ? new PlexProblemException("pin-wrong", "Plex didn't accept that PIN.")
                : new PlexProblemException("no-access", $"Plex doesn't let this account act as {user.Name}.");
        return (await tv.GetServersAsync(theirs, ct)).FirstOrDefault(s => s.Id == row.ServerId)?.Token
            ?? throw new PlexProblemException("no-access", $"{user.Name} can't use {row.ServerName}. Share it with them in Plex first.");
    }

    [GeneratedRegex("^[0-9]{4}$")]
    private static partial Regex Pin();

    // ── Storage ──────────────────────────────────────────────────────────

    private Task<PlexAccountEntity?> RowAsync(CancellationToken ct) =>
        db.PlexAccount.FirstOrDefaultAsync(a => a.Id == PlexAccountEntity.OnlyId, ct);

    private async Task<(PlexAccountEntity Row, string Token)> SignedInAsync(CancellationToken ct) =>
        await RowAsync(ct) is { } row && connections.Unprotect(row.AccountToken) is { } token
            ? (row, token) : throw new PlexProblemException("not-signed-in", "Sign in to Plex first.");

    /// <summary>Throws <see cref="DbUpdateConcurrencyException"/> when the
    /// row was changed since it was read: asking Plex takes a while, and what
    /// it said may be about a server that isn't in use any more.</summary>
    /// <summary>At most what the audit log keeps, without half a character.</summary>
    public static string Shortened(string reason)
    {
        if (reason.Length <= MaxReason) return reason;
        var end = MaxReason - 1;
        if (char.IsHighSurrogate(reason[end - 1])) end--;
        return reason[..end] + "…";
    }

    /// <param name="reason">Empty for all libraries, or for no watcher.</param>
    private async Task SaveAsync(PlexAccountEntity? row, long adminId, string action, string reason, CancellationToken ct)
    {
        if (row is not null) row.UpdatedAt = DateTime.UtcNow;
        db.AdminActions.Add(new AdminActionEntity { AdminPlayerId = adminId, Action = action, TargetType = "system", TargetId = 0, Reason = Shortened(reason) });
        await db.SaveChangesAsync(ct);
        await connections.ReloadAsync(ct);
    }

    private static string Short(string name) => name.Length > 128 ? name[..128] : name;
}
