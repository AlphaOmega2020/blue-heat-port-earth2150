using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "superweapons" (start with <c>--level=_Skirmish8 --player=N --ai=off</c>): the mass-destruction line
/// played through the HUD (Simulation.SimWorld.SuperWeapons, SimWorld.Weather). The local player gets the three centres
/// (any faction's buildings can be selected and ordered):
/// <list type="number">
/// <item>ED: a missile control centre; "Silo hinzu" places a silo next to it; a supply transporter brings the ballistic
/// missile; "Angreifen" on the centre fires it at an enemy camp: launch, flight, impact.</item>
/// <item>SDI: an enemy LC SDI tower next to a second target shoots the reloaded silo's missile down.</item>
/// <item>UCS: a plasma control centre; "Kanone hinzu"; the cannon charges for 4000 ticks and fires.</item>
/// <item>LC: a weather control centre charges fully and makes a thunderstorm over the camp (seasons with rain), then,
/// with the season switched to volcanic for the test, a meteor shower.</item>
/// </list>
/// Shots: superweapons_ed_ready, _ed_launch, _ed_flight, _ed_impact, _sdi_intercept, _ucs_ready, _ucs_launch,
/// _ucs_impact, _lc_storm, _lc_meteor.
/// </summary>
public partial class QaDriver
{
    private const int QaEnemy = 7;

