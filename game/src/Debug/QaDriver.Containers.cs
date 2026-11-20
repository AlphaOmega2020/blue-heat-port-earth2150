using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "containers" (start with <c>--level=_Skirmish8 --player=N --ai=off</c>): ED's mining with the real units and
/// buildings, whatever the slot's faction. A mine on the nearest ore with a power plant, a refinery and two Taiga transporters:
/// the rules of the cycle from the game's data, the container on the mine's crane, a transporter on a loading point with its
/// back to the container, the grabber's two runs, the container on the road and at the refinery, the credits coming in, and a
/// move order that stops a transporter until it is sent back, a crane that stops off screen, then the transport base and an
/// air transporter. Shots: containers_mine, containers_mine_ready, containers_grab, containers_lift, containers_carried,
/// containers_refinery, containers_base, containers_air.
/// </summary>
public partial class QaDriver
{
    private const string TransporterBlueprint = "EDUOH1 # EDSCA1";

    private async Task ContainersScenario()
    {
        if (!await RequireGame())
            return;
        _world.SetMoney(_player, 0);

        if (RichestOre() is not { } field)
        {
            Check("ore on this level to mine", false);
            return;
        }

        var mine = SpawnFinished("EDBMI", field);
        var plant = SpawnFinished("EDBPP", (field.X + 8, field.Y));
        var refinery = SpawnFinished("EDBRE", (field.X - 10, field.Y));
        if (mine == null || plant == null || refinery == null)
        {
            Check("a site for the mine, the plant and the refinery", false, $"{mine?.Id} {plant?.Id} {refinery?.Id}");
            return;
        }

        var carrier = RulesAdapter.ForBlueprint(TransporterBlueprint);
        var cells = FreeCells((field.X, field.Y - 8), 2, 2);
        var first = _world.SpawnUnit(TransporterBlueprint, _player, FixVec2.CellCenter(cells[0].X, cells[0].Y), 0, carrier);
        var second = _world.SpawnUnit(TransporterBlueprint, _player, FixVec2.CellCenter(cells[1].X, cells[1].Y), 0, carrier);

        // ---- the rules, from the game's data
        var s = mine.Stats.Structure!;
        var r = refinery.Stats.Structure!;
        var h = carrier.Harvest!;
        Check("a transporter carries one container, the grabber takes 24 and 23 ticks", h is { Capacity: 1, GrabDownTicks: 24, GrabUpTicks: 23 },
            $"capacity {h.Capacity}, {h.GrabDownTicks} + {h.GrabUpTicks}");
        Check("the mine holds one, its crane and the refinery's run 32 ticks", s is { Storage: 1, CraneTicks: 32 } && r.CraneTicks == 32 && !r.Sluice,
            $"storage {s.Storage}, crane {s.CraneTicks} / {r.CraneTicks}");
        Check("mine and refinery have two loading points and one for aircraft", s.Loading1 != null && s.Loading2 != null && s.LoadingAir != null &&
                                                                                 r.Loading1 != null && r.Loading2 != null && r.LoadingAir != null,
            $"{s.Loading1} {s.Loading2} {s.LoadingAir}");

        await Frames(3);
        Check("the mine has power", await FastForward(() => mine.HasPower, 5, 2));

        // ---- the container on the mine's crane
        Look(mine, 16);
        Check("the mine makes a container", await FastForward(() => mine.Containers == 1, 15, 4), $"containers {mine.Containers}");
        await Frames(3);
        var mineView = _view.ViewOf(mine.Id)?.Containers;
        Check("the container shows on the mine", mineView is { ContainerShown: true }, $"frame {mineView?.Frame}");
        await Shot("mine");
        Check("the crane runs it out", await FastForward(() => mine.CraneTicks == 0, 5, 1), $"crane {mine.CraneTicks}");
        await Frames(2);
        Check("the crane stops on its last frame", mineView?.Frame == s.CraneTicks - 1, $"frame {mineView?.Frame}");
        LookAtCrane(mine);
        await Shot("mine_ready");

        // ---- a transporter at the loading point
        Check("a transporter grabs the container", await FastForward(() => first.Grab != GrabPhase.None || second.Grab != GrabPhase.None, 60, 8),
            $"{first.Position.Cell} {second.Position.Cell}");
        var loader = first.Grab != GrabPhase.None ? first : second;
        var other = loader == first ? second : first;
        var loaderView = _view.ViewOf(loader.Id)?.Containers;
        await Frames(2);
        Check("it stands on a loading point with its back to the container", OnLoadingPoint(loader, mine), $"{loader.Position.Cell} heading {loader.Heading}");
        Check("the grabber moves", loaderView is { Frame: > 0 }, $"frame {loaderView?.Frame}");
        LookAtCrane(mine);
        await FastForward(() => loader.Grab == GrabPhase.ToHandOver && loader.GrabTicks <= 3, 3, 1);
        await Shot("grab");
        await FastForward(() => loader.Containers == 1 || loader.Grab == GrabPhase.AtHandOver, 2, 0.25); // the grabber on its last frame
        var onCrane = mineView?.ContainerPosition;
        var onGrabber = loaderView?.ContainerPosition;
        Check("crane and grabber meet at the hand-over", onCrane is { } a && onGrabber is { } b && a.DistanceTo(b) < 0.15f, $"{onCrane} and {onGrabber}");

        // ---- on the road
        Check("the container changes hands", await FastForward(() => loader.Containers == 1, 5, 1), $"mine {mine.Containers}");
        await Frames(3);
        Check("the container rides on the transporter", loaderView is { ContainerShown: true } && mineView is { ContainerShown: false },
            $"transporter {loaderView?.ContainerShown}, mine {mineView?.ContainerShown}");
        await FastForward(() => loader.Grab == GrabPhase.FromHandOver && loader.GrabTicks <= 12, 2, 1);
        await Shot("lift");
        await FastForward(() => loader.Harvest == HarvestState.ToRefinery && loader.IsMoving, 10, 2);
        Check("the grabber rests with the load", loaderView?.Frame == 48, $"frame {loaderView?.Frame}");
        Look(loader, 4);
        await Shot("carried");

        // ---- at the refinery
        Check("it unloads at the refinery", await FastForward(() => loader.Harvest == HarvestState.Unloading && loader.Grab != GrabPhase.None, 60, 8),
            $"{loader.Position.Cell}");
        Check("it stands on the refinery's loading point", OnLoadingPoint(loader, refinery), $"{loader.Position.Cell}");
        var refineryView = _view.ViewOf(refinery.Id)?.Containers;
        Check("the refinery takes the container in", await FastForward(() => refinery.CraneTicks > 0, 5, 1), $"crane {refinery.CraneTicks}");
        await Frames(2);
        Check("the container shows on the refinery", refineryView is { ContainerShown: true }, $"frame {refineryView?.Frame}");
        LookAtCrane(refinery);
        await Shot("refinery");
        var money = _world.Player(_player).Money;
        Check("the credits come in while it smelts", await FastForward(() => _world.Player(_player).Money > money && _world.Player(_player).Money < money + SimWorld.CreditsPerContainer, 5, 1),
            $"{money} -> {_world.Player(_player).Money}");
        Check("a whole container pays", await FastForward(() => _world.Player(_player).Money >= money + SimWorld.CreditsPerContainer, 10, 2), $"{_world.Player(_player).Money}");
        Check("the transporter leaves empty, the grabber at rest", await FastForward(() => loader.Harvest == HarvestState.ToSource && loaderView?.Frame == 0, 10, 2),
            $"frame {loaderView?.Frame}, containers {loader.Containers}");

        // ---- a move order stops it until it is sent back
        _selection.IssueOrder(new MoveCommand(_player, [other.Id], other.Position.Cell.X + 6, other.Position.Cell.Y));
        await FastForward(() => !other.IsMoving && other.Order == UnitOrder.Idle, 20, 4);
        var stopped = other.Position.Cell;
        await FastForward(() => false, 5, 4);
        Check("a transporter moved away stays there", other.Position.Cell == stopped && other.Grab == GrabPhase.None, $"{other.Position.Cell}");
        _selection.IssueOrder(new HarvestCommand(_player, [other.Id]));
        Check("sent back, it works again", await FastForward(() => other.Harvest != HarvestState.Idle, 5, 2), other.Harvest.ToString());
        Check("mining goes on", await FastForward(() => _world.Player(_player).Money >= money + 3 * SimWorld.CreditsPerContainer, 120, 16), $"{_world.Player(_player).Money}");

        // ---- a crane that finishes off screen shows where it stands
        Look(mine, 16);
        await FastForward(() => mine.CraneTicks is > 8 and < 24, 30, 2);
        await Frames(2);
        var (farX, farY) = (Math.Clamp(field.X + 70, 8, _world.Nav.Width - 8), Math.Clamp(field.Y + 70, 8, _world.Nav.Height - 8));
        _camera.LookAtPoint(_view.ToWorld(FixVec2.CellCenter(farX, farY), mine.Layer, 0f), 8f);
        await Frames(2);
        await FastForward(() => mine.CraneTicks == 0 && mine.Containers > 0, 10, 1);
        Look(mine, 16);
        await Frames(4);
        Check("a crane that stopped off screen stands on its last frame", mineView?.Frame == s.CraneTicks - 1, $"frame {mineView?.Frame}, crane {mine.CraneTicks}");

        await TransportBaseAndAircraft(mine, refinery, carrier, cells);
    }

