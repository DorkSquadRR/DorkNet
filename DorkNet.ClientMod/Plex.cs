// The connection to the server's Plex library, and to the game's Remote Video
// Players (the Maker Pen gadget). VideoWatchPage is what the player sees of
// it, VideoRoom what the room shares.
//
// How a pick reaches the room (2023-03-21, ISIL RemoteVideoPlayer.txt):
//   • The gadget's "Video Url" is a synchronized string (RVP_VU).
//     NHHEKBGEELF(string) is the setter its own settings page uses.
//   • OnVideoUrlChanged (MCCABKMIFKH) refuses absolute URLs, and turns
//     anything else into <CDN host>/video/<value> for Unity's VideoPlayer.
//     The server's answer to a pick is such a value: a signed, expiring
//     "plex/<...>.mp4". So players without the mod see the video too.
//   • PlaybackControls (LHNJINFGOLP) holds the synchronized state
//     (IEKHGOCCPML/EDEINENFBMK: 0 stopped, 1 paused, 2 playing) and frame
//     (HMLNEHJKGKG), the same members the circuit chips drive.
//   • The game drops a change of those, without a word, from anyone but the
//     player who holds the gadget in Photon (HasAuthority). Who that is has
//     nothing to do with whose room it is, so we take it over first, as the
//     game does itself (CreationObject.LocalPlayerTakeAuthority). See Take.
//
// Requests are signed the way the game does it:
//   • The game never puts its session on the request object: PAPLNIPKAMG
//     .KPBOHOBOHLB(HTTPRequest, Stream) writes the Authorization header into
//     the stream, for hosts EFEHNBPLCMI(Uri) trusts. So the server's address
//     comes from an outgoing request to such a host (HttpSend_Prefix),
//   • and the token from LBNJFPOLCDL.GCAODIGOEDO(), a pooled buffer
//     (FALIKJDCMDN: bytes, length, signing key) that Dispose() clears.
// The token is read per request, never kept or logged, and sent only to that
// server. The server decides who may use the library.
//
// All game and engine members go through reflection (this project never
// references game assemblies) and are looked up in one place, Bindings.
//
// This file, VideoRoom, VideoVolume, VideoWatchPage, WatchUi and YouTubeVideo
// are also compiled into the Quest build (DorkNet.Quest/mod), which has its own
// Type and MethodInfo that talk to IL2CPP directly. What differs between the
// two is in Game and Web, and MpvScreens and YouTube, which do nothing there.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DorkNet.ClientMod;

internal static class Plex
{
    private const float StatusSeconds = 60f; // asking whether we may
    private const float SignInSeconds = 2f;

    /// <summary>Whether the server lets this player browse its library.</summary>
    public static bool Enabled => _enabled && !_off;

    private static Bindings? _b;
    private static bool _off;

    // The game's API server, from its own requests.
    private static volatile string? _origin;

    private static readonly ConcurrentQueue<Action> Finished = new();
    private static bool _enabled, _answered, _waiting;
    private static float _nextStatus;

    // ── Server address ───────────────────────────────────────────────────────────

    /// <summary>Harmony prefix on BestHTTP.HTTPRequest.Send.</summary>
    public static void HttpSend_Prefix(object __instance)
    {
        if (_off) return;
        try
        {
            if (Bind() is not { } b) return;
            var uri = b.RequestUri.Invoke(__instance, null);
            if (uri is null || b.UriHost.Invoke(uri, null) is not string host) return;
            // Only the API host ("api." or "api-dev."), where the library is.
            if (!host.StartsWith("api.", StringComparison.OrdinalIgnoreCase)
                && !host.StartsWith("api-", StringComparison.OrdinalIgnoreCase)) return;
            if (b.TrustedHost.Invoke(null, new[] { uri }) is not true) return;
            var origin = $"{b.UriScheme.Invoke(uri, null)}://{host}:{b.UriPort.Invoke(uri, null)}/";
            if (_origin == origin) return;
            Mod.Log.Msg($"[plex] server: {host}");
            _origin = origin;
        }
        catch (Exception ex) { TurnOff("reading the game's server address", ex); }
    }

