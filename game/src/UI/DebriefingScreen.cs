using Earth2150.Campaigns;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Menu;
using Earth2150.Mission;
using Earth2150.Mission.Campaigns;
using Godot;

namespace Earth2150.UI;

/// <summary>What the debriefing shows (filled by <see cref="World.MissionBridge"/> when the mission ends).</summary>
public sealed class DebriefingInfo
{
    public required bool Won { get; init; }
    public required string LevelId { get; init; }
    public string Reason { get; init; } = "";
    public IReadOnlyList<MissionGoal> Goals { get; init; } = [];
    public MissionStatistics? Statistics { get; init; }
    public long Ticks { get; init; }
    public long MoneySentToBase { get; init; }
    /// <summary>Started from the campaign page (campaign mission or free play); null for direct starts.</summary>
    public CampaignLaunchContext? Context { get; init; }
    /// <summary>The mission result for the campaign (a defeat is only committed when the player accepts it).</summary>
    public CampaignMissionOutcome? Outcome { get; init; }
    /// <summary>What the result changed in the campaign, once committed.</summary>
    public CampaignMissionReport? Report { get; set; }
    /// <summary>The home base's script ended the campaign while the base ran on its own (no mission was played).</summary>
    public bool BaseEnding { get; init; }
}

/// <summary>
/// End-of-mission screen: outcome, goals, statistics (the original's labels: units built/lost/destroyed, buildings,
/// research, credits sent to base, the score; „Statistik …“ opens the original's statistics window with every player and
/// all its tabs, <see cref="StatisticsScreen"/>), and for campaign missions what changed in the campaign (newly available missions,
/// chapter, evacuation progress, the end of the campaign). Actions: back to the home base (as in the original: "Nach
/// einer erfolgreichen Mission wird man immer zur Hauptbasis zurückbeordert"; the next mission is chosen on its globe),
/// retry or accept a defeat, watch the outro, or (free play) restart / keep playing / main menu. Also the end of a
/// campaign that the home base decided between missions (<see cref="DebriefingInfo.BaseEnding"/>). Pauses the game
/// while open (not under --capture).
/// Debug: <c>--debrief-auto=base|campaign|retry|accept|outro|menu|restart|continue[@FRAMES]</c> presses that action
/// after FRAMES frames (default 30), for hidden test runs (<c>next</c> is <c>base</c>).
/// </summary>
public partial class DebriefingScreen : CanvasLayer
{
    public DebriefingInfo Info { get; init; } = null!;

    private Control? _root;
    private bool _wasPaused;
    private bool _busy;
    private int _frames;
    private string? _autoAction;
    private int _autoFrame = 30;
    private readonly Dictionary<string, Action> _actions = new(StringComparer.OrdinalIgnoreCase);

    private ParFaction? Faction => Info.Context?.Faction ?? LevelCatalog.Find(Info.LevelId)?.CampaignFaction;
    private Color Accent => Faction is { } f ? MenuStyle.FactionAccent(f) : MenuStyle.Neutral;

