# DorkNet Deployment

The recommended production shape is the gateway-fronted microservices
compose stack. The standalone `DorkNet.Server` image still exists for
local debugging and emergency single-container fallback, but new Dokploy
deployments should use `docker-compose.microservices.dokploy.yml`.

Object storage is always a separate S3-compatible service. The compose
files start Postgres and Redis, but they do not start MinIO, Garage, or
any other object-storage emulator.

---

## Production Topology

Public traffic enters at `DorkNet.Gateway`. The gateway preserves the
original Host header, routes owned host/path families to dedicated
service hosts, and sends unassigned route families to the `monolith`
fallback. That lets the 2020 client keep using the same public URLs
while route slices move out of the fallback server.

| Service | Purpose |
|---|---|
| `gateway` | Edge reverse proxy, service map, route table, and service health probes |
| `identity` | Auth, accounts, platform login, JWT issuance |
| `rooms` | Rooms, room keys, playlists, matchmaking, discovery |
| `notify` | Notify, messages/chat, SignalR, notification fan-out |
| `content` | CDN paths, uploads, images, photos, room blobs, storage APIs |
| `social` | Clubs, groups, announcements, player events, subscriptions |
| `commerce` | Catalog, storefronts, econ, inventory, inventions |
| `platform` | Service directory, config, version checks, geo, strings |
| `moderation` | Bug reports, player reports, sanitize, path-routed admin API, testcase routes |
| `web` | Apex/www/admin/feed static hosts, same-origin admin browser API, and site API |
| `monolith` | Fallback shared server for route families not split yet |
| `postgres` | Bundled Postgres for the compose network |
| `redis` | Bundled Redis for ephemeral state and fan-out |
| `cloudflared` | Cloudflare Tunnel sidecar in the Dokploy compose file |

Every backend service uses the same database, Redis, S3, Photon, domain,
JWT, and version-gate settings. The dedicated slices currently reuse the
shared `DorkNet.Server` controller/service stack behind route ownership
guards, so response contracts stay identical while the architecture is
split.

---

## Dokploy Microservices

Create a Dokploy **Compose** service from:

```text
docker-compose.microservices.dokploy.yml
```

Use the GitHub repo/branch as the source and keep the build context at
the repository root. Do not add Dokploy domain rows for this compose
stack when using the Cloudflare Tunnel sidecar; public hostname routing
belongs to Cloudflare.

Set these Dokploy Compose environment variables:

```env
DORKNET_DOMAIN=yourdomain.com
DORKNET_JWT_SECRET=replace-with-at-least-64-random-characters
CLOUDFLARE_TUNNEL_TOKEN=<token from Cloudflare Zero Trust tunnel>

# Bundled compose Postgres. Optional when DORKNET_POSTGRES_CONNECTION_STRING is set.
POSTGRES_PASSWORD=replace-with-a-random-db-password

# External object storage. Required for production.
DORKNET_S3_ENDPOINT=https://your-s3-api-endpoint
DORKNET_S3_ACCESS_KEY=your-access-key
DORKNET_S3_SECRET_KEY=your-secret-key
DORKNET_S3_REGION=garage

# Photon Cloud.
Photon__AppId=your-photon-realtime-app-id
Photon__VoiceAppId=your-photon-voice-app-id
Photon__CloudRegion=eu

# December 2020 client version gate.
DORKNET_DEFAULT_CLIENT_VERSION=december_2020_12_18
DORKNET_SUPPORTED_VERSION=december_2020_12_18
DORKNET_DECEMBER_BUILD_VERSION_KEY=december_2020_12_18
```

The compose file maps the `DORKNET_S3_*` values into `S3__*` for every
backend service, and maps the version variables into `DorkNet__*`
configuration keys. `Photon__*` is passed directly to each service.

### Database Options

By default, service containers connect to the bundled compose Postgres:

```env
Host=postgres;Port=5432;Database=dorknet;Username=dorknet;Password=${POSTGRES_PASSWORD}
```

To use a Dokploy-managed or external Postgres instead, set a full
connection string:

```env
DORKNET_POSTGRES_CONNECTION_STRING=Host=<postgres-host>;Port=5432;Database=dorknet;Username=<user>;Password=<password>
```

