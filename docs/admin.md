# DorkNet Admin Page

The admin page is the browser operations console for DorkNet. In the
microservices deployment it lives at `https://admin.<domain>/` and is
served by the `web` service from the built Vite SPA assets.

The admin backend endpoints are under `/api/admin/v1`. Requests from the
SPA are same-origin, so `https://admin.<domain>/api/admin/v1/*` is also
handled by the `web` service route on the admin host. The same
`/api/admin/*` route family is available as a path-owned moderation slice
for non-admin-host routing, so `/internal/routes` can show moderation as
the owner for that path family.

## Runtime Routing

| Item | Value |
|---|---|
| SPA source | `DorkNet.Server/admin-ui` |
| Build output | `DorkNet.Server/wwwroot/admin` |
| Container path | `/app/wwwroot/admin` |
| Public browser host | `admin.<domain>` |
| API base used by the SPA | `/api/admin/v1` |
| Login endpoint | `POST /api/admin/v1/login` |
| Same-origin admin-host service | `web` |
| Path-routed admin API slice | `moderation` |

`DorkNet.Gateway` preserves the original Host header when it proxies to
backend services. That matters for the admin page: the `admin.<domain>`
host route must reach `web`, and `web` must contain
`/app/wwwroot/admin/index.html`.

## Authentication

The first account created on a fresh database is promoted to admin so
there is always a bootstrap operator. The login form posts to
`/api/admin/v1/login`; the SPA stores the returned values in browser
`localStorage`:

| Key | Contents |
|---|---|
| `dorknet.admin.token` | DorkNet admin JWT |
| `dorknet.admin.me` | Admin identity object used by the layout |

