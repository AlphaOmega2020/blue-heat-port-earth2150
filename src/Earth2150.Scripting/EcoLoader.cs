using Earth2150.Formats.Wd;

namespace Earth2150.Scripting;

/// <summary>Loads .eco scripts from the game's WD archives.</summary>
public static class EcoLoader
{
    /// <summary>Loads a script by its game path (e.g. <c>Scripts\Units\Tank.eco</c>); patched archives win.</summary>
    public static EcoFile Load(GameFileSystem fs, string path)
    {
        var entry = fs.Find(path) ?? throw new FileNotFoundException($"'{path}' not found in game archives.");
        return FromEntry(entry);
    }

    /// <summary>Parses a WD entry; its resource type gives the script class.</summary>
    public static EcoFile FromEntry(WdEntry entry) => EcoFile.Parse(entry.Read(), entry.Name, entry.ResourceType);

    /// <summary>Every .eco visible through the file system (one per path, patched version).</summary>
    public static IEnumerable<WdEntry> List(GameFileSystem fs) => fs.List("scripts\\", ".eco");

    /// <summary>Every .eco in every mounted archive, including the versions that patches replace.</summary>
    public static IEnumerable<WdEntry> ListAllVersions(GameFileSystem fs) =>
        fs.Archives.SelectMany(a => a.Entries).Where(e => e.Name.EndsWith(".eco", StringComparison.OrdinalIgnoreCase));
}
