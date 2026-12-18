using Earth2150.Campaigns;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// The shown movement in frames that run several ticks (a slow PC at 250 %, a replay at 8x), part of QA scenario "clock" and, for
/// the home base next to a mission, of "campaign": a driving unit's position, heading and turret stand between the state before
/// the last tick of the frame and the state after it, by <see cref="SimulationView.Alpha"/>, however many ticks the frame ran;
/// units set down elsewhere by an earlier tick of the frame stand there at once and do not walk. Frames are slowed by a wait.
/// </summary>
public partial class QaDriver
{
    /// <summary>The part of a unit's state its view interpolates, in the view's terms (cells, Godot radians).</summary>
    private readonly record struct UnitPose(Vector2 Position, float Yaw, float TurretYaw);

    private static UnitPose SimPoseOf(Unit unit) => new(
        new Vector2(unit.Position.X.ToFloat(), unit.Position.Y.ToFloat()),
        -BinaryAngle.ToRadians(unit.Heading),
        unit.Weapons.Count > 0 ? -BinaryAngle.ToRadians(unit.Weapons[0].TurretYaw) : 0f);

    /// <summary>How far a view was off the pose between the last two states, over the frames of several ticks it was followed in.</summary>
    private sealed class ShownMovement
    {
        public int Frames, Driving, Turning, Aiming, MostTicks;

        /// <summary>The largest differences: cells, radians, radians, and ticks shown too late (along the last tick's movement).</summary>
        public float Cells, Yaw, TurretYaw, Ticks;

        public bool InStep => Cells < 0.01f && Yaw < 0.01f && TurretYaw < 0.01f && Math.Abs(Ticks) < 0.1f;

        /// <summary>Seen often enough to judge: driving, turning and, with a target to follow, turning its turret.</summary>
        public bool Seen(bool aims) => Driving >= 20 && Turning >= 4 && (!aims || Aiming >= 4);

        public override string ToString() =>
            $"{Frames} frames of up to {MostTicks} ticks ({Driving} driving, {Turning} turning, {Aiming} with the turret turning); at most {Ticks:0.00} ticks late, " +
            $"{Cells:0.000} cells, heading {Mathf.RadToDeg(Yaw):0.0}°, turret {Mathf.RadToDeg(TurretYaw):0.0}° off";
    }

    /// <summary>
    /// Follows a unit's view, each frame slowed by <paramref name="delay"/> ms, until it was seen driving, turning and (<paramref name="aims"/>)
    /// turning its turret often enough, and compares what it shows after every frame of at least 3 ticks with the states before and
    /// after the frame's last tick.
    /// </summary>
    private async Task<ShownMovement> FollowMovement(SimulationView view, Unit unit, int delay, bool aims, Action everyFrame)
    {
        var run = new ShownMovement();
        var before = SimPoseOf(unit);
        void Store(SimWorld world) => before = SimPoseOf(unit);
        view.PreTick += Store;
        try
        {
            var tick = view.World.Tick;
            for (var i = 0; i < 400 && unit.IsAlive && !run.Seen(aims); i++)
            {
                everyFrame();
                OS.DelayMsec(delay); // the next frame steps several ticks
                await Frames(1);
                var ticks = view.World.Tick - tick;
                tick = view.World.Tick;
                if (ticks < 3 || view.ViewOf(unit.Id) is not { Model: { } model } shown)
                    continue;
                var after = SimPoseOf(unit);
                var alpha = view.Alpha;
                run.Frames++;
                run.MostTicks = Math.Max(run.MostTicks, ticks);

                var position = new Vector2(shown.Position.X, shown.Position.Z);
                run.Cells = Math.Max(run.Cells, position.DistanceTo(before.Position.Lerp(after.Position, alpha)));
                var step = after.Position - before.Position;
                if (step.Length() > 0.02f)
                {
                    run.Driving++;
                    var late = (after.Position - position).Dot(step) / step.LengthSquared() - (1f - alpha);
                    if (Math.Abs(late) > Math.Abs(run.Ticks))
                        run.Ticks = late;
                }

                if (after.Yaw != before.Yaw)
                    run.Turning++;
                run.Yaw = Math.Max(run.Yaw, Math.Abs(Mathf.AngleDifference(shown.Rotation.Y, Mathf.LerpAngle(before.Yaw, after.Yaw, alpha))));
                if (unit.Weapons.Count == 0 || model.GetNodeOrNull<Node3D>($"Turret{unit.Weapons[0].Stats.Slot + 1}") is not { } turret)
                    continue;
                if (after.TurretYaw != before.TurretYaw)
                    run.Aiming++;
                var mount = turret.HasMeta(UnitComposer.BaseYawMeta) ? (float)turret.GetMeta(UnitComposer.BaseYawMeta) : 0f;
                run.TurretYaw = Math.Max(run.TurretYaw,
                    Math.Abs(Mathf.AngleDifference(turret.Rotation.Y, mount + Mathf.LerpAngle(before.TurretYaw, after.TurretYaw, alpha))));
            }
        }
        finally
        {
            view.PreTick -= Store;
        }

        return run;
    }

