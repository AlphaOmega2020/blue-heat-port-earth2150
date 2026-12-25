using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// World access for original mission/campaign scripts (src/Earth2150.Mission): spawning and removing units,
/// ownership transfers, area queries, research/build permissions, diplomacy and AI directives. Everything here is
/// deterministic and may be called between steps (results become visible in the next step).
/// </summary>
public sealed partial class SimWorld
{
    private ScriptingState? _scripting;
    private IReadOnlyDictionary<int, ResearchDef>? _researchNamesFor;
    private Dictionary<string, int>? _researchByName;

    /// <summary>State set by mission scripts (diplomacy, permissions, script data, AI directives, outcome).</summary>
    public ScriptingState Scripting => _scripting ??= new ScriptingState();

    /// <summary>Script state if any script has touched it, without creating it (read-only consumers such as the AI).</summary>
    public ScriptingState? ScriptingIfPresent => _scripting;

    /// <summary>
    /// Whether <paramref name="attacker"/> treats <paramref name="target"/> as hostile: different, non-neutral owners
    /// whose script relation is <see cref="Relation.Enemy"/> (the default for different players).
    /// </summary>
    public bool AreHostile(int attacker, int target) =>
        attacker != target && target != NeutralOwner && attacker != NeutralOwner &&
        (_scripting == null || _scripting.GetRelation(attacker, target) == Relation.Enemy);

    /// <summary>
    /// Spawns a unit for a script at a cell centre on a layer; stats come from <see cref="StatsResolver"/>. A unit that
    /// could not move from that cell (inside a building, on a cliff, a tank on water) appears on the nearest open cell.
    /// </summary>
    public Unit ScriptSpawnUnit(string blueprint, int owner, int cellX, int cellY, int heading = 0, int layer = SurfaceLayer)
    {
        layer = layer == UndergroundLayer ? UndergroundLayer : SurfaceLayer;
        var stats = Resolve(blueprint);
        var cell = (X: cellX, Y: cellY);
        if (stats.Structure == null && stats.Movement != Navigation.MovementClass.Air && stats.Speed > Fix.Zero &&
            !NavFor(layer).IsPassable(cellX, cellY, stats.Movement) && FreeCellNear(cell, stats.Movement, layer) is { } free)
            cell = free;
        return SpawnUnit(blueprint, owner, FixVec2.CellCenter(cell.X, cell.Y), heading, stats, layer);
    }

    /// <summary>Destroys a unit; it is removed (with a <see cref="UnitDestroyed"/> event) by the next step.</summary>
    public bool ScriptKillUnit(int unitId)
    {
        if (Find(unitId) is not { IsAlive: true } unit)
            return false;
        unit.Hp = 0;
        return true;
    }

    /// <summary>Applies damage (no armour); a unit reaching 0 HP is removed by the next step.</summary>
    public bool ScriptDamageUnit(int unitId, int amount)
    {
        if (Find(unitId) is not { IsAlive: true } unit || amount <= 0)
            return false;
        unit.Hp = System.Math.Max(unit.Hp - amount, 0);
        return true;
    }

    /// <summary>Sets hit points (clamped to 1..MaxHp; use <see cref="ScriptKillUnit"/> to destroy).</summary>
    public bool ScriptSetHp(int unitId, int hp)
    {
        if (Find(unitId) is not { IsAlive: true } unit)
            return false;
        unit.Hp = System.Math.Clamp(hp, 1, unit.MaxHp);
        return true;
    }

    /// <summary>Removes a unit silently (no destruction event, no explosion): scripted exits, transfers.</summary>
    public bool ScriptRemoveUnit(int unitId)
    {
        if (Find(unitId) is not { } unit)
            return false;
        if (unit.PlatoonId != 0)
            LeavePlatoon(unit, died: false, silent: false);
        ReleaseFootprint(unit);
        ReleaseBuildingGround(unit); // after the footprint is free, so units replan through it
        _byId.Remove(unitId);
        _units.Remove(unit);
        return true;
    }

