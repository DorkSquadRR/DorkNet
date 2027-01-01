// Plays Plex titles on Remote Video Players with mpv instead of the game's
// own video player, which only opens what Windows can decode, and on some
// headsets nothing at all. Also YouTube videos, on PC.
//
// The room notices nothing: link, play state and position stay in the
// player's synchronized values, so people without mpv (no library
// installed) watch the same thing at the same place through the game's own
// player. What the game does there, and what we do instead (2023-03-21, ISIL
// RemoteVideoPlayer.txt):
//   • OnVideoUrlChanged resolves "plex/<...>.mp4" to <CDN host>/video/<value>
//     and hands that to <OnVideoUrlChanged>b__0(resolvedUrl). We note it.
//   • A coroutine (PFGECCOMNCL.MoveNext) prepares and starts Unity's
//     VideoPlayer. We end it before it does, for our links only. It is kept in
//     GOLLCHBGHKD while it runs and no second one starts until that is empty,
//     so we empty it.
//   • Update: whoever owns the gadget writes the frame it is at to the synced
//     position. EGMIFIJHFKB: everyone else jumps there when too far off, and
//     the owner when someone else set it. Both do nothing while Unity's player
//     isn't playing, so with mpv they are ours (Sync).
//   • Stopping hides the "screen" object, and the coroutine shows it again;
//     we show it from our first picture on, the loading animation. Starting
//     the same video over stops and plays it at once (Plex.Begin), so a
//     hidden screen can be the only thing to tell.
//   • The picture goes to _BaseMap of the screen's renderer.
//
// mpv is only ever given an address the game itself resolved from a link of
// our server's form. The value is synchronized, so anyone who may edit the
// gadget can set it: anything else is left to the game. A YouTube video's
// link has only an id for us; the address comes from yt-dlp (YouTube.Look).
// Viewers can get different versions of one, so the room counts its position
// in sixtieths of a second there, not in the file's own pictures.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace DorkNet.ClientMod;

internal static class MpvScreens
{
    private const string PictureSlot = "_BaseMap";
    private const float ScanSeconds = 1f;
    private const double MaxDrift = 3;         // seconds from the room before jumping
    private const double MaxPausedDrift = 0.25; // on a still picture everyone can match it
    private const double JoinTolerance = 1.5;
    private const float SeekPause = 5f;
    private const float OpenSeconds = 60f;     // then the game's own player gets a try
    private const double YouTubeRate = 60;
    private const int YouTubePart = 10 << 20;  // bytes; as yt-dlp asks for them
    private const int MaxTries = 3;            // to play a YouTube video, before giving up
    private const float SpinnerDelay = 0.3f, SpinnerFade = 0.25f, SpinnerStep = 0.04f;

    private static readonly Regex Link = new(@"^plex/[0-9]{1,18}(-[0-9]{1,6})?-[0-9]{1,18}-[0-9a-f]{8,64}\.mp4\z", RegexOptions.CultureInvariant);

    /// <summary>Shows how the video plays, on the screen. Only for us.</summary>
    public static bool ShowStats;
    /// <summary>At once; each one streams and decodes the whole file.</summary>
    public static int MaxPlaying = 2;

    private static Bindings? _b;
    private static string? _library;
    private static bool _ready;
    private static float _nextScan;
    private static readonly Dictionary<IntPtr, string> Addresses = new(); // by gadget, as the game resolved them
    private static readonly Dictionary<IntPtr, Screen> Screens = new();
    private static readonly HashSet<(IntPtr, string)> GivenUp = new();
    private static readonly Dictionary<(IntPtr, string), int> Tries = new(); // of YouTube videos
    private static readonly List<object> Loaders = new(); // gadgets whose ended coroutine is still noted
    private static readonly Dictionary<IntPtr, object> Ended = new(); // gadgets whose coroutine we ended, until the game's runs again

    /// <summary>False leaves the game as it is.</summary>
    /// <param name="libraryPath">Or just a name, for the system to look up.</param>
    public static bool Prepare(string libraryPath)
    {
        if (Path.IsPathRooted(libraryPath) && !File.Exists(libraryPath))
        {
            Mod.Log.Msg("[mpv] not installed; Remote Video Players use the game's own player");
            return false;
        }
        _library = libraryPath;
        return true;
    }

