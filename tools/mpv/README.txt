libmpv-2.dll is mpv, a free media player, as a library. DorkNet's PC mod uses
it to play Plex titles on Remote Video Players. The mod works without it:
delete this folder, or set "MpvPlayer": false in dorknet-clientmod.json.

mpv is copyright its developers and contributors, https://mpv.io. This build
also contains FFmpeg, libass and other libraries, each copyright its own
authors. As a whole it is under the GNU General Public License, version 3 or
later: see COPYING.GPLv3.txt. It comes without any warranty.

It is an unmodified build by the mpv-winbuild-cmake project,
mpv-dev-x86_64-20261108-git-55d3feb45c.7z, from
https://sourceforge.net/projects/mpv-player-windows/files/libmpv/

Source code:
  mpv at this version     https://github.com/mpv-player/mpv/tree/55d3feb45c
  the build scripts, which fetch the source of every library in it
                          https://github.com/shinchiro/mpv-winbuild-cmake

You may replace the DLL with another 64-bit libmpv-2.dll.
