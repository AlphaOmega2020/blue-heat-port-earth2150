using Earth2150.Mission;
using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;

namespace Earth2150.AI;

/// <summary>
/// Script directives: the original configures its built-in computer player through scripts (<see cref="AiDirectives"/>):
/// the computer-player script (<see cref="AiPlayerScript"/>; the mission's LoadScript, or the skirmish level's
/// <c>AIPlayers</c> script, <see cref="AttachScript"/>) and the mission's own AI calls. Honoured here: enabled, feature
/// bits (economy, base, research, building weapon refits, towers, units, defence, offence, rush), platoon sizes and
/// counts (<see cref="AiPlatoons"/>: smallest and largest attack, home guard; ships: <see cref="AiFleet"/>), attack
/// frequency (Hard's scripts switch it, pausing attacks for a while), preferred enemy, assemble and guard points,
/// attack orders, main targets, preferred target building types, unit limits and the level the script stands for.
/// Avoid and quarter points are recorded but not used: according to the SDK they are not implemented in the original
/// either. In a game without scripts nothing is switched off, there is no rush and the AI's own plans apply.
/// </summary>
public sealed partial class AiPlayer
{
    /// <summary>
    /// Where the directives come from. The default reads the existing script state of this player without creating
    /// any (null when no script ever addressed the player).
    /// </summary>
    public Func<AiDirectives?> DirectivesSource { get; set; } = null!;

    /// <summary>The computer-player script this AI runs itself (skirmish), or null (missions: the mission runtime runs it).</summary>
    public AiPlayerScript? Script { get; private set; }

    private AiDirectives? _directives;
    /// <summary>A script configures computer players in this game (campaign, scripted game types, skirmish scripts).</summary>
    private bool _scriptedGame;
    private int _attackOrdersSeen;
    private int _lastWaveTick = int.MinValue / 2;
    /// <summary>Last world tick the own script was stepped for (catch-up when <see cref="Update"/> skips ticks).</summary>
    private int _scriptTick;

    /// <summary>
    /// Runs <paramref name="script"/> for this player from now on (the skirmish levels' computer-player scripts): its first
    /// state ran when it was created (<see cref="AiPlayerScript.Start"/>), so it ticks from the next world tick, once per
    /// tick, before the AI decides. Deterministic like the AI itself (every lockstep peer and replay runs it the same).
    /// </summary>
    public void AttachScript(AiPlayerScript script)
    {
        Script = script;
        _scriptTick = World.Tick;
    }

    /// <summary>Steps the own script up to the current world tick.</summary>
    private void TickScript()
    {
        if (Script == null)
            return;
        while (_scriptTick < World.Tick)
        {
            _scriptTick++;
            Script.Tick();
        }
    }

    /// <summary>
    /// This player's directives if a script changed them (Revision &gt; 0). Untouched default state (which the
    /// simulation creates lazily) means "no directives".
    /// </summary>
    private AiDirectives? DefaultDirectives() =>
        World.Scripting.Players.FirstOrDefault(p => p.Player == Player)?.Ai is { Revision: > 0 } directives ? directives : null;

    private void ReadDirectives()
    {
        _directives = DirectivesSource();
        _scriptedGame = _directives != null || World.Scripting.Players.Any(p => p.Ai.Revision > 0);
        _platoons = AiPlatoons.From(_directives);
        _fleet = AiFleet.From(_directives);
        ApplyScriptLevel();
    }

    private AiPlatoons? _platoons;
    private AiFleet? _fleet;

    /// <summary>The behaviour script whose level was last applied (null: none yet).</summary>
    private string? _appliedScript;

