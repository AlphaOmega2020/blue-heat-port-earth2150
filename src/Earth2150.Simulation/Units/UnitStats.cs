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
    /// The rules' ShootDelay, which experience shortens (Earth2150.exe 0x44FE6A); -1 = <see cref="ShootDelay"/>. The shot
    /// then waits at least <see cref="BeamTicks"/> (see SimWorld.ExperiencedDelay).
    /// </summary>
    public int BaseShootDelay { get; init; } = -1;
    /// <summary>How long one shot lasts (the missile's TimeOfShoot: a laser beam); experience does not shorten it.</summary>
    public int BeamTicks { get; init; }
    /// <summary>
    /// The original's pace: an aimed weapon looks for its shot only every so many ticks (its wake counter, set to 10 after
    /// every look and every shot: Earth2150.exe 0x44F6E4, 0x44F6FF, 0x450D41), so a weapon at a target that stands still
    /// fires every <c>11 × ⌈ShootDelay / 11⌉</c> ticks. The rules adapter sets <see cref="Combat.WeaponPace.OriginalRecheckTicks"/>;
    /// 0 or 1 = every tick (hand-made weapons).
    /// </summary>
    public int RecheckTicks { get; init; }
    /// <summary>
    /// Turns to its target again before it fires when the shooter or the target has moved a quarter cell since it aimed
    /// (the weapon flag 0x40, 0x44FB23): laser, electro, chain guns and cannons, rockets, anti-rocket, ion and plasma,
    /// unless the barrel is animated or fixed (0x44C9C7-0x44CA1D). Artillery, sonic, grenades and bombs fire on.
    /// </summary>
    public bool ReAimsOnMove { get; init; }
    /// <summary>
    /// Holds its beam for <see cref="BeamTicks"/> + 1 ticks after a shot, and only then waits its delay (the weapon state 5:
    /// lasers, electro and SDI, 0x4511B0 returns 0 for them; 0x4502A6). Such a weapon fires every
    /// <c>BeamTicks + 1 + delay</c> ticks, then waits for its next look (<see cref="RecheckTicks"/>). The port's SDI keeps its
    /// own anti-missile loop (SimWorld.SuperWeapons, issue #84), which does not use this yet.
    /// </summary>
    public bool HoldsBeam { get; init; }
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
    /// fires only with charges for a whole salvo (<see cref="Projectiles"/>). Otherwise the magazine refills all at once after an empty one.
    /// </summary>
    public bool Regenerates { get; init; }
    /// <summary>What a hit does to the target (hull damage, laser heat, electronic disabling).</summary>
    public WeaponEffect Effect { get; init; }
    /// <summary>Passes shields (original damage flag NoShield: bullets, rockets, bombs); otherwise shields absorb it first.</summary>
    public bool ShieldPiercing { get; init; }
    /// <summary>
    /// Legacy flight only (<see cref="ShotFlight.Legacy"/>): the projectile follows its target. The original's flights
    /// take their guidance from the ammunition instead (<see cref="GuidanceTicks"/>).
    /// </summary>
    public bool Homing { get; init; }
    /// <summary>
    /// Better ammunition of the weapon's missile line in upgrade order (original research type Ammo, e.g. MIS_CH1 →
    /// MIS_CH2..4); a shot uses the best one its owner has researched (see SimWorld.AmmoFor).
    /// </summary>
    public IReadOnlyList<AmmoUpgrade> AmmoUpgrades { get; init; } = [];
    /// <summary>
    /// How a shot flies (docs/formats/PAR.md "Projectile flight"): the rules adapter maps the missile's Type to it.
    /// Hand-made weapons default to <see cref="ShotFlight.Legacy"/>, the port's earlier straight flight.
    /// </summary>
    public ShotFlight Flight { get; init; }
    /// <summary>
    /// The missile's Speed: position units (1/256 cell) per tick, the unit the original's flight times divide by
    /// (Earth2150.exe 0x4A1A00, 0x4A22E0, 0x4A27C0). Zero for instant kinds.
    /// </summary>
    public int MissileSpeed { get; init; }
    /// <summary>The weapon's barrel pitch (BarrelBetaAngle, 1/256 of a circle): where a grenade's arc and a rocket's flight start.</summary>
    public int BarrelPitch { get; init; }
    /// <summary>The base missile's PlusRangeOfFire in cells (better ammunition brings its own, see <see cref="AmmoUpgrade.PlusRange"/>).</summary>
    public int PlusRange { get; init; }
    /// <summary>
    /// The base missile's guidance: a guided rocket takes its target's aim point again every so many ticks (RocketType
    /// Guided50 8, Guided75 4, Guided100 1, Earth2150.exe 0x49F280); 0 = unguided.
    /// </summary>
    public int GuidanceTicks { get; init; }
    /// <summary>Legacy flight: projectile speed in cells per tick; zero = instant hit.</summary>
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
    /// <summary>
    /// Height of the barrel above the ground the unit stands on, in cells (the chassis' cannon mount plus the weapon's
    /// muzzle marker): where range and the line of fire are measured from (see SimWorld.WeaponDistance).
    /// </summary>
    public Fix MountHeight { get; init; }
    /// <summary>
    /// The shot needs a clear line through the terrain (the original's direct-fire missile types: laser, electro,
    /// chain gun and cannon, ion, plasma; see SimWorld.HasLineOfFire). Rockets, artillery, bombs and sonic fire freely.
    /// </summary>
    public bool LineOfFire { get; init; }
    /// <summary>Range is measured on the ground (2D) instead of in space (the original: bombs and sonic waves).</summary>
    public bool FlatRange { get; init; }
    /// <summary>
    /// The original's missile type (the weapon's AmmoType; the unit scripts' GetCannonType): 7 artillery (idle artillery
    /// waits for orders), 12 ion (passes over disabled targets); 0 = unknown. See SimWorld.Behaviour.
    /// </summary>
    public int AmmoType { get; init; }
    /// <summary>
    /// Fires only on command, never at units on its own (a missile silo's ballistic missile; SimWorld.SuperWeapons). Its
    /// rounds still come by supply.
    /// </summary>
    public bool Manual { get; init; }
    /// <summary>
    /// Anti-missile weapon (missile types 2 SDI laser and 9 anti-rocket; Earth2150.exe 0x44C95B flags those cannons): it
    /// shoots down interceptable missiles in flight instead of units (SimWorld.SuperWeapons).
    /// </summary>
    public bool AntiMissile { get; init; }
    /// <summary>Its shots can be shot down by anti-missile weapons (the missile's IsAntiRocketTarget: rockets, artillery).</summary>
    public bool Interceptable { get; init; }
    /// <summary>Research a round needs before supply delivers it (a silo's MIS_HR4: RES_ED_MHR4); empty: none.</summary>
    public IReadOnlyList<int> RoundResearch { get; init; } = [];

    /// <summary>Not a weapon that picks units to fire at (<see cref="Manual"/> or <see cref="AntiMissile"/>).</summary>
    public bool NoUnitTargets => Manual || AntiMissile;
}

