using Earth2150.Camera;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Menu;
using Earth2150.Persistence;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.UI.Designer;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// Integration QA driver ("--qa=SCENARIO[,SCENARIO...]", see docs/ROADMAP.md "QA"). Created by <see cref="RunFlags"/> on
/// the root, so it survives scene changes (menu → game → debriefing). It plays the game the way a player does: synthetic
/// mouse and key events pushed into the root viewport (RunFlags.Qa lets the input handlers accept them, while the hidden
/// window still gets no real input), plus a few direct calls where a player would read the screen (finding a free
/// building site, a bridge crossing). Every check prints "QA PASS|FAIL scenario: check (detail)", screenshots go to
/// "--qa-out=DIR" (default user://qa) as "scenario_step.png", and the run ends with "QA SUMMARY pass=N fail=M".
/// Scenarios: menu (start with res://scenes/Menu.tscn), units, build, works, underground, fog, night, victory, defeat,
/// naval (start with --level=_Skirmish8 --player=N --ai=off), campaign (Menu.tscn with --menu-demo=campaign
/// --menu-campaign=ED|UCS|LC --mission-end=won@S --campaign-dir=DIR).
/// </summary>
public partial class QaDriver : Node
{
    private string[] _scenarios = [];
    private string _scenario = "";
    private string _out = "";
    private int _pass, _fail, _shots;
    private readonly List<SimEvent> _events = [];
    private readonly List<Command> _orders = [];

    // Current game scene (set by WaitForGame).
    private SimulationView _view = null!;
    private bool _loadingShot;
    private bool _deliveryShot;
    private SimWorld _world = null!;
    private SelectionController _selection = null!;
    private GameHud _hud = null!;
    private RtsCamera _camera = null!;
    private int _player;

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        var args = OS.GetCmdlineUserArgs();
        _scenarios = (args.FirstOrDefault(a => a.StartsWith("--qa=", StringComparison.Ordinal))?["--qa=".Length..] ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _out = args.FirstOrDefault(a => a.StartsWith("--qa-out=", StringComparison.Ordinal))?["--qa-out=".Length..] ?? ProjectSettings.GlobalizePath("user://qa");
        System.IO.Directory.CreateDirectory(_out);
        _ = Run();
    }

