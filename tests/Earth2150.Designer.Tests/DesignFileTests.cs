using Earth2150.Formats.Par;
using Earth2150.UI.Designer;
using Xunit;

namespace Earth2150.Designer.Tests;

/// <summary>user://designs.json format (no game data needed).</summary>
public class DesignFileTests
{
    [Fact]
    public void Designs_round_trip()
    {
        var designs = new[]
        {
            new CustomDesign(ParFaction.ED, "Kaukasus Laser", "EDUHT3 # EDWHL3@EDWSL3"),
            new CustomDesign(ParFaction.UCS, "Jäger \"Nord\"", "UCSUBL1 # UCSWBHP3@UCSWSSP2 UCSWSSP2"),
            new CustomDesign(ParFaction.LC, "Mond", "LCUMO3 # LCWSS2"),
        };
        var json = DesignFile.Serialize(designs);
        var warnings = new List<string>();
        Assert.Equal(designs, DesignFile.Parse(json, warnings));
        Assert.Empty(warnings);
        Assert.Contains("\"version\": 1", json);
    }

    [Fact]
    public void Broken_entries_are_skipped_with_a_warning()
    {
        const string json = """
            {"version":1,"designs":[
              {"faction":"ED","name":"Pamir","blueprint":"EDUST1 # EDWCA1"},
              {"faction":"ED","name":"Pamir 2","blueprint":"EDUST1 # EDWCA1"},
              {"faction":"Neutral","name":"x","blueprint":"EDUST1 # EDWCA1"},
              {"faction":"XX","name":"x","blueprint":"EDUST1 # EDWCA1"},
              {"faction":"LC","name":"","blueprint":"LCULU1 # LCWCH1"},
              {"faction":"LC","name":"Lunar","blueprint":42},
              "nonsense"
            ]}
            """;
        var warnings = new List<string>();
        var designs = DesignFile.Parse(json, warnings);
        Assert.Equal([new CustomDesign(ParFaction.ED, "Pamir", "EDUST1 # EDWCA1")], designs);
        Assert.Equal(6, warnings.Count);

        warnings.Clear();
        Assert.Empty(DesignFile.Parse("{ not json", warnings));
        Assert.Single(warnings);
        Assert.Empty(DesignFile.Parse("{\"version\":1}", warnings));
    }
}
