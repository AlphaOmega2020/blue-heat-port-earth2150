using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// The model animations' part of QA scenario "clock" (issue #112): they advance by the world's time, not by real time. A
/// class A loop, frame by frame against the ticks and the remainder between them, at 25, 100 and 250 %, on the pause, behind
/// <see cref="SimulationView.StopAtTick"/> (a network game waiting for a peer), over a fast-forward and in the Esc menu;
/// a rotor's turn per tick; a weapon's recoil counted from the tick of its shot, in frames of several ticks at 250 %; a walker's
/// legs held in a crossfade and in mid-stride, and one stride at the same pace per tick at any speed; a harvester paused just
/// after it stopped digging; a mission artefact that turns and bobs, and rises when taken; a landed aircraft and a stopped walker
/// in a world shown again on the pause, the walker also when it was hidden in the crossfade into rest and when it waits for a
/// cell. Run it with <c>--no-animation-driver</c> too.
/// </summary>
public partial class QaDriver
{
    private const int AnimationA = 0, AnimationB = 1, AnimationC = 2;

    /// <summary>The world's time in ticks as the last frame showed it: whole ticks and the remainder.</summary>
    private double ShownTicks => _world.Tick + (double)_view.Alpha;

    private async Task ClockAnimations(GameClock clock)
    {
        // The longest loop: a step back over its end cannot be taken for one forwards.
        var loop = All<MeshAnimation>(GetTree().CurrentScene).Where(a => a.HasTracks(AnimationA) && a.IsPlaying(AnimationA) && a.CanProcess())
            .MaxBy(a => a.Length(AnimationA));
        Check("a class A loop on the map", loop != null);
        if (loop != null)
            await ClockLoop(clock, loop);
        await ClockRotor(clock);
        await ClockRecoil(clock);
        await ClockWalker(clock);
        await ClockShownAgain(clock);
        await ClockWork(clock);
        await ClockArtefact(clock);
    }

    /// <summary>
    /// Follows a class A loop over <paramref name="frames"/> frames: the frames it played, the ticks the world advanced and
    /// the largest difference between the two in one frame.
    /// </summary>
    private async Task<(double Played, double Ticks, double Worst)> FollowLoop(MeshAnimation loop, int frames)
    {
        double played = 0, ticks = 0, worst = 0;
        double frame = loop.GetFrame(AnimationA), time = ShownTicks;
        for (var i = 0; i < frames; i++)
        {
            await Frames(1);
            var step = LoopStep(loop, frame);
            var advance = ShownTicks - time;
            (frame, time) = (loop.GetFrame(AnimationA), ShownTicks);
            played += step;
            ticks += advance;
            worst = Math.Max(worst, Math.Abs(step - advance));
        }

        return (played, ticks, worst);
    }

    /// <summary>Frames a class A loop played since <paramref name="from"/> (over its end: a wrap).</summary>
    private static double LoopStep(MeshAnimation loop, double from)
    {
        var step = loop.GetFrame(AnimationA) - from;
        return step < -0.01 ? step + loop.Length(AnimationA) : step;
    }

    private static string Played((double Played, double Ticks, double Worst) run) =>
        $"{run.Played:0.00} frames in {run.Ticks:0.00} ticks, at most {run.Worst:0.000} apart in one frame";

