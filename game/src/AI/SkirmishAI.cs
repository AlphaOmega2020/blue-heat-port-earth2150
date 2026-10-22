using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Mission;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.World;
using Godot;

namespace Earth2150.AI;

/// <summary>
/// Scene-tree host of one computer player (<see cref="AiPlayer"/>). Attach it to the <see cref="SimulationView"/>: it
/// then decides right after each simulation tick, inside the view's tick hook, which is what save games and replays
/// rely on (they record only human input and regenerate the AI's commands by re-running it on the same hook; the AI is
/// deterministic given the world and its seed). It never decides from <c>_Process</c>; headless drivers that step the
/// world themselves call <see cref="AiPlayer.Update"/> right after each step instead. The AI only reads the world and
/// issues commands.
/// </summary>
public partial class SkirmishAI : Node
{
    private SimulationView? _view;

    public AiPlayer Brain { get; private set; } = null!;
    public int Player => Brain.Player;

    /// <summary>Required by Godot for script instancing; use the other constructor.</summary>
    public SkirmishAI()
    {
    }

    public SkirmishAI(SimWorld world, int player, ParFaction faction, AiDifficulty difficulty, int seed = 0)
    {
        Faction = faction;
        Brain = new AiPlayer(world, player, FactionCatalog.For(faction), difficulty, seed);
        // Build in the orientation of the player's existing buildings (sim binary angle back to a MIS heading).
        if (world.Units.FirstOrDefault(u => u.Owner == player && u.IsStructure) is { } building)
            Brain.BuildingHeading = ((building.Heading >> 8) + 64) & 0xFF;
        Name = $"SkirmishAI_P{player}";
    }

    public ParFaction Faction { get; }

    /// <summary>
    /// Runs the original computer-player script of the player's level (<see cref="AiProfile.SkirmishScript"/>: Easy,
    /// medium or hard from <c>Scripts\AIPlayers</c>), as the original's skirmish does: its first state now, then once per
    /// simulation tick before the AI decides. Only where no mission script runs (missions load their own through
    /// LoadScript). Returns whether the script was found.
    /// </summary>
    public bool StartSkirmishScript()
    {
        var script = AiPlayerScript.StartSkirmish(GameAssets.RequireFiles(), Brain.World, Player, RaceOf(Faction), AiProfile.SkirmishScript(Brain.Difficulty));
        if (script == null)
            return false;
        Brain.AttachScript(script);
        return true;
    }

    /// <summary>The race number the scripts use (GetRace): 1 UCS, 2 ED, 3 LC.</summary>
    public static int RaceOf(ParFaction faction) => faction switch
    {
        ParFaction.UCS => 1,
        ParFaction.ED => 2,
        ParFaction.LC => 3,
        _ => 0,
    };

    /// <summary>Decide right after each simulation tick (recommended) instead of polling every frame.</summary>
    public void Attach(SimulationView view)
    {
        Detach();
        _view = view;
        _view.TickEvents += OnTick;
    }

    private void Detach()
    {
        if (_view != null)
            _view.TickEvents -= OnTick;
        _view = null;
    }

    public override void _ExitTree() => Detach();

    private void OnTick(IReadOnlyList<SimEvent> events) => Brain.Update();

    /// <summary>A player's faction from what it owns (most common chassis faction), or null if it owns nothing.</summary>
    public static ParFaction? FactionOf(SimWorld world, int player) =>
        world.Units.Where(u => u.Owner == player)
            .GroupBy(u => UnitComposer.FactionOf(u.TypeId))
            .Where(g => g.Key != ParFaction.Neutral)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Select(g => (ParFaction?)g.Key).FirstOrDefault();

    /// <summary>One AI for every player that owns something, except <paramref name="humanPlayers"/> (without scripts; see <see cref="StartSkirmishScript"/>).</summary>
    public static List<SkirmishAI> ForOpponents(SimWorld world, IEnumerable<int> humanPlayers, AiDifficulty difficulty)
    {
        var humans = humanPlayers.ToHashSet();
        var result = new List<SkirmishAI>();
        foreach (var player in world.Units.Select(u => u.Owner).Where(o => o != SimWorld.NeutralOwner && !humans.Contains(o)).Distinct().Order())
        {
            if (FactionOf(world, player) is { } faction)
                result.Add(new SkirmishAI(world, player, faction, difficulty));
        }

        return result;
    }
}