/// <summary>
/// A point a unit is aimed at, relative to its position with the model at heading 0 (X ahead, Y to the right) and its
/// height above the ground, in cells: the mesh's hit-target markers (HT1..HT4).
/// </summary>
public readonly record struct AimPoint(Fix X, Fix Y, Fix Z);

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
    /// <summary>
    /// Teleporter (original BuildingType Teleport: UCSBTE): a vehicle driving onto its pad comes out at the door of the
    /// teleporter it is connected to (see SimWorld.Teleport).
    /// </summary>
    Teleporter,
}

/// <summary>Rules of a building.</summary>
public sealed class StructureStats
{
    public StructureRole Role { get; init; }
    /// <summary>
    /// The cells it takes for each quarter turn (the original's 4×4 mask of the mesh); null: the anchor cell alone. The
    /// simulation computes where a building stands from this (<see cref="SimWorld.FootprintOf"/>).
    /// </summary>
    public FootprintShape? Footprint { get; init; }
    /// <summary>
    /// The building's site completes itself once it is up, one unit of work a tick however many builders stand by, and its
    /// builder is held only for <see cref="DomeClosingTicks"/> (SimWorld.Production UpdateConstruction). In Earth2150.exe a site's
    /// remaining work falls by one an update and no builder is read (0x427D80 → 0x42B470). [port] Set for UCS's buildings only,
    /// ED's still need their builder (issue #189).
    /// </summary>
    public bool BuildsAlone { get; init; }
    /// <summary>
    /// With <see cref="BuildsAlone"/>: ticks the scaffold, a dome, takes to close, the time its builder is held (Earth2150.exe: the
    /// site's state 19 ends at the scaffold's EndOfClosingCopulaAnimation, 0x427D80, and the builder waits for that, 0x43AFB0
    /// states 68-69, 0x43E0B0). The original does no work meanwhile; the port counts the closing into the type's
    /// <see cref="UnitStats.WorkTicks"/> and works from the first tick [port], so a building without built-in
    /// equipment is done after the same time (equipment adds its build time to BuildTicks; the original takes the building's own).
    /// </summary>
    public int DomeClosingTicks { get; init; }
    /// <summary>
    /// Ticks the dome takes to open again after the work, 0 for a building without one: the last part of
    /// <see cref="UnitStats.BuildTicks"/>. The building stays under construction until then. In Earth2150.exe the end of the work
    /// (0x42B470) puts the building on the map switched off (its state 34) and the scaffold plays the frames after its closing one
    /// (state 22, 0x427D80), one an update; when they run out it is removed and the building switched on.
    /// </summary>
    public int DomeOpeningTicks { get; init; }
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
    /// <summary>Containers a mine holds ready: one, it starts the next when that one is taken (SimWorld.Containers).</summary>
    public int Storage { get; init; } = 1;
    /// <summary>
    /// Ticks a mine's crane runs a new container out, or a refinery takes one in: one frame of the mesh's class B animation
    /// a tick (mesh byte +0x16; EDBMI and EDBRE 32). 0: at once.
    /// </summary>
    public int CraneTicks { get; init; }
    /// <summary>Refineries fed through a sluice (UCS, ResourceInputOutput without a container bit): no transporter unloads there.</summary>
    public bool Sluice { get; init; }
    /// <summary>Tunnel entrances: profile id of the room dug below them (Building.BuildingTunnelNumber), or -1.</summary>
    public int TunnelId { get; init; } = -1;
    /// <summary>Surface tunnel entrances: blueprint of the lift's underground end (EDBEN1 → EDBEN2), placed when finished.</summary>
    public string? LowerEntrance { get; init; }
    /// <summary>
    /// Production buildings (also teleporters and tunnel entrances): the cell in front of the door in model space (x along
    /// the building's heading, y to its right, relative to the anchor cell), from the mesh's MV slot (where the original
    /// drives a new unit from the PR production point inside). Units leave along the heading. Null: one cell ahead of the
    /// anchor (see SimWorld.ExitCellOf).
    /// </summary>
    public (int X, int Y)? Exit { get; init; }
    /// <summary>
    /// Teleporters: the pad vehicles drive onto, in model space like <see cref="Exit"/>, from the mesh's PR slot (the
    /// original's entrance point, vfunc 0x528 reads attachment 0x2E; UCSBTE (1, 1)). Null: the anchor cell. The door they
    /// come out of at the other end is <see cref="Exit"/> (MV, attachment 0x2F).
    /// </summary>
    public (int X, int Y)? Entry { get; init; }
    /// <summary>
    /// Landing zones and supply centres: the pad the transporter lands on, or where supply transporters load and aircraft rearm
    /// (SimWorld.Rearm), in model space like <see cref="Exit"/>, from the mesh's LN slot (attachment 48).
    /// </summary>
    public (int X, int Y)? Landing { get; init; }
    /// <summary>
    /// Mines, refineries and transport bases that take or hand over containers: the points where vehicles load and unload,
    /// in model space like <see cref="Exit"/>, from the mesh's TR1 and TR2 slots (ED's buildings have both, UCS's the first
    /// only). Null: none. Placement keeps them free (<see cref="SimWorld.ServiceCells"/>).
    /// </summary>
    public (int X, int Y)? Loading1 { get; init; }
    /// <inheritdoc cref="Loading1"/>
    public (int X, int Y)? Loading2 { get; init; }
    /// <summary>The point where aircraft load and unload containers, from the mesh's TR3 slot. Null: none.</summary>
    public (int X, int Y)? LoadingAir { get; init; }
    /// <summary>The headings of <see cref="Loading1"/>, <see cref="Loading2"/> and <see cref="LoadingAir"/> (a transporter turns its back to the container, 65,536 units per turn).</summary>
    public int Loading1Heading { get; init; }
    /// <inheritdoc cref="Loading1Heading"/>
    public int Loading2Heading { get; init; }
    /// <inheritdoc cref="Loading1Heading"/>
    public int LoadingAirHeading { get; init; }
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
    /// <summary>
    /// LC buildings: the blueprint of the building transporter that lowers them onto their site (the rules'
    /// BuildLCTransporterId, LCUBU). An order goes into the player's delivery queue instead of starting a site (see
    /// SimWorld.LcDelivery). Null: built on the ground.
    /// </summary>
    public string? DeliveredBy { get; init; }
    /// <summary>
    /// How high the building stands above the ground, in the terrain's 8.8 units: its mesh's tallest box top (MSH header
    /// 0x178). An LC building coming down sweeps the air bands up to there (SimWorld.LcDelivery). 0: unknown.
    /// </summary>
    public int BodyHeight { get; init; }
    /// <summary>
    /// Add-on buildings this one takes (the rules' SlaveBuildingId with MaxSubBuildingCount): LC solar power plants
    /// solar cells (LCBSB, 10), UCS nuclear plants reactors (UCSBPR, 4), ED ballistic control silos (EDBSI), UCS plasma
    /// control cannons (UCSBPC). The blueprint the add-on is placed with, its built-in equipment included (LC's solar cell:
    /// "LCBSB # LCCSB", the panel). Null: none. See SimWorld.AddOns.
    /// </summary>
    public string? AddOn { get; init; }
    /// <summary>How many add-ons it takes at most (MaxSubBuildingCount).</summary>
    public int MaxAddOns { get; init; }
    /// <summary>
    /// The building is an add-on of another (a master's SlaveBuildingId): its <see cref="PowerProduced"/> only counts
    /// while it is attached to a finished master of its owner (SimWorld.AddOns).
    /// </summary>
    public bool IsAddOn { get; init; }
    /// <summary>
    /// Energy battery (LC LCBBA): energy it stores, in power units times ticks (the rules' FullEnergyPowerInDay times
    /// a day of 16,384 ticks). 0: no battery. See SimWorld.AddOns.
    /// </summary>
    public int BatteryCapacity { get; init; }
    /// <summary>
    /// A building of the mass-destruction line (ED missile control and silos, UCS plasma control and cannons, LC weather
    /// control), or null. See SimWorld.SuperWeapons.
    /// </summary>
    public SuperWeaponStats? Super { get; init; }
    /// <summary>
    /// Solar power (LC solar cells): its output is scaled down under clouds, 40 % + 60 % × (255 − cloud density) / 255
    /// (Earth2150.exe 0x423020). See SimWorld.Weather.
    /// </summary>
    public bool Solar { get; init; }

