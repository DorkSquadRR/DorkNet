using DorkNet.Models.Notification;

namespace DorkNet.Server.Services;

/// <summary>Sends a room's fresh details as <c>RoomUpdate</c> (handler
/// IBEOONPEELF.txt:507, Action&lt;FGCPNAACHIK&gt;) to everyone in the room, so
/// its name, settings and roles refresh without leaving it.</summary>
public sealed class RoomUpdatePusher(PlayerPresenceService presence, NotificationService notifications)
{
    /// <param name="alsoNotify">Players to tell wherever they are.</param>
    public async Task SendAsync(long roomId, object details, long? except = null, params long[] alsoNotify)
    {
        foreach (var id in Recipients(roomId, except, alsoNotify))
            await notifications.NotifyAsync(id, PushNotificationId.SubscriptionUpdateRoom, details);
    }

    /// <summary>Tells everyone in the room about something else of it, under
    /// the name the game registered.</summary>
    public async Task SendNamedAsync(long roomId, string name, object msg, params long[] alsoNotify)
    {
        foreach (var id in Recipients(roomId, null, alsoNotify))
            await notifications.NotifyTypedAsync(id, name, msg);
    }

    private List<long> Recipients(long roomId, long? except, long[] alsoNotify) =>
        presence.EnumerateActiveInstances(roomId, includePrivate: true)
            .SelectMany(i => i.PlayerIds)
            .Concat(alsoNotify)
            .Where(id => id > 0 && id != except)
            .Distinct()
            .ToList();
}
