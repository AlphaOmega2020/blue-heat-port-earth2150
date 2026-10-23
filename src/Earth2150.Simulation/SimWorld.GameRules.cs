using Earth2150.Simulation.Economy;

namespace Earth2150.Simulation;

/// <summary>
/// Game rules the original's game-type scripts change (Earth2150.exe, read 2026-10-22), each reset at every new game:
/// <list type="bullet">
/// <item><c>ResourcesPerContainer(n)</c> (native 868, <c>0x5912E0</c>) stores <c>building.resourcesPerContainer</c>
/// unchecked (default 8): the ore a container takes from the ground, while a container still pays the same credits.
/// "wenig" 16 empties the fields twice as fast as normal 8, "sehr viele" 2 makes them last four times as long.</item>
/// <item><c>SetTimeDivider(n)</c> (native 1224, <c>0x591310</c>) and the unused <c>SetPriceDivider(n)</c> (native 1225,
/// <c>0x5912F0</c>) store a divider when n &gt; 0 (default 1). The research object divides its time
/// (minutes × 1200 ticks, <c>0x531F20</c>) and its price (<c>0x531EB0</c>) by them, with integer division. Production is
/// not affected.</item>
/// <item><c>Victory</c>/<c>Defeat</c> of a game-type script decide the game per player (<see cref="DeclareOutcome"/>).</item>
/// </list>
/// The port's ore unit is calibrated to five of the original's (<see cref="OrePerContainer"/> 40 for the default 8), so a
/// container takes <see cref="OrePerContainer"/> × n / 8 of the port's ore.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>The original's <c>building.resourcesPerContainer</c> at the start of every game.</summary>
    public const int DefaultResourcesPerContainer = 8;

    /// <summary>The original's ore per container (ResourcesPerContainer native): 16 wenig, 8 normal, 4 viele, 2 sehr viele.</summary>
    public int ResourcesPerContainer { get; set; } = DefaultResourcesPerContainer;

    /// <summary>The port's ore a container takes from the ground (at least 1).</summary>
    public int OreTakenPerContainer =>
        (int)System.Math.Clamp((long)OrePerContainer * ResourcesPerContainer / DefaultResourcesPerContainer, 1, int.MaxValue);

    /// <summary>Credits <paramref name="ore"/> of the port's ore yield (a container pays <see cref="CreditsPerContainer"/>).</summary>
    public int CreditsForOre(long ore) => (int)System.Math.Min(int.MaxValue, ore * CreditsPerContainer / OreTakenPerContainer);

    /// <summary>
    /// A game type's RemoveResources answered true: the level's ore is gone (the original's loader drops the resources
    /// plane; Uncle Sam, Arena and Destroy Enemy Structures with money by the minute). Call before the first step.
    /// </summary>
    public void ScriptRemoveResources() => Resources.Clear();

    /// <summary>Research times are divided by this (SetTimeDivider; 1 normally).</summary>
    public int ResearchTimeDivider { get; private set; } = 1;

    /// <summary>Research prices are divided by this (SetPriceDivider; 1 normally).</summary>
    public int ResearchPriceDivider { get; private set; } = 1;

    /// <summary>SetTimeDivider: values of 1 or more take effect, others are ignored (as the original).</summary>
    public void SetResearchTimeDivider(int divider)
    {
        if (divider > 0)
            ResearchTimeDivider = divider;
    }

    /// <summary>SetPriceDivider: values of 1 or more take effect, others are ignored (as the original).</summary>
    public void SetResearchPriceDivider(int divider)
    {
        if (divider > 0)
            ResearchPriceDivider = divider;
    }

    /// <summary>What a topic costs now (its price divided by <see cref="ResearchPriceDivider"/>).</summary>
    public int ResearchCost(ResearchDef def) => def.Cost / ResearchPriceDivider;

    /// <summary>The ticks a topic takes with one research centre now (its time divided by <see cref="ResearchTimeDivider"/>).</summary>
    public int ResearchTicks(ResearchDef def) => def.Ticks / ResearchTimeDivider;

    /// <summary>
    /// A game-type script decides the game (Victory/Defeat per player): the simulation does not declare anyone defeated
    /// or victorious by itself. The players' outcomes come from <see cref="DeclareOutcome"/>.
    /// </summary>
    public bool ScriptedOutcome { get; set; }

    /// <summary>
    /// A script's Victory or Defeat for <paramref name="player"/>: the first decision per player counts, a
    /// <see cref="PlayerWon"/> or <see cref="PlayerDefeated"/> event follows in the next step (scripts run between
    /// steps). Returns false when the player's outcome was already decided.
    /// </summary>
    public bool DeclareOutcome(int player, bool won)
    {
        var state = Player(player);
        if (state.Defeated || Winners.Contains(player))
            return false;
        if (won)
        {
            Winners = Winners.Append(player).Order().ToList();
            Winner = Winners[0];
            _deferredEvents.Add(new PlayerWon(Tick, player));
        }
        else
        {
            state.Defeated = true;
            _deferredEvents.Add(new PlayerDefeated(Tick, player));
        }

        return true;
    }

    /// <summary>Game-rule state for <see cref="StateHash"/> (0 with the defaults, so ordinary worlds hash as before).</summary>
    private ulong GameRulesHash()
    {
        if (ResourcesPerContainer == DefaultResourcesPerContainer && ResearchTimeDivider == 1 && ResearchPriceDivider == 1 && !ScriptedOutcome &&
            ArtefactRespawnDivide == 4)
            return 0;
        var hash = (ulong)(uint)ResourcesPerContainer;
        hash = hash * 1_000_003UL + (uint)ResearchTimeDivider;
        hash = hash * 1_000_003UL + (uint)ResearchPriceDivider;
        hash = hash * 1_000_003UL + (uint)ArtefactRespawnDivide;
        hash = hash * 1_000_003UL + (ScriptedOutcome ? 1UL : 0UL);
        return hash | 1;
    }
}