    // ---- power networks (SimWorld.Power)

    /// <summary>
    /// Power plants and transmitters: buildings within this many cells of it (the original's octagonal distance between
    /// the positions) can draw power from its network (the rules' PowerTransmitterRange: ED plant 10, UCS plant and
    /// transmitter 8, LC solar plant 500).
    /// </summary>
    public int PowerRange { get; init; }
    /// <summary>
    /// Power plants and transmitters: other plants and transmitters within this many cells join its network
    /// (ConnectTransmitterRange: ED plant 10, UCS plant and transmitter 16, LC solar plant 500).
    /// </summary>
    public int ConnectRange { get; init; }
    /// <summary>Energy transmitter (UCS UCSBET, BuildingType EnergyTransmitter): carries a network on without power of its own.</summary>
    public bool Transmitter { get; init; }
    /// <summary>Headquarters (BuildingType Headquater): its commands automate parts of the player's game (SimWorld.Power).</summary>
    public bool Headquarters { get; init; }

    /// <summary>A power plant of a network: produces power (its own or its add-ons') and is not an add-on itself.</summary>
    public bool IsPowerPlant => !IsAddOn && (Role == StructureRole.PowerPlant || PowerProduced > 0);

    /// <summary>The building takes part in a power network: a plant, a transmitter, a battery or a consumer.</summary>
    public bool NeedsNetwork => !IsAddOn && (PowerNeeded > 0 || IsPowerPlant || Transmitter || BatteryCapacity > 0);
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
    /// <summary>
    /// Carry: ticks of the grabber's two runs, one frame a tick (the part's AnimContainerDown and AnimContainerUp ranges). It
    /// loads with the down run, takes the container and lifts it with the up run; it unloads the same way backwards.
    /// </summary>
    public int GrabDownTicks { get; init; }
    /// <inheritdoc cref="GrabDownTicks"/>
    public int GrabUpTicks { get; init; }
}

