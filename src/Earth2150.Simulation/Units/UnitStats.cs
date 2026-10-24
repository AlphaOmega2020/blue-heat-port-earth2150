using Earth2150.Simulation.Math;

namespace Earth2150.Simulation.Units;

/// <summary>Static rules of one weapon mount (filled from the original parameters by the game layer).</summary>
public sealed class WeaponStats
{
    public required string Id { get; init; }
    /// <summary>Hard-point index (0..3) the weapon is mounted on; sub-weapons share their host's slot.</summary>
    public int Slot { get; init; }
    /// <summary>Range in cells.</summary>
    public required Fix Range { get; init; }
    public required int Damage { get; init; }
    /// <summary>Ticks between shots.</summary>
    public int ShootDelay { get; init; } = 20;
    /// <summary>
    /// The original's ShootDelay plus its missile's TimeOfShoot: the cycle the original rates damage per second by (its
    /// designer and unit info, see <see cref="Combat.CombatMath.RatedDamage"/>). Display only; 0 = use <see cref="ShootDelay"/>.
    /// </summary>
    public int RatedCycle { get; init; }
    /// <summary>
    /// Ammunition weapons: ticks to refill an empty magazine (0 = never empties). Energy weapons
    /// (<see cref="Regenerates"/>): ticks to recharge one charge of the battery.
    /// </summary>
    public int ReloadDelay { get; init; }
    /// <summary>Rounds per magazine (ammunition weapons with a reload delay) or charges of an energy battery.</summary>
    public int MagazineSize { get; init; } = 1;
    /// <summary>
    /// Projectiles (barrels) fired together per shot; each uses one round or charge and deals <see cref="Damage"/>
    /// (original FireType: Single 1, Full all barrels, Half half of them).
    /// </summary>
    public int Projectiles { get; init; } = 1;
    /// <summary>
    /// Energy battery: <see cref="MagazineSize"/> charges, one recharged every <see cref="ReloadDelay"/> ticks; the weapon
    /// fires while it has charge. Otherwise the magazine refills all at once after an empty one.
    /// </summary>
    public bool Regenerates { get; init; }
    /// <summary>What a hit does to the target (hull damage, laser heat, electronic disabling).</summary>
    public WeaponEffect Effect { get; init; }
    /// <summary>Passes shields (original damage flag NoShield: bullets, rockets, bombs); otherwise shields absorb it first.</summary>
    public bool ShieldPiercing { get; init; }
    /// <summary>The projectile follows its target (cannot be dodged), like the LC electro-cannon's bolts.</summary>
    public bool Homing { get; init; }
    /// <summary>
    /// Better ammunition of the weapon's missile line in upgrade order (original research type Ammo, e.g. MIS_CH1 →
    /// MIS_CH2..4); a shot uses the best one its owner has researched (see SimWorld.AmmoFor).
    /// </summary>
    public IReadOnlyList<AmmoUpgrade> AmmoUpgrades { get; init; } = [];
    /// <summary>Projectile speed in cells per tick; zero = instant hit.</summary>
    public Fix ProjectileSpeed { get; init; }
    /// <summary>
    /// Area damage radius in cells (the missile's HitRange); zero = direct hit on the target only. Damage falls off
    /// linearly from full at the impact point to nothing at the radius, as in the original.
    /// </summary>
    public Fix AreaRadius { get; init; }
    /// <summary>Can engage aircraft (original TargetType 1: chain guns, rockets, SDI). Ground-only otherwise.</summary>
    public bool CanTargetAir { get; init; }
    /// <summary>Energy damage ignores armour (lasers, electro, sonic, plasma).</summary>
    public bool Energy { get; init; }
    /// <summary>
    /// Ammunition weapon (original NeedExternal 1): its <see cref="MagazineSize"/> rounds are only refilled by supply
    /// (transporters, supply centres; see SimWorld.Support). An empty one cannot fire unless
    /// <see cref="CombatTuning.AmmoFallback"/> brings back the old timed refill.
    /// </summary>
    public bool NeedsSupply { get; init; }
    /// <summary>Credits per round resupplied (the missile's Cost: artillery shells 500, bombs 20, everything else 0).</summary>
    public int RoundCost { get; init; }
    /// <summary>Turret traverse in binary-angle units per tick.</summary>
    public int TurnRate { get; init; } = 1024;
    /// <summary>Mount centre heading relative to the hull (binary angle).</summary>
    public int MountYaw { get; init; }
    /// <summary>Allowed deviation from the mount centre (binary angle); 32768 = unrestricted.</summary>
    public int YawHalfRange { get; init; } = 32768;
}