    /// <summary>The refinery gone, the transporters unload at a transport base; an air transporter (Thor) loads and unloads at the points above them.</summary>
    private async Task TransportBaseAndAircraft(Unit mine, Unit refinery, UnitStats carrier, List<(int X, int Y)> cells)
    {
        var at = refinery.Position.Cell;
        var money = _world.Player(_player).Money;
        _world.ScriptKillUnit(refinery.Id);
        await Frames(2);
        var depot = SpawnFinished("EDBTC", at);
        if (depot == null)
        {
            Check("a site for the transport base", false);
            return;
        }

        var t = depot.Stats.Structure!;
        Check("the transport base takes containers", t is { Sluice: false, CraneTicks: 32 } && t.Loading1 != null && t.Loading2 != null && t.LoadingAir != null,
            $"sluice {t.Sluice}, crane {t.CraneTicks}, {t.Loading1} {t.Loading2} {t.LoadingAir}");
        Check("its crane takes a container in", await FastForward(() => depot.CraneTicks > 0, 90, 8), $"crane {depot.CraneTicks}");
        await Frames(2);
        var depotView = _view.ViewOf(depot.Id)?.Containers;
        Check("the container shows on the transport base", depotView is { ContainerShown: true }, $"frame {depotView?.Frame}");
        Look(depot, 16);
        await Shot("base");
        Check("the transport base pays", await FastForward(() => _world.Player(_player).Money >= money + SimWorld.CreditsPerContainer, 30, 4), $"{money} -> {_world.Player(_player).Money}");

        const string thor = "EDUA41 # EDSACA1";
        var stats = RulesAdapter.ForBlueprint(thor);
        Check("the air transporter's grabber takes 40 and 19 ticks", stats.Harvest is { Mode: HarvestMode.Carry, Capacity: 1, GrabDownTicks: 40, GrabUpTicks: 19 },
            $"{stats.Harvest?.GrabDownTicks} + {stats.Harvest?.GrabUpTicks}");
        foreach (var unit in _world.Units.Where(u => u.Owner == _player && u.TypeId == TransporterBlueprint).ToList())
            _world.ScriptKillUnit(unit.Id); // the mine is the aircraft's alone
        var air = _world.SpawnUnit(thor, _player, FixVec2.CellCenter(cells[0].X, cells[0].Y), 0, stats);
        // Down over TR3 before the grabber runs, at the mine and at the base (issue #6; states 0x19 and 0x21 of 0x459C50).
        await FastForward(() => air.Harvest == HarvestState.Loading && air.Grab != GrabPhase.None, 60, 8);
        Check("the aircraft goes down over TR3 to load", air.AirPhase == AirPhase.OnPad && air.AirBand < SimWorld.CruiseBand,
            $"{air.AirPhase}, band {air.AirBand}, at {air.Position.Cell}");
        Check("the aircraft takes a container", await FastForward(() => air.Containers == 1, 60, 8), $"{air.Position.Cell}, {air.Harvest}, {air.Grab}");
        var airView = _view.ViewOf(air.Id)?.Containers;
        await Frames(3);
        Check("the container hangs under the aircraft", airView is { ContainerShown: true }, $"frame {airView?.Frame}");
        Look(air, 8);
        await Shot("air");
        var before = _world.Player(_player).Money;
        await FastForward(() => air.Harvest == HarvestState.Unloading && air.Grab != GrabPhase.None, 90, 8);
        Check("the aircraft goes down over TR3 to unload", air.AirPhase == AirPhase.OnPad && air.AirBand < SimWorld.CruiseBand,
            $"{air.AirPhase}, band {air.AirBand}, at {air.Position.Cell}");
        Check("the aircraft delivers it", await FastForward(() => _world.Player(_player).Money >= before + SimWorld.CreditsPerContainer, 90, 8), $"{before} -> {_world.Player(_player).Money}");
    }

