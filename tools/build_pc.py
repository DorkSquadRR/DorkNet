#!/usr/bin/env python3
"""Build the DorkNet PC client packages.

  patcher   dorknet-clientpatch-<VersionKey>.zip, what the DorkNet launcher
            installs: MelonLoader.zip (for 2023 with mpv and yt-dlp added,
            which play Plex titles and YouTube videos), DorkNet.ClientMod.dll (built from this repo), the
            config template, the Goldberg Steam stub and a manifest.json
            saying where each piece goes. No game files.

  client    a ready-to-run client: a stock Rec Room build with a patcher zip
            applied the way the launcher applies it, plus your config and
            DorkNet's icon on the exe (patch_icon.py). It contains the game's own files, so keep it private.

Runs on Windows, Linux and macOS. `patcher` needs the .NET SDK (the mod
builds against MelonLoader's own DLLs, so no Rec Room install is needed) and
something that opens .7z files: Windows and macOS come with it, elsewhere
install bsdtar (libarchive-tools) or 7-Zip.

    py -3 tools/build_pc.py patcher --version-key march_2023_03_21
    py -3 tools/build_pc.py client --base-client RecRoom-2023-03-21.zip \\
        --patcher-zip dist/dorknet-clientpatch-march_2023_03_21.zip \\
        --config dorknet-clientmod.json --metadata-config dorknet-client-metadata.json
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import urllib.request
import zipfile
from pathlib import Path
from typing import NoReturn

import patch_icon
import patch_metadata

REPO = Path(__file__).resolve().parent.parent
CLIENT_MOD = REPO / "DorkNet.ClientMod"

# Where each build expects the mod's config and the Steam DLL the game actually
# loads (see the per-branch build layout notes in the README):
#   2020.03  Recroom_Release.exe is the game; Steam DLL in its Data/Plugins.
#   2020.12  RecRoom.exe is the game (Recroom_Release.exe is the EAC wrapper);
#            MelonLoader keeps UserData under MelonLoader/.
#   2023.03  RecRoom.exe + RecRoom_Data; MelonLoader 0.6 keeps UserData at the
#            install root.
LAYOUTS = {
    "march_2020_03_10": ("MelonLoader/UserData/dorknet-clientmod.json", "Recroom_Release_Data/Plugins/steam_api64.dll"),
    "december_2020_12_18": ("MelonLoader/UserData/dorknet-clientmod.json", "RecRoom_Data/Plugins/x86_64/steam_api64.dll"),
    "march_2023_03_21": ("UserData/dorknet-clientmod.json", "RecRoom_Data/Plugins/x86_64/steam_api64.dll"),
}
# Builds whose hardcoded values tools/patch_metadata.py knows.
METADATA_PATCH_KEYS = ("march_2023_03_21",)

# libmpv, for the mod's MpvScreens. Pinned by hash. SourceForge keeps old
# builds; the same project's GitHub releases go after two months. With another
# one, also update tools/mpv/README.txt, which says where its source is.
MPV_KEYS = ("march_2023_03_21",)
MPV_URL = "https://downloads.sourceforge.net/project/mpv-player-windows/libmpv/mpv-dev-x86_64-20261108-git-55d3feb45c.7z"
MPV_SHA256 = "7c147cb7ceaba717414e782ef4398de728f679db6e86daaa8aeb175670cb7994"
MPV_DLL = "libmpv-2.dll"
MPV_DEST = "UserData/mpv"  # where the mod looks, from the install root

# yt-dlp and the JavaScript engine it needs, for the mod's YouTube. Pinned by
# hash. yt-dlp updates itself once installed, so an old pin still works. With
# another one, also update tools/yt-dlp/README.txt.
YTDLP_KEYS = ("march_2023_03_21",)
YTDLP_DEST = "UserData/yt-dlp"
YTDLP_FILES = {
    "yt-dlp.exe": ("https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/yt-dlp.exe",
                   "4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6"),
    "qjs.exe": ("https://github.com/quickjs-ng/quickjs/releases/download/v0.19.0/qjs-windows-x86_64.exe",
                "b1315b129faab4fd7fa466946289f33446917476e86cbb5ad523124318e6628c"),
}


def step(msg: str) -> None:
    print(f"==> {msg}", flush=True)


def fail(msg: str) -> NoReturn:
    raise SystemExit(f"error: {msg}")


def need(path: Path | str, what: str) -> Path:
    p = Path(path)
    if not p.exists():
        fail(f"{what} not found: {p}")
    return p


def zip_dir(src: Path, out: Path) -> None:
    """Zip the contents of src (not src itself) into out."""
    out.parent.mkdir(parents=True, exist_ok=True)
    out.unlink(missing_ok=True)
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, allowZip64=True) as z:
        for f in sorted(src.rglob("*")):
            if f.is_file():
                z.write(f, f.relative_to(src).as_posix())


def download(url: str, out: Path) -> None:
    step(f"downloading {url}")
    with urllib.request.urlopen(url, timeout=60) as r, open(out, "wb") as f:
        shutil.copyfileobj(r, f)


def download_pinned(url: str, sha256: str, out: Path) -> None:
    download(url, out)
    digest = hashlib.sha256()
    with open(out, "rb") as f:
        while chunk := f.read(1 << 20):
            digest.update(chunk)
    found = digest.hexdigest()
    if found != sha256:
        fail(f"{url} isn't the pinned build (sha256 {found})")


# ---- mpv and yt-dlp -------------------------------------------------------

def sevenzip_command(archive: Path, name: str, out: Path) -> list[str]:
    """The command that takes one file out of a .7z archive."""
    # Windows' own tar and macOS' are bsdtar; Git's and Linux' can't do it.
    system_tar = Path(os.environ.get("SystemRoot", r"C:\Windows")) / "System32" / "tar.exe"
    tar = (str(system_tar) if sys.platform == "win32" and system_tar.exists()
           else "/usr/bin/tar" if sys.platform == "darwin" else shutil.which("bsdtar"))
    if tar:
        return [tar, "-xf", str(archive), "-C", str(out), name]
    for tool in ("7zz", "7z", "7za"):
        if found := shutil.which(tool):
            return [found, "e", "-y", f"-o{out}", str(archive), name]
    fail("can't open .7z files: install bsdtar (libarchive-tools) or 7-Zip")


def add_mpv(loader_zip: Path, tmp: Path) -> None:
    """Adds mpv, with its licence, to an archive that is unpacked over the
    install root. The mod works without it, so no manifest entry: launchers
    that don't know about mpv install it all the same."""
    archive, out = tmp / "mpv.7z", tmp / "mpv"
    download_pinned(MPV_URL, MPV_SHA256, archive)
    out.mkdir()
    if subprocess.run(sevenzip_command(archive, MPV_DLL, out)).returncode or not (out / MPV_DLL).exists():
        fail(f"couldn't take {MPV_DLL} out of the mpv archive")
    texts = sorted(need(REPO / "tools" / "mpv", "mpv licence texts").glob("*.txt"))
    with zipfile.ZipFile(loader_zip, "a", zipfile.ZIP_DEFLATED) as z:
        for f in (out / MPV_DLL, *texts):
            z.write(f, f"{MPV_DEST}/{f.name}")


