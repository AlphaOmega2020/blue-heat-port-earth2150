using System.Buffers.Binary;

namespace Earth2150.Formats.Audio;

/// <summary>A <c>cue </c> chunk point: <see cref="SampleOffset"/> in sample frames.</summary>
public sealed record WaveCuePoint(int Id, int SampleOffset);

/// <summary>A <c>smpl</c> chunk loop (type 0 = forward). Start/End are sample frames, End inclusive.</summary>
public sealed record WaveSampleLoop(int CuePointId, int Type, int Start, int End, int PlayCount);

/// <summary>
/// Minimal RIFF/WAVE reader for <c>Wave22kH\**\*.wav</c>. All 1797 shipped waves are uncompressed PCM,
/// 16-bit, mono, 22050 Hz. Besides <c>fmt </c>/<c>data</c>, 183 carry a <c>LIST</c> (INFO text in a non-UTF-8
/// code page, which makes Godot's <c>AudioStreamWAV.LoadFromBuffer</c> log "Unicode parsing error"),
/// 20 a <c>cue </c> and 7 a <c>smpl</c> chunk (only <c>Expl\Ex_d_w.wav</c> defines an actual loop).
/// Building <c>AudioStreamWAV</c> from <see cref="Pcm"/> + <see cref="SampleRate"/> avoids the warning.
/// </summary>
public sealed class WaveFile
{
    public const int FormatPcm = 1;

    public int FormatTag { get; }
    public int Channels { get; }
    public int SampleRate { get; }
    public int BitsPerSample { get; }
    public int BlockAlign { get; }

    /// <summary>Raw sample data of the <c>data</c> chunk (little-endian interleaved PCM for <see cref="FormatPcm"/>).</summary>
    public ReadOnlyMemory<byte> Pcm { get; }

    public IReadOnlyList<WaveCuePoint> Cues { get; }
    public IReadOnlyList<WaveSampleLoop> Loops { get; }

    public int SampleFrames => BlockAlign > 0 ? Pcm.Length / BlockAlign : 0;
    public double Duration => SampleRate > 0 ? (double)SampleFrames / SampleRate : 0;

    private WaveFile(int formatTag, int channels, int sampleRate, int bitsPerSample, int blockAlign, ReadOnlyMemory<byte> pcm,
        IReadOnlyList<WaveCuePoint> cues, IReadOnlyList<WaveSampleLoop> loops)
    {
        FormatTag = formatTag;
        Channels = channels;
        SampleRate = sampleRate;
        BitsPerSample = bitsPerSample;
        BlockAlign = blockAlign;
        Pcm = pcm;
        Cues = cues;
        Loops = loops;
    }

    public static bool IsWave(ReadOnlySpan<byte> data) =>
        data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WAVE"u8);

    public static WaveFile Parse(byte[] data)
    {
        if (!IsWave(data))
            throw new InvalidDataException("Not a RIFF/WAVE file.");

        var span = data.AsSpan();
        int? formatTag = null;
        int channels = 0, sampleRate = 0, bits = 0, align = 0;
        ReadOnlyMemory<byte>? pcm = null;
        var cues = new List<WaveCuePoint>();
        var loops = new List<WaveSampleLoop>();

        var pos = 12;
        while (pos + 8 <= data.Length)
        {
            var id = span.Slice(pos, 4);
            var size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(span[(pos + 4)..]), (uint)(data.Length - pos - 8));
            var body = span.Slice(pos + 8, size);

            if (id.SequenceEqual("fmt "u8) && size >= 16)
            {
                formatTag = BinaryPrimitives.ReadUInt16LittleEndian(body);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
                align = BinaryPrimitives.ReadUInt16LittleEndian(body[12..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(body[14..]);
            }
            else if (id.SequenceEqual("data"u8))
            {
                pcm = new ReadOnlyMemory<byte>(data, pos + 8, size);
            }
            else if (id.SequenceEqual("cue "u8) && size >= 4)
            {
                var count = BinaryPrimitives.ReadInt32LittleEndian(body);
                for (var i = 0; i < count && 4 + 24 * (i + 1) <= size; i++)
                {
                    var point = body.Slice(4 + 24 * i, 24);
                    cues.Add(new WaveCuePoint(BinaryPrimitives.ReadInt32LittleEndian(point), BinaryPrimitives.ReadInt32LittleEndian(point[20..])));
                }
            }
            else if (id.SequenceEqual("smpl"u8) && size >= 36)
            {
                var count = BinaryPrimitives.ReadInt32LittleEndian(body[28..]);
                for (var i = 0; i < count && 36 + 24 * (i + 1) <= size; i++)
                {
                    var loop = body.Slice(36 + 24 * i, 24);
                    loops.Add(new WaveSampleLoop(
                        BinaryPrimitives.ReadInt32LittleEndian(loop),
                        BinaryPrimitives.ReadInt32LittleEndian(loop[4..]),
                        BinaryPrimitives.ReadInt32LittleEndian(loop[8..]),
                        BinaryPrimitives.ReadInt32LittleEndian(loop[12..]),
                        BinaryPrimitives.ReadInt32LittleEndian(loop[20..])));
                }
            }

            pos += 8 + size + (size & 1);
        }

        if (formatTag is null || pcm is null)
            throw new InvalidDataException("WAVE file without fmt or data chunk.");

        return new WaveFile(formatTag.Value, channels, sampleRate, bits, align, pcm.Value, cues, loops);
    }
}
