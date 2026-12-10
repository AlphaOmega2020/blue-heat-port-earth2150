using Earth2150.Simulation;

namespace Earth2150.AI;

/// <summary>
/// Research: aim for the design with the best gain in fighting value per research credit (usually the next step of
/// the weapon line in use, or a stronger chassis once rich), then queue its missing topics prerequisites-first. The
/// script's feature bit aiControlResearches switches research off, the ammunition upgrades included (aiUpgradeCannons
/// is the buildings' weapon refit, see AiPlayer.Refit.cs).
/// </summary>
public sealed partial class AiPlayer
{
    private AiUnitDesign? _researchGoal;
    /// <summary>The last research slot went to a design goal: the next may go to ammunition.</summary>
    private bool _ammoTurn;

    private void ThinkResearch()
    {
        if (World.ResearchCatalog.Count == 0 || _commandsLeft <= 0 || !CanResearch)
            return;
        if (!_structures.Any(s => KindOf(s) == AiBuildingKind.ResearchCenter && !s.UnderConstruction))
            return;
        var state = World.Player(Player).Research;
        if (state.Queue.Count > 0 || _money - _reserve < Profile.ResearchMinMoney)
            return;

        // Shield generators: production fits the best researched one to every unit that can carry it, and they are
        // the only defence against energy weapons. Small after 5 minutes, medium after 9, big after 13.
        if (NextShieldResearch() is { } shield && Order(new ResearchCommand(Player, shield)))
        {
            Counters.ResearchQueued++;
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s researches {World.ResearchCatalog[shield].Name} (shields)");
            return;
        }

        // repair/supply hook (AiPlayer.Support.cs): the repair unit once the army is established.
        if (NextSupportResearch() is { } repair && Order(new ResearchCommand(Player, repair)))
        {
            Counters.ResearchQueued++;
            return;
        }

        // super weapon hook (AiPlayer.SuperWeapons.cs): the centre's topics late in the game, then ED's ballistic missile.
        if (NextSuperResearch() is { } super && Order(new ResearchCommand(Player, super)))
        {
            Counters.ResearchQueued++;
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s researches {World.ResearchCatalog[super].Name} (super weapon)");
            return;
        }

        // (A goal for ground units is dropped once they cannot reach the enemy: what gets there comes first.)
        if (_researchGoal == null || Meets(_researchGoal.Stats) || MissingResearch(_researchGoal.Stats.RequiredResearch) == null || !MovementAllowed(_researchGoal))
            _researchGoal = ChooseResearchGoal();

        // Ammunition upgrades (more damage, guided rockets) for the weapons the army fields most: every other slot
        // after 7 minutes, or whenever no design is worth researching.
        if ((_ammoTurn || _researchGoal == null) && Minutes >= 7 && NextAmmoResearch() is { } ammo && Order(new ResearchCommand(Player, ammo)))
        {
            _ammoTurn = false;
            Counters.ResearchQueued++;
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s researches {World.ResearchCatalog[ammo].Name} (ammunition)");
            return;
        }

        if (_researchGoal == null)
            return;

        var next = MissingResearch(_researchGoal.Stats.RequiredResearch)?.Where(id => World.CanResearch(Player, id)).Select(id => (int?)id).FirstOrDefault();
        if (next is not { } topic)
            return;
        if (Order(new ResearchCommand(Player, topic)))
        {
            _ammoTurn = true;
            Counters.ResearchQueued++;
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s researches {World.ResearchCatalog[topic].Name} " +
                        $"({World.ResearchCatalog[topic].Cost} cr) for {_researchGoal.Blueprint}");
        }
    }

    /// <summary>The next researchable ammunition topic of the weapon lines most units of the army carry, or null.</summary>
    private int? NextAmmoResearch()
    {
        var votes = new Dictionary<int, int>();
        foreach (var unit in _army)
        {
            foreach (var weapon in unit.Weapons)
            {
                var next = weapon.Stats.AmmoUpgrades.FirstOrDefault(a => !World.MeetsRequirements(Player, a.RequiredResearch));
                var topic = next?.RequiredResearch.FirstOrDefault(id => !World.Player(Player).Research.Has(id) && World.CanResearch(Player, id));
                if (topic is { } id && id != 0)
                    votes[id] = votes.GetValueOrDefault(id) + 1;
            }
        }

        return votes.Count == 0 ? null : votes.OrderByDescending(v => v.Value).ThenBy(v => v.Key).First().Key;
    }

    private static readonly string[] ShieldTopics = ["SGen", "MGen", "HGen"];

    private int? NextShieldResearch()
    {
        if (global::Earth2150.World.RulesAdapter.Legacy)
            return null;
        var research = World.Player(Player).Research;
        for (var level = 0; level < ShieldTopics.Length; level++)
        {
            var name = $"RES_{Catalog.Faction}_{ShieldTopics[level]}";
            var def = World.ResearchCatalog.Values.FirstOrDefault(r => r.Name == name);
            if (def == null || research.Has(def.Id))
                continue;
            return Minutes >= 5 + 4 * level && World.CanResearch(Player, def.Id) ? def.Id : null;
        }

        return null;
    }

    private AiUnitDesign? ChooseResearchGoal()
    {
        var budget = _money - _reserve;
        var best = Catalog.Combat.Where(d => Meets(d.Stats) && MovementAllowed(d)).Select(d => Value(d, budget)).DefaultIfEmpty(0).Max();
        AiUnitDesign? goal = null;
        var goalValue = 0.0;
        foreach (var design in Catalog.Combat)
        {
            var value = Value(design, budget);
            if (Meets(design.Stats) || !MovementAllowed(design) || value <= best * 1.1)
                continue;
            var missing = MissingResearch(design.Stats.RequiredResearch);
            if (missing == null || missing.Count == 0)
                continue;
            var cost = missing.Sum(id => Math.Max(World.ResearchCatalog[id].Cost, 1));
            // Early on only short research goals; longer technology lines once the game has settled.
            if (cost > Math.Min(Profile.MaxResearchGoalCost, 3000 + 1000 * Minutes))
                continue;
            var gain = (value - best) / cost;
            if (gain > goalValue)
            {
                goal = design;
                goalValue = gain;
            }
        }

        if (goal != null)
            Log?.Invoke($"P{Player} research goal {goal.Blueprint} (value {Value(goal, budget):0.###} vs {best:0.###})");
        return goal;
    }

    /// <summary>Topics still needed for <paramref name="required"/>, prerequisites first; null if unreachable (gates, unknown ids).</summary>
    private List<int>? MissingResearch(IReadOnlyList<int> required)
    {
        var state = World.Player(Player).Research;
        var order = new List<int>();
        var visited = new HashSet<int>();
        bool Visit(int id)
        {
            if (state.Has(id) || !visited.Add(id))
                return true;
            if (!World.ResearchCatalog.TryGetValue(id, out var def) || def.Gate)
                return false;
            foreach (var r in def.Requires)
            {
                if (!Visit(r))
                    return false;
            }

            order.Add(id);
            return true;
        }

        foreach (var id in required)
        {
            if (!Visit(id))
                return null;
        }

        return order;
    }
}
