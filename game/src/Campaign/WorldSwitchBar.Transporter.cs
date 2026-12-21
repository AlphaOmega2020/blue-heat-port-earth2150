using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Mission.Campaigns;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Godot;

namespace Earth2150.Campaigns;

/// <summary>
/// The bar's transport section in the original model (<see cref="TransportMode.Original"/>): the selected transporter's
/// status and commands as in the original ("Zur Mission" / "Zur Basis", "Entladen", "5000 ein", "5000 aus"), the
/// selected landing zone's "Transporter rufen" and "Aktiv / Inaktiv" with where the transporter is ("Restzeit"), and
/// boarding for selected units (also an order click on the transporter).
/// </summary>
public partial class WorldSwitchBar
{
    private Button? _unload;
    private Func<Command?>? _unloadCommand;
    /// <summary>Whether the launch button is the landing zone's "Transporter rufen" (what <see cref="KeyActions.CallTransporter"/> presses).</summary>
    private bool _launchCalls;

    /// <summary>
    /// The original's T ("Transporter rufen", translateShortcutCallTransporter; <see cref="KeyActions.CallTransporter"/> here):
    /// presses the landing zone's button when the bar shows it enabled, so the key follows the button's own availability.
    /// </summary>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunFlags.IgnoreInput || @event is not InputEventKey { Pressed: true, Echo: false } key || !InputBindings.Is(KeyActions.CallTransporter, key))
            return;
        if (!_launchCalls || !_launch.Visible || _launch.Disabled)
            return;
        _launch.EmitSignal(BaseButton.SignalName.Pressed);
        GetViewport().SetInputAsHandled();
    }

    /// <summary>Hides the original model's extra button (the per-flight model shows its own).</summary>
    private void HideTransporterButtons()
    {
        if (_unload != null)
            _unload.Visible = false;
    }

    /// <summary>The original model's transport section; false when the selection has nothing to do with it (space port, transport base).</summary>
    private bool RefreshTransporter(SimWorld world, int player, List<Unit> selected, Unit? structure, out string? info)
    {
        info = null;
        var link = Worlds.Link;
        if (_unload == null)
        {
            _unload = ActionButton(() => _unloadCommand);
            AddChild(_unload);
            MoveChild(_unload, _launch.GetIndex());
        }

        _unloadCommand = null;
        // The transporter between the worlds, in the list of flights.
        if (link.Routes!.TransitOf(player) is { } transit)
        {
            var line = UiText.F("✈ Transporter → {0} · {1}", WorldName(transit.Destination),
                HudStyle.Duration(Math.Max(transit.Arrives - link.Ticks, 0) + SimWorld.TransporterArriveTicks));
            if (TransporterText.Cargo(transit.Cargo.Count, transit.Credits) is { Length: > 0 } cargo)
                line += $" ({cargo})";
            _flights.Text = _flights.Text.Length > 0 ? $"{_flights.Text}\n{line}" : line;
            _flights.Visible = true;
        }

        var craft = selected.FirstOrDefault(u => world.IsTransporterUnit(u.Id));
        var mobile = selected.Where(u => !u.IsStructure && !world.IsTransporterUnit(u.Id)).Select(u => u.Id).ToList();
        var here = world.TransporterOf(player);
        var zone = world.ActiveLandingZone(player);
        if (mobile.Count > 0)
        {
            // Boarding: the units drive to the transporter (or wait for it at the landing zone).
            var units = UiText.P("{0} Einheit", "{0} Einheiten", mobile.Count);
            var free = here != null ? world.CapacityOf(here) - here.Cargo.Count : 0;
            Show(_action, UiText.F("✈ {0} einsteigen", units),
                here == null && zone == null ? UiText.L("Hier gibt es keine Landezone: erst eine bauen („Landezone“).")
                : here == null ? UiText.L("Der Transporter ist nicht hier: Die Einheiten fahren zur Landezone und warten dort auf ihn („Transporter rufen“).")
                : UiText.P("Die Einheiten fahren zum Transporter und steigen ein (noch {0} Platz frei). Dann den Transporter wählen: „Zur Mission“ / „Zur Basis“.",
                    "Die Einheiten fahren zum Transporter und steigen ein (noch {0} Plätze frei). Dann den Transporter wählen: „Zur Mission“ / „Zur Basis“.", free, free),
                here != null || zone != null);
            var ids = mobile;
            var other = Worlds.OtherWorldNumber;
            _actionCommand = () => new TravelCommand(player, ids, other);
            _secondary.Visible = _launch.Visible = _unload.Visible = false;
            return true;
        }

        if (craft != null && world.TransporterByUnit(craft.Id) is { } t)
        {
            info = TransporterText.Status(world, t);
            var id = craft.Id;
            var docked = t.Phase is TransporterPhase.Docked or TransporterPhase.Unloading or TransporterPhase.Resting;
            Show(_action, TransporterText.Lan("translateCommandGetMoneyToTransporter", "5000 ein"),
                UiText.F("{0}: bis zu {1} CR an Bord; sie fliegen mit ihm in die andere Welt.",
                    TransporterText.Lan("translateCommandGetMoneyToTransporterDescription", "5000 Credits speichern"), HudStyle.Number(SimWorld.TransporterCreditLoad)),
                docked && t.Credits < SimWorld.TransporterCreditLoad && world.Player(player).Money > 0);
            Show(_secondary, TransporterText.Lan("translateCommandPutMoneyFromTransporter", "5000 aus"),
                UiText.F("{0}: alles an Bord.", TransporterText.Lan("translateCommandPutMoneyFromTransporterDescription", "5000 Credits auszahlen")),
                docked && t.Credits > 0);
            _actionCommand = () => new TransporterMoneyCommand(player, id, Load: true);
            _secondaryCommand = () => new TransporterMoneyCommand(player, id, Load: false);
            Show(_unload, TransporterText.Lan("translateCommandUnloadTransporter", "Entladen"),
                TransporterText.Lan("translateCommandUnloadTransporterDescription", "Transporter entladen"),
                t.Phase == TransporterPhase.Docked && t.Cargo.Count > 0);
            _unloadCommand = () => new TransporterUnloadCommand(player, id);
            var toBase = !Worlds.BaseShown;
            var destination = Worlds.OtherWorldNumber;
            var there = link.World(destination)?.ActiveLandingZone(player) != null;
            ShowLaunch(id, "✈ " + (toBase ? TransporterText.Lan("translateCommandMoveToBase", "Zur Basis") : TransporterText.Lan("translateCommandMoveToMission", "Zur Mission")),
                !Worlds.HasMission ? NoMissionYet :
                !there ? (toBase ? UiText.L("In der Hauptbasis gibt es keine Landezone.") : UiText.L("Im Einsatzgebiet gibt es keine Landezone.")) :
                UiText.F("{0}: mit allem an Bord ({1} Flug).", toBase ? TransporterText.Lan("translateCommandMoveToBaseDescription", "Zurück zur Hauptbasis fliegen")
                    : TransporterText.Lan("translateCommandMoveToMissionDescription", "Zum Missionsgebiet fliegen"), HudStyle.Duration(link.FlightTicks)),
                there && t.Phase != TransporterPhase.Leaving);
            _launchCommand = () => new TransporterMoveCommand(player, id, destination);
            return true;
        }

        if (structure?.Stats.Structure?.Role != StructureRole.LandingZone)
        {
            _unload.Visible = false;
            return false;
        }

        // A landing zone: where the transporter is, "Transporter rufen" and "Aktiv / Inaktiv".
        var zoneId = structure.Id;
        var active = zone?.Id == zoneId;
        info = TransporterText.Whereabouts(link, Worlds.ShownWorldNumber, player, active);
        var away = here == null && link.Routes.TransitOf(player) == null && link.Routes.Locate(player) != null;
        var leaving = here is { Phase: TransporterPhase.Leaving };
        var callEnabled = active && (away || leaving);
        var callKey = InputBindings.Label(KeyActions.CallTransporter);
        ShowLaunch(zoneId, TransporterText.Lan("translateCommandCallTransporterDescription", "Transporter rufen"),
            (!active ? UiText.L("Nur die aktive Landezone kann den Transporter rufen.")
            : here != null && !leaving ? UiText.L("Der Transporter ist hier.")
            : link.Routes.TransitOf(player) != null ? UiText.L("Der Transporter ist unterwegs.")
            : UiText.F("Der Transporter kommt aus der anderen Welt hierher ({0} Flug).", HudStyle.Duration(link.FlightTicks)))
            + (callEnabled && callKey.Length > 0 ? "\n" + UiText.F("Taste: {0}", callKey) : ""),
            callEnabled);
        _launchCommand = () => new CallTransporterCommand(player, zoneId);
        _launchCalls = true;
        if (world.LandingZoneCount(player) > 1)
        {
            Show(_action, active ? TransporterText.Lan("translateCommandTransportCenterActive", "Aktiv") : TransporterText.Lan("translateCommandTransportCenterInactive", "Inaktiv"),
                active ? UiText.L("Der Transporter landet an dieser Landezone.") : UiText.L("Klick: Der Transporter landet künftig an dieser Landezone."), !active);
            _actionCommand = () => new ActivateLandingZoneCommand(player, zoneId);
        }
        else
        {
            _action.Visible = false;
        }

        _secondary.Visible = _unload.Visible = false;
        return true;
    }

    private string WorldName(int number) => number == CampaignWorldLink.MissionWorldNumber ? UiText.L("Einsatzgebiet") : UiText.L("Hauptbasis");
}