For hosted Postgres that requires TLS:

```env
DORKNET_POSTGRES_CONNECTION_STRING=Host=<postgres-host>;Port=5432;Database=dorknet;Username=<user>;Password=<password>;SSL Mode=Require;Trust Server Certificate=true
```

`docker-compose.microservices.dokploy.yml` attaches every backend service
that opens database connections to both the stack's default network and
Dokploy's external `dokploy-network`. If you use another Dokploy-managed
database service, the hostname in `DORKNET_POSTGRES_CONNECTION_STRING`
must resolve to a Docker-network address from inside a DorkNet service:

```bash
docker exec <web-or-platform-container> getent hosts <postgres-host>
```

That should return a container/network IP, not `127.0.0.1`.

If you use the bundled compose Postgres, `POSTGRES_PASSWORD` must match
the password that initialized the existing Postgres volume. Changing
`POSTGRES_PASSWORD` later does not update the already-created `dorknet`
database user. Restore the original password, reset it inside Postgres,
or recreate the Postgres volume.

### Cloudflare Tunnel

In Cloudflare Zero Trust, configure two public hostnames:

```text
yourdomain.com      -> http://gateway:8080
*.yourdomain.com    -> http://gateway:8080
```

The wildcard covers `api`, `auth`, `rooms`, `notify`, `cdn`, `clubs`,
`commerce`, and the other client-facing subdomains. The apex rule is
separate because wildcard DNS does not cover the root domain. Let
Cloudflare create the tunnel DNS records, or create CNAME records to the
tunnel target Cloudflare gives you.

Do not point the tunnel at individual service containers. All public
traffic should go to `http://gateway:8080`.

### Keeping strangers out

The server only answers signed-in players, on the CDN hosts as well: room,
invention and recording files need the login the game sends with every
request. Pictures, videos and the loading tips are open. Room files are sent
with `Cache-Control: private`, so don't add a cache rule that overrides it.

To stop such requests before they reach the server, add a WAF custom rule in
Cloudflare (Security rules, action Block):

```text
http.host eq "cdn.yourdomain.com"
and (starts_with(http.request.uri.path, "/room/")
  or starts_with(http.request.uri.path, "/invention/")
  or starts_with(http.request.uri.path, "/unity_assets/"))
and not any(http.request.headers.names[*] eq "authorization")
```

### Only our own clients

Optional. If you only give builds to people you know, Cloudflare Access can
turn away everything that isn't one of your builds before it reaches the
server. The PC mod and the Quest build then send a key, an Access service
token, with every encrypted request to your server's hosts, the WebSocket
included, and to no others.

