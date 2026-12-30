using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace DorkNet.ClientMod;

/// <summary>What the video code expects of the PC mod around it.</summary>
internal static unsafe class Mod
{
    public static class Log
    {
        /// <summary>(level, text): 0 information, 1 warning.</summary>
        public static delegate* unmanaged<int, byte*, void> Write;

        public static void Msg(string text) => Send(0, text);
        public static void Warning(string text) => Send(1, text);

        private static void Send(int level, string text)
        {
            fixed (byte* bytes = Encoding.UTF8.GetBytes(text + "\0")) Write(level, bytes);
        }
    }

    /// <summary>From dorknet-quest.cfg.</summary>
    public static class Cfg
    {
        public static bool EnableTlsTrustBypass;
    }

    public static Type? ResolveType(string name) => Type.Find(name);
}

/// <summary>There is no yt-dlp here: YouTube videos play for players on PC.</summary>
internal static partial class YouTube
{
    public const string Unavailable = "This is a YouTube video. Those only play for players on PC.";
    public static bool Allowed;
    public static bool Here => false;
    public static Opened Look(string _) => new(null, Unavailable);
    public static void Forget(string _) { }
    public static Video? Known(string _) => null;
    public static void Search(string _, Action<IReadOnlyList<Video>?> done) => done(null);
    public static void Picture(string _, bool _1, Action<byte[]?> done) => done(null);
}

/// <summary>The PC mod takes the game's own icons; here they are drawn.</summary>
internal static class OldGameIcons
{
    public static byte[]? Cover(WatchUi _, string _1, int _2) => null;
}

/// <summary>Called by libdorknet.so on the game's main thread.
/// Nothing may be thrown into it.</summary>
internal static unsafe class Entry
{
    private static bool _off;
    private static int _mainThread;

    /// <param name="il2cpp">The game's library, as dlopen gave it.</param>
    /// <param name="mpv">Not 0: play videos with mpv.</param>
    /// <param name="trustAll">Not 0: don't check the server's certificate.</param>
    [UnmanagedCallersOnly(EntryPoint = "dorknet_mod_start")]
    private static void Start(IntPtr il2cpp, delegate* unmanaged<int, byte*, void> log, byte mpv, byte trustAll)
    {
        Mod.Log.Write = log;
        Mod.Cfg.EnableTlsTrustBypass = trustAll != 0;
        _mainThread = Environment.CurrentManagedThreadId;
        Run("starting", () =>
        {
            Il2Cpp.Load(il2cpp);
            if (mpv != 0) MpvSetup.Prepare();
        });
    }

    /// <summary>Every frame.</summary>
    [UnmanagedCallersOnly(EntryPoint = "dorknet_mod_frame")]
    private static void Frame() => Run("in a frame", static () =>
    {
        GameObject.Sweep();
        if (Plex.Ready() is { } b)
        {
            Web.Tick(Plex.Now(b));
            Plex.Tick();
            VideoWatchPage.Tick();
            VideoVolume.Tick();
            VideoRoom.Tick();
        }
        MpvScreens.Tick(); // a video that is on goes on without the rest
    });

    /// <summary>The game is about to send a BestHTTP.HTTPRequest.</summary>
    [UnmanagedCallersOnly(EntryPoint = "dorknet_mod_request")]
    private static void Request(IntPtr request)
    {
        // The game may send one from another thread, where we don't go.
        if (Environment.CurrentManagedThreadId == _mainThread) Run("reading a request", () => Plex.HttpSend_Prefix(GameObject.Of(request)!));
    }

    /// <summary>RRUI.PageWrapper.Initialize(contents, parent, route) is done.</summary>
    [UnmanagedCallersOnly(EntryPoint = "dorknet_mod_page")]
    private static void Page(IntPtr contents, IntPtr route) => Run("opening a page", () =>
    {
        if (GameObject.Of(contents) is { } page) VideoWatchPage.PageOpened_Postfix(page, GameObject.Of(route)!);
    });

    /// <summary>RemoteVideoPlayer.Awake() is done.</summary>
    [UnmanagedCallersOnly(EntryPoint = "dorknet_mod_player")]
    private static void Player(IntPtr player) => Run("adding a video player", () => Plex.PlayerAppeared_Postfix(GameObject.Of(player)!));

    /// <summary>RemoteVideoPlayer.&lt;OnVideoUrlChanged&gt;b__0(resolvedUrl)
    /// is about to run.</summary>
    [UnmanagedCallersOnly(EntryPoint = "dorknet_mod_address")]
    private static void Address(IntPtr closure, IntPtr address) => Run("reading a video's address", () =>
    {
        if (address != IntPtr.Zero) MpvScreens.Resolved_Prefix(GameObject.Of(closure)!, Il2Cpp.ReadString(address));
    });

    /// <summary>The coroutine that starts the game's own video player is about
    /// to go on. Not 0: it shall end instead.</summary>
    [UnmanagedCallersOnly(EntryPoint = "dorknet_mod_load")]
    private static byte Load(IntPtr coroutine)
    {
        var ours = false;
        Run("taking over a video player", () =>
        {
            var goesOn = true;
            ours = !MpvScreens.Load_Prefix(GameObject.Of(coroutine)!, ref goesOn);
        });
        return ours ? (byte)1 : (byte)0;
    }

    private static void Run(string doing, Action what)
    {
        if (_off) return;
        try { what(); }
        catch (Exception ex)
        {
            _off = true;
            Mod.Log.Warning($"[video] off after an error {doing}: {ex.GetType().Name}: {(ex.InnerException ?? ex).Message}");
        }
    }
}