    private async Task Run()
    {
        await Frames(2);
        var mouseScheme = GameSettings.MouseScheme; // each scenario sets its own below; the option is put back after the loop
        foreach (var scenario in _scenarios)
        {
            _scenario = scenario;
            // The scenarios before the original mouse scheme give orders by right click: they run in the "Modern" scheme.
            GameSettings.MouseScheme = scenario == "mouse" ? MouseScheme.Original : MouseScheme.Modern;
            GD.Print($"QA BEGIN {scenario}");
            try
            {
                await (scenario switch
                {
                    "menu" => Menu(),
                    "units" => Units(),
                    "build" => Build(),
                    "works" => Works(),
                    "underground" => Underground(),
                    "fog" => Fog(),
                    "night" => Night(),
                    "weather" => Weather(),
                    "assist" => Assist(),
                    "support" => Support(), // repair and supply (QaDriver.Support.cs)
                    "escortmission" => EscortMissionScenario(), // ED 251's convoy escorted to its goal (QaDriver.EscortMission.cs)
                    "behaviour" => BehaviourScenario(), // stances, hold position, patrol, escort, retreat, order lists, ground fire (QaDriver.Behaviour.cs)
                    "refit" => RefitScenario(), // take-over, upgrade, building weapons (QaDriver.Refit.cs)
                    "naval" => Naval(), // shipyard, ships, sea combat (QaDriver.Naval.cs)
                    "perf" => Perf(),
                    "victory" => GameEnd(victory: true),
                    "defeat" => GameEnd(victory: false),
                    "campaign" => Campaign(),
                    "campaign-lost" => CampaignLost(),
                    "campaign-reload" => CampaignReload(), // a mission loaded after the campaign went on: retry, restart, saves (QaDriver.CampaignReload.cs)
                    "aigame" => AiGame(),
                    "camera" => CameraScenario(), // WASD + Shift, zoom limit, fog off (QaDriver.Camera.cs)
                    "compass" => CompassScenario(), // the compass against the camera's view (QaDriver.Compass.cs)
                    "messages" => MessagesScenario(), // the message history (QaDriver.Messages.cs)
                    "loadalerts" => LoadAlertsScenario(), // a loaded save does not report the enemies in sight again (QaDriver.LoadAlerts.cs)
                    "loadalerts-campaign" => LoadAlertsCampaign(), // nor the artefacts, in both worlds of a campaign mission
                    "clock" => ClockScenario(), // speed, pause, autosave, select visible, follow, music (QaDriver.Clock.cs)
                    "resources" => ResourcesScenario(), // ore glints, minimap marks, mine catchment (QaDriver.Resources.cs)
                    "artefacts" => ArtefactsScenario(), // a level's bonus artefact picked up (QaDriver.Artefacts.cs)
                    "mines" => MinesScenario(), // experience from kills, a banner, a mine line laid and set off (QaDriver.Mines.cs)
                    "stealth" => StealthScenario(), // teleporters connected and used, a shadow generator hiding a unit until a screamer comes (QaDriver.Stealth.cs)
                    "economy" => EconomyScenario(), // add-ons, production loop, self-destruction, cancelled sites (QaDriver.Economy.cs)
                    "containers" => ContainersScenario(), // ED's mining with the real units and buildings (QaDriver.Containers.cs)
                    "superweapons" => SuperWeaponsScenario(), // silos, plasma cannons, weather control, SDI (QaDriver.SuperWeapons.cs)
                    "supermissions" => SuperMissionsScenario(), // !262, !354, !144 with their super weapons (QaDriver.SuperMissions.cs)
                    "statistics" => StatisticsScenario(), // an AI skirmish won, then its statistics (QaDriver.Statistics.cs)
                    "debrief-stats" => DebriefStatisticsScenario(), // a debriefing's „Statistik …“ (QaDriver.Statistics.cs)
                    "panels" => PanelsScenario(), // the research window and the interface tabs (QaDriver.Panels.cs)
                    "platoons" => PlatoonsScenario(), // forming, laying out, the platoons tab, selecting, dissolving (QaDriver.Platoons.cs)
                    "diplomacy" => DiplomacyScenario(), // offers, a computer player's answers, gifts, neutral, the offer card (QaDriver.Diplomacy.cs)
                    "lcstart" => LcStartScenario(), // LC with only a builder: the side's interface from the setup, a delivery (QaDriver.LcStart.cs)
                    "frames" => FramesScenario(), // building frames on slopes (QaDriver.Frames.cs)
                    "landing" => LandingScenario(), // "Landen" by key, on the ground, take-off by a move order, over water (QaDriver.Landing.cs)
                    "routes" => RoutesScenario(), // right click: a transporter's mine (and the refinery kept), a harvester's point (QaDriver.Routes.cs)
                    "rearm" => RearmScenario(), // an aircraft breaks off, rearms over the supply centre's pad, comes back; F6 (QaDriver.Rearm.cs)
                    "mouse" => MouseScenario(), // the original mouse scheme: left click orders, right click cancels and turns the camera (QaDriver.Mouse.cs)
                    "planned" => PlannedScenario(), // buildings in a builder's Shift list planned on the ground (QaDriver.Planned.cs)
                    "domes" => DomesScenario(), // the sounds and the effect of UCS domes: every way the loop ends, pictures (QaDriver.Domes.cs)
                    "edgegrid" => EdgeGridScenario(), // the original's edge grid: Alt+G held, the minimap's switch, underground (QaDriver.EdgeGrid.cs)
                    "topbar" => TopBarScenario(), // pause and speed in the top bar, its line, the windows below it (QaDriver.TopBar.cs)
                    "topbar-net" => TopBarNet(), // a network game: no buttons, the key's toast, the status beside the bar
                    "topbar-campaign" => TopBarCampaign(), // the home base's bar, the switch between the worlds while paused
                    "daylight" => DaylightScenario(), // the port's half of the daylight pairs against the original (QaDriver.Daylight.cs)
                    "windows" => WindowsScenario(), // the construction center, the upgrade and the research window against the lists (QaDriver.Windows.cs)
                    "windows-minimum" => WindowsMinimumScenario(), // the smallest size of their contents, in every language
                    "windows-campaign" => WindowsCampaign(), // in a mission and in the home base beside it
                    "corners" => CornersScenario(), // the HUD's left side: message button, tabs, texts, icons against each other (QaDriver.Corners.cs)
                    "corners-campaign" => CornersCampaign(), // in the home base, alone and beside a mission
                    _ => Unknown(scenario),
                });
            }
            catch (Exception e)
            {
                Check("no exception", false, $"{e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }

            Engine.TimeScale = 1;
            GD.Print($"QA END {scenario}");
        }

        GameSettings.MouseScheme = mouseScheme;
        GD.Print($"QA SUMMARY pass={_pass} fail={_fail} screenshots={_shots} out={_out}");
        GetTree().Quit(_fail > 0 ? 1 : 0);
    }

    private Task Unknown(string name)
    {
        Check("known scenario", false, name);
        return Task.CompletedTask;
    }

    // ================================================================== scenarios

    /// <summary>Main menu → options → skirmish setup → start → pause menu (options round trip) → back to the main menu.</summary>
    private async Task Menu()
    {
        var menu = await WaitFor(() => GetTree().CurrentScene as MainMenu, 600);
        Check("main menu loaded", menu != null);
        if (menu == null)
            return;
        await Frames(60);
        await Shot("main");

        // Labels from language.lan are looked up the way the menu does, so the run works with any install's language.
        var optionsTitle = MenuText.T("translateMenuOptions", "Optionen");
        var back = MenuText.T("translateGameMenuBack", "Zurück");
        var options = Find<MenuEntry>(menu, e => e.Title == optionsTitle);
        Check("main menu entries", options != null);
        await ClickControl(options);
        var page = await WaitFor(() => Find<OptionsPage>(menu), 120);
        Check("options page opens", page != null);
        await Frames(30);
        await Shot("options");
        if (page != null)
        {
            await CheckOptionTabs(page, "options");
            page = await CheckOptionTabSurvivesRebuild(menu, page); // a new page after the rebuilds
            Check("options page after the rebuilds", page != null);
        }

        if (page != null)
        {
            await OpenOptionsTab(page, OptionsPage.Category.Controls);
            await ToggleRoundTrip(page, UiText.L("Rand-Scrollen"), () => GameSettings.EdgeScroll);
            await ClickControl(Find<Button>(page, b => string.Equals(b.Text, back, StringComparison.OrdinalIgnoreCase) && b.IsVisibleInTree()));
            Check("options page closes", await Until(() => Find<OptionsPage>(menu) == null, 120));
        }

        await Frames(20);
        var skirmishEntry = Find<VBoxContainer>(menu, c => c.Name == "Entries")?.GetChild<MenuEntry>(1);
        await ClickControl(skirmishEntry);
        var skirmish = await WaitFor(() => Find<SkirmishPage>(menu), 120);
        Check("skirmish page opens", skirmish != null);
        await Frames(40);
        await Shot("skirmish");
        if (skirmish == null)
            return;

        var startText = MenuText.T("translateMultiplayerStartGame", "Spiel starten");
        await ClickControl(Find<Button>(skirmish, b => string.Equals(b.Text, startText, StringComparison.OrdinalIgnoreCase))); // primary buttons are upper-cased
        Check("game starts from the skirmish page", await WaitForGame(2400));
        await Frames(90);
        await Shot("ingame");

        // Pause menu: Esc opens (tree paused), options inside it, back, Esc closes.
        Key(Godot.Key.Escape);
        await Frames(10);
        var pause = Find<PauseMenu>(GetTree().CurrentScene);
        Check("Esc opens the pause menu", pause is { IsOpen: true } && GetTree().Paused);
        await Frames(10);
        await Shot("pause");
        if (pause == null)
            return;
        await ClickControl(Find<MenuEntry>(pause, e => e.Title == optionsTitle));
        var pauseOptions = await WaitFor(() => Find<OptionsPage>(pause), 60);
        Check("pause menu options open", pauseOptions != null);
        await Frames(20);
        await Shot("pause_options");
        if (pauseOptions != null)
        {
            await CheckOptionTabs(pauseOptions, "pause_options");
            await OpenOptionsTab(pauseOptions, OptionsPage.Category.Graphics);
            await ToggleRoundTrip(pauseOptions, UiText.L("Scheinwerfer & Lichter"), () => GameSettings.UnitLights);
            await ClickControl(Find<Button>(pauseOptions, b => string.Equals(b.Text, back, StringComparison.OrdinalIgnoreCase) && b.IsVisibleInTree()));
            Check("pause options back to the list", await Until(() => Find<OptionsPage>(pause) == null && Find<MenuEntry>(pause, e => e.Title == UiText.L("Fortsetzen")) != null, 60));
        }

        Key(Godot.Key.Escape);
        await Frames(10);
        Check("Esc closes the pause menu", !pause.IsOpen && !GetTree().Paused);

        Key(Godot.Key.Escape);
        await Frames(10);
        Check("Esc reopens the pause menu", pause.IsOpen, $"focus {GetViewport().GuiGetFocusOwner()?.GetPath()}");
        await ClickControl(Find<MenuEntry>(pause, e => e.Title == UiText.L("Zurück zum Hauptmenü")));
        await Frames(5);
        var yes = MenuText.T("translateConstructorShootToAirYes", "Ja");
        await ClickControl(Find<Button>(pause, b => string.Equals(b.Text, yes, StringComparison.OrdinalIgnoreCase) && b.IsVisibleInTree()));
        Check("pause menu returns to the main menu", await Until(() => GetTree().CurrentScene is MainMenu, 1200));
        await Frames(60);
        await Shot("back_in_menu");
    }

    /// <summary>Options round trip: clicking a row's switch changes the setting, clicking again restores it.</summary>
    private async Task ToggleRoundTrip(Control page, string row, Func<bool> setting)
    {
        var label = Find<Label>(page, l => l.Text == row && l.IsVisibleInTree());
        var toggle = label?.GetParent() is { } parent ? Find<ToggleSwitch>(parent) : null;
        // Rows below the fold: scroll them into view first, as a player would.
        for (Node? n = toggle?.GetParent(); n != null; n = n.GetParent())
        {
            if (n is ScrollContainer scroll)
            {
                scroll.EnsureControlVisible(toggle);
                await Frames(2);
                break;
            }
        }

        var before = setting();
        await ClickControl(toggle);
        var changed = setting() != before;
        await ClickControl(toggle);
        Check($"option '{row}' toggles and toggles back", changed && setting() == before, $"{before} → {!before} → {setting()}");
    }

    /// <summary>
    /// Space goes through the last three alerts: the loss of an own unit of <paramref name="victim"/>'s type and two places
    /// put in after it, the middle one underground; newest first, round after three, with the layer of each. The loss is a
    /// real alert and happens in the tunnels when the level has a tunnels view: only that shows that an alert keeps its layer.
    /// </summary>
    private async Task AlertJumps(int victim)
    {
        if (Find<Audio.VoicePresenter>(GetTree().CurrentScene) is not { } voices || _world.Find(victim) is not { IsAlive: true } unit)
        {
            Check("voices and a unit for the alert jumps", false, $"unit {victim}");
            return;
        }

        // The alert is made at the top speed, to see that the advisor's call passes the speed on: a place lasts 30 seconds of
        // running play at the speed of its alert.
        if (GameClock.Current is not { } clock)
        {
            Check("a place lasts 30 seconds at the speed of its alert", false, "no game clock");
            return;
        }

        // The unit lost: one of the same type spawned in the tunnels, so that the game's own handlers have to record the layer.
        var lostLayer = SimWorld.SurfaceLayer;
        var lostId = victim;
        if (LayerView.Active != null)
        {
            var (tx, ty) = FreeCellNear(unit.Position.Cell, 3, SimWorld.UndergroundLayer);
            var tunneller = _world.ScriptSpawnUnit(unit.TypeId, _player, tx, ty, layer: SimWorld.UndergroundLayer);
            await Frames(5);
            if (tunneller.IsAlive && tunneller.Layer == SimWorld.UndergroundLayer)
                (lostId, lostLayer) = (tunneller.Id, SimWorld.UndergroundLayer);
            else
                Check("a unit spawned in the tunnels for the alert jumps", false, $"{unit.TypeId}, alive {tunneller.IsAlive}, layer {tunneller.Layer}");
        }

        var lostUnit = _world.Find(lostId) is { IsAlive: true } found ? found : unit;
        var lost = lostUnit.Position;
        var rateBefore = clock.Speed.Rate;
        clock.SetRate(GameSpeed.MaxRate);
        try
        {
            // The tick of the alert to within one frame: `before` is the last tick at which its place was not yet there, `seen`
            // the first at which it was.
            var before = voices.AlertTick;
            var seen = -1;
            _world.ScriptKillUnit(lostUnit.Id);
            for (var frame = 0; frame < 120 && seen < 0; frame++)
            {
                await Frames(1);
                var tick = voices.AlertTick;
                if (voices.Alerts.Newest(tick) is { } placed && placed.Position == lost && placed.Layer == lostLayer)
                    seen = tick;
                else
                    before = tick;
            }

            // A loss is announced, and its place kept, once per the message's repeat interval.
            Check("the loss of a unit is the newest alert", seen >= 0, $"lost at {lost} on layer {lostLayer}, newest {voices.Alerts.Newest(voices.AlertTick)}");

            // A later change of speed leaves the lifetime alone (Newest reads the ticks it is given and changes nothing).
            clock.SetRate(GameSpeed.DefaultRate);
            var lifetime = Audio.AlertPlaces.LifetimeSeconds * GameSpeed.MaxRate;
            var held = voices.Alerts.Newest(before + lifetime)?.Position == lost;
            var gone = voices.Alerts.Newest(seen + lifetime) == null;
            Check("a place lasts 30 seconds at the speed of its alert", clock.Available && seen >= 0 && held && gone,
                $"available {clock.Available}, made after tick {before} and by tick {seen}, kept at tick {before + lifetime} {held}, gone at tick {seen + lifetime} {gone}");
        }
        finally
        {
            clock.SetRate(rateBefore);
        }

        var (w, h) = (_world.Nav.Width, _world.Nav.Height);
        if (LayerView.Active == null)
            GD.Print("QA NOTE units: the place underground is on the surface here, the level has no tunnels view");
        var tunnel = new Audio.AlertPlace(false, LayerView.Active != null ? SimWorld.UndergroundLayer : SimWorld.SurfaceLayer, FixVec2.CellCenter(w / 4, h / 2));
        var newest = new Audio.AlertPlace(false, SimWorld.SurfaceLayer, FixVec2.CellCenter(3 * w / 4, h / 2));
        voices.Alerts.Add(tunnel, voices.AlertTick, GameClock.TicksPerRealSecond);
        voices.Alerts.Add(newest, voices.AlertTick, GameClock.TicksPerRealSecond);
        foreach (var (name, position, layer) in new[]
                 {
                     ("the newest alert", newest.Position, newest.Layer), ("the one before it, underground", tunnel.Position, tunnel.Layer),
                     ("the oldest of three", lost, lostLayer), ("the newest again", newest.Position, newest.Layer),
                 })
        {
            // The focus shown (the camera node), which glides to the place, not the one it is going to (SaveView).
            float Off() => new Vector2(_camera.GlobalPosition.X - position.X.ToFloat(), _camera.GlobalPosition.Z - position.Y.ToFloat()).Length();
            Key(InputBindings.PrimaryKey(KeyActions.JumpToAlert));
            await Frames(60);
            await Until(() => Off() < 0.5f, 120);
            var off = Off();
            Check($"Space shows {name}", off < 2f && LayerView.ActiveLayer == layer, $"{off:0.0} cells off, layer {LayerView.ActiveLayer}");
        }
    }

    /// <summary>Click, box and double-click selection, control groups, move, attack, attack-move and stop.</summary>
    private async Task Units()
    {
        if (!await RequireGame())
            return;
        var building = await BuildingCellClicks();
        var spawned = SpawnSquad(4, 2);
        Check("squad spawned", spawned.Count >= 4, $"{spawned.Count} units of {_hud.Faction}");
        await Frames(10);
        var first = _world.Find(spawned[0])!;
        Look(first, 16);
        await Frames(10);

        await Click(ScreenOf(first));
        await Frames(3);
        Check("click selects one unit", _selection.SelectedIds.Count == 1, Ids());
        await Shot("click");

        await Click(EmptyGroundScreen());
        await Frames(3);
        Check("click on empty ground deselects", _selection.SelectedIds.Count == 0, Ids());

        var onScreen = spawned.Select(_world.Find).Where(u => u != null).Select(u => ScreenOf(u!)).ToList();
        var box = Bounds(onScreen).Grow(30);
        await Drag(box.Position, box.End);
        await Frames(3);
        Check("box selects the squad", spawned.All(_selection.SelectedIds.Contains), $"{_selection.SelectedIds.Count} selected, {Ids()}");
        await Shot("box");

        await Frames(30); // apart from the last click (double-click window 0.35 s)
        await Click(EmptyGroundScreen());
        await Frames(25);
        await Click(ScreenOf(first));
        await Click(ScreenOf(first));
        await Frames(3);
        var sameType = spawned.Where(id => _world.Find(id)?.TypeId == first.TypeId).ToList();
        Check("double click selects the type on screen", sameType.All(_selection.SelectedIds.Contains) && _selection.SelectedIds.All(id => _world.Find(id)?.TypeId == first.TypeId),
            $"{_selection.SelectedIds.Count} selected, {sameType.Count} of type {first.TypeId}");

        Key(InputBindings.PrimaryKey(KeyActions.Group(1)), ctrl: true);
        await Frames(25);
        await Click(EmptyGroundScreen());
        await Frames(3);
        Key(InputBindings.PrimaryKey(KeyActions.Group(1)));
        await Frames(3);
        Check("control group 1 recalls", sameType.All(_selection.SelectedIds.Contains), Ids());

        // Whole squad, then orders.
        _selection.Select(spawned);
        await Frames(3);
        var (tx, ty) = FreeCellNear(first.Position.Cell, 6);
        _orders.Clear();
        await Click(CellScreen(tx, ty), MouseButton.Right);
        await Frames(3);
        Check("right click orders a move", _orders.OfType<MoveCommand>().Any(), OrderNames());
        var before = first.Position;
        await FastForward(() => (first.Position - before).Length.ToFloat() > 1.5f, 10);
        Check("units move", (first.Position - before).Length.ToFloat() > 1.5f, $"{before} → {first.Position}");
        await Shot("move");

        Key(GameHud.StopKey);
        await Frames(3);
        Check("Z stops the selection", _orders.OfType<StopCommand>().Any() && first.Order == UnitOrder.Idle, $"{OrderNames()}, order {first.Order}");

        // An enemy next to the squad: right click attacks it.
        var enemyOwner = _world.Players.Select(p => p.Id).FirstOrDefault(p => p != _player && _world.AreHostile(_player, p), -1);
        var enemyFaction = _world.Units.FirstOrDefault(u => u.Owner == enemyOwner) is { } any ? UnitComposer.FactionOf(any.TypeId) : ParFaction.LC;
        var enemyType = CombatBlueprints(enemyFaction).FirstOrDefault();
        if (enemyOwner >= 0 && enemyType != null)
        {
            var (ex, ey) = FreeCellNear(first.Position.Cell, 5);
            var enemy = _world.SpawnUnit(enemyType, enemyOwner, FixVec2.CellCenter(ex, ey), 0, RulesAdapter.ForBlueprint(enemyType));
            Look(enemy, 16);
            await Frames(20);
            Check("enemy in sight is shown", _view.ViewOf(enemy.Id)?.Visible == true);
            _orders.Clear();
            await Click(ScreenOf(enemy), MouseButton.Right);
            await Frames(3);
            Check("right click on an enemy attacks", _orders.OfType<AttackCommand>().Any(a => a.TargetUnitId == enemy.Id), OrderNames());
            await FastForward(() => !enemy.IsAlive, 30, scale: 4);
            await Shot("attack");
            Check("attacked enemy destroyed", !enemy.IsAlive, $"hp {enemy.Hp}");

            // An enemy building next to the squad: a right click on any of its cells, not only its anchor cell, attacks it.
            var site = building == null ? null : FreeCells(first.Position.Cell, 60, 3).Select(c => SpawnFinishedAt(building.TypeId, c, enemyOwner)).FirstOrDefault(b => b != null);
            if (site != null)
            {
                Look(site, 14);
                await Frames(20);
                var missed = new List<string>();
                foreach (var (x, y) in site.Footprint.Where(c => c != site.Position.Cell))
                {
                    _orders.Clear();
                    await Click(CellScreen(x, y), MouseButton.Right);
                    await Frames(3);
                    if (!_orders.OfType<AttackCommand>().Any(a => a.TargetUnitId == site.Id))
                        missed.Add($"({x}, {y}): {OrderNames()}");
                }

                Check("right click on any cell of an enemy building attacks it", _view.ViewOf(site.Id)?.Visible == true && missed.Count == 0,
                    $"{site.TypeId}, anchor {site.Position.Cell}, shown {_view.ViewOf(site.Id)?.Visible == true}{(missed.Count > 0 ? ", missed " + string.Join("; ", missed) : "")}");
                _world.ScriptKillUnit(site.Id);
                Key(GameHud.StopKey);
                await Frames(3);
            }
            else
            {
                Check("enemy building for the attack test", false, building?.TypeId ?? "no own building");
            }
        }
        else
        {
            Check("enemy for the attack test", false, $"owner {enemyOwner}, type {enemyType}");
        }

        // Attack-move with X, then H holds the position (the original's "Feste Position": stop and stay).
        _selection.Select(spawned.Where(id => _world.Find(id) is { IsAlive: true }));
        await Frames(3);
        _orders.Clear();
        Key(GameHud.AttackKey);
        await Frames(2);
        Check("X enters attack targeting", _hud.Mode == HudMode.Attack, _hud.Mode.ToString());
        (tx, ty) = FreeCellNear(first.Position.Cell, 8);
        await Click(CellScreen(tx, ty));
        await FastForward(() => first.AttackMoving, 1); // the order is applied by the next simulation tick, which three frames may not reach
        Check("attack-move order", _orders.OfType<AttackMoveCommand>().Any() && first.AttackMoving, $"{OrderNames()}, attack-moving {first.AttackMoving}");
        Key(InputBindings.PrimaryKey(KeyActions.HoldPosition));
        await Frames(3);
        await FastForward(() => !first.AttackMoving, 1);
        Check("H holds the position", _orders.OfType<HoldPositionCommand>().Any() && !first.AttackMoving, OrderNames());
        _world.Issue(new SetStanceCommand(_player, spawned, Simulation.Units.StanceKind.Movement, (int)Simulation.Units.MovementMode.FollowEnemy));

        await AlertJumps(spawned[^1]);

        // Minimap: left click jumps the camera there, right click orders the selection there.
        if (Find<Minimap>(GetTree().CurrentScene) is { } minimap)
        {
            var rect = minimap.GetGlobalRect();
            var cameraBefore = _camera.GlobalPosition;
            await Click(rect.Position + rect.Size * 0.5f);
            await Frames(10);
            Check("minimap click moves the camera", _camera.GlobalPosition.DistanceTo(cameraBefore) > 5f, $"{cameraBefore} → {_camera.GlobalPosition}");
            _orders.Clear();
            await Click(rect.Position + rect.Size * 0.45f, MouseButton.Right);
            await Frames(3);
            Check("minimap right click orders a move", _orders.OfType<MoveCommand>().Any(), OrderNames());
            await Shot("minimap");
        }

        await AttackUnderTheTunnelsView(building, enemyOwner, enemyType);
    }

    /// <summary>
    /// An attack that goes on is announced again after the message's interval (60 s) only while the player does not see the
    /// building: not while it is on the screen, but at once when the tunnels under it are shown. An enemy tank fires at
    /// <paramref name="building"/> all the time; both are kept whole. An attack on a space port meanwhile has its own message
    /// and interval (30 s).
    /// </summary>
    private async Task AttackUnderTheTunnelsView(Unit? building, int enemyOwner, string? enemyType)
    {
        if (LayerView.Active is not { } layers)
        {
            GD.Print("QA NOTE units: a lasting attack above the tunnels shown: not checked, the level has no tunnels view");
            return;
        }

        if (building is not { IsAlive: true } || enemyOwner < 0 || enemyType == null || Find<Audio.VoicePresenter>(GetTree().CurrentScene) is not { } voices ||
            GameClock.Current is not { } clock)
        {
            Check("a building and an enemy for a lasting attack", false, $"building {building?.TypeId}, owner {enemyOwner}, type {enemyType}");
            return;
        }

        // How long a place is remembered depends on the game speed, which starts as the player's settings have it.
        var rateBefore = clock.Speed.Rate;
        clock.SetRate(GameSpeed.DefaultRate);
        layers.SetUnderground(false, instant: true);
        Look(building, 40);
        // An attack before this one is over and its message may come again.
        await FastForward(() => false, 61);
        var (x, y) = FreeCellNear(building.Position.Cell, 4);
        var tank = _world.SpawnUnit(enemyType, enemyOwner, FixVec2.CellCenter(x, y), 0, RulesAdapter.ForBlueprint(enemyType));
        _world.Issue(new AttackCommand(enemyOwner, [tank.Id], building.Id));
        List<Unit> fighting = [building, tank];
        // The longest time without a hit on the building: over 15 s the attack would count as a new one.
        var (lastHit, longest) = (-1, 0);
        Task<bool> Attacked(Func<bool> done, double seconds) => FastForward(() =>
        {
            if (building.Hp < building.MaxHp)
                lastHit = _world.Tick;
            else if (lastHit >= 0)
                longest = Math.Max(longest, _world.Tick - lastHit);
            foreach (var unit in fighting)
                _world.ScriptSetHp(unit.Id, unit.MaxHp);
            return done();
        }, seconds);
        bool NewestAt(Unit hit) => voices.Alerts.Newest(voices.AlertTick) is { } place && place.Position == hit.Position && place.Layer == hit.Layer;
        bool Newest() => NewestAt(building);

        var announced = await Attacked(Newest, 60);
        var began = _world.Tick;
        await Attacked(() => !Newest(), 40); // the place is forgotten before the message may come again
        var again = await Attacked(Newest, 40);
        var seconds = (_world.Tick - began) / SimWorld.TicksPerSecond;
        Check("an attack that goes on on the screen is not announced again", announced && !again && seconds > 60, $"announced {announced}, again {again} after {seconds} s");
        // The same spot of the map with the tunnels under it: the building's own place is still in the picture, only not drawn
        // (far enough out that the camera stays above the ground), so that the layer alone decides.
        layers.SetUnderground(true, instant: true);
        Look(building, 40);
        await Frames(2);
        var spot = _view.ToWorld(building.Position, building.Layer, 0f);
        var inPicture = !_camera.Camera.IsPositionBehind(spot) && GetTree().Root.GetVisibleRect().HasPoint(_camera.Camera.UnprojectPosition(spot));
        var repeated = await Attacked(Newest, 10);
        var pause = (double)longest / SimWorld.TicksPerSecond;
        Check("it is announced again while the tunnels under it are shown", inPicture && repeated && pause < 15,
            $"announced {repeated}, its place in the picture {inPicture}, at most {pause:0.0} s between two hits");

        // The attack on the base was announced just now, so only a message of its own lets the space port's through; its
        // place is forgotten after 30 s, so it is still there after 35 s only if the message came again. The space port
        // stands apart from the base, so that the tank has a free line of fire.
        if (SpawnFinished(_hud.Faction switch { ParFaction.UCS => "UCSBSS", ParFaction.LC => "LCBSS", _ => "EDBSS" }, FreeCellNear(building.Position.Cell, 14)) is { } port)
        {
            var (px, py) = FreeCellNear(port.Position.Cell, 5);
            var second = _world.SpawnUnit(enemyType, enemyOwner, FixVec2.CellCenter(px, py), 0, RulesAdapter.ForBlueprint(enemyType));
            fighting.AddRange([port, second]);
            _world.Issue(new AttackCommand(enemyOwner, [second.Id], port.Id));
            var portAnnounced = await Attacked(() => NewestAt(port), 15);
            var portTick = _world.Tick;
            await Attacked(() => false, 35);
            var portAgain = NewestAt(port);
            var portSeconds = (_world.Tick - portTick) / SimWorld.TicksPerSecond;
            Check("an attack on the space port meanwhile has its own message and interval", portAnnounced && portAgain && portSeconds > 30,
                $"announced {portAnnounced}, again {portAgain} after {portSeconds} s; {port.TypeId} at {port.Position.Cell} last hit by {port.LastAttackerId}, {second.TypeId} {second.Id} at {second.Position.Cell}");
            _world.ScriptKillUnit(second.Id);
        }
        else
        {
            Check("a space port for a second attack", false);
        }

        layers.SetUnderground(false, instant: true);
        clock.SetRate(rateBefore);
        _world.ScriptKillUnit(tank.Id);
        await Frames(5);
    }

    /// <summary>
    /// A click and hovering on every cell of the largest own building pick it, not only on its anchor cell (where the
    /// building's position is), and so does a click on the top of its model, also where the ground behind it on screen
    /// is another building's cell (one is placed there when the site is free). Units near it would win the click, so the
    /// building is one with none within two cells. Returns the building.
    /// </summary>
    private async Task<Unit?> BuildingCellClicks()
    {
        var building = _world.Units.Where(u => u is { IsAlive: true, IsStructure: true, UnderConstruction: false } && u.Owner == _player && u.Footprint.Count > 1 &&
                                               !_world.Units.Any(o => o.IsAlive && !o.IsStructure && u.Footprint.Any(c =>
                                                   Math.Abs(o.Position.Cell.X - c.X) <= 2 && Math.Abs(o.Position.Cell.Y - c.Y) <= 2)))
            .OrderByDescending(u => u.Footprint.Count).FirstOrDefault();
        if (building == null)
        {
            Check("a building of several cells", false);
            return null;
        }

        Look(building, 14);
        await Frames(10);
        var missed = new List<string>();
        var unhovered = new List<string>();
        var covered = new List<string>();
        foreach (var (x, y) in building.Footprint)
        {
            var screen = CellScreen(x, y);
            // A neighbour's model drawn over the cell's middle takes it, as on screen.
            if (CoveredBy(screen, building) is { } other)
            {
                covered.Add($"({x}, {y}) by {other.Unit.TypeId}");
                continue;
            }

            if (_selection.HoverAt(screen)?.Unit.Id != building.Id)
                unhovered.Add($"({x}, {y}): {_selection.HoverAt(screen)?.Unit.Id ?? 0}");
            await ClickAlone(screen);
            if (_selection.SelectedIds.Count != 1 || !_selection.SelectedIds.Contains(building.Id))
                missed.Add($"({x}, {y}): {Ids()}");
        }

        _selection.Select([building.Id]);
        await Frames(3);
        await Shot("building");
        var detail = $"{building.TypeId}, {building.Footprint.Count} cells, anchor {building.Position.Cell}" +
                     (covered.Count > 0 ? $", covered on screen {string.Join("; ", covered)}" : "");
        if (covered.Count == building.Footprint.Count)
            Check("a building with cells not covered by its neighbours", false, detail);
        Check("a click on every cell of a building selects it", missed.Count == 0, missed.Count > 0 ? $"{detail}, missed {string.Join("; ", missed)}" : detail);
        Check("hovering every cell of a building marks it", unhovered.Count == 0, unhovered.Count > 0 ? $"{detail}, missed {string.Join("; ", unhovered)}" : detail);

        // The top of the model: the ground under the cursor lies behind the building on screen.
        if (_view.ViewOf(building.Id)?.TopPoint() is { } top && !_camera.Camera.IsPositionBehind(top))
        {
            var screen = _camera.Camera.UnprojectPosition(top);
            Unit? behind = null;
            var placed = false;
            if (_selection.GroundPicker(screen) is { } ground)
            {
                (int X, int Y) cell = (Mathf.FloorToInt(ground.X), Mathf.FloorToInt(ground.Z));
                behind = _world.Units.FirstOrDefault(u => u is { IsAlive: true, IsStructure: true } && u != building && (u.Position.Cell == cell || u.Footprint.Contains(cell)));
                if (behind == null && !building.Footprint.Contains(cell))
                    placed = (behind = SpawnFinishedAt(building.TypeId, cell)) != null;
                await Frames(10);
            }

            await ClickAlone(screen);
            Check("a click on the top of a building selects it, not the building behind it", _selection.SelectedIds.Count == 1 && _selection.SelectedIds.Contains(building.Id),
                $"{Ids()}, behind {behind?.TypeId ?? "nothing"}{(placed ? " (placed)" : "")}");
            if (placed)
                _world.ScriptKillUnit(behind!.Id); // placed is set only with a building
        }

        _selection.Select([]);
        await PastDoubleClick(); // the next click (on a unit) must not count as a double click
        return building;
    }

    /// <summary>Another building whose drawn model lies in front of the ground at a screen point, or null.</summary>
    private UnitView? CoveredBy(Vector2 screen, Unit building)
    {
        if (_selection.GroundPicker(screen) is not { } ground)
            return null;
        var origin = _camera.Camera.ProjectRayOrigin(screen);
        var ray = _camera.Camera.ProjectRayNormal(screen);
        var depth = ground.DistanceTo(origin);
        return _view.Views.FirstOrDefault(v => v.Unit.IsStructure && v.Unit.Id != building.Id && v.Visible && v.ModelHit(origin, ray) is { } hit && hit < depth);
    }

    /// <summary>A left click apart from the last one, on an empty selection.</summary>
    private async Task ClickAlone(Vector2 screen)
    {
        _selection.Select([]);
        await PastDoubleClick();
        await Click(screen);
        await Frames(3);
    }

    /// <summary>Waits out the double-click window (0.35 s): it is real time, not frames.</summary>
    private async Task PastDoubleClick() =>
        await ToSignal(GetTree().CreateTimer(0.4, processAlways: true, processInPhysics: false, ignoreTimeScale: true), SceneTreeTimer.SignalName.Timeout);

    /// <summary>A finished building of a type for <paramref name="owner"/> (default: the local player) with its anchor on a cell, or null where it does not fit.</summary>
    private Unit? SpawnFinishedAt(string typeId, (int X, int Y) at, int? owner = null)
    {
        var blueprint = RulesAdapter.BuildingBlueprint(typeId.Split('#')[0].Trim(), []);
        var footprint = LevelLoader.FootprintCells(blueprint, at.X, at.Y, 128);
        if (!footprint.All(f => _world.Nav.IsPassable(f.X, f.Y) && !_world.Units.Any(u => u.IsAlive && (u.Position.Cell == f || u.Footprint.Contains(f)))))
            return null;
        return _world.SpawnStructure(blueprint, owner ?? _player, at, LevelLoader.SimHeading(128), RulesAdapter.ForBlueprint(blueprint), footprint);
    }

    /// <summary>Every building type via the HUD (ghost, rotation, invalid site), construction, production incl. a custom design, research, harvesting.</summary>
    private async Task Build()
    {
        if (!await RequireGame())
            return;
        _world.SetMoney(_player, 500000);
        var faction = _hud.Faction;
        var builder = BuildAnchor();
        Check("constructor available", builder != null);
        if (builder == null)
            return;
        var moneyStart = _world.Player(_player).Money;
        SelectBuilder(builder);
        Look(builder, 24);
        await Frames(5);
        Key(GameHud.BuildKey);
        await Frames(10);
        Check("B opens the build menu", _hud.BuildMenuRequested, $"constructors {_hud.Current.Constructors.Count}");
        await Shot("buildmenu");

        // Invalid site: on an own building.
        var designs = HudCatalog.Buildings(faction);
        var blocker = _world.Units.First(u => u.Owner == _player && u.IsStructure && u.Footprint.Count > 0);
        _hud.BeginPlacement(designs[0]);
        await Frames(2);
        Check("placement mode", _hud.Mode == HudMode.Place);
        var (bx, by) = blocker.Footprint[0];
        LookCell(bx, by, 24);
        await Frames(3);
        _hud.Ghost.MoveTo(bx, by); // the ghost follows the mouse in a real game (a click alone missed the ground at 1 FPS)
        _orders.Clear();
        await Click(CellScreen(bx, by));
        await Frames(3);
        Check("blocked site refused", !_orders.OfType<BuildCommand>().Any() && _hud.Mode == HudMode.Place && !_hud.Ghost.Valid);
        // The plan says so on the ground: the red symbol on every cell, the cells under the blocker tinted.
        var blockedPlan = _hud.Ghost.PlanMarks.Take(_hud.Ghost.Footprint.Count).ToList();
        var blockedProblem = PlanProblem();
        Check("blocked plan on the ground", blockedProblem == null && blockedPlan.Any(m => (m.Mark & PlacementMarks.BlockingBit) != 0),
            blockedProblem ?? $"{blockedPlan.Count(m => (m.Mark & PlacementMarks.BlockingBit) != 0)} of {blockedPlan.Count} cells blocking");
        await Shot("ghost_blocked");
        Key(Godot.Key.Escape);
        await Frames(2);
        Check("Esc cancels placement", _hud.Mode == HudMode.None);

        var placed = new List<(BuildingDesign Design, Unit Site)>();
        var origin = builder.Position.Cell;
        await FactoryKeepsHeading(designs, builder);
        // (Shipyards need a shore: the naval scenario places them.)
        foreach (var design in designs.Where(d => d.Stats.Structure?.Shipyard != true))
        {
            foreach (var r in design.Stats.RequiredResearch)
                _world.GrantResearch(_player, r);
            if (BuildAnchor() is not { } b)
                break;
            SelectBuilder(b);
            await Frames(2);
            _hud.BeginPlacement(design);
            await Frames(1);
            if (_hud.Mode != HudMode.Place)
            {
                Check($"place {design.Type}", false, "placement did not start");
                continue;
            }

            if (placed.Count == 0)
            {
                var heading = _hud.Ghost.MisHeading;
                Key(InputBindings.PrimaryKey(KeyActions.PlaceRotate));
                await Frames(1);
                Check("R rotates the ghost", _hud.Ghost.MisHeading != heading, $"{heading} → {_hud.Ghost.MisHeading}");
            }

            if (FindSite(origin) is not { } site)
            {
                Check($"place {design.Type}", false, "no free site");
                await CancelMode();
                continue;
            }

            LookCell(site.X, site.Y, 26);
            await Frames(3);
            _hud.Ghost.MoveTo(site.X, site.Y); // the ghost follows the mouse in a real game
            await Frames(2);
            // A harvester may have driven onto the site since it was found: another one then.
            for (var again = 0; again < 3 && !_hud.Ghost.Valid && FindSite(origin) is { } other; again++)
            {
                GD.Print($"QA NOTE build: the site of {design.Type} at {site} was blocked before the click ({BlockedBy()}); another one");
                site = other;
                LookCell(site.X, site.Y, 26);
                await Frames(3);
                _hud.Ghost.MoveTo(site.X, site.Y);
                await Frames(2);
            }

            // The plan on the ground: the verdict on every cell, a pad on each exit, landing or loading cell, the arrow.
            var pads = ServiceCellCount(design.Stats, site);
            var planProblem = PlanProblem();
            Check($"plan of {design.Type}", planProblem == null && _hud.Ghost.Valid,
                planProblem ?? $"{_hud.Ghost.PlanMarks.Count} marks, {pads} pads, power {_hud.Ghost.Power}, valid {_hud.Ghost.Valid}");
            if (placed.Count == 0)
                await Shot("ghost_valid");
            else if (pads == 2 && !_loadingShot)
            {
                // The two loading pads and the arrow next to the ghost.
                _loadingShot = true;
                await Frames(2);
                await Shot("ghost_loading");
            }
            var events = 0;
            BuildCommand? order = null;
            var started = false;
            for (var attempt = 0; attempt < 4; attempt++)
            {
                _orders.Clear();
                events = _events.Count;
                await Click(CellScreen(site.X, site.Y));
                await Frames(3);
                order = _orders.OfType<BuildCommand>().FirstOrDefault();
                // LC: on the delivery queue's next look (21 ticks), or once the transporters of the buildings before are gone (at most 6 fly).
                started = order != null && await FastForward(() => SiteBlocked() || _events.Skip(events).OfType<ConstructionStarted>().Any(), 60) && !SiteBlocked();
                // A unit (mostly an own harvester) may have driven onto the site before the click or before the builder got there, and
                // the site is rightly refused then: placed again. A site refused for a lasting reason is found again and fails; any
                // other failure stands.
                if (started || attempt == 3 || !(order == null ? !_hud.Ghost.Valid : SiteBlocked()))
                    break;
                GD.Print($"QA NOTE build: the site of {design.Type} at {site} was blocked meanwhile ({BlockedBy()}); placed again");
                await CancelMode();
                SelectBuilder(b);
                await Frames(2);
                _hud.BeginPlacement(design);
                if (FindSite(origin) is not { } next)
                    break;
                site = next;
                LookCell(site.X, site.Y, 26);
                await Frames(3);
                _hud.Ghost.MoveTo(site.X, site.Y);
                await Frames(2);
            }

            // Who stands on the site now, for the log.
            string BlockedBy()
            {
                var cells = LevelLoader.FootprintCells(design.Blueprint, site.X, site.Y, _hud.Ghost.MisHeading);
                return _world.Units.FirstOrDefault(u => !u.IsStructure && cells.Contains(u.Position.Cell)) is { } unit
                    ? $"{unit.TypeId} #{unit.Id} of player {unit.Owner}, order {unit.Order}"
                    : "no unit on it now";
            }

            bool SiteBlocked() => _events.Skip(events).OfType<CommandRejected>().Any(e => e.Player == _player && e.Reason == "site blocked");

            var siteUnit = _events.Skip(events).OfType<ConstructionStarted>().Select(e => _world.Find(e.StructureId)).FirstOrDefault(u => u != null);
            Check($"place {design.Type}", order != null && started && siteUnit != null, order == null ? $"no order, mode {_hud.Mode}, ghost valid {_hud.Ghost.Valid}" : $"site {siteUnit?.Id}");
            if (siteUnit == null)
            {
                await CancelMode();
                continue;
            }

            placed.Add((design, siteUnit));
            // LC: the first building of several cells on its way down, under its three transporters and their beams.
            if (!_deliveryShot && siteUnit.Footprint.Count > 1 && _world.DeliveryOf(siteUnit.Id) is { } flight)
            {
                _deliveryShot = true;
                await FastForward(() => flight.Height < flight.Foundation + 1300 || !siteUnit.InDelivery, 60);
                Look(siteUnit, 24);
                await Frames(10);
                Check("delivered building hangs under its transporters", siteUnit.InDelivery && _view.ViewOf(siteUnit.Id) is { } hanging &&
                                                                         hanging.Position.Y > _view.HeightSampler(hanging.Position.X, hanging.Position.Z) + 1f,
                    $"height {flight.Height}, foundation {flight.Foundation}");
                foreach (var id in new[] { flight.LeaderId, flight.EscortA, flight.EscortB })
                    CheckMesh($"transporter #{id} is drawn with the rules' model", _world.Find(id), "LCUBU1");

                await Shot("delivery");
            }

            // The power plant (painted, without equipment) wears the player's colour as a site and when it is finished.
            var plant = design.Stats.Structure?.Role == StructureRole.PowerPlant;
            if (plant)
            {
                // LC: it hangs under its transporters instead of being built, and is finished when it lands.
                await FastForward(() => siteUnit.InDelivery
                    ? _world.DeliveryOf(siteUnit.Id) is { } lowered && lowered.Height < lowered.Foundation + 1300
                    // Half done; UCS: a little into the opening of its dome, which hides the painted building until then.
                    : !siteUnit.UnderConstruction || siteUnit.BuildProgress.ToFloat() >= (siteUnit.Stats.Structure is { DomeOpeningTicks: > 0 }
                        ? siteUnit.Stats.WorkTicks + 5
                        : siteUnit.Stats.BuildTicks * 0.5f), 120, 4);
                Look(siteUnit, 18);
                await Frames(4);
                if (siteUnit.UnderConstruction || siteUnit.InDelivery)
                    CheckColour("the power plant's site wears the player's colour", siteUnit);
                else
                    GD.Print($"QA NOTE {_scenario}: the power plant was finished before its site was looked at");
                await Shot("plant_site");
            }

            // One site after the other: an ED builder is tied to its site until it is done (a UCS one is free once the scaffold is closed).
            var done = await FastForward(() => !siteUnit.UnderConstruction || !siteUnit.IsAlive, 240);
            Check($"construct {design.Type}", done && siteUnit.IsAlive, $"progress {siteUnit.BuildProgress}, builder order {Constructor()?.Order}");
            if (plant && done && siteUnit.IsAlive)
            {
                await Frames(6);
                CheckColour("the finished power plant wears the player's colour", siteUnit);
                await Shot("plant_finished");
            }
        }

        CheckOwnColours("every painted building and vehicle of the base wears the player's colour");
        await Shot("base_built");

        // Factory production, standard and custom design (designer: G).
        var factory = _world.Units.Where(u => u.Owner == _player && u.IsAlive && !u.UnderConstruction && u.Stats.Structure?.Role == StructureRole.Factory &&
                                              HudCatalog.BuildingType(u.TypeId) != "WaterBase").OrderBy(u => HudCatalog.BuildingType(u.TypeId) != "Factory").FirstOrDefault();
        Check("factory available", factory != null);
        if (factory != null)
        {
            _selection.Select([factory.Id]);
            Look(factory, 22);
            await Frames(5);
            await Shot("factory");
            var design = HudCatalog.DesignsFor(_world, factory).FirstOrDefault(d => d.Group == DesignGroup.Land && !d.Custom);
            Check("factory offers designs", design != null, $"{factory.TypeId} ({HudCatalog.BuildingType(factory.TypeId)})");
            if (design != null)
            {
                foreach (var r in design.Stats.RequiredResearch)
                    _world.GrantResearch(_player, r);
                var events = _events.Count;
                _hud.Produce(design, false);
                var produced = await FastForward(() => _events.Skip(events).OfType<UnitProduced>().Any(p => p.FactoryId == factory.Id), 300);
                Check($"produce {design.Blueprint}", produced, $"progress {factory.ProductionProgress}");
            }

            Key(GameHud.DesignerKey);
            await Frames(10);
            Check("G opens the designer", _hud.DesignerOpen);
            await Frames(20);
            await Shot("designer");
            // The designer's own button saves its current design (falls back to a design saved directly).
            var savedBefore = DesignStore.For(faction).Count;
            await ClickControl(Find<Button>(GetTree().CurrentScene, b => b.TooltipText == UiText.L("Entwurf speichern; er erscheint sofort in der Produktionsliste.") && b.IsVisibleInTree()));
            await Frames(5);
            var custom = DesignStore.For(faction).Count > savedBefore ? DesignStore.For(faction)[^1].Blueprint : null;
            Check("designer button saves the design", custom != null, custom ?? "nothing saved");
            custom ??= SaveCustomDesign(faction);
            Check("custom design saved", custom != null && HudCatalog.DesignsFor(_world, factory).Any(d => d.Blueprint == custom), custom ?? "none");
            Key(Godot.Key.Escape);
            await Frames(5);
            Check("Esc closes the designer", !_hud.DesignerOpen);
            if (custom != null && HudCatalog.DesignsFor(_world, factory).FirstOrDefault(d => d.Blueprint == custom) is { } customDesign)
            {
                var events = _events.Count;
                _hud.Produce(customDesign, false);
                var produced = await FastForward(() => _events.Skip(events).OfType<UnitProduced>().Any(p => _world.Find(p.UnitId)?.TypeId == custom), 400);
                Check("produce the custom design", produced);
                if (_events.Skip(events).OfType<UnitProduced>().Select(p => _world.Find(p.UnitId)).FirstOrDefault(u => u?.TypeId == custom) is { } unit)
                {
                    Look(unit, 8);
                    await Frames(10);
                    await Shot("custom_unit");
                }
            }
        }

        // Research.
        var lab = _world.Units.FirstOrDefault(u => u.Owner == _player && u.IsAlive && !u.UnderConstruction && u.Stats.Structure?.Role == StructureRole.ResearchCenter);
        // The one built may have been shot by an enemy standing near its site (LC's deliveries take minutes): the research
        // step is then left out (the panels scenario covers research).
        var lost = _events.OfType<UnitDestroyed>().FirstOrDefault(d => d.Owner == _player &&
                                                                      placed.Any(p => p.Site.Id == d.UnitId && p.Design.Stats.Structure?.Role == StructureRole.ResearchCenter));
        if (lab == null && lost != null)
            GD.Print($"QA NOTE build: the research centre built ({lost.TypeId}) was destroyed at tick {lost.Tick} by #{lost.KillerId} " +
                     $"{_world.Find(lost.KillerId)?.TypeId}; no research step");
        else
            Check("research centre available", lab != null);
        if (lab != null)
        {
            _selection.Select([lab.Id]);
            await Frames(5);
            var topic = HudCatalog.ResearchTopics(_world, faction)
                .FirstOrDefault(t => !_world.Player(_player).Research.Completed.Contains(t.Id) && _world.MeetsRequirements(_player, t.Def.Requires));
            if (topic != null)
            {
                var events = _events.Count;
                _hud.Research(topic);
                await Frames(3);
                await Shot("research");
                var done = await FastForward(() => _events.Skip(events).OfType<ResearchCompleted>().Any(r => r.ResearchId == topic.Id), 600);
                Check($"research {topic.Name}", done);
            }
            else
            {
                Check("research topic available", false);
            }
        }

        var earned = _events.OfType<CreditsEarned>().Where(c => c.Owner == _player).Sum(c => c.Amount);
        Check("harvesting earns credits", earned > 0, $"{earned} CR earned, money {moneyStart} → {_world.Player(_player).Money}");
    }

    /// <summary>Wall line, bridge, levelling and trench (ED/UCS) or the laser fence (LC) through the command card keys.</summary>
    private async Task Works()
    {
        if (!await RequireGame())
            return;
        _world.SetMoney(_player, 500000);
        var builder = BuildAnchor();
        Check("constructor available", builder != null);
        if (builder == null)
            return;
        SelectBuilder(builder);
        await Frames(5);
        var origin = builder.Position.Cell;

        // Wall / laser fence: two clicks.
        var wall = _hud.WallBlueprintFor(_hud.Current);
        Check("wall type", wall != null, wall ?? "none");
        if (wall != null)
        {
            foreach (var r in RulesAdapter.ForBlueprint(wall).RequiredResearch)
                _world.GrantResearch(_player, r);
            Key(GameHud.WallKey);
            await Frames(2);
            Check(", starts the wall line", _hud.Mode == HudMode.Line && _hud.LineKind is WorksKind.Wall or WorksKind.LaserWall, $"{_hud.Mode} {_hud.LineKind}");
            // At least three pieces: LC's fence passes over cells that can't take a post instead of refusing the line.
            var line = FindLine(origin, 6, (a, b) => _world.PlanWall(_player, a, b, wall) is { CanBuild: true } plan && plan.Pieces.Count(p => p.Valid) >= 3);
            if (line is { } l)
            {
                // The camera must stand still: a click whose press and release land on different cells is a drag, a line of its own.
                LookCell((l.A.X + l.B.X) / 2, (l.A.Y + l.B.Y) / 2, 22);
                await Frames(30);
                _orders.Clear();
                await Click(CellScreen(l.A.X, l.A.Y));
                await Click(CellScreen(l.B.X, l.B.Y));
                await Frames(3);
                var order = _orders.OfType<BuildWallCommand>().FirstOrDefault();
                Check("wall order", order != null, OrderNames());
                var job = _world.Units.Count(u => u.Owner == _player && u.Stats.Works is WorksKind.Wall or WorksKind.LaserWall);
                await FastForward(() => _world.Units.Count(u => u.Owner == _player && u.Stats.Works is WorksKind.Wall or WorksKind.LaserWall && !u.UnderConstruction) >= 3, 240);
                var finished = _world.Units.Count(u => u.Owner == _player && u.Stats.Works is WorksKind.Wall or WorksKind.LaserWall && !u.UnderConstruction);
                Check("wall segments built", finished >= 2,
                    $"{job} pieces, {finished} finished; line {l.A}->{l.B}, order {order?.From}->{order?.To}, " +
                    $"plan {(order != null ? _world.PlanWall(_player, order.From, order.To, wall).Pieces.Count(p => p.Valid) : 0)}, " +
                    $"waiting {_world.Player(_player).Deliveries.Count}, flights {_world.DeliveryFlights.Count}");
                await Shot("wall");
                LookCell((l.A.X + l.B.X) / 2, (l.A.Y + l.B.Y) / 2, 9);
                await Frames(20);
                await Shot("wall_close");
            }
            else
            {
                Check("wall site", false, "no straight free line found");
            }

            await CancelMode();
        }

        // Bridge (ED/UCS builders).
        _selection.Select([builder.Id]);
        await Frames(3);
        if (GameHud.BridgeFor(_hud.Current) is { } set)
        {
            Key(GameHud.BridgeKey);
            await Frames(2);
            Check(". starts the bridge", _hud.LineKind == WorksKind.Bridge, $"{_hud.Mode} {_hud.LineKind}");
            var crossing = FindLine(origin, 0, (a, b) => LandWay(builder.Position.Cell, a) && _world.PlanBridge(_player, a, b, set, true).CanBuild, maxRadius: 60, water: true);
            if (crossing is { } c)
            {
                await Explore(((c.A.X + c.B.X) / 2, (c.A.Y + c.B.Y) / 2), 12);
                LookCell((c.A.X + c.B.X) / 2, (c.A.Y + c.B.Y) / 2, 30);
                await Frames(3);
                _orders.Clear();
                await Click(CellScreen(c.A.X, c.A.Y));
                await Click(CellScreen(c.B.X, c.B.Y));
                await Frames(3);
                Check("bridge order", _orders.OfType<BuildBridgeCommand>().Any(), $"{c.A}→{c.B} {OrderNames()}");
                await FastForward(() => _world.Units.Any(u => u.Owner == _player && u.Stats.Works == WorksKind.Bridge && !u.UnderConstruction), 400);
                Check("bridge piece built", _world.Units.Any(u => u.Owner == _player && u.Stats.Works == WorksKind.Bridge && !u.UnderConstruction));
                await Shot("bridge");
            }
            else
            {
                Check("bridge site", false, "no crossing within 60 cells");
            }

            await CancelMode();
        }

        // Levelling and trench (";" twice switches to trenches).
        _selection.Select([builder.Id]);
        await Frames(3);
        if (_hud.CanTerraform(_hud.Current))
        {
            Key(GameHud.TerraformKey);
            await Frames(2);
            Check("; starts levelling", _hud.LineKind == WorksKind.Flatten, _hud.LineKind.ToString());
            var (fx, fy) = FreeCellNear(origin, 7);
            LookCell(fx, fy, 22);
            await Frames(30); // the camera standing still, as for the wall line
            _orders.Clear();
            await Drag(CellScreen(fx, fy), CellScreen(fx + 3, fy + 3));
            await Frames(3);
            Check("flatten order", _orders.OfType<FlattenCommand>().Any(), OrderNames());
            Key(GameHud.TerraformKey);
            await Frames(2);
            if (_hud.LineKind != WorksKind.Trench)
            {
                Key(GameHud.TerraformKey);
                await Frames(2);
            }

            Check("; again switches to trenches", _hud.LineKind == WorksKind.Trench, _hud.LineKind.ToString());
            var trench = FindLine(origin, 5, (a, b) => _world.PlanTrench(_player, a, b).CanBuild, minRadius: 9);
            if (trench is { } t)
            {
                LookCell(t.A.X, t.A.Y, 22);
                await Frames(30);
                await Click(CellScreen(t.A.X, t.A.Y), shift: true);
                await Click(CellScreen(t.B.X, t.B.Y), shift: true);
                await Frames(3);
                Check("trench order", _orders.OfType<DigTrenchCommand>().Any(), OrderNames());
            }

            await CancelMode();
            await FastForward(() => false, 60);
            await Shot("terraform");
        }
    }

    /// <summary>Underground view (U), placement disabled there, a tunnel entrance, digging, and a unit riding the lift.</summary>
    private async Task Underground()
    {
        if (!await RequireGame())
            return;
        _world.SetMoney(_player, 500000);
        var layers = LayerView.Active;
        Check("level has an underground layer", layers != null);
        if (layers == null)
            return;
        var builder = BuildAnchor();
        if (builder == null)
        {
            Check("constructor available", false);
            return;
        }

        SelectBuilder(builder);
        Look(builder, 24);
        await Frames(3);
        Key(InputBindings.PrimaryKey(KeyActions.ToggleLayer));
        Check("U switches to the underground", await Until(() => LayerView.IsUnderground, 60));
        await Frames(40);
        await Shot("underground");

        var design = HudCatalog.Buildings(_hud.Faction).FirstOrDefault(b => b.Stats.Structure?.Role == StructureRole.TunnelEntrance);
        var anyDesign = HudCatalog.Buildings(_hud.Faction)[0];
        _hud.BeginPlacement(anyDesign);
        Key(GameHud.WallKey);
        await Frames(2);
        Check("no placement underground", _hud.Mode == HudMode.None, _hud.Mode.ToString());

        Key(InputBindings.PrimaryKey(KeyActions.ToggleLayer));
        Check("U switches back to the surface", await Until(() => !LayerView.IsUnderground, 60));
        await Frames(20);
        if (design == null)
        {
            // LC has no tunnel entrances or diggers (as in the original).
            Check("tunnel entrance in the build menu", _hud.Faction == ParFaction.LC, $"{_hud.Faction} has none");
            return;
        }

        foreach (var r in design.Stats.RequiredResearch)
            _world.GrantResearch(_player, r);
        _selection.Select([builder.Id]);
        await Frames(3);
        _hud.BeginPlacement(design);
        // An entrance needs a tunnel cell below: search near the base for a site the ghost accepts that lies over a tunnel.
        var tunnels = _world.Underground;
        var site = FindSite(builder.Position.Cell, c => _world.Underground.IsPassable(c.X, c.Y), 60);
        Check("entrance site over a tunnel", site != null);
        if (site is not { } s)
        {
            await CancelMode();
            return;
        }

        LookCell(s.X, s.Y, 26);
        await Frames(3);
        _hud.Ghost.MoveTo(s.X, s.Y);
        var events = _events.Count;
        await Click(CellScreen(s.X, s.Y));
        await Frames(3);
        var opened = await FastForward(() => _events.Skip(events).OfType<EntranceOpened>().Any(), 400);
        Check("entrance built and opened", opened, $"orders {OrderNames()}");
        await Shot("entrance");
        if (!opened)
            return;

        // A unit rides down: move order on the underground layer.
        var rider = SpawnSquad(1, 0).Select(_world.Find).FirstOrDefault();
        if (rider == null)
            return;
        _selection.Select([rider.Id]);
        Key(InputBindings.PrimaryKey(KeyActions.ToggleLayer));
        await Until(() => LayerView.IsUnderground, 60);
        await Frames(10);
        var entrance = _events.Skip(events).OfType<EntranceOpened>().First();
        var below = FreeCellNear((entrance.X, entrance.Y), 3, layer: SimWorld.UndergroundLayer);
        LookCell(below.X, below.Y, 20);
        await Frames(5);
        _orders.Clear();
        await Click(CellScreen(below.X, below.Y, underground: true), MouseButton.Right);
        await Frames(3);
        Check("move order underground", _orders.OfType<MoveCommand>().Any(m => m.TargetLayer == SimWorld.UndergroundLayer), OrderNames());
        var rode = await FastForward(() => rider.Layer == SimWorld.UndergroundLayer, 120);
        Check("unit reaches the underground through the entrance", rode, $"layer {rider.Layer}, at {rider.Position.Cell}");
        await Frames(10);
        Look(rider, 14);
        await Frames(10);
        await Shot("rider_underground");

        // Digging: the minimap's tunnel buttons with a digger selected underground.
        var digger = _world.Units.FirstOrDefault(u => u.Owner == _player && u.IsAlive && u.Stats.Builder?.TunnelId >= 0);
        if (digger != null)
        {
            _selection.Select([digger.Id]);
            await Frames(5);
            var button = Find<Button>(GetTree().CurrentScene, b => b.Name != "" && b.GetParent()?.Name == "TunnelOrders" && b.IsVisibleInTree());
            Check("tunnel buttons shown for a digger underground", button != null);
            if (button != null)
            {
                await ClickControl(button);
                // From the tunnel next to the entrance into rock (a line through dug cells only has nothing to dig).
                var start = FreeCellNear((entrance.X, entrance.Y), 2, layer: SimWorld.UndergroundLayer);
                var (dx, dy) = new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }
                    .OrderByDescending(d => Enumerable.Range(1, 6).Count(i => !_world.Underground.IsPassable(start.X + d.Item1 * i, start.Y + d.Item2 * i))).First();
                var end = (X: start.X + dx * 6, Y: start.Y + dy * 6);
                LookCell(start.X, start.Y, 20);
                await Frames(3);
                _orders.Clear();
                await Click(CellScreen(start.X, start.Y, underground: true));
                await Click(CellScreen(end.X, end.Y, underground: true));
                await Frames(3);
                Check("dig order", _orders.OfType<DigTunnelCommand>().Any(), OrderNames());
                var digEvents = _events.Count;
                var dug = await FastForward(() => _events.Skip(digEvents).OfType<TunnelDug>().Any(), 300);
                Check("tunnel cells dug", dug, $"{start}→{end}, rock cells {Enumerable.Range(1, 6).Count(i => !_world.Underground.IsPassable(start.X + dx * i, start.Y + dy * i))}, digger order {digger.Order} layer {digger.Layer}");
                await Shot("digging");
            }
        }
    }

    /// <summary>
    /// Resuming construction (SelectionController.OrderMove): an ED builder stopped halfway resumes when its site is
    /// right-clicked; two builders help together; a UCS site builds itself and takes no help (AssistSelfBuilding); a stopped
    /// harvester resumes on a right click on a refinery.
    /// </summary>
    private async Task Assist()
    {
        if (!await RequireGame())
            return;
        _world.SetMoney(_player, 500000);
        var builder = _world.Units.FirstOrDefault(u => u.Owner == _player && u.IsAlive && !u.IsStructure && u.Stats.CanBuild);
        if (builder == null)
        {
            Check("mobile builder (LC sites assemble themselves)", _hud.Faction == ParFaction.LC, _hud.Faction.ToString());
            return;
        }

        // No built-in weapons: AssistSelfBuilding's total leaves out their build time.
        var design = HudCatalog.Buildings(_hud.Faction).First(b => b.Stats.Structure?.Role == StructureRole.PowerPlant && b.Stats.Weapons.Count == 0);
        // The side whose sites build themselves, as the original has it, not read from the flag under test (StructureStats.BuildsAlone).
        var alone = _hud.Faction == ParFaction.UCS;
        foreach (var round in new[] { 1, 2 })
        {
            var builders = new List<Unit> { builder };
            if (round == 2)
            {
                var (hx, hy) = FreeCellNear(builder.Position.Cell, 2);
                builders.Add(_world.SpawnUnit(builder.TypeId, _player, FixVec2.CellCenter(hx, hy), builder.Heading, builder.Stats));
            }

            _selection.Select([builder.Id]);
            await Frames(3);
            _hud.BeginPlacement(design);
            if (FindSite(builder.Position.Cell) is not { } site)
            {
                Check($"round {round}: site", false);
                await CancelMode();
                return;
            }

            LookCell(site.X, site.Y, 24);
            await Frames(3);
            _hud.Ghost.MoveTo(site.X, site.Y);
            var events = _events.Count;
            _orders.Clear();
            var mode = _hud.Mode;
            var valid = _hud.Ghost.Valid;
            using var domes = WatchDomes(); // before the site is there: its dome's first sound comes in its first tick
            await Click(CellScreen(site.X, site.Y));
            await Frames(3);
            await FastForward(() => _events.Skip(events).OfType<ConstructionStarted>().Any(), 20, scale: 4);
            var building = _events.Skip(events).OfType<ConstructionStarted>().Select(e => _world.Find(e.StructureId)).FirstOrDefault(u => u != null);
            Check($"round {round}: site placed", building != null, $"{OrderNames()}, mode {mode}, ghost valid {valid} at {site}, builder {builder.Order} at {builder.Position.Cell}");
            if (building == null)
                return;
            Check($"round {round}: the site takes help only where it needs its builder", SimWorld.TakesHelp(building) != alone,
                $"takes help {SimWorld.TakesHelp(building)}, faction {_hud.Faction}");
            if (alone)
            {
                await AssistSelfBuilding(round, building, builders, domes);
                continue;
            }

            var part = building.Stats.BuildTicks * 0.3f;
            await FastForward(() => building.BuildProgress.ToFloat() >= part || !building.UnderConstruction, 120);
            Key(GameHud.StopKey);
            await Frames(3);
            var stopped = building.BuildProgress;
            await FastForward(() => false, 5);
            Check($"round {round}: stopped builder leaves the site unfinished", building.UnderConstruction && building.BuildProgress == stopped,
                $"progress {stopped} -> {building.BuildProgress} of {building.Stats.BuildTicks}, builder {builder.Order}");

            _selection.Select(builders.Select(u => u.Id));
            await Frames(3);
            _orders.Clear();
            var cell = building.Footprint.Count > 0 ? building.Footprint[building.Footprint.Count / 2] : building.Position.Cell;
            LookCell(cell.X, cell.Y, 24);
            await Frames(3);
            await Click(CellScreen(cell.X, cell.Y), MouseButton.Right);
            await Frames(3);
            var assist = _orders.OfType<AssistBuildCommand>().FirstOrDefault();
            Check($"round {round}: right click on the site orders {builders.Count} builder(s) to build",
                assist != null && assist.SiteId == building.Id && assist.BuilderIds.Count == builders.Count, OrderNames());
            var startTick = _world.Tick;
            var done = await FastForward(() => !building.UnderConstruction, 240);
            Check($"round {round}: construction resumes and completes", done && building.IsAlive,
                $"{_world.Tick - startTick} ticks, progress {building.BuildProgress}, builders {string.Join(",", builders.Select(b => b.Order))}");
            Check($"round {round}: a site without a dome has none of its sounds and effects", domes.HasWaves && domes.Starts.Count == 0 && domes.Heard.Count == 0,
                $"{domes.Starts.Count} sounds and effects, loop heard in {domes.Heard.Count} ticks");
            await Shot($"round{round}");
        }

        // A stopped harvester resumes on a right click on an own refinery or mine.
        var harvester = _world.Units.FirstOrDefault(u => u.Owner == _player && u.IsAlive && u.Stats.Harvest != null);
        var refinery = _world.Units.FirstOrDefault(u => u.Owner == _player && u.IsAlive && !u.UnderConstruction &&
                                                       u.Stats.Structure?.Role is StructureRole.Refinery or StructureRole.Mine or StructureRole.MiningRefinery);
        if (harvester != null && refinery != null)
        {
            _selection.Select([harvester.Id]);
            await Frames(3);
            Key(GameHud.StopKey);
            await Frames(3);
            var cell = refinery.Footprint.Count > 0 ? refinery.Footprint[refinery.Footprint.Count / 2] : refinery.Position.Cell;
            LookCell(cell.X, cell.Y, 24);
            await Frames(3);
            _orders.Clear();
            await Click(CellScreen(cell.X, cell.Y), MouseButton.Right);
            await Frames(3);
            Check("right click on a refinery resumes harvesting", _orders.OfType<HarvestCommand>().Any(), $"{OrderNames()}, harvester order {harvester.Order}");
        }
    }

    /// <summary>
    /// A round of "assist" on a site that builds itself (UCS, StructureStats.BuildsAlone): its builder is held while the scaffold
    /// closes (stopped then in round 1, left to itself in round 2) and free after it, the site grows by a unit of work a tick all
    /// the time, and a click on it with builders selected is no order to help: in the modern scheme they drive there, in the
    /// original's the click selects the site. Its dome closes, stands and opens again over the building, which is hidden before
    /// and ready after that, with its sounds and the effect at its edges (<see cref="CheckDomeShow"/>).
    /// </summary>
    private async Task AssistSelfBuilding(int round, Unit building, List<Unit> builders, DomeWatch domes)
    {
        var builder = builders[0];
        // The phases come from the rules and the mesh, not from the stats under test: closing, the building's own build time, opening.
        var rules = GameAssets.Rules;
        var entity = rules.Find(building.TypeId.Split('#')[0].Trim());
        var closing = DomeClosingFrame(building);
        var frames = GameAssets.GetMeshInfo($"meshes\\{ParScaffold.Of(rules, entity)?.Mesh}.msh")?.AnimationLengths[2] ?? 0;
        var work = (entity?.BuildTime ?? 0) + closing;
        await FastForward(() => building.BuildProgress.ToFloat() >= closing * 0.5f, 10, scale: 2);
        // The dome's own parts, not the whole model: the building's loops start once it is visible.
        var dome = (_view.ViewOf(building.Id)?.Model as ScaffoldModel)?.Dome;
        List<Transform3D> Pose() => dome == null ? [] : PoseOf(dome);
        var closingPose = Pose();
        CheckDome($"round {round}: the dome closes over the site", building, 1f, closing - 1f, shown: false);
        await Shot($"round{round}_closing");
        Check($"round {round}: the builder is held while the scaffold closes", builder.Order == UnitOrder.Build && building.BuildProgress.ToFloat() < closing,
            $"builder {builder.Order}, progress {building.BuildProgress}, closing {closing}");
        Check($"round {round}: its crane is up meanwhile", builder.BuildArm == BuildArmPhase.Up, $"{builder.BuildArm}");
        if (round == 1)
            Key(GameHud.StopKey);
        await FastForward(() => builder.Order != UnitOrder.Build, 10, scale: 2);
        Check($"round {round}: then it lowers its crane", builder.BuildArm == BuildArmPhase.Lowering, $"{builder.BuildArm}, {builder.BuildArmTicks} ticks left");
        // It is released at the closing, not held for the dome's opening (59 to 76 ticks) too. The slack is the fast-forward's: a frame
        // steps up to 5 ticks, and it waits two frames more.
        const int releaseSlack = 20;
        Check($"round {round}: the builder is free and the site unfinished", builder.Order == UnitOrder.Idle && building.UnderConstruction &&
                                                                             (round == 1) == building.BuildProgress.ToFloat() < closing &&
                                                                             building.BuildProgress.ToFloat() < closing + releaseSlack,
            $"builder {builder.Order}, progress {building.BuildProgress} of {building.Stats.BuildTicks}, closing {closing}, bound {closing + releaseSlack}");
        var (tick, progress) = (_world.Tick, building.BuildProgress.FloorToInt());
        await FastForward(() => false, 5, scale: 4);
        Check($"round {round}: the site goes on by itself, a unit of work a tick", building.UnderConstruction && _world.Tick > tick &&
                                                                                  building.BuildProgress.FloorToInt() - progress == _world.Tick - tick,
            $"progress {progress} -> {building.BuildProgress} in {_world.Tick - tick} ticks");

        var ids = builders.Select(b => b.Id).ToList();
        var cell = building.Footprint.Count > 0 ? building.Footprint[building.Footprint.Count / 2] : building.Position.Cell;
        LookCell(cell.X, cell.Y, 24);
        _selection.Select(ids);
        await Frames(3);
        var at = CellScreen(cell.X, cell.Y);
        var cursor = _selection.CursorAt(at);
        Check($"round {round}: no build cursor on the site", cursor != null && cursor != CursorKind.Build, $"{cursor}");
        _orders.Clear();
        await Click(at, MouseButton.Right);
        await Frames(3);
        Check($"round {round}: right click on the site is a move, not help", _orders.Count == 1 && _orders[0] is MoveCommand move && ids.All(move.UnitIds.Contains), OrderNames());
        try
        {
            GameSettings.MouseScheme = MouseScheme.Original;
            _selection.Select(ids);
            await Frames(3);
            _orders.Clear();
            await Click(ScreenOf(building));
            await Frames(3);
            Check($"round {round}: left click on the site selects it in the original scheme", _orders.Count == 0 && _selection.SelectedIds.Count == 1 && _selection.SelectedIds.Contains(building.Id),
                $"{OrderNames()}, {SelectedText()}, site {building.Id}, unfinished {building.UnderConstruction}");
        }
        finally
        {
            GameSettings.MouseScheme = MouseScheme.Modern; // as every scenario but "mouse" (Run)
        }

        await FastForward(() => building.BuildProgress.ToFloat() >= work - 60, 60, scale: 4);
        CheckDome($"round {round}: the dome stands closed over the work", building, closing, closing, shown: false);
        var workPose = Pose();
        // The size is taken when the site goes up: that of the closed dome and the building in it, as both stand now.
        var site = _view.ViewOf(building.Id)?.Model as ScaffoldModel;
        var size = site?.Size ?? default;
        var closedSize = site == null ? default : SelectionRing.Measure(site, structure: true);
        Check($"round {round}: the site is as large as its closed dome and the building", site != null && Math.Abs(size.Top - closedSize.Top) < 0.01f &&
                                                                                          size.Centre.DistanceTo(closedSize.Centre) < 0.01f && size.Half.DistanceTo(closedSize.Half) < 0.01f,
            $"{size}, closed {closedSize}");
        await Shot($"round{round}_work");
        await FastForward(() => false, 1, scale: 4); // still within the work: 60 ticks were left
        var laterPose = Pose();
        await FastForward(() => building.BuildProgress.ToFloat() >= work + (frames - closing) * 0.5f, 10, scale: 2);
        CheckDome($"round {round}: the dome opens again over the building", building, closing + 1f, frames - 2f, shown: true);
        var openingPose = Pose();
        // What is drawn, not the frame the model reports: the poses of the dome's parts follow its phases.
        Check($"round {round}: the dome is drawn closed over the work, not as it closes", workPose.Count > 0 && !closingPose.SequenceEqual(workPose), $"{closingPose.Count} / {workPose.Count} parts");
        Check($"round {round}: the dome stands still while the work goes on", workPose.Count > 0 && workPose.SequenceEqual(laterPose), $"{workPose.Count} / {laterPose.Count} parts");
        Check($"round {round}: the dome is drawn opening after the work", !openingPose.SequenceEqual(workPose), $"{workPose.Count} / {openingPose.Count} parts");
        await Shot($"round{round}_opening");
        await FastForward(() => !building.UnderConstruction, 60, scale: 4);
        var started = _events.OfType<ConstructionStarted>().FirstOrDefault(e => e.StructureId == building.Id);
        var completed = _events.OfType<ConstructionCompleted>().FirstOrDefault(e => e.StructureId == building.Id);
        var expected = work + frames - closing;
        // The tick the site goes up does the first unit of work.
        Check($"round {round}: the site is done after its build time and both phases of its dome", building.IsAlive && entity != null && started != null && completed != null && completed.Tick - started.Tick + 1 == expected,
            $"up at {started?.Tick}, done at {completed?.Tick}, expected {expected} (stats: {building.Stats.BuildTicks})");
        CheckDomeShow($"round {round}", domes, building, (int)(started?.Tick ?? 0), closing, work);
        await Frames(3);
        Check($"round {round}: the finished building has taken the site's place", _view.ViewOf(building.Id) is { IsConstructionSite: false, Model: not null });
        await Shot($"round{round}");
    }

    /// <summary>The frame a UCS site's dome closes to, from its scaffold's rules, not from the stats under test.</summary>
    private static int DomeClosingFrame(Unit site)
    {
        var rules = GameAssets.Rules;
        return (ParScaffold.Of(rules, rules.Find(site.TypeId.Split('#')[0].Trim()))?.Model as EarthTool.PAR.Models.Building)?.EndOfClosingCopulaAnimation ?? 0;
    }

    /// <summary>Checks a UCS site's model: its dome on a frame between the two given and the building in it shown or not.</summary>
    private void CheckDome(string name, Unit site, float from, float to, bool shown)
    {
        var model = _view.ViewOf(site.Id)?.Model as ScaffoldModel;
        Check(name, model is { Shown: var (frame, building) } && frame >= from && frame <= to && building == shown,
            $"progress {site.BuildProgress} of {site.Stats.BuildTicks}, work {site.Stats.WorkTicks}: {(model == null ? "no scaffold" : $"{model.Shown}")}, expected {from}..{to}, building {shown}");
    }

    /// <summary>Weather sanity (run with --weather=snow|rain|storm): precipitation present, three camera positions, no errors.</summary>
    private async Task Weather()
    {
        if (!await RequireGame())
            return;
        var environment = Atmosphere.EnvironmentController.Instance;
        await Frames(150);
        var state = environment?.Weather ?? default;
        var clear = OS.GetCmdlineUserArgs().Contains("--weather=clear");
        Check(clear ? "no precipitation" : "precipitation", clear ? state.Precipitation < 0.05f : state.Precipitation > 0.2f, $"rain {state.Rain:0.00} snow {state.Snow:0.00} ash {state.Ash:0.00} storm {state.Storm:0.00} overcast {state.Overcast:0.00}");
        var home = _world.Units.First(u => u.Owner == _player);
        Look(home, 26);
        await Frames(60);
        await Shot("base");
        _camera.LookAtPoint(_view.ToWorld(home.Position, 0) + new Vector3(30, 0, 30), 60);
        await Frames(60);
        await Shot("moved_far");
        Look(home, 8);
        await Frames(60);
        await Shot("close");
    }

    /// <summary>Frame rate at the base from far to close (prints QA PERF lines; no pass/fail).</summary>
    private async Task Perf()
    {
        if (!await RequireGame())
            return;
        var home = _world.Units.First(u => u.Owner == _player && u.IsStructure);
        foreach (var distance in new[] { 120f, 60f, 26f, 12f, 8f, 4f })
        {
            Look(home, distance);
            await Frames(90);
            var start = Time.GetTicksUsec();
            await Frames(60);
            var ms = (Time.GetTicksUsec() - start) / 60000.0;
            GD.Print($"QA PERF distance {distance}: {ms:0.0} ms/frame ({1000 / ms:0} FPS)");
            await Shot($"d{distance}");
        }
    }

    /// <summary>
    /// Fog: another player watched while the world stands still (a paused replay's "view as player"): the mist and the minimap show that
    /// player's sight at once (the next frame), without a rebuild of the vision, then the own player's again, the whole map, and the own
    /// player's once more.
    /// </summary>
    private async Task WatchedPlayerInPausedWorld(int other)
    {
        if (_view.Fog is not { } fog || GameSession.Current is not { } session)
        {
            Check("the fog of war and the game session are there", false);
            return;
        }

        var vision = _world.VisionFor(fog.Layer);
        // Cells the pictures show otherwise than the player knows them (null: than everything in sight) or still blending: in the world, on
        // the minimap.
        (int World, int Minimap) Wrong(int? player)
        {
            int world = 0, minimap = 0;
            for (var y = 0; y < vision.Height; y++)
            {
                for (var x = 0; x < vision.Width; x++)
                {
                    var shown = fog.Shown(x, y);
                    var explored = player is not { } p || vision.IsExplored(p, x, y);
                    var visible = player is not { } q || vision.IsVisible(q, x, y);
                    world += shown.Visible != visible || shown.Explored != explored || !shown.Settled ? 1 : 0;
                    minimap += shown.OnMinimap != explored ? 1 : 0;
                }
            }

            return (world, minimap);
        }

        // What the own player remembers of buildings is their own (UnitView.SeenBy), so nothing is put back for the checks after this. Ore seen
        // meanwhile stays seen, and the edge grid's copy starts over.
        var stopAt = _view.StopAtTick;
        try
        {
            _view.StopAtTick = _world.Tick;
            await Until(() => Wrong(_player) == (0, 0), 600); // the blend of the last change settles
            var version = vision.Version;
            var (before, apart) = (Wrong(_player), Wrong(other));
            session.ViewAs(other);
            await Frames(1); // at once: the next picture is the other player's, with no blend
            var watched = Wrong(other);
            session.ViewAs(_player);
            await Frames(1);
            var back = Wrong(_player);
            session.ViewAs(null);
            await Frames(1);
            var all = Wrong(null);
            session.ViewAs(_player);
            await Frames(1);
            var again = Wrong(_player);
            Check("the mist and the minimap follow the player watched in a paused world", before == (0, 0) && apart is { World: > 0, Minimap: > 0 } &&
                watched == (0, 0) && back == (0, 0) && all == (0, 0) && again == (0, 0) && vision.Version == version,
                $"cells shown wrongly (world, minimap): {before}; player {other} watched {watched} of {apart} that differ; back {back}, the whole map {all}, back {again}; vision {version} → {vision.Version}");
        }
        finally
        {
            session.ViewAs(_player);
            await Frames(2); // the views are shown or hidden for the own player again
            _view.StopAtTick = stopAt;
        }
    }

    /// <summary>
    /// Fog: an enemy tower loses its weapon while the world is not presented (a campaign's other world is shown), the world is shown again
    /// with the tower in sight, which builds its view anew, and the next tick ends that sight before the view's first frame: the tower
    /// stays at its place as last seen.
    /// </summary>
    private async Task ViewReplacedAsSightEnds(Unit near)
    {
        var tower = TowerWithUpgrade(near.Position.Cell, near.Owner);
        Check("an enemy tower with a weapon", tower != null);
        if (tower == null)
            return;
        var (x, y) = tower.Position.Cell;
        _world.ScriptShowArea(1 << _player, x, y, 2);
        await FastForward(() => _view.ViewOf(tower.Id) is { Seen: true, Visible: true }, 5);
        var old = _view.ViewOf(tower.Id);
        var place = old?.Transform ?? default;
        _view.Presenting = false;
        try
        {
            _world.Issue(new ChangeWeaponCommand(tower.Owner, tower.Id, 0, "")); // taken off at once
            _view.StepHeadless(SimulationView.IsSimulationSide);
        }
        finally
        {
            _view.Presenting = true;
        }

        var replaced = _view.ViewOf(tower.Id) is { } made && made != old && _world.IsVisibleTo(_player, tower);
        _world.ScriptHideArea(1 << _player, x, y);
        _view.StepHeadless(SimulationView.IsSimulationSide);
        var hidden = !_world.IsVisibleTo(_player, tower);
        await Frames(3);
        var view = _view.ViewOf(tower.Id);
        Check("a building rebuilt as sight ends stays at its place as last seen", old is { Seen: true } && replaced && hidden && !_world.IsVisibleTo(_player, tower) &&
            view is { Visible: true, Seen: true } && view.Transform.IsEqualApprox(place),
            $"{tower.TypeId} at {tower.Position.Cell}: built anew {replaced}, sight ended {hidden}, view at {view?.Position}, before at {place.Origin}");
    }

    /// <summary>Fog of war: hidden enemies, an enemy revealed in sight, remembered buildings, the fogged minimap.</summary>
    private async Task Fog()
    {
        if (!await RequireGame())
            return;
        Check("fog of war enabled", FogOfWar.Enabled);
        if (LayerView.IsUnderground)
        {
            Key(InputBindings.PrimaryKey(KeyActions.ToggleLayer));
            await Until(() => !LayerView.IsUnderground, 60);
        }

        await Frames(30);
        var enemies = _world.Units.Where(u => u.Owner != _player && _world.AreHostile(_player, u.Owner) && u.IsAlive).ToList();
        // Out of sight, only remembered buildings (seen before) may stay on screen.
        var shownWrongly = enemies.Where(u => _view.ViewOf(u.Id) is { Visible: true } view && !_world.IsVisibleTo(_player, u) && !(u.IsStructure && view.Seen)).ToList();
        Check("enemies out of sight are hidden", enemies.Count > 0 && shownWrongly.Count == 0, $"{enemies.Count} enemies, {shownWrongly.Count} shown out of sight");
        await Shot("start");
        if (enemies.Count > 0)
        {
            await WatchedPlayerInPausedWorld(enemies[0].Owner);
            await WithFog(() => BarrierOfThePlayerWatched(enemies[0].Owner)); // QaDriver.WatchedPlayer.cs
            await NothingLearnedFromOtherViews(enemies[0].Owner);
        }

        // Reveal an enemy base with a scout, then leave: its buildings stay as remembered ghosts.
        var enemyBuilding = enemies.Where(u => u.IsStructure).OrderBy(u => (u.Position - Home()).Length.Raw).FirstOrDefault();
        if (enemyBuilding == null)
        {
            Check("an enemy building to see", false);
            return;
        }

        var type = CombatBlueprints(_hud.Faction).First();
        var (sx, sy) = FreeCellNear(enemyBuilding.Position.Cell, 4);
        var scout = _world.SpawnUnit(type, _player, FixVec2.CellCenter(sx, sy), 0, RulesAdapter.ForBlueprint(type));
        // An enemy laser fence (two linked posts and two linked later) beside the scout's cell, seen with the base (FenceBeamsOutOfSight).
        var (ax, ay) = FreeCellNear((sx + 2, sy), 2);
        var towerA = _world.SpawnUnit("LCLASERWALL", enemyBuilding.Owner, FixVec2.CellCenter(ax, ay), 0, RulesAdapter.ForBlueprint("LCLASERWALL"));
        var (bx, by) = FreeCellNear((ax + 3, ay), 1);
        var towerB = _world.SpawnUnit("LCLASERWALL", enemyBuilding.Owner, FixVec2.CellCenter(bx, by), 0, RulesAdapter.ForBlueprint("LCLASERWALL"));
        _world.LinkLaserTowers(towerA.Id, towerB.Id);
        var (cx, cy) = FreeCellNear((ax, ay + 3), 1); // a third post, linked later
        var towerC = _world.SpawnUnit("LCLASERWALL", enemyBuilding.Owner, FixVec2.CellCenter(cx, cy), 0, RulesAdapter.ForBlueprint("LCLASERWALL"));
        // A fourth beside A, linked later too (FreeCellNear wants the cells beside A passable).
        var towerE = _world.SpawnUnit("LCLASERWALL", enemyBuilding.Owner, FixVec2.CellCenter(ax - 1, ay), 0, RulesAdapter.ForBlueprint("LCLASERWALL"));
        Look(enemyBuilding, 30);
        // The posts too: the building may be remembered from a scenario before this one, and so visible at once.
        await FastForward(() => _view.ViewOf(enemyBuilding.Id)?.Visible == true && new[] { towerA, towerB, towerC, towerE }.All(t => _view.ViewOf(t.Id) is { Seen: true }), 5);
        Check("enemy building revealed by a unit", _view.ViewOf(enemyBuilding.Id)?.Visible == true,
            $"{enemyBuilding.TypeId} at {enemyBuilding.Position.Cell}, scout at {scout.Position.Cell}, visible to player {_world.IsVisibleTo(_player, enemyBuilding)}, view {_view.ViewOf(enemyBuilding.Id) != null}");
        await Shot("revealed");
        _world.ScriptRemoveUnit(scout.Id);
        await FastForward(() => !_world.IsVisibleTo(_player, enemyBuilding), 5);
        Check("left building stays as last seen", !_world.IsVisibleTo(_player, enemyBuilding) && _view.ViewOf(enemyBuilding.Id) is { Visible: true, Seen: true });
        await ViewReplacedAsSightEnds(enemyBuilding);
        var enemyUnit = enemies.FirstOrDefault(u => !u.IsStructure && u.IsAlive && !_world.IsVisibleTo(_player, u));
        Check("unseen enemy unit hidden", enemyUnit == null || _view.ViewOf(enemyUnit.Id)?.Visible != true);
        await Frames(20);
        await Shot("ghost");
        await FenceBeamsOutOfSight(towerA, towerB, towerC, towerE, type);
        var healthBars = GameSettings.HealthBars;
        GameSettings.HealthBars = HealthBarMode.Damaged; // before the buildings are shown: not the player's own choice
        try
        {
            await RememberedPerPlayer(enemyBuilding);
        }
        finally
        {
            GameSettings.HealthBars = healthBars;
        }

        await NothingToldOutOfSight(enemyBuilding);
        await BridgeGhostDeck();
        await RecoilOutOfSight(enemyBuilding); // QaDriver.FogRecoil.cs
        await PreviewsOutOfSight(enemyBuilding, type); // QaDriver.FogPreviews.cs
    }

    /// <summary>
    /// Fog: an enemy laser fence's beams stay as last seen while it is out of sight: a post destroyed there keeps its beam (and its
    /// ghost), two posts linked there get none, and the edge grid's copy of the cells under them says the same. A cell under a beam
    /// seen on its own shows that beam as it is (and no other). A beam switched off or on with one post in sight is remembered that way,
    /// one switched off in the very tick sight ends as it was drawn last. A post never seen has no beam drawn to it until it comes into
    /// sight. The ghost of a destroyed post that draws a beam keeps it until a cell under it is in sight, here by watching another player
    /// (as a replay can). Once the fence is seen again no ghost of the destroyed posts is left.
    /// </summary>
    private async Task FenceBeamsOutOfSight(Unit towerA, Unit towerB, Unit towerC, Unit towerE, string scoutType)
    {
        if (_view.Fog is not { } fog)
        {
            Check("the fog of war is presented", false);
            return;
        }

        Vector3? BeamEnd(Unit partner) => (_view.ViewOf(towerA.Id)?.Model as LaserTowerModel)?.BeamEnd(partner.Id);
        bool Beam(Unit partner) => BeamEnd(partner) != null;
        bool BeamReaches(Unit partner) => BeamEnd(partner) is { } end && _view.ToWorld(partner.Position, partner.Layer, 0f) is var post &&
            new Vector2(end.X - post.X, end.Z - post.Z).Length() < 0.1f;
        LaserLink? Link(Unit partner) => _world.LaserLinks.FirstOrDefault(l => l.TowerA == towerA.Id && l.TowerB == partner.Id);
        // The edge grid's copy of a cell: closed, open, or never seen (null).
        bool? Closed((int X, int Y) cell) => _hud.EdgeGrid?.MemoryFor(SimWorld.SurfaceLayer) is { } memory && memory.Cells[cell.Y * memory.Width + cell.X] is var seen &&
            (seen & EdgeGridMasks.Known) != 0 ? (seen & EdgeGridMasks.Open) == 0 : null;
        bool PostsOutOfSight() => !_world.IsVisibleTo(_player, towerA) && !_world.IsVisibleTo(_player, towerB) && !_world.IsVisibleTo(_player, towerC) &&
            !_world.IsVisibleTo(_player, towerE);

        Check("fence beam seen with the base", BeamReaches(towerB) && Link(towerB) is { Active: true } && PostsOutOfSight() && _view.ViewOf(towerC.Id) is { Seen: true } && _view.ViewOf(towerE.Id) is { Seen: true },
            $"posts {towerA.Id} at {towerA.Position.Cell}, {towerB.Id} at {towerB.Position.Cell}, {towerC.Id} at {towerC.Position.Cell}, {towerE.Id} at {towerE.Position.Cell}, out of sight {PostsOutOfSight()}");
        if (!Beam(towerB) || Link(towerB) is not { } linkB || !PostsOutOfSight())
            return;

        // Out of sight: one post destroyed, the other two linked. Each beam's cell that nothing else closes tells what the grid shows.
        _world.LinkLaserTowers(towerA.Id, towerC.Id);
        var linkC = Link(towerC);
        bool Ground((int X, int Y) c, int occupied) => _world.Nav.TerrainCost(c.X, c.Y) != Simulation.Navigation.NavGrid.Blocked && _world.Nav.OccupancyCount(c.X, c.Y) == occupied;
        var underB = linkB.Cells.Where(c => Ground(c, 1) && Closed(c) == true && linkC?.Cells.Contains(c) != true).ToList(); // not under both
        var underC = linkC?.Cells.Where(c => Ground(c, 0) && Closed(c) == false).ToList() ?? [];
        Check("the edge grid knows the cells under both beams", underB.Count > 0 && underC.Count > 0, $"{underB.Count} closed under the beam, {underC.Count} open where the other goes");
        if (underB.Count == 0 || underC.Count == 0)
            return;
        _world.ScriptKillUnit(towerB.Id);
        await FastForward(() => _world.Find(towerB.Id) == null && linkC is { Active: true }, 5);
        await Frames(30);
        Check("beam of a post destroyed out of sight stays as last seen", _world.Find(towerB.Id) == null && Link(towerB) == null && Beam(towerB) &&
            _view.ViewOf(towerB.Id) is { Ghost: true, Visible: true } && underB.All(c => Closed(c) == true), $"cells closed on the grid {underB.Count(c => Closed(c) == true)}/{underB.Count}");
        Check("beam linked out of sight not shown", linkC is { Active: true } && !Beam(towerC) && PostsOutOfSight() && underC.All(c => Closed(c) == false),
            $"beam {Beam(towerC)}, cells open on the grid {underC.Count(c => Closed(c) == false)}/{underC.Count}");
        await Shot("fence_out_of_sight");

        // One cell under a beam in sight, no post: that beam as it is, as the grid shows the cell; another beam follows its own cells.
        _world.ScriptShowArea(1 << _player, underB[0].X, underB[0].Y, 0);
        await FastForward(() => _world.IsCellVisible(_player, underB[0].X, underB[0].Y), 5);
        await Frames(3);
        Check("a cell under a beam in sight shows only that beam as it is",
            PostsOutOfSight() && !Beam(towerB) && Closed(underB[0]) == false && !Beam(towerC) && Closed(underC[0]) == false,
            $"destroyed post: beam {Beam(towerB)}, cell closed {Closed(underB[0])}; linked post: beam {Beam(towerC)}, cell closed {Closed(underC[0])}; posts out of sight {PostsOutOfSight()}");
        _world.ScriptShowArea(1 << _player, underC[0].X, underC[0].Y, 0);
        await FastForward(() => _world.IsCellVisible(_player, underC[0].X, underC[0].Y), 5);
        await Frames(3);
        Check("a cell under a beam in sight shows the beam as it is", PostsOutOfSight() && !Beam(towerB) && Closed(underB[0]) == false && BeamReaches(towerC) && Closed(underC[0]) == true,
            $"destroyed post: beam {Beam(towerB)}, cell closed {Closed(underB[0])}; linked post: beam {Beam(towerC)}, cell closed {Closed(underC[0])}; posts out of sight {PostsOutOfSight()}");
        await Shot("fence_cells_in_sight");
        foreach (var cell in new[] { underB[0], underC[0] })
            _world.ScriptHideArea(1 << _player, cell.X, cell.Y);

        // A post in sight and no cell under a beam: a beam keeps what the last frame drawn with it in sight showed. Only the link's own
        // change may tell the models, so their clock runs a hundred times slower than the world's (the check every 0.2 s does not come
        // round), and the change comes in a frame of one tick, one that does not rebuild the player's vision unless sight ends with it.
        await FastForward(() => !_world.IsCellVisible(_player, underB[0].X, underB[0].Y) && !_world.IsCellVisible(_player, underC[0].X, underC[0].Y) && PostsOutOfSight(), 5);
        var (postX, postY) = towerA.Position.Cell;
        async Task<bool> WithPostInSight(Action change, Func<bool> changed, bool sightEndsWithIt)
        {
            _world.ScriptShowArea(1 << _player, postX, postY, 0);
            await FastForward(() => _world.IsVisibleTo(_player, towerA), 5);
            var (pace, stopAt) = (_view.TimeScale, _view.StopAtTick);
            try
            {
                _view.StopAtTick = _world.Tick;
                Engine.TimeScale = 0.01;
                await Frames(1); // the time of the frame under way was taken at the old pace
                _view.TimeScale = pace * 100;
                var tick = _world.Tick % SimWorld.VisionInterval == 0 ? _world.Tick + 1 : _world.Tick;
                _view.StopAtTick = tick;
                await Until(() => _world.Tick == tick, 180);
                var seen = _world.IsVisibleTo(_player, towerA);
                change();
                if (sightEndsWithIt)
                    _world.ScriptHideArea(1 << _player, postX, postY);
                _view.StopAtTick = tick + 1;
                var done = await Until(changed, 180);
                if (!sightEndsWithIt)
                    _world.ScriptHideArea(1 << _player, postX, postY); // before another tick: no later frame lets the model catch up
                _view.StopAtTick = stopAt;
                var hidden = await Until(() => !_world.IsVisibleTo(_player, towerA), 180);
                await Frames(3);
                return seen && done && hidden && PostsOutOfSight();
            }
            finally
            {
                (_view.TimeScale, _view.StopAtTick, Engine.TimeScale) = (pace, stopAt, 1);
            }
        }

        var off = await WithPostInSight(() => _world.ScriptKillUnit(towerC.Id), () => Link(towerC) == null, sightEndsWithIt: false);
        Check("a beam switched off in sight is gone once out of sight", off && !Beam(towerC), $"switched off in sight {off}, beam to the destroyed post {Beam(towerC)}");
        // The post beside A: its link has no cells, so neither the layer's grid nor its vision tells of it.
        var before = Beam(towerE);
        var on = await WithPostInSight(() => _world.LinkLaserTowers(towerA.Id, towerE.Id), () => Link(towerE) is { Active: true }, sightEndsWithIt: false);
        Check("a beam to the post beside it, switched on in sight, stays out of sight", on && !before && Link(towerE) is { Cells.Count: 0 } && BeamReaches(towerE),
            $"switched on in sight {on}, cells under it {Link(towerE)?.Cells.Count}, beam before {before}, after {Beam(towerE)}, reaches the post {BeamReaches(towerE)}");
        var offUnseen = await WithPostInSight(() => _world.ScriptKillUnit(towerE.Id), () => Link(towerE) == null, sightEndsWithIt: true);
        Check("a beam switched off in the tick sight ends stays as last drawn", offUnseen && BeamReaches(towerE), $"switched off as sight ended {offUnseen}, beam {Beam(towerE)}");

        // A post never seen: no beam to it, not even with A and a cell under the beam in sight (the edge grid shows the cell without it);
        // once it is in sight, alone, the beam to it shows.
        await FastForward(() => _world.Find(towerC.Id) == null, 5);
        var towerD = _world.SpawnUnit("LCLASERWALL", towerA.Owner, towerC.Position, 0, RulesAdapter.ForBlueprint("LCLASERWALL"));
        _world.LinkLaserTowers(towerA.Id, towerD.Id);
        await FastForward(() => Link(towerD) is { Active: true }, 5);
        var cellD = underC[0]; // D stands where C stood: the same cells lie under the beam
        _world.ScriptShowArea(1 << _player, postX, postY, 0);
        _world.ScriptShowArea(1 << _player, cellD.X, cellD.Y, 0);
        await FastForward(() => _world.IsVisibleTo(_player, towerA) && _world.IsCellVisible(_player, cellD.X, cellD.Y), 5);
        await Frames(3);
        Check("no beam to a post never seen", Link(towerD) is { Active: true } linkD && linkD.Cells.Contains(cellD) && _world.IsVisibleTo(_player, towerA) &&
            _world.IsCellVisible(_player, cellD.X, cellD.Y) && !_world.IsVisibleTo(_player, towerD) && !Beam(towerD) && Closed(cellD) == false,
            $"A in sight {_world.IsVisibleTo(_player, towerA)}, partner in sight {_world.IsVisibleTo(_player, towerD)}, beam {Beam(towerD)}, cell closed {Closed(cellD)}");
        Check("a beam remembered too long goes once a post is in sight", _world.IsVisibleTo(_player, towerA) && !Beam(towerE), $"beam to the destroyed post {Beam(towerE)}");
        _world.ScriptHideArea(1 << _player, postX, postY);
        _world.ScriptHideArea(1 << _player, cellD.X, cellD.Y);
        await FastForward(() => !_world.IsVisibleTo(_player, towerA) && !_world.IsCellVisible(_player, cellD.X, cellD.Y), 5);

        var (partnerX, partnerY) = towerD.Position.Cell;
        _world.ScriptShowArea(1 << _player, partnerX, partnerY, 0);
        await FastForward(() => _world.IsVisibleTo(_player, towerD), 5);
        await Frames(3);
        Check("a post seen first and on its own shows the beam to it", !_world.IsVisibleTo(_player, towerA) && _world.IsVisibleTo(_player, towerD) && BeamReaches(towerD),
            $"beam {Beam(towerD)}, reaches the post {BeamReaches(towerD)}, A in sight {_world.IsVisibleTo(_player, towerA)}, partner in sight {_world.IsVisibleTo(_player, towerD)}");
        _world.ScriptHideArea(1 << _player, partnerX, partnerY);
        await FastForward(() => !_world.IsVisibleTo(_player, towerD), 5);

        // Another post never seen, where E stood, with nothing in sight: without fog all is shown, and the beam drawn to it then is hidden
        // when the fog is back, as the post is not remembered.
        var towerF = _world.SpawnUnit("LCLASERWALL", towerA.Owner, towerE.Position, 0, RulesAdapter.ForBlueprint("LCLASERWALL"));
        _world.LinkLaserTowers(towerA.Id, towerF.Id);
        await FastForward(() => Link(towerF) is { Active: true }, 5);
        await Frames(3);
        var beforeFogOff = Beam(towerF);
        bool withoutFog;
        try
        {
            SetFogOption(off: true);
            withoutFog = await Until(() => Beam(towerF), 60);
        }
        finally
        {
            SetFogOption(off: false);
        }

        var hiddenAgain = await Until(() => !Beam(towerF), 60);
        Check("a beam drawn to a post never seen without fog is hidden when the fog is back", !beforeFogOff && withoutFog && hiddenAgain && PostsOutOfSight() && !_world.IsVisibleTo(_player, towerF) && Link(towerF) is { Active: true },
            $"beam before {beforeFogOff}, without fog {withoutFog}, hidden again {hiddenAgain}, posts out of sight {PostsOutOfSight()}, the post in sight {_world.IsVisibleTo(_player, towerF)}");

        // Another player has seen both posts and the beam: it is hidden, not removed, while the own player, who knows nothing of F, is watched
        // with A in sight.
        var other = Enumerable.Range(0, Simulation.Vision.VisionGrid.MaxPlayers).Last(p => p != _player && !_world.SharesVision(towerD.Owner, p) && !_world.IsVisibleTo(p, towerD));
        var rememberFor = _view.RememberFor;
        var (fx, fy) = towerF.Position.Cell;
        async Task SightOf(int player, (int X, int Y) cell, bool sees)
        {
            if (sees)
                _world.ScriptShowArea(1 << player, cell.X, cell.Y, 0);
            else
                _world.ScriptHideArea(1 << player, cell.X, cell.Y);
            await FastForward(() => _world.IsCellVisible(player, cell.X, cell.Y) == sees, 5);
            await Frames(3);
        }

        try
        {
            _view.RememberFor = 1 << other;
            fog.Player = other;
            await SightOf(other, (postX, postY), true);
            await SightOf(other, (fx, fy), true);
            var toOther = Beam(towerF);
            await SightOf(other, (postX, postY), false);
            await SightOf(other, (fx, fy), false);
            fog.Player = _player;
            await SightOf(_player, (postX, postY), true);
            bool toOwn = Beam(towerF), ownSight = _world.IsVisibleTo(_player, towerA) && !_world.IsVisibleTo(_player, towerF);
            await SightOf(_player, (postX, postY), false);
            fog.Player = other;
            await Frames(3);
            Check("a beam another player remembers outlasts the own player's view", toOther && !toOwn && ownSight && !_world.IsVisibleTo(other, towerA) && !_world.IsVisibleTo(other, towerF) && BeamReaches(towerF),
                $"beam seen by player {other} {toOther}, for the own player with the first post in sight {toOwn} ({ownSight}), for player {other} again {Beam(towerF)}");
            await SightOf(other, (fx, fy), true); // the post goes in their sight: no ghost is left
            _world.ScriptKillUnit(towerF.Id);
            await FastForward(() => _world.Find(towerF.Id) == null, 5);
            await SightOf(other, (fx, fy), false);
        }
        finally
        {
            fog.Player = _player;
            _view.RememberFor = rememberFor;
        }

        // The post that draws the beam destroyed out of sight: its ghost keeps the beam, and drops it when a cell under it is in sight. Here
        // another player, who has seen both posts too, sees that cell and is watched for a few frames, while the world stands still and the
        // models' clock almost does: only the change of the player can tell them.
        await FastForward(() => !_world.IsVisibleTo(_player, towerD), 5);
        var stop = _view.StopAtTick;
        bool kept, ghost, followed;
        try
        {
            _view.RememberFor = 1 << other;
            foreach (var post in new[] { towerA, towerD })
            {
                _world.ScriptShowArea(1 << other, post.Position.Cell.X, post.Position.Cell.Y, 0);
                await FastForward(() => _world.IsVisibleTo(other, post), 5);
                await Frames(3);
                _world.ScriptHideArea(1 << other, post.Position.Cell.X, post.Position.Cell.Y);
                await FastForward(() => !_world.IsVisibleTo(other, post), 5);
            }

            _world.ScriptKillUnit(towerA.Id);
            await FastForward(() => _world.Find(towerA.Id) == null, 5);
            await Frames(30);
            var beforeOption = BeamReaches(towerD);
            SetFogOption(off: true);
            await Frames(30); // longer than the beams' own check
            SetFogOption(off: false);
            await Frames(3);
            Check("the ghost of a post keeps its beam while the fog is switched off", beforeOption && BeamReaches(towerD) && !_world.IsVisibleTo(_player, towerD),
                $"beam before {beforeOption}, with the fog back {Beam(towerD)}, the other post in sight {_world.IsVisibleTo(_player, towerD)}");
            _world.ScriptShowArea(1 << other, cellD.X, cellD.Y, 0);
            await FastForward(() => _world.IsCellVisible(other, cellD.X, cellD.Y), 5);
            _view.StopAtTick = _world.Tick;
            Engine.TimeScale = 0.01;
            await Frames(3);
            kept = BeamReaches(towerD);
            fog.Player = other;
            await Frames(3);
            ghost = _view.ViewOf(towerA.Id) is { Ghost: true, Visible: true } && !_world.IsVisibleTo(other, towerD);
            followed = !Beam(towerD) && Closed(cellD) == false;
        }
        finally
        {
            fog.Player = _player;
            (_view.StopAtTick, Engine.TimeScale, _view.RememberFor) = (stop, 1, rememberFor);
        }

        Check("the ghost of the post that draws a beam follows it for the player watched", kept && ghost && followed && _world.IsCellVisible(other, cellD.X, cellD.Y),
            $"player {other} watched, beam kept out of sight {kept}, gone with a cell in sight, the cell open on the grid {followed}, A's ghost {ghost}");

        // Seen again, by the other player too: nothing of the destroyed posts is left (A's ghost takes its beams with it).
        _world.ScriptShowArea(1 << other, postX, postY, 0);
        _world.ScriptShowArea(1 << other, partnerX, partnerY, 0);
        var (sx, sy) = FreeCellNear(towerA.Position.Cell, 3);
        var scout = _world.SpawnUnit(scoutType, _player, FixVec2.CellCenter(sx, sy), 0, RulesAdapter.ForBlueprint(scoutType));
        var destroyed = new[] { towerA, towerB, towerC, towerE };
        bool Forgotten(Unit post) => _view.ViewOf(post.Id) == null;
        await FastForward(() => _world.IsVisibleTo(_player, towerD) && destroyed.All(Forgotten), 5);
        await Frames(3);
        Check("fence seen again: no ghost of the destroyed posts", _world.IsVisibleTo(_player, towerD) && destroyed.All(Forgotten),
            $"the last post in sight {_world.IsVisibleTo(_player, towerD)}, ghosts {destroyed.Count(t => !Forgotten(t))}");
        // The last post goes too, in sight of both.
        var seenByBoth = await FastForward(() => _world.IsVisibleTo(other, towerD) && _world.IsVisibleTo(_player, towerD), 5);
        _world.ScriptRemoveUnit(towerD.Id);
        Check("the last post removed in sight of both players leaves no ghost", await FastForward(() => Forgotten(towerD), 5) && seenByBoth, $"in sight of both {seenByBoth}");
        _world.ScriptHideArea(1 << other, cellD.X, cellD.Y);
        _world.ScriptHideArea(1 << other, postX, postY);
        _world.ScriptHideArea(1 << other, partnerX, partnerY);
        _world.ScriptRemoveUnit(scout.Id);
    }

    /// <summary>Night and a storm (run with --time=22 --weather=storm): lights on, no errors.</summary>
    private async Task Night()
    {
        if (!await RequireGame())
            return;
        var environment = Atmosphere.EnvironmentController.Instance;
        Check("environment present", environment != null);
        await Frames(120);
        if (environment != null)
            Check("night hour", environment.Hour is > 20 or < 4, $"{environment.Hour:0.0} h, lights {environment.LightsOn:0.00}, weather {environment.Weather}");
        Look(_world.Units.First(u => u.Owner == _player), 26);
        await Frames(60);
        await Shot("base");
        var lights = GetTree().CurrentScene.FindChildren("*", nameof(Light3D), recursive: true, owned: false).OfType<Light3D>().Count(l => l.IsVisibleInTree() && l is not DirectionalLight3D);
        Check("unit lights on", environment?.LightsOn > 0.5f && lights > 0, $"{lights} lights");

        // The clock: 24-hour format by default, the original's AM/PM with the option (applies live).
        if (Find<HudClock>(GetTree().CurrentScene) is { } clock)
        {
            bool shown = GameSettings.ShowClock, twelve = GameSettings.Clock12Hour;
            GameSettings.ShowClock = true;
            GameSettings.Clock12Hour = false;
            await Frames(3);
            var text24 = clock.ShownClock;
            GameSettings.Clock12Hour = true;
            await Frames(3);
            var text12 = clock.ShownClock;
            GameSettings.ShowClock = shown;
            GameSettings.Clock12Hour = twelve;
            Check("clock: 24 h by default, AM/PM as option",
                System.Text.RegularExpressions.Regex.IsMatch(text24, @"^([01]\d|2[0-3]):[0-5]0$") && (text12.EndsWith("AM") || text12.EndsWith("PM")),
                $"{text24} / {text12}");
        }
    }

    /// <summary>Destroys every enemy (victory) or every own unit and building (defeat): the end overlay appears.</summary>
    private async Task GameEnd(bool victory)
    {
        if (!await RequireGame())
            return;
        var overlay = Find<GameOverOverlay>(GetTree().CurrentScene);
        foreach (var unit in _world.Units.Where(u => victory ? u.Owner != _player && _world.AreHostile(_player, u.Owner) : u.Owner == _player).ToList())
            _world.ScriptKillUnit(unit.Id);
        var shown = await Until(() => overlay?.Visible == true, 300);
        var title = overlay == null ? "" : string.Join(" ", All<Label>(overlay).Select(l => l.Text));
        Check(victory ? "victory overlay" : "defeat overlay", shown && title.Contains(victory ? "SIEG" : "NIEDERLAGE"), title);
        await Frames(90);
        await Shot(victory ? "victory" : "defeat");
        await StatisticsAfterEnd(victory); // the statistics window follows (QaDriver.Statistics.cs)
    }

    /// <summary>
    /// The campaign as in the original: campaign page → "Kampagne starten" → the home base on its own (its script and
    /// briefings, "Einsatzgebiet" disabled, the globe offering the first mission) → "Mission starten" on the globe → the
    /// mission next to the running base (switch, flight, alert: QaDriver.Worlds.cs) → forced end (--mission-end=won@S) →
    /// debriefing → "Zur Hauptbasis" → the base goes on without the mission area → the globe starts the next mission next
    /// to it.
    /// </summary>
    private async Task Campaign()
    {
        var menu = await WaitFor(() => GetTree().CurrentScene as MainMenu, 600);
        var page = menu == null ? null : await WaitFor(() => Find<CampaignPage>(menu), 300);
        Check("campaign page open", page != null);
        if (page == null)
            return;
        await Frames(60);
        await Shot("page");
        var start = Find<Button>(page, b => b.Text == UiText.L("Kampagne starten").ToUpperInvariant() && b.IsVisibleInTree());
        Check("campaign page starts the campaign", start is { Disabled: false }, start?.Text ?? "no button");
        if (start is { Disabled: false })
            await ClickControl(start);
        else
            page.StartNow();

        // 1. The campaign starts in its home base, which runs on its own.
        var home = await HomeBase("start");
        if (home == null)
            return;
        // Its opening briefings follow within seconds ("click the rotating globe to choose the first mission").
        var briefed = await FastForward(() => home.Link.BaseRuntime.Messages.Count > 0, 60, scale: 4);
        Check("its base script set it up (goals, briefings)", home.Link.BaseRuntime.Goals.Count > 0 && briefed,
            $"{home.Link.BaseRuntime.Goals.Count} goals, {home.Link.BaseRuntime.Messages.Count} messages at base tick {home.BaseWorld.Tick}");
        await Frames(30);
        await Shot("base_start");
        await DismissMessages();

        // 2. The globe offers the first mission; it loads next to the running base, which goes on with what it was busy with.
        var busy = await KeepBaseBusy(home);
        if (!await StartMissionOnGlobe(home, "globe"))
            return;
        if (GetTree().CurrentScene?.GetNodeOrNull<Campaigns.CampaignWorlds>("CampaignWorlds") is { HasMission: true } started)
            await BaseWentOn(started, busy, "next to the mission");
        await Frames(60);
        await Shot("mission");
        await WorldSwitch(); // the home base as a second world (QaDriver.Worlds.cs)
        var debriefing = await WaitFor(() => Find<DebriefingScreen>(GetTree().CurrentScene), 20 * 60 * 3);
        Check("debriefing after the mission end", debriefing != null);
        if (debriefing == null)
            return;
        var worlds = GetTree().CurrentScene?.GetNodeOrNull<Campaigns.CampaignWorlds>("CampaignWorlds");
        var scriptTime = worlds?.Link.BaseRuntime.MissionTime ?? 0;
        var baseEntities = worlds?.BaseWorld.Units.Count(u => u.IsAlive) ?? 0;
        TakeClocks(busy);
        await Frames(60);
        await Shot("debriefing");

        // 3. Back to the base, which ran on during the mission; the mission area is gone.
        var toBase = Find<Button>(debriefing, b => b.Text.Equals(UiText.L("Zur Hauptbasis"), StringComparison.OrdinalIgnoreCase) && b.IsVisibleInTree());
        Check("debriefing leads back to the home base", toBase != null);
        if (toBase == null)
            return;
        var missionLevel = GameLaunch.Current?.LevelId;
        await ClickControl(toBase);
        if (!await UntilSkippingVideos(() => GameLaunch.Current?.LevelId != missionLevel, 1200))
        {
            Check("back in the home base", false, $"still {GameLaunch.Current?.LevelId}");
            return;
        }

        var back = await HomeBase("after");
        if (back == null)
            return;
        // The base ran on behind the debriefing (the 2.5 s before it, and the debriefing itself in this running game): it
        // was taken along when the debriefing was left, so none of that is lost.
        var endTime = back.Home?.Runtime?.State.BaseWorld?.Script?.MissionTime ?? -1;
        Check("the base goes on from when the debriefing was left", back.Link.Continued && back.Link.BaseRuntime.MissionTime >= endTime &&
                                                                  endTime >= scriptTime &&
                                                                  Math.Abs(back.BaseWorld.Units.Count(u => u.IsAlive) - baseEntities) <= 3,
            $"base script time {scriptTime} when the debriefing opened, {endTime} when it was left → {back.Link.BaseRuntime.MissionTime}, " +
            $"entities {baseEntities} → {back.BaseWorld.Units.Count(u => u.IsAlive)}");
        Check("the campaign counts the mission", back.Home?.Runtime?.State.History.Count >= 1 && back.Home.Runtime.State.History[^1].Won,
            $"{back.Home?.Runtime?.State.History.Count} in the history");
        await BaseWentOn(back, busy, "back in the base");
        if (busy.Builder != 0 && back.BaseWorld.Find(busy.Builder) is { } builder)
        {
            Look(builder, 16);
            await Frames(30);
            await Shot("base_builder_after");
        }

        await Shot("base_after");

        // 4. The next mission from the globe, next to the base.
        if (!await StartMissionOnGlobe(back, "globe_next"))
            return;
        await Frames(60);
        await Shot("next_mission");
    }

    /// <summary>Campaign defeat (--mission-end=lost@S): the debriefing offers retry and accept; retry restarts the mission.</summary>
    private async Task CampaignLost()
    {
        var menu = await WaitFor(() => GetTree().CurrentScene as MainMenu, 600);
        var page = menu == null ? null : await WaitFor(() => Find<CampaignPage>(menu), 300);
        Check("campaign page open", page != null);
        if (page == null)
            return;
        await Frames(30);
        page.StartNow();
        var home = await HomeBase("start");
        if (home == null || !await StartMissionOnGlobe(home, null))
            return;
        var view = _view;
        var debriefing = await WaitFor(() => Find<DebriefingScreen>(GetTree().CurrentScene), 20 * 60 * 3);
        Check("debriefing after the defeat", debriefing != null);
        if (debriefing == null)
            return;
        await Frames(60);
        await Shot("debriefing");
        var accept = Find<Button>(debriefing, b => b.Text.Contains(UiText.L("Niederlage akzeptieren"), StringComparison.OrdinalIgnoreCase) && b.IsVisibleInTree());
        var retry = Find<Button>(debriefing, b => b.Text.Contains(MenuText.T("translateRestartMissionMessage", "Mission wiederholen?").TrimEnd('?'), StringComparison.OrdinalIgnoreCase) && b.IsVisibleInTree());
        Check("defeat offers accept and retry", accept != null && retry != null);
        if (retry == null)
            return;
        var level = GameLaunch.Current?.LevelId;
        var startTime = GetTree().CurrentScene?.GetNodeOrNull<Campaigns.CampaignWorlds>("CampaignWorlds") is { } before
            ? before.Home?.Runtime?.State.BaseWorld?.Script?.MissionTime ?? -1 : -1;
        await ClickControl(retry);
        var reloaded = await UntilSkippingVideos(() => GetTree().CurrentScene?.GetNodeOrNull<SimulationView>("Simulation") is { } v && v != view, 3000);
        Check("retry restarts the mission", reloaded && await WaitForGameSkippingVideos(3000) && GameLaunch.Current?.LevelId == level, $"{level} → {GameLaunch.Current?.LevelId}");
        // As the original's "Mission wiederholen?": the base goes on from the start of the mission again.
        var retried = GetTree().CurrentScene?.GetNodeOrNull<Campaigns.CampaignWorlds>("CampaignWorlds");
        Check("the retried mission runs next to the base from the mission's start", retried is { HasMission: true, Link.Continued: true } &&
                                                                                  retried.Link.BaseRuntime.MissionTime < (retried.Link.Ticks + 60 + Math.Max(startTime, 0)),
            $"base script time {retried?.Link.BaseRuntime.MissionTime}");
        await Frames(60);
        await Shot("retried");

        // Lost again: "Niederlage akzeptieren" commits the defeat, and the way leads back to the base.
        var second = await WaitFor(() => Find<DebriefingScreen>(GetTree().CurrentScene), 20 * 60 * 3);
        var acceptAgain = second == null ? null : Find<Button>(second, b => b.Text.Contains(UiText.L("Niederlage akzeptieren"), StringComparison.OrdinalIgnoreCase) && b.IsVisibleInTree());
        Check("the second defeat offers accept", acceptAgain != null);
        if (second == null || acceptAgain == null)
            return;
        await ClickControl(acceptAgain);
        await Frames(30);
        var toBase = Find<Button>(second, b => b.Text.Equals(UiText.L("Zur Hauptbasis"), StringComparison.OrdinalIgnoreCase) && b.IsVisibleInTree());
        Check("an accepted defeat leads back to the home base", toBase != null);
        await Shot("defeat_accepted");
        if (toBase == null)
            return;
        await ClickControl(toBase);
        if (!await UntilSkippingVideos(() => GameLaunch.Current?.LevelId != level, 1200))
        {
            Check("back in the home base after the defeat", false, $"still {GameLaunch.Current?.LevelId}");
            return;
        }

        var back = await HomeBase("after the defeat");
        var failed = back?.Home?.Runtime?.State is { } state && state.MissionForLevel(level ?? "") is { State: Mission.Campaigns.CampaignMissionResult.Failed };
        Check("the campaign counts the mission as failed", failed, back?.Home?.Runtime?.State.History.LastOrDefault() is { } last ? $"{last.Level} won={last.Won}" : "no history");
        await Shot("base_after_defeat");
    }

    /// <summary>A few minutes against computer players (--ai=normal) at high speed: they build up, nothing throws.</summary>
    private async Task AiGame()
    {
        if (!await RequireGame())
            return;
        int Entities(Func<int, bool> owner) => _world.Units.Count(u => u.IsAlive && owner(u.Owner));
        var before = Entities(o => o != _player);
        var tick = _world.Tick;
        await FastForward(() => false, 300, scale: 16);
        var after = Entities(o => o != _player);
        Check("computer players build up", after > before, $"{before} → {after} entities, {(_world.Tick - tick) / SimWorld.TicksPerSecond} s");
        var enemy = _world.Units.Where(u => u.Owner != _player && u.IsStructure).OrderByDescending(u => u.Id).FirstOrDefault();
        if (enemy != null)
        {
            FogOfWar.Enabled = false;
            Look(enemy, 40);
            await Frames(30);
            await Shot("enemy_base");
            FogOfWar.Enabled = true;
        }
    }

    // ================================================================== game helpers

    private async Task<bool> RequireGame()
    {
        var ok = await WaitForGame(2400);
        Check("game loaded", ok && !GetTree().Paused, GetTree().Paused ? "paused" : "");
        return ok;
    }

    /// <summary>Waits for a game scene with its simulation and HUD, and hooks the event and order logs.</summary>
    private async Task<bool> WaitForGame(int frames)
    {
        var view = await WaitFor(() => GetTree().CurrentScene is Main main ? main.GetNodeOrNull<SimulationView>("Simulation") : null, frames);
        if (view == null || !IsInstanceValid(view))
            return false;
        if (view == _view)
            return true;
        var scene = GetTree().CurrentScene;
        _view = view;
        _world = view.World;
        _selection = Find<SelectionController>(scene)!;
        _hud = Find<GameHud>(scene)!;
        _camera = Find<RtsCamera>(scene)!;
        _player = _hud.Player;
        _events.Clear();
        _orders.Clear();
        view.TickEvents += events =>
        {
            _events.AddRange(events);
            foreach (var rejected in events.OfType<CommandRejected>().Where(r => r.Player == _player))
                GD.Print($"QA NOTE {_scenario}: command rejected: {rejected.Reason}");
        };
        _selection.OrderIssued += order => _orders.Add(order);
        await Frames(10);
        return true;
    }

    private Unit? Constructor() =>
        _world.Units.Where(u => u.Owner == _player && u.IsAlive && !u.UnderConstruction && u.Layer == SimWorld.SurfaceLayer && u.Stats.CanBuild)
            .OrderBy(u => u.IsStructure).FirstOrDefault();

    /// <summary>Where building starts from: a builder, or for LC (which builds from the side's panel) one of its buildings.</summary>
    private Unit? BuildAnchor() =>
        Constructor() ?? (_hud.LcBuildPanel ? _world.Units.FirstOrDefault(u => u.Owner == _player && u.IsAlive && u.IsStructure && !u.UnderConstruction) : null);

    /// <summary>Selects the builder, or nothing for LC's panel.</summary>
    private void SelectBuilder(Unit anchor) => _selection.Select(anchor.Stats.CanBuild ? [anchor.Id] : []);

    private FixVec2 Home() => _world.Units.Where(u => u.Owner == _player && u.IsStructure).Select(u => u.Position).FirstOrDefault();

    private static List<string> CombatBlueprints(ParFaction faction)
    {
        var prefix = faction switch { ParFaction.UCS => "UCSU", ParFaction.LC => "LCU", _ => "EDU" };
        return GameAssets.Loadouts.Where(e => e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && e.Mounts.Count > 0)
            .Select(UnitComposer.Blueprint).Distinct()
            .Where(b => RulesAdapter.ForBlueprint(b) is { Movement: not (Simulation.Navigation.MovementClass.Air or Simulation.Navigation.MovementClass.Naval) } s && s.Weapons.Count > 0)
            .OrderBy(b => RulesAdapter.ForBlueprint(b).Movement != Simulation.Navigation.MovementClass.Ground).ToList();
    }

    /// <summary>Spawns armed units of the local faction next to the base: <paramref name="a"/> of one type, <paramref name="b"/> of another.</summary>
    private List<int> SpawnSquad(int a, int b)
    {
        var types = CombatBlueprints(_hud.Faction);
        var ids = new List<int>();
        if (types.Count == 0)
            return ids;
        var home = Constructor()?.Position.Cell ?? Home().Cell;
        var cells = FreeCells(home, a + b, 4);
        for (var i = 0; i < cells.Count; i++)
        {
            var type = i < a ? types[0] : types[Math.Min(1, types.Count - 1)];
            ids.Add(_world.SpawnUnit(type, _player, FixVec2.CellCenter(cells[i].X, cells[i].Y), 0, RulesAdapter.ForBlueprint(type)).Id);
        }

        return ids;
    }

    private List<(int X, int Y)> FreeCells((int X, int Y) center, int count, int minRadius, int layer = SimWorld.SurfaceLayer)
    {
        var nav = layer == SimWorld.UndergroundLayer ? _world.Underground : _world.Nav;
        var taken = _world.Units.Where(u => u.Layer == layer).Select(u => u.Position.Cell).ToHashSet();
        var result = new List<(int, int)>();
        for (var r = minRadius; r < 40 && result.Count < count; r++)
        {
            foreach (var (x, y) in Ring(center, r))
            {
                if (result.Count < count && nav.IsPassable(x, y) && !taken.Contains((x, y)) && Enumerable.Range(-1, 3).All(d => nav.IsPassable(x + d, y) && nav.IsPassable(x, y + d)))
                    result.Add((x, y));
            }
        }

        return result;
    }

    private (int X, int Y) FreeCellNear((int X, int Y) center, int radius, int layer = SimWorld.SurfaceLayer) =>
        FreeCells(center, 1, radius, layer).FirstOrDefault(center);

    /// <summary>Whether a ground unit can drive from one surface cell to the other (slopes, water and the border close the ground between many places).</summary>
    private bool LandWay((int X, int Y) from, (int X, int Y) to)
    {
        if (_land == null || _landGrid != _world.Nav)
            (_land, _landGrid) = (new Simulation.Navigation.Pathfinder(_world.Nav), _world.Nav);
        return _world.Nav.IsPassable(from.X, from.Y) && _world.Nav.IsPassable(to.X, to.Y) &&
               _land.Region(from.X, from.Y, Simulation.Navigation.MovementClass.Ground, out _) == _land.Region(to.X, to.Y, Simulation.Navigation.MovementClass.Ground, out _);
    }

    private Simulation.Navigation.Pathfinder? _land;
    private Simulation.Navigation.NavGrid? _landGrid;

    private static IEnumerable<(int X, int Y)> Ring((int X, int Y) c, int r)
    {
        for (var dy = -r; dy <= r; dy++)
        {
            for (var dx = -r; dx <= r; dx++)
            {
                if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == r)
                    yield return (c.X + dx, c.Y + dy);
            }
        }
    }

