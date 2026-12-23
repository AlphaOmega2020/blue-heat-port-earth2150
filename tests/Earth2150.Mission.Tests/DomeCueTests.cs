using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Mission.Tests;

/// <summary>
/// When the dome over a UCS site sounds and shows the effect at its edges (DomeTicks.CuesAt, WorksAt; issue #196), asked after every
/// tick of a site that goes up in the simulation, as CombatPresenter.Domes does.
/// </summary>
public class DomeCueTests
{
    private const int Build = 40;

    private static UnitStats Site(DomeTicks dome) => new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = Build + dome.Total, Speed = Fix.Zero,
        Structure = new StructureStats
        {
            Footprint = FootprintShape.Rect(2, 2), BuildsAlone = true, DomeClosingTicks = dome.Closing, DomeOpeningTicks = dome.Opening,
        },
    };

    /// <summary>Puts a building up and runs it to its end: the cues by the tick of the site, and the ticks its loop is heard in.</summary>
    private static (List<(int Tick, DomeCues Cue)> Cues, List<int> Loop) Run(DomeTicks dome, bool animated)
    {
        var stats = Site(dome);
        var world = new SimWorld(new NavGrid(32, 32), seed: 5) { StatsResolver = _ => stats };
        world.SetMoney(1, 1000);
        world.Issue(new BuildCommand(1, [], "DOME", 12, 12, 0));
        var cues = new List<(int, DomeCues)>();
        var loop = new List<int>();
        var completed = 0;
        for (var tick = 1; tick <= stats.BuildTicks + 10; tick++) // some ticks more than the site takes: nothing may come after it
        {
            world.Step();
            completed += world.Events.OfType<ConstructionCompleted>().Count();
            var site = Assert.Single(world.Units);
            if (!site.UnderConstruction)
                continue;
            var ticks = new DomeTicks(site.Stats.Structure!.DomeClosingTicks, site.Stats.Structure.DomeOpeningTicks); // ! : Site gives it one
            var progress = site.BuildProgress.FloorToInt();
            foreach (var cue in new[] { DomeCues.ClosingSound, DomeCues.FirstPass, DomeCues.SecondPass, DomeCues.OpeningSound })
            {
                if (ticks.CuesAt(progress, site.Stats.WorkTicks, animated).HasFlag(cue))
                    cues.Add((tick, cue));
            }

            if (ticks.WorksAt(progress, site.Stats.WorkTicks))
                loop.Add(tick);
        }

        Assert.Equal(1, completed); // the run went to its end
        return (cues, loop);
    }

    [Theory]
    [InlineData(58, 59, 53, 98)] // the three lengths of the shipped scaffolds
    [InlineData(64, 65, 59, 104)]
    [InlineData(75, 76, 70, 115)]
    public void Each_moment_of_a_dome_comes_once_and_the_loop_lasts_as_long_as_the_work(int closing, int opening, int secondPass, int work)
    {
        var (cues, loop) = Run(new DomeTicks(closing, opening), animated: true);
        Assert.Equal([(1, DomeCues.ClosingSound), (6, DomeCues.FirstPass), (secondPass, DomeCues.SecondPass), (work, DomeCues.OpeningSound)], cues);
        Assert.Equal(Enumerable.Range(closing, work - closing), loop);
    }

    [Fact]
    public void A_dome_without_animation_or_opening_leaves_out_what_it_cannot_do()
    {
        // What an animated dome that opens has, so the shorter lists below mean something.
        Assert.Equal([DomeCues.ClosingSound, DomeCues.FirstPass, DomeCues.SecondPass, DomeCues.OpeningSound], Cues(new DomeTicks(20, 30), animated: true));
        Assert.Equal([DomeCues.ClosingSound], Cues(new DomeTicks(20, 0), animated: false)); // as ParScaffold.DomeTicksOf gives it: no opening
        Assert.Equal([DomeCues.ClosingSound, DomeCues.FirstPass, DomeCues.SecondPass], Cues(new DomeTicks(20, 0), animated: true));
        // Closed before its sixth tick: it never steps from frame 5 while it closes, nor stands 5 frames before the end.
        Assert.Equal([DomeCues.ClosingSound, DomeCues.OpeningSound], Cues(new DomeTicks(3, 30), animated: true));
        Assert.Equal([DomeCues.ClosingSound, DomeCues.OpeningSound], Cues(new DomeTicks(5, 30), animated: true));
        Assert.Equal([DomeCues.ClosingSound, DomeCues.SecondPass, DomeCues.FirstPass, DomeCues.OpeningSound], Cues(new DomeTicks(6, 30), animated: true));
        // No tick of a site leaves it at 0, but a site read before its first tick must stay silent too.
        Assert.Equal(DomeCues.None, new DomeTicks(5, 30).CuesAt(0, 45, animated: true));

        static IEnumerable<DomeCues> Cues(DomeTicks dome, bool animated) => Run(dome, animated).Cues.Select(c => c.Cue);
    }
}
