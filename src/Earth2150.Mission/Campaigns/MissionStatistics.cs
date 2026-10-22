using Earth2150.Simulation;

namespace Earth2150.Mission.Campaigns;

/// <summary>
/// End-of-mission statistics of one player (the original's statistics screen: units built, lost and destroyed,
/// buildings, research, credits). Call <see cref="Observe"/> once per simulation tick, after <c>world.Step()</c>.
/// Deterministic and engine-agnostic.
/// </summary>
public sealed class MissionStatistics
{
    private readonly Dictionary<int, (bool Structure, int Owner)> _known = new();
    private readonly List<string> _research = [];

    public MissionStatistics(SimWorld world, int player)
    {
        World = world;
        Player = player;
        Refresh();
    }

    public SimWorld World { get; }
    public int Player { get; }

    public int UnitsBuilt { get; private set; }
    public int BuildingsBuilt { get; private set; }
    public int UnitsLost { get; private set; }
    public int BuildingsLost { get; private set; }
    public int EnemyUnitsDestroyed { get; private set; }
    public int EnemyBuildingsDestroyed { get; private set; }
    /// <summary>Credits from refining (the remake's "money sent to base").</summary>
    public long CreditsEarned { get; private set; }
    /// <summary>Topics completed during the mission (ids as the world's research catalogue names them).</summary>
    public IReadOnlyList<string> Research => _research;

    /// <summary>Counts the events of the step that just ran.</summary>
    public void Observe()
    {
        foreach (var e in World.Events)
        {
            switch (e)
            {
                case UnitProduced p when World.Find(p.UnitId) is { } unit && unit.Owner == Player:
                    if (unit.IsStructure)
                        BuildingsBuilt++;
                    else
                        UnitsBuilt++;
                    break;
                case ConstructionCompleted c when World.Find(c.StructureId) is { Owner: var owner } && owner == Player:
                    BuildingsBuilt++;
                    break;
                case UnitDestroyed d:
                {
                    var structure = _known.TryGetValue(d.UnitId, out var k) ? k.Structure : false;
                    if (d.Owner == Player)
                    {
                        if (structure)
                            BuildingsLost++;
                        else
                            UnitsLost++;
                    }
                    else if (d.Owner >= 0 && World.AreHostile(Player, d.Owner))
                    {
                        if (structure)
                            EnemyBuildingsDestroyed++;
                        else
                            EnemyUnitsDestroyed++;
                    }

                    break;
                }
                case ResearchCompleted r when r.Player == Player:
                    _research.Add(World.ResearchCatalog.TryGetValue(r.ResearchId, out var def) ? def.Name : r.ResearchId.ToString());
                    break;
                case CreditsEarned c when c.Owner == Player:
                    CreditsEarned += c.Amount;
                    break;
            }
        }

        Refresh();
    }

    private void Refresh()
    {
        _known.Clear();
        foreach (var u in World.Units)
            _known[u.Id] = (u.IsStructure, u.Owner);
    }
}
