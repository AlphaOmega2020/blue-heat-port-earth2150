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
/// Escort missions played through their escort goal with the unit scripts' Escort order (Simulation SimWorld.Behaviour):
/// the player's units are told to escort the convoy and nothing else, the mission script moves the convoy along its
/// route. The headless level carries no weapons, so this checks the escort's way along the whole route (the fights on
/// the way: QA scenario "escortmission" in the game). Needs the game install (skipped without one).
/// </summary>
public class EscortMissionTests(ITestOutputHelper output)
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

    private (SimWorld World, MisFile Mission, MissionRuntime Runtime)? Start(string level, int difficulty = 1)
    {
        if (Game.Value is not { } game)
        {
            output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
            return null;
        }

        var (world, mission) = HeadlessLevel.Load(game.Fs, game.Rules, level);
        var runtime = MissionRuntime.Create(world, game.Fs, mission, level, new MissionContext
        {
            Catalog = game.Catalog, Language = game.Language, Rules = game.Rules, Difficulty = difficulty, Log = output.WriteLine, HomeBaseDelivery = true,
        });
        world.Step();
        runtime.Tick();
        return (world, mission, runtime);
    }

    private static bool StepUntil(SimWorld world, MissionRuntime runtime, Func<bool> done, int maxTicks)
    {
        for (var t = 0; t < maxTicks && !done() && !runtime.Ended; t++)
        {
            world.Step();
            runtime.Tick();
        }

        return done();
    }

    /// <summary>
    /// ED 251: four of player 8's vehicles drive from marker to marker (the script moves them on once all four are within
    /// 5 cells of the next one) to marker 10; goal 0 is reached when they are all there, the mission is lost when one of
    /// them dies. The player's tanks escort the leading vehicle all the way and stay next to it.
    /// </summary>
    [Fact]
    public void Ed_251_the_escorted_convoy_reaches_the_base()
    {
        if (Start("!251") is not { } started)
            return;
        var (world, mission, runtime) = started;
        var local = runtime.LocalPlayer;
        var convoy = Enumerable.Range(0, 4).Select(i => mission.Markers.First(m => m.Id == i))
            .Select(m => world.Units.First(u => u.IsAlive && !u.IsStructure && u.Position.Cell == (m.X, m.Y))).ToList();
        Assert.All(convoy, u => Assert.Equal(8, u.Owner));
        output.WriteLine($"hostile 2->8 {world.AreHostile(local, 8)}, 8->2 {world.AreHostile(8, local)}, 2->1 {world.AreHostile(local, 1)}, 2->4 {world.AreHostile(local, 4)}, 8->4 {world.AreHostile(8, 4)}");
        // The player's four ED tanks (EDUST1 with chain guns and rockets; the headless level leaves their weapons out).
        var guards = world.Units.Where(u => u.IsAlive && u.Owner == local && u.TypeId.StartsWith("EDUST", StringComparison.Ordinal)).Select(u => u.Id).ToList();
        Assert.NotEmpty(guards);
        world.Issue(new EscortCommand(local, guards, convoy[0].Id));
        world.Step();
        runtime.Tick();
        Assert.All(guards, id => Assert.Equal(UnitOrder.Escort, world.Find(id)!.Order));

        // Every 10 s on the way: how far the escorts are from the leading vehicle (the original's Distance, cells).
        var widest = 0;
        var start = convoy[0].Position.Cell;
        var reached = StepUntil(world, runtime, () =>
        {
            if (world.Tick % (10 * SimWorld.TicksPerSecond) == 0)
                widest = Math.Max(widest, guards.Max(id => SimWorld.ScriptDistance(world.Find(id)!.Position.Cell, convoy[0].Position.Cell)));
            return runtime.Goals.First(g => g.Id == 0).State == GoalState.Achieved;
        }, 40 * 60 * SimWorld.TicksPerSecond);
        var end = convoy[0].Position.Cell;
        var apart = guards.Max(id => SimWorld.ScriptDistance(world.Find(id)!.Position.Cell, convoy[0].Position.Cell));
        output.WriteLine($"ED 251: goal 0 {(reached ? "reached" : "not reached")} at {world.Tick / SimWorld.TicksPerSecond / 60}:{world.Tick / SimWorld.TicksPerSecond % 60:00}, " +
                         $"the convoy {SimWorld.ScriptDistance(start, end)} cells from where it started, escorts at most {widest} cells behind on the way, {apart} at the end");
        Assert.True(reached, "the convoy reached marker 10");
        Assert.All(convoy, u => Assert.True(u.IsAlive));
        Assert.All(guards, id => Assert.Equal(UnitOrder.Escort, world.Find(id)!.Order));
        Assert.True(apart <= 6, $"the escorts are {apart} cells from the convoy at the end"); // one unit to a cell: the convoy parks in a block and the escorts take the cells around it
        Assert.Empty(runtime.Faults);
    }
}
