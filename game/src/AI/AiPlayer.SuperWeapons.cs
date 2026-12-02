using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;
using Earth2150.World;

namespace Earth2150.AI;

/// <summary>
/// The computer player's mass-destruction weapons, after the original's AI ("super attack", feature bit 0x80000;
/// Earth2150.exe 0x580830 and 0x580B30, read 2026-10-22):
/// <list type="bullet">
/// <item>Building (every 200 ticks in the original): ED and UCS build one missile or plasma control centre and fill it
/// up to 4 silos or cannons; LC builds weather control centres up to 4. The port starts once the game is a while old
/// (<see cref="SuperStartMinutes"/>), researches what the centre needs first (and ED the ballistic missile), and ED
/// keeps a supply centre and a transporter for its silos.</item>
/// <item>Firing (with every attack check, needs aiControlOffense): a ready silo or cannon of the first centre, or a
/// fully charged weather control (a thunderstorm in the seasons with rain, a meteor shower in the volcanic ones),
/// at the preferred target building types of the script, else the enemy's power plants, then its solar power plants,
/// then whatever of the enemy it knows.</item>
/// </list>
/// Deterministic like the rest of the AI (ordered queries, no randomness).
/// </summary>
public sealed partial class AiPlayer
{
    /// <summary>Ticks between the super weapon decisions (the original builds every 200 ticks).</summary>
    private const int SuperThinkTicks = 200;

    private int _nextSuperTick;
    private readonly List<(int Master, int Tick)> _pendingSuperAddOns = [];
    private AiBuildingOption? _superOption;
    private bool _superLooked;

    /// <summary>Minutes into the game before the AI goes for its super weapon (port: the original builds it as soon as it can).</summary>
    private int SuperStartMinutes => Difficulty switch { AiDifficulty.Easy => 20, AiDifficulty.Normal => 14, _ => 10 };

    private bool CanBuildSuperWeapon => Allowed(AiFeatures.BuildSuperAttack) && CanBuildBase;
    private bool CanFireSuperWeapon => Allowed(AiFeatures.BuildSuperAttack) && CanAttack;

    /// <summary>The faction's super weapon centre (BBC, plasma control, weather control) as a building option, or null.</summary>
    private AiBuildingOption? SuperOption()
    {
        if (_superLooked)
            return _superOption;
        _superLooked = true;
        var type = Catalog.Faction switch
        {
            ParFaction.ED => "BBC",
            ParFaction.UCS => "PlasmaControl",
            ParFaction.LC => "WeatherControl",
            _ => null,
        };
        var entity = type == null ? null : GameAssets.Rules.OfCategory(ParCategory.Building, Catalog.Faction)
            .Where(e => e.Model is EarthTool.PAR.Models.Building b && b.BuildingType.ToString() == type && (e.Cost ?? 0) > 0)
            .OrderBy(e => e.Name, StringComparer.Ordinal).FirstOrDefault();
        if (entity == null)
            return null;
        var blueprint = RulesAdapter.BuildingBlueprint(entity.Name, []);
        _superOption = new AiBuildingOption(entity.Name, blueprint, RulesAdapter.ForBlueprint(blueprint), AiBuildingKind.Tower, type!);
        return _superOption;
    }

    private List<Unit> SuperCentres() =>
        _structures.Where(s => s.Stats.Structure?.Super?.Kind is SuperWeaponKind.MissileControl or SuperWeaponKind.PlasmaControl or SuperWeaponKind.WeatherControl)
            .OrderBy(s => s.Id).ToList();

    /// <summary>How many centres the original's AI keeps: LC four weather control centres, ED and UCS one centre (0x580830).</summary>
    private int SuperCentresWanted => Catalog.Faction == ParFaction.LC ? 4 : 1;