    /// <summary>How many exit, landing and loading cells the ghost's building has where it stands now.</summary>
    private int ServiceCellCount(UnitStats stats, (int X, int Y) site)
    {
        Span<ServiceCell> cells = stackalloc ServiceCell[SimWorld.MaxServiceCells];
        return SimWorld.ServiceCells(stats, site, LevelLoader.SimHeading(_hud.Ghost.MisHeading), _hud.Ghost.Footprint, cells);
    }

    /// <summary>
    /// Why the ghost's plan is not what the simulation says for the site it stands on, or null: one verdict on every
    /// footprint cell (the red one exactly when the site is refused), a pad on every exit, landing or loading cell, the
    /// arrow on its cell pointing the building's way, nothing else, and all of it on the terrain (the symbols loaded and
    /// the terrain's map of marks showing each one).
    /// </summary>
    private string? PlanProblem()
    {
        var ghost = _hud.Ghost;
        if (ghost.Design?.Stats is not { } stats)
            return "no building";
        var plan = ghost.PlanMarks;
        var footprint = ghost.Footprint;
        var heading = LevelLoader.SimHeading(ghost.MisHeading);
        Span<ServiceCell> service = stackalloc ServiceCell[SimWorld.MaxServiceCells];
        var count = SimWorld.ServiceCells(stats, ghost.Anchor, heading, footprint, service);
        var hasArrow = SimWorld.FacingArrow(footprint, heading, service[..count], out var arrow, out var direction);
        if (plan.Count != footprint.Count + count + (hasArrow ? 1 : 0) || footprint.Count == 0)
            return $"{plan.Count} marks for {footprint.Count} cells and {count} pads";

        static int Frame(byte mark) => (mark & ~PlacementMarks.BlockingBit) - 1;
        var verdict = Frame(plan[0].Mark);
        for (var i = 0; i < footprint.Count; i++)
        {
            if (plan[i].X != footprint[i].X || plan[i].Y != footprint[i].Y || Frame(plan[i].Mark) != verdict)
                return $"footprint mark {i} at ({plan[i].X},{plan[i].Y}) frame {Frame(plan[i].Mark)}, verdict {verdict}";
        }

        if (ghost.Valid == (verdict == PlacementMarks.BlockedFrame))
            return $"verdict frame {verdict} on a {(ghost.Valid ? "valid" : "refused")} site";
        for (var i = 0; i < count; i++)
        {
            var pad = plan[footprint.Count + i];
            if (pad.X != service[i].X || pad.Y != service[i].Y || Frame(pad.Mark) != PlacementMarks.PadFrame)
                return $"pad {i} at ({pad.X},{pad.Y}) frame {Frame(pad.Mark)}, the simulation's {service[i].Kind} at ({service[i].X},{service[i].Y})";
        }

        if (hasArrow && plan[plan.Count - 1] is var mark && ((mark.X, mark.Y) != arrow || Frame(mark.Mark) != PlacementMarks.FirstArrowFrame + direction))
            return $"arrow at ({mark.X},{mark.Y}) frame {Frame(mark.Mark)}, expected ({arrow.X},{arrow.Y}) frame {PlacementMarks.FirstArrowFrame + direction}";
        if (_view.Marks is not { OnTerrain: true } marks)
            return "the plan is not on the terrain";
        foreach (var (x, y, m) in plan)
        {
            if (_world.Nav.InBounds(x, y) && marks.MarkAt(x, y) != m)
                return $"the terrain shows {marks.MarkAt(x, y)} at ({x},{y}), the plan {m}";
        }

        return null;
    }

