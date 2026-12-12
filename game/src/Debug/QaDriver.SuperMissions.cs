using Earth2150.Mission;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "supermissions": the campaign missions with super weapon buildings, each started with
/// <c>--level=!NNN</c> (SimWorld.SuperWeapons, SimWorld.Weather):
/// <list type="bullet">
/// <item><c>!262</c> (ED): player 4's two missile control centres with their 8 silos attached by the level's links, the
/// silos empty (player 4 has no supply). The player's own silo next to them fires one ballistic missile at the silo
/// field; the rest of player 4's buildings are destroyed by the driver; the goal „Alle Silos und Gebäude zerstören“ is
/// accomplished.</item>
/// <item><c>!354</c> (LC): player 6's plasma control with its 2 cannons, charged under player 6; the hero driven to the
/// marker (kept alive by the driver) makes the script hand every building to the player (GiveAllBuildingsTo); within
/// the script's three seconds the player fires both cannons at the UCS base through the HUD before the script takes the
/// unit on marker 0 back and blows it up; the rest of the base is destroyed by the driver; the goal „UCS Basis
/// zerstören“ is accomplished.</item>
/// <item><c>!144</c> (UCS): the allied LC computer player (super attack on) charges its weather control centre and makes
/// a thunderstorm over the ED base on its own (a power plant of the player's keeps the mission from being lost
/// meanwhile); the rest of the ED is destroyed by the driver; the goal „ED Basis und alle Einheiten zerstören“ is
/// accomplished.</item>
/// </list>
/// Shots: supermissions_262_silos, _262_impact, _354_cannons, _354_impact, _144_storm.
/// </summary>
public partial class QaDriver
{
    private async Task SuperMissionsScenario()
    {
        if (!await RequireGame())
            return;
        var bridge = GetTree().CurrentScene?.GetNodeOrNull<MissionBridge>("Mission");
        if (bridge == null)
        {
            Check("a mission script runs", false);
            return;
        }

        var runtime = bridge.Runtime;
        GD.Print($"QA NOTE supermissions: level {runtime.LevelId}, local player {_player}, season {_world.Season}");
        await Frames(30);
        await DismissMessages();
        switch (runtime.LevelId)
        {
            case "!262":
                await Mission262(runtime);
                break;
            case "!354":
                await Mission354(runtime);
                break;
            case "!144":
                await Mission144(runtime);
                break;
            default:
                Check("a mission with super weapons", false, runtime.LevelId);
                break;
        }
    }

    /// <summary>
    /// <see cref="FastForward"/> for missions: the scripts' briefings pause the game until dismissed, so they are
    /// clicked away („OK“) every few game seconds while it runs.
    /// </summary>
    private async Task<bool> MissionForward(Func<bool> done, double gameSeconds, double scale = 16)
    {
        var end = _world.Tick + (int)(gameSeconds * SimWorld.TicksPerSecond);
        for (var round = 0; round < 400 && !done() && _world.Tick < end; round++)
        {
            await DismissMessages();
            await FastForward(done, Math.Min(10, Math.Max((end - _world.Tick) / (double)SimWorld.TicksPerSecond, 0.5)), scale);
        }

        await DismissMessages();
        return done();
    }