    /// <summary>
    /// Gives a unit or building to another player. The owner is immutable, so the entity is re-created with a new id
    /// (state copied, orders cleared) and the old id disappears. Returns the new unit, or null if the id is unknown.
    /// </summary>
    public Unit? ScriptTransferUnit(int unitId, int newOwner)
    {
        if (Find(unitId) is not { IsAlive: true } old)
            return null;
        if (old.Owner == newOwner)
            return old;

        var unit = new Unit { Id = _nextId++, TypeId = old.TypeId, Owner = newOwner, Stats = old.Stats };
        unit.Position = old.Position;
        unit.Layer = old.Layer;
        unit.Heading = old.Heading;
        // A step under way is finished (SimWorld.Cells): without a way on, the copy comes to rest on the centre of its cell, not on
        // the edge or between two cells where the old one was.
        unit.StepActive = old.StepActive;
        unit.StepKind = old.StepKind;
        unit.StepFrom = old.StepFrom;
        unit.StepTo = old.StepTo;
        unit.StepDuration = old.StepDuration;
        unit.StepRemaining = old.StepRemaining;
        unit.StepEntryOctant = old.StepEntryOctant;
        unit.StepForced = old.StepForced;
        unit.TurnTicks = old.TurnTicks; // a segment of a turn on the spot is finished too
        unit.TurnHeading = old.TurnHeading;
        unit.AirBandFrom = old.AirBandFrom;
        // A landed aircraft stays landed (SimWorld.Landing). The pad phases belong to an order (Supply or a harvest) that the copy
        // does not take, so over a pad it flies on from the band it is in and climbs back to the cruising band by itself.
        unit.AirPhase = old.AirPhase;
        unit.AirTimer = old.AirTimer;
        unit.AirBand = old.AirBand;
        unit.AirHeight = old.AirHeight;
        unit.AirHeightFrom = old.AirHeightFrom;
        unit.AirHeightTo = old.AirHeightTo;
        LeavePad(unit);
        RefundSupplyLoad(old); // the rounds its owner paid for and the copy does not carry
        unit.Hp = old.Hp;
        // The weapons keep their battery count and pace as a refit keeps them (SimWorld.Refit): the wait for the next look, the aim and a
        // held beam. The beam itself belonged to the old entity (its shooter id is gone), so a held one is marked cut and the hold breaks
        // off on the weapon's next update (0x4509FB), not after its full time without a beam (the mark by phase, BeamCutMark).
        unit.Weapons = old.Weapons.Select(w => new WeaponState(w.Stats)
        {
            TurretYaw = w.TurretYaw, Cooldown = w.Cooldown, Ammo = w.Ammo, RechargeTicks = w.RechargeTicks,
            Wake = w.Wake, Aimed = w.Aimed, AimedAt = w.AimedAt, AimFrom = w.AimFrom, AimFromHeight = w.AimFromHeight,
            AimTo = w.AimTo, AimToHeight = w.AimToHeight, BeamHold = w.BeamHold, BeamTargetId = w.BeamHold > 0 && w.BeamTargetId > 0 ? BeamCutMark : w.BeamTargetId,
        }).ToList();
        CopyCombatStatus(old, unit);
        unit.Footprint = old.Footprint;
        unit.UnderConstruction = old.UnderConstruction;
        unit.BuildProgress = old.BuildProgress;
        // A site goes on levelling its ground (SimWorld.SiteGround).
        unit.GroundLevel = old.GroundLevel;
        unit.LevelStep = old.LevelStep;
        unit.QueueInternal.AddRange(old.QueueInternal);
        unit.ProductionProgress = old.ProductionProgress;
        unit.ProductionPaid = old.ProductionPaid;
        unit.RallyPoint = old.RallyPoint;
        unit.RallyLayer = old.RallyLayer;
        unit.SupplyReaction = old.SupplyReaction; // a supply centre's "Reaktion" setting
        unit.SelfBuild = old.SelfBuild;
        unit.Containers = old.Containers;
        unit.WorkProgress = old.WorkProgress;
        if (_shipStores.Remove(old.Id, out var shipStore)) // the credits collected for the next resource transporter go with the building
            _shipStores[unit.Id] = shipStore;
        MoveWorks(old.Id, unit.Id, old.Position.Cell); // a wall or bridge piece keeps its cell and a bridge's deck height and way out; it leaves its order
        // A container on a crane counts nowhere else (SimWorld.Containers); a transporter at work frees its mine or refinery.
        unit.CraneTicks = old.CraneTicks;
        unit.NextLoadingPoint = old.NextLoadingPoint;
        EndGrab(old);
        unit.AutoHarvest = old.AutoHarvest;
        // Add-on links follow the new id (the original keeps the object), and so does a super weapon's charge.
        unit.AddOnOf = old.AddOnOf;
        foreach (var addOn in _units)
        {
            if (addOn.AddOnOf == old.Id)
                addOn.AddOnOf = unit.Id;
        }

        MoveSuperState(old.Id, unit.Id);
        // A hanging LC building or a building transporter goes on with its delivery (SimWorld.LcDelivery).
        unit.InDelivery = old.InDelivery;
        unit.DeliveryRole = old.DeliveryRole;
        MoveDelivery(old.Id, unit.Id);
        // A teleporter keeps its destination, and teleporters sending to it follow the new id (SimWorld.Teleport).
        unit.TeleportDestinationId = old.TeleportDestinationId;
        foreach (var other in _units)
        {
            if (other.TeleportDestinationId == old.Id)
                other.TeleportDestinationId = unit.Id;
        }

        // A battery keeps its energy and a weapon change under way goes on (its shield came with the combat status). The
        // power networks see a building of the new owner: it connects in that player's networks, and a network it carried
        // for the old owner is rebuilt without it (SimWorld.Power).
        unit.StoredEnergy = old.StoredEnergy;
        unit.RefitBlueprint = old.RefitBlueprint;
        unit.RefitTicks = old.RefitTicks;

        // Footprint occupancy stays with the cells; only the entity changes. The new unit joins no platoon.
        if (old.PlatoonId != 0)
            LeavePlatoon(old, died: false, silent: false);
        _byId.Remove(old.Id);
        _units.Remove(old);
        _units.Add(unit);
        _byId[unit.Id] = unit;
        CountTransfer(unit); // the receiver's statistics (SimWorld.Statistics)
        return unit;
    }

