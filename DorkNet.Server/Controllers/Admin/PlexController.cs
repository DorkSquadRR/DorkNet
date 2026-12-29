using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using DorkNet.Server.Auth;
using DorkNet.Server.Services.Plex;

namespace DorkNet.Server.Controllers.Admin;

/// <summary>
/// The Plex sign-in on the admin panel: the account, its server, the
/// libraries players see, and the user whose history gets what rooms watch.
/// Until someone signs in, the server from the environment is used, if any.
///
/// A problem the admin can solve is 422 with a fixed <c>Error</c> word and a
/// sentence to show; 502 when plex.tv doesn't answer. No token is ever part
/// of an answer. Ids are strings, as Plex's don't all fit a JavaScript number.
/// </summary>
[ApiController]
[Route("api/admin/v1/plex")]
[Authorize]
[AdminOnly]
[PlexProblems]
[RequestSizeLimit(16 * 1024)]
public sealed class PlexController(PlexAccounts accounts) : ControllerBase
{
    public sealed record CheckRequest(string? Id);
    public sealed record ServerRequest(string? Id);
    /// <param name="Ids">Null for all, also ones added later.</param>
    /// <param name="Server">The server they were read from, as ids repeat
    /// between servers. Refused when another one is in use by now.</param>
    public sealed record LibrariesRequest(IReadOnlyList<string>? Ids, string? Server = null);
    /// <param name="User">Null for nobody.</param>
    /// <param name="Pin">Only for a user who has one. A string, so the
    /// request log masks it.</param>
    public sealed record WatcherRequest(string? User, string? Pin);

    private long Me => this.RequireCurrentPlayerId();

    /// <summary>GET api/admin/v1/plex</summary>
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(await accounts.ViewAsync(ct));

    /// <summary>POST api/admin/v1/plex/sign-in: Url is where the admin signs
    /// in; ask <see cref="Check"/> with Id until that is done.</summary>
    [HttpPost("sign-in")]
    public async Task<IActionResult> SignIn(CancellationToken ct) => Ok(await accounts.StartAsync(Me, ct));

    /// <summary>POST api/admin/v1/plex/sign-in/check: State is "waiting",
    /// "done" or "expired". Not more than once a second.</summary>
    [HttpPost("sign-in/check")]
    public async Task<IActionResult> Check([FromBody] CheckRequest body, CancellationToken ct) =>
        Ok(new { State = await accounts.FinishAsync(Me, body.Id, ct) });

    [HttpDelete]
    public async Task<IActionResult> Delete(CancellationToken ct)
    {
        await accounts.SignOutAsync(Me, ct);
        return NoContent();
    }

    [HttpGet("servers")]
    public async Task<IActionResult> Servers(CancellationToken ct) =>
        Ok((await accounts.ServersAsync(ct)).Select(s => new { s.Id, s.Name, s.Owned }));

    [HttpPut("server")]
    public async Task<IActionResult> Server([FromBody] ServerRequest body, CancellationToken ct)
    {
        await accounts.PickServerAsync(Me, body.Id, ct);
        return Ok(await accounts.ViewAsync(ct));
    }

    [HttpGet("libraries")]
    public async Task<IActionResult> Libraries(CancellationToken ct)
    {
        var (server, all, items) = await accounts.LibrariesAsync(ct);
        return Ok(new
        {
            Server = server,
            All = all,
            Items = items.Select(i => new { Id = i.Section.Id.ToString(CultureInfo.InvariantCulture), i.Section.Title, i.Section.Type, i.Shared }),
        });
    }

    [HttpPut("libraries")]
    public async Task<IActionResult> Libraries([FromBody] LibrariesRequest body, CancellationToken ct)
    {
        await accounts.PickLibrariesAsync(Me, body.Ids, body.Server, ct);
        return NoContent();
    }

    /// <summary>GET api/admin/v1/plex/users: the account's Plex Home, or the
    /// account alone without one.</summary>
    [HttpGet("users")]
    public async Task<IActionResult> Users(CancellationToken ct) => Ok(await accounts.UsersAsync(ct));

    [HttpPut("watcher")]
    public async Task<IActionResult> Watcher([FromBody] WatcherRequest body, CancellationToken ct)
    {
        await accounts.PickWatcherAsync(Me, body.User, body.Pin, ct);
        return Ok(await accounts.ViewAsync(ct));
    }
}

[AttributeUsage(AttributeTargets.Class)]
internal sealed class PlexProblemsAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        // Somebody else saved something since this request began.
        var changed = context.Exception is DbUpdateConcurrencyException;
        (int status, string error)? answer = context.Exception switch
        {
            _ when changed => (StatusCodes.Status422UnprocessableEntity, "server-changed"),
            PlexProblemException problem => (StatusCodes.Status422UnprocessableEntity, problem.Error),
            PlexSignedOutException => (StatusCodes.Status422UnprocessableEntity, "not-signed-in"),
            PlexUnavailableException => (StatusCodes.Status502BadGateway, "plex-unavailable"),
            _ => null,
        };
        if (answer is not var (code, word)) return;
        context.Result = new ObjectResult(new { Error = word, Message = changed ? "The Plex settings were changed meanwhile. Check them and try again." : context.Exception.Message }) { StatusCode = code };
        context.ExceptionHandled = true;
    }
}
