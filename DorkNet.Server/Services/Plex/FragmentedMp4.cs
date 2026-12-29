using System.Buffers.Binary;
using System.Text;

namespace DorkNet.Server.Services.Plex;

/// <summary>What the MP4 header needs to know about the streams.</summary>
public sealed record Mp4Format(
    byte[] Sps, byte[] Pps, int Width, int Height, byte[]? AudioConfig, int SampleRate, int Channels);

/// <summary>Writes the parts of a fragmented MP4: header, fragments, index.</summary>
public static class FragmentedMp4
{
    public const int VideoTrack = 1;
    public const int AudioTrack = 2;
    public const int VideoTimescale = 90000;

    /// <summary>ftyp + moov, declaring the whole duration up front.</summary>
    public static byte[] Header(Mp4Format f, TimeSpan duration)
    {
        var ms = (ulong)duration.TotalMilliseconds;
        var tracks = new List<byte[]> { Track(f, video: true) };
        var extends = new List<byte[]> { Box("mehd", [1, 0, 0, 0, .. U64(ms)]), Trex(VideoTrack) };
        if (f.AudioConfig is not null)
        {
            tracks.Add(Track(f, video: false));
            extends.Add(Trex(AudioTrack));
        }
        return
        [
            .. Box("ftyp", [.. Ascii("iso6"), .. U32(0), .. Ascii("iso6"), .. Ascii("isom"), .. Ascii("mp42")]),
            .. Box("moov",
            [
                .. Box("mvhd", [.. new byte[12], .. U32(1000), .. U32(0), .. U32(0x00010000), .. U16(0x0100), .. new byte[10],
                    .. Matrix, .. new byte[24], .. U32(3)]),
                .. tracks.SelectMany(t => t),
                .. Box("mvex", [.. extends.SelectMany(e => e)]),
            ]),
        ];
    }

