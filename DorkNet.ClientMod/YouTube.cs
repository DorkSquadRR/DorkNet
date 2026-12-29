// Finds YouTube videos and where they can be played from, with yt-dlp
// (github.com/yt-dlp/yt-dlp), a program of its own in UserData/yt-dlp.
//
// The room shares only which video is on (YouTubeVideo.IdOf); each player's PC
// gets it from YouTube itself. It has to: YouTube's addresses work only for
// whoever asked for them. mpv plays them, see MpvScreens.
//
// YouTube asks its website's visitors to solve a puzzle in JavaScript, which
// yt-dlp does with QuickJS (qjs.exe, next to it) in about ten seconds. One of
// YouTube's own apps isn't asked, so we try as that one first; that takes
// three. What it can't open gets the long way.
//
// YouTube changes often, and a yt-dlp of a few months ago stops working. So it
// updates itself (its own -U: the project's releases, checked against their
// published hash), at most once a day and only when someone uses it.
//
// Everything public is for the game's main thread and returns at once.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DorkNet.ClientMod;

internal static partial class YouTube
{
    private const int MaxResults = 16, MaxAbout = 600;
    private const int SearchSeconds = 30, QuickSeconds = 20, LongSeconds = 60, UpdateSeconds = 180;
    private const int MostAsked = 5;           // for one video, until all of it is on offer
    private const int KeepMinutes = 180;       // an address; YouTube's last six hours
    private const int KeepProblemSeconds = 300; // then it may work again
    private static readonly TimeSpan UpdateEvery = TimeSpan.FromDays(1), UpdateAgain = TimeSpan.FromHours(1);

    /// <summary>1080p at most, the size of the screen we draw. H.264 and
    /// stereo first: every graphics card decodes that.</summary>
    private const string Formats = "bv*[height<=1080][protocol=https]+ba[protocol=https]/b[height<=1080][protocol=https]/b";
    private const string Best = "res:1080,vcodec:h264,channels:2,acodec:m4a";

    /// <summary>What to say where it doesn't play.</summary>
    public const string Unavailable = "This is a YouTube video. Your mod can't play those.";

    private static string? _folder;
    private static HttpClient? _http;
    private static HttpClient Http => _http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

    // Four programs at a time; the update waits for them and they for it.
    private const int Most = 4;
    private static readonly SemaphoreSlim Running = new(Most, Most), Updating = new(1, 1);

    /// <summary>What we know about a video's address, or are finding out:
    /// everyone who asks meanwhile waits for the same answer.</summary>
    private sealed record Kept(Opened What, long Until, Task<Opened> Finding);
    private static readonly Dictionary<string, Kept> Addresses = new(); // used under its own lock
    private static readonly ConcurrentDictionary<string, Video> Videos = new();
    private static readonly Opened Asking = new(null, null);

    /// <summary>Whether the server lets room owners play them.</summary>
    public static bool Allowed;

    /// <summary>Whether they play here.</summary>
    public static bool Here => _folder is not null && Allowed;

    /// <summary>Uses the programs in a folder, if they are there.</summary>
    public static bool Prepare(string folder)
    {
        if (!File.Exists(Path.Combine(folder, "yt-dlp.exe")))
        {
            Mod.Log.Msg("[youtube] yt-dlp isn't installed; no YouTube videos");
            return false;
        }
        _folder = folder;
        return true;
    }

    public static Video? Known(string id) => Videos.GetValueOrDefault(id);

    /// <summary>Where to play a video from. Begins to find out the first time;
    /// ask again until it says.</summary>
    public static Opened Look(string id)
    {
        return _folder is null ? new(null, Unavailable) : Keep(id, evenAfterProblem: false).What;
    }

    private static Kept Keep(string id, bool evenAfterProblem)
    {
        lock (Addresses)
        {
            if (Addresses.TryGetValue(id, out var kept) && Environment.TickCount64 < kept.Until
                && !(evenAfterProblem && kept.What.Problem is not null)) return kept;
            // It can't be done before we have noted it: that needs the lock too.
            return Addresses[id] = new(Asking, long.MaxValue, Task.Run(() => FindOutAsync(id)));
        }
    }