    // ── Frame ─────────────────────────────────────────────────────────────

    public static void Tick()
    {
        if (_off || _origin is null) return;
        try
        {
            if (Bind() is not { } b) return;
            while (Finished.TryDequeue(out var done)) done();
            var now = Now(b);
            Press(b, now);
            if (now < _nextStatus) return;
            // Not signed in yet: look again shortly.
            var signedIn = b.SessionToken() is not null;
            _nextStatus = now + (signedIn ? StatusSeconds : SignInSeconds);
            if (signedIn) AskStatus(b);
            else if (!_waiting) Mod.Log.Msg("[plex] waiting for the player to sign in");
            _waiting = !signedIn;
        }
        catch (Exception ex) { TurnOff("asking the server", ex); }
    }

    public static float Now(Bindings b) => (float)b.Time.Invoke(null, null)!;

    // ── Video players ─────────────────────────────────────────────────────

    // The game's video players, each from when it appears. Searching the scene
    // for them takes 10 ms on a fast PC: a dropped frame in VR.
    private static readonly List<object> Appeared = new();

    /// <summary>Harmony postfix on RemoteVideoPlayer.Awake.</summary>
    public static void PlayerAppeared_Postfix(object __instance) => Appeared.Add(__instance);

    /// <summary>The video players in the room.</summary>
    public static List<object> VideoPlayers(Bindings b)
    {
        Appeared.RemoveAll(b.IsNull);
        return Appeared.Where(p => b.ActiveInScene.Invoke(b.ComponentGameObject.Invoke(p, null), null) is true)
            .Select(p => Bindings.As(p, b.PlayerType)).ToList();
    }

    // Changes to a video player that wait for it to be ours.
    private const float TakeSeconds = 3f;
    private sealed class Waiting
    {
        public Waiting(object player, Action change, float until) => (Player, Change, Until) = (player, change, until);
        public readonly object Player;
        public readonly Action Change;
        public readonly float Until;
        public bool Ours; // since the last frame
    }
    private static readonly List<Waiting> Changes = new();

    private static bool Holds(Bindings b, object player) =>
        b.PhotonView.Invoke(player, null) is { } view && !b.IsNull(view) && b.IsMine.Invoke(view, null) is true;

    /// <summary>Changes what a video player shows the room: at once if we hold
    /// it, else as soon as we do. Whether this player may is for the caller to
    /// know; the game asks nobody.</summary>
    public static void Take(Bindings b, object player, Action change)
    {
        var waiting = Changes.Any(c => Game.Pointer(c.Player) == Game.Pointer(player));
        if (!waiting && Holds(b, player))
        {
            change();
            return;
        }
        if (!waiting && b.PhotonView.Invoke(player, null) is { } view && !b.IsNull(view) && b.PhotonPlayer.Invoke(null, null) is { } me)
            b.TransferOwnership.Invoke(view, new[] { me });
        Changes.Add(new Waiting(player, change, Now(b) + TakeSeconds));
    }

    private static void Press(Bindings b, float now)
    {
        if (Changes.Count == 0) return;
        Changes.RemoveAll(c => b.IsNull(c.Player));
        // One for each player and frame: a jump starts where the last one went.
        foreach (var next in Changes.GroupBy(c => Game.Pointer(c.Player)).Select(g => g.First()).ToList())
        {
            if (!Holds(b, next.Player))
            {
                next.Ours = false;
                if (now < next.Until) continue;
                Changes.RemoveAll(c => Game.Pointer(c.Player) == Game.Pointer(next.Player));
                Mod.Log.Warning("[plex] the room didn't hand over the video player");
                VideoWatchPage.Refused(b);
            }
            else if (!next.Ours) next.Ours = true; // MpvScreens has to notice first, or it puts its own place back
            else
            {
                Changes.Remove(next);
                next.Change();
            }
        }
    }

    /// <summary>0 stopped, 1 paused, 2 playing, for the whole room.</summary>
    public static void SetPlayback(Bindings b, object player, int state) => Take(b, player, () => PutPlayback(b, player, state));

