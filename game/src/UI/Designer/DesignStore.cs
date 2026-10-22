using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Rendering;
using Godot;

namespace Earth2150.UI.Designer;

/// <summary>
/// The player's own unit designs for all factions, kept in <c>user://designs.json</c> (format: <see cref="DesignFile"/>).
/// Loaded on first use; entries that are no longer legal under <see cref="DesignRules"/> (other rules, mods) are
/// skipped. Nothing is written when the game runs with "--no-save" (edits then live for this run only).
/// One design per blueprint and faction: saving an existing blueprint renames it.
/// <para>
/// Hook for computer players: <see cref="For"/> lists a faction's designs and <see cref="Rules"/> answers which parts fit
/// which chassis (e.g. to generate designs instead of the fixed objdef samples).
/// </para>
/// </summary>
public static class DesignStore
{
    public const string FilePath = "user://designs.json";

    private static List<CustomDesign>? _designs;
    private static DesignRules? _rules;

    /// <summary>Raised after a design was saved, renamed or deleted.</summary>
    public static event Action? Changed;

    /// <summary>Changes with every edit (production trays rebuild when it does).</summary>
    public static int Version { get; private set; }

    /// <summary>Designer rules for the loaded parameters (rebuilt when <see cref="GameAssets.Rules"/> is reloaded).</summary>
    public static DesignRules Rules => _rules is { } r && ReferenceEquals(r.Rules, GameAssets.Rules) ? r : _rules = new DesignRules(GameAssets.Rules);

    public static IReadOnlyList<CustomDesign> All => _designs ??= Load();

    /// <summary>Designs of one faction in the order they were created.</summary>
    public static IReadOnlyList<CustomDesign> For(ParFaction faction) => All.Where(d => d.Faction == faction).ToList();

    public static CustomDesign? Find(string blueprint) => All.FirstOrDefault(d => d.Blueprint == blueprint);

    /// <summary>Adds a legal design, or renames the existing design with the same blueprint. Returns the stored entry.</summary>
    public static CustomDesign Save(ParFaction faction, string name, string blueprint)
    {
        var list = (List<CustomDesign>)All;
        var design = new CustomDesign(faction, name.Trim(), blueprint);
        var index = list.FindIndex(d => d.Faction == faction && d.Blueprint == blueprint);
        if (index >= 0)
            list[index] = design;
        else
            list.Add(design);
        Commit();
        return design;
    }

    public static void Delete(CustomDesign design)
    {
        if (((List<CustomDesign>)All).RemoveAll(d => d.Faction == design.Faction && d.Blueprint == design.Blueprint) > 0)
            Commit();
    }

    /// <summary>
    /// <paramref name="name"/>, or with the faction's original constructor suffix (translateConstructorSuffixesED:
    /// "A2-5", "Delta3-6", ...) or a number when another design of the faction already uses it.
    /// </summary>
    public static string UniqueName(ParFaction faction, string name, string? ownBlueprint = null)
    {
        bool Taken(string n) => All.Any(d => d.Faction == faction && d.Blueprint != ownBlueprint && string.Equals(d.Name, n, StringComparison.OrdinalIgnoreCase));
        if (!Taken(name))
            return name;
        var key = $"translateConstructorSuffixes{faction}";
        var suffixes = GameAssets.Translate(key) is var text && text != key ? text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
        foreach (var suffix in suffixes)
        {
            if (!Taken($"{name} {suffix}"))
                return $"{name} {suffix}";
        }

        for (var n = 2; ; n++)
        {
            if (!Taken($"{name} {n}"))
                return $"{name} {n}";
        }
    }

    private static void Commit()
    {
        Version++;
        Write();
        Changed?.Invoke();
    }

    private static List<CustomDesign> Load()
    {
        if (!Godot.FileAccess.FileExists(FilePath))
            return [];
        var warnings = new List<string>();
        var list = DesignFile.Parse(Godot.FileAccess.GetFileAsString(FilePath), warnings);
        // Rules or mods may have changed since the design was saved.
        list.RemoveAll(d =>
        {
            var issues = Rules.Check(d.Blueprint);
            if (issues.Count == 0 && UnitComposer.FactionOf(d.Blueprint) == d.Faction)
                return false;
            warnings.Add($"skipped '{d.Name}' ({d.Blueprint}): {string.Join(", ", issues.Select(i => i.Problem))}");
            return true;
        });
        foreach (var warning in warnings)
            GD.PushWarning($"{FilePath}: {warning}");
        return list;
    }

    private static void Write()
    {
        if (RunFlags.NoSave)
            return;
        using var file = Godot.FileAccess.Open(FilePath, Godot.FileAccess.ModeFlags.Write);
        if (file == null)
        {
            GD.PushWarning($"{FilePath} could not be written: {Godot.FileAccess.GetOpenError()}");
            return;
        }

        file.StoreString(DesignFile.Serialize(All));
    }
}