    private async Task ClockLoop(GameClock clock, MeshAnimation loop)
    {
        foreach (var rate in new[] { GameSpeed.MinRate, GameSpeed.DefaultRate, GameSpeed.MaxRate })
        {
            clock.SetRate(rate);
            await Frames(2);
            var run = await FollowLoop(loop, 120);
            Check($"class A: one frame per tick at {rate * 100 / GameSpeed.DefaultRate} %", run.Ticks > 1 && run.Worst < 0.05 && Math.Abs(run.Played - run.Ticks) < 0.5, Played(run));
        }

        clock.SetRate(GameSpeed.DefaultRate);
        clock.TogglePause();
        await Frames(2);
        var paused = await FollowLoop(loop, 40);
        Check("class A: still on the pause", paused is { Ticks: 0, Played: 0 }, Played(paused));
        clock.TogglePause();

        // A network game waits for a peer: the time scale stays, the clock stops at a tick.
        await Frames(2);
        _view.StopAtTick = _world.Tick + 6;
        var before = await FollowLoop(loop, 1);
        // Up to that tick, and on while the remainder runs out: the shown world reaches the tick's pose.
        for (var i = 0; i < 1000 && (_world.Tick < _view.StopAtTick || _view.Alpha <= 0.99f); i++)
        {
            var step = await FollowLoop(loop, 1);
            before = (before.Played + step.Played, before.Ticks + step.Ticks, Math.Max(before.Worst, step.Worst));
        }

        var (frame, time) = ((double)loop.GetFrame(AnimationA), ShownTicks);
        await Seconds(0.5);
        var waited = (LoopStep(loop, frame), ShownTicks - time, 0.0);
        var waitAlpha = _view.Alpha;
        var reached = _world.Tick == _view.StopAtTick && waitAlpha > 0.99f;
        _view.StopAtTick = null;
        var after = await FollowLoop(loop, 60);
        Check("class A: up to a peer's tick, still while it waits, on from there",
            before.Worst < 0.05 && Math.Abs(waited.Item1) < 0.001 && reached && _view.TimeScale > 0 && after.Ticks > 1 && after.Worst < 0.05,
            $"{Played(before)}; waiting {Played(waited)} (last tick's pose reached {reached}, alpha {waitAlpha:0.00}); then {Played(after)}");

        // A fast-forward, as a load does it: held, 40 ticks without presentation, then the views catch up.
        frame = loop.GetFrame(AnimationA);
        _view.Hold = true;
        for (var i = 0; i < 40; i++)
            _view.StepHeadless(SimulationView.IsSimulationSide);
        await Seconds(0.3);
        await Frames(1); // a timer fires after the nodes ran, a frame's signal before them
        var held = LoopStep(loop, frame);
        _view.CatchUp();
        _view.Hold = false;
        frame = loop.GetFrame(AnimationA);
        var ownTime = GetProcessDeltaTime() * _view.TimeScale * SimWorld.TicksPerSecond;
        await Frames(1);
        var first = LoopStep(loop, frame);
        var rest = await FollowLoop(loop, 30);
        Check("class A: still during a fast-forward, no jump after it", held == 0 && first > 0 && first <= ownTime + 0.05 && rest.Worst < 0.05,
            $"held {held:0.00}, first frame {first:0.00} of {ownTime:0.00} ticks, then {Played(rest)}");

        frame = loop.GetFrame(AnimationA);
        GetTree().Paused = true;
        await Seconds(0.3);
        var menu = LoopStep(loop, frame);
        GetTree().Paused = false;
        Check("class A: still while the Esc menu stops the scene", menu == 0, $"{menu:0.00} frames");
    }

    /// <summary>Waits real time (a pause must outlast the debounce and the crossfades, which frames alone don't promise).</summary>
    private async Task Seconds(double seconds) =>
        await ToSignal(GetTree().CreateTimer(seconds, processAlways: true, processInPhysics: false, ignoreTimeScale: true), SceneTreeTimer.SignalName.Timeout);

    private async Task Ticks(int ticks)
    {
        var end = _world.Tick + ticks;
        await Until(() => _world.Tick >= end, 100000);
    }

    /// <summary>A unit of the local player near the base, in view of the camera.</summary>
    private async Task<Unit> SpawnInView(string blueprint, (int X, int Y) cell)
    {
        var unit = _world.SpawnUnit(blueprint, _player, FixVec2.CellCenter(cell.X, cell.Y), 0, RulesAdapter.ForBlueprint(blueprint));
        Look(unit, 16);
        await Ticks(4);
        return unit;
    }

    private static List<Transform3D> PoseOf(Node3D model)
    {
        var pose = new List<Transform3D> { model.Transform };
        pose.AddRange(All<Node3D>(model).Select(part => part.Transform));
        return pose;
    }

    /// <summary>
    /// An own aircraft with a rotor (the first of the EDUA loadouts that has one) at <paramref name="cell"/>, in view, and its
    /// rotor; without one the last aircraft tried (already removed) and no rotor, or neither.
    /// </summary>
    private async Task<(Unit? Aircraft, Node3D? Rotor)> SpawnRotorAircraft((int X, int Y) cell)
    {
        Unit? aircraft = null;
        foreach (var blueprint in GameAssets.Loadouts.Where(e => e.Name.StartsWith("EDUA", StringComparison.OrdinalIgnoreCase)).Select(UnitComposer.Blueprint).Distinct())
        {
            aircraft = await SpawnInView(blueprint, cell);
            if (_view.ViewOf(aircraft.Id)?.Model is { } model && All<Node3D>(model).FirstOrDefault(part => part.HasMeta(MeshFactory.RotorMeta)) is { } rotor)
                return (aircraft, rotor);
            _world.ScriptKillUnit(aircraft.Id);
        }

        return (aircraft, null);
    }

