using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>Where a super weapon building stands in its cycle (SimWorld.SuperWeapons, SimWorld.Weather).</summary>
public enum SuperPhase
{
    /// <summary>Silo without a missile (original state 0x0D): it asks supply for one.</summary>
    Empty,
    /// <summary>Silo with a missile delivered, arming (state 0x29, 90 ticks).</summary>
    Arming,
    /// <summary>Ready to fire (state 0x0A).</summary>
    Ready,
    /// <summary>Opening and firing (state 0x10).</summary>
    Launching,
    /// <summary>Closing after the shot (states 0x11, 0x12).</summary>
    Closing,
    /// <summary>Plasma cannon recharging (state 0x0C, AmmoReloadingTime).</summary>
    Recharging,
    /// <summary>Weather control charging (state 0x24; full at 18,000 ticks, state 0x25).</summary>
    Charging,
    /// <summary>Weather control making weather (state 0x26).</summary>
    Executing,
}

/// <summary>A super weapon building's state (see <see cref="SimWorld.SuperStateOf"/>).</summary>
public sealed class SuperWeaponState
{
    public SuperPhase Phase { get; internal set; }
    /// <summary>Ticks left of a timed phase (arming, launching, closing, executing).</summary>
    public int Ticks { get; internal set; }
    /// <summary>Plasma recharge or weather charge so far, in ticks scaled by the owner's power ratio.</summary>
    public Fix Charge { get; internal set; }
    /// <summary>A shot waiting for the add-on to be ready (the original's fire request +0x228 and target +0x22C), or null.</summary>
    public (int X, int Y)? Target { get; internal set; }
    /// <summary>Weather control: the order being made (with <see cref="Target"/>).</summary>
    public WeatherOrder Order { get; internal set; }
    /// <summary>Control centres: their add-ons in firing order (the original's list +0x15C, rotated after each shot).</summary>
    internal List<int> Rotation { get; } = [];
}

/// <summary>A super weapon's missile in flight (ballistic missile, plasma blast) or a falling meteor.</summary>
public sealed class SuperMissile
{
    public required int Id { get; init; }
    public required int Owner { get; init; }
    /// <summary>The silo, cannon or weather centre it came from (kill credit); 0 for scripted weather.</summary>
    public int ShooterId { get; init; }
    /// <summary>
    /// The silo's or cannon's type at launch (a restored world finds the missile's rules by it, also when the launcher was
    /// destroyed before the save); empty for meteors and missiles of older snapshots.
    /// </summary>
    public string ShooterType { get; init; } = "";
    public required SuperMissileStats Stats { get; init; }
    public FixVec2 From { get; init; }
    public FixVec2 To { get; init; }
    /// <summary>Heights (cells) at the start and at the impact point.</summary>
    public Fix FromHeight { get; init; }
    public Fix ToHeight { get; init; }
    /// <summary>Height of the arc above the straight line at its middle (cells).</summary>
    public Fix Apex { get; init; }
    /// <summary>Ticks from start to impact.</summary>
    public int Duration { get; init; }
    public int Elapsed { get; internal set; }
    /// <summary>
    /// A silo's missile or a plasma cannon's blast: the original's ballistic flight (climb, hidden wait, dive; see
    /// <see cref="BallisticPath"/>). Null: a meteor, or a missile of a snapshot before version 9 (the arc above).
    /// </summary>
    public BallisticPath? Path { get; init; }

    /// <summary>Where it is over the ground now.</summary>
    public FixVec2 Position => At(Elapsed);
    /// <summary>Its height (cells) now.</summary>
    public Fix Height => HeightAt(Elapsed);
    /// <summary>Hidden at the top of its climb (not drawn, not interceptable).</summary>
    public bool IsHidden => Path is { } path && path.IsHidden(Elapsed);
    /// <summary>Whether anti-missile weapons may take it now: a ballistic missile only in its dive.</summary>
    public bool CanBeIntercepted => Stats.Interceptable && (Path is not { } path || path.IsDiving(Elapsed));

    public FixVec2 At(int tick)
    {
        if (Path is { } path)
            return path.At(tick).Position;
        var t = System.Math.Clamp(tick, 0, Duration);
        return From + (To - From) * Fix.FromRatio(t, System.Math.Max(Duration, 1));
    }

    public Fix HeightAt(int tick)
    {
        if (Path is { } path)
            return path.At(tick).Height;
        var t = System.Math.Clamp(tick, 0, Duration);
        var d = System.Math.Max(Duration, 1);
        var line = FromHeight + (ToHeight - FromHeight) * Fix.FromRatio(t, d);
        // A parabola through both ends: 4 × apex × t (d − t) / d².
        return line + Apex * Fix.FromRatio(4 * t, d) * Fix.FromRatio(d - t, d);
    }
}

