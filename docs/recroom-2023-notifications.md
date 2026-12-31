# 2023 client notifications (realtime push)

The contract between DorkNet and the 2023-03-21 client's notification hub.
Sources: the client's RecNet.Runtime ISIL (`C:\tmp\recroom-2023-03-21-isil`,
obfuscated names given as found there), cross-checked against RecFlare
(build 20230414) where useful. Code: `DorkNet.Server/Hubs/NotifyHub.cs`,
`Services/NotificationService.cs`, `Services/PresenceBroadcastService.cs`,
`Services/SystemNotificationService.cs`. Tests:
`DorkNet.Server.Tests/NotificationContractTests.cs`.

## Connection

- The hub is `{notify host}/hub/v1` (nameserver key `Notifications`). The
  client opens it once, at login.
- **Negotiate**: `POST …/hub/v1/negotiate`, no `negotiateVersion`. The client reads
  `connectionId` and `availableTransports`, and accepts only `WebSockets`.
- **WebSocket**: `…/hub/v1?id=<connectionId>`, JSON protocol
  (`{"protocol":"json","version":1}`), no MessagePack.
- **Auth**: `Authorization: Bearer` on both negotiate and the upgrade. No
  `access_token` query string.
- **Keep-alive**: the client pings every 15 s from its main thread and has
  no server timeout of its own. The server pings every 10 s and allows 180 s
  of client silence, because a long room-load hitch pauses the client's
  pings.
- **Reconnects: at most 3 per login.** The client's attempt counter is never
  reset after a successful reconnect. Once the budget is spent the hub stays
  dead, with no message, until the next login. The server must never close a
  healthy connection.

## Envelope

Every push invokes the hub method **`Notification`** with **one string
argument**, whose content is JSON:

```json
{"Id":"<key>","Msg":{...}}
```

- **`Id`** is a JSON string. It is looked up case-sensitively in the
  client's handler table, and a miss drops the push silently.
  - Handlers registered through the enum overload use the decimal string of
    the id (`"2"`).
  - The rest use a name (see the table below).
  - `NotificationService.WireName` maps `PushNotificationId` to the key.
- **`Msg`** is an inline JSON object of the handler's DTO, never
  JSON-in-a-string.
  - It is parsed strictly. Keys may be PascalCase, camelCase or all
  lowercase, and unknown keys are skipped.
  - A value of the wrong type (a number where a string is expected, a
    string where an enum number is expected) throws, and the whole push is
    dropped.
  - A key that is missing takes its default value, which usually means the
    push "works" but does nothing.

## Hub calls (client → server)

| Method | Payload | Server |
|---|---|---|
| `SubscribeToPlayers` | `{PlayerIds: List<int>}`: the client's relationships, the players around it, and itself. Sent on every (re)connect and whenever the set changes, always the complete set. | Replaces the connection's subscriptions. The connection is put in a `presence:{id}` group per player (own id skipped), and `PresenceBroadcastService` pushes those players' presence to those groups. Only presence, never the subject's other pushes. An unreadable payload keeps the current set. |
| `SubscribeTo` / `UnsubscribeFrom` | `{Channels: List<string>}`, always empty in this build | logged only |

There is no `UnsubscribeFromPlayers`.

## Handler table

These are the handlers the client registers. "Sent" names what DorkNet sends
today.