    private async Task ClockRotor(GameClock clock)
    {
        var (aircraft, rotor) = await SpawnRotorAircraft(FreeCellNear(Home().Cell, 6));
        Check("an aircraft with a rotor", rotor != null, aircraft?.TypeId ?? "none");
        if (rotor == null || aircraft == null)
            return;

        foreach (var rate in new[] { GameSpeed.DefaultRate, GameSpeed.MaxRate })
        {
            clock.SetRate(rate);
            await Frames(2);
            var (turned, time) = (0.0, ShownTicks);
            for (var i = 0; i < 90; i++)
            {
                var from = rotor.Basis.Orthonormalized();
                await Frames(1);
                var step = from.Inverse() * rotor.Basis.Orthonormalized();
                turned += Mathf.PosMod(Mathf.Atan2(-step.X.Z, step.X.X), Mathf.Tau);
            }

            var perTick = turned / (ShownTicks - time) / Mathf.Tau * 256;
            Check($"rotor: 21/256 of a turn per tick at {rate * 100 / GameSpeed.DefaultRate} %", Math.Abs(perTick - 21) < 0.3, $"{perTick:0.00}/256, {aircraft.TypeId}");
        }

        clock.SetRate(GameSpeed.DefaultRate);
        clock.TogglePause();
        await Frames(2);
        var still = rotor.Basis;
        await Frames(40);
        Check("rotor: still on the pause", rotor.Basis == still);
        clock.TogglePause();
        _world.ScriptKillUnit(aircraft.Id);
    }

    /// <summary>
    /// A weapon's recoil (class C, played once) counts from the tick of its shot, not from the start of the frame: at 250 % with
    /// frames of several ticks (each slowed by 100 ms) it stands where the world's time since the shot puts it, or at its last
    /// frame when that is past the end. A frame is judged right after the await that follows it, with its nodes processed.
    /// </summary>
    private async Task ClockRecoil(GameClock clock)
    {
        var enemy = _world.Units.Where(u => u.IsAlive && u.Owner != SimWorld.NeutralOwner && _world.AreHostile(_player, u.Owner)).Select(u => u.Owner).OrderBy(p => p).FirstOrDefault(-1);
        if (enemy < 0)
        {
            Check("an enemy to shoot at", false);
            return;
        }

        var cell = FreeCellNear(Home().Cell, 6);
        var blueprints = new[] { ParFaction.ED, ParFaction.UCS, ParFaction.LC }.SelectMany(CombatBlueprints).Distinct()
            .Where(b => RulesAdapter.ForBlueprint(b).Weapons.Count == 1).ToList();
        Unit? shooter = null, target = null;
        MeshAnimation? weapon = null;
        var shots = new List<WeaponFired>();
        void Collect(IReadOnlyList<SimEvent> events)
        {
            foreach (var e in events)
            {
                if (e is WeaponFired fired && fired.UnitId == shooter?.Id)
                    shots.Add(fired);
            }
        }

        _view.TickEvents += Collect;
        foreach (var blueprint in blueprints)
        {
            shooter = await SpawnInView(blueprint, cell);
            if (_view.ViewOf(shooter.Id)?.Model is { } model)
            {
                MeshAnimation.AttachAll(model);
                weapon = All<MeshAnimation>(model).FirstOrDefault(a => a != MeshAnimation.Find(model) && a.HasTracks(AnimationC));
            }

            if (weapon != null)
            {
                // A target that survives the shots (its hit points are filled up every frame below), standing still.
                var (tx, ty) = FreeCellNear((cell.X + 4, cell.Y), 2);
                target = _world.SpawnUnit(EnemyChassis(_hud.Faction), enemy, FixVec2.CellCenter(tx, ty), 0, RulesAdapter.ForBlueprint(EnemyChassis(_hud.Faction)));
                _world.Issue(new StopCommand(enemy, [target.Id]));
                _world.Issue(new AttackCommand(_player, [shooter.Id], target.Id));
                if (await FastForward(() => shots.Count > 0, 20, 8))
                    break;
                _world.ScriptKillUnit(target.Id);
                target = null;
            }

            _world.ScriptKillUnit(shooter.Id);
            (shooter, weapon) = (null, null);
        }

        if (shooter == null || target == null || weapon == null)
        {
            _view.TickEvents -= Collect;
            Check("a combat vehicle with a recoil animation that fires", false, $"{blueprints.Count} designs tried");
            return;
        }

        var length = Math.Max(weapon.Length(AnimationC), 1);
        clock.SetRate(GameSpeed.MaxRate);
        await Frames(2);
        var (verified, late, longest, worst) = (0, 0, 0, 0.0);
        var (tick, count) = (_world.Tick, shots.Count);
        for (var frame = 0; frame < 300 && late < 3; frame++)
        {
            _world.ScriptSetHp(target.Id, target.MaxHp);
            _world.ScriptSetHp(shooter.Id, shooter.MaxHp);
            OS.DelayMsec(100); // the next frame steps several ticks
            await Frames(1);
            longest = Math.Max(longest, _world.Tick - tick);
            if (shots.Count > count)
            {
                var since = ShownTicks - (shots[^1].Tick + 1); // the world's time since the end of the last shot's tick, in frames
                var want = since < length ? since : length - 1;
                worst = Math.Max(worst, Math.Abs(weapon.GetFrame(AnimationC) - want));
                verified++;
                // The shot was in a later tick of the frame, with a remainder after the last tick, and the recoil still runs.
                if (shots[^1].Tick > tick && _view.Alpha > 0.05f && since < length - 1)
                    late++;
            }

            (tick, count) = (_world.Tick, shots.Count);
        }

        Check("recoil: counted from the tick of the shot in frames of several ticks at 250 %", worst < 0.1 && late > 0 && longest >= 3,
            $"{shooter.TypeId}: {verified} frames with a shot, {late} of them with it in a later tick, up to {longest} ticks in a frame, up to {worst:0.00} of {length} frames off");
        _view.TickEvents -= Collect;
        clock.SetRate(GameSpeed.DefaultRate);
        _world.ScriptKillUnit(shooter.Id);
        _world.ScriptKillUnit(target.Id);
    }

