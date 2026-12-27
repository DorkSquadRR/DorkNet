// What people watching a Plex title together share beyond the game's own
// synchronization of the video player (link, play state, position).
//
// Every few seconds each viewer's mod tells the server how its video players
// are doing, and hears which subtitles and sound the room's owner picked (see
// POST api/plex/v1/room/report). VideoWatchPage shows the owner the result.
// Only the server's own links are reported.
//
// A title starts for everyone at once: whoever picks it holds it at the first
// picture until every viewer has loaded the beginning (POST room/ready), then
// lets it play. The game's own player only begins to load when told to play,
// but goes on loading when paused after that (2023-03-21, ISIL
// RemoteVideoPlayer.IGMOICPPPFG and PFGECCOMNCL.MoveNext). So the room plays
// for a moment first, and the hold works for players without the mod too.
//
// The drift is measured here, against the position the room synchronizes:
// comparing clocks between players would only measure their connections.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Il2CppInterop.Runtime.InteropTypes;

namespace DorkNet.ClientMod;

internal static class VideoRoom
{
    private const float ReportSeconds = 3, RetrySeconds = 60, ScanSeconds = 1.5f;
    private const float BeginSeconds = 1.5f; // for "play" to reach everyone before the hold
    private const float TellSeconds = 5;     // by then every viewer's news is of this hold
    private const float SilentSeconds = 10;  // for players whose game doesn't say
    private const float LongestSeconds = 30; // then the others don't wait any more
    private const int MaxReported = 4;

    /// <summary>A track in the file by its place there, else a file of its own.</summary>
    public readonly record struct Track(long Id, int? Index);
    public readonly record struct Tracks(Track? Subtitles, Track? Sound);

    private sealed class Watched
    {
        public Watched(object gadget, string url) => (Gadget, Url) = (gadget, url);
        public readonly object Gadget;
        public readonly string Url;
        public int? Frame; // the synced position when we last looked
        public double Drift;
    }

    /// <summary>A video kept still until everyone has loaded it.</summary>
    private sealed class Hold
    {
        public Hold(object gadget, string url, float now) => (Gadget, Url, Since, Changed) = (gadget, url, now, now);
        public readonly object Gadget;
        public readonly string Url;
        public readonly float Since;
        public int Frame;              // where to begin
        public float Changed, NextAsk; // when we last set the play state
        public bool Still, Asking, NoAnswer;
        public (int Players, int Watching, int Ready)? Room;
    }

    private static bool _off, _asking;
    private static float _nextScan, _nextReport, _nextLook;
    private static string _told = "";
    private static Hold? _hold;
    private static readonly List<Watched> Playing = new();
    private static readonly Dictionary<string, Tracks> Picked = new(); // by Video Url

    /// <summary>What the room picked for a video, as last heard.</summary>
    public static Tracks PickedFor(string url) => Picked.GetValueOrDefault(url);

    /// <summary>Asks again right away, after a pick of our own.</summary>
    public static void AskSoon() => _nextReport = 0;

    /// <summary>Right after a new video was set to play for the room.</summary>
    public static void StartTogether(PlexPanel.Bindings b, object gadget, string url, int frame)
    {
        _hold = _off ? null : new Hold(gadget, url, PlexPanel.Now(b)) { Frame = frame };
        AskSoon();
    }

    /// <summary>Holds what's playing until everyone has jumped to the same
    /// picture and loaded it, then plays on.</summary>
    public static void SyncAll(PlexPanel.Bindings b, object gadget)
    {
        if (_off || _hold is not null || PlexPanel.Playback(b, gadget) != 2) return;
        _hold = new Hold(gadget, PlexPanel.VideoUrl(b, gadget), PlexPanel.Now(b)) { Still = true };
        PlexPanel.SetPlayback(b, gadget, 1);
    }

    /// <summary>Whether we hold this video for the others.</summary>
    public static bool Waiting(object gadget) => _hold is { } h && Pointer(h.Gadget) == Pointer(gadget);

    /// <summary>How many of the players who say are ready, once known.</summary>
    public static (int Ready, int Of)? WaitingFor(object gadget) =>
        Waiting(gadget) && _hold!.Room is var (_, watching, ready) ? (ready, watching) : null;

    /// <summary>Plays on now, whoever isn't ready.</summary>
    public static void StopWaiting(PlexPanel.Bindings b)
    {
        if (_hold is not { } h) return;
        _hold = null;
        if (!b.IsNull(h.Gadget)) PlexPanel.SetPlayback(b, h.Gadget, 2);
    }

    private static void Wait(PlexPanel.Bindings b, Hold h, float now)
    {
        const float settled = 1; // before then the game may still show the old state
        if (b.IsNull(h.Gadget) || now - h.Changed > settled
            && (PlexPanel.VideoUrl(b, h.Gadget) != h.Url || PlexPanel.Playback(b, h.Gadget) != (h.Still ? 1 : 2)))
        {
            _hold = null; // someone stopped it, played on or picked something else
            return;
        }
        if (!h.Still)
        {
            if (now - h.Since < BeginSeconds) return;
            (h.Still, h.Changed) = (true, now);
            PlexPanel.SetPlayback(b, h.Gadget, 1);
            // Back to the first picture, for anyone who was quick to start.
            if (b.Controls.Invoke(h.Gadget, null) is { } controls) b.SetFrame.Invoke(controls, new object[] { h.Frame });
            AskSoon();
        }
        if (now >= h.NextAsk && !h.Asking)
        {
            (h.Asking, h.NextAsk) = (true, now + 1);
            PlexPanel.Run(b, "room/ready", JsonSerializer.Serialize(new { VideoUrl = h.Url }), answer =>
            {
                h.Asking = false;
                h.NoAnswer = answer is null;
                if (answer is { } json)
                    h.Room = (json.GetProperty("Players").GetInt32(), json.GetProperty("Watching").GetInt32(), json.GetProperty("Ready").GetInt32());
            });
        }
        var here = StateOf(b, h.Gadget) is "playing" or "paused";
        if (Enough(now - h.Since, here, h.NoAnswer ? null : h.Room, h.NoAnswer)) StopWaiting(b);
    }

