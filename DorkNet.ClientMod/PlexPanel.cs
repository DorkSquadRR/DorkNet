// Plex panel for Remote Video Players.
//
// Point at a Remote Video Player (the Maker Pen gadget), press its Plex
// button, and a browser opens beside the screen. A pick plays on that player
// for the whole room. Watching needs nothing from this file, so players
// without the mod (Quest) see the video too.
//
// How a pick reaches the room (2023-03-21, ISIL RemoteVideoPlayer.txt):
//   • The gadget's "Video Url" is a synchronized string (RVP_VU).
//     NHHEKBGEELF(string) is the setter its own settings page uses.
//   • OnVideoUrlChanged (MCCABKMIFKH) refuses absolute URLs, and turns
//     anything else into <CDN host>/video/<value> for Unity's VideoPlayer.
//     The server's answer to a pick is such a value: a signed, expiring
//     "plex/<...>.mp4".
//   • PlaybackControls (LHNJINFGOLP) holds the synchronized state
//     (IEKHGOCCPML/EDEINENFBMK: 0 stopped, 1 paused, 2 playing) and frame
//     (HMLNEHJKGKG), the same members the circuit chips drive.
//
// The server draws the panel (POST api/plex/v1/panel) and says which parts of
// the picture can be pressed; this file shows it on a quad, does the pointing
// and sends presses back. It signs its requests the way the game does:
//   • The game never puts its session on the request object: PAPLNIPKAMG
//     .KPBOHOBOHLB(HTTPRequest, Stream) writes the Authorization header into
//     the stream, for hosts EFEHNBPLCMI(Uri) trusts. So the server's address
//     comes from an outgoing request to such a host (HttpSend_Prefix),
//   • and the token from LBNJFPOLCDL.GCAODIGOEDO(), a pooled buffer
//     (FALIKJDCMDN: bytes, length, signing key) that Dispose() clears.
// The token is read per request, never kept or logged, and sent only to that
// server. The server decides who may use the panel.
//
// All game and engine members go through reflection (this project never
// references game assemblies) and are looked up in one place, Bindings.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Numerics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace DorkNet.ClientMod;

internal static class PlexPanel
{
    private const float ScanSeconds = 2f;          // looking for video players
    private const float StatusSeconds = 60f;       // asking whether we may
    private const float MaxPlayerDistance = 12f;   // metres
    private const float PanelDistance = 2.4f;
    private const float PanelWidthPerMetre = 0.8f; // apparent size
    private const float VerifySeconds = 2f;

    /// <summary>Whether the server lets this player browse its library.</summary>
    public static bool Enabled => _enabled && !_off;

    private static Bindings? _b;
    private static bool _off;
    private static HttpClient? _http;

    // The game's API server, from its own requests.
    private static volatile string? _origin;

    private static readonly ConcurrentQueue<Action> Finished = new();
    private static readonly Queue<string> Pending = new();
    private static bool _busy;
    private static bool _enabled, _answered, _waiting;
    private static byte[]? _buttonImage;
    private static float _nextStatus, _nextScan, _nextWatch, _verifyAt;
    private static string? _verifyUrl;

    private static readonly List<object> Players = new();
    private static object? _player; // the one the panel belongs to
    private static object? _camera, _layerOf;
    private static int _layer;
    private static string _explained = "";
    private static string _state = "";
    private static string _shownUrl = "";
    private static int _shownPlayback;
    private static float _width = 1280, _height = 720;
    private static readonly List<Region> Regions = new();
    private sealed record Region(float X, float Y, float W, float H, string Action);

    private static Quad? _panel, _highlight, _dot, _button;
    private static bool _placed;
    private static readonly bool[] HandWasClosed = new bool[2];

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
            // Only the API host ("api." or "api-dev."), where the panel lives.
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
            if (now >= _nextStatus)
            {
                // Not signed in yet: look again shortly.
                var signedIn = b.SessionToken() is not null;
                _nextStatus = now + (signedIn ? StatusSeconds : ScanSeconds);
                if (signedIn) AskStatus(b);
                else if (!_waiting) Mod.Log.Msg("[plex] waiting for the player to sign in");
                _waiting = !signedIn;
            }
            if (!Mod.Cfg.PlexPanel) return; // only here for the watch page
            if (!_enabled)
            {
                if (_player is not null) Close();
                _button?.Hide(b);
                return;
            }
            if (now >= _nextScan)
            {
                _nextScan = now + ScanSeconds;
                Scan(b);
            }
            if (Players.Count == 0 && _player is null)
            {
                _button?.Hide(b);
                return;
            }