    /// <summary>Whether a class B frame of a walker lies in a walking cycle (7 to 102 or 133 to 228), not at rest or turning (108 to 131).</summary>
    private static bool InWalkCycle(float frame) => frame is >= 7 and < 103 or >= 133 and < 229;

    private async Task ClockWalker(GameClock clock)
    {
        var home = Home().Cell;
        var start = FreeCellNear(home, 6);
        var walker = await SpawnInView("UCSUML1 # UCSWSSP1", start);
        var model = _view.ViewOf(walker.Id)?.Model;
        var legs = model == null ? null : MeshAnimation.Find(model);
        Check("a walker with a walk animation", legs?.HasTracks(AnimationB) == true, walker.TypeId);
        if (model == null || legs?.HasTracks(AnimationB) != true)
            return;

        _world.Issue(new StopCommand(_player, [walker.Id]));
        await Ticks(10);
        // The longest open way near the base: the stride is compared while it walks on.
        var goal = FreeCells(start, 200, 8).MaxBy(c => Math.Abs(c.X - start.X) + Math.Abs(c.Y - start.Y));
        _world.Issue(new MoveCommand(_player, [walker.Id], goal.X, goal.Y));
        await Until(() => legs.IsPlaying(AnimationB), 100000);
        await Until(() => legs.GetFrame(AnimationB) > 8, 100000); // the crossfade into the walk (0.2 s) has begun
        Look(walker, 12);
        clock.TogglePause();
        await Frames(3);
        var (frame, pose, blending) = (legs.GetFrame(AnimationB), PoseOf(model), legs.IsBlending(AnimationB));
        await Seconds(0.8);
        Check("walker: paused in a crossfade, its pose holds",
            blending && legs.IsBlending(AnimationB) && legs.IsPlaying(AnimationB) && legs.GetFrame(AnimationB) == frame && PoseOf(model).SequenceEqual(pose),
            $"class B frame {frame:0.00} -> {legs.GetFrame(AnimationB):0.00}, crossfade {blending} -> {legs.IsBlending(AnimationB)}");
        clock.TogglePause();

        await Ticks(30);
        clock.TogglePause();
        await Frames(3);
        (frame, pose) = (legs.GetFrame(AnimationB), PoseOf(model));
        await Seconds(0.8);
        Check("walker: paused in mid-stride, its legs and body hold", InWalkCycle(frame) && legs.IsPlaying(AnimationB) && legs.GetFrame(AnimationB) == frame && PoseOf(model).SequenceEqual(pose),
            $"class B frame {frame:0.00} -> {legs.GetFrame(AnimationB):0.00}, moving {walker.IsMoving}");
        await Shot("walker_paused");
        clock.TogglePause();

        // At full speed on its way: the walk cycle lies on frames 7 to 102, the long stride's on 133 to 228 (UnitAnimator.Walk).
        await Ticks(40);
        var strides = new List<(int Percent, float Frame, bool Moving, double Cadence)>();
        foreach (var rate in new[] { GameSpeed.DefaultRate, GameSpeed.MinRate, GameSpeed.MaxRate })
        {
            clock.SetRate(rate);
            await Ticks(20);
            var (shown, moving) = (legs.GetFrame(AnimationB), walker.IsMoving);
            strides.Add((rate * 100 / GameSpeed.DefaultRate, shown, moving, await LegsPerTick(legs)));
        }

        // Legs on real time would play the same cycle, but at the same speed whatever the rate: per tick they must keep their pace.
        var pace = strides[0].Cadence;
        Check("walker: the same stride, at the same frames per tick, at 25 and 250 %",
            strides.All(s => s.Moving && InWalkCycle(s.Frame) && s.Frame > 132 == strides[0].Frame > 132 && s.Cadence >= 0.7 * pace && s.Cadence <= 1.4 * pace) && pace > 0,
            string.Join(", ", strides.Select(s => $"class B frame {s.Frame:0.0}, {s.Cadence:0.00} frames per tick at {s.Percent} %{(s.Moving ? "" : " (stands)")}")));
        clock.SetRate(GameSpeed.DefaultRate);
        _world.ScriptKillUnit(walker.Id);
    }