| Key | Msg | Sent by |
|---|---|---|
| `1` RelationshipChanged | `{PlayerID, RelationshipType, Muted, Ignored, Favorited}`: the recipient's own view, the same row `api/relationships/v2/get` lists | friend request / accept / remove / add / add-with-code (both players); favorite / mute / ignore and their reverses (caller only) |
| `2` MessageReceived | `{Id, FromPlayerId (Int32), SentTime, Type, Data (string), RoomId, PlayerEventId}`, the same row `api/messages/v2/get` lists | DMs and game invites; `SystemNotificationService` (cheers, friend request Type 4, accepted Type 40, "wants to join" Type 10, coach message Type 100, event invite text, room co-owner Type 62 invited / 60 added / 61 removed with `RoomId` set — the client's co-owner slots read only RoomId) |
| `3` MessageDeleted | `{Id}` | a friend request (Type 4) that was accepted, declined or taken back (`SettleFriendRequestsAsync`); the game counts every Type 4 message it still has as an unread request |
| `5` RefreshLogin | none | not sent |
| `6` Logout | `{Reason}`: a **number**, enum Unknown 0, UserInitiated 1, SessionTakeover 2, ForciblyLoggedOut 3, Banned 4 | `NotificationService.LogoutAsync`: second-session takeover (2), account deleted or password reset (3), bans (4) |
| `20` / `ModerationQuitGame` | none | not sent |
| `22` ModerationKick | **flat** `{ReportCategory, Duration, GameSessionId, IsHostKick, Message, PlayerIdReporter, IsBan, IsVoiceModAutoban, IsWarning, VoteKickReason, TimeoutStartedAt}` | `KickPlayerAsync`: admin kick, close instance, in-game instant kick, passed kick vote, room ban, join timeout |
| `ModerationUnkick` | same as 22 | a confirmed warning, a lifted ban: what still keeps the player in their dorm (`Duration` 0 = nothing) |
| `23` ModerationKickAttemptFailed | `{ReportCategory, YesVotes, NoVotes, PlayerIdReported}` | `VoteKickService`, to the player who opened a vote that failed |
| `25` ServerMaintenance | `{StartsInMinutes}`; 0 cancels the countdown | admin Broadcast, when a countdown is given |
| `30` / `31` GiftPackageReceived(Immediate) | the full gift package, as `api/avatar/v2/gifts` lists it (`AvatarGiftsController.ToWire`) | **31** shows the box right away, or after the running game (`GiftArrivedAsync`: a gift from a friend, the weekly challenge, a chosen reward, admin gifts). **30** only stores it for the next start; `gifts/generate` sends it, because the game gets that box in the answer as well |
| `RewardSelectionReceived` | one reward choice, as `api/gamerewards/v1/pending` lists it | `gamerewards/v1/request`; the game opens the "choose 1 of 3" page on it and reads `pending` only at its start |
| `50` RelationshipsInvalid | none (the client refetches) | admin "everyone is friends" toggle; a player somebody blocked on Steam signs in |
| `60` / `61` / `62` StorefrontBalance Add / Update / Purchase | 61 `{Balance, CurrencyType, Platform}`; 62 `{BalanceAddType, Delta, Balance, Platform, CurrencyType}` | `LevelService.GrantCurrencyAsync` (61), store purchase (62) |
| `70` / `71` ConsumableMapping Added / Removed | `{Id, ConsumableItemDesc (string), Count, InitialCount, CreatedAt, ActiveDurationMinutes, IsActive, IsTransferable}`. **71 removes the whole stack**: only `Id` is read, never `Count`. **70 always adds an entry**, to the backpack only when `IsTransferable` is false | `NotificationService.ConsumableStackChanged`: buying (70, or 71 then 70 for a stack that grew), transfer (both players), consume (71, only when none is left) |
| `80` / `81` PlayerEvent Created / Updated | the full player event, as `api/playerevents/v2/{id}` returns it | a new event (80 to its creator only: the client adds the event to its own player's created events without checking whose it is); every edit route and the broadcast setting (81 to invited players and guests) |
| `82` / `84` PlayerEvent Deleted / ResponseDeleted | `{PlayerEventId}` | event delete (82 to the creator, invited players and guests), RSVP removed (84 to the player whose answer it was) |
| `83` PlayerEventResponseChanged | `{PlayerEvent, PlayerEventResponse}` | RSVP and invitation (to the creator and the player concerned; the client changes its own player's answers on this push only) |
| `100` InventionModerationStateChanged | none | not sent |
| `AccountUpdate` / `SelfAccountUpdate` | the public / self account DTOs the account REST routes return | every profile edit, including profile image (`NotificationService.AccountChanged`) |
| `PresenceUpdate` | `{playerId, statusVisibility, deviceClass, vrMovementMode, roomInstance, isOnline, appVersion (string)}` | `PresenceBroadcastService`, to friends and subscribers, **never to the subject** (a frame about the local player moves them). One exception: after a save, everyone in that instance gets their own, with the new `dataBlob` and the sub-room they are in; a wrong `subRoomId` there sends them to another sub-room |
| `RoomInstanceUpdate` | the room instance (`RoomInstanceDto`) | admin force-join / instance pull, a save. It only refreshes the cached instance; the move itself comes from the next heartbeat. |
| `RoomUpdate` | the **full room** (`FGCPNAACHIK`, `RoomsController.BuildRoomServerDetails`), not the 2020 `{Room, Scenes}` wrapper | admin role / owner changes and every in-game role change, invite, accept, reject or removal (everyone in the room plus the changed player and the actor), admin force-join, a save or a restored save (everyone in that instance) |
| `PhotonAccessToken` | `ALIIIAGAPND {RoomInstanceId, PhotonAccessToken (""), Permissions: [{Permission, Role, Override, Type, Value}]}`, the same body `GET photon_access_token` returns (handler IBEOONPEELF.txt:519, `Action<ALIIIAGAPND>`) | every `PUT rooms/{id}/subrooms/{sub}/permissions`, to each player in that sub-room with their own RoomInstanceId |
| `ChatMessageReceived` | `{chatMessageId, chatThreadId, senderPlayerId, timeSent, moderationState, contents}` | chat sends, to every member including the sender |
| `PlayerLeftChat` | the same chat-message shape; only `chatThreadId` and `senderPlayerId` (the leaver) are read | leaving a group chat |
| `PlayerProgressionLevelUpdate` | `{PlayerId, Level, XP}`, as `api/players/v2/progression` returns it | every XP award (`LevelService.AwardXpAsync`) |
| `CommunityBoardUpdate` | community board | community board edits |
| `ReputationUpdate` | the reputation object `api/playerReputation/v2/bulk` returns | giving or getting a cheer, choosing the badge (`ReputationService.PushAsync`). `CheerCredit` is what the player can still give; at 0 the client closes the cheer page |
| `CreatorClubSubscriptionUpdate` | `{CreatorAccountId, ClubId, MembershipType}` (10 subscribed, 0 not) | subscribing and unsubscribing, to the subscriber. The Subscribe button and list change only through this |
| `ClubMembershipUpdate` | `{ClubId, MembershipType}` | every join, leave, invite, request, ban and role change, to that player |
| `RoomCurrencyCreated` / `RoomCurrencyModified` | the currency, as `api/roomcurrencies/v1/currencies` lists it (handlers MIHKAJFMIPE.txt:101) | creating and changing a currency, to everyone in the room. The game reads the list once, on entering, so a change shows only through this |
| `RoomCommentDeleted` | the comment, as `comments/get/{roomId}` lists it (handler OPELMBNJHNO.txt:336) | deleting a room comment, to everyone in the room, its author and whoever deleted it |
| `RoomCurrencyDeleted`, `KeepsakeInstance*`, `GoToFailure`, `AnnouncementUpdate/Delete`, `GameConfig.Refresh`, `PlayerSettings.Refresh`, … | see the contract notes in `recroom-2023-client-api-complete.md` | not sent |

### Message types and their `Data`

`Data` is always a string, but the client parses it by `Type` in a
post-deserialise callback that catches nothing (`KJECOLODAFA.txt:651`). One
message it cannot parse fails the whole `api/messages/v2/get` read, which
empties the inbox. `MessageWire.Data` therefore corrects it on the way out, in
the list and in the push.

Players may send only what the game sends for them: invites and their answers
(0–3, 6, 7, 10, 11), "is online" (20), texts (30), "used your friend code" (41)
and party requests (120). `v2/send` and `v1/sendMultiple` answer 400 for the
rest, which would otherwise let anyone write as Coach or fake a new role.

A message carries no recipient: the client takes every row of the list and
every push as sent to the player. So both go to the recipient only, never back
to the sender. "Friend is online" (20) is sent at every start of the game, and
only the newest one per sender is kept.

| Type | `Data` |
|---|---|
| 2, 50, 51, 130 | an Int32. 50 and 51 are cheers (DorkNet sends the category, which is inferred); 130 is the player being introduced |
| 6, 7 | JSON `{"inviteId": number, "name": string}` |
| 200, 201, 202 | an Int64, the club id: invited as member, moderator, co-owner |
| 5 | the reason for a kick vote; `FromPlayerId` is the player being voted on |
| 110 | empty, `RoomId` set: "N new comments in ROOM!". Goes to the room's creator, co-owners and moderators, never to the author. The game asks `comments/unreadcounts` for N and deletes the message when the comments are opened (`FeedbackManager.OnCommentsReceived`). Without a `RoomId` its title throws |
| 210, 211 | empty, `RoomId` set: a co-owner was added / removed, "check your Earnings Distribution". To the creator, unless they did it themselves (who gets it is inferred) |
| 212 | empty, `RoomId` set: the earnings split changed. To the co-owners (inferred) |
| everything else | plain text |

### Kick votes

`POST api/PlayerReporting/v3/voteToKick` both opens a vote and answers one.
Everyone else in the instance gets a type 5 message. A vote needs more than
half of the players who may vote, and at least two. It stays open for two minutes. The room's kick permission
decides what the button does for each role: vote, kick at once, or nothing.

**Not registered at all** (a push with these keys is dropped): numeric 4, 11,
12, 13, 15, 21, 24 (ModerationRoomBan), 40, 85, 90, 95.

## Kicks versus logouts

A ModerationKick only sends the player to their dorm, still signed in.

The kick handler builds the dialog text like this:
- It always starts from its own "Kicked to Dormroom".
- It appends "Reason: …" from `VoteKickReason` only when `ReportCategory`
  is 10 and `IsHostKick` is false. `Message` is never shown.
- When `GameSessionId` is the kicked player's current room instance, it also
  announces the kick to that room.
- A `Duration` above 0 starts a timeout follow-up.

Anything that must sign the player out uses Logout instead: bans, account
deletion, password resets and second-session takeover. A banned player can
sign in again, but only gets into their dorm, where the game shows the ban.

## Admin broadcast

`POST api/admin/v1/broadcast` `{Message?, StartsInMinutes?}`:
- `Message` becomes a coach message (MessageReceived Type 100 from the
  system account) in every online player's notifications.
- `StartsInMinutes` starts the client's own maintenance countdown (25).

ServerMaintenance has no text field. The old `{Message}` payload was never
shown, and it cancelled any running countdown.

## Not yet done

- **No offline queue.** A push sent while the player has no connection is lost.
  Messages are stored, so they still appear in `api/messages/v2/get`.
  RecFlare keeps the newest 500 per player and flushes them on connect.