    /// <summary>
    /// A production building turns only by the player's key: moved onto a site that refuses its heading but takes another, the ghost
    /// keeps its heading and is refused. Fails when the surroundings hold no such site.
    /// </summary>
    private async Task FactoryKeepsHeading(IReadOnlyList<BuildingDesign> designs, Unit builder)
    {
        const string name = "the factory does not turn by itself";
        if (designs.FirstOrDefault(d => d.Stats.Structure is { Role: StructureRole.Factory, Shipyard: false }) is not { } factory)
        {
            Check(name, false, "no factory in the build menu");
            return;
        }

        foreach (var r in factory.Stats.RequiredResearch)
            _world.GrantResearch(_player, r);
        SelectBuilder(builder);
        await Frames(2);
        _hud.BeginPlacement(factory);
        await Frames(1);
        if (_hud.Mode != HudMode.Place)
        {
            Check(name, false, "placement did not start");
            return;
        }

        var ghost = _hud.Ghost;
        var heading = ghost.MisHeading;
        var origin = builder.Position.Cell;
        if (TurnOnlySite(factory, origin, heading) is not { } turn)
            Check(name, false, $"no cell within 40 of {origin} refuses heading {heading} and takes another");
        else
        {
            ghost.MoveTo(origin.X, origin.Y);
            await Frames(2);
            ghost.MoveTo(turn.X, turn.Y);
            await Frames(2);
            LookCell(turn.X, turn.Y, 26);
            await Frames(3);
            _orders.Clear();
            await Click(CellScreen(turn.X, turn.Y));
            await Frames(2);
            Check(name, ghost.MisHeading == heading && !ghost.Valid && _hud.Mode == HudMode.Place && !_orders.OfType<BuildCommand>().Any(),
                $"({turn.X},{turn.Y}) heading {heading} -> {ghost.MisHeading}, valid {ghost.Valid}, after a click mode {_hud.Mode}, {OrderNames()}");
        }

        await CancelMode();
    }