def add_ytdlp(loader_zip: Path, tmp: Path) -> None:
    """Adds yt-dlp and QuickJS, with their licences, the way add_mpv does."""
    out = tmp / "yt-dlp"
    out.mkdir()
    for name, (url, sha256) in YTDLP_FILES.items():
        download_pinned(url, sha256, out / name)
    texts = sorted(need(REPO / "tools" / "yt-dlp", "yt-dlp licence texts").glob("*.txt"))
    gpl = need(REPO / "tools" / "mpv" / "COPYING.GPLv3.txt", "GPL text")
    with zipfile.ZipFile(loader_zip, "a", zipfile.ZIP_DEFLATED) as z:
        for f in (*(out / name for name in YTDLP_FILES), *texts, gpl):
            z.write(f, f"{YTDLP_DEST}/{f.name}")


# ---- patcher --------------------------------------------------------------

def cmd_patcher(a: argparse.Namespace) -> None:
    if a.version_key not in LAYOUTS:
        fail(f"unknown version key '{a.version_key}'. Known: {', '.join(LAYOUTS)}")
    config_dest, steam_dest = LAYOUTS[a.version_key]
    out_dir = Path(a.output_dir) if a.output_dir else REPO / "dist"

    with tempfile.TemporaryDirectory(prefix=f"dorknet-patcher-{a.version_key}-") as tmp:
        stage = Path(tmp) / "stage"
        stage.mkdir()

        # 1. MelonLoader. Downloaded first so its DLLs can serve as the mod's
        #    compile-time references: no local Rec Room install needed.
        url = f"https://github.com/LavaGang/MelonLoader/releases/download/{a.melonloader_version}/MelonLoader.x64.zip"
        ml_zip = stage / "MelonLoader.zip"
        download(url, ml_zip)
        if ml_zip.stat().st_size < 1 << 20:
            fail("MelonLoader download failed or produced an unexpectedly small file")
        ml_extract = Path(tmp) / "melonloader"
        with zipfile.ZipFile(ml_zip) as z:
            z.extractall(ml_extract)
        # The 0.6.x release zip has a top-level MelonLoader/ folder holding
        # net6, net35, Dependencies, Documentation.
        ml_ref = ml_extract / "MelonLoader"
        if not (ml_ref / "net6" / "MelonLoader.dll").exists():
            fail("extracted MelonLoader is missing net6/MelonLoader.dll; the release layout may have changed")

        # 2. the mod
        step("dotnet build DorkNet.ClientMod (Release)")
        r = subprocess.run(["dotnet", "build", str(CLIENT_MOD / "DorkNet.ClientMod.csproj"),
                            "-c", "Release", "--nologo", f"-p:MelonLoaderDir={ml_ref}"])
        if r.returncode:
            fail("ClientMod build failed")
        dlls = sorted((CLIENT_MOD / "bin" / "Release").rglob("DorkNet.ClientMod.dll"),
                      key=lambda p: p.stat().st_mtime, reverse=True)
        if not dlls:
            fail("DorkNet.ClientMod.dll not found after the build")
        shutil.copy2(dlls[0], stage / "DorkNet.ClientMod.dll")
        print(f"    built {dlls[0]}")

        # 3. config template + 4. Goldberg Steam stub (App ID 471710, the same
        #    for every build). The stub replaces Valve's steam_api64.dll so the
        #    game runs without Steam.
        for src, what in ((CLIENT_MOD / "dorknet-clientmod.json.template", "config template"),
                          (CLIENT_MOD / "steam-stub" / "steam_api64.dll", "Steam stub DLL"),
                          (CLIENT_MOD / "steam-stub" / "steam_appid.txt", "Steam appid file")):
            shutil.copy2(need(src, what), stage / src.name)

        # 5. mpv and yt-dlp
        if a.version_key in MPV_KEYS:
            add_mpv(ml_zip, Path(tmp))
        if a.version_key in YTDLP_KEYS:
            add_ytdlp(ml_zip, Path(tmp))

        # 6. manifest.json, read by the launcher and by `client` below.
        manifest = {
            "$schema_version": 1,
            "loader_archive": "MelonLoader.zip",
            "plugin_dll": "DorkNet.ClientMod.dll",
            "plugin_dest": "Mods",
            "config_template": "dorknet-clientmod.json.template",
            "config_dest": config_dest,
            "old_plugin_paths": ["BepInEx/plugins/DorkNet.ClientPatch.dll"],
            "steam_stub": {
                # 2020.12+ is an EAC build: the real Unity binary is RecRoom.exe
                # (it loads RecRoom_Data/Plugins/x86_64/steam_api64.dll), NOT
                # Recroom_Release.exe (the EAC launcher wrapper, whose data dir
                # the real game never opens).
                "api_dll": "steam_api64.dll",
                "api_dest": steam_dest,
                "api_backup_suffix": ".steam-original",
                "appid_file": "steam_appid.txt",
                "appid_dest": "steam_appid.txt",
            },
        }
        (stage / "manifest.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")

        # 7. bundle
        out = out_dir / f"dorknet-clientpatch-{a.version_key}.zip"
        zip_dir(stage, out)
    print()
    print(f"Built {out} ({out.stat().st_size / 2**20:.1f} MB)")


