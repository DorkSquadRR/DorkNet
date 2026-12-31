#!/usr/bin/env python3
"""Convert a DorkNet Quest build for the Steam Frame.

The Frame runs Android apps, but not Meta's VR libraries. FramePort
(https://github.com/spoopyghosty0/frameport) replaces those with OpenXR and
works around what else differs. This runs it on the APK `build.py build`
made, with the patches Rec Room needs, signs the result and packs it with the
OBB into an .xapk. Players install that with FramePort too.

    python3 build_frame.py --apk dorknet-recroom-2128210.apk \\
        --obb main.2128210....obb --keystore dorknet.keystore

FramePort and what it uses are downloaded once, into --tools-dir, each pinned
by hash. The conversion itself then runs without a network connection, so the
same APK always gets the same patches.

Needs Python 3.11+ with venv, Java 21+ and Android build-tools 35+, on Windows
or Linux (x64).
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import sys
import tempfile
import urllib.request
import zipfile
from pathlib import Path

import build
from build import ON_WINDOWS, REPO, exe, fail, need, run, step

REQUIREMENTS = REPO / "frame" / "requirements.txt"
FROM_SOURCE = REPO / "frame" / "requirements-source.txt"
METHODS = REPO / "frame" / "il2cpp"
OVRPORT = ("OVRPort.jar",
           "https://github.com/Android-XR-Bridge/OVRPort/releases/download/v1.2.5/OVRPort-1.2.5-stable-cli.jar",
           "d6a83bb11aea8568c3867c299dbf53568e75acb8519270755521d7d08fad2e81")
_CPP2IL = "https://github.com/SamboyCoding/Cpp2IL/releases/download/2022.1.0-pre-release.21/Cpp2IL-2022.1.0-pre-release.21-"
CPP2IL = (("Cpp2IL.exe", _CPP2IL + "Windows.exe",
           "663fb432433b4371fd1ee0ebc321a8fff2a9aac5ac4230c843f9e03ddee4e04c") if ON_WINDOWS else
          ("Cpp2IL", _CPP2IL + "Linux",
           "526998e593c52c029c5a6215c5c6c9f9d963706bfc409fc9ff80a95c4c500349"))

# On top of what FramePort suggests for this game:
# each eye drawn separately, since the picture is wrong with both at once;
ENABLE = ("frame.unity_multipass",)
# and its own name and icon left alone.
DISABLE = ("patch_replace_icon_label",)
# What the build can't do without. FramePort leaves a patch out when it doesn't
# recognise the game any more, which should stop the build here, not show up as
# a broken game on somebody's headset.
REQUIRED = {"frame.adapter", "frame.unity_multipass", "frame.unity_no_msaa", "frame.unity_runtime_msaa_off",
            "frame.unity_gl_shim", "frame.swapchain_limit", "frame.unity_text_input", "frame.unity_mic_ring"}


def fetch(tool: tuple[str, str, str], folder: Path) -> Path:
    """A pinned download, kept in `folder`."""
    name, url, sha = tool
    path = folder / sha[:12] / name
    if not (path.exists() and hashlib.sha256(path.read_bytes()).hexdigest() == sha):
        step(f"downloading {url.rsplit('/', 1)[1]}")
        with urllib.request.urlopen(url, timeout=120) as r:
            data = r.read()
        if hashlib.sha256(data).hexdigest() != sha:
            fail(f"{url} isn't the expected file")
        path.parent.mkdir(parents=True, exist_ok=True)
        part = path.with_name(path.name + ".part")
        part.write_bytes(data)
        part.chmod(0o755)
        part.replace(path)
    return path


def install_frameport(folder: Path) -> Path:
    """FramePort's command, in a virtual environment of its own."""
    if sys.version_info < (3, 11):
        fail("FramePort needs Python 3.11 or newer")
    pinned = (REQUIREMENTS.read_bytes() + FROM_SOURCE.read_bytes()).replace(b"\r\n", b"\n")
    key = hashlib.sha256(pinned).hexdigest()[:12]
    venv = folder / f"frameport-{key}-py{sys.version_info.major}{sys.version_info.minor}"
    command = venv / ("Scripts" if ON_WINDOWS else "bin") / exe("frameport")
    done = venv / "installed"
    if not (done.exists() and command.exists()):
        step("installing FramePort")
        shutil.rmtree(venv, ignore_errors=True)
        run(sys.executable, "-m", "venv", venv)
        pip = (venv / ("Scripts" if ON_WINDOWS else "bin") / exe("python"), "-m", "pip", "install", "--quiet",
               "--disable-pip-version-check", "--no-deps", "--require-hashes")
        run(*pip, "--only-binary=:all:", "-r", REQUIREMENTS)
        run(*pip, "--no-build-isolation", "-r", FROM_SOURCE)
        done.touch()
    return command


def seed_methods(apk: Path, home: Path, tools: Path) -> dict[str, str]:
    """Give FramePort the addresses in the game's code it would look up with
    Cpp2IL, which takes 3.5 GB of memory for this game. They are the same for
    every build of one game version. For another version Cpp2IL does run."""
    with zipfile.ZipFile(apk) as z:
        metadata = z.read("assets/bin/Data/Managed/Metadata/global-metadata.dat")
        size = z.getinfo("lib/arm64-v8a/libil2cpp.so").file_size
    # The name FramePort files them under (analysis/il2cpp.py, _cache_file).
    name = hashlib.sha256(metadata + size.to_bytes(8, "little")).hexdigest()[:32] + ".json"
    known, cached = METHODS / name, home / "cache" / "il2cpp" / name
    if known.exists():
        cached.parent.mkdir(parents=True)
        shutil.copy2(known, cached)
        return {}
    step("no known addresses for this game version, so Cpp2IL looks them up")
    print(f"  to save it the work next time, copy {cached} to {METHODS}")
    return {"FRAMEPORT_CPP2IL": str(fetch(CPP2IL, tools))}


