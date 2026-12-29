"""Tests for tools/patch_icon.py on a small made-up exe.

    python3 -m unittest discover -s tools -p "test_*.py"
"""
from __future__ import annotations

import struct
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import patch_icon as pi  # noqa: E402

ICO = pi.ICON.read_bytes()
SIZES = [16, 24, 32, 48, 64, 96, 128, 192, 256]
START, ADDRESS = 0x200, 0x4000


def picture(side: int, fill: int = 7) -> bytes:
    """Laid out as Unity does: header, pixels, one bit of mask for each."""
    header = struct.pack("<IiiHHIIiiII", 40, side, 2 * side, 1, 32, 0, 0, 0, 0, 0, 0)
    return header + bytes([fill]) * (4 * side * side + (side + 31) // 32 * 4 * side)


def build_exe(icons: list[bytes], other: bytes = b"version") -> bytes:
    """An exe with only a resource section: the icons, and one other thing."""
    def directory(entries: list[tuple[int, int]]) -> bytes:
        return struct.pack("<IIHHHH", 0, 0, 0, 0, 0, len(entries)) + b"".join(struct.pack("<II", *e) for e in entries)

    things = [(pi.RT_ICON, i + 1, data) for i, data in enumerate(icons)] + [(16, 1, other)]
    sub = 1 << 31
    names = {3: 32, 16: 32 + 16 + 8 * len(icons)}
    languages = names[16] + 24
    places = languages + 24 * len(things)
    data_at = places + 16 * len(things)
    tree = directory([(3, sub | names[3]), (16, sub | names[16])])
    tree += directory([(i + 1, sub | (languages + 24 * i)) for i in range(len(icons))])
    tree += directory([(1, sub | (languages + 24 * len(icons)))])
    tree += b"".join(directory([(1033, places + 16 * i)]) for i in range(len(things)))
    body = b""
    for _, _, data in things:
        tree += struct.pack("<IIII", ADDRESS + data_at + len(body), len(data), 0, 0)
        body += data
    section = tree + body
    head = bytearray(START)
    head[:2] = b"MZ"
    struct.pack_into("<I", head, 0x3C, 0x80)
    head[0x80:0x84] = b"PE\0\0"
    struct.pack_into("<HH", head, 0x84, 0x8664, 1)
    struct.pack_into("<8sIIII", head, 0x80 + 24, b".rsrc", len(section), ADDRESS, len(section), START)
    return bytes(head) + section


class PatchIconTests(unittest.TestCase):
    def test_our_icon_has_every_size_unity_makes(self):
        self.assertEqual(sorted(len(p) for p in pi.read_ico(ICO)), [len(picture(s)) for s in SIZES])

    def test_replaces_the_pictures_and_nothing_else(self):
        exe = build_exe([picture(s) for s in reversed(SIZES)])
        patched, count = pi.patch_bytes(exe, ICO)
        self.assertEqual(count, 9)
        ours = {len(p): p for p in pi.read_ico(ICO)}
        self.assertEqual(patched, build_exe([ours[len(picture(s))] for s in reversed(SIZES)]))
        self.assertNotEqual(patched, exe)

    def test_twice_is_fine(self):
        once, _ = pi.patch_bytes(build_exe([picture(16), picture(32)]), ICO)
        self.assertEqual(pi.patch_bytes(once, ICO)[0], once)

    def test_leaves_what_it_does_not_know(self):
        same_size = b"\x89PNG\r\n\x1a\n" + bytes(len(picture(16)) - 8)
        for exe in (b"", b"MZ" + bytes(200), build_exe([]), build_exe([picture(16), picture(20)]), build_exe([same_size])):
            with self.assertRaises(pi.PatchError):
                pi.patch_bytes(exe, ICO)


if __name__ == "__main__":
    unittest.main()
