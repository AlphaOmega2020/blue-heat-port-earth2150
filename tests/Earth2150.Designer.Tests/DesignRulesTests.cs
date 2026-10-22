using Earth2150.Formats;
using Earth2150.Formats.Par;
using Earth2150.Formats.Wd;
using Earth2150.UI.Designer;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Designer.Tests;

/// <summary>Slot and part compatibility rules of the unit designer against the original data (skipped without an install).</summary>
public class DesignRulesTests(ITestOutputHelper output)
{
    private sealed record Install(ParDatabase Rules, IReadOnlyList<ObjDefEntry> Loadouts);

    private static readonly Lazy<Install?> Game = new(() =>
    {
        var dir = GameInstall.Find();
        if (dir == null)
            return null;
        using var fs = GameFileSystem.Mount(dir);
        return new Install(ParDatabase.Load(fs), ObjDefFile.Load(fs));
    });

    private bool TryGame(out DesignRules rules, out IReadOnlyList<ObjDefEntry> loadouts)
    {
        var game = Game.Value;
        rules = game == null ? null! : new DesignRules(game.Rules);
        loadouts = game?.Loadouts ?? [];
        if (game != null)
            return true;
        output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
        return false;
    }

    private static string Blueprint(ObjDefEntry entry) =>
        entry.Name + " # " + string.Join(" ", entry.Mounts.Select(m => m.SubWeapon == null ? m.Weapon : $"{m.Weapon}@{m.SubWeapon}"));

    [Fact]
    public void Every_objdef_loadout_is_a_legal_design()
    {
        if (!TryGame(out var rules, out var loadouts))
            return;

        var designs = loadouts.Where(l => l.Mounts.Count > 0).Select(Blueprint).Distinct().ToList();
        var mounts = loadouts.Where(l => l.Mounts.Count > 0).Sum(l => l.Mounts.Count);
        var subMounts = loadouts.Sum(l => l.Mounts.Count(m => m.SubWeapon != null));
        var illegal = designs.Where(d => !rules.IsLegal(d, requireAvailable: false)).ToList();
        foreach (var design in illegal)
            output.WriteLine($"ILLEGAL {design}: {string.Join(", ", rules.Check(design, requireAvailable: false))}");
        Assert.Empty(illegal);

        // Mission-only samples (NOT_FOR_BUILD chassis and weapons) are legal combinations that can never be produced.
        var unavailable = designs.Where(d => !rules.IsLegal(d)).ToList();
        output.WriteLine($"{designs.Count} distinct loadouts ({mounts} mounts, {subMounts} sub-mounts) legal; " +
                         $"{designs.Count - unavailable.Count} buildable, never available: {string.Join(", ", unavailable)}");
        Assert.All(unavailable, d => Assert.Contains(rules.Check(d), i => i.Problem == DesignProblem.NeverAvailable));
        Assert.True(designs.Count - unavailable.Count >= 70);
    }

    [Fact]
    public void Air_weapons_keep_their_size_class()
    {
        if (!TryGame(out var rules, out _))
            return;

        // Light helicopter (slot 0x5): guns and light rockets, no bombs. Bomber (0x9): bombs and heavy rockets, no guns.
        Assert.True(rules.IsLegal("EDUA11 # EDWAC1"));
        Assert.Contains(rules.Check("EDUA11 # EDWAB1"), i => i.Problem == DesignProblem.DoesNotFit);
        Assert.True(rules.IsLegal("EDUA31 # EDWAB1"));
        Assert.Contains(rules.Check("EDUA31 # EDWAC1"), i => i.Problem == DesignProblem.DoesNotFit);
        // The air container (plug 0x401) only fits the transport helicopter Thor (slot 0x409).
        Assert.True(rules.IsLegal("EDUA41 # EDSACA1"));
        Assert.Contains(rules.Check("EDUA31 # EDSACA1"), i => i.Problem == DesignProblem.DoesNotFit);
        // Ground parts never fit air slots and vice versa.
        Assert.Contains(rules.Check("EDUA11 # EDWCH1"), i => i.Problem == DesignProblem.DoesNotFit);
        Assert.Contains(rules.Check("EDUMT1 # EDWAC1"), i => i.Problem == DesignProblem.DoesNotFit);
    }

