# The room archive

An admin can connect a folder with saved rooms to the server and import them
from the admin site (**Import rooms → From the archive**). This page covers
connecting it, the list the server makes of it, and the converter. What is
inside a room is in [recroom-room-files.md](recroom-room-files.md).

- The archive is on an SFTP server, or in a folder of the server's own machine.
- The server only lists folders and reads files there. It has no code that
  writes, renames or deletes in it. Still, give it a login that can only read.
- Uploaded zips (**From a zip**) go the same way and need no archive.

## 1. Connecting it

| Setting | Meaning |
|---|---|
| `RoomArchive__Host`, `RoomArchive__Port` | the SFTP server; the port is 22 unless set |
| `RoomArchive__Username` | the account |
| `RoomArchive__HostKey` | the server's key, `SHA256:…`; several with commas. Required: without it, "Update the list" fails and says which key it saw |
| `RoomArchive__Root` | the folder with the rooms. Nothing outside it is read. Without it, the folder the login starts in |
| `RoomArchive__Path` | a folder on this machine **instead of** an SFTP server |
| `RoomArchive__ConverterUrl` | the converter, such as `http://room-converter:8090` (section 4) |

The login is not a setting. The server reads it from files, which is how Docker
hands out secrets:

| File | Holds | Other place |
|---|---|---|
| `/run/secrets/room_archive_password` | the password | `RoomArchive__PasswordFile` |
| `/run/secrets/room_archive_key` | or a private key (OpenSSH or PEM) | `RoomArchive__PrivateKeyFile` |
| `/run/secrets/room_archive_passphrase` | that key's passphrase, if it has one | `RoomArchive__PassphraseFile` |

They are read each time it connects, so a changed secret works without a
restart. They are never logged and never sent to the admin site.

With Docker Compose:

```yaml
services:
  server:
    environment:
      RoomArchive__Host: files.example.com
      RoomArchive__Port: "22"
      RoomArchive__Username: rooms-reader
      RoomArchive__HostKey: SHA256:…
      RoomArchive__Root: rooms
      RoomArchive__ConverterUrl: http://room-converter:8090
    secrets: [room_archive_key]
secrets:
  room_archive_key:
    file: ./secrets/room_archive_key
```