    /// <summary>The first living entity (id order) on a layer standing on cell (x, y) or covering it with its footprint.</summary>
    public Unit? ScriptUnitAt(int x, int y, int layer = SurfaceLayer)
    {
        Unit? building = null;
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || unit.Layer != layer)
                continue;
            if (unit.Position.Cell == (x, y) && !unit.IsStructure)
                return unit;
            if (building == null && unit.IsStructure && (unit.Position.Cell == (x, y) || unit.Footprint.Contains((x, y))))
                building = unit;
        }

        return building;
    }

    /// <summary>
    /// Living entities within <paramref name="radius"/> cells (Euclidean, cell centres) of (x, y), in id order; only those
    /// on <paramref name="layer"/> when given.
    /// </summary>
    public IEnumerable<Unit> ScriptUnitsNear(int x, int y, int radius, int? layer = null)
    {
        var centre = FixVec2.CellCenter(x, y);
        var r = Fix.FromInt(radius) + Fix.Half;
        var r2 = r * r;
        foreach (var unit in _units)
        {
            if (unit.IsAlive && (layer == null || unit.Layer == layer) && (unit.Position - centre).LengthSquared <= r2)
                yield return unit;
        }
    }

    /// <summary>Research id for an original research name (e.g. RES_UCS_USL2), or null if not in the catalog.</summary>
    public int? ResearchIdOf(string name)
    {
        if (!ReferenceEquals(_researchNamesFor, ResearchCatalog) || _researchByName == null)
        {
            _researchByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var def in ResearchCatalog.Values.OrderBy(d => d.Id))
                _researchByName.TryAdd(def.Name, def.Id);
            _researchNamesFor = ResearchCatalog;
        }

        return _researchByName.TryGetValue(name, out var id) ? id : null;
    }

    /// <summary>Grants a topic by name, optionally with all its prerequisites. Returns false for unknown names.</summary>
    public bool ScriptGrantResearch(int player, string name, bool withPrerequisites = false)
    {
        if (ResearchIdOf(name) is not { } id)
            return false;
        if (withPrerequisites)
            GrantWithPrerequisites(player, id, new HashSet<int>());
        else
            GrantResearch(player, id);
        return true;
    }

    /// <summary>Grants every prerequisite of a topic (not the topic itself), e.g. to bootstrap a directly started mission.</summary>
    public bool ScriptGrantPrerequisites(int player, string name)
    {
        if (ResearchIdOf(name) is not { } id || !ResearchCatalog.TryGetValue(id, out var def))
            return false;
        var seen = new HashSet<int> { id };
        foreach (var required in def.Requires.OrderBy(r => r))
            GrantWithPrerequisites(player, required, seen);
        return true;
    }

    /// <summary>Allows or forbids researching a topic by name. Returns false for unknown names.</summary>
    public bool ScriptSetResearchEnabled(int player, string name, bool enabled)
    {
        if (ResearchIdOf(name) is not { } id)
            return false;
        SetResearchEnabled(player, id, enabled);
        return true;
    }

    /// <summary>Copies the completed research of one player to another (CopyResearches).</summary>
    public void ScriptCopyResearch(int fromPlayer, int toPlayer)
    {
        foreach (var id in Player(fromPlayer).Research.Completed.OrderBy(r => r).ToList())
            GrantResearch(toPlayer, id);
    }

    private void GrantWithPrerequisites(int player, int id, HashSet<int> seen)
    {
        if (!seen.Add(id))
            return;
        if (ResearchCatalog.TryGetValue(id, out var def))
        {
            foreach (var required in def.Requires.OrderBy(r => r))
                GrantWithPrerequisites(player, required, seen);
        }

        GrantResearch(player, id);
    }
}
