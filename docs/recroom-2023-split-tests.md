# A/B tests in the 2023-03-21 client

Rec Room ran its A/B tests on [Statsig](https://statsig.com), and the full Unity
SDK (`StatsigUnity.Runtime`) ships in the client. DorkNet implements the part of
Statsig's client API that the SDK uses, so an admin can set any test, and
players can override them for themselves. Setting them is covered in
[admin.md](admin.md#ab-tests-settings) and the [README](../README.md#ab-tests).

Everything here was read from the 2023-03-21 PC client.

## How the client uses it

1. At startup the client requests `GET api/config/v1/amplitude` and reads
   `StatSigKey`. With no key it logs "StatSig is disabled" and uses a stand-in
   that answers every lookup with the caller's default.
2. With a key it posts the player to `<base>/initialize`, where the base is the
   constant `https://statsigapi.net/v1`. It does so again after sign-in, with
   the player's id. It gives up after 5 seconds.
3. The answer replaces the one saved in PlayerPrefs. If there is none, the saved
   one is used, so **an empty answer is what clears old values**.
4. Screens look values up by test and parameter name. A missing name, or a value
   of the wrong type, gives the default compiled in at that call.

## Why the server sends no key

A client without the mod can't be pointed anywhere else, so a key from the
server would make it send its player's id to the real statsigapi.net.
`StatSigKey` therefore stays empty, and the client mod
(`DorkNet.ClientMod/SplitTests.cs`) does the rest:

- it takes the server's address from the client's own request for
  `api/config/v1/amplitude`, which works for every host style;
- just before the SDK starts it changes the base address to
  `<server>/statsig/v1`, checks that it changed, and only then passes a key
  (`client-dorknet`; the SDK wants a `client-` or `test-` prefix, and the server
  doesn't check it).

If any step fails, the SDK stays off. The SDK sends its requests with
UnityWebRequest, which the mod's TLS bypass doesn't cover, so a server with a
self-signed certificate leaves every test on its default.

## A player's own values

The SDK's store (`NJHMIDKCDBL`) reads every answer with one method,
`IEBGNNIGACJ(string)`: the saved one when the store is made, and the fresh one
when it arrives. Each call replaces everything read before. The mod changes the
text on its way in, so a player's own values win over the server's. Calling the
method again with the last answer applies a change without a restart. The SDK
saves the answer as the server sent it, so they never end up in PlayerPrefs.

Pages that are open already need more than the new values. Every page has one
`StatsigModel`, and each part of the page that depends on a test hides or shows
itself when it appears or when that model announces a change. The game never
announces one. After a change the part that was showing hid itself the next time
the watch opened, while the part to replace it stayed hidden, so the home page
lost its row of menu buttons. The mod refreshes every `StatsigModel` after a
change (`SplitTests.Tick`); one on a hidden page catches up when it shows.

The page for them (`DorkNet.ClientMod/SplitTestsPage.cs`) is a tab in the
watch's settings. They're saved in `UserData\dorknet-tests.json` and never sent
to the server. A gate has its value directly under its name:

```json
{ "watch_layer": { "play_tab_enabled": true }, "photo_roll_gate": true }
```

The page leaves out tests marked `adminOnly` in the catalog (they change
sign-in, and a player who can't sign in can't undo that) and settings that take
free text or a list. The file can hold any of them.

## The old and the new watch

`watch_layer` picks between the old 3D pages (AGUI) and the new ones (RRUI):

| Setting | Old page when off |
|---|---|
| `new_watch_architecture_enabled` | Home (`HomeScreenFlow`), and the bar of tabs |
| `rrui_notifications_enabled` | Notifications (`MessagesWatchUIFlow`) |
| `rrui_people_menu_enabled` | People (`PeopleWatchUIFlow`) |

`WatchUI` reads the first when the watch is made and keeps it, so it needs a
restart. Two more pages are picked by game settings instead: Events
(`UseRRUIEventsScreen`, old unless set) and Backpack
(`RRUI.UseRRUIBackpackScreen`, new unless set). For the rest the client has no
old page left: Play, Store, Create, Chat, Clubs, Settings, profiles, rooms.

The new home page has six rows of menu buttons and shows one:

| `in_icons_or_layout_experiment` | Row |
|---|---|
| off | `SizeExperiment`: large with `home_larger_main_menu_enabled`, else smaller. Play only with `play_button_enabled` |
| on | `OldWatchExperiment`: new or old look (`new_home_layout_enabled`), new or old icons (`new_home_icons_enabled`) |

"Old or new watch" on the mod's page sets these together
(`DorkNet.ClientMod/WatchStyle.cs`), and opens the old backpack with the old
watch.

## Routes

Both are on the API host and need no session.

### `POST statsig/v1/initialize`

The request holds `user` and `statsigMetadata`, with the headers
`STATSIG-API-KEY` and `STATSIG-CLIENT-TIME`. DorkNet reads none of it: every
player gets the same answer. The answer holds only what an admin has set.

```json
{
  "feature_gates": {
    "<hash>": { "name": "<hash>", "value": true, "rule_id": "dorknet", "secondary_exposures": [] }
  },
  "dynamic_configs": {
    "<hash>": {
      "name": "<hash>", "value": { "play_tab_enabled": true }, "rule_id": "dorknet", "group": "dorknet",
      "is_user_in_experiment": true, "is_in_layer": false,
      "explicit_parameters": [], "secondary_exposures": []
    }
  },
  "layer_configs": {
    "<hash>": {
      "name": "<hash>", "value": { "play_tab_enabled": true }, "rule_id": "dorknet",
      "allocated_experiment_name": "", "explicit_parameters": [],
      "secondary_exposures": [], "undelegated_secondary_exposures": []
    }
  }
}
```

- `<hash>` is `Base64(SHA-256(name))`.
- A gate without `name`, `value` or `rule_id` is ignored.
- The client asks for some names as an experiment and others as a layer. No name
  is both, so each test is sent in both maps.
- Parameter names are case-sensitive: `LIMITING_ENABLED`, `UseFollowerCopy`.

### `POST statsig/v1/rgstr`

The SDK's log of which tests a player saw. There is no experiment to measure, so
it is not stored. It answers `200 {"success": true}`; the SDK keeps and resends
events after anything other than 200 or 201.

## New-player tests

Two things besides the test's own settings decide these:

- **`GroupName`.** `growth_q2_room_jackpot` and `growth_q2_room_category` count
  as on when the group is anything but `Control`, which is the default.
- **Account age.** Accounts created before a cutoff are left out. The cutoffs
  are gameconfig keys, written as `yyyy-MM-dd HH:mm`:

| Gameconfig key | Built-in default |
|---|---|
| `Growth.RoomJackpotAccountCreationCutoff` | `2021-11-07 00:00` |
| `Growth.RoomCategorySelectAccountCreationCutoff` | `2022-01-10 00:00` |
| `Growth.ForceQuickOrientationCreationCutoff` | `2022-06-01 00:00` |
| `Lifecycle.PlayMenuNegativeTestsCutoff` | `2021-11-07 00:00` |
| `Lifecycle.PlayMenuCardSizesAccountCreationCutoff` | `2099-12-31 23:59` |

The last one leaves everyone out, so the server always sends `2000-01-01 00:00`
for it. Nothing changes until
`lifecycle_2023q1_play_menu_card_sizes_per_plat_2_1` has a value.

## The catalog

`DorkNet.Server/Services/split-tests.json` lists each test with its parameters,
types and built-in defaults. The server and the client mod are both built with
it. It was made from the lookups
in the client's code and the test names stored in its prefabs. One known name is
missing from it: `experience_q1_home_carousels`, whose parameters aren't in the
client's code. A test that reads only numbers under an unusual name could have
been missed. Both can be set by name in the admin panel.

What each value does on screen has not been checked test by test.