    /// <summary>Called from Think after the offence: research, buildings and shots of the super weapons.</summary>
    private void ThinkSuperWeapons()
    {
        if (World.Tick < _nextSuperTick)
            return;
        _nextSuperTick = World.Tick + SuperThinkTicks;
        if (CanFireSuperWeapon)
            FireSuperWeapons();
        if (CanBuildSuperWeapon && Minutes >= SuperStartMinutes)
            BuildSuperWeapons();
    }

    /// <summary>Research hook (ThinkResearch): the centre's topics once it is time, then ED's ballistic missile.</summary>
    private int? NextSuperResearch()
    {
        if (!CanBuildSuperWeapon || Minutes < SuperStartMinutes - 5 || SuperOption() is not { } option || _money < 2500)
            return null;
        IEnumerable<int> wanted = option.Stats.RequiredResearch;
        // ED: the silos' missile (MIS_HR4 needs RES_ED_MHR4 and the shells before it) once the centre stands.
        if (Catalog.Faction == ParFaction.ED && SuperCentres().Count > 0 && RulesAdapter.MissileOf("MIS_HR4") != null &&
            GameAssets.Rules.Find("MIS_HR4") is { } missile)
            wanted = wanted.Concat(missile.RequiredResearch);
        return MissingResearch(wanted.ToArray())?.Where(id => World.CanResearch(Player, id)).Select(id => (int?)id).FirstOrDefault();
    }

    private void BuildSuperWeapons()
    {
        if (_commandsLeft <= 0 || SuperOption() is not { } option || !BuildingPermitted(option.Name))
            return;
        var centres = SuperCentres();
        // The centre (LC: up to four), one at a time, behind home.
        if (centres.Count < SuperCentresWanted && centres.All(c => !c.UnderConstruction) && Meets(option.Stats) &&
            _money >= option.Cost + 2500 && Building < 2)
        {
            if (TryBuild(option, HomeOffset(-5), 20))
            {
                Counters.BuildingsPlaced++;
                Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s builds its super weapon {option.Name} ({centres.Count + 1})");
            }

            return;
        }

        // Silos and plasma cannons, one at a time per centre.
        _pendingSuperAddOns.RemoveAll(p => World.Tick > p.Tick + 3);
        foreach (var centre in centres.Where(c => !c.UnderConstruction && c.Stats.Structure is { AddOn: not null } && World.AddOnRoom(c) > 0))
        {
            var type = centre.Stats.Structure!.AddOn!;
            var blueprint = RulesAdapter.BuildingBlueprint(type, []);
            var stats = Catalog.Stats(blueprint);
            if (World.AddOnsOf(centre).Any(a => a.UnderConstruction) || _pendingSuperAddOns.Any(p => p.Master == centre.Id) || _money < stats.Cost + 2000)
                continue;
            if (AddOnSite(centre, blueprint, stats) is not { } site)
                continue;
            if (!Order(new AddOnCommand(Player, centre.Id, site.X, site.Y, Catalog.SimHeading(BuildingHeading))))
                return;
            _pendingSuperAddOns.Add((centre.Id, World.Tick));
            foreach (var c in site.Cells)
                _reserved.Add(c);
            _money -= stats.Cost;
            Counters.BuildingsPlaced++;
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s adds {type} to {centre.TypeId.Split('#')[0].Trim()}");
            return;
        }

        // ED: silos are loaded by supply transporters, which load at a supply centre (the transporter itself comes from
        // the support hook, NextSupportUnit, once a centre stands).
        if (Catalog.Faction == ParFaction.ED && centres.Any(c => World.AddOnsOf(c).Any()) && !HasSupplyCenter(finished: false) && CanBuildSupplyCentre &&
            SupplyCenterOption() is { } supply && BuildingPermitted(supply.Name) && _money >= supply.Cost + 1000 && TryBuild(supply, HomeOffset(-3), 18))
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s builds a supply centre for its silos ({supply.Name})");
    }

