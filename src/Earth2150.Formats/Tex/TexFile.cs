namespace Earth2150.Formats.Tex;

[Flags]
public enum TexFlags : uint
{
    None = 0x00000000,
    Rgba32 = 0x00000002,
    Lod = 0x00000004,
    Standard = 0x00000010,
    TgaSpriteSheet = 0x00000020,
    Animated = 0x00000100,
    PreciseAlpha = 0x00000200,
    Special = 0x00000400,
    Cursor = 0x000F0000,
    Mipmap = 0x03000000,
    SideColors = 0x10000000,
    DamageStates = 0x40000000,
    Container = 0x80000000,
}

/// <summary>One picture with its mip chain. Every mip is tightly packed RGBA8, largest first.</summary>
public sealed record TexImage(TexFlags Flags, int Width, int Height, IReadOnlyList<byte[]> Mips);

/// <summary>
/// Earth 2150 texture ("TEX\0" v1). Either a single image, or a container of frames
/// (sprite sheets, the 512-tile terrain sets, side colours, damage states).
/// Layout follows EarthTool's TEX reader (third_party/EarthTool/EarthTool.TEX).
/// </summary>
public sealed class TexFile
{
    private static readonly byte[] Magic = "TEX\0"u8.ToArray();
    private const int MipmapMagic = 0x8888;

    public TexFlags Flags { get; }
    public IReadOnlyList<TexImage> Frames { get; }

    private TexFile(TexFlags flags, IReadOnlyList<TexImage> frames)
    {
        Flags = flags;
        Frames = frames;
    }

    public static bool IsTex(ReadOnlySpan<byte> data) => data.Length >= 8 && data[..4].SequenceEqual(Magic);

    public static TexFile Parse(byte[] data)
    {
        var r = new BinaryReader(new MemoryStream(data, writable: false));
        var header = ReadHeader(r);
        var frames = new List<TexImage>();
        var isContainer = header.Flags.HasFlag(TexFlags.Container) || header.Flags.HasFlag(TexFlags.DamageStates) ||
                          header.Flags.HasFlag(TexFlags.SideColors) || header.Flags == TexFlags.None;
        if (isContainer)
        {
            var count = header.SlideCount * header.DestroyedCount;
            for (var i = 0; i < count; i++)
                frames.Add(ReadImage(r, ReadHeader(r)));
        }
        else
        {
            frames.Add(ReadImage(r, header));
        }

        return new TexFile(header.Flags, frames);
    }

    private readonly record struct Header(TexFlags Flags, int Width, int Height, int SlideCount, int DestroyedCount, int LodCount);

    private static Header ReadHeader(BinaryReader r)
    {
        var magic = r.ReadBytes(4);
        var version = r.ReadInt32();
        if (!magic.AsSpan().SequenceEqual(Magic) || version != 1)
            throw new InvalidDataException("Not a TEX v1 file.");

        var flags = (TexFlags)r.ReadUInt32();
        int destroyed = 1, slides = 1, width = 0, height = 0, lods = 0;
        if (flags.HasFlag(TexFlags.DamageStates))
            destroyed = r.ReadInt32();
        if (flags.HasFlag(TexFlags.Container) || flags.HasFlag(TexFlags.SideColors))
            slides = r.ReadInt32();
        if (flags.HasFlag(TexFlags.Mipmap) && !flags.HasFlag(TexFlags.DamageStates))
        {
            var mipMagic = r.ReadInt32();
            if (mipMagic != MipmapMagic)
                throw new InvalidDataException($"Unexpected TEX mip marker 0x{mipMagic:X}.");
            width = r.ReadInt32();
            height = r.ReadInt32();
        }

        if ((flags & TexFlags.Cursor) != 0)
            r.ReadBytes(16); // hotspot x/y, animation type, frame time
        if (flags.HasFlag(TexFlags.Lod))
            lods = r.ReadInt32();

        return new Header(flags, width, height, slides, destroyed, lods);
    }

    private static TexImage ReadImage(BinaryReader r, Header h)
    {
        var mips = new List<byte[]>();
        int w = h.Width, ht = h.Height;
        do
        {
            mips.Add(r.ReadBytes(Math.Max(w, 1) * Math.Max(ht, 1) * 4));
            w /= 2;
            ht /= 2;
        } while (mips.Count < h.LodCount);

        return new TexImage(h.Flags, h.Width, h.Height, mips);
    }
}
