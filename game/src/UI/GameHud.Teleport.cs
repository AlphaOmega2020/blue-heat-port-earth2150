using Earth2150.Controls;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Teleporters (Simulation SimWorld.Teleport), with the original's two building commands: "Zielort" (command 0xFA,
/// translateCommandSetTeleportDestination: click the teleporter the selected ones send vehicles to; one way, as the
/// briefing of !122 explains) and "Ziel zeigen" (0x91, only while a destination is set: the camera goes there). A right
/// click with a teleporter selected on another one sets it too (SelectionController.Teleport.cs).
/// </summary>
public partial class GameHud
{
    /// <summary>Selected own finished teleporters.</summary>
    public static IEnumerable<Unit> Teleporters(HudSelection s) =>
        s.Units.Where(u => u is { IsAlive: true, UnderConstruction: false } && u.Stats.Structure?.Role == StructureRole.Teleporter);

    /// <summary>Selected own teleporters with a destination (the original offers "Ziel zeigen" only then).</summary>
    public IEnumerable<Unit> ConnectedTeleporters(HudSelection s) => Teleporters(s).Where(t => World.TeleportDestinationOf(t) != null);

    public void BeginTeleportDestination()
    {
        if (Teleporters(Current).Any())
            EnterMode(HudMode.Teleport);
    }

    /// <summary>"Ziel zeigen": the camera to the first selected teleporter's destination.</summary>
    public void ShowTeleportDestination()
    {
        if (ConnectedTeleporters(Current).FirstOrDefault() is { } teleporter && World.TeleportDestinationOf(teleporter) is { } destination)
            JumpTo(destination);
    }

    /// <summary>A teleporter of the player or an ally under the mouse (its model or a cell it stands on), or null.</summary>
    public Unit? TeleporterAtScreen(Vector2 screen)
    {
        bool Fits(Unit u) => u is { IsAlive: true } && u.Stats.Structure?.Role == StructureRole.Teleporter && World.SharesVision(u.Owner, Player) && LayerView.Shows(u.Layer);
        if (Selection.UnitAtScreen(screen)?.Unit is { } own && Fits(own))
            return own;
        if (Selection.UnitAtScreen(screen, enemies: true)?.Unit is { } other && Fits(other))
            return other;
        if (PickGround(screen) is not { } ground)
            return null;
        var cell = (Mathf.FloorToInt(ground.X), Mathf.FloorToInt(ground.Z));
        return World.Units.FirstOrDefault(u => Fits(u) && (u.Position.Cell == cell || u.Footprint.Contains(cell) || World.TeleporterPad(u) == cell));
    }

    private void ConfirmTeleport(Vector2 screen)
    {
        if (TeleporterAtScreen(screen) is not { } destination)
            return; // nothing there: the mode stays
        foreach (var teleporter in Teleporters(Current).Where(t => t.Id != destination.Id))
            World.Issue(new SetTeleportDestinationCommand(Player, teleporter.Id, destination.Id));
        MoveMarker.Spawn(View, View.ToWorld(destination.Position), new Color(0.45f, 0.75f, 1f));
        PlayClick();
        CancelMode();
    }
}