public enum StructureRole
{
    None,
    /// <summary>Extracts containers from nearby resource cells (ED/UCS mine).</summary>
    Mine,
    /// <summary>Smelts delivered containers into credits.</summary>
    Refinery,
    /// <summary>Extracts and smelts in place (LC mining refinery).</summary>
    MiningRefinery,
    PowerPlant,
    Factory,
    /// <summary>Advances the owner's research while powered.</summary>
    ResearchCenter,
    /// <summary>
    /// Tunnel entrance (EDBEN1/2, UCSBEN1/2): a lift pad. A finished entrance on each layer at the same cell connects
    /// the surface with the underground (see SimWorld.Underground).
    /// </summary>
    TunnelEntrance,
    /// <summary>
    /// Supply centre (original BuildingType SupplyCenter: EDBAB/UCSBAB "Versorgungsdepot", LCBAB
    /// "Aero-Versorgungszentrum"): supply transporters load ammunition here, and units next to it are resupplied.
    /// </summary>
    SupplyCenter,
    /// <summary>
    /// Landing zone (original BuildingType TransportCenter: EDBLZ, UCSBLZ, LCBLZ): its transporter flies units between
    /// the worlds of a campaign (see SimWorld.Transport).
    /// </summary>
    LandingZone,
    /// <summary>Space port (original SpaceStation: EDBSS, UCSBSS "Kosmodrom", LCBSS): launches credits to orbit (evacuation).</summary>
    SpacePort,
}

/// <summary>Rules of a building.</summary>
public sealed class StructureStats
{
    public StructureRole Role { get; init; }
    /// <summary>
    /// Shipyard (WaterBase): stands on the shore line, partly over water, and its ships leave onto the water
    /// (placement rule: <see cref="SimWorld.SiteProblem"/>).
    /// </summary>
    public bool Shipyard { get; init; }
    /// <summary>Ticks to extract one container (mines) at full power.</summary>
    public int TicksPerContainer { get; init; }
    /// <summary>Ticks to smelt one container (refineries) at full power.</summary>
    public int SmeltTicks { get; init; }
    public int PowerProduced { get; init; }
    public int PowerNeeded { get; init; }
    /// <summary>Containers a mine or refinery can hold.</summary>
    public int Storage { get; init; } = 6;
    /// <summary>Tunnel entrances: profile id of the room dug below them (Building.BuildingTunnelNumber), or -1.</summary>
    public int TunnelId { get; init; } = -1;
    /// <summary>Surface tunnel entrances: blueprint of the lift's underground end (EDBEN1 → EDBEN2), placed when finished.</summary>
    public string? LowerEntrance { get; init; }
    /// <summary>
    /// Production buildings: the cell in front of the door in model space (x along the building's heading, y to its
    /// right, relative to the anchor cell), from the mesh's MV slot (where the original drives a new unit from the PR
    /// production point inside). Units leave along the heading. Null: one cell ahead of the anchor (see SimWorld.ExitCellOf).
    /// </summary>
    public (int X, int Y)? Exit { get; init; }
    /// <summary>
    /// Credits per transport (the rules' ResourcesPerTransport): a transport base's resource transporter load (2000), a
    /// space port's shuttle (10,000). 0: not given.
    /// </summary>
    public int ShipmentSize { get; init; }
    /// <summary>
    /// The building's output goes off-world by transporter (original output "transport sluice": the ED/UCS transport
    /// bases, LC's mining refinery): in a campaign mission it is shipped to the home base (SimWorld.ShipsResources).
    /// </summary>
    public bool ShipsResources { get; init; }
    /// <summary>
    /// Landing zones: the blueprint of their unit transporter (the rules' TransporterId: EDUTA1, UCSUTA1, LCUTA1), the one
    /// the original model of the two-world campaign puts over a zone (see SimWorld.Transporter). Null: not given.
    /// </summary>
    public string? Transporter { get; init; }
}

