// What people watching a Plex title together share beyond the game's own
// synchronization of the video player (link, play state, position).
//
// Every few seconds each viewer's mod tells the server how its video players
// are doing, and hears which subtitles and sound the room's owner picked (see
// POST api/plex/v1/room/report). VideoWatchPage shows the owner the result.
// Only the server's own links are reported, and YouTube videos only by those
// whose mod can play them.
//
// A title starts for everyone at once: whoever picks it holds it at the first
// picture until every viewer has loaded the beginning (POST room/ready), then
// lets it play. The game's own player only begins to load when told to play,
// but goes on loading when paused after that (2023-03-21, ISIL
// RemoteVideoPlayer.IGMOICPPPFG and PFGECCOMNCL.MoveNext). So the room plays
// for a moment first, and the hold works for players without the mod too.
//
// Near the end of a title the server says what follows it: the room's queue,
// or the next episode. Every viewer's mod asks for it at the end (POST
// room/next), and the server hands it to one of the room's owners.
//
// The drift is measured here, against the position the room synchronizes:
// comparing clocks between players would only measure their connections.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DorkNet.ClientMod;

internal static class VideoRoom
{
    private const float ReportSeconds = 3, RetrySeconds = 60, ScanSeconds = 1.5f;
    private const float BeginSeconds = 1.5f; // for "play" to reach everyone before the hold
    private const float TellSeconds = 5;     // by then every viewer's news is of this hold
    private const float SilentSeconds = 10;  // for players whose game doesn't say
    private const float LongestSeconds = 30; // then the others don't wait any more
    private const float OpenSeconds = 60;    // to load a video that doesn't begin at the start
    private const float NearSeconds = 3;     // close enough to the place asked for
    private const float NextSeconds = 15;    // how long before the end we say what follows
    private const float EndSeconds = 1.5f;   // before the end, as the game may start over there
    private const float NextRetrySeconds = 5;
    // The server gives what one of us never started to the next who asks
    // after 15 seconds, so some tries have to come later than that.
    private const int MaxReported = 4, MaxNextTries = 5;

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

