using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DorkNet.Server.Controllers.API.Apple;

/// <summary>
/// The Apple Music free-trial promotion. The codes were issued by Apple to Rec
/// Room, so a private server has none to give out: the promotion is reported as
/// off, which is what hides the banner, and a code request says so.
/// </summary>
[ApiController]
public class AppleMusicPromotionController : ControllerBase
{
    /// <summary>A bare Boolean (NMPAIMLGHIB.txt:302).</summary>
    [HttpGet("api/apple/musicpromotion/active")]
    [AllowAnonymous]
    public IActionResult Active() => Ok(false);

    /// <summary>RecNet.AppleMusicPromotionResponseDTO (GLENKGBDMAO). Result:
    /// Success=0, NoCodesRemaining=1, PromotionExpired=2, PromotionDisabled=3,
    /// RequestFailed=4.</summary>
    [HttpPost("api/apple/musicpromotion/code")]
    [HttpGet("api/apple/musicpromotion/code")]
    [Authorize]
    public IActionResult Code() => Ok(new
    {
        Result = 3,
        Code = string.Empty,
        Url = string.Empty,
        RedemptionUrl = string.Empty,
    });
}
