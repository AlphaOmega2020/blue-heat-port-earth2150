using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Status lines for repair and supply (Simulation SimWorld.Support): repair units ("Repariert Kaukasus – 64 %"),
/// entities under repair ("Wird repariert"), supply transporters ("Fliegt Munition zu …", "Lädt Munition", with their
/// stock), supply centres (the original "Transporter: %d", "Munitionsanfragen: %d") and units waiting for ammunition.
/// </summary>
public partial class HudSelectionPanel
{
    private (string Text, Color Color)? SupportStatus(Unit u)
    {
        var world = Hud.World;
        if (u.Stats.Structure?.Role == StructureRole.SupplyCenter)
        {
            var transporters = world.Units.Count(t => t.IsAlive && t.Stats.Supply != null && t.SupplyCenterId == u.Id);
            var requests = world.Units.Count(t => t.IsAlive && t.Owner == u.Owner && t.Stats.Supply == null && SimWorld.WantsSupply(t));
            var text = Menu.MenuText.T("translateBuildingSupplyCentersSuppliersLong", "Transporter: %d", raw: true).Replace("%d", transporters.ToString()) + "   ·   " +
                       Menu.MenuText.T("translateBuildingSupplyCentersRequestsLong", "Munitionsanfragen: %d", raw: true).Replace("%d", requests.ToString());
            return (world.IsBeingRepaired(u) ? UiText.F("Wird repariert   ·   {0}", text) : text, requests > 0 ? HudStyle.Warn : HudStyle.Good);
        }

        // A building's weapon change under an upgrade copula (SimWorld.Refit): the original's state "Upgrading".
        if (u.IsRefitting)
            return ($"{Menu.MenuText.T("translateBuildingStateUpgrading", "Upgrading", raw: true)} – {UiText.F("{0} s", (u.RefitTicks + SimWorld.TicksPerSecond - 1) / SimWorld.TicksPerSecond)}",
                HudStyle.Good);
        if (world.IsBeingRepaired(u))
            return (UiText.F("Wird repariert – {0} %", u.Hp * 100 / Math.Max(u.Stats.MaxHp, 1)), HudStyle.Good);
        if (u.IsStructure || u.IsDisabled)
            return null;

        if (u.Stats.Repair != null)
        {
            if (u.Order == UnitOrder.Repair && u.RepairOperation != RepairOperation.Repair && world.Find(u.RepairTargetId) is { IsAlive: true } other)
            {
                var name = HudCatalog.DisplayName(other.TypeId);
                var working = other.Layer == u.Layer && !u.IsMoving;
                return u.RepairOperation switch
                {
                    RepairOperation.Capture => (working ? UiText.F("Übernimmt {0}", name) : UiText.F("Fährt zur Übernahme: {0}", name), HudStyle.Good),
                    RepairOperation.Upgrade => (working ? UiText.F("Verbessert {0}", name) : UiText.F("Fährt zum Upgrade: {0}", name), HudStyle.Good),
                    _ => (working ? UiText.F("Färbt {0} um", name) : UiText.F("Fährt zum Umfärben: {0}", name), HudStyle.Good),
                };
            }

            if (u.Order == UnitOrder.Repair && world.Find(u.RepairTargetId) is { IsAlive: true } target)
            {
                var name = HudCatalog.DisplayName(target.TypeId);
                var health = UiText.F("{0} %", target.Hp * 100 / Math.Max(target.Stats.MaxHp, 1));
                return world.IsBeingRepaired(target) && target.LastRepairedTick >= world.Tick - SimWorld.TicksPerSecond / 2
                    ? (UiText.F("Repariert {0} – {1}", name, health), HudStyle.Good)
                    : (UiText.F("Fährt zur Reparatur: {0} ({1})", name, health), HudStyle.Text);
            }

            if (u.Order == UnitOrder.Idle && u.Stats.Repair is { CapturesUnits: true } or { CapturesBuildings: true })
                return (UiText.F("Bereit   ·   {0}   ·   {1}", GameHud.AutoRepairText(u.AutoRepair), GameHud.AutoCaptureText(u.AutoCapture)),
                    u.AutoRepair ? HudStyle.TextDim : HudStyle.Warn);
            if (u.Order == UnitOrder.Idle)
                return (UiText.F("Bereit   ·   {0}", GameHud.AutoRepairText(u.AutoRepair)), u.AutoRepair ? HudStyle.TextDim : HudStyle.Warn);
            return null;
        }

        if (u.Stats.Supply is { } supply)
        {
            var stock = $"{Menu.MenuText.T("translateTabAmmo", "Munition")} {u.SupplyStock}/{supply.Capacity}";
            var target = world.Find(u.SupplyTargetId);
            var name = target != null ? HudCatalog.DisplayName(target.TypeId) : "";
            return u.SupplyPhase switch
            {
                SupplyPhase.ToTarget => (UiText.F("Fliegt Munition zu {0}   ·   {1}", name, stock), HudStyle.Good),
                SupplyPhase.Unloading => (UiText.F("Übergibt Munition an {0}   ·   {1}", name, stock), HudStyle.Good),
                SupplyPhase.ToCenter => (UiText.F("Fliegt zum Versorgungsdepot   ·   {0}", stock), HudStyle.Text),
                SupplyPhase.Loading => (UiText.F("Lädt Munition   ·   {0}", stock), HudStyle.Good),
                _ when u.Order == UnitOrder.Idle && u.SupplyStock == 0 && u.SupplyCenterId == 0 => (UiText.F("Kein Versorgungsdepot   ·   {0}", stock), HudStyle.Warn),
                _ when u.Order == UnitOrder.Idle => (UiText.F("Bereit   ·   {0}", stock), HudStyle.TextDim),
                _ => null,
            };
        }

        var (rounds, max) = SimWorld.AmmoOf(u);
        if (max == 0)
            return null;
        if (u.Order == UnitOrder.Supply && u.IsAircraft)
        {
            // Rearming over a supply centre's pad (Simulation SimWorld.Rearm).
            return u.SupplyPhase switch
            {
                SupplyPhase.Loading => (UiText.L("Wird über dem Versorgungsdepot nachgeladen"), HudStyle.Good),
                SupplyPhase.Returning => (UiText.L("Fliegt zurück zum Einsatz"), HudStyle.Text),
                _ => (UiText.L("Fliegt zum Nachladen"), HudStyle.Text),
            };
        }

        if (u.Order == UnitOrder.Supply)
            return world.IsBeingSupplied(u) ? (UiText.F("Lädt Munition nach – {0}/{1}", rounds, max), HudStyle.Good) : (UiText.L("Fährt zum Nachladen"), HudStyle.Text);
        if (world.IsBeingSupplied(u))
            return (UiText.F("Munition erhalten – {0}/{1}", rounds, max), HudStyle.Good);
        if (u.Order is UnitOrder.Idle or UnitOrder.Attack && rounds == 0)
            return (u.SupplyRequested ? UiText.L("Keine Munition – angefordert") : UiText.L("Keine Munition"), HudStyle.Bad);
        if (u.Order == UnitOrder.Idle && SimWorld.WantsSupply(u) && !u.IsAircraft) // aircraft never ask (SimWorld.Rearm)
            return (u.SupplyRequested ? UiText.L("Munition knapp – angefordert") : UiText.L("Munition knapp – fordert Nachschub an"), HudStyle.Warn);
        return null;
    }
}
