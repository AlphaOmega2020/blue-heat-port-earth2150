using Earth2150.Controls;
using Earth2150.Mission;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "escortmission" (start with --level=!251): ED 251's convoy (the four vehicles the script picks up at
/// markers 0-3) drives from marker to marker towards the base while the UCS attack it. The player selects every armed
/// unit, presses Strg+G and clicks the leading vehicle; nothing else is ordered. The goal "escort the convoy" must be
/// reached with all four alive (the mission is lost when one of them dies). Screenshots: escortmission_start,
/// escortmission_way, escortmission_arrived.
/// </summary>
public partial class QaDriver
{
    private async Task EscortMissionScenario()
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
        var convoy = Enumerable.Range(0, 4).Select(i => runtime.Mission.Markers.FirstOrDefault(m => m.Id == i))
            .Select(m => m == null ? null : _world.Units.FirstOrDefault(u => u.IsAlive && !u.IsStructure && u.Position.Cell == (m.X, m.Y)))
            .OfType<Unit>().ToList();
        Check("the convoy waits at markers 0-3", convoy.Count == 4 && convoy.All(u => u.Owner != _player), string.Join(", ", convoy.Select(u => $"{u.TypeId} P{u.Owner}")));
        if (convoy.Count == 0)
            return;
        var guards = _world.Units.Where(u => u.IsAlive && u.Owner == _player && SimWorld.HasCombatScript(u)).Select(u => u.Id).ToList();
        GD.Print($"QA NOTE escortmission: hostile {_player}->{convoy[0].Owner} {_world.AreHostile(_player, convoy[0].Owner)}, back {_world.AreHostile(convoy[0].Owner, _player)}, tick {_world.Tick}");
        _selection.Select(guards);
        Look(convoy[0], 30);
        await Frames(5);
        _orders.Clear();
        Key(InputBindings.PrimaryKey(KeyActions.Escort), ctrl: true);
        await Frames(3);
        await Click(ScreenOf(convoy[0]));
        await Frames(3);
        Check("Strg+G and a click on the leading vehicle: the escort", _orders.OfType<EscortCommand>().Any(e => e.TargetUnitId == convoy[0].Id) &&
                                                                        guards.All(id => _world.Find(id)?.Order == UnitOrder.Escort), $"{guards.Count} units, {OrderNames()}");
        await Shot("start");

        // On its way: count the escorts' fights and the enemies they destroy.
        var killed = 0;
        var fighting = 0;
        var started = _world.Tick;
        var midway = false;
        bool Done() => runtime.Goals.FirstOrDefault(g => g.Id == 0)?.State == GoalState.Achieved || runtime.Ended || convoy.Any(u => !u.IsAlive);
        var reached = await FastForward(() =>
        {
            foreach (var e in _events.OfType<UnitDestroyed>())
            {
                if (e.KillerId != 0 && guards.Contains(e.KillerId))
                    killed++;
                if (convoy.Any(u => u.Id == e.UnitId))
                    GD.Print($"QA NOTE escortmission: convoy vehicle {e.TypeId} lost at {e.At.Cell} at {_world.Tick / SimWorld.TicksPerSecond} s, " +
                             $"killer #{e.KillerId} {_world.Find(e.KillerId)?.TypeId} P{_world.Find(e.KillerId)?.Owner}");
            }

            foreach (var d in _events.OfType<UnitDamaged>().Where(d => convoy.Any(u => u.Id == d.UnitId)))
            {
                var by = _world.Find(convoy.First(u => u.Id == d.UnitId).LastAttackerId);
                GD.Print($"QA NOTE escortmission: convoy hit at {_world.Tick} by {by?.TypeId} P{by?.Owner} ({d.WeaponId}, {d.Amount}), hostile {(by == null ? false : _world.AreHostile(by.Owner, convoy[0].Owner))}");
            }

            _events.Clear();
            fighting += guards.Count(id => _world.Find(id) is { Order: UnitOrder.Attack, Behaviour.Engagement: Engagement.Escort });
            if (!midway && _world.Tick - started > 3 * 60 * SimWorld.TicksPerSecond)
            {
                midway = true;
                Look(convoy[0], 30);
            }

            return Done();
        }, 25 * 60, 16);
        Look(convoy[0], 30);
        await Shot("arrived");
        var alive = guards.Count(id => _world.Find(id) is { IsAlive: true });
        var time = (_world.Tick - started) / SimWorld.TicksPerSecond;
        Check("the escorted convoy reaches the base: goal achieved, all four alive",
            reached && runtime.Goals.First(g => g.Id == 0).State == GoalState.Achieved && convoy.All(u => u.IsAlive),
            $"after {time / 60}:{time % 60:00}, convoy {convoy.Count(u => u.IsAlive)}/4, escorts {alive}/{guards.Count}, enemies destroyed by them {killed}, " +
            $"unit-frames fighting {fighting}, ended {runtime.Ended}");
    }
}
