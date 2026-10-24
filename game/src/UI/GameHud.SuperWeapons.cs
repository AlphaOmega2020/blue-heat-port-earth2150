using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The mass-destruction line's commands (Simulation.SimWorld.SuperWeapons, SimWorld.Weather) as the original offers
/// them: "Angreifen" on a missile or plasma control centre, a silo or a plasma cannon picks a target point anywhere on
/// the map; "Silo hinzu" and "Kanone hinzu" place add-ons like a building (GameHud.Economy.cs); a weather control centre
/// offers "Regen", "Schnee", "Wind" (half charged) and "Gewitter", "Meteoriten", "Klarer Himmel" (fully charged) as the
/// season allows, each with a target point.
/// </summary>
public partial class GameHud
{
    private WeatherOrder _weatherOrder;

    /// <summary>Own finished buildings in the selection that fire super weapons (control centres, silos, cannons).</summary>
    public IEnumerable<Unit> SuperShooters(HudSelection s) =>
        s.Units.Where(u => u is { IsStructure: true, IsAlive: true, UnderConstruction: false } &&
                           u.Stats.Structure?.Super?.Kind is SuperWeaponKind.MissileControl or SuperWeaponKind.PlasmaControl or SuperWeaponKind.Silo
                               or SuperWeaponKind.PlasmaCannon);

    /// <summary>Own finished weather control centres in the selection.</summary>
    public IEnumerable<Unit> WeatherCentres(HudSelection s) =>
        s.Units.Where(u => u is { IsStructure: true, IsAlive: true, UnderConstruction: false } && u.Stats.Structure?.Super?.Kind == SuperWeaponKind.WeatherControl);

    /// <summary>Whether the season allows the weather order and a selected centre has the charge for it.</summary>
    public bool CanOrderWeather(HudSelection s, WeatherOrder order) =>
        World.SeasonAllows(order) && WeatherCentres(s).Any(c => World.WeatherCharge(c) >= SimWorld.WeatherChargeFor(order));

    /// <summary>Whether the season allows the order at all (the command shows, maybe faint until charged).</summary>
    public bool OffersWeather(HudSelection s, WeatherOrder order) => World.SeasonAllows(order) && WeatherCentres(s).Any();

    /// <summary>"Angreifen" on a super weapon: pick the target point.</summary>
    public void BeginSuperFire()
    {
        if (!SuperShooters(Current).Any() || !OnSurfaceView())
            return;
        EnterMode(HudMode.SuperFire);
    }

    /// <summary>A weather order: pick where it goes (for wind: the direction from the centre).</summary>
    public void BeginWeather(WeatherOrder order)
    {
        if (!OnSurfaceView() || !OffersWeather(Current, order))
            return;
        if (!CanOrderWeather(Current, order))
        {
            Toast(RejectionText("not charged"), HudStyle.Warn);
            return;
        }

        _weatherOrder = order;
        EnterMode(HudMode.Weather);
    }

    /// <summary>Confirms a super weapon target or a weather order at the clicked ground.</summary>
    private void ConfirmSuper(Vector2 screen, bool keep)
    {
        if (PickGround(screen) is not { } ground)
            return;
        int x = Mathf.FloorToInt(ground.X), y = Mathf.FloorToInt(ground.Z);
        if (Mode == HudMode.SuperFire)
        {
            // Every selected control centre hands one shot to its next add-on; selected add-ons of a selected centre
            // leave it to their centre.
            var shooters = SuperShooters(Current).ToList();
            var issued = 0;
            string? problem = null;
            foreach (var shooter in shooters)
            {
                if (shooter.AddOnOf != 0 && shooters.Any(m => m.Id == shooter.AddOnOf))
                    continue;
                if (World.SuperFireProblem(shooter, x, y) is { } p)
                {
                    problem ??= p;
                    continue;
                }

                Selection.IssueOrder(new SuperWeaponFireCommand(Player, shooter.Id, x, y));
                issued++;
            }

            if (issued > 0)
                MoveMarker.Spawn(View, ground, new Color(1f, 0.25f, 0.15f));
            else if (problem != null)
                Toast(RejectionText(problem), HudStyle.Bad);
        }
        else
        {
            var centre = WeatherCentres(Current).Where(c => World.WeatherProblem(c, _weatherOrder, x, y) == null)
                .OrderByDescending(c => World.WeatherCharge(c)).ThenBy(c => c.Id).FirstOrDefault();
            if (centre != null)
            {
                Selection.IssueOrder(new WeatherControlCommand(Player, centre.Id, _weatherOrder, x, y));
                MoveMarker.Spawn(View, ground, new Color(0.45f, 0.75f, 1f));
            }
            else if (WeatherCentres(Current).FirstOrDefault() is { } any && World.WeatherProblem(any, _weatherOrder, x, y) is { } problem)
            {
                Toast(RejectionText(problem), HudStyle.Bad);
            }
        }

        if (!keep)
            CancelMode();
    }

    /// <summary>The hint line of the two target modes.</summary>
    private string SuperHint() => Mode == HudMode.SuperFire
        ? UiText.L("Linksklick: Ziel für die Superwaffe wählen (Reichweite: ganze Karte)   ·   Rechtsklick / Esc: abbrechen")
        : _weatherOrder == WeatherOrder.Wind
            ? UiText.L("Linksklick: Richtung des Windes wählen (vom Wetterkontrollzentrum aus)   ·   Rechtsklick / Esc: abbrechen")
            : UiText.L("Linksklick: Ort für das Wetter wählen   ·   Rechtsklick / Esc: abbrechen");

    /// <summary>Texts for the super weapons' and weather's rejections (GameHud.RejectionText); null for other reasons.</summary>
    private static string? SuperRejectionText(string reason) => reason switch
    {
        "not a super weapon" => UiText.L("Keine Superwaffe"),
        "no add-ons" => UiText.L("Keine Silos oder Kanonen angeschlossen"),
        "no control centre" => UiText.L("Nicht an ein Kontrollzentrum angeschlossen"),
        "out of range" => UiText.L("Ziel außer Reichweite"),
        "outside the map" => UiText.L("Ziel außerhalb der Karte"),
        "not a weather control centre" => UiText.L("Kein Wetterkontrollzentrum"),
        "not in this climate" => UiText.L("In diesem Klima nicht möglich"),
        "not charged" => UiText.L("Noch nicht genug aufgeladen"),
        "no clouds there" => UiText.L("Dort sind keine Wolken"),
        _ => null,
    };

    /// <summary>The cursor of the two target modes: a crosshair over the map.</summary>
    private static CursorKind SuperCursor() => CursorKind.Target;
}