def link_or_copy(src: Path, dst: Path) -> None:
    dst.parent.mkdir(parents=True, exist_ok=True)
    try:
        os.link(src, dst)
    except OSError:
        shutil.copy2(src, dst)


def check_apksigner(build_tools: Path) -> None:
    """FramePort signs with an option that came with build-tools 35. Without
    it, the conversion fails at its last step."""
    jar = need(build_tools / "lib" / "apksigner.jar", "apksigner.jar")
    if "--alignment-preserved" not in build.capture("java", "-jar", jar, "sign", "--help"):
        fail(f"these Android build-tools are too old: {build_tools}. The Steam Frame build needs version 35 or newer.")


def convert(frameport: Path, tools: Path, build_tools: Path, apk: Path, obb: Path, work: Path) -> Path:
    java = shutil.which("java")
    if not java:
        fail("java isn't on PATH")
    check_apksigner(build_tools)
    # A home of its own, new every time: FramePort remembers the games it has
    # seen, and what was chosen for them.
    home, source, out = work / "home", work / "in", work / "out"
    for d in (home, source, out):
        shutil.rmtree(d, ignore_errors=True)
        d.mkdir(parents=True)
    env = dict(os.environ, FRAMEPORT_HOME=str(home), FRAMEPORT_JAVA=java,
               FRAMEPORT_OVERPORT_JAR=str(fetch(OVRPORT, tools)),
               FRAMEPORT_APKSIGNER_JAR=str(need(build_tools / "lib" / "apksigner.jar", "apksigner.jar")),
               FRAMEPORT_NO_UPDATE_CHECK="1", FRAMEPORT_NO_ANNOUNCEMENTS="1", FRAMEPORT_NO_CATALOG_UPDATE="1",
               PYTHONUTF8="1",
               # It would look the game up in stores, for its cover and name.
               HTTP_PROXY="http://127.0.0.1:9", HTTPS_PROXY="http://127.0.0.1:9", NO_PROXY="")
    for name in ("http_proxy", "https_proxy", "no_proxy", "ALL_PROXY", "all_proxy"):
        if not ON_WINDOWS or name.upper() == "ALL_PROXY":
            env.pop(name, None)

    env.update(seed_methods(apk, home, tools))

    link_or_copy(apk, source / apk.name)
    pkg = build.capture(build_tools / exe("aapt2"), "dump", "packagename", apk).strip()
    code = re.search(r"versionCode='([0-9]+)'", build.capture(build_tools / exe("aapt2"), "dump", "badging", apk))
    if not code:
        fail("could not read versionCode from the APK")
    link_or_copy(obb, source / pkg / f"main.{code[1]}.{pkg}.obb")
    step("reading the game")
    run(frameport, "scan", source, env=env)
    step("choosing patches")
    run(frameport, "recipe", pkg, *(a for p in ENABLE for a in ("--enable", p)),
        *(a for p in DISABLE for a in ("--disable", p)), env=env)
    step("converting")
    run(frameport, "build", pkg, "--outdir", out, env=env)

    info = json.loads((home / "library.json").read_text(encoding="utf-8"))["games"][pkg]["build"]
    missing = REQUIRED - set(info["applied"])
    if missing:
        fail(f"FramePort left out {', '.join(sorted(missing))}")
    print(f"  applied: {', '.join(info['applied'])}")
    return need(info["apk"], "the converted APK")


def main() -> None:
    p = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    p.add_argument("--apk", required=True, help="the patched APK `build.py build` wrote")
    p.add_argument("--obb", required=True, help="the store OBB it goes with")
    p.add_argument("--keystore", required=True, help="signing keystore (the Quest build's)")
    p.add_argument("--keystore-pass", default="dorknet", help="store and key password (default: dorknet)")
    p.add_argument("--key-alias", default="dorknet", help="key alias (default: dorknet)")
    p.add_argument("--work-dir", default=str(Path(tempfile.gettempdir()) / "dorknet-frame-build"))
    p.add_argument("--tools-dir", help="where to keep FramePort and its tools (default: <work-dir>/tools)")
    p.add_argument("--out-dir", help="where to write the APK, and the .xapk's folder DorkNet-Frame-<ver> (default: "
                                     "the APK's folder)")
    p.add_argument("--build-tools-dir", help="Android build-tools dir (default: newest under ANDROID_SDK_ROOT/build-tools)")
    a = p.parse_args()

    build_tools = build.resolve_build_tools(a.build_tools_dir).resolve()
    apk, obb = need(a.apk, "patched APK").resolve(), need(a.obb, "OBB").resolve()
    keystore = need(a.keystore, "keystore")
    work = Path(a.work_dir).resolve()
    tools = Path(a.tools_dir).resolve() if a.tools_dir else work / "tools"
    work.mkdir(parents=True, exist_ok=True)

    out = Path(a.out_dir).resolve() if a.out_dir else apk.parent
    out.mkdir(parents=True, exist_ok=True)

    frameport = install_frameport(tools)
    version = re.search(r"frameport-([\d.]+)-py3", REQUIREMENTS.read_text(encoding="utf-8")).group(1)
    converted = convert(frameport, tools, build_tools, apk, obb, work)
    signed = out / f"{apk.stem}-frame.apk"
    step(f"apksigner -> {signed}")
    build.sign(build_tools, keystore, a.keystore_pass, a.key_alias, converted, signed)
    build.package(signed, obb, None, build_tools, frameport=version)


if __name__ == "__main__":
    main()