    /// <summary>Class B frames a walker's legs play per tick over the next 10 ticks, followed frame by frame (the wrap of the cycle and its time are left out).</summary>
    private async Task<double> LegsPerTick(MeshAnimation legs)
    {
        double played = 0, ticks = 0;
        double frame = legs.GetFrame(AnimationB), time = ShownTicks;
        var end = _world.Tick + 10;
        for (var i = 0; i < 100000 && _world.Tick < end; i++)
        {
            await Frames(1);
            var step = legs.GetFrame(AnimationB) - frame;
            var advance = ShownTicks - time;
            (frame, time) = (legs.GetFrame(AnimationB), ShownTicks);
            if (step < 0)
                continue;
            played += step;
            ticks += advance;
        }

        return ticks > 0 ? played / ticks : 0;
    }

    /// <summary>The heights of a unit's view node and of its model as drawn (world Y; NaN without a view).</summary>
    private (float Node, float Model) HeightsOf(Unit unit) =>
        _view.ViewOf(unit.Id) is { Model: { } model } view ? (view.GlobalPosition.Y, model.GlobalPosition.Y) : (float.NaN, float.NaN);

    /// <summary>
    /// A world shown again on the pause, as a campaign does when it switches worlds (the world steps while it is not shown):
    /// an aircraft that landed meanwhile stands on the ground and a walker that stopped has its legs at rest, as they are
    /// after the world has run on, not as they were when it was hidden.
    /// </summary>
    private async Task ClockShownAgain(GameClock clock)
    {
        var cell = FreeCellNear(Home().Cell, 6);
        var (aircraft, rotor) = await SpawnRotorAircraft(cell);
        var start = FreeCellNear((cell.X + 3, cell.Y), 2);
        var walker = await SpawnInView("UCSUML1 # UCSWSSP1", start);
        var model = _view.ViewOf(walker.Id)?.Model;
        var legs = model == null ? null : MeshAnimation.Find(model);
        if (aircraft == null || rotor == null || model == null || legs?.HasTracks(AnimationB) != true)
        {
            Check("an aircraft and a walker to show again", false, $"{aircraft?.TypeId ?? "none"}, rotor {rotor != null}, {walker.TypeId}");
            if (aircraft != null && rotor != null)
                _world.ScriptKillUnit(aircraft.Id);
            _world.ScriptKillUnit(walker.Id);
            return;
        }

        var goal = FreeCells(start, 200, 8).MaxBy(c => Math.Abs(c.X - start.X) + Math.Abs(c.Y - start.Y));
        _world.Issue(new MoveCommand(_player, [walker.Id], goal.X, goal.Y));
        await Until(() => legs.IsPlaying(AnimationB), 100000);
        await Ticks(20);
        Look(aircraft, 16);
        await Frames(3);
        var flying = HeightsOf(aircraft);
        var walking = legs.IsPlaying(AnimationB) && walker.IsMoving;

        // Hidden, the world goes on: the aircraft lands and the walker stops.
        _view.Presenting = false;
        _world.Issue(new LandCommand(_player, [aircraft.Id]));
        _world.Issue(new StopCommand(_player, [walker.Id]));
        var settled = await Until(() => aircraft.IsGrounded && !walker.IsMoving && !walker.StepActive, 6000);
        if (!settled)
        {
            _view.Presenting = true;
            Check("an aircraft landed and a walker stopped while hidden", false, $"{aircraft.AirPhase}, walker moving {walker.IsMoving}, in a step {walker.StepActive}");
            _world.ScriptKillUnit(aircraft.Id);
            _world.ScriptKillUnit(walker.Id);
            return;
        }

        clock.TogglePause();
        _view.Presenting = true;
        await Frames(3);
        var (first, frameFirst, playingFirst, pose) = (HeightsOf(aircraft), legs.GetFrame(AnimationB), legs.IsPlaying(AnimationB), PoseOf(model));
        clock.TogglePause();
        await Ticks(60); // every smoothing has settled; the units stand still
        clock.TogglePause();
        await Frames(3);
        var (second, frameSecond, playingSecond) = (HeightsOf(aircraft), legs.GetFrame(AnimationB), legs.IsPlaying(AnimationB));
        var samePose = PoseOf(model).Zip(pose).All(p => p.First.IsEqualApprox(p.Second));
        var ground = _view.HeightSampler(aircraft.Position.X.ToFloat(), aircraft.Position.Y.ToFloat());

        Check("aircraft shown again on the pause: on the ground at once, not at the height it was hidden at",
            flying.Node - second.Node >= 1 && Math.Abs(first.Node - second.Node) < 0.05 && Math.Abs(first.Model - second.Model) < 0.05 && Math.Abs(first.Node - ground) < 0.05,
            $"{aircraft.TypeId}: flying at {flying.Node:0.00}, shown again at {first.Node:0.00} (model {first.Model:0.00}), later {second.Node:0.00} (model {second.Model:0.00}), ground {ground:0.00}");
        Check("walker shown again on the pause: legs at rest at once, not mid-stride",
            walking && !playingFirst && frameFirst == 0 && !playingSecond && frameSecond == 0 && samePose,
            $"walked {walking}, class B frame {frameFirst:0.00} (playing {playingFirst}) -> {frameSecond:0.00} (playing {playingSecond}), same pose {samePose}");
        clock.TogglePause();

        // Stopped, the legs crossfade into rest (0.3 s). Hidden meanwhile, as a campaign hides its base (the view not presenting,
        // its units not processed), the crossfade freezes: shown again on the pause the legs must not stay half way.
        _world.Issue(new MoveCommand(_player, [walker.Id], goal.X, goal.Y));
        await Until(() => legs.IsPlaying(AnimationB) && walker.IsMoving, 100000);
        await Ticks(20);
        _world.Issue(new StopCommand(_player, [walker.Id]));
        var fading = await Until(() => !legs.IsPlaying(AnimationB) && legs.IsBlending(AnimationB), 100000);
        var walkerView = _view.ViewOf(walker.Id);
        if (fading && walkerView != null)
        {
            _view.Presenting = false;
            walkerView.ProcessMode = ProcessModeEnum.Disabled;
            await Ticks(20);
            clock.TogglePause();
            walkerView.ProcessMode = ProcessModeEnum.Inherit;
            _view.Presenting = true;
            await Frames(3);
            var blendingBack = legs.IsBlending(AnimationB);
            Check("walker hidden in the crossfade into rest, shown again on the pause: legs at rest, no crossfade left",
                !blendingBack && legs.GetFrame(AnimationB) == 0, $"class B frame {legs.GetFrame(AnimationB):0.00}, crossfade {blendingBack}");
            clock.TogglePause();
        }
        else
        {
            Check("walker hidden in the crossfade into rest, shown again on the pause: legs at rest, no crossfade left", false,
                $"crossfade reached {fading}, view {walkerView != null}");
        }

        await ClockWaitingWalker(clock, walker, legs, walker.Position.Cell == goal ? start : goal);
        _world.ScriptKillUnit(aircraft.Id);
        _world.ScriptKillUnit(walker.Id);
    }