    private async Task Mission262(MissionRuntime runtime)
    {
        var centres = _world.Units.Where(u => u.IsAlive && u.Owner == 4 && u.Stats.Structure?.Super?.Kind == SuperWeaponKind.MissileControl).ToList();
        var silos = _world.Units.Where(u => u.IsAlive && u.Owner == 4 && u.Stats.Structure?.Super?.Kind == SuperWeaponKind.Silo).ToList();
        Check("player 4: two missile control centres with 8 attached silos", centres.Count == 2 && silos.Count == 8 &&
                                                                             silos.All(s => centres.Any(c => c.Id == s.AddOnOf)),
            $"{centres.Count} centres, {silos.Count} silos, attached {silos.Count(s => s.AddOnOf != 0)}");
        await Frames(5);
        Check("the silos are empty (no supply for player 4)", silos.All(s => _world.SuperStateOf(s)?.Phase == SuperPhase.Empty && !_world.IsSuperReady(s)));
        if (centres.Count == 0)
            return;
        Look(centres[0], 24);
        await Frames(8);
        await Shot("262_silos");

        // One ballistic missile of the player's own on the silo field.
        var near = centres[0].Position.Cell;
        var bbc = SpawnFinished("EDBBC", (near.X - 22, near.Y), withAddOn: true);
        var silo = bbc != null ? await AddOnThroughHud(bbc, "Silos") : null;
        // Without the centre or its silo the shot through the HUD is not tested: a failure, not a skip.
        if (bbc == null || silo == null)
        {
            Check("own missile control centre with a silo through the HUD", false, $"centre {bbc?.TypeId}, silo {silo?.TypeId}");
        }
        else
        {
            foreach (var id in RulesAdapter.ForBlueprint(silo.TypeId).Weapons.SelectMany(w => w.RoundResearch))
                _world.GrantResearch(_player, id);
            _world.ScriptSetAmmo(silo.Id, 100); // the driver plays the supply transporter
            await MissionForward(() => _world.IsSuperReady(silo), 20, 2);
            var hp = centres.Concat(silos).Sum(u => u.IsAlive ? u.Hp : 0);
            var events = _events.Count;
            await DismissMessages();
            await FireThroughHud(bbc, (near.X + 1, near.Y));
            Check("the shot is ordered", _orders.OfType<SuperWeaponFireCommand>().Any(), OrderNames());
            _world.ScriptShowArea(1 << _player, near.X, near.Y, 14, 1200);
            Look(centres[0], 30);
            await MissionForward(() => _events.Skip(events).OfType<SuperMissileImpact>().Any(), 60, 2);
            await Frames(8);
            await Shot("262_impact");
            Check("the missile hits player 4's silo field", centres.Concat(silos).Sum(u => u.IsAlive ? u.Hp : 0) < hp - 5000,
                $"hp {hp} → {centres.Concat(silos).Sum(u => u.IsAlive ? u.Hp : 0)}");
        }

        foreach (var building in _world.Units.Where(u => u.IsAlive && u.Owner == 4 && u.IsStructure).ToList())
            _world.ScriptKillUnit(building.Id);
        var done = await MissionForward(() => runtime.Goals.FirstOrDefault(g => g.Id == 0)?.State == GoalState.Achieved, 30, 2);
        Check("goal „Alle Silos und Gebäude zerstören“ accomplished", done, string.Join(", ", runtime.Goals.Select(g => $"{g.Id}:{g.State}")));
    }

