using Earth2150.Simulation.Economy;

namespace Earth2150.Simulation;

/// <summary>
/// A campaign player's research across the worlds of one game (docs/ROADMAP.md "Two-world campaign"): as the original's
/// player object, one queue for the home base and the mission area, paid by both worlds by their research centres
/// (Earth2150.exe 0x46F5C0, see SimWorld.ResearchPayment). Every world's <see cref="SimWorld.Player"/> holds the same
/// <see cref="ResearchState"/>, so commands, scripts (research and its permissions, 0x473380), the HUD and the statistics
/// see one research; the worlds leave its tick to <see cref="Tick"/>, run once per clock tick after every world stepped
/// (as <see cref="TransporterRoutes"/>). Completion events reach every world with its next step; credits a cancel gives
/// back to another world than the one it was issued in are paid here, on the same tick. Deterministic; each world's state
/// hash covers the shared research.
/// </summary>
public sealed class SharedResearch
{
    private readonly SimWorld?[] _worlds = new SimWorld?[ResearchEntry.Worlds];
    private readonly int[] _centres = new int[ResearchEntry.Worlds];
    private readonly SimWorld _lead;

    /// <param name="player">The campaign player.</param>
    /// <param name="worlds">
    /// The worlds by world slot (0 the mission area, 1-3 the bases). The first one's research becomes the shared one (the
    /// home base's: it carries the queue between missions); the others' completed topics are added to it.
    /// </param>
    public SharedResearch(int player, IReadOnlyList<(int Slot, SimWorld World)> worlds)
    {
        if (worlds.Count == 0)
            throw new ArgumentException("no world to share research in", nameof(worlds));
        Player = player;
        _lead = worlds[0].World;
        State = _lead.Player(player).Research;
        foreach (var (slot, world) in worlds)
        {
            if (slot is < 0 or >= ResearchEntry.Worlds || _worlds[slot] != null)
                throw new ArgumentException($"world slot {slot} is not free", nameof(worlds));
            _worlds[slot] = world;
            State.CompletedInternal.UnionWith(world.Player(player).Research.CompletedInternal);
        }

        // A topic queued in the lead's research that another world has completed is done: it leaves the queue like a
        // cancelled one with what each world slot paid given back (the same drop the research tick does every tick).
        var before = State.Current;
        SimWorld.DropCompletedResearch(_lead, player, State, _worlds);
        State.Current = _lead.FindCurrentResearch(State);
        if (State.Current != before)
            State.StopPayment();
        foreach (var (_, world) in worlds)
            world.ShareResearch(player, State, this);
    }

    public int Player { get; }

    /// <summary>The player's research, the same object in every world.</summary>
    public ResearchState State { get; }

    /// <summary>A world's slot, or -1 when it does not share this research.</summary>
    public int SlotOf(SimWorld world) => Array.IndexOf(_worlds, world);

    /// <summary>The player's research centres in every world (finished and alive, powered or not; the research window).</summary>
    public int Centres()
    {
        var count = 0;
        foreach (var world in _worlds)
            count += world?.ResearchCentres(Player) ?? 0;
        return count;
    }

    /// <summary>The player's credits in every world, a world in debt counting none (it pays nothing, SimWorld.ResearchPayment).</summary>
    public int Credits()
    {
        long credits = 0;
        foreach (var world in _worlds)
        {
            if (world != null)
                credits += System.Math.Max(world.Player(Player).Money, 0);
        }

        return (int)System.Math.Min(credits, int.MaxValue);
    }

    /// <summary>The research's part of a clock tick, after every world stepped.</summary>
    public void Tick()
    {
        for (var slot = 0; slot < ResearchEntry.Worlds; slot++)
        {
            var world = _worlds[slot];
            _centres[slot] = world?.ResearchCentresPowered(Player) ?? 0;
            var refund = State.PendingRefunds[slot];
            if (refund == 0)
                continue;
            State.PendingRefunds[slot] = 0;
            if (world == null)
                continue; // the original gives nothing back to a world that is gone (0x46EA90)
            world.Player(Player).Money += refund;
            world.CountSpending(Player, Spending.Research, -refund);
        }

        SimWorld.TickResearch(_lead, Player, State, _worlds, _centres, deferred: true);
    }
}