    private async Task SuperWeaponsScenario()
    {
        if (!await RequireGame())
            return;
        _world.SetMoney(_player, 200_000);
        var home = Home().Cell;
        // Power for everything below (the weather control charges with the power ratio).
        SpawnFinished("UCSBPP", (home.X + 4, home.Y + 14));
        SpawnFinished("UCSBPP", (home.X + 10, home.Y + 14));
        // The enemy camps: two groups of buildings and tanks some 30 cells away.
        var campA = FreeCellNear((home.X + 30, home.Y + 6), 6);
        var campB = FreeCellNear((home.X + 26, home.Y - 24), 6);
        var campC = FreeCellNear((home.X + 8, home.Y + 34), 6);
        var targetsA = SpawnCamp(campA);
        var targetsB = SpawnCamp(campB);
        var targetsC = SpawnCamp(campC);
        Check("enemy camps placed", targetsA.Count > 0 && targetsB.Count > 0 && targetsC.Count > 0, $"{campA}: {targetsA.Count}, {campB}: {targetsB.Count}, {campC}: {targetsC.Count}");
        // Own radars outside the blasts so the camps are in sight (strikes and impacts show where the player sees).
        foreach (var camp in new[] { campA, campB, campC })
            SpawnFinished("EDBRA", (camp.X - 19, camp.Y));

        // ---- ED: missile control centre, a silo through the HUD, the missile by supply, the shot through the HUD
        var bbc = SpawnFinished("EDBBC", (home.X - 10, home.Y + 8));
        Check("missile control centre", bbc != null);
        if (bbc == null)
            return;
        var silo = await AddOnThroughHud(bbc, "Silos");
        Check("silo placed and attached through the HUD", silo != null && silo.AddOnOf == bbc.Id, $"{silo?.TypeId} of {silo?.AddOnOf}");
        if (silo == null)
            return;
        foreach (var id in RulesAdapter.ForBlueprint(silo.TypeId).Weapons.SelectMany(w => w.RoundResearch))
            _world.GrantResearch(_player, id);
        var depotSite = FreeCellNear((bbc.Position.Cell.X - 8, bbc.Position.Cell.Y - 4), 3);
        var depotType = RulesAdapter.BuildingBlueprint("EDBAB", []);
        _world.SpawnStructure(depotType, _player, depotSite, LevelLoader.SimHeading(128), RulesAdapter.ForBlueprint(depotType),
            LevelLoader.FootprintCells(depotType, depotSite.X, depotSite.Y, 128));
        // The depot works its queue only while it has power (SimWorld.SupplyQueue): a power plant next to it.
        _ = FreeCells(depotSite, 80, 4).Select(c => SpawnFinishedAt("EDBPP", c)).FirstOrDefault(b => b != null);
        var (sx, sy) = FreeCellNear(depotSite, 4);
        _world.SpawnUnit("EDUAS1", _player, FixVec2.CellCenter(sx, sy), 0, RulesAdapter.ForBlueprint("EDUAS1"));
        var supplied = _events.Count;
        var ready = await ForGameTime(() => _world.SuperStateOf(silo)?.Phase == SuperPhase.Ready, 240, 8);
        var delivery = _events.Skip(supplied).OfType<UnitResupplied>().FirstOrDefault(e => e.TargetId == silo.Id);
        Check("the transporter brings the missile (5000 CR), the silo arms and is ready", ready && delivery?.Cost == 5000,
            $"{_world.SuperStateOf(silo)?.Phase}, delivery {delivery?.Rounds} round(s) for {delivery?.Cost} CR");
        _selection.Select([bbc.Id]);
        Look(bbc, 26);
        await Frames(8);
        await Shot("ed_ready");

        var hpBefore = targetsA.Sum(u => u.Hp);
        var events = _events.Count;
        await FireThroughHud(bbc, campA);
        Check("the centre's shot is ordered", _orders.OfType<SuperWeaponFireCommand>().Any(o => o.BuildingId == bbc.Id), OrderNames());
        await ForGameTime(() => _events.Skip(events).OfType<SuperWeaponLaunched>().Any(), 10, 2);
        Look(silo, 18);
        await Frames(10);
        await Shot("ed_launch");
        var missile = _world.SuperMissiles.FirstOrDefault(m => m.ShooterId == silo.Id);
        Check("the silo launches its missile", missile != null);
        if (missile != null)
        {
            // The flight is ballistic (Simulation.Combat.BallisticPath): a climb, a hidden wait at the top and a dive at
            // MIS_HR4's 32/256 cell per tick, some 550 ticks over this camp's 40 cells. The flight shot is taken in the dive.
            var dived = await DiveOf(missile, missile.Path is { } path ? path.DiveTicks / 3 : 0);
            Check("the missile is in its dive towards the camp", dived && _world.SuperMissiles.Contains(missile),
                $"{missile.Elapsed} of {missile.Duration} ticks");
            var (mx, my) = missile.Position.Cell;
            LookCell(mx, my, 30);
            await Frames(4);
            await Shot("ed_flight");
            LookCell(campA.X, campA.Y, 30);
            await ForGameTime(() => _events.Skip(events).OfType<SuperMissileImpact>().Any(e => e.MissileId == missile.Id), 30, 2);
            await Frames(8);
            await Shot("ed_impact");
            var impact = _events.Skip(events).OfType<SuperMissileImpact>().Any(e => e.MissileId == missile.Id && Near(e.At, campA));
            Check("the ballistic missile hits the camp", impact && targetsA.Sum(u => u.IsAlive ? u.Hp : 0) < hpBefore - 3000,
                $"impact {impact}, hp {hpBefore} → {targetsA.Sum(u => u.IsAlive ? u.Hp : 0)}");
        }

        // ---- SDI: an enemy LC SDI tower next to the second camp shoots the next missile down
        var sdiSite = FreeCellNear((campB.X + 2, campB.Y + 2), 2);
        var sdiType = RulesAdapter.BuildingBlueprint("LCBSD", []);
        var sdi = _world.SpawnStructure(sdiType, QaEnemy, sdiSite, LevelLoader.SimHeading(128), RulesAdapter.ForBlueprint(sdiType),
            LevelLoader.FootprintCells(sdiType, sdiSite.X, sdiSite.Y, 128));
        Check("SDI tower with its anti-missile laser", sdi.Weapons.Any(w => w.Stats.AntiMissile), sdi.TypeId);
        await ForGameTime(() => _world.SuperStateOf(silo)?.Phase == SuperPhase.Ready, 240, 8);
        var hpB = targetsB.Sum(u => u.Hp);
        events = _events.Count;
        await FireThroughHud(bbc, campB);
        LookCell(campB.X, campB.Y, 26);
        // Anti-missile weapons take a ballistic missile only in its dive, here in its last cells over the camp next to the tower.
        await ForGameTime(() => _events.Skip(events).OfType<SuperWeaponLaunched>().Any(), 10, 2);
        var second = _world.SuperMissiles.FirstOrDefault(m => m.ShooterId == silo.Id);
        if (second != null)
            await DiveOf(second);
        await ForGameTime(() => second == null || _events.Skip(events).Any(e => e is MissileIntercepted i && i.MissileId == second.Id ||
                                                                              e is SuperMissileImpact m && m.MissileId == second.Id), 20, 2);
        await Frames(2);
        await Shot("sdi_intercept");
        await ForGameTime(() => _world.SuperMissiles.Count == 0, 20, 2);
        var intercepted = second != null && !_world.SuperMissiles.Contains(second) &&
                          _events.Skip(events).OfType<MissileIntercepted>().Any(e => e.ShooterId == sdi.Id && e.MissileId == second.Id);
        var impacted = second != null && _events.Skip(events).OfType<SuperMissileImpact>().Any(e => e.MissileId == second.Id);
        Check("the SDI laser shoots the missile down before it lands", intercepted && !impacted && targetsB.Sum(u => u.IsAlive ? u.Hp : 0) == hpB,
            $"launched {second != null}, intercepted {intercepted}, impact {impacted}");

        // ---- UCS: plasma control centre, a cannon through the HUD, 4000 ticks of charge, the shot
        var plasma = SpawnFinished("UCSBPB", (home.X - 10, home.Y - 8));
        Check("plasma control centre", plasma != null);
        var cannon = plasma != null ? await AddOnThroughHud(plasma, "PlasmaCannon") : null;
        if (plasma != null)
            Check("plasma cannon placed and attached through the HUD", cannon != null && cannon.AddOnOf == plasma.Id, $"{cannon?.TypeId} of {cannon?.AddOnOf}");
        if (plasma != null && cannon != null)
        {
            var charged = await ForGameTime(() => _world.SuperStateOf(cannon)?.Phase == SuperPhase.Ready, 260, 24);
            Check("the cannon charges for 4000 ticks", charged, $"{_world.SuperStateOf(cannon)?.Phase} {_world.SuperStateOf(cannon)?.Charge}");
            _selection.Select([plasma.Id]);
            Look(plasma, 24);
            await Frames(8);
            await Shot("ucs_ready");
            var hpA = targetsA.Sum(u => u.IsAlive ? u.Hp : 0);
            events = _events.Count;
            await FireThroughHud(plasma, campA);
            await ForGameTime(() => _events.Skip(events).OfType<SuperWeaponLaunched>().Any(), 10, 2);
            Look(cannon, 16);
            await Frames(6);
            await Shot("ucs_launch");
            // The blast flies the same ballistic way at MIS_PCP's 45/256 cell per tick, some 400 ticks to this camp.
            var blast = _world.SuperMissiles.FirstOrDefault(m => m.ShooterId == cannon.Id);
            Check("the cannon launches its blast", blast != null);
            if (blast != null)
                await DiveOf(blast);
            LookCell(campA.X, campA.Y, 26);
            await ForGameTime(() => blast == null || _events.Skip(events).OfType<SuperMissileImpact>().Any(e => e.MissileId == blast.Id), 20, 2);
            await Frames(10);
            await Shot("ucs_impact");
            var blastImpact = blast != null && _events.Skip(events).OfType<SuperMissileImpact>().Any(e => e.MissileId == blast.Id && Near(e.At, campA));
            Check("the plasma blast hits the camp", blastImpact && targetsA.Sum(u => u.IsAlive ? u.Hp : 0) < hpA,
                $"impact {blastImpact}, hp {hpA} → {targetsA.Sum(u => u.IsAlive ? u.Hp : 0)}");
        }

        // ---- LC: weather control, a thunderstorm and a meteor shower over the camp
        var weather = SpawnFinished("LCBWC", (home.X - 14, home.Y));
        Check("weather control centre", weather != null);
        if (weather == null)
            return;
        var season = _world.Season;
        if (!_world.SeasonAllows(WeatherOrder.RainStorm))
            _world.Season = 3;
        var full = await ForGameTime(() => _world.WeatherCharge(weather) >= SimWorld.WeatherFullCharge, 960, 48);
        Check("the weather control charges fully in 18,000 ticks", full, $"{_world.WeatherCharge(weather)}");
        _selection.Select([weather.Id]);
        Look(weather, 22);
        await Frames(6);
        Check("the command card offers the thunderstorm", _hud.CanOrderWeather(_hud.Current, WeatherOrder.RainStorm));
        events = _events.Count;
        var hpStorm = targetsC.Sum(u => u.IsAlive ? u.Hp : 0);
        await WeatherThroughHud(weather, WeatherOrder.RainStorm, campC);
        Check("the thunderstorm is ordered", _orders.OfType<WeatherControlCommand>().Any(o => o.Order == WeatherOrder.RainStorm), OrderNames());
        LookCell(campC.X, campC.Y, 40);
        await ForGameTime(() => _events.Skip(events).OfType<LightningStruck>().Count() >= 60, 120, 2);
        await Frames(2);
        await Shot("lc_storm");
        await ForGameTime(() => _world.WeatherFronts.Count == 0, 120, 4);
        var strikes = _events.Skip(events).OfType<LightningStruck>().Count();
        Check("lightning strikes around the camp (about 220 in the storm)", strikes is >= 150 and <= 320, $"{strikes} strikes, fronts {_world.WeatherFronts.Count}, " +
                                                                  $"camp hp {hpStorm} → {targetsC.Sum(u => u.IsAlive ? u.Hp : 0)}");

        _world.Season = 5; // volcanic for the meteor shower (QA only)
        GD.Print($"QA NOTE superweapons: season {season} → 5 for the meteor shower");
        await ForGameTime(() => _world.WeatherCharge(weather) >= SimWorld.WeatherFullCharge, 960, 48);
        _selection.Select([weather.Id]);
        await Frames(4);
        events = _events.Count;
        var targetsD = SpawnCamp(campB);
        var hpMeteor = targetsD.Sum(u => u.IsAlive ? u.Hp : 0);
        await WeatherThroughHud(weather, WeatherOrder.MeteorRain, campB);
        LookCell(campB.X, campB.Y, 40);
        await ForGameTime(() => _events.Skip(events).OfType<SuperMissileImpact>().Count() >= 40, 120, 2);
        await Frames(2);
        await Shot("lc_meteor");
        await ForGameTime(() => _world.WeatherFronts.Count == 0, 120, 4);
        var meteors = _events.Skip(events).OfType<SuperMissileImpact>().Count();
        Check("meteors fall on the camp (about 160 in the shower)", meteors is >= 100 and <= 260 && targetsD.Sum(u => u.IsAlive ? u.Hp : 0) < hpMeteor,
            $"{meteors} meteors, hp {hpMeteor} → {targetsD.Sum(u => u.IsAlive ? u.Hp : 0)}");
        _world.Season = season;
    }

