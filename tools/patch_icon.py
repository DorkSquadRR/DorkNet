#!/usr/bin/env python3
"""Give a Rec Room PC exe DorkNet's icon.

Unity builds a game's icon into its exe as nine uncompressed pictures, 16 to
256 pixels wide. The size of such a picture in bytes depends only on its width,
so ours (dorknet.ico, the same nine) fit exactly where theirs are: nothing else
in the file moves or changes. The exe isn't signed, so there's no signature to
break. Works on Windows, Linux and macOS, and twice is fine.

    py -3 tools/patch_icon.py path/to/RecRoom.exe
"""
from __future__ import annotations

import struct
import sys
from pathlib import Path

ICON = Path(__file__).resolve().parent / "dorknet.ico"
RT_ICON = 3


class PatchError(Exception):
    pass


def read_ico(ico: bytes) -> list[bytes]:
    """The pictures in an .ico file."""
    kind, count = struct.unpack_from("<HH", ico, 2)
    if kind != 1:
        raise PatchError("not an .ico file")
    entries = (struct.unpack_from("<II", ico, 6 + 16 * i + 8) for i in range(count))
    return [ico[start:start + size] for size, start in entries]


def find_icons(exe: bytes) -> list[tuple[int, int]]:
    """Where an exe's icon pictures are: (offset, size)."""
    if exe[:2] != b"MZ":
        raise PatchError("not an exe")
    pe = struct.unpack_from("<I", exe, 0x3C)[0]
    if exe[pe:pe + 4] != b"PE\0\0":
        raise PatchError("not an exe")
    sections, optional = struct.unpack_from("<H", exe, pe + 6)[0], struct.unpack_from("<H", exe, pe + 20)[0]
    for i in range(sections):
        header = pe + 24 + optional + 40 * i
        if exe[header:header + 8].rstrip(b"\0") == b".rsrc":
            address, _, start = struct.unpack_from("<III", exe, header + 12)
            break
    else:
        raise PatchError("no resources in this exe")

    # A tree: type, then name, then language, then where the data is.
    def leaves(directory: int):
        named, numbered = struct.unpack_from("<HH", exe, start + directory + 12)
        for i in range(named + numbered):
            key, to = struct.unpack_from("<II", exe, start + directory + 16 + 8 * i)
            if directory == 0 and key != RT_ICON:
                continue
            if to >> 31:
                yield from leaves(to & 0x7FFFFFFF)
            else:
                data, size = struct.unpack_from("<II", exe, start + to)
                yield data - address + start, size

    return list(leaves(0))


def patch_bytes(exe: bytes, ico: bytes) -> tuple[bytes, int]:
    """The exe with the .ico file's pictures, and how many those are."""
    icons = find_icons(exe)
    if not icons:
        raise PatchError("no icon in this exe")
    ours = {len(picture): picture for picture in read_ico(ico)}
    out = bytearray(exe)
    for start, size in icons:
        # The header has to match too: 40 bytes, and the picture's width.
        if size not in ours or exe[start:start + 8] != ours[size][:8]:
            raise PatchError(f"this exe has an icon picture of another kind ({size} bytes)")
        out[start:start + size] = ours[size]
    return bytes(out), len(icons)


def main() -> None:
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    exe = Path(sys.argv[1])
    try:
        patched, count = patch_bytes(exe.read_bytes(), ICON.read_bytes())
    except (OSError, PatchError) as ex:
        sys.exit(f"patch_icon: {ex}")
    exe.write_bytes(patched)
    print(f"{exe.name}: {count} icon pictures replaced")


if __name__ == "__main__":
    main()