/// <summary>A silo's missile or a plasma cannon's blast left its building.</summary>
public sealed record SuperWeaponLaunched(int Tick, int BuildingId, int MissileId, string MissileType, FixVec2 From, FixVec2 To) : SimEvent(Tick);

/// <summary>A super missile (or meteor) hit the ground at <paramref name="At"/>.</summary>
public sealed record SuperMissileImpact(int Tick, int MissileId, string MissileType, FixVec2 At, Fix Height) : SimEvent(Tick);

/// <summary>An anti-missile weapon shot a missile down (super missile or an ordinary rocket).</summary>
/// <param name="Height">Height of the missile when it was hit (cells).</param>
public sealed record MissileIntercepted(int Tick, int ShooterId, int WeaponIndex, int MissileId, string MissileType, FixVec2 At, Fix Height)
    : SimEvent(Tick);

/// <summary>
/// The original's mass-destruction weapons (Earth2150.exe, read 2026-10-22; docs/formats/PAR.md "Super weapons"):
/// <list type="bullet">
/// <item>ED missile control centre (EDBBC) with up to 4 silos (EDBSI, add-ons): a silo starts empty and asks for a
/// ballistic missile (its BuildingAmmoId MIS_HR4, 5000 credits, needs RES_ED_MHR4); a supply transporter delivers it
/// (0x54E51E → 0x42F5B0), the silo arms for 90 ticks and is ready. A shot opens the silo, launches the missile, waits 40
/// ticks and closes it again: empty until the next delivery.</item>
/// <item>UCS plasma control (UCSBPB) with up to 4 plasma cannons (UCSBPC): a cannon recharges for its
/// AmmoReloadingTime (4000 ticks, from completion on), fires MIS_PCP and recharges again.</item>
/// <item>"Angreifen" on a control centre hands the shot to its first add-on and moves that one to the back of the list;
/// "Angreifen" on a silo or cannon fires that one. Reach: RangeOfBuildingFire (255) plus the missile's PlusRangeOfFire
/// (45) cells, measured as the larger plus half the smaller cell distance (0x42F3B0): every map. The shot waits in
/// the add-on until it is ready.</item>
/// <item>The missile flies to the target cell at its Speed (MIS_HR4 32 = half a cell per tick, MIS_PCP 45) and hits an
/// area (HitRange 7 and 5 cells, damage × (R − d) / R) with everyone in it, the owner's own units included. A ballistic
/// missile (IsAntiRocketTarget) can be shot down by SDI lasers (LCBSD, UCSBSD) and anti-rocket launchers (EDWANTI,
/// EDCANTI) within their range; those weapons engage missiles only (0x44C95B), rockets and artillery shells included.</item>
/// </list>
/// Timers run with the owner's power ratio (as production and research do in the port). Everything iterates in id
/// order with integers only.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>A delivered missile arms this long before the silo is ready (0x42F5B0: 90 ticks).</summary>
    public const int SiloArmTicks = 90;
    /// <summary>A silo waits this long after the launch before it closes (state 0x11: 40 ticks).</summary>
    public const int SiloRecoverTicks = 40;
    /// <summary>Opening animation before the missile leaves (the original waits for half the door animation; assumption).</summary>
    public const int SuperLaunchTicks = 20;
    /// <summary>Closing animation after a shot (assumption).</summary>
    public const int SuperCloseTicks = 20;

    private readonly Dictionary<int, SuperWeaponState> _superStates = [];
    private readonly List<SuperMissile> _superMissiles = [];

    /// <summary>Super missiles and meteors in flight, in launch order.</summary>
    public IReadOnlyList<SuperMissile> SuperMissiles => _superMissiles;

    /// <summary>
    /// The cycle state of a super weapon building, or null (other entities, and super weapon buildings the simulation has
    /// not taken up yet: sites). Read only: presentation and computer players may ask at any time.
    /// </summary>
    public SuperWeaponState? SuperStateOf(Unit unit) => _superStates.GetValueOrDefault(unit.Id);

    /// <summary>The state of a super weapon building, created the first time the simulation needs it (never from outside a step).</summary>
    private SuperWeaponState StateFor(Unit unit, SuperWeaponStats super)
    {
        if (_superStates.TryGetValue(unit.Id, out var state))
            return state;
        state = new SuperWeaponState
        {
            Phase = super.Kind switch
            {
                SuperWeaponKind.Silo => SuperPhase.Empty,
                SuperWeaponKind.PlasmaCannon => SuperPhase.Recharging,
                SuperWeaponKind.WeatherControl => SuperPhase.Charging,
                _ => SuperPhase.Ready,
            },
        };
        // A new silo is empty (0x417F6C): the missile comes by supply.
        if (super.Kind == SuperWeaponKind.Silo)
        {
            foreach (var weapon in unit.Weapons)
            {
                if (weapon.Stats.Manual)
                    weapon.Ammo = 0;
            }
        }

        _superStates[unit.Id] = state;
        return state;
    }

    /// <summary>
    /// A building given to another player is re-created with a new id (<see cref="ScriptTransferUnit"/>); the original
    /// keeps the object, so its charge or loaded missile and its place in the centre's firing order go with it.
    /// </summary>
    private void MoveSuperState(int oldId, int newId)
    {
        if (_superStates.Remove(oldId, out var moved))
            _superStates[newId] = moved;
        foreach (var state in _superStates.Values)
        {
            var i = state.Rotation.IndexOf(oldId);
            if (i >= 0)
                state.Rotation[i] = newId;
        }
    }

    /// <summary>The silo's missile weapon (rounds by supply), or null.</summary>
    private static WeaponState? SiloWeapon(Unit silo)
    {
        foreach (var weapon in silo.Weapons)
        {
            if (weapon.Stats.Manual)
                return weapon;
        }

        return null;
    }

    /// <summary>Whether a silo or plasma cannon is ready to fire now.</summary>
    public bool IsSuperReady(Unit unit) => SuperStateOf(unit) is { Phase: SuperPhase.Ready, Target: null };

    /// <summary>A silo's or cannon's control centre, if it is attached to a living one of the same owner.</summary>
    public Unit? SuperMasterOf(Unit addOn) =>
        addOn.AddOnOf != 0 && Find(addOn.AddOnOf) is { IsAlive: true } master && master.Owner == addOn.Owner ? master : null;

    /// <summary>
    /// A control centre's finished add-ons of its owner in firing order (the next to fire first): its list as the shots
    /// left it, without the ones that left, and new ones at the back in id order. Read only.
    /// </summary>
    public IReadOnlyList<Unit> SuperAddOns(Unit master)
    {
        var current = AddOnsOf(master).Where(a => !a.UnderConstruction && a.Owner == master.Owner).ToList();
        var order = new List<Unit>(current.Count);
        if (SuperStateOf(master) is { } state)
        {
            foreach (var id in state.Rotation)
            {
                if (current.FirstOrDefault(a => a.Id == id) is { } addOn)
                    order.Add(addOn);
            }
        }

        foreach (var addOn in current)
        {
            if (!order.Contains(addOn))
                order.Add(addOn);
        }

        return order;
    }

    /// <summary>Ready add-ons of a control centre and how many it has (for the panel and the computer players).</summary>
    public (int Ready, int Total) SuperReadiness(Unit master)
    {
        var addOns = SuperAddOns(master);
        return (addOns.Count(IsSuperReady), addOns.Count);
    }

    /// <summary>
    /// Why <paramref name="building"/> cannot fire at (<paramref name="x"/>, <paramref name="y"/>) now, or null when the
    /// order would be taken (the shot may still wait in the add-on until it is ready).
    /// </summary>
    public string? SuperFireProblem(Unit building, int x, int y)
    {
        if (building is not { IsAlive: true, UnderConstruction: false } || building.Stats.Structure?.Super is not { } super)
            return "not a super weapon";
        if (!Nav.InBounds(x, y))
            return "outside the map";
        Unit shooter;
        switch (super.Kind)
        {
            case SuperWeaponKind.MissileControl or SuperWeaponKind.PlasmaControl:
                var addOns = SuperAddOns(building);
                if (addOns.Count == 0)
                    return "no add-ons";
                shooter = addOns[0];
                break;
            case SuperWeaponKind.Silo or SuperWeaponKind.PlasmaCannon:
                if (SuperMasterOf(building) == null)
                    return "no control centre";
                shooter = building;
                break;
            default:
                return "not a super weapon";
        }

        return SuperInRange(shooter, x, y) ? null : "out of range";
    }

    /// <summary>The original's reach test (0x42F3B0): the larger cell distance plus half the smaller one, within the range.</summary>
    private static bool SuperInRange(Unit shooter, int x, int y)
    {
        var (sx, sy) = shooter.Position.Cell;
        int dx = System.Math.Abs(x - sx), dy = System.Math.Abs(y - sy);
        var distance = System.Math.Max(dx, dy) + System.Math.Min(dx, dy) / 2;
        return distance <= (shooter.Stats.Structure?.Super?.Range ?? 0);
    }

    private void ApplySuperWeapons(Command command)
    {
        switch (command)
        {
            case SuperWeaponFireCommand fire:
                FireSuperWeapon(fire);
                break;
            case WeatherControlCommand weather:
                OrderWeather(weather); // SimWorld.Weather
                break;
        }
    }

    private void FireSuperWeapon(SuperWeaponFireCommand fire)
    {
        if (Find(fire.BuildingId) is not { IsAlive: true } building || building.Owner != fire.Player)
            return;
        if (SuperFireProblem(building, fire.X, fire.Y) is { } problem)
        {
            Reject(fire.Player, problem);
            return;
        }

        var super = building.Stats.Structure!.Super!;
        var master = super.Kind is SuperWeaponKind.MissileControl or SuperWeaponKind.PlasmaControl ? building : SuperMasterOf(building)!;
        var addOns = SuperAddOns(master);
        var shooter = ReferenceEquals(master, building) ? addOns[0] : building;
        // The add-on takes the shot (a later order replaces a waiting one) and moves to the back of the list (0x42F250).
        var state = StateFor(shooter, shooter.Stats.Structure!.Super!);
        state.Target = (fire.X, fire.Y);
        var rotation = StateFor(master, master.Stats.Structure!.Super!).Rotation;
        rotation.Clear();
        rotation.AddRange(addOns.Where(a => a.Id != shooter.Id).Select(a => a.Id));
        rotation.Add(shooter.Id);
    }

    /// <summary>Per tick, after the weapons: anti-missile weapons shoot down missiles in reach (before they move or hit).</summary>
    private void UpdateMissileDefence()
    {
        if (_superMissiles.Count == 0 && !AnyInterceptableShot())
            return;
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || unit.UnderConstruction || unit.Layer != SurfaceLayer || unit.IsDisabled || unit.Weapons.Count == 0 || !unit.HasPower)
                continue; // an unpowered building's weapons do not run (SimWorld.Power)
            for (var i = 0; i < unit.Weapons.Count; i++)
            {
                var weapon = unit.Weapons[i];
                if (!weapon.Stats.AntiMissile || !IsReady(weapon))
                    continue;
                InterceptNearest(unit, i, weapon);
            }
        }
    }

    /// <summary>Whether a shot that anti-missile weapons can hit is in the air (a plain loop: no lambda in the tick).</summary>
    private bool AnyInterceptableShot()
    {
        for (var i = 0; i < _projectiles.Count; i++)
        {
            if (_projectiles[i].Weapon.Interceptable)
                return true;
        }

        return false;
    }

    /// <summary>Fires one anti-missile weapon at the nearest hostile interceptable missile in its reach, if any.</summary>
    private void InterceptNearest(Unit unit, int index, WeaponState weapon)
    {
        var stats = weapon.Stats;
        var barrel = SurfaceHeight(unit.Position) + stats.MountHeight;
        var reach = RangeOf(unit, stats); // with the experience and ammunition extra range, as every other range check
        SuperMissile? bestMissile = null;
        Combat.Projectile? bestShot = null;
        var best = Fix.MaxValue;
        foreach (var missile in _superMissiles)
        {
            if (!missile.CanBeIntercepted || !AreHostile(unit.Owner, missile.Owner))
                continue;
            var at = missile.Position;
            var d = OctagonalDistance(at.X - unit.Position.X, at.Y - unit.Position.Y, missile.Height - barrel);
            if (d <= reach && d < best)
            {
                best = d;
                bestMissile = missile;
            }
        }

        foreach (var shot in _projectiles)
        {
            if (!shot.Weapon.Interceptable || shot.Layer != SurfaceLayer || !AreHostile(unit.Owner, shot.Owner) || shot.Phase == WavePhase ||
                shot.Flight == ShotFlight.Beam)
                continue;
            // A ballistic shell only in its dive (registered on the way down, 0x4A1030); legacy shots fly along the ground.
            if (shot.Flight == ShotFlight.Ballistic && !shot.Path.IsDiving(shot.Age))
                continue;
            var d = shot.Flight == ShotFlight.Legacy
                ? OctagonalDistance(shot.Position.X - unit.Position.X, shot.Position.Y - unit.Position.Y, Fix.Zero)
                : OctagonalDistance(shot.Position.X - unit.Position.X, shot.Position.Y - unit.Position.Y, shot.Height - barrel);
            if (d <= reach && d < best)
            {
                best = d;
                bestMissile = null;
                bestShot = shot;
            }
        }

        if (bestMissile == null && bestShot == null)
            return;
        // A hit destroys it (missiles have no hit points of their own).
        if (stats.NeedsSupply && !Combat.AmmoFallback)
            ConsumeRounds(weapon);
        else
            ConsumeShot(weapon);
        if (bestMissile != null)
        {
            _superMissiles.Remove(bestMissile);
            _events.Add(new MissileIntercepted(Tick, unit.Id, index, bestMissile.Id, bestMissile.Stats.Id, bestMissile.Position, bestMissile.Height));
        }
        else
        {
            _projectiles.Remove(bestShot!);
            _events.Add(new MissileIntercepted(Tick, unit.Id, index, bestShot!.Id, bestShot.Weapon.Id, bestShot.Position,
                bestShot.Flight == ShotFlight.Legacy ? SurfaceHeight(bestShot.Position) + Fix.Half : bestShot.Height));
        }
    }

    /// <summary>Per tick, after the projectiles: super weapon cycles, missiles in flight and the weather (SimWorld.Weather).</summary>
    private void UpdateSuperWeapons()
    {
        if (_superStates.Count > 0)
        {
            List<int>? gone = null;
            foreach (var id in _superStates.Keys)
            {
                if (Find(id) is not { IsAlive: true })
                    (gone ??= []).Add(id);
            }

            if (gone != null)
            {
                foreach (var id in gone)
                    _superStates.Remove(id);
            }
        }

        foreach (var unit in _units)
        {
            if (!unit.IsAlive || unit.UnderConstruction || unit.Stats.Structure?.Super is not { Kind: not SuperWeaponKind.None } super)
                continue;
            StateFor(unit, super); // taken up when finished (a silo is emptied then)
            switch (super.Kind)
            {
                case SuperWeaponKind.Silo or SuperWeaponKind.PlasmaCannon:
                    UpdateLauncher(unit, super, StateFor(unit, super));
                    break;
                case SuperWeaponKind.WeatherControl:
                    UpdateWeatherControl(unit, StateFor(unit, super)); // SimWorld.Weather
                    break;
            }
        }

        for (var i = 0; i < _superMissiles.Count; i++)
        {
            var missile = _superMissiles[i];
            missile.Elapsed++;
            // A ballistic missile explodes below the surface at its last point above the ground (PAR.md "Projectile flight"),
            // so that a hill on the dive line takes the hit before the aim; on the last tick too (ground raised at the aim since the launch).
            if (missile.Path is { } path && path.IsDiving(missile.Elapsed) && missile.Height < SurfaceHeight(missile.Position))
            {
                _superMissiles.RemoveAt(i--);
                SuperImpact(missile, missile.At(missile.Elapsed - 1), missile.HeightAt(missile.Elapsed - 1));
                continue;
            }

            if (missile.Elapsed < missile.Duration)
                continue;
            _superMissiles.RemoveAt(i--);
            SuperImpact(missile, missile.To, missile.ToHeight);
        }

        UpdateWeather(); // SimWorld.Weather
    }

    /// <summary>A building's timers run while it has power (its power network supplies it, SimWorld.Power), else not at all.</summary>
    private static Fix PowerRatioOf(Unit building) => building.HasPower ? Fix.One : Fix.Zero;

    /// <summary>A silo's or plasma cannon's cycle (Earth2150.exe 0x426AC0 and 0x426F50).</summary>
    private void UpdateLauncher(Unit unit, SuperWeaponStats super, SuperWeaponState state)
    {
        switch (state.Phase)
        {
            case SuperPhase.Empty:
                if (SiloWeapon(unit) is { Ammo: > 0 })
                {
                    state.Phase = SuperPhase.Arming;
                    state.Ticks = SiloArmTicks;
                }

                break;

            case SuperPhase.Recharging:
                state.Charge += PowerRatioOf(unit);
                if (state.Charge >= Fix.FromInt(System.Math.Max(super.ReloadTicks, 1)))
                {
                    state.Charge = Fix.Zero;
                    state.Phase = SuperPhase.Ready;
                }

                break;

            case SuperPhase.Arming:
                if (--state.Ticks <= 0)
                    state.Phase = SuperPhase.Ready;
                break;

            case SuperPhase.Ready:
                if (state.Target == null || SuperMasterOf(unit) == null)
                    break;
                state.Phase = SuperPhase.Launching;
                state.Ticks = SuperLaunchTicks;
                break;

            case SuperPhase.Launching:
                if (--state.Ticks > 0)
                    break;
                if (state.Target is { } target && super.Missile is { } missile)
                    Launch(unit, missile, target);
                state.Target = null;
                state.Phase = SuperPhase.Closing;
                state.Ticks = (super.Kind == SuperWeaponKind.Silo ? SiloRecoverTicks : 0) + SuperCloseTicks;
                break;

            case SuperPhase.Closing:
                if (--state.Ticks > 0)
                    break;
                state.Phase = super.Kind == SuperWeaponKind.Silo ? SuperPhase.Empty : SuperPhase.Recharging;
                state.Charge = Fix.Zero;
                break;
        }
    }

    /// <summary>Sends a silo's missile or a cannon's plasma blast on its way (a silo's round is used up).</summary>
    private void Launch(Unit unit, SuperMissileStats stats, (int X, int Y) target)
    {
        if (SiloWeapon(unit) is { } weapon)
            weapon.Ammo = 0;
        var from = unit.Position;
        var to = FixVec2.CellCenter(target.X, target.Y);
        // Straight up from the building (pitch 64), then the ballistic flight of types 7 and 14 (Earth2150.exe 0x4A2B90,
        // 0x4A08A0): the silo's missile (type 7) speeds up over its first 30 ticks, the plasma blast (14) does not.
        var path = BallisticOf(stats, from, SurfaceHeight(from) + Fix.One, to, SurfaceHeight(to));
        var missile = new SuperMissile
        {
            Id = _nextId++, Owner = unit.Owner, ShooterId = unit.Id, ShooterType = unit.TypeId, Stats = stats, From = from, To = to,
            FromHeight = path.FromHeight, ToHeight = path.ToHeight, Duration = path.Duration, Path = path,
        };
        _superMissiles.Add(missile);
        _events.Add(new SuperWeaponLaunched(Tick, unit.Id, missile.Id, stats.Id, from, to));
    }

    /// <summary>A silo's or plasma cannon's flight from a point to a point (its Speed in position units per tick).</summary>
    private static BallisticPath BallisticOf(SuperMissileStats stats, FixVec2 from, Fix fromHeight, FixVec2 to, Fix toHeight) =>
        new(from, fromHeight, to, toHeight, Fix.FromRatio(System.Math.Max(stats.RawSpeed, 1), 256), stats.Ramp, BallisticPath.Vertical);

    /// <summary>A super missile or meteor lands (at its aim, or short of it where the ground rose into its dive): its area hit (or a direct hit) with everyone there.</summary>
    private void SuperImpact(SuperMissile missile, FixVec2 at, Fix height)
    {
        _events.Add(new SuperMissileImpact(Tick, missile.Id, missile.Stats.Id, at, height));
        StrikeAt(at, missile.Stats, missile.ShooterId);
    }

    /// <summary>
    /// The hit of a super missile, meteor or lightning at a point on the surface: an area missile damages everyone within
    /// its radius by damage × (R − d) / R; a direct one the entity standing there (a unit within half a cell, a building
    /// whose footprint covers the cell). Friend and foe alike.
    /// </summary>
    private void StrikeAt(FixVec2 at, SuperMissileStats stats, int shooterId)
    {
        var hit = stats.Hit;
        if (stats.AreaRadius > Fix.Zero)
        {
            var radiusSquared = stats.AreaRadius * stats.AreaRadius;
            foreach (var unit in _units)
            {
                if (!unit.IsAlive || unit.Layer != SurfaceLayer)
                    continue;
                var offset = unit.Position - at;
                if (offset.LengthSquared > radiusSquared)
                    continue;
                var dealt = (int)((long)stats.Damage * (stats.AreaRadius - offset.Length).Raw / stats.AreaRadius.Raw);
                if (dealt > 0)
                    Damage(unit, hit, dealt, 1, shooterId);
            }

            return;
        }

        var cell = at.Cell;
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || unit.Layer != SurfaceLayer)
                continue;
            var struck = unit.IsStructure ? unit.Footprint.Contains(cell) || unit.Position.Cell == cell
                : (unit.Position - at).LengthSquared <= Fix.Half * Fix.Half;
            if (!struck)
                continue;
            Damage(unit, hit, stats.Damage, 1, shooterId);
            break;
        }
    }

    // ---------------------------------------------------------------- state hash and snapshots

    /// <summary>Super weapon state for <see cref="StateHash"/>; 0 when there is none (hashes of other games stay as they were).</summary>
    private long SuperWeaponsHash()
    {
        if (_superStates.Count == 0 && _superMissiles.Count == 0 && _fronts.Count == 0)
            return 0;
        long hash = 23;
        foreach (var (id, state) in _superStates.OrderBy(kv => kv.Key))
        {
            hash = hash * 31 + id;
            hash = hash * 31 + (int)state.Phase;
            hash = hash * 31 + state.Ticks;
            hash = hash * 31 + state.Charge.Raw;
            hash = hash * 31 + (state.Target is { } t ? t.X * 4096 + t.Y + 1 : 0);
            hash = hash * 31 + (int)state.Order;
            foreach (var addOn in state.Rotation)
                hash = hash * 31 + addOn;
        }

        foreach (var missile in _superMissiles)
        {
            hash = hash * 31 + missile.Id;
            hash = hash * 31 + missile.Elapsed;
            hash = hash * 31 + missile.To.X.Raw;
            hash = hash * 31 + missile.To.Y.Raw;
            // What the rest of its flight is made of (a restored missile's path is rebuilt from these).
            hash = hash * 31 + missile.From.X.Raw;
            hash = hash * 31 + missile.From.Y.Raw;
            hash = hash * 31 + missile.FromHeight.Raw;
            hash = hash * 31 + missile.ToHeight.Raw;
            hash = hash * 31 + missile.Owner;
            hash = hash * 31 + missile.Duration;
            hash = hash * 31 + (missile.Path != null ? 1 : 0);
            hash = hash * 31 + missile.Apex.Raw; // an arc missile's flight
            hash = hash * 31 + missile.ShooterId; // kill credit
            hash = hash * 31 + StableHash(missile.Stats.Id); // the type decides what a restored missile deals
            hash = hash * 31 + StableHash(missile.ShooterType); // and the launcher's type where a restored missile finds its rules
        }

        return hash * 31 + WeatherHash(); // SimWorld.Weather
    }

    /// <summary>Super weapon cycles, missiles in flight and the weather for a world snapshot (null when there are none).</summary>
    private SuperWeaponsSnapshot? CaptureSuperWeapons()
    {
        if (_superStates.Count == 0 && _superMissiles.Count == 0 && _fronts.Count == 0 && _nextFrontId == 1)
            return null;
        var snapshot = new SuperWeaponsSnapshot { NextFrontId = _nextFrontId, Season = Season };
        foreach (var (id, state) in _superStates.OrderBy(kv => kv.Key))
        {
            snapshot.States.Add(new SuperStateSnapshot
            {
                Id = id, Phase = (int)state.Phase, Ticks = state.Ticks, Charge = state.Charge.Raw,
                Target = state.Target is { } t ? [t.X, t.Y] : null, Order = (int)state.Order, Rotation = [.. state.Rotation],
            });
        }

        foreach (var m in _superMissiles)
        {
            snapshot.Missiles.Add(new SuperMissileSnapshot
            {
                Id = m.Id, Owner = m.Owner, Shooter = m.ShooterId, ShooterType = m.ShooterType, Type = m.Stats.Id, From = [m.From.X.Raw, m.From.Y.Raw], To = [m.To.X.Raw, m.To.Y.Raw],
                Heights = [m.FromHeight.Raw, m.ToHeight.Raw, m.Apex.Raw], Duration = m.Duration, Elapsed = m.Elapsed, Ballistic = m.Path != null,
            });
        }

        foreach (var f in _fronts)
        {
            snapshot.Fronts.Add([
                f.Id, f.Group, (int)f.Kind, f.Owner, f.ShooterId, f.X, f.Y, f.Range, f.Up, f.Const, f.Down, f.Intensity, f.Power, f.Angle, f.Slant,
                f.Elapsed, f.NextEvent, f.LastDrift, f.DriftX, f.DriftY, unchecked((int)f.Rng),
            ]);
        }

        return snapshot;
    }

    /// <summary>Restores what <see cref="CaptureSuperWeapons"/> carried (entities by id are restored already).</summary>
    private void RestoreSuperWeapons(SuperWeaponsSnapshot? snapshot)
    {
        _superStates.Clear();
        _superMissiles.Clear();
        _fronts.Clear();
        _nextFrontId = 1;
        if (snapshot == null)
        {
            RebuildClouds();
            return;
        }

        _nextFrontId = System.Math.Max(snapshot.NextFrontId, 1);
        // The season is restored before, in SimWorld.ApplySnapshot (the world's own, or this snapshot's of an older version).
        foreach (var s in snapshot.States)
        {
            var state = new SuperWeaponState
            {
                Phase = (SuperPhase)s.Phase, Ticks = s.Ticks, Charge = Fix.FromRaw(s.Charge),
                Target = s.Target is [var x, var y] ? (x, y) : null, Order = (WeatherOrder)s.Order,
            };
            state.Rotation.AddRange(s.Rotation);
            _superStates[s.Id] = state;
        }

        foreach (var m in snapshot.Missiles)
        {
            // The rules by the launcher's type (saved since version 9: the launcher may have been destroyed before the save), else
            // among the weather's missiles and the launchers still standing.
            var launched = m.ShooterType is { Length: > 0 } shooterType && Resolve(shooterType).Structure?.Super?.Missile is { } missile && missile.Id == m.Type
                ? missile
                : null;
            if ((launched ?? MissileType(m.Type)) is not { } stats || m.From is not [var fx, var fy] || m.To is not [var tx, var ty] ||
                m.Heights is not [var fromHeight, var toHeight, var apex] || m.Id is < 1 or int.MaxValue)
                continue;
            // Points and heights are clamped (a malformed snapshot cannot put a missile far outside the map or give it a value whose Math.Abs throws).
            var from = RestoredPoint(fx, fy);
            var to = RestoredPoint(tx, ty);
            // Version 9 keeps the ballistic flight; older missiles finish on their arc.
            BallisticPath? path = m.Ballistic ? BallisticOf(stats, from, RestoredHeight(fromHeight), to, RestoredHeight(toHeight)) : null;
            var duration = path?.Duration ?? System.Math.Clamp(m.Duration, 0, MaxShotTicks);
            _superMissiles.Add(new SuperMissile
            {
                Id = m.Id, Owner = m.Owner, ShooterId = m.Shooter, ShooterType = m.ShooterType ?? "", Stats = stats, From = from,
                To = to, FromHeight = RestoredHeight(fromHeight), ToHeight = RestoredHeight(toHeight),
                Apex = RestoredHeight(apex), Duration = duration, Elapsed = System.Math.Clamp(m.Elapsed, 0, duration), Path = path,
            });
            // The next id lies above every restored missile's (an id never given out, below 1 or int.MaxValue, is dropped above).
            _nextId = System.Math.Max(_nextId, m.Id + 1);
        }

        foreach (var f in snapshot.Fronts)
        {
            if (f.Length < 21)
                continue;
            _fronts.Add(new WeatherFrontState
            {
                Id = f[0], Group = f[1], Kind = (WeatherKind)f[2], Owner = f[3], ShooterId = f[4], X = f[5], Y = f[6], Range = f[7], Up = f[8],
                Const = f[9], Down = f[10], Intensity = f[11], Power = f[12], Angle = f[13], Slant = f[14], Elapsed = f[15], NextEvent = f[16],
                LastDrift = f[17], DriftX = f[18], DriftY = f[19], Rng = unchecked((uint)f[20]),
            });
        }

        RebuildClouds();
    }

    /// <summary>A missile's rules by id: a super weapon building's missile or one of the weather's.</summary>
    private SuperMissileStats? MissileType(string id)
    {
        foreach (var stats in WeatherRules.Lightning.Concat(WeatherRules.Meteors))
        {
            if (stats.Id == id)
                return stats;
        }

        foreach (var unit in _units)
        {
            if (unit.Stats.Structure?.Super?.Missile is { } missile && missile.Id == id)
                return missile;
        }

        return null;
    }
}