    private async Task Mission354(MissionRuntime runtime)
    {
        var control = _world.Units.FirstOrDefault(u => u.IsAlive && u.Stats.Structure?.Super?.Kind == SuperWeaponKind.PlasmaControl);
        var cannons = _world.Units.Where(u => u.IsAlive && u.Stats.Structure?.Super?.Kind == SuperWeaponKind.PlasmaCannon).ToList();
        Check("player 6's plasma control with its 2 cannons", control is { Owner: 6 } && cannons.Count == 2 && cannons.All(c => c.AddOnOf == control.Id),
            $"{control?.Owner} {cannons.Count}");
        if (control == null)
            return;

        // The script's uCannon/uPP: the units on markers 0 and 1, taken back by player 1 and blown up three seconds after
        // the hand-over (ChangePlayer + KillArea).
        var hero = _world.Find(_world.Scripting.Players.FirstOrDefault(p => p.Player == _player)?.GetScriptUnit(0) ?? 0);
        var marker = runtime.Mission.Markers.FirstOrDefault(m => m.Id == 0);
        Check("the hero and the marker", hero != null && marker != null);
        if (hero == null || marker == null)
            return;
        var onMarker = _world.Units.Where(u => u.IsAlive && u.IsStructure)
            .OrderBy(u => Math.Abs(u.Position.Cell.X - marker.X) + Math.Abs(u.Position.Cell.Y - marker.Y)).FirstOrDefault();
        GD.Print($"QA NOTE supermissions: marker 0 at ({marker.X},{marker.Y}) holds {onMarker?.TypeId} P{onMarker?.Owner}; hero {hero.TypeId} at {hero.Position.Cell}");

        // Player 6 has its own power plant: the cannons charge from the start (4000 ticks).
        var charged = await MissionForward(() => cannons.All(_world.IsSuperReady), 260, 24);
        Check("the cannons charge under player 6", charged, string.Join(", ", cannons.Select(c => _world.SuperStateOf(c)?.Phase)));
        _world.ScriptShowArea(1 << _player, control.Position.Cell.X, control.Position.Cell.Y, 12, 400);
        Look(control, 22);
        await Frames(8);
        await Shot("354_cannons");

        // The hero (the player's script unit 0) to marker 0: the script hands player 6's buildings over. A player fights
        // his way there; the driver keeps the hero alive and sends him on again whenever he stopped.
        _world.Issue(new MoveCommand(_player, [hero.Id], marker.X, marker.Y));
        var sent = _world.Tick;
        var handOver = -1;
        Unit? Mine(SuperWeaponKind kind) => _world.Units.FirstOrDefault(u => u.IsAlive && u.Owner == _player && u.Stats.Structure?.Super?.Kind == kind);
        var given = await MissionForward(() =>
        {
            if (hero.IsAlive && hero.Hp < hero.MaxHp)
                _world.ScriptSetHp(hero.Id, hero.MaxHp);
            if (hero.IsAlive && _world.Tick - sent >= 100 && !hero.IsMoving)
            {
                sent = _world.Tick;
                _world.Issue(new MoveCommand(_player, [hero.Id], marker.X, marker.Y));
            }

            if (handOver < 0 && Mine(SuperWeaponKind.PlasmaControl) != null)
                handOver = _world.Tick;
            return handOver >= 0;
        }, 900, 8);
        // Given buildings are re-created with new ids (the cannons keep their charge and their link).
        var given6 = cannons;
        control = Mine(SuperWeaponKind.PlasmaControl) ?? control;
        cannons = _world.Units.Where(u => u.IsAlive && u.Owner == _player && u.Stats.Structure?.Super?.Kind == SuperWeaponKind.PlasmaCannon).ToList();
        Check("GiveAllBuildingsTo hands the plasma control and its cannons to the player, charged", given && cannons.Count == given6.Count &&
                                                                                                   cannons.All(c => c.AddOnOf == control.Id && _world.IsSuperReady(c)),
            $"control P{control.Owner}, cannons {string.Join(",", cannons.Select(c => $"P{c.Owner} {_world.SuperStateOf(c)?.Phase}"))}, " +
            $"hero {(hero.IsAlive ? hero.Position.Cell.ToString() : "dead")}");
        if (!given)
            return;

        // Three seconds to fire: both cannons at the UCS base (player 1) through the HUD, at the building in reach with
        // the most UCS buildings around it.
        var ucs = _world.Units.Where(u => u.IsAlive && u.Owner == 1 && u.IsStructure).ToList();
        var targets = ucs.Select(u => u.Position.Cell).Where(c => _world.SuperFireProblem(control, c.X, c.Y) == null).ToList();
        Check("the UCS base is in reach", targets.Count > 0, $"{ucs.Count} buildings, {targets.Count} in reach");
        if (targets.Count == 0)
            return;
        var target = targets.OrderByDescending(c => ucs.Count(u => Math.Abs(u.Position.Cell.X - c.X) <= 5 && Math.Abs(u.Position.Cell.Y - c.Y) <= 5)).First();
        var hp = ucs.Sum(u => u.Hp);
        var events = _events.Count;
        await FireThroughHud(control, target);
        await FireThroughHud(control, target);
        Check("both shots ordered within the script's three seconds", _world.Tick - handOver < 60 &&
                                                                       cannons.All(c => _world.SuperStateOf(c)?.Phase is SuperPhase.Launching or SuperPhase.Closing or SuperPhase.Recharging),
            $"{_world.Tick - handOver} ticks, {string.Join(", ", cannons.Select(c => _world.SuperStateOf(c)?.Phase))}");
        _world.ScriptShowArea(1 << _player, target.X, target.Y, 12, 400);
        LookCell(target.X, target.Y, 30);
        await MissionForward(() => _events.Skip(events).OfType<SuperMissileImpact>().Count() >= 2, 120, 2);
        await Frames(8);
        await Shot("354_impact");
        Check("two plasma blasts hit the UCS base", _events.Skip(events).OfType<SuperMissileImpact>().Count() >= 2 && ucs.Sum(u => u.IsAlive ? u.Hp : 0) < hp,
            $"hp {hp} → {ucs.Sum(u => u.IsAlive ? u.Hp : 0)}");
        await MissionForward(() => Mine(SuperWeaponKind.PlasmaControl) == null, 10, 2);
        Check("the script takes the plasma control back and blows it up", Mine(SuperWeaponKind.PlasmaControl) == null &&
                                                                          !_world.Units.Any(u => u.IsAlive && u.Stats.Structure?.Super?.Kind == SuperWeaponKind.PlasmaControl),
            string.Join(", ", _world.Units.Where(u => u.IsAlive && u.Stats.Structure?.Super?.Kind == SuperWeaponKind.PlasmaControl).Select(u => $"{u.TypeId} P{u.Owner}")));
        foreach (var building in _world.Units.Where(u => u.IsAlive && u.Owner == 1 && u.IsStructure).ToList())
            _world.ScriptKillUnit(building.Id);
        var done = await MissionForward(() => runtime.Goals.FirstOrDefault(g => g.Id == 0)?.State == GoalState.Achieved, 30, 2);
        Check("goal „UCS Basis zerstören“ accomplished", done, string.Join(", ", runtime.Goals.Select(g => $"{g.Id}:{g.State}")));
    }

