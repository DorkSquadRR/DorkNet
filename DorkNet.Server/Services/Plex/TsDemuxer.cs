using System.Buffers.Binary;

namespace DorkNet.Server.Services.Plex;

/// <summary>One picture (H.264, NAL units with 4-byte lengths) or one AAC
/// frame. Times are in 90 kHz ticks.</summary>
public readonly record struct TsSample(long Dts, long Pts, byte[] Data, bool Key);

/// <summary>
/// Reads the MPEG-TS segments of Plex's HLS output: one H.264 stream and one
/// AAC (ADTS) stream, the only codecs <see cref="PlexHlsSession"/> asks for.
/// </summary>
public sealed class TsDemuxer
{
    private const int PacketSize = 188;
    private const long Wrap = 1L << 33;

    private sealed class Pes(byte streamType)
    {
        public readonly byte StreamType = streamType;
        public readonly MemoryStream Data = new();
        public bool Started;
    }

    private readonly Dictionary<int, Pes> _streams = [];
    private int _pmtPid = -1;
    private long? _reference;

    public List<TsSample> Video { get; } = [];
    public List<TsSample> Audio { get; } = [];
    public byte[]? Sps { get; private set; }
    public byte[]? Pps { get; private set; }
    /// <summary>The two-byte AudioSpecificConfig.</summary>
    public byte[]? AudioConfig { get; private set; }
    public int SampleRate { get; private set; }
    public int Channels { get; private set; }

    public static TsDemuxer Read(IEnumerable<byte[]> segments)
    {
        var demuxer = new TsDemuxer();
        foreach (var segment in segments)
        {
            demuxer.Segment(segment);
            // A segment starts on a new picture, so nothing carries over.
            demuxer.Flush();
        }
        return demuxer;
    }

    private void Segment(ReadOnlySpan<byte> data)
    {
        if (data.Length % PacketSize != 0) throw new InvalidDataException("Not a whole number of TS packets.");
        for (var o = 0; o < data.Length; o += PacketSize)
        {
            var p = data.Slice(o, PacketSize);
            if (p[0] != 0x47) throw new InvalidDataException("Lost TS sync.");
            var start = (p[1] & 0x40) != 0;
            var pid = (p[1] & 0x1F) << 8 | p[2];
            if ((p[3] & 0x10) == 0) continue;
            var offset = (p[3] & 0x20) != 0 ? 5 + p[4] : 4;
            if (offset >= PacketSize) continue;
            var payload = p[offset..];
            if (pid == 0) { if (start) ReadPat(payload); }
            else if (pid == _pmtPid) { if (start) ReadPmt(payload); }
            else if (_streams.TryGetValue(pid, out var pes))
            {
                if (start) { Finish(pes); pes.Started = true; }
                if (pes.Started) pes.Data.Write(payload);
            }
        }
    }

    private void Flush()
    {
        foreach (var pes in _streams.Values) Finish(pes);
    }

    // Both tables fit in one packet for a single two-stream programme.
    private static ReadOnlySpan<byte> Section(ReadOnlySpan<byte> payload)
    {
        var s = payload[(1 + payload[0])..];
        var length = (s[1] & 0x0F) << 8 | s[2];
        return s[..Math.Min(s.Length, 3 + length - 4)]; // without the CRC
    }

    private void ReadPat(ReadOnlySpan<byte> payload)
    {
        var s = Section(payload);
        for (var i = 8; i + 4 <= s.Length; i += 4)
            if ((s[i] << 8 | s[i + 1]) != 0)
            {
                _pmtPid = (s[i + 2] & 0x1F) << 8 | s[i + 3];
                return;
            }
    }

    private void ReadPmt(ReadOnlySpan<byte> payload)
    {
        var s = Section(payload);
        var i = 12 + ((s[10] & 0x0F) << 8 | s[11]);
        while (i + 5 <= s.Length)
        {
            var type = s[i];
            var pid = (s[i + 1] & 0x1F) << 8 | s[i + 2];
            // First video and first audio stream only.
            if (type is 0x1B or 0x0F && !_streams.ContainsKey(pid) && _streams.Values.All(p => p.StreamType != type))
                _streams[pid] = new Pes(type);
            i += 5 + ((s[i + 3] & 0x0F) << 8 | s[i + 4]);
        }
    }

