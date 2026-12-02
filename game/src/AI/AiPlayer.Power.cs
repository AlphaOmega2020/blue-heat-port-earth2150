using Earth2150.Simulation;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.AI;

/// <summary>
/// Power networks (Simulation.SimWorld.Power): a building that needs power only works within the reach of a power
/// plant or transmitter of its player's networks (ED plants 10 cells, UCS plants and transmitters 8, LC solar plants
/// the whole map). The AI places such buildings where a network reaches; where none does, it carries one there first:
/// UCS with an energy transmitter (100 CR) within the connect range (16) of the nearest plant or transmitter, a step
/// at a time; ED, which has no transmitters, with a power plant of its own next to the site. New plants go where they
/// join the base's network, so its power is pooled. Buildings that lost their power (a plant or transmitter destroyed)
/// get it back the same way.
/// </summary>
public sealed partial class AiPlayer
{
    /// <summary>Tick at which a placement waited for power (ore sites then do not give up on their field).</summary>
    private int _powerBlockedTick = int.MinValue / 2;
    private int _nextExtensionTick;

    /// <summary>A consumer: it needs a network's reach (plants, transmitters and batteries find or found networks themselves).</summary>
    private static bool NeedsReach(UnitStats stats) =>
        stats.Structure is { NeedsNetwork: true, PowerNeeded: > 0 } s && !s.IsPowerPlant && !s.Transmitter && s.BatteryCapacity == 0;

    /// <summary>
    /// The reach sources of the player's networks, with those being built and ordered: (cell, power range, connect range).
    /// </summary>
    private List<((int X, int Y) Cell, int Range, int Connect)> ReachSources()
    {
        var sources = new List<((int X, int Y), int, int)>();
        foreach (var s in _structures)
        {
            if (s.Stats.Structure is { } st && (st.IsPowerPlant || st.Transmitter) && (s.PowerNetwork != 0 || s.UnderConstruction))
                sources.Add((s.Position.Cell, st.PowerRange, st.ConnectRange));
        }

        foreach (var p in _pending)
        {
            if (p.Kind is AiBuildingKind.Power or AiBuildingKind.Transmitter && Catalog.Stats(p.Blueprint).Structure is { } st)
                sources.Add((p.Anchor, st.PowerRange, st.ConnectRange));
        }

        return sources;
    }

    /// <summary>Whether a building at <paramref name="cell"/> would be in reach of the player's networks (or one being built).</summary>
    private bool PowerCovered((int X, int Y) cell, List<((int X, int Y) Cell, int Range, int Connect)>? sources = null)
    {
        var at = FixVec2.CellCenter(cell.X, cell.Y);
        foreach (var (source, range, _) in sources ?? ReachSources())
        {
            if (SimWorld.PowerDistance(FixVec2.CellCenter(source.X, source.Y), at) <= range)
                return true;
        }

        return false;
    }