    /// <summary>
    /// The computer-player script picks the computer player's level (<see cref="AiProfile.ForScript"/>): the campaign's
    /// <c>single\single*</c> scripts by GetDifficultyLevel, the skirmish scripts by the slot's level. Applied once per
    /// script change; deterministic (script state is world state, rebuilt the same way in replays and on every
    /// lockstep peer).
    /// </summary>
    private void ApplyScriptLevel()
    {
        var script = _directives?.Script;
        if (string.Equals(script, _appliedScript, StringComparison.Ordinal))
            return;
        _appliedScript = script;
        if (AiProfile.ForScript(script) is not { } level || level == Difficulty)
            return;
        Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s plays {level} (script {script})");
        Difficulty = level;
        Profile = AiProfile.For(level);
        _waveSize = Counters.WavesLaunched == 0 ? Profile.FirstWaveSize : Math.Clamp(_waveSize, Profile.FirstWaveSize, Profile.MaxWaveSize);
        if (_sectorSeen.Length > 0 && Counters.ScoutTrips == 0)
            _nextScoutTick = Profile.ScoutStartTick > 0 ? Profile.ScoutStartTick : int.MaxValue;
    }

    /// <summary>
    /// In a scripted game only slots the script enabled as computer players act (and only while their AI feature bit
    /// is on); without scripts every hosted AI plays.
    /// </summary>
    private bool Active => !_scriptedGame || (_directives is { Enabled: true } d && d.Has(AiFeatures.Enabled));

    /// <summary>Any of <paramref name="features"/> on (no directives: everything allowed).</summary>
    private bool Allowed(uint features) => _directives == null || (_directives.Features & features) != 0;

    private bool CanBuildEconomy => Allowed(AiFeatures.BuildMiningBuildings);
    private bool CanBuildBase => Allowed(AiFeatures.BuildBuildings & ~AiFeatures.BuildMiningBuildings);
    private bool CanBuildPower => Allowed(AiFeatures.BuildPowerBuildings);
    private bool CanBuildFactories => Allowed(AiFeatures.BuildCivilFactory | AiFeatures.BuildMilitaryFactory);
    private bool CanBuildResearchCentres => Allowed(AiFeatures.BuildResearchBuildings);
    private bool CanBuildSupplyCentre => Allowed(AiFeatures.BuildSupplyBuildings);
    private bool CanBuildShipyard => Allowed(AiFeatures.BuildShipyard);
    /// <summary>Defence towers along the approach and wall lines (aiDefenseTowers).</summary>
    private bool CanBuildTowers => Allowed(AiFeatures.DefenseTowers);
    /// <summary>Towers where the base is attacked (ai2BuildingTowers; the remake's coastal towers against ships).</summary>
    private bool CanBuildReactiveTowers => CanBuildTowers && (_directives == null || (_directives.Features2 & AiFeatures.Second_BuildingTowers) != 0);
    private bool CanBuildHarvesters => Allowed(AiFeatures.BuildMiningUnits);
    private bool CanControlHarvesters => Allowed(AiFeatures.ControlMiningUnits);
    private bool CanBuildBuilders => Allowed(AiFeatures.BuildBuilders);
    private bool CanBuildRepairers => Allowed(AiFeatures.BuildRepairers);
    private bool CanBuildSupplyUnits => Allowed(AiFeatures.BuildSupplyUnits);
    private bool CanDefend => Allowed(AiFeatures.ControlDefense);
    private bool CanAttack => Allowed(AiFeatures.ControlOffense);
    /// <summary>Chooses research itself (aiControlResearches).</summary>
    private bool CanResearch => Allowed(AiFeatures.ControlResearches);
    /// <summary>
    /// aiUpgradeCannons (0x20000000): every 200 ticks the original's computer player goes through its buildings and
    /// orders a new weapon for each hard point where its own choice differs (Earth2150.exe 0x582382, 0x58DD80, ChangeWeapon
    /// command 0x11B; the player's headquarters does the same with "Autoupgrade Gebäude/Waffen"). Its repair units never upgrade units.
    /// Here: <see cref="ThinkRefit"/>. Easy turns it off.
    /// </summary>
    private bool CanUpgradeCannons => Allowed(AiFeatures.UpgradeCannons);
    /// <summary>
    /// aiRush: attacks early: no waiting for <see cref="AiProfile.FirstAttackTick"/>, a half-full first
    /// platoon is enough and the defensive platoons go along (the original's attack routine).
    /// </summary>
    private bool Rush => _directives != null && _directives.Has(AiFeatures.Rush);

