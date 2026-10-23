using Earth2150.Formats.Wd;
using Earth2150.Scripting;

namespace Earth2150.Mission;

/// <summary>
/// One setup combo box of a game type: the script's command <c>Combo{Number}</c> (1..6) with the labels of its
/// <c>button</c> enum (<see cref="EcoFile.GetCommandButton"/>): one translate id per choice and the title. The chosen
/// value lives in the script member at <see cref="MemberOffset"/>, which the original's setup reads back after every
/// change (EarnMoney's money combos adjust each other).
/// </summary>
public sealed record GameTypeOption(int Number, string TitleId, IReadOnlyList<string> ItemIds, int MemberOffset)
{
    public int Count => ItemIds.Count;
}

/// <summary>
/// A multiplayer or skirmish game type: a mission-class script in <c>Scripts\Gametypes\</c> (multiplayer) or
/// <c>Scripts\Gametypes\Single\</c> (single-player skirmish), as Earth2150.exe lists them (resource strings 6147/6148,
/// see docs/formats/ECO.md). Its setup options are the script's Combo commands; their values are what the original's
/// setup dialog leaves in the script's members: the Initialize command's defaults, then every change through ComboN.
/// At the start the game asks the script's RemoveUnits and RemoveResources events (Earth2150.exe 0x640706): true
/// removes the level's player units and buildings, or its ore.
/// </summary>
public sealed class GameType
{
    private const string Root = "scripts\\gametypes\\";
    private const int FirstCombo = 4;

    private GameType(string name, string? nameId, EcoFile script)
    {
        Name = name;
        NameId = nameId;
        Script = script;
        var options = new List<GameTypeOption>();
        for (var n = 1; n <= 6; n++)
        {
            if (script.GetCommandButton(FirstCombo + n - 1) is not { EnumItemCount: > 0 } button)
                continue;
            var labels = button.Labels;
            options.Add(new GameTypeOption(n, labels[^1] ?? "", labels.Take(button.EnumItemCount).Select(l => l ?? "").ToArray(), button.EnumMemberOffset));
        }

        Options = options;
        Defaults = Normalize(null);
    }

    /// <summary>The script's path below Scripts\Gametypes without ".eco": <c>Single\HarvestAndKill</c>, <c>Arena</c>.</summary>
    public string Name { get; }

    /// <summary>The name without the folder (<c>HarvestAndKill</c>).</summary>
    public string ShortName => Name[(Name.LastIndexOf('\\') + 1)..];

    /// <summary>A skirmish version (<c>Single\</c>).</summary>
    public bool IsSingle => Name.Contains('\\');

    /// <summary>The translate id the archive gives it (<c>translateGameTypeHarvestAndKill</c>), or null.</summary>
    public string? NameId { get; }

    public EcoFile Script { get; }

    /// <summary>The archive path of the script.</summary>
    public string ScriptPath => $"Scripts\\Gametypes\\{Name}.eco";

    /// <summary>The setup combos in command order (Combo1 first).</summary>
    public IReadOnlyList<GameTypeOption> Options { get; }

    /// <summary>The choices after the script's Initialize command, one per <see cref="Options"/> entry.</summary>
    public IReadOnlyList<int> Defaults { get; }

    /// <summary>
    /// The choices after changing option <paramref name="number"/> (1..6) to <paramref name="value"/>, starting from
    /// <paramref name="current"/> (null: the defaults), read back from the script as the original's dialog does.
    /// </summary>
    public int[] With(IReadOnlyList<int>? current, int number, int value)
    {
        var instance = Run(current);
        if (Options.FirstOrDefault(o => o.Number == number) is { } option)
            instance.ExecuteCommand(FirstCombo + option.Number - 1, Math.Clamp(value, 0, option.Count - 1));
        return Read(instance);
    }

    /// <summary>The choices the script ends up with for <paramref name="values"/> (out-of-range values clamped).</summary>
    public int[] Normalize(IReadOnlyList<int>? values) => Read(Run(values));

    /// <summary>The script's RemoveUnits and RemoveResources answers for these choices.</summary>
    public (bool RemoveUnits, bool RemoveResources) Removals(IReadOnlyList<int>? values)
    {
        var instance = Run(values);
        return Ask(instance);
    }

    /// <summary>
    /// Sets up a running instance of this game type as the original's dialog and start do: the Initialize command (the
    /// defaults), then Combo1..6 with the chosen values in command order, then the RemoveUnits and RemoveResources events.
    /// </summary>
    public (bool RemoveUnits, bool RemoveResources) Prepare(ScriptInstance instance, IReadOnlyList<int>? values)
    {
        Configure(instance, values);
        return Ask(instance);
    }