    /// <summary>Whether a held video may go on.</summary>
    internal static bool Enough(float waited, bool here, (int Players, int Watching, int Ready)? room, bool noAnswer) =>
        waited >= LongestSeconds
        || here && (room is var (players, watching, ready)
            ? players <= 1 || ready >= watching && waited >= (watching >= players ? TellSeconds : SilentSeconds)
            : noAnswer && waited >= SilentSeconds);

    private static string StateOf(PlexPanel.Bindings b, object gadget) =>
        MpvScreens.StateOf(gadget) is ("loading" or "buffering") and var busy ? busy
            : PlexPanel.Progress(b, gadget) is null ? "loading"
            : PlexPanel.Playback(b, gadget) == 2 ? "playing" : "paused";

    public static void Tick()
    {
        if (_off || PlexPanel.Ready() is not { } b) return;
        try
        {
            var now = PlexPanel.Now(b);
            if (_hold is { } hold) Wait(b, hold, now);
            if (now >= _nextScan)
            {
                _nextScan = now + ScanSeconds;
                Scan(b);
            }
            foreach (var w in Playing) Measure(b, w);
            if (now >= _nextLook)
            {
                _nextLook = now + 0.5f;
                if (States(b) != _told) AskSoon(); // others may be waiting for it
            }
            if (Playing.Count > 0 && now >= _nextReport && !_asking && b.SessionToken() is not null) Report(b, now);
        }
        catch (Exception ex)
        {
            _off = true;
            var cause = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
            Mod.Log.Warning($"[video] sync state and shared subtitles are off after an error: {cause.GetType().Name}: {cause.Message}");
        }
    }

    private static void Scan(PlexPanel.Bindings b)
    {
        var found = b.FindObjects.Invoke(null, new[] { b.PlayerIl2CppType });
        var now = new List<Watched>();
        for (var i = 0; i < PlexPanel.Bindings.Count(found) && now.Count < MaxReported; i++)
        {
            if (PlexPanel.Bindings.Item(found, i) is not { } o) continue;
            var gadget = PlexPanel.Bindings.As(o, b.PlayerType);
            var url = PlexPanel.VideoUrl(b, gadget);
            if (!url.StartsWith("plex/", StringComparison.Ordinal) || PlexPanel.Playback(b, gadget) == 0) continue;
            var known = Playing.FirstOrDefault(w => Pointer(w.Gadget) == Pointer(gadget) && w.Url == url);
            if (known is null) AskSoon(); // its tracks, before the first picture if possible
            now.Add(known ?? new Watched(gadget, url));
        }
        Playing.Clear();
        Playing.AddRange(now);
        foreach (var old in Picked.Keys.Where(url => Playing.All(w => w.Url != url)).ToList()) Picked.Remove(old);
    }

    private static void Measure(PlexPanel.Bindings b, Watched w)
    {
        if (b.IsNull(w.Gadget) || b.Controls.Invoke(w.Gadget, null) is not { } controls) return;
        var frame = (int)b.GetFrame.Invoke(controls, null)!;
        // Between updates the room's position says nothing, except on a still picture.
        if (frame == w.Frame && PlexPanel.Playback(b, w.Gadget) == 2) return;
        w.Frame = frame;
        if (b.PhotonView.Invoke(w.Gadget, null) is { } view && !b.IsNull(view) && b.IsMine.Invoke(view, null) is true) w.Drift = 0;
        else if (PlexPanel.Progress(b, w.Gadget) is var (at, _, rate)) w.Drift = at - frame / rate;
    }

    private static string States(PlexPanel.Bindings b) =>
        string.Join(' ', Playing.Where(w => !b.IsNull(w.Gadget)).Select(w => w.Url + StateOf(b, w.Gadget)));

    private static void Report(PlexPanel.Bindings b, float now)
    {
        _asking = true;
        _told = States(b);
        _nextReport = now + ReportSeconds;
        var screens = Playing.Where(w => !b.IsNull(w.Gadget)).Select(w =>
        {
            return new
            {
                VideoUrl = w.Url,
                State = StateOf(b, w.Gadget),
                Position = PlexPanel.Progress(b, w.Gadget)?.Position ?? 0,
                w.Drift,
                AnyFormat = MpvScreens.StateOf(w.Gadget) is not null,
            };
        }).ToList();
        PlexPanel.Run(b, "room/report", JsonSerializer.Serialize(new { Screens = screens }), answer =>
        {
            _asking = false;
            if (answer is not { } json)
            {
                // Down, or a server that doesn't have this.
                _nextReport = Math.Max(_nextReport, now + RetrySeconds);
                return;
            }
            foreach (var s in json.GetProperty("Screens").EnumerateArray())
                Picked[s.GetProperty("VideoUrl").GetString() ?? ""] = new(Read(s.GetProperty("Subtitles")), Read(s.GetProperty("Sound")));
        });
    }

    private static Track? Read(JsonElement track) => track.ValueKind != JsonValueKind.Object ? null
        : new(track.GetProperty("Id").GetInt64(), track.GetProperty("Index") is { ValueKind: JsonValueKind.Number } i ? i.GetInt32() : null);

    private static IntPtr Pointer(object o) => ((Il2CppObjectBase)o).Pointer;
}