    /// <summary>
    /// A walker that waits for a cell another unit holds (it has a path but no step), shown again on the pause: its legs at
    /// rest at once. Under way, it is ringed by units that hold their position, so whatever its way is, it has to wait.
    /// </summary>
    private async Task ClockWaitingWalker(GameClock clock, Unit walker, MeshAnimation legs, (int X, int Y) goal)
    {
        const string blueprint = "UCSUML1 # UCSWSSP1";
        _world.Issue(new MoveCommand(_player, [walker.Id], goal.X, goal.Y));
        await Until(() => legs.IsPlaying(AnimationB) && walker.StepActive, 100000);
        await Ticks(15);
        Look(walker, 16);
        var ring = Ring(walker.Position.Cell, 2).Where(c => _world.Nav.IsPassable(c.X, c.Y))
            .Select(c => _world.SpawnUnit(blueprint, _player, FixVec2.CellCenter(c.X, c.Y), 0, RulesAdapter.ForBlueprint(blueprint)).Id).ToList();
        _world.Issue(new HoldPositionCommand(_player, ring));
        // Its first ticks of waiting: the legs still walk (the gait changes after 0.25 s).
        bool Waits() => walker.IsMoving && !walker.StepActive && legs.IsPlaying(AnimationB) && InWalkCycle(legs.GetFrame(AnimationB));
        var limit = _world.Tick + 100;
        await Until(() => Waits() || _world.Tick >= limit, 100000);
        var (waits, frame) = (Waits(), legs.GetFrame(AnimationB));
        _view.Presenting = false;
        clock.TogglePause();
        await Frames(2);
        _view.Presenting = true;
        await Frames(3);
        Check("walker waiting for a cell, shown again on the pause: legs at rest",
            waits && walker.IsMoving && !walker.StepActive && !legs.IsPlaying(AnimationB) && legs.GetFrame(AnimationB) == 0,
            $"waited {waits}, {ring.Count} units around it, class B frame {frame:0.00} -> {legs.GetFrame(AnimationB):0.00} (playing {legs.IsPlaying(AnimationB)}), path left {walker.IsMoving}, in a step {walker.StepActive}");
        clock.TogglePause();
        foreach (var id in ring)
            _world.ScriptKillUnit(id);
    }