    // Loading takes a moment and the game's types aren't complete before its
    // first scene, so both wait until the first link shows up.
    private static bool Ready()
    {
        if (_ready) return true;
        if (_library is null) return false;
        try
        {
            var b = new Bindings(Mod.ResolveType);
            if (b.Missing.Count > 0) throw new MissingMemberException("this game version lacks " + string.Join(", ", b.Missing));
            var watch = Stopwatch.StartNew();
            MpvPlayer.LoadLibrary(_library);
            Mod.Log.Msg($"[mpv] library loaded in {watch.ElapsedMilliseconds} ms");
            _b = b;
            return _ready = true;
        }
        catch (Exception ex)
        {
            TurnOff("starting", ex);
            return false;
        }
    }

    // ── What the game would have done ─────────────────────────────────────

    /// <summary>Harmony prefix on &lt;OnVideoUrlChanged&gt;b__0(resolvedUrl).</summary>
    public static void Resolved_Prefix(object __instance, string __0)
    {
        if (_library is null) return;
        try
        {
            if (Game.Outer(__instance) is { } gadget) Addresses[Game.Pointer(gadget)] = __0;
        }
        catch (Exception ex) { TurnOff("reading a video's address", ex); }
    }

    /// <summary>Harmony prefix on PFGECCOMNCL.MoveNext, which loads and starts
    /// the game's own player.</summary>
    public static bool Load_Prefix(object __instance, ref bool __result)
    {
        if (_library is null) return true;
        try
        {
            var gadget = Game.Outer(__instance);
            if (gadget is null) return true;
            if (!Wants(gadget))
            {
                Ended.Remove(Game.Pointer(gadget)); // the game's player loads this one itself
                return true;
            }
            if (Full(gadget))
            {
                // Better the game's own picture than none. For this video it
                // stays with that, or both would play.
                GivenUp.Add((Game.Pointer(gadget), LinkOf(gadget)!));
                Ended.Remove(Game.Pointer(gadget));
                Mod.Log.Msg($"[mpv] already playing {MaxPlaying} videos; the game's own player takes this one");
                return true;
            }
            Loaders.Add(gadget);
            Ended[Game.Pointer(gadget)] = gadget;
            _nextScan = 0; // take it up now
            __result = false; // finished
            return false;
        }
        catch (Exception ex)
        {
            TurnOff("taking over a video player", ex);
            return true;
        }
    }

    private static bool Wants(object gadget) =>
        LinkOf(gadget) is { } link && (YouTube.Here || YouTube.IdOf(link) is null) && Ready() && !GivenUp.Contains((Game.Pointer(gadget), link));

    /// <summary>Whether others play already, or are about to, in all the
    /// places there are. Never for a YouTube video: that waits for a place, as
    /// the game can't play it.</summary>
    private static bool Full(object gadget)
    {
        if (_b is not { } b || YouTube.IdOf(LinkOf(gadget) ?? "") is not null) return false;
        var own = Game.Pointer(gadget);
        return Screens.Keys.Concat(Ended.Where(e => !b.IsNull(e.Value) && Playback(b, e.Value) != 0 && Wants(e.Value)).Select(e => e.Key))
            .Where(key => key != own).Distinct().Count() >= MaxPlaying;
    }

    private static string? LinkOf(object gadget)
    {
        // Also asked before Ready, so without the bindings.
        var link = Game.Method(gadget, "get_VideoUrl")?.Invoke(gadget, null) as string;
        return link is not null && (Link.IsMatch(link) || YouTube.IdOf(link) is not null) ? link : null;
    }

