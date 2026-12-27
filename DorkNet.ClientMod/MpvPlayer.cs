// One video played by libmpv (mpv.io) into memory.
//
// mpv decodes and times the video and plays its sound straight to the Windows
// sound device; the picture comes out of its software renderer as plain
// pixels, which the caller copies into a texture. Nothing in here touches the
// game, so it can be tested without it. See MpvScreens for the game side.
//
// Threads: mpv has its own. We add two: one reads its events (which end up in
// the properties below), one draws. The public members are for one other
// thread, the game's main one, and never wait for mpv.
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DorkNet.ClientMod;

internal sealed unsafe class MpvPlayer : IDisposable
{
    // Rows of this alignment are what mpv draws fastest into.
    private const int Alignment = 64;
    private const double SeekTimeoutSeconds = 20;

    private static readonly object LibraryLock = new();
    private static IntPtr _library;

    private readonly Action<string> _log;
    private readonly string _url;
    private readonly IntPtr _mpv;
    private readonly IntPtr _render;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Native.UpdateCallback _onUpdate; // kept alive: mpv holds a pointer to it
    private readonly Thread _drawing, _events;
    private volatile bool _stopping;

    // Written by the event thread.
    private volatile bool _loaded, _ended, _buffering, _seeking;
    private volatile string? _error;
    private double _position, _duration, _containerRate, _measuredRate;
    private long _videoHeight;

    // The finished picture, shared between drawing and TakeFrame.
    private readonly object _frameLock = new();
    private IntPtr _frame;
    private int _frameWidth, _frameHeight;
    private bool _frameNew;

    // What was last asked for, so repeating it costs nothing.
    private bool _paused = true, _looping;
    private double _volume = -1, _seekTarget;
    private long _seekStarted;

    /// <summary>Loads the library once; later calls return at once.</summary>
    public static void LoadLibrary(string path)
    {
        lock (LibraryLock)
        {
            if (_library != IntPtr.Zero) return;
            var library = NativeLibrary.Load(path);
            NativeLibrary.SetDllImportResolver(typeof(MpvPlayer).Assembly,
                (name, _, _) => name == Native.Library ? library : IntPtr.Zero);
            var version = Native.mpv_client_api_version();
            if (version >> 16 != 2) throw new InvalidOperationException($"libmpv has interface {version >> 16}.{version & 0xFFFF}, 2.x is needed");
            _library = library;
        }
    }

    /// <summary>Starts loading, paused. <paramref name="log"/> may be called
    /// from any thread, and never gets to see the address.</summary>
    public MpvPlayer(string url, bool verifyTls, Action<string> log)
    {
        (_url, _log) = (url, log);
        _mpv = Native.mpv_create();
        if (_mpv == IntPtr.Zero) throw new InvalidOperationException("mpv didn't start");
        try
        {
            foreach (var (name, value) in new[]
                     {
                         ("profile", "sw-fast"), ("vo", "libmpv"), ("pause", "yes"),
                         // At the end: stay on the last picture, ready to jump back.
                         ("keep-open", "yes"), ("keep-open-pause", "no"),
                         // The graphics card decodes where it can; the picture
                         // comes back to memory because that's where we draw.
                         ("hwdec", "auto-copy"),
                         // Only the video we were given: no settings, scripts,
                         // helpers or neighbouring files from this computer,
                         // and nothing the file itself points at.
                         ("config", "no"), ("load-scripts", "no"), ("ytdl", "no"), ("autoload-files", "no"),
                         ("access-references", "no"), ("load-unsafe-playlists", "no"), ("audio-display", "no"),
                         ("terminal", "no"), ("osc", "no"), ("osd-level", "0"),
                         ("input-default-bindings", "no"), ("input-media-keys", "no"),
                         ("audio-client-name", "Rec Room video"), ("tls-verify", verifyTls ? "yes" : "no"),
                         ("cache", "yes"), ("demuxer-max-bytes", "128MiB"), ("demuxer-max-back-bytes", "32MiB"),
                         ("network-timeout", "60"),
                     })
                if (Native.mpv_set_option_string(_mpv, name, value) is < 0 and var code)
                    _log($"option {name}: {Native.Error(code)}");
            Check(Native.mpv_request_log_messages(_mpv, "warn"), "log");
            Check(Native.mpv_initialize(_mpv), "start");

            fixed (byte* api = "sw\0"u8.ToArray())
            {
                var create = stackalloc Native.RenderParam[2];
                create[0] = new(Native.RenderApiType, (IntPtr)api);
                create[1] = default;
                Check(Native.mpv_render_context_create(out _render, _mpv, create), "draw");
            }
        }
        catch
        {
            if (_render != IntPtr.Zero) Native.mpv_render_context_free(_render);
            Native.mpv_terminate_destroy(_mpv);
            throw;
        }

        foreach (var (name, format) in new[]
                 {
                     ("time-pos", Native.FormatDouble), ("duration", Native.FormatDouble),
                     ("container-fps", Native.FormatDouble), ("estimated-vf-fps", Native.FormatDouble),
                     ("dheight", Native.FormatInt64), ("eof-reached", Native.FormatFlag), ("paused-for-cache", Native.FormatFlag),
                 })
            Native.mpv_observe_property(_mpv, 0, name, format);

        _onUpdate = _ => _wake.Set();
        Native.mpv_render_context_set_update_callback(_render, _onUpdate, IntPtr.Zero);
        _drawing = new Thread(Draw) { IsBackground = true, Name = "DorkNet mpv picture" };
        _events = new Thread(ReadEvents) { IsBackground = true, Name = "DorkNet mpv events" };
        _drawing.Start();
        _events.Start();
        Command("loadfile", url);
    }