    public override void _Ready()
    {
        Layer = 55;
        ProcessMode = ProcessModeEnum.Always;
        _wasPaused = GetTree().Paused;
        // Hidden test runs keep the tree running: their frame-counted screenshot (Main --capture) must still happen.
        if (!RunFlags.Capture)
            GetTree().Paused = true;
        if (OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--debrief-auto=", StringComparison.Ordinal)) is { } auto)
        {
            var value = auto["--debrief-auto=".Length..];
            var at = value.IndexOf('@');
            _autoAction = at < 0 ? value : value[..at];
            if (at >= 0 && int.TryParse(value[(at + 1)..], out var frames))
                _autoFrame = frames;
        }

        Build();
        GD.Print($"Debriefing: {Info.LevelId} {(Info.Won ? "won" : "lost")} ({Info.Reason})" +
                 (Info.Report is { } r ? $"; unlocked {string.Join(", ", r.Unlocked.Select(m => m.Level))}; campaign {r.Ending}" : ""));
    }

    public override void _Process(double delta)
    {
        _frames++;
        if (_autoAction != null && _frames == _autoFrame)
        {
            if (_actions.TryGetValue(_autoAction, out var action))
            {
                GD.Print($"Debriefing: auto action '{_autoAction}'");
                action();
            }
            else
            {
                GD.PushWarning($"Debriefing: no action '{_autoAction}' here (available: {string.Join(", ", _actions.Keys)})");
            }
        }
    }

    // ------------------------------------------------------------------------------------------- layout

    private void Build()
    {
        _root?.QueueFree();
        _actions.Clear();
        MenuStyle.UpdateScale(GetViewport().GetVisibleRect().Size);
        var accent = Accent;
        _root = new Control { Name = "DebriefingRoot", Theme = MenuStyle.CreateTheme(accent) };
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        var shade = new ColorRect { Color = new Color(0.01f, 0.015f, 0.02f, 0.78f), MouseFilter = Control.MouseFilterEnum.Stop };
        shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(shade);

        var center = new CenterContainer();
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(center);
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", MenuStyle.Panel(accent, 36));
        center.AddChild(panel);
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(MenuStyle.Px(1120), 0) };
        column.AddThemeConstantOverride("separation", MenuStyle.Px(8));
        panel.AddChild(column);

        var map = LevelCatalog.Find(Info.LevelId);
        var report = Info.Report;
        var state = Info.Context?.Runtime?.State;
        var won = Info.Won;
        var kicker = new List<string>();
        if (Faction is { } faction)
            kicker.Add(MenuStyle.CampaignName(faction).ToUpperInvariant());
        if (Info.Context?.Mission?.Mission is { } cm)
            kicker.Add(cm.IsBase ? UiText.L("HAUPTBASIS") : UiText.F("KAPITEL {0}", cm.Chapter));
        if (map?.Code is { Length: > 0 } code)
            kicker.Add(UiText.F("MISSION {0}", code));
        if (Info.Context?.IsFreePlay == true)
            kicker.Add(UiText.L("FREIES SPIEL"));
        column.AddChild(MenuWidgets.Text(string.Join("  ·  ", kicker), 13, accent, MenuStyle.Tracked(600, 3f)));
        var title = Info.BaseEnding ? won ? UiText.L("KAMPAGNE ABGESCHLOSSEN") : UiText.L("KAMPAGNE GESCHEITERT")
            : won ? UiText.L("MISSION ERFÜLLT") : UiText.L("MISSION GESCHEITERT");
        column.AddChild(MenuWidgets.Text(title, 52, won ? MenuStyle.Good : MenuStyle.Bad, MenuStyle.Tracked(400, 6f)));
        var subtitle = map?.Name ?? Info.LevelId;
        if (Info.Context?.Mission?.Mission is { Attempts: > 1 } attempts)
            subtitle += UiText.F("   ·   Versuch {0}", attempts.Attempts);
        column.AddChild(MenuWidgets.Text(subtitle, 22, MenuStyle.Text, MenuStyle.Light));
        column.AddChild(MenuWidgets.Spacer(14));

        var body = new HBoxContainer();
        body.AddThemeConstantOverride("separation", MenuStyle.Px(44));
        column.AddChild(body);
        var left = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        left.AddThemeConstantOverride("separation", MenuStyle.Px(6));
        body.AddChild(left);
        var right = new VBoxContainer { CustomMinimumSize = new Vector2(MenuStyle.Px(400), 0) };
        right.AddThemeConstantOverride("separation", MenuStyle.Px(4));
        body.AddChild(right);

        // Goals (the base deciding the campaign between missions has none of its own).
        if (!Info.BaseEnding)
        {
            left.AddChild(MenuWidgets.Section(MenuText.T("translateDialogGoals", "Ziele"), accent));
            var goals = Info.Goals.Where(g => g.Enabled).ToList();
            if (goals.Count == 0)
                left.AddChild(MenuWidgets.Text(UiText.L("Keine Missionsziele."), 15, MenuStyle.TextDim));
            foreach (var goal in goals)
                left.AddChild(GoalLine(goal));
            left.AddChild(MenuWidgets.Spacer(10));
        }

        // Campaign consequences.
        if ((Info.Context?.IsCampaignMission == true || Info.BaseEnding) && state != null)
        {
            left.AddChild(MenuWidgets.Section(UiText.L("Kampagne"), accent));
            AddCampaignLines(left, state, report, accent);
        }

        if (Info.BaseEnding && state != null)
        {
            right.AddChild(MenuWidgets.Section(MenuText.T("translateStatisticsTabSummary", "Statistik"), accent));
            right.AddChild(StatRow(UiText.L("Kampagnenzeit"), FormatTime(state.CampaignTicks)));
            right.AddChild(StatRow(UiText.L("Einsätze erfüllt"), state.Missions.Count(m => !m.IsBase && m.State == CampaignMissionResult.Accomplished)));
            column.AddChild(MenuWidgets.Spacer(18));
            var endFooter = new HBoxContainer();
            endFooter.AddThemeConstantOverride("separation", MenuStyle.Px(12));
            column.AddChild(endFooter);
            AddButtons(endFooter, accent);
            return;
        }

        // Statistics.
        right.AddChild(MenuWidgets.Section(MenuText.T("translateStatisticsTabSummary", "Statistik"), accent));
        var stats = Info.Statistics;
        right.AddChild(StatRow(UiText.L("Einsatzdauer"), FormatTime(Info.Ticks)));
        right.AddChild(StatRow(MenuText.T("translateStatisticsUnitsBuild", "Gebaute Einheiten"), stats?.UnitsBuilt));
        right.AddChild(StatRow(MenuText.T("translateStatisticsUnitsLost", "Verlorene Einheiten"), stats?.UnitsLost));
        right.AddChild(StatRow(MenuText.T("translateStatisticsUnitsDestroyed", "Zerstörte Einheiten"), stats?.EnemyUnitsDestroyed));
        right.AddChild(StatRow(UiText.L("Gebäude errichtet"), stats?.BuildingsBuilt));
        right.AddChild(StatRow(UiText.L("Gebäude verloren"), stats?.BuildingsLost));
        right.AddChild(StatRow(MenuText.T("translateStatisticsTabBuildings", "Gebäude zerstört"), stats?.EnemyBuildingsDestroyed));
        right.AddChild(StatRow(MenuText.T("translateStatisticsResearches", "Forschungen"), stats?.Researches));
        right.AddChild(StatRow(MenuText.T("translateStatisticsMoneySentToBase", "Credits zur Basis"), $"{MenuText.Number((int)Math.Min(int.MaxValue, Info.MoneySentToBase))} CR"));
        right.AddChild(StatRow(MenuText.T("translateStatisticsTotalScore", "Punkte gesamt"), stats?.Score));
        if (stats != null)
        {
            // The original's statistics window with every player of the mission (StatisticsScreen); --debrief-auto=stats.
            _actions["stats"] = ShowStatistics;
            right.AddChild(MenuWidgets.Spacer(8));
            var all = MenuWidgets.Button(UiText.L("Statistik …"), ShowStatistics, minWidth: 220);
            all.Name = "StatisticsButton";
            all.SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd;
            right.AddChild(all);
        }

        column.AddChild(MenuWidgets.Spacer(18));
        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", MenuStyle.Px(12));
        column.AddChild(footer);
        AddButtons(footer, accent);
    }