    /// <summary>
    /// The nearest cell to <paramref name="origin"/> where the site rule refuses <paramref name="design"/> at <paramref name="misHeading"/>
    /// and takes it at another of the four headings, judged as the ghost judges (by what the player knows of the map).
    /// </summary>
    private (int X, int Y)? TurnOnlySite(BuildingDesign design, (int X, int Y) origin, int misHeading, int maxRadius = 40)
    {
        bool Fits(int x, int y, int heading) => _world.SiteProblem(design.Stats, LevelLoader.FootprintCells(design.Blueprint, x, y, heading),
            LevelLoader.SimHeading(heading), (x, y), _hud.KnownSites) == null;
        for (var r = 1; r <= maxRadius; r++)
        {
            foreach (var (x, y) in Ring(origin, r))
            {
                if (_world.Nav.InBounds(x, y) && !Fits(x, y, misHeading) && Enumerable.Range(1, 3).Any(step => Fits(x, y, (misHeading + step * 64) % 256)))
                    return (x, y);
            }
        }

        return null;
    }

    /// <summary>The nearest anchor where the HUD ghost is valid with a free ring around it (builders need to reach it).</summary>
    private (int X, int Y)? FindSite((int X, int Y) origin, Func<(int X, int Y), bool>? extra = null, int maxRadius = 30)
    {
        var ghost = _hud.Ghost;
        for (var r = 3; r < maxRadius; r++)
        {
            foreach (var cell in Ring(origin, r))
            {
                ghost.MoveTo(cell.X, cell.Y);
                if (!ghost.Valid || (extra != null && !extra(cell)))
                    continue;
                var ring = ghost.Footprint.SelectMany(c => new[] { (c.X - 1, c.Y), (c.X + 1, c.Y), (c.X, c.Y - 1), (c.X, c.Y + 1) }).Distinct();
                if (ring.All(c => _world.Nav.IsPassable(c.Item1, c.Item2)))
                    return cell;
            }
        }

        return null;
    }