    /// <summary>Whether any cell within <paramref name="radius"/> of <paramref name="anchor"/> is in reach.</summary>
    private bool AnyCovered((int X, int Y) anchor, int radius)
    {
        var sources = ReachSources();
        var at = FixVec2.CellCenter(anchor.X, anchor.Y);
        foreach (var (source, range, _) in sources)
        {
            if (SimWorld.PowerDistance(FixVec2.CellCenter(source.X, source.Y), at) <= range + radius)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Before a consumer is placed near <paramref name="anchor"/>: false when no network reaches there, and then the AI
    /// carries one there (<see cref="ExtendPower"/>).
    /// </summary>
    private bool PowerReady(AiBuildingOption option, (int X, int Y) anchor, int radius)
    {
        if (!NeedsReach(option.Stats) || AnyCovered(anchor, radius))
            return true;
        _powerBlockedTick = World.Tick;
        ExtendPower(anchor);
        return false;
    }

    /// <summary>
    /// Carries a network towards <paramref name="target"/>: a transmitter as far towards it as the connect range of the
    /// nearest plant or transmitter allows (UCS), or a power plant next to it (ED; LC's plants reach everywhere).
    /// </summary>
    private void ExtendPower((int X, int Y) target)
    {
        if (World.Tick < _nextExtensionTick || _commandsLeft <= 0 || !CanBuildPower)
            return;
        var sources = ReachSources();
        if (_pending.Any(p => p.Kind is AiBuildingKind.Power or AiBuildingKind.Transmitter) ||
            _structures.Any(s => s.UnderConstruction && s.Stats.Structure is { } st && (st.Transmitter || st.IsPowerPlant) &&
                                 AiMap.Distance(s.Position.Cell, target) <= st.ConnectRange + 8))
            return; // one step at a time
        if (Catalog.Transmitter is { } link && Meets(link.Stats) && sources.Count > 0)
        {
            var at = FixVec2.CellCenter(target.X, target.Y);
            var nearest = sources.OrderBy(s => SimWorld.PowerDistance(FixVec2.CellCenter(s.Cell.X, s.Cell.Y), at)).ThenBy(s => s.Cell.X).ThenBy(s => s.Cell.Y).First();
            var distance = SimWorld.PowerDistance(FixVec2.CellCenter(nearest.Cell.X, nearest.Cell.Y), at);
            // Far enough to bring the target into the transmitter's reach, never beyond the connect range (a margin for the site).
            var step = Math.Clamp(distance - link.Stats.Structure!.PowerRange / 2, 2, Math.Max(nearest.Connect - 3, 2));
            var waypoint = Toward(nearest.Cell, target, step);
            var built = TryBuild(link, waypoint, 3, cellFilter: (x, y) => InConnectReach((x, y), sources));
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s power: transmitter towards {target} at {waypoint}: {built}");
            if (built)
                Counters.TransmittersPlaced++;
            _nextExtensionTick = World.Tick + (built ? 2 : 10) * SimWorld.TicksPerSecond;
            return;
        }

        if (Option(AiBuildingKind.Power) is { } plant)
        {
            var built = TryBuild(plant, target, 8);
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s power: plant for {target}: {built}");
            if (built)
                Counters.RemotePlants++;
            _nextExtensionTick = World.Tick + (built ? 2 : 10) * SimWorld.TicksPerSecond;
        }
    }

    private static bool InConnectReach((int X, int Y) cell, List<((int X, int Y) Cell, int Range, int Connect)> sources)
    {
        var at = FixVec2.CellCenter(cell.X, cell.Y);
        return sources.Any(s => SimWorld.PowerDistance(FixVec2.CellCenter(s.Cell.X, s.Cell.Y), at) <= s.Connect);
    }

    /// <summary>
    /// A new power plant's anchor and filter: next to the base's network (within the connect range of its plants and
    /// transmitters) so it joins it, or home when there is none.
    /// </summary>
    private (int X, int Y, Func<int, int, bool>? Filter) PlantSite()
    {
        var sources = ReachSources();
        if (sources.Count == 0)
            return (HomeOffset(-4).X, HomeOffset(-4).Y, null);
        var near = sources.OrderBy(s => AiMap.DistanceSquared(s.Cell, _home)).ThenBy(s => s.Cell.X).ThenBy(s => s.Cell.Y).First();
        return (near.Cell.X, near.Cell.Y, (x, y) => InConnectReach((x, y), sources));
    }

    /// <summary>
    /// Every few seconds: an own building that needs power and has none because no network reaches it gets one carried
    /// there (a destroyed transmitter, a plant lost; buildings the AI did not place, like a level's).
    /// </summary>
    private void KeepPowered()
    {
        if (World.Player(Player).Unpowered == 0 || World.Tick % (5 * SimWorld.TicksPerSecond) >= Profile.ThinkInterval)
            return;
        var sources = ReachSources();
        foreach (var s in _structures)
        {
            if (s.UnderConstruction || s.HasPower || s.PowerOff || !NeedsReach(s.Stats) || PowerCovered(s.Position.Cell, sources))
                continue;
            ExtendPower(s.Position.Cell);
            return;
        }
    }

    /// <summary>
    /// Batteries a base on solar power wants for the night [port; the original's computer players were not read for it]: the
    /// energy its buildings need beyond its other plants' power (<paramref name="needed"/> against <paramref name="produced"/>,
    /// of which <paramref name="solar"/> is the cells' nominal power) over a day at the length of day set, through the dark
    /// steps and the dawn and dusk ramps where the cells give less than the need (Simulation.SimWorld.SolarShortfall), in
    /// batteries of the catalog's (each holds a day's worth of its power, Simulation.SimWorld.BatteryCapacityOf), at most 8. A
    /// stopped clock (the day/night cycle off) wants none. The arithmetic is
    /// <see cref="SolarPlanning.BatteriesWanted"/>.
    /// </summary>
    private int BatteriesWanted(int needed, int produced, int solar) =>
        Catalog.Battery?.Stats.Structure is { } battery
            ? SolarPlanning.BatteriesWanted(needed, produced, solar, World.BatteryCapacityOf(battery), World.DayLengthTicks)
            : 0;

    /// <summary>
    /// Places an energy battery (<see cref="FactionCatalog.Battery"/>) where it joins the base's network, one at a time: a
    /// solar base keeps its buildings running at night on what its cells stored by day.
    /// </summary>
    private BuildResult BuildBattery()
    {
        if (Catalog.Battery is not { } battery || !Meets(battery.Stats) || !BuildingPermitted(battery.Name))
            return BuildResult.Skipped;
        if (_pending.Any(p => p.Kind == AiBuildingKind.Battery) || _structures.Any(s => s.UnderConstruction && KindOf(s) == AiBuildingKind.Battery))
            return BuildResult.Skipped; // one at a time
        if (_money < battery.Cost)
        {
            // As TryBuild would find (and keep the money for it): the site is not worked out while the battery cannot be paid.
            _reserve = Math.Max(_reserve, battery.Cost);
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s power: battery for the night: False");
            return BuildResult.NoMoney;
        }

        var (x, y, filter) = PlantSite();
        if (filter != null && TryBuild(battery, (x, y), 12, cellFilter: filter))
        {
            Counters.BatteriesPlaced++;
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s power: battery for the night: True");
            return BuildResult.Built;
        }

        var built = TryBuild(battery, HomeOffset(-4), 16);
        if (built)
            Counters.BatteriesPlaced++;
        Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s power: battery for the night: {built}");
        return Result(built, battery);
    }
}