    [Fact]
    public void Sub_parts_go_on_sub_slots_only()
    {
        if (!TryGame(out var rules, out _))
            return;

        var heavyCannon = rules.Rules.Get("EDWHC2");
        var subs = rules.SubPartsFor(heavyCannon).Select(p => p.Name).ToList();
        output.WriteLine("EDWHC2 sub-parts: " + string.Join(" ", subs));
        Assert.Contains("EDBANNER", subs);
        Assert.Contains("EDWSR2", subs);
        Assert.DoesNotContain("EDWHL1", subs);
        Assert.Empty(rules.SubPartsFor(rules.Rules.Get("EDWCH1")));

        Assert.True(rules.IsLegal("EDUHT3 # EDWHL3@EDWSL3"));
        Assert.Contains(rules.Check("EDUHT3 # EDWMR3@EDWSL3"), i => i.Problem == DesignProblem.NoSubSlot);
        Assert.Contains(rules.Check("EDUHT3 # EDWHC2@EDWHL1"), i => i.Problem == DesignProblem.SubDoesNotFit);
        Assert.Contains(rules.Check("EDUHT3 # EDWHC2@EDWSR2@EDBANNER"), i => i.Problem == DesignProblem.NoSubSlot);
    }

    [Fact]
    public void Factions_slots_and_building_parts_are_enforced()
    {
        if (!TryGame(out var rules, out _))
            return;

        Assert.Contains(rules.Check("EDUST1 # UCSWTCH1"), i => i.Problem == DesignProblem.WrongFaction);
        Assert.Contains(rules.Check("EDUMT1 # EDCCH1"), i => i.Problem == DesignProblem.DoesNotFit);
        Assert.Contains(rules.Check("EDUMT1 # EDCANTI"), i => i.Problem == DesignProblem.NeverAvailable);
        Assert.Contains(rules.Check("EDUMT1 # EDCBU1"), i => i.Problem == DesignProblem.NotAPart);
        Assert.Contains(rules.Check("EDUMT1 # EDWCH1 EDWCH1"), i => i.Problem == DesignProblem.TooManyMounts);
        Assert.Contains(rules.Check("EDUMT1"), i => i.Problem == DesignProblem.EmptyMainSlot);
        Assert.Contains(rules.Check("EDUBU1 # EDWCH1"), i => i.Problem == DesignProblem.NotDesignable);
        Assert.True(rules.IsLegal("EDUBT2 # EDWHL3@EDWSL3"), "trailing slots may stay empty");
        // No tower weapon (EDC*, UCSC*, LCC*) fits a unit slot that can ever be built.
        foreach (var faction in new[] { ParFaction.ED, ParFaction.UCS, ParFaction.LC })
        {
            foreach (var chassis in rules.Chassis(faction))
            {
                for (var s = 0; s < DesignRules.SlotsOf(chassis).Count; s++)
                    Assert.DoesNotContain(rules.PartsFor(chassis, s), p => p.Name.StartsWith(faction + "C", StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public void Every_designable_chassis_has_parts_for_every_slot()
    {
        if (!TryGame(out var rules, out _))
            return;

        foreach (var faction in new[] { ParFaction.ED, ParFaction.UCS, ParFaction.LC })
        {
            var chassis = rules.Chassis(faction);
            output.WriteLine($"{faction}: {chassis.Count} chassis, {rules.LineHeads(chassis).Count} lines, {rules.Parts(faction).Count} parts");
            Assert.NotEmpty(chassis);
            foreach (var c in chassis)
            {
                var slots = DesignRules.SlotsOf(c);
                for (var s = 0; s < slots.Count; s++)
                {
                    var parts = rules.PartsFor(c, s);
                    output.WriteLine($"  {c.Name,-9} slot {s + 1} 0x{slots[s]:X}: {string.Join(" ", rules.LineHeads(parts).Select(p => p.Name))}");
                    Assert.NotEmpty(parts);
                }
            }
        }
    }

    [Fact]
    public void Upgrade_lines_follow_the_par_groups()
    {
        if (!TryGame(out var rules, out _))
            return;

        Assert.Equal(["EDUST1", "EDUST2", "EDUST3"], rules.Line(rules.Rules.Get("EDUST2")).Select(e => e.Name));
        Assert.Equal(["EDWSR1", "EDWSR2", "EDWSR3"], rules.Line(rules.Rules.Get("EDWSR1")).Select(e => e.Name));
        Assert.Equal("EDUST2", rules.Best(rules.Rules.Get("EDUST1"), e => e.Name != "EDUST3").Name);
        Assert.Equal("EDUHT1", rules.Best(rules.Rules.Get("EDUHT3"), _ => false).Name);
        Assert.Equal(["SMALLGENED", "MEDIUMGENED"], rules.ShieldOptions(rules.Rules.Get("EDUHT1")).Select(e => e.Name));
        Assert.Empty(rules.ShieldOptions(rules.Rules.Get("EDUST1")));
    }
}
