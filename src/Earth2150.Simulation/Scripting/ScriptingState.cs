namespace Earth2150.Simulation.Scripting;

/// <summary>Attitude of one player towards another, as set by mission scripts (SetEnemy / SetNeutral / SetAlly).</summary>
public enum Relation
{
    Enemy,
    Neutral,
    Ally,
}

/// <summary>Per-player result decided by a mission script (Victory() / Defeat()).</summary>
public enum PlayerOutcome
{
    None,
    Victory,
    Defeat,
}

/// <summary>
/// State that original mission/campaign scripts set on the world: diplomacy, build permissions, script data shared
/// between scripts, computer-player directives and per-player results. Pure data; deterministic (all lookups are
/// keyed, all enumerations ordered).
/// </summary>
public sealed class ScriptingState
{
    private readonly SortedDictionary<int, PlayerScriptState> _players = new();
    private readonly Dictionary<(int From, int To), Relation> _relations = new();

    /// <summary>Per-player script state (created on first use).</summary>
    public PlayerScriptState Player(int player)
    {
        if (!_players.TryGetValue(player, out var state))
            _players[player] = state = new PlayerScriptState(player);
        return state;
    }

    /// <summary>All players a script has touched, ordered by id.</summary>
    public IReadOnlyCollection<PlayerScriptState> Players => _players.Values;

    /// <summary>
    /// How <paramref name="from"/> regards <paramref name="to"/>. Without a script decision different players are
    /// enemies and a player is its own ally.
    /// </summary>
    public Relation GetRelation(int from, int to) =>
        from == to ? Relation.Ally : _relations.TryGetValue((from, to), out var r) ? r : Relation.Enemy;

    /// <summary>Sets one direction of a relation (scripts set both directions explicitly when they want symmetry).</summary>
    public void SetRelation(int from, int to, Relation relation)
    {
        if (from != to)
            _relations[(from, to)] = relation;
    }

    /// <summary>Forgets every relation set (a world snapshot's diplomacy replaces them; SimWorld.Diplomacy).</summary>
    internal void ClearRelations() => _relations.Clear();

    /// <summary>Explicitly set relations, ordered (for UI, AI and save games).</summary>
    public IEnumerable<(int From, int To, Relation Relation)> Relations =>
        _relations.OrderBy(kv => kv.Key.From).ThenBy(kv => kv.Key.To).Select(kv => (kv.Key.From, kv.Key.To, kv.Value));

    /// <summary>Set by a mission script when the mission is decided (true = the local side won).</summary>
    public bool? MissionWon { get; set; }
}

/// <summary>Script-controlled state of one player.</summary>
public sealed class PlayerScriptState(int player)
{
    private readonly SortedDictionary<string, bool> _buildings = new(StringComparer.OrdinalIgnoreCase);
    private readonly SortedDictionary<int, int> _data = new();
    private readonly SortedDictionary<int, int> _units = new();

    public int Player { get; } = player;
    /// <summary>Display name set by a script (SetName), or null for the default.</summary>
    public string? Name { get; set; }
    /// <summary>Whether the player appears in end-of-mission statistics (EnableStatistics).</summary>
    public bool Statistics { get; set; } = true;
    /// <summary>The engine's limit before a script sets one (Earth2150.exe 0x46BBF6: enabled, 150,000 CR).</summary>
    public const int DefaultMilitaryUnitsLimit = 150_000;

    /// <summary>Whether the military unit limit applies (EnableMilitaryUnitsLimit; see SimWorld.UnitLimit).</summary>
    public bool MilitaryUnitsLimitEnabled { get; set; } = true;
    /// <summary>
    /// Military unit limit in credits (SetMilitaryUnitsLimit): what the player's military units may be worth together
    /// (SimWorld.UnitLimit; only with SimWorld.OriginalUnitLimit).
    /// </summary>
    public int MilitaryUnitsLimit { get; set; } = DefaultMilitaryUnitsLimit;
    public bool SendingToBaseEnabled { get; set; } = true;
    /// <summary>Whether the player may give its allies units (SetAllowGiveUnits, player+0x224; Arena turns it off). See SimWorld.Diplomacy.</summary>
    public bool AllowGiveUnits { get; set; } = true;
    /// <summary>Whether the player may give its allies credits (SetAllowGiveMoney, player+0x228; MoneyMoneyMoney turns it off).</summary>
    public bool AllowGiveMoney { get; set; } = true;
    public PlayerOutcome Outcome { get; set; }
    /// <summary>Configuration of the built-in computer player for this slot.</summary>
    public AiDirectives Ai { get; } = new();

    /// <summary>Whether a building type (PAR name, e.g. UCSBPP) may be built. Default: allowed.</summary>
    public bool IsBuildingEnabled(string buildingType) =>
        !_buildings.TryGetValue(buildingType, out var enabled) || enabled;

    public void SetBuildingEnabled(string buildingType, bool enabled) => _buildings[buildingType] = enabled;

    /// <summary>Explicit build permissions, ordered by type name.</summary>
    public IReadOnlyDictionary<string, bool> BuildingPermissions => _buildings;

    /// <summary>Shared integer slots (SetScriptData / GetScriptData), used to pass values between base and mission scripts.</summary>
    public int GetScriptData(int index) => _data.GetValueOrDefault(index);

    public void SetScriptData(int index, int value) => _data[index] = value;

    /// <summary>Every script data slot set so far, ordered by index (campaign carry-over between missions).</summary>
    public IReadOnlyDictionary<int, int> ScriptData => _data;

    /// <summary>Shared unit slots (SetScriptUnit / GetScriptUnit); values are unit ids (0 = none).</summary>
    public int GetScriptUnit(int index) => _units.GetValueOrDefault(index);

    public void SetScriptUnit(int index, int unitId) => _units[index] = unitId;

    /// <summary>Every script unit slot set so far, ordered by index (unit ids; carried with a world snapshot).</summary>
    public IReadOnlyDictionary<int, int> ScriptUnits => _units;
}
