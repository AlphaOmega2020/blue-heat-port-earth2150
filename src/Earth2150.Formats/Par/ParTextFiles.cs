using System.Globalization;
using System.Text;
using Earth2150.Formats.Wd;

namespace Earth2150.Formats.Par;

/// <summary>One line of <c>Parameters\updNum.txt</c>: entity name and its numeric type id (hex in the file).</summary>
public sealed record UpdNumEntry(string Name, uint TypeId);

/// <summary>
/// Reader for <c>Parameters\updNum.txt</c>, a generated listing <c>NAME = HEX</c> of every PAR entity with its type id
/// <c>(groupIndex &lt;&lt; 16) | indexInGroup</c>. It mirrors the PAR file and is useful as a cross-check.
/// </summary>
public static class UpdNumFile
{
    public const string DefaultPath = @"Parameters\updNum.txt";

    public static IReadOnlyList<UpdNumEntry> Load(GameFileSystem fs, string path = DefaultPath) =>
        Parse(Encoding.Latin1.GetString(fs.Read(path)));

    public static IReadOnlyList<UpdNumEntry> Parse(string text)
    {
        var result = new List<UpdNumEntry>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            var eq = line.IndexOf('=');
            if (eq <= 0)
                continue;
            var name = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id))
                result.Add(new UpdNumEntry(name, id));
        }

        return result;
    }
}

/// <summary>A weapon/equipment mounted in one slot; <see cref="SubWeapon"/> sits in the weapon's own sub-slot (<c>A@B</c>).</summary>
public sealed record ObjDefMount(string Weapon, string? SubWeapon);

/// <summary>One object of <c>objdef.txt</c>: an entity name plus optional loadout (one mount per slot, in slot order).</summary>
public sealed record ObjDefEntry(string Name, IReadOnlyList<ObjDefMount> Mounts, int Section);

/// <summary>
/// Reader for <c>Parameters\objdef.txt</c> / <c>objdef-full.txt</c>: a list of placeable objects (probably the palette of
/// the debug/editor "create object" command). Syntax: <c>UNIT # WEAPON1[@SUB] WEAPON2 ...</c>; blank lines separate
/// sections. <c>objdef-full.txt</c> is a superset with extra neutral buildings, debris and campaign-only units.
/// </summary>
public static class ObjDefFile
{
    public const string DefaultPath = @"Parameters\objdef.txt";
    public const string FullPath = @"Parameters\objdef-full.txt";

    public static IReadOnlyList<ObjDefEntry> Load(GameFileSystem fs, string path = DefaultPath) =>
        Parse(Encoding.Latin1.GetString(fs.Read(path)));

    public static IReadOnlyList<ObjDefEntry> Parse(string text)
    {
        var result = new List<ObjDefEntry>();
        var section = 0;
        var sectionHasEntries = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                if (sectionHasEntries)
                    section++;
                sectionHasEntries = false;
                continue;
            }

            var hash = line.IndexOf('#');
            var name = (hash < 0 ? line : line[..hash]).Trim();
            if (name.Length == 0)
                continue;
            var mounts = new List<ObjDefMount>();
            if (hash >= 0)
            {
                foreach (var token in line[(hash + 1)..].Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
                {
                    var at = token.IndexOf('@');
                    mounts.Add(at < 0 ? new ObjDefMount(token, null) : new ObjDefMount(token[..at], token[(at + 1)..]));
                }
            }

            result.Add(new ObjDefEntry(name, mounts, section));
            sectionHasEntries = true;
        }

        return result;
    }
}