    private void AddCampaignLines(VBoxContainer box, CampaignState state, CampaignMissionReport? report, Color accent)
    {
        if (report == null)
        {
            var hint = MenuWidgets.Text(UiText.L("Wiederholen Sie die Mission, oder akzeptieren Sie die Niederlage: Die Kampagne geht dann ohne diesen Erfolg weiter."), 15, MenuStyle.TextDim);
            hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            box.AddChild(hint);
        }
        else if (report.Ending != CampaignEnding.None)
        {
            var wonCampaign = report.Ending == CampaignEnding.Won;
            if (!Info.BaseEnding) // the title says it already
                box.AddChild(MenuWidgets.Text(wonCampaign ? UiText.L("KAMPAGNE ABGESCHLOSSEN") : UiText.L("KAMPAGNE GESCHEITERT"), 24,
                    wonCampaign ? MenuStyle.Good : MenuStyle.Bad, MenuStyle.Tracked(500, 3f)));
            if (state.EndReason is { Length: > 0 } reason)
                box.AddChild(MenuWidgets.Text(EndingText(reason), 15, MenuStyle.TextDim));
        }
        else
        {
            var unlocked = report.Unlocked.Select(MissionLabel).ToList();
            box.AddChild(MenuWidgets.Text(unlocked.Count > 0 ? UiText.L("Neue Einsatzgebiete:") : UiText.L("Keine neuen Einsatzgebiete."), 15, MenuStyle.TextDim));
            foreach (var label in unlocked)
            {
                var line = new HBoxContainer();
                line.AddThemeConstantOverride("separation", MenuStyle.Px(10));
                line.AddChild(new ColorRect { Color = accent, CustomMinimumSize = MenuStyle.Px(6, 6), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter });
                line.AddChild(MenuWidgets.Text(label, 16, MenuStyle.Text, MenuStyle.Medium));
                box.AddChild(line);
            }

            var chapterNow = state.CurrentChapter;
            if (Info.Context?.Mission?.Mission is { Chapter: > 0 } played && chapterNow > played.Chapter)
                box.AddChild(MenuWidgets.Text(UiText.F("Kapitel {0} beginnt.", chapterNow), 16, accent, MenuStyle.Medium));
            // As in the original: back to the main base, where the globe offers the next mission.
            var next = MenuWidgets.Text(UiText.L("Zurück in der Hauptbasis wählen Sie das nächste Einsatzgebiet auf dem Globus."), 14, MenuStyle.TextDim);
            next.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            box.AddChild(next);
        }

        if (state.HomeBase is { EvacuationTarget: > 0 } home && Faction is { } faction)
        {
            box.AddChild(MenuWidgets.Spacer(6));
            box.AddChild(EvacuationBar(MenuStyle.CampaignName(faction), state.MoneySentToOrbit, home.EvacuationTarget, accent));
        }
    }

