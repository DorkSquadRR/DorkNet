// What the PC and the Quest build both know about YouTube videos: how they are
// named. Playing and searching them takes yt-dlp and mpv, see YouTube.cs.
using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace DorkNet.ClientMod;

internal static partial class YouTube
{
    /// <summary>A video as far as it's known; Seconds is 0 and the texts are
    /// empty where it isn't.</summary>
    public sealed record Video(string Id, string Title, string Channel, double Seconds, string About = "");

    /// <summary>What it takes to play one, or why it can't be. Both null while
    /// that's being found out.</summary>
    public sealed record Opened(Stream? Stream, string? Problem);

    /// <param name="Sound">A file of its own, or null when the video has it.</param>
    /// <param name="Agent">The browser to ask as.</param>
    public sealed record Stream(string Address, string? Sound, string? Agent);

    private const string Id = "[A-Za-z0-9_-]{10}[AEIMQUYcgkosw048]"; // 64 bits
    private static readonly Regex Link = new($@"^youtube/({Id})-[0-9]{{1,18}}-[0-9a-f]{{8,64}}\.mp4\z", RegexOptions.CultureInvariant);
    private static readonly Regex Address = new(
        $@"^(?:https?://)?(?:(?:www\.|m\.|music\.)?youtube(?:-nocookie)?\.com/(?:watch\?(?:[^#\s]*&)?v=|shorts/|live/|embed/|v/)|youtu\.be/)({Id})(?![A-Za-z0-9_-])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>The video a player's "Video Url" from our server stands for.
    /// Anyone who may edit the gadget can set that, so nothing but an id is
    /// ever taken from it.</summary>
    public static string? IdOf(string? videoUrl) => videoUrl is not null && Link.Match(videoUrl) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>The video an address someone typed or pasted leads to.</summary>
    public static string? IdIn(string text) => Address.Match(text.Trim()) is { Success: true } m
        // The rest of the pattern may be in capitals, an id not in others.
        && Regex.IsMatch(m.Groups[1].Value, $"^{Id}\\z", RegexOptions.CultureInvariant) ? m.Groups[1].Value : null;
}
