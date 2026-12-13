using Earth2150.Camera;
using Earth2150.Campaigns;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Mission;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Audio;

/// <summary>
/// Spoken feedback for the local player from the original voice tables (<see cref="VoiceCatalog"/>), played through
/// <see cref="AudioService.PlayVoice"/> (Voice bus, never overlapping):
/// <list type="bullet">
/// <item>Unit responses (TALK packs): SELECTED when units are selected, MOVING / ATTACK / COMMAND for orders, ENEMY when
/// a unit spots an enemy, HELP when a unit is badly damaged or under heavy fire. One unit speaks for a group, and its
/// health picks the variant group (calm, tense, shouting). A unit line cuts an older unit line; while other speech plays,
/// acknowledgements are dropped and reports queue.</item>
/// <item>Advisor messages (EDM/UCM/LCM of the player's faction): base, building and spaceport under attack, low credits,
/// low power, production started/completed/cancelled, construction and research complete, unit and building lost,
/// enemy base located. Each keeps its original minimum repeat interval, queues behind the current line, adds a German
/// line to the HUD feedback where the HUD shows none of its own, and gives way to mission messages
/// (<see cref="HoldAdvisor"/>).</item>
/// </list>
/// Space goes back through the places of the last three alerts (attack, loss, sighting, artefact) with the original's stepping
/// (<see cref="AlertPlaces"/>; which lines have a place differs in part, see AUDIO_TEXT.md). The advisor's lines,
/// sightings and calls for help also go into the message history (<see cref="HudMessageLog"/>), with unit voices off too.
/// Created by Main.SetupGameplay. Debug: "--voice-log" prints every decision; "--voice-demo" runs a scripted sequence
/// for hidden test runs (VoicePresenter.Demo.cs).
/// </summary>
public partial class VoicePresenter : Node
{
    /// <summary>Whether units answer selections and orders and report enemies and damage (for the options page).</summary>
    public static bool UnitVoicesEnabled { get; set; } = true;

    /// <summary>Whether the advisor speaks (for the options page). Its HUD lines are shown either way.</summary>
    public static bool AdvisorEnabled { get; set; } = true;

    public static VoicePresenter? Instance { get; private set; }

    private const int Tps = SimWorld.TicksPerSecond;
    private const int Never = -1_000_000;
    private const ulong SelectedThrottleMs = 600;
    private const ulong OrderThrottleMs = 250;
    /// <summary>Events in the first seconds (initial vision, starting power balance) are taken as the starting state.</summary>
    private const int WarmupTicks = 5 * Tps;
    private const int EnemyCooldownTicks = 20 * Tps;
    /// <summary>An enemy out of sight this long is a new contact when seen again.</summary>
    private const int ContactForgetTicks = 60 * Tps;
    private const int HelpUnitCooldownTicks = 30 * Tps;
    private const int HelpCooldownTicks = 8 * Tps;
    private const int HeavyFireWindowTicks = 5 * Tps;
    private const float HeavyFireFraction = 0.3f;
    private const float BadlyDamagedFraction = 0.35f;
    /// <summary>Hits on buildings with the same message closer together than this belong to one ongoing attack.</summary>
    private const int OngoingAttackTicks = 15 * Tps;
    private const int FactoryWaitTicks = 2 * Tps;
    /// <summary>Reminders for a lasting shortage (power, credits) come at this multiple of the message's repeat interval.</summary>
    private const int ReminderFactor = 3;
    private const double MissionHoldSeconds = 8;
    private const int BaseRadius = 10;
    private const int BaseNeighbours = 3;

    private static readonly bool LogDecisions = OS.GetCmdlineUserArgs().Any(a => a == "--voice-log" || a.StartsWith("--voice-demo", StringComparison.Ordinal));

    private readonly record struct OwnUnit(bool Structure, bool Works);

    private readonly HashSet<int> _selection = [];
    private readonly Dictionary<AdvisorEvent, int> _advisorTick = [];
    /// <summary>The last hit on a building of each attack message (base, lone building, space port).</summary>
    private readonly Dictionary<AdvisorEvent, int> _structureHitTick = [];
    private readonly Dictionary<int, OwnUnit> _own = [];
    private readonly Dictionary<int, (int Count, int WaitingSince)> _factories = [];
    private readonly SightingMemory _seen = new();
    private readonly Dictionary<int, int> _helpTick = [];
    private readonly Dictionary<int, Queue<(int Tick, int Amount)>> _hits = [];
    private readonly Dictionary<string, bool> _hasWaves = new(StringComparer.OrdinalIgnoreCase);
    private VoiceCatalog _catalog = null!;
    private ParFaction _faction;
    private MissionBridge? _mission;
    private bool _missionChecked, _lowPower, _ended;
    private int _startTick, _lastEnemyTick = Never, _lastHelpTick = Never;
    private ulong _lastSelectedMs, _lastOrderMs, _holdUntilMs;