    /// <summary>The same, once the player is ours.</summary>
    public static void PutPlayback(Bindings b, object player, int state)
    {
        if (b.Controls.Invoke(player, null) is { } controls) b.SetPlayback.Invoke(controls, new[] { Enum.ToObject(b.PlaybackType, state) });
    }

    /// <summary>Where a player is, in seconds; null until its video is loaded.</summary>
    public static (double Position, double Duration, double FrameRate)? Progress(Bindings b, object player)
    {
        if (MpvScreens.Playing(player) is { } mpv) return mpv;
        if (b.UnityPlayer.Invoke(player, null) is not { } video || b.IsNull(video)) return null;
        var rate = Convert.ToDouble(b.FrameRate.Invoke(video, null));
        var frames = Convert.ToInt64(b.FrameCount.Invoke(video, null));
        return rate <= 0 || frames <= 0 ? null : (Convert.ToInt64(b.Frame.Invoke(video, null)) / rate, frames / rate, rate);
    }

    /// <summary>The same place in the same title, from another address, and
    /// paused again if it was.</summary>
    public static void Replace(Bindings b, object player, string url) => Take(b, player, () =>
    {
        if (b.Controls.Invoke(player, null) is not { } controls) return;
        var frame = (int)b.GetFrame.Invoke(controls, null)!;
        Begin(b, player, url, frame, Progress(b, player) is var (_, _, rate) ? frame / rate : 0, VideoRoom.PausedByHand(b, player));
    });

    public static void Seek(Bindings b, object player, int seconds) => Take(b, player, () =>
    {
        if (Progress(b, player) is var (at, _, _)) PutPlace(b, player, at + seconds);
    });

    public static void SeekTo(Bindings b, object player, double seconds) => Take(b, player, () => PutPlace(b, player, seconds));

    private static void PutPlace(Bindings b, object player, double seconds)
    {
        if (b.Controls.Invoke(player, null) is not { } controls || Progress(b, player) is not var (_, length, rate)) return;
        b.SetFrame.Invoke(controls, new object[] { (int)(Math.Clamp(seconds, 0, Math.Max(0, length - 2)) * rate) });
    }

    /// <summary>Plays a video for the room from a place in seconds, once
    /// everyone has loaded it.</summary>
    public static void Play(Bindings b, object player, string url, double from = 0) =>
        Take(b, player, () => Begin(b, player, url, 0, from));

    private static void Begin(Bindings b, object player, string url, int frame, double from, bool paused = false)
    {
        if (b.Controls.Invoke(player, null) is not { } controls) return;
        // From there, also when another video was part-way through.
        PutPlayback(b, player, 0);
        b.SetFrame.Invoke(controls, new object[] { frame });
        b.SetVideoUrl.Invoke(player, new object[] { url });
        PutPlayback(b, player, 2);
        VideoRoom.StartTogether(b, player, url, frame, from, paused);
    }

    public static string VideoUrl(Bindings b, object player) => b.GetVideoUrl.Invoke(player, null) as string ?? "";

    public static int Playback(Bindings b, object player) =>
        b.Controls.Invoke(player, null) is { } controls ? Convert.ToInt32(b.GetPlayback.Invoke(controls, null)) : 0;

    // ── Server ────────────────────────────────────────────────────────────

    private static void AskStatus(Bindings b) => Run(b, "status", null, answer =>
    {
        // No answer (server restarting) keeps what we had.
        if (answer is not { } json) return;
        YouTube.Allowed = json.TryGetProperty("YouTube", out var y) && y.ValueKind == JsonValueKind.True;
        var enabled = json.TryGetProperty("Enabled", out var e) && e.ValueKind == JsonValueKind.True;
        if (enabled != _enabled || !_answered)
            Mod.Log.Msg(enabled
                ? "[plex] this player may browse the library"
                : "[plex] no library: the server has no Plex server set up, or this player isn't allowed to browse it");
        (_enabled, _answered) = (enabled, true);
    });

