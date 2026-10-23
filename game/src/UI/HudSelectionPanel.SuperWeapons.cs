using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The mass-destruction line's status as the original's panel shows it (Earth2150.exe 0x4DCB4B, 0x4DD127, 0x4DDE21;
/// texts from the install): silos "Status: Bereit" / "Status: Leer", plasma cannons "Status: Bereit" / "Status: lade
/// auf", the plasma control centre "Plasmakanonen: %d/%d", the weather control centre "Status: %d%% aufgeladen" /
/// "Status: Bereit". The port adds how many add-ons are ready and the charge of a plasma cannon.
/// </summary>
public partial class HudSelectionPanel
{
    /// <summary>The status line of a super weapon building, or null for other buildings.</summary>
    private (string Text, Color Color)? SuperStatus(Unit u, StructureStats s)
    {
        if (s.Super is not { Kind: not SuperWeaponKind.None } super)
            return null;
        var world = Hud.World;
        var state = world.SuperStateOf(u);
        switch (super.Kind)
        {
            case SuperWeaponKind.Silo:
            {
                var ready = state?.Phase == SuperPhase.Ready;
                var text = ready
                    ? Menu.MenuText.T("translateBuildingSilosReadyLong", "Status: Bereit")
                    : Menu.MenuText.T("translateBuildingSilosEmptyLong", "Status: Leer");
                if (state?.Phase == SuperPhase.Arming)
                    text += "   ·   " + UiText.L("Rakete wird scharf gemacht");
                else if (state?.Phase is SuperPhase.Launching or SuperPhase.Closing)
                    text += "   ·   " + UiText.L("Abschuss");
                else if (state?.Phase == SuperPhase.Empty && u.Weapons.FirstOrDefault(w => w.Stats.Manual) is { } weapon &&
                         world.RoundCost(u.Owner, weapon.Stats) >= SimWorld.UnresearchedRoundCost)
                    text += "   ·   " + UiText.L("Rakete noch nicht erforscht");
                else if (state?.Phase == SuperPhase.Empty)
                    text += "   ·   " + UiText.L("wartet auf einen Versorgungstransporter");
                if (state?.Target != null)
                    text += "   ·   " + UiText.L("Schuss befohlen");
                return (text, ready ? HudStyle.Good : HudStyle.TextDim);
            }

            case SuperWeaponKind.PlasmaCannon:
            {
                var ready = state?.Phase == SuperPhase.Ready;
                var text = ready
                    ? Menu.MenuText.T("translateBuildingPlasmaReadyLong", "Status: Bereit")
                    : Menu.MenuText.T("translateBuildingPlasmaChargingLong", "Status: lade auf");
                if (state is { Phase: SuperPhase.Recharging } && super.ReloadTicks > 0)
                    text += $" ({state.Charge.FloorToInt() * 100 / super.ReloadTicks} %)";
                if (state?.Target != null)
                    text += "   ·   " + UiText.L("Schuss befohlen");
                return (text, ready ? HudStyle.Good : HudStyle.TextDim);
            }

            case SuperWeaponKind.MissileControl or SuperWeaponKind.PlasmaControl:
            {
                var (ready, total) = world.SuperReadiness(u);
                var max = s.MaxAddOns;
                var count = s.AddOn != null ? world.AddOnsOf(u).Count() : total;
                var text = super.Kind == SuperWeaponKind.PlasmaControl
                    ? Original("translateBuildingPlasmaControlLong", "Plasmakanonen: %d/%d", count, max)
                    : UiText.F("Silos: {0}/{1}", count, max);
                text += "   ·   " + UiText.F("bereit: {0}", ready);
                return (text, ready > 0 ? HudStyle.Good : HudStyle.TextDim);
            }

            case SuperWeaponKind.WeatherControl:
            {
                var charge = world.WeatherCharge(u);
                var full = charge >= SimWorld.WeatherFullCharge;
                var text = full
                    ? Menu.MenuText.T("translateBuildingWetherControlReadyLong", "Status: Bereit")
                    : Original("translateBuildingWetherControlChargingLong", "Status: %d%% aufgeladen", charge * 100 / SimWorld.WeatherFullCharge);
                if (state?.Phase == SuperPhase.Executing)
                    text = UiText.L("Wetter wird erzeugt");
                return (text, full ? HudStyle.Good : charge >= SimWorld.WeatherHalfCharge ? HudStyle.Power : HudStyle.TextDim);
            }
        }

        return null;
    }
}