/// <summary>Super weapons and weather of a world snapshot (SimWorld.SuperWeapons, SimWorld.Weather).</summary>
public sealed class SuperWeaponsSnapshot
{
    public int NextFrontId { get; set; } = 1;
    public int Season { get; set; } = 3;
    public List<SuperStateSnapshot> States { get; set; } = [];
    public List<SuperMissileSnapshot> Missiles { get; set; } = [];
    /// <summary>
    /// Weather fronts as [id, group, kind, owner, shooter, x, y, range, up, const, down, intensity, power, angle, slant,
    /// elapsed, next event, last drift, drift x, drift y, random state].
    /// </summary>
    public List<int[]> Fronts { get; set; } = [];
}

public sealed class SuperStateSnapshot
{
    public int Id { get; set; }
    public int Phase { get; set; }
    public int Ticks { get; set; }
    public long Charge { get; set; }
    public int[]? Target { get; set; }
    public int Order { get; set; }
    public List<int> Rotation { get; set; } = [];
}

public sealed class SuperMissileSnapshot
{
    public int Id { get; set; }
    public int Owner { get; set; }
    public int Shooter { get; set; }
    /// <summary>Version 9: the launcher's type (its missile's rules are found by it; empty: meteors and older snapshots).</summary>
    public string ShooterType { get; set; } = "";
    public string Type { get; set; } = "";
    public long[] From { get; set; } = [];
    public long[] To { get; set; } = [];
    /// <summary>Start height, impact height and arc (raw fixed point).</summary>
    public long[] Heights { get; set; } = [];
    public int Duration { get; set; }
    public int Elapsed { get; set; }
    /// <summary>Version 9: the ballistic flight of a silo's missile or a plasma blast (false: the earlier arc, or a meteor).</summary>
    public bool Ballistic { get; set; }
}