    /// <summary>Calls the server off the main thread; <paramref name="done"/>
    /// runs back on it, with null when there was no usable answer. A
    /// <paramref name="body"/> makes it a POST.</summary>
    public static void Run(Bindings b, string path, string? body, Action<JsonElement?> done) => Send<JsonElement?>(b, path, body, done,
        content => JsonDocument.Parse(content).RootElement,
        // An older server, or one without Plex, doesn't know these.
        missing: path is "status" or "continue" or "history" or "room/suggestions" or "room/control" ? JsonDocument.Parse("{}").RootElement : null);

    /// <summary>Runs something on the main thread; from any.</summary>
    public static void Later(Action what) => Finished.Enqueue(what);

    /// <summary>The same for a picture.</summary>
    public static void Fetch(Bindings b, string path, Action<byte[]?> done) =>
        Send<byte[]?>(b, path, null, done, content => content, missing: null);

    private static void Send<T>(Bindings b, string path, string? body, Action<T?> done, Func<byte[], T?> read, T? missing)
    {
        var (origin, token) = (_origin, b.SessionToken());
        if (origin is null || token is null) // signed out meanwhile
        {
            Finished.Enqueue(() => done(default));
            return;
        }
        // Without what the player typed.
        var name = path.Split('?')[0];
        Web.Send(origin + "api/plex/v1/" + path, token, body, (status, content, problem) =>
        {
            T? answer = default;
            try
            {
                if (status is >= 200 and < 300) answer = read(content);
                else if (missing is not null && status == 404) answer = missing;
                else Mod.Log.Warning($"[plex] {name}: {problem ?? $"the server answered {status}"}");
            }
            catch (Exception ex) { Mod.Log.Warning($"[plex] {name}: {ex.Message}"); }
            Finished.Enqueue(() => done(answer));
        });
    }

    /// <summary>The address of another of the server's hosts, such as "img",
    /// once the game's server is known.</summary>
    public static string? HostOf(string name) => _origin?.Replace("://api", "://" + name);

    /// <summary>The lookups, once the game's server is known.</summary>
    public static Bindings? Ready() => _off || _origin is null ? null : Bind();

    private static Bindings? Bind()
    {
        if (_b is not null) return _b;
        var b = new Bindings(Mod.ResolveType);
        if (b.Missing.Count == 0) return _b = b;
        _off = true;
        Mod.Log.Warning($"[plex] off: this game version lacks {string.Join(", ", b.Missing)}");
        return null;
    }

    private static void TurnOff(string doing, Exception ex)
    {
        _off = true;
        var cause = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
        Mod.Log.Warning($"[plex] off after an error {doing}: {cause.GetType().Name}: {cause.Message}");
    }

    /// <summary>
    /// Every game and engine member the video features use, looked up once. A missing
    /// one is listed in <see cref="Missing"/> and turns the feature off, so a
    /// different game version can't half-work.
    /// </summary>
    internal class Bindings
    {
        private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        private readonly Func<string, Type?> _resolve;

        public List<string> Missing { get; } = new();

        // Game
        public readonly Type PlayerType, PlaybackType;
        public readonly MethodInfo GetVideoUrl, SetVideoUrl, Controls, UnityPlayer, GetPlayback, SetPlayback, GetFrame, SetFrame, PhotonView, IsMine, PhotonPlayer, TransferOwnership;
        public readonly MethodInfo AudioSource, SetSourceVolume, AudioPlayback, GadgetVolume;
        public readonly MethodInfo LocalPlayer, HeadPosition;
        public readonly MethodInfo RequestUri, UriHost, UriScheme, UriPort, TrustedHost;
        private readonly MethodInfo _readToken, _tokenBytes, _tokenLength, _clearToken;
        // Engine
        public readonly Type RendererType, TextureFormat;
        public readonly MethodInfo Time;
        public readonly MethodInfo ActiveInScene, Destroy, SetName, ComponentGameObject, ComponentTransform, GameObjectTransform;
        public readonly MethodInfo GetComponent, SetActive, GetLayer, SetLayer;
        public readonly MethodInfo LoadImage, ReadSetting, WriteSetting, ReadTextSetting, WriteTextSetting, SaveSettings;
        public readonly MethodInfo FrameRate, FrameCount, Frame;
        public readonly ConstructorInfo NewColor, NewTexture;
        private readonly MethodInfo _objectEquals, _position;
        private readonly FieldInfo _x, _y, _z;