    public SimulationView View { get; set; } = null!;
    public SelectionController Selection { get; set; } = null!;
    /// <summary>Receives the German feedback lines (optional).</summary>
    public GameHud? Hud { get; set; }
    /// <summary>For the on-screen test and the jump to the last alerts (optional).</summary>
    public RtsCamera? Camera { get; set; }
    public int Player { get; set; }

    /// <summary>
    /// Where the last attacks, losses, enemy sightings and artefacts happened (Space goes through them). The base world's presenter
    /// of a campaign mission gets the mission's: the player has one list for both worlds.
    /// </summary>
    public AlertPlaces Alerts { get; init; } = new();

    /// <summary>The clock of <see cref="Alerts"/>: the ticks of the world that leads (the mission's, when two run side by side).</summary>
    public int AlertTick => (View.Leader ?? View).World.Tick;

    public override void _Ready()
    {
        Instance = this;
        _catalog = VoiceCatalog.Default;
        _faction = Hud?.Faction ?? MajorityFaction();
        _startTick = View.World.Tick;
        View.TickEvents += OnTickEvents;
        Selection.SelectionChanged += OnSelectionChanged;
        Selection.OrderIssued += OnOrderIssued;
        StartDemo();
    }

    public override void _ExitTree()
    {
        if (Instance == this)
            Instance = null;
        View.TickEvents -= OnTickEvents;
        Selection.SelectionChanged -= OnSelectionChanged;
        Selection.OrderIssued -= OnOrderIssued;
        if (_mission != null)
            _mission.Runtime.MessageAdded -= OnMissionMessage;
    }

