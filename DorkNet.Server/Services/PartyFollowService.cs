using DorkNet.Models.Notification;
using DorkNet.Server.Controllers.Match;
using DorkNet.Server.Controllers.API.Messages.V2;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Services;

/// <summary>Party-follow. When the leader's /goto carries
/// <c>AdditionalPlayerIds</c> (party members the watch wants to bring
/// along — added as repeated form fields by RecNet.Matchmaking,
/// Matchmaking.txt:5798-5806), drop a GameInviteV2 (Type 6) into each
/// member's inbox pointing at the leader's freshly-built RoomInstance.
/// Mirrors <see cref="MessagesController.SendInvite"/>: registers each
/// member on the private instance (so /goto/instance|invite accepts
/// them) and pushes a MessageReceived notification carrying
/// {inviteId,name,roomInstanceId} so their watch's GameInviteController
/// follows via /goto/invite/{inviteId}. Without this the leader travels
/// alone and the party silently stays behind — the reported bug. We
/// notify ONLY the members, not the leader (unlike SendInvite's
/// both-sides chat sync): the leader doesn't want an invite to the room
/// they're already entering.</summary>
public sealed class PartyFollowService(
    DorkNetDbContext db,
    PrivateInstanceService privateInstances,
    NotificationService notifications,
    ILogger<PartyFollowService> logger)
{
    public async Task BringAsync(long? leader, List<long>? additionalPlayerIds, RoomInstanceDto? instance)
    {
        if (additionalPlayerIds is null || additionalPlayerIds.Count == 0) return;
        if (instance is null || leader is not long leaderId) return;

        var targets = additionalPlayerIds
            .Where(id => id > 0 && id != leaderId)
            .Distinct()
            .ToList();
        if (targets.Count == 0) return;

        var roomName = !string.IsNullOrWhiteSpace(instance.Name) ? instance.Name : "Room";

        foreach (var target in targets)
        {
            // Type 6 = RecNet.Message.MessageType.GameInviteV2 — the watch's
            // GameInviteController turns this into goto/invite/{inviteId}.
            // First save allocates the Id that BECOMES the inviteId; the
            // second backfills the JSON Body once we know it (EF identity
            // columns only populate on SaveChanges).
            var entry = new MessageEntity
            {
                SenderPlayerId = leaderId,
                RecipientPlayerId = target,
                Body = string.Empty,
                Type = 6,
                RoomId = instance.RoomId,
            };
            db.Messages.Add(entry);
            await db.SaveChangesAsync();

            // Private instances gate joins on the invitee list; register the
            // member so /goto/instance|invite lets them in. Public rooms have
            // no registered instance — GoToInvite falls back to the message's
            // RoomId, so no registration is needed there.
            if (instance.IsPrivate)
                await privateInstances.InviteAsync(instance.RoomInstanceId, target, messageId: entry.Id);

            // roomInstanceId MUST be a JSON STRING — LitJson NREs on a >int32
            // long in the dict cast and aborts the whole Message.Deserialize
            // (see the detailed note in MessagesController.SendInvite).
            entry.Body = System.Text.Json.JsonSerializer.Serialize(new
            {
                inviteId = entry.Id,
                name = roomName,
                roomInstanceId = instance.RoomInstanceId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
            await db.SaveChangesAsync();

            var dto = new MessagesController.MessageDto(
                Id: entry.Id,
                FromPlayerId: entry.SenderPlayerId,
                SentTime: entry.SentAt,
                Type: entry.Type,
                Data: entry.Body,
                RoomId: entry.RoomId,
                PlayerEventId: null);
            await notifications.NotifyAsync(target, PushNotificationId.MessageReceived, dto);
        }

        logger.LogInformation(
            "[goto-party] leader={Leader} room={Room}/\"{Name}\" instance={Instance} isPrivate={Priv} → invited {Count} member(s): {Members}",
            leaderId, instance.RoomId, LogText.OneLine(roomName), instance.RoomInstanceId,
            instance.IsPrivate, targets.Count, string.Join(",", targets));
    }
}
