using Earth2150.Formats.Wd;
using Earth2150.Scripting;

namespace Earth2150.Mission;

/// <summary>
/// One original computer-player configuration script (<c>Scripts\AIPlayers\*.eco</c>, script class <c>player</c>)
/// running for one player. These small scripts only configure the built-in AI: feature bits, platoon sizes and counts,
/// attack frequency (Hard's scripts switch it in a state loop), and in the multiplayer/skirmish versions a
/// one-time money top-up, no military unit limit and (Expert) free research. Their calls land in the player's
/// <see cref="Simulation.Scripting.AiDirectives"/>, which the native AI reads.
/// <para>
/// Who loads which script in the original (read from <c>Earth2150.exe</c>): campaign missions call
/// <c>LoadScript("single\\singleEasy|singleMedium|singleHard")</c>; the native runs the script's first state at once
/// (it calls the scheduler for the new instance), so the mission's own AI calls right after it win. The skirmish and
/// multiplayer setup lists the computer-player types from <c>AIPlayers\*.eco</c> (not recursive: Easy, medium, hard,
/// Expert) in both modes, while game types come from <c>GameTypes\*.eco</c> (multiplayer) or
/// <c>GameTypes\Single\*.eco</c> (single-player skirmish).
/// </para>
/// Deterministic: the script runs on the simulation tick like the mission script (script state is world state: every
/// lockstep peer and every replay runs it at the same ticks).
/// </summary>
public sealed class AiPlayerScript
{
    /// <summary>Folder of the computer-player scripts in the game archives.</summary>
    public const string Folder = "Scripts\\AIPlayers\\";

    private AiPlayerScript(int player, string name, ScriptInstance instance)
    {
        Player = player;
        Name = name;
        Instance = instance;
    }

    public int Player { get; }
    /// <summary>Script name as given to LoadScript (e.g. <c>single\singleHard</c> or <c>hard</c>).</summary>
    public string Name { get; }
    public ScriptInstance Instance { get; }
    /// <summary>The script stopped after a fault (logged); it no longer runs.</summary>
    public string? Fault { get; private set; }

    /// <summary>Game path of a script name (<c>hard</c> → <c>Scripts\AIPlayers\hard.eco</c>).</summary>
    public static string PathOf(string name)
    {
        var n = name.Trim().Replace('/', '\\').TrimStart('\\');
        return Folder + (n.EndsWith(".eco", StringComparison.OrdinalIgnoreCase) ? n : n + ".eco");
    }

    /// <summary>
    /// Loads <paramref name="name"/> for <paramref name="player"/> with <paramref name="host"/> handling its natives
    /// (owner = the player's script handle). Null when the archives do not have it.
    /// </summary>
    public static AiPlayerScript? TryLoad(GameFileSystem fs, string name, int player, IScriptHost host)
    {
        if (fs.Find(PathOf(name)) is not { } entry)
            return null;
        return Create(EcoLoader.FromEntry(entry), name, player, host);
    }

    /// <summary>
    /// A skirmish computer player's script (no mission script runs): records it like LoadScript does (script name, AI
    /// enabled), serves its natives with an <see cref="AiPlayerScriptHost"/> and runs its first state now. Null when the
    /// archives do not have it (then the AI plays without directives).
    /// </summary>
    /// <param name="race">The player's race as the scripts number it: 1 UCS, 2 ED, 3 LC.</param>
    public static AiPlayerScript? StartSkirmish(GameFileSystem fs, Simulation.SimWorld world, int player, int race, string name)
    {
        if (fs.Find(PathOf(name)) is not { } entry)
            return null;
        var state = world.Scripting.Player(player);
        state.Ai.SetScript(name);
        state.Ai.SetEnabled(true);
        var script = Create(EcoLoader.FromEntry(entry), name, player, new AiPlayerScriptHost(world, race));
        script.Start();
        return script;
    }

    /// <summary>Wraps an already parsed script (tests, tools).</summary>
    public static AiPlayerScript Create(EcoFile file, string name, int player, IScriptHost host) =>
        new(player, name, ScriptInstance.Create(file, host, MissionHandles.Player(player), new ScriptOptions { DivideError = DivideErrorBehavior.ReturnZero }));

    /// <summary>
    /// Runs the first scheduler step now, as the original's LoadScript does (state 0 configures the AI). Same as
    /// <see cref="Tick"/>; named for readability at the call sites.
    /// </summary>
    public void Start() => Tick();

    /// <summary>One simulation tick of the script's scheduler (countdown, then the current state).</summary>
    public void Tick()
    {
        if (Fault != null)
            return;
        try
        {
            Instance.Tick();
        }
        catch (ScriptFaultException e)
        {
            Fault = e.Message;
        }
    }
}
