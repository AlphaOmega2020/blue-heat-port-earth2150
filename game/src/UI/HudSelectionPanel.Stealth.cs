using Earth2150.Core;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Status lines of teleporters and of vehicles under stealth equipment (Simulation SimWorld.Teleport, SimWorld.Stealth):
/// the original's "Verbunden" / "Nicht verbunden" (translateBuildingTeleportConnectedLong / NotConnectedLong, 0x4DD62F:
/// connected while a destination is set), with the port's hint where the destination lies and when power is missing;
/// "Getarnt" for an own vehicle a shadow generator hides from every enemy (the original marks it, 0x5D4BE9) and
/// "Gestört" for one an enemy screamer jams (it takes no orders; 0x5D4E3A marks it).
/// </summary>
public partial class HudSelectionPanel
{
    private (string Text, Color Color) TeleportStatus(Unit u)
    {
        var world = Hud.World;
        if (world.TeleportDestinationOf(u) is not { } destination)
            return (Menu.MenuText.T("translateBuildingTeleportNotConnectedLong", "Nicht verbunden"), HudStyle.TextDim);
        var text = Menu.MenuText.T("translateBuildingTeleportConnectedLong", "Verbunden");
        var (x, y) = destination.Position.Cell;
        text += "   ·   " + UiText.F("Ziel bei {0}, {1}", x, y);
        if (!world.IsTeleporterWorking(u) || !world.IsTeleporterWorking(destination))
            return (text + "   ·   " + Menu.MenuText.T("translateBuildingNoPower", "Keine Energie"), HudStyle.Warn);
        return (text, HudStyle.Good);
    }

    private (string Text, Color Color)? StealthStatus(Unit u)
    {
        if (u.IsStructure)
            return null;
        if (u.IsJammed)
            return (UiText.L("Gestört – nimmt keine Befehle an"), HudStyle.Warn);
        if (u.Owner == Hud.Player && Hud.World.IsCloaked(u) && u.Order is UnitOrder.Idle)
            return (UiText.L("Getarnt"), HudStyle.Power);
        return null;
    }
}