    private static async Task<Opened> FindOutAsync(string id)
    {
        Opened found;
        try { found = await OpenAsync(id).ConfigureAwait(false); }
        catch (Exception ex)
        {
            Mod.Log.Warning($"[youtube] {ex.GetType().Name}: {ex.Message}");
            found = new(null, "yt-dlp didn't run on this PC.");
        }
        lock (Addresses)
            Addresses[id] = new(found, Environment.TickCount64 + (found.Stream is null ? KeepProblemSeconds * 1000L : KeepMinutes * 60_000L), Task.FromResult(found));
        return found;
    }

    /// <summary>The address stopped working: next time a new one.</summary>
    public static void Forget(string id)
    {
        lock (Addresses)
            if (Addresses.TryGetValue(id, out var kept) && kept.What.Stream is not null) Addresses.Remove(id);
    }

    /// <summary>Looks for videos, or for the one an address leads to. Null
    /// when that didn't work. An earlier search still gets its answer: stopped,
    /// its program would leave its unpacked files behind.</summary>
    public static void Search(string words, Action<IReadOnlyList<Video>?> done)
    {
        Task.Run(async () =>
        {
            IReadOnlyList<Video>? found = null;
            try
            {
                if (IdIn(words) is { } id)
                {
                    var problem = Known(id) is null ? (await Keep(id, evenAfterProblem: true).Finding.ConfigureAwait(false)).Problem : null;
                    found = new[] { Known(id) ?? new Video(id, problem ?? "", "", 0) };
                }
                else
                {
                    var (_, output, problem) = await RunAsync(SearchSeconds, "--flat-playlist", "-O", "%(.{id,title,channel,duration,live_status})j",
                        $"ytsearch{MaxResults}:{words}").ConfigureAwait(false);
                    var videos = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Read).OfType<Video>().ToList();
                    foreach (var video in videos) Videos.TryAdd(video.Id, video);
                    // Nothing found is no problem to yt-dlp.
                    if (videos.Count > 0 || problem.Length == 0) found = videos;
                    else Mod.Log.Warning("[youtube] search: " + problem);
                }
            }
            catch (Exception ex) { Mod.Log.Warning($"[youtube] search: {ex.GetType().Name}: {ex.Message}"); }
            Plex.Later(() => done(found));
            await UpdateAsync(UpdateEvery).ConfigureAwait(false);
        });
    }

    /// <summary>A video's picture as a JPEG, 16:9; null when there is none.</summary>
    public static void Picture(string id, bool large, Action<byte[]?> done)
    {
        Task.Run(async () =>
        {
            byte[]? picture = null;
            // Old videos don't have the large one.
            foreach (var size in large ? new[] { "hq720", "mqdefault" } : new[] { "mqdefault" })
                try
                {
                    picture = await Http.GetByteArrayAsync($"https://i.ytimg.com/vi/{id}/{size}.jpg").ConfigureAwait(false);
                    break;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { /* the next size */ }
            Plex.Later(() => done(picture));
        });
    }

    // ── yt-dlp ────────────────────────────────────────────────────────────

    private static async Task<Opened> OpenAsync(string id)
    {
        var watch = Stopwatch.StartNew();
        for (var asked = 1; ; asked++)
        {
            var found = await FindAsync(id).ConfigureAwait(false);
            if (found.Stream is { } stream && !await WholeAsync(stream).ConfigureAwait(false))
            {
                Mod.Log.Msg($"[youtube] only the start of a video was on offer, after {watch.Elapsed.TotalSeconds:0.0} s; asking again");
                if (asked < MostAsked) continue;
                found = new(null, "YouTube isn't sending all of this video for now. Try again later.");
            }
            Mod.Log.Msg($"[youtube] {(found.Stream is null ? "can't play a video" : "found a video")} after {watch.Elapsed.TotalSeconds:0.0} s");
            _ = UpdateAsync(UpdateEvery);
            return found;
        }
    }

    /// <summary>Whether YouTube really sends it all. Up to one answer in four
    /// has addresses that work for the first part of the file only: no sound,
    /// and a picture that stops after a minute. The end of the file tells, and
    /// the next answer is most likely a good one (tried 2026-12-29).</summary>
    private static async Task<bool> WholeAsync(Stream stream)
    {
        var answers = await Task.WhenAll(new[] { stream.Address, stream.Sound }.OfType<string>().Select(EndAsync)).ConfigureAwait(false);
        return answers.All(whole => whole);

        async Task<bool> EndAsync(string address)
        {
            if (Length.Match(address) is not { Success: true } length) return true; // no way to tell
            var size = long.Parse(length.Groups[1].Value, CultureInfo.InvariantCulture);
            using var ask = new HttpRequestMessage(HttpMethod.Get, address);
            ask.Headers.Range = new(Math.Max(0, size - 1000), size - 1);
            if (stream.Agent is not null) ask.Headers.TryAddWithoutValidation("User-Agent", stream.Agent);
            try
            {
                using var answer = await Http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                return answer.StatusCode != HttpStatusCode.Forbidden;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return true; } // the player will find out
        }
    }

    private static readonly Regex Length = new("[?&]clen=([0-9]{1,15})(?:&|$)", RegexOptions.CultureInvariant);

    private static async Task<Opened> FindAsync(string id)
    {
        var (found, problem) = await AskAsync(id, quick: true).ConfigureAwait(false);
        if (found is null && Explain(problem) is not { Final: true })
            (found, problem) = await AskAsync(id, quick: false).ConfigureAwait(false);
        if (found is null && Explain(problem) is null)
        {
            Mod.Log.Warning("[youtube] " + problem);
            // Nothing we know of, so maybe YouTube has changed.
            if (await UpdateAsync(UpdateAgain).ConfigureAwait(false)) (found, problem) = await AskAsync(id, quick: false).ConfigureAwait(false);
        }
        return found ?? new(null, Explain(problem)?.Text ?? "YouTube didn't hand over this video.");
    }

    private static async Task<(Opened? Found, string Problem)> AskAsync(string id, bool quick)
    {
        var how = quick ? "youtube:player_client=visionos;skip=hls,dash,translated_subs" : "youtube:skip=dash,translated_subs";
        var (_, output, problem) = await RunAsync(quick ? QuickSeconds : LongSeconds, "--extractor-args", how, "-f", Formats, "-S", Best,
            "-O", "%(.{id,title,channel,duration,live_status,description,url,http_headers,requested_formats})j",
            "https://www.youtube.com/watch?v=" + id).ConfigureAwait(false);
        return output.Trim() is { Length: > 0 } json ? (Read(id, json), "") : (null, problem.Length > 0 ? problem : "no answer");
    }

    private static Opened Read(string id, string json)
    {
        using var document = JsonDocument.Parse(json.Split('\n')[0]);
        var video = document.RootElement;
        var about = Text(video, "description");
        if (about.Length > MaxAbout) about = about[..(char.IsHighSurrogate(about[MaxAbout - 1]) ? MaxAbout - 1 : MaxAbout)].TrimEnd() + "…";
        Videos[id] = new Video(id, Text(video, "title"), Text(video, "channel"), Seconds(video), about);
        if (!Finished(video)) return new(null, "Livestreams can't be watched together.");
        var parts = video.TryGetProperty("requested_formats", out var both) && both.ValueKind == JsonValueKind.Array
            ? both.EnumerateArray().ToList() : new List<JsonElement> { video };
        string? Of(int part) => part < parts.Count && Text(parts[part], "url") is var url
            && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? url : null;
        if (Of(0) is not { } address || parts.Count > 1 && Of(1) is null) return new(null, "YouTube didn't hand over this video.");
        var agent = parts[0].TryGetProperty("http_headers", out var headers) && headers.ValueKind == JsonValueKind.Object ? Text(headers, "User-Agent") : "";
        return new(new Stream(address, Of(1), agent.Length > 0 ? agent : null), null);
    }

    /// <summary>One search result; null for what we can't play.</summary>
    private static Video? Read(string line)
    {
        using var document = JsonDocument.Parse(line);
        var video = document.RootElement;
        return Text(video, "id") is var id && IdIn("youtu.be/" + id) == id && Finished(video) && Seconds(video) > 0
            ? new Video(id, Text(video, "title"), Text(video, "channel"), Seconds(video)) : null;
    }

    private static string Text(JsonElement of, string name) =>
        of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private static double Seconds(JsonElement video) =>
        video.TryGetProperty("duration", out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;

    private static bool Finished(JsonElement video) => Text(video, "live_status") is not ("is_live" or "is_upcoming" or "post_live");

    /// <summary>yt-dlp's reasons in our words; null for others. After a final
    /// one there's no point in asking another way.</summary>
    internal static (string Text, bool Final)? Explain(string problem)
    {
        bool Says(params string[] words) => words.Any(w => problem.Contains(w, StringComparison.OrdinalIgnoreCase));
        return Says("private video", "video is private") ? ("This video is private.", true)
            : Says("live event will begin", "premieres in", "premiere will begin") ? ("This video hasn't started yet.", true)
            : Says("members-only", "join this channel", "available to this channel's members") ? ("This video is for the channel's members only.", true)
            : Says("confirm your age", "age-restricted", "inappropriate for some users") ? ("This video has an age limit, so it can't be played here.", false)
            : Says("in your country", "in your location") ? ("This video isn't available in your country.", false)
            : Says("not a bot", "too many requests", "HTTP Error 429") ? ("YouTube is turning this PC away for now. Try again later.", false)
            : Says("has been removed", "no longer available", "account associated with this video", "is unavailable", "is not available", "video unavailable") ? ("This video isn't available.", false)
            : Says("getaddrinfo", "timed out", "unable to connect", "connection refused", "no answer") ? ("YouTube can't be reached from this PC.", false)
            : null;
    }

    /// <summary>Updates yt-dlp unless that was tried a short while ago; true
    /// when it's a newer one now.</summary>
    private static async Task<bool> UpdateAsync(TimeSpan every)
    {
        if (!await Updating.WaitAsync(0).ConfigureAwait(false)) return false;
        var taken = 0;
        try
        {
            var (program, tried) = (Path.Combine(_folder!, "yt-dlp.exe"), Path.Combine(_folder!, "last-update-check"));
            if (File.Exists(tried) && DateTime.UtcNow - File.GetLastWriteTimeUtc(tried) < every) return false;
            for (; taken < Most; taken++) await Running.WaitAsync().ConfigureAwait(false);
            await File.WriteAllTextAsync(tried, "").ConfigureAwait(false);
            File.SetLastWriteTimeUtc(tried, DateTime.UtcNow);
            var before = File.GetLastWriteTimeUtc(program);
            var (_, output, problem) = await StartAsync(UpdateSeconds, new[] { "--ignore-config", "-U" }).ConfigureAwait(false);
            var said = (problem.Length > 0 ? problem : output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            Mod.Log.Msg("[youtube] update: " + (said ?? "no answer"));
            return File.GetLastWriteTimeUtc(program) != before;
        }
        catch (Exception ex)
        {
            Mod.Log.Warning($"[youtube] update: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
        finally
        {
            if (taken > 0) Running.Release(taken);
            Updating.Release();
        }
    }

    private static async Task<(int Code, string Output, string Problem)> RunAsync(int seconds, params string[] arguments)
    {
        await Running.WaitAsync().ConfigureAwait(false);
        try
        {
            return await StartAsync(seconds, new[]
            {
                // Nothing from the user's own yt-dlp, if they have one.
                "--ignore-config", "--no-plugin-dirs", "--no-playlist", "--no-warnings", "--no-progress",
                "--cache-dir", Path.Combine(_folder!, "cache"),
                "--no-js-runtimes", "--js-runtimes", "quickjs:" + Path.Combine(_folder!, "qjs.exe"),
            }.Concat(arguments)).ConfigureAwait(false);
        }
        finally { Running.Release(); }
    }

    private static async Task<(int Code, string Output, string Problem)> StartAsync(int seconds, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(_folder!, "yt-dlp.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _folder,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var program = Process.Start(start) ?? throw new InvalidOperationException("yt-dlp didn't start");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try
        {
            program.StandardInput.Close(); // it has no questions to ask
            var (output, problem) = (program.StandardOutput.ReadToEndAsync(), program.StandardError.ReadToEndAsync());
            await program.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            return (program.ExitCode, await output.ConfigureAwait(false), (await problem.ConfigureAwait(false)).Trim());
        }
        catch (OperationCanceledException)
        {
            program.Kill(entireProcessTree: true);
            return (-1, "", "timed out");
        }
    }
}