# ---- client ---------------------------------------------------------------

def cmd_client(a: argparse.Namespace) -> None:
    base = need(a.base_client, "stock client")
    patcher_zip = need(a.patcher_zip, "patcher zip")
    config = need(a.config, "client config") if a.config else None
    metadata_values = None
    if a.metadata_config:
        key = patcher_zip.stem.removeprefix("dorknet-clientpatch-")
        if key not in METADATA_PATCH_KEYS:
            fail(f"--metadata-config only knows the {', '.join(METADATA_PATCH_KEYS)} client, not '{key}'")
        try:
            metadata_values = patch_metadata.load_config(need(a.metadata_config, "metadata config"))
        except patch_metadata.PatchError as ex:
            fail(str(ex))
        if not metadata_values:
            fail(f"{a.metadata_config} sets no values")

    with tempfile.TemporaryDirectory(prefix="dorknet-pc-client-") as tmp:
        tmp = Path(tmp)
        install, patcher = tmp / "install", tmp / "patcher"
        patcher.mkdir()

        # 1. stock client: a zip or a folder, the install at its root or
        #    inside one wrapping folder.
        step(f"unpacking stock client {base}")
        if base.is_dir():
            unpacked = base
        else:
            unpacked = tmp / "base"
            with zipfile.ZipFile(base) as z:
                z.extractall(unpacked)
        root = unpacked
        top = list(root.iterdir())
        if len(top) == 1 and top[0].is_dir():
            root = top[0]
        games = [p.name for p in root.glob("*.exe") if (root / f"{p.stem}_Data").is_dir()]
        if not games:
            fail(f"no game exe with a matching _Data folder at the root of {base}")
        print(f"    game: {', '.join(games)}")
        shutil.copytree(root, install, ignore=shutil.ignore_patterns(".DepotDownloader"))

        # 2. apply the patcher the way the launcher does, from its manifest.
        step(f"applying {patcher_zip}")
        with zipfile.ZipFile(patcher_zip) as z:
            z.extractall(patcher)
        m = json.loads(need(patcher / "manifest.json", "patcher manifest.json").read_text(encoding="utf-8"))

        with zipfile.ZipFile(need(patcher / m["loader_archive"], "MelonLoader archive")) as z:
            z.extractall(install)
        print("    MelonLoader -> install root")

        plugin_dir = install / m["plugin_dest"]
        plugin_dir.mkdir(parents=True, exist_ok=True)
        shutil.copy2(patcher / m["plugin_dll"], plugin_dir / m["plugin_dll"])
        print(f"    {m['plugin_dll']} -> {m['plugin_dest']}/")

        config_dest = install / m["config_dest"]
        config_dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(config or patcher / m["config_template"], config_dest)
        print(f"    config -> {m['config_dest']}{'' if config else ' (template, unedited)'}")

        stub = m.get("steam_stub")
        if stub:
            api_dest = install / stub["api_dest"]
            if api_dest.exists():
                backup = api_dest.with_name(api_dest.name + stub["api_backup_suffix"])
                if not backup.exists():
                    shutil.copy2(api_dest, backup)
            api_dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(patcher / stub["api_dll"], api_dest)
            shutil.copy2(patcher / stub["appid_file"], install / stub["appid_dest"])
            print(f"    Steam stub -> {stub['api_dest']}")

        for old in m.get("old_plugin_paths") or []:
            p = install / old
            if p.exists():
                p.unlink()
                print(f"    removed old {old}")

        # 3. point the client's hardcoded name server, auth host, Photon
        #    AppIds and image-signing key at this server (patch_metadata.py).
        #    ClientMod can't redirect the name server lookup, so a full client
        #    without this keeps asking ns.rec.net and never signs in.
        if metadata_values:
            step("patching global-metadata.dat")
            metadata = need(install / patch_metadata.METADATA_RELPATH, "global-metadata.dat")
            try:
                patched, report = patch_metadata.patch_bytes(metadata.read_bytes(), metadata_values)
            except patch_metadata.PatchError as ex:
                fail(f"metadata patch: {ex}")
            metadata.write_bytes(patched)
            for line in report:
                print(f"    {line}")

        # 4. DorkNet's icon on the game.
        for game in games:
            try:
                patched, _ = patch_icon.patch_bytes((install / game).read_bytes(), patch_icon.ICON.read_bytes())
            except patch_icon.PatchError as ex:
                print(f"    {game} keeps its icon: {ex}")
            else:
                (install / game).write_bytes(patched)
                print(f"    DorkNet's icon -> {game}")

        # 5. zip
        key = patcher_zip.stem.removeprefix("dorknet-clientpatch-")
        out = Path(a.output_zip) if a.output_zip else REPO / "dist" / f"dorknet-client-{key}.zip"
        step(f"zipping -> {out}")
        zip_dir(install, out)
    print()
    print(f"Built {out} ({out.stat().st_size / 2**20:.1f} MB). It contains game files: keep it private.")


