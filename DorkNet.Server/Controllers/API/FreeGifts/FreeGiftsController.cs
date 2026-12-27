using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DorkNet.Models.Notification;
using DorkNet.Server.Auth;
using DorkNet.Server.Binding;
using DorkNet.Server.Controllers.API.Avatar.V2;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;

namespace DorkNet.Server.Controllers.API.FreeGifts;

[ApiController]
[Authorize]
public class FreeGiftsController(DorkNetDbContext db, NotificationService notifications) : ControllerBase
{
    private const string FreeGiftVariant = "FreeGift";

    /// <summary>RecNet.MultiRecipientFreeGiftRequestDTO (formatter
    /// OMAPLLOIDNA). It says who and why, never what: the contents are ours
    /// to pick, so nothing about them is read from the request.</summary>
    public sealed class SendMultipleRequest
    {
        public List<long>? ToPlayerIds { get; set; }
        public string? Message { get; set; }
        public WireGiftContext? GiftContext { get; set; }
    }

    /// <summary>POST <c>api/freegifts/v1/sendmultiple</c>: the Friendotron's
    /// "send a gift to these players" (IMFFJDBAMJA.txt:203, called from
    /// RRUI/Data/FriendotronModel). Each recipient gets a gift box holding a
    /// random wardrobe item, at most one a day from the same sender, and the
    /// answer is <c>{Success, Error}</c>.</summary>
    [HttpPost("api/freegifts/v1/sendmultiple")]
    public async Task<IActionResult> SendMultiple(
        [ModelBinder(typeof(FormOrJsonModelBinder))] SendMultipleRequest? req)
    {
        var sender = this.RequireCurrentPlayerId();
        if (req is null) return BadRequest("missing_recipients");
        var asked = (req.ToPlayerIds ?? []).Where(id => id > 0 && id != sender).Distinct().Take(100).ToList();
        if (asked.Count == 0) return BadRequest("missing_recipients");

        var since = DateTime.UtcNow.AddDays(-1);
        var recipients = await db.Players
            .Where(p => asked.Contains(p.Id) && !db.GiftPackages.Any(g =>
                g.RecipientPlayerId == p.Id && g.FromPlayerId == (int)sender
                && g.PackageVariant == FreeGiftVariant && g.CreatedAt > since))
            .Select(p => p.Id)
            .ToListAsync();
        if (recipients.Count == 0) return RecNetResults.Fail("You already sent them a gift today.");

        var message = (req.Message ?? string.Empty).Trim();
        if (message.Length > 256) message = message[..256];
        var gifts = new List<GiftPackageEntity>();
        foreach (var recipient in recipients)
        {
            var gift = await AvatarGiftsController.RandomWardrobeGiftAsync(
                db, recipient, (int)(req.GiftContext ?? 0), Random.Shared);
            if (gift is null) return RecNetResults.Fail("There is nothing to send right now.");
            gift.FromPlayerId = (int)sender;
            gift.PackageVariant = FreeGiftVariant;
            if (message.Length > 0) gift.Message = message;
            db.GiftPackages.Add(gift);
            gifts.Add(gift);
        }

        await db.SaveChangesAsync();
        // The full package, as GET api/avatar/v2/gifts lists it: the client
        // consumes a gift by its Id.
        foreach (var gift in gifts)
            await notifications.NotifyAsync(gift.RecipientPlayerId,
                PushNotificationId.GiftPackageReceived, AvatarGiftsController.ToWire(gift));
        return RecNetResults.Ok();
    }
}