    /// <summary>An enemy camp: a power plant, a research centre and a few tanks of the enemy owner.</summary>
    private List<Unit> SpawnCamp((int X, int Y) at)
    {
        var units = new List<Unit>();
        foreach (var (type, dx, dy) in new[] { ("EDBPP", -3, 0), ("UCSBPP", 3, 0) })
        {
            var blueprint = RulesAdapter.BuildingBlueprint(type, []);
            var site = FreeCells((at.X + dx, at.Y + dy), 1, 0).FirstOrDefault(c =>
                LevelLoader.FootprintCells(blueprint, c.X, c.Y, 128).All(f => _world.Nav.IsPassable(f.X, f.Y)));
            units.Add(_world.SpawnStructure(blueprint, QaEnemy, site, LevelLoader.SimHeading(128), RulesAdapter.ForBlueprint(blueprint),
                LevelLoader.FootprintCells(blueprint, site.X, site.Y, 128)));
        }

        foreach (var cell in FreeCells(at, 6, 2))
            units.Add(_world.SpawnUnit("EDUMT1", QaEnemy, FixVec2.CellCenter(cell.X, cell.Y), 0, RulesAdapter.ForBlueprint("EDUMT1")));
        return units;
    }

    /// <summary>
    /// A finished building of the local player at a free site near <paramref name="near"/>: one the game would let a player
    /// build on (Simulation.SimWorld.SiteProblem, the ground's level included), with passable ground beside it. A site that is
    /// only passable may lie on a slope, and next to a centre there no add-on fits: the game refuses an add-on whose level is
    /// more than SimWorld.SiteNeighbourLimit from its building's (Earth2150.exe 0x428630).
    /// </summary>
    private Unit? SpawnFinished(string type, (int X, int Y) near)
    {
        var blueprint = RulesAdapter.BuildingBlueprint(type, []);
        var stats = RulesAdapter.ForBlueprint(blueprint);
        var heading = LevelLoader.SimHeading(128);
        var site = FreeCells(near, 200, 0).FirstOrDefault(c =>
            _world.SiteProblem(stats, LevelLoader.FootprintCells(blueprint, c.X, c.Y, 128), heading, c) == null &&
            Enumerable.Range(-2, 5).All(d => _world.Nav.IsPassable(c.X + d, c.Y + 3) && _world.Nav.IsPassable(c.X + 3, c.Y + d)));
        if (site == default)
            return null;
        return _world.SpawnStructure(blueprint, _player, site, heading, stats, LevelLoader.FootprintCells(blueprint, site.X, site.Y, 128));
    }