    /// <summary>A straight line (x or y) of <paramref name="length"/> cells (0: any length up to 16) that <paramref name="ok"/> accepts.</summary>
    private ((int X, int Y) A, (int X, int Y) B)? FindLine((int X, int Y) origin, int length, Func<(int X, int Y), (int X, int Y), bool> ok, int maxRadius = 25,
        bool water = false, int minRadius = 4)
    {
        for (var r = minRadius; r < maxRadius; r++)
        {
            foreach (var a in Ring(origin, r))
            {
                if (water ? _world.Nav.IsWater(a.X, a.Y) : !_world.Nav.IsPassable(a.X, a.Y))
                    continue;
                foreach (var (dx, dy) in new[] { (1, 0), (0, 1), (-1, 0), (0, -1) })
                {
                    if (length > 0)
                    {
                        var b = (a.X + dx * length, a.Y + dy * length);
                        if (ok(a, b))
                            return (a, b);
                        continue;
                    }

                    if (!_world.Nav.IsWater(a.X + dx, a.Y + dy))
                        continue;
                    for (var n = 3; n <= 16; n++)
                    {
                        var b = (a.X + dx * n, a.Y + dy * n);
                        if (!_world.Nav.IsWater(b.Item1, b.Item2) && ok(a, b))
                            return (a, b);
                    }
                }
            }
        }

        return null;
    }

