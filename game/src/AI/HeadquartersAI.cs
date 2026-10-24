using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.World;
using Godot;

namespace Earth2150.AI;

/// <summary>
/// Scene-tree host of a human player's headquarters automation (<see cref="AiPlayer.Assistant"/>): like
/// <see cref="SkirmishAI"/> it decides right after each simulation tick inside the view's tick hook, so its commands are
/// not recorded as the player's (replays and saves regenerate them) and every lockstep peer issues the same ones. It
/// does nothing while none of the player's headquarters runs a mode.
/// </summary>
public partial class HeadquartersAI : Node
{
    private SimulationView? _view;

    public AiPlayer Brain { get; private set; } = null!;

    /// <summary>Required by Godot for script instancing; use the other constructor.</summary>
    public HeadquartersAI()
    {
    }

    public HeadquartersAI(SimWorld world, int player, ParFaction faction)
    {
        Brain = AiPlayer.ForHeadquarters(world, player, FactionCatalog.For(faction));
        Name = $"HeadquartersAI_P{player}";
    }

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

    /// <summary>One for every player that owns something and is not a computer player.</summary>
    public static List<HeadquartersAI> ForHumans(SimWorld world, IEnumerable<int> computers)
    {
        var skip = computers.ToHashSet();
        var result = new List<HeadquartersAI>();
        foreach (var player in world.Units.Select(u => u.Owner).Where(o => o != SimWorld.NeutralOwner && !skip.Contains(o)).Distinct().Order())
        {
            if (SkirmishAI.FactionOf(world, player) is { } faction)
                result.Add(new HeadquartersAI(world, player, faction));
        }

        return result;
    }
}