    private async Task Mission144(MissionRuntime runtime)
    {
        var weather = _world.Units.FirstOrDefault(u => u.IsAlive && u.Stats.Structure?.Super?.Kind == SuperWeaponKind.WeatherControl);
        Check("the LC ally's weather control centre", weather is { Owner: 3 }, $"{weather?.TypeId} P{weather?.Owner}");
        if (weather == null)
            return;
        // Left alone, the player's units are lost to the ED base and with them the mission (no units and no buildings):
        // a power plant next to the ally keeps it going while the ally charges.
        SpawnFinished("UCSBPP", (weather.Position.Cell.X + 10, weather.Position.Cell.Y));
        var events = _events.Count;
        var made = await MissionForward(() => _events.Skip(events).OfType<WeatherMade>().Any(w => w.Player == 3), 1300, 48);
        var order = _events.Skip(events).OfType<WeatherMade>().FirstOrDefault(w => w.Player == 3);
        Check("the LC computer player makes weather over the enemy by itself once charged", made && order?.Order == WeatherOrder.RainStorm,
            $"{order?.Order} at ({order?.X},{order?.Y}), charge {_world.WeatherCharge(weather)}, season {_world.Season}");
        if (order == null)
            return;
        _world.ScriptShowArea(1 << _player, order.X, order.Y, 30, 2000);
        LookCell(order.X, order.Y, 44);
        await MissionForward(() => _events.Skip(events).OfType<LightningStruck>().Count() >= 30, 60, 1);
        await Frames(2);
        await Shot("144_storm");
        var hits = _events.Skip(events).OfType<UnitDamaged>().Count(d => d.WeaponId?.StartsWith("WEATHER_LIGHTNING", StringComparison.Ordinal) == true &&
                                                                       _world.Find(d.UnitId)?.Owner == 2);
        Check("lightning strikes the ED base", _events.Skip(events).OfType<LightningStruck>().Count() >= 20, $"{hits} hits on ED");

        foreach (var unit in _world.Units.Where(u => u.IsAlive && u.Owner == 2).ToList())
            _world.ScriptKillUnit(unit.Id);
        var done = await MissionForward(() => runtime.Goals.FirstOrDefault(g => g.Id == 0)?.State == GoalState.Achieved, 30, 2);
        Check("goal „ED Basis und alle Einheiten zerstören“ accomplished", done, string.Join(", ", runtime.Goals.Select(g => $"{g.Id}:{g.State}")));
    }
}