    private string SaveCustomDesign(ParFaction faction)
    {
        var rules = DesignStore.Rules;
        var light = rules.LineHeads(rules.Chassis(faction)).Where(c => RulesAdapter.ForBlueprint(c.Name).Movement is not (Simulation.Navigation.MovementClass.Air or Simulation.Navigation.MovementClass.Naval))
            .MinBy(c => c.Cost ?? 0);
        var weapon = light == null ? null : rules.LineHeads(rules.PartsFor(light, 0)).LastOrDefault(p => p.Category == ParCategory.Weapon);
        if (light == null || weapon == null)
            return null!;
        var blueprint = $"{light.Name} # {weapon.Name}";
        foreach (var r in RulesAdapter.ForBlueprint(blueprint).RequiredResearch)
            _world.GrantResearch(_player, r);
        DesignStore.Save(faction, "QA " + UnitDesigner.SuggestName(faction, blueprint), blueprint);
        return blueprint;
    }

    /// <summary>Runs the game fast (time scale) until <paramref name="done"/> or <paramref name="gameSeconds"/> of game time.</summary>
    private async Task<bool> FastForward(Func<bool> done, double gameSeconds, double scale = 16)
    {
        var endTick = _world.Tick + (int)(gameSeconds * SimWorld.TicksPerSecond);
        var frameCap = (int)(gameSeconds * SimWorld.TicksPerSecond / 3) + 600;
        Engine.TimeScale = scale;
        for (var frame = 0; frame < frameCap && !done() && _world.Tick < endTick; frame++)
            await Frames(1);
        Engine.TimeScale = 1;
        await Frames(2);
        return done();
    }

