using Earth2150.Simulation.Units;
using Earth2150.Simulation.Vision;

namespace Earth2150.Simulation;

/// <summary>
/// What an artefact does to the vehicle that picks it up: the bits of the rules' <c>ArtifactMask</c>, in the order
/// Earth2150.exe tests them (the pickup at <c>0x416710</c>). Several bits may be set (NEAENERGY: shield and energy
/// weapons).
/// </summary>
[Flags]
public enum ArtefactEffects
{
    None = 0,
    /// <summary>Hit points back to full (NEAMAXHP, "Volle Reparatur").</summary>
    RegenerateHp = 0x1,
    /// <summary>Laser heat gone (no shipped artefact).</summary>
    RegenerateTemperature = 0x2,
    /// <summary>Electronics damage gone (no shipped artefact).</summary>
    RegenerateElectronics = 0x4,
    /// <summary>The shield generator's points back to full (NEAENERGY).</summary>
    RegenerateShield = 0x8,
    /// <summary>The ammunition weapons' rounds (NeedExternal) back to full (NEAAMMO).</summary>
    RegenerateExternalAmmo = 0x10,
    /// <summary>Every other weapon's magazine or battery back to full (NEAENERGY).</summary>
    RegenerateEnergyAmmo = 0x20,
    /// <summary>A shield generator of level <see cref="ArtefactStats.Param"/> (0 small, 1 medium, 2 big) at most (NEAGIVESHIELD).</summary>
    GiveShieldGenerator = 0x40,
    /// <summary><see cref="ArtefactStats.Param"/> credits for the owner (NEAGIVEMONEY: 10,000).</summary>
    GiveMoney = 0x80,
    /// <summary>The whole map of layer <see cref="ArtefactStats.Param"/> explored for the owner (NEASHOWMAP0 surface, NEASHOWMAP1 tunnels).</summary>
    ShowMap = 0x100,
    /// <summary>A mission artefact: the mission script's Artefact event decides (NEASPECIAL*, the flags of Capture the Flag).</summary>
    Special = 0x8000,
}

/// <summary>The rules of an artefact type: <c>ArtifactMask</c>, <c>ArtifactParam</c> and <c>RespawnTime</c> (ticks; -1 never).</summary>
public sealed record ArtefactStats(ArtefactEffects Effects, int Param = 0, int RespawnTime = -1)
{
    /// <summary>Types the rules do not know: handled as mission artefacts (the script decides, no respawn).</summary>
    public static readonly ArtefactStats Unknown = new(ArtefactEffects.Special);
}

/// <summary>An artefact lying on a cell (placed by the level, by a script's CreateArtefact, or respawned).</summary>
public sealed class Artefact
{
    public required int Id { get; init; }
    /// <summary>The rules' entity name (NEAAMMO, NEASPECIAL1, NEABANNERUCS, ...).</summary>
    public required string Type { get; init; }
    public required int X { get; init; }
    public required int Y { get; init; }
    /// <summary>0 surface, 1 underground.</summary>
    public int Layer { get; init; }
    /// <summary>The script's artefact number (the Artefact event's first argument), -1 for none.</summary>
    public int Number { get; init; } = -1;
    /// <summary>The script's special type (artefactSpecialAIOther 0, ...NewAreaLocation 1, ...EnemyMainBaseLocation 2), -1 for none.</summary>
    public int SpecialType { get; init; } = -1;
    /// <summary>
    /// The player of the 7-argument CreateArtefact, -1 for none: the artefact is seen by that player like one of its own
    /// buildings (presentation; anyone can still pick it up).
    /// </summary>
    public int Player { get; init; } = -1;
    public required ArtefactStats Stats { get; init; }
    /// <summary>Tick it was placed.</summary>
    public int PlacedTick { get; init; }
    /// <summary>Ticks until the next look for a vehicle on the cell (the original's byte at +0x74).</summary>
    internal int CheckCountdown { get; set; }
}

