using Earth2150.Formats;
using Earth2150.Formats.Mis;
using Earth2150.Formats.Par;
using Earth2150.Formats.Wd;
using EarthTool.PAR.Models;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

/// <summary>
/// The original data the add-on and battery rules rest on (Simulation.SimWorld.AddOns, docs/formats/PAR.md "Economy and
/// production rules"): the masters and their add-ons, the power values, the battery's day of energy, the add-ons kept out
/// of the build menus, and the levels' links from add-ons to their masters. Needs the original installation.
/// </summary>
public class EconomyRulesTests(ITestOutputHelper output)
{
    private sealed record Install(GameFileSystem Fs, ParDatabase Rules);

    private static readonly Lazy<Install?> Game = new(() =>
    {
        var dir = GameInstall.Find();
        if (dir == null)
            return null;
        var fs = GameFileSystem.Mount(dir);
        return new Install(fs, ParDatabase.Load(fs));
    });

    private Install? Require()
    {
        if (Game.Value == null)
            output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
        return Game.Value;
    }

    private static Building Building(ParDatabase rules, string name) =>
        Assert.IsType<Building>(rules.Find(name)?.Model);

    [Theory]
    [InlineData("LCBPP", "SolarPower", 0, "LCBSB", 10, 100)]
    [InlineData("UCSBPP", "PowerPlant", 400, "UCSBPR", 4, 200)]
    public void Power_plants_take_their_add_ons(string master, string type, int ownPower, string addOn, int count, int addOnPower)
    {
        if (Require() is not { } game)
            return;
        var plant = Building(game.Rules, master);
        Assert.Equal(type, plant.BuildingType.ToString());
        Assert.Equal(ownPower, plant.PowerLevel);
        Assert.Equal(addOn, plant.SlaveBuildingId.Trim());
        Assert.Equal(count, plant.MaxSubBuildingCount);
        var slave = Building(game.Rules, addOn);
        Assert.Equal(addOnPower, slave.PowerLevel);
        // Never in a build menu: the add-ons need a topic that cannot be researched (RES_*_NOT_FOR_BUILD).
        var research = game.Rules.Find(addOn)!.RequiredResearch;
        Assert.NotEmpty(research);
        Assert.All(research, id => Assert.True(game.Rules.Research.First(r => r.Id == id).IsSelfReferencing));
    }

    [Fact]
    public void The_battery_holds_a_day_of_500_power()
    {
        if (Require() is not { } game)
            return;
        var battery = Building(game.Rules, "LCBBA");
        Assert.Equal("EnergyBattery", battery.BuildingType.ToString());
        Assert.Equal(500, battery.FullEnergyPowerInDay);
        Assert.Equal(500L << 14, (long)battery.FullEnergyPowerInDay * Simulation.SimWorld.TicksPerDay);
    }

    [Fact]
    public void Levels_link_their_add_ons_to_masters()
    {
        if (Require() is not { } game)
            return;
        var masters = new Dictionary<string, string> { ["LCBSB"] = "LCBPP", ["UCSBPR"] = "UCSBPP", ["EDBSI"] = "EDBBC", ["UCSBPC"] = "UCSBPB" };
        var total = masters.Keys.ToDictionary(k => k, _ => 0);
        var linked = masters.Keys.ToDictionary(k => k, _ => 0);
        var perMaster = new Dictionary<(string Level, int X, int Y), int>();
        foreach (var entry in game.Fs.List("levels\\", ".lnd"))
        {
            var level = Path.GetFileNameWithoutExtension(entry.Name);
            var mis = MisFile.Load(game.Fs, level);
            var at = mis.Objects.GroupBy(o => (o.X, o.Y, o.Layer)).ToDictionary(g => g.Key, g => g.First());
            foreach (var o in mis.Objects.Where(o => masters.ContainsKey(o.Type)))
            {
                total[o.Type]++;
                if (o.LinkA is { } link && at.TryGetValue((link.X, link.Y, o.Layer), out var master) && master.Type == masters[o.Type])
                {
                    linked[o.Type]++;
                    perMaster[(level, link.X, link.Y)] = perMaster.GetValueOrDefault((level, link.X, link.Y)) + 1;
                }
            }
        }

        output.WriteLine(string.Join(", ", masters.Keys.Select(k => $"{k} {linked[k]}/{total[k]}")));
        Assert.Equal(611, total["LCBSB"]);
        Assert.Equal(540, linked["LCBSB"]);
        Assert.Equal(203, total["UCSBPR"]);
        Assert.Equal(200, linked["UCSBPR"]);
        // No level gives a master more than the largest MaxSubBuildingCount (10, the solar power plant).
        Assert.True(perMaster.Values.Max() <= 10, $"{perMaster.MaxBy(e => e.Value)}");
    }
}