    private void AddButtons(HBoxContainer footer, Color accent)
    {
        var context = Info.Context;
        var report = Info.Report;
        var tree = GetTree();
        void Secondary(string key, string text, Action action)
        {
            _actions[key] = action;
            footer.AddChild(MenuWidgets.Button(text, () => Run(action), minWidth: 190));
        }

        Button? Primary(string key, string text, Action action)
        {
            _actions[key] = action;
            var button = MenuWidgets.Button(text, () => Run(action), accent, primary: true, minWidth: 300);
            footer.AddChild(button);
            return button;
        }

        Button? focus = null;
        if ((context is { IsCampaignMission: true } || Info.BaseEnding) && report != null)
        {
            Secondary("menu", UiText.L("Hauptmenü"), () =>
            {
                KeepBase();
                ToMainMenu(tree);
            });
            footer.AddChild(MenuWidgets.Expander());
            if (report.Ending != CampaignEnding.None)
            {
                Secondary("campaign", UiText.L("Zur Kampagne"), ToCampaign);
                if (report.EndVideo is { } outro)
                    focus = Primary("outro", UiText.L("Schlussvideo ansehen"), () => CutsceneSequence.Play(this, [outro], ToCampaign, pauseGame: true));
            }
            else
            {
                // Back to the main base, which ran on during the mission; its globe offers the next mission.
                focus = Primary("base", UiText.L("Zur Hauptbasis"), ToBase);
                _actions["next"] = ToBase;
            }
        }
        else if (context is { IsCampaignMission: true } && !Info.Won && Info.Outcome != null)
        {
            Secondary("menu", UiText.L("Hauptmenü"), () => ToMainMenu(tree));
            footer.AddChild(MenuWidgets.Expander());
            Secondary("accept", UiText.L("Niederlage akzeptieren"), Accept);
            focus = Primary("retry", MenuText.T("translateRestartMissionMessage", "Mission wiederholen?").TrimEnd('?'), Retry);
        }
        else
        {
            if (context != null)
                Secondary("campaign", UiText.L("Zur Kampagne"), ToCampaign);
            else
                Secondary("menu", UiText.L("Hauptmenü"), () => ToMainMenu(tree));
            footer.AddChild(MenuWidgets.Expander());
            Secondary("continue", UiText.L("Weiterspielen"), Close);
            if (GameLaunch.Current != null)
                focus = Primary("restart", MenuText.T("translateMenuGameRestart", "Neustart"), () => GameLaunch.Restart(tree));
        }

        focus?.CallDeferred(Control.MethodName.GrabFocus);
    }

