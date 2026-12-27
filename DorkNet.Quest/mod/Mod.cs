using System;
using System.Runtime.InteropServices;
using System.Text;

namespace DorkNet.ClientMod;

/// <summary>What the video code expects of the PC mod around it.</summary>
internal static unsafe class Mod
{
    public static class Cfg
    {
        /// <summary>The PC mod's older panel by the screen; the watch has it all.</summary>
        public static readonly bool PlexPanel = false;
    }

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

    public static Type? ResolveType(string name) => Type.Find(name);
}

/// <summary>There is no mpv here: videos play in the game's own player.</summary>
internal static class MpvScreens
{
    public static bool ShowStats;
    public static string? StateOf(object _) => null;
    public static (double Position, double Duration, double Rate)? Playing(object _) => null;
}

/// <summary>Called by libdorknet.so on the game's main thread.
/// Nothing may be thrown into it.</summary>
internal static unsafe class Entry
{
    private static bool _off;
    private static int _mainThread;

    /// <param name="il2cpp">The game's library, as dlopen gave it.</param>
    [UnmanagedCallersOnly(EntryPoint = "dorknet_mod_start")]
    private static void Start(IntPtr il2cpp, delegate* unmanaged<int, byte*, void> log)
    {
        Mod.Log.Write = log;
        _mainThread = Environment.CurrentManagedThreadId;
        Run("starting", () => Il2Cpp.Load(il2cpp));
    }

    /// <summary>Every frame.</summary>
    [UnmanagedCallersOnly(EntryPoint = "dorknet_mod_frame")]
    private static void Frame() => Run("in a frame", static () =>
    {
        GameObject.Sweep();
        if (PlexPanel.Ready() is not { } b) return;
        Web.Tick(PlexPanel.Now(b));
        PlexPanel.Tick();
        VideoWatchPage.Tick();
        VideoRoom.Tick();
    });

    /// <summary>The game is about to send a BestHTTP.HTTPRequest.</summary>
    [UnmanagedCallersOnly(EntryPoint = "dorknet_mod_request")]
    private static void Request(IntPtr request)
    {
        // The game may send one from another thread, where we don't go.
        if (Environment.CurrentManagedThreadId == _mainThread) Run("reading a request", () => PlexPanel.HttpSend_Prefix(GameObject.Of(request)!));
    }

    /// <summary>RRUI.PageWrapper.Initialize(contents, parent, route) is done.</summary>
    [UnmanagedCallersOnly(EntryPoint = "dorknet_mod_page")]
    private static void Page(IntPtr contents, IntPtr route) => Run("opening a page", () =>
    {
        if (GameObject.Of(contents) is { } page) VideoWatchPage.PageOpened_Postfix(page, GameObject.Of(route)!);
    });

    /// <summary>RemoteVideoPlayer.Awake() is done.</summary>
    [UnmanagedCallersOnly(EntryPoint = "dorknet_mod_player")]
    private static void Player(IntPtr player) => Run("adding a video player", () => PlexPanel.PlayerAppeared_Postfix(GameObject.Of(player)!));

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
