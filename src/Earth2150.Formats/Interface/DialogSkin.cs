using System.Buffers.Binary;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;

namespace Earth2150.Formats.Interface;

/// <summary>
/// A font slot of a dialog skin. <see cref="Height"/> is in pixels at 640x480, <see cref="Weight"/> a GDI weight
/// (400 normal, 700 bold). Colours are 0xAARRGGBB (D3DCOLOR). The two signed bytes after <see cref="Style"/> are read
/// as the drop-shadow offset: they are (0,0) with an unused white shadow colour, or (1,1)/(-1,-1) with a dark one.
/// </summary>
public sealed record DialogFont(string Face, int Height, int Weight, byte Style, sbyte ShadowOffsetX, sbyte ShadowOffsetY, uint Color, uint ShadowColor)
{
    public bool IsBold => Weight >= 700;
    public bool HasShadow => ShadowOffsetX != 0 || ShadowOffsetY != 0;
}

/// <summary>
/// Header of an interface dialog skin (<c>Interface\dialogs*.dat</c>, WD resource type 0x01004649).
/// Decoded part (little endian):
/// <code>
/// u16 refWidth, u16 refHeight          640, 480
/// f32 scaleX, f32 scaleY               1.0, 1.0
/// textures: (u8 len, chars)* , u8 0    e.g. dial64ed, dial32ed  → Interface\*.tex
/// sounds:   (u8 len, chars)* , u8 0    e.g. moveInED, moveOutED, ButtonMM, CheckMM → Wave22kH\interface\*.wav
/// fonts:    { u8 len, face, i16 height, i16 weight, u8 style, i8 shadowX, i8 shadowY, u32 color, u32 shadowColor }*, u8 0xFF
/// </code>
/// The remaining ~29–34 KB (<see cref="Body"/>) are widget skin records that are not decoded yet: a shared
/// 11-step 0..100 easing table (slide-in animation), then per-control records with u16 ids and 9-slice frames given
/// as u16 pixel rectangles into the textures, separated by 0xFFFF. No text or menu layout is stored; menus are
/// built by the executable and take their captions from language.lan.
/// </summary>
public sealed class DialogSkin
{
    public int ReferenceWidth { get; }
    public int ReferenceHeight { get; }
    public float ScaleX { get; }
    public float ScaleY { get; }
    public IReadOnlyList<string> Textures { get; }
    public IReadOnlyList<string> Sounds { get; }
    public IReadOnlyList<DialogFont> Fonts { get; }

    /// <summary>Offset of the undecoded widget section within the file.</summary>
    public int BodyOffset { get; }

    public ReadOnlyMemory<byte> Body { get; }

    private DialogSkin(int refWidth, int refHeight, float scaleX, float scaleY, List<string> textures, List<string> sounds,
        List<DialogFont> fonts, int bodyOffset, ReadOnlyMemory<byte> body)
    {
        ReferenceWidth = refWidth;
        ReferenceHeight = refHeight;
        ScaleX = scaleX;
        ScaleY = scaleY;
        Textures = textures;
        Sounds = sounds;
        Fonts = fonts;
        BodyOffset = bodyOffset;
        Body = body;
    }

    public static DialogSkin Load(GameFileSystem fs, string path) => Parse(fs.Read(path));

    public static DialogSkin Parse(byte[] data)
    {
        var span = data.AsSpan();
        if (span.Length < 13)
            throw new InvalidDataException("Dialog skin too short.");

        var width = BinaryPrimitives.ReadUInt16LittleEndian(span);
        var height = BinaryPrimitives.ReadUInt16LittleEndian(span[2..]);
        var scaleX = BinaryPrimitives.ReadSingleLittleEndian(span[4..]);
        var scaleY = BinaryPrimitives.ReadSingleLittleEndian(span[8..]);
        if (width is 0 or > 4096 || height is 0 or > 4096 || !float.IsFinite(scaleX) || !float.IsFinite(scaleY))
            throw new InvalidDataException($"Dialog skin: implausible header {width}x{height} scale {scaleX},{scaleY}.");

        var pos = 12;
        var textures = ReadNameList(span, ref pos);
        var sounds = ReadNameList(span, ref pos);

        var fonts = new List<DialogFont>();
        while (true)
        {
            if (pos >= span.Length)
                throw new InvalidDataException("Dialog skin: font table not terminated.");
            int length = span[pos++];
            if (length == 0xFF)
                break;
            if (length == 0 || pos + length + 15 > span.Length)
                throw new InvalidDataException($"Dialog skin: bad font record at 0x{pos - 1:X}.");
            var face = GameEncoding.Default.GetString(span.Slice(pos, length));
            pos += length;
            var font = new DialogFont(
                face,
                BinaryPrimitives.ReadInt16LittleEndian(span[pos..]),
                BinaryPrimitives.ReadInt16LittleEndian(span[(pos + 2)..]),
                span[pos + 4],
                (sbyte)span[pos + 5],
                (sbyte)span[pos + 6],
                BinaryPrimitives.ReadUInt32LittleEndian(span[(pos + 7)..]),
                BinaryPrimitives.ReadUInt32LittleEndian(span[(pos + 11)..]));
            pos += 15;
            fonts.Add(font);
        }

        return new DialogSkin(width, height, scaleX, scaleY, textures, sounds, fonts, pos, new ReadOnlyMemory<byte>(data, pos, data.Length - pos));
    }

    private static List<string> ReadNameList(ReadOnlySpan<byte> span, ref int pos)
    {
        var names = new List<string>();
        while (true)
        {
            if (pos >= span.Length)
                throw new InvalidDataException("Dialog skin: name list not terminated.");
            int length = span[pos++];
            if (length == 0)
                return names;
            if (pos + length > span.Length)
                throw new InvalidDataException($"Dialog skin: name overruns file at 0x{pos - 1:X}.");
            var name = GameEncoding.Default.GetString(span.Slice(pos, length));
            if (name.Any(c => c < ' '))
                throw new InvalidDataException($"Dialog skin: non-printable name at 0x{pos - 1:X}.");
            names.Add(name);
            pos += length;
        }
    }
}
