using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>A building that needs power found no power network that could take it (Earth2150.exe 0x410840), or an overload cut it off.</summary>
/// <param name="Cut">True: its network was overloaded and dropped it; false: it found no network in reach with power to spare.</param>
public sealed record BuildingUnpowered(int Tick, int BuildingId, int Owner, bool Cut) : SimEvent(Tick);

/// <summary>A headquarters' automation was switched (on, to another mode, or off with <see cref="HeadquartersMode.None"/>).</summary>
public sealed record HeadquartersModeChanged(int Tick, int BuildingId, int Owner, HeadquartersMode Mode) : SimEvent(Tick);

/// <summary>
/// Power networks, as Earth2150.exe builds them (read 2026-10-22, docs/formats/PAR.md "Power networks"):
/// <list type="bullet">
/// <item>A power plant that finds no network in reach founds one and is its master (0x41FE7E). A plant or transmitter
/// joins the first of its player's networks (in the order they were founded) that has a plant or transmitter within that
/// one's ConnectTransmitterRange of it, and then merges every other network in reach into it (0x41FBB0, 0x4204B0,
/// 0x4200E0). Other buildings join the first network with a plant or transmitter within that one's PowerTransmitterRange
/// (0x420680). Distances are the original's octagonal ones between the positions: max + min / 2, whole cells.</item>
/// <item>A consumer joins only a network with power to spare: production plus battery output covers the consumption, the
/// battery charging and its need, or the batteries take at least its need, or a battery holds 1 % or more (0x41F9E0).
/// Otherwise it waits and tries again every 80 ticks (a transmitter 30; 0x425533); the owner hears that power is short.</item>
/// <item>When production falls below consumption, batteries holding energy cover the difference, shared out evenly; with
/// none, the network drops its consumers from the first that joined on until production covers the rest; they try again
/// after 40 + n % 20 ticks (0x41F170). A surplus charges the batteries that are not full (shared out evenly).</item>
/// <item>A plant, transmitter or battery that is destroyed, sold, switched off or taken over takes its network apart: every
/// member reconnects from scratch (plants at once, consumers after 2 ticks; 0x4229E0). A consumer just leaves.</item>
/// <item>A building without power does not work: no production, research, mining or charging, and its weapons do not run
/// (0x4254A1: only the reduced status update, 0x40EAF0). Buildings that need no power always work.</item>
/// </list>
/// Port choices: buildings waiting to connect in the same tick try plants first, then transmitters, batteries and
/// consumers (each in id order), so a level's base connects in its first tick; batteries discharge at once instead of
/// a tick later. Everything is integer and iterates in id or join order (deterministic).
/// <para>Headquarters automation (the original's HQ commands) is kept here too: see <see cref="HeadquartersModes"/>.</para>
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks a consumer or battery waits before it tries to connect again (Earth2150.exe 0x41FE40, 0x42554F).</summary>
    public const int PowerRetryTicks = 80;
    /// <summary>Ticks a transmitter waits before it tries again (0x41FE34, 0x42553C).</summary>
    public const int TransmitterRetryTicks = 30;
    /// <summary>Ticks a consumer an overload cut off waits, plus its index among those cut off modulo 20 (0x41F501).</summary>
    public const int PowerCutTicks = 40;

    /// <summary>Join counter: the order of the networks (by their masters) and of their members.</summary>
    private long _powerSequence;

    /// <summary>One network during an update: its master, members in join order and its balance.</summary>
    private sealed class PowerNet(Unit master)
    {
        public Unit Master { get; } = master;
        /// <summary>Plants, transmitters and batteries in join order (the master first).</summary>
        public List<Unit> Nodes { get; } = [];
        public List<Unit> Consumers { get; } = [];
        public int Production;
        public int Consumption;
        /// <summary>Power going into batteries (the whole surplus while one is not full), and power coming out of them.</summary>
        public int Charge;
        public int Discharge;
    }

    /// <summary>The networks of the last update by master id (queries; rebuilt every tick).</summary>
    private readonly Dictionary<int, (int Production, int Consumption, int Charge, int Discharge, int Members)> _powerBalance = [];

    // ---------------------------------------------------------------- queries (HUD, AI)

    /// <summary>Plant, transmitter or battery: a member that carries or stores the network's power.</summary>
    private static bool IsPowerNode(Unit unit) => unit.Stats.Structure is { } s && (s.IsPowerPlant || s.Transmitter || s.BatteryCapacity > 0);

    /// <summary>A power building that lends its reach to its network: plants and transmitters (0x4204B0 recurses through types 1-3).</summary>
    private static bool LendsReach(Unit unit) => unit.Stats.Structure is { } s && (s.IsPowerPlant || s.Transmitter);

    /// <summary>The original's distance between two positions in whole cells: max(|dx|, |dy|) + min(|dx|, |dy|) / 2 in 1/256 cells, then >> 8 (0x4204B0).</summary>
    public static int PowerDistance(FixVec2 a, FixVec2 b)
    {
        var dx = System.Math.Abs((a.X - b.X).Raw >> 8);
        var dy = System.Math.Abs((a.Y - b.Y).Raw >> 8);
        var d = dx >= dy ? dx + dy / 2 : dy + dx / 2;
        return (int)(d >> 8);
    }

    /// <summary>
    /// Whether a building at <paramref name="position"/> would be in reach of <paramref name="player"/>'s power network
    /// <paramref name="masterId"/> (any network: 0): within the PowerTransmitterRange of one of its plants or transmitters,
    /// or for a plant or transmitter (<paramref name="connector"/>) within their ConnectTransmitterRange.
    /// </summary>
    public bool InPowerReach(int player, FixVec2 position, bool connector = false, int masterId = 0)
    {
        foreach (var node in _units)
        {
            if (node.PowerNetwork == 0 || node.Owner != player || !node.IsAlive || !LendsReach(node) || (masterId != 0 && node.PowerNetwork != masterId))
                continue;
            var s = node.Stats.Structure!;
            if (PowerDistance(node.Position, position) <= (connector ? s.ConnectRange : s.PowerRange))
                return true;
        }

        return false;
    }

    /// <summary>A network's balance in the last update: production, consumption, battery charging and output, members; null if none.</summary>
    public (int Production, int Consumption, int Charge, int Discharge, int Members)? PowerBalance(int masterId) =>
        _powerBalance.TryGetValue(masterId, out var balance) ? balance : null;

    /// <summary>The power plants and transmitters of a player's networks (finished, connected), in id order: the reach the HUD shows.</summary>
    public IEnumerable<Unit> PowerReachSources(int player)
    {
        foreach (var unit in _units)
        {
            if (unit.Owner == player && unit.IsAlive && unit.PowerNetwork != 0 && LendsReach(unit))
                yield return unit;
        }
    }

    // ---------------------------------------------------------------- commands

    private void ApplyPower(Command command)
    {
        switch (command)
        {
            case SetPowerCommand power when Find(power.StructureId) is { IsAlive: true, IsStructure: true } building && building.Owner == power.Player &&
                                            building.Stats.Works == WorksKind.None && building.Stats.Structure!.PowerNeeded > 0:
                if (!power.On)
                {
                    building.PowerOff = true; // it leaves its network in the next update
                    building.PowerRetry = -1;
                }
                else if (building.PowerOff)
                {
                    building.PowerOff = false;
                    building.PowerRetry = building.UnderConstruction ? -1 : 0;
                }

                break;

            case HeadquartersCommand hq when Find(hq.StructureId) is { IsAlive: true, IsStructure: true, UnderConstruction: false } building &&
                                             building.Owner == hq.Player && building.Stats.Structure!.Headquarters:
                SetHeadquartersMode(building, hq.Mode);
                break;
        }
    }

    // ---------------------------------------------------------------- the update

    /// <summary>
    /// Once per tick before the economy: networks that lost a power building are taken apart, finished buildings and
    /// those whose wait is over connect, every network balances (batteries, overloads) and the players' totals are summed.
    /// </summary>
    private void UpdatePower()
    {
        foreach (var player in _players.Values)
            player.PowerProduced = player.PowerNeeded = player.BatteryPower = player.Unpowered = 0;
        _powerBalance.Clear();

        var nets = ScanNetworks();
        Activate();
        Connect(nets);
        foreach (var net in nets)
            Balance(net);

        foreach (var net in nets)
        {
            var player = Player(net.Master.Owner);
            player.PowerProduced += net.Production + net.Discharge;
            player.PowerNeeded += net.Consumption;
            player.BatteryPower += net.Discharge - net.Nodes.Sum(n => System.Math.Max(n.BatteryFlow, 0));
            _powerBalance[net.Master.Id] = (net.Production, net.Consumption, net.Charge, net.Discharge, net.Nodes.Count + net.Consumers.Count);
        }

        // Buildings waiting for power: their demand counts, and how many there are.
        foreach (var unit in _units)
        {
            if (unit.PowerNetwork != 0 || unit.PowerOff || !unit.IsAlive || unit.UnderConstruction || unit.Owner == NeutralOwner ||
                unit.Stats.Structure is not { NeedsNetwork: true, PowerNeeded: > 0 } s)
                continue;
            var player = Player(unit.Owner);
            player.PowerNeeded += s.PowerNeeded;
            player.Unpowered++;
        }
    }

    /// <summary>A member still counts: alive, finished, on, its master's player's and still a building that takes part.</summary>
    private static bool StillMember(Unit unit, Unit master) =>
        unit.IsAlive && !unit.PowerOff && !unit.UnderConstruction && !unit.Sold && unit.Owner == master.Owner && unit.Stats.Structure is { NeedsNetwork: true };

    /// <summary>The networks as they stand (in the order they were founded), after taking apart those that lost a member.</summary>
    private List<PowerNet> ScanNetworks()
    {
        var byMaster = new Dictionary<int, PowerNet>();
        foreach (var unit in _units)
        {
            if (unit.PowerNetwork != 0 && unit.PowerNetwork == unit.Id)
                byMaster[unit.Id] = new PowerNet(unit);
        }

        foreach (var unit in _units)
        {
            if (unit.PowerNetwork == 0)
                continue;
            if (!byMaster.TryGetValue(unit.PowerNetwork, out var net))
            {
                Disconnect(unit, 0); // its master is gone without taking the network apart (removed from the world)
                continue;
            }

            if (unit.PowerNetwork == unit.Id || IsPowerNode(unit))
                net.Nodes.Add(unit);
            else
                net.Consumers.Add(unit);
        }

        var nets = byMaster.Values.OrderBy(n => n.Master.PowerOrder).ThenBy(n => n.Master.Id).ToList();
        for (var i = 0; i < nets.Count; i++)
        {
            var net = nets[i];
            var master = net.Master;
            net.Nodes.Sort(ByJoinOrder);
            net.Consumers.Sort(ByJoinOrder);
            var masterValid = StillMember(master, master) && master.Stats.Structure!.IsPowerPlant;
            var nodes = 0;
            foreach (var node in net.Nodes)
            {
                if (StillMember(node, master) && IsPowerNode(node))
                    nodes++;
            }

            if (!masterValid || nodes != master.PowerNodes)
            {
                Dissolve(net, masterValid);
                nets.RemoveAt(i--);
                continue;
            }

            // A consumer that left (destroyed, sold, switched off, taken over, refitted without need) just drops out.
            for (var j = 0; j < net.Consumers.Count; j++)
            {
                var consumer = net.Consumers[j];
                if (StillMember(consumer, master) && consumer.Stats.Structure!.PowerNeeded > 0 && !IsPowerNode(consumer))
                    continue;
                Disconnect(consumer, 0);
                net.Consumers.RemoveAt(j--);
            }

            foreach (var node in net.Nodes)
            {
                if (node.Stats.Structure!.IsPowerPlant)
                    net.Production += PlantOutput(node); // its own power and its add-ons' (SimWorld.AddOns), less under clouds
                if (node.BatteryFlow > 0)
                    net.Charge += node.BatteryFlow;
                else
                    net.Discharge -= node.BatteryFlow;
            }

            foreach (var consumer in net.Consumers)
                net.Consumption += consumer.Stats.Structure!.PowerNeeded;
        }

        return nets;
    }

    private static int ByJoinOrder(Unit a, Unit b) => a.PowerOrder != b.PowerOrder ? a.PowerOrder.CompareTo(b.PowerOrder) : a.Id.CompareTo(b.Id);

    /// <summary>
    /// Takes a network apart (0x4229E0): every member reconnects from scratch, consumers after 2 ticks, plants at once,
    /// transmitters and batteries after 1; the master too after 1 tick when it is still there (another member left).
    /// </summary>
    private void Dissolve(PowerNet net, bool masterStays)
    {
        foreach (var consumer in net.Consumers)
            Disconnect(consumer, 2);
        foreach (var node in net.Nodes)
        {
            if (node == net.Master)
                continue;
            Disconnect(node, node.Stats.Structure is { IsPowerPlant: true } ? 0 : 1);
        }

        net.Master.PowerNodes = 0;
        Disconnect(net.Master, masterStays ? 1 : 0);
    }

    /// <summary>Takes a building out of its network; it tries to connect again after <paramref name="retry"/> ticks if it can still work.</summary>
    private void Disconnect(Unit unit, int retry)
    {
        unit.PowerNetwork = 0;
        unit.BatteryFlow = 0;
        unit.PowerRetry = unit.IsAlive && !unit.PowerOff && !unit.UnderConstruction && !unit.Sold && unit.Owner != NeutralOwner &&
                          unit.Stats.Structure is { NeedsNetwork: true }
            ? retry
            : -1;
    }

    /// <summary>Finished buildings that take part in power networks and are in none start trying to connect (0x41D550).</summary>
    private void Activate()
    {
        foreach (var unit in _units)
        {
            if (unit.PowerNetwork == 0 && unit.PowerRetry < 0 && !unit.PowerOff && unit.IsAlive && !unit.UnderConstruction && !unit.Sold &&
                unit.Owner != NeutralOwner && unit.Stats.Structure is { NeedsNetwork: true })
                unit.PowerRetry = 0;
        }
    }

    /// <summary>Order of the connection attempts within one tick: plants, transmitters, batteries, consumers (port).</summary>
    private static int ConnectRank(Unit unit) => unit.Stats.Structure switch
    {
        { IsPowerPlant: true } => 0,
        { Transmitter: true } => 1,
        { BatteryCapacity: > 0 } => 2,
        _ => 3,
    };

    /// <summary>Buildings whose wait is over try to connect; the others count down (0x425509).</summary>
    private void Connect(List<PowerNet> nets)
    {
        List<Unit>? attempts = null;
        foreach (var unit in _units)
        {
            if (unit.PowerRetry < 0 || unit.PowerNetwork != 0)
                continue;
            if (!unit.IsAlive || unit.PowerOff || unit.UnderConstruction || unit.Sold || unit.Owner == NeutralOwner || unit.Stats.Structure is not { NeedsNetwork: true })
            {
                unit.PowerRetry = -1;
                continue;
            }

            if (unit.PowerRetry > 0)
            {
                unit.PowerRetry--;
                continue;
            }

            (attempts ??= []).Add(unit);
        }

        if (attempts == null)
            return;
        attempts.Sort((a, b) => ConnectRank(a) != ConnectRank(b) ? ConnectRank(a).CompareTo(ConnectRank(b)) : a.Id.CompareTo(b.Id));
        foreach (var unit in attempts)
            TryConnect(unit, nets);
    }

    /// <summary>One connection attempt (0x41FBB0).</summary>
    private void TryConnect(Unit unit, List<PowerNet> nets)
    {
        var s = unit.Stats.Structure!;
        var connector = s.IsPowerPlant || s.Transmitter;
        PowerNet? found = null;
        foreach (var net in nets)
        {
            if (net.Master.Owner != unit.Owner || !InReach(net, unit, connector))
                continue;
            if (!connector && s.BatteryCapacity == 0 && !HasRoom(net, s.PowerNeeded))
                continue; // no power to spare: the next network in reach (0x41FCD9)
            found = net;
            break;
        }

        if (found == null)
        {
            if (s.IsPowerPlant)
            {
                // A plant founds its own network (0x41FE7E).
                var net = new PowerNet(unit);
                unit.PowerNetwork = unit.Id;
                unit.PowerOrder = ++_powerSequence;
                unit.PowerNodes = 1;
                unit.PowerRetry = -1;
                net.Nodes.Add(unit);
                net.Production = PlantOutput(unit);
                nets.Add(net);
                return;
            }

            unit.PowerRetry = s.Transmitter ? TransmitterRetryTicks : PowerRetryTicks;
            if (s.PowerNeeded > 0)
                _events.Add(new BuildingUnpowered(Tick, unit.Id, unit.Owner, false));
            return;
        }

        Join(found, unit);
        unit.PowerRetry = -1;
        if (!connector)
            return;
        // A plant or transmitter joins the networks it reaches into one (0x41FD12 → 0x4200E0).
        for (var i = 0; i < nets.Count; i++)
        {
            var other = nets[i];
            if (other == found || other.Master.Owner != unit.Owner || !InReach(other, unit, connector: true))
                continue;
            Merge(other, found);
            nets.RemoveAt(i--);
        }
    }

    /// <summary>A plant or transmitter of <paramref name="net"/> reaches <paramref name="unit"/> (its connect range for a connector, else its power range).</summary>
    private static bool InReach(PowerNet net, Unit unit, bool connector)
    {
        foreach (var node in net.Nodes)
        {
            if (!LendsReach(node) || !node.IsAlive)
                continue;
            var s = node.Stats.Structure!;
            if (PowerDistance(node.Position, unit.Position) <= (connector ? s.ConnectRange : s.PowerRange))
                return true;
        }

        return false;
    }

    /// <summary>Whether a network can take a consumer of <paramref name="need"/> (0x41F9E0).</summary>
    private bool HasRoom(PowerNet net, int need)
    {
        if (need <= 0 || net.Production + net.Discharge >= net.Consumption + net.Charge + need || net.Charge >= need)
            return true;
        foreach (var node in net.Nodes)
        {
            if (node.Stats.Structure is { BatteryCapacity: > 0 } b && !node.IsDisabled && node.StoredEnergy > 0 &&
                (long)node.StoredEnergy * 100 / BatteryCapacityOf(b) >= 1)
                return true;
        }

        return false;
    }

    /// <summary>Adds a building to a network (0x41FEF0): at the end of its members, its power or need counted.</summary>
    private void Join(PowerNet net, Unit unit)
    {
        unit.PowerNetwork = net.Master.Id;
        unit.PowerOrder = ++_powerSequence;
        if (unit == net.Master || IsPowerNode(unit))
        {
            if (unit != net.Master)
            {
                net.Nodes.Add(unit);
                net.Master.PowerNodes++;
            }

            if (unit.Stats.Structure!.IsPowerPlant)
                net.Production += PlantOutput(unit);
        }
        else
        {
            net.Consumers.Add(unit);
            net.Consumption += unit.Stats.Structure!.PowerNeeded;
        }
    }

    /// <summary>Moves every member of <paramref name="other"/> into <paramref name="target"/>: its master, its power buildings, its consumers (0x4200E0).</summary>
    private void Merge(PowerNet other, PowerNet target)
    {
        var master = other.Master;
        master.PowerNodes = 0;
        foreach (var node in other.Nodes)
        {
            node.PowerOrder = ++_powerSequence;
            node.PowerNetwork = target.Master.Id;
            target.Nodes.Add(node);
            target.Master.PowerNodes++;
            if (node.Stats.Structure!.IsPowerPlant)
                target.Production += PlantOutput(node);
        }

        foreach (var consumer in other.Consumers)
            Join(target, consumer);
        target.Charge += other.Charge;
        target.Discharge += other.Discharge;
    }

    private readonly List<Unit> _balanceBatteries = [];
    private readonly List<Unit> _balanceDelivering = [];
    private readonly List<Unit> _balanceCharging = [];

    /// <summary>
    /// A network's balance (0x41F170 with the batteries' own steps, 0x4255D0): a shortfall is covered by batteries holding
    /// energy, shared out evenly (the first takes the remainder), or else the earliest consumers are cut off until the
    /// rest is covered; a surplus charges the batteries that are not full.
    /// </summary>
    private void Balance(PowerNet net)
    {
        // Plain loops over reused lists, in the network's order: this runs per network per tick.
        var batteries = _balanceBatteries;
        var delivering = _balanceDelivering;
        batteries.Clear();
        delivering.Clear();
        foreach (var node in net.Nodes)
        {
            if (node.Stats.Structure!.BatteryCapacity > 0)
                batteries.Add(node);
        }

        // Batteries that can deliver: some energy, and 1 % or more unless they were delivering already (0x41F920).
        foreach (var b in batteries)
        {
            if (!b.IsDisabled && b.StoredEnergy > 0 &&
                ((long)b.StoredEnergy * 100 / BatteryCapacityOf(b.Stats.Structure!) >= 1 || b.BatteryFlow < 0))
                delivering.Add(b);
        }

        foreach (var battery in batteries)
            battery.BatteryFlow = 0;
        net.Charge = net.Discharge = 0;

        if (net.Production < net.Consumption)
        {
            if (delivering.Count > 0)
            {
                var deficit = net.Consumption - net.Production;
                var share = deficit / delivering.Count;
                var remainder = deficit % delivering.Count;
                for (var i = 0; i < delivering.Count; i++)
                {
                    var battery = delivering[i];
                    var give = System.Math.Min(share + (i == 0 ? remainder : 0), battery.StoredEnergy);
                    battery.StoredEnergy -= give;
                    battery.BatteryFlow = -give;
                    net.Discharge += give;
                }

                return;
            }

            // No battery to help: the earliest consumers go until production covers the rest (0x41F3D7).
            var cut = 0;
            while (net.Production < net.Consumption && net.Consumers.Count > 0)
            {
                var consumer = net.Consumers[0];
                net.Consumers.RemoveAt(0);
                net.Consumption -= consumer.Stats.Structure!.PowerNeeded;
                Disconnect(consumer, PowerCutTicks + cut % 20);
                cut++;
                _events.Add(new BuildingUnpowered(Tick, consumer.Id, consumer.Owner, true));
            }

            return;
        }

        // A surplus charges the batteries that are not full (0x41F6A5); the network counts all of it as charging.
        var charging = _balanceCharging;
        charging.Clear();
        foreach (var b in batteries)
        {
            if (!b.IsDisabled && b.StoredEnergy < BatteryCapacityOf(b.Stats.Structure!))
                charging.Add(b);
        }

        if (charging.Count == 0)
            return;
        var surplus = net.Production - net.Consumption;
        net.Charge = surplus;
        var each = surplus / charging.Count;
        var rest = surplus % charging.Count;
        for (var i = 0; i < charging.Count; i++)
        {
            var battery = charging[i];
            var add = System.Math.Min(each + (i == 0 ? rest : 0), BatteryCapacityOf(battery.Stats.Structure!) - battery.StoredEnergy);
            battery.StoredEnergy += add;
            battery.BatteryFlow = add;
        }
    }

    // ---------------------------------------------------------------- headquarters automation

    /// <summary>
    /// Switches a headquarters' automation (0x434A60): a mode another headquarters of the player runs is refused; the
    /// headquarters gives up its own mode for the new one; <see cref="HeadquartersMode.None"/> stops it ("Stop", 0x424D3C).
    /// </summary>
    private void SetHeadquartersMode(Unit hq, HeadquartersMode mode)
    {
        if (mode != HeadquartersMode.None && (System.Numerics.BitOperations.PopCount((uint)mode) != 1 || mode > HeadquartersMode.Defence))
            return;
        if (mode != HeadquartersMode.None && (HeadquartersModes(hq.Owner) & mode) != 0 && hq.HeadquartersMode != mode)
            return;
        if (hq.HeadquartersMode == mode)
            return;
        hq.HeadquartersMode = mode;
        _events.Add(new HeadquartersModeChanged(Tick, hq.Id, hq.Owner, mode));
    }

    /// <summary>The automation modes the player's headquarters are set to (each on one headquarters at most).</summary>
    public HeadquartersMode HeadquartersModes(int player)
    {
        var modes = HeadquartersMode.None;
        foreach (var unit in _units)
        {
            if (unit.Owner == player && unit.HeadquartersMode != HeadquartersMode.None && unit.IsAlive && !unit.UnderConstruction)
                modes |= unit.HeadquartersMode;
        }

        return modes;
    }

    /// <summary>
    /// The automation modes that run now: those of headquarters with power whose electronics work (the original switches
    /// the feature off with the headquarters' power, 0x41DA76 / 0x41DE71).
    /// </summary>
    public HeadquartersMode ActiveHeadquartersModes(int player)
    {
        var modes = HeadquartersMode.None;
        foreach (var unit in _units)
        {
            if (unit.Owner == player && unit.HeadquartersMode != HeadquartersMode.None && unit.IsAlive && !unit.UnderConstruction && unit.HasPower &&
                !unit.IsDisabled)
                modes |= unit.HeadquartersMode;
        }

        return modes;
    }

    // ---------------------------------------------------------------- state

    /// <summary>Power and headquarters state for <see cref="StateHash"/> (0 when nothing is connected or set).</summary>
    private long PowerHash()
    {
        long hash = 0;
        foreach (var unit in _units)
        {
            if (unit.PowerNetwork == 0 && unit.PowerRetry < 0 && !unit.PowerOff && unit.HeadquartersMode == HeadquartersMode.None && unit.BatteryFlow == 0)
                continue;
            hash = hash * 31 + unit.Id;
            hash = hash * 31 + unit.PowerNetwork;
            hash = hash * 31 + unit.PowerOrder;
            hash = hash * 31 + unit.PowerRetry;
            hash = hash * 31 + (unit.PowerOff ? 1 : 0);
            hash = hash * 31 + unit.PowerNodes;
            hash = hash * 31 + unit.BatteryFlow;
            hash = hash * 31 + (int)unit.HeadquartersMode;
        }

        return hash == 0 ? 0 : hash * 31 + _powerSequence;
    }

    private static void CapturePower(Unit unit, EntitySnapshot entity)
    {
        entity.PowerNet = unit.PowerNetwork;
        entity.PowerOrder = unit.PowerOrder;
        entity.PowerRetry = unit.PowerRetry >= 0 ? unit.PowerRetry : null;
        entity.PowerOff = unit.PowerOff;
        entity.PowerNodes = unit.PowerNodes;
        entity.BatteryFlow = unit.BatteryFlow;
        entity.Hq = (int)unit.HeadquartersMode;
    }

    private static void RestorePower(Unit unit, EntitySnapshot entity)
    {
        unit.PowerNetwork = System.Math.Max(entity.PowerNet, 0);
        unit.PowerOrder = System.Math.Max(entity.PowerOrder, 0);
        unit.PowerRetry = entity.PowerRetry is { } retry && retry >= 0 ? retry : -1;
        unit.PowerOff = entity.PowerOff;
        unit.PowerNodes = System.Math.Max(entity.PowerNodes, 0);
        unit.BatteryFlow = entity.BatteryFlow;
        unit.HeadquartersMode = (HeadquartersMode)(entity.Hq & 0xF);
    }
}
