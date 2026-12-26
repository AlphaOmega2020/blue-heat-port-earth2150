using Earth2150.Campaigns;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Menu;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "topbar" (issue #104; start with <c>--resolution WxH</c> before "--" and <c>--level=_Skirmish8 --player=N
/// --ai=off --topbar-size=WxH</c> after it, one run per window size; also with <c>--clock=off</c>): pause and game speed by
/// the bar's buttons in both mouse schemes without an order or a change of the selection, every step from 25 to 250 %, the
/// buttons keep their places; the line under the bar for each cause of a pause and with a speed message; at 75, 100 and
/// 150 % interface size the bar and its line end above the designer, the research window and the tray and left of the
/// compass, and the level's name and the help stand clear of them; the state survives a new window size and a held view.
/// "topbar-campaign" (started like "loadalerts-campaign") checks the home base's bar and the switch between the worlds
/// while paused; "topbar-net" is one side of a network game. Screenshots: topbar_*.
/// </summary>
public partial class QaDriver
{
    private static readonly float[] TopBarScales = [0.75f, 1f, 1.5f];

    private CampaignWorlds? TopBarWorlds => GetTree().CurrentScene?.GetNodeOrNull<CampaignWorlds>("CampaignWorlds");

    /// <summary>The bar of the world shown (the driver's own HUD field stays the mission's).</summary>
    private ResourceBar? ShownTopBar =>
        ((TopBarWorlds?.ShownHud ?? _hud).GetParent())?.GetNodeOrNull<ResourceBar>(ResourceBar.NodeName);

    private static string OrdersHint => UiText.L("Befehle werden beim Fortsetzen ausgeführt");
    private static string PauseWord => MenuText.T("translatePauseMode", "Pause").ToUpperInvariant();
    private static string DesignerOption => MenuText.T("translateOptionsPauseInConstructionDialog", "Pause im Konstruktionsfenster");
    private static string ResearchOption => MenuText.T("translateOptionsPauseInResearchDialog", "Pause im Forschungsfenster");

    private async Task TopBarScenario()
    {
        if (!await RequireGame())
            return;
        var wanted = OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--topbar-size=", StringComparison.Ordinal))?["--topbar-size=".Length..];
        // Windows gives no window larger than the screen: the picture is then drawn at the wanted size in a smaller one. The
        // compass keeps the size it got at the start (#225).
        if (wanted?.Split('x') is [var w, var h] && new Vector2I(int.Parse(w), int.Parse(h)) is var asked && GetWindow().Size != asked)
        {
            GD.Print($"QA NOTE topbar: the window is {GetWindow().Size}, drawn at {asked}");
            (GetWindow().ContentScaleMode, GetWindow().ContentScaleAspect, GetWindow().ContentScaleSize) = (Window.ContentScaleModeEnum.Viewport, Window.ContentScaleAspectEnum.Keep, asked);
            await Frames(6);
        }

        var size = GetViewport().GetVisibleRect().Size;
        Check("the picture has the size of this run", wanted == null || wanted == $"{size.X:0}x{size.Y:0}", $"wanted {wanted}, got {size}");
        if (GameClock.Current is not { Available: true } clock || ShownTopBar is not { } bar)
        {
            Check("game clock and top bar", false);
            return;
        }

        // The game's own settings decide what the checks below switch.
        var (scale, designer, research, messages, scheme) =
            (GameSettings.UiScale, GameSettings.PauseInDesigner, GameSettings.PauseInResearch, GameSettings.ShowSpeedMessages, GameSettings.MouseScheme);
        (GameSettings.PauseInDesigner, GameSettings.PauseInResearch, GameSettings.ShowSpeedMessages) = (false, false, true);
        try
        {
            var squad = SpawnSquad(2, 0);
            var centre = _world.Units.FirstOrDefault(u => u.Owner == _player && HudCatalog.IsResearchCenter(u))
                         ?? SpawnFinishedOf(StructureRole.ResearchCenter, Constructor()?.Position.Cell ?? Home().Cell);
            Check("a squad and a research centre", squad.Count == 2 && centre != null, $"{squad.Count}, {centre?.TypeId}");
            if (squad.Count == 0 || centre == null)
                return;
            foreach (var s in TopBarScales)
            {
                await SetUiScale(s);
                await TopBarButtons(clock, bar, squad, s);
                await TopBarWindows(clock, bar, centre, s);
            }

            await SetUiScale(1.5f);
            await TopBarLanguages(clock, bar);
            await SetUiScale(1f);
            await TopBarReasons(clock, bar, centre);
            await TopBarKeepsState(clock, bar);
        }
        finally
        {
            (GameSettings.PauseInDesigner, GameSettings.PauseInResearch, GameSettings.ShowSpeedMessages, GameSettings.MouseScheme) = (designer, research, messages, scheme);
            await SetUiScale(scale);
        }
    }

    /// <summary>An interface size as the options set it; the HUD takes it with its next build, which a key binding brings about.</summary>
    private async Task SetUiScale(float scale)
    {
        GameSettings.UiScale = scale;
        InputBindings.NotifyChanged();
        await Frames(4);
    }

    /// <summary>Waits until the message about a speed change is gone.</summary>
    private async Task NoMessage(ResourceBar bar, GameClock clock)
    {
        await RealSeconds(GameClock.MessageSeconds + 0.2);
        await Frames(2);
        if (!clock.Paused)
            Check("the speed message goes after its time", bar.ShownLine.Length == 0, bar.ShownLine);
    }

    private async Task TopBarButtons(GameClock clock, ResourceBar bar, List<int> squad, float scale)
    {
        var at = $"at {scale * 100:0} %";
        GameSettings.MouseScheme = scale == 1f ? MouseScheme.Original : MouseScheme.Modern;
        await Frames(4); // a new scheme rebuilds the HUD
        var time = bar.GameTime;
        Check($"the bar shows the buttons and 100 % {at}", time.IsVisibleInTree() && time.PercentButton.Text == UiText.F("{0} %", 100) && !time.PauseButton.ButtonPressed, time.PercentButton.Text);
        CheckTopBarPlaces($"running {at}", bar);

        // Pause: the button is lit, the line has the reason, the hint and the key; nothing reaches the field below.
        _selection.Select(squad);
        await Frames(2);
        _orders.Clear();
        await ClickControl(time.PauseButton);
        var key = UiText.F("Befehle werden beim Fortsetzen ausgeführt · {0}: weiter", InputBindings.Label(KeyActions.Pause));
        Check($"a click on pause pauses {at}", clock.Paused && _view.TimeScale == 0 && time.PauseButton.ButtonPressed);
        Check($"the line says so, with the key to continue {at}", bar.ShownLine.StartsWith(PauseWord, StringComparison.Ordinal) && bar.ShownLine.EndsWith(key, StringComparison.Ordinal), bar.ShownLine);
        CheckTopBarPlaces($"paused {at}", bar);
        await Shot($"paused_{scale * 100:0}");
        var places = (time.PauseButton.GetGlobalRect(), time.FasterButton.GetGlobalRect());

        // A click on the bar beside the buttons stays there too.
        await Click(bar.BarRect.Position + new Vector2(HudStyle.Pxf(6), bar.BarRect.Size.Y / 2));
        await ClickControl(time.PauseButton);
        Check($"another click goes on {at}", !clock.Paused && !time.PauseButton.ButtonPressed && bar.ShownLine.Length == 0, bar.ShownLine);

        // Every step: down to 25 %, up to 250 %, and back by a click on the percentage.
        var shown = new List<string>();
        var kept = true;
        async Task Press(Button button)
        {
            await ClickControl(button);
            shown.Add(time.PercentButton.Text);
            kept &= (time.PauseButton.GetGlobalRect(), time.FasterButton.GetGlobalRect()) == places && Math.Abs(_view.TimeScale - clock.Speed.Percent / 100.0) < 1e-9;
        }

        for (var i = 0; i < 3; i++)
            await Press(time.SlowerButton);
        Check($"at 25 % slower is off {at}", clock.Speed.Rate == GameSpeed.MinRate && time.SlowerButton.Disabled && !time.FasterButton.Disabled, $"{clock.Speed.Rate}");
        for (var i = 0; i < 9; i++)
            await Press(time.FasterButton);
        Check($"at 250 % faster is off {at}", clock.Speed.Rate == GameSpeed.MaxRate && time.FasterButton.Disabled && !time.SlowerButton.Disabled, $"{clock.Speed.Rate}");
        var steps = new[] { 75, 50, 25, 50, 75, 100, 125, 150, 175, 200, 225, 250 }.Select(p => UiText.F("{0} %", p));
        Check($"every step shows its percentage {at}", shown.SequenceEqual(steps), string.Join(", ", shown));
        Check($"the buttons keep their places, the game runs at the speed shown {at}", kept);
        Check($"the message about the speed is in the line, not in the toasts {at}",
            bar.ShownLine == UiText.F("{0} ({1} %)", MenuText.T("translateMessageSpeedUp", "Spiel schneller"), 250) && !ToastTexts().Any(t => t.Contains("250", StringComparison.Ordinal)),
            $"{bar.ShownLine} / {string.Join(" | ", ToastTexts())}");
        CheckTopBarPlaces($"with a speed message {at}", bar);
        await ClickControl(time.PercentButton);
        Check($"a click on the percentage sets 100 % {at}", clock.Speed.Rate == GameSpeed.DefaultRate && time.PercentButton.Text == UiText.F("{0} %", 100), time.PercentButton.Text);
        Check($"the clicks gave no order and kept the selection ({GameSettings.MouseScheme}) {at}", _orders.Count == 0 && _selection.SelectedIds.Order().SequenceEqual(squad.Order()),
            $"{OrderNames()}, {Ids()}");
        await NoMessage(bar, clock);
    }

    /// <summary>Bar and line on the screen: heights, the compass, the level's name, the help, and every part inside the bar.</summary>
    private void CheckTopBarPlaces(string when, ResourceBar bar)
    {
        var scene = GetTree().CurrentScene;
        var edge = HudStyle.TopEdge;
        var panel = bar.GetNode<Control>("Bar").GetGlobalRect();
        var line = bar.GetNode<Control>("Line");
        var lineRect = line.Visible ? line.GetGlobalRect() : new Rect2(panel.Position, Vector2.Zero);
        var compass = Find<HudCompass>(scene)?.GetGlobalRect();
        Check($"bar and line end above the windows' edge, {when}", panel.Size.Y <= TopBarLayout.BarUnits * HudStyle.Scale && lineRect.Position.Y >= (line.Visible ? panel.End.Y : 0) && lineRect.End.Y <= edge,
            $"bar {panel}, line {lineRect}, edge {edge}");
        Check($"bar and line keep clear of the compass and in the window, {when}",
            compass is { } c && panel.End.X <= c.Position.X && lineRect.End.X <= c.Position.X && panel.Position.X >= 0 && lineRect.Position.X >= 0,
            $"bar {panel.Position.X}..{panel.End.X} ({bar.Form}), line {lineRect.Position.X}..{lineRect.End.X}, compass {compass?.Position.X}");
        // Each label and button of the bar, by its own place: a row wider than the bar would run out of it.
        var outside = Collect<Control>(bar.GetNode("Bar")).Where(p => p.IsVisibleInTree() && !panel.Grow(0.5f).Encloses(p.GetGlobalRect())).Select(p => $"{p.Name} {p.GetGlobalRect()}").ToList();
        Check($"every part lies inside the bar, {when}", outside.Count == 0, string.Join(", ", outside));
        var texts = new[] { "LevelName", "Help" }.Select(n => scene.GetNodeOrNull<Label>("Hud/" + n)).OfType<Label>().Where(l => l.IsVisibleInTree()).ToList();
        var covered = texts.Where(l => l.GetGlobalRect().Intersects(panel) || line.Visible && l.GetGlobalRect().Intersects(lineRect)).Select(l => $"{l.Name} {l.GetGlobalRect()}").ToList();
        Check($"the level's name and the help stand clear of them, {when}", texts.Count > 0 && covered.Count == 0 && (texts.Count < 2 || !texts[0].GetGlobalRect().Intersects(texts[1].GetGlobalRect())),
            $"{string.Join(", ", texts.Select(l => $"{l.Name} {l.GetGlobalRect()}"))}; covered: {string.Join(", ", covered)}");
        if (HudClock.Enabled && Find<HudClock>(bar) is { } timed)
            Check($"the game time is in the bar, or in the clock's tooltip when space is short, {when}",
                timed.TimeTooltip.Length > 0 && timed.ShowsTime == (bar.Form != TopBarForm.Compact) && timed.ClockTooltip.Contains(timed.TimeTooltip, StringComparison.Ordinal) == !timed.ShowsTime,
                $"{bar.Form}, shown {timed.ShowsTime}");
        if (Find<HudClock>(bar) is { } shownClock)
            Check($"the option \"Uhrzeit anzeigen\" hides the clock only, {when}", shownClock.Visible == HudClock.Enabled && bar.GameTime.IsVisibleInTree(), $"clock {shownClock.Visible}, option {HudClock.Enabled}");
    }

    /// <summary>The windows against the bar and its line, for each cause of a pause.</summary>
    private async Task TopBarWindows(GameClock clock, ResourceBar bar, Unit centre, float scale)
    {
        var at = $"at {scale * 100:0} %";

        void Clear(string window, Control? control)
        {
            var rect = control is { } c && c.IsVisibleInTree() ? c.GetGlobalRect() : default;
            Check($"{window} begins below the bar and its line {at}", rect.HasArea() && bar.LineRect.HasArea() && rect.Position.Y >= bar.BarRect.End.Y && rect.Position.Y >= bar.LineRect.End.Y,
                $"{window} {rect}, bar {bar.BarRect}, line {bar.LineRect} \"{bar.ShownLine}\"");
        }

        GameSettings.PauseInDesigner = GameSettings.PauseInResearch = true;
        _selection.Select([]);
        await Frames(2);
        _hud.OpenDesigner();
        await Frames(4);
        Check($"the designer's option pauses, the button stays normal {at}", clock.Speed.Reasons == PauseReason.Designer && !bar.GameTime.PauseButton.ButtonPressed, $"{clock.Speed.Reasons}");
        Clear("the designer (its option)", Find<UI.Designer.UnitDesigner>(_hud));
        await ClickControl(bar.GameTime.PauseButton);
        Check($"with the designer open the button sets the player's pause as well {at}",
            clock.Speed.Reasons == (PauseReason.Designer | PauseReason.Player) && bar.GameTime.PauseButton.ButtonPressed, $"{clock.Speed.Reasons}");
        Clear("the designer (option and player)", Find<UI.Designer.UnitDesigner>(_hud));
        await Shot($"designer_{scale * 100:0}");
        await ClickControl(bar.GameTime.PauseButton);
        _hud.CloseDesigner();
        await Frames(3);

        PressAction(KeyActions.ResearchTree);
        await Frames(6);
        Check($"the research window's option pauses {at}", clock.Speed.Reasons == PauseReason.Research, $"{clock.Speed.Reasons}");
        Clear("the research window (its option)", _hud.ResearchTree);
        await Shot($"research_{scale * 100:0}");
        PressAction(KeyActions.ResearchTree);
        await Frames(4);

        _selection.Select([centre.Id]);
        await Frames(4);
        Check($"a centre's topics in the tray pause too {at}", clock.Speed.Reasons == PauseReason.Research, $"{clock.Speed.Reasons}");
        Clear("the tray (its option)", Find<HudTray>(_hud));
        GameSettings.PauseInDesigner = GameSettings.PauseInResearch = false;
        await Frames(2);
        await ClickControl(bar.GameTime.PauseButton);
        Clear("the tray (the player's pause)", Find<HudTray>(_hud));
        _hud.OpenDesigner();
        await Frames(4);
        Clear("the designer (the player's pause)", Find<UI.Designer.UnitDesigner>(_hud));
        _hud.CloseDesigner();
        await ClickControl(bar.GameTime.PauseButton);
        _selection.Select([]);
        await Frames(3);
        Check($"nothing holds the game any more {at}", !clock.Paused && bar.ShownLine.Length == 0, $"{clock.Speed.Reasons}, {bar.ShownLine}");
    }

    /// <summary>Several causes at once, each removed in turn; the speed message during a pause and with its option off.</summary>
    private async Task TopBarReasons(GameClock clock, ResourceBar bar, Unit centre)
    {
        GameSettings.PauseInDesigner = GameSettings.PauseInResearch = true;
        _selection.Select([centre.Id]);
        await Frames(4);
        _hud.OpenDesigner();
        await Frames(4);
        bool Says(params string[] parts) => bar.ShownLine.Split("   ·   ").SequenceEqual(parts);
        Check("designer and research topics open: both options are named", clock.Speed.Reasons == (PauseReason.Designer | PauseReason.Research) && Says(DesignerOption, ResearchOption, OrdersHint), bar.ShownLine);
        CheckTopBarPlaces("both options", bar);
        await ClickControl(bar.GameTime.PauseButton);
        Check("with the player's pause too the line promises no key", bar.GameTime.PauseButton.ButtonPressed && Says(DesignerOption, ResearchOption, OrdersHint), bar.ShownLine);
        _hud.CloseDesigner();
        await Frames(3);
        Check("the designer closed: its option leaves the line, the game stays paused", clock.Paused && Says(ResearchOption, OrdersHint), bar.ShownLine);
        GameSettings.PauseInResearch = false;
        await Frames(3);
        Check("the research option off: the player's pause remains, with its key", clock.Speed.Reasons == PauseReason.Player &&
            Says(PauseWord, UiText.F("Befehle werden beim Fortsetzen ausgeführt · {0}: weiter", InputBindings.Label(KeyActions.Pause))), bar.ShownLine);

        await ClickControl(bar.GameTime.FasterButton);
        var message = UiText.F("{0} ({1} %)", MenuText.T("translateMessageSpeedUp", "Spiel schneller"), 125);
        Check("a speed message during the pause stands beside the orders hint", clock.Paused && bar.ShownLine.StartsWith(message + "   ·   " + OrdersHint, StringComparison.Ordinal), bar.ShownLine);
        await NoMessage(bar, clock);
        Check("then the pause is back in the line", bar.ShownLine.StartsWith(PauseWord, StringComparison.Ordinal), bar.ShownLine);
        await ClickControl(bar.GameTime.PauseButton);
        GameSettings.ShowSpeedMessages = false;
        await ClickControl(bar.GameTime.FasterButton);
        Check("with the option for speed messages off only the percentage changes", clock.Speed.Percent == 150 && bar.GameTime.PercentButton.Text == UiText.F("{0} %", 150) && bar.ShownLine.Length == 0, bar.ShownLine);
        GameSettings.ShowSpeedMessages = true;
        clock.SetRate(GameSpeed.DefaultRate);
        _selection.Select([]);
        await Frames(3);
    }

    /// <summary>The longest line (both options) in every language, uncut and left of the compass.</summary>
    private async Task TopBarLanguages(GameClock clock, ResourceBar bar)
    {
        var language = UiText.Language;
        clock.Speed.SetPause(PauseReason.Player, true);
        try
        {
            foreach (var (code, _) in UiText.Languages)
            {
                UiText.Select(code);
                await Frames(4);
                CheckTopBarPlaces($"paused, {code}", bar);
                // Both options at once: the reasons are set again by the clock each frame, so the text is measured here.
                var longest = string.Join("   ·   ", UiText.L("Pause im Konstruktionsfenster"), UiText.L("Pause im Forschungsfenster"), OrdersHint);
                var needed = HudStyle.Medium.GetStringSize(longest, fontSize: HudStyle.Px(14)).X + 2 * HudStyle.Pxf(12);
                var compass = Find<HudCompass>(GetTree().CurrentScene)!.GetGlobalRect().Position.X; // checked by CheckTopBarPlaces above
                Check($"the longest line fits left of the compass, {code}", needed <= compass, $"{needed:0} of {compass:0} px");
            }
        }
        finally
        {
            UiText.Select(language);
            clock.Speed.SetPause(PauseReason.Player, false);
            await Frames(4);
        }
    }

    /// <summary>The state through a new window size and through a held view (a save being loaded).</summary>
    private async Task TopBarKeepsState(GameClock clock, ResourceBar bar)
    {
        clock.SetRate(30);
        await ClickControl(bar.GameTime.PauseButton);
        var line = bar.ShownLine;
        bool Kept() => clock.Paused && bar.GameTime.IsVisibleInTree() && bar.GameTime.PauseButton.ButtonPressed && bar.GameTime.PercentButton.Text == UiText.F("{0} %", 150) && bar.ShownLine == line;
        Check("paused at 150 %", Kept() && line.Length > 0, line);

        var window = GetWindow();
        if (window.ContentScaleMode != Window.ContentScaleModeEnum.Disabled)
            window.ContentScaleMode = Window.ContentScaleModeEnum.Disabled; // the drawn size does not follow the window's otherwise
        var size = window.Size;
        var before = bar.GameTime;
        window.Size = new Vector2I(1280, 720) == size ? new Vector2I(1600, 900) : new Vector2I(1280, 720);
        await Frames(6);
        Check("a new window size builds the bar again with its state", bar.GameTime != before && Kept(), $"{GetViewport().GetVisibleRect().Size}, {bar.ShownLine}");
        CheckTopBarPlaces("after a new window size", bar);
        window.Size = size;
        await Frames(6);

        _view.Hold = true;
        await Frames(3);
        Check("while the view is held the buttons and the line are hidden", !bar.GameTime.IsVisibleInTree() && bar.ShownLine.Length == 0, bar.ShownLine);
        _view.Hold = false;
        await Frames(3);
        Check("they come back with the state", Kept(), bar.ShownLine);
        await ClickControl(bar.GameTime.PauseButton);
        clock.SetRate(GameSpeed.DefaultRate);
    }

    /// <summary>
    /// A network game (two instances as for the lockstep self-test, this scenario in one of them): speed and pause do not
    /// apply, the key says so, and the status at the top right stands clear of the bar.
    /// </summary>
    private async Task TopBarNet()
    {
        if (!await RequireGame())
            return;
        var running = await Until(() => Net.NetGame.Active && _world.Tick > 100, 6000);
        Check("a network game runs", running && ShownTopBar != null, $"tick {_world.Tick}");
        if (!running || ShownTopBar is not { } bar)
            return;
        Check("no buttons for pause and speed", !bar.GameTime.IsVisibleInTree() && bar.BarRect.HasArea());
        Key(InputBindings.PrimaryKey(KeyActions.Pause));
        await Frames(2);
        var tick = _world.Tick;
        Check("the pause key's toast", ToastTexts().Contains(UiText.L("Im Netzwerkspiel nicht möglich")), string.Join(" | ", ToastTexts()));
        Check("the game goes on, the line stays empty", await Until(() => _world.Tick > tick + 20, 600) && bar.ShownLine.Length == 0, bar.ShownLine);
        foreach (var scale in TopBarScales)
        {
            await SetUiScale(scale);
            await RealSeconds(0.6); // the status is written twice a second
            var status = Find<Label>(GetTree().CurrentScene, l => l.Text.StartsWith("Multiplayer", StringComparison.Ordinal));
            var text = status?.GetGlobalRect() ?? default;
            // Right-aligned in a wider label: only the text counts.
            var width = status?.GetThemeFont("font").GetStringSize(status.Text, fontSize: status.GetThemeFontSize("font_size")).X ?? 0;
            var shown = new Rect2(text.End.X - width, text.Position.Y, width, text.Size.Y);
            Check($"the status stands clear of the bar at {scale * 100:0} %", shown.HasArea() && !shown.Intersects(bar.BarRect), $"status {shown}, bar {bar.BarRect}");
        }

        await SetUiScale(1f);
        await Shot("status");
    }

    private async Task TopBarCampaign()
    {
        // The home base on its own first, then its mission next to it.
        var home = await UntilSkippingVideos(() => TopBarWorlds is { HasMission: false } && GameClock.Current is { Available: true }, 6000) && await WaitForGame(600);
        Check("the home base between missions", home);
        if (!home)
            return;
        foreach (var scale in TopBarScales)
        {
            await SetUiScale(scale);
            if (ShownTopBar is { } bar && TopBarWorlds is { HasMission: false })
                CheckTopBarPlaces($"home base at {scale * 100:0} %", bar);
            else
                Check($"home base at {scale * 100:0} %", false, "no bar, or the mission has started");
        }

        await SetUiScale(1f);
        var giveUp = Time.GetTicksMsec() + 120_000;
        var started = false;
        while (!started && Time.GetTicksMsec() < giveUp)
            started = await UntilSkippingVideos(() => TopBarWorlds is { HasMission: true } && GameClock.Current is { Available: true }, 60);
        started = started && await WaitForGame(600);
        Check("the mission runs next to the home base", started);
        if (!started || TopBarWorlds is not { } worlds || GameClock.Current is not { } clock || ShownTopBar is not { } mission)
            return;

        foreach (var scale in TopBarScales)
        {
            await SetUiScale(scale);
            CheckTopBarPlaces($"mission at {scale * 100:0} %", mission);
            var goals = Find<MissionPanel>(mission.GetParent())?.GetChildOrNull<Control>(0)?.GetGlobalRect();
            Check($"the goals begin below the bar and the level's name at {scale * 100:0} %", goals is { } g && g.Position.Y >= mission.LeftTop && g.Position.Y >= mission.BarRect.End.Y, $"goals {goals}, top {mission.LeftTop}");
            await Shot($"mission_{scale * 100:0}");
        }

        await SetUiScale(1f);
        await ClickControl(mission.GameTime.PauseButton);
        var line = mission.ShownLine;
        Check("paused in the mission", clock.Paused && line.Length > 0, line);
        worlds.Switch();
        var shown = await Until(() => worlds.BaseShown && !worlds.Switching, 300);
        await Frames(4);
        var atBase = ShownTopBar;
        Check("the home base's own bar shows the same pause", shown && atBase != null && atBase != mission && atBase.IsVisibleInTree() && !mission.IsVisibleInTree() &&
                                                              atBase.GameTime.PauseButton.ButtonPressed && atBase.ShownLine == line, atBase?.ShownLine ?? "no bar");
        if (atBase == null || !shown)
            return;
        foreach (var scale in TopBarScales)
        {
            await SetUiScale(scale);
            CheckTopBarPlaces($"home base beside the mission at {scale * 100:0} %", atBase);
        }

        await SetUiScale(1f);
        GameSettings.PauseInDesigner = true;
        worlds.ShownHud?.OpenDesigner();
        await Frames(4);
        var designer = worlds.ShownHud is { } hud ? Find<UI.Designer.UnitDesigner>(hud) : null;
        Check("the base's designer begins below the bar's line", designer is { Visible: true } && atBase.LineRect.HasArea() && clock.Speed.Reasons.HasFlag(PauseReason.Designer) &&
                                                                 designer.GetGlobalRect().Position.Y >= atBase.LineRect.End.Y, $"{designer?.GetGlobalRect()}, line {atBase.LineRect}");
        await Shot("base_designer");
        worlds.ShownHud?.CloseDesigner();
        GameSettings.PauseInDesigner = false;
        await Frames(3);
        await ClickControl(atBase.GameTime.PauseButton);
        await ClickControl(atBase.GameTime.FasterButton);
        Check("the base's buttons go on and faster", !clock.Paused && clock.Speed.Percent == 125);
        worlds.Switch();
        shown = await Until(() => !worlds.BaseShown && !worlds.Switching, 300);
        await Frames(4);
        Check("back in the mission its bar shows that", shown && ShownTopBar == mission && !mission.GameTime.PauseButton.ButtonPressed && mission.GameTime.PercentButton.Text == UiText.F("{0} %", 125),
            mission.GameTime.PercentButton.Text);
    }
}
