# Room files: how a saved room works, and what the 2023 client can open

What is inside a `.room` file, how a Rec Room Studio room is put together, and
why a room saved by a later game often does not open in the 2023.03.21 client.
Read from the client's IL2CPP dump, the protobuf descriptors of both games,
about 2,100 archived rooms, and checked in the 2023 client.

## 1. The parts of a room

| Part | Holds | Where |
|---|---|---|
| Room and sub-room details | name, roles, the **base scene** (`UnitySceneId`), the Studio asset id (`UnityAssetId`) | `GET rooms/{id}` |
| Room blob (`DataBlob`, `.room` / `.dat`) | everything placed in the game: objects, Maker Pen shapes, circuits, settings | CDN, `room/{name}` |
| Studio bundle (`.assetbundle`) | scenery made in Unity | CDN, `room/{UnityAssetFilename}` |

The client opens the base scene, loads the Studio bundle into it when the
sub-room names an asset, and then builds the objects from the blob.

## 2. The room blob

A blob is one protobuf message, `rec_room.PersistedRoomData`, without a header
or compression.

| Field | Name | Notes |
|---|---|---|
| 1 | `DEPRECATED_version` | |
| 2 | `persistence_views` | one entry per object, see below |
| 3 | `last_save_time` | |
| 4 | `activity_id` | base scene GUID, as text |
| 6 | `sub_room_id` | |
| 18 | `circuit_data` | circuits V1 |
| 20, 21 | tool tags, connectable graph | |
| 22, 23, 31 | game, room and creative roles | |
| 24 | scene settings | |
| 28 | `circuit_v2_data` | circuits V2, see below |
| 29 | `object_model_data` | object world, see 2.3 |
| 30 | `version` | room format version |
| 32-35 | moods | see [scene moods](recroom-2023-scene-moods.md) |
| 36, 37 | localisation scope, coordinate beacons | |

