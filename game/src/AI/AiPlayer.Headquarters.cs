using Earth2150.Simulation;
using Earth2150.Simulation.Units;

namespace Earth2150.AI;

/// <summary>
/// The headquarters' automation for a human player (the original's HQ commands, Simulation.SimWorld.Power): each mode a
/// powered headquarters runs switches one part of the player's own computer player on (Earth2150.exe 0x4CFB30 →
/// 0x58E010), which this AI in assistant mode (<see cref="Assistant"/>) does with the computer player's modules:
/// <list type="bullet">
/// <item>"Forschung" (aiControlResearches 0x1000): <see cref="ThinkResearch"/>, the computer player's research choice.</item>
/// <item>"Autoupgrade" (aiUpgradeCannons 0x20000000): the buildings' weapon upgrade every 200 ticks while the money is
/// there (<see cref="AiRefit.BuildingRefits"/>).</item>
/// <item>"Verteidigung" (aiControlDefense 0x2000, "Automatische Basisverteidigung durch Platoons"): the port sends the
/// player's idle combat units near the base against enemies that come within the defence radius of a building, and
/// back to where they stood afterwards; units the player gave orders are left alone.</item>
/// <item>"Konstruktion" (feature 0x2, the computer player's unit designs, 0x57A6D5): the designs are offered in the
/// factories' trays (UI.HudCatalog.AutoDesigns); nothing to command here.</item>
/// </list>
/// It never builds, sells, produces or attacks, and the player's units keep their human unit scripts. Deterministic and
/// hosted on every lockstep peer like the computer players (<see cref="HeadquartersAI"/>).
/// </summary>
public sealed partial class AiPlayer
{
    /// <summary>Works for a human player's headquarters automation only (see this file).</summary>
    public bool Assistant { get; }

    /// <summary>Units the defence sent out: id → the cell they stood on.</summary>
    private readonly Dictionary<int, (int X, int Y)> _defenders = [];

    /// <summary>The modes the assistant ran at its last decision (diagnostics, QA).</summary>
    public HeadquartersMode AssistedModes { get; private set; }

    /// <summary>An assistant for a human player's headquarters automation (no computer unit scripts, no own plans).</summary>
    public static AiPlayer ForHeadquarters(SimWorld world, int player, FactionCatalog catalog) =>
        new(world, player, catalog, AiDifficulty.Normal, assistant: true);

    private void ThinkAssistant()
    {
        AssistedModes = World.ActiveHeadquartersModes(Player);
        if (AssistedModes == HeadquartersMode.None && _defenders.Count == 0)
            return;
        _commandsLeft = Profile.MaxCommandsPerThink;
        _reserve = 0;
        _criticalReserve = false;
        Snapshot();
        if (_structures.Count == 0)
            return;
        if (!_homeKnown || World.Tick - _lastMapRefresh >= 30 * SimWorld.TicksPerSecond)
        {
            _lastMapRefresh = World.Tick;
            UpdateHome();
        }

        if (AssistedModes.HasFlag(HeadquartersMode.Research))
            ThinkResearch();
        if (AssistedModes.HasFlag(HeadquartersMode.CannonsAuto))
            AssistRefits();
        AssistDefence(AssistedModes.HasFlag(HeadquartersMode.Defence));
    }

    /// <summary>"Autoupgrade": the computer player's building refits (aiUpgradeCannons), no repair-unit orders.</summary>
    private void AssistRefits()
    {
        if (World.Tick - _lastRefitTick < AiRefit.Interval)
            return;
        _lastRefitTick = World.Tick;
        foreach (var (command, cost, _) in AiRefit.BuildingRefits(World, Player, Math.Max(_money, 0)))
        {
            if (!Order(command))
                return;
            _money -= cost;
        }
    }

    /// <summary>
    /// "Verteidigung": idle armed units within reach of an enemy that came near the player's buildings attack-move to it;
    /// when no enemy is near any more, those still on that order return to where they stood.
    /// </summary>
    private void AssistDefence(bool on)
    {
        // Units the player has given other orders since are the player's again.
        foreach (var id in _defenders.Keys.ToList())
        {
            if (World.Find(id) is not { IsAlive: true } unit || unit.Owner != Player || !(unit.AttackMoving || unit.Order == UnitOrder.Attack || unit.Order == UnitOrder.Idle))
                _defenders.Remove(id);
        }

        var radius = Profile.DefenceRadius;
        Unit? threat = null;
        if (on)
        {
            foreach (var enemy in _enemyArmy)
            {
                if (!World.IsVisibleTo(Player, enemy) || enemy.IsAirborne && !_army.Any(u => u.Weapons.Any(w => w.Stats.CanTargetAir)))
                    continue;
                if (_structures.Any(s => AiMap.Distance(s.Position.Cell, enemy.Position.Cell) <= radius) &&
                    (threat == null || AiMap.DistanceSquared(enemy.Position.Cell, _home) < AiMap.DistanceSquared(threat.Position.Cell, _home)))
                    threat = enemy;
            }
        }

        if (threat != null)
        {
            var idle = _army.Where(u => u.Order == UnitOrder.Idle && !u.IsDisabled && !_defenders.ContainsKey(u.Id) &&
                                        AiMap.Distance(u.Position.Cell, threat.Position.Cell) <= radius + 12 &&
                                        (!threat.IsAirborne || u.Weapons.Any(w => w.Stats.CanTargetAir)))
                .OrderBy(u => u.Id).ToList();
            if (idle.Count == 0)
                return;
            if (!Order(new AttackMoveCommand(Player, idle.Select(u => u.Id).ToList(), threat.Position.Cell.X, threat.Position.Cell.Y)))
                return;
            foreach (var u in idle)
                _defenders[u.Id] = u.Position.Cell;
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s HQ defence: {idle.Count} units against {threat.TypeId} at {threat.Position.Cell}");
            return;
        }

        // Back to their places, a few at a time.
        foreach (var (id, origin) in _defenders.OrderBy(e => e.Key).ToList())
        {
            if (World.Find(id) is not { } unit || unit.Order != UnitOrder.Idle && !unit.AttackMoving)
                continue;
            _defenders.Remove(id);
            if (AiMap.Distance(unit.Position.Cell, origin) > 2 && !Order(new MoveCommand(Player, [id], origin.X, origin.Y)))
                return;
        }
    }
}