            if (_camera is null || b.IsNull(_camera)) _camera = FindCamera(b);
            if (_camera is not { } camera) return;
            var head = b.Position(b.ComponentTransform.Invoke(camera, null)!);
            var pointers = Pointers(b, camera);
            if (_player is null) ShowButton(b, head, pointers);
            else ShowPanel(b, now, head, pointers);
        }
        catch (Exception ex) { TurnOff("updating the panel", ex); }
    }

    public static float Now(Bindings b) => (float)b.Time.Invoke(null, null)!;

    /// <summary>Says once why there is no button, or where it is.</summary>
    private static void Explain(string what)
    {
        if (what == _explained) return;
        _explained = what;
        Mod.Log.Msg("[plex] " + what);
    }

    /// <summary>The camera the player sees through: one at their head that
    /// draws to the screen. The main camera isn't always that one.</summary>
    private static object? FindCamera(Bindings b)
    {
        var me = b.LocalPlayer.Invoke(null, null);
        if (me is null || b.IsNull(me))
        {
            Explain("no button: not in a room yet");
            return null;
        }
        var head = b.Read(b.HeadPosition.Invoke(me, null)!);
        var candidates = new List<object?> { b.MainCamera.Invoke(null, null) };
        var all = b.AllCameras.Invoke(null, null);
        for (var i = 0; i < Bindings.Count(all); i++) candidates.Add(Bindings.Item(all, i));
        foreach (var camera in candidates)
        {
            if (camera is null || b.IsNull(camera)) continue;
            if (b.TargetTexture.Invoke(camera, null) is { } texture && !b.IsNull(texture)) continue; // a mirror or a photo
            if (Vector3.Distance(b.Position(b.ComponentTransform.Invoke(camera, null)!), head) < 1.5f) return camera;
        }
        Explain($"no button: none of {candidates.Count} cameras is at the player's head ({head})");
        return null;
    }

    private static void Scan(Bindings b)
    {
        _camera = null; // another one may have taken over
        Players.Clear();
        var found = b.FindObjects.Invoke(null, new[] { b.PlayerIl2CppType });
        var count = Bindings.Count(found);
        for (var i = 0; i < count; i++)
            if (Bindings.Item(found, i) is { } o) Players.Add(Bindings.As(o, b.PlayerType));
        if (Players.Count == 0) Explain("no button: no Remote Video Player in this room");
    }

    /// <summary>A ray, and whether it was just pressed.</summary>
    private readonly record struct Pointer(Vector3 Origin, Vector3 Direction, bool Pressed, object? Hand);

    private static List<Pointer> Pointers(Bindings b, object camera)
    {
        var result = new List<Pointer>(2);
        if (b.VrActive.Invoke(null, null) is not true)
        {
            // Also right with a locked cursor: it then sits mid-screen.
            var ray = b.ScreenRay.Invoke(camera, new[] { b.MousePosition.Invoke(null, null) })!;
            result.Add(new(b.Read(b.RayOrigin.Invoke(ray, null)!), b.Read(b.RayDirection.Invoke(ray, null)!),
                b.MouseDown.Invoke(null, new object[] { 0 }) is true, null));
            return result;
        }
        var me = b.LocalPlayer.Invoke(null, null);
        if (me is null || b.IsNull(me)) return result;
        for (var i = 0; i < 2; i++)
        {
            var hand = (i == 0 ? b.RightHand : b.LeftHand).Invoke(me, null);
            if (hand is null || b.IsNull(hand)) continue;
            // The trigger closes the hand; there is no button to read directly.
            var closed = b.HandClosed.Invoke(hand, null) is true;
            var pressed = closed && !HandWasClosed[i] && b.HandHolding.Invoke(hand, null) is not true;
            HandWasClosed[i] = closed;
            var aim = b.HandAim.Invoke(hand, null);
            if (aim is null || b.IsNull(aim)) continue;
            result.Add(new(b.Position(aim), Vector3.Transform(Vector3.UnitZ, b.Rotation(aim)), pressed, hand));
        }
        return result;
    }

    // ── The button by a video player ──────────────────────────────────────

    private static void ShowButton(Bindings b, Vector3 head, List<Pointer> pointers)
    {
        // The player being pointed at, else the nearest.
        object? best = null;
        (Vector3 Center, Vector3 Extents) box = default;
        var bestScore = float.MaxValue;
        foreach (var player in Players)
        {
            if (b.IsNull(player) || Box(b, player) is not { } candidate) continue;
            var distance = Vector3.Distance(head, candidate.Center);
            if (distance > MaxPlayerDistance) continue;
            var aimed = pointers.Any(p => HitsBox(p.Origin, p.Direction, candidate.Center, candidate.Extents * 1.15f + new Vector3(0.1f)));
            // Out of the way while something plays, unless pointed at.
            if (!aimed && Playback(b, player) == 2) continue;
            var score = aimed ? distance : distance + 1000;
            if (score < bestScore) (best, box, bestScore) = (player, candidate, score);
        }
        if (best is null || _buttonImage is null)
        {
            if (Players.Count > 0) Explain($"no button: {Players.Count} video player(s), none stopped or pointed at within {MaxPlayerDistance} m");
            _button?.Hide(b);
            return;
        }

        var (position, away, width) = ButtonPlacement(head, box.Center, box.Extents);
        if (_button is null || !_button.Alive(b)) _button = Quad.Create(b, "DorkNet Plex button", _buttonImage, 3100);
        _button.Layer(b, Layer(b, best));
        _button.Place(b, position, Facing(away), width, width * 0.4f);
        Explain($"button shown by a video player of {box.Extents.X * 2:0.0} x {box.Extents.Y * 2:0.0} x {box.Extents.Z * 2:0.0} m");

        foreach (var p in pointers)
        {
            if (_button.Hit(p.Origin, p.Direction) is null) continue;
            _button.Tint(b, new Vector4(1f, 0.86f, 0.55f, 1f));
            if (!p.Pressed) return;
            Buzz(b, p);
            Open(b, best);
            return;
        }
        _button.Tint(b, Vector4.One);
    }

    /// <summary>In front of the lower part of the screen, always the same
    /// size to the eye. Measured along the line of sight, so it can't end up
    /// behind the viewer or inside the screen, however close or turned.</summary>
    internal static (Vector3 Position, Vector3 Away, float Width) ButtonPlacement(Vector3 head, Vector3 center, Vector3 extents)
    {
        var target = center - new Vector3(0, extents.Y * 0.6f, 0);
        var direction = Vector3.Normalize(target - head);
        var distance = InFront(head, direction, center, extents);
        return (head + direction * distance, Flat(direction), distance * 0.2f);
    }

    /// <summary>How far to go from <paramref name="head"/> to stop just short
    /// of a box, but no nearer than is comfortable to look at.</summary>
    private static float InFront(Vector3 head, Vector3 direction, Vector3 center, Vector3 extents) =>
        Math.Max(0.6f, (BoxDistance(head, direction, center, extents) ?? float.MaxValue) - 0.1f);

    private static void Open(Bindings b, object player)
    {
        _player = player;
        _placed = false;
        _verifyUrl = null;
        Regions.Clear();
        Pending.Clear();
        _button?.Hide(b);
        // Carries on where the panel was last left.
        Pending.Enqueue("refresh");
        SendNext(b);
    }

    private static void Close()
    {
        _player = null;
        Regions.Clear();
        Pending.Clear();
        if (_b is not { } b) return;
        _panel?.Hide(b);
        _highlight?.Hide(b);
        _dot?.Hide(b);
    }

    // ── The panel ─────────────────────────────────────────────────────────

    private static void ShowPanel(Bindings b, float now, Vector3 head, List<Pointer> pointers)
    {
        if (b.IsNull(_player!) || Box(b, _player!) is not { } box
            || Vector3.Distance(head, box.Center) > MaxPlayerDistance * 1.5f)
        {
            Close();
            return;
        }
        Watch(b, now);
        if (_panel is null || !_panel.Alive(b) || Regions.Count == 0) return; // first picture still on its way

        if (!_placed)
        {
            _placed = true;
            PlacePanel(b, head, box);
        }

        Region? hovered = null;
        Vector2? at = null;
        Pointer pointer = default;
        foreach (var p in pointers)
        {
            if (_panel.Hit(p.Origin, p.Direction) is not { } uv) continue;
            // The hand that presses wins; otherwise the first one on the panel.
            if (at is not null && !p.Pressed) continue;
            var point = new Vector2(uv.X * _width, (1 - uv.Y) * _height);
            (at, pointer) = (point, p);
            hovered = Regions.FirstOrDefault(r => point.X >= r.X && point.X <= r.X + r.W && point.Y >= r.Y && point.Y <= r.Y + r.H);
        }
        if (at is not { } spot)
        {
            _highlight?.Hide(b);
            _dot?.Hide(b);
            return;
        }

        if (_dot is null || !_dot.Alive(b)) _dot = Quad.Create(b, "DorkNet Plex pointer", null, 3103);
        PlaceOnPanel(b, _dot, spot.X - 5, spot.Y - 5, 10, 10, 0.006f);
        if (hovered is null)
        {
            _highlight?.Hide(b);
            return;
        }
        if (_highlight is null || !_highlight.Alive(b)) _highlight = Quad.Create(b, "DorkNet Plex highlight", null, 3102);
        _highlight.Tint(b, new Vector4(1, 1, 1, _busy ? 0.08f : 0.18f));
        PlaceOnPanel(b, _highlight, hovered.X, hovered.Y, hovered.W, hovered.H, 0.003f);

        if (!pointer.Pressed) return;
        Buzz(b, pointer);
        Press(b, now, hovered.Action);
    }

    private static void PlacePanel(Bindings b, Vector3 head, (Vector3 Center, Vector3 Extents) box)
    {
        var (position, away, width) = Placement(head, box.Center, box.Extents);
        _panel!.Layer(b, Layer(b, _player!));
        _panel.Place(b, position, Facing(away), width, width * _height / _width);
    }

    /// <summary>Beside the screen as seen from here, but never further than
    /// reading distance: a player on a far wall gets its panel next to it in
    /// view, not on (or inside) the wall. Close up, "beside" would be out of
    /// view, so there it covers part of the screen instead.</summary>
    internal static (Vector3 Position, Vector3 Away, float Width) Placement(Vector3 head, Vector3 center, Vector3 extents)
    {
        const float maxAngle = 0.6f; // about 35 degrees
        var away = Flat(center - head);
        var side = Vector3.Cross(Vector3.UnitY, away); // the viewer's right, in Unity's left-handed axes
        var distance = Math.Max(0.8f, new Vector2(center.X - head.X, center.Z - head.Z).Length());
        var near = Math.Min(distance, PanelDistance);
        // The panel's width grows with its distance, so its angle is fixed.
        var angle = MathF.Atan2(Along(extents, side), distance) + MathF.Atan(PanelWidthPerMetre / 2 + 0.08f);
        angle = Math.Min(angle, maxAngle);
        var direction = away * MathF.Cos(angle) + side * MathF.Sin(angle);
        var level = new Vector3(head.X, center.Y, head.Z); // meets the box whatever its height
        foreach (var offset in new[] { -PanelWidthPerMetre / 2, 0, PanelWidthPerMetre / 2 })
            if (BoxDistance(level, Vector3.Normalize(direction + Vector3.Cross(Vector3.UnitY, direction) * offset), center, extents) is { } hit)
                near = Math.Min(near, Math.Max(0.6f, hit * 0.85f));
        var position = head + direction * near;
        position.Y = head.Y - 0.08f;
        return (position, direction, near * PanelWidthPerMetre);
    }

    private static void PlaceOnPanel(Bindings b, Quad quad, float x, float y, float w, float h, float lift)
    {
        var p = _panel!;
        quad.Layer(b, Layer(b, _player!));
        var perUnit = p.Width / _width;
        var center = p.Position
                     + Vector3.Transform(Vector3.UnitX, p.Rotation) * ((x + w / 2 - _width / 2) * perUnit)
                     - Vector3.Transform(Vector3.UnitY, p.Rotation) * ((y + h / 2 - _height / 2) * perUnit)
                     - Vector3.Transform(Vector3.UnitZ, p.Rotation) * lift;
        quad.Place(b, center, p.Rotation, w * perUnit, h * perUnit);
    }

    private static void Press(Bindings b, float now, string action)
    {
        if (action == "close")
        {
            Close();
            return;
        }
        if (action.StartsWith("seek:", StringComparison.Ordinal))
        {
            if (int.TryParse(action.AsSpan(5), out var seconds)) Seek(b, _player!, seconds);
            return;
        }
        if (action is "pause" or "resume" or "stop")
        {
            SetPlayback(b, _player!, action == "pause" ? 1 : action == "resume" ? 2 : 0);
            _nextWatch = now; // redraws the bar if the player took it
            return;
        }
        // Typing may run ahead of the pictures; other presses belong to the
        // picture they were made on.
        if (action.StartsWith("key:", StringComparison.Ordinal) ? Pending.Count < 24 : !_busy) Pending.Enqueue(action);
        SendNext(b);
    }

    /// <summary>Keeps the panel in step with the player, whoever changed it,
    /// and notices when the room refused our pick.</summary>
    private static void Watch(Bindings b, float now)
    {
        if (_verifyUrl is { } expected && now >= _verifyAt)
        {
            _verifyUrl = null;
            if (VideoUrl(b, _player!) != expected)
            {
                Mod.Log.Warning("[plex] the video player didn't take the pick (no permission to change it in this room?)");
                Pending.Enqueue("blocked");
            }
        }
        if (now >= _nextWatch)
        {
            _nextWatch = now + 0.5f;
            if (!_busy && Pending.Count == 0 && _verifyUrl is null
                && (VideoUrl(b, _player!) != _shownUrl || Playback(b, _player!) != _shownPlayback))
                Pending.Enqueue("refresh");
        }
        SendNext(b);
    }

    /// <summary>0 stopped, 1 paused, 2 playing, for the whole room.</summary>
    public static void SetPlayback(Bindings b, object player, int state)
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

    /// <summary>The same place in the same title, from another address.</summary>
    public static void Replace(Bindings b, object player, string url)
    {
        if (b.Controls.Invoke(player, null) is { } controls) Play(b, player, url, (int)b.GetFrame.Invoke(controls, null)!);
    }

    public static void Seek(Bindings b, object player, int seconds)
    {
        if (Progress(b, player) is var (at, _, _)) SeekTo(b, player, at + seconds);
    }

    public static void SeekTo(Bindings b, object player, double seconds)
    {
        if (b.Controls.Invoke(player, null) is not { } controls || Progress(b, player) is not var (_, length, rate)) return;
        b.SetFrame.Invoke(controls, new object[] { (int)(Math.Clamp(seconds, 0, Math.Max(0, length - 2)) * rate) });
    }

    public static void Play(Bindings b, object player, string url, int frame = 0)
    {
        if (b.Controls.Invoke(player, null) is not { } controls) return;
        // From there, also when another video was part-way through.
        SetPlayback(b, player, 0);
        b.SetFrame.Invoke(controls, new object[] { frame });
        b.SetVideoUrl.Invoke(player, new object[] { url });
        SetPlayback(b, player, 2);
        VideoRoom.StartTogether(b, player, url, frame);
    }

    // ── Server ────────────────────────────────────────────────────────────

    private static void SendNext(Bindings b)
    {
        if (_busy || _player is null || Pending.Count == 0) return;
        _busy = true;
        var player = _player;
        _shownUrl = VideoUrl(b, player);
        _shownPlayback = Playback(b, player);
        var body = JsonSerializer.Serialize(new { State = _state, Action = Pending.Dequeue(), Playback = _shownPlayback, VideoUrl = _shownUrl });
        Run(b, "panel", body, answer =>
        {
            _busy = false;
            // Closed or moved to another video player meanwhile: a pick must
            // not land there. What that panel asked for is still pending.
            if (!ReferenceEquals(_player, player) || b.IsNull(player)) return;
            if (answer is not { } json)
            {
                // Refused or unreachable. With a picture up, the next press
                // tries again; without one there is nothing to press.
                if (Regions.Count == 0) Close();
                return;
            }
            _state = json.GetProperty("State").GetString() ?? "";
            _width = json.GetProperty("Width").GetInt32();
            _height = json.GetProperty("Height").GetInt32();
            Regions.Clear();
            foreach (var r in json.GetProperty("Regions").EnumerateArray())
                Regions.Add(new(r.GetProperty("X").GetSingle(), r.GetProperty("Y").GetSingle(),
                    r.GetProperty("W").GetSingle(), r.GetProperty("H").GetSingle(), r.GetProperty("Action").GetString() ?? ""));
            var image = Convert.FromBase64String(json.GetProperty("Image").GetString() ?? "");
            if (_panel is null || !_panel.Alive(b))
            {
                _panel = Quad.Create(b, "DorkNet Plex panel", image, 3101);
                _placed = false;
            }
            else _panel.Show(b, image);

            if (json.GetProperty("Play") is not { ValueKind: JsonValueKind.Object } play
                || play.GetProperty("Url").GetString() is not { Length: > 0 } url) return;
            Mod.Log.Msg($"[plex] playing \"{play.GetProperty("Title").GetString()}\"");
            Play(b, player, url);
            (_verifyUrl, _verifyAt) = (url, Now(b) + VerifySeconds);
            (_shownUrl, _shownPlayback) = (url, 2); // what this picture already shows
        });
    }

    private static void AskStatus(Bindings b) => Run(b, "status", null, answer =>
    {
        // No answer (server restarting) keeps what we had.
        if (answer is not { } json) return;
        var enabled = json.TryGetProperty("Enabled", out var e) && e.ValueKind == JsonValueKind.True;
        if (enabled && _buttonImage is null && json.TryGetProperty("Button", out var image) && image.GetString() is { } data)
            _buttonImage = Convert.FromBase64String(data);
        if (enabled != _enabled || !_answered)
            Mod.Log.Msg(enabled
                ? "[plex] available on Remote Video Players"
                : "[plex] not available: the server has no Plex server set up, or this player isn't allowed to use it");
        (_enabled, _answered) = (enabled, true);
    });

    /// <summary>Calls the server off the main thread; <paramref name="done"/>
    /// runs back on it, with null when there was no usable answer. A
    /// <paramref name="body"/> makes it a POST.</summary>
    public static void Run(Bindings b, string path, string? body, Action<JsonElement?> done) => Send<JsonElement?>(b, path, body, done,
        async content => JsonDocument.Parse(await content.ReadAsStringAsync().ConfigureAwait(false)).RootElement,
        missing: path == "status" ? JsonDocument.Parse("{}").RootElement : null); // a server without this feature

    /// <summary>The same for a picture.</summary>
    public static void Fetch(Bindings b, string path, Action<byte[]?> done) =>
        Send<byte[]?>(b, path, null, done, async content => await content.ReadAsByteArrayAsync().ConfigureAwait(false), missing: null);

    private static void Send<T>(Bindings b, string path, string? body, Action<T?> done, Func<HttpContent, Task<T?>> read, T? missing)
    {
        var (origin, token) = (_origin, b.SessionToken());
        if (origin is null || token is null) // signed out meanwhile
        {
            Finished.Enqueue(() => done(default));
            return;
        }
        var http = _http ??= CreateHttp();
        // Without what the player typed.
        var name = path.Split('?')[0];
        Task.Run(async () =>
        {
            T? answer = default;
            try
            {
                using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, origin + "api/plex/v1/" + path);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using var response = await http.SendAsync(request).ConfigureAwait(false);
                if (response.IsSuccessStatusCode) answer = await read(response.Content).ConfigureAwait(false);
                else if (missing is not null && response.StatusCode == HttpStatusCode.NotFound) answer = missing;
                else Mod.Log.Warning($"[plex] {name}: the server answered {(int)response.StatusCode}");
            }
            catch (Exception ex)
            {
                Mod.Log.Warning($"[plex] {name}: {ex.Message}");
            }
            Finished.Enqueue(() => done(answer));
        });
    }

    private static HttpClient CreateHttp()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false }; // the session goes to its own server only
        if (Mod.Cfg.EnableTlsTrustBypass) handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    public static string VideoUrl(Bindings b, object player) => b.GetVideoUrl.Invoke(player, null) as string ?? "";

    public static int Playback(Bindings b, object player) =>
        b.Controls.Invoke(player, null) is { } controls ? Convert.ToInt32(b.GetPlayback.Invoke(controls, null)) : 0;

    private static void Buzz(Bindings b, Pointer p)
    {
        if (p.Hand is not null) b.Vibrate.Invoke(p.Hand, new object[] { 1, 0.3f });
    }

    /// <summary>World box around the solid parts of a video player. Its
    /// screen is switched off while stopped, so the frame counts too;
    /// particles and outlines don't.</summary>
    private static (Vector3 Center, Vector3 Extents)? Box(Bindings b, object player)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var renderer in Meshes(b, player))
        {
            var bounds = b.RendererBounds.Invoke(renderer, null)!;
            var (center, extents) = (b.Read(b.BoundsCenter.Invoke(bounds, null)!), b.Read(b.BoundsExtents.Invoke(bounds, null)!));
            if (extents == Vector3.Zero) continue; // never drawn
            min = Vector3.Min(min, center - extents);
            max = Vector3.Max(max, center + extents);
        }
        if (min.X <= max.X) return ((min + max) / 2, (max - min) / 2);
        // Nothing of its own to measure: about where it stands.
        return (b.Position(b.ComponentTransform.Invoke(player, null)!), new Vector3(0.4f));
    }

    private static IEnumerable<object> Meshes(Bindings b, object player)
    {
        // The gadget as a whole; the player component is one part of it.
        var root = b.Gadget.Invoke(player, null) is { } tool && !b.IsNull(tool) ? tool : player;
        var found = b.ChildComponents.Invoke(b.ComponentGameObject.Invoke(root, null), new[] { b.MeshIl2CppType });
        for (var i = 0; i < Bindings.Count(found); i++)
            if (Bindings.Item(found, i) is { } item) yield return Bindings.As(item, b.RendererType);
    }

    /// <summary>The layer the video player is drawn on: whoever sees it sees
    /// what we put next to it.</summary>
    private static int Layer(Bindings b, object player)
    {
        if (ReferenceEquals(player, _layerOf)) return _layer; // looked up again after each scan
        var part = Meshes(b, player).FirstOrDefault() ?? player;
        _layer = (int)b.GetLayer.Invoke(b.ComponentGameObject.Invoke(part, null), null)!;
        _layerOf = player;
        return _layer;
    }

    internal static Vector3 Flat(Vector3 v)
    {
        v.Y = 0;
        return v.LengthSquared() < 1e-6f ? Vector3.UnitZ : Vector3.Normalize(v);
    }

    /// <summary>How far a box reaches in a direction.</summary>
    private static float Along(Vector3 extents, Vector3 direction) => Vector3.Dot(extents, Vector3.Abs(direction));

    /// <summary>Upright, with +Z along <paramref name="away"/>: a Unity quad
    /// is seen from its -Z side, so it faces whoever looks that way.</summary>
    internal static Quaternion Facing(Vector3 away) =>
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(away.X, away.Z));

    internal static bool HitsBox(Vector3 origin, Vector3 direction, Vector3 center, Vector3 extents) =>
        BoxDistance(origin, direction, center, extents) is not null;

    /// <summary>How far along a ray a box starts (0 from inside), or null
    /// when it misses.</summary>
    internal static float? BoxDistance(Vector3 origin, Vector3 direction, Vector3 center, Vector3 extents)
    {
        float near = 0, far = float.MaxValue;
        var (o, d, e) = (origin - center, direction, extents);
        return Slab(o.X, d.X, e.X) && Slab(o.Y, d.Y, e.Y) && Slab(o.Z, d.Z, e.Z) ? near : null;

        bool Slab(float from, float step, float half)
        {
            if (Math.Abs(step) < 1e-6f) return Math.Abs(from) <= half;
            var (a, z) = ((-half - from) / step, (half - from) / step);
            near = Math.Max(near, Math.Min(a, z));
            far = Math.Min(far, Math.Max(a, z));
            return near <= far;
        }
    }

    /// <summary>Where a ray meets the front of a width × height quad, from
    /// its bottom left corner (0 to 1), or null when it misses.</summary>
    internal static Vector2? HitQuad(Vector3 origin, Vector3 direction, Vector3 position, Quaternion rotation, float width, float height)
    {
        var inverse = Quaternion.Inverse(rotation);
        var (o, d) = (Vector3.Transform(origin - position, inverse), Vector3.Transform(direction, inverse));
        if (d.Z <= 1e-5f || o.Z >= 0) return null;
        var p = o + d * (-o.Z / d.Z);
        var uv = new Vector2(p.X / width + 0.5f, p.Y / height + 0.5f);
        return uv.X is >= 0 and <= 1 && uv.Y is >= 0 and <= 1 ? uv : null;
    }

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
        try
        {
            Close();
            if (_b is not null) _button?.Hide(_b);
        }
        catch { /* the scene is gone, and the quads with it */ }
    }

    /// <summary>A flat picture or colour in the world.</summary>
    private sealed class Quad
    {
        private object _object = null!, _transform = null!, _material = null!;
        private object? _texture;
        private bool _visible = true;
        private int _layer;
        private Vector4 _tint = Vector4.One;

        public Vector3 Position { get; private set; }
        public Quaternion Rotation { get; private set; } = Quaternion.Identity;
        public float Width { get; private set; }
        public float Height { get; private set; }

        /// <summary>Starts hidden. Later queues draw over earlier ones.</summary>
        public static Quad Create(Bindings b, string name, byte[]? image, int queue)
        {
            const int primitiveQuad = 5;
            var q = new Quad { _object = b.CreatePrimitive.Invoke(null, new[] { Enum.ToObject(b.PrimitiveType, primitiveQuad) })! };
            b.SetName.Invoke(q._object, new object[] { name });
            q._transform = b.GameObjectTransform.Invoke(q._object, null)!;
            // Nothing in the game should bump into it or grab it.
            if (b.GetComponent.Invoke(q._object, new[] { b.ColliderIl2CppType }) is { } collider)
                b.Destroy.Invoke(null, new[] { collider });
            var renderer = Bindings.As(b.GetComponent.Invoke(q._object, new[] { b.RendererIl2CppType })!, b.RendererType);
            q._material = b.NewMaterial.Invoke(new[] { b.FindShader() });
            b.SetRenderQueue.Invoke(q._material, new object[] { queue });
            b.SetMaterial.Invoke(renderer, new[] { q._material });
            if (image is not null) q.Show(b, image);
            q.Hide(b);
            return q;
        }

        public bool Alive(Bindings b) => !b.IsNull(_object);

        public void Show(Bindings b, byte[] image)
        {
            if (_texture is null)
            {
                const int rgba32 = 4;
                _texture = b.NewTexture.Invoke(new[] { 2, 2, Enum.ToObject(b.TextureFormat, rgba32), true });
                b.SetMainTexture.Invoke(_material, new[] { _texture });
            }
            b.LoadImage.Invoke(null, new[] { _texture, new Il2CppStructArray<byte>(image) });
        }

        public void Layer(Bindings b, int layer)
        {
            if (layer == _layer) return;
            b.SetLayer.Invoke(_object, new object[] { _layer = layer });
        }

        public void Tint(Bindings b, Vector4 c)
        {
            if (c == _tint) return;
            _tint = c;
            b.SetColor.Invoke(_material, new[] { b.NewColor.Invoke(new object[] { c.X, c.Y, c.Z, c.W }) });
        }

        public void Place(Bindings b, Vector3 position, Quaternion rotation, float width, float height)
        {
            if (!_visible) b.SetActive.Invoke(_object, new object[] { _visible = true });
            if (position == Position && rotation == Rotation && width == Width && height == Height) return;
            (Position, Rotation, Width, Height) = (position, rotation, width, height);
            b.SetPosition.Invoke(_transform, new[] { b.Vector(position) });
            b.SetRotation.Invoke(_transform, new[] { b.NewQuaternion.Invoke(new object[] { rotation.X, rotation.Y, rotation.Z, rotation.W }) });
            b.SetScale.Invoke(_transform, new[] { b.Vector(new(width, height, 1)) });
        }

        public void Hide(Bindings b)
        {
            if (!_visible || !Alive(b)) return;
            b.SetActive.Invoke(_object, new object[] { _visible = false });
        }

        public Vector2? Hit(Vector3 origin, Vector3 direction) => HitQuad(origin, direction, Position, Rotation, Width, Height);
    }

    /// <summary>
    /// Every game and engine member the panel uses, looked up once. A missing
    /// one is listed in <see cref="Missing"/> and turns the feature off, so a
    /// different game version can't half-work.
    /// </summary>
    internal class Bindings
    {
        private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        private readonly Func<string, Type?> _resolve;
        private object? _playerIl2Cpp, _rendererIl2Cpp, _meshIl2Cpp, _colliderIl2Cpp, _shader;

        public List<string> Missing { get; } = new();

        // Game
        public readonly Type PlayerType, PlaybackType;
        public readonly MethodInfo GetVideoUrl, SetVideoUrl, Controls, UnityPlayer, Gadget, GetPlayback, SetPlayback, GetFrame, SetFrame, PhotonView, IsMine;
        public readonly MethodInfo LocalPlayer, HeadPosition, LeftHand, RightHand, HandClosed, HandHolding, HandAim, Vibrate;
        public readonly MethodInfo RequestUri, UriHost, UriScheme, UriPort, TrustedHost;
        private readonly MethodInfo _readToken, _tokenBytes, _tokenLength, _clearToken;
        // Engine
        public readonly Type RendererType, MeshType, ColliderType, PrimitiveType, TextureFormat;
        public readonly MethodInfo Time, MainCamera, AllCameras, TargetTexture, ScreenRay, MousePosition, MouseDown, VrActive, RayOrigin, RayDirection;
        public readonly MethodInfo FindObjects, Destroy, SetName, ComponentGameObject, ComponentTransform, GameObjectTransform;
        public readonly MethodInfo CreatePrimitive, GetComponent, ChildComponents, SetActive, GetLayer, SetLayer;
        public readonly MethodInfo GetPosition, SetPosition, GetRotation, SetRotation, SetScale;
        public readonly MethodInfo RendererBounds, SetMaterial, BoundsCenter, BoundsExtents;
        public readonly MethodInfo SetMainTexture, SetColor, SetRenderQueue, ShaderFind, LoadImage;
        public readonly MethodInfo FrameRate, FrameCount, Frame;
        public readonly ConstructorInfo NewVector, NewQuaternion, NewColor, NewMaterial, NewTexture;
        private readonly MethodInfo _objectEquals;
        private readonly FieldInfo _x, _y, _z, _qx, _qy, _qz, _qw;

        public Bindings(Func<string, Type?> resolve)
        {
            _resolve = resolve;
            PlayerType = T("RecRoom.Core.Creation.Videos.RemoteVideoPlayer");
            GetVideoUrl = M(PlayerType, "get_VideoUrl");
            SetVideoUrl = M(PlayerType, "NHHEKBGEELF", "String");
            Controls = M(PlayerType, "get_PlaybackControls");
            UnityPlayer = M(PlayerType, "get_videoPlayer");
            Gadget = M(PlayerType, "get_tool");
            var controls = T("LHNJINFGOLP");
            GetPlayback = M(controls, "IEKHGOCCPML");
            GetFrame = M(controls, "CCPLFLAHGLD");
            PhotonView = M(PlayerType, "get_photonView");
            IsMine = M(ReturnType(PhotonView), "get_IsMine");
            SetPlayback = M(controls, "EDEINENFBMK", "PKOLFMHDHOO");
            SetFrame = M(controls, "HMLNEHJKGKG", "Int32");
            PlaybackType = ParameterType(SetPlayback);

            var player = T("Player");
            LocalPlayer = M(player, "get_LocalPlayer");
            HeadPosition = M(player, "get_CurrentHeadPosition");
            LeftHand = M(player, "get_LeftHand");
            RightHand = M(player, "get_RightHand");
            var hand = T("PlayerHand");
            HandClosed = M(hand, "get_IsClosed");
            HandHolding = M(hand, "get_IsHoldingTool");
            HandAim = M(hand, "get_menuRaycastOrigin");
            Vibrate = M(hand, "Vibrate", "Int32", "Single");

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
            var camera = T("UnityEngine.Camera");
            MainCamera = M(camera, "get_main");
            AllCameras = M(camera, "get_allCameras");
            TargetTexture = M(camera, "get_targetTexture");
            ScreenRay = M(camera, "ScreenPointToRay", "Vector3");
            var input = T("UnityEngine.Input");
            MousePosition = M(input, "get_mousePosition");
            MouseDown = M(input, "GetMouseButtonDown", "Int32");
            VrActive = M(T("UnityEngine.XR.XRSettings"), "get_isDeviceActive");
            var ray = T("UnityEngine.Ray");
            RayOrigin = M(ray, "get_origin");
            RayDirection = M(ray, "get_direction");

            var unityObject = T("UnityEngine.Object");
            FindObjects = M(unityObject, "FindObjectsOfType", "Type");
            Destroy = M(unityObject, "Destroy", "Object");
            SetName = M(unityObject, "set_name", "String");
            _objectEquals = M(unityObject, "op_Equality", "Object", "Object");
            var component = T("UnityEngine.Component");
            ComponentGameObject = M(component, "get_gameObject");
            ComponentTransform = M(component, "get_transform");
            var gameObject = T("UnityEngine.GameObject");
            PrimitiveType = T("UnityEngine.PrimitiveType");
            CreatePrimitive = M(gameObject, "CreatePrimitive", "PrimitiveType");
            GetComponent = M(gameObject, "GetComponent", "Type");
            ChildComponents = M(gameObject, "GetComponentsInChildren", "Type");
            GameObjectTransform = M(gameObject, "get_transform");
            SetActive = M(gameObject, "SetActive", "Boolean");
            GetLayer = M(gameObject, "get_layer");
            SetLayer = M(gameObject, "set_layer", "Int32");
            var transform = T("UnityEngine.Transform");
            GetPosition = M(transform, "get_position");
            SetPosition = M(transform, "set_position", "Vector3");
            GetRotation = M(transform, "get_rotation");
            SetRotation = M(transform, "set_rotation", "Quaternion");
            SetScale = M(transform, "set_localScale", "Vector3");
            RendererType = T("UnityEngine.Renderer");
            MeshType = T("UnityEngine.MeshRenderer");
            ColliderType = T("UnityEngine.Collider");
            RendererBounds = M(RendererType, "get_bounds");
            SetMaterial = M(RendererType, "set_material", "Material");
            var bounds = T("UnityEngine.Bounds");
            BoundsCenter = M(bounds, "get_center");
            BoundsExtents = M(bounds, "get_extents");

            var material = T("UnityEngine.Material");
            NewMaterial = C(material, "Shader");
            SetMainTexture = M(material, "set_mainTexture", "Texture");
            SetColor = M(material, "set_color", "Color");
            SetRenderQueue = M(material, "set_renderQueue", "Int32");
            ShaderFind = M(T("UnityEngine.Shader"), "Find", "String");
            TextureFormat = T("UnityEngine.TextureFormat");
            NewTexture = C(T("UnityEngine.Texture2D"), "Int32", "Int32", "TextureFormat", "Boolean");
            LoadImage = M(T("UnityEngine.ImageConversion"), "LoadImage", "Texture2D", "Il2CppStructArray`1");
            var video = T("UnityEngine.Video.VideoPlayer");
            FrameRate = M(video, "get_frameRate");
            FrameCount = M(video, "get_frameCount");
            Frame = M(video, "get_frame");

            var vector = T("UnityEngine.Vector3");
            NewVector = C(vector, "Single", "Single", "Single");
            (_x, _y, _z) = (F(vector, "x"), F(vector, "y"), F(vector, "z"));
            var quaternion = T("UnityEngine.Quaternion");
            NewQuaternion = C(quaternion, "Single", "Single", "Single", "Single");
            (_qx, _qy, _qz, _qw) = (F(quaternion, "x"), F(quaternion, "y"), F(quaternion, "z"), F(quaternion, "w"));
            NewColor = C(T("UnityEngine.Color"), "Single", "Single", "Single", "Single");
        }

        public object PlayerIl2CppType => _playerIl2Cpp ??= Il2CppTypeOf(PlayerType);
        public object RendererIl2CppType => _rendererIl2Cpp ??= Il2CppTypeOf(RendererType);
        public object MeshIl2CppType => _meshIl2Cpp ??= Il2CppTypeOf(MeshType);
        public object ColliderIl2CppType => _colliderIl2Cpp ??= Il2CppTypeOf(ColliderType);

        public object Vector(Vector3 v) => NewVector.Invoke(new object[] { v.X, v.Y, v.Z });
        public Vector3 Read(object v) => new((float)_x.GetValue(v)!, (float)_y.GetValue(v)!, (float)_z.GetValue(v)!);
        public Vector3 Position(object transform) => Read(GetPosition.Invoke(transform, null)!);

        public Quaternion Rotation(object transform)
        {
            var q = GetRotation.Invoke(transform, null)!;
            return new((float)_qx.GetValue(q)!, (float)_qy.GetValue(q)!, (float)_qz.GetValue(q)!, (float)_qw.GetValue(q)!);
        }

        /// <summary>The signed-in player's token, or null when signed out.</summary>
        public string? SessionToken()
        {
            if (_readToken.Invoke(null, null) is not { } token) return null;
            try
            {
                // The buffer is pooled, so it can be longer than the token.
                if (_tokenBytes.Invoke(token, null) is not Il2CppStructArray<byte> buffer) return null;
                var bytes = new byte[Math.Clamp((int)_tokenLength.Invoke(token, null)!, 0, buffer.Length)];
                for (var i = 0; i < bytes.Length; i++) bytes[i] = buffer[i];
                return bytes.Length == 0 ? null : Encoding.UTF8.GetString(bytes);
            }
            finally { _clearToken.Invoke(token, null); }
        }

        /// <summary>Unity's own idea of null: also true once it's destroyed.</summary>
        public bool IsNull(object o) => _objectEquals.Invoke(null, new[] { o, null }) is true;

        /// <summary>The same object seen as a more specific wrapper type.</summary>
        public static object As(object o, Type type) =>
            type.IsInstanceOfType(o) ? o : Activator.CreateInstance(type, ((Il2CppObjectBase)o).Pointer)!;

        /// <summary>Unlit, see-through and drawn for both eyes; the first is
        /// in any build that uses sprites.</summary>
        public object FindShader()
        {
            if (_shader is not null && !IsNull(_shader)) return _shader;
            foreach (var name in new[] { "Sprites/Default", "UI/Default", "Unlit/Texture" })
                if (ShaderFind.Invoke(null, new object[] { name }) is { } shader && !IsNull(shader)) return _shader = shader;
            throw new InvalidOperationException("no usable shader in this build");
        }

        public static int Count(object? array) => array?.GetType().GetProperty("Length")?.GetValue(array) as int? ?? 0;

        public static object? Item(object? array, int i) =>
            array?.GetType().GetMethod("get_Item", new[] { typeof(int) })?.Invoke(array, new object[] { i });

        protected static object Il2CppTypeOf(Type type)
        {
            foreach (var m in typeof(Il2CppInterop.Runtime.Il2CppType).GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                var ps = m.GetParameters();
                if (m.Name != "From" || m.IsGenericMethodDefinition || ps.Length != 1 || ps[0].ParameterType != typeof(Type)) continue;
                if (m.Invoke(null, new object[] { type }) is { } found) return found;
            }
            throw new InvalidOperationException($"no il2cpp type for {type.Name}");
        }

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
