using Earth2150.Core;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using EarthTool.PAR.Models;

namespace Earth2150.World;

/// <summary>
/// The mass-destruction line and the weather's projectiles (Simulation.SimWorld.SuperWeapons, SimWorld.Weather; see
/// docs/formats/PAR.md "Super weapons"): building types BBC (EDBBC), Silos (EDBSI, BuildingAmmoId MIS_HR4),
/// PlasmaControl (UCSBPB), PlasmaCannon (UCSBPC, MIS_PCP, AmmoReloadingTime 4000), WeatherControl (LCBWC), and the
/// WEATHER_LIGHTNING* / WEATHER_METEOR* missiles.
/// </summary>
public static partial class RulesAdapter
{
    /// <summary>Missile types of anti-missile weapons: 2 SDI laser, 9 anti-rocket.</summary>
    private const int SdiType = 2, AntiRocketType = 9;

    /// <summary>A building's place in the mass-destruction line, or null.</summary>
    private static SuperWeaponStats? SuperOf(Building b)
    {
        var kind = b.BuildingType.ToString() switch
        {
            "BBC" => SuperWeaponKind.MissileControl,
            "Silos" => SuperWeaponKind.Silo,
            "PlasmaControl" => SuperWeaponKind.PlasmaControl,
            "PlasmaCannon" => SuperWeaponKind.PlasmaCannon,
            "WeatherControl" => SuperWeaponKind.WeatherControl,
            _ => SuperWeaponKind.None,
        };
        if (kind == SuperWeaponKind.None)
            return null;
        var missile = string.IsNullOrWhiteSpace(b.BuildingAmmoId) ? null : MissileOf(b.BuildingAmmoId.Trim());
        return new SuperWeaponStats
        {
            Kind = kind,
            Missile = missile,
            // The original's reach (0x42F060): RangeOfBuildingFire plus the missile's PlusRangeOfFire.
            Range = Math.Max(b.RangeOfBuildingFire, 0) + (missile?.PlusRange ?? 0),
            ReloadTicks = Math.Max(b.AmmoReloadingTime, 0),
        };
    }

    /// <summary>
    /// A silo's missile as an ammunition weapon (one round, the missile's price per delivery, RES_ED_MHR4 first) that fires
    /// only on command; null for other buildings.
    /// </summary>
    private static WeaponStats? SiloWeapon(Building b)
    {
        if (b.BuildingType.ToString() != "Silos" || string.IsNullOrWhiteSpace(b.BuildingAmmoId) ||
            GameAssets.Rules.Find(b.BuildingAmmoId.Trim()) is not { Model: Missile missile } entity)
            return null;
        return new WeaponStats
        {
            Id = entity.Name, Range = Fix.FromInt(Math.Max(b.RangeOfBuildingFire + missile.PlusRangeOfFire, 1)), Damage = Math.Max(missile.Damage, 1),
            Manual = true, NeedsSupply = true, MagazineSize = 1, RoundCost = Math.Max(missile.Cost, 0), RoundResearch = entity.RequiredResearch.ToArray(),
            AmmoType = (int)missile.Type, ShootDelay = 1,
        };
    }

    /// <summary>A missile entity as the super weapons and the weather fire it.</summary>
    public static SuperMissileStats? MissileOf(string id)
    {
        if (GameAssets.Rules.Find(id) is not { Model: Missile missile } entity)
            return null;
        var area = missile.HitType.ToString().Contains("Area", StringComparison.OrdinalIgnoreCase);
        return new SuperMissileStats
        {
            Id = entity.Name,
            Damage = Math.Max(missile.Damage, 1),
            AreaRadius = area ? Fix.FromInt(Math.Max(missile.HitRange, 1)) : Fix.Zero,
            Speed = missile.Speed > 0 ? Fix.FromRatio(missile.Speed, 64) : Fix.Zero,
            RawSpeed = Math.Max(missile.Speed, 0),
            Interceptable = missile.IsAntiRocketTarget != 0,
            Ramp = (int)missile.Type == 7,
            Energy = ((int)missile.TypeOfDamage & 1) != 0,
            ShieldPiercing = ((int)missile.TypeOfDamage & 2) != 0,
            Cost = Math.Max(missile.Cost, 0),
            PlusRange = Math.Max(missile.PlusRangeOfFire, 0),
        };
    }

    private static Simulation.Units.WeatherRules? _weather;

    /// <summary>The weather's lightning (missile type 15) and meteors (16), five strengths each, in the rules' order.</summary>
    public static Simulation.Units.WeatherRules Weather()
    {
        if (_weather != null)
            return _weather;
        var lightning = new List<SuperMissileStats>();
        var meteors = new List<SuperMissileStats>();
        foreach (var entity in GameAssets.Rules.Entities)
        {
            if (entity.Model is not Missile missile || !entity.Name.StartsWith("WEATHER_", StringComparison.OrdinalIgnoreCase) || MissileOf(entity.Name) is not { } stats)
                continue;
            switch ((int)missile.Type)
            {
                case 15:
                    lightning.Add(stats);
                    break;
                case 16:
                    meteors.Add(stats);
                    break;
            }
        }

        return _weather = new Simulation.Units.WeatherRules { Lightning = lightning, Meteors = meteors };
    }
}
