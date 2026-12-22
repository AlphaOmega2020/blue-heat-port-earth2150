using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Add-on buildings, energy batteries and self-destruction (Earth2150.exe, read 2026-10-22; docs/formats/PAR.md
/// "Add-on buildings, batteries and self-destruction").
/// <para>
/// Add-ons: a master building (the rules' SlaveBuildingId and MaxSubBuildingCount: LC solar power plant LCBPP takes 10
/// solar cells LCBSB, UCS nuclear plant UCSBPP 4 reactors UCSBPR, ED ballistic control EDBBC silos EDBSI, UCS plasma
/// control UCSBPB cannons UCSBPC) gets them by its own command ("Solarzelle", "Atomreaktor", ...): the player places
/// each one next to the master or next to one of its add-ons. A solar cell or reactor gives its power only while it is
/// attached to its finished master of the same owner; a solar power plant itself gives none. Levels attach their
/// pre-placed add-ons by the MIS link (World.LevelLoader). LC's solar cells come down under the building transporter
/// like other LC buildings (SimWorld.LcDelivery).
/// </para>
/// <para>
/// Batteries (LC LCBBA): each holds the rules' FullEnergyPowerInDay for one day at the length of day set (500 power for
/// 16,384 ticks at the original's, SimWorld.BatteryCapacityOf); they charge and cover shortfalls within their power network (SimWorld.Power).
/// </para>
/// <para>
/// Self-destruction (original Autodestruction): a countdown of 10 seconds, cancelled by the same command; then the
/// building takes 32,767 damage and is destroyed. A construction site destroyed that way gives back the credits of the
/// part not built yet (ReadMe "Canceling Building Construction": "Any unused resources will be returned").
/// </para>
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>One day of the original clock in ticks (tick >> 6 &amp; 255 is the time of day): a battery's capacity unit.</summary>
    public const int TicksPerDay = 16384;

    /// <summary>Self-destruction countdown: 10 seconds (Earth2150.exe 0x424718: 10 × ticks per second).</summary>
    public const int SelfDestructTicks = 10 * TicksPerSecond;

    private void ApplyAddOns(Command command)
    {
        switch (command)
        {
            case AddOnCommand add:
                PlaceAddOn(add);
                break;

            case SelfDestructCommand self when Find(self.StructureId) is { IsAlive: true, IsStructure: true, InDelivery: false } building && building.Owner == self.Player &&
                                               building.Stats.Works is WorksKind.None or WorksKind.LaserWall:
                if (!self.On)
                    building.SelfDestructTicks = 0;
                else if (building.SelfDestructTicks == 0)
                    building.SelfDestructTicks = SelfDestructTicks;
                break;
        }
    }

    /// <summary>The add-ons attached to a master (finished or being built), in id order.</summary>
    public IEnumerable<Unit> AddOnsOf(Unit master)
    {
        foreach (var unit in _units)
        {
            if (unit.IsAlive && unit.AddOnOf == master.Id)
                yield return unit;
        }
    }

    /// <summary>
    /// How many more add-ons <paramref name="master"/> takes (0 for buildings without add-ons or unfinished ones). LC
    /// add-ons on order or on their way down count as taken (0x41EA40: attached plus pending below the maximum).
    /// </summary>
    public int AddOnRoom(Unit master)
    {
        if (master is not { IsAlive: true, UnderConstruction: false } || master.Stats.Structure is not { AddOn: not null, MaxAddOns: > 0 } s)
            return 0;
        return System.Math.Max(s.MaxAddOns - AddOnsOf(master).Count() - PendingAddOns(master.Id), 0); // SimWorld.LcDelivery
    }

    /// <summary>
    /// Why an add-on of <paramref name="master"/> can't stand on <paramref name="footprint"/>, or null: the building
    /// rules (<see cref="SiteProblem"/>), and it must touch the master or one of its add-ons (Earth2150.exe 0x41E210:
    /// a cell orthogonally next to one of theirs). LC add-ons still on order or on their way down count as the master's
    /// (0x41E6E0 looks through its pending cells), and their cells are taken (0x41E4C0). <paramref name="known"/>: as for
    /// <see cref="SiteProblem"/>.
    /// </summary>
    public string? AddOnSiteProblem(Unit master, UnitStats stats, IReadOnlyList<(int X, int Y)> footprint, int heading, (int X, int Y)? anchor = null,
        SiteKnowledge? known = null)
    {
        if (footprint.Count == 0)
            return "not a building";
        if (SiteProblem(stats, footprint, heading, anchor, known) is { } problem)
            return problem;
        var pending = PendingAddOnCells(master.Id, known).ToHashSet(); // SimWorld.LcDelivery
        if (footprint.Any(pending.Contains))
            return "site blocked";
        var neighbours = new HashSet<(int X, int Y)>();
        foreach (var (x, y) in AddOnCells(master, known).Concat(pending))
        {
            neighbours.Add((x + 1, y));
            neighbours.Add((x - 1, y));
            neighbours.Add((x, y + 1));
            neighbours.Add((x, y - 1));
        }

        return footprint.Any(neighbours.Contains) ? null : "add-on must touch its building";
    }

    /// <summary>
    /// The cells of a master and of its add-ons: the live ones, or with <paramref name="known"/> the add-ons the player has seen, as
    /// last seen (<see cref="SiteKnowledge"/>): another player's add-ons on a master taken over, or one destroyed out of sight, tell
    /// nothing.
    /// </summary>
    private IEnumerable<(int X, int Y)> AddOnCells(Unit master, SiteKnowledge? known)
    {
        foreach (var cell in master.Footprint.Count > 0 ? master.Footprint : [master.Position.Cell])
            yield return cell;
        if (known == null)
        {
            foreach (var addOn in AddOnsOf(master))
            {
                foreach (var cell in addOn.Footprint.Count > 0 ? addOn.Footprint : [addOn.Position.Cell])
                    yield return cell;
            }

            yield break;
        }

        var buildings = known.Buildings;
        for (var i = 0; i < buildings.Count; i++) // no foreach: it would box the enumerator
        {
            var building = buildings[i];
            if (building.AddOnOf != master.Id)
                continue;
            foreach (var cell in building.Footprint.Count > 0 ? building.Footprint : [building.Anchor])
                yield return cell;
        }
    }

    private void PlaceAddOn(AddOnCommand add)
    {
        if (Find(add.MasterId) is not { IsAlive: true } master || master.Owner != add.Player)
            return;
        if (AddOnRoom(master) == 0)
        {
            Reject(add.Player, "no room for add-ons");
            return;
        }

        var blueprint = master.Stats.Structure!.AddOn!;
        var stats = Resolve(blueprint);
        if (stats.Structure == null)
        {
            Reject(add.Player, "not a building");
            return;
        }

        var heading = FootprintShape.Quarter(add.Heading);
        var footprint = FootprintOf(stats, (add.X, add.Y), heading);
        if (stats.Structure.DeliveredBy is { } carrier)
        {
            // LC (the solar cells): into the queue under the master, unpaid and its site unchecked like the other LC
            // orders; only the room counts (0x41DF00 → 0x472170). SimWorld.LcDelivery.
            OrderDelivery(add.Player, blueprint, stats, carrier, (add.X, add.Y), heading, footprint.Count, master.Id);
            return;
        }

        if (AddOnSiteProblem(master, stats, footprint, heading, (add.X, add.Y)) is { } problem)
        {
            Reject(add.Player, problem);
            return;
        }

        var player = Player(add.Player);
        if (player.Money < stats.Cost)
        {
            Reject(add.Player, "not enough credits");
            return;
        }

        // Paid when placed like other buildings; it assembles itself (the original's plant builds its reactors). Research:
        // add-ons need none of their own (they require the never-researched NOT_FOR_BUILD topics, which only keep them out
        // of the build menus).
        player.Money -= stats.Cost;
        var site = StartSite(blueprint, add.Player, (add.X, add.Y), heading, stats, footprint);
        site.SelfBuild = true;
        site.AddOnOf = master.Id;
    }

    /// <summary>Attaches a pre-placed add-on to its master (level links); false when either is missing or does not fit.</summary>
    public bool AttachAddOn(int addOnId, int masterId)
    {
        if (Find(addOnId) is not { IsAlive: true } addOn || Find(masterId) is not { IsAlive: true } master || addOn.Owner != master.Owner ||
            master.Stats.Structure is not { AddOn: { } type, MaxAddOns: > 0 } s ||
            !string.Equals(addOn.TypeId.Split('#')[0].Trim(), type.Split('#')[0].Trim(), StringComparison.OrdinalIgnoreCase) ||
            AddOnsOf(master).Count() >= s.MaxAddOns)
            return false;
        addOn.AddOnOf = master.Id;
        return true;
    }

    /// <summary>An add-on's power counts while it is attached to its finished master of the same owner.</summary>
    private bool AddOnPowered(Unit addOn) =>
        addOn.AddOnOf != 0 && Find(addOn.AddOnOf) is { IsAlive: true, UnderConstruction: false } master && master.Owner == addOn.Owner;

    /// <summary>Power a finished building gives its owner now (add-ons only while attached).</summary>
    public int PowerOutput(Unit building) =>
        building.Stats.Structure is not { } s || !building.IsAlive || building.UnderConstruction || (s.IsAddOn && !AddOnPowered(building))
            ? 0
            : SolarPower(building, s.PowerProduced, SolarDaylight); // the original's solar clock (SimWorld.Rules), less under clouds, divided once (SimWorld.Weather)

    /// <summary>A master's power: its own and that of its attached, finished add-ons.</summary>
    public int PlantOutput(Unit master) => PowerOutput(master) + AddOnsOf(master).Sum(PowerOutput);

    /// <summary>Self-destruction countdowns (before construction): at zero the building is destroyed, a site refunds its unbuilt part.</summary>
    private void UpdateSelfDestruct()
    {
        foreach (var building in _units)
        {
            if (building.SelfDestructTicks <= 0 || !building.IsAlive)
                continue;
            if (--building.SelfDestructTicks > 0)
                continue;
            if (building.UnderConstruction)
            {
                var refund = UnusedCredits(building);
                Player(building.Owner).Money += refund;
                CountSpending(building.Owner, Economy.Spending.Buildings, -refund); // SimWorld.Statistics
                _events.Add(new ConstructionCancelled(Tick, building.Id, building.Owner, refund, building.Position));
            }

            building.LastAttackerId = 0;
            building.Hp = 0; // destroyed (it explodes like any destroyed building)
        }
    }

    /// <summary>Credits of a construction site's part not built yet: its price times the share of the work left (none while its dome opens).</summary>
    public static int UnusedCredits(Unit site)
    {
        if (!site.UnderConstruction)
            return 0;
        var total = site.Stats.WorkTicks;
        var done = System.Math.Clamp(site.BuildProgress.FloorToInt(), 0, total);
        return (int)((long)site.Stats.Cost * (total - done) / total);
    }
}
