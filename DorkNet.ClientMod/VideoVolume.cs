// How loud Remote Video Players are for this player alone: "Videos" among the
// volumes in the watch's audio settings, and "Your volume" on our own page.
//
// A gadget has a volume of its own, for the whole room (AudioPlayback). The
// game copies it to the gadget's AudioSource when it changes, and only then,
// so there we can lower it for ourselves (2023-03-21, ISIL
// RemoteVideoPlayer.txt). MpvScreens reads the AudioSource, so this covers
// both players, and any video, not just Plex titles.
using System;
using System.Reflection;

namespace DorkNet.ClientMod;

internal static class VideoVolume
{
    private const string Setting = "DorkNet.VideoVolume"; // with the game's own settings
    private const float Every = 0.2f, SaveAfter = 1f;

    /// <summary>0 to 1, of what the gadget itself is set to.</summary>
    public static float Own { get; private set; } = 1;

    private static bool _off, _read, _changed;
    private static float _next;
    private static float? _saveAt;

    public static void Set(Plex.Bindings b, float volume)
    {
        Own = Math.Clamp(volume, 0, 1);
        _changed = true;
        _next = 0;
        _saveAt = Plex.Now(b) + SaveAfter; // not for every step of the slider
    }

    public static void Tick()
    {
        if (_off || Plex.Ready() is not { } b) return;
        try
        {
            var now = Plex.Now(b);
            if (now < _next) return;
            _next = now + Every;
            if (!_read)
            {
                _read = true;
                if (!_changed) Own = Math.Clamp((float)b.ReadSetting.Invoke(null, new object[] { Setting, 1f })!, 0, 1);
                _changed |= Own < 1;
            }
            if (now >= _saveAt)
            {
                _saveAt = null;
                b.WriteSetting.Invoke(null, new object[] { Setting, Own });
                b.SaveSettings.Invoke(null, null);
            }
            if (!_changed) return; // the game's own doing is right
            foreach (var player in Plex.VideoPlayers(b))
                if (b.AudioSource.Invoke(player, null) is { } source && !b.IsNull(source) && b.AudioPlayback.Invoke(player, null) is { } sound)
                    b.SetSourceVolume.Invoke(source, new object[] { (float)b.GadgetVolume.Invoke(sound, null)! * Own });
        }
        catch (Exception ex)
        {
            _off = true;
            var cause = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
            Mod.Log.Warning($"[video] your own volume is off after an error: {cause.GetType().Name}: {cause.Message}");
        }
    }
}