    /// <summary>The https address for a link, or null while the game hasn't
    /// resolved it yet.</summary>
    internal static string? Address(string link, string? resolved) =>
        resolved is not null
        && Uri.TryCreate(resolved, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
        && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
        && uri.AbsolutePath == "/video/" + link
            // The file as it is on the Plex server; one that doesn't know the
            // word sends the converted MP4, which plays as well.
            ? uri.AbsoluteUri + "?original=1"
            : null;

    /// <summary>Where a gadget's mpv is, for the page's controls; null
    /// when the game's own player is in charge.</summary>
    public static (double Position, double Duration, double FrameRate)? Playing(object gadget) =>
        Screens.TryGetValue(Game.Pointer(gadget), out var s) && s.Player.Loaded
            ? (s.Player.Position, s.Player.Duration, s.PicturesPerSecond)
            : null;

    /// <summary>What a gadget's mpv is doing, or null without one.</summary>
    public static string? StateOf(object gadget) =>
        !Screens.TryGetValue(Game.Pointer(gadget), out var s) ? null
            : s.Problem is not null ? "failed"
            : !s.Player.Loaded ? "loading"
            : s.Player.Buffering || s.Player.Seeking || s.Player.Paused && !s.Player.Ready ? "buffering" : "playing";

    // ── Frame ─────────────────────────────────────────────────────────────

    public static void Tick()
    {
        if (!_ready || _b is not { } b) return;
        try
        {
            foreach (var gadget in Loaders)
                if (!b.IsNull(gadget)) b.SetLoader.Invoke(gadget, new object?[] { null });
            Loaders.Clear();

            var now = (float)b.Time.Invoke(null, null)!;
            if (now >= _nextScan)
            {
                _nextScan = now + ScanSeconds;
                foreach (var (key, gadget) in Ended.ToArray())
                    if (b.IsNull(gadget)) Ended.Remove(key);
                Scan(b);
            }
            foreach (var (key, screen) in Screens.ToArray())
                if (!Update(b, screen, now))
                {
                    screen.Close(b);
                    Screens.Remove(key);
                }
        }
        catch (Exception ex) { TurnOff("playing", ex); }
    }

    /// <summary>Starts what should be playing nearby.</summary>
    private static void Scan(Bindings b)
    {
        var ear = Ear(b);
        foreach (var gadget in Plex.VideoPlayers(b).OrderBy(g => Vector3.Distance(ear, b.Position(b.ComponentTransform.Invoke(g, null)!))))
        {
            if (Screens.Count >= MaxPlaying) return;
            var key = Game.Pointer(gadget);
            if (Screens.ContainsKey(key) || !Wants(gadget) || Playback(b, gadget) == 0) continue;
            var link = LinkOf(gadget)!;
            static void Log(string s) => Mod.Log.Msg("[mpv] " + s);
            if (YouTube.IdOf(link) is { } video)
            {
                // Its address comes later; the loading animation shows already.
                Screens[key] = new Screen(gadget, link, "", new MpvPlayer(verifyTls: true, Log)) { Video = video };
                continue;
            }
            if (Address(link, Addresses.GetValueOrDefault(key)) is not { } address) continue;
            Mod.Log.Msg("[mpv] opening a video");
            var player = new MpvPlayer(!Mod.Cfg.EnableTlsTrustBypass, Log);
            player.Open(address);
            Screens[key] = new Screen(gadget, link, address, player);
        }
    }

    private static int Playback(Bindings b, object gadget) =>
        b.Controls.Invoke(gadget, null) is { } controls ? Convert.ToInt32(b.GetPlayback.Invoke(controls, null)) : 0;

    /// <summary>False when this screen is done.</summary>
    private static bool Update(Bindings b, Screen s, float now)
    {
        if (b.IsNull(s.Gadget) || b.GetVideoUrl.Invoke(s.Gadget, null) as string != s.Link || b.Controls.Invoke(s.Gadget, null) is not { } controls) return false;
        var playback = Convert.ToInt32(b.GetPlayback.Invoke(controls, null));
        if (playback == 0) return false; // the game has hidden the screen

        var player = s.Player;
        player.StillHere();
        if (s.Problem is not null) // the room goes on without us
        {
            player.Volume = 0;
            player.Drawing(Spinner.Say(s.Problem), Spinner.Width, Spinner.Height);
            s.Draw(b, now);
            return true;
        }
        if (s.Opened == 0) s.Opened = now;
        if (s.Video is { } video && !s.Asked)
        {
            var found = YouTube.Look(video);
            s.Problem = found.Problem;
            if (found.Stream is { } stream)
            {
                Mod.Log.Msg("[mpv] opening a YouTube video");
                player.Open(stream.Address, stream.Sound, stream.Agent, YouTubePart);
                s.Asked = true;
            }
            s.Opened = s.Asked ? now : s.Opened;
            Spin(s, now);
            s.Draw(b, now);
            return true;
        }
        var error = player.Error ?? (!player.Loaded && now - s.Opened > OpenSeconds ? $"not open after {OpenSeconds:0} s"
            : s.Video is not null && player.CutShort ? "it stopped half-way" : null);
        if (error is not null && s.Video is { } broken)
        {
            // An address can stop working half-way, when it's hours old.
            var key = (Game.Pointer(s.Gadget), s.Link);
            var tries = Tries[key] = (now - s.Opened > OpenSeconds * 2 ? 0 : Tries.GetValueOrDefault(key)) + 1;
            Mod.Log.Warning($"[mpv] couldn't play a YouTube video ({error}), try {tries} of {MaxTries}");
            YouTube.Forget(broken);
            if (tries < MaxTries) return false; // Scan starts over, at the room's place
            Tries.Remove(key);
            s.Problem = "YouTube stopped sending this video.";
            return true;
        }
        if (error is not null)
        {
            Mod.Log.Warning($"[mpv] couldn't play it ({error}); leaving it to the game's own player");
            GivenUp.Add((Game.Pointer(s.Gadget), s.Link));
            s.GameTakesOver = true;
            return false;
        }

        player.Volume = Loudness(b, s.Gadget);
        if (player.Loaded)
        {
            if (s.Rate == 0)
            {
                // Fixed from here on: frame numbers mean nothing if it moves.
                s.Rate = s.PicturesPerSecond;
                Mod.Log.Msg($"[mpv] playing: {TimeSpan.FromSeconds(player.Duration):h\\:mm\\:ss} at {player.FrameRate:0.###} pictures per second");
            }
            player.Looping = b.GetLooping.Invoke(controls, null) is true;
            Sync(b, s, controls, now);
            s.Switch(VideoRoom.PickedFor(s.Link));
            player.Paused = playback != 2 || VideoRoom.Waiting(s.Gadget);
            if (now >= s.NextText)
            {
                s.NextText = now + 0.25f;
                var next = VideoRoom.NextUp(s.Gadget) is var (title, seconds) ? MpvPlayer.Plain($"Next in {seconds}: {title}") : null;
                if (!ShowStats) player.Overlay(next, low: true);
                else player.Overlay(Stats(s, (int)b.GetFrame.Invoke(controls, null)!) + (next is null ? "" : "\n" + next));
            }
        }
        Spin(s, now);
        s.Draw(b, now);
        return true;
    }

    /// <summary>The loading animation: while a video opens, jumps, has
    /// nothing left to play or waits for the others.</summary>
    private static void Spin(Screen s, float now)
    {
        var player = s.Player;
        // Paused at the start is loading too, for everyone the room waits for.
        s.Began |= player.Loaded && (!player.Paused || player.Ready);
        var held = VideoRoom.Waiting(s.Gadget);
        if (s.Began && !held && !player.Buffering && !player.Seeking)
        {
            s.Busy = null;
            player.Drawing(null);
            return;
        }
        s.Busy ??= now;
        if (now < s.NextSpin) return;
        s.NextSpin = now + SpinnerStep;
        // Over a picture not at once, as most jumps are over before that.
        var shown = (now - s.Busy.Value - (player.Loaded ? SpinnerDelay : 0)) / SpinnerFade;
        if (shown <= 0) return;
        var caption = held && VideoRoom.WaitingFor(s.Gadget) is var (ready, of) && of > 1 ? $"{ready} of {of} ready" : null;
        player.Drawing(Spinner.Draw(now - s.Opened, shown, caption), Spinner.Width, Spinner.Height);
    }

    private static string Stats(Screen s, int frame)
    {
        var (player, room) = (s.Player, frame / s.Rate);
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $$$"""
            Picture: ${video-format}, ${video-params/w}x${video-params/h}, {{{player.FrameRate:0.###}}} fps${?video-bitrate:, ${video-bitrate}}
            Decoder: ${?hwdec-current==no:software}${!hwdec-current==no:${hwdec-current}}, drawn at ${osd-width}x${osd-height}
            Sound: ${audio-codec-name}, ${audio-params/hr-channels}, ${audio-params/samplerate} Hz${?audio-bitrate:, ${audio-bitrate}}, volume {{{player.Volume * 100:0}}}%
            Source: {{{(s.Video is not null ? "YouTube" : s.Link.Count(c => c == '-') == 3 ? "converted by Plex" : "original")}}}, ${?file-format==mov,mp4,m4a,3gp,3g2,mj2:mp4}${!file-format==mov,mp4,m4a,3gp,3g2,mj2:${file-format}}
            Loaded ahead: {{{player.Ahead:0}}} s, ${cache-speed}{{{(player.Ready ? "" : ", not enough yet")}}}
            Dropped: ${decoder-frame-drop-count} decoding, ${frame-drop-count} drawing
            Sound to picture: ${avsync} s
            Room: picture {{{frame}}}, {{{(s.Mine ? "we keep the time" : "we follow")}}}, {{{player.Position - room:+0.00;-0.00;0.00}}} s
            """).Replace("\r", "");
    }

