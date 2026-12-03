using Earth2150.Formats;
using Earth2150.Formats.Mis;
using Earth2150.Formats.Par;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

/// <summary>
/// The UCS teleport tests (!113, !122, !134: "Teleport testen") are reached by teleporting: the mech is sent onto the
/// home teleporter's pad and comes out beside the far one, where the script's point 2 lies (SimWorld.Teleport). Headless
/// level as in MissionPlayabilityTests; the levels' teleporters are linked to each other as the MIS says.
/// </summary>
public class TeleportMissionTests(ITestOutputHelper output)
{
    private sealed record Install(GameFileSystem Fs, ParDatabase Rules, MissionCatalog Catalog, LanguageFile Language);

    private static readonly Lazy<Install?> Game = new(() =>
    {
        var dir = GameInstall.Find();
        if (dir == null)
            return null;
        var fs = GameFileSystem.Mount(dir);
        return new Install(fs, ParDatabase.Load(fs), MissionCatalog.Build(fs), LanguageFile.Load(fs));
    });

    private sealed class Session(SimWorld world, MisFile mission, MissionRuntime runtime)
    {
        public SimWorld World { get; } = world;
        public MisFile Mission { get; } = mission;
        public MissionRuntime Runtime { get; } = runtime;
        public List<SimEvent> Events { get; } = [];

        public bool StepUntil(Func<bool> done, int maxTicks)
        {
            for (var t = 0; t < maxTicks && !done() && !Runtime.Ended; t++)
            {
                World.Step();
                Events.AddRange(World.Events);
                Runtime.Tick();
            }

            return done();
        }

        public (int X, int Y) Marker(int id) => Mission.Markers.First(m => m.Id == id) is var m ? (m.X, m.Y) : default;

        public Unit UnitAt((int X, int Y) cell) => World.Units.First(u => u.IsAlive && !u.IsStructure && u.Layer == 0 && u.Position.Cell == cell);

        public Unit TeleporterAt(int x, int y) => World.Units.First(u => u.IsAlive && u.Stats.Structure?.Role == StructureRole.Teleporter && u.Position.Cell == (x, y));

        public GoalState Goal(int id) => Runtime.Goals.First(g => g.Id == id).State;

        /// <summary>Orders a unit to a cell on a layer and waits until it stands there.</summary>
        public bool Drive(Unit unit, (int X, int Y) cell, int layer, int maxTicks = 6000)
        {
            World.Issue(new MoveCommand(unit.Owner, [unit.Id], cell.X, cell.Y, layer));
            return StepUntil(() => unit.Layer == layer && Math.Max(Math.Abs(unit.Position.Cell.X - cell.X), Math.Abs(unit.Position.Cell.Y - cell.Y)) <= 1, maxTicks);
        }

        /// <summary>Sends a unit onto a teleporter's pad and waits for the jump; returns where it came out.</summary>
        public UnitTeleported? Teleport(Unit unit, Unit teleporter, int maxTicks = 3000)
        {
            var pad = World.TeleporterPad(teleporter);
            var before = Events.Count;
            World.Issue(new MoveCommand(unit.Owner, [unit.Id], pad.X, pad.Y));
            StepUntil(() => Events.Skip(before).OfType<UnitTeleported>().Any(e => e.UnitId == unit.Id), maxTicks);
            return Events.Skip(before).OfType<UnitTeleported>().FirstOrDefault(e => e.UnitId == unit.Id);
        }
    }

    private bool TryGame(out Install game)
    {
        game = Game.Value!;
        if (game != null)
            return true;
        output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
        return false;
    }

    private Session Start(Install game, string level)
    {
        var (world, mission) = HeadlessLevel.Load(game.Fs, game.Rules, level, terrainRules: true);
        var runtime = MissionRuntime.Create(world, game.Fs, mission, level, new MissionContext
        {
            Catalog = game.Catalog, Language = game.Language, Rules = game.Rules, Difficulty = 1, Log = output.WriteLine, HomeBaseDelivery = false,
        });
        var session = new Session(world, mission, runtime);
        session.StepUntil(() => false, 2);
        return session;
    }

