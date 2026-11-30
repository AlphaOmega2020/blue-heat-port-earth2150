using Earth2150.Audio;
using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "lcstart": an LC player in a skirmish that starts with only a builder (Kill'em all removes the map's
/// units). The interface is built before the game type's script gives the player its first unit on the first tick, so
/// its side has to come from the setup: the LC interface with the side's build panel, LC music and the LC compass from
/// the start. Then the probe arrives, and a building ordered from the panel with nothing selected is delivered and set
/// down. The start command is in docs/roadmap/running-and-qa.md (a second human slot stays idle, so nothing attacks the
/// site). Screenshots: lcstart_panel, lcstart_delivered.
/// </summary>
public partial class QaDriver
{
    private async Task LcStartScenario()
    {
        if (!await RequireGame())
            return;
        var scene = GetTree().CurrentScene;
        Check("HUD side from the setup", _hud.Faction == ParFaction.LC && _hud.FactionKnown && _hud.LcBuildPanel,
            $"{_hud.Faction}, known {_hud.FactionKnown}, LC panel {_hud.LcBuildPanel}");
        var music = Find<MusicDirector>(scene);
        Check("music of the side", music?.Faction == nameof(ParFaction.LC), music == null ? "no music director" : music.Faction ?? "generic");
        var compass = Find<HudCompass>(scene);
        Check("compass of the side", compass?.Faction == ParFaction.LC, compass?.Faction.ToString() ?? "no compass");

        // The game type's script gives the default unit on the first tick: LC's probe, and nothing else of the map's.
        var arrived = await FastForward(() => Probe() != null, 10);
        var own = _world.Units.Where(u => u.Owner == _player && u.IsAlive).Select(u => u.TypeId).ToList();
        Check("only the probe at the start", arrived && own.Count == 1, string.Join(", ", own));
        if (Probe() is not { } probe)
            return;

        // The side's panel with nothing selected (LC has no builder; the probe builds nothing).
        _world.SetMoney(_player, 500000);
        _selection.Select([]);
        Look(probe, 24);
        await Frames(5);
        Key(GameHud.BuildKey);
        await Frames(10);
        Check("B opens the LC panel", _hud.BuildMenuRequested, $"constructors {_hud.Current.Constructors.Count}");
        await Shot("panel");

        var design = HudCatalog.Buildings(ParFaction.LC).Where(d => d.Stats.Structure?.Shipyard != true)
            .OrderBy(d => d.Stats.RequiredResearch.Count).FirstOrDefault();
        Check("panel offers a building", design != null);
        if (design == null)
            return;
        foreach (var r in design.Stats.RequiredResearch)
            _world.GrantResearch(_player, r);
        _hud.BeginPlacement(design);
        await Frames(2);
        if (FindSite(probe.Position.Cell) is not { } site)
        {
            Check($"order {design.Type}", false, "no free site");
            await CancelMode();
            return;
        }

        LookCell(site.X, site.Y, 26);
        await Frames(3);
        _hud.Ghost.MoveTo(site.X, site.Y); // the ghost follows the mouse in a real game
        await Frames(2);
        _orders.Clear();
        var events = _events.Count;
        await Click(CellScreen(site.X, site.Y));
        await Frames(3);
        var order = _orders.OfType<BuildCommand>().FirstOrDefault();
        // While it waits in the delivery queue its plan lies on the ground (UI.PlannedBuildings), as the original shows LC's orders.
        if (order != null && !_events.Skip(events).OfType<ConstructionStarted>().Any())
        {
            var queued = _world.Player(_player).Deliveries.Any(d => d.X == order.X && d.Y == order.Y);
            var marks = _view.Marks;
            var cells = LevelLoader.FootprintCells(design.Blueprint, order.X, order.Y, _hud.Ghost.MisHeading);
            var onGround = marks != null && cells.All(c => marks.MarkAt(c.X, c.Y) != 0);
            Check("ordered building planned on the ground while it waits", !queued || (_hud.PlannedBuildings.Count >= 1 && onGround),
                $"queued {queued}, planned {_hud.PlannedBuildings.Count}, marked {cells.Count(c => marks?.MarkAt(c.X, c.Y) != 0)} of {cells.Count}");
        }

        // On the delivery queue's next look (21 ticks).
        var started = await FastForward(() => _events.Skip(events).OfType<ConstructionStarted>().Any(), 60);
        var siteUnit = _events.Skip(events).OfType<ConstructionStarted>().Select(e => _world.Find(e.StructureId)).FirstOrDefault(u => u != null);
        Check($"order {design.Type} from the panel", order != null && started && siteUnit != null,
            order == null ? $"no order, mode {_hud.Mode}, ghost valid {_hud.Ghost.Valid}" : $"site {siteUnit?.Id}");
        if (siteUnit == null)
        {
            await CancelMode();
            return;
        }

        // While it comes down under its transporters its place stays marked, placeable (UI.PlannedBuildings).
        await Frames(3);
        var footprint = siteUnit.Footprint;
        bool Marked((int X, int Y) c) => _view.Marks is { } m && m.MarkAt(c.X, c.Y) is var k && k != 0 && (k & PlacementMarks.BlockingBit) == 0 &&
                                         k - 1 != PlacementMarks.BlockedFrame;
        if (siteUnit.InDelivery)
        {
            Check("its place marked while it comes down", footprint.Count > 0 && footprint.All(Marked),
                $"marked {footprint.Count(Marked)} of {footprint.Count}, in delivery {siteUnit.InDelivery}");
            Look(siteUnit, 18);
            await Shot("coming_down");
        }
        var delivered = await FastForward(() => (!siteUnit.InDelivery && !siteUnit.UnderConstruction) || !siteUnit.IsAlive, 240);
        Check($"deliver {design.Type}", delivered && siteUnit.IsAlive, $"in delivery {siteUnit.InDelivery}, progress {siteUnit.BuildProgress}");
        await Frames(3);
        Check("no mark once it stands", footprint.All(c => _view.Marks?.MarkAt(c.X, c.Y) is null or 0),
            $"still marked {footprint.Count(c => _view.Marks?.MarkAt(c.X, c.Y) is not (null or 0))}");
        Look(siteUnit, 24);
        await Frames(10);
        await Shot("delivered");
    }

    /// <summary>The player's LC probe (the default unit of an only-a-builder start).</summary>
    private Unit? Probe() =>
        _world.Units.FirstOrDefault(u => u.Owner == _player && u.IsAlive && u.TypeId.StartsWith("LCUOB1", StringComparison.OrdinalIgnoreCase));
}