    private async Task ClockWork(GameClock clock)
    {
        var type = GameAssets.Loadouts.Select(UnitComposer.Blueprint).Distinct().FirstOrDefault(b => RulesAdapter.ForBlueprint(b).Harvest is { Mode: HarvestMode.Dig });
        var home = Home().Cell;
        (int X, int Y) ore = default;
        for (var radius = 4; radius < 60 && ore == default; radius++)
            ore = Ring(home, radius).FirstOrDefault(c => c.X > 0 && c.Y > 0 && _world.Nav.IsPassable(c.X, c.Y) && _world.Resources[c.X, c.Y] > 0);
        if (type == null || ore == default || GameAssets.Rules.Find(type.Split('#')[0].Trim())?.Model is not EarthTool.PAR.Models.Harvester rules)
        {
            Check("a digging harvester and ore", false, $"{type} {ore}");
            return;
        }

        var digger = await SpawnInView(type, FreeCellNear(ore, 3));
        _world.Issue(new SetHarvestPointCommand(_player, [digger.Id], ore.X, ore.Y));
        await FastForward(() => digger.Harvest == HarvestState.Loading, 120, 4);
        Look(digger, 12);
        if (_view.ViewOf(digger.Id)?.Model is not { } model || MeshAnimation.Find(model) is not { } arm)
        {
            Check("a harvester at work", false, digger.TypeId);
            return;
        }

        bool Works() => arm.IsPlaying(AnimationC) && arm.GetFrame(AnimationC) >= rules.AnimHarvestWorkStart && arm.GetFrame(AnimationC) < rules.AnimHarvestWorkEnd + 1;
        var working = await Until(() => digger.Harvest == HarvestState.Loading && Works(), 100000);
        Check("a harvester at work", working, $"{digger.TypeId} {digger.Harvest}, class C frame {arm.GetFrame(AnimationC):0.0}, work {rules.AnimHarvestWorkStart}-{rules.AnimHarvestWorkEnd}");
        if (!working)
            return;

        // Stopped, its work range runs on for 0.6 s (12 ticks) before the arm goes up: paused in between, it stays in it.
        _world.Issue(new StopCommand(_player, [digger.Id]));
        await Until(() => !digger.AutoHarvest || digger.Harvest != HarvestState.Loading, 100000);
        var stopped = _world.Tick;
        clock.TogglePause();
        await Frames(2);
        var frame = arm.GetFrame(AnimationC);
        var held = true;
        for (var end = Time.GetTicksMsec() + 1500; Time.GetTicksMsec() < end;)
        {
            await Frames(1);
            held &= Works() && arm.GetFrame(AnimationC) == frame;
        }

        Check("harvester: paused as it stops digging, its arm holds", held, $"class C frame {frame:0.0} -> {arm.GetFrame(AnimationC):0.0} after 1.5 s");
        var pausedTick = _world.Tick;
        clock.TogglePause();
        await Until(() => !Works(), 100000);
        var upTick = _world.Tick;
        // It goes up: the end range plays on (its frames run backwards when the rules give it so).
        var (low, high) = (Math.Min(rules.AnimHarvestEndStart, rules.AnimHarvestEndEnd), Math.Max(rules.AnimHarvestEndStart, rules.AnimHarvestEndEnd) + 1);
        bool Raises() => arm.IsPlaying(AnimationC) && arm.GetFrame(AnimationC) >= low && arm.GetFrame(AnimationC) < high;
        var (raises, raisedFrom) = (Raises(), arm.GetFrame(AnimationC));
        await Ticks(6);
        raises &= Raises() && Math.Abs(arm.GetFrame(AnimationC) - raisedFrom) > 3;
        // Several ticks can pass in one frame, so 6 to 18 ticks are accepted; real time counted over the 1.5 s pause (the
        // debounce is 0.6 s) would raise the arm at once.
        Check("harvester: its arm goes up about 12 ticks after the work, the pause not counted", raises && upTick - stopped is >= 6 and <= 18,
            $"stopped at tick {stopped}, paused at {pausedTick}, arm goes up at {upTick}, class C frame {raisedFrom:0.0} -> {arm.GetFrame(AnimationC):0.0} (end range {rules.AnimHarvestEndStart}-{rules.AnimHarvestEndEnd})");
        _world.ScriptKillUnit(digger.Id);
    }

