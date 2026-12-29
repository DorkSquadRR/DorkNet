# Meta Quest client

DorkNet can be played on a standalone Meta Quest headset using a
sideload-patched Rec Room **2023.03.21** client. The patcher and the full build
and install guide live in [`../DorkNet.Quest/`](../DorkNet.Quest/README.md);
this page is the server operator's view.

## Which build

| | |
| --- | --- |
| Rec Room version | `2023.03.21` (versionName `20230317`, versionCode `2128210`) |
| Package (store) | `com.AgainstGravity.RecRoom`, arm64-v8a, IL2CPP |
| Ships | single APK + a ~1.4 GB OBB |

This build reports appVersion **`20230317`** — identical to the PC
`march-2023-03-21` client. The server hardcodes `"20230317"` in presence /
match / notification responses, so **Quest and PC players interoperate with no
server change**: the version gate (`GET api/versioncheck/v4`), the presence
`appVersion` string, and Photon room versioning all line up. Do **not** patch a
different Quest build (e.g. `20230414`) against this branch — a different
appVersion reads as "version mismatch, can't join".

## How it connects

There is no MelonLoader on Android, so `DorkNet.Quest` does the ClientMod +
Photon-byte-patch jobs with one native library (`libdorknet.so`) injected via a
`DT_NEEDED` entry on `libmain.so`. At runtime it:

- rewrites `<service>.rec.net` → `<service>.<ServerHost>` (for a server on
  `Domain:HostStyle = hyphen`, set `ServerHost = {service}-<env>.<apex>`) (the name server then
  hands out every other service URL — same bootstrap as the PC client);
- injects the operator's Photon app ids and fixed region (`PhotonRegion`; it
  must match the PC clients' `PhotonCloudRegion` or the two never meet);
- accepts the self-hosted TLS chain and image signatures;
- neutralises the integrity callbacks that would otherwise reject a re-signed,
  hook-loaded sideload;
- loads a second library, `libdorknet_mod.so`, with the PC mod's **Video** page
  for the watch ([Plex on Remote Video Players](deploy.md#plex-on-remote-video-players)).
  The server decides who can use it, with the same per-player switch as on PC.
  YouTube videos play on PC only; the page says so when one is on;
- brings [mpv](https://mpv.io), which plays Plex titles from the original file
  as on PC ([details](../DorkNet.Quest/README.md#mpv)).

So the **same DNS, TLS, Photon and image-signing setup from
[`deploy.md`](deploy.md) serves Quest** — every `*.<apex>` subdomain the PC
client uses must resolve and be covered by the cert.

## Accounts without a Meta account

If the build is made with a blank `OculusAppId` (the no-Meta-account build), the
client can't produce a real Oculus platform identity, so **every headset sends
the placeholder platform user id `1`**. The server must not treat that as an
identity, or all those players collapse into one shared account and are offered
each other's "remembered logins".

DorkNet handles this server-side in `PlayerService`
(`IsPlaceholderPlatformId`): platform ids `0`, blank and `1` are never stored on
an account, never matched by the cached-login lookup
(`cachedlogin/forplatformid`), and never used to synthesise a device id — those
players are keyed by `deviceId` alone, exactly like the PC Steam-emulator path.
A real Meta platform id (the Meta build) still tags and lists normally.

Because the placeholder never lists a remembered account, the title screen
would normally create a new account on every fresh headset. With
`AutoCreateAccount = false` (the default) the hook library opens the sign-in
page instead, so players log into their existing DorkNet account; set it to
`true` only on a server that allows sign-ups.

On a headset that reaches Meta, the Oculus platform also refuses the
"logged-in user" request for the renamed app ("Unable to load Oculus user
account"). The no-Meta build passes that refusal and hands the game the same
placeholder user id `1`.

Thanks to [RecFlare](https://github.com/recflare) for documenting this
pitfall in their Quest client notes.

> Covered by `DorkNet.Server.Tests/QuestPlaceholderPlatformIdTests.cs`. **Never
> add a rule that accepts platform id `1` as a real identity** — the whole
> no-Meta fleet sends the same value.

## Steam Frame (experimental)

The Quest package can run on a Steam Frame, through its Android layer
(Lepton). It has been tried on one headset: the 3D picture, colours, sign-in
and the Video page work, and Plex titles play in mpv. The game's own video
player shows nothing there. The client speaks Meta's old VrApi, so the package has
to be converted to OpenXR first, for example with
[FramePort](https://github.com/spoopyghosty0/frameport).

- Build the no-Meta package (`OculusAppId` blank) and convert that one.
- Turn on *render each eye separately* (`frame.unity_multipass`). With both
  eyes drawn in one pass the 3D picture is broken.
- Allow the microphone before the first start. The permission window opens as a
  flat window behind the game, which looks frozen until it is answered.
- Installing the app replaces its folder in `Android/obb` with a link to the
  installed app, which hides the `.obb`. Move the file out before installing
  and back into a real folder afterwards. Without it the game stays flat.
- Closing *Lepton Development* deletes the installed app, unless
  `LEPTON_NO_CLEANUP=1` is in its launch options.

**Don't hand a converted package to other players.** The conversion gives every
copy of one build the same Android device id, and the server tells players
without a Meta account apart by that id.

## Operator checklist

1. DNS + TLS for every `*.<apex>` service subdomain (see `deploy.md`).
2. Your own Photon Realtime/Voice app ids (see `deploy.md` → Photon Cloud).
3. Image signing key configured (`ImageSignatureService`), as for PC.
4. Build with `ServerHost=<apex>`, the Photon ids and region baked in, passing
   `-Obb` so you get a release folder (`DorkNet-<ver>.xapk` plus
   `install.cmd`/`install.sh`). Players install it from your site's
   **Quest** page (`https://<apex>/quest`, Chrome or Edge over USB) or with the
   installer scripts; the app appears as **DorkNet** under Unknown Sources.
   Share the `.xapk` however you like: the page reads it from the player's own
   disk, so your server never hosts game files.
5. Optionally, let players install the latest CI build without downloading it
   first: point the server at the downloads bucket CI publishes to
   (`DorkNet__Downloads__BaseUrl`, see `deploy.md` → Client downloads). The
   Quest page then offers **Latest build** next to **Choose file** and streams
   the package from the server during the install, and the site gets a
   **Downloads** page. The builds contain game files, so only do this with
   the site behind an access proxy.

No server component is Quest-specific beyond the placeholder-platform-id
handling above and the optional downloads proxy.