    private void Finish(Pes pes)
    {
        var d = pes.Data.GetBuffer().AsSpan(0, (int)pes.Data.Length);
        if (pes.Started && d.Length > 9 && d[0] == 0 && d[1] == 0 && d[2] == 1 && (d[7] & 0x80) != 0)
        {
            var header = 9 + d[8];
            var length = d[4] << 8 | d[5];
            var end = length == 0 ? d.Length : Math.Min(d.Length, 6 + length);
            if (header < end && d.Length >= ((d[7] & 0x40) != 0 ? 19 : 14))
            {
                var pts = Unwrap(Timestamp(d[9..]));
                var dts = (d[7] & 0x40) != 0 ? Unwrap(Timestamp(d[14..])) : pts;
                if (pes.StreamType == 0x1B) ReadPicture(d[header..end], pts, dts);
                else ReadAdts(d[header..end], pts);
            }
        }
        pes.Data.SetLength(0);
        pes.Started = false;
    }

    private static long Timestamp(ReadOnlySpan<byte> b) =>
        (long)(b[0] >> 1 & 7) << 30 | (long)b[1] << 22 | (long)(b[2] >> 1) << 15 | (long)b[3] << 7 | (long)(b[4] >> 1);

    // The clock is 33 bits; keep every time next to the first one seen.
    private long Unwrap(long t)
    {
        var reference = _reference ??= t;
        while (t - reference > Wrap / 2) t -= Wrap;
        while (reference - t > Wrap / 2) t += Wrap;
        return t;
    }

    private void ReadPicture(ReadOnlySpan<byte> es, long pts, long dts)
    {
        using var sample = new MemoryStream(es.Length + 64);
        var key = false;
        Span<byte> length = stackalloc byte[4];
        for (var i = NextStart(es, 0); i < es.Length;)
        {
            var begin = i + 3;
            var next = NextStart(es, begin);
            var nal = es[begin..next].TrimEnd((byte)0);
            i = next;
            if (nal.IsEmpty) continue;
            var type = nal[0] & 0x1F;
            if (type == 7) Sps ??= nal.ToArray();
            if (type == 8) Pps ??= nal.ToArray();
            if (type == 5) key = true;
            if (type == 9) continue; // access unit delimiter: meaningless in MP4
            BinaryPrimitives.WriteInt32BigEndian(length, nal.Length);
            sample.Write(length);
            sample.Write(nal);
        }
        if (sample.Length > 0) Video.Add(new(dts, pts, sample.ToArray(), key));
    }

    private static int NextStart(ReadOnlySpan<byte> es, int from)
    {
        var i = es[from..].IndexOf([(byte)0, (byte)0, (byte)1]);
        return i < 0 ? es.Length : from + i;
    }

    private void ReadAdts(ReadOnlySpan<byte> es, long pts)
    {
        ReadOnlySpan<int> rates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];
        var n = 0;
        while (es.Length >= 7 && es[0] == 0xFF && (es[1] & 0xF6) == 0xF0)
        {
            var header = (es[1] & 1) != 0 ? 7 : 9;
            var length = (es[3] & 3) << 11 | es[4] << 3 | es[5] >> 5;
            if (length <= header || length > es.Length) break;
            if (AudioConfig is null)
            {
                var profile = (es[2] >> 6) + 1;
                var rate = es[2] >> 2 & 0xF;
                var channels = (es[2] & 1) << 2 | es[3] >> 6;
                if (rate >= rates.Length || channels == 0) throw new InvalidDataException("Unsupported AAC header.");
                AudioConfig = [(byte)(profile << 3 | rate >> 1), (byte)((rate & 1) << 7 | channels << 3)];
                SampleRate = rates[rate];
                Channels = channels == 7 ? 8 : channels;
            }
            var t = pts + 1024L * 90000 * n++ / SampleRate;
            Audio.Add(new(t, t, es[header..length].ToArray(), true));
            es = es[length..];
        }
    }
}
