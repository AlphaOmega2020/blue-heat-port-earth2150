using System.Text;

namespace Earth2150.Formats.Text;

/// <summary>
/// Single-byte Windows code pages used by the original text files. All text in the German GOG release
/// (language.lan, subtitles.txt, Credits.txt, WD names) is Windows-1252: it uses 0x84 („) which Latin-1 lacks.
/// Releases for other markets store their text in the code page of their Windows: Polish and Czech in 1250, Russian
/// in 1251. <see cref="Detect"/> tells them apart from the bytes, so a Polish or Russian install reads correctly.
/// </summary>
public static class GameEncoding
{
    /// <summary>Windows-1252 (Western European), the encoding of the German/English/French releases.</summary>
    public static Encoding Western { get; } = ForCodePage(1252);

    /// <summary>Windows-1250 (Central European: Polish, Czech, Hungarian).</summary>
    public static Encoding CentralEuropean { get; } = ForCodePage(1250);

    /// <summary>Windows-1251 (Cyrillic: Russian).</summary>
    public static Encoding Cyrillic { get; } = ForCodePage(1251);

    /// <summary>Encoding assumed when the caller does not pass one and nothing is detected.</summary>
    public static Encoding Default => Western;

    /// <summary>Returns the Windows code page encoding without registering a global provider.</summary>
    public static Encoding ForCodePage(int codePage) =>
        CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.GetEncoding(codePage);

    /// <summary>
    /// The code page of a localised text: 1251 when most letters are above 0x7F (Cyrillic text), 1250 when letters
    /// unique to Central European languages (ł ą ż ź ř ě ť ő; in 1252 these bytes are ³ ¹ ¿ Ÿ ø ì and unused) appear
    /// inside words, otherwise 1252. Western text (German, English, French, Italian, Spanish) has none of these inside
    /// words; Polish and Czech text has hundreds.
    /// </summary>
    public static Encoding Detect(ReadOnlySpan<byte> text)
    {
        int letters = 0, high = 0, central = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var b = text[i];
            if (IsLetter(b))
            {
                letters++;
                if (b >= 0xC0)
                    high++;
            }

            if (i > 0 && i + 1 < text.Length && IsCentralLetter(b) && IsLetter(text[i - 1]) && IsLetter(text[i + 1]))
                central++;
        }

        if (letters > 0 && high > letters * 2 / 5)
            return Cyrillic;
        return central >= 10 ? CentralEuropean : Western;
    }

    // ASCII letters, 0xC0-0xFF, and the letters below 0xC0 of 1250/1252 (š ś ť ž ź Ł Ą Ş Ż ł ą ş ľ ż, Š Œ Ž ...).
    private static bool IsLetter(byte b) =>
        b is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z' or >= 0xC0
            or 0x8A or 0x8C or 0x8D or 0x8E or 0x8F or 0x9A or 0x9C or 0x9D or 0x9E or 0x9F
            or 0xA3 or 0xA5 or 0xAA or 0xAF or 0xB3 or 0xB9 or 0xBA or 0xBC or 0xBE or 0xBF;

    // 1250: ł 0xB3, ą 0xB9, ż 0xBF, ź 0x9F, ť 0x9D, ř 0xF8, ě 0xEC, ő 0xF5.
    private static bool IsCentralLetter(byte b) => b is 0xB3 or 0xB9 or 0xBF or 0x9F or 0x9D or 0xF8 or 0xEC or 0xF5;
}