    /// <summary>
    /// Keeps the advisor silent for a while (its HUD lines still show), e.g. while a scripted mission message is shown or
    /// spoken. Mission briefings and message boxes do this automatically.
    /// </summary>
    public void HoldAdvisor(double seconds) => _holdUntilMs = Math.Max(_holdUntilMs, Time.GetTicksMsec() + (ulong)(seconds * 1000));

    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunFlags.IgnoreInput || Camera == null || @event is not InputEventKey { Pressed: true, Echo: false } key ||
            !InputBindings.Is(KeyActions.JumpToAlert, key) || Alerts.Step(AlertTick) is not { } alert)
            return;
        Show(alert, Camera);
        GetViewport().SetInputAsHandled();
    }

    /// <summary>Moves the camera to an alert's place, changing to its world and its layer too (as Earth2150.exe 0x485C70).</summary>
    private static void Show(AlertPlace alert, RtsCamera camera)
    {
        var at = new Vector3(alert.Position.X.ToFloat(), 0, alert.Position.Y.ToFloat());
        // While a switch is under way the world shown is not the one the player is going to: the place goes to the switch.
        if (CampaignWorlds.Current is { HasMission: true } worlds && (alert.InBase != worlds.BaseShown || worlds.Switching))
        {
            worlds.SwitchTo(alert.InBase, at, alert.Layer);
            return;
        }

        camera.LookAtPoint(at, instant: false);
        LayerView.Active?.RequestLayer(alert.Layer);
    }

    /// <summary>A spot in this presenter's world as the place of an alert.</summary>
    private AlertPlace PlaceOf(FixVec2 position, int layer) =>
        new(CampaignWorlds.Current is { HasMission: true } worlds && worlds.BaseWorld == View.World, layer, position);

    // ------------------------------------------------------------------ selection and orders

    private void OnSelectionChanged()
    {
        var selected = Selection.SelectedIds.Select(View.World.Find).OfType<Unit>()
            .Where(u => u.IsAlive && u.Owner == Player && !u.IsStructure).ToList();
        var added = selected.Where(u => !_selection.Contains(u.Id)).ToList();
        var onlyRemoved = added.Count == 0 && selected.Count < _selection.Count;
        _selection.Clear();
        foreach (var unit in selected)
            _selection.Add(unit.Id);

        // Units answer being picked (or picked again), not being dropped from the selection.
        var now = Time.GetTicksMsec();
        if (selected.Count == 0 || onlyRemoved)
            return;
        if (now - _lastSelectedMs < SelectedThrottleMs)
        {
            Log($"unit {UnitVoiceEvent.Selected}: throttled ({now - _lastSelectedMs} ms after the last one)");
            return;
        }

        if (Leader(added.Count > 0 ? added : selected, UnitVoiceEvent.Selected) is { } speaker &&
            Say(UnitVoiceEvent.Selected, speaker, $"{selected.Count} selected"))
            _lastSelectedMs = now;
    }

    private void OnOrderIssued(Command order)
    {
        if (order.Player != Player)
            return;
        var (ids, voice) = order switch
        {
            MoveCommand move => (move.UnitIds, UnitVoiceEvent.Moving),
            AttackCommand attack => (attack.UnitIds, UnitVoiceEvent.Attack),
            AttackMoveCommand attackMove => (attackMove.UnitIds, UnitVoiceEvent.Attack),
            StopCommand stop => (stop.UnitIds, UnitVoiceEvent.Command),
            LandCommand land => (land.UnitIds, UnitVoiceEvent.Command),
            HarvestCommand harvest => (harvest.UnitIds, UnitVoiceEvent.Command),
            SetContainerSourceCommand source => (source.UnitIds, UnitVoiceEvent.Command),
            SetContainerDestinationCommand destination => (destination.UnitIds, UnitVoiceEvent.Command),
            SetHarvestPointCommand point => (point.UnitIds, UnitVoiceEvent.Command),
            BuildCommand build => (build.BuilderIds, UnitVoiceEvent.Command),
            AssistBuildCommand assist => (assist.BuilderIds, UnitVoiceEvent.Command),
            BuildWallCommand wall => (wall.BuilderIds, UnitVoiceEvent.Command),
            BuildBridgeCommand bridge => (bridge.BuilderIds, UnitVoiceEvent.Command),
            // Repair and supply (SimWorld.Support): the units answer with their COMMAND line.
            RepairCommand repair => (repair.UnitIds, UnitVoiceEvent.Command),
            SetAutoRepairCommand autoRepair => (autoRepair.UnitIds, UnitVoiceEvent.Command),
            SupplyCommand supply => (supply.UnitIds, UnitVoiceEvent.Command),
            RequestSupplyCommand request => (request.UnitIds, UnitVoiceEvent.Command),
            FetchSupplyCommand fetch => (fetch.UnitIds, UnitVoiceEvent.Command),
            _ => ((IReadOnlyList<int>?)null, UnitVoiceEvent.Command),
        };
        var now = Time.GetTicksMsec();
        if (ids is not { Count: > 0 } || now - _lastOrderMs < OrderThrottleMs)
            return;
        var units = ids.Select(View.World.Find).OfType<Unit>().Where(u => u.IsAlive && u.Owner == Player).ToList();
        if (Leader(units, voice) is { } speaker && Say(voice, speaker, order.GetType().Name))
            _lastOrderMs = now;
    }

    /// <summary>
    /// The unit that speaks for a group: the most common voice set among the units that have a line for the event
    /// (combat sets before civil ones), and its lowest id.
    /// </summary>
    private Unit? Leader(IEnumerable<Unit> units, UnitVoiceEvent voice) => units
        .Select(u => (Unit: u, Set: _catalog.VoiceOf(u.TypeId)))
        .Where(x => x.Set?.Pack(voice) is { } pack && HasWaves(pack))
        .GroupBy(x => x.Set!.Name)
        .OrderBy(g => g.First().Set!.IsCivil)
        .ThenByDescending(g => g.Count())
        .ThenBy(g => g.Min(x => x.Unit.Id))
        .Select(g => g.MinBy(x => x.Unit.Id).Unit)
        .FirstOrDefault();

    // ------------------------------------------------------------------ simulation events

    /// <summary>The last unit of a platoon that was just lost (0 = none); its own "unit lost" line is skipped.</summary>
    private int _platoonLostUnit;

    private void OnTickEvents(IReadOnlyList<SimEvent> events)
    {
        if (_ended)
            return;
        if (!_missionChecked)
            HookMission();

        var world = View.World;
        HashSet<int>? produced = null;
        foreach (var e in events)
        {
            switch (e)
            {
                case UnitDamaged damaged:
                    OnDamaged(damaged);
                    break;
                case UnitDestroyed destroyed:
                    OnDestroyed(destroyed);
                    break;
                case UnitProduced made when world.Find(made.FactoryId)?.Owner == Player:
                    (produced ??= []).Add(made.FactoryId);
                    if (world.Find(made.UnitId) is { } unit)
                        Advise(AdvisorEvent.ProductionCompleted, UiText.F("Einheit fertig: {0}", HudCatalog.DisplayName(unit.TypeId)), HudStyle.Good);
                    break;
                // The HUD shows its own lines for finished buildings, research and rejected orders.
                case ConstructionCompleted built when world.Find(built.StructureId) is { } building && building.Owner == Player &&
                                                     building.Stats.Works == WorksKind.None:
                    Advise(AdvisorEvent.ProductionCompleted);
                    break;
                case ResearchCompleted research when research.Player == Player:
                    Advise(AdvisorEvent.ResearchComplete);
                    break;
                // Platoons (issue #10): the computer players' platoons stay silent (only the local player's events are announced).
                case PlatoonCreated made when made.Owner == Player:
                    Advise(AdvisorEvent.PlatoonCreated, UiText.F("Zug gebildet: {0}", HudCatalog.PlatoonName(_faction, made.Banner, made.Number)), HudStyle.Good);
                    break;
                case PlatoonDisbanded gone when gone.Owner == Player:
                    Advise(AdvisorEvent.PlatoonDisbanded, UiText.F("Zug aufgelöst: {0}", HudCatalog.PlatoonName(_faction, gone.Banner, gone.Number)), HudStyle.TextDim);
                    break;
                case PlatoonLost lost when lost.Owner == Player:
                    _platoonLostUnit = lost.LastUnitId; // the line for that unit's loss would be a second one for the same event
                    Advise(AdvisorEvent.PlatoonLost, UiText.F("Zug verloren: {0}", HudCatalog.PlatoonName(_faction, lost.Banner, lost.Number)), HudStyle.Bad, PlaceOf(lost.At, lost.Layer));
                    break;
                case CommandRejected rejected when rejected.Player == Player && rejected.Reason == "not enough credits":
                    Advise(AdvisorEvent.LowMaterials);
                    break;
                case ArtefactTaken taken when taken.Player == Player:
                    OnArtefactTaken(taken);
                    break;
                case PlayerDefeated defeated when defeated.Player == Player:
                    End("defeated");
                    return;
                case PlayerWon won when won.Player == Player:
                    End("won");
                    return;
            }
        }

        TrackOwnUnits();
        UpdateFactories(produced);
        if (world.Tick % SimWorld.VisionInterval == 0)
        {
            UpdateSightings();
            UpdateArtefactSightings();
        }
        if (world.Tick % Tps == 0)
            UpdatePower();
        DemoTick();
    }

    /// <summary>What the player has seen of this world, for a save game.</summary>
    public string SeenToJson() => _seen.ToJson(Player, View.World.Tick - ContactForgetTicks);

    /// <summary>
    /// A save was loaded: the player knows what they had seen before saving (<see cref="SeenToJson"/>). The fast-forward ran
    /// without this node (<see cref="SimulationView.IsSimulationSide"/>), so all in sight would be reported again otherwise.
    /// Without it (<paramref name="json"/> null: a save from an older build, or one that replayed differently, whose ids may
    /// now be other units' and artefacts'; or another player's): what is in sight now is taken as known, except in
    /// a world that is not shown (a campaign's home base next to a mission), where no sighting is reported until it is.
    /// </summary>
    public void RestoreSeen(string? json)
    {
        var restored = _seen.Restore(json, Player, View.World.Tick);
        if (!restored && View.Presenting)
        {
            UpdateSightings(known: true);
            UpdateArtefactSightings(known: true);
        }

        Log($"loaded, seen before ({(restored ? "from the save" : "not from the save")}): {_seen.Units.Count} units, {_seen.MainBases.Count} main bases, {_seen.Artefacts.Count} artefacts");
    }

    /// <summary>The game is over for the local player: the end screen takes over, so voices stop.</summary>
    private void End(string outcome)
    {
        _ended = true;
        AudioService.Instance?.StopVoices();
        Log($"game {outcome}: voices stopped");
    }

    private void HookMission()
    {
        _missionChecked = true;
        _mission = GetParent()?.GetNodeOrNull<MissionBridge>("Mission");
        if (_mission != null)
            _mission.Runtime.MessageAdded += OnMissionMessage;
    }

    private void OnMissionMessage(MissionMessage message)
    {
        if (message.Kind is not (MessageKind.Briefing or MessageKind.MessageBox))
            return;
        HoldAdvisor(MissionHoldSeconds);
        Log($"mission message {message.TextId}: advisor held {MissionHoldSeconds:0} s");
    }

    /// <summary>Remembers what each own unit is, for its destruction event (it is gone from the world by then).</summary>
    private void TrackOwnUnits()
    {
        foreach (var unit in View.World.Units)
        {
            if (unit.Owner == Player && !_own.ContainsKey(unit.Id))
                _own[unit.Id] = new OwnUnit(unit.IsStructure, unit.Stats.Works != WorksKind.None);
        }
    }

    private void OnDamaged(UnitDamaged damaged)
    {
        var world = View.World;
        if (world.Find(damaged.UnitId) is not { } unit || unit.Owner != Player)
            return;
        // Enemy fire only (a shooter destroyed before its shot landed still counts).
        if (world.Find(unit.LastAttackerId) is { } attacker && !world.AreHostile(attacker.Owner, Player))
            return;
        if (unit.IsStructure)
            OnStructureHit(unit);
        else
            OnUnitHit(unit, damaged);
    }

    /// <summary>
    /// Base, building or spaceport under attack: three messages, each with its own repeat interval, as in the original
    /// (Earth2150.exe 0x40D880). The port's own: an attack that is going on is announced again only while the player is not
    /// looking at it (the original repeats by the interval alone), and a base is told by its neighbours, not by its type.
    /// </summary>
    private void OnStructureHit(Unit building)
    {
        if (building.Stats.Works != WorksKind.None)
            return;
        var message = building.Stats.Structure?.Role == StructureRole.SpacePort ? AdvisorEvent.SpacePortUnderAttack
            : IsInBase(building) ? AdvisorEvent.BaseUnderAttack : AdvisorEvent.BuildingUnderAttack;
        var tick = View.World.Tick;
        var ongoing = tick - _structureHitTick.GetValueOrDefault(message, Never) <= OngoingAttackTicks;
        _structureHitTick[message] = tick;
        // The interval is asked here already: under fire there are hits all the time, and most need no text.
        if (!MayRepeat(message) || (ongoing && IsOnScreen(building)))
            return;

        Advise(message, message switch
        {
            AdvisorEvent.SpacePortUnderAttack => UiText.L("Raumhafen wird angegriffen!"),
            AdvisorEvent.BaseUnderAttack => UiText.L("Unsere Basis wird angegriffen!"),
            _ => UiText.F("Gebäude wird angegriffen: {0}", HudCatalog.DisplayName(building.TypeId)),
        }, HudStyle.Bad, PlaceOf(building.Position, building.Layer));
    }

    /// <summary>HELP: the hit took the unit below a third of its health, or it lost 30 % within five seconds.</summary>
    private void OnUnitHit(Unit unit, UnitDamaged damaged)
    {
        if (damaged.RemainingHp <= 0)
            return;
        var tick = View.World.Tick;
        if (!_hits.TryGetValue(unit.Id, out var hits))
            _hits[unit.Id] = hits = new Queue<(int Tick, int Amount)>();
        hits.Enqueue((tick, damaged.Amount));
        while (tick - hits.Peek().Tick > HeavyFireWindowTicks)
            hits.Dequeue();

        var max = (float)Math.Max(unit.Stats.MaxHp, 1);
        var badly = damaged.RemainingHp / max < BadlyDamagedFraction && (damaged.RemainingHp + damaged.Amount) / max >= BadlyDamagedFraction;
        var heavy = hits.Sum(h => h.Amount) >= HeavyFireFraction * max;
        if (!badly && !heavy)
            return;
        if (tick - _helpTick.GetValueOrDefault(unit.Id, Never) < HelpUnitCooldownTicks || tick - _lastHelpTick < HelpCooldownTicks)
            return;
        // With unit voices off the call still counts as an alert (Space, the message history), as if it had been spoken.
        if (!Say(UnitVoiceEvent.Help, unit, badly ? "badly damaged" : "under heavy fire") && UnitVoicesEnabled)
            return;
        _helpTick[unit.Id] = _lastHelpTick = tick;
        Alerts.Add(PlaceOf(unit.Position, unit.Layer), AlertTick, GameClock.TicksPerRealSecond);
        var at = View.ToWorld(unit.Position, unit.Layer, 0f);
        var name = HudCatalog.DisplayName(unit.TypeId);
        HudMessageLog.Record(HistoryKind.Alert, badly ? UiText.F("Schwer beschädigt: {0}", name) : UiText.F("Unter schwerem Beschuss: {0}", name), View.World, at,
            badly ? HistoryTone.Bad : HistoryTone.Warn);
    }

    private void OnDestroyed(UnitDestroyed destroyed)
    {
        _seen.Units.Remove(destroyed.UnitId);
        _helpTick.Remove(destroyed.UnitId);
        _hits.Remove(destroyed.UnitId);
        _factories.Remove(destroyed.UnitId);
        var known = _own.Remove(destroyed.UnitId, out var own);
        if (destroyed.Owner != Player)
            return;
        if (!known)
            own = new OwnUnit(GameAssets.Rules.Find(HudCatalog.ChassisOf(destroyed.TypeId))?.Category == ParCategory.Building, false);
        if (own.Works)
            return;
        if (destroyed.UnitId == _platoonLostUnit)
        {
            _platoonLostUnit = 0;
            return; // announced as the loss of the platoon
        }

        var name = HudCatalog.DisplayName(destroyed.TypeId);
        var at = PlaceOf(destroyed.At, destroyed.Layer);
        if (own.Structure)
            Advise(AdvisorEvent.BuildingLost, UiText.F("Gebäude verloren: {0}", name), HudStyle.Bad, at);
        else
            Advise(AdvisorEvent.UnitLost, UiText.F("Einheit verloren: {0}", name), HudStyle.Bad, at);
    }

    /// <summary>
    /// Production started (the player queued more), cancelled (the queue shrank without a unit coming out) and factories
    /// waiting for credits, from the local player's factory queues.
    /// </summary>
    private void UpdateFactories(HashSet<int>? produced)
    {
        var tick = View.World.Tick;
        foreach (var factory in View.World.Units)
        {
            if (factory.Owner != Player || factory.UnderConstruction || factory.Stats.Structure?.Role != StructureRole.Factory)
                continue;
            var count = factory.ProductionQueue.Count;
            var known = _factories.TryGetValue(factory.Id, out var last);
            if (known)
            {
                var expected = last.Count - (produced?.Contains(factory.Id) == true ? 1 : 0);
                if (count > expected)
                    Advise(AdvisorEvent.ProductionStarted);
                else if (count < expected)
                    Advise(AdvisorEvent.ProductionCanceled);
            }

            // Production is paid when it starts; an unpaid first item means the factory waits for credits.
            var waitingSince = count > 0 && !factory.ProductionPaid ? (known && last.WaitingSince != Never ? last.WaitingSince : tick) : Never;
            if (waitingSince != Never && IsDue(tick - waitingSince - FactoryWaitTicks, AdvisorEvent.LowMaterials))
                Advise(AdvisorEvent.LowMaterials, UiText.F("Zu wenig Credits: {0} wartet", HudCatalog.DisplayName(factory.ProductionQueue[0])), HudStyle.Warn);
            _factories[factory.Id] = (count, waitingSince);
        }
    }

    private void UpdatePower()
    {
        if (View.World.Tick - _startTick < WarmupTicks || View.World.Players.FirstOrDefault(p => p.Id == Player) is not { } player)
            return;
        var low = player.PowerNeeded > player.PowerProduced;
        if (low && (!_lowPower || IsDue(View.World.Tick - _advisorTick.GetValueOrDefault(AdvisorEvent.LowPower, Never), AdvisorEvent.LowPower, reminderOnly: true)))
            Advise(AdvisorEvent.LowPower, UiText.F("Energie knapp: {0} / {1}", player.PowerProduced, player.PowerNeeded), HudStyle.Power);
        _lowPower = low;
    }

    /// <summary>
    /// For a shortage that has lasted <paramref name="elapsed"/> ticks past its onset: due at the onset (0) and then at
    /// every reminder interval (<see cref="ReminderFactor"/> × the message's repeat interval).
    /// </summary>
    private bool IsDue(int elapsed, AdvisorEvent e, bool reminderOnly = false)
    {
        var reminder = (int)(ReminderFactor * _catalog.AdvisorDelaySeconds(e) * Tps);
        return reminderOnly ? elapsed >= reminder : elapsed >= 0 && elapsed % reminder == 0;
    }

    /// <summary>
    /// The original's advisor messages about artefacts (Earth2150.exe 0x416A70, 0x416887, 0x416781): "located" the first
    /// time the player sees one (not for those a script gave a player), "recovered" when one of the player's units (a
    /// vehicle, or a building standing there) picks one up; a mission artefact of special type 1 or 2 reports a new area or
    /// the enemy's main base instead (any other special type gives no line). <paramref name="known"/>: take those in
    /// sight as known without a message.
    /// </summary>
    private void UpdateArtefactSightings(bool known = false)
    {
        var world = View.World;
        if (world.Artefacts.Count == 0)
            return;
        known |= world.Tick - _startTick < WarmupTicks;
        foreach (var artefact in world.Artefacts)
        {
            if (artefact.Player >= 0 || _seen.Artefacts.Contains(artefact.Id) || !world.IsCellVisible(Player, artefact.X, artefact.Y, artefact.Layer))
                continue;
            // Those in sight at the start are known without a message (as the enemy bases, see UpdateSightings).
            _seen.Artefacts.Add(artefact.Id);
            if (!known)
                Advise(AdvisorEvent.ArtifactLocated, UiText.F("Artefakt entdeckt: {0}", HudCatalog.DisplayName(artefact.Type)), HudStyle.Good,
                    PlaceOf(FixVec2.CellCenter(artefact.X, artefact.Y), artefact.Layer));
        }
    }

    private void OnArtefactTaken(ArtefactTaken taken)
    {
        var at = PlaceOf(FixVec2.CellCenter(taken.X, taken.Y), taken.Layer);
        if ((taken.Effects & ArtefactEffects.Special) == 0)
            Advise(AdvisorEvent.ArtifactRecovered, UiText.F("Artefakt aufgenommen: {0}", HudCatalog.DisplayName(taken.Type)), HudStyle.Good, at);
        else if (taken.SpecialType == 1)
            Advise(AdvisorEvent.NewAreaLocationFound, null, default, at);
        else if (taken.SpecialType == 2)
            Advise(AdvisorEvent.EnemyMainBaseLocated, null, default, at);
    }

    /// <summary>
    /// ENEMY: the first enemy unit to come into the local player's sight (or back after a long absence) is reported by the
    /// nearest own unit that sees it. The first enemy headquarters, base or factory seen locates that enemy's main base.
    /// <paramref name="known"/>: take those in sight as known without a report.
    /// </summary>
    private void UpdateSightings(bool known = false)
    {
        var world = View.World;
        var tick = world.Tick;
        known |= tick - _startTick < WarmupTicks;
        Unit? contact = null, spotter = null;
        foreach (var unit in world.Units)
        {
            if (!unit.IsAlive || unit.Owner == Player || !world.AreHostile(unit.Owner, Player) || !world.IsVisibleTo(Player, unit))
                continue;
            if (unit.IsStructure)
            {
                if (!_seen.MainBases.Contains(unit.Owner) && IsMainBuilding(unit.TypeId))
                {
                    _seen.MainBases.Add(unit.Owner);
                    if (!known)
                        Advise(AdvisorEvent.EnemyMainBaseLocated, UiText.L("Feindliche Hauptbasis entdeckt"), HudStyle.Warn, PlaceOf(unit.Position, unit.Layer));
                }

                continue;
            }

            var lastSeen = _seen.Units.GetValueOrDefault(unit.Id, Never);
            _seen.Units[unit.Id] = tick;
            if (!known && contact == null && tick - lastSeen > ContactForgetTicks && tick - _lastEnemyTick >= EnemyCooldownTicks &&
                Spotter(unit) is { } nearest)
            {
                contact = unit;
                spotter = nearest;
            }
        }

        // With unit voices off the sighting still counts as an alert (Space, the message history), as if it had been reported.
        if (contact != null && spotter != null && (Say(UnitVoiceEvent.Enemy, spotter, $"spotted {HudCatalog.ChassisOf(contact.TypeId)} of player {contact.Owner}") || !UnitVoicesEnabled))
        {
            _lastEnemyTick = tick;
            Alerts.Add(PlaceOf(contact.Position, contact.Layer), AlertTick, GameClock.TicksPerRealSecond);
            HudMessageLog.Record(HistoryKind.Alert, UiText.F("Feind gesichtet: {0}", HudCatalog.DisplayName(contact.TypeId)), View.World,
                View.ToWorld(contact.Position, contact.Layer, 0f), HistoryTone.Warn);
        }
    }

    /// <summary>The nearest own mobile unit with an ENEMY line that has <paramref name="enemy"/> within its sight.</summary>
    private Unit? Spotter(Unit enemy)
    {
        Unit? best = null;
        var bestDistance = float.MaxValue;
        foreach (var unit in View.World.Units)
        {
            if (unit.Owner != Player || !unit.IsAlive || unit.IsStructure || _catalog.VoiceOf(unit.TypeId)?.Enemy is not { } pack || !HasWaves(pack))
                continue;
            var distance = DistanceSquared(unit, enemy);
            var sight = unit.Stats.SightRadius + 1;
            if (distance <= sight * sight && distance < bestDistance)
            {
                best = unit;
                bestDistance = distance;
            }
        }

        return best;
    }

    // ------------------------------------------------------------------ playback

    /// <summary>
    /// A unit line. It cuts an older unit line when nothing waits behind it. Otherwise acknowledgements (selection,
    /// orders) are dropped, since they would come too late, while reports (ENEMY, HELP) queue.
    /// </summary>
    private bool Say(UnitVoiceEvent voice, Unit speaker, string reason)
    {
        if (!UnitVoicesEnabled || AudioService.Instance is not { } audio)
            return false;
        var pack = _catalog.VoiceOf(speaker.TypeId)?.Pack(voice);
        if (pack == null || !HasWaves(pack))
            return false;
        var report = voice is UnitVoiceEvent.Enemy or UnitVoiceEvent.Help;
        if (audio.CurrentVoice is { } current)
        {
            if (current.StartsWith("TALK_", StringComparison.OrdinalIgnoreCase) && audio.QueuedVoices == 0)
            {
                audio.StopVoices();
            }
            else if (!report)
            {
                Log($"unit {voice} {pack}: dropped, {current} is playing");
                return false;
            }
        }

        var busy = audio.IsVoicePlaying;
        var group = VariantGroup(speaker);
        var played = audio.PlayVoice(pack, group);
        Log($"unit {voice} {pack} group {group + 1}, unit {speaker.Id} {HudCatalog.ChassisOf(speaker.TypeId)}: {reason}" +
            (!played ? " (dropped)" : busy ? " (queued)" : ""));
        return played;
    }

    /// <summary>
    /// The groups of a TALK pack repeat its first lines, spoken louder each time (calm, tense, shouting); the original's
    /// rule is unknown, so the speaker's health picks one: above 60 % calm, above 30 % tense, below that shouting.
    /// </summary>
    private static int VariantGroup(Unit unit)
    {
        var health = unit.Stats.MaxHp > 0 ? (float)unit.Hp / unit.Stats.MaxHp : 1f;
        return health > 0.6f ? 0 : health > 0.3f ? 1 : 2;
    }

    /// <summary>Whether the repeat interval of an advisor message is over.</summary>
    private bool MayRepeat(AdvisorEvent e) => View.World.Tick - _advisorTick.GetValueOrDefault(e, Never) >= _catalog.AdvisorDelaySeconds(e) * Tps;

    /// <summary>
    /// An advisor message, at most once per its original repeat interval (PLAYERTALKPACKDELAYS). Shows
    /// <paramref name="text"/> in the HUD feedback and remembers <paramref name="at"/> as the place of an alert. Returns
    /// whether it was due.
    /// </summary>
    private bool Advise(AdvisorEvent e, string? text = null, Color color = default, AlertPlace? at = null)
    {
        var tick = View.World.Tick;
        if (!MayRepeat(e))
            return false;
        _advisorTick[e] = tick;
        if (at is { } alert)
            Alerts.Add(alert, AlertTick, GameClock.TicksPerRealSecond);
        if (text != null)
        {
            Hud?.Toast(text, color);
            HudMessageLog.Record(IsAlert(e) ? HistoryKind.Alert : HistoryKind.Note, text, View.World,
                at is { } place ? View.ToWorld(place.Position, place.Layer, 0f) : null, HudMessageLog.ToneOf(color));
        }

        var pack = _catalog.AdvisorPack(_faction, e);
        var audio = AudioService.Instance;
        string outcome;
        if (!AdvisorEnabled)
            outcome = "advisor off";
        else if (Time.GetTicksMsec() < _holdUntilMs)
            outcome = "held for a mission message";
        else if (pack == null || audio == null || !HasWaves(pack))
            outcome = "no wave";
        else
        {
            var busy = audio.IsVoicePlaying;
            outcome = !audio.PlayVoice(pack) ? "dropped (queue full)" : busy ? "queued" : "playing";
        }

        Log($"advisor {e} {pack}: {outcome}{(text != null ? $" \"{text}\"" : "")}");
        return true;
    }

    /// <summary>Advisor events that are alerts in the message history (attacks, losses, the enemy found); the rest are notes.</summary>
    private static bool IsAlert(AdvisorEvent e) => e is AdvisorEvent.BaseUnderAttack or AdvisorEvent.BuildingUnderAttack or AdvisorEvent.SpacePortUnderAttack or
        AdvisorEvent.EnemyLandInBase or AdvisorEvent.UnitLost or AdvisorEvent.BuildingLost or AdvisorEvent.PlatoonLost or AdvisorEvent.EnemyMainBaseLocated;

    public bool HasWaves(string pack)
    {
        if (_hasWaves.TryGetValue(pack, out var has))
            return has;
        var library = AudioService.Instance?.Library;
        if (library == null)
            return false;
        has = library.TryGetPack(pack, out var sounds) && library.AvailableEntries(sounds).Count > 0;
        _hasWaves[pack] = has;
        return has;
    }

    private void Log(string message)
    {
        if (LogDecisions)
            GD.Print($"VOICE {View.World.Tick / (double)Tps,6:0.0}s {message}");
    }

    // ------------------------------------------------------------------ helpers

    private ParFaction MajorityFaction()
    {
        var factions = View.World.Units.Where(u => u.Owner == Player).Select(u => HudCatalog.FactionOf(u.TypeId)).ToList();
        return factions.Count == 0 ? ParFaction.ED : factions.GroupBy(f => f).OrderByDescending(g => g.Count()).First().Key;
    }

    /// <summary>Whether the player is looking at a unit's spot, on its layer (a building over the tunnels shown is not seen).</summary>
    private bool IsOnScreen(Unit unit)
    {
        if (!LayerView.Shows(unit.Layer))
            return false;
        var position = View.ToWorld(unit.Position, unit.Layer, 0f);
        var camera = Camera?.Camera;
        if (camera == null || !camera.IsInsideTree() || camera.IsPositionBehind(position))
            return false;
        return GetViewport().GetVisibleRect().HasPoint(camera.UnprojectPosition(position));
    }

    /// <summary>A building with a few other own buildings around belongs to a base; a lone one (outpost, tower) does not.</summary>
    private bool IsInBase(Unit building)
    {
        var neighbours = 0;
        var units = View.World.Units;
        for (var i = 0; i < units.Count; i++) // asked at every hit: no enumerator
        {
            var other = units[i];
            if (other != building && other.Owner == Player && other.IsStructure && other.Stats.Works == WorksKind.None &&
                DistanceSquared(other, building) <= BaseRadius * BaseRadius && ++neighbours >= BaseNeighbours)
                return true;
        }

        return false;
    }

    private static bool IsMainBuilding(string typeId) => BuildingTypeOf(typeId) is EarthTool.PAR.Enums.BuildingType.Headquater or
        EarthTool.PAR.Enums.BuildingType.Base or EarthTool.PAR.Enums.BuildingType.Factory;

    private static EarthTool.PAR.Enums.BuildingType? BuildingTypeOf(string typeId) =>
        (GameAssets.Rules.Find(HudCatalog.ChassisOf(typeId))?.Model as EarthTool.PAR.Models.Building)?.BuildingType;

    private static float DistanceSquared(Unit a, Unit b)
    {
        float dx = a.Position.X.ToFloat() - b.Position.X.ToFloat(), dy = a.Position.Y.ToFloat() - b.Position.Y.ToFloat();
        return dx * dx + dy * dy;
    }

    partial void StartDemo();

    partial void DemoTick();
}