# ---- cli ------------------------------------------------------------------

def main() -> None:
    p = argparse.ArgumentParser(description="Build the DorkNet PC client packages.")
    sub = p.add_subparsers(dest="cmd", required=True)

    pz = sub.add_parser("patcher", help="dorknet-clientpatch-<VersionKey>.zip (no game files)")
    pz.add_argument("--version-key", required=True, choices=sorted(LAYOUTS),
                    help="the build the zip is for; picks the install layout")
    pz.add_argument("--melonloader-version", default="v0.6.6",
                    help="MelonLoader release tag to bundle (default: v0.6.6, what the mod compiles against)")
    pz.add_argument("--output-dir", help="where the zip goes (default: <repo>/dist)")
    pz.set_defaults(func=cmd_patcher)

    c = sub.add_parser("client", help="stock build + patcher zip + config -> ready-to-run client zip")
    c.add_argument("--base-client", required=True, help="the stock client, as a .zip or a folder")
    c.add_argument("--patcher-zip", required=True, help="dorknet-clientpatch-<VersionKey>.zip from `patcher`")
    c.add_argument("--config", help="dorknet-clientmod.json to install (default: the unedited template)")
    c.add_argument("--metadata-config",
                   help="JSON of hardcoded client values to patch (see tools/patch_metadata.py); "
                        "without it the client still asks ns.rec.net and can't sign in")
    c.add_argument("--output-zip", help="default: <repo>/dist/dorknet-client-<VersionKey>.zip")
    c.set_defaults(func=cmd_client)

    a = p.parse_args()
    a.func(a)


if __name__ == "__main__":
    main()