On a platform without Docker secrets (Coolify's Dockerfile apps, for example),
add a **file mount** with the same path, `/run/secrets/room_archive_key`. It is
the same to the server. The image runs as the user `app` (id 1654), which has to be able to
read the file.

Use an account that can only read and only sees the rooms. Many storage
providers call this a sub-account with its own folder and a read-only switch.

## 2. The list

**Update the list** makes the server walk the archive and read every room: its
details file and the latest save of each sub-room. The first time takes minutes
to an hour, depending on the size and the line. After that only rooms whose
files changed are read again. When the connection breaks halfway, the old list
stays.

It finds:

- folders with a `room.json` (Studio dumps) or a `RoomDetails.json` (exports),
  up to 8 folders deep;
- the same inside zips, read in place without downloading the whole zip;
- not folders that start with `_` or `.`, and no zips inside zips.

The list is one JSON file, kept in the object storage as
`room-archive/rooms.json` (no public address leads there). **Download the list**
gives you a copy.

```jsonc
{
  "format": 1,
  "scannedAt": "2026-01-31T12:00:00Z",
  "place": "files.example.com, rooms",
  "rooms": [
    {
      "id": "054c00f022fd2e6a",          // from the path, the same after every scan
      "path": "Friend/MyRoom__123",      // the folder, or the zip it is in
      "inZip": "Rooms/Room_123",         // only for a room in a zip: its folder there
      "format": "studio",                // or "export"
      "roomId": "123",                   // its number on rec.net, as text
      "name": "MyRoom",
      "description": "…",
      "creatorId": "456",
      "tags": ["quest"],
      "createdAt": "…", "lastSavedAt": "…",
      "picture": "photos/main.jpg",
      "files": 126, "bytes": 1563007001,
      "needs": ["circuits", "scenery"],  // section 3
      "subRooms": [
        {
          "name": "Home", "subRoomId": "789", "folder": "Home__789",
          "saves": 12, "latestSave": 116506160, "savedAt": "…",
          "baseScene": "a75f7547-…",
          "roomVersion": 19, "circuitsVersion": 29, "objectsVersion": 2,
          "scenery": {                   // only when it uses Studio scenery
            "assetId": "03a5a667-…",
            "save": 116506160,           // the save whose file is used; missing when there is none
            "version": 5,                // the Unity it was made for; 1 is this game's
            "fromRoom": "9f…", "fromFolder": "Home__789" // when another copy has the file
          },
          "sceneryFiles": { "116506160": [3, 5] },
          "problem": "…"                 // when its latest save can't be read
        }
      ],
      "problem": "…",                    // when nothing of the room can be imported
      "stamp": "…"                       // changes when a file does
    }
  ],
  "problems": ["Friend/bad.zip: not a zip, or damaged"]
}
```

The same room is often there several times. The admin site shows one row per
rec.net number and picks the copy that can be read, has the newest save and has
its scenery, in that order. The others are under **Details**.

## 3. What a room needs

| `needs` | Meaning | Who does it |
|---|---|---|
| `circuits` | circuits newer than version 26; the client refuses the whole room | converter |
| `objects` | object world newer than version 2; places and shapes would be gone | converter |
| `scenery` | the Studio scenery was baked for a later Unity | converter |
| `sceneryMissing` | the archive has no scenery file for it; the room opens without | nobody |
| `baseScene` | a base room the client doesn't have; it gets the Maker Room | the import |
| `saveDamaged` | the latest save of a sub-room is empty or damaged; that sub-room is left out | nobody |

A room without the first three is imported as it is, so most older rooms need no
converter. Without a converter, the others are refused with that reason.

The import of one room:

1. Its files are collected: the details, the latest save of each sub-room (all
   saves with **Bring the older saves too**), pictures and sounds. A missing
   scenery file is taken from another copy with the same save number. An older
   save that had other scenery opens with none, and with the current one once it
   is restored.
2. If needed, the converter converts them.
3. The room is saved. With **Replace rooms that are already here**, the room of
   the same name is removed in the same step, so it stays if the import fails.
   A file that the object storage doesn't take is a failed import too.
   Neither is a room replaced by one with a damaged save.
   Dorms and the rooms the server came with are never replaced.

One scan or import runs at a time, also with several servers behind Redis. It
goes on when the page is closed; the page shows it again when you come back.
A server that loses Redis for 40 seconds stops its job, because another server
may start one after a minute.

## 4. The converter

The converter is a separate service with its own repository,
[DorkNet-RoomConverter](https://github.com/DorkSquadRR/DorkNet-RoomConverter).
It needs a folder with data made from the game's own files. **That folder is in
neither repository**; mount it into the container at `/data`. The server only
cares about this:

| Request | Answer |
|---|---|
| `GET /healthz` | 200 when it works |
| `POST /convert`, body: a zip with **one** room | 200 and the converted zip |
| `POST /convert?history=1` | the same, with the older saves converted too |

- The room in the answer has the same layout (`<room>/room.json` or
  `Rooms/<room>/RoomDetails.json`) and needs none of section 3's first three.
- `conversion.json` at the top of the zip is the report:
  `{"problems": 0, "lines": ["Home save 900: …"]}`. The admin site shows the
  lines; `problems` above 0 marks the room as one to look at.
- An error is a 4xx or 5xx with `{"error": "one sentence"}`, shown to the admin.
- The server waits up to 30 minutes.

What it has to change is in
[recroom-room-files.md, section 5](recroom-room-files.md#5-converting-a-later-room).
It has no login, so put it on a private container network and don't publish its
port.

## 5. The admin API

All under `/api/admin/v1/room-archive`, for admins only. Rooms are named by
their `id` from the list; a request can't name a path.

| Request | Does |
|---|---|
| `GET /` | is it connected, is the converter there, how old is the list |
| `GET /rooms?source=&q=&folder=&show=&page=` | 50 rooms a page; `folder` is one of the answer's `Folders`; `show` is `ready`, `convert`, `missing`, `new` or `here` |
| `GET /rooms/all` | the same search, every usable room in short |
| `GET /rooms/{id}`, `GET /rooms/{id}/picture` | one room with its other copies |
| `GET /rooms.json` | the list |
| `POST /scan` | makes the list again |
| `POST /import` | `{ids, source, ownerId, replace, olderSaves, inventions}` |
| `GET /job`, `DELETE /job` | what is running or ran last; stop it |
| `POST /uploads/{id}/read` | reads an uploaded zip; its id is then the `source` |

A zip is uploaded in pieces under 100 MB with
`/api/admin/v1/rooms/zip-upload-init`, `zip-upload-chunk/{id}?offset=` and
`zip-upload-abort/{id}`. It stays on the server that received it for 6 hours
after its last use, so with several servers the proxy has to send one admin
always to the same one (a sticky session). For scripts, `POST /api/admin/v1/rooms/zip-bulk-import` takes a zip in one request and
imports it as it is, without converting.
