using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Audio;

/// <summary>
/// "--voice-demo": a scripted minute for hidden test runs (which ignore input). It selects units and gives orders
/// through the player's own paths (<see cref="Controls.SelectionController.Select"/> and
/// <see cref="Controls.SelectionController.IssueOrder"/>), queues and cancels production, queues research, brings
/// enemies into sight and into the base, destroys a power plant, runs out of credits, holds the advisor as a mission
/// message would, and quits. Every decision is printed as a "VOICE" line (see --voice-log). Use with --ai=off.
/// </summary>
public partial class VoicePresenter
{
    private bool _demo;
    private readonly List<Unit> _demoSquad = [];
    private int _demoEnemy = -1;
    private string? _demoEnemyType;

    partial void StartDemo()
    {
        _demo = OS.GetCmdlineUserArgs().Any(a => a.StartsWith("--voice-demo", StringComparison.Ordinal));
        if (_demo)
        {
            GD.Print($"VOICE demo: player {Player}, faction {_faction}; entities per player: " +
                     string.Join(" ", View.World.Units.GroupBy(u => u.Owner).OrderBy(g => g.Key).Select(g => $"P{g.Key}:{g.Count()}")));
        }
    }

    partial void DemoTick()
    {
        if (!_demo)
            return;
        var world = View.World;
        var own = world.Units.Where(u => u.Owner == Player && u.IsAlive).ToList();
        switch (world.Tick - _startTick)
        {
            case 1 * Tps:
                _demoSquad.AddRange(own.Where(u => !u.IsStructure && u.Weapons.Count > 0 && _catalog.VoiceOf(u.TypeId) is { IsCivil: false })
                    .OrderBy(u => u.Id).Take(4));
                if (_demoSquad.Count == 0 && ArmedDesign(_faction) is { } tank && own.FirstOrDefault() is { } home)
                    _demoSquad.AddRange(DemoSpawn(tank, Player, home, 3, 6));
                GD.Print($"VOICE demo: select squad {string.Join(", ", _demoSquad.Select(u => $"{u.Id} {HudCatalog.ChassisOf(u.TypeId)} ({_catalog.VoiceOf(u.TypeId)?.Name})"))}");
                if (_demoSquad.Count > 0)
                    Camera?.LookAtPoint(View.ToWorld(_demoSquad[0].Position), 30);
                Selection.Select(_demoSquad.Select(u => u.Id));
                break;
            case 1 * Tps + 6:
                GD.Print("VOICE demo: select the squad again 0.3 s later (throttled)");
                Selection.Select(_demoSquad.Select(u => u.Id));
                break;
            case 3 * Tps when _demoSquad.Count > 0:
            {
                var (x, y) = _demoSquad[0].Position.Cell;
                GD.Print("VOICE demo: move order");
                Selection.IssueOrder(new MoveCommand(Player, _demoSquad.Select(u => u.Id).ToList(), x + 4, y + 2));
                break;
            }
            case 5 * Tps when own.FirstOrDefault(u => !u.IsStructure && _catalog.VoiceOf(u.TypeId) is { IsCivil: true }) is { } civil:
                GD.Print($"VOICE demo: select civil unit {civil.Id} {HudCatalog.ChassisOf(civil.TypeId)}");
                Selection.Select([civil.Id]);
                break;
            case 6 * Tps when own.FirstOrDefault(u => !u.IsStructure && _catalog.VoiceOf(u.TypeId) is { IsCivil: true }) is { } civil:
                GD.Print("VOICE demo: harvest / stop order for the civil unit");
                Selection.IssueOrder(civil.Stats.Harvest != null ? new HarvestCommand(Player, [civil.Id]) : new StopCommand(Player, [civil.Id]));
                break;
            case 8 * Tps when own.FirstOrDefault(HudCatalog.IsFactory) is { } factory:
            {
                world.SetMoney(Player, 50000);
                var design = HudCatalog.DesignsFor(world, factory).FirstOrDefault(d => world.MeetsRequirements(Player, d.Stats.RequiredResearch));
                GD.Print($"VOICE demo: produce {design?.Blueprint} ({design?.Stats.BuildTicks} ticks) in factory {factory.Id}");
                if (design != null)
                    world.Issue(new ProduceCommand(Player, factory.Id, design.Blueprint));
                break;
            }
            case 9 * Tps:
            {
                var topic = world.ResearchCatalog.Values.Where(r => world.CanResearch(Player, r.Id) && r.Name.Contains($"_{_faction}_", StringComparison.OrdinalIgnoreCase))
                    .MinBy(r => r.Ticks);
                GD.Print($"VOICE demo: research {topic?.Name} ({topic?.Ticks} ticks, {own.Count(HudCatalog.IsResearchCenter)} research centres)");
                if (topic != null)
                    world.Issue(new ResearchCommand(Player, topic.Id));
                break;
            }
            case 11 * Tps when _demoSquad.FirstOrDefault(u => u.IsAlive) is { } leader:
                DemoSpawnEnemies(leader, 2, leader.Stats.SightRadius - 2);
                break;
            case 14 * Tps when _demoSquad.Any(u => u.IsAlive) &&
                               world.Units.FirstOrDefault(u => u.Owner == _demoEnemy && u.IsAlive && !u.IsStructure && world.IsVisibleTo(Player, u)) is { } target:
                GD.Print($"VOICE demo: attack order on {target.Id}");
                Selection.IssueOrder(new AttackCommand(Player, _demoSquad.Where(u => u.IsAlive).Select(u => u.Id).ToList(), target.Id));
                break;
            case 24 * Tps when own.Where(u => u.IsStructure && !u.UnderConstruction && u.Stats.Works == WorksKind.None &&
                                              !_demoSquad.Any(s => s.IsAlive && DistanceSquared(s, u) < 400))
                                   .OrderByDescending(IsInBase).FirstOrDefault() is { } building:
            {
                GD.Print($"VOICE demo: raid on {building.Id} {HudCatalog.ChassisOf(building.TypeId)} (in base: {IsInBase(building)}) while the camera looks elsewhere");
                Camera?.LookAtPoint(View.ToWorld(building.Position) + new Vector3(60, 0, 60), 20);
                var raiders = DemoSpawnEnemies(building, 3, 4);
                if (raiders.Count > 0)
                    world.Issue(new AttackCommand(_demoEnemy, raiders.Select(u => u.Id).ToList(), building.Id));
                break;
            }
            case 30 * Tps when world.Units.FirstOrDefault(u => u.IsStructure && world.AreHostile(u.Owner, Player) && IsMainBuilding(u.TypeId) &&
                                                               !world.IsVisibleTo(Player, u)) is { } enemyBase:
            {
                var (x, y) = enemyBase.Position.Cell;
                GD.Print($"VOICE demo: a script reveals {HudCatalog.ChassisOf(enemyBase.TypeId)} of player {enemyBase.Owner} at {x},{y}");
                world.ScriptShowArea(1 << Player, x, y, 4);
                break;
            }
            case 36 * Tps:
                foreach (var plant in own.Where(u => u.Stats.Structure?.Role == StructureRole.PowerPlant))
                {
                    GD.Print($"VOICE demo: power plant {plant.Id} {HudCatalog.ChassisOf(plant.TypeId)} destroyed");
                    world.ScriptKillUnit(plant.Id);
                }

                break;
            case 38 * Tps when world.Players.FirstOrDefault(p => p.Id == Player) is { } state:
                GD.Print($"VOICE demo: power {state.PowerProduced} / {state.PowerNeeded}");
                break;
            case 40 * Tps when own.FirstOrDefault(HudCatalog.IsFactory) is { } factory:
            {
                world.SetMoney(Player, 0);
                var design = HudCatalog.DesignsFor(world, factory).FirstOrDefault(d => world.MeetsRequirements(Player, d.Stats.RequiredResearch));
                GD.Print("VOICE demo: no credits, produce");
                if (design != null)
                    world.Issue(new ProduceCommand(Player, factory.Id, design.Blueprint));
                break;
            }
            case 45 * Tps when own.FirstOrDefault(u => HudCatalog.IsFactory(u) && u.ProductionQueue.Count > 0) is { } factory:
                GD.Print("VOICE demo: cancel production");
                world.Issue(new CancelProductionCommand(Player, factory.Id));
                break;
            case 47 * Tps when own.FirstOrDefault(u => u.Stats.CanBuild) is { } builder &&
                               HudCatalog.Buildings(_faction).FirstOrDefault(b => b.Stats.Structure?.Role == StructureRole.PowerPlant) is { } design:
            {
                var (x, y) = builder.Position.Cell;
                GD.Print($"VOICE demo: builder {builder.Id} ordered to build {design.Type} without credits");
                Selection.Select([builder.Id]);
                Selection.IssueOrder(new BuildCommand(Player, [builder.Id], design.Blueprint, x + 4, y + 4, LevelLoader.SimHeading(128),
                    LevelLoader.FootprintCells(design.Blueprint, x + 4, y + 4, 128)));
                break;
            }
            case 50 * Tps when own.FirstOrDefault(u => !u.IsStructure && !_demoSquad.Contains(u)) is { } victim:
                GD.Print($"VOICE demo: mission message holds the advisor; unit {victim.Id} destroyed");
                HoldAdvisor(5);
                world.ScriptKillUnit(victim.Id);
                break;
            case 56 * Tps:
                if (_advisorTick.ContainsKey(AdvisorEvent.ResearchComplete))
                    break;
                // Research needs minutes with one research centre; show the mapping without waiting for it.
                GD.Print("VOICE demo: research did not finish in time, announcing it directly");
                Advise(AdvisorEvent.ResearchComplete);
                break;
            case 59 * Tps:
                GD.Print("VOICE demo: done");
                GetTree().Quit();
                break;
        }
    }

