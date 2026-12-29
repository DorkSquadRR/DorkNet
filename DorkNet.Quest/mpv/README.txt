libmpv.so is mpv, a free media player, as a library, and libav*.so, libsw*.so
and libc++_mpvlib.so are parts of it. DorkNet's Quest build uses them to play
Plex titles on Remote Video Players. The build works without them: set
"MpvPlayer = false" in dorknet-quest.cfg and build it again.

mpv is copyright its developers and contributors, https://mpv.io. This build
also contains FFmpeg, libass and other libraries, each copyright its own
authors. As a whole it is under the GNU General Public License, version 3 or
later: see COPYING.GPLv3.txt. It comes without any warranty.

It is the build in mpv's own Android app, release 2026-09-17,
app-default-arm64-v8a-release.apk, from
https://github.com/mpv-android/mpv-android/releases/tag/2026-09-17
with one change: the C++ library it comes with, libc++_shared.so, goes by the
name libc++_mpvlib.so, because the game has another one of that name. The list
of certificate authorities, cacert.pem, is from there too; it is Mozilla's,
under the Mozilla Public License 2.0.

Source code:
  mpv        https://github.com/mpv-player/mpv/tree/0b7ed670f7c353dd3dd4f8ae0fc788a181a15aa6
  FFmpeg     https://github.com/FFmpeg/FFmpeg/tree/094a2f8a2a5e7fa64736e067de224ce28fdf5979
  libass     https://github.com/libass/libass/tree/b2fe9d8770678a7b5271387d38c20657ebf3429a
  libplacebo https://github.com/haasn/libplacebo/tree/3330a515d62139259c26239014f286e233bd3a5c
  dav1d      https://github.com/videolan/dav1d/tree/362bc1138228390a0a521ecf3af18b23c6afeb9e
  the app and its build scripts, which fetch the source of every library in it
             https://github.com/mpv-android/mpv-android/tree/2026-09-17

You may replace the libraries with other arm64 builds of the same names.