    private void FireSuperWeapons()
    {
        var centres = SuperCentres().Where(c => !c.UnderConstruction).ToList();
        if (centres.Count == 0 || SuperTarget() is not { } target)
            return;
        var (x, y) = target.Position.Cell;
        foreach (var centre in centres)
        {
            if (_commandsLeft <= 0)
                return;
            switch (centre.Stats.Structure!.Super!.Kind)
            {
                case SuperWeaponKind.MissileControl or SuperWeaponKind.PlasmaControl when World.SuperReadiness(centre).Ready > 0:
                    if (World.SuperFireProblem(centre, x, y) == null && Order(new SuperWeaponFireCommand(Player, centre.Id, x, y)))
                    {
                        Counters.SuperShots++;
                        Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s fires {centre.TypeId.Split('#')[0].Trim()} at " +
                                    $"{target.TypeId.Split('#')[0].Trim()} ({x},{y})");
                        return; // one shot per decision (the original: one per attack check)
                    }

                    break;
                case SuperWeaponKind.WeatherControl when World.WeatherCharge(centre) >= SimWorld.WeatherFullCharge:
                {
                    // A thunderstorm where it rains, a meteor shower where the land is volcanic (0x580EA8).
                    var order = World.SeasonAllows(WeatherOrder.RainStorm) ? WeatherOrder.RainStorm
                        : World.SeasonAllows(WeatherOrder.MeteorRain) ? WeatherOrder.MeteorRain : (WeatherOrder?)null;
                    if (order is { } o && World.WeatherProblem(centre, o, x, y) == null && Order(new WeatherControlCommand(Player, centre.Id, o, x, y)))
                    {
                        Counters.SuperShots++;
                        Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s makes {o} at {target.TypeId.Split('#')[0].Trim()} ({x},{y})");
                        return;
                    }

                    break;
                }
            }
        }
    }

    /// <summary>
    /// What the super weapons aim at (0x580C47): a building of the script's preferred types, else a power plant, then a
    /// solar power plant, then any known enemy building, then any enemy unit in sight; the nearest to home among equals.
    /// </summary>
    private Unit? SuperTarget()
    {
        var known = _enemyStructures.Where(s => s.IsAlive && IsOpponent(s.Owner) && s.Layer == SimWorld.SurfaceLayer).ToList();
        if (_directives?.PreferredBuildingTypes is { Count: > 0 } preferred &&
            known.Where(s => preferred.Contains(BuildingTypeNumber(s))).OrderBy(s => AiMap.DistanceSquared(s.Position.Cell, _home)).ThenBy(s => s.Id).FirstOrDefault() is
                { } wanted)
            return wanted;
        Unit? Nearest(Func<Unit, bool> filter) =>
            known.Where(filter).OrderBy(s => AiMap.DistanceSquared(s.Position.Cell, _home)).ThenBy(s => s.Id).FirstOrDefault();
        return Nearest(s => s.Stats.Structure is { Role: StructureRole.PowerPlant, Solar: false })
               ?? Nearest(s => s.Stats.Structure is { Solar: true } || HudSolarPlant(s))
               ?? Nearest(s => s.Stats.Structure is { IsAddOn: false } && s.Stats.Works == WorksKind.None)
               ?? _enemyArmy.Where(u => u.IsAlive && u.Layer == SimWorld.SurfaceLayer).OrderBy(u => u.Id).FirstOrDefault();
    }

    /// <summary>LC's solar power plant (its power comes from its cells).</summary>
    private static bool HudSolarPlant(Unit s) =>
        s.Stats.Structure is { Role: StructureRole.PowerPlant, AddOn: { } addOn } && GameAssets.Rules.Find(addOn.Split('#')[0].Trim())?.Model is EarthTool.PAR.Models.Building
        {
            BuildingType: var type,
        } && type.ToString() == "SolarBattery";

    /// <summary>The original's building type number of a building (the preference list's values).</summary>
    private static int BuildingTypeNumber(Unit s) =>
        GameAssets.Rules.Find(s.TypeId.Split('#')[0].Trim())?.Model is EarthTool.PAR.Models.Building b ? (int)b.BuildingType : -1;
}
