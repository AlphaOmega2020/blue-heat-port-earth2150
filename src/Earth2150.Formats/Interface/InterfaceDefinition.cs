using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;

namespace Earth2150.Formats.Interface;

/// <summary>
/// An interface skin selectable in the options (<c>Interface\*.int</c>): three resource names, one per line —
/// the dialog skin (<c>Interface\{Dialogs}.dat</c>), the cursor sheet (<c>Interface\{Cursors}.tex</c>) and the
/// compass texture (<c>Interface\{Compass}.tex</c>). The WD entry's translation id (e.g. <c>translateInterfaceED</c>)
/// is the display name in language.lan ("ED-Interface"). Shipped: Interface (generic), InterfaceED/LC/UCS and their
/// <c>solid</c> variants.
/// </summary>
public sealed record InterfaceDefinition(string Name, string? TranslationId, string Dialogs, string Cursors, string Compass)
{
    public const string Directory = "Interface";

    public string DialogsPath => $@"{Directory}\{Dialogs}.dat";
    public string CursorsPath => $@"{Directory}\{Cursors}.tex";
    public string CompassPath => $@"{Directory}\{Compass}.tex";

    public static InterfaceDefinition Parse(string text, string name = "", string? translationId = null)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
        if (lines.Length < 3)
            throw new InvalidDataException($"{name}: .int file needs 3 lines (dialogs, cursors, compass), found {lines.Length}.");
        return new InterfaceDefinition(name, translationId, lines[0], lines[1], lines[2]);
    }

    public static InterfaceDefinition Load(WdEntry entry) =>
        Parse(GameEncoding.Default.GetString(entry.Read()), System.IO.Path.GetFileNameWithoutExtension(entry.Name), entry.TranslationId);

    public static IReadOnlyList<InterfaceDefinition> LoadAll(GameFileSystem fs) =>
        fs.List(Directory + "\\", ".int").Select(Load).ToList();
}
