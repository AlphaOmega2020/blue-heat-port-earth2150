using Earth2150.Core;
using Earth2150.Menu;
using Earth2150.Mission.Campaigns;
using Earth2150.Simulation;
using Earth2150.UI;
using Godot;

namespace Earth2150.Campaigns;

/// <summary>
/// The transport between the worlds (docs/ROADMAP.md, "Two-world campaign"): which model a game plays, and its events as
/// HUD lines in the original model (the per-flight model's are in <see cref="ReportTransport"/>).
/// </summary>
public partial class CampaignWorlds
{
    /// <summary>
    /// The transport model of the campaign game being started (the option "Transport zwischen den Welten", or the test
    /// argument <c>--transport=original|auto</c>). It goes into the campaign state the game's saves and replays carry
    /// (<see cref="CampaignState.TransportMode"/>); a save being loaded plays the model it recorded (a
    /// state from before the option: a transporter per flight).
    /// </summary>
    internal static TransportMode TransportModeFor(CampaignLaunchContext context)
    {
        var state = context.Runtime?.State;
        if (Persistence.GameSession.StartsFromSave(context.LevelId))
            return Parse(state?.TransportMode) ?? TransportMode.Auto;
        var mode = OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--transport=", StringComparison.Ordinal)) is { } arg && Parse(arg["--transport=".Length..]) is { } forced
            ? forced
            : GameSettings.TransportMode;
        var name = mode.ToString().ToLowerInvariant();
        if (state != null)
            state.TransportMode = name;
        // The committed state (the save point of this game) is what its saves carry.
        if (CampaignSession.Get(context.Faction) is { } committed)
            committed.TransportMode = name;
        GD.Print($"Campaign worlds: transport between the worlds: {name}.");
        return mode;
    }

    private static TransportMode? Parse(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "original" => TransportMode.Original,
        "auto" or "automatic" => TransportMode.Auto,
        _ => null,
    };

    /// <summary>The original model's transporter as HUD lines: boarding, arrival, take-off, unloading, losses.</summary>
    private void ReportTransporter(SimEvent e, bool aboutBase, ref int entered)
    {
        var where = aboutBase ? UiText.L("Hauptbasis") : UiText.L("Einsatzgebiet");
        var view = aboutBase ? _baseView : _missionView;
        switch (e)
        {
            case UnitEnteredTransporter boarded when boarded.Owner == LocalPlayer:
                entered++;
                break;
            case TransporterDocked docked when docked.Owner == LocalPlayer:
            {
                // Down over the landing zone and open (it came from the other world, or it is a new one).
                var text = UiText.F("Transporter gelandet ({0})", where);
                ShownHud?.Toast(text, HudStyle.Good);
                var at = view?.ViewOf(docked.TransporterId) is { } craft ? craft.GlobalPosition : (Vector3?)null;
                if (aboutBase != BaseShown)
                    _bar?.ShowAlert(text, aboutBase, at);
                HudMessageLog.Record(HistoryKind.Note, text, WorldOf(aboutBase), at, HistoryTone.Good);
                GD.Print($"Campaign worlds: {text} at tick {Link.Ticks}.");
                break;
            }
            case TransporterArrived { Source: < 0 } arrived when arrived.Owner == LocalPlayer:
                ShownHud?.Toast(UiText.F("Neuer Transporter an der Landezone ({0})", where), HudStyle.Accent);
                GD.Print($"Campaign worlds: a new transporter over the landing zone ({where}) at tick {Link.Ticks}.");
                break;
            case TransporterLeft left when left.Owner == LocalPlayer:
            {
                var to = left.Destination == CampaignWorldLink.MissionWorldNumber ? MissionName : BaseName;
                var text = UiText.F("Transporter gestartet → {0}", to);
                ShownHud?.Toast(text, HudStyle.Accent);
                GD.Print($"Campaign worlds: {text} ({left.Units} units, {left.Credits} CR) at tick {Link.Ticks}.");
                break;
            }
            case TransporterLost lost when lost.Owner == LocalPlayer:
            {
                var text = lost.Units > 0 ? UiText.P("Transporter abgeschossen ({1}): {0} Einheit an Bord verloren", "Transporter abgeschossen ({1}): {0} Einheiten an Bord verloren", lost.Units, lost.Units, where)
                    : UiText.F("Transporter abgeschossen ({0})", where);
                ShownHud?.Toast(text, HudStyle.Bad);
                if (aboutBase != BaseShown)
                    _bar?.ShowAlert(text, aboutBase, null);
                HudMessageLog.Record(HistoryKind.Alert, text, WorldOf(aboutBase), null, HistoryTone.Bad);
                GD.Print($"Campaign worlds: {text} at tick {Link.Ticks}.");
                break;
            }
            case UnitUnloaded unloaded when unloaded.Owner == LocalPlayer && WorldOf(aboutBase).TransporterByUnit(unloaded.TransporterId) is { Cargo.Count: 0 }:
                ShownHud?.Toast(UiText.F("Transporter entladen ({0})", where), HudStyle.Good);
                break;
        }
    }

    private SimWorld WorldOf(bool aboutBase) => aboutBase ? BaseWorld : MissionWorld ?? BaseWorld;
}
