using Earth2150.Formats;
using Earth2150.Formats.Par;
using Earth2150.Formats.Wd;
using EarthTool.PAR.Models;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

/// <summary>
/// Which buildings build themselves and how long their scaffolds open, in the installed rules (ParScaffold, issue #99;
/// Simulation StructureStats.BuildsAlone). Needs the original installation.
/// </summary>
public class ScaffoldRulesTests(ITestOutputHelper output)
{
    private static readonly Lazy<ParDatabase?> Rules = new(() => GameInstall.Find() is { } dir ? ParDatabase.Load(GameFileSystem.Mount(dir)) : null);

    [Fact]
    public void Exactly_the_UCS_buildings_build_themselves_after_their_scaffold_has_opened()
    {
        if (Rules.Value is not { } rules)
        {
            output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
            return;
        }

        // The scaffolds themselves (BuildingType Copula) are entities of the building class too, but nothing is built as one.
        var buildings = rules.Entities.Where(e => e.Model is Building b && b.BuildingType.ToString() != "Copula").ToList();
        var ucs = buildings.Where(e => e.Name.StartsWith("UCSB", StringComparison.Ordinal)).ToList();
        Assert.Equal(23, ucs.Count);
        Assert.All(ucs, e => Assert.True(ParScaffold.OpeningTicks(rules, e) is 58 or 64 or 75, $"{e.Name}: {ParScaffold.OpeningTicks(rules, e)}"));
        var others = buildings.Except(ucs).ToList();
        Assert.Contains(others, e => e.Name == "EDBPP");
        Assert.Contains(others, e => e.Name == "LCBPP");
        Assert.All(others, e => Assert.Null(ParScaffold.OpeningTicks(rules, e)));
        // One of each length, by the scaffold it names.
        Assert.Equal(58, ParScaffold.OpeningTicks(rules, rules.Find("UCSBPP")));
        Assert.Equal(64, ParScaffold.OpeningTicks(rules, rules.Find("UCSBBT")));
        Assert.Equal(75, ParScaffold.OpeningTicks(rules, rules.Find("UCSBFA")));
        Assert.Null(ParScaffold.OpeningTicks(rules, rules.Find("UCSUBU1"))); // the builder is no building
        Assert.Null(ParScaffold.OpeningTicks(rules, null));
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