    /// <summary>The synced position is a frame number. The gadget's owner
    /// keeps it up to date; everyone else follows it.</summary>
    private static void Sync(Bindings b, Screen s, object controls, float now)
    {
        var (player, frame) = (s.Player, (int)b.GetFrame.Invoke(controls, null)!);
        var mine = b.PhotonView.Invoke(s.Gadget, null) is { } view && !b.IsNull(view) && b.IsMine.Invoke(view, null) is true;
        var changed = frame != s.Frame;
        if (s.Frame is null)
        {
            // Just opened, maybe half-way through the film.
            if (frame / s.Rate > JoinTolerance) player.Seek(frame / s.Rate);
            Mod.Log.Msg($"[mpv] starting at {TimeSpan.FromSeconds(frame / s.Rate):h\\:mm\\:ss}, {(mine ? "keeping the room's time" : "following the room")}");
        }
        else if (mine == s.Mine)
        {
            var target = frame / s.Rate;
            var drift = Math.Abs(player.Position - target);
            // For the owner, a value it didn't write is someone's jump.
            if (mine)
            {
                if (changed) player.Seek(target);
            }
            else if (player.Paused)
            {
                // Once for each picture held on, after the last jump has landed.
                if (frame != s.Held && !player.Seeking)
                {
                    if (drift > MaxPausedDrift) player.Seek(target);
                    s.Held = frame;
                }
            }
            else if (changed && now >= s.NextSeek && drift > MaxDrift)
            {
                s.NextSeek = now + SeekPause;
                player.Seek(target);
            }
            if (!player.Paused) s.Held = null;
        }
        (s.Frame, s.Mine) = (frame, mine);

        if (!mine || player.Paused || player.Seeking) return;
        var at = (int)(player.Position * s.Rate);
        if (at == frame) return;
        b.SetFrame.Invoke(controls, new object[] { at });
        s.Frame = (int)b.GetFrame.Invoke(controls, null)!; // what it became, should the game refuse
    }

    /// <summary>As loud as the game would play it from here. mpv has its own
    /// sound output, so there's distance but no direction.</summary>
    private static float Loudness(Bindings b, object gadget)
    {
        if (b.AudioSource.Invoke(gadget, null) is not { } source || b.IsNull(source)) return 0;
        if (b.SourceMute.Invoke(source, null) is true || b.ListenerPause.Invoke(null, null) is true) return 0;
        var volume = (float)b.SourceVolume.Invoke(source, null)! * (float)b.ListenerVolume.Invoke(null, null)!;
        var distance = Vector3.Distance(Ear(b), b.Position(b.ComponentTransform.Invoke(gadget, null)!));
        return volume * Fade(distance, (float)b.SourceNear.Invoke(source, null)!, (float)b.SourceFar.Invoke(source, null)!,
            (float)b.SourceBlend.Invoke(source, null)!);
    }

    /// <summary>The gadget's straight-line fade: full up to
    /// <paramref name="near"/>, silent from <paramref name="far"/>. With no
    /// spatial blend it is equally loud everywhere.</summary>
    internal static float Fade(float distance, float near, float far, float blend)
    {
        var faded = far <= near ? 1 : Math.Clamp(1 - (distance - near) / (far - near), 0, 1);
        return 1 + (faded - 1) * Math.Clamp(blend, 0, 1);
    }

    private static Vector3 Ear(Bindings b) =>
        b.LocalPlayer.Invoke(null, null) is { } me && !b.IsNull(me) ? b.Read(b.HeadPosition.Invoke(me, null)!) : default;

    public static void Quit()
    {
        foreach (var s in Screens.Values) s.Player.Dispose();
        Screens.Clear();
    }

    private static void TurnOff(string doing, Exception ex)
    {
        (_library, _ready) = (null, false);
        var cause = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
        Mod.Log.Warning($"[mpv] off after an error {doing}: {cause.GetType().Name}: {cause.Message}");
        GiveBack();
    }

    /// <summary>Hands every video to the game's own player again, also one we
    /// kept it from but never opened ourselves.</summary>
    private static void GiveBack()
    {
        if (_b is { } b)
        {
            foreach (var s in Screens.Values)
                Try(() => s.Close(b)); // the picture; its loading is restarted below
            foreach (var gadget in Ended.Values)
                Try(() =>
                {
                    if (b.IsNull(gadget)) return;
                    b.SetLoader.Invoke(gadget, new object?[] { null }); // or the game starts no other
                    if (Playback(b, gadget) == 0) return;
                    b.SetActive.Invoke(b.ScreenObject.Invoke(gadget, null), new object[] { false });
                    b.StartLoading.Invoke(gadget, null);
                });
        }
        Screens.Clear();
        Loaders.Clear();
        Ended.Clear();

        static void Try(Action step)
        {
            try { step(); }
            catch (Exception ex) { Mod.Log.Warning($"[mpv] couldn't hand a video back: {(ex.InnerException ?? ex).Message}"); }
        }
    }

    /// <summary>One gadget being played by mpv.</summary>
    private sealed class Screen
    {
        public readonly object Gadget;
        public readonly string Link;
        private readonly string _address;
        public readonly MpvPlayer Player;
        public string? Video;     // a YouTube video's id
        public bool Asked;        // whether it has the address of that
        public string? Problem;   // why that doesn't play, to show instead
        public double Rate;       // of the synced position, once the video is open
        public int? Frame;        // the synced position as we last saw or left it
        public bool Mine;
        public int? Held;         // the picture we stopped at with the room
        public float NextSeek, NextText, NextSpin;
        public bool Began;        // it had enough to play, once
        public float? Busy;       // since when it hasn't
        public float Opened;      // when we started waiting for it
        public bool GameTakesOver;

        private object? _texture, _renderer, _before;
        private int _width, _height;

        private VideoRoom.Tracks _tracks; // off and the usual, as mpv starts
        private readonly VideoLight _light = new();
        private readonly VideoMirror? _mirror = VideoLight.Simple ? null : new();

        public Screen(object gadget, string link, string address, MpvPlayer player) =>
            (Gadget, Link, _address, Player) = (gadget, link, address, player);

        /// <summary>How many the room counts a second.</summary>
        public double PicturesPerSecond => Video is null ? Player.FrameRate : YouTubeRate;

        /// <summary>To the tracks the room picked. Subtitle files are below
        /// the video's own address, so nothing else is ever opened.</summary>
        public void Switch(VideoRoom.Tracks tracks)
        {
            if (tracks == _tracks) return;
            if (tracks.Subtitles != _tracks.Subtitles)
            {
                if (tracks.Subtitles is not { } track) Player.SubtitlesOff();
                else if (track.Index is int place) Player.Subtitles(place);
                else Player.Subtitles($"{_address.Split('?')[0]}/subtitles/{track.Id}");
            }
            if (tracks.Sound != _tracks.Sound) Player.Sound(tracks.Sound?.Index);
            _tracks = tracks;
        }

        public void Draw(Bindings b, float now)
        {
            Player.TakeFrame((pixels, width, height) =>
            {
                _light.See(pixels, width, height, now);
                if (VideoLight.On) _mirror?.See(pixels, width, height, now);
                Show(b, pixels, width, height);
            });
            if (_texture is null) return;
            var screen = b.ScreenObject.Invoke(Gadget, null)!;
            if (b.Active.Invoke(screen, null) is false) b.SetActive.Invoke(screen, new object[] { true });
            _light.Update(Gadget, screen, now);
            if (VideoLight.On) _mirror?.Update(screen, Ear(b), now);
            else _mirror?.Close();
        }

        private void Show(Bindings b, IntPtr pixels, int width, int height)
        {
            var fresh = _texture is null || b.IsNull(_texture) || width != _width || height != _height;
            if (fresh)
            {
                const int rgba32 = 4;
                DropTexture(b);
                _texture = b.NewTexture.Invoke(new[] { width, height, Enum.ToObject(b.TextureFormat, rgba32), false });
                (_width, _height) = (width, height);
            }
            b.LoadPixels.Invoke(_texture, new object[] { pixels, width * height * 4 });
            b.Apply.Invoke(_texture, new object[] { false, false });
            if (!fresh) return;

            var video = b.UnityPlayer.Invoke(Gadget, null)!;
            _renderer = b.TargetRenderer.Invoke(video, null)!;
            if (_before is null)
            {
                _before = b.NewBlock.Invoke(null);
                b.GetBlock.Invoke(_renderer, new[] { _before });
            }
            var block = b.NewBlock.Invoke(null);
            b.GetBlock.Invoke(_renderer, new[] { block });
            b.SetBlockTexture.Invoke(block, new[] { PictureSlot, Game.As(_texture!, b.TextureType) });
            b.SetBlock.Invoke(_renderer, new[] { block });
            Mod.Log.Msg($"[mpv] drawing at {width}x{height}");
        }

        public void LightsOut()
        {
            _light.Close();
            _mirror?.Close();
        }

        /// <summary>Leaves the gadget as the game had it.</summary>
        public void Close(Bindings b)
        {
            LightsOut();
            Player.Dispose();
            if (!b.IsNull(Gadget))
            {
                if (_renderer is not null && !b.IsNull(_renderer)) b.SetBlock.Invoke(_renderer, new[] { _before });
                if (GameTakesOver)
                {
                    // Hidden until the game's player has something to show.
                    b.SetActive.Invoke(b.ScreenObject.Invoke(Gadget, null), new object[] { false });
                    b.StartLoading.Invoke(Gadget, null);
                }
            }
            DropTexture(b);
        }

        private void DropTexture(Bindings b)
        {
            if (_texture is not null && !b.IsNull(_texture)) b.Destroy.Invoke(null, new[] { _texture });
            _texture = null;
        }
    }

    /// <summary>What this needs on top of the rest.</summary>
    internal sealed class Bindings : Plex.Bindings
    {
        public readonly Type TextureType;
        public readonly MethodInfo GetLooping, SetLoader, StartLoading, ScreenObject, Active;
        public readonly MethodInfo TargetRenderer, LoadPixels, Apply, GetBlock, SetBlock, SetBlockTexture;
        public readonly MethodInfo SourceVolume, SourceMute, SourceNear, SourceFar, SourceBlend, ListenerVolume, ListenerPause;
        public readonly ConstructorInfo NewBlock;

        public Bindings(Func<string, Type?> resolve) : base(resolve)
        {
            var controls = T("LHNJINFGOLP");
            GetLooping = M(controls, "ADAIIDDOKMD");
            SetLoader = M(PlayerType, "set_GOLLCHBGHKD", "Coroutine");
            StartLoading = M(PlayerType, "ADEGAOJDDCC");
            ScreenObject = M(PlayerType, "get_screen");
            Active = M(T("UnityEngine.GameObject"), "get_activeSelf");

            TargetRenderer = M(T("UnityEngine.Video.VideoPlayer"), "get_targetMaterialRenderer");
            TextureType = T("UnityEngine.Texture");
            var texture = T("UnityEngine.Texture2D");
            LoadPixels = M(texture, "LoadRawTextureData", "IntPtr", "Int32");
            Apply = M(texture, "Apply", "Boolean", "Boolean");
            var block = T("UnityEngine.MaterialPropertyBlock");
            NewBlock = C(block);
            SetBlockTexture = M(block, "SetTexture", "String", "Texture");
            GetBlock = M(RendererType, "GetPropertyBlock", "MaterialPropertyBlock");
            SetBlock = M(RendererType, "SetPropertyBlock", "MaterialPropertyBlock");

            var source = T("UnityEngine.AudioSource");
            SourceVolume = M(source, "get_volume");
            SourceMute = M(source, "get_mute");
            SourceNear = M(source, "get_minDistance");
            SourceFar = M(source, "get_maxDistance");
            SourceBlend = M(source, "get_spatialBlend");
            var listener = T("UnityEngine.AudioListener");
            ListenerVolume = M(listener, "get_volume");
            ListenerPause = M(listener, "get_pause");
        }
    }
}