/// <summary>Static rules of a unit type.</summary>
public sealed class UnitStats
{
    public required int MaxHp { get; init; }
    /// <summary>Price in credits (chassis plus mounted parts).</summary>
    public int Cost { get; init; }
    /// <summary>Production/construction time in ticks at full power.</summary>
    public int BuildTicks { get; init; } = 200;
    /// <summary>
    /// The part of <see cref="BuildTicks"/> in which a site is worked on: all of it but the opening of its dome
    /// (<see cref="StructureStats.DomeOpeningTicks"/>). Health, ground and the refund run over it. At least 1.
    /// </summary>
    public int WorkTicks => System.Math.Max(BuildTicks - (Structure?.DomeOpeningTicks ?? 0), 1);
    /// <summary>Whether this unit can construct buildings.</summary>
    public bool CanBuild { get; init; }
    /// <summary>
    /// Builders: binary angle subtracted from the direction of the site it works on to give the heading it works with (the
    /// rules' BuildObjectAnimationAngle, Earth2150.exe 0x54B2E0: 128 = half a turn, so the crane at the back reaches over the
    /// site; SimWorld.WorkFacing).
    /// </summary>
    public int BuildFacing { get; init; }
    /// <summary>
    /// Builders: ticks the crane takes to go up before the work and down after it (the rules' AnimBuildObject start and end
    /// ranges, SimWorld.BuildArm); both 0: no crane to wait for.
    /// </summary>
    public int BuildArmRaiseTicks { get; init; }
    public int BuildArmLowerTicks { get; init; }
    public bool HasBuildArm => BuildArmRaiseTicks > 0 || BuildArmLowerTicks > 0;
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
    /// <summary>
    /// The rules' movement delay (ticks per cell) <see cref="Speed"/> comes from; experience lowers it (see
    /// <see cref="Unit.Speed"/>). 0 = unknown: experience leaves the speed alone.
    /// </summary>
    public int MoveDelay { get; init; }
    /// <summary>
    /// The rules' movement delays by terrain, ticks per cell (0 = cannot enter): soil, road, sand, bank, water, deep water. A
    /// step takes the delay of the cell class it starts on (<see cref="Navigation.NavGrid.DelayFieldOf"/>); null: <see cref="MoveDelay"/> everywhere.
    /// </summary>
    public IReadOnlyList<int>? MoveDelays { get; init; }
    /// <summary>
    /// Sight radius in cells when experience raises the weapons' sight by a level (EXPERIENCE_PARAM [4]); 0 = as
    /// <see cref="SightRadius"/>.
    /// </summary>
    public int VeteranSightRadius { get; init; }
    /// <summary>A banner on board (see SimWorld.Experience), or null.</summary>
    public BannerStats? Banner { get; init; }
    /// <summary>Radar, detector, screamer or shadow generator on board (see SimWorld.Stealth), or null.</summary>
    public SensorStats? Sensor { get; init; }
    /// <summary>Minelayer chassis (see SimWorld.Mines), or null.</summary>
    public SapperStats? Sapper { get; init; }
    /// <summary>
    /// Sets off enemy mines it stands on (the original spares entities whose StandType is 0 or 2, the hovering LC units,
    /// Earth2150.exe 0x498544; aircraft only on the ground).
    /// </summary>
    public bool TriggersMines { get; init; } = true;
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
    /// <summary>
    /// Vertical transporters (the LC building transporter LCUBU, the orbital and unit transporters): the rules'
    /// VehicleSpeed, the height they sink or climb per tick in the terrain's 8.8 units (256 to a cell). 0 for the rest.
    /// </summary>
    public int VehicleSpeed { get; init; }
    /// <summary>
    /// Counts towards the original's military unit limit (Earth2150.exe 0x52B570, 0x4CBA20): a weapon in any slot, or a
    /// minelayer chassis. Builders, harvesters, transporters and repair units without weapons do not. See SimWorld.UnitLimit.
    /// </summary>
    public bool Military { get; init; }
    /// <summary>
    /// Where shots aim (the mesh's hit-target markers HT1..HT4): units are aimed at the first one's height above their
    /// position; buildings at the marker nearest to the shooter (see SimWorld.AimPointOf). Empty: the position itself.
    /// </summary>
    public IReadOnlyList<AimPoint> AimPoints { get; init; } = [];

