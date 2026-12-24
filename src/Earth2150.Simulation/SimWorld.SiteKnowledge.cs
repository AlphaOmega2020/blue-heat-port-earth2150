using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// What the site and line rules read, from the map itself (no <see cref="SiteKnowledge"/>: every order, the computer players and
/// the scripts) or as one player knows it (the placement previews, the mine preview and its click check): one set of rules for
/// both, so a preview differs from the order only by what the player has not seen.
/// </summary>
public sealed partial class SimWorld
{
    private NavGrid SiteNav(int layer, SiteKnowledge? known) => known?.Nav(layer) ?? NavFor(layer);

    /// <summary>Whether a wall segment or bridge piece, finished or not, stands on the surface cell.</summary>
    private bool HasWorks(int x, int y, SiteKnowledge? known) => known?.HasWorks(x, y) ?? _worksCells.ContainsKey((x, y));

    /// <summary>Whether the vertex is cliff rock: on the map, or as far as the player knows (paint is not drawn, so it is not read live out of sight).</summary>
    private bool RockAt(int x, int y, SiteKnowledge? known) =>
        known != null ? known.IsRock(x, y) : Heights is { } h && h.MaterialAt(x, y) == TerrainHeights.MaterialRock;

    private bool HasTrench((int X, int Y) cell, SiteKnowledge? known) => known?.HasTrench(cell.X, cell.Y) ?? _trenchCells.Contains(cell);

    /// <summary>Whether a trench is dug or ordered on the cell (<see cref="SiteKnowledge"/>).</summary>
    internal bool IsTrenchCell(int x, int y) => _trenchCells.Count > 0 && _trenchCells.Contains((x, y));

    /// <summary>
    /// Copies a cell's ground into <paramref name="known"/> for a cell the player does not see: only what follows from the
    /// terrain, never what was built or dug there. Underground a tunnel dug since the level began is rock again (<see cref="DugCells"/>).
    /// On the surface, a bridge deck laid by a piece (not a level's own) is left out: the cell has the ground under it, as when the
    /// bridge goes (<see cref="CollapseBridgePiece"/>). The terrain's steps to and from the cell come with it.
    /// The one place the previews' copy takes ground out of sight (<see cref="SiteKnowledge"/>: the copy's start, a cell explored
    /// for the first time); a cell in sight is copied as it is.
    /// </summary>
    internal void CopyUnseenGround(NavGrid known, int layer, int x, int y)
    {
        if (layer == UndergroundLayer)
        {
            known.CopyGround(Underground, x, y);
            if (_dugCells.ContainsKey(y * Nav.Width + x))
                known.SetTerrainCost(x, y, NavGrid.Blocked); // rock, as the level had it: a tunnel dug since counts once the cell is seen
            return;
        }

        known.CopyGround(Nav, x, y);
        known.CopySteps(Nav, x, y, NavGrid.AllSteps);
        if (x + 1 < Nav.Width)
            known.CopySteps(Nav, x + 1, y, NavGrid.StepWest);
        if (y + 1 < Nav.Height)
        {
            known.CopySteps(Nav, x, y + 1, NavGrid.StepNorth);
            if (x + 1 < Nav.Width)
                known.CopySteps(Nav, x + 1, y + 1, NavGrid.StepNorthWest);
            if (x > 0)
                known.CopySteps(Nav, x - 1, y + 1, NavGrid.StepNorthEast);
        }

        if (!Nav.IsDeck(x, y))
            return;
        foreach (var deck in _bridgeDecks.Values) // a struct enumerator: nothing allocated
        {
            if (deck.X != x || deck.Y != y)
                continue;
            known.SetDeck(x, y, false);
            return;
        }
    }

    /// <summary>The trench orders still being worked on, in id order (<see cref="SiteKnowledge"/>; read by index, nothing allocated).</summary>
    internal IReadOnlyList<TerraformJob> TrenchOrders => _trenchJobs;

    /// <summary>
    /// Whether a wall segment of the type stands on the surface cell, so that one beside it joins it: on the map, or as far as the
    /// player knows (the wall's preview).
    /// </summary>
    public bool WallStandsAt(int x, int y, string blueprint, SiteKnowledge? known) =>
        known?.HasWall(x, y, blueprint) ?? (WorksAt(x, y) is { Stats.Works: WorksKind.Wall } wall && wall.TypeId == blueprint);

    /// <summary>Whether a unit holds the cell (<see cref="UnitAt"/>); for a player's knowledge only one the player sees.</summary>
    private bool UnitStandsAt(int layer, int x, int y, SiteKnowledge? known) =>
        UnitAt(layer, x, y) is var id && id != 0 && (known == null || (Find(id) is { } unit && known.Sees(unit)));

    /// <summary>Whether a cell of the map was never explored by the player whose knowledge is asked (never without one).</summary>
    private bool Unexplored(int x, int y, SiteKnowledge? known) => Unexplored(x, y, SurfaceLayer, known);

    /// <summary>The same on a layer (the mine preview underground).</summary>
    private bool Unexplored(int x, int y, int layer, SiteKnowledge? known) => known != null && Nav.InBounds(x, y) && !known.IsExplored(x, y, layer);

    private bool Unexplored(IReadOnlyList<(int X, int Y)> footprint, SiteKnowledge? known)
    {
        if (known == null)
            return false;
        for (var i = 0; i < footprint.Count; i++)
        {
            if (Unexplored(footprint[i].X, footprint[i].Y, known))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Why a line or area whose cells refuse it cannot be built: land the player never explored (<paramref name="besideUnexplored"/>:
    /// the refusing cell is judged by land beside it that was), or blocked cells.
    /// </summary>
    private string BlockedLine(List<WorksPiece> pieces, SiteKnowledge? known, bool besideUnexplored = false)
    {
        foreach (var piece in pieces)
        {
            if (!piece.Valid && Unexplored(piece.X, piece.Y, known))
                return "unexplored";
        }

        return besideUnexplored ? "unexplored" : "site blocked";
    }

    /// <summary>How many slots <see cref="SiteBuildingAt"/> goes through.</summary>
    private int SiteBuildingSlots(SiteKnowledge? known) => known?.Buildings.Count ?? _units.Count;

    /// <summary>The building (construction sites included) in a slot, or false when there is none on <paramref name="layer"/> in it.</summary>
    private bool SiteBuildingAt(int slot, int layer, SiteKnowledge? known, out SiteBuilding building)
    {
        if (known != null)
        {
            building = known.Buildings[slot];
            return building.Layer == layer && building.Stats.Structure != null;
        }

        var unit = _units[slot];
        if (!unit.IsAlive || unit.Layer != layer || !unit.IsStructure)
        {
            building = default;
            return false;
        }

        building = SiteBuildingOf(unit);
        return true;
    }

    /// <summary>A building, wall segment or bridge piece as it stands now.</summary>
    internal SiteBuilding SiteBuildingOf(Unit unit)
    {
        var cell = unit.Position.Cell;
        return new SiteBuilding(unit, unit.Stats, unit.Owner, unit.Layer, cell, unit.Heading, unit.Footprint, StandingLevel(unit),
            unit.Stats.Works != WorksKind.None && _worksCells.TryGetValue(cell, out var id) && id == unit.Id, unit.AddOnOf);
    }
}
