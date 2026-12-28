using Earth2150.Camera;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Menu;
using Earth2150.Mission.Campaigns;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Campaigns;

/// <summary>
/// The campaign between missions (docs/ROADMAP.md, "Two-world campaign"), as in the original: the home base on its own,
/// where the campaign starts and the player lives. Its level is the main scene's world; its base script goes on from
/// where the base was left (or starts from the level for a new campaign, with its opening briefings), and so do its space
/// port, the transporter's credits and the units that were in the air when the last mission ended. The campaign script
/// keeps the mission choice open, so the HUD's Earth opens the globe, whose "Mission starten" captures the base and loads
/// the mission next to it (<see cref="StartMission"/>; the base goes on there from exactly this state). The switch shows
/// "Einsatzgebiet" disabled until then. Leaving for the menu keeps the base for "Fortsetzen" (<see cref="KeepBaseForLater"/>),
/// and a campaign the base script decides here (evacuation paid, deadline, the LC hero) ends at once with its end screen.
/// <para>Debug: <c>--base-autostart=[LEVEL@]SECONDS</c> starts that mission (default: the first available) after
/// SECONDS of game time in the base; <c>--base-end=CODE@SECONDS</c> hands the campaign the base script's code (4, 5, 6)
/// after SECONDS; <c>--base-close=SECONDS</c> closes the window after SECONDS (the quit path, which keeps the base like
/// leaving it does; hidden test runs).</para>
/// </summary>
public partial class CampaignWorlds
{
    private static (SimWorld World, CampaignWorldLink Link, CampaignLaunchContext Context)? _preparedHome;

    /// <summary>The campaign's worlds of the running game (null outside campaign play).</summary>
    public static CampaignWorlds? Current { get; private set; }

    /// <summary>Whether a mission area runs next to the base (false: the campaign between missions, the base alone).</summary>
    public bool HasMission => Link.HasMission;

    /// <summary>The base phase's campaign context (null next to a mission).</summary>
    public CampaignLaunchContext? Home { get; private set; }

    private int _autostartTick = -1, _closeTick = -1;
    private string? _autostartLevel;
    private (int Code, int Tick)? _forcedEnd;
    private bool _leaving;
    private bool _baseEnded;

    /// <summary>
    /// For Main, right after the level loaded and before anything of it is drawn: when this launch is the campaign's home
    /// base between missions, starts its base script on the level's world and gives it the state it was left in (units,
    /// money, research, the ground the player changed, the script), so terrain, minimap, tunnels and views show that.
    /// <see cref="Attach"/> builds the rest afterwards. Returns whether the level is such a base.
    /// </summary>
    public static bool PrepareHome(LoadedLevel level)
    {
        _preparedHome = null;
        if (Net.NetGame.Active || CampaignSession.ContextFor(GameLaunch.Current, level.Id) is not { IsBasePhase: true, Runtime: { } campaign } context ||
            campaign.State.HomeBase is not { } home)
            return false;
        var state = campaign.State;
        var worldNumber = state.ActiveWorld is >= 1 and <= 3 ? state.ActiveWorld : state.Race;
        var link = CampaignWorldLink.Create(new CampaignWorldSetup
        {
            Base = level.World, BaseMission = level.Mission, BaseLevel = home.Level, BaseWorldNumber = worldNumber,
            Files = GameAssets.RequireFiles(), Catalog = MissionBridge.Catalog, Rules = GameAssets.Rules, Log = message => GD.Print(message),
            Campaign = context.CampaignName, LocalPlayer = context.LocalPlayer, Difficulty = context.Difficulty, CarryOver = campaign.CarryOver(null),
            State = state.BaseWorld, TransportMode = TransportModeFor(context),
        });
        link.DayHour = DayHourNow;
        CarryGround(level);
        _preparedHome = (level.World, link, context);
        return true;
    }

    /// <summary>Whether <see cref="PrepareHome"/> made this level the campaign's base on its own (its script runs from here).</summary>
    public static bool HomePrepared(LoadedLevel level) => _preparedHome is { } prepared && prepared.World == level.World;