    /// <summary>
    /// Keeps a unit driving round a block of 4 by 3 cells from <paramref name="corner"/>: it turns every few cells, so the last
    /// tick of a frame often turns it.
    /// </summary>
    private static void DriveRound(SimWorld world, Unit unit, (int X, int Y) corner)
    {
        if (unit.IsMoving || unit.StepActive)
            return;
        var queue = OrderQueue.Now;
        foreach (var (dx, dy) in new[] { (3, 0), (3, 2), (0, 2), (0, 0) })
        {
            world.Issue(new MoveCommand(unit.Owner, [unit.Id], corner.X + dx, corner.Y + dy, Queue: queue));
            queue = OrderQueue.Append;
        }
    }

    private async Task ClockMovement(GameClock clock)
    {
        await ClockDriving(clock);
        await ClockSetApart(clock);
    }

    /// <summary>A tank drives round an enemy its turret follows, at 250 % and at the replays' 8x, in frames of 100 ms.</summary>
    private async Task ClockDriving(GameClock clock)
    {
        const string blueprint = "EDUST1 # EDWCA1";
        var enemy = _world.Units.Where(u => u.IsAlive && u.Owner != SimWorld.NeutralOwner && _world.AreHostile(_player, u.Owner)).Select(u => u.Owner).OrderBy(p => p).FirstOrDefault(-1);
        var (x, y) = OpenRow(Home().Cell, 4); // two rows on either side are free as well
        var corner = (X: x, Y: y - 1);
        var tank = await SpawnInView(blueprint, corner);
        Unit? target = null;
        if (enemy >= 0)
        {
            target = _world.SpawnUnit(EnemyChassis(_hud.Faction), enemy, FixVec2.CellCenter(x + 1, y), 0, RulesAdapter.ForBlueprint(EnemyChassis(_hud.Faction)));
            _world.Issue(new HoldPositionCommand(enemy, [target.Id]));
        }

        void Drive()
        {
            _world.ScriptSetHp(tank.Id, tank.MaxHp);
            if (target != null)
                _world.ScriptSetHp(target.Id, target.MaxHp);
            Look(tank, 16);
            DriveRound(_world, tank, corner);
        }

        foreach (var (scale, name) in new[] { (GameSpeed.MaxRate / (double)GameSpeed.DefaultRate, "250 %"), (8.0, "8x") })
        {
            clock.SetRate(GameSpeed.MaxRate);
            _view.TimeScale = scale; // the replays' speeds lie outside the clock's range; it leaves the scale alone until the next SetRate
            var run = await FollowMovement(_view, tank, 100, aims: true, Drive);
            Check($"a driving tank, its heading and its turret between the last two ticks in frames of several ticks at {name}",
                run.InStep && run.Seen(aims: true), run.ToString());
        }

        clock.SetRate(GameSpeed.DefaultRate);
        if (target != null)
            _world.ScriptRemoveUnit(target.Id);
        _world.ScriptRemoveUnit(tank.Id);
    }

