using Earth2150.Simulation.Math;

namespace Earth2150.Simulation;

/// <summary>Something that happened during a tick; consumed by presentation (effects, sounds) only.</summary>
public abstract record SimEvent(int Tick);

/// <param name="Layer">Layer of the shooter (0 surface, 1 underground).</param>
public sealed record WeaponFired(int Tick, int UnitId, int WeaponIndex, int ProjectileId, FixVec2 From, FixVec2 To, int Layer = 0) : SimEvent(Tick);

public sealed record ProjectileImpact(int Tick, int ProjectileId, string WeaponId, FixVec2 At, int Layer = 0) : SimEvent(Tick);

/// <param name="Amount">Hull damage dealt.</param>
/// <param name="ShieldAbsorbed">Damage the unit's shield absorbed (0 = the hit did not touch a shield).</param>
/// <param name="Effect">What the hit did besides hull damage (laser heat, disabling), for presentation.</param>
/// <param name="WeaponId">Weapon that fired the hit (null if unknown).</param>
public sealed record UnitDamaged(int Tick, int UnitId, int Amount, int RemainingHp, int ShieldAbsorbed = 0,
    Units.WeaponEffect Effect = Units.WeaponEffect.Damage, string? WeaponId = null) : SimEvent(Tick);

/// <param name="KillerId">Unit whose shot dealt the last damage (0 = unknown, e.g. scripted).</param>
/// <param name="Layer">Layer the unit was on (0 surface, 1 underground).</param>
public sealed record UnitDestroyed(int Tick, int UnitId, string TypeId, int Owner, FixVec2 At, int KillerId = 0, int Layer = 0) : SimEvent(Tick);

/// <summary>A building was sold (removed by its owner for a partial refund).</summary>
public sealed record StructureSold(int Tick, int UnitId, int Owner, int Refund) : SimEvent(Tick);

public sealed record UnitProduced(int Tick, int FactoryId, int UnitId) : SimEvent(Tick);

public sealed record ResearchCompleted(int Tick, int Player, int ResearchId) : SimEvent(Tick);

public sealed record PlayerDefeated(int Tick, int Player) : SimEvent(Tick);

public sealed record PlayerWon(int Tick, int Player) : SimEvent(Tick);

public sealed record ConstructionStarted(int Tick, int StructureId) : SimEvent(Tick);

public sealed record ConstructionCompleted(int Tick, int StructureId) : SimEvent(Tick);

/// <summary>A command was rejected (not enough credits, blocked site, ...), for UI feedback.</summary>
public sealed record CommandRejected(int Tick, int Player, string Reason) : SimEvent(Tick);

/// <summary>A refinery turned ore into credits.</summary>
public sealed record CreditsEarned(int Tick, int StructureId, int Owner, int Amount) : SimEvent(Tick);

/// <summary>A finished bridge piece was destroyed: its cell is water again (ground units on it were lost).</summary>
public sealed record BridgeCollapsed(int Tick, int PieceId, int X, int Y) : SimEvent(Tick);

/// <summary>Terrain heights changed (flatten, trench) for the vertices X0..X1 × Y0..Y1: presentation rebuilds the mesh there.</summary>
public sealed record TerrainChanged(int Tick, int X0, int Y0, int X1, int Y1) : SimEvent(Tick);

/// <summary>A repair unit restored hit points (or electronics) of an entity this step.</summary>
public sealed record UnitRepaired(int Tick, int RepairerId, int TargetId, int Amount) : SimEvent(Tick);

/// <summary>Ammunition was handed over (by a transporter, or at a supply centre when <paramref name="SupplierId"/> is the centre).</summary>
public sealed record UnitResupplied(int Tick, int SupplierId, int TargetId, int Rounds, int Cost) : SimEvent(Tick);

/// <summary>A platoon was formed (voice "platoon created").</summary>
public sealed record PlatoonCreated(int Tick, int PlatoonId, int Owner, Units.PlatoonKind Kind, int Banner = 0, int Number = 0) : SimEvent(Tick);

/// <summary>A platoon ended without being destroyed: dissolved by its owner, or its last member left (<paramref name="Emptied"/>).</summary>
public sealed record PlatoonDisbanded(int Tick, int PlatoonId, int Owner, bool Emptied, int Banner = 0, int Number = 0) : SimEvent(Tick);

/// <summary>The last member of a platoon was destroyed (voice "platoon lost"); <paramref name="At"/> is where that unit was.</summary>
public sealed record PlatoonLost(int Tick, int PlatoonId, int Owner, int Banner = 0, int Number = 0, int LastUnitId = 0, FixVec2 At = default, int Layer = 0) : SimEvent(Tick);