/// <summary>
/// Artefacts (Earth2150.exe, read 2026-10-22): an artefact looks for a vehicle on its cell every
/// <see cref="ArtefactCheckInterval"/> ticks (the passive objects' check at <c>0x54FDB0</c>, first one 11 ticks after it
/// appeared), on its layer. Any player's vehicle can pick it up, aircraft in flight excepted [M]. The effects of its
/// <see cref="ArtefactEffects"/> apply, and it is taken only when one of them changed something (a full-health unit
/// leaves a repair artefact lying); money and the map always count. A taken artefact comes back on the same cell after
/// <c>RespawnTime / artefactRespawnDivide</c> ticks (the console variable, 4 at every new game) unless its RespawnTime is
/// -1; one with RespawnTime 0 stays where it is. Mission artefacts (<see cref="ArtefactEffects.Special"/>) raise
/// <see cref="ArtefactVisited"/> instead: the mission runtime asks the script's Artefact event, and a true result takes
/// it (<see cref="TakeArtefact"/>). Deterministic: artefacts are checked in placement order, the vehicle is the lowest id.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks between two looks of an artefact for a vehicle on its cell (the original resets a countdown of 10).</summary>
    public const int ArtefactCheckInterval = 11;

    private readonly List<Artefact> _artefacts = [];
    private readonly List<ArtefactRespawn> _artefactRespawns = [];
    private readonly List<SimEvent> _deferredEvents = [];
    private int _nextArtefactId = 1;

    private sealed class ArtefactRespawn(string type, int x, int y, int layer, int number, int specialType, ArtefactStats stats, int countdown)
    {
        public string Type { get; } = type;
        public int X { get; } = x;
        public int Y { get; } = y;
        public int Layer { get; } = layer;
        public int Number { get; } = number;
        public int SpecialType { get; } = specialType;
        public ArtefactStats Stats { get; } = stats;
        public int Countdown { get; set; } = countdown;
    }

    /// <summary>Artefacts on the map, in placement order.</summary>
    public IReadOnlyList<Artefact> Artefacts => _artefacts;

    /// <summary>Taken artefacts waiting to come back.</summary>
    public int PendingArtefactRespawns => _artefactRespawns.Count;

    /// <summary>The rules of an artefact type (set by the game layer and the mission runtime from the original parameters).</summary>
    public Func<string, ArtefactStats?>? ArtefactResolver { get; set; }

    /// <summary>
    /// The original's console variable <c>artefactRespawnDivide</c> (Earth2150.exe <c>0x74112C</c>): set to 4 at every new
    /// game, a respawn waits RespawnTime divided by it; -1 turns respawning off.
    /// </summary>
    public int ArtefactRespawnDivide { get; set; } = 4;

    /// <summary>
    /// Places an artefact on cell (x, y) of a layer. Its rules come from <paramref name="stats"/>, else
    /// <see cref="ArtefactResolver"/>; unknown types are mission artefacts. A player outside 0..15 means none.
    /// </summary>
    public Artefact PlaceArtefact(string type, int x, int y, int layer = SurfaceLayer, int number = -1, int specialType = -1, int player = -1,
        ArtefactStats? stats = null)
    {
        var artefact = new Artefact
        {
            Id = _nextArtefactId++, Type = type, X = x, Y = y, Layer = layer == UndergroundLayer ? UndergroundLayer : SurfaceLayer,
            Number = number, SpecialType = specialType, Player = VisionGrid.IsPlayer(player) ? player : -1,
            Stats = stats ?? ArtefactResolver?.Invoke(type) ?? ArtefactStats.Unknown, PlacedTick = Tick,
            CheckCountdown = ArtefactCheckInterval - 1,
        };
        _artefacts.Add(artefact);
        return artefact;
    }

    /// <summary>The artefact with this id, or null once taken.</summary>
    public Artefact? FindArtefact(int id) => _artefacts.Find(a => a.Id == id);

    /// <summary>
    /// A mission artefact the script's Artefact event returned true for: removed (and back after its respawn time, if it
    /// has one), with an <see cref="ArtefactTaken"/> event in the next step. Call between steps.
    /// </summary>
    public bool TakeArtefact(int artefactId, int unitId)
    {
        if (FindArtefact(artefactId) is not { } artefact)
            return false;
        var owner = Find(unitId)?.Owner ?? NeutralOwner;
        var removed = Remove(artefact);
        _deferredEvents.Add(new ArtefactTaken(Tick, artefact.Id, artefact.Type, artefact.X, artefact.Y, artefact.Layer, unitId, owner,
            artefact.Stats.Effects, artefact.SpecialType, removed));
        return true;
    }

    /// <summary>Removes an artefact without effect (scripts, tools); no respawn.</summary>
    public bool RemoveArtefact(int artefactId) => _artefacts.RemoveAll(a => a.Id == artefactId) > 0;

    /// <summary>Events produced between steps (scripts' decisions); they go out with the next step's events.</summary>
    private void FlushDeferredEvents()
    {
        if (_deferredEvents.Count == 0)
            return;
        _events.AddRange(_deferredEvents);
        _deferredEvents.Clear();
    }

    private void UpdateArtefacts()
    {
        // Respawns first (the original's list at 0x5686E0): a countdown that has run out places the artefact again.
        for (var i = 0; i < _artefactRespawns.Count; i++)
        {
            var respawn = _artefactRespawns[i];
            var left = respawn.Countdown;
            respawn.Countdown = left - 1;
            if (left > 0)
                continue;
            _artefactRespawns.RemoveAt(i--);
            PlaceArtefact(respawn.Type, respawn.X, respawn.Y, respawn.Layer, respawn.Number, respawn.SpecialType, stats: respawn.Stats);
        }

        if (_artefacts.Count == 0)
            return;
        List<(Artefact Artefact, Unit Unit)>? touched = null;
        foreach (var artefact in _artefacts)
        {
            var left = artefact.CheckCountdown;
            artefact.CheckCountdown = left - 1;
            if (left > 0)
                continue;
            artefact.CheckCountdown = ArtefactCheckInterval - 1;
            if (VehicleOn(artefact) is { } unit)
                (touched ??= []).Add((artefact, unit));
        }

        if (touched == null)
            return;
        foreach (var (artefact, unit) in touched)
            Touch(artefact, unit);
    }

    /// <summary>
    /// The unit (lowest id) standing on the artefact's cell on its layer: a vehicle, or a building standing there (the
    /// original takes every object of its unit classes, class & 0x101; walls and bridge pieces are passive objects),
    /// aircraft in flight excepted.
    /// </summary>
    private Unit? VehicleOn(Artefact artefact)
    {
        foreach (var unit in _units)
        {
            if (unit.IsAlive && !unit.IsAircraft && unit.Layer == artefact.Layer && unit.Position.Cell == (artefact.X, artefact.Y) &&
                unit.Stats.Works is not (WorksKind.Wall or WorksKind.Bridge))
                return unit;
        }

        return null;
    }

    private void Touch(Artefact artefact, Unit unit)
    {
        if ((artefact.Stats.Effects & ArtefactEffects.Special) != 0)
        {
            // The mission script's Artefact(number, player) decides (MissionRuntime); no script: it stays.
            _events.Add(new ArtefactVisited(Tick, artefact.Id, artefact.Number, unit.Id, unit.Owner));
            return;
        }

        if (!ApplyArtefact(artefact, unit))
            return;
        var removed = Remove(artefact);
        _events.Add(new ArtefactTaken(Tick, artefact.Id, artefact.Type, artefact.X, artefact.Y, artefact.Layer, unit.Id, unit.Owner,
            artefact.Stats.Effects, artefact.SpecialType, removed));
    }

    /// <summary>
    /// Removes a taken artefact and schedules its return: RespawnTime / <see cref="ArtefactRespawnDivide"/> ticks later
    /// (unsigned division, as the original), never for RespawnTime -1 or a divide of -1. RespawnTime 0 keeps it on the map.
    /// </summary>
    private bool Remove(Artefact artefact)
    {
        var respawn = artefact.Stats.RespawnTime;
        if (respawn != -1 && ArtefactRespawnDivide != -1)
        {
            if (respawn == 0)
                return false;
            var ticks = ArtefactRespawnDivide > 0 ? (int)((uint)respawn / (uint)ArtefactRespawnDivide) : respawn;
            _artefactRespawns.Add(new ArtefactRespawn(artefact.Type, artefact.X, artefact.Y, artefact.Layer, artefact.Number, artefact.SpecialType,
                artefact.Stats, ticks));
        }

        _artefacts.Remove(artefact);
        return true;
    }

    /// <summary>The effects of the artefact's mask on the vehicle (Earth2150.exe 0x4152F0..0x415750); true if anything changed.</summary>
    private bool ApplyArtefact(Artefact artefact, Unit unit)
    {
        var effects = artefact.Stats.Effects;
        var param = artefact.Stats.Param;
        var taken = false;
        if ((effects & ArtefactEffects.RegenerateHp) != 0 && unit.Hp < unit.MaxHp)
        {
            unit.Hp = unit.MaxHp;
            taken = true;
        }

        // Laser heat back down to the air's warmth (0x415310 sets the base heat, see SimWorld.BaseHeat).
        var baseHeat = BaseHeat(unit.Stats.CalorificCapacity, AmbientTemperature);
        if ((effects & ArtefactEffects.RegenerateTemperature) != 0 && unit.Temperature > baseHeat)
        {
            unit.Temperature = baseHeat;
            unit.UntouchedHeat = System.Math.Min(unit.UntouchedHeat, baseHeat); // never above the heat itself (Unit.UntouchedHeat)
            taken = true;
        }

        if ((effects & ArtefactEffects.RegenerateElectronics) != 0 && unit.Electronics > 0)
        {
            unit.Electronics = 0;
            taken = true;
        }

        if ((effects & ArtefactEffects.RegenerateShield) != 0 && unit.ShieldGenerator is { } generator && unit.Shield < generator.Max)
        {
            unit.Shield = generator.Max;
            taken = true;
        }

        if ((effects & ArtefactEffects.RegenerateExternalAmmo) != 0)
            taken |= RefillWeapons(unit, external: true);
        if ((effects & ArtefactEffects.RegenerateEnergyAmmo) != 0)
            taken |= RefillWeapons(unit, external: false);
        if ((effects & ArtefactEffects.GiveShieldGenerator) != 0)
            taken |= GiveShieldGenerator(unit, param);
        if ((effects & ArtefactEffects.GiveMoney) != 0)
        {
            Player(unit.Owner).Money += param;
            taken = true;
        }

        if ((effects & ArtefactEffects.ShowMap) != 0)
        {
            if (VisionGrid.IsPlayer(unit.Owner) && (param != UndergroundLayer || HasUnderground))
            {
                VisionFor(param == UndergroundLayer ? UndergroundLayer : SurfaceLayer).ExploreAll((ushort)(1 << unit.Owner));
                _visionDirty = true;
            }

            taken = true;
        }

        return taken;
    }

    /// <summary>Weapons with ammunition from supply (<paramref name="external"/>) or all others back to a full magazine.</summary>
    private static bool RefillWeapons(Unit unit, bool external)
    {
        var changed = false;
        foreach (var weapon in unit.Weapons)
        {
            if (weapon.Stats.NeedsSupply != external || weapon.Ammo >= weapon.Stats.MagazineSize)
                continue;
            weapon.Ammo = weapon.Stats.MagazineSize;
            weapon.RechargeTicks = 0;
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// A shield generator of level min(<paramref name="level"/>, the chassis' biggest) unless the unit already has one at
    /// least that big; chassis without shields get nothing (0x415750).
    /// </summary>
    private bool GiveShieldGenerator(Unit unit, int level)
    {
        var options = unit.Stats.ShieldOptions;
        if (options.Count == 0)
            return false;
        var allowed = System.Math.Min(level, options.Max(o => o.Level));
        if (unit.ShieldGenerator is { } fitted && fitted.Level >= allowed)
            return false;
        ShieldStats? best = null;
        foreach (var option in options)
        {
            if (option.Level <= allowed && (best == null || option.Level > best.Level))
                best = option;
        }

        if (best == null)
            return false;
        FitShield(unit, best);
        return true;
    }

    /// <summary>Artefact state for <see cref="StateHash"/> (0 without artefacts, so worlds without any hash as before).</summary>
    private ulong ArtefactHash()
    {
        if (_artefacts.Count == 0 && _artefactRespawns.Count == 0)
            return 0;
        var hash = 1469598103934665603UL;
        void Mix(long v)
        {
            for (var i = 0; i < 8; i++)
            {
                hash ^= (byte)(v >> (i * 8));
                hash *= 1099511628211UL;
            }
        }

        foreach (var a in _artefacts)
        {
            Mix(a.Id);
            Mix(a.X);
            Mix(a.Y);
            Mix(a.Layer);
            Mix(a.CheckCountdown);
        }

        foreach (var r in _artefactRespawns)
        {
            Mix(r.X);
            Mix(r.Y);
            Mix(r.Countdown);
        }

        return hash == 0 ? 1 : hash;
    }
}