    /// <summary>The home base on its own: the link Main prepared, its script's bridge, the transporter and the switch bar.</summary>
    private static CampaignWorlds? AttachHome(Node host, LoadedLevel level, RtsCamera camera, CanvasLayer hudLayer, int localPlayer)
    {
        if (_preparedHome is not { } prepared || prepared.World != level.World || host.GetNodeOrNull<SimulationView>("Simulation") is not { } view)
            return null;
        _preparedHome = null;
        var worlds = new CampaignWorlds
        {
            Name = "CampaignWorlds", _host = host, _camera = camera, _hudLayer = hudLayer, Link = prepared.Link, Home = prepared.Context,
            _baseView = view, _baseGrid = level.Terrain, _baseTerrain = host.GetNode<TerrainRenderer>("Terrain"),
            _baseGameHud = hudLayer.GetNode<GameHud>("GameHud"), _baseSelection = host.GetNode<SelectionController>("SelectionLayer/Selection"),
            _baseLayers = host.GetNodeOrNull<LayerView>("LayerView"), _faction = prepared.Context.Faction,
            BaseName = WorldMap.NameOf(prepared.Link.BaseLevel), MissionName = "", BaseShown = true, _target = true,
            EvacuationTarget = prepared.Context.Runtime!.State.HomeBase?.EvacuationTarget ?? 0, _startHour = prepared.Context.Runtime.State.BaseWorld?.Hour,
        };

        // The base script's goals and briefings (the opening ones of a new campaign: "click the rotating globe").
        worlds._baseBridge = MissionBridge.AttachRuntime(host, view, prepared.Link.BaseRuntime, camera, hudLayer);
        if (hudLayer.GetNodeOrNull<GameOverOverlay>("GameOver") is { } gameOver)
            gameOver.Suppressed = true; // the campaign decides, not the skirmish banner
        if (hudLayer.GetNodeOrNull<Label>("Help") is { } help)
            help.Visible = false; // as in a mission: the base's goals take that place (F1 shows the help above them)
        hudLayer.GetNodeOrNull<HudGlobe>("Globe")?.ShowMissionChoice();
        host.AddChild(worlds);
        host.AddChild(new TransporterPresenter
        {
            Name = "Transporters", Link = worlds.Link, World = level.World, WorldNumber = worlds.Link.BaseWorldNumber, View = view,
            Animator = host.GetNodeOrNull<PartAnimator>("PartAnimator"), LocalPlayer = localPlayer,
        });
        GD.Print($"Campaign worlds: {worlds.BaseName} runs on its own between missions ({level.World.Units.Count} entities, " +
                 $"{(worlds.Link.Continued ? "continued" : "started from its level")}); available on the globe: " +
                 string.Join(", ", prepared.Context.Runtime.State.AvailableMissions.Select(m => m.Level)));
        return worlds;
    }

