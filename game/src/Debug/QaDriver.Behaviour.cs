using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "behaviour" (Simulation SimWorld.Behaviour), played like a player: the state buttons under the command
/// card switch a tank to the Profi script and to "Feuerpause" (hit, it does not fire back until ordered to); H holds the
/// position (an enemy in sight but out of range is not chased, one in range is shot from where it stands); Strg+P and a
/// click make a tank patrol back and forth; Strg+G and a click on an own unit make another escort it on its way; "RZ: HP
/// 50%" makes a hit tank at half health drive away from the enemy; Shift+C, two right clicks, Shift+C, Shift+Z and
/// Shift+X record orders and play them back in a loop; Shift+right click appends an order; X and Strg+click fire at the
/// ground. Screenshots: behaviour_holdfire, _holdposition, _patrol, _escort, _retreat, _orders, _groundfire. Best with
/// --ai=off (the enemy units are spawned for a hostile player).
/// </summary>
public partial class QaDriver
{
    private async Task BehaviourScenario()
    {
        if (!await RequireGame())
            return;
        var tank = TankBlueprint(_hud.Faction);
        var enemyOwner = _world.Players.Select(p => p.Id).FirstOrDefault(p => p != _player && _world.AreHostile(_player, p), -1);
        var enemyFaction = _world.Units.FirstOrDefault(u => u.Owner == enemyOwner) is { } any ? UnitComposer.FactionOf(any.TypeId) : ParFaction.LC;
        var enemyType = TankBlueprint(enemyFaction);
        var lureType = UnarmedBlueprint(enemyFaction) ?? UnarmedBlueprint(_hud.Faction);
        if (tank == null || enemyOwner < 0 || enemyType == null || lureType == null)
        {
            Check("units for the behaviour checks", false, $"own {tank}, enemy {enemyOwner} {enemyType}, lure {lureType}");
            return;
        }

        var strip = Find<HudStanceStrip>(_hud);
        Check("state buttons under the command card", strip != null);
        if (strip == null)
            return;
        Unit Spawn(string type, int owner, (int X, int Y) cell) => _world.SpawnUnit(type, owner, FixVec2.CellCenter(cell.X, cell.Y), 0, RulesAdapter.ForBlueprint(type));
        // Two open, level rows near home (no cliff between the units): the fights on the first, the orders on the second.
        var home = Home().Cell;
        var row = OpenRow(home, 18);
        var row2 = OpenRow((row.X, row.Y + 7), 14);
        var guard = Spawn(tank, _player, row);
        var range = Math.Max(guard.Stats.MaxRange.FloorToInt(), 2);
        GD.Print($"QA NOTE behaviour: {tank} (range {range}, sight {guard.Stats.SightRadius}) against {enemyType}, rows at {row} and {row2}");

        // ---- 1. the Profi script and "Feuerpause" through the state buttons
        _selection.Select([guard.Id]);
        Look(guard, 16);
        await Frames(4);
        await ClickControl(strip.ButtonFor(StanceKind.Script));
        await Frames(3);
        Check("the script button switches to Gefechtseinheit (Profi)", _world.ScriptOf(guard) == UnitScript.Advanced, $"{_world.ScriptOf(guard)}, {OrderNames()}");
        await ClickControl(strip.ButtonFor(StanceKind.Fire));
        await ClickControl(strip.ButtonFor(StanceKind.Fire));
        await Frames(3);
        Check("two clicks: Feuerpause", guard.Behaviour.Fire == FireMode.HoldFire, guard.Behaviour.Fire.ToString());
        var shooter = Spawn(enemyType, enemyOwner, (row.X + Math.Min(range, 4), row.Y));
        _events.Clear();
        await FastForward(() => false, 6, 4);
        var hit = _events.OfType<UnitDamaged>().Any(d => d.UnitId == guard.Id);
        var fired = _events.OfType<WeaponFired>().Any(f => f.UnitId == guard.Id);
        Look(guard, 14);
        await Shot("holdfire");
        Check("Feuerpause: hit, but no shot back", hit && !fired, $"hit {hit}, fired {fired}");
        _orders.Clear();
        _events.Clear();
        await Click(ScreenOf(shooter), MouseButton.Right);
        await FastForward(() => _events.OfType<WeaponFired>().Any(f => f.UnitId == guard.Id), 8, 4);
        Check("an attack order makes it fire", _orders.OfType<AttackCommand>().Any() && _events.OfType<WeaponFired>().Any(f => f.UnitId == guard.Id), OrderNames());
        _world.ScriptKillUnit(shooter.Id);
        _world.ScriptSetHp(guard.Id, guard.Stats.MaxHp);
        await Frames(4);

        // ---- 2. H: hold position
        await ClickControl(strip.ButtonFor(StanceKind.Fire)); // Feuerpause → Feuer frei!
        _selection.Select([guard.Id]);
        await Frames(3);
        _orders.Clear();
        Key(InputBindings.PrimaryKey(KeyActions.HoldPosition));
        await Frames(4);
        Check("H holds the position", _orders.OfType<HoldPositionCommand>().Any() && guard.Behaviour.Movement == MovementMode.HoldPosition &&
                                     guard.Behaviour.Fire == FireMode.FireAtWill, $"{OrderNames()}, {guard.Behaviour.Movement}, {guard.Behaviour.Fire}");
        var stand = guard.Position.Cell;
        var lure = Spawn(lureType, enemyOwner, (row.X + Math.Min(range + 2, Math.Max(guard.Stats.SightRadius - 1, range + 1)), row.Y));
        await FastForward(() => false, 6, 4);
        Check("an enemy in sight but out of range is not chased", guard.Position.Cell == stand && lure.Hp == lure.Stats.MaxHp,
            $"at {guard.Position.Cell} from {stand}, lure {lure.Hp}/{lure.Stats.MaxHp} at {lure.Position.Cell}, seen {_world.IsVisibleTo(_player, lure)}");
        var (ix, iy) = (row.X + Math.Max(range - 2, 1), row.Y + 1);
        _events.Clear();
        _world.Issue(new MoveCommand(enemyOwner, [lure.Id], ix, iy));
        // Lasers heat their target instead of damaging the hull: count the shots.
        bool ShotAtLure() => _events.OfType<WeaponFired>().Any(f => f.UnitId == guard.Id && f.TargetId == lure.Id);
        await FastForward(ShotAtLure, 12, 4);
        Look(guard, 14);
        await Shot("holdposition");
        Check("in range it is shot from where the unit stands", ShotAtLure() && guard.Position.Cell == stand,
            $"lure {lure.Hp}/{lure.Stats.MaxHp} heat {lure.Temperature} at {lure.Position.Cell}, unit at {guard.Position.Cell}");
        _world.ScriptKillUnit(lure.Id);

        // ---- 3. Strg+P and a click: patrol
        var patroller = Spawn(tank, _player, row2);
        _selection.Select([patroller.Id]);
        Look(patroller, 22);
        await Frames(4);
        _orders.Clear();
        Key(InputBindings.PrimaryKey(KeyActions.Patrol), ctrl: true);
        await Frames(3);
        Check("Strg+P starts patrol targeting", _hud.Mode == HudMode.Patrol, _hud.Mode.ToString());
        var a = patroller.Position.Cell;
        (int X, int Y) b = (a.X + 8, a.Y);
        await Click(CellScreen(b.X, b.Y));
        await Frames(3);
        Check("a click orders the patrol", _orders.OfType<PatrolCommand>().Any() && patroller.Order == UnitOrder.Patrol, $"{OrderNames()}, {patroller.Order}");
        int atA = 0, atB = 0;
        var last = (-1, -1);
        var goalB = patroller.Behaviour.PatrolB;
        await FastForward(() =>
        {
            var here = patroller.Position.Cell;
            if (here != last)
            {
                if (here == a)
                    atA++;
                if (here == goalB)
                    atB++;
                last = here;
            }

            return atA >= 2 && atB >= 2;
        }, 90, 6);
        await Shot("patrol");
        Check("the patrol goes back and forth", atA >= 2 && atB >= 2 && patroller.Order == UnitOrder.Patrol, $"A {atA}, B {atB}, {patroller.Order}");

        // ---- 4. Strg+G and a click on an own unit: escort
        var convoy = Spawn(lureType, _player, (row2.X + 3, row2.Y + 2));
        var escort = Spawn(tank, _player, (row2.X + 1, row2.Y + 2));
        _selection.Select([escort.Id]);
        Look(convoy, 22);
        await Frames(4);
        _orders.Clear();
        Key(InputBindings.PrimaryKey(KeyActions.Escort), ctrl: true);
        await Frames(3);
        await Click(ScreenOf(convoy));
        await Frames(3);
        Check("Strg+G and a click order the escort", _orders.OfType<EscortCommand>().Any(e => e.TargetUnitId == convoy.Id) && escort.Order == UnitOrder.Escort,
            $"{OrderNames()}, {escort.Order}");
        var trip = FreeCellNear((convoy.Position.Cell.X + 14, convoy.Position.Cell.Y + 4), 3);
        _world.Issue(new MoveCommand(_player, [convoy.Id], trip.X, trip.Y));
        var widest = 0;
        await FastForward(() =>
        {
            if (_world.Tick % SimWorld.ScriptCycleTicks == 0 && convoy.IsMoving)
                widest = Math.Max(widest, SimWorld.ScriptDistance(escort.Position.Cell, convoy.Position.Cell));
            return !convoy.IsMoving && SimWorld.ScriptDistance(escort.Position.Cell, convoy.Position.Cell) <= 3;
        }, 60, 4);
        Look(convoy, 16);
        await Shot("escort");
        var near = SimWorld.ScriptDistance(escort.Position.Cell, convoy.Position.Cell);
        Check("the escort keeps next to the convoy on its way", near <= 3 && widest <= 6 && escort.Order == UnitOrder.Escort,
            $"apart {near} at the end, at most {widest} on the way, {escort.Order}");

        // ---- 6. order list: Shift+C, two right clicks, Shift+C, Shift+Z, Shift+X
        _selection.Select([patroller.Id]);
        Look(patroller, 22);
        await Frames(4);
        Key(GameHud.StopKey);
        await Frames(3);
        var p1 = FreeCellNear((patroller.Position.Cell.X + 6, patroller.Position.Cell.Y), 2);
        var p2 = patroller.Position.Cell;
        _orders.Clear();
        Key(InputBindings.PrimaryKey(KeyActions.RecordOrders), shift: true);
        await Frames(3);
        Check("Shift+C starts the recording", _selection.RecordingOrders && strip.RecordButton.Highlight, OrderNames());
        await Click(CellScreen(p1.X, p1.Y), MouseButton.Right);
        await Click(CellScreen(p2.X, p2.Y), MouseButton.Right);
        await FastForward(() => false, 2, 2);
        Check("orders while recording are recorded, not carried out",
            patroller.Behaviour.RecordedOrders.Count == 2 && patroller.Order == UnitOrder.Idle && _orders.OfType<MoveCommand>().All(m => m.Queue == OrderQueue.Record),
            $"recorded {patroller.Behaviour.RecordedOrders.Count}, {patroller.Order}");
        Key(InputBindings.PrimaryKey(KeyActions.RecordOrders), shift: true);
        Key(InputBindings.PrimaryKey(KeyActions.RepeatOrders), shift: true);
        await Frames(3);
        Check("Shift+C ends it, Shift+Z repeats", !_selection.RecordingOrders && patroller.Behaviour.Repeat, $"recording {_selection.RecordingOrders}, repeat {patroller.Behaviour.Repeat}");
        Key(InputBindings.PrimaryKey(KeyActions.ExecuteOrders), shift: true);
        await Frames(3);
        var trips = 0;
        var away = false;
        await FastForward(() =>
        {
            var at1 = SimWorld.ScriptDistance(patroller.Position.Cell, p1) <= 1;
            if (at1 && !away)
            {
                trips++;
                away = true;
            }
            else if (!at1 && SimWorld.ScriptDistance(patroller.Position.Cell, p2) <= 1)
            {
                away = false;
            }

            return trips >= 3;
        }, 90, 6);
        await Shot("orders");
        Check("Shift+X plays the recording back, again and again", _orders.OfType<ExecuteOrdersCommand>().Any() && trips >= 3, $"{trips} trips, {OrderNames()}");

        // Shift+right click: at the end of the list.
        Key(GameHud.StopKey);
        await Frames(3);
        _orders.Clear();
        await Click(CellScreen(p1.X, p1.Y), MouseButton.Right);
        await Click(CellScreen(p2.X, p2.Y), MouseButton.Right, shift: true);
        await Frames(3);
        Check("Shift+right click appends the order", _orders.OfType<MoveCommand>().Count(m => m.Queue == OrderQueue.Append) == 1 &&
                                                     patroller.Behaviour.QueuedOrders.Count == 1, $"{OrderNames()}, queued {patroller.Behaviour.QueuedOrders.Count}");

        // ---- 7. X and Strg+click: fire at the ground
        _selection.Select([escort.Id]);
        Look(escort, 18);
        await Frames(4);
        Key(GameHud.AttackKey);
        await Frames(3);
        var spot = FreeCellNear((escort.Position.Cell.X + Math.Max(range - 1, 1), escort.Position.Cell.Y), 1);
        _orders.Clear();
        _events.Clear();
        await Click(CellScreen(spot.X, spot.Y), ctrl: true);
        await FastForward(() => _events.OfType<WeaponFired>().Count(f => f.UnitId == escort.Id && f.TargetId == 0) >= 2, 12, 4);
        await Shot("groundfire");
        Check("Strg+click in attack mode fires at the ground", _orders.OfType<FireAtPointCommand>().Any() && escort.Order == UnitOrder.FireAtPoint &&
                                                             _events.OfType<WeaponFired>().Count(f => f.UnitId == escort.Id && f.TargetId == 0) >= 2,
            $"{OrderNames()}, {escort.Order}, shots {_events.OfType<WeaponFired>().Count(f => f.UnitId == escort.Id)}");
        Key(GameHud.StopKey);
        await Frames(3);

        // The units of the other checks would shoot the attacker first: gone.
        foreach (var other in new[] { patroller, convoy, escort })
            _world.ScriptKillUnit(other.Id);
        await Frames(3);

        // ---- 8. "RZ: HP 50%": hit at half health, the unit drives away
        _selection.Select([guard.Id]);
        await Frames(3);
        await ClickControl(strip.ButtonFor(StanceKind.Retreat));
        await ClickControl(strip.ButtonFor(StanceKind.Retreat));
        await ClickControl(strip.ButtonFor(StanceKind.Movement)); // Feste Position → Feind folgen
        await ClickControl(strip.ButtonFor(StanceKind.Fire));
        await ClickControl(strip.ButtonFor(StanceKind.Fire)); // Feuerpause: the enemy's hits are not cut short
        await Frames(3);
        Check("two clicks: RZ: HP 50%", guard.Behaviour.Retreat == RetreatMode.Hp50 && guard.Behaviour.Fire == FireMode.HoldFire,
            $"{guard.Behaviour.Retreat}, {guard.Behaviour.Fire}");
        _world.ScriptSetHp(guard.Id, guard.Stats.MaxHp / 2);
        var post = guard.Position;
        var attackerCell = (guard.Position.Cell.X + Math.Min(range, 4), guard.Position.Cell.Y);
        var attacker = Spawn(enemyType, enemyOwner, attackerCell);
        var from = FixVec2.CellCenter(attackerCell.Item1, attackerCell.Item2);
        var before = (from - guard.Position).Length.ToFloat();
        var retreated = await FastForward(() => guard.Order == UnitOrder.Retreat, 10, 2);
        await FastForward(() => (from - guard.Position).Length.ToFloat() > before + 6 || !guard.IsAlive, 20, 4);
        Look(guard, 18);
        await Shot("retreat");
        var after = guard.IsAlive ? (from - guard.Position).Length.ToFloat() : 0;
        Check("hit at half health it retreats from the enemy", retreated && after > before + 3,
            $"retreat {retreated}, from the enemy's start {before:0.0} → {after:0.0} cells, moved {(guard.Position - post).Length.ToFloat():0.0}");
        _world.ScriptKillUnit(attacker.Id);

        // Strg+H: the order "Rückzug" (Profi only).
        _selection.Select([guard.Id]);
        await Frames(3);
        _orders.Clear();
        Key(InputBindings.PrimaryKey(KeyActions.Retreat), ctrl: true);
        await Frames(3);
        Check("Strg+H orders the retreat", _orders.OfType<RetreatCommand>().Any(), OrderNames());
    }

