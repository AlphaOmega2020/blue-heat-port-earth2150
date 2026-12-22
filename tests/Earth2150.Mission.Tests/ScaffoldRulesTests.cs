using Earth2150.Formats;
using Earth2150.Formats.Par;
using Earth2150.Formats.Wd;
using EarthTool.PAR.Enums;
using EarthTool.PAR.Models;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

/// <summary>
/// Which buildings build themselves and how long their scaffolds, domes, close and open again, in the installed rules and meshes
/// (ParScaffold, issues #99 and #100; Simulation StructureStats.BuildsAlone, DomeClosingTicks, DomeOpeningTicks), and the dome's
/// frame at each point of the work. The tests of the lengths need the original installation.
/// </summary>
public class ScaffoldRulesTests(ITestOutputHelper output)
{
    private static readonly Lazy<GameFileSystem?> Files = new(() => GameInstall.Find() is { } dir ? GameFileSystem.Mount(dir) : null);
    private static readonly Lazy<ParDatabase?> Rules = new(() => Files.Value is { } files ? ParDatabase.Load(files) : null);

    [Theory]
    [InlineData(-1, 0)] // the frame before the first tick
    [InlineData(0, 0)]
    [InlineData(29.5f, 29.5f)] // closing, one frame a tick
    [InlineData(58, 58)]
    [InlineData(59, 58)] // the work: it stands
    [InlineData(558, 58)]
    [InlineData(558.5f, 58.5f)] // opening
    [InlineData(600, 100)]
    [InlineData(616, 116)] // the last frame, held for the tick that completes the building
    [InlineData(617, 116)]
    public void The_dome_closes_stands_while_the_work_goes_on_and_opens(float progress, float frame) =>
        Assert.Equal(frame, new DomeTicks(58, 59).FrameAt(progress, work: 558, lastFrame: 116));

    [Fact]
    public void Exactly_the_UCS_buildings_build_themselves_in_a_dome_that_closes_and_opens()
    {
        if (Files.Value is not { } files || Rules.Value is not { } rules)
        {
            output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
            return;
        }

        // The scaffolds themselves (BuildingType Copula) are entities of the building class too, but nothing is built as one.
        var buildings = rules.Entities.Where(e => e.Model is Building b && b.BuildingType.ToString() != "Copula").ToList();
        var ucs = buildings.Where(e => e.Name.StartsWith("UCSB", StringComparison.Ordinal)).ToList();
        Assert.Equal(23, ucs.Count);
        Assert.All(ucs, e => Assert.True(Ticks(e) is (58, 59) or (64, 65) or (75, 76), $"{e.Name}: {Ticks(e)}"));
        var others = buildings.Except(ucs).ToList();
        Assert.Contains(others, e => e.Name == "EDBPP");
        Assert.Contains(others, e => e.Name == "LCBPP");
        Assert.All(others, e => Assert.Null(Ticks(e)));
        // One of each length, by the scaffold it names.
        Assert.Equal(new DomeTicks(58, 59), Ticks(rules.Find("UCSBPP")));
        Assert.Equal(new DomeTicks(64, 65), Ticks(rules.Find("UCSBBT")));
        Assert.Equal(new DomeTicks(75, 76), Ticks(rules.Find("UCSBFA")));
        Assert.Null(Ticks(rules.Find("UCSUBU1"))); // the builder is no building
        Assert.Null(Ticks(null));

        DomeTicks? Ticks(ParEntity? entity) => ParScaffold.DomeTicksOf(rules, entity, mesh => HeadlessLevel.ClassCFrames(files, mesh));
    }

    [Fact]
    public void A_dome_opens_only_over_the_frames_it_has_left_and_only_when_animated()
    {
        if (Files.Value is not { } files)
        {
            output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
            return;
        }

        var rules = ParDatabase.Load(files); // its own: a flag is changed below
        var plant = rules.Find("UCSBPP");
        Assert.Equal(new DomeTicks(58, 59), ParScaffold.DomeTicksOf(rules, plant, _ => 117));
        Assert.Equal(new DomeTicks(58, 0), ParScaffold.DomeTicksOf(rules, plant, _ => 40)); // a mesh shorter than its closing, or missing
        var scaffold = Assert.IsType<Building>(ParScaffold.Of(rules, plant)?.Model);
        scaffold.CopulaAnimationFlags &= ~CopulaAnimationFlags.Animated;
        Assert.Equal(new DomeTicks(58, 0), ParScaffold.DomeTicksOf(rules, plant, _ => 117));
    }

    [Fact]
    public void The_builders_cranes_take_the_time_of_their_frame_ranges()
    {
        if (Rules.Value is not { } rules)
        {
            output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
            return;
        }

        Assert.Equal((13, 13), ParBuilderArm.Ticks(rules.Find("UCSUBU1"))); // 200 → 213 → 200
        Assert.Equal((19, 19), ParBuilderArm.Ticks(rules.Find("EDUBU1"))); // 101 → 120 → 101
        Assert.Equal((0, 0), ParBuilderArm.Ticks(rules.Find("UCSBPP")));
        Assert.Equal((0, 0), ParBuilderArm.Ticks(null));
    }
}
