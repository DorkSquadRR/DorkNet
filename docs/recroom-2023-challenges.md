# Daily challenges, weekly challenges and levels (2023.03.21)

How the client counts them, read from its code and checked in the game.

## Where anything counts

Both lists only count in the game's own rooms (`IsRRO`): the daily tracker drops
what happened when `GameManager.AllowRewards` is false, and the weekly manager is
`Disabled_IsUGCRoom`. A dorm is not such a room. "Visit a #community room" can
therefore never be finished as a daily challenge, and a cheer given in the dorm
doesn't count.

## Daily challenges

`api/config/v2` → `DailyObjectives`: seven lists, Sunday first, picked by the
client's own weekday. An entry is `{"type": Int32, "score": Int32}`; **`score` is
how often**, not points. The texts are built into the client.

| Type | Text | Type | Text |
|---|---|---|---|
| 6 | Cheer someone | 502 | Hit opponents in Paintball |
| 8 | Cheer a room | 801 | Complete games in Soccer |
| 30 | Go to the RecCenter | 900 / 902 | Complete games in Bowling / Score a strike |
| 31 | Play games in #RRO rooms | 1000 / 1003 | Play Quest / Eliminate enemies in a Quest |
| 35 | Score a basket in the RecCenter | 2000 | Complete games in LaserTag |
| 202 | Score under par in Disc Golf | 3000 | Complete games in RecRoyale |
| 301 | Complete games in Dodgeball | 4000 | Complete games in StuntRunner |
| 402 | Score in Paddleball | 500 | Complete games in Paintball |

- `POST api/objectives/v1/updateobjective` `{Group: 0, Index, Progress, VisualProgress, IsCompleted}`:
  `Progress` is a **count** (2 of 3 is `2`). `myprogress` hands the same count back.
- `POST api/objectives/v1/cleargroup` `{"Group": 0}` starts a new day, at midnight
  where the player lives. It is not a completion and pays nothing.
- Finished ones are reported to `POST api/storefronts/v1/objectives`
  (`[{objectiveType, completionPercentage, roomId?}]`); older clients use
  `api/players/v2/objectives`. Types 10, 11, 12 are the three challenges
  (25 tokens each) and 13 is all of them (150), as the page says. Every other type
  is worth XP only: the game shows no tokens for those. A type pays once per player
  day and at most twice in 24 hours (`DailyPayouts`), because the client decides when
  its day starts.

## Weekly challenges

`GET api/challenge/v2/getCurrent` gives the week (`ChallengeMapId`), up to ten
`Challenges` and the reward. The page shows each `Description`. Any three give the
reward; `CompletedRequired` says that **this player** has done them.

The client sends `POST api/challenge/v2/updateProgress` after every step, a
dictionary in which **every value is text**: `ChallengeMapId`, `ChallengeId`,
`Config` (the whole config with the new count) and `Complete`.

### The config

A JSON tree every game event is checked against (`RecRoom.Challenges.Runtime`):

```json
{"ct":1,"t":3,"cc":0,"ctc":[{"ct":0,"wc":[{"ct":6,"vs":[2]},{"ct":9,"vs":[true],"v":"won"},{"ct":7,"vs":[{"l":"<scene id>"}]}]}]}
```

| Key | Meaning |
|---|---|
| `ct` 1 | counts: `ctc` what, `t` how many, `cc` how many so far |
| `ct` 0 | one event |
| `wc` | what the event must be; **all** must fit |
| `rc` | **reset** conditions: any that fits sets the count back to 0 |
| `c` | finished. Without it a finished challenge is listened to again after a restart and finishes once more |
| `ct` 6 | the event, `vs` one of its numbers |
| `ct` 7 | the place, `vs` a list of `{"l": RoomSceneLocationId}` |
| `ct` 9 | a yes/no value of the event, named `v` (`won`) |

Events: 1 game started, 2 game ended, 3 you were tagged, 4 you tagged someone,
10 flag captured. There is none for cheers or visits. Number 5 (enemy tagged)
exists, but nothing raises it.

DorkNet picks five new ones every Sunday (`WeeklyChallengeCatalog`); Settings →
Weekly challenges in the admin panel can replace them.

When a challenge finishes, the client takes it out of the list it is walking
through and logs `Error executing challenge event … Collection was modified`. That
is its own bug: the challenges after it miss that one event.

## The banner on the home page

The big card on top of the new home page and the "Limited Time Challenge" page get
their texts from `api/gameconfigs/v1/all` (`ServerSettingsService.LimitedTimeEventTextsAsync`),
under keys that start with `ProgressionEvents.`. Without them the card is empty and its
button does nothing. DorkNet fills them from this week's weekly challenges.

## New Player challenges

The game brings the texts, the help pictures and the families of these challenges
along (`NewPlayerChallengesConfig`) and shows only the ones the server names in
`api/checklist/v2/current`. `NewPlayerChallengeCatalog` names them all, in an order
in which a new player can do them. The ones of a family come one after the other.

`api/checklist/v2/complete` answers with a gift box, which the game puts in front of
the player; `gifts/consume` pays out what is in it: 25 tokens and 25 XP, or for the last
one of a family an item of the kind its picture shows. Each challenge pays once; a
second report gets an empty 204.

## Levels

The level bar is `XP / RequiredXp of the next level` (`DGFGIFIHCAJ.JIHCBHFJCIF`), so
- `XP` in `api/players/v*/progression` and in `PlayerProgressionLevelUpdate` is the
  XP **since the last level**, not all of it;
- `LevelProgressionMaps[n].RequiredXp` is what the step from level n−1 to n takes.
  Without an entry for the next level the bar is full.

Level n starts at `100 × (n−1)²` XP in the database (`LevelProgressionEntry.TotalXpFor`).
A level given without XP (a gift box, the admin panel) moves the XP up to its start;
otherwise the next XP would take the level away again.