The highest versions named in the 2023.03.21 client, and the highest seen in the
archive. For `version`, use 16: the client names 19, but it was seen refusing 19,
so the server sends at most 16 (see the
[version clamp](admin.md#imported-room-version-clamp-settings)):

| | 2023.03.21 | Latest seen |
|---|---|---|
| `version` (30) | 19 (use 16) | 141 |
| `circuit_v2_data.version` (28 → 1) | 26 | 115 |
| object world version (29 → 1) | 2 | 6 |

### 2.1 Objects

Each `persistence_views` entry is one placed object. The fields that matter most:

| Field | Name | Notes |
|---|---|---|
| 1 | `id` | GUID, little-endian bytes |
| 10 | `transform` | `position`, `scale`, an old Euler rotation (2) and `quaternion_rotation` (6) |
| 11 | `spawnable_tool_data.prefab_id` | which object it is; GUID, little-endian bytes |
| 12 | `shape_container_data` | the shapes of a Maker Pen object |
| 65 | `control_panel_data` | the circuit board that belongs to the object |
| 100 | `encoded_entity_idx` | link into the object world of later versions |

The 2023 client reads `quaternion_rotation` itself. Only the 2020.12 client
needs the Euler form. Unity builds a rotation as Z, then X, then Y
(`R = Ry · Rx · Rz`); any other order turns objects the wrong way.

A prefab id the client does not have is skipped and logged as
`Bad View Data detected. Expected a prefab, but found none`. It does not stop
the room from loading. An object made in Studio has its prefab in the room's own
bundle.

### 2.2 Maker Pen shapes

`shape_container_data` holds `shape_collection.shapes` and a `physics_mode`
(0 solid, 1 decoration without collision, 2 physical and sticky, 4 physical).
A `ShapeData` is:

| Field | Name | Notes |
|---|---|---|
| 1 | `shape_type` | 8 box, 3 sphere, 4 cylinder, 10 wedge … 38 triangle. 38 is the last one this client has |
| 2, 18 | `shape_color`, `shape_material` | same numbers in every version |
| 7, 8 | position, Euler rotation | relative to the object |
| 13 | `scale` | one number; the proportions are in `mesh_shape_data.aspect_ratio` |
| 14, 15 | `uv_offset`, `uv_scale` | |
| 16 / 17 | `mesh_shape_data` / `curve_shape_data` | a solid shape, or a tube or ribbon with control points |

### 2.3 The object world

Later games moved places and shapes out of `persistence_views` into
`object_model_data`: a version number (field 1) and a saved Unity Entities world
(field 2). From version 4 on the world is a length and an LZ4 block; unpacked it
starts with `DOTSBIN!`. The views stay in the blob, but **without a
`transform`**, and point into the world with `encoded_entity_idx`.

The 2023 client knows version 2 and ignores the rest, so in such a room every
object loses its place and all Maker Pen shapes are gone. About 170 of the 2,100
archived rooms are like that.

### 2.4 Circuits V2

`circuit_v2_data.root` is a graph: `node_datas` (chips), `edges` (wires) and
`child_graphs` (the inside of circuit boards). `node_type` is the chip's GUID.
The client has 623 chips; later games have about 1,330. Some old chips were made
again later under a new GUID. A graph version above 26 makes the client refuse
the whole room, even when it knows every chip in it.

## 3. Studio rooms

A Studio sub-room has a `UnityAssetId`. The client asks for it with
`unityAssetTarget` (0 = Windows) and `unityAssetVersion`. That version is the
**Unity version the bundle was baked with**, not a revision:

| Version | Baked with | 2023.03.21 client |
|---|---|---|
| 1 | 2020.3.33f1 | loads |
| 2 | 2021.3.19f1 | never finishes joining |
| 3 | 2021.3.29f1 | never finishes joining |
| 5, or none in the file name | 6000.0.27f1 | never finishes joining |

Archives name the files `<save>__bundle_t<target>[_v<version>].assetbundle`.
Version 3 and 5 were tried in the client; 2 is the same Unity release line as 3.

- Shaders are not in the bundle. It refers to a shared shader bundle, and the
  client sets the materials up again by shader name from the bundle's
  `MaterialMapAsset`.
- Later saves split the scene: next to the main bundle there are `__sub…`,
  `__ref…` and `__refid_…` bundles with the rest of the scenery. The main bundle
  alone is then a mostly empty room.
- Water (`Rec Room Studio/Water`) and holographic materials came later; this
  client shows them bright pink.
- The client keeps a downloaded bundle under its `UnityAssetId`. A changed bundle
  needs a new id, or players keep seeing the old one.

## 4. Why an imported room does not open

| What the player sees | Cause | What the server does |
|---|---|---|
| "You are playing on an older version of Rec Room", back to the dorm | circuits newer than version 26: about half of the archive (1,063 of 2,135 rooms) | nothing; the room has to be converted (section 5) |
| "Error downloading room assets", back to the dorm | an asset id without a bundle; the client then downloads `room/` with an empty name | names an asset only when there is a Windows bundle this client can load |
| The room never finishes loading | only bundles from a later Unity version | the same: such bundles are not offered |
| "Unknown scene location ID" in the client log, back to the dorm | a base scene added later, mostly "Rooms 2" (`5d4e40d8-…`) | places the sub-room in the Maker Room |
| Objects turned the wrong way | the blob was rewritten for the 2020 client | the rewrite is off unless asked for |

A Studio sub-room without a usable bundle opens without its scenery. The import
page lists those sub-rooms, so the missing file can be found or converted.

The server itself does not convert rooms. It stores a blob as it was saved, and
lowers the format version it reports. A room with circuits above version 26 has
to be converted first, and one with an object world (2.3) opens without its
shapes until it is. The admin site sends such rooms through a converter when one
is set up: [room-archive.md](room-archive.md#4-the-converter).

## 5. Converting a later room

What a converter has to do for this client:

1. **Places and shapes.** Read the object world, multiply each local place with
   its parents and write it to the view's `transform`. Write each shape container
   as a Maker Pen object with `shape_container_data`. Such an object also needs
   `tool_entity_data`, `creation_object_data` (`team_override` -1), `sticky_data`,
   `tool_cleanup_data` and `tagged_tool_data.tag_data`, even when they are empty.
2. **Tags.** The object world keeps them as references to tag entities. The first
   tag is the name of the object's kind, `makerpenobject` for Maker Pen objects.
3. **Circuits.** Give re-made chips their old GUID, take out chips this client
   does not have together with their wires, and set `DEPRECATED_kind` on every
   graph. Fixed-size values moved from field 3 to `backing_bytes` (6) in
   `CircuitSignalData`. The later Equals chip has one repeated input
   (`first_input_indices` `[0]`), the old one has two (`[0, 1]`). When a chip with
   one execution input and output goes away, connect the wires around it, or
   everything after it stops working.
4. **Prefabs.** Give re-made objects (interaction volume, animation gizmo, text,
   leaderboard) their old prefab id.
5. **Base scene.** Change it in the details and in `activity_id`.
6. **Versions.** Lower fields 1, 28 → 1 and 30 to what the client accepts, and
   remove `object_model_data`.
7. **Studio bundle.** Write every object again with the type trees of Unity
   2020.3, merge the side bundles into the main one, and give the result a new
   `UnityAssetId` and the file name ending `_v1`. Add `discreteCurveCount` of an
   animation clip's `m_StreamedClip` to its `curveCount`: Unity 2020 has only the
   one count and crashes in `EvaluateClip` without it.

What cannot come back: chips and objects the 2023 game never had (for example
data tables, objective markers, trails, computer-controlled characters and the melee zone).