    /// <summary>Selects the centre, takes its add-on command from the card and clicks the first touching site; returns the finished add-on.</summary>
    private async Task<Unit?> AddOnThroughHud(Unit master, string addOnType)
    {
        _selection.Select([master.Id]);
        Look(master, 22);
        await Frames(4);
        Check($"command card offers {addOnType}", _hud.AddOnMaster(_hud.Current, addOnType) == master, master.TypeId);
        _hud.BeginAddOn(addOnType);
        await Frames(1);
        var (px, py) = master.Position.Cell;
        (int X, int Y)? site = null;
        for (var r = 1; r <= 6 && site == null; r++)
        {
            for (var dy = -r; dy <= r && site == null; dy++)
            {
                for (var dx = -r; dx <= r && site == null; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                        continue;
                    _hud.Ghost.MoveTo(px + dx, py + dy);
                    if (_hud.Ghost.Valid)
                        site = (px + dx, py + dy);
                }
            }
        }

        if (site is not { } s)
        {
            await CancelMode();
            return null;
        }

        LookCell(s.X, s.Y, 20);
        await Frames(3);
        _hud.Ghost.MoveTo(s.X, s.Y);
        var events = _events.Count;
        await Click(CellScreen(s.X, s.Y));
        await Until(() => _events.Skip(events).OfType<ConstructionStarted>().Any(), 30);
        await CancelMode();
        var addOn = _events.Skip(events).OfType<ConstructionStarted>().Select(e => _world.Find(e.StructureId)).FirstOrDefault(u => u != null);
        if (addOn == null)
            return null;
        await FastForward(() => !addOn.UnderConstruction || !addOn.IsAlive, 120);
        return addOn.IsAlive ? addOn : null;
    }