    private bool FeatureAllows(AiUnitDesign design) => design.Movement switch
    {
        MovementClass.Air => Allowed(AiFeatures.BuildHelicopters) && PlatoonsAllow(air: true),
        MovementClass.Naval => Allowed(AiFeatures.BuildShips),
        _ => Allowed(AiFeatures.BuildTanks) && PlatoonsAllow(air: false),
    };

    /// <summary>
    /// The platoon settings as a build list: a script that sizes only helicopter platoons gets aircraft, one that sizes
    /// only tank platoons gets ground units; otherwise both.
    /// </summary>
    private bool PlatoonsAllow(bool air)
    {
        if (_directives is not { } d || (d.MaxTankPlatoonSize > 0) == (d.MaxHelicopterPlatoonSize > 0))
            return true;
        return air ? d.MaxHelicopterPlatoonSize > 0 : d.MaxTankPlatoonSize > 0;
    }

    /// <summary>First surface point of a kind (lowest index), or null.</summary>
    private (int X, int Y)? DirectivePoint(AiPointKind kind) =>
        _directives?.Points.Where(p => p.Kind == kind && p.Z == 0).OrderBy(p => p.Index)
            .Select(p => ((int X, int Y)?)(p.X, p.Y)).FirstOrDefault();

    private IEnumerable<(int X, int Y)> DirectivePoints(AiPointKind kind) =>
        _directives?.Points.Where(p => p.Kind == kind && p.Z == 0).OrderBy(p => p.Index).Select(p => (p.X, p.Y)) ?? [];

    /// <summary>
    /// The ready units minus the home guard (the defensive platoons, <see cref="AiPlatoons.Guard"/> of the whole army:
    /// the ground and air units nearest home). <paramref name="ready"/> is ordered farthest from home first; the order is kept.
    /// </summary>
    private List<Unit> WithoutHomeGuard(List<Unit> ready)
    {
        if (RosterOn)
        {
            // The defensive platoons are real platoons now (AiPlatoonRoster; _homeGuard holds their members); with the rush
            // bit they go along.
            return Rush || _homeGuard.Count == 0 ? ready : ready.Where(u => !_homeGuard.Contains(u.Id)).ToList();
        }

        var kept = _homeGuard;
        kept.Clear();
        // With the rush bit the original sends the defensive platoons along with every attack.
        if (_platoons is not { } p || (p.GroundGuard == 0 && p.AirGuard == 0) || Rush)
            return ready;
        var airArmy = _army.Count(u => u.Stats.Movement == MovementClass.Air);
        int ground = p.Guard(_army.Count - airArmy, air: false), air = p.Guard(airArmy, air: true);
        for (var i = ready.Count - 1; i >= 0; i--)
        {
            var u = ready[i];
            if (u.Stats.Movement == MovementClass.Air ? air-- > 0 : ground-- > 0)
                kept.Add(u.Id);
        }

        return kept.Count == 0 ? ready : ready.Where(u => !kept.Contains(u.Id)).ToList();
    }

    private readonly HashSet<int> _homeGuard = [];

    /// <summary>Whether a unit was kept home as part of the defensive platoons at the last attack decision (diagnostics).</summary>
    public bool IsHomeGuard(int unitId) => _homeGuard.Contains(unitId);

    /// <summary>
    /// Ticks between two attack checks (SetMaxAttackFrequency; the original checks when the tick modulo it is 50, so 50 or
    /// less means none), used as the minimum time between waves; 0 = no limit.
    /// </summary>
    private int AttackInterval => _directives?.MaxAttackFrequency ?? 0;

    /// <summary>The preferred enemy if it is still hostile and owns anything.</summary>
    private int? DirectiveEnemy =>
        _directives?.Enemy is { } enemy && IsOpponent(enemy) &&
        (_enemyStructures.Any(e => e.Owner == enemy) || _enemyArmy.Any(e => e.Owner == enemy) || _enemyOther.Any(e => e.Owner == enemy))
            ? enemy
            : null;

