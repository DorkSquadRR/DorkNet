DorkNet's PC mod uses the two programs in this folder to find YouTube videos
for Remote Video Players. The mod works without them: delete this folder, or
set "YouTube": false in dorknet-clientmod.json.

yt-dlp.exe is yt-dlp, https://github.com/yt-dlp/yt-dlp, copyright its
contributors. This is the project's own Windows build of version 2026.12.12,
unmodified. yt-dlp itself is in the public domain (the Unlicense); the build
also contains Python and other libraries, and as a whole it is under the GNU
General Public License, version 3 or later: see COPYING.GPLv3.txt. It comes
without any warranty. The mod lets it update itself from the project's
releases, so yours may be a later version.

qjs.exe is QuickJS-ng 0.19.0, https://github.com/quickjs-ng/quickjs, which
yt-dlp runs some of YouTube's own code with. It is the project's own build
(qjs-windows-x86_64.exe), unmodified, under the MIT License: see
LICENSE.QuickJS.txt.

Source code:
  yt-dlp at this version  https://github.com/yt-dlp/yt-dlp/tree/2026.12.12
  the licences of everything in its build, and where each comes from
                          https://github.com/yt-dlp/yt-dlp/blob/2026.12.12/THIRD_PARTY_LICENSES.txt
  QuickJS-ng              https://github.com/quickjs-ng/quickjs/tree/v0.19.0