    /// <summary>The ore cell with the most ore around it (a mine's catchment), nearest to the player's first building.</summary>
    private (int X, int Y)? RichestOre()
    {
        int width = _world.Resources.Width, height = _world.Resources.Height;
        var home = _world.Units.FirstOrDefault(u => u.Owner == _player && u.IsStructure)?.Position.Cell ?? (width / 2, height / 2);
        (int X, int Y)? best = null;
        var bestScore = 0L;
        for (var y = 8; y < height - 8; y += 2)
        {
            for (var x = 8; x < width - 8; x += 2)
            {
                if (_world.Resources[x, y] == 0)
                    continue;
                var ore = MineCatchment.Ore((cx, cy) => _world.Resources[cx, cy], x, y, width, height);
                var distance = Math.Abs(x - home.Item1) + Math.Abs(y - home.Item2);
                var score = (long)ore * 100 / (100 + distance);
                if (score <= bestScore)
                    continue;
                bestScore = score;
                best = (x, y);
            }
        }

        return best;
    }

    /// <summary>A close look at the end of a mine's or refinery's crane, two cells ahead of its anchor.</summary>
    private void LookAtCrane(Unit building)
    {
        var (x, y) = SimWorld.ExitDirection(building.Heading);
        var (ax, ay) = building.Position.Cell;
        _camera.LookAtPoint(_view.ToWorld(FixVec2.CellCenter(ax + 2 * x, ay + 2 * y), building.Layer, 0f), 5f);
    }

    private static bool OnLoadingPoint(Unit unit, Unit building)
    {
        var (x, y) = unit.Position.Cell;
        return building.Footprint.All(c => c != (x, y)) && building.Footprint.Any(c => Math.Max(Math.Abs(c.X - x), Math.Abs(c.Y - y)) <= 2) &&
               unit.Heading % 0x2000 == 0;
    }
}