    private async Task ClockArtefact(GameClock clock)
    {
        var cell = FreeCellNear(Home().Cell, 5);
        var artefact = _world.PlaceArtefact("NEASPECIAL1", cell.X, cell.Y, player: _player, stats: ArtefactStats.Unknown);
        LookCell(cell.X, cell.Y, 14);
        await Frames(5);
        var root = _view.GetNodeOrNull<Node3D>($"Artefacts/Artefact_{artefact.Id}_{artefact.Type}");
        var model = root?.GetChildOrNull<Node3D>(0);
        Check("a mission artefact is shown", model != null);
        if (root == null || model == null)
            return;
        var before = model.Transform;
        await Ticks(5);
        var turned = model.Transform.Basis != before.Basis;
        var bobbed = model.Transform.Origin.Y != before.Origin.Y;
        clock.TogglePause();
        await Frames(2);
        before = model.Transform;
        await Frames(40);
        Check("mission artefact: turns and bobs, and stands still on the pause", turned && bobbed && model.Transform == before,
            $"turned {turned}, bobbed {bobbed}");

        // Taken in the last tick before a pause: the rise ends by itself.
        var level = model.GlobalPosition.Y;
        var top = level;
        _world.RemoveArtefact(artefact.Id);
        for (var i = 0; i < 1000 && IsInstanceValid(root); i++)
        {
            await Frames(1);
            if (IsInstanceValid(root) && IsInstanceValid(model))
                top = Math.Max(top, model.GlobalPosition.Y);
        }

        Check("a taken artefact rises and is gone, on the pause too", !IsInstanceValid(root) && top - level >= 0.5f, $"rose by {top - level:0.00}, gone {!IsInstanceValid(root)}");
        clock.TogglePause();
    }
}