With [external sign-in](deploy.md#external-sign-in-openid-connect)
configured, the login page also shows **Sign in with …**. It signs in with
the provider on the admin host, then `GET /api/admin/v1/sso` swaps that
session for the same token pair the password login returns. The identity
must already be linked to an account on the website, and the account still
needs `IsAdmin = true`.

Every admin API request sends `Authorization: Bearer <token>`. Protected
actions are guarded by `AdminOnlyAttribute`, which checks the resolved
player row still has `IsAdmin = true`. A `401` clears the local session
and sends the browser back to login.

If the admin host is public, put it behind Cloudflare Access or an
equivalent outer access control. The DorkNet JWT is still required after
that outer check.

## Navigation

![Overview: server checks, players online, reports, live rooms and admin activity](images/admin/overview.png)

A menu on the left lists every page, with counts for players online, bans,
live rooms, open reports and server problems. On a phone it opens from the
menu button. The search box at the top (`Ctrl K`, or `/` outside a field)
finds players, rooms, pages and single settings, and acts on a player by
name.

![Typing "kick fern" in the search box offers to kick that player](images/admin/search.png)

| Group | Page | Route | What it does |
|---|---|---|---|
| | Overview | `/` | Server checks, players online against last week, reports waiting, live rooms, latest admin activity |
| | Reports | `/reports` | Report queue grouped per player; ban, close or dismiss, one or many at once |
| People | Players | `/players` | Every account with search, filters, sorting and bulk actions |
| | One player | `/players/:id` | History (reports, bans, rooms, purchases, requests), account facts, admin notes, account tools |
| | Bans | `/bans` | Banned players and addresses |
| | Sign-up codes | `/signup-codes` | Single-use account codes |
| Rooms | Live rooms | `/live` | Open instances, who is in them, close one |
| | All rooms | `/rooms`, `/rooms/:id?tab=roles` | Room list and room details |
| | Import rooms | `/import-room`, `/import-room-legacy` | the [room archive](room-archive.md), a `.zip`, or loose `.room` files |
| In the game | Announcements | `/announcements` | Message to everyone online, maintenance countdown |
| | Store | `/store` | Prices, what is on sale and where ([below](#store-store)) |
| | Plex | `/plex` | Plex account, server, libraries and watch history ([below](#plex-on-video-players-plex)) |
| | Community board | `/community` | The board in every dorm: featured player and room, video, and the news with its picture. The news also shows up in the watch under Notifications; changing it makes it unread again |
| | Loading tips | `/loading-tips` | Loading screen tips. While there are none, the game shows the built-in rooms with their pictures |
| | Charades words | `/charades` | 3D Charades word lists |
| Server | Health | `/health` | Checks, slowest and failing requests, recent failures |
| | Requests | `/requests` | One player's recent requests |
| | Admin activity | `/activity` | Everything admins did |
| | Settings | `/settings` | Server switches, sign-in provider, Play menu tags, Rec Center doors, base rooms, weekly challenges, game values, circuit limits |
| | Client tests | `/tests` | QA test cases and their GitHub issues |

Pages refresh themselves every 10 to 60 seconds while they are visible.
Filters, tabs and sorting live in the address, so a view can be bookmarked.
Addresses from earlier versions (`/content?tab=tips`, `/players?tab=bans`,
`/logs`, …) redirect to the page that replaced them; the list is in
`admin-ui/src/App.tsx`.

More pictures: [Reports](images/admin/reports.png),
[Players](images/admin/players.png), [one player](images/admin/player.png),
[Store](images/admin/store.png), [Health](images/admin/health.png),
[Settings](images/admin/settings.png), [dark theme](images/admin/overview-dark.png),
[phone](images/admin/phone.png). They show made-up players.

The build refers to its files relatively, so it also works under a path
prefix. `StaticHostExtensions.IndexFor` rewrites those references for
addresses more than one level deep, so `/players/12` can be opened directly.

### Theme

The page follows the operating system's light or dark theme until someone
picks one from the account menu. The script in `index.html` applies the saved
`dorknet.admin.theme` before the first paint. Colours are RGB channels in
`admin-ui/src/index.css`; the strongest text is `ink-50` and the page
background `ink-950` in both themes. Text is Public Sans, with system fonts
while it loads.

## Operations data

`Services/Operations` records what the dashboard shows. `OperationsWorker`
saves every 15 seconds and prunes hourly:

| Table | Holds | Kept |
|---|---|---|
| `ServerSamples` | Players online and rooms open | 62 days |
| `RequestMetrics` | Requests, failures and response times per route, in five-minute slots | 8 days |
| `RequestFailures` | Requests that ended in a 5xx or an exception, with secrets redacted | 8 days |
| `PlayerActivity` | Online, offline, room joins and purchases per player | 90 days |
| `PlayerNotes` | Notes admins leave about a player | Until deleted |

Charts start empty on the first run and fill as the server runs. Endpoints,
all under `/api/admin/v1`: `summary`, `overview`, `health`,
`health/requests`, `players/table`, `players/{id}/summary`,
`players/{id}/history`, `players/{id}/notes`, `notes/{id}`, `reports/queue`,
`reports/close`, `bans`, `activity`, `search`. `reports/queue?about=player-12`
(or `room-`, `invention-`, `event-`) keeps the reports about one thing.

`players/{id}/gift` takes an optional `RequestId` (a UUID). Sending the same
one to the same player again answers with the gift already sent, so trying
again after a lost answer never gives something twice.

## Sign-in provider (`/settings#sign-in`)

Shows how [external sign-in](deploy.md#external-sign-in-openid-connect) is set
up: whether the provider answers right now, its issuer, client ID and scopes,
how many players linked an account, and the callback addresses to register.
`GET /api/admin/v1/settings/sign-in` serves it. It is read only, because the
values come from the server's environment, and it reports only whether a
client secret is set, never the secret.

## Store (`/store`)

One row per item, with its colours folded into it. Click a price to change it
in place, use the switch to put an item on sale or hide it, or open the item
for one colour's price, the shop that sells it, an end date and its name.
Tick several rows to change them together. **Bought** counts the last 30 days.

- `GET /api/admin/v1/store` lists every item.
- `POST /api/admin/v1/store/change` takes `{Ids, Price, CurrencyType,
  IsActive, Storefront, AvailableUntil, NoEnd, Name}`. Fields left out stay as
  they are; `NoEnd` removes the end date. It changes every listed item or, if
  anything is refused, none, and writes one activity entry.

Prices start at 1 token when an item is first added and are never touched
again: a restart keeps what an admin set. Items the server ships with can be
hidden but not deleted, because startup would add them back. **Never shown**
lists rows the 2023 client can't display.

A player who has the shop open while a price goes up is not charged the new
price; the purchase is refused and the game says the price has changed.

## 3D Charades word lists (`/charades`)

The March 2023 client fetches a charades deck at card-box spawn from
`GET api/activities/charades/v1/words/{source}`, where `{source}` is one
of three baked `CardBox.cardSource` slots — `Charades`,
`CharadesAprilFoolsDay`, and `Icebreakers` (verified in the 2023.03.21
il2cpp dump). The response is a JSON array of
`{ "EN_US": "<phrase>", "Difficulty": <int> }` (`Difficulty` is the client
`CNMMMNJJDMM` enum: 0 easy, 1 hard, 10 very hard, 20 icebreaker).

The page has:

- A **library** of unlimited named word lists (`CharadesWordListEntity`
  rows), each with a per-card difficulty. Paste-import accepts one phrase
  per line with an optional `| easy|hard|veryhard|icebreaker` suffix.
- **Live card slots** — three dropdowns binding each client slot to any
  library list. Switching a slot just repoints its binding
  (`ServerSettingsEntity.CharadesSlotBindingsJson`); it takes effect on the
  next card-box refresh (room rejoin). An unbound slot falls back to the
  built-in list seeded for it.

Three built-in lists (Default / April Fools / Icebreakers) are seeded on
first boot and bound to their slots. Seeding is idempotent — admin edits
survive restarts.

## Plex on video players (`/plex`)

Connects one Plex server, so players can browse it on the watch and play
titles on a Remote Video Player. What players see is in
[`docs/deploy.md`](deploy.md#plex-on-remote-video-players).

**Sign in with Plex** opens Plex's own page in a new tab, and this page asks
the server every two seconds until Plex says it's done. The password never
passes through DorkNet. After that:

- **Server**: which of the account's servers to use. Finding the best
  address for it can take 15 seconds. Another server starts with all its
  libraries and nobody's watching recorded.
- **Libraries**: all of them, including ones added later, or only the ones
  picked here.
- **Record watching as**: nobody (the default) or one Plex Home user.
  Whatever any room plays then shows up in that user's Plex history and
  Continue Watching. A user with a PIN needs it once, when they are picked. It
  goes to Plex and is neither saved nor written to a log.
- **Sign out** stops Plex for everyone in the game, unless the environment
  still has Plex settings; the server then goes back to those.

A server set up through `DorkNet__Plex__*` keeps working and shows as set up
in the environment. Signing in replaces those settings. Signing in again with the same account
keeps the choices; another account starts over.

Everything is under `api/admin/v1/plex`; ids are strings.

| Request | Does |
|---|---|
| `GET` | `{Source, Account, Server, Watcher}`. `Source` is `none`, `environment` or `account`; `Server` and `Watcher` carry an `Error` sentence when something is wrong. The server may still work, slowly, through Plex's relay |
| `DELETE` | Signs out |
| `POST sign-in`, `POST sign-in/check` `{Id}` | Starts a sign-in and gives its `Url`; then `waiting`, `done` or `expired` |
| `GET servers`, `PUT server` `{Id}` | Servers of the account, and which one is used |
| `GET libraries`, `PUT libraries` `{Ids, Server}` | `{Server, All, Items}`; `Ids: null` means all. `Server` is the one the ids were read from; `server-changed` when another is in use by now |
| `GET users`, `PUT watcher` `{User, Pin}` | Plex Home users, and whose watching is recorded; `User: null` means nobody |

A refusal is `422 {Error, Message}` and trouble at Plex `502`; the page shows
`Message` as it is. Every change is in the admin activity.

### Who can use it

Admins always can. For anyone else, turn on **Plex on video players** under
**Role and access** on the player's page (`PlayerEntity.CanUsePlex`, off by
default). In a room they own they play titles for the room; elsewhere they can
only suggest them to its owners. It also gives them their own **Continue
watching** and **History**. Watching what's on in a room needs no permission,
and its owners can let everyone there control it.

It is checked on every request, so taking it away works at once, but what is
already playing keeps playing until its link expires.

## YouTube on video players

`ServerSettingsEntity.YouTubeDisabled` turns off YouTube videos on Remote
Video Players. They are on by default, for every room's owners and co-owners,
with or without a Plex server. The video goes from YouTube straight to each
player's PC; this server only signs which one is on, and never contacts
YouTube. Turning them off refuses new ones at once and skips those in queues.
What is on plays to its end.

The switch is **YouTube on video players** under **Server** in Settings
(`/settings`), also when Plex isn't connected. Endpoint:
`POST api/admin/v1/settings/youtube` with `{"Disabled": bool}`, in the audit
log as `youtube_disabled` or `youtube_enabled`.

## Profanity filter toggle (`/settings`)

`ServerSettingsEntity.ProfanityFilterDisabled` gates the server-side
`api/sanitize/*` filter. When on, every sanitize route returns input
unchanged and treats all text as clean, so room/invention names and chat
are never censored. Off by default; checked per request so it takes effect
immediately.

## Imported-room version clamp (`/settings`)

`ServerSettingsEntity.RoomBlobVersionClampDisabled` gates the CDN's
`PersistedRoomData` version clamp
(`RoomDataBlobService.ClampVersionsFor2023`). Rooms imported from modern
RecNet zip exports carry room-data blobs whose top-level version varints
(field 1 `DEPRECATED_RoomPersistenceVersion`, field 30
`PersistedRoomVersion`) are far past what the March-2023 client knows —
a Sep-2025 save stamps `version=131` against the client's maximum of 16
(`RoomDataBlobService.Client2023MaxPersistedRoomVersion`; the schema's
`LatestVersion` is 19, but this client was seen rejecting it) — and the client rejects the whole room with its "update Rec Room to
visit this room" gate before spawning anything.

This clamp only addresses the room-**header** version gate. A room whose
CircuitsV2 graph (`circuit_v2_data`, field 28, version above 26) was saved in
a newer Rec Room is rejected by a separate CircuitsV2 version gate regardless
— check the client's `Player.log`, where the stack frame under "Booting player
to dorm" names the failing subsystem (`CircuitsV2Manager` = the circuit
graph, not the header). The clamp can't fix that: the graph holds chips this
client does not have, so the room has to be converted before the import. See
[room files](recroom-room-files.md#5-converting-a-later-room).

## Import rooms (`/import-room`)

**From the archive** shows the rooms on a connected SFTP server or folder: what
each one is, what it needs, and whether it is already here. **From a zip** does
the same for a zip you upload. Choose rooms, then **Import**; the server does the
work, so you can leave the page. Connecting an archive, the list and the
converter are in [room-archive.md](room-archive.md).

**All folders** shows only the rooms in one folder of the archive and the folders
below it. A zip with several rooms is in that list too. When a room is in several
folders, you get the copy in the folder you chose. **Choose all** then adds only
those rooms. Rooms you chose before stay chosen, so press **Choose none** first
if you want nothing else.

Rooms saved by a later game go through the converter first. The rest is stored
as it was saved, with two changes for the 2023 client;
[room files](recroom-room-files.md) has the reasons:

- A Studio sub-room only names its Unity asset when the archive has a bundle for
  Unity 2020.3 (`…_v1.assetbundle`). Without one the room opens without its
  Studio scenery, and the result list names those sub-rooms.
- A base scene this client does not have ("Rooms 2" and a few others) becomes
  the Maker Room.

`zip-bulk-import` still takes `normalizeBlobs=true`, which rewrites rooms for the
2020 client. Leave it out for this one.

While the clamp is active (the default), the CDN serve path rewrites the
two varints down to the 2023 maxima on the way out for `.room` / `.meta` /
`.dat` blobs. The rewrite is wire-surgical: every other byte is preserved,
already-compatible blobs pass through byte-identical, and nothing stored
in S3 is modified. Toggle endpoint:
`POST api/admin/v1/settings/room-blob-version-clamp` with
`{"Disabled": bool}`. Clamped responses are served with a 60s edge TTL so
flipping the toggle lands within a minute.

## CircuitsV2 limits (`/settings`)

`ServerSettingsEntity.CircuitsV2LimitsJson` backs the
`UGC.CircuitsV2.Limit.*` gameconfig keys the client reads into
`RecRoom.CircuitsV2.Config.LimitConfig`. The panel's headline setting is
the network budget: retail allows a circuit **5 RPCs per frame** and
**1024 bytes per 60 frames**, and silently **drops** every send past
that, which is the usual cause of a busy CV2 room appearing to desync.
DorkNet ships both budgets at 1,000,000,000.

Two things about this are counter-intuitive enough to be worth stating:

- The budgets are spent over a rolling window measured in **frames**, so
  widening a window makes the limit *stricter*, not looser. Raise the
  budget, not the window.
- The **byte** budget is checked before the **RPC** budget, so raising
  `Rpcs` on its own leaves circuits blocked. Both have to move together.
- `InkPerChip` is a **cost** charged against a 30000-ink room cap that is
  hard-coded in the client, so lowering it is what gives circuits more
  room. DorkNet ships it at 0.

The room-size limits ship at about 10x retail: Compute 500000, Chips
30000, CloudValues 1000, and UnculledChips/VisibleChips 3000.
CloudValuesAutosaveSeconds stays at 300.

Values are clamped on save, and most of the clamps are crash guards
rather than taste. `Rpcs` of 0 divides by zero in the client's CV2 debug
subscreen. A time window allocates one array slot per frame, so an
unbounded window is an out-of-memory kill at circuit init. Chips sets
the size of four list preallocations. InkPerChip × CloudValues is an
unchecked int multiply. Compute is the client's only runaway-loop
guard, so it has to stay finite. Full
reasoning and the disassembly it came from are in
`docs/recroom-2023-circuitsv2-limits.md`.

Endpoints: `GET`/`POST api/admin/v1/settings/circuits-limits`. The client
builds its rate limiter once when circuits start, so **players must
rejoin their room** before a change takes effect.

## Weekly challenges (`/settings`)

The server picks five new challenges every Sunday, and a store item as the
reward for any three of them. To write your own, turn off **Pick new
challenges every week**: each has a name, what counts (games played, games won,
players tagged, flags captured), where, and how many times. Your own stay the
same every week, but everybody starts them over on Sunday.

The game counts only in Rec Room's own rooms and knows no event for cheers or
visits, so those can't be asked for. How it counts is in
`docs/recroom-2023-challenges.md`.

## A/B tests (`/settings`)

The 2023 client carries 47 A/B tests and 4 feature gates that Rec Room
switched remotely: watch layouts, store carousels, chat buttons, new-player
flows, control schemes and more. The "A/B tests" card sets them for the whole
server. Anything left on its default is not sent, and the game decides.
Players can override each one for themselves on their watch, except the ones
that change sign-in and the few that take text or a list.

- **PC players with the client mod only** (`"SplitTests"` in
  `dorknet-clientmod.json`, on by default). Other clients never ask.
- **It takes a game restart.** The client asks at startup and again at sign-in.
- **Try one at a time.** The names come from the client, but many features were
  never finished, and some may need server features DorkNet doesn't have. The
  ones that change sign-in carry a warning; if players can't get in, clear them
  and have the players restart.
- A test that isn't in the list can be set by its exact name.

`ServerSettingsEntity.SplitTestsJson` holds the values. A value of the wrong
type is refused with `400`, because the client would drop it silently.

Endpoints: `GET`/`POST api/admin/v1/settings/split-tests` with
`{"Overrides": [{"Test", "Parameter", "Value"}]}`. A gate has an empty
`Parameter`. A `POST` replaces the whole list. How the values reach the client
is in `docs/recroom-2023-split-tests.md`.

The card replaces three GameConfig fields (`splitTestSoftOverrides`,
`splitTestHardOverrides`, `splitTestSegmentProbabilities`), which the 2023
client never reads.

## Per-sub-room max players (`/rooms` → room detail)

Player caps are two separate settings, and conflating them is the easy
mistake here:

| Setting | Column | Scope |
| --- | --- | --- |
| `MaxCapacity` | `RoomEntity.MaxCapacity` | What the ROOM advertises; flows into `RoomInstance.MaxCapacity` for matchmaking and into the room-level `MaxPlayers` of the details payload. |
| `MaxPlayers` | `RoomSceneEntity.MaxPlayers` | What ONE sub-room caps itself at; appears per entry in the details `SubRooms[]`. |

An admin edit of one leaves the other alone. In the game there is no field for
the whole room, so there the room follows its sub-rooms (`RoomCapacityService`):
`MaxCapacity` becomes the biggest limit of the sub-rooms that count, either all
of them or, with "only entry subrooms", those players can start in. The places
that are open at that moment get the new limit too.

An instance holds what its sub-room allows. Built-in rooms, and rooms with a
single sub-room, use the room's number, so an admin can raise it there.

Sub-room caps have two write paths onto the same column:

- **In game** (room owner only) — the "Max Player Count in This Subroom"
  slider issues `PUT rooms/{id}/subrooms/{sub}/maxplayers`. Unlike most of
  its siblings this one does **not** form-encode: `NLDBPDCNNCF.MNBPCGJNLNP`
  (`Int64, Int64, Int32`) builds a `BLNOGFGHIIF` whose single JSON key is
  `maxPlayers`, with verb 3 = PUT. It reads the reply back as
  `FGCPNAACHIK`, so the response is the full room-details shape and has to
  carry the new value.
- **Admin** (any room, ownership not required):
  - `GET api/admin/v1/rooms/{id}/subrooms` — every sub-room with its cap,
    matchmaking flag, sandbox flag and current data blob. Row ids go out as
    **strings**; the SPA is JavaScript and mangles integers past 2^53.
  - `PUT api/admin/v1/rooms/{id}/subrooms/{subRoomId}/maxplayers` with
    `{"MaxPlayers": int}`. `subRoomId` is the sub-room's **order index** —
    the id the client and the rest of the wire use — not the row's primary
    key.

The slider ends at 40. All paths clamp to 1..80, matching the room-level cap in
`rooms/{id}/props`: 0 would make a sub-room unjoinable, and a shared range
keeps the two settings from disagreeing about what is a legal value.

Enforcement caveat carried over from `RoomEntity.MaxCapacity`: this is the
advertised cap. The client never sets Photon `RoomOptions.MaxPlayers`, so
hard enforcement still needs a ClientMod Photon patch.

## RRO room data blob — Maker Pen and chips in a Rec Room Original (`/rooms` → room detail → Sub-rooms)

Baked Rec Room Originals (Rec Royale, Paintball, Laser Tag, …) are seeded
with an empty `RoomSceneEntity.DataBlobName` and empty
`RoomEntity.CurrentDataBlobName`. Every details builder and matchmaking
resolver (`RoomsController.CurrentOrSyntheticDataBlobName`,
`GoToController.ResolveInitialDataBlobAsync`,
`MatchPlayerController`) turns that into an empty `DataBlob`, and the 2023
client reads an empty blob name as "this room has no room data": it skips
the persistence download entirely, so there are no room roles (no Maker
Pen despite the CDN's RRO role overlay), no CV2 room-settings chips, no
room mood engine and no saves. Real Rec Room served these rooms a blob —
Rec Royale's game-rule chip (`RecRoyaleSolos_GameRuleWrapperCircuit` /
`RecRoyaleSquads_GameRuleWrapperCircuit`, prefabs in `resources.assets`)
is delivered that way; the Frontier scene has no baked game rule.

The Sub-rooms tab shows, per sub-room, the blob the client will actually
be told to download (`effectiveBlobName`) and, for baked originals, two
actions:

- **Enable Maker Pen blob** — `POST api/admin/v1/rooms/{id}/subrooms/{subRoomId}/blob/enable`.
  Stamps the synthetic default name (`room_{id}_dorknet_v8.dat` for the
  entry scene, `room_{id}_dorknet_v8_sub{n}.dat` otherwise) on the scene
  and, for sub-room 0, on the room. No resolver changes are involved: they
  already return a non-empty name verbatim, and `CdnController` already
  answers that name for AG rooms with the RRO-editable blob (permissive
  room roles, no objects) while nothing is saved. `IsRRO` is derived from
  `IsAGRoom`, so the client keeps loading the baked map and only
  additionally fetches the blob. Idempotent; a no-op on a sub-room that
  already has a blob. Seeded originals such as Rec Royale have **no
  `RoomScenes` row at all** ("Scenes 0"); the list synthesises a virtual
  "Home" entry (`isVirtual: true`, max players = room capacity) and enable
  creates the real row with the game-side defaults
  (`RoomsController.GetOrCreateSceneForMutationAsync`).
  What the CDN hands back for that name while nothing is saved is a
  **per-room stub** built by `RoomDataBlobService.BuildRroEditableBlob`:
  the skeleton of a real save (Rec Center's `room_100_v1.dat` was the
  reference) — `version` 16 (the client's ceiling; the old roles-only stub
  was stamped 19 and the client fetched it and silently loaded the room
  with no roles, i.e. no Maker Pen), `activity_id` = the room's
  `LocationReplicationId`, `last_save_time`, empty connectable graph /
  object model, scene settings and the four `room_mood_*` blocks, plus the
  permissive role collection. The miss path now runs the same 2023
  version clamp as the S3-hit path. It also carries the room's own three
  **game-role objects** (a default role named after the room, plus the
  built-in "In-Game" and "Eliminated" roles, well-known GUIDs shared by
  every room save — Rec Center and Stunt Runner both have exactly these).
  The 2023 client grants Maker Pen off the player's *game* role
  (`ICreatorRole.CreatorRoleCanUseMakerPen` on `GameRole`), so a blob with
  no role objects leaves even a co-owner with nothing to hold — that was
  the second reason "enable + co-owner" still showed no Maker Pen. The
  default role sets `can_use_maker_pen` to true, matching the permissive
  room-role overlay; the built-in roles mirror the reference saves.
  For the two Rec Royale rooms the stub also carries the room's
  **game-rule chip** (`RecRoyaleSolos_GameRuleWrapperCircuit` prefab id
  `983db81a…`, `RecRoyaleSquads_…` `857f7500…`, read from the client's
  spawnable-tool table; a saved Squads chip is header + prefab id + tag +
  node id + an empty wrapper payload), so the match logic exists on first
  join without anyone spawning it by hand.
- **Upload save** — `POST api/admin/v1/rooms/{id}/subrooms/{subRoomId}/blob/upload?mode=full|basics`,
  multipart `file` = a real `PersistedRoomData` save from ANY client
  version (`.binpb` / `.room` / `.dat`, e.g. a RecNet export of a custom
  Rec Royale room). The server rewrites it for this room
  (`RoomDataBlobService.PrepareUploadedRoomBlob`): `activity_id` → the
  room's `LocationReplicationId`, drops `output_log`, `sub_room_id` and
  every field the 2023 schema doesn't know, clamps the header versions to
  the 2023 maxima, and in `basics` mode keeps only the game-role (field 50)
  and game-rule (fields 40/41) objects while stripping the circuit payloads
  (`circuit_data`, connectable graph, `circuit_v2_data` — a newer
  CircuitsV2 graph is rejected by the client's own CV2 version gate no
  matter what). Stored under a fresh `room_{id}_upload_*.dat`, recorded in
  `RoomDataBlobs`, and the sub-room (and room, for sub-room 0) is pointed
  at it. On serve the CDN applies the RRO role overlay and clamp exactly
  as for Rec Center's saved blob. Response carries a `summary`
  (`viewsIn/viewsKept/roleViews/gameRuleViews/versionIn/versionOut`).
- **Reset to baked scene** — `POST api/admin/v1/rooms/{id}/subrooms/{subRoomId}/blob/reset`.
  Clears both pointers. This is the escape hatch if a save left the room
  unplayable. Saved blobs stay in `RoomDataBlobs`, so the in-game restore
  list can bring one back later.

Both are audited (`enable_subroom_blob`, `reset_subroom_blob`). Who can
then save the room in game is the normal rule in `SaveDataCore`: owner,
any admin, or an accepted co-owner (`RoomRoles.Role == 0`). Grant a
co-owner role from the Roles tab if a non-admin should be able to save.

Procedure that makes Rec Royale playable AND editable:

1. Enable the blob on the Solos room's sub-room 0 (and the Squads room's).
2. Join as an admin; the Maker Pen is available. Spawn the room's game-rule
   chip (`RecRoyaleSolos_GameRuleWrapperCircuit` in Solos,
   `RecRoyaleSquads_GameRuleWrapperCircuit` in Squads) — via the palette's
   Game Rules section, or the debug console's `DebugSpawnTool` if it is not
   listed — then save. Without that chip there is no `BattleRoyaleManager`
   in the scene and the match never starts.
3. From then on the saved blob (with the game-rule chip and whatever
   room-settings chips were placed) is what everyone loads. If a save
   breaks the room, Reset to baked scene.

Tests: `RroRoomBlobTests`.

### Why Rec Royale still has no Maker Pen after all of the above

The Maker Pen permission check (`AGMBHDNGOEH.IJEIEBGJJLB`) first runs a
room precondition (`LALJEMHEIBH`) that, via `MLKAFHHHEGA.GHPIBJPNOFF` →
`PNPLLCBBMJP.JGPBNEHFLJA`, looks the current room up in
`AGRoomRuntimeConfig` — a table **baked into the client's
`resources.assets`** — and returns a per-original boolean. Rec Center and
Stunt Runner allow creation there; Rec Royale does not. No blob, role or
server response changes that table, and it is consulted only for rooms the
client considers originals (`IsRRO` = our `IsAGRoom`).

Server-side experiment: clone Rec Royale, flip the clone's **Rec Room
Original (IsRRO)** checkbox off on the General tab
(`rooms/{id}/props` `IsAGRoom: false`), upload a real save to it, join. If
the client still loads the Frontier scene for a non-original, Rec Royale
becomes an editable template; if the scene fails to load, the table gate
has to be bypassed client-side (ClientMod postfix on `GHPIBJPNOFF`).

## Test cases ↔ GitHub issues

QA test cases can file and track GitHub issues. Configure with:

| Key | Meaning |
| --- | --- |
| `GitHub:Token` | PAT with `issues:write` on the target repo |
| `GitHub:Repository` | `owner/name`, e.g. `DorkSquadRR/DorkNet` |
| `GitHub:ReconcileIntervalMinutes` | Sweep interval, default 15; `0` disables sweeps but leaves the manual endpoint working |

**Without a token nothing breaks.** `IGitHubIssues.IsConfigured` is false, the
endpoints answer `503` with the reason, and the background reconciler logs once
and idles. A server with no GitHub credentials is a normal deployment.

UI: **Client tests** (`/tests`). File or unlink an
issue per case, or reconcile them all. The buttons disable themselves with an
explanation when GitHub is unconfigured rather than failing on click.

Sub-room caps live on the room page: **Rooms → a room → Sub-rooms**.

Endpoints (admin-gated — these are not part of the 2023 client's surface):

- `POST api/testcasemanagement/v1/testcase/{id}/issue` — file and link.
  **Idempotent**: a case already carrying a live issue returns that issue
  instead of filing a duplicate, so sweeping a failing pass repeatedly is safe.
  The issue body carries the description, key, room, test pass and tester
  comments; labels are `qa` plus the case's own tags.
- `DELETE api/testcasemanagement/v1/testcase/{id}/issue` — unlink only. The
  issue itself is left alone; closing someone's issue as a side effect of
  tidying a QA link would be the wrong call.
- `POST api/testcasemanagement/v1/issues/sync` — reconcile now. The background
  service runs the same code path on its interval, so manual and automatic
  cannot drift.
- `GET api/admin/v1/testcases[?passId=&status=]` — the list the SPA renders,
  with each case's issue number and link.

Each of the three also answers under `/api/admin/v1/testcases/...`, because the
admin SPA speaks that prefix exclusively.

### Where the link is stored

In `TestCaseEntity.JiraBugUrl` — the field Rec Room's own QA tooling used for
the bug filed against a failing case. Reusing it means **no migration**, which
matters more here than the name: the Postgres path is `EnsureCreated`-only and
never replays migrations, so a new column has to be added twice (migration *and*
an idempotent `Ensure*` patch) or it is simply missing in production. A field
that already exists everywhere has neither problem, and the admin UI renders it
already. A leftover genuine Jira link is ignored rather than misparsed — the
issue number is only read from a URL matching the GitHub issue shape.

### What the reconciler will and won't change

| Issue | Case status | Result |
| --- | --- | --- |
| Closed | Failed | → Passed |
| Open | Passed | → Failed |
| anything | Claimed / NotYetTested | untouched |

Closed means fixed: the case that was failing on that bug now passes, and
reopening the issue undoes it. Only those two states are the reconciler's to
move — a case a tester has Claimed, or one nobody has run yet, is never
rewritten underneath them.

## Build And Deploy

The service Dockerfile builds the admin SPA for service images that need
static assets. In the microservices stack the `web` image must include:

```text
/app/wwwroot/admin/index.html
/app/wwwroot/admin/assets/*
```

The admin SPA calls relative URLs, so it does not need a configured API
origin as long as the browser is opened on `https://admin.<domain>/`.

The native admin mobile app points at the same public admin host; see
[`../DorkNet.AdminMobile/README.md`](../DorkNet.AdminMobile/README.md).

## Smoke Checks

Check the static host:

```bash
curl -I https://admin.yourdomain.com/
```

Check that protected admin API routing is alive. A `401` is expected
without a valid admin token:

```bash
curl -i https://admin.yourdomain.com/api/admin/v1/stats
```

Check the built assets inside the running `web` container:

```bash
docker exec <web-container> sh -lc 'find /app/wwwroot/admin -maxdepth 2 -type f | sort | head -50'
```

Useful logs:

```bash
docker logs <stack>-gateway-1 --tail=200
docker logs <stack>-web-1 --tail=200
docker logs <stack>-moderation-1 --tail=200
```

For normal browser admin traffic, start with `gateway` and `web`.
Check `moderation` when you are testing `/api/admin/*` through a
non-admin host such as `api.<domain>`.

## Troubleshooting

| Symptom | Check |
|---|---|
| `admin.<domain>/` returns 404 | `web` logs for `probe="/app/wwwroot/admin/index.html" exists=False`; rebuild/redeploy the `web` image |
| Admin page loads but actions 404 | Gateway `/internal/routes`, then whether the request host is `admin.<domain>` or a path-routed host |
| Login or actions return 401 | Token expired, local session cleared, or the player no longer has `IsAdmin = true` |
| Browser spins forever | Open the browser network tab, then check `gateway` and `web` logs for the stuck URL |
| Upload/import fails near 100 MB | Upload the zip on the Import rooms page: it sends 50 MB pieces to stay below Cloudflare's request limit |
| "Update the list" fails | The page says why: login, host key or folder. See [room-archive.md](room-archive.md#1-connecting-it) |