    /// <summary>A faction's ground tank with a direct-fire weapon that needs no supply (no minelayer, no artillery), or null.</summary>
    private static string? TankBlueprint(ParFaction faction) =>
        CombatBlueprints(faction).FirstOrDefault(b => RulesAdapter.ForBlueprint(b) is { Sapper: null, Movement: Simulation.Navigation.MovementClass.Ground } s &&
                                                      s.Weapons[0] is { AmmoType: not (SimWorld.ArtilleryAmmoType or 14), NeedsSupply: false })
        ?? CombatBlueprints(faction).FirstOrDefault(b => RulesAdapter.ForBlueprint(b).Sapper == null);

    /// <summary>
    /// A free cell near <paramref name="center"/> from which a straight row of <paramref name="length"/> cells runs east,
    /// with the rows on either side, all passable, free and within half a cell of its height (QA placement on level ground).
    /// </summary>
    private (int X, int Y) OpenRow((int X, int Y) center, int length)
    {
        var nav = _world.Nav;
        var taken = _world.Units.Where(u => u.Layer == SimWorld.SurfaceLayer).SelectMany(u => u.Footprint.Count > 0 ? u.Footprint : [u.Position.Cell]).ToHashSet();
        for (var r = 3; r < 70; r++)
        {
            foreach (var (x, y) in Ring(center, r))
            {
                var h0 = _world.SurfaceHeight(FixVec2.CellCenter(x, y)).Raw;
                var ok = true;
                for (var dx = 0; dx <= length && ok; dx++)
                {
                    for (var dy = -2; dy <= 2 && ok; dy++)
                    {
                        int cx = x + dx, cy = y + dy;
                        ok = nav.IsPassable(cx, cy, Simulation.Navigation.MovementClass.Ground) && !taken.Contains((cx, cy)) &&
                             Math.Abs(_world.SurfaceHeight(FixVec2.CellCenter(cx, cy)).Raw - h0) < Fix.Half.Raw;
                    }
                }

                if (ok)
                    return (x, y);
            }
        }

        return FreeCellNear(center, 4);
    }

    /// <summary>A faction's unarmed ground vehicle (builder, harvester), or null.</summary>
    private static string? UnarmedBlueprint(ParFaction faction)
    {
        var prefix = faction switch { ParFaction.UCS => "UCSU", ParFaction.LC => "LCU", _ => "EDU" };
        return GameAssets.Loadouts.Where(e => e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(UnitComposer.Blueprint).Distinct()
            .FirstOrDefault(b => RulesAdapter.ForBlueprint(b) is { Movement: Simulation.Navigation.MovementClass.Ground, Weapons.Count: 0, TransportCapacity: 0, Structure: null });
    }
}
