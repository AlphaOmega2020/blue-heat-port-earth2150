using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;

namespace Earth2150.AI;

/// <summary>
/// Screamers and shadow generators for the computer player (Simulation SimWorld.Stealth), by its feature bits
/// (Earth2150.exe, the AI's tick 0x582A19-0x582D31):
/// <list type="bullet">
/// <item>aiBuildScreamers (0x40000): every 20 ticks the original checks its design of kind 3 and queues one more unit of
/// it while its platoon units without a screamer outnumber the screamer units it has queued and none is pending. The
/// original's ready-made screamer unit is objdef's "EDUOH1: EDSCREAMER1" (an unarmed Taiga), so only ED has one. The port
/// keeps one per 8 armed units (at most 3), researches the screamer once the army is 8 strong and 10 minutes in, and lets
/// each idle one escort the nearest armed unit, so its jamming and detection go with the army.</item>
/// <item>aiBuildShadows (0x20000): the original's check divides the tick by 10 and compares the remainder with 10
/// (0x582A0F), which never holds, so its computer players never build shadow generators. The port keeps that.</item>
/// </list>
/// Deterministic like the rest of the AI (ordered queries, no randomness).
/// </summary>
public sealed partial class AiPlayer
{
    private const int UnitsPerScreamer = 8;
    private const int MaxScreamers = 3;

    private bool CanBuildScreamers => Allowed(AiFeatures.BuildScreamers);

    private static bool IsScreamer(UnitStats stats) => stats.Sensor is { JamRange: > 0 } && stats.Weapons.Count == 0;

    /// <summary>The faction's screamer unit with its best researched screamer (ED Taiga EDUOH1, objdef), or null.</summary>
    private string? ScreamerDesign()
    {
        if (Catalog.Faction != ParFaction.ED || GameAssets.Rules.Find("EDUOH1") == null)
            return null;
        for (var level = 3; level >= 1; level--)
        {
            var design = $"EDUOH1 # EDSCREAMER{level}";
            if (GameAssets.Rules.Find($"EDSCREAMER{level}") != null && (level == 1 || Meets(Catalog.Stats(design))))
                return design;
        }

        return null;
    }

    /// <summary>
    /// repair/supply hook (NextSupportUnit): the next screamer unit to queue, or null. Counts units alive plus those
    /// already queued.
    /// </summary>
    private string? NextStealthUnit(int budget)
    {
        if (!CanBuildScreamers || _army.Count < UnitsPerScreamer || ScreamerDesign() is not { } design || !Meets(Catalog.Stats(design)))
            return null;
        var screamers = 0;
        foreach (var unit in World.Units)
        {
            if (!unit.IsAlive || unit.Owner != Player)
                continue;
            if (IsScreamer(unit.Stats))
                screamers++;
            screamers += unit.ProductionQueue.Count(queued => IsScreamer(Catalog.Stats(queued)));
        }

        if (screamers >= Math.Min(MaxScreamers, _army.Count / UnitsPerScreamer) || !Affordable(design, budget))
            return null;
        _supportChosenTick = World.Tick;
        Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s queues screamer {design} ({screamers} so far)");
        return design;
    }

    /// <summary>repair/supply hook (NextSupportResearch): the screamer's topics once the army is 8 strong and 10 minutes in.</summary>
    private int? NextStealthResearch()
    {
        if (!CanBuildScreamers || Minutes < 10 || _army.Count < UnitsPerScreamer || ScreamerDesign() is not { } design || Meets(Catalog.Stats(design)))
            return null;
        return MissingResearch(Catalog.Stats(design).RequiredResearch)?.Where(id => World.CanResearch(Player, id)).Select(id => (int?)id).FirstOrDefault();
    }

    /// <summary>Idle screamer units escort the nearest armed ground unit, so they go along with the army.</summary>
    private void GuideStealthUnits()
    {
        foreach (var unit in World.Units)
        {
            if (!unit.IsAlive || unit.Owner != Player || !IsScreamer(unit.Stats) || unit.Order != UnitOrder.Idle || unit.IsMoving || unit.IsJammed)
                continue;
            var escorted = _army.Where(a => a.Stats.Movement is MovementClass.Ground or MovementClass.Hover && a.Layer == unit.Layer)
                .OrderBy(a => Distance(a, unit.Position.Cell)).ThenBy(a => a.Id).FirstOrDefault();
            if (escorted == null || !Order(new EscortCommand(Player, [unit.Id], escorted.Id)))
                return;
        }
    }
}
