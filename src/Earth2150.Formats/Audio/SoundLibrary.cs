using Earth2150.Formats.Wd;

namespace Earth2150.Formats.Audio;

/// <summary>
/// All sound events of an install: every <c>Sounds\*.wpk</c> (Update002.wd replaces all 283 with identical copies)
/// plus <c>waveloop.inf</c>, resolved against the waves in <c>Wave22kH.wd</c>.
/// <para>
/// 617 of the 2000 pack references (all TALK_* voice variants of groups 2/3, a few of group 1) name waves that are
/// not shipped; the original engine evidently skips them, so <see cref="Pick"/> only chooses existing waves.
/// The 16 <c>Wave22kH\interface\*.wav</c> UI sounds are not in any pack; they are referenced by name from the
/// interface <c>dialogs*.dat</c> files (e.g. <c>moveInED</c>, <c>ButtonMM</c>).
/// </para>
/// </summary>
public sealed class SoundLibrary
{
    public const string PackDirectory = "Sounds";

    /// <summary>Folder (inside Wave22kH.wd) that pack wave paths are relative to.</summary>
    public const string WaveRoot = "Wave22kH";

    private readonly GameFileSystem _fs;
    private readonly Dictionary<string, SoundPack> _packs;

    public IReadOnlyDictionary<string, SoundPack> Packs => _packs;
    public WaveLoopTable Loops { get; }

    private SoundLibrary(GameFileSystem fs, Dictionary<string, SoundPack> packs, WaveLoopTable loops)
    {
        _fs = fs;
        _packs = packs;
        Loops = loops;
    }

    public static SoundLibrary Load(GameFileSystem fs)
    {
        var packs = new Dictionary<string, SoundPack>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in fs.List(PackDirectory + "\\", ".wpk"))
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(entry.Name);
            packs[name] = SoundPack.Parse(entry.Read(), name);
        }

        return new SoundLibrary(fs, packs, WaveLoopTable.Load(fs));
    }

    public bool TryGetPack(string name, out SoundPack pack) => _packs.TryGetValue(name, out pack!);

    /// <summary>Archive path of a pack wave, e.g. <c>Wave22kH\EXPL\Ex_Bild4.wav</c>.</summary>
    public static string ResolveWavePath(string wavePath) => $@"{WaveRoot}\{wavePath}";

    public static string ResolveWavePath(SoundPackEntry entry) => ResolveWavePath(entry.WavePath);

    public bool WaveExists(SoundPackEntry entry) => _fs.Exists(ResolveWavePath(entry));

    public byte[] ReadWave(SoundPackEntry entry) => _fs.Read(ResolveWavePath(entry));

    /// <summary>Variants of a pack whose wave file exists. <paramref name="group"/> &lt; 0 means all groups.</summary>
    public IReadOnlyList<SoundPackEntry> AvailableEntries(SoundPack pack, int group = -1) =>
        (group < 0 ? pack.Entries : pack.Groups[group]).Where(WaveExists).ToList();

    /// <summary>Random existing variant of <paramref name="packName"/> (falls back to all groups when the requested one is empty).</summary>
    public SoundPackEntry? Pick(string packName, Random random, int group = -1)
    {
        if (!_packs.TryGetValue(packName, out var pack))
            return null;

        var candidates = AvailableEntries(pack, group);
        if (candidates.Count == 0 && group >= 0)
            candidates = AvailableEntries(pack);
        return candidates.Count == 0 ? null : candidates[random.Next(candidates.Count)];
    }

    /// <summary>Pack references whose wave is not shipped.</summary>
    public IEnumerable<(SoundPack Pack, SoundPackEntry Entry)> MissingWaves() =>
        _packs.Values.SelectMany(p => p.Entries.Where(e => !WaveExists(e)).Select(e => (p, e)));
}