        // What follows, as the server told; null: nothing, or not near the end.
        public string? Next;
        public double Left = double.MaxValue; // seconds of this one, while it plays
        public int NextTries;
        public float NextTry;
    }

    /// <summary>A video kept still until everyone has loaded it.</summary>
    private sealed class Hold
    {
        public Hold(object gadget, string url, float now) => (Gadget, Url, Since, Changed) = (gadget, url, now, now);
        public readonly object Gadget;
        public readonly string Url;
        public float Since;            // when everyone could begin to load it
        public int Frame;              // where to begin
        public double From;            // the same in seconds, to go to once loaded; 0: Frame will do
        public float GiveUp, NextMove; // about getting there
        public float Changed, NextAsk; // when we last set the play state
        public bool Still, Asking, NoAnswer;
        public bool Paused;            // stays so once everyone has it
        public (int Players, int Watching, int Ready)? Room;
    }

    private static bool _off, _asking;
    private static float _nextScan, _nextReport, _nextLook;
    private static string _told = "";
    private static readonly List<Hold> Holds = new(); // one for each video player at most
    private static readonly List<Watched> Playing = new();
    private static readonly Dictionary<string, Tracks> Picked = new(); // by Video Url

    /// <summary>What the room picked for a video, as last heard.</summary>
    public static Tracks PickedFor(string url) => Picked.GetValueOrDefault(url);

    /// <summary>Asks again right away, after a pick of our own.</summary>
    public static void AskSoon() => _nextReport = 0;

    /// <summary>Right after a new video was set to play for the room.</summary>
    /// <param name="paused">Leave it paused once everyone has loaded it.</param>
    public static void StartTogether(Plex.Bindings b, object gadget, string url, int frame, double from, bool paused = false)
    {
        var now = Plex.Now(b);
        if (HoldOf(gadget) is { } old) Holds.Remove(old);
        if (!_off) Holds.Add(new Hold(gadget, url, now) { Frame = frame, From = from, GiveUp = now + OpenSeconds, Paused = paused });
        AskSoon();
    }

    private static Hold? HoldOf(object gadget) => Holds.FirstOrDefault(h => Game.Pointer(h.Gadget) == Game.Pointer(gadget));

    /// <summary>Whether someone paused this video, rather than we for the
    /// others.</summary>
    public static bool PausedByHand(Plex.Bindings b, object gadget) =>
        HoldOf(gadget) is { } h ? h.Paused : Plex.Playback(b, gadget) == 1;

    /// <summary>Holds what's playing until everyone has jumped to the same
    /// picture and loaded it, then plays on.</summary>
    public static void SyncAll(Plex.Bindings b, object gadget)
    {
        Plex.Take(b, gadget, () =>
        {
            if (_off || Waiting(gadget) || Plex.Playback(b, gadget) != 2) return;
            Holds.Add(new Hold(gadget, Plex.VideoUrl(b, gadget), Plex.Now(b)) { Still = true });
            Plex.PutPlayback(b, gadget, 1);
        });
    }

    /// <summary>Whether we hold this video for the others.</summary>
    public static bool Waiting(object gadget) => HoldOf(gadget) is not null;

    /// <summary>How many of the players who say are ready, once known.</summary>
    public static (int Ready, int Of)? WaitingFor(object gadget) =>
        HoldOf(gadget)?.Room is var (_, watching, ready) ? (ready, watching) : null;

    /// <summary>Plays on now, whoever isn't ready.</summary>
    public static void StopWaiting(Plex.Bindings b, object gadget)
    {
        if (HoldOf(gadget) is not { } h) return;
        Holds.Remove(h);
        h.Paused = false; // nor by a pause that is still on its way
        if (!b.IsNull(h.Gadget)) Plex.SetPlayback(b, h.Gadget, 2);
    }

    /// <summary>What follows a video and in how many seconds, shortly before
    /// it does.</summary>
    public static (string Title, int Seconds)? NextUp(object gadget) =>
        Playing.FirstOrDefault(w => Game.Pointer(w.Gadget) == Game.Pointer(gadget)) is { Next: { } title } next && next.Left <= NextSeconds
            ? (title, Math.Max(0, (int)Math.Ceiling(next.Left - EndSeconds))) : null;

    private static void Wait(Plex.Bindings b, Hold h, float now)
    {
        const float settled = 1; // before then the game may still show the old state
        if (b.IsNull(h.Gadget) || now - h.Changed > settled
            && (Plex.VideoUrl(b, h.Gadget) != h.Url || Plex.Playback(b, h.Gadget) != (h.Still ? 1 : 2)))
        {
            Holds.Remove(h); // someone stopped it, played on or picked something else
            return;
        }
        if (!h.Still)
        {
            if (h.From > 0)
            {
                if (!Arrived(b, h, now)) return;
                (h.From, h.Since) = (0, now); // the others hear of the place now
            }
            if (now - h.Since < BeginSeconds) return;
            (h.Still, h.Changed) = (true, now);
            Plex.Take(b, h.Gadget, () =>
            {
                // Taking it can last: by now someone may have picked another
                // video, or everyone is ready. One to leave paused still has to be.
                if (Plex.VideoUrl(b, h.Gadget) != h.Url || !Holds.Contains(h) && (!h.Paused || Waiting(h.Gadget))) return;
                Plex.PutPlayback(b, h.Gadget, 1);
                // Back to the first picture, for anyone who was quick to start.
                if (b.Controls.Invoke(h.Gadget, null) is { } controls) b.SetFrame.Invoke(controls, new object[] { h.Frame });
            });
            AskSoon();
        }
        if (now >= h.NextAsk && !h.Asking)
        {
            (h.Asking, h.NextAsk) = (true, now + 1);
            Plex.Run(b, "room/ready", new JsonObject { ["VideoUrl"] = h.Url }.ToJsonString(), answer =>
            {
                h.Asking = false;
                h.NoAnswer = answer is null;
                if (answer is { } json)
                    h.Room = (json.GetProperty("Players").GetInt32(), json.GetProperty("Watching").GetInt32(), json.GetProperty("Ready").GetInt32());
            });
        }
        var here = StateOf(b, h.Gadget) is "playing" or "paused" or "failed"; // the others can go on
        if (!Enough(now - h.Since, here, h.NoAnswer ? null : h.Room, h.NoAnswer)) return;
        if (h.Paused) Holds.Remove(h);
        else StopWaiting(b, h.Gadget);
    }

    /// <summary>Moves a video to the place it should begin at. The room
    /// counts in pictures, so we need to have opened it to know which one;
    /// and the game's own player only jumps while it plays.</summary>
    private static bool Arrived(Plex.Bindings b, Hold h, float now)
    {
        if (now >= h.GiveUp) return true;
        if (Plex.Progress(b, h.Gadget) is not var (at, length, rate)) return false;
        var target = Math.Clamp(h.From, 0, Math.Max(0, length - 2));
        h.Frame = (int)(target * rate);
        if (Math.Abs(at - target) <= NearSeconds) return true;
        if (now < h.NextMove) return false;
        h.NextMove = now + 1;
        Plex.SeekTo(b, h.Gadget, target);
        return false;
    }

    /// <summary>Whether a held video may go on.</summary>
    internal static bool Enough(float waited, bool here, (int Players, int Watching, int Ready)? room, bool noAnswer) =>
        waited >= LongestSeconds
        || here && (room is var (players, watching, ready)
            ? players <= 1 || ready >= watching && waited >= (watching >= players ? TellSeconds : SilentSeconds)
            : noAnswer && waited >= SilentSeconds);

    private static string StateOf(Plex.Bindings b, object gadget) =>
        MpvScreens.StateOf(gadget) is ("loading" or "buffering" or "failed") and var busy ? busy
            : Plex.Progress(b, gadget) is null ? "loading"
            : Plex.Playback(b, gadget) == 2 ? "playing" : "paused";

    public static void Tick()
    {
        if (_off || Plex.Ready() is not { } b) return;
        try
        {
            var now = Plex.Now(b);
            foreach (var hold in Holds.ToArray()) Wait(b, hold, now);
            if (now >= _nextScan)
            {
                _nextScan = now + ScanSeconds;
                Scan(b);
            }
            foreach (var w in Playing)
            {
                Measure(b, w);
                Follow(b, w, now);
            }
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
            Holds.Clear(); // or they'd stay still
            var cause = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
            Mod.Log.Warning($"[video] sync state and shared subtitles are off after an error: {cause.GetType().Name}: {cause.Message}");
        }
    }

    private static void Scan(Plex.Bindings b)
    {
        var now = new List<Watched>();
        foreach (var gadget in Plex.VideoPlayers(b))
        {
            if (now.Count == MaxReported) break;
            var url = Plex.VideoUrl(b, gadget);
            if (!(YouTube.IdOf(url) is null ? url.StartsWith("plex/", StringComparison.Ordinal) : YouTube.Here) || Plex.Playback(b, gadget) == 0) continue;
            var known = Playing.FirstOrDefault(w => Game.Pointer(w.Gadget) == Game.Pointer(gadget) && w.Url == url);
            if (known is null) AskSoon(); // its tracks, before the first picture if possible
            now.Add(known ?? new Watched(gadget, url));
        }
        Playing.Clear();
        Playing.AddRange(now);
        foreach (var old in Picked.Keys.Where(url => Playing.All(w => w.Url != url)).ToList()) Picked.Remove(old);
    }

    private static void Measure(Plex.Bindings b, Watched w)
    {
        if (b.IsNull(w.Gadget) || b.Controls.Invoke(w.Gadget, null) is not { } controls) return;
        var frame = (int)b.GetFrame.Invoke(controls, null)!;
        // Between updates the room's position says nothing, except on a still picture.
        if (frame == w.Frame && Plex.Playback(b, w.Gadget) == 2) return;
        w.Frame = frame;
        if (b.PhotonView.Invoke(w.Gadget, null) is { } view && !b.IsNull(view) && b.IsMine.Invoke(view, null) is true) w.Drift = 0;
        else if (Plex.Progress(b, w.Gadget) is var (at, _, rate)) w.Drift = at - frame / rate;
    }

    /// <summary>Counts down to what comes next, and asks for it at the end.</summary>
    private static void Follow(Plex.Bindings b, Watched w, float now)
    {
        if (w.Next is null && w.NextTries == 0 || b.IsNull(w.Gadget)) return;
        if (Waiting(w.Gadget) || Plex.VideoUrl(b, w.Gadget) != w.Url || Plex.Playback(b, w.Gadget) == 0)
        {
            (w.Next, w.Left, w.NextTries) = (null, double.MaxValue, 0);
            return;
        }
        var place = Plex.Progress(b, w.Gadget);
        w.Left = place is var (at, length, _) ? length - at : double.MaxValue;
        if (w.NextTries == 0 && (w.Left > EndSeconds || Plex.Playback(b, w.Gadget) != 2)) return;
        if (w.NextTries > 0 && WentBack(place))
        {
            w.NextTries = 0;
            return;
        }
        // Again when nothing came of it: whoever got it may have left. Not
        // while it's paused: the game never does that by itself at the end.
        if (now < w.NextTry || Plex.Playback(b, w.Gadget) != 2) return;
        if (w.NextTries == MaxNextTries)
        {
            w.Next = null;
            return;
        }
        w.NextTries++;
        w.NextTry = now + NextRetrySeconds;
        Plex.Run(b, "room/next", new JsonObject { ["VideoUrl"] = w.Url, ["Now"] = false }.ToJsonString(), answer =>
        {
            if (answer?.GetProperty("Url").GetString() is not { Length: > 0 } url || _off || b.IsNull(w.Gadget)
                || Plex.VideoUrl(b, w.Gadget) != w.Url || WentBack(Plex.Progress(b, w.Gadget))) return;
            if (Plex.Playback(b, w.Gadget) is var state and not 2)
            {
                // Paused meanwhile: once it plays on, ask as often as before.
                if (state == 1 && w.NextTries > 0) w.NextTries = 1;
                return;
            }
            Mod.Log.Msg("[video] on to the next one");
            Plex.Play(b, w.Gadget, url);
        });
    }

    /// <summary>Whether someone left the end for an earlier place. Not at the
    /// very start: there the game's own player may have started over by itself.</summary>
    internal static bool WentBack((double Position, double Duration, double FrameRate)? place) =>
        place is var (at, length, _) && at > NextSeconds && length - at > NextSeconds;

    private static string States(Plex.Bindings b) =>
        string.Join(' ', Playing.Where(w => !b.IsNull(w.Gadget)).Select(w => w.Url + StateOf(b, w.Gadget)));

    private static void Report(Plex.Bindings b, float now)
    {
        _asking = true;
        _told = States(b);
        _nextReport = now + ReportSeconds;
        var screens = new JsonArray();
        foreach (var w in Playing.Where(w => !b.IsNull(w.Gadget)))
            screens.Add((JsonNode)new JsonObject
            {
                ["VideoUrl"] = w.Url,
                ["State"] = StateOf(b, w.Gadget),
                ["Position"] = Plex.Progress(b, w.Gadget)?.Position ?? 0,
                ["Length"] = Plex.Progress(b, w.Gadget)?.Duration ?? 0,
                ["Drift"] = w.Drift,
                ["AnyFormat"] = MpvScreens.StateOf(w.Gadget) is not null,
            });
        Plex.Run(b, "room/report", new JsonObject { ["Screens"] = screens }.ToJsonString(), answer =>
        {
            _asking = false;
            if (answer is not { } json)
            {
                // Down, or a server that doesn't have this.
                _nextReport = Math.Max(_nextReport, now + RetrySeconds);
                return;
            }
            foreach (var s in json.GetProperty("Screens").EnumerateArray())
            {
                var url = s.GetProperty("VideoUrl").GetString() ?? "";
                Picked[url] = new(Read(s.GetProperty("Subtitles")), Read(s.GetProperty("Sound")));
                var next = s.TryGetProperty("Next", out var title) ? title.GetString() : null;
                foreach (var w in Playing.Where(w => w.Url == url && w.NextTries == 0)) w.Next = next;
                // Finding its address takes a while, so begin now.
                if (YouTube.Here && s.TryGetProperty("NextVideo", out var video) && video.GetString() is { Length: > 0 } id) YouTube.Look(id);
            }
        });
    }

    private static Track? Read(JsonElement track) => track.ValueKind != JsonValueKind.Object ? null
        : new(track.GetProperty("Id").GetInt64(), track.GetProperty("Index") is { ValueKind: JsonValueKind.Number } i ? i.GetInt32() : null);
}