    /// <summary>"Angreifen" on the selected centre and a click on the target cell.</summary>
    private async Task FireThroughHud(Unit centre, (int X, int Y) target)
    {
        _selection.Select([centre.Id]);
        await Frames(3);
        _hud.BeginSuperFire();
        await Frames(1);
        Check("super weapon target mode", _hud.Mode == HudMode.SuperFire, _hud.Mode.ToString());
        LookCell(target.X, target.Y, 26);
        await Frames(3);
        _orders.Clear();
        await Click(CellScreen(target.X, target.Y));
        await Frames(3);
    }

    /// <summary>
    /// FastForward until <paramref name="done"/> or until <paramref name="gameSeconds"/> of game time have passed, however many
    /// frames that takes (FastForward alone also stops at a frame cap sized for about 3 ticks a frame, which a high frame rate reaches first).
    /// Gives up once a whole batch of frames and at least <see cref="StandstillMs"/> have passed without a tick.
    /// </summary>
    private async Task<bool> ForGameTime(Func<bool> done, double gameSeconds, double scale)
    {
        var end = _world.Tick + (int)(gameSeconds * SimWorld.TicksPerSecond);
        var lastTickMs = Time.GetTicksMsec();
        while (!done() && _world.Tick < end)
        {
            var tick = _world.Tick;
            await FastForward(() => done() || _world.Tick >= end, (double)(end - _world.Tick) / SimWorld.TicksPerSecond, scale);
            if (_world.Tick != tick)
                lastTickMs = Time.GetTicksMsec();
            else if (Time.GetTicksMsec() - lastTickMs > StandstillMs)
                break; // paused: no use waiting on
        }

        return done();
    }

    /// <summary>Real time without a tick after which the game counts as paused. A tick takes 200 ms at the lowest game speed, many frames of a headless run.</summary>
    private const ulong StandstillMs = 2000;

    /// <summary>Whether a point lies in the target cell or a cell next to it (where a super missile aimed at the cell lands).</summary>
    private static bool Near(FixVec2 at, (int X, int Y) target)
    {
        var (x, y) = at.Cell;
        return Math.Max(Math.Abs(x - target.X), Math.Abs(y - target.Y)) <= 1;
    }

    /// <summary>
    /// Fast-forwards a silo's missile or a plasma blast through its climb and the hidden wait at the top to
    /// <paramref name="ticksIn"/> ticks into its dive (or until it is gone). Returns whether it reached the dive point; a missile
    /// without a ballistic path (a meteor, a missile of an older snapshot) returns at once, false.
    /// </summary>
    private async Task<bool> DiveOf(SuperMissile missile, int ticksIn = 0)
    {
        if (missile.Path is not { } path)
            return false;
        var at = path.ClimbTicks + path.WaitTicks + 1 + ticksIn;
        await ForGameTime(() => missile.Elapsed >= at || !_world.SuperMissiles.Contains(missile),
            (double)(at - missile.Elapsed) / SimWorld.TicksPerSecond + 5, 8);
        return missile.Elapsed >= at;
    }

    /// <summary>A weather order from the card and a click on the target cell.</summary>
    private async Task WeatherThroughHud(Unit centre, WeatherOrder order, (int X, int Y) target)
    {
        _selection.Select([centre.Id]);
        await Frames(3);
        _hud.BeginWeather(order);
        await Frames(1);
        Check($"weather mode for {order}", _hud.Mode == HudMode.Weather, _hud.Mode.ToString());
        LookCell(target.X, target.Y, 26);
        await Frames(3);
        _orders.Clear();
        await Click(CellScreen(target.X, target.Y));
        await Frames(3);
    }
}
