using Earth2150.Controls;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Routes (Simulation SimWorld.Routes), with the original's two harvesting commands (no keys): the mining place
/// (translateCommandSetMine: the mine container transporters fetch from, or the ore cell digging harvesters work) and the
/// processing place (translateCommandSetRefinery: the refinery or transport base they unload at). A right click on the mine,
/// the refinery or the ore does the same (SelectionController). The selected units' routes show as dashed lines
/// (RallyMarkers.ShowRoutes) and in the selection panel.
/// </summary>
public partial class GameHud
{
    public void BeginRouteSource()
    {
        if (Current.Harvesters.Count > 0)
            EnterMode(HudMode.RouteSource);
    }

    public void BeginRouteDestination()
    {
        if (Current.Harvesters.Count > 0)
            EnterMode(HudMode.RouteDestination);
    }

    /// <summary>A click in a route mode: a mine or refinery for the transporters, ore for the digging harvesters; elsewhere the mode stays.</summary>
    private void ConfirmRoute(Vector2 screen)
    {
        var source = Mode == HudMode.RouteSource;
        if (RouteBuildingAtScreen(screen, source) is { } building)
        {
            var units = Current.Harvesters.Where(h => FitsRoute(building, h, source)).Select(h => h.Id).ToList();
            Selection.IssueOrder(source
                ? new SetContainerSourceCommand(Player, units, building.Id)
                : new SetContainerDestinationCommand(Player, units, building.Id));
            MoveMarker.Spawn(View, View.ToWorld(building.Position), RouteColor);
        }
        else if (source && LayerView.ActiveLayer == SimWorld.SurfaceLayer && PickGround(screen) is { } ground &&
                 (Mathf.FloorToInt(ground.X), Mathf.FloorToInt(ground.Z)) is var (x, y) && World.Nav.InBounds(x, y) && World.Resources[x, y] > 0 &&
                 Current.Harvesters.Where(h => h.Stats.Harvest?.Mode == HarvestMode.Dig).Select(h => h.Id).ToList() is { Count: > 0 } diggers)
        {
            Selection.IssueOrder(new SetHarvestPointCommand(Player, diggers, x, y));
            MoveMarker.Spawn(View, ground, RouteColor);
        }
        else
        {
            return; // nothing that fits: the mode stays
        }

        PlayClick();
        CancelMode();
    }

    /// <summary>Route lines on the ground for the selection (QA).</summary>
    public int RouteLineCount => _rally.RouteLineCount;

    /// <summary>The colour of route lines and markers.</summary>
    public static readonly Color RouteColor = new(1f, 0.7f, 0.3f);

    private bool FitsRoute(Unit building, Unit harvester, bool source) =>
        source ? harvester.Stats.Harvest?.Mode == HarvestMode.Carry && World.IsRouteSource(building, harvester) : World.IsRouteDestination(building, harvester);

    /// <summary>A mine (or refinery) under the mouse that a selected harvester may take (its model or a cell it stands on), or null.</summary>
    private Unit? RouteBuildingAtScreen(Vector2 screen, bool source)
    {
        bool Fits(Unit u) => u.IsStructure && LayerView.Shows(u.Layer) && Current.Harvesters.Any(h => FitsRoute(u, h, source));
        if (Selection.UnitAtScreen(screen)?.Unit is { } own && Fits(own))
            return own;
        if (Selection.UnitAtScreen(screen, enemies: true)?.Unit is { } other && Fits(other))
            return other; // an ally's
        if (PickGround(screen) is not { } ground)
            return null;
        var cell = (Mathf.FloorToInt(ground.X), Mathf.FloorToInt(ground.Z));
        return World.Units.FirstOrDefault(u => (u.Position.Cell == cell || u.Footprint.Contains(cell)) && Fits(u));
    }
}