    private void Look(Unit unit, float distance) => _camera.LookAtPoint(_view.ToWorld(unit.Position, unit.Layer, 0f), distance);

    /// <summary>
    /// Looks at a cell at the height the camera settles on there (its own sampler, in the view shown: the ground or water surface, or the tunnel floor while the underground is shown). From height
    /// 0 the camera would still glide up to the ground for a few dozen frames, and a cell projected to the screen meanwhile
    /// (<see cref="CellScreen"/>) could lie under a panel or off the screen by the time a click reaches it.
    /// </summary>
    private void LookCell(int x, int y, float distance) =>
        _camera.LookAtPoint(new Vector3(x + 0.5f, _camera.HeightSampler?.Invoke(x + 0.5f, y + 0.5f) ?? 0f, y + 0.5f), distance);

    private Vector2 ScreenOf(Unit unit) =>
        _camera.Camera.UnprojectPosition((_view.ViewOf(unit.Id)?.GlobalPosition ?? _view.ToWorld(unit.Position, unit.Layer, 0f)) + Vector3.Up * 0.4f);

    private Vector2 CellScreen(int x, int y, bool underground = false)
    {
        var height = underground ? TunnelRenderer.Floor : _view.HeightSampler(x + 0.5f, y + 0.5f);
        return _camera.Camera.UnprojectPosition(new Vector3(x + 0.5f, height, y + 0.5f));
    }

    /// <summary>A screen point on open ground at least 80 px from every unit (above the HUD).</summary>
    private Vector2 EmptyGroundScreen()
    {
        var size = GetViewport().GetVisibleRect().Size;
        var units = _view.Views.Where(v => v.Visible).Select(v => _camera.Camera.UnprojectPosition(v.GlobalPosition)).ToList();
        for (var y = 0.3f; y < 0.7f; y += 0.05f)
        {
            for (var x = 0.2f; x < 0.8f; x += 0.05f)
            {
                var p = new Vector2(size.X * x, size.Y * y);
                if (units.All(u => u.DistanceTo(p) > 80))
                    return p;
            }
        }

        return new Vector2(size.X * 0.25f, size.Y * 0.3f);
    }

    private static Rect2 Bounds(List<Vector2> points)
    {
        var rect = new Rect2(points[0], Vector2.Zero);
        foreach (var p in points)
            rect = rect.Expand(p);
        return rect;
    }

    private string Ids() => string.Join(",", _selection.SelectedIds.OrderBy(i => i).Select(id => $"{id}:{_world.Find(id)?.TypeId}"));

    private string OrderNames() => _orders.Count == 0 ? "no orders" : string.Join(", ", _orders.Select(o => o.GetType().Name));

    // ================================================================== input, checks, screenshots

    private void Push(InputEvent e) => GetViewport().PushInput(e, inLocalCoords: true); // the same but for a scaled picture ("topbar" at 4K)

    private void Key(Key key, bool ctrl = false, bool shift = false)
    {
        Push(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = true, CtrlPressed = ctrl, ShiftPressed = shift });
        Push(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = false, CtrlPressed = ctrl, ShiftPressed = shift });
    }

    private void Motion(Vector2 p, MouseButtonMask mask = 0) =>
        Push(new InputEventMouseMotion { Position = p, GlobalPosition = p, ButtonMask = mask });

    private void MouseButtonEvent(Vector2 p, MouseButton button, bool pressed, bool shift = false, bool ctrl = false) =>
        Push(new InputEventMouseButton
        {
            Position = p, GlobalPosition = p, ButtonIndex = button, Pressed = pressed, ShiftPressed = shift, CtrlPressed = ctrl,
            ButtonMask = pressed ? (MouseButtonMask)(1 << ((int)button - 1)) : 0,
        });

    private async Task Click(Vector2 p, MouseButton button = MouseButton.Left, bool shift = false, bool ctrl = false)
    {
        Motion(p);
        MouseButtonEvent(p, button, true, shift, ctrl);
        await Frames(1);
        MouseButtonEvent(p, button, false, shift, ctrl);
        await Frames(1);
    }

    private async Task Drag(Vector2 from, Vector2 to)
    {
        Motion(from);
        MouseButtonEvent(from, MouseButton.Left, true);
        await Frames(1);
        for (var i = 1; i <= 6; i++)
        {
            Motion(from.Lerp(to, i / 6f), MouseButtonMask.Left);
            await Frames(1);
        }

        MouseButtonEvent(to, MouseButton.Left, false);
        await Frames(2);
    }

    private async Task ClickControl(Control? control)
    {
        if (control == null || !IsInstanceValid(control))
        {
            Check("control to click exists", false);
            return;
        }

        await Click(control.GetGlobalRect().GetCenter());
        await Frames(2);
    }

    /// <summary>Esc while a HUD mode (placement, line, targeting) is active; without one Esc would open the pause menu.</summary>
    private async Task CancelMode()
    {
        if (_hud.Mode != HudMode.None)
            Key(Godot.Key.Escape);
        await Frames(2);
    }

    private void Check(string name, bool ok, string detail = "")
    {
        if (ok)
            _pass++;
        else
            _fail++;
        GD.Print($"QA {(ok ? "PASS" : "FAIL")} {_scenario}: {name}{(detail.Length > 0 ? $" ({detail})" : "")}");
    }

    private async Task Shot(string name)
    {
        await Frames(2);
        var path = System.IO.Path.Combine(_out, $"{_scenario}_{name}.png");
        var image = GetViewport().GetTexture().GetImage();
        if (image == null || image.IsEmpty())
            return;
        image.SavePng(path);
        _shots++;
        GD.Print($"QA SHOT {path} ({Engine.GetFramesPerSecond()} FPS)");
    }

    private async Task Frames(int n)
    {
        for (var i = 0; i < n; i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task<bool> Until(Func<bool> condition, int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            if (condition())
                return true;
            await Frames(1);
        }

        return condition();
    }

    private async Task<T?> WaitFor<T>(Func<T?> get, int frames) where T : class
    {
        for (var i = 0; i < frames; i++)
        {
            if (get() is { } value)
                return value;
            await Frames(1);
        }

        return get();
    }

    private static T? Find<T>(Node? root, Func<T, bool>? predicate = null) where T : class =>
        root == null ? null : All<T>(root).FirstOrDefault(n => predicate == null || predicate(n));

    private static IEnumerable<T> All<T>(Node root) where T : class
    {
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is T match)
                yield return match;
            for (var i = node.GetChildCount() - 1; i >= 0; i--)
                stack.Push(node.GetChild(i));
        }
    }
}
