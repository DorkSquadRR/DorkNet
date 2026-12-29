using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DorkNet.ClientMod;

/// <summary>What mpv needs to know about a headset. The library and its parts
/// are in the APK (scripts/build.py).</summary>
internal static partial class MpvSetup
{
    public static void Prepare()
    {
        var folder = Path.Combine("/data/data", PackageName(), "cache", "mpv");
        Directory.CreateDirectory(folder);

        // mpv looks for Android's fonts by itself. This has it remember what
        // it found, and use the one Android does when nothing else is asked for.
        var fonts = Path.Combine(folder, "fonts.conf");
        File.WriteAllText(fonts, $"""
            <?xml version="1.0"?>
            <!DOCTYPE fontconfig SYSTEM "fonts.dtd">
            <fontconfig>
              <dir>{Game.FontFolder}</dir>
              <cachedir>{folder}/fonts</cachedir>
              <alias><family>sans-serif</family><prefer><family>Roboto</family></prefer></alias>
            </fontconfig>
            """);
        setenv("FONTCONFIG_FILE", fonts, 1);

        // It can't read Android's list of certificate authorities, so it has
        // Mozilla's, which its own Android app also comes with.
        var authorities = Path.Combine(folder, "cacert.pem");
        using (var list = typeof(MpvSetup).Assembly.GetManifestResourceStream("cacert.pem"))
        using (var file = File.Create(authorities))
            (list ?? throw new FileNotFoundException("built without cacert.pem")).CopyTo(file);

        MpvPlayer.Options = new[]
        {
            ("ao", "aaudio,opensles"), ("tls-ca-file", authorities),
            // The video chip isn't worth the risk: on the Steam Frame it takes a
            // video and never returns a picture. The processor needs a third of
            // one core for 1080p HEVC there, half of one for 4K.
            ("hwdec", "no"),
            ("osd-font", "Roboto"), ("sub-font", "Roboto"),
            // Less than on PC, as memory and the processor are the game's too.
            ("demuxer-max-bytes", "64MiB"), ("demuxer-max-back-bytes", "16MiB"),
        };
        MpvPlayer.Tallest = 720;
        MpvPlayer.StopsWithGame = true;
        VideoLight.Simple = true;
        MpvPlayer.Use = Il2Cpp.Use;
        MpvScreens.MaxPlaying = 1;
        MpvScreens.Prepare("libmpv.so");
    }

    // Android names a process after its package.
    private static string PackageName() => Encoding.UTF8.GetString(File.ReadAllBytes("/proc/self/cmdline")).Split('\0', ':')[0];

    // .NET keeps its own copy of the environment, which native code doesn't see.
    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)] private static partial int setenv(string name, string value, int overwrite);
}