    /// <summary>The tunnel test both !113 and !122 start with: the mech rides the entrance's lift down and back up.</summary>
    private static void TunnelTest(Session s, Unit mech)
    {
        var entrance = s.World.Units.First(u => u.IsAlive && u.Stats.Structure?.Role == StructureRole.TunnelEntrance && u.Layer == 0).Position.Cell;
        Assert.True(s.Drive(mech, entrance, SimWorld.UndergroundLayer), "the mech goes underground");
        s.StepUntil(() => false, 200); // the script polls every 80 ticks
        // Up again is what the script checks; it may give the mech away (a new entity) before it has driven on beside the entrance.
        s.World.Issue(new MoveCommand(mech.Owner, [mech.Id], entrance.X + 2, entrance.Y, SimWorld.SurfaceLayer));
        Assert.True(s.StepUntil(() => s.Events.OfType<UnitLayerChanged>().Any(e => e.UnitId == mech.Id && e.Layer == SimWorld.SurfaceLayer), 6000), "and comes back up");
        Assert.True(s.StepUntil(() => s.Goal(0) == GoalState.Achieved, 1200), "the tunnel test is done");
    }

    [Fact]
    public void Ucs_113_long_range_teleporter_is_tested_by_teleporting()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "!113");
        var mech = s.UnitAt(s.Marker(0));
        TunnelTest(s, mech);

        // The script gives player 6's teleporters and its mech (point 1) to the player and opens the second goal.
        var tester = s.UnitAt(s.Marker(1));
        Assert.True(s.StepUntil(() => tester.Owner == 1, 400));
        var home = s.TeleporterAt(39, 41);
        var far = s.TeleporterAt(60, 58);
        Assert.Equal(far.Id, home.TeleportDestinationId);
        Assert.True(s.World.IsTeleporterOpen(home));
        var start = s.World.Tick;
        var jump = s.Teleport(tester, home);
        Assert.NotNull(jump);
        output.WriteLine($"!113: the mech teleported at tick {jump!.Tick} from ({jump.FromX}, {jump.FromY}) to ({jump.ToX}, {jump.ToY})");
        Assert.True(Math.Max(Math.Abs(jump.ToX - 63), Math.Abs(jump.ToY - 58)) < 4); // beside point 2 at once
        Assert.True(s.StepUntil(() => s.Goal(1) == GoalState.Achieved, 2000), "the long-range teleport test is done");
        output.WriteLine($"!113: goal 2 after {(s.World.Tick - start) / SimWorld.TicksPerSecond} s");
        Assert.Empty(s.Runtime.Faults);
    }

    [Fact]
    public void Ucs_122_teleport_goal_is_reached_by_teleporting()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "!122");
        var mech = s.UnitAt(s.Marker(0));
        TunnelTest(s, mech);

        // "Teleport testen": the script gives the teleporters (player 6's buildings) to the player.
        var home = s.TeleporterAt(39, 41);
        Assert.True(s.StepUntil(() => home.Owner == 1, 400));
        Assert.Equal(GoalState.NotAchieved, s.Goal(1));
        var jump = s.Teleport(mech, home);
        Assert.NotNull(jump);
        output.WriteLine($"!122: the mech teleported at tick {jump!.Tick} to ({jump.ToX}, {jump.ToY})");
        Assert.True(s.StepUntil(() => s.Goal(1) == GoalState.Achieved, 400), "the teleport goal is done");
        Assert.Empty(s.Runtime.Faults);
    }

    [Fact]
    public void Ucs_134_teleport_there_and_back()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "!134");
        var mech = s.UnitAt(s.Marker(0));
        var home = s.TeleporterAt(39, 41);
        var far = s.TeleporterAt(60, 58);
        Assert.Equal(far.Id, home.TeleportDestinationId);
        Assert.Equal(home.Id, far.TeleportDestinationId); // both ways
        var there = s.Teleport(mech, home);
        Assert.NotNull(there);
        Assert.True(Math.Max(Math.Abs(there!.ToX - 63), Math.Abs(there.ToY - 58)) < 4);
        s.StepUntil(() => false, 200); // the script notices the arrival and sends it back ("auf selbem Weg zurück")
        Assert.Equal(GoalState.NotAchieved, s.Goal(0));
        var back = s.Teleport(mech, far);
        Assert.NotNull(back);
        Assert.True(Math.Max(Math.Abs(back!.ToX - 34), Math.Abs(back.ToY - 40)) < 6);
        var point = s.Marker(1);
        Assert.True(s.Drive(mech, point, SimWorld.SurfaceLayer, 1200));
        Assert.True(s.StepUntil(() => s.Goal(0) == GoalState.Achieved, 600), "the teleport test is done");
        Assert.Empty(s.Runtime.Faults);
    }
}
