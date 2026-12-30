using DorkNet.Models.Notification;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Services;

/// <summary>
/// The REAL channel for event notifications (cheers, friend events, room
/// co-owner changes, …). A notification is a <see cref="MessageEntity"/>
/// with a <see cref="MessageType"/> discriminator: it persists to the
/// recipient's message/notification feed (so <c>GET api/messages</c>
/// returns it) and is pushed live via <c>MessageReceived</c> with the
/// client's Message DTO shape (RecNet.Runtime <c>KJECOLODAFA</c>:
/// Id/FromPlayerId/SentTime/Type/Data/RoomId/PlayerEventId).
///
/// This replaces the old anti-pattern of pushing <c>{Reason:"…"}</c> blobs
/// on the <c>SubscriptionUpdateProfile</c> ("AccountUpdate") channel — the
/// 2023 client decoded those as its Account DTO, producing a blank account
/// (accountId 0) and "Orphan player account (0) found" log spam, and never
/// rendered the notification. Every field type here matches the client
/// reader (FromPlayerId is Int32; SentTime is an ISO DateTime; Type/RoomId/
/// PlayerEventId are number/nullable-number).
/// </summary>
public sealed class SystemNotificationService(DorkNetDbContext db, NotificationService notifications)
{
    /// <summary>RecNet message-type enum (<c>KJECOLODAFA+MEPCALGGMJC</c>),
    /// verified from the 2023.03.21 client. Only the values we send are
    /// listed; add more as needed.</summary>
    public static class MessageType
    {
        public const int FriendInvite = 4;
        /// <summary>FromPlayerId is the player being voted on, Data the
        /// reason.</summary>
        public const int VoteToKick = 5;
        public const int GameInviteV2 = 6;
        public const int RequestGameInvite = 10;
        public const int RequestGameInviteDeclined = 11;
        public const int TextMessage = 30;
        public const int FriendRequestAccepted = 40;
        public const int FriendCodeUsed = 41;
        /// <summary>Data is the cheer category, for both cheer types. The
        /// client parses it as an Int32, so it can never be empty.</summary>
        public const int PlayerCheer = 50;
        public const int PlayerCheerAnonymous = 51;
        public const int RoomCoOwnerAdded = 60;
        public const int RoomCoOwnerRemoved = 61;
        public const int RoomCoOwnerInvited = 62;
        public const int CreatorPublishedNewRoom = 70;
        /// <summary>The 2023 client shows no row for this one.</summary>
        public const int PlayerAttendingEvent = 80;
        public const int PlayerEventInvitation = 81;
        public const int CoachMessage = 100;
        /// <summary>"3 new comments in Lobby!". The game reads the RoomId, asks
        /// <c>comments/unreadcounts</c> for the number and deletes the message
        /// when the comments are opened.</summary>
        public const int NewRoomComments = 110;
        public const int PartyUpRequest = 120;
        public const int FriendIntroduction = 130;
        /// <summary>Data is the club id, for all three invites.</summary>
        public const int ClubMemberInvited = 200;
        public const int ClubModeratorInvited = 201;
        public const int ClubCoOwnerInvited = 202;
        public const int RoomEarningsCoOwnerAdded = 210;
        public const int RoomEarningsCoOwnerRemoved = 211;
        public const int RoomEarningsChanged = 212;
    }

    /// <summary>What a player may send to another one: invites and their
    /// answers, "is online", texts. The rest tells what the server did (a new
    /// role, a cheer, a message from Coach) and comes from the server only.</summary>
    public static bool PlayersMaySend(int type) => type is
        >= 0 and <= 3 or MessageType.GameInviteV2 or 7 or MessageType.RequestGameInvite
        or MessageType.RequestGameInviteDeclined or 20
        or MessageType.TextMessage or MessageType.FriendCodeUsed or MessageType.PartyUpRequest;

    /// <summary>Persist and push a system notification to
    /// <paramref name="recipientPlayerId"/>. <paramref name="fromPlayerId"/>
    /// is the actor the client resolves the name/avatar from (0 for a
    /// system/anonymous notification). <paramref name="data"/> is the
    /// type-specific payload string; <see cref="MessageWire"/> lists the types
    /// the client parses. Returns the created message id.</summary>
    public async Task<long> SendAsync(
        long recipientPlayerId,
        int type,
        long fromPlayerId = 0,
        string data = "",
        long? roomId = null)
    {
        if (recipientPlayerId <= 0) return 0;

        var msg = new MessageEntity
        {
            SenderPlayerId = fromPlayerId,
            RecipientPlayerId = recipientPlayerId,
            Body = data ?? string.Empty,
            Type = type,
            RoomId = roomId,
            SentAt = DateTime.UtcNow,
        };
        db.Messages.Add(msg);
        await db.SaveChangesAsync();

        await notifications.NotifyAsync(recipientPlayerId, PushNotificationId.MessageReceived, new
        {
            Id = msg.Id,
            // Client Message DTO reads FromPlayerId as Int32.
            FromPlayerId = unchecked((int)fromPlayerId),
            SentTime = msg.SentAt,
            Type = type,
            Data = MessageWire.Data(type, msg.Body),
            RoomId = roomId,
            PlayerEventId = (long?)null,
        });
        return msg.Id;
    }
}