public enum HarvestMode
{
    /// <summary>Digs containers directly from resource cells (UCS harvesters).</summary>
    Dig,
    /// <summary>Carries containers from mines to refineries (ED container transporters).</summary>
    Carry,
}

/// <summary>Rules of a resource-gathering unit.</summary>
public sealed class HarvestStats
{
    public required HarvestMode Mode { get; init; }
    public int Capacity { get; init; } = 2;
    /// <summary>Ticks per container to dig (Dig) or load (Carry).</summary>
    public int TicksPerContainer { get; init; } = 40;
}

/// <summary>Static rules of a unit type.</summary>
public sealed class UnitStats
{
    public required int MaxHp { get; init; }
    /// <summary>Price in credits (chassis plus mounted parts).</summary>
    public int Cost { get; init; }
    /// <summary>Production/construction time in ticks at full power.</summary>
    public int BuildTicks { get; init; } = 200;
    /// <summary>Whether this unit can construct buildings.</summary>
    public bool CanBuild { get; init; }
    /// <summary>
    /// Builders: binary angle the builder turns to, relative to the direction of the site it works on (the rules'
    /// BuildObjectAnimationAngle: 128 = half a turn, so the crane at the back reaches over the site).
    /// </summary>
    public int BuildFacing { get; init; }
    /// <summary>Which cells the unit may enter (ground, hover, naval, air).</summary>
    public Navigation.MovementClass Movement { get; init; }
    /// <summary>Research topics that must be completed before this can be produced or built.</summary>
    public IReadOnlyList<int> RequiredResearch { get; init; } = [];
    /// <summary>Set for buildings: they never move and occupy footprint cells.</summary>
    public StructureStats? Structure { get; init; }
    public HarvestStats? Harvest { get; init; }
    /// <summary>Walls and bridges a builder can put up (null for everything else).</summary>
    public BuilderStats? Builder { get; init; }
    /// <summary>Set for wall segments, bridge pieces and laser-fence towers (see <see cref="WorksKind"/>).</summary>
    public WorksKind Works { get; init; }
    /// <summary>Percent reduction of physical damage.</summary>
    public int Armor { get; init; }
    /// <summary>Cells per second.</summary>
    public Fix Speed { get; init; } = Fix.FromInt(2);
    /// <summary>Binary-angle units per second.</summary>
    public int TurnRate { get; init; } = 32768;
    /// <summary>
    /// Sight radius in whole cells (fog of war). The game layer derives it from the rules' sight levels (see
    /// docs/formats/PAR.md); the default covers a 6-cell weapon plus <see cref="SimWorld.AcquisitionBonus"/>.
    /// </summary>
    public int SightRadius { get; init; } = 10;
    public IReadOnlyList<WeaponStats> Weapons { get; init; } = [];
    /// <summary>
    /// Heat a unit takes from lasers before its fuel or ammunition explodes (original CalorificCapacity); 0 = lasers
    /// damage the hull instead.
    /// </summary>
    public int CalorificCapacity { get; init; }
    /// <summary>
    /// Resistance of the electronics to ion and electro hits (original DisableResist): the unit is disabled while its
    /// <see cref="Unit.Electronics"/> damage exceeds it; 0 = <see cref="Unit.DefaultDisableResist"/>.
    /// </summary>
    public int DisableResist { get; init; }
    /// <summary>
    /// Electronics recover on their own even from <see cref="Unit.ElectronicsCap"/> (original StoreableFlags bit 1, set on
    /// every LC entity, which have no repair units). Others stay disabled at the cap until a repair unit fixes them.
    /// </summary>
    public bool ElectronicsRecover { get; init; }
    /// <summary>Hit points regenerated every <see cref="SimWorld.HpRegenTicks"/> ticks (LC units and buildings 1).</summary>
    public int HpRegeneration { get; init; }
    /// <summary>
    /// Shield generators the chassis can carry, smallest first (the faction's line up to the chassis'
    /// MaxShieldUpgrade). Production fits the best one the owner has researched (see SimWorld.BestShield).
    /// </summary>
    public IReadOnlyList<ShieldStats> ShieldOptions { get; init; } = [];
    /// <summary>Repair equipment (RepTure unit), or null (see SimWorld.Support).</summary>
    public RepairStats? Repair { get; init; }
    /// <summary>Set for ammunition supply transporters (see SimWorld.Support).</summary>
    public SupplyStats? Supply { get; init; }
    /// <summary>LC regenerator aura (see SimWorld.Support), or null.</summary>
    public RegeneratorStats? Regenerator { get; init; }
    /// <summary>
    /// Unit transporters between the worlds of a campaign (original UnitTransporter EDUTA1, UCSUTA1, LCUTA1): units on
    /// board at most (the rules' UnitsCount, 10). 0 for everything else. Such a unit takes no movement or combat orders;
    /// its own commands are those of SimWorld.Transporter.
    /// </summary>
    public int TransportCapacity { get; init; }