    /// <summary>
    /// The top of the body above the ground in cells (the mesh's tallest box top, MSH header 0x178): a ground unit raises
    /// the surface of the cell it holds by this much, and a building of its footprint cells, so that shots in flight and
    /// the line of fire meet them there (Earth2150.exe 0x4B21D0 writes the unit's roof into the cell heights 0x95C8B8,
    /// which the point test 0x4A3020 reads). Zero: unknown (a quarter cell is assumed).
    /// </summary>
    public Fix BodyTop { get; init; }

    public Fix MaxRange => ReachWeapon?.Range ?? Fix.Zero;

    /// <summary>The weapon with the longest range (the first of them), or null: the one movement and engagement measure by.</summary>
    public WeaponStats? ReachWeapon
    {
        get
        {
            WeaponStats? best = null;
            for (var i = 0; i < Weapons.Count; i++)
            {
                if (Weapons[i].NoUnitTargets)
                    continue; // silos' missiles and anti-missile weapons never engage units (SimWorld.SuperWeapons)
                if (best == null || Weapons[i].Range > best.Range)
                    best = Weapons[i];
            }

            return best;
        }
    }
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
    /// <summary>Ticks the weapon still waits before it looks for its shot again (the original's wake counter +0x74; see <see cref="WeaponStats.RecheckTicks"/>).</summary>
    public int Wake { get; internal set; }
    /// <summary>Turned to what it fires at (the original's +0xD8): it then looks for its shot every <see cref="WeaponStats.RecheckTicks"/> ticks.</summary>
    public bool Aimed { get; internal set; }
    /// <summary>What the aim belongs to: a unit's id, a ground point (<see cref="Combat.WeaponPace.PointKey"/>, negative) or 0 for nothing.</summary>
    public int AimedAt { get; internal set; }
    /// <summary>Where the shooter stood when the weapon aimed (it turns again after a quarter cell, <see cref="WeaponStats.ReAimsOnMove"/>).</summary>
    public FixVec2 AimFrom { get; internal set; }
    /// <summary>The height the shooter stood at when the weapon aimed (the original compares its full position, 0x44F850-0x44F8FC).</summary>
    public Fix AimFromHeight { get; internal set; }
    /// <summary>The target's aim point when the weapon aimed.</summary>
    public FixVec2 AimTo { get; internal set; }
    /// <summary>The height of the target's aim point when the weapon aimed.</summary>
    public Fix AimToHeight { get; internal set; }
    /// <summary>Ticks left of a held beam plus one (0: none; see <see cref="WeaponStats.HoldsBeam"/>).</summary>
    public int BeamHold { get; internal set; }
    /// <summary>
    /// The unit the held beam was fired at (the enemy first in the line of fire when the shot was redirected, which may not
    /// be <see cref="AimedAt"/>); 0 for none or a ground point. The beam breaks off when it is gone (a dead target is found by the
    /// weapon itself, in its own tick). Negative while the hold lasts: the beam was cut, and the hold breaks off on the weapon's
    /// next update. The original's rule (0x4509FB) is the delay less the ticks the beam still had; the two marks are the port's own
    /// bookkeeping (not read from the executable) so that both ways of noticing a break give the same result. -1
    /// (<see cref="Combat.WeaponPace.BeamCutLate"/>): cut after the weapons ran in this step (out of range, turret off
    /// aim, shooter disabled or refitted in the projectile phase; SimWorld.Projectiles; the refit countdown, which runs after the
    /// weapons): the weapon notices it a tick late and subtracts the full remaining hold to make up for it. -2
    /// (<see cref="Combat.WeaponPace.BeamCutEarly"/>): cut before the weapons ran (a command's refit or a script's transfer): the
    /// weapon notices it in its own tick and subtracts one tick less. A refit that changes the type ends the unit's beams at
    /// once and sets the mark (SimWorld.Refit, on the weapons it keeps). A refit that keeps the type changes neither the beams nor
    /// the holds.
    /// </summary>
    public int BeamTargetId { get; internal set; }
}