    // ------------------------------------------------------------------------------------------- actions

    private void Run(Action action)
    {
        if (_busy)
            return;
        MenuSounds.Click();
        action();
    }

    private static void ToMainMenu(SceneTree tree)
    {
        CampaignSession.ReturnToMainMenu();
        GameLaunch.ReturnToMenu(tree);
    }

    private void ToCampaign()
    {
        _busy = true;
        KeepBase();
        if (Faction is { } faction)
            CampaignSession.ReturnToCampaignPage(faction);
        GameLaunch.ReturnToMenu(GetTree());
    }

    /// <summary>
    /// Back to the home base, which goes on from where it is now (it ran on behind the debriefing; the mission area is
    /// left behind with what was still in it). After a won mission the base saves "Missions-Ende" as the original did.
    /// </summary>
    private void ToBase()
    {
        if (_busy)
            return;
        _busy = true;
        KeepBase();
        var context = CampaignSession.EnterBase(Info.Context!.Faction, Info.Context.Difficulty, Info.Won ? Info.Context.Mission?.Mission : null);
        CutsceneSequence.Play(this, context.VideosBefore, () => GameLaunch.Start(GetTree(), context.Launch), pauseGame: true);
    }

    private void Retry()
    {
        _busy = true;
        var context = CampaignSession.Retry(Info.Context!);
        CutsceneSequence.Play(this, context.VideosBefore, () => GameLaunch.Start(GetTree(), context.Launch), pauseGame: true);
    }

    /// <summary>Commits the defeat to the campaign and shows what it changed.</summary>
    private void Accept()
    {
        Info.Report = CampaignSession.Complete(Info.Context!, Info.Outcome!);
        KeepBase();
        GD.Print($"Debriefing: defeat accepted; campaign {Info.Report.Ending}, available {string.Join(", ", Info.Context!.Runtime!.State.AvailableMissions.Select(m => m.Level))}");
        Build();
    }

    private void Close()
    {
        GetTree().Paused = _wasPaused;
        QueueFree();
    }

    /// <summary>The original's statistics window over the debriefing: every player of the mission, all five tabs.</summary>
    private void ShowStatistics()
    {
        if (Info.Statistics is not { } stats || GetNodeOrNull("Statistics") != null)
            return;
        StatisticsScreen.Open(this, new StatisticsInfo
        {
            World = stats.World, LocalPlayer = stats.Player, LevelId = Info.LevelId, Ticks = Info.Ticks, Overlay = true, Faction = Faction,
            Kicker = Faction is { } faction ? MenuStyle.CampaignName(faction) : "",
        });
    }

    /// <summary>
    /// The home base ran on behind the debriefing (the seconds before it appeared, and the debriefing itself while the
    /// game runs): when the player leaves it, or closes the game here, the campaign takes the base as it is now
    /// (CampaignSession.KeepBaseAfterMission; only once the mission's result is in the campaign).
    /// </summary>
    private void KeepBase()
    {
        if (Info.Context is not { IsCampaignMission: true, Report: not null } context || CampaignWorlds.Current is not { HasMission: true } worlds)
            return;
        if (CampaignSession.KeepBaseAfterMission(context, worlds.Link.CaptureBase(Info.Won)))
            GD.Print($"Debriefing: the home base goes on from now (base tick {worlds.BaseWorld.Tick}, {worlds.Link.Ticks} ticks after the mission began).");
    }

