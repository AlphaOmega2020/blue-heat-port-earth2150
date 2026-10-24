using Godot;

namespace Earth2150.Menu;

/// <summary>
/// Hand-off between the menu scene and the game scene. The menu sets <see cref="Pending"/> and switches to
/// <see cref="GameScene"/>; Main takes it with <see cref="Consume"/> and loads <see cref="LevelId"/> (honouring
/// <see cref="Skirmish"/> if set). <see cref="LocalPlayer"/> is the player slot to control (campaign: the first slot of
/// the campaign's faction; skirmish: <see cref="SkirmishSettings.LocalPlayer"/>); null leaves it to the loader.
/// The pause menu goes back with <see cref="ReturnToMenu"/>.
/// <para>Boot: Main stays the main scene, so <c>--level</c>/<c>--sandbox</c>/<c>--capture</c> runs start directly; a plain
/// start (or <c>--menu</c>) sends the first boot to the menu (<see cref="RedirectToMenu"/>).</para>
/// </summary>
public sealed record GameLaunch(string LevelId, SkirmishSettings? Skirmish = null, int? LocalPlayer = null)
{
    public const string MenuScene = "res://scenes/Menu.tscn";
    public const string GameScene = "res://scenes/Main.tscn";

    /// <summary>The level to load next (set by the menu, cleared by <see cref="Consume"/>).</summary>
    public static GameLaunch? Pending { get; set; }

    /// <summary>The launch currently being played (kept for "restart" and the pause menu).</summary>
    public static GameLaunch? Current { get; private set; }

    /// <summary>True once the process has booted past the first scene (so <c>--menu</c> only applies once).</summary>
    public static bool Booted { get; private set; }

    public bool IsCampaign => LevelId.StartsWith('!');

    /// <summary>Computer players' level for starts without a skirmish setup (easy|normal|hard|off); null: <c>--ai</c> or normal. Set by loaded saves.</summary>
    public string? AiLevel { get; init; }

    /// <summary>
    /// The original's military unit limit applies (campaign and level launches; a skirmish launch takes
    /// <see cref="SkirmishSettings.UnitLimit"/>). Set from the option when the game starts, carried in its saves.
    /// </summary>
    public bool OriginalUnitLimit { get; init; }

    /// <summary>Whether the launched game applies the original's military unit limit (Simulation.SimWorld.OriginalUnitLimit).</summary>
    public bool UnitLimit => Skirmish?.UnitLimit ?? OriginalUnitLimit;

    /// <summary>Takes the pending launch (or null) and remembers it as <see cref="Current"/>.</summary>
    public static GameLaunch? Consume()
    {
        Booted = true;
        var launch = Pending;
        Pending = null;
        if (launch != null)
            Current = launch;
        return launch;
    }

    /// <summary>
    /// Pending launch, else one built from command-line arguments: <c>--skirmish=SPEC</c> (see
    /// <see cref="SkirmishSettings.Serialize"/>) or null (the caller falls back to <c>--level</c>/its default).
    /// </summary>
    public static GameLaunch? ConsumeOrFromArgs(IReadOnlyDictionary<string, string> args)
    {
        if (Consume() is { } launch)
            return launch;
        if (args.TryGetValue("skirmish", out var spec) && spec.Length > 0)
        {
            if (SkirmishSettings.TryParse(spec, out var settings))
                return Current = new GameLaunch(settings.LevelId, settings, settings.LocalPlayer);
            GD.PushError($"--skirmish: cannot parse '{spec}'");
        }

        return null;
    }

    /// <summary>Arguments that start something directly (a level, tests, tools); without any of them the first boot shows the menu.</summary>
    private static readonly string[] DirectArgs =
        ["level", "skirmish", "player", "ai", "sandbox", "sandbox-demo", "build-demo", "gallery", "smoke-levels", "export-glb", "capture",
         "load", "replay", "replay-selftest", "net-selftest", "qa", "hud-demo", "voice-demo"];

    /// <summary>
    /// For Main._Ready: on the first boot (nothing pending) with <c>--menu</c> or without any direct-start argument,
    /// switches to the menu scene and returns true; the caller should return immediately. Disables the caller's
    /// processing until it is freed.
    /// </summary>
    public static bool RedirectToMenu(Node caller, IReadOnlyDictionary<string, string> args)
    {
        if (Booted || Pending != null || (!args.ContainsKey("menu") && DirectArgs.Any(args.ContainsKey)))
            return false;
        Booted = true;
        caller.SetProcess(false);
        caller.SetPhysicsProcess(false);
        caller.GetTree().CallDeferred(SceneTree.MethodName.ChangeSceneToFile, MenuScene);
        return true;
    }

    /// <summary>Starts a level from the menu.</summary>
    public static void Start(SceneTree tree, GameLaunch launch)
    {
        Booted = true;
        Pending = launch;
        tree.Paused = false;
        tree.CallDeferred(SceneTree.MethodName.ChangeSceneToFile, GameScene);
    }

    /// <summary>Leaves the running game for the main menu.</summary>
    public static void ReturnToMenu(SceneTree tree)
    {
        Booted = true;
        Pending = null;
        tree.Paused = false;
        tree.CallDeferred(SceneTree.MethodName.ChangeSceneToFile, MenuScene);
    }

    /// <summary>Restarts the current level with the same settings (no-op without <see cref="Current"/>).</summary>
    public static bool Restart(SceneTree tree)
    {
        if (Current == null)
            return false;
        Start(tree, Current);
        return true;
    }
}
