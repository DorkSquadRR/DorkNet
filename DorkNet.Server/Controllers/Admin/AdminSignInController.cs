using System.Text.Json;
using DorkNet.Server.Auth;
using DorkNet.Server.Data;
using DorkNet.Server.Services;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DorkNet.Server.Controllers.Admin;

/// <summary>
/// What the Settings page shows about sign-in with an OpenID Connect provider
/// (<see cref="ExternalSignInOptions"/>). Read only: the values come from the
/// server's environment. The client secret is never sent, only whether there
/// is one.
/// </summary>
[ApiController]
[Route("api/admin/v1/settings/sign-in")]
[Authorize]
[AdminOnly]
public class AdminSignInController(
    DorkNetDbContext db,
    IOptions<ExternalSignInOptions> options,
    IOptionsMonitor<OpenIdConnectOptions> provider,
    DownloadsService downloads,
    DomainConfig domain) : ControllerBase
{
    private static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(5);

    [HttpGet]
    public async Task<ActionResult> Get(CancellationToken ct)
    {
        var o = options.Value;
        return Ok(new
        {
            Configured = o.IsConfigured,
            o.DisplayName,
            o.Authority,
            o.ClientId,
            HasClientSecret = o.ClientSecret.Length > 0,
            Scopes = o.Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            o.UseUserInfoEndpoint,
            DownloadsNeedSignIn = downloads.RequireSignIn,
            // Sign-in returns to the host it started on, so each needs its own.
            WebsiteCallback = domain.Url("", ExternalSignIn.CallbackPath),
            AdminCallback = $"{domain.Scheme}://{Request.Host}{ExternalSignIn.CallbackPath}",
            LinkedPlayers = await db.ExternalLogins.Select(l => l.PlayerId).Distinct().CountAsync(ct),
            Problem = o.IsConfigured ? await CheckAsync(ct) : null,
        });
    }

    /// <summary>Reads the provider's discovery document the way a sign-in
    /// does. Null when it answers as it should.</summary>
    private async Task<string?> CheckAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(CheckLimit);
        try
        {
            var oidc = provider.Get(ExternalSignIn.OidcScheme);
            using var response = await oidc.Backchannel.GetAsync(oidc.MetadataAddress, limit.Token);
            if (!response.IsSuccessStatusCode) return $"It answered {(int)response.StatusCode}.";
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(limit.Token));
            return body.RootElement.ValueKind == JsonValueKind.Object
                && body.RootElement.TryGetProperty("authorization_endpoint", out _)
                ? null
                : "It answered, but not like a sign-in provider.";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return "It took too long to answer."; }
        catch (HttpRequestException) { return "It can't be reached."; }
        catch (JsonException) { return "It answered, but not like a sign-in provider."; }
    }
}