        public Bindings(Func<string, Type?> resolve)
        {
            _resolve = resolve;
            PlayerType = T("RecRoom.Core.Creation.Videos.RemoteVideoPlayer");
            GetVideoUrl = M(PlayerType, "get_VideoUrl");
            SetVideoUrl = M(PlayerType, "NHHEKBGEELF", "String");
            Controls = M(PlayerType, "get_PlaybackControls");
            UnityPlayer = M(PlayerType, "get_videoPlayer");
            var controls = T("LHNJINFGOLP");
            GetPlayback = M(controls, "IEKHGOCCPML");
            GetFrame = M(controls, "CCPLFLAHGLD");
            PhotonView = M(PlayerType, "get_photonView");
            IsMine = M(ReturnType(PhotonView), "get_IsMine");
            TransferOwnership = M(ReturnType(PhotonView), "TransferOwnership", "IHJFCOPFBFM");
            PhotonPlayer = M(T("MPNLCKJPJHL"), "HCJDNKILOHB"); // PhotonNetwork.LocalPlayer
            AudioSource = M(PlayerType, "get_audioSource");
            AudioPlayback = M(PlayerType, "get_AudioPlayback");
            GadgetVolume = M(ReturnType(AudioPlayback), "MJHDNOPEHPL");
            SetPlayback = M(controls, "EDEINENFBMK", "PKOLFMHDHOO");
            SetFrame = M(controls, "HMLNEHJKGKG", "Int32");
            PlaybackType = ParameterType(SetPlayback);

            var player = T("Player");
            LocalPlayer = M(player, "get_LocalPlayer");
            HeadPosition = M(player, "get_CurrentHeadPosition");

            var request = T("BestHTTP.HTTPRequest");
            RequestUri = M(request, "get_Uri");
            var uri = ReturnType(RequestUri);
            UriHost = M(uri, "get_Host");
            UriScheme = M(uri, "get_Scheme");
            UriPort = M(uri, "get_Port");
            TrustedHost = M(T("PAPLNIPKAMG"), "EFEHNBPLCMI", "Uri");
            _readToken = M(T("LBNJFPOLCDL"), "GCAODIGOEDO");
            var token = ReturnType(_readToken);
            _tokenBytes = M(token, "get_LKDCCJCJDGJ");
            _tokenLength = M(token, "get_CADKIJKDIHO");
            _clearToken = M(token, "Dispose");

            Time = M(T("UnityEngine.Time"), "get_unscaledTime");

            SetSourceVolume = M(T("UnityEngine.AudioSource"), "set_volume", "Single");
            var settings = T("UnityEngine.PlayerPrefs");
            ReadSetting = M(settings, "GetFloat", "String", "Single");
            WriteSetting = M(settings, "SetFloat", "String", "Single");
            ReadTextSetting = M(settings, "GetString", "String", "String");
            WriteTextSetting = M(settings, "SetString", "String", "String");
            SaveSettings = M(settings, "Save");

            var unityObject = T("UnityEngine.Object");
            Destroy = M(unityObject, "Destroy", "Object");
            SetName = M(unityObject, "set_name", "String");
            _objectEquals = M(unityObject, "op_Equality", "Object", "Object");
            var component = T("UnityEngine.Component");
            ComponentGameObject = M(component, "get_gameObject");
            ComponentTransform = M(component, "get_transform");
            var gameObject = T("UnityEngine.GameObject");
            ActiveInScene = M(gameObject, "get_activeInHierarchy");
            GetComponent = M(gameObject, "GetComponent", "Type");
            GameObjectTransform = M(gameObject, "get_transform");
            SetActive = M(gameObject, "SetActive", "Boolean");
            GetLayer = M(gameObject, "get_layer");
            SetLayer = M(gameObject, "set_layer", "Int32");
            _position = M(T("UnityEngine.Transform"), "get_position");
            RendererType = T("UnityEngine.Renderer");

            TextureFormat = T("UnityEngine.TextureFormat");
            NewTexture = C(T("UnityEngine.Texture2D"), "Int32", "Int32", "TextureFormat", "Boolean");
            LoadImage = M(T("UnityEngine.ImageConversion"), "LoadImage", "Texture2D", "Il2CppStructArray`1");
            var video = T("UnityEngine.Video.VideoPlayer");
            FrameRate = M(video, "get_frameRate");
            FrameCount = M(video, "get_frameCount");
            Frame = M(video, "get_frame");

            var vector = T("UnityEngine.Vector3");
            (_x, _y, _z) = (F(vector, "x"), F(vector, "y"), F(vector, "z"));
            NewColor = C(T("UnityEngine.Color"), "Single", "Single", "Single", "Single");
        }