    private static (bool, bool) Ask(ScriptInstance instance)
    {
        var units = instance.RaiseEvent(EventRemoveUnits) is { } u && u != 0;
        var resources = instance.RaiseEvent(EventRemoveResources) is { } r && r != 0;
        return (units, resources);
    }

    private const int EventRemoveResources = 8, EventRemoveUnits = 9;

    private void Configure(ScriptInstance instance, IReadOnlyList<int>? values)
    {
        instance.Initialize();
        if (values == null)
            return;
        for (var i = 0; i < Options.Count && i < values.Count; i++)
            instance.ExecuteCommand(FirstCombo + Options[i].Number - 1, Math.Clamp(values[i], 0, Options[i].Count - 1));
    }

    private ScriptInstance Run(IReadOnlyList<int>? values)
    {
        var instance = ScriptInstance.Create(Script, SetupHost.Instance, MissionHandles.Mission, new ScriptOptions { DivideError = DivideErrorBehavior.ReturnZero });
        Configure(instance, values);
        return instance;
    }

    private int[] Read(ScriptInstance instance) =>
        Options.Select(o => Math.Clamp(o.MemberOffset + 4 <= Script.DataSize ? instance.GetVariable(o.MemberOffset) : 0, 0, o.Count - 1)).ToArray();

    /// <summary>The setup's script host: the commands and the two events only set members; any native returns 0.</summary>
    private sealed class SetupHost : IScriptHost
    {
        public static readonly SetupHost Instance = new();

        public int CallNative(in NativeCall call) => call.Function.ReturnsString ? call.ReturnString(string.Empty) : 0;
    }

    internal static GameType? Load(GameFileSystem fs, string name)
    {
        var entry = fs.Find($"{Root}{name}.eco");
        if (entry == null)
            return null;
        try
        {
            return new GameType(CanonicalName(entry.Name), entry.TranslationId, EcoLoader.FromEntry(entry));
        }
        catch (EcoFormatException)
        {
            return null;
        }
    }

    /// <summary><c>Scripts\gametypes\single\HarvestAndKill.eco</c> → <c>Single\HarvestAndKill</c>.</summary>
    private static string CanonicalName(string path)
    {
        var name = path.Replace('/', '\\');
        var at = name.IndexOf("gametypes\\", StringComparison.OrdinalIgnoreCase);
        name = at >= 0 ? name[(at + "gametypes\\".Length)..] : name;
        if (name.EndsWith(".eco", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        return name.StartsWith("single\\", StringComparison.OrdinalIgnoreCase) ? "Single\\" + name["single\\".Length..] : name;
    }

    internal static IEnumerable<string> List(GameFileSystem fs, bool single) =>
        fs.List(single ? Root + "single\\" : Root, ".eco")
            .Select(e => CanonicalName(e.Name))
            .Where(n => n.Contains('\\') == single);

    public override string ToString() => $"{Name} ({Options.Count} options)";
}

/// <summary>
/// The game types of an installation: <see cref="Skirmish"/> lists <c>Scripts\Gametypes\Single\*.eco</c> (2.8.7:
/// DestroyEnemyStructures, HarvestAndKill, UncleSam), <see cref="Multiplayer"/> <c>Scripts\Gametypes\*.eco</c> (Arena,
/// CaptureTheFlag, DestroyEnemyStructures, EarnMoney, HarvestAndKill, UncleSam). Built once per file system.
/// </summary>
public static class GameTypeCatalog
{
    /// <summary>"Kill'em all!" in single-player skirmish.</summary>
    public const string DefaultSkirmish = "Single\\HarvestAndKill";

    /// <summary>"Kill'em all!" in multiplayer.</summary>
    public const string DefaultMultiplayer = "HarvestAndKill";

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameFileSystem, Dictionary<string, GameType?>> Cache = new();

    public static IReadOnlyList<GameType> Skirmish(GameFileSystem fs) => All(fs, single: true);

    public static IReadOnlyList<GameType> Multiplayer(GameFileSystem fs) => All(fs, single: false);

    /// <summary>A game type by <see cref="GameType.Name"/> (case-insensitive, either path separator), or null.</summary>
    public static GameType? Find(GameFileSystem fs, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        var key = name.Trim().Replace('/', '\\');
        var cache = Cache.GetValue(fs, _ => new Dictionary<string, GameType?>(StringComparer.OrdinalIgnoreCase));
        lock (cache)
        {
            if (!cache.TryGetValue(key, out var type))
                cache[key] = type = GameType.Load(fs, key);
            return type;
        }
    }

    private static IReadOnlyList<GameType> All(GameFileSystem fs, bool single) =>
        GameType.List(fs, single).Select(n => Find(fs, n)).OfType<GameType>().ToList();
}
