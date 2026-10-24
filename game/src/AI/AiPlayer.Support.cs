using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;

namespace Earth2150.AI;

/// <summary>
/// Repair and supply for the computer player (Simulation SimWorld.Support), kept apart from the economy and military
/// planning and called through small hooks (marked "repair/supply hook" in Economy, Production and Research):
/// <list type="bullet">
/// <item>Ammunition weapons are refilled only by supply, so once a few armed units carry ammunition weapons the AI
/// builds one supply centre near home (Versorgungsdepot / Aero-Versorgungszentrum) and keeps one supply transporter per
/// army group of 8 such units (at most 3). The transporters work on their own: they serve units that ask for
/// ammunition and reload at the depot.</item>
/// <item>With an army of 6 or more it researches the repair unit (RepTure) and keeps one repair unit per 12 armed units
/// (at most 3), while affordable. Repair units repair damaged units and buildings near them on their own, so they help
/// at home where damaged units fall back to.</item>
/// </list>
/// LC has no repair unit (its units regenerate). Everything here is deterministic (ordered queries, no randomness).
/// </summary>
public sealed partial class AiPlayer
{
    private const int UnitsPerTransporter = 8;
    private const int MaxTransporters = 3;
    private const int UnitsPerRepairer = 12;
    private const int MaxRepairers = 3;

    /// <summary>Tick a support unit was last chosen (queued orders show in the factories only after the next step).</summary>
    private int _supportChosenTick = -1;
    private AiBuildingOption? _supplyCenterOption;
    private bool _supplyCenterLooked;

    /// <summary>The faction's supply centre as a building option (the catalog leaves it out of the generic kinds).</summary>
    private AiBuildingOption? SupplyCenterOption()
    {
        if (_supplyCenterLooked)
            return _supplyCenterOption;
        _supplyCenterLooked = true;
        var entity = GameAssets.Rules.OfCategory(ParCategory.Building, Catalog.Faction)
            .Where(e => e.Model is EarthTool.PAR.Models.Building b && b.BuildingType.ToString() == "SupplyCenter" && (e.Cost ?? 0) > 0)
            .OrderBy(e => e.Cost).ThenBy(e => e.Name, StringComparer.Ordinal).FirstOrDefault();
        if (entity == null)
            return null;
        var blueprint = RulesAdapter.BuildingBlueprint(entity.Name, []);
        _supplyCenterOption = new AiBuildingOption(entity.Name, blueprint, RulesAdapter.ForBlueprint(blueprint), AiBuildingKind.SupplyCenter, "SupplyCenter");
        return _supplyCenterOption;
    }

    private int AmmoArmy() => _army.Count(u => SimWorld.AmmoOf(u).Max > 0);

    private bool HasSupplyCenter(bool finished) =>
        _structures.Any(s => KindOf(s) == AiBuildingKind.SupplyCenter && (!finished || !s.UnderConstruction)) ||
        (!finished && _pending.Any(p => p.Kind == AiBuildingKind.SupplyCenter));

    /// <summary>repair/supply hook (PlanBuildings): one supply centre near home once the army uses ammunition.</summary>
    private void SupportBuildWants(List<Func<BuildResult>> wants, int factories, bool baseBuildings)
    {
        if (!baseBuildings || factories == 0 || Minutes < 3 || AmmoArmy() < 3 || HasSupplyCenter(finished: false))
            return;
        if (SupplyCenterOption() is not { } option || !BuildingPermitted(option.Name) || _money < option.Cost + 1000)
            return;
        wants.Add(() =>
        {
            var built = TryBuild(option, HomeOffset(-3), 18);
            if (built)
                Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s builds a supply centre ({option.Name})");
            return Result(built, option);
        });
    }

    /// <summary>
    /// repair/supply hook (ThinkProduction): the next supply transporter or repair unit to queue, or null. Counts units
    /// alive plus those already queued in <paramref name="factories"/>.
    /// </summary>
    private string? NextSupportUnit(int budget)
    {
        GuideStealthUnits(); // screamer units go with the army (AiPlayer.Stealth.cs)
        if (budget <= 0 || _supportChosenTick == World.Tick)
            return null;
        int transporters = 0, repairers = 0;
        foreach (var unit in World.Units)
        {
            if (!unit.IsAlive || unit.Owner != Player)
                continue;
            if (unit.Stats.Supply != null)
                transporters++;
            else if (unit.Stats.Repair != null)
                repairers++;
            foreach (var queued in unit.ProductionQueue)
            {
                var stats = Catalog.Stats(queued);
                if (stats.Supply != null)
                    transporters++;
                else if (stats.Repair != null)
                    repairers++;
            }
        }

        var transporter = CanBuildSupplyUnits ? TransporterDesign() : null;
        if (transporter != null && HasSupplyCenter(finished: true) &&
            transporters < Math.Min(MaxTransporters, Math.Max(1, AmmoArmy() / UnitsPerTransporter)) && Affordable(transporter, budget))
        {
            _supportChosenTick = World.Tick;
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s queues supply transporter {transporter} ({transporters} so far)");
            return transporter;
        }


        var repairer = CanBuildRepairers ? RepairDesign() : null;
        if (repairer != null && Meets(Catalog.Stats(repairer)) && _army.Count >= 6 &&
            repairers < Math.Min(MaxRepairers, _army.Count / UnitsPerRepairer + 1) && Affordable(repairer, budget))
        {
            _supportChosenTick = World.Tick;
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s queues repair unit {repairer} ({repairers} so far)");
            return repairer;
        }

        return NextStealthUnit(budget); // aiBuildScreamers (AiPlayer.Stealth.cs)
    }

    /// <summary>Cheap enough: the unit plus the reserve still leave money for the army.</summary>
    private bool Affordable(string blueprint, int budget) => Catalog.Stats(blueprint).Cost * 2 <= budget;

    private string? TransporterDesign() => Catalog.Faction switch
    {
        ParFaction.ED => "EDUAS1",
        ParFaction.UCS => "UCSUAS1",
        ParFaction.LC => "LCUAS1",
        _ => null,
    } is { } name && GameAssets.Rules.Find(name) != null ? name : null;

    /// <summary>The faction's repair unit with its best researched repairer (ED Taiga, UCS Tiger), or null (LC).</summary>
    private string? RepairDesign()
    {
        var (chassis, part) = Catalog.Faction switch
        {
            ParFaction.ED => ("EDUOH1", "EDREPAIR"),
            ParFaction.UCS => ("UCSUSL1", "UCSREPAIR"),
            _ => ("", ""),
        };
        if (chassis.Length == 0 || GameAssets.Rules.Find(chassis) == null)
            return null;
        var upgraded = $"{chassis} # {part}2";
        return GameAssets.Rules.Find(part + "2") != null && Meets(Catalog.Stats(upgraded)) ? upgraded : $"{chassis} # {part}1";
    }

    /// <summary>repair/supply hook (ThinkResearch): the repair unit's topics once the army is 6 strong and 8 minutes in.</summary>
    private int? NextSupportResearch()
    {
        if (Minutes < 8 || _army.Count < 6 || RepairDesign() is not { } repairer || Meets(Catalog.Stats(repairer)))
            return NextStealthResearch(); // the screamer (AiPlayer.Stealth.cs)
        return MissingResearch(Catalog.Stats(repairer).RequiredResearch)?.Where(id => World.CanResearch(Player, id)).Select(id => (int?)id).FirstOrDefault();
    }
}
