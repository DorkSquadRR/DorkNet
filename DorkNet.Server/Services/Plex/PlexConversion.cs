namespace DorkNet.Server.Services.Plex;

/// <summary>
/// A title Plex converts while it is being watched, presented to the game as
/// an ordinary MP4 of a known size that can be read from any byte.
///
/// The client opens "Video Url" with Media Foundation's source reader, which
/// rejects HLS outright, and it keeps a room in sync by frame number, so it
/// needs a real length and working seeks. Both are fixed before anything is
/// converted: the file is a header, then one fragment per part of the title,
/// each padded to the same size, then an index. A byte range therefore maps
/// to a part, and only that part is fetched from Plex.
///
/// <code>
/// [ftyp moov free sidx] [moof mdat free…] [moof mdat free…] … [free] [mfra]
///  first part's codecs   ← FragmentSize →                      known up front
/// </code>
///
/// Everyone watching the title shares one instance, so also one encoder.
/// </summary>
public sealed class PlexConversion
{
    // Long enough that the padding (sized for the encoder's worst case) stays
    // small next to the picture data, short enough to start quickly.
    private static readonly TimeSpan PartLength = TimeSpan.FromSeconds(9.5);
    // Readers fetch whole pages and look just before the place they want.
    // This much of every part, and of the end, is always filler, so those
    // reads never convert a part nobody is watching.
    private const int Filler = 128 * 1024;
    private const int MoovSpace = 4096;
    // Every viewer opens the file at the start before jumping to where the
    // room is. Keeping the start means a late joiner doesn't drag the shared
    // encoder back there.
    private const int KeptParts = 3;
    private const int RecentParts = 8;

    private readonly PlexService _plex;
    private readonly long _ratingKey;
    private readonly int _kbps;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _encoder = new(1);
    private readonly Lock _lock = new();
    private readonly Dictionary<int, Task<byte[]>> _parts = [];
    private readonly LinkedList<int> _recent = [];

    private PlexHlsSession? _session;
    private long _lastUsed = Environment.TickCount64;

    // The layout, fixed once by PrepareAsync.
    private readonly List<(int First, int Count)> _segments = [];
    private readonly List<TimeSpan> _starts = [];
    private readonly List<TimeSpan> _durations = [];
    private IReadOnlyList<TimeSpan> _segmentLengths = [];
    private bool _closed;
    private long _clockStart;
    private int _capacity;
    private Mp4Format? _format;
    private byte[] _header = [];
    private byte[] _index = [];

    private PlexConversion(PlexService plex, long ratingKey, int kbps, ILogger log) => (_plex, _ratingKey, _kbps, _log) = (plex, ratingKey, kbps, log);

    public long Length { get; private set; }

    /// <summary>Whether the same byte means the same place in both.</summary>
    public bool IsLike(PlexConversion other) => Length == other.Length && _segmentLengths.SequenceEqual(other._segmentLengths);