    /// <summary>The base alone: its ticks drive the link; the debug autostart.</summary>
    private void ReadyHome()
    {
        _baseView.Stepped += OnHomeStepped;
        if (OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--base-autostart", StringComparison.Ordinal)) is { } arg)
        {
            var value = arg.Contains('=') ? arg[(arg.IndexOf('=') + 1)..] : "";
            var at = value.IndexOf('@');
            _autostartLevel = at > 0 ? value[..at] : null;
            var seconds = double.TryParse(at >= 0 ? value[(at + 1)..] : value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 2;
            _autostartTick = (int)(seconds * SimWorld.TicksPerSecond);
        }

        // --base-end=CODE@SECONDS: the base script's verdict (4 won, 5 lost, 6 the LC hero died) after SECONDS (test runs).
        if (OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--base-end=", StringComparison.Ordinal)) is { } end)
        {
            var value = end["--base-end=".Length..];
            var at = value.IndexOf('@');
            if (int.TryParse(at >= 0 ? value[..at] : value, out var code))
                _forcedEnd = (code, at >= 0 && double.TryParse(value[(at + 1)..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) ? (int)(s * SimWorld.TicksPerSecond) : 20);
        }

        // --base-close=SECONDS: the window is closed after SECONDS in the base (test runs of the quit path).
        if (OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--base-close=", StringComparison.Ordinal)) is { } close &&
            double.TryParse(close["--base-close=".Length..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var closeAt))
            _closeTick = (int)(closeAt * SimWorld.TicksPerSecond);
    }

    private void ExitHome() => _baseView.Stepped -= OnHomeStepped;

    /// <summary>
    /// Closing the window in the base on its own keeps the base for "Fortsetzen", as leaving it through the pause menu does
    /// (<see cref="KeepBaseForLater"/>; only where campaign saves are written, so never under --no-save without
    /// --campaign-dir). Godot quits right after this notification.
    /// </summary>
    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest && Link != null && !HasMission && CampaignStore.IsWritable)
            KeepBaseForLater();
    }

    /// <summary>The end of each base tick: the link (the base script's clock, the transporter's credits, launches).</summary>
    private void OnHomeStepped(bool headless)
    {
        Link.Tick();
        if (!headless)
            ReportTransport(BaseWorld.Events, aboutBase: true);
    }

    /// <summary>Each frame of the base alone: the base script's verdict on the campaign, and the debug autostart.</summary>
    private void ProcessHome()
    {
        if (_leaving || Persistence.GameSession.FastForwarding || Persistence.GameSession.Current is { IsReplay: true })
            return;
        if (!_baseEnded && Link.BaseCodes.LastOrDefault() is var code and >= 4)
            EndCampaignHere(code);
        else if (!_baseEnded && _forcedEnd is { } forced && Link.Ticks >= forced.Tick)
        {
            GD.Print($"Campaign worlds: --base-end ends the campaign with code {forced.Code}.");
            EndCampaignHere(forced.Code);
        }
        if (_closeTick >= 0 && Link.Ticks >= _closeTick)
        {
            _closeTick = -1;
            GD.Print($"Campaign worlds: --base-close closes the window at base tick {BaseWorld.Tick} ({Link.Ticks} ticks in this game).");
            GetTree().Root.PropagateNotification((int)NotificationWMCloseRequest);
            GetTree().Quit();
            return;
        }

        if (_autostartTick >= 0 && Link.Ticks >= _autostartTick && Home?.Runtime?.State is { } state)
        {
            _autostartTick = -1;
            var mission = state.AvailableMissions.FirstOrDefault(m => _autostartLevel != null && m.Level.Equals(_autostartLevel, StringComparison.OrdinalIgnoreCase))
                          ?? state.AvailableMissions.FirstOrDefault();
            GD.Print($"Campaign worlds: --base-autostart starts {mission?.Level ?? "nothing (no mission available)"}.");
            if (mission != null)
                StartMission(mission.Number);
        }
    }

    /// <summary>Whether a mission can be started from here now (the base alone, live, the campaign's choice open).</summary>
    public bool CanStartMission => !HasMission && !_leaving && !_baseEnded && Home?.Runtime?.State is { ChooseMissionEnabled: true, HasEnded: false } &&
                                   Persistence.GameSession.Current is not { IsReplay: true } and not { IsLoading: true };

    /// <summary>
    /// The globe's "Mission starten" in the base: the base as it is now goes along (it continues next to the mission
    /// from exactly this state), the campaign script starts the mission (its chapter video first), and the mission loads
    /// beside the base. Returns false when no mission can be started here.
    /// </summary>
    public bool StartMission(int number)
    {
        if (!CanStartMission || Home is not { } home)
            return false;
        CampaignLaunchContext context;
        try
        {
            context = CampaignSession.StartMissionFromBase(home, number, Link.CaptureBase(), Link.Ticks, LocalResearch());
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or FileNotFoundException)
        {
            GD.PushWarning($"Campaign worlds: mission {number} cannot be started from the base: {e.Message}");
            return false;
        }

        _leaving = true;
        GD.Print($"Campaign worlds: {BaseName} goes on next to {context.LevelId} (base ran {Link.Ticks} ticks on its own).");
        var tree = GetTree();
        CutsceneSequence.Play(this, context.VideosBefore, () => GameLaunch.Start(tree, context.Launch), pauseGame: true);
        return true;
    }

    /// <summary>
    /// Leaving the running base for the menu or quitting: the campaign keeps the base as it is now, so "Fortsetzen" on the
    /// campaign page goes on from here (only a live game; next to a mission the state from before the mission stays).
    /// </summary>
    public void KeepBaseForLater()
    {
        if (HasMission || _leaving || _baseEnded || Home is not { } home || Persistence.GameSession.Current is { IsReplay: true } or { IsLoading: true })
            return;
        _leaving = true;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        CampaignSession.CommitBase(home, Link.CaptureBase(), Link.Ticks, LocalResearch());
        GD.Print($"Campaign worlds: {BaseName} kept for later at base tick {BaseWorld.Tick} ({Link.Ticks} ticks in this game; captured and saved in {clock.ElapsedMilliseconds} ms).");
    }

    /// <summary>The base script decided the campaign here: it ends at once (as in the original), with its end screen.</summary>
    private void EndCampaignHere(int code)
    {
        _baseEnded = true;
        if (Home is not { } home || CampaignSession.EndInBase(home, code, Link.CaptureBase(), Link.Ticks, LocalResearch()) is not { } report)
            return;
        GD.Print($"Campaign worlds: the home base ended the campaign (code {code}): {report.Ending}.");
        _hudLayer.GetNodeOrNull<MissionPanel>("MissionPanel")?.SkipBriefings(); // an open briefing would show through
        var info = new DebriefingInfo
        {
            Won = report.Ending == CampaignEnding.Won, LevelId = home.LevelId, Reason = home.Runtime!.State.EndReason ?? "", Context = home, Report = report,
            Ticks = Link.Ticks, BaseEnding = true,
        };
        _host.AddChild(new DebriefingScreen { Name = "Debriefing", Info = info });
    }

    /// <summary>The local player's research in the base by original names (carried into the campaign).</summary>
    private List<string> LocalResearch() =>
        BaseWorld.Player(LocalPlayer).Research.Completed.Order()
            .Select(id => BaseWorld.ResearchCatalog.TryGetValue(id, out var def) && !def.Gate ? def.Name : null).OfType<string>().ToList();

    /// <summary>The switch without a mission: a hint where missions are chosen.</summary>
    private void NoMissionHint()
    {
        ShownHud?.Toast(UiText.L("Kein Einsatz läuft: Ein Einsatzgebiet wird auf dem Globus gewählt (Klick auf die Erde)."), HudStyle.Warn);
        _bar?.Refresh();
    }
}
