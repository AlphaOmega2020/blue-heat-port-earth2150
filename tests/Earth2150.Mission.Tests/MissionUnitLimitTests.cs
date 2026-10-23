using Earth2150.Formats;
using Earth2150.Formats.Par;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;
using Earth2150.Simulation;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

/// <summary>
/// The missions that set a military unit limit (SetMilitaryUnitsLimit: UCS 114-153, ED 215-265, LC 331-362) with the
/// original's limit switched on (Simulation.SimWorld.OriginalUnitLimit): they start and run their first minute without a
/// script fault, the local player's budget is what the script set (10,000-40,000 CR), and the units the level placed do
/// not count against it; without the option nothing limits anyone. Headless levels (no weapons on the units). Needs the
/// original installation.
/// </summary>
public class MissionUnitLimitTests(ITestOutputHelper output)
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

    private static readonly string[] Missions =
    [
        "!114", "!121", "!123", "!131", "!141", "!143", "!144", "!151", "!152", "!153",
        "!215", "!232", "!234", "!253", "!254", "!263", "!265",
        "!331", "!341", "!343", "!344", "!351", "!354", "!361", "!362",
    ];

    [Fact]
    public void Missions_with_a_unit_limit_run_with_the_original_limit()
    {
        if (Game.Value is not { } game)
        {
            output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
            return;
        }

        var faults = new List<string>();
        var limited = 0;
        foreach (var level in Missions.Where(l => game.Fs.Exists($"Levels\\{l}.mis")))
        {
            var (world, mission) = HeadlessLevel.Load(game.Fs, game.Rules, level);
            world.OriginalUnitLimit = true;
            var runtime = MissionRuntime.Create(world, game.Fs, mission, level, new MissionContext
            {
                Catalog = game.Catalog, Language = game.Language, Rules = game.Rules, Difficulty = 1, Log = _ => { },
            });
            for (var t = 0; t < 60 * SimWorld.TicksPerSecond && !runtime.Ended; t++)
            {
                world.Step();
                runtime.Tick();
            }

            var local = runtime.LocalPlayer;
            var state = world.Scripting.Player(local);
            var left = world.MilitaryLimitLeft(local);
            output.WriteLine($"{level}: player {local} limit {(state.MilitaryUnitsLimitEnabled ? state.MilitaryUnitsLimit : 0)}, left {left?.ToString() ?? "none"}, " +
                             $"faults {runtime.Faults.Count}");
            faults.AddRange(runtime.Faults.Select(f => $"{level}: {f}"));
            if (state is { MilitaryUnitsLimitEnabled: true, MilitaryUnitsLimit: >= 10000 and <= 40000 })
            {
                limited++;
                Assert.Equal(state.MilitaryUnitsLimit, left); // the level's own units do not count
            }

            world.OriginalUnitLimit = false;
            Assert.Null(world.MilitaryLimitLeft(local));
        }

        Assert.Empty(faults);
        Assert.True(limited >= 15, $"only {limited} missions set a limit for the local player");
    }
}
