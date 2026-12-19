using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.Simulation.Vision;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>The remembered tower's part of QA scenario "fog": no recoil of a shot out of sight (QaDriver.FogMemory.cs and QaDriver.FogUntold.cs hold the rest).</summary>
public partial class QaDriver
{
    /// <summary>
    /// Fog: an enemy tower shoots at a third player's vehicle. In sight its gun recoils; remembered out of sight the model does not
    /// move with its shots; when sight of it begins in the very tick of a shot, so that its view still counts as remembered while the
    /// tick's events are handled (<see cref="UnitView.FogFrozen"/>), the gun recoils. That tick is foretold from the gun's steady pace.
    /// </summary>
    private async Task RecoilOutOfSight(Unit near)
    {
        var owner = near.Owner;
        // Neither its shots nor its sight may show the tower to the local player.
        var third = Enumerable.Range(0, VisionGrid.MaxPlayers)
            .FirstOrDefault(p => p != _player && _world.AreHostile(owner, p) && !_world.SharesVision(p, _player) && !_world.SharesVision(owner, _player), -1);
        var tower = third < 0 ? null : EnemyTower(near.Position.Cell, owner);
        if (tower == null)
        {
            Check("an enemy tower and a third player's vehicle for it to shoot at", false, $"third player {third}");
            return;
        }

        var (x, y) = tower.Position.Cell;
        void Show() => _world.ScriptShowArea(1 << _player, x, y, 0, ticks: 600 * SimWorld.TicksPerSecond);
        void Hide() => _world.ScriptHideArea(1 << _player, x, y);
        var hiddenBefore = !_world.IsVisibleTo(_player, tower);
        var stopAt = _view.StopAtTick;
        Unit? target = null;
        // Every shot with what the player saw of the tower at the end of its tick, before the view handles it.
        var shots = new List<(int Tick, bool InSight, bool Remembered)>();
        UnitView? watched = null; // set before Collect is subscribed
        void Collect(IReadOnlyList<SimEvent> events)
        {
            foreach (var e in events)
            {
                if (e is WeaponFired fired && fired.UnitId == tower.Id)
                    shots.Add((fired.Tick, _world.IsVisibleTo(_player, tower), watched?.FogFrozen ?? false));
            }
        }

        // From here on the tower, the sight given to the player and the target are taken away again on every way out, so that a
        // scenario run after this one in the same process (--qa=fog,night) does not find them.
        try
        {
            Show();
            Look(tower, 16);
            await FastForward(() => _view.ViewOf(tower.Id) is { Seen: true, Visible: true }, 5);
            var view = _view.ViewOf(tower.Id);
            var gun = view?.Model is { } built ? All<MeshAnimation>(built).FirstOrDefault(a => a != MeshAnimation.Find(built) && a.HasTracks(AnimationC)) : null;
            if (view?.Model is not { } model || gun == null)
            {
                Check("an enemy tower whose gun recoils", false, tower.TypeId);
                return;
            }

            watched = view;
            _view.TickEvents += Collect;
            var chassis = EnemyChassis(_hud.Faction);
            var (tx, ty) = FreeCellNear((x, y + 4), 1);
            var shotAt = _world.SpawnUnit(chassis, third, FixVec2.CellCenter(tx, ty), 0, RulesAdapter.ForBlueprint(chassis));
            target = shotAt;
            // One frame with the target kept alive; whether the gun is in its recoil.
            async Task<bool> Recoils()
            {
                _world.ScriptSetHp(shotAt.Id, shotAt.MaxHp);
                _world.ScriptSetHp(tower.Id, tower.MaxHp);
                await Frames(1);
                return gun.IsPlaying(AnimationC);
            }

            var recoiled = false;
            for (var i = 0; i < 3000 && !recoiled; i++)
                recoiled = await Recoils();
            Check("an enemy tower in sight recoils as it fires", hiddenBefore && recoiled && shots is [{ InSight: true }, ..],
                $"{tower.TypeId} at {tower.Position.Cell} of player {owner}, target of player {third} at {shotAt.Position.Cell}, {shots.Count} shots, powered {tower.HasPower}");
            if (!recoiled)
                return;

            Hide();
            await Until(() => view.FogFrozen && !gun.IsPlaying(AnimationC), 3000);
            var pose = PoseOf(model);
            shots.Clear();
            int played = 0, moved = 0, shown = 0, frames = 0;
            for (; frames < 6000 && shots.Count < 3; frames++)
            {
                played += await Recoils() ? 1 : 0;
                moved += PoseOf(model).SequenceEqual(pose) ? 0 : 1;
                shown += view is { Visible: true, FogFrozen: true } ? 1 : 0;
            }

            Check("a remembered tower plays no recoil of its shots out of sight",
                shots.Count >= 3 && shots.All(s => s is { InSight: false, Remembered: true }) && shown == frames && played == 0 && moved == 0,
                $"{shots.Count} shots, {shots.Count(s => s.InSight)} in sight; of {frames} frames {shown} shown as remembered, {played} with a recoil, {moved} with another pose");

            // Sight begins in the tick of a shot. The world waits before that tick; a shot that does not come as foretold is tried again.
            var (caught, plays, tries) = (false, false, 0);
            while (!caught && tries < 5 && shots.Count >= 2)
            {
                tries++;
                var due = 2 * shots[^1].Tick - shots[^2].Tick;
                _view.StopAtTick = due;
                for (var i = 0; i < 3000 && _world.Tick < due; i++)
                    await Recoils();
                var remembered = view.FogFrozen;
                Show();
                _view.StopAtTick = due + 1;
                for (var i = 0; i < 600 && _world.Tick <= due; i++)
                    await Recoils();
                plays = gun.IsPlaying(AnimationC);
                caught = remembered && shots[^1] is { InSight: true, Remembered: true } last && last.Tick == due;
                _view.StopAtTick = stopAt;
                if (caught)
                    break;
                Hide();
                shots.Clear();
                for (var i = 0; i < 6000 && shots.Count < 2; i++)
                    await Recoils();
            }

            for (var i = 0; i < 60 && plays && PoseOf(model).SequenceEqual(pose); i++)
                await Recoils();
            Check("a tower that comes into sight in the tick of its shot recoils", caught && plays && !PoseOf(model).SequenceEqual(pose),
                $"shot in the tick sight began {caught} after {tries} tries, recoil {plays}");
        }
        finally
        {
            _view.TickEvents -= Collect;
            _view.StopAtTick = stopAt;
            // In sight of the player, so that the removed tower's view goes and is not kept as a ghost; the sight ends after it.
            Show();
            await FastForward(() => _world.IsVisibleTo(_player, tower), 5);
            if (target != null)
                _world.ScriptRemoveUnit(target.Id);
            _world.ScriptRemoveUnit(tower.Id);
            await FastForward(() => _view.ViewOf(tower.Id) == null, 5);
            Hide();
        }
    }

    /// <summary>An ED tower of <paramref name="owner"/> with its built-in gun on a free site near a cell, with room for a target four cells from it.</summary>
    private Unit? EnemyTower((int X, int Y) near, int owner)
    {
        var blueprint = RulesAdapter.BuildingBlueprint("EDBST", []);
        var stats = RulesAdapter.ForBlueprint(blueprint);
        if (stats.Weapons.Count == 0)
            return null;
        var site = FreeCells((near.X + 6, near.Y + 6), 200, 0).FirstOrDefault(c => !_world.IsCellVisible(_player, c.X, c.Y) &&
            LevelLoader.FootprintCells(blueprint, c.X, c.Y, 128).All(f => _world.Nav.IsPassable(f.X, f.Y)) &&
            Enumerable.Range(2, 4).All(d => _world.Nav.IsPassable(c.X, c.Y + d)), (X: -1, Y: -1));
        return site.X < 0 ? null
            : _world.SpawnStructure(blueprint, owner, site, LevelLoader.SimHeading(128), stats, LevelLoader.FootprintCells(blueprint, site.X, site.Y, 128));
    }
}