    /// <summary>moof + mdat for samples already on the file's own clock
    /// (90 kHz, zero at the start of the title).</summary>
    public static byte[] Fragment(uint sequence, IReadOnlyList<TsSample> video, IReadOnlyList<TsSample> audio, int sampleRate)
    {
        // Offsets in trun count from the start of moof, whose size doesn't
        // depend on their value: lay it out once, then fill them in.
        var draft = Moof(sequence, video, audio, sampleRate, 0);
        var moof = Moof(sequence, video, audio, sampleRate, draft.Length + 8);
        var size = video.Sum(s => s.Data.Length) + audio.Sum(s => s.Data.Length);
        var result = new byte[moof.Length + 8 + size];
        moof.CopyTo(result, 0);
        var o = moof.Length;
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(o), size + 8);
        "mdat"u8.CopyTo(result.AsSpan(o + 4));
        o += 8;
        foreach (var s in video.Concat(audio))
        {
            s.Data.CopyTo(result, o);
            o += s.Data.Length;
        }
        return result;
    }

    /// <summary>Segment index in front of the first fragment (Android and
    /// FFmpeg, so mpv, seek with this one). FFmpeg trusts it only when it
    /// reaches exactly to the mfra; otherwise it reads its way through every
    /// fragment on opening. It also takes the title's length from here, and
    /// reads it in the video track's units whatever the index says, so those
    /// are the ones to use. <paramref name="tail"/> is the filler in between,
    /// counted with the last fragment.</summary>
    public static byte[] Sidx(IReadOnlyList<TimeSpan> durations, int fragmentSize, int tail)
    {
        var refs = durations.SelectMany((d, i) => (byte[])[.. U32((uint)(fragmentSize + (i == durations.Count - 1 ? tail : 0))), .. U32((uint)(d.TotalSeconds * VideoTimescale)), .. U32(0x90000000)]);
        return Box("sidx", [.. U32(0), .. U32(VideoTrack), .. U32(VideoTimescale), .. U32(0), .. U32(0), .. U16(0), .. U16((ushort)durations.Count), .. refs]);
    }

    /// <summary>Random-access index at the end of the file. Windows seeks with
    /// this one, and only jumps straight to a fragment when every track has
    /// entries; with one missing it reads all fragments on the way.</summary>
    public static byte[] Mfra(IReadOnlyList<TimeSpan> starts, long firstOffset, long fragmentSize, int? audioRate)
    {
        byte[] Tfra(int track, int timescale, byte traf) => Box("tfra",
        [
            1, 0, 0, 0, .. U32((uint)track), .. U32(0), .. U32((uint)starts.Count),
            .. starts.SelectMany((t, i) => (byte[])
                [.. U64((ulong)(t.TotalSeconds * timescale)), .. U64((ulong)(firstOffset + i * fragmentSize)), traf, 1, 1]),
        ]);
        byte[] entries = [.. Tfra(VideoTrack, VideoTimescale, 1), .. audioRate is int rate ? Tfra(AudioTrack, rate, 2) : []];
        return Box("mfra", [.. entries, .. Box("mfro", [.. U32(0), .. U32((uint)(entries.Length + 8 + 16))])]);
    }

    /// <summary>The first eight bytes of a filler box of the given total size;
    /// the rest of it is zeros.</summary>
    public static byte[] FreeHeader(int size) => [.. U32((uint)size), .. Ascii("free")];

    /// <summary>Picture size from an H.264 sequence parameter set.</summary>
    public static (int Width, int Height) PictureSize(ReadOnlySpan<byte> sps)
    {
        var r = new BitReader(sps);
        r.Skip(8);
        var profile = r.Bits(8);
        r.Skip(16);
        r.Ue();
        var chroma = 1;
        if (profile is 100 or 110 or 122 or 244 or 44 or 83 or 86 or 118 or 128)
        {
            chroma = r.Ue();
            if (chroma == 3) r.Skip(1);
            r.Ue(); r.Ue(); r.Skip(1);
            if (r.Bits(1) == 1)
                for (var i = 0; i < (chroma == 3 ? 12 : 8); i++)
                    if (r.Bits(1) == 1)
                    {
                        int last = 8, next = 8;
                        for (var j = 0; j < (i < 6 ? 16 : 64); j++)
                        {
                            if (next != 0) next = (last + r.Se() + 256) % 256;
                            if (next != 0) last = next;
                        }
                    }
        }
        r.Ue();
        var order = r.Ue();
        if (order == 0) r.Ue();
        else if (order == 1)
        {
            r.Skip(1); r.Se(); r.Se();
            for (var n = r.Ue(); n > 0; n--) r.Se();
        }
        r.Ue(); r.Skip(1);
        var width = (r.Ue() + 1) * 16;
        var mapHeight = r.Ue() + 1;
        var progressive = r.Bits(1);
        var height = mapHeight * 16 * (2 - progressive);
        if (progressive == 0) r.Skip(1);
        r.Skip(1);
        if (r.Bits(1) == 1)
        {
            var (ux, uy) = (chroma is 1 or 2 ? 2 : 1, (chroma == 1 ? 2 : 1) * (2 - progressive));
            width -= (r.Ue() + r.Ue()) * ux;
            height -= (r.Ue() + r.Ue()) * uy;
        }
        return (width, height);
    }

    private static byte[] Moof(uint sequence, IReadOnlyList<TsSample> video, IReadOnlyList<TsSample> audio, int sampleRate, int dataOffset)
    {
        var parts = new List<byte[]> { Box("mfhd", [.. U32(0), .. U32(sequence)]) };
        if (video.Count > 0)
        {
            using var run = new MemoryStream();
            run.Write([1, 0x00, 0x0F, 0x01]); // offset, duration, size, flags, signed composition offset
            run.Write(U32((uint)video.Count));
            run.Write(U32((uint)dataOffset));
            for (var i = 0; i < video.Count; i++)
            {
                var s = video[i];
                var step = i + 1 < video.Count ? video[i + 1].Dts - s.Dts : i > 0 ? s.Dts - video[i - 1].Dts : 3000;
                run.Write(U32((uint)Math.Max(1, step)));
                run.Write(U32((uint)s.Data.Length));
                run.Write(U32(s.Key ? 0x02000000u : 0x01010000u));
                run.Write(U32(unchecked((uint)(int)(s.Pts - s.Dts))));
            }
            parts.Add(Traf(VideoTrack, video[0].Dts, run.ToArray()));
        }
        if (audio.Count > 0)
        {
            using var run = new MemoryStream();
            run.Write([0, 0x00, 0x03, 0x01]); // offset, duration, size
            run.Write(U32((uint)audio.Count));
            run.Write(U32((uint)(dataOffset + video.Sum(s => s.Data.Length))));
            foreach (var s in audio)
            {
                run.Write(U32(1024));
                run.Write(U32((uint)s.Data.Length));
            }
            parts.Add(Traf(AudioTrack, (long)Math.Round(audio[0].Dts * (double)sampleRate / VideoTimescale), run.ToArray()));
        }
        return Box("moof", [.. parts.SelectMany(p => p)]);
    }

    private static byte[] Traf(int track, long decodeTime, byte[] trun) => Box("traf",
    [
        .. Box("tfhd", [0, 0x02, 0, 0, .. U32((uint)track)]), // offsets count from moof
        .. Box("tfdt", [1, 0, 0, 0, .. U64((ulong)Math.Max(0, decodeTime))]),
        .. Box("trun", trun),
    ]);

    private static byte[] Track(Mp4Format f, bool video)
    {
        var id = video ? VideoTrack : AudioTrack;
        byte[] entry = video
            ? Box("avc1",
            [
                .. new byte[6], .. U16(1), .. new byte[16], .. U16((ushort)f.Width), .. U16((ushort)f.Height),
                .. U32(0x00480000), .. U32(0x00480000), .. U32(0), .. U16(1), .. new byte[32], .. U16(24), 0xFF, 0xFF,
                .. Box("avcC",
                [
                    1, f.Sps[1], f.Sps[2], f.Sps[3], 0xFF, 0xE1, .. U16((ushort)f.Sps.Length), .. f.Sps,
                    1, .. U16((ushort)f.Pps.Length), .. f.Pps,
                    // High profile adds chroma format and bit depths: 4:2:0, 8-bit.
                    .. f.Sps[1] >= 100 ? (byte[])[0xFD, 0xF8, 0xF8, 0] : [],
                ]),
            ])
            : Box("mp4a",
            [
                .. new byte[6], .. U16(1), .. new byte[8], .. U16((ushort)f.Channels), .. U16(16), .. U32(0), .. U32((uint)f.SampleRate << 16),
                .. Box("esds",
                [
                    .. U32(0), 0x03, 25, .. U16((ushort)id), 0, 0x04, 17, 0x40, 0x15, 0, 0, 0, .. U32(0), .. U32(0),
                    0x05, 2, .. f.AudioConfig!, 0x06, 1, 2,
                ]),
            ]);
        return Box("trak",
        [
            .. Box("tkhd",
            [
                0, 0, 0, 3, .. new byte[8], .. U32((uint)id), .. new byte[8], .. new byte[8], .. new byte[4], .. U16((ushort)(video ? 0 : 0x0100)), .. U16(0),
                .. Matrix, .. U32(video ? (uint)f.Width << 16 : 0), .. U32(video ? (uint)f.Height << 16 : 0),
            ]),
            .. Box("mdia",
            [
                .. Box("mdhd", [.. new byte[12], .. U32((uint)(video ? VideoTimescale : f.SampleRate)), .. U32(0), .. U16(0x55C4), .. U16(0)]),
                .. Box("hdlr", [.. U32(0), .. U32(0), .. Ascii(video ? "vide" : "soun"), .. new byte[12], .. Ascii(video ? "Video" : "Sound"), 0]),
                .. Box("minf",
                [
                    .. video ? Box("vmhd", [0, 0, 0, 1, .. new byte[8]]) : Box("smhd", new byte[8]),
                    .. Box("dinf", Box("dref", [.. U32(0), .. U32(1), .. Box("url ", [0, 0, 0, 1])])),
                    .. Box("stbl",
                    [
                        .. Box("stsd", [.. U32(0), .. U32(1), .. entry]), .. Box("stts", new byte[8]), .. Box("stsc", new byte[8]),
                        .. Box("stsz", new byte[12]), .. Box("stco", new byte[8]),
                    ]),
                ]),
            ]),
        ]);
    }

    private static byte[] Trex(int track) => Box("trex", [.. U32(0), .. U32((uint)track), .. U32(1), .. new byte[12]]);

    private static readonly byte[] Matrix =
        [.. U32(0x00010000), .. new byte[12], .. U32(0x00010000), .. new byte[12], .. U32(0x40000000)];

    private static byte[] Box(string type, byte[] body) => [.. U32((uint)body.Length + 8), .. Ascii(type), .. body];
    private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);
    private static byte[] U16(ushort v) => [(byte)(v >> 8), (byte)v];
    private static byte[] U32(uint v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
    private static byte[] U64(ulong v) => [.. U32((uint)(v >> 32)), .. U32((uint)v)];

    /// <summary>Exp-Golomb reader that drops emulation-prevention bytes.</summary>
    private ref struct BitReader(ReadOnlySpan<byte> nal)
    {
        private readonly byte[] _data = Unescape(nal);
        private int _bit;

        private static byte[] Unescape(ReadOnlySpan<byte> nal)
        {
            var result = new List<byte>(nal.Length);
            for (var i = 0; i < nal.Length; i++)
                if (i < 2 || nal[i] != 3 || nal[i - 1] != 0 || nal[i - 2] != 0) result.Add(nal[i]);
            return [.. result];
        }

        public void Skip(int n) => _bit += n;

        public int Bits(int n)
        {
            var v = 0;
            for (; n > 0; n--, _bit++)
            {
                if (_bit >> 3 >= _data.Length) throw new InvalidDataException("Truncated H.264 parameters.");
                v = v << 1 | _data[_bit >> 3] >> (7 - (_bit & 7)) & 1;
            }
            return v;
        }

        public int Ue()
        {
            var zeros = 0;
            while (Bits(1) == 0)
                if (++zeros > 30) throw new InvalidDataException("Malformed H.264 parameters.");
            return (1 << zeros) - 1 + Bits(zeros);
        }

        public int Se()
        {
            var v = Ue();
            return (v & 1) != 0 ? (v + 1) / 2 : -(v / 2);
        }
    }
}