    /// <summary>Closing the window here keeps the base as leaving the debriefing does (never under --no-save).</summary>
    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest && CampaignStore.IsWritable)
            KeepBase();
    }

    // ------------------------------------------------------------------------------------------- widgets

    private static Control GoalLine(MissionGoal goal)
    {
        var (mark, color) = goal.State switch
        {
            GoalState.Achieved => ("✔", MenuStyle.Good),
            GoalState.Failed => ("✘", MenuStyle.Bad),
            _ => ("•", MenuStyle.TextDim),
        };
        var line = new HBoxContainer();
        line.AddThemeConstantOverride("separation", MenuStyle.Px(10));
        var markLabel = MenuWidgets.Text(mark, 16, color, MenuStyle.Bold);
        markLabel.CustomMinimumSize = new Vector2(MenuStyle.Px(18), 0);
        line.AddChild(markLabel);
        var text = MenuWidgets.Text(MissionPanel.GoalText(goal), 16, goal.State == GoalState.NotAchieved ? MenuStyle.TextDim : MenuStyle.Text);
        text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        text.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        line.AddChild(text);
        return line;
    }

    private static Control StatRow(string label, int? value) => StatRow(label, value is { } v ? MenuText.Number(v) : "–");

    private static Control StatRow(string label, string value)
    {
        var row = new HBoxContainer();
        var name = MenuWidgets.Text(label, 15, MenuStyle.TextDim);
        name.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        row.AddChild(name);
        row.AddChild(MenuWidgets.Text(value, 16, MenuStyle.Text, MenuStyle.Medium, HorizontalAlignment.Right));
        return row;
    }

    /// <summary>"Project MARS   [■■■■□□□□]   210.000 / 1.000.000 CR".</summary>
    public static Control EvacuationBar(string title, long sent, long target, Color accent)
    {
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", MenuStyle.Px(4));
        var head = new HBoxContainer();
        var name = MenuWidgets.Text(UiText.F("{0}: Evakuierung", title), 14, MenuStyle.TextDim);
        name.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        head.AddChild(name);
        var fraction = target > 0 ? Math.Clamp((double)sent / target, 0, 1) : 0;
        head.AddChild(MenuWidgets.Text(UiText.F("{0} / {1} CR  ({2:0} %)", MenuText.Number((int)Math.Min(sent, int.MaxValue)), MenuText.Number((int)Math.Min(target, int.MaxValue)), fraction * 100), 14, MenuStyle.Text));
        box.AddChild(head);
        var track = new Panel { CustomMinimumSize = new Vector2(0, MenuStyle.Px(8)) };
        track.AddThemeStyleboxOverride("panel", MenuStyle.Box(new Color(0.05f, 0.06f, 0.07f, 0.9f), MenuStyle.Line, 1, 2, 0));
        var fill = new ColorRect { Color = accent, AnchorRight = (float)fraction, AnchorBottom = 1, MouseFilter = Control.MouseFilterEnum.Ignore };
        track.AddChild(fill);
        box.AddChild(track);
        return box;
    }

    private static string MissionLabel(CampaignMissionState mission)
    {
        var map = LevelCatalog.Find(mission.Level);
        if (mission.IsBase)
            return UiText.F("Hauptbasis: {0}", map?.Name ?? mission.Level);
        return map is { Code.Length: > 0 } ? $"{map.Code}  {map.Name}" : map?.Name ?? mission.Level;
    }

    private static string EndingText(string reason) => reason switch
    {
        "evacuation target reached" => UiText.L("Die Evakuierung ist finanziert."),
        "final chapter accomplished" => UiText.L("Das letzte Kapitel ist geschafft."),
        "evacuation deadline passed" => UiText.L("Die Frist für die Evakuierung ist abgelaufen."),
        "no mission left" => UiText.L("Es gibt keine Einsatzgebiete mehr, und die Evakuierung ist nicht gesichert."),
        _ => reason,
    };

    private static string FormatTime(long ticks)
    {
        var seconds = ticks / Simulation.SimWorld.TicksPerSecond;
        return seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";
    }
}