        public Vector3 Read(object v) => new((float)_x.GetValue(v)!, (float)_y.GetValue(v)!, (float)_z.GetValue(v)!);
        public Vector3 Position(object transform) => Read(_position.Invoke(transform, null)!);

        /// <summary>The signed-in player's token, or null when signed out.</summary>
        public string? SessionToken()
        {
            if (_readToken.Invoke(null, null) is not { } token) return null;
            try
            {
                // The buffer is pooled, so it can be longer than the token.
                if (_tokenBytes.Invoke(token, null) is not { } buffer) return null;
                var bytes = Game.Bytes(buffer, (int)_tokenLength.Invoke(token, null)!);
                return bytes.Length == 0 ? null : Encoding.UTF8.GetString(bytes);
            }
            finally { _clearToken.Invoke(token, null); }
        }

        /// <summary>Unity's own idea of null: also true once it's destroyed.</summary>
        public bool IsNull(object o) => _objectEquals.Invoke(null, new[] { o, null }) is true;

        /// <summary>The same object seen as a more specific wrapper type.</summary>
        public static object As(object o, Type type) =>
            Game.As(o, type);

        public static int Count(object? array) => array is null ? 0 : Game.Count(array);

        public static object? Item(object? array, int i) => array is null ? null : Game.Item(array, i);

        protected static object Il2CppTypeOf(Type type) => Game.TypeOf(type);

        // Null-tolerant, so one missing member doesn't hide the rest.
        protected static Type ParameterType(MethodInfo? m) => m?.GetParameters()[0].ParameterType!;
        protected static Type? ReturnType(MethodInfo? m) => m?.ReturnType;

        protected Type T(string name)
        {
            var t = _resolve(name);
            if (t is null) Missing.Add(name);
            return t!;
        }

        protected MethodInfo M(Type? type, string name, params string[] parameters)
        {
            // Nearest declaration first, so an inherited overload can't win.
            for (var t = type; t is not null; t = t.BaseType)
                foreach (var m in t.GetMethods(Declared))
                    if (m.Name == name && !m.IsGenericMethodDefinition && Matches(m, parameters)) return m;
            if (type is not null) Missing.Add($"{type.Name}.{name}");
            return null!;
        }

        protected ConstructorInfo C(Type? type, params string[] parameters)
        {
            foreach (var c in type?.GetConstructors() ?? Array.Empty<ConstructorInfo>())
                if (Matches(c, parameters)) return c;
            if (type is not null) Missing.Add($"{type.Name} constructor");
            return null!;
        }

        protected FieldInfo F(Type? type, string name)
        {
            var f = type?.GetField(name, Declared);
            if (f is null && type is not null) Missing.Add($"{type.Name}.{name}");
            return f!;
        }

        private static bool Matches(MethodBase method, string[] parameters)
        {
            var ps = method.GetParameters();
            if (ps.Length != parameters.Length) return false;
            for (var i = 0; i < ps.Length; i++)
                if (ps[i].ParameterType.Name != parameters[i]) return false;
            return true;
        }
    }
}