The key says "this is our client", not who the player is; players still sign
in as before. Whoever has a build can dig the key out of it, so give builds
only to people you trust ([Client downloads](#client-downloads):
`DorkNet__Downloads__RequireSignIn`), and replace the key if one gets out.
With `EnableTlsTrustBypass` on, which skips Rec Room's own certificate check, the
game doesn't check who answers either: somebody in control of a player's network
could read the key, as they could the player's login.

1. **Make the key.** Zero Trust → Access controls → Service credentials →
   Service Tokens → Create Service Token. When it expires, every build stops
   working, so take the longest duration. Copy the Client ID and the Client
   Secret; the secret is shown only once.
2. **Put it into the builds.** `AccessClientId` and `AccessClientSecret` in
   `dorknet-clientmod.json` (PC) and `dorknet-quest.cfg` (Quest). With Jenkins
   these are the credentials `clientmod-config` and `quest-config`. Never
   commit either file.
3. **Hand out the new builds** and wait until everybody has one. Until step 4
   the key does nothing. A PC player can also add the two lines to
   `UserData\dorknet-clientmod.json` and start the game again; the MelonLoader
   log then says `accessKey=True`.
4. **Close the door.** Zero Trust → Access controls → Applications → Create
   new application → Self-hosted and private. Add the hosts below as public
   hostnames and one policy with the action **Service Auth** that includes the
   token. Under Additional settings turn on **401 Response for Service Auth
   policies**. Older builds can't connect from this moment on. To open it
   again, delete the application.

Hosts for the application: `api`, `auth`, `accounts`, `cards`, `cdn`, `chat`,
`clubs`, `cms`, `commerce`, `data`, `discovery`, `econ`, `leaderboard`, `link`,
`lists`, `match`, `moderation`, `notify`, `platformnotifications`,
`playersettings`, `roomcomments`, `rooms`, `storage`, `studio`, each in your
host style. Start with `cdn` alone and join a room before you add the rest,
`notify` last: it is a WebSocket, and without it nobody gets past the start.

What has to stay open:

| Address | Why |
|---|---|
| `ns` | the game's first request, perhaps before the mod is ready; it only lists the other hosts |
| `img`, and `/video/*` on `cdn` | pictures on the website, and video players that can't send a key. Plex links are signed. For the path use Destinations → Public path overrides |
| `/photon/customauth` on `auth`, `/api/auth/v1/photon` on `api` | asked by Photon's servers, if you use custom authentication. Also public path overrides |
| the apex, `www`, `feed`, `admin` | web pages. The admin page has an application of its own |

**To replace the key**, use Rotate secret on the token. Keep the current secret
valid for as long as players need to get the new build, or revoke it at once if
it was leaked.

### Public Hosts

The client service map and the browser surfaces expect these hosts to
reach the gateway:

```text
yourdomain.com
www.yourdomain.com
admin.yourdomain.com
api.yourdomain.com
auth.yourdomain.com
accounts.yourdomain.com
bugreporting.yourdomain.com
cards.yourdomain.com
cdn.yourdomain.com
chat.yourdomain.com
clubs.yourdomain.com
cms.yourdomain.com
commerce.yourdomain.com
data.yourdomain.com
datacollection.yourdomain.com
discovery.yourdomain.com
econ.yourdomain.com
feed.yourdomain.com
gamelogs.yourdomain.com
geo.yourdomain.com
img.yourdomain.com
leaderboard.yourdomain.com
link.yourdomain.com
lists.yourdomain.com
match.yourdomain.com
moderation.yourdomain.com
notify.yourdomain.com
ns.yourdomain.com
platformnotifications.yourdomain.com
playersettings.yourdomain.com
roomcomments.yourdomain.com
roomieintegrations.yourdomain.com
rooms.yourdomain.com
storage.yourdomain.com
strings.yourdomain.com
strings-cdn.yourdomain.com
studio.yourdomain.com
thorn.yourdomain.com
videos.yourdomain.com
```

With Cloudflare Tunnel, the apex and wildcard hostname rules cover the
list. If you deploy without a tunnel, every host must route to the
gateway container on port `8080`.

### Smoke Checks

After Dokploy finishes rebuilding, verify the gateway and service map:

```bash
curl https://api.yourdomain.com/healthz
curl https://api.yourdomain.com/internal/services
curl https://api.yourdomain.com/internal/services/health
curl https://api.yourdomain.com/internal/routes
curl https://api.yourdomain.com/api/versioncheck/v4?v=20201210
```

The version check should return:

```json
{"VersionStatus":0}
```

Browser hosts should route to `web` and return static files:

```bash
curl -I https://yourdomain.com/
curl -I https://admin.yourdomain.com/
curl -I https://feed.yourdomain.com/
```

Inside the running web container, these files must exist:

```bash
docker exec <web-container> sh -lc 'ls -la /app/wwwroot/admin /app/wwwroot/site /app/wwwroot/feed'
```

Expected key files:

```text
/app/wwwroot/admin/index.html
/app/wwwroot/site/index.html
/app/wwwroot/feed/index.html
```

`/internal/routes` shows which host/path patterns route to each service
slice or to the monolith fallback. `/internal/services/health` reports
gateway-visible health for each backend service.

For the admin page's browser routes, auth flow, same-origin API calls,
and focused troubleshooting, see [`admin.md`](admin.md).

### Useful Logs

```bash
docker logs <stack>-gateway-1 --tail=200
docker logs <stack>-web-1 --tail=200
docker logs <stack>-moderation-1 --tail=200
docker logs <stack>-platform-1 --tail=200
docker logs <stack>-cloudflared-1 --tail=200
```

If `admin.<domain>` or the apex returns 404, check the `web` logs for
static-host probes such as:

```text
probe="/app/wwwroot/admin/index.html" exists=False
```

That means the `web` image did not include the built SPA assets or the
old container is still running. Force a clean Dokploy rebuild on the
latest branch commit.

Admin browser traffic on `admin.<domain>` is routed to `web`. The
`moderation` service is still useful when testing the `/api/admin/*`
path family through non-admin hosts.

---

## Local Microservices

For local service-split testing without Dokploy:

```bash
docker compose -f docker-compose.microservices.yml up --build
```

This starts the gateway on host port `8080`, all service slices, the
monolith fallback, Postgres, and Redis. The local compose file does not
start `cloudflared`; direct local testing uses Host headers:

```bash
curl -H 'Host: api.localhost' http://localhost:8080/healthz
curl -H 'Host: admin.localhost' http://localhost:8080/
curl -H 'Host: localhost' http://localhost:8080/
```

Set `DORKNET_S3_*` if you need blob/image features locally. Leaving S3
blank is fine for API smoke tests that do not touch object storage.

---

## Standalone Server Fallback

The root `Dockerfile` builds the standalone `DorkNet.Server` image. Use
it for local debugging, narrow rollback tests, or a temporary
single-container deployment. The current production docs and Dokploy
workflow assume the microservices compose stack instead.

Create a Dokploy **Application** only if you intentionally want the
single-container fallback:

| Field | Value |
|---|---|
| Source | This GitHub repo / branch |
| Build type | Dockerfile |
| Dockerfile path | `Dockerfile` |
| Context | `.` |
| Container port | `8080` |

Standalone environment variables use the direct .NET configuration keys:

```env
ASPNETCORE_ENVIRONMENT=Production
ASPNETCORE_URLS=http://0.0.0.0:8080
DOTNET_RUNNING_IN_CONTAINER=true

DORKNET_DOMAIN=yourdomain.com
DORKNET_JWT_SECRET=replace-with-at-least-64-random-characters

Database__Provider=postgres
ConnectionStrings__Default=Host=<postgres-host>;Port=5432;Database=dorknet;Username=<user>;Password=<password>
ConnectionStrings__Redis=redis://<redis-host>:6379

S3__Endpoint=https://your-s3-api-endpoint
S3__AccessKey=your-access-key
S3__SecretKey=your-secret-key
S3__Region=garage

Photon__AppId=your-photon-realtime-app-id
Photon__VoiceAppId=your-photon-voice-app-id
Photon__CloudRegion=eu
DorkNet__DefaultClientVersion=december_2020_12_18
DorkNet__SupportedVersions__0=december_2020_12_18
DorkNet__BuildIdToVersionKey__20201210=december_2020_12_18
```

Every public host listed above must route to this single container when
running standalone.

---

## S3 Storage

DorkNet uses S3-compatible storage for room blobs, profile images, camera
photos, and CDN/image pipeline backing data. Create these buckets before
production cutover:

```text
profile-images
camera-photos
room-blobs
```

Garage-style endpoints usually use:

```env
S3__Endpoint=https://your-garage-or-s3-api
S3__Region=garage
S3__AccessKey=...
S3__SecretKey=...
```

Cloudflare R2 uses the S3 API endpoint, not a public bucket URL:

```env
S3__Endpoint=https://<cloudflare-account-id>.r2.cloudflarestorage.com
S3__Region=auto
S3__AccessKey=<r2 access key id>
S3__SecretKey=<r2 secret access key>
S3__MaxErrorRetry=1
S3__TimeoutSeconds=300
```

For the microservices compose files, use the `DORKNET_S3_*`
equivalents; compose maps them into `S3__*` for the service containers.

---

## First-Time Cutover From SQLite

1. Stop the local server so the SQLite source stops accepting writes.
2. Snapshot the SQLite database.
3. Provision Postgres, Redis, and separate S3-compatible storage.
4. Run the migration/import tooling against the new Postgres and S3
   targets.
5. Deploy the microservices compose stack.
6. Verify `/healthz`, `/internal/services/health`, versioncheck, and
   the browser static hosts before sending players to the new host.

The database bootstrap path uses advisory locking so multiple service
containers can start without racing schema/bootstrap work.

Rollback before players write to Postgres is simple: stop the deploy and
return to the SQLite snapshot. After players write to Postgres, rollback
means losing post-cutover writes unless you migrate them back.

---

## Meta Quest client

DorkNet also serves a sideload-patched Rec Room 2023.03.21 **Quest** client
(versionCode 2128210, appVersion `20230317` — the same version the PC client
reports, so Quest and PC players share rooms). The same DNS/TLS/Photon/image-
signing setup here serves it; the only Quest-specific server behaviour is the
placeholder-platform-id handling in `PlayerService`. See [`quest.md`](quest.md)
for the operator view and [`../DorkNet.Quest/README.md`](../DorkNet.Quest/README.md)
for building and installing the patched APK.

---

## Client downloads

Optional. When CI publishes the client builds to a bucket
(`ci/downloads/publish.py`, see `ci/jenkins/README.md`), the server can offer
them on the public site:

- a **Downloads** page (`/downloads`) listing every published file with its
  size and SHA-256;
- on that page, a **Steam Frame** version of the Quest package too, when CI
  made one. Players install it with FramePort (see [`quest.md`](quest.md));
- **Latest build** on the **Quest** page, which installs the newest Quest
  package straight from the server: the browser reads it with HTTP Range
  requests, so nothing is downloaded first.

The server reads `manifest.json` and the files over plain HTTP, from inside
your network, and streams them to the browser. Only files the manifest lists
are served. The bucket itself never needs to be public.

```env
# Where manifest.json is: e.g. Garage's web endpoint on the internal network.
DorkNet__Downloads__BaseUrl=http://garage-<service uuid>:3902
# Optional Host header, for web endpoints that pick the bucket by host name
# (Garage serves the bucket whose name matches it).
DorkNet__Downloads__Host=<bucket name>
```

Unset, the site hides both features. The builds contain Rec Room's own game
files: only turn this on when the site is behind an access proxy (e.g.
Cloudflare Access) that admits just your community. The downloads routes
answer only on the apex host, where the site lives, and return 404 on every
other host the server accepts, so leaving the game's own subdomains open for
the client doesn't expose the files. Put the apex behind the proxy.

To serve the builds only to players signed in with a linked DorkNet account
(see [External sign-in](#external-sign-in-openid-connect)), also set:

```env
DorkNet__Downloads__RequireSignIn=true
```

The manifest and files then answer `401` until the visitor signs in, and the
Downloads and Quest pages offer **Sign in** instead.

---

## External sign-in (OpenID Connect)

Optional. Players sign in to the website, and admins to the admin panel,
with any OpenID Connect provider: a Cloudflare Access SaaS application,
Google, Authentik, Keycloak and so on. The game client keeps its own login.

The first time someone signs in, the website asks for their DorkNet username
and password, once, to link the provider identity to that account. After that
the provider sign-in is enough. The link is keyed on the provider's issuer and
subject (`iss` + `sub`), never on the email address, so a changed or reused
email can't take over an account. A player has one linked identity per
provider; **Account** (`/account`) shows it and can unlink it.

```env
# The provider's issuer URL (discovery at {Authority}/.well-known/openid-configuration).
DorkNet__SignIn__Authority=https://<provider>/...
DorkNet__SignIn__ClientId=<client id>
DorkNet__SignIn__ClientSecret=<client secret>
# Optional: button label ("Sign in with ..."), default "single sign-on".
DorkNet__SignIn__DisplayName=Cloudflare
# Optional: scopes, default "openid email profile".
DorkNet__SignIn__Scopes=openid email profile
# Optional: also read the userinfo endpoint (default false; the ID token is
# enough for most providers, and Cloudflare Access's userinfo can't be read).
DorkNet__SignIn__UseUserInfoEndpoint=false
```

Register these redirect URIs at the provider, one per host people sign in on:

```text
https://<site host>/api/auth/external/callback
https://<admin host>/api/auth/external/callback
```

The server builds the redirect URI from `Domain:Scheme` and the request's
host, so a TLS-terminating proxy in front doesn't turn it into `http://`.

**Cloudflare Access as the provider.** In Zero Trust, add an application of
type **SaaS**, choose **OIDC**, and enter the redirect URIs above. Give it the
same Access policies as the site, so the people who can open the site can
sign in. Copy the issuer, client ID and client secret into the settings
above.

Sessions are HttpOnly cookies per host (`dorknet_session`, 30 days, sliding).
The keys that encrypt them are stored in the database (`DataProtectionKeys`),
so redeploys and extra replicas keep everyone signed in. They're stored
encrypted with a key derived from the server secret (`DORKNET_JWT_SECRET`),
so a database backup alone can't forge sessions; changing that secret signs
everyone out. Unlinking the
identity, deleting the account or banning the player ends the session on the
next request. Wrong passwords on the link form are limited to 5 per 15
minutes per provider identity and per username.

Unset, the website shows no sign-in, and the admin panel only the password
form.

---

## Plex on Remote Video Players

Optional. Connects one Plex Media Server, so allowed players can browse it in
the game and play titles on a Remote Video Player for the whole room.

**Connecting it.** Sign in with Plex on the admin panel's Plex page. That opens
Plex's own sign-in page, then you pick the server, the libraries players see
and, if you like, whose Plex history gets what rooms watch. This server has to
reach `plex.tv` and the Plex server for that; it tries the addresses Plex lists
for the server (turn on Remote Access unless both are on one network) and looks
again when one stops answering. Plex's relay is the last resort and too slow
for most videos.

The environment works too, for a server without an admin panel or an address
Plex doesn't know. It is used while nobody is signed in to Plex. `BaseUrl` is
also the first address tried for a server picked on the page.

```env
# The Plex server, as this server reaches it (not as players do).
DorkNet__Plex__BaseUrl=http://<plex host>:32400
# An X-Plex-Token for that server. Secret: it is never sent to players.
DorkNet__Plex__Token=<token>
# Optional: only these libraries, by name, comma separated. Default: all
# movie and TV libraries. Only for the server set here.
DorkNet__Plex__Libraries=Movies,TV Shows
```

These apply either way:

```env
# Optional: tallest picture (default 1080) and highest bitrate in kbps
# (default 12000) that is passed through without converting.
DorkNet__Plex__MaxHeight=1080
DorkNet__Plex__MaxBitrate=12000
# Optional: bitrate of converted titles in kbps (default 4000, 720p).
DorkNet__Plex__ConvertBitrate=4000
# Optional: how many titles may be converting at once (default 3, 0 = never;
# titles that not every player could open are then not offered).
DorkNet__Plex__MaxConversions=3
# Optional: highest bitrate in kbps of an original file sent to PC players
# with mpv (default 40000, 0 = always send them what the others get).
DorkNet__Plex__OriginalBitrate=40000
```

Nobody has access until you give it: tick **Plex on video players** on the
player in the admin panel ([`docs/admin.md`](admin.md#plex-on-video-players-plex)).
Admins always have it.

**What is stored.** The sign-in is one row in the database (`PlexAccount`). Its
Plex tokens are encrypted with a key that depends on the server secret, so
changing the secret means signing in to Plex again. No token is sent to a
browser or a game. Other replicas follow a change within 15 seconds.

**Watch history.** With a user picked, their Plex account gets what each room
watches: where it is (every 10 seconds, once per room however many watch) and
what was finished. Any user of the account's Plex Home can be picked, if the
server is shared with them. One with a PIN needs it once, when picked; it goes
to Plex and is neither stored nor logged. Without a user Plex records nothing.
Each player's own place is kept here in any case.

**What plays how.** MP4 files with H.264 video and AAC audio, within the
limits above, are passed through as they are. For everything else the server
asks Plex to convert, which uses the Plex machine's encoder. Plex delivers
conversions as HLS, and the game can't open HLS (Windows' video reader refuses
the playlist), so this server repackages the segments as one seekable MP4
while they are being watched. Nothing is written to disk. Viewers of the same
title share one conversion, and it ends after 5 minutes without viewers.

PC players whose mod has mpv ([`README.md`](../README.md#plex-on-remote-video-players))
get the original file instead, whatever its format, up to `OriginalBitrate`.
Nothing is converted for them. They add `?original=1` to the same link.

A room's owner can also pick a smaller version in the watch: 20, 12 or 8 Mbps
(1080p), 4 or 3 Mbps (720p) or 1.5 Mbps (480p), as far as that is below the
original, `MaxHeight` and `MaxBitrate`. Then every viewer gets that conversion,
also those with mpv. Each title and quality is a conversion of its own and
counts toward `MaxConversions`.

**Traffic.** All video goes from Plex through this server to every viewer:
about 4-5 Mbps per viewer for a converted title (or the quality the room picked), up to `MaxBitrate` for one
that is passed through, and up to `OriginalBitrate` for each viewer with mpv.
The Plex machine uploads to this server, so when it sits on a home connection
that upload is the limit.

**Links.** A pick is a link such as `https://cdn.<apex>/video/plex/<id>-<expiry>-<signature>.mp4`,
or `<id>-<kbps>-<expiry>-<signature>.mp4` for a picked quality.
The game fetches it without signing in, so the signature is the check: a link
works for that one title, for 24 hours. Changing the server secret ends all of
them, and so does changing to another Plex server or signing in for the
first time when the server came from the environment. Replicas must share the server secret, as they already do.
Conversions are kept in the memory of the replica that started them, so with
several replicas route `/video/plex/` to one of them. A title's subtitle files
are at `<link>/subtitles/<id>`, open to whoever has the link.

**Subtitles from the internet.** Players who control a room's video can have
Plex search for subtitles and download them. That uses the Plex server's own
subtitle search, so this server contacts nobody else, and what is downloaded
stays with the title in your Plex library. A player can search 30 times and
download 10 per hour.

**Watching together.** Viewers' mods report every few seconds how their player
is doing. That, the room's subtitles and sound, its queue and whether everyone may control the video are kept in Redis
when it is configured, otherwise in memory, and expire by themselves. With
several replicas, configure Redis: it is also what lets only one of a room's
owners start the next title. How far each player got in what they watched, which is also their history, is
in the database (`PlexProgress`), separately for each Plex server, and goes when their account is deleted.

**Behind a CDN or proxy**, keep `/video/plex/*` out of the cache (on
Cloudflare: a Cache Rule with *Bypass cache*). Responses say
`Cache-Control: private, no-store`, but a cache-everything rule can override
that. Check your provider's terms too: some plans restrict serving video.

---

## Room archive

Optional. Lets admins import rooms from a folder on an SFTP server. The settings
are `RoomArchive__*`, and the login is a Docker secret or a mounted file under
`/run/secrets/`: [room-archive.md](room-archive.md#1-connecting-it).

---

## Photon Cloud

Use your own Photon AppIds. Rec Room's original Photon AppIds reject
external clients because their dashboard points CustomAuth at the
official backend.

1. Create a Photon Realtime app at <https://dashboard.photonengine.com>.
2. Create a Photon Voice app if voice chat is needed.
3. Set:

```env
Photon__AppId=<your realtime AppId>
Photon__VoiceAppId=<your voice AppId>
Photon__CloudRegion=eu
```

Server-side Photon custom auth exists at `/photon/customauth`, but the
2020 client does not send the needed AuthValues without client patching.
Leave Photon dashboard "Reject if Auth Failed" off unless the client mod
is updated to send `userid` and `LoginLock`.

---

## Future Schema Changes

SQLite dev DBs apply EF migrations. The production Postgres path is still
based on `EnsureCreated()` plus idempotent bootstrap steps. Until that is
changed to `Migrate()` under the same advisory lock, treat production
schema changes as explicit deployment work:

1. Add or update the entity model.
2. Add the migration for SQLite/dev.
3. Add any needed idempotent Postgres bootstrap SQL.
4. Deploy and verify `/healthz` and `/internal/services/health`.

See [`../DorkNet.Server/Data/MIGRATIONS.md`](../DorkNet.Server/Data/MIGRATIONS.md)
for the detailed migration discipline.