    /// <summary>
    /// Walkers spawned into one cell on the pause: the first tick sets them apart, the farthest more than three cells away, and
    /// the same frame runs several ticks more. They stand at their new places at once and their legs stay at rest: the way
    /// there was no movement, though the frame's last tick did not move them any more. The frames after it are short: the speed
    /// such a way would leave fades within half a second.
    /// </summary>
    private async Task ClockSetApart(GameClock clock)
    {
        const string blueprint = "UCSUML1 # UCSWSSP1";
        var cell = FreeCellNear(Home().Cell, 8);
        clock.SetRate(GameSpeed.MaxRate);
        clock.TogglePause();
        await Frames(2);
        var stats = RulesAdapter.ForBlueprint(blueprint);
        var crowd = Enumerable.Range(0, 70).Select(_ => _world.SpawnUnit(blueprint, _player, FixVec2.CellCenter(cell.X, cell.Y), 0, stats)).ToList();
        Look(crowd[0], 16);
        await Frames(3);
        var start = SimPoseOf(crowd[0]).Position;
        var together = crowd.All(u => _view.ViewOf(u.Id) is { } v && new Vector2(v.Position.X, v.Position.Z).DistanceTo(start) < 0.01f);

        // The wait makes the next frame long; the pause ends in it, before the view runs its ticks.
        OS.DelayMsec(120);
        await Frames(1);
        var tick = _world.Tick;
        clock.TogglePause();
        await Frames(1);
        var ticks = _world.Tick - tick;
        var far = crowd.Where(u => SimPoseOf(u).Position.DistanceTo(start) > 3f && !u.IsMoving).ToList();
        var (off, walking) = (0f, 0);
        for (var i = 0; i < 60; i++)
        {
            foreach (var unit in far)
            {
                if (_view.ViewOf(unit.Id) is not { Model: { } model } shown)
                    continue;
                off = Math.Max(off, new Vector2(shown.Position.X, shown.Position.Z).DistanceTo(SimPoseOf(unit).Position));
                if (MeshAnimation.Find(model)?.IsPlaying(AnimationB) == true)
                    walking++;
            }

            await Frames(1);
        }

        Check("walkers set apart in an earlier tick of a frame: at their places at once, their legs at rest",
            together && ticks >= 3 && far.Count > 0 && off < 0.01f && walking == 0,
            $"{crowd.Count} in one cell {together}, {ticks} ticks in the frame, {far.Count} set down more than 3 cells away, up to {off:0.00} cells off, legs walking in {walking} poses");
        foreach (var unit in crowd)
            _world.ScriptRemoveUnit(unit.Id);
        clock.SetRate(GameSpeed.DefaultRate);
        await Frames(2);
    }

    /// <summary>The home base shown next to its mission, whose clock steps it: a tank drives there in frames of several ticks.</summary>
    private async Task BaseDriving(CampaignWorlds worlds)
    {
        const string blueprint = "EDUST1 # EDWCA1";
        var world = worlds.BaseWorld;
        var home = world.Units.Where(u => u.Owner == worlds.LocalPlayer && u.IsStructure).OrderBy(u => u.Id).First().Position.Cell;
        var taken = world.Units.SelectMany(u => u.Footprint.Count > 0 ? u.Footprint : [u.Position.Cell]).ToHashSet();
        bool Open((int X, int Y) c) => Enumerable.Range(0, 12).Select(i => (X: c.X + i % 4, Y: c.Y + i / 4)).All(d => world.Nav.IsPassable(d.X, d.Y) && !taken.Contains(d));
        var corner = Enumerable.Range(3, 40).SelectMany(r => Ring(home, r)).FirstOrDefault(Open);
        var tank = world.ScriptSpawnUnit(blueprint, worlds.LocalPlayer, corner.X, corner.Y);
        var camera = _camera.SaveView();
        void Drive()
        {
            _camera.LookAtPoint(worlds.BaseView.ToWorld(tank.Position, tank.Layer, 0f), 16);
            DriveRound(world, tank, corner);
        }

        await Frames(4);
        var run = await FollowMovement(worlds.BaseView, tank, 190, aims: false, Drive);
        Check("home base: a driving tank between the last two ticks in frames of several ticks", run.InStep && run.Seen(aims: false), run.ToString());
        world.ScriptRemoveUnit(tank.Id);
        _camera.RestoreView(camera);
        await Frames(10);
    }
}