    private Fix? _areaRange;
    /// <summary>The longest range among the weapons that do area damage (they are the ones that can shell the ground); zero when there is none.</summary>
    public Fix AreaWeaponRange => _areaRange ??= Weapons.Where(w => w.AreaRadius > Fix.Zero).Select(w => w.Range).DefaultIfEmpty(Fix.Zero).Max();

    private Fix? _maxRange;
    public Fix MaxRange => _maxRange ??= Weapons.Count == 0 ? Fix.Zero : Weapons.Max(w => w.Range); // the weapons never change after construction
}

/// <summary>Mutable state of one weapon on a unit.</summary>
public sealed class WeaponState(WeaponStats stats)
{
    public WeaponStats Stats { get; } = stats;
    /// <summary>Turret yaw relative to the mount centre (binary angle).</summary>
    public int TurretYaw { get; internal set; }
    public int Cooldown { get; internal set; }
    public int Ammo { get; internal set; } = stats.MagazineSize;
    /// <summary>Ticks accumulated towards the next battery charge (energy weapons).</summary>
    public int RechargeTicks { get; internal set; }
}

/// <summary>One researched ammunition level: its damage per projectile and whether it is guided (homes on its target).</summary>
public sealed class AmmoUpgrade
{
    public required string Id { get; init; }
    public IReadOnlyList<int> RequiredResearch { get; init; } = [];
    public required int Damage { get; init; }
    public bool Homing { get; init; }
    /// <summary>Credits per round of this ammunition when resupplied (the missile's Cost).</summary>
    public int RoundCost { get; init; }
}

/// <summary>What a weapon hit does (original missile types).</summary>
public enum WeaponEffect
{
    /// <summary>Hull damage (bullets, rockets, plasma, sonic ...).</summary>
    Damage,
    /// <summary>Lasers: heat the target; it explodes when the heat reaches its <see cref="UnitStats.CalorificCapacity"/>.</summary>
    Heat,
    /// <summary>Ion cannons: disable the target's electronics (it cannot move or fire) without damaging the hull.</summary>
    Disable,
    /// <summary>Electro-cannons: hull damage and a short electronic jam.</summary>
    DamageAndDisable,
}

/// <summary>One shield generator (original ShieldGenerator entity): absorbs damage that does not pierce shields.</summary>
public sealed class ShieldStats
{
    public required string Id { get; init; }
    /// <summary>0 small, 1 medium, 2 big.</summary>
    public int Level { get; init; }
    /// <summary>Shield points (ShieldValue).</summary>
    public required int Max { get; init; }
    /// <summary>Ticks per regeneration step (ReloadTime); each step restores one shield point (CombatTuning.ShieldRegenPoints).</summary>
    public int RegenTicks { get; init; } = 20;
    /// <summary>Price added to the unit (ShieldCost).</summary>
    public int Cost { get; init; }
    public IReadOnlyList<int> RequiredResearch { get; init; } = [];
}
