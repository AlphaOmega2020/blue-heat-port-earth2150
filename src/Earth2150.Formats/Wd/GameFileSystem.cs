namespace Earth2150.Formats.Wd;

/// <summary>
/// Virtual file system over all WD archives of an installation. Base archives are mounted first,
/// then UpdateNNN.wd in ascending order, so patched files override the originals.
/// Paths are case-insensitive and accept either slash direction.
/// </summary>
public sealed class GameFileSystem : IDisposable
{
    private readonly List<WdArchive> _archives = [];
    private readonly Dictionary<string, WdEntry> _files = new(StringComparer.Ordinal);

    public string WdDirectory { get; }
    public IReadOnlyList<WdArchive> Archives => _archives;
    public IEnumerable<string> Paths => _files.Keys;

    private GameFileSystem(string wdDirectory)
    {
        WdDirectory = wdDirectory;
        foreach (var path in OrderArchives(Directory.GetFiles(wdDirectory, "*.wd")))
        {
            var archive = WdArchive.Open(path);
            _archives.Add(archive);
            foreach (var entry in archive.Entries)
                _files[Normalize(entry.Name)] = entry;
        }
    }

    /// <summary>Mounts the WDFiles folder of the given game directory.</summary>
    public static GameFileSystem Mount(string gameDirectory) =>
        new(System.IO.Path.Combine(gameDirectory, "WDFiles"));

    public static string Normalize(string path) => path.Replace('/', '\\').ToLowerInvariant();

    public bool Exists(string path) => _files.ContainsKey(Normalize(path));

    public WdEntry? Find(string path) => _files.GetValueOrDefault(Normalize(path));

    public byte[] Read(string path) =>
        Find(path)?.Read() ?? throw new FileNotFoundException($"'{path}' not found in game archives.");

    public byte[] ReadFramed(string path) =>
        Find(path) is { } e ? e.Archive.ReadFramed(e) : throw new FileNotFoundException($"'{path}' not found in game archives.");

    /// <summary>All entries whose (normalized) path starts with <paramref name="prefix"/> and ends with <paramref name="extension"/>.</summary>
    public IEnumerable<WdEntry> List(string prefix = "", string extension = "")
    {
        prefix = Normalize(prefix);
        extension = extension.ToLowerInvariant();
        return _files.Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal) && kv.Key.EndsWith(extension, StringComparison.Ordinal))
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => kv.Value);
    }

    private static IEnumerable<string> OrderArchives(IEnumerable<string> paths) =>
        paths.OrderBy(p => System.IO.Path.GetFileName(p).StartsWith("Update", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(p => System.IO.Path.GetFileName(p), StringComparer.OrdinalIgnoreCase);

    public void Dispose()
    {
        foreach (var archive in _archives)
            archive.Dispose();
    }
}
