using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Research: each player researches one topic at a time (queue). The topic is paid when it starts; every finished,
/// powered research centre adds one tick of progress per tick (scaled by the power ratio).
/// </summary>
public sealed partial class SimWorld
{
    private const int MaxResearchQueue = 10;

    /// <summary>Research topics by id (from the original rules). Empty = research disabled.</summary>
    public IReadOnlyDictionary<int, ResearchDef> ResearchCatalog { get; set; } = new Dictionary<int, ResearchDef>();

    /// <summary>Whether a topic can be queued now: known, not a gate, not done/disabled, prerequisites complete.</summary>
    public bool CanResearch(int player, int id)
    {
        if (!ResearchCatalog.TryGetValue(id, out var def) || def.Gate)
            return false;
        var state = Player(player).Research;
        return !state.Has(id) && !state.Disabled.Contains(id) && state.HasAll(def.Requires);
    }

    /// <summary>Whether a player may produce/build something with these requirements.</summary>
    public bool MeetsRequirements(int player, IReadOnlyList<int> requiredResearch) =>
        requiredResearch.Count == 0 || Player(player).Research.HasAll(requiredResearch);

    /// <summary>Marks topics as researched without cost (mission setup, scripts, cheats).</summary>
    public void GrantResearch(int player, int id) => Player(player).Research.CompletedInternal.Add(id);

    /// <summary>Allows or forbids a topic for a player (mission scripts).</summary>
    public void SetResearchEnabled(int player, int id, bool enabled)
    {
        var disabled = Player(player).Research.Disabled;
        if (enabled)
            disabled.Remove(id);
        else
            disabled.Add(id);
    }

    private void ApplyResearch(Command command)
    {
        switch (command)
        {
            case ResearchCommand research:
            {
                var state = Player(research.Player).Research;
                // Prerequisites may also be satisfied by topics queued earlier.
                var queuedOk = ResearchCatalog.TryGetValue(research.ResearchId, out var def) && !def.Gate &&
                               !state.Has(def.Id) && !state.Disabled.Contains(def.Id) && !state.QueueInternal.Contains(def.Id) &&
                               def.Requires.All(r => state.Has(r) || state.QueueInternal.Contains(r));
                if (!queuedOk || state.QueueInternal.Count >= MaxResearchQueue)
                {
                    Reject(research.Player, "research not available");
                    break;
                }

                state.QueueInternal.Add(research.ResearchId);
                break;
            }

            case CancelResearchCommand cancel:
            {
                var state = Player(cancel.Player).Research;
                if (state.QueueInternal.Count == 0)
                    break;
                if (state.QueueInternal.Count == 1 && state.Paid)
                {
                    Player(cancel.Player).Money += ResearchCatalog[state.QueueInternal[0]].Cost;
                    state.Paid = false;
                    state.Progress = Fix.Zero;
                }

                state.QueueInternal.RemoveAt(state.QueueInternal.Count - 1);
                break;
            }
        }
    }

    private void UpdateResearch()
    {
        // Research centres per player (finished and alive), in id order.
        var centres = new Dictionary<int, int>();
        foreach (var unit in _units)
        {
            if (unit is { IsAlive: true, UnderConstruction: false } && unit.Stats.Structure?.Role == StructureRole.ResearchCenter)
                centres[unit.Owner] = centres.GetValueOrDefault(unit.Owner) + 1;
        }

        foreach (var player in _players.Values.OrderBy(p => p.Id))
        {
            var state = player.Research;
            if (state.QueueInternal.Count == 0 || !centres.TryGetValue(player.Id, out var count))
                continue;

            var def = ResearchCatalog[state.QueueInternal[0]];
            if (!state.Paid)
            {
                if (player.Money < def.Cost)
                    continue;
                player.Money -= def.Cost;
                state.Paid = true;
                state.Progress = Fix.Zero;
            }

            state.Progress += player.PowerRatio * count;
            if (state.Progress < Fix.FromInt(System.Math.Max(def.Ticks, 1)))
                continue;

            state.CompletedInternal.Add(def.Id);
            state.QueueInternal.RemoveAt(0);
            state.Paid = false;
            state.Progress = Fix.Zero;
            _events.Add(new ResearchCompleted(Tick, player.Id, def.Id));
        }
    }
}