    public TimeSpan IdleFor => TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref _lastUsed));
    private int FragmentSize => _capacity + Filler;
    private long PartsEnd => _header.Length + (long)FragmentSize * _segments.Count;

    public static async Task<PlexConversion> StartAsync(PlexService plex, long ratingKey, int kbps, ILogger log, CancellationToken ct)
    {
        var conversion = new PlexConversion(plex, ratingKey, kbps, log);
        try
        {
            await conversion.PrepareAsync(ct);
            return conversion;
        }
        catch
        {
            await conversion.CloseAsync();
            throw;
        }
    }

    private async Task PrepareAsync(CancellationToken ct)
    {
        _session = await PlexHlsSession.StartAsync(_plex, _ratingKey, _kbps, ct);
        var durations = _session.Durations;
        _segmentLengths = durations;
        var start = TimeSpan.Zero;
        for (var i = 0; i < durations.Count;)
        {
            var (first, length) = (i, TimeSpan.Zero);
            do length += durations[i++];
            while (i < durations.Count && length + durations[i] <= PartLength);
            _segments.Add((first, i - first));
            _starts.Add(start);
            _durations.Add(length);
            start += length;
        }

        // The encoder keeps to the bitrate over a buffer of about two seconds,
        // so a part can exceed its share by that much; sound comes on top.
        var kilobits = _durations.Max(d => d.TotalSeconds) * (_kbps + 320) + 2.0 * _kbps;
        _capacity = (int)(kilobits * 1000 / 8 * 1.05);

        var streams = await DemuxAsync(0, ct);
        if (streams.Video.Count == 0 || streams.Sps is null || streams.Pps is null)
            throw new PlexUnavailableException("Plex didn't send H.264 video.");
        _clockStart = streams.Video[0].Dts;
        var (width, height) = FragmentedMp4.PictureSize(streams.Sps);
        _format = new(streams.Sps, streams.Pps, width, height, streams.AudioConfig, streams.SampleRate, streams.Channels);

        var moov = FragmentedMp4.Header(_format, start);
        var sidx = FragmentedMp4.Sidx(_durations, FragmentSize, Filler);
        _header = new byte[MoovSpace + sidx.Length];
        if (moov.Length > MoovSpace - 8) throw new PlexUnavailableException("Plex sent unexpected codec settings.");
        moov.CopyTo(_header, 0);
        FragmentedMp4.FreeHeader(MoovSpace - moov.Length).CopyTo(_header, moov.Length);
        sidx.CopyTo(_header, MoovSpace);
        var mfra = FragmentedMp4.Mfra(_starts, _header.Length, FragmentSize,
            _format.AudioConfig is null ? null : _format.SampleRate);
        _index = new byte[Filler + mfra.Length];
        FragmentedMp4.FreeHeader(Filler).CopyTo(_index, 0);
        mfra.CopyTo(_index, Filler);
        Length = PartsEnd + _index.Length;

        _parts[0] = Task.FromResult(Build(0, streams));
    }

    /// <summary>Writes bytes [<paramref name="from"/>, <paramref name="to"/>).</summary>
    /// <returns>How far it got: not to the end when this was closed.</returns>
    public async Task<long> CopyToAsync(Stream output, long from, long to, CancellationToken ct)
    {
        var zeros = new byte[64 * 1024];
        while (from < to)
        {
            Volatile.Write(ref _lastUsed, Environment.TickCount64);
            ReadOnlyMemory<byte> piece;
            if (from < _header.Length) piece = _header.AsMemory((int)from);
            else if (from >= PartsEnd) piece = _index.AsMemory((int)(from - PartsEnd));
            else
            {
                var part = (int)((from - _header.Length) / FragmentSize);
                var offset = (int)((from - _header.Length) % FragmentSize);
                if (offset < _capacity)
                {
                    byte[] data;
                    try { data = await GetPart(part).WaitAsync(ct); }
                    catch (PlexConversionClosedException) { return from; }
                    if (offset < data.Length)
                    {
                        // Have the next one ready by the time this one is read.
                        if (part + 1 < _segments.Count) _ = GetPart(part + 1);
                        piece = data.AsMemory(offset);
                    }
                    else piece = zeros.AsMemory(0, Math.Min(zeros.Length, FragmentSize - offset));
                }
                else piece = zeros.AsMemory(0, Math.Min(zeros.Length, FragmentSize - offset));
            }
            // Small writes, so a paused viewer (who stops reading) is seen as idle.
            piece = piece[..(int)Math.Min(Math.Min(piece.Length, zeros.Length), to - from)];
            await output.WriteAsync(piece, ct);
            from += piece.Length;
        }
        return from;
    }

    /// <summary>Stops the encoder, for good: a viewer who is still reading
    /// goes on with a new one (<see cref="PlexConversions"/>), so that it
    /// counts.</summary>
    public async Task CloseAsync()
    {
        lock (_lock)
        {
            foreach (var part in _recent) _parts.Remove(part);
            _recent.Clear();
        }
        await _encoder.WaitAsync();
        var session = _session;
        (_session, _closed) = (null, true);
        _encoder.Release();
        if (session is not null) await session.StopAsync();
    }

    /// <summary>The part's bytes, loaded once however many viewers ask.</summary>
    private Task<byte[]> GetPart(int part)
    {
        lock (_lock)
        {
            if (part >= KeptParts)
            {
                _recent.Remove(part);
                _recent.AddLast(part);
                DropOld();
            }
            if (_parts.TryGetValue(part, out var loading) && !loading.IsFaulted && !loading.IsCanceled) return loading;
            // Not tied to the caller: another viewer may be waiting for it too.
            var task = Task.Run(async () => Build(part, await DemuxAsync(part, CancellationToken.None)));
            _ = task.ContinueWith(_ => { lock (_lock) DropOld(); }, TaskScheduler.Default); // it couldn't be until now
            _ = task.ContinueWith(t =>
                {
                    if (t.Exception!.GetBaseException() is not PlexConversionClosedException and var problem)
                        _log.LogWarning(problem, "[plex] converting title {Title} part {Part} failed", _ratingKey, part);
                },
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return _parts[part] = task;
        }
    }

    /// <summary>Forgets the parts nobody asked for lately. Not one that's on
    /// its way: the next to ask would have it converted a second time. Nor
    /// the last one asked for. Under the lock.</summary>
    private void DropOld()
    {
        for (var node = _recent.First; node != _recent.Last && _recent.Count > RecentParts;)
        {
            var (old, next) = (node!, node!.Next);
            if (!_parts.TryGetValue(old.Value, out var known) || known.IsCompleted)
            {
                _parts.Remove(old.Value);
                _recent.Remove(old);
            }
            node = next;
        }
    }

    private async Task<TsDemuxer> DemuxAsync(int part, CancellationToken ct)
    {
        await _encoder.WaitAsync(ct);
        try
        {
            if (_closed) throw new PlexConversionClosedException();
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    _session ??= await RestartAsync(ct);
                    var (first, count) = _segments[part];
                    var segments = new List<byte[]>(count);
                    for (var i = first; i < first + count; i++) segments.Add(await _session.GetSegmentAsync(i, ct));
                    return TsDemuxer.Read(segments);
                }
                catch (PlexSessionGoneException) when (attempt == 0) { _session = null; }
                catch (PlexSessionGoneException ex) { throw new PlexUnavailableException("Plex keeps ending the conversion.", ex); }
                catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException)
                {
                    throw new PlexUnavailableException("Plex sent a segment that can't be read.", ex);
                }
            }
        }
        finally { _encoder.Release(); }
    }

    private async Task<PlexHlsSession> RestartAsync(CancellationToken ct)
    {
        var session = await PlexHlsSession.StartAsync(_plex, _ratingKey, _kbps, ct);
        // The file's layout is worked out from these.
        if (session.Durations.SequenceEqual(_segmentLengths)) return session;
        await session.StopAsync();
        throw new PlexUnavailableException("The title changed on the Plex server.");
    }

    /// <summary>One padded fragment, without its trailing zeros.</summary>
    private byte[] Build(int part, TsDemuxer streams)
    {
        var video = streams.Video;
        var audio = _format!.AudioConfig is null ? [] : streams.Audio;
        // Sessions normally keep one clock for the whole title. If a restarted
        // one doesn't, place the part where the playlist says it belongs.
        var shift = -_clockStart;
        var expected = (long)(_starts[part].TotalSeconds * FragmentedMp4.VideoTimescale);
        var first = video.Count > 0 ? video[0].Dts : audio.Count > 0 ? audio[0].Dts : expected + _clockStart;
        if (Math.Abs(first + shift - expected) > FragmentedMp4.VideoTimescale * 3 / 2) shift = expected - first;
        video = video.Select(s => s with { Dts = s.Dts + shift, Pts = s.Pts + shift }).Where(s => s.Dts >= 0).ToList();
        audio = audio.Select(s => s with { Dts = s.Dts + shift, Pts = s.Pts + shift }).Where(s => s.Dts >= 0).ToList();

        var body = FragmentedMp4.Fragment((uint)part + 1, video, audio, _format.SampleRate);
        if (body.Length > _capacity - 8)
        {
            // Over the space reserved for it: freeze the end of the part
            // rather than break the layout.
            var (size, before) = (body.Length, video.Count);
            while (video.Count > 1 && size > _capacity - 8)
            {
                size -= video[^1].Data.Length;
                video.RemoveAt(video.Count - 1);
            }
            _log.LogWarning("[plex] title {Title} part {Part} is over its size; dropped {Count} of {Total} pictures",
                _ratingKey, part, before - video.Count, before);
            body = FragmentedMp4.Fragment((uint)part + 1, video, audio, _format.SampleRate);
            if (body.Length > _capacity - 8) throw new PlexUnavailableException("A part of the title is too large.");
        }
        return [.. body, .. FragmentedMp4.FreeHeader(FragmentSize - body.Length)];
    }
}

/// <summary>The conversion was closed while someone read from it.</summary>
public sealed class PlexConversionClosedException() : Exception("The conversion was closed.");