    /// <summary>Main targets (scripted priority units) that are still alive and hostile.</summary>
    private IEnumerable<Unit> MainTargets() =>
        _directives?.MainTargets.Select(World.Find).Where(u => u is { IsAlive: true } && IsOpponent(u.Owner)).Cast<Unit>() ?? [];

    private readonly Dictionary<string, int> _buildingTypes = new(StringComparer.Ordinal);

    /// <summary>
    /// Enemy buildings of the types on the preference list (AddToPreferenceList; the original's attack routine searches
    /// them after the main targets; no shipped script uses it), as building type numbers of the rules
    /// (buildingPowerPlant = 1 ...).
    /// </summary>
    private IEnumerable<Unit> PreferredTargets(IEnumerable<Unit> structures)
    {
        if (_directives is not { PreferredBuildingTypes.Count: > 0 } d)
            return [];
        return structures.Where(s => d.PreferredBuildingTypes.Contains(BuildingTypeOf(s)));
    }

    private int BuildingTypeOf(Unit unit)
    {
        var type = unit.TypeId.Split('#')[0].Trim();
        if (!_buildingTypes.TryGetValue(type, out var value))
            _buildingTypes[type] = value = Core.GameAssets.Rules.Find(type)?.Model is EarthTool.PAR.Models.Building b ? (int)b.BuildingType : -1;
        return value;
    }

    /// <summary>
    /// Scripted attack orders (Attack / RussianAttack) are carried out at once with the units at hand: a unit target
    /// is attacked directly, a point is attack-moved to. An all-out order also takes the defenders.
    /// </summary>
    private void FollowAttackOrders()
    {
        if (_directives == null)
            return;
        var orders = _directives.Attacks;
        while (_attackOrdersSeen < orders.Count && _commandsLeft > 0)
        {
            var order = orders[_attackOrdersSeen];
            var units = _army.Where(u => RoleOf(u) is Role.Reserve || (order.AllOut && RoleOf(u) is Role.Defend or Role.Retreat))
                .Where(u => order.AllOut || u.Hp * 2 >= u.Stats.MaxHp).ToList();
            if (units.Count == 0)
            {
                // Nobody to send yet: keep the order for a minute, then drop it.
                if (World.Tick - order.Tick < 60 * SimWorld.TicksPerSecond)
                    return;
                _attackOrdersSeen++;
                continue;
            }

            units = WithPlatoonMates(units); // a platoon goes as a whole
            _attackOrdersSeen++;
            var target = order.TargetUnitId != 0 && World.Find(order.TargetUnitId) is { IsAlive: true } t && IsOpponent(t.Owner) ? t : null;
            var point = target?.Position.Cell ?? (order.X, order.Y);
            var owner = target?.Owner ?? _enemyStructures.Concat(_enemyArmy).OrderBy(e => AiMap.DistanceSquared(e.Position.Cell, point))
                .ThenBy(e => e.Id).FirstOrDefault()?.Owner ?? _targetOwner;
            var wave = new AttackWave
            {
                Id = _nextWaveId++, Units = units.Select(u => u.Id).ToList(), TargetId = target?.Id ?? 0, TargetOwner = owner,
                InitialStrength = Strength(units), TargetSince = World.Tick, TargetHpAtStart = target?.Hp ?? 0,
                Phase = target != null ? WavePhase.Attack : WavePhase.Gather, Staging = point, PhaseSince = World.Tick,
            };
            if (!(target != null ? Order(new AttackCommand(Player, wave.Units, target.Id)) : OrderMove(units, point, true)))
            {
                _attackOrdersSeen--; // nothing was sent (held back for a member on its way to rearm): the order is carried out at the next think
                return;
            }

            foreach (var u in units)
                _roles[u.Id] = Role.Wave;
            _waves.Add(wave);
            _lastWaveTick = World.Tick;
            Counters.NoteWave(World.Tick);
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s scripted {(order.AllOut ? "all-out " : "")}attack with {units.Count} units on {point}");
        }
    }
}
