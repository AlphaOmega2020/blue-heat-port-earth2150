using Earth2150.Controls;
using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "mines" (Simulation SimWorld.Experience and SimWorld.Mines; start with a skirmish level and
/// <c>--ai=off</c>): an own tank destroys weak enemy units and gains its first experience levels (kills, level, the
/// higher maximum hit points, the rank pips over its health bar); a banner carrier next to a fresh tank raises it by two
/// levels; a minelayer is selected and, with the "Minenlinie" key and two clicks, lays a line of mines (shown by the
/// MinePresenter to its owner only); an enemy minelayer uncovers one; an enemy tank driving over the line sets a mine off.
/// The mines shown follow the player watched, as in a replay (QaDriver.WatchedPlayer.cs); the mine preview under the fog judges by
/// what the player knows (QaDriver.MinePreviewFog.cs).
/// Screenshots: mines_veteran, mines_banner, mines_laid, mines_blast.
/// </summary>
public partial class QaDriver
{
    private async Task MinesScenario()
    {
        if (!await RequireGame())
            return;
        _world.SetMoney(_player, 500000);
        var faction = _hud.Faction;
        var anchor = _world.Units.Where(u => u.Owner == _player && u.IsAlive && !u.IsStructure).OrderBy(u => u.Id).FirstOrDefault()
                     ?? _world.Units.FirstOrDefault(u => u.Owner == _player && u.IsAlive);
        var enemy = _world.Units.Where(u => u.IsAlive && _world.AreHostile(_player, u.Owner)).Select(u => u.Owner).OrderBy(p => p).FirstOrDefault(-1);
        if (anchor == null || enemy < 0)
        {
            Check("own units and an enemy player", false, $"anchor {anchor?.Id}, enemy {enemy}");
            return;
        }

        // ---- experience: kills make levels
        var design = HudCatalog.Designs(faction).FirstOrDefault(d => d.Group == DesignGroup.Land && d.Stats.Weapons.Count > 0 && !d.Stats.Weapons.Any(w => w.NeedsSupply))
                     ?? HudCatalog.Designs(faction).First(d => d.Group == DesignGroup.Land && d.Stats.Weapons.Count > 0);
        var home = FreeCellNear((anchor.Position.Cell.X + 6, anchor.Position.Cell.Y + 6), 6);
        var veteran = _world.SpawnUnit(design.Blueprint, _player, FixVec2.CellCenter(home.X, home.Y), 0, design.Stats);
        var promoted = new List<UnitPromoted>();
        void Collect(IReadOnlyList<SimEvent> events) => promoted.AddRange(events.OfType<UnitPromoted>().Where(p => p.UnitId == veteran.Id));
        _view.TickEvents += Collect;
        var targetStats = RulesAdapter.ForBlueprint(EnemyChassis(faction));
        var targets = new List<Unit>();
        for (var i = 0; i < 4; i++)
        {
            var (x, y) = FreeCellNear((home.X + 3, home.Y - 2 + i), 2);
            var target = _world.SpawnUnit(EnemyChassis(faction), enemy, FixVec2.CellCenter(x, y), 32768, targetStats);
            _world.ScriptSetHp(target.Id, 1);
            targets.Add(target);
        }

        Look(veteran, 16);
        await FastForward(() => targets.All(t => !t.IsAlive), 60);
        _view.TickEvents -= Collect;
        Check("kills promote the tank", veteran.Kills >= 4 && veteran.ExperienceLevel == 2 && promoted.Count >= 2,
            $"kills {veteran.Kills}, level {veteran.ExperienceLevel}, promotions {promoted.Count}");
        Check("a veteran's maximum hit points grow", veteran.MaxHp == veteran.Stats.MaxHp * 120 / 100, $"{veteran.MaxHp} of {veteran.Stats.MaxHp}");
        _selection.Select([veteran.Id]);
        await Frames(20);
        await Shot("veteran");

        // ---- banner: two levels for the units nearby
        var bannerBlueprint = faction switch { ParFaction.UCS => "UCSUML1 # UCSBANNER", ParFaction.LC => "LCULU1 # LCBANNER", _ => "EDUMT1 # EDBANNER" };
        var bannerStats = RulesAdapter.ForBlueprint(bannerBlueprint);
        Check("the banner design carries a banner", bannerStats.Banner is { Levels: 2 }, $"{bannerBlueprint}: {bannerStats.Banner}");
        var spot = FreeCellNear((home.X - 4, home.Y + 4), 4);
        var rookie = _world.SpawnUnit(design.Blueprint, _player, FixVec2.CellCenter(spot.X, spot.Y), 0, design.Stats);
        var flagSpot = FreeCellNear((spot.X + 1, spot.Y + 1), 2);
        _world.SpawnUnit(bannerBlueprint, _player, FixVec2.CellCenter(flagSpot.X, flagSpot.Y), 0, bannerStats);
        await FastForward(() => rookie.EffectiveLevel >= 2, 3);
        Check("a banner raises the units nearby by two levels", rookie.EffectiveLevel == 2 && rookie.ExperienceLevel == 0 && rookie.UnderBanner,
            $"effective {rookie.EffectiveLevel}, own {rookie.ExperienceLevel}");
        _selection.Select([rookie.Id]);
        Look(rookie, 14);
        await Frames(20);
        await Shot("banner");

        // ---- minelayer: "Minenlinie" key, start and end clicked
        var sapperBlueprint = faction == ParFaction.UCS ? "UCSUMI1 # UCSWTCH1" : "EDUMI1";
        var sapperStats = RulesAdapter.ForBlueprint(sapperBlueprint);
        Check("the minelayer chassis has mines", sapperStats.Sapper is { MaxMines: > 0 } && sapperStats.Military, $"{sapperStats.Sapper}");
        var lane = FreeCellNear((anchor.Position.Cell.X - 8, anchor.Position.Cell.Y + 10), 8);
        var sapper = _world.SpawnUnit(sapperBlueprint, _player, FixVec2.CellCenter(lane.X - 2, lane.Y), 0, sapperStats);
        var line = _world.PlanMines(sapper, MinePattern.Line, lane, (lane.X + 3, lane.Y));
        Check("a line of good cells", line.Count >= 3, $"{line.Count} cells from {lane}");
        LookCell(lane.X + 1, lane.Y, 16);
        await Frames(4);
        _selection.Select([sapper.Id]);
        await Frames(3);
        _orders.Clear();
        Key(InputBindings.PrimaryKey(KeyActions.MineLine), ctrl: true);
        await Frames(3);
        Check("Ctrl+L starts a mine line", _hud.Mode == HudMode.Mines && _hud.MinePattern == MinePattern.Line, $"mode {_hud.Mode}");
        await Click(CellScreen(lane.X, lane.Y));
        await Click(CellScreen(lane.X + 3, lane.Y));
        Check("the line is ordered", _orders.OfType<LayMinesCommand>().Any(c => c.Pattern == MinePattern.Line), OrderNames());
        var expected = line.Count;
        await FastForward(() => _world.Mines.Count(m => m.Owner == _player) >= expected, 120);
        var own = _world.Mines.Where(m => m.Owner == _player).ToList();
        Check("the minelayer lays the line", own.Count >= expected && sapper.Mines == sapperStats.Sapper!.MaxMines - own.Count,
            $"{own.Count} mines, {sapper.Mines} on board");
        var presenter = _view.GetNodeOrNull<MinePresenter>("Mines");
        await Frames(5);
        Check("own mines are shown", presenter != null && presenter.Shown >= own.Count, $"{presenter?.Shown}");
        Check("enemies do not see them", own.All(m => !_world.IsMineVisibleTo(enemy, m)));
        await Shot("laid");
        if (presenter != null && own.Count > 0)
            await WithFog(() => MinesOfThePlayerWatched(enemy, own[0], presenter));
        if (own.Count > 0)
            await WithFog(() => MinePreviewOutOfSight(sapper, enemy, own[0], EnemyChassis(faction))); // QaDriver.MinePreviewFog.cs

        // ---- an enemy minelayer uncovers a mine; an enemy tank sets one off
        var enemySapper = _world.SpawnUnit("EDUMI1", enemy, FixVec2.CellCenter(lane.X + 1, lane.Y + 2), 0, RulesAdapter.ForBlueprint("EDUMI1"));
        await FastForward(() => own.Any(m => _world.IsMineVisibleTo(enemy, m)), 3);
        Check("an enemy minelayer uncovers mines nearby", own.Any(m => _world.IsMineVisibleTo(enemy, m)));
        if (presenter != null && own.FirstOrDefault(m => _world.IsMineVisibleTo(enemy, m)) is { } uncovered)
            await WithFog(() => UncoveredMineOfThePlayerWatched(enemy, uncovered, presenter));
        _world.ScriptKillUnit(enemySapper.Id);
        var raider = _world.SpawnUnit(EnemyChassis(faction), enemy, FixVec2.CellCenter(lane.X + 1, lane.Y - 4), 0, targetStats);
        var blasts = new List<MineExploded>();
        void Blasts(IReadOnlyList<SimEvent> events) => blasts.AddRange(events.OfType<MineExploded>());
        _view.TickEvents += Blasts;
        _world.Issue(new MoveCommand(enemy, [raider.Id], lane.X + 1, lane.Y + 4));
        Look(raider, 14);
        await FastForward(() => blasts.Count > 0, 40);
        _view.TickEvents -= Blasts;
        Check("an enemy tank driving over the line sets a mine off", blasts.Count > 0 && (blasts[0].VictimId == raider.Id) &&
                                                                     (!raider.IsAlive || raider.Hp < raider.MaxHp),
            blasts.Count > 0 ? $"mine at ({blasts[0].X}, {blasts[0].Y}), raider hp {raider.Hp}/{raider.MaxHp}" : $"raider at {raider.Position.Cell}");
        await Frames(10);
        await Shot("blast");
    }

    /// <summary>A light chassis of another faction (the targets and the raider).</summary>
    private static string EnemyChassis(ParFaction own) => own == ParFaction.UCS ? "EDUST1" : "UCSUSL1";
}
