using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "artefacts" (start with <c>--level=!214 --ai=off</c>, or any level with bonus artefacts): the level's
/// artefacts are simulated and shown (ArtefactPresenter), a vehicle of the player drives onto the nearest one (on its
/// layer if there is one, else into the tunnels through an entrance) and picks it up within the 11-tick check (effect applied, the model flashes away, the HUD line);
/// the artefacts shown follow the player watched, as in a replay (QaDriver.WatchedPlayer.cs); shots: artefacts_before, artefacts_taken.
/// </summary>
public partial class QaDriver
{
    private async Task ArtefactsScenario()
    {
        if (!await RequireGame())
            return;
        var bonus = _world.Artefacts.Where(a => (a.Stats.Effects & ArtefactEffects.Special) == 0).ToList();
        Check("level artefacts simulated", bonus.Count > 0, $"{bonus.Count} bonus, {_world.Artefacts.Count} in all");
        var presenter = _view.GetNodeOrNull<ArtefactPresenter>("Artefacts");
        await Frames(5);
        Check("artefacts presented", presenter != null && presenter.Count == _world.Artefacts.Count, $"{presenter?.Count} of {_world.Artefacts.Count}");
        if (presenter != null && bonus.Count > 0)
            await WithFog(() => ArtefactsOfThePlayerWatched(bonus[0].Type, presenter));
        var units = _world.Units.Where(u => u.IsAlive && u.Owner == _player && !u.IsStructure && !u.IsAircraft && u.Speed > Fix.Zero)
            .OrderBy(u => u.Id).ToList();
        // Nearest first, the units' own layer before the other (!214's artefacts all lie in the tunnels).
        var target = bonus.Where(_ => units.Count > 0)
            .OrderBy(a => units.Any(u => u.Layer == a.Layer) ? 0 : 1)
            .ThenBy(a => units.Min(u => Math.Abs(u.Position.Cell.X - a.X) + Math.Abs(u.Position.Cell.Y - a.Y))).FirstOrDefault();
        if (target == null)
        {
            Check("an artefact the player can reach", false, $"{units.Count} units");
            return;
        }

        var unit = units.OrderBy(u => u.Layer == target.Layer ? 0 : 1).ThenBy(u => Math.Abs(u.Position.Cell.X - target.X) + Math.Abs(u.Position.Cell.Y - target.Y)).First();
        // Make sure the artefact has something to do: hit points for repair, empty magazines for ammunition and energy.
        if ((target.Stats.Effects & ArtefactEffects.RegenerateHp) != 0)
            _world.ScriptDamageUnit(unit.Id, Math.Max(unit.Stats.MaxHp / 3, 1));
        if ((target.Stats.Effects & (ArtefactEffects.RegenerateExternalAmmo | ArtefactEffects.RegenerateEnergyAmmo)) != 0)
            _world.ScriptSetAmmo(unit.Id, 0);
        var money = _world.Player(_player).Money;
        GD.Print($"QA NOTE artefacts: {unit.TypeId} #{unit.Id} at {unit.Position.Cell} layer {unit.Layer} goes for {target.Type} at ({target.X}, {target.Y}) layer {target.Layer}, {target.Stats}");
        _camera.LookAtPoint(new Vector3(target.X + 0.5f, 0, target.Y + 0.5f), 18, instant: true);
        LayerView.Active?.RequestLayer(target.Layer);
        await Frames(20);
        await Shot("before");

        var taken = new List<ArtefactTaken>();
        void Collect(IReadOnlyList<SimEvent> events) => taken.AddRange(events.OfType<ArtefactTaken>().Where(e => e.ArtefactId == target.Id));
        _view.TickEvents += Collect;
        Engine.TimeScale = 8;
        _world.Issue(new MoveCommand(_player, [unit.Id], target.X, target.Y, target.Layer));
        var ok = await Until(() => taken.Count > 0, 150 * 60);
        Engine.TimeScale = 1;
        _view.TickEvents -= Collect;
        Check("a vehicle on the cell picks the artefact up", ok, ok ? $"{taken[0].Type} by {taken[0].UnitId} at tick {taken[0].Tick}" : $"unit at {unit.Position.Cell}");
        if (!ok)
            return;
        Check("taken artefact left the world", _world.FindArtefact(target.Id) == null || !taken[0].Removed);
        if ((target.Stats.Effects & ArtefactEffects.GiveMoney) != 0)
            Check("credits added", _world.Player(_player).Money >= money + target.Stats.Param, $"{money} -> {_world.Player(_player).Money}");
        if ((target.Stats.Effects & ArtefactEffects.RegenerateHp) != 0)
            Check("full repair", unit.Hp == unit.Stats.MaxHp, $"{unit.Hp}/{unit.Stats.MaxHp}");
        if (target.Stats.RespawnTime > 0)
            Check("respawn scheduled", _world.PendingArtefactRespawns > 0);
        await Frames(10);
        await Shot("taken");
    }
}