/// <summary>
/// One researched ammunition level: what its missile changes against the line's first one (damage, guidance, extra
/// range, blast radius; the members of a line share Type and Speed in the shipped rules).
/// </summary>
public sealed class AmmoUpgrade
{
    public required string Id { get; init; }
    public IReadOnlyList<int> RequiredResearch { get; init; } = [];
    public required int Damage { get; init; }
    /// <summary>Legacy flight: the projectile homes (a guided rocket).</summary>
    public bool Homing { get; init; }
    /// <summary>Guidance interval in ticks (see <see cref="WeaponStats.GuidanceTicks"/>); 0 = unguided.</summary>
    public int GuidanceTicks { get; init; }
    /// <summary>The missile's PlusRangeOfFire in cells.</summary>
    public int PlusRange { get; init; }
    /// <summary>The missile's blast radius in cells (HitRange of an area missile); zero = the weapon's.</summary>
    public Fix AreaRadius { get; init; }
    /// <summary>Credits per round of this ammunition when resupplied (the missile's Cost).</summary>
    public int RoundCost { get; init; }
}

/// <summary>
/// The ammunition of one shot (SimWorld.AmmoFor): damage per projectile, legacy homing, guidance interval in ticks
/// (0 unguided), extra range in cells and blast radius in cells (zero: a direct hit).
/// </summary>
public readonly record struct Ammunition(int Damage, bool Homing, int GuidanceTicks, int PlusRange, Fix AreaRadius);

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
