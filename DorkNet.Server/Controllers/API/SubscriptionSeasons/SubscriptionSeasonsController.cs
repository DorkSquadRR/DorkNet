using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;

namespace DorkNet.Server.Controllers.API.SubscriptionSeasons;

[ApiController]
public class SubscriptionSeasonsController : ControllerBase
{
    /// <summary>GET <c>api/subscriptionseasons/v1/seasons/current</c> — the
    /// membership season shown on the subscription page (reader LOOLOADLJPG).
    /// Seasons follow the calendar month. <c>Milestones</c> are the items a
    /// member receives as the season goes on; this server gives members none,
    /// so it lists none rather than advertise rewards nobody gets.</summary>
    [HttpGet("api/subscriptionseasons/v1/seasons/current")]
    public IActionResult Current()
    {
        var now = DateTime.UtcNow;
        var start = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        return Ok(new
        {
            // Stable for the whole month: the client caches by it.
            SubscriptionSeasonId = new Guid(MD5.HashData(Encoding.UTF8.GetBytes($"subscription-season:{start:yyyyMM}"))),
            Name = start.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture),
            ImageName = string.Empty,
            StartAt = start,
            NextSeasonStart = start.AddMonths(1),
            Milestones = Array.Empty<object>(),
        });
    }
}
