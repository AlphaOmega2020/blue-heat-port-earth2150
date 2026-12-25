using System.Globalization;
using Earth2150.Atmosphere;
using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Earth2150.UI;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "daylight" (issue #106): the port's half of the paired captures against the original, retaken after every
/// change to the daylight. Run per level and hour, off-screen, with the clock stopped and the weather fixed:
/// <c>--level=_Skirmish16 --qa=daylight --time=12 --daynight=off --weather=clear --clouds=off --fog=off --ai=off --player=N
/// --settings-file=EMPTY --no-save --qa-out=DIR</c> (docs/roadmap/running-and-qa.md; without <c>--fog=off</c> a start with
/// nothing shows the mist over every cell). It checks that the moment is the one
/// asked for (hour, a clear sky, lamps off by day; the lamps only from a sun 7° high, else a QA NOTE; the cloud shadows are the <c>--clouds=off</c> above and not checked), prints the light it applied as "QA NOTE daylight: …", and takes the
/// starting view as the game opens it (daylight_start), then a building with an exit placed next to the builder at the
/// usual placement zoom (daylight_marks) and close up (daylight_marks_close), its pads on the light ground. Where the player
/// starts with nothing, an ED or UCS builder is put where the view starts (LC builds from the side's panel and needs a building).
/// </summary>
public partial class QaDriver
{
    private const float PlacementZoom = 26f; // the distance the build scenario places at
    private const float CloseZoom = 12f;

    private async Task DaylightScenario()
    {
        if (!await RequireGame())
            return;
        var environment = EnvironmentController.Instance;
        Check("environment present", environment != null);
        if (environment == null)
            return;
        await Frames(60); // the weather's first state and the sky's radiance settle

        var day = environment.Light;
        var weather = environment.Weather;
        var (sun, fill) = environment.AppliedEnergy;
        var wanted = environment.WantedStartTimeOfDay; // --time=HH or HH:MM in ticks of the day, null without a valid one
        var wantedHour = (wanted ?? 0) * 24f / SimWorld.TicksPerDay;
        Check("hour as asked", wanted != null && Mathf.Abs(Mathf.PosMod(environment.Hour - wantedHour + 12f, 24f) - 12f) < 0.1f,
            $"{environment.Hour:0.00} h, asked {(wanted != null ? $"{wantedHour:0.00} h" : "no --time")}");
        Check("clock stopped", !environment.ClockRunning);
        Check("clear sky", weather.Overcast < 0.05f && weather.Precipitation < 0.01f, $"overcast {weather.Overcast:0.00}, precipitation {weather.Precipitation:0.00}");
        // The cycle's Night is 0 from 7 degrees up (DayCycle), so the lamps are asked to be off from there.
        if (day.SunElevation < 7f)
            GD.Print($"QA NOTE daylight: sun {day.SunElevation.ToString("0.0", CultureInfo.InvariantCulture)}° is under 7°, the lamps are not checked");
        else
            Check("lamps off by day", environment.LightsOn < 0.05f, $"lights {environment.LightsOn:0.00}");
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"QA NOTE daylight: {environment.Climate.Name} {environment.Hour:0.00} h, sun {day.SunElevation:0.0}°, sun energy {sun:0.000} (cycle {day.PlainSun:0.000}, factor {day.SunFactor:0.000}), "
            + $"fill {fill:0.000} (cycle {day.PlainFill:0.000}, factor {day.FillFactor:0.000}), exposure {day.Exposure:0.000}, saturation {day.Saturation:0.000}, fog of war {(FogOfWar.Enabled ? "on" : "off")}"));

        // The starting view as the game opens it: the original's captures are taken without moving the camera.
        await Shot("start");

        // A building with an exit next to the builder: its pads and the arrow on the ground at noon.
        // Levels where the player starts with nothing (_Skirmish16, _Skirmish21) get the side's builder where the view starts.
        var builder = BuildAnchor();
        if (builder == null && _hud.Faction is ParFaction.ED or ParFaction.UCS)
        {
            var type = _hud.Faction == ParFaction.ED ? "EDUBU1" : "UCSUBU1";
            var focus = _camera.GlobalPosition;
            var (cx, cy) = FreeCellNear(((int)focus.X, (int)focus.Z), 6);
            builder = _world.SpawnUnit(type, _player, FixVec2.CellCenter(cx, cy), 0, RulesAdapter.ForBlueprint(type));
            GD.Print($"QA NOTE daylight: no builder at the start, {type} put at ({cx}, {cy})");
            await Frames(5);
        }

        var designs = HudCatalog.Buildings(_hud.Faction);
        var factory = designs.FirstOrDefault(d => d.Stats.Structure is { Role: StructureRole.Factory, Shipyard: false });
        Check("builder and factory", builder != null && factory != null, $"builder {builder != null}, factory {factory?.Type ?? "none"}");
        if (builder == null || factory == null)
            return;
        foreach (var r in factory.Stats.RequiredResearch)
            _world.GrantResearch(_player, r);
        SelectBuilder(builder);
        await Frames(2);
        _hud.BeginPlacement(factory);
        await Frames(1);
        if (FindSite(builder.Position.Cell) is not { } site || _hud.Mode != HudMode.Place)
        {
            Check("factory placement", false, _hud.Mode != HudMode.Place ? "placement did not start" : "no free site");
            await CancelMode();
            return;
        }

        LookCell(site.X, site.Y, PlacementZoom);
        await Frames(3);
        _hud.Ghost.MoveTo(site.X, site.Y);
        await Frames(3);
        var pads = ServiceCellCount(factory.Stats, site);
        Check("free exit on the ground", _hud.Ghost.Valid && pads > 0 && PlanProblem() == null, $"valid {_hud.Ghost.Valid}, {pads} pads, {PlanProblem() ?? "plan ok"}");
        await Shot("marks");
        LookCell(site.X, site.Y, CloseZoom);
        await Frames(3);
        await Shot("marks_close");
        await CancelMode();
    }
}
