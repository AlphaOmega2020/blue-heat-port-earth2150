using Earth2150.Simulation.Math;

namespace Earth2150.Simulation.Units;

/// <summary>
/// The buildings of the original's mass-destruction line (Earth2150.exe building types 14 BBC, 20 Silos, 15 PlasmaControl,
/// 21 PlasmaCannon, 24 WeatherControl; see SimWorld.SuperWeapons and docs/formats/PAR.md "Super weapons").
/// </summary>
public enum SuperWeaponKind
{
    None,
    /// <summary>ED missile control centre (EDBBC): fires its silos.</summary>
    MissileControl,
    /// <summary>ED missile silo (EDBSI, add-on of EDBBC): a ballistic missile delivered by supply.</summary>
    Silo,
    /// <summary>UCS plasma control centre (UCSBPB): fires its plasma cannons.</summary>
    PlasmaControl,
    /// <summary>UCS plasma cannon (UCSBPC, add-on of UCSBPB): recharges by itself.</summary>
    PlasmaCannon,
    /// <summary>LC weather control centre (LCBWC): rain, snow, wind, clear sky, thunderstorm, meteor shower.</summary>
    WeatherControl,
}

/// <summary>
/// A super weapon's or the weather's projectile (the rules' Missile entity): the ballistic missile MIS_HR4, the plasma
/// blast MIS_PCP, lightning (WEATHER_LIGHTNING*) and meteors (WEATHER_METEOR*).
/// </summary>
public sealed class SuperMissileStats
{
    public required string Id { get; init; }
    /// <summary>The rules' Damage (hull damage at the impact point).</summary>
    public required int Damage { get; init; }
    /// <summary>Area hit radius in cells (HitRange of an area missile; damage × (R − d) / R); zero: a direct hit.</summary>
    public Fix AreaRadius { get; init; }
    /// <summary>Horizontal speed in cells per tick (the rules' Speed / 64); zero: instant (lightning).</summary>
    public Fix Speed { get; init; }
    /// <summary>The missile's Speed as the rules give it: position units (1/256 cell) per tick (the ballistic flight's unit).</summary>
    public int RawSpeed { get; init; }
    /// <summary>The rules' IsAntiRocketTarget: SDI lasers and anti-rocket launchers can shoot it down.</summary>
    public bool Interceptable { get; init; }
    /// <summary>The rules' Type is 7 (the silo's missile): it speeds up over the first ticks of its flight (BallisticPath's ramp); the plasma blast (14) does not.</summary>
    public bool Ramp { get; init; }
    /// <summary>Damage flags as for weapons: energy damage ignores armour, shield-piercing damage passes shields.</summary>
    public bool Energy { get; init; }
    public bool ShieldPiercing { get; init; }
    /// <summary>The missile's price (MIS_HR4: 5000; what one supply delivery to a silo costs).</summary>
    public int Cost { get; init; }
    /// <summary>The rules' PlusRangeOfFire (cells added to the building's RangeOfBuildingFire).</summary>
    public int PlusRange { get; init; }

    private WeaponStats? _hit;

    /// <summary>The hit as the damage model sees it (SimWorld.Damage: shields, armour, hull).</summary>
    public WeaponStats Hit => _hit ??= new WeaponStats
    {
        Id = Id, Range = Fix.Zero, Damage = Damage, AreaRadius = AreaRadius, Energy = Energy, ShieldPiercing = ShieldPiercing,
        Effect = WeaponEffect.Damage, Manual = true,
    };
}

/// <summary>Rules of a super weapon building (StructureStats.Super).</summary>
public sealed class SuperWeaponStats
{
    public required SuperWeaponKind Kind { get; init; }
    /// <summary>What a silo or plasma cannon fires (its BuildingAmmoId); null for the control centres.</summary>
    public SuperMissileStats? Missile { get; init; }
    /// <summary>Reach in cells: the rules' RangeOfBuildingFire (255) plus the missile's PlusRangeOfFire (45).</summary>
    public int Range { get; init; }
    /// <summary>Plasma cannon: ticks to recharge after a shot (the rules' AmmoReloadingTime, 4000).</summary>
    public int ReloadTicks { get; init; }
}

/// <summary>
/// The weather's projectiles and the level's season, set by the game layer (SimWorld.WeatherRules). Lightning and meteors
/// come in five strengths each (WEATHER_LIGHTNING_FIRST..5, WEATHER_METEOR_FIRST..5); a strike's power picks one.
/// </summary>
public sealed class WeatherRules
{
    public IReadOnlyList<SuperMissileStats> Lightning { get; init; } = [];
    public IReadOnlyList<SuperMissileStats> Meteors { get; init; } = [];
}