    /// <summary>Spawns armed units of the first hostile player (its faction's first armed design) near <paramref name="near"/>.</summary>
    private List<Unit> DemoSpawnEnemies(Unit near, int count, int distance)
    {
        var world = View.World;
        if (_demoEnemy < 0)
        {
            _demoEnemy = world.Units.Select(u => u.Owner).Distinct().Where(o => o != Player && world.AreHostile(o, Player)).DefaultIfEmpty(-1).Min();
            if (world.Units.FirstOrDefault(u => u.Owner == _demoEnemy) is { } any)
                _demoEnemyType = ArmedDesign(HudCatalog.FactionOf(any.TypeId));
        }

        return _demoEnemy >= 0 && _demoEnemyType != null ? DemoSpawn(_demoEnemyType, _demoEnemy, near, count, distance) : [];
    }

    /// <summary>The first armed design of a faction whose voice set is not civil.</summary>
    private string? ArmedDesign(Formats.Par.ParFaction faction) => HudCatalog.Designs(faction)
        .FirstOrDefault(d => d.Stats.Weapons.Count > 0 && d.Stats.Movement is Simulation.Navigation.MovementClass.Ground or Simulation.Navigation.MovementClass.Hover &&
                             _catalog.VoiceOf(d.Blueprint) is { IsCivil: false })?.Blueprint;

    /// <summary>Spawns <paramref name="count"/> units on passable cells about <paramref name="distance"/> cells east of a unit.</summary>
    private List<Unit> DemoSpawn(string blueprint, int owner, Unit near, int count, int distance)
    {
        var world = View.World;
        var (cx, cy) = near.Position.Cell;
        var spawned = new List<Unit>();
        for (var i = 0; i < 60 && spawned.Count < count; i++)
        {
            int x = cx + distance + i % 4, y = cy + i / 4 - 2;
            if (!world.Nav.IsPassable(x, y) || world.Units.Any(u => u.Position.Cell == (x, y)))
                continue;
            var unit = world.ScriptSpawnUnit(blueprint, owner, x, y);
            GD.Print($"VOICE demo: spawned {unit.Id} {HudCatalog.ChassisOf(unit.TypeId)} of player {owner} at {x},{y} ({distance} cells from {near.Id})");
            spawned.Add(unit);
        }

        return spawned;
    }
}
