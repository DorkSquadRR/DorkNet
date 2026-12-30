using DorkNet.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DorkNet.Server.Controllers.API.Statsig;

/// <summary>
/// Statsig's client API, for the SDK inside the game. The client mod points
/// the SDK here instead of at statsigapi.net; a client without the mod never
/// calls it. Anonymous because the SDK starts before the player signs in and
/// sends Statsig's own key, not a session. The answer is the same for everyone
/// and holds nothing private.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("statsig/v1")]
public class StatsigController(ServerSettingsService serverSettings) : ControllerBase
{
    /// <summary>Every test the admins have set. The client asks at startup and
    /// again when the player signs in, and keeps the last answer on disk, so an
    /// empty answer is what clears an old one.</summary>
    [HttpPost("initialize")]
    public async Task<IActionResult> Initialize()
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(SplitTests.ToStatsig((await serverSettings.GetSplitTestsAsync()).Overrides));
    }

    /// <summary>The SDK's log of which tests a player saw. Values are set by
    /// hand here, so there is no experiment to measure and the log is dropped.
    /// It still answers 200: after anything else the SDK keeps the events and sends
    /// them again.</summary>
    [HttpPost("rgstr")]
    public IActionResult LogEvents() => Ok(new Dictionary<string, bool> { ["success"] = true });
}