    /// <summary>The file is open, and its length and frame rate are known.</summary>
    public bool Loaded => _loaded;
    /// <summary>Why it can't be played, or null.</summary>
    public string? Error => _error;
    public bool Ended => _ended;
    public bool Buffering => _buffering;

    /// <summary>A seek is on its way; <see cref="Position"/> already says where to.</summary>
    public bool Seeking => _seeking && Environment.TickCount64 - _seekStarted < SeekTimeoutSeconds * 1000;
    public double Position => Seeking ? _seekTarget : Volatile.Read(ref _position);
    public double Duration => Volatile.Read(ref _duration);

    /// <summary>Pictures per second as the file states it, else as measured.</summary>
    public double FrameRate => Volatile.Read(ref _containerRate) is > 1 and < 1000 and var stated ? stated
        : Volatile.Read(ref _measuredRate) is > 1 and < 1000 and var measured ? measured : 24;

    public bool Paused
    {
        get => _paused;
        set
        {
            if (value == _paused) return;
            Command("set", "pause", (_paused = value) ? "yes" : "no");
        }
    }

    public bool Looping
    {
        get => _looping;
        set
        {
            if (value == _looping) return;
            Command("set", "loop-file", (_looping = value) ? "inf" : "no");
        }
    }

    /// <summary>How loud, as a factor of the samples (0 to 1).</summary>
    public double Volume
    {
        get => _volume;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (Math.Abs(value - _volume) < 0.002) return;
            _volume = value;
            // mpv's scale is cubic, to feel even on a slider.
            Command("set", "volume", FormattableString.Invariant($"{Math.Cbrt(value) * 100:0.00}"));
        }
    }

    public void Seek(double seconds)
    {
        _seekTarget = Math.Max(0, seconds);
        _seekStarted = Environment.TickCount64;
        _seeking = true;
        Command("seek", FormattableString.Invariant($"{_seekTarget:0.000}"), "absolute+exact");
    }

    public delegate void FrameReader(IntPtr pixels, int width, int height);

    /// <summary>Hands over the newest picture (RGBA, bottom row first, as
    /// textures want it) if there is one not seen yet.</summary>
    public bool TakeFrame(FrameReader read)
    {
        // Being written right now: there is another chance next game frame.
        if (!Monitor.TryEnter(_frameLock)) return false;
        try
        {
            if (!_frameNew || _frame == IntPtr.Zero) return false;
            _frameNew = false;
            read(_frame, _frameWidth, _frameHeight);
            return true;
        }
        finally { Monitor.Exit(_frameLock); }
    }

    /// <summary>Stops the sound and picture. Returns at once; mpv winds down
    /// in the background.</summary>
    public void Dispose()
    {
        if (_stopping) return;
        _stopping = true;
        _wake.Set();
        Native.mpv_wakeup(_mpv);
    }

    /// <summary>For tests: waits until everything is gone.</summary>
    internal bool Join(int milliseconds) => _events.Join(milliseconds);

    // ── Picture ───────────────────────────────────────────────────────────

    private void Draw()
    {
        IntPtr canvas = IntPtr.Zero;
        var (width, height) = (0, 0);
        // Once for the whole film: the stack isn't given back inside a loop.
        var size = stackalloc int[2];
        var target = stackalloc Native.RenderParam[5];
        nuint stride;
        fixed (byte* format = "rgb0\0"u8.ToArray())
        try
        {
            target[0] = new(Native.RenderSwSize, (IntPtr)size);
            target[1] = new(Native.RenderSwFormat, (IntPtr)format);
            target[2] = new(Native.RenderSwStride, (IntPtr)(&stride));
            target[4] = default;
            while (true)
            {
                _wake.WaitOne();
                if (_stopping) return;
                if ((Native.mpv_render_context_update(_render) & Native.UpdateFrame) == 0) continue;

                // The TV's screen is 16:9; mpv adds the black bars. No larger
                // than the video needs, as every pixel is copied twice.
                var wanted = Volatile.Read(ref _videoHeight) is > 0 and <= 720 ? 720 : 1080;
                if (wanted != height)
                {
                    (width, height) = (wanted * 16 / 9, wanted);
                    Free(ref canvas);
                    canvas = Allocate(width * height * 4);
                    (size[0], size[1], stride) = (width, height, (nuint)(width * 4));
                    target[3] = new(Native.RenderSwPointer, canvas);
                }

                // Returns when the picture is due.
                if (Native.mpv_render_context_render(_render, target) is < 0 and var code)
                {
                    _error ??= "drawing: " + Native.Error(code);
                    return;
                }
                Publish(canvas, width, height);
            }
        }
        catch (Exception ex) { _error ??= "drawing: " + ex.Message; }
        finally { Free(ref canvas); }
    }

    /// <summary>Turns the picture upside down (textures start at the bottom)
    /// and makes it opaque (mpv leaves the fourth byte unset).</summary>
    private void Publish(IntPtr canvas, int width, int height)
    {
        lock (_frameLock)
        {
            if (width != _frameWidth || height != _frameHeight)
            {
                Free(ref _frame);
                _frame = Allocate(width * height * 4);
                (_frameWidth, _frameHeight) = (width, height);
            }
            var opaque = new Vector<uint>(0xFF000000u);
            for (var y = 0; y < height; y++)
            {
                var from = new Span<uint>((uint*)canvas + (long)y * width, width);
                var to = new Span<uint>((uint*)_frame + (long)(height - 1 - y) * width, width);
                var x = 0;
                for (; x <= width - Vector<uint>.Count; x += Vector<uint>.Count)
                    (new Vector<uint>(from.Slice(x)) | opaque).CopyTo(to.Slice(x));
                for (; x < width; x++) to[x] = from[x] | 0xFF000000u;
            }
            _frameNew = true;
        }
    }

    private static IntPtr Allocate(int bytes) => (IntPtr)NativeMemory.AlignedAlloc((nuint)bytes, Alignment);

    private static void Free(ref IntPtr memory)
    {
        if (memory != IntPtr.Zero) NativeMemory.AlignedFree((void*)memory);
        memory = IntPtr.Zero;
    }

    // ── Events ────────────────────────────────────────────────────────────

    private void ReadEvents()
    {
        try
        {
            while (!_stopping) Handle(Native.mpv_wait_event(_mpv, 60));
        }
        catch (Exception ex) { _error ??= "events: " + ex.Message; }

        // The one place that takes mpv apart, in the order it asks for.
        while (!_stopping) Thread.Sleep(50);
        _wake.Set();
        _drawing.Join();
        Native.mpv_render_context_free(_render);
        Native.mpv_terminate_destroy(_mpv);
        lock (_frameLock)
        {
            _frameNew = false;
            Free(ref _frame);
        }
        GC.KeepAlive(_onUpdate);
    }

    private void Handle(Native.Event* e)
    {
        switch (e->Id)
        {
            case Native.EventLogMessage:
                var message = (Native.LogMessage*)e->Data;
                _log(Clean($"{Text(message->Prefix)}: {Text(message->Text).Trim()}"));
                break;
            case Native.EventFileLoaded:
                _loaded = true;
                break;
            case Native.EventEndFile:
                var end = (Native.EndFile*)e->Data;
                if (end->Reason == Native.EndFileError) _error ??= Clean(Native.Error(end->Error));
                break;
            case Native.EventPlaybackRestart:
                _seeking = false;
                break;
            case Native.EventCommandReply when e->Error < 0:
                _seeking = false;
                _log("command: " + Native.Error(e->Error));
                break;
            case Native.EventPropertyChange:
                var property = (Native.Property*)e->Data;
                if (property->Data == IntPtr.Zero || property->Format == 0) break;
                switch (Text(property->Name))
                {
                    case "time-pos": Volatile.Write(ref _position, *(double*)property->Data); break;
                    case "duration": Volatile.Write(ref _duration, *(double*)property->Data); break;
                    case "container-fps": Volatile.Write(ref _containerRate, *(double*)property->Data); break;
                    case "estimated-vf-fps": Volatile.Write(ref _measuredRate, *(double*)property->Data); break;
                    case "dheight": Volatile.Write(ref _videoHeight, *(long*)property->Data); break;
                    case "eof-reached": _ended = *(int*)property->Data != 0; break;
                    case "paused-for-cache": _buffering = *(int*)property->Data != 0; break;
                }
                break;
        }
    }

    /// <summary>The address opens the video for whoever has it, so it stays
    /// out of the log.</summary>
    private string Clean(string text) => text.Replace(_url, "<video>", StringComparison.OrdinalIgnoreCase);

    private static string Text(IntPtr utf8) => Marshal.PtrToStringUTF8(utf8) ?? "";

    private void Command(params string[] words)
    {
        if (_stopping) return;
        var pointers = new IntPtr[words.Length + 1];
        try
        {
            for (var i = 0; i < words.Length; i++) pointers[i] = Marshal.StringToCoTaskMemUTF8(words[i]);
            fixed (IntPtr* list = pointers)
                if (Native.mpv_command_async(_mpv, 0, list) is < 0 and var code) // copies its input
                    _log($"{words[0]}: {Native.Error(code)}");
        }
        finally
        {
            foreach (var p in pointers) Marshal.FreeCoTaskMem(p);
        }
    }

    private static void Check(int code, string what)
    {
        if (code < 0) throw new InvalidOperationException($"mpv couldn't {what}: {Native.Error(code)}");
    }

    /// <summary>The parts of client.h and render.h (interface 2.x) in use.</summary>
    private static class Native
    {
        public const string Library = "libmpv-2";
        private const CallingConvention C = CallingConvention.Cdecl;

        public const int FormatFlag = 3, FormatInt64 = 4, FormatDouble = 5;
        public const int EventLogMessage = 2, EventCommandReply = 5, EventEndFile = 7, EventFileLoaded = 8,
            EventPlaybackRestart = 21, EventPropertyChange = 22;
        public const int EndFileError = 4;
        public const int RenderApiType = 1, RenderSwSize = 17, RenderSwFormat = 18, RenderSwStride = 19, RenderSwPointer = 20;
        public const ulong UpdateFrame = 1;

        [StructLayout(LayoutKind.Sequential)]
        public struct Event { public int Id, Error; public ulong Reply; public IntPtr Data; }

        [StructLayout(LayoutKind.Sequential)]
        public struct Property { public IntPtr Name; public int Format; public IntPtr Data; }

        [StructLayout(LayoutKind.Sequential)]
        public struct LogMessage { public IntPtr Prefix, Level, Text; public int LogLevel; }

        [StructLayout(LayoutKind.Sequential)]
        public struct EndFile { public int Reason, Error; }

        [StructLayout(LayoutKind.Sequential)]
        public readonly struct RenderParam
        {
            public readonly int Type;
            public readonly IntPtr Data;
            public RenderParam(int type, IntPtr data) => (Type, Data) = (type, data);
        }

        [UnmanagedFunctionPointer(C)]
        public delegate void UpdateCallback(IntPtr context);

        [DllImport(Library, CallingConvention = C)] public static extern uint mpv_client_api_version();
        [DllImport(Library, CallingConvention = C)] public static extern IntPtr mpv_create();
        [DllImport(Library, CallingConvention = C)] public static extern int mpv_initialize(IntPtr mpv);
        [DllImport(Library, CallingConvention = C)] public static extern void mpv_terminate_destroy(IntPtr mpv);
        [DllImport(Library, CallingConvention = C)] private static extern IntPtr mpv_error_string(int code);
        [DllImport(Library, CallingConvention = C)] public static extern int mpv_set_option_string(IntPtr mpv,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
        [DllImport(Library, CallingConvention = C)] public static extern int mpv_request_log_messages(IntPtr mpv,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string level);
        [DllImport(Library, CallingConvention = C)] public static extern int mpv_observe_property(IntPtr mpv, ulong reply,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format);
        [DllImport(Library, CallingConvention = C)] public static extern int mpv_command_async(IntPtr mpv, ulong reply, IntPtr* words);
        [DllImport(Library, CallingConvention = C)] public static extern Event* mpv_wait_event(IntPtr mpv, double timeout);
        [DllImport(Library, CallingConvention = C)] public static extern void mpv_wakeup(IntPtr mpv);
        [DllImport(Library, CallingConvention = C)] public static extern int mpv_render_context_create(out IntPtr context, IntPtr mpv, RenderParam* parameters);
        [DllImport(Library, CallingConvention = C)] public static extern void mpv_render_context_set_update_callback(IntPtr context, UpdateCallback callback, IntPtr data);
        [DllImport(Library, CallingConvention = C)] public static extern ulong mpv_render_context_update(IntPtr context);
        [DllImport(Library, CallingConvention = C)] public static extern int mpv_render_context_render(IntPtr context, RenderParam* parameters);
        [DllImport(Library, CallingConvention = C)] public static extern void mpv_render_context_free(IntPtr context);

        public static string Error(int code) => Text(mpv_error_string(code));
    }
}
