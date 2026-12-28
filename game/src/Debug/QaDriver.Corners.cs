using Earth2150.Campaigns;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Menu;
using Earth2150.Mission;
using Earth2150.Simulation;
using Earth2150.UI;
using Earth2150.UI.Designer;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "corners" (issue #226; start with <c>--resolution WxH</c> before "--" and <c>--level=!211 --no-save
/// --settings-file=FILE</c> after it, FILE with <c>[interface]</c> <c>ui_scale=S</c>, one run per window and interface size;
/// also with <c>--level=_Skirmish8 --player=0 --ai=off</c>): the message history's button and the level's name at the top
/// left, the panel tabs at the bottom left with the selection panel or a list beside them. Their real rectangles, those of the
/// goals, the message lines, the F1 help, the platoon icons and the hint of an order mode are whole on the screen and
/// cover neither each other nor the top bar, its line and the command card: with nothing selected, a squad, queued and
/// recorded orders, each list, attack and placement with a list closed and open, each with the help hidden and shown; in every
/// state the parts that state needs are shown and the others are gone (the hint with an order mode only, also gone after it),
/// the hint with a text; thirty platoons of one unit, in five states (none and all selected, the platoons list and another
/// list open, attack with a list open), also with the mission's six message lines (all of them, but for the issue's
/// exceptions): the icons shown and the "+N" tile that names the rest are on the screen and left of the card, clear of the
/// lists and the hint, and, but for a single row, of the room of six message lines; where the tile shows, one more row and one
/// more column of icons would not fit (measured from the real hint or lists and the real minimap), the tile is the last place
/// of the strip, its text names the platoons left out and is drawn in the text's colour; shown + N are all platoons, a click
/// on the tile opens the platoons tab and leaves it open (a QA NOTE where no state shows the tile at a size; at 150 % in
/// 1440 × 1080 and 1280 × 720 with the help, in a mission, one must); the panel as high as ever. In a mission at 150 % in
/// those two windows, with extra goals that leave one row above the lists but none above the hint: one row without an order
/// mode, no icon and no tile in attack mode with a list open, the row again after it; a goal that wraps between two short
/// ones, with the help hidden and shown, has the goals clear of each other and the icons below them. The first frame after F1
/// has the icons clear of the goals. Each tab of the panel opens its list on a click and goes back on the second, its tooltip
/// has its title and key. A level name too long for its column is cut with "…" and still ends with the frame rate. No part
/// lies over an open window; F1 leaves an open research window where it is; the open history leaves the bar's buttons free,
/// opens at the button's left edge just below it, also after a new language has built the HUD again; the button keeps its
/// number and its envelope (pixels along its edges) when the language changes. Last, a message line that wraps lies above
/// the newest one, and no line covers another.
/// "corners-campaign" (started like "topbar-campaign") checks less: in the home base alone only the places with the help hidden
/// and shown; in the mission the places and the windows; beside the mission, in the home base shown, the states of the row above
/// without the message lines, the windows and the history (a click on the button opens it). Not the thirty platoons, the first
/// frame after F1 or the number of message lines.
/// Screenshots: corners_*.
/// </summary>
public partial class QaDriver
{
    private const string CornersConsoleLine = "QA: a line of the mission's console\nthat comes on two lines";

    /// <summary>The platoons the many-platoons state makes: more than the icons have room for at most sizes.</summary>
    private const int CornersPlatoons = 30;

    /// <summary>Whether the F1 help is wanted shown, as the last <see cref="CornerHelp"/> set it: what <see cref="CornerPlaces"/> holds the screen against.</summary>
    private bool _cornerHelp;

    private async Task CornersScenario()
    {
        if (!await RequireGame())
            return;
        var size = GetViewport().GetVisibleRect().Size;
        GD.Print($"QA NOTE corners: {size.X:0}x{size.Y:0} at {GameSettings.UiScale * 100:0} %");
        await FastForward(() => false, 3);
        await DismissMessages();
        var mission = Find<MissionPanel>(_hud.GetParent());
        if (mission != null)
        {
            for (var i = 0; i < 6; i++)
                mission.AddMessage(new MissionMessage(0, MessageKind.Console, "", i == 2 ? CornersConsoleLine : $"QA: message line {i + 1} of the mission", null, null));
            await Frames(3);
        }

        var goals = mission?.Field.GetNode<Control>(MissionPanel.GoalsName).GetChildren().OfType<Label>().Count(l => l.Visible) ?? 0;
        Check(mission == null ? "no mission: no goals and lines" : "the mission has goals and six message lines", mission == null || goals > 0 && CornerLines(mission).Count == 6,
            $"{goals} goals, {(mission == null ? 0 : CornerLines(mission).Count)} lines");

        var squad = SpawnSquad(2, 2);
        _selection.Select(squad);
        await Frames(4);
        PressAction(KeyActions.PlatoonCreate);
        var formed = await Until(() => _world.Platoons.Any(p => p.Owner == _player), 90);
        Check("a platoon for the icons", formed && squad.Count == 4);
        await CornerFirstFrame(_hud);
        var loose = SpawnSquad(2, 1);
        await CornerStates(_hud, loose, mission != null);
        await CornerTabs(_hud);
        await CornerManyPlatoons(_hud, mission);
        await CornerPause(true);
        await CornerWindows(_hud);
        await CornerResearchHelp();
        await CornerHistory(_hud);
        await CornerPause(false);
        await CornerAlliances();
        await CornerLongName();
        await CornerWrappedMessage(_hud, mission); // last: it leaves a seventh message behind
    }

    private async Task CornersCampaign()
    {
        var home = await UntilSkippingVideos(() => TopBarWorlds is { HasMission: false } && GameClock.Current is { Available: true }, 6000) && await WaitForGame(600);
        Check("the home base between missions", home);
        if (!home)
            return;
        await DismissMessages();
        await CornerHelp(_hud, false);
        await CornerPlaces("in the home base alone", _hud);
        await CornerHelp(_hud, true);
        await CornerPlaces("in the home base alone, help shown", _hud);
        await CornerHelp(_hud, false);
        await Shot("home");

        var giveUp = Time.GetTicksMsec() + 120_000;
        var started = false;
        while (!started && Time.GetTicksMsec() < giveUp)
            started = await UntilSkippingVideos(() => TopBarWorlds is { HasMission: true } && GameClock.Current is { Available: true }, 60);
        started = started && await WaitForGame(600);
        Check("the mission runs next to the home base", started);
        if (!started || TopBarWorlds is not { } worlds)
            return;
        await DismissMessages();
        await CornerPlaces("in the mission", _hud);
        await Shot("mission");
        await CornerPause(true);
        await CornerWindows(_hud); // the button is in this HUD's own layer; the base's HUD comes after that layer anyway
        await CornerPause(false);
        worlds.Switch();
        var shown = await Until(() => worlds.BaseShown && !worlds.Switching, 300);
        await Frames(6);
        await DismissMessages();
        Check("the home base is shown", shown && worlds.ShownHud == worlds.BaseHud);
        if (!shown || worlds.ShownHud is not { } hud)
            return;
        var fighters = hud.World.Units.Where(u => u.Owner == hud.Player && u.IsAlive && !u.IsStructure).Take(3).Select(u => u.Id).ToList();
        await CornerStates(hud, fighters, lines: false);
        await CornerPause(true);
        await CornerWindows(hud);
        await CornerHistory(hud);
        await CornerPause(false);
        await Shot("base");
    }

    /// <summary>The game held, as with the bar's button: no briefing opens over a window, no new entry changes the count.</summary>
    private async Task CornerPause(bool on)
    {
        if (GameClock.Current is not { } clock)
        {
            Check("the game has its clock", false);
            return;
        }

        if (clock.Paused != on)
            clock.TogglePause();
        await Frames(4);
        await DismissMessages();
        Check(on ? "the game is held for the windows" : "the game goes on", clock.Paused == on);
    }

    // ------------------------------------------------------------------ states

    private async Task CornerStates(GameHud hud, List<int> squad, bool lines)
    {
        await CornerHelp(hud, false);
        foreach (var help in new[] { false, true })
        {
            await CornerHelp(hud, help);
            var with = help ? ", help shown" : "";
            hud.ShowPanel(HudPanel.Selected);
            hud.Selection.Select([]);
            await CornerPlaces($"nothing selected{with}", hud, lines);
            if (!help)
                await Shot("empty");
            hud.Selection.Select(squad);
            await CornerPlaces($"units selected{with}", hud, lines);
            await Shot(help ? "help" : "squad");
            foreach (var panel in new[] { HudPanel.Build, HudPanel.Buildings, HudPanel.Units, HudPanel.Platoons })
            {
                hud.ShowPanel(panel);
                await CornerPlaces($"list {panel}{with}", hud, lines);
            }

            foreach (var open in new[] { false, true })
            {
                // Attack: the longest of the two hints needs armed units.
                hud.Selection.Select(squad);
                await Frames(3);
                hud.ShowPanel(open ? HudPanel.Units : HudPanel.Selected);
                hud.BeginAttack();
                await Frames(3);
                if (hud.Current.Armed.Count > 0)
                    Check($"attack mode, list {(open ? "open" : "closed")}{with}", hud.Mode == HudMode.Attack);
                else
                    GD.Print($"QA NOTE corners: attack, list {(open ? "open" : "closed")}{with}: the attack mode and its hint are not checked, no armed unit is selected");
                await CornerPlaces($"attack, list {(open ? "open" : "closed")}{with}", hud, lines);
                if (help == open)
                    await Shot($"attack_{(open ? "list_help" : "panel")}");
                hud.CancelMode(silent: true);
                await CornerPlaces($"after the attack mode, list {(open ? "open" : "closed")}{with}", hud, lines); // the hint is gone with the mode

                if (hud.World.Units.FirstOrDefault(u => u.Owner == hud.Player && u.IsAlive && !u.UnderConstruction && u.Stats.CanBuild) is not { } builder)
                {
                    GD.Print($"QA NOTE corners: placement, list {(open ? "open" : "closed")}{with}: not checked, no builder");
                    continue;
                }

                hud.Selection.Select([builder.Id]);
                await Frames(3);
                hud.ShowPanel(open ? HudPanel.Build : HudPanel.Selected);
                hud.BeginPlacement(HudCatalog.Buildings(hud.Faction).MaxBy(d => d.Name.Length)!); // a side has buildings; the longest name has the longest hint
                await Frames(3);
                Check($"placement, list {(open ? "open" : "closed")}{with}", hud.Mode == HudMode.Place);
                await CornerPlaces($"placement, list {(open ? "open" : "closed")}{with}", hud, lines);
                hud.CancelMode(silent: true);
                await CornerPlaces($"after the placement, list {(open ? "open" : "closed")}{with}", hud, lines);
            }

            hud.ShowPanel(HudPanel.Selected);
        }

        await CornerHelp(hud, false);
        if (squad.Count == 0 || hud.World.Find(squad[0]) is not { } first)
        {
            GD.Print("QA NOTE corners: the states with orders are not checked, there are no units to give orders to (and the states with units selected had none selected)");
            return;
        }

        // Orders in the list, then recorded ones: the command card is at its widest (the issue's exception for the card at 1920 × 1080 and 150 %, #224).
        hud.Selection.Select(squad);
        var from = first.Position.Cell;
        foreach (var queue in new[] { OrderQueue.Append, OrderQueue.Record })
        {
            hud.World.Issue(new StopCommand(hud.Player, squad));
            for (var i = 0; i < 12; i++)
                hud.World.Issue(new MoveCommand(hud.Player, squad, from.X + 3 + i % 2 * 5, from.Y, 0, queue));
            var there = await Until(() => queue == OrderQueue.Append ? first.Behaviour.QueuedOrders.Count > 9 : first.Behaviour.RecordedOrders.Count > 9, 90);
            Check($"orders in the list ({queue})", there, $"{first.Behaviour.QueuedOrders.Count} queued, {first.Behaviour.RecordedOrders.Count} recorded");
            await CornerPlaces($"orders {queue}", hud, lines, orders: true);
        }

        // One armed unit has the most in the panel (its equipment as chips): narrowed, they must not wrap past the panel's height.
        hud.Selection.Select([first.Id]);
        await Frames(3);
        Check("one armed unit selected", hud.Current.Armed.Count == 1, $"{hud.Current.Armed.Count} armed");
        await CornerPlaces("one unit, orders Record", hud, lines, orders: true);

        await Shot("orders");
        hud.World.Issue(new StopCommand(hud.Player, squad));
        hud.Selection.Select([]);
        await Frames(4);
    }

    /// <summary>
    /// F1 with goals and a platoon: in the first frame processed after the key the platoon icons already stand where they will stay
    /// and clear of the goals. Each is placed from where the other is in the same frame (the HUD asks the mission's panel for its
    /// goals before it places the icons); the QA's usual wait of four frames would not see a frame with the icons over the goals.
    /// </summary>
    private async Task CornerFirstFrame(GameHud hud)
    {
        if (Find<MissionPanel>(hud.GetParent()) is not { } mission)
        {
            GD.Print("QA NOTE corners: the first frame after F1 is not checked, there is no mission with goals");
            return;
        }

        // The icons follow a new platoon a frame later.
        var icon = await Until(() => hud.PlatoonStrip is { Visible: true }, 30);
        Check("the platoon's icon shows", icon);
        if (!icon || hud.PlatoonStrip is not { } strip)
            return;

        await CornerHelp(hud, false);
        var help = GetTree().CurrentScene.GetNode<Label>("Hud/Help");
        List<Rect2> Goals() => mission.Field.GetNode(MissionPanel.GoalsName).GetChildren().OfType<Label>().Where(l => l.IsVisibleInTree()).Select(l => l.GetGlobalRect()).ToList();
        foreach (var shown in new[] { true, false })
        {
            PressAction(KeyActions.Help); // the key acts at once, and the frame that follows is the first to see it
            await Frames(1); // that frame is over when the next one begins
            var (goals, icons) = (Goals(), strip.GetGlobalRect());
            Check($"F1 pressed: the help is {(shown ? "shown" : "hidden")} in the first frame", help.Visible == shown);
            var met = goals.Where(g => g.Grow(-0.5f).Intersects(icons.Grow(-0.5f))).ToList();
            await Frames(4);
            var after = (Goals(), strip.GetGlobalRect());
            Check($"the first frame after F1 {(shown ? "shown" : "hidden")} has the platoon icons clear of the goals and where they stay",
                goals.Count > 0 && met.Count == 0 && goals.SequenceEqual(after.Item1) && icons.IsEqualApprox(after.Item2),
                $"goals {string.Join(" ", goals)}, icons {icons} → {after.Item2}");
        }
    }

    /// <summary>
    /// Thirty platoons of one unit each (<see cref="CornersPlatoons"/>), more than the icons have room for at 150 % in the two
    /// smaller windows: none selected, all selected, the platoons list, another list, and the attack mode with a list open, each with the help hidden and
    /// shown. In each state the shown icons and the "+N" tile that names the rest are whole on the screen, left of the card, clear
    /// of every other part and, but for a single row, of the room of the six message lines (which a mission shows whole but for the
    /// issue's exceptions); a "+N" tile is clicked and opens the platoons tab, or leaves it open. The panel
    /// with its tiles (at most twenty) keeps its height (the tiles scroll in it), the tabs stand in the corner. Then the two
    /// states that need goals (<see cref="CornerHintLimit"/>, <see cref="CornerWrappedGoal"/>). The platoons and units are gone afterwards.
    /// </summary>
    private async Task CornerManyPlatoons(GameHud hud, MissionPanel? mission)
    {
        var before = _world.Platoons.Where(p => p.Owner == _player).Select(p => p.Id).ToHashSet();
        var ids = SpawnSquad(CornersPlatoons, 0);
        foreach (var id in ids)
            _world.Issue(new CreatePlatoonCommand(_player, [id]));
        List<int> Made() => _world.Platoons.Where(p => p.Owner == _player && !before.Contains(p.Id)).Select(p => p.Id).ToList();
        var formed = await Until(() => Made().Count == ids.Count, 120);
        Check($"{CornersPlatoons} platoons of one unit each", ids.Count == CornersPlatoons && formed, $"{ids.Count} units, {Made().Count} platoons");
        if (ids.Count == CornersPlatoons && formed)
        {
            // The mission's six message lines keep their room in every state (the issue's exceptions are in CornerPlaces).
            var lines = mission != null;
            if (mission != null)
                Check("the mission has its six message lines for the many platoons", CornerAllLines(mission).Count == HudCornerLayout.MessageLines && CornerLines(mission).Count > 0, $"{CornerAllLines(mission).Count} lines, {CornerLines(mission).Count} shown");
            var tileShown = false;
            var tileHelp = false;
            foreach (var help in new[] { false, true })
            {
                await CornerHelp(hud, help);
                var with = help ? ", help shown" : "";
                async Task<bool> State(string name)
                {
                    var shown = await CornerPlatoonState(name, hud, lines);
                    tileShown |= shown;
                    tileHelp |= shown && help;
                    return shown;
                }

                hud.ShowPanel(HudPanel.Selected);
                hud.Selection.Select([]);
                await State($"nothing selected{with}");
                hud.Selection.Select(ids);
                await State($"all selected{with}");
                var panel = Find<HudSelectionPanel>(hud);
                var tiles = panel == null ? 0 : Collect<HudTile>(panel).Count;
                Check($"{CornersPlatoons} platoons selected: twenty tiles in the panel (its most), which is 184 units high as always{with}",
                    panel is { Visible: true } && tiles == 20 && MathF.Abs(panel.Size.Y - HudStyle.Pxf(184)) <= 1, $"{tiles} tiles, panel {panel?.GetGlobalRect()}");
                if (!help)
                    await Shot($"platoons_{CornersPlatoons}");

                // A list over the place of the panel: the platoons list, then another.
                hud.Selection.Select([]);
                hud.ShowPanel(HudPanel.Platoons);
                await State($"the platoons list open{with}");
                hud.ShowPanel(HudPanel.Units);
                await State($"the units list open{with}");

                // The attack mode's hint stands above the open list: the icons end above it (armed units: the longest hint).
                hud.Selection.Select(ids);
                await Frames(3);
                hud.ShowPanel(HudPanel.Units);
                hud.BeginAttack();
                await Frames(3);
                if (hud.Current.Armed.Count > 0)
                    Check($"attack mode with {CornersPlatoons} platoons, list open{with}", hud.Mode == HudMode.Attack);
                else
                    GD.Print($"QA NOTE corners: {CornersPlatoons} platoons, attack, list open{with}: the attack mode and its hint are not checked, no armed unit is selected");
                await State($"attack, list open{with}");
                hud.CancelMode(silent: true);
                await CornerPlaces($"{CornersPlatoons} platoons, after the attack mode{with}", hud, lines); // the hint is gone with the mode
                hud.ShowPanel(HudPanel.Selected);
            }

            // At 150 % in the two smaller windows the icons do not all fit above the lists: with a mission's goals and the help the tile shows.
            if (mission != null && GameSettings.UiScale >= 1.5f && GetViewport().GetVisibleRect().Size is { X: 1440, Y: 1080 } or { X: 1280, Y: 720 })
                Check($"the +N tile shows at this size in a mission with the help shown ({CornersPlatoons} platoons)", tileHelp);
            else if (!tileShown)
                GD.Print($"QA NOTE corners: {CornersPlatoons} platoons: no state showed the +N tile at this size, its click and its text are not checked");

            if (mission != null)
            {
                await CornerHintLimit(hud, mission, ids);
                await CornerWrappedGoal(hud, mission);
            }

            // Scrolled down, the tiles stay where they are when a unit is lost: that builds them again.
            hud.Selection.Select(ids);
            await Frames(4);
            var tilesPanel = Find<HudSelectionPanel>(hud);
            var scroll = tilesPanel == null ? null : Find<ScrollContainer>(tilesPanel);
            if (scroll != null)
                scroll.ScrollVertical = 30;
            await Frames(2);
            var place = scroll?.ScrollVertical ?? 0;
            _world.ScriptKillUnit(ids[0]);
            var again = await Until(() => tilesPanel != null && Find<ScrollContainer>(tilesPanel) is { } built && built != scroll, 120);
            await Frames(6);
            var rebuilt = tilesPanel == null ? null : Find<ScrollContainer>(tilesPanel);
            Check("a lost unit leaves the scrolled tiles where they are", place == 30 && again && rebuilt != scroll && rebuilt?.ScrollVertical == place,
                $"{place} → {rebuilt?.ScrollVertical}, built again {again}");

            // The same with a list over the panel, and two units lost one after the other: the tiles are built again while the panel
            // is hidden (they are not laid out then) and again before it shows; the position waits for it and is kept.
            hud.ShowPanel(HudPanel.Units);
            await Frames(3);
            var last = rebuilt;
            var hiddenAgain = tilesPanel != null && place == 30;
            foreach (var lost in new[] { ids[1], ids[2] })
            {
                _world.ScriptKillUnit(lost);
                var previous = last;
                hiddenAgain &= await Until(() => tilesPanel != null && Find<ScrollContainer>(tilesPanel) is { } built && built != previous, 120);
                last = tilesPanel == null ? null : Find<ScrollContainer>(tilesPanel);
            }

            await Frames(8);
            hud.ShowPanel(HudPanel.Selected);
            await Frames(6);
            var afterwards = tilesPanel == null ? null : Find<ScrollContainer>(tilesPanel);
            Check("two units lost while a list hides the panel leave the scrolled tiles where they are", hiddenAgain && afterwards != rebuilt && afterwards?.ScrollVertical == place,
                $"{place} → {afterwards?.ScrollVertical}, built again twice {hiddenAgain}");
        }

        await CornerHelp(hud, false);
        hud.Selection.Select([]);
        foreach (var platoon in Made())
            _world.Issue(new DisposePlatoonCommand(_player, platoon));
        foreach (var id in ids)
            _world.ScriptKillUnit(id);
        var gone = await Until(() => Made().Count == 0 && ids.All(id => _world.Find(id) is not { IsAlive: true }), 120);
        Check("the platoons and units made for this state are gone", gone, $"{Made().Count} platoons");
        await Frames(4);
    }

    /// <summary>
    /// One state of the many platoons: the places of all parts (the strip among them), the icons, the tile's text and a click on
    /// the "+N" tile where it shows. Whether the tile showed.
    /// </summary>
    private async Task<bool> CornerPlatoonState(string state, GameHud hud, bool lines)
    {
        var when = $"{CornersPlatoons} platoons, {state}";
        await CornerPlaces(when, hud, lines);
        CornerIcons(when, hud);
        if (hud.PlatoonStrip?.MoreTile is { Visible: true } tile)
            await CornerTileText(when, tile);
        return await CornerMoreClick(when, hud);
    }

    private static PanelContainer? CornerHint(GameHud hud) =>
        Find<PanelContainer>(hud, p => p.Name == "ModeHint" && !p.GetParent().IsQueuedForDeletion()) is { Visible: true } hint ? hint : null;

    private static List<Label> CornerAllLines(MissionPanel mission) =>
        mission.Field.GetNode(MissionPanel.MessagesName).GetChildren().OfType<Label>().Where(l => !l.IsQueuedForDeletion()).ToList();

    private static List<Label> CornerGoalLabels(MissionPanel mission) =>
        mission.Field.GetNode(MissionPanel.GoalsName).GetChildren().OfType<Label>().Where(l => l.IsVisibleInTree()).OrderBy(l => l.GetIndex()).ToList();

    /// <summary>
    /// The shown platoon icons and the "+N" tile are whole on the screen and end left of the command card; the icons and the tile's
    /// number are all the player's platoons, and the tile shows exactly when some are left out; the strip is one row or leaves
    /// the room of six message lines above the lists or, in an order mode, the hint (both read from the nodes), and ends above the
    /// hint. Where the tile shows, it is the strip's last place, its text names the platoons left out, and one more row or column
    /// would not fit (the column from the real minimap and the card's 450 units); the same for one more column where the icons
    /// make more than one row.
    /// </summary>
    private void CornerIcons(string when, GameHud hud)
    {
        var screen = GetViewport().GetVisibleRect();
        var card = Find<HudCommandCard>(hud, c => !c.GetParent().IsQueuedForDeletion());
        var strip = hud.PlatoonStrip;
        var icons = strip?.Icons.Where(i => i.Visible).ToList() ?? [];
        var tile = strip?.MoreTile is { Visible: true } more ? more : null;
        var shown = new List<(string Name, Control Control)>();
        foreach (var icon in icons)
            shown.Add((icon.Number.ToString(), icon));
        if (tile != null)
            shown.Add(("+N", tile));
        var bad = shown.Where(s => !screen.Encloses(s.Control.GetGlobalRect()) || card != null && card.IsVisibleInTree() && s.Control.GetGlobalRect().End.X > card.GetGlobalRect().Position.X)
            .Select(s => $"{s.Name} {s.Control.GetGlobalRect()}").ToList();
        var all = hud.World.Platoons.Count(p => p.Owner == hud.Player);
        var named = icons.Count + (tile?.Count ?? 0);
        Check($"each platoon icon and the +N tile are whole on the screen and left of the card, the shown and the named platoons are all of them, {when}",
            icons.Count > 0 && bad.Count == 0 && named == all && (tile == null) == (icons.Count == all), $"{icons.Count} icons, tile {tile?.Count}, {all} platoons, outside: {string.Join(", ", bad.Take(3))}");

        var gap = HudStyle.Pxf(HudCornerLayout.GapUnits);
        var rect = strip?.GetGlobalRect() ?? default;
        var (side, between) = (HudPlatoonStrip.IconSide, HudPlatoonStrip.IconGap);
        // Where the message lines end, from the nodes as they stand: above the hint of an order mode, else above the lists.
        var hint = CornerHint(hud);
        var limit = (hint?.GetGlobalRect().Position.Y ?? hud.Roster?.GetGlobalRect().Position.Y ?? HudCornerLayout.ListsTop(screen.Size.Y, HudStyle.Scale)) - gap;
        var linesTop = limit - HudCornerLayout.MessageRoom - gap;
        Check($"the icons are one row or leave the room of six message lines above the {(hint != null ? "hint" : "lists")}, {when}",
            rect.HasArea() && (rect.Size.Y <= side + 1 || rect.End.Y <= linesTop + 1), $"{rect}, the lines' room begins at {linesTop}");
        if (hint != null)
            Check($"the icons end above the hint of the order mode, {when}", rect.End.Y <= limit + 1, $"{rect}, hint {hint.GetGlobalRect()}");

        if (tile != null)
        {
            // Where the tile shows, the icons take all the rows and columns there are room for: one more of either would not fit.
            var another = rect.End.Y + between + side;
            Check($"where the +N tile shows, one more row of icons would not fit above the room of six message lines, {when}", another > linesTop - 0.5f, $"{rect}, one more row ends at {another}, the room ends at {linesTop}");
            Check($"the +N tile is the last place of the strip, {when}", tile.GetGlobalRect().End.DistanceTo(rect.End) <= 1.5f, $"tile {tile.GetGlobalRect()}, strip {rect}");
            Check($"the +N tile names the platoons left out, {when}", tile.Text == "+" + (all - icons.Count), $"\"{tile.Text}\", {all - icons.Count} left out");
        }

        if (tile != null || rect.Size.Y > side + 1)
        {
            // The column ends left of the command card at its widest (450 units and a gap each side), from the minimap as it stands.
            if (hud.GetParent()?.GetNodeOrNull<Control>("Minimap") is { Visible: true } map)
            {
                var column = Mathf.Floor(map.GetGlobalRect().Position.X - 470 * HudStyle.Scale) - HudWindowLayout.Margin;
                Check($"one more column of icons would not fit left of the card, {when}", rect.Size.X + between + side > column - 0.5f, $"{rect}, the column is {column} wide");
            }
            else
            {
                GD.Print($"QA NOTE corners: {when}: the width of the icons is not checked, no minimap shows");
            }
        }
    }

    /// <summary>
    /// The "+N" tile draws its text: pixels in the text's colour inside it, the mouse away from it (its hover would redraw it white). A
    /// picture is needed (none headless): otherwise a note says what was not checked.
    /// </summary>
    private async Task CornerTileText(string when, PlatoonMoreTile tile)
    {
        Motion(GetViewport().GetVisibleRect().Size / 2);
        await Frames(3);
        await DismissMessages(); // a briefing over the tile would hide it
        var image = GetViewport().GetTexture().GetImage();
        if (image == null || image.IsEmpty())
        {
            GD.Print($"QA NOTE corners: the tile's text is not drawn in the picture of {when}: not checked, no picture of the screen");
            return;
        }

        var rect = tile.GetGlobalRect();
        var inside = new Rect2I((int)rect.Position.X, (int)rect.Position.Y, (int)rect.Size.X, (int)rect.Size.Y).Intersection(new Rect2I(0, 0, image.GetWidth(), image.GetHeight()));
        var pixels = CountPixels(image, inside, HudStyle.Text);
        Check($"the +N tile's text is on the screen, {when}", pixels >= TextPixels, $"{pixels} pixels in the text's colour in {inside}");
    }

    /// <summary>The least pixels in the text's colour for a text to be on the screen (a bold "+N" has dozens).</summary>
    private const int TextPixels = 6;

    /// <summary>The pixels of <paramref name="area"/> in <paramref name="color"/> (per channel within <see cref="NumberTolerance"/>).</summary>
    private static int CountPixels(Image image, Rect2I area, Color color)
    {
        var pixels = 0;
        for (var y = area.Position.Y; y < area.End.Y; y++)
        {
            for (var x = area.Position.X; x < area.End.X; x++)
            {
                var c = image.GetPixel(x, y);
                if (Mathf.Abs(c.R - color.R) <= NumberTolerance && Mathf.Abs(c.G - color.G) <= NumberTolerance && Mathf.Abs(c.B - color.B) <= NumberTolerance)
                    pixels++;
            }
        }

        return pixels;
    }

    /// <summary>
    /// A left click on the "+N" tile, where it shows: the platoons tab opens, or stays open where it was (the tile never closes
    /// it), and the tile does not lie over the list. The tab before comes back. Whether the tile showed.
    /// </summary>
    private async Task<bool> CornerMoreClick(string when, GameHud hud)
    {
        if (hud.PlatoonStrip?.MoreTile is not { Visible: true } tile)
            return false;
        var tab = hud.ActivePanel;
        await DismissMessages(); // a briefing that opened meanwhile lies over the tile and would take the click
        await ClickControl(tile);
        await Frames(4);
        var list = hud.Roster is { Visible: true } roster ? roster.GetGlobalRect() : default;
        Check($"a click on the +N tile {(tab == HudPanel.Platoons ? "leaves" : "opens")} the platoons tab open, and the tile does not cover the list, {when}",
            hud.ActivePanel == HudPanel.Platoons && list.HasArea() && !tile.GetGlobalRect().Grow(-0.5f).Intersects(list.Grow(-0.5f)), $"tab {hud.ActivePanel}, tile {tile.GetGlobalRect()}, list {list}");
        hud.ShowPanel(tab);
        await Frames(3);
        return true;
    }

    /// <summary>F1 until the help is shown or hidden as wanted.</summary>
    private async Task CornerHelp(GameHud hud, bool shown)
    {
        var help = GetTree().CurrentScene.GetNode<Label>("Hud/Help");
        _cornerHelp = shown;
        if (help.Visible != shown)
            PressAction(KeyActions.Help);
        await Frames(4);
        Check($"F1: the help is {(shown ? "shown" : "hidden")}", help.IsVisibleInTree() == shown);
        if (!shown && CornerBar(hud) is { } bar && Find<HudToasts>(hud) is { } toasts)
            Check("a hidden help keeps no room: the toasts begin right below the bar's edge", bar.HelpBottom <= HudStyle.TopEdge + 1 && toasts.Position.Y <= Mathf.Max(HudStyle.TopEdge, Net.NetGame.TextsBottom) + 11,
                $"toasts {toasts.Position.Y}, edge {HudStyle.TopEdge}");
    }

    // ------------------------------------------------------------------ places

    private static ResourceBar? CornerBar(GameHud hud) => hud.GetParent()?.GetNodeOrNull<ResourceBar>(ResourceBar.NodeName);

    private static List<Label> CornerLines(MissionPanel mission) =>
        mission.Field.GetNode(MissionPanel.MessagesName).GetChildren().OfType<Label>().Where(l => l.IsVisibleInTree()).ToList();

    /// <summary>The text of a label as Godot itself measures it now, not the size the HUD gave it.</summary>
    private static Rect2 TextRect(Label label) =>
        new(label.GetGlobalRect().Position, new Vector2(label.AutowrapMode == TextServer.AutowrapMode.Off ? label.GetMinimumSize().X : label.Size.X, label.GetMinimumSize().Y));

    /// <summary>All parts on the screen by name; the bar and its line, the command card, and what the issue lists.</summary>
    private List<(string Name, Rect2 Rect)> CornerParts(GameHud hud)
    {
        var scene = GetTree().CurrentScene;
        var parts = new List<(string Name, Rect2 Rect)>();
        void Add(string name, Control? control)
        {
            if (control is { } c && c.IsVisibleInTree())
                parts.Add((name, c is Label label ? TextRect(label) : c.GetGlobalRect()));
        }

        Add("button", HudMessageLog.Current?.OpenButton);
        Add("name", scene.GetNodeOrNull<Label>("Hud/LevelName"));
        Add("help", scene.GetNodeOrNull<Label>("Hud/Help"));
        Add("tabs", hud.PanelTabs);
        Add("panel", Find<HudSelectionPanel>(hud));
        Add("list", hud.Roster);
        Add("platoons", hud.PlatoonStrip);
        Add("hint", Find<PanelContainer>(hud, p => p.Name == "ModeHint" && !p.GetParent().IsQueuedForDeletion()));
        Add("card", Find<HudCommandCard>(hud, c => !c.GetParent().IsQueuedForDeletion()));
        if (CornerBar(hud) is { } bar)
        {
            parts.Add(("bar", bar.BarRect));
            parts.Add(("line", bar.WidestLineRect)); // where the longest line would be: nothing may need its place
        }

        if (Find<MissionPanel>(hud.GetParent()) is { } mission)
        {
            foreach (var goal in mission.Field.GetNode(MissionPanel.GoalsName).GetChildren().OfType<Label>().Where(l => l.IsVisibleInTree()))
                Add($"goal {goal.GetIndex()}", goal);
            foreach (var line in CornerLines(mission))
                Add($"message {line.GetIndex()}", line);
        }

        return parts;
    }

    /// <param name="noRoom">
    /// The platoon strip has no room for even one row (the hint of an order mode takes it): it shows no icon and no tile and has no area,
    /// which is what the state is about (<see cref="CornerHintLimit"/>); it is left out of the parts, and the rest must show.
    /// </param>
    private async Task CornerPlaces(string when, GameHud hud, bool lines = false, bool orders = false, bool noRoom = false)
    {
        await Frames(4); // Godot's own measure of a wrapped text follows a frame later
        var screen = GetViewport().GetVisibleRect();
        var parts = CornerParts(hud);
        if (noRoom)
            parts.RemoveAll(p => p.Name == "platoons");
        Rect2? Of(string name) => parts.Where(p => p.Name == name).Select(p => (Rect2?)p.Rect).FirstOrDefault();

        var outside = parts.Where(p => p.Rect.HasArea() && !screen.Encloses(p.Rect)).Select(p => $"{p.Name} {p.Rect}").ToList();
        // The tray's side is #229: at 1440 × 1080 and 150 % the card is as high as the screen, but still on it.
        Check($"every part is whole on the screen, {when}", outside.Count == 0, string.Join(", ", outside));

        var large = GameSettings.UiScale >= 1.5f;
        static bool Other(string name) => name is "card" or "bar" or "line"; // what the issue's parts keep clear of; their own places are not its subject (#229)
        var full = HudCornerLayout.PanelUnits * HudStyle.Scale;
        // The issue's exceptions, all of them the panel or a list against the card at 150 %, and only at its full width: one made narrower ends at the card.
        bool Allowed((string Name, Rect2 Rect) a, string b) =>
            Other(a.Name) && Other(b) || large && (a.Name is "panel" or "list") && a.Rect.Size.X >= full - 1 && b == "card" && (screen.Size.X < 1920 || orders);
        var over = new List<string>();
        for (var i = 0; i < parts.Count; i++)
        {
            for (var j = i + 1; j < parts.Count; j++)
            {
                if (parts[i].Rect.Grow(-0.5f).Intersects(parts[j].Rect.Grow(-0.5f)) && parts[j].Rect.HasArea() && !Allowed(parts[i], parts[j].Name))
                    over.Add($"{parts[i].Name} {parts[i].Rect} × {parts[j].Name} {parts[j].Rect}");
            }
        }

        Check($"no part covers another, {when}", parts.Count >= 5 && over.Count == 0, over.Count == 0 ? $"{parts.Count} parts" : string.Join("; ", over.Take(4)));

        // The parts this state needs on the screen, and those that must be gone, from what the QA set and the HUD holds as state: a part
        // that is hidden by mistake is missing here, not left out of the lists above.
        var missionPanel = Find<MissionPanel>(hud.GetParent());
        var selected = hud.Current.Units.Count > 0;
        var list = hud.ActivePanel != HudPanel.Selected;
        var goals = missionPanel is { } m && m.Field.IsVisibleInTree() && m.Field.GetNode(MissionPanel.GoalsName).GetChildren().OfType<Label>().Any(l => !l.IsQueuedForDeletion());
        var expected = new (string Name, bool Shown, bool Area)[]
        {
            ("button", true, true), ("name", true, true), ("tabs", true, true), ("help", _cornerHelp, true),
            ("panel", selected && !list, true), ("list", list, true), // the panel is not made while nothing is selected, and gives way to a list
            ("card", selected, false), // it may have no area where it has no commands
            ("platoons", !noRoom && hud.World.Platoons.Any(p => p.Owner == hud.Player), true),
            ("hint", hud.Mode != HudMode.None, true),
            ("goal", goals, true),
        };
        var wrong = new List<string>();
        foreach (var (part, must, area) in expected)
        {
            var found = parts.Where(p => p.Name == part || p.Name.StartsWith(part + " ", StringComparison.Ordinal)).ToList();
            if (must && (found.Count == 0 || area && !found.Any(p => p.Rect.HasArea())))
                wrong.Add($"{part} {(found.Count == 0 ? "is not shown" : "has no area")}");
            else if (!must && found.Count > 0)
                wrong.Add($"{part} shows");
        }

        Check($"the parts of this state show, and no others, {when}", wrong.Count == 0, $"{string.Join(", ", wrong)}; mode {hud.Mode}, tab {hud.ActivePanel}, {hud.Current.Units.Count} selected, help {_cornerHelp}");
        if (hud.Mode != HudMode.None)
        {
            var hintText = Find<PanelContainer>(hud, p => p.Name == "ModeHint" && !p.GetParent().IsQueuedForDeletion()) is { } hint ? Find<Label>(hint)?.Text : null;
            Check($"the hint of the order mode has a text, {when}", !string.IsNullOrWhiteSpace(hintText), $"mode {hud.Mode}");
        }

        // The issue's table.
        const float margin = HudWindowLayout.Margin;
        var beside = Of("panel") ?? Of("list");
        Check($"the tabs stand in the bottom left corner, the panel or list beside them, {when}",
            Of("tabs") is { } tabs && Near(tabs.Position.X, margin) && Near(tabs.End.Y, screen.Size.Y - margin) &&
            (beside is not { } next || Near(next.End.Y, tabs.End.Y) && next.Position.X >= tabs.End.X && next.Position.X <= tabs.End.X + HudStyle.Pxf(4) + 1),
            $"tabs {Of("tabs")}, beside them {beside}");
        var (bar, line) = (Of("bar") ?? default, Of("line") ?? default);
        var goal = parts.Where(p => p.Name.StartsWith("goal", StringComparison.Ordinal)).Select(p => (Rect2?)p.Rect).FirstOrDefault();
        if (Of("button") is { } button && Of("name") is { } name)
        {
            var corner = new Rect2(margin, HudCornerLayout.ButtonTop(HudStyle.TopEdge, button.Size.Y), button.Size + new Vector2(HudStyle.Pxf(8), 0));
            var free = !bar.Intersects(corner) && !(line.HasArea() && line.Intersects(corner));
            Check($"the message button stands top left{(free ? "" : ", below the bar that needs its place")}, the name right of it and the goals below, {when}",
                Near(button.Position.X, margin) && (free ? button.End.Y <= HudStyle.TopEdge + 1 : button.Position.Y >= HudStyle.TopEdge && button.Position.Y <= HudStyle.TopEdge + 1) &&
                name.Position.X >= button.End.X && (goal is not { } g || g.Position.Y >= button.End.Y && g.Position.Y >= name.End.Y),
                $"button {button}, name {name}, goal {goal}, bar {bar}, line {line}");
        }
        else
        {
            Check($"the message button and the level's name are shown, {when}", false);
        }

        if (!lines || Find<MissionPanel>(hud.GetParent()) is not { } mission)
            return;
        var shown = CornerLines(mission);
        // The issue's exceptions, both at 150 % with the help: always too low at 1280 × 720; at 1440 × 1080 only in the longer
        // languages, while the hint of an order mode shows.
        var tight = large && screen.Size.Y <= 720 && Of("help") != null;
        var mayHide = large && screen.Size.X <= 1440 && Of("help") != null && Of("hint") != null;
        var all = mission.Field.GetNode(MissionPanel.MessagesName).GetChildren().OfType<Label>().Where(l => !l.IsQueuedForDeletion()).ToList();
        // Where no hint of an order mode takes the room, at least one line has it even at the tightest size.
        var room = Of("hint") == null;
        Check($"{(tight || mayHide ? "the newest message lines show" : "all six message lines show")}, {when}",
            all.Count == 6 && (tight ? shown.Count < 6 && (!room || shown.Count > 0) : shown.Count == 6 || mayHide && shown.Count > 0) && all.TakeLast(shown.Count).SequenceEqual(shown),
            $"{shown.Count} of {all.Count}");
        // The room the platoon icons keep for six lines (HudCornerLayout.MessageRoom) counts a line of one row at this height.
        Check($"a message line's row is no higher than the room kept for it, {when}", all.All(l => l.GetLineHeight() <= HudCornerLayout.MessageLineHeight + 0.5f),
            string.Join(", ", all.Select(l => l.GetLineHeight())));

        static bool Near(float a, float b) => MathF.Abs(a - b) <= 1;
    }

    // ------------------------------------------------------------------ goals and message lines that need a state of their own

    private static MissionGoal CornerGoal(int number, string text) => new(900 + number, "", text, true, GoalState.NotAchieved);

    /// <summary>The mission's own goals and <paramref name="extra"/> ones, shown as the script's goals are (<see cref="MissionPanel.ShowGoals"/>), and a short wait for the layout.</summary>
    private async Task CornerSetGoals(MissionPanel mission, IReadOnlyList<MissionGoal> own, IEnumerable<MissionGoal> extra)
    {
        mission.ShowGoals(own.Concat(extra).ToList());
        await Frames(3);
    }

    /// <summary>A text of <paramref name="unit"/> repeated until it is one and a half times as wide as the column of <paramref name="sample"/>: it wraps at every size.</summary>
    private static string CornerWrapping(Label sample, string unit)
    {
        var font = sample.GetThemeFont("font");
        var size = sample.GetThemeFontSize("font_size");
        var text = unit;
        while (font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X < sample.Size.X * 1.5f && text.Length < 4000)
            text += " " + unit;
        return text;
    }

    /// <summary>The gaps between a column of labels' texts, top to bottom (the engine's own measure of each).</summary>
    private static List<float> CornerGaps(List<Label> labels)
    {
        var rects = labels.Select(TextRect).OrderBy(r => r.Position.Y).ToList();
        var gaps = new List<float>();
        for (var i = 1; i < rects.Count; i++)
            gaps.Add(rects[i].Position.Y - rects[i - 1].End.Y);
        return gaps;
    }

    /// <summary>
    /// The hint of an order mode as the limit of the platoon icons, at 150 % in the two smaller windows (a mission, the help shown):
    /// goals are added, one short goal at a time, until one row of icons fits above the lists but none above the hint of the attack
    /// mode. There the icons are exactly one row without an order mode, none (and no "+N" tile) in the attack mode with a list open,
    /// and the row is back after it. The mission's own goals are put back.
    /// </summary>
    private async Task CornerHintLimit(GameHud hud, MissionPanel mission, List<int> ids)
    {
        if (GameSettings.UiScale < 1.5f || GetViewport().GetVisibleRect().Size.X > 1440)
        {
            GD.Print("QA NOTE corners: the hint as the limit of the platoon icons is checked at 150 % in the two smaller windows only");
            return;
        }

        var own = GetTree().CurrentScene.GetNodeOrNull<MissionBridge>("Mission")?.Runtime.Goals;
        if (own == null || hud.PlatoonStrip is not { } strip || hud.Roster is not { } roster)
        {
            GD.Print("QA NOTE corners: the hint as the limit of the platoon icons is not checked, there is no mission script or no strip");
            return;
        }

        await CornerHelp(hud, true);
        hud.Selection.Select(ids);
        hud.ShowPanel(HudPanel.Units);
        await Frames(3);
        hud.BeginAttack();
        await Frames(3);
        var hint = CornerHint(hud);
        var height = hint?.GetGlobalRect().Size.Y ?? 0;
        var armed = hud.Current.Armed.Count > 0 && hud.Mode == HudMode.Attack && hint != null;
        hud.CancelMode(silent: true);
        await Frames(3);
        if (!armed)
        {
            GD.Print("QA NOTE corners: the hint as the limit of the platoon icons is not checked, no armed unit gives an order mode");
            return;
        }

        var gap = HudStyle.Pxf(HudCornerLayout.GapUnits);
        var side = HudPlatoonStrip.IconSide;
        var lists = roster.GetGlobalRect().Position.Y - gap; // where the message lines end without a hint
        var hinted = lists - gap - height; // and with one: above it, which stands a gap above the lists
        var (extra, top) = (0, 0f);
        for (; extra <= 40; extra++)
        {
            await CornerSetGoals(mission, own, Enumerable.Range(0, extra).Select(i => CornerGoal(i, $"QA: an extra goal {i + 1}")));
            top = strip.GetGlobalRect().Position.Y;
            if (top + side > hinted + 1)
                break;
        }

        // A row fits above the lists, none above the hint, and the goals (which end a little above the icons) stay above the hint.
        var reached = top + side > hinted + 1 && top + side <= lists - 1 && top - HudStyle.Pxf(6) <= hinted;
        Check("a state where one row of icons fits above the lists but none above the hint", reached,
            $"{extra} extra goals, the icons begin at {top}, a row ends at {top + side}, limit of the lists {lists}, of the hint {hinted}");
        if (reached)
        {
            bool OneRow() => strip.Icons.Count(i => i.Visible) > 0 && strip.GetGlobalRect().Size.Y <= side + 1;
            Check("without an order mode exactly one row of icons shows", hud.Mode == HudMode.None && OneRow(), $"{strip.Icons.Count(i => i.Visible)} icons, strip {strip.GetGlobalRect()}");
            hud.BeginAttack();
            await Frames(3);
            Check("the attack mode shows its hint", hud.Mode == HudMode.Attack && CornerHint(hud) != null);
            var icons = strip.Icons.Count(i => i.Visible);
            Check("with the hint no icon and no tile shows: not even one row fits above it", icons == 0 && strip.MoreTile is not { Visible: true } && !strip.GetGlobalRect().HasArea(),
                $"{icons} icons, tile {strip.MoreTile?.Visible}, strip {strip.GetGlobalRect()}");
            await CornerPlaces("30 platoons, the hint takes the icons' room", hud, noRoom: true);
            hud.CancelMode(silent: true);
            await Frames(4);
            Check("after the order mode the row of icons is back", hud.Mode == HudMode.None && OneRow(), $"{strip.Icons.Count(i => i.Visible)} icons, strip {strip.GetGlobalRect()}");
        }

        await CornerSetGoals(mission, own, []);
        Check("the mission's own goals are back", CornerGoalLabels(mission).Count == own.Count(g => g.Enabled), $"{CornerGoalLabels(mission).Count} shown, {own.Count(g => g.Enabled)} enabled");
        hud.ShowPanel(HudPanel.Selected);
        await CornerHelp(hud, false);
    }

    /// <summary>
    /// A goal that wraps (more than one line) between two short ones, with platoons and the help hidden and shown: the goals' gaps
    /// are the few pixels the HUD leaves (none covers another) and the platoon icons begin right below the last one. The
    /// mission's own goals are put back.
    /// </summary>
    private async Task CornerWrappedGoal(GameHud hud, MissionPanel mission)
    {
        var own = GetTree().CurrentScene.GetNodeOrNull<MissionBridge>("Mission")?.Runtime.Goals;
        if (own == null || CornerGoalLabels(mission).FirstOrDefault() is not { } sample)
        {
            GD.Print("QA NOTE corners: a wrapping goal is not checked, the mission has no goals");
            return;
        }

        const string unit = "QA wrapping goal";
        await CornerSetGoals(mission, own, [CornerGoal(0, "QA: a short goal"), CornerGoal(1, CornerWrapping(sample, unit)), CornerGoal(2, "QA: another short goal")]);
        foreach (var help in new[] { false, true })
        {
            var with = help ? ", help shown" : ", help hidden";
            await CornerHelp(hud, help);
            await Frames(2);
            var labels = CornerGoalLabels(mission);
            var wrapped = labels.FirstOrDefault(l => l.Text.Contains(unit, StringComparison.Ordinal));
            var at = wrapped == null ? -1 : labels.IndexOf(wrapped);
            Check($"a goal that wraps lies between two short ones{with}", wrapped != null && wrapped.GetLineCount() > 1 && at > 0 && at < labels.Count - 1 && labels.Count == own.Count(g => g.Enabled) + 3,
                $"{wrapped?.GetLineCount()} lines, place {at} of {labels.Count}");
            var gaps = CornerGaps(labels);
            Check($"the goals are a few pixels apart, none over another{with}", gaps.Count > 0 && gaps.All(g => g >= -0.5f && g <= 6), string.Join(" ", gaps));
            var strip = hud.PlatoonStrip?.GetGlobalRect() ?? default;
            if (!strip.HasArea() || labels.Count == 0)
            {
                GD.Print($"QA NOTE corners: the icons below a wrapping goal are not checked{with}: the icons have no room");
                continue;
            }

            var end = labels.Select(TextRect).Max(r => r.End.Y);
            Check($"the platoon icons begin right below the goals{with}", strip.Position.Y >= end - 0.5f && strip.Position.Y <= Mathf.Max(end + HudStyle.Pxf(6), HudStyle.Pxf(92)) + 3,
                $"goals end at {end}, icons {strip}");
        }

        await CornerSetGoals(mission, own, []);
        Check("the mission's own goals are back after the wrapping one", CornerGoalLabels(mission).Count == own.Count(g => g.Enabled), $"{CornerGoalLabels(mission).Count} shown");
        await CornerHelp(hud, false);
    }

    /// <summary>
    /// A message line that wraps (more than one line) lies above the newest, a few pixels from each other; this leaves a seventh
    /// message behind, so it runs last.
    /// </summary>
    private async Task CornerWrappedMessage(GameHud hud, MissionPanel? mission)
    {
        if (mission == null || CornerLines(mission).FirstOrDefault() is not { } sample)
        {
            GD.Print("QA NOTE corners: a wrapping message line is not checked, there is no mission with message lines");
            return;
        }

        await CornerHelp(hud, false);
        hud.ShowPanel(HudPanel.Selected);
        hud.Selection.Select([]);
        const string unit = "QA wrapping line";
        mission.AddMessage(new MissionMessage(0, MessageKind.Console, "", CornerWrapping(sample, unit), null, null));
        mission.AddMessage(new MissionMessage(0, MessageKind.Console, "", "QA: the newest message line", null, null));
        await CornerPlaces("a message line wraps", hud); // no part covers another, the lines among them
        var lines = CornerLines(mission);
        var wrapped = lines.FirstOrDefault(l => l.Text.Contains(unit, StringComparison.Ordinal));
        var at = wrapped == null ? -1 : lines.IndexOf(wrapped);
        Check("a message line that wraps lies above the newest line", wrapped != null && wrapped.GetLineCount() > 1 && at >= 0 && at == lines.Count - 2 && lines[^1].Text.Contains("newest", StringComparison.Ordinal),
            $"{wrapped?.GetLineCount()} lines, place {at} of {lines.Count}");
        var gaps = CornerGaps(lines);
        Check("the message lines are a few pixels apart, none over another", gaps.Count > 0 && gaps.All(g => g >= -0.5f && g <= 6), string.Join(" ", gaps));
    }

    /// <summary>A level name too long for its column is cut with "…", ends within the column and still ends with the frame rate.</summary>
    private async Task CornerLongName()
    {
        var scene = GetTree().CurrentScene;
        if (scene is not Main main || scene.GetNodeOrNull<Label>("Hud/LevelName") is not { } label || scene.GetNodeOrNull<Control>("Hud/Minimap") is not { Visible: true } map)
        {
            GD.Print("QA NOTE corners: a long level name is not checked, no level name or minimap shows");
            return;
        }

        main.QaLevelName = "QA: the name of a level that is far too long for the column left of the command card, as long as a sentence " +
                           "and then some more, so that it does not fit in the widest column either, which is that of the widest window at the smallest size";
        await Frames(4);
        // The column ends where the card's 450 units and a gap each side begin, from the minimap as it stands; the cut name fills it but for one letter.
        var column = Mathf.Floor(map.GetGlobalRect().Position.X - 470 * HudStyle.Scale);
        var right = TextRect(label).End.X;
        var text = label.Text;
        main.QaLevelName = null;
        Check("a level name too long for its column is cut with an ellipsis, ends within the column and still ends with the frame rate",
            text.Contains('…') && text.EndsWith("FPS", StringComparison.Ordinal) && right <= column + 0.5f && right >= column - HudStyle.Pxf(30), $"\"{text}\" ends at {right}, the column at {column}");
        await Frames(4);
        Check("the level's own name is back", !label.Text.StartsWith("QA:", StringComparison.Ordinal), label.Text);
    }

    /// <summary>
    /// Every panel tab opens its panel on a real click and goes back to "Selected" on a second one; its tooltip, as the engine asks
    /// for it, has the tab's title and key.
    /// </summary>
    private async Task CornerTabs(GameHud hud)
    {
        if (hud.PanelTabs is not { } tabs)
        {
            Check("the panel tabs are there", false);
            return;
        }

        hud.ShowPanel(HudPanel.Selected);
        hud.Selection.Select([]);
        await Frames(4);
        foreach (var panel in Enum.GetValues<HudPanel>())
        {
            if (tabs.ButtonOf(panel) is not { } button)
            {
                Check($"the {panel} tab is there", false);
                continue;
            }

            var tip = button._MakeCustomTooltip(button.TooltipText) as Control;
            var texts = tip == null ? new List<string>() : Collect<Label>(tip).Select(l => l.Text).ToList();
            var key = InputBindings.Label(HudRoster.KeyOf(panel));
            Check($"the {panel} tab's tooltip has its title and its key", texts.Contains(HudRoster.Title(panel)) && (key.Length == 0 || texts.Any(t => t.Contains(key, StringComparison.Ordinal))),
                $"title \"{HudRoster.Title(panel)}\", key \"{key}\", texts {string.Join(" | ", texts)}");
            tip?.QueueFree();
            if (panel == HudPanel.Selected)
                continue;
            await DismissMessages();
            await ClickControl(button);
            Check($"a click on the {panel} tab opens its panel", hud.ActivePanel == panel, $"{hud.ActivePanel}");
            await DismissMessages();
            await ClickControl(button);
            Check($"a second click on the {panel} tab goes back to the selection", hud.ActivePanel == HudPanel.Selected, $"{hud.ActivePanel}");
        }

        // The tab of the selection itself closes a list.
        hud.ShowPanel(HudPanel.Units);
        await DismissMessages();
        await ClickControl(tabs.ButtonOf(HudPanel.Selected));
        Check("a click on the selection's tab closes a list", hud.ActivePanel == HudPanel.Selected, $"{hud.ActivePanel}");
        await Frames(2);
    }

    // ------------------------------------------------------------------ windows and history

    /// <summary>The construction center and the research window: the control under the cursor is the window's all over.</summary>
    private async Task CornerWindows(GameHud hud)
    {
        var button = HudMessageLog.Current?.OpenButton;
        var windows = new (string Name, Action Open, Func<Control?> Get, Action Close)[]
        {
            ("the construction center", () => hud.OpenDesigner(), () => Find<UnitDesigner>(hud), () => hud.CloseDesigner()),
            ("the research window", () => hud.OpenResearchTree(), () => hud.ResearchTree, () => hud.CloseResearchTree()),
        };
        var met = 0;
        foreach (var (name, open, get, close) in windows)
        {
            open();
            await Frames(6);
            if (get() is not { Visible: true } window || button == null)
            {
                Check($"{name} opens", false);
                continue;
            }

            await CheckNothingOver($"{name} (corners)", window);
            var both = window.GetGlobalRect().Intersection(button.GetGlobalRect());
            if (both.Size.X > 2 && both.Size.Y > 2)
            {
                met++;
                var hit = UnderCursor(both.GetCenter());
                Check($"where {name} and the message button meet, the window is under the cursor", hit != null && (hit == window || window.IsAncestorOf(hit)), $"{both}, {hit?.Name}");
                await Shot($"window_{met}");
            }

            close();
            await Frames(4);
        }

        // 4:3 at 150 %: the bar lowers the button below the edge where the windows begin.
        if (GetViewport().GetVisibleRect().Size is { X: 1440, Y: 1080 } && GameSettings.UiScale >= 1.5f && button?.Position.Y >= HudStyle.TopEdge)
            Check("a window and the message button meet in this run", met > 0);
    }

    /// <summary>F1 over an open research window leaves it where it is; opened with the help shown, it begins below it and is whole.</summary>
    private async Task CornerResearchHelp()
    {
        var bar = CornerBar(_hud);
        _hud.OpenResearchTree();
        await Frames(6);
        if (_hud.ResearchTree is not { Visible: true } tree || bar == null)
        {
            Check("the research window opens", false);
            return;
        }

        var before = tree.GetGlobalRect();
        await CornerHelp(_hud, true);
        var toasts = Find<HudToasts>(_hud)?.Position.Y ?? 0;
        Check("F1 leaves the open research window where it is", tree.GetGlobalRect().IsEqualApprox(before) && toasts >= bar.HelpBottom, $"{before} → {tree.GetGlobalRect()}, toasts {toasts}, help ends {bar.HelpBottom}");
        _hud.CloseResearchTree();
        await Frames(4);
        _hud.OpenResearchTree();
        await Frames(6);
        var rect = tree.GetGlobalRect();
        Check("opened with the help shown it begins below it, whole and at least 360 units high",
            rect.Position.Y >= bar.HelpBottom && GetViewport().GetVisibleRect().Encloses(rect) && rect.Size.Y >= HudStyle.Pxf(WindowResearchMinHeightUnits) - 1, $"{rect}, help ends {bar.HelpBottom}");
        await Shot("research_help");
        _hud.CloseResearchTree();
        await CornerHelp(_hud, false);
    }

    /// <summary>A click on the button opens the history below the bar, whose buttons stay under the cursor; a new language keeps the number.</summary>
    private async Task CornerHistory(GameHud hud)
    {
        if (HudMessageLog.Current is not { OpenButton: { } button } log || CornerBar(hud) is not { } bar)
        {
            Check("the message button is there", false);
            return;
        }

        if (log.IsOpen)
            log.Close();
        // Nothing unread and the mouse away from the button (its hover would redraw it): only the new entries can bring the number on the screen.
        log.History.MarkRead();
        Motion(GetViewport().GetVisibleRect().Size / 2);
        await Frames(4);
        await DismissMessages(); // a briefing over the button would hide its pixels and take the click
        CheckNumberShown("a read history leaves no number on the button", button, false);
        CheckEnvelopeDrawn("the button draws its envelope, history read", button);
        for (var i = 0; i < 40; i++)
            HudMessageLog.Record(HistoryKind.Note, $"QA note {i}", hud.World);
        await Frames(3);
        var count = button.Count;
        Check("the button shows the number of unread messages", count >= 40 && count == log.History.Unread, $"{count} of {log.History.Unread}");
        await DismissMessages();
        CheckNumberShown("the number of unread messages is on the screen", button, true);
        var language = UiText.Language;
        UiText.Select(language == "en" ? "de" : "en");
        await Frames(6);
        var rebuilt = log.OpenButton;
        Check("in a new language the button is built again and keeps the number", rebuilt != button && rebuilt is { } next && next.IsVisibleInTree() && next.Count == count, $"{count} → {rebuilt?.Count}");
        if (rebuilt != null)
        {
            await DismissMessages();
            CheckNumberShown("the rebuilt button shows the number on the screen", rebuilt, true);
        }

        UiText.Select(language);
        await Frames(6);

        await DismissMessages();
        await ClickControl(log.OpenButton);
        await Frames(4);
        Check("a click opens the history", log.IsOpen && HistoryPanel(log) != null);
        CheckHistoryPlace("", log, bar);
        await Shot("history");

        // The HUD built again while the history is open (a new language): it stays open, whole and clear of the bar's buttons, and
        // its new button closes it.
        UiText.Select(language == "en" ? "de" : "en");
        await Frames(6);
        Check("the history stays open when a new language builds the HUD again", log.IsOpen && HistoryPanel(log) is { Visible: true });
        CheckHistoryPlace(" after a new language", log, bar);
        UiText.Select(language);
        await Frames(6);
        await DismissMessages();
        await ClickControl(log.OpenButton);
        Check("a click on the rebuilt button closes it", !log.IsOpen);
        await DismissMessages();
        await ClickControl(log.OpenButton);
        await Frames(4);
        Check("and opens it again", log.IsOpen);
        await DismissMessages();
        await ClickControl(log.OpenButton);
        Check("a second click closes it", !log.IsOpen);

        // The button built again (a new language) draws its envelope too: read, the mouse away.
        log.History.MarkRead();
        Motion(GetViewport().GetVisibleRect().Size / 2);
        await Frames(4);
        await DismissMessages();
        Check("the button now there is not the first one", log.OpenButton != button);
        if (log.OpenButton is { } last)
            CheckEnvelopeDrawn("the rebuilt button draws its envelope, history read", last);
    }

    /// <summary>
    /// Whether a button of <see cref="HudMessageLog"/> draws its envelope (<see cref="HudIcons.Draw"/> "message"): in the glyph's square
    /// (<see cref="PanelTabButton"/> centres one of 56 % of the button), pixels in the text's colour along its left, right and bottom
    /// edges, where a circle or a letter has none. A picture is needed (none headless) and a mouse away from the button, whose hover
    /// would redraw it: otherwise a note says what was not checked.
    /// </summary>
    private void CheckEnvelopeDrawn(string name, PanelTabButton button)
    {
        var image = GetViewport().GetTexture().GetImage();
        if (image == null || image.IsEmpty() || button.IsHovered())
        {
            GD.Print($"QA NOTE {_scenario}: {name}: not checked, {(button.IsHovered() ? "the mouse is over the button" : "no picture of the screen")}");
            return;
        }

        var rect = button.GetGlobalRect();
        var side = Mathf.Min(rect.Size.X, rect.Size.Y) * 0.56f;
        var glyph = new Rect2(rect.Position + (rect.Size - new Vector2(side, side)) / 2, new Vector2(side, side));
        // The share of the steps along an edge, within a pixel either side of it, that have a pixel in the text's colour.
        float Covered(float across, float from, float to, bool vertical)
        {
            var (hit, steps) = (0, 0);
            for (var along = (int)from; along < (int)to; along++, steps++)
            {
                for (var offset = -1; offset <= 1; offset++)
                {
                    var (x, y) = vertical ? ((int)across + offset, along) : (along, (int)across + offset);
                    if (x < 0 || y < 0 || x >= image.GetWidth() || y >= image.GetHeight())
                        continue;
                    var c = image.GetPixel(x, y);
                    if (Mathf.Abs(c.R - HudStyle.Text.R) <= NumberTolerance && Mathf.Abs(c.G - HudStyle.Text.G) <= NumberTolerance && Mathf.Abs(c.B - HudStyle.Text.B) <= NumberTolerance)
                    {
                        hit++;
                        break;
                    }
                }
            }

            return steps == 0 ? 0 : (float)hit / steps;
        }

        // The sheet's sides run from 0.18 to 0.86 of the square's height; the middle of each is looked at, clear of the corners and the flap.
        var left = Covered(glyph.Position.X, glyph.Position.Y + 0.3f * side, glyph.Position.Y + 0.8f * side, vertical: true);
        var right = Covered(glyph.End.X, glyph.Position.Y + 0.3f * side, glyph.Position.Y + 0.8f * side, vertical: true);
        var bottom = Covered(glyph.Position.Y + 0.86f * side, glyph.Position.X + 0.15f * side, glyph.Position.X + 0.85f * side, vertical: false);
        Check(name, left >= EdgeShare && right >= EdgeShare && bottom >= EdgeShare, $"left {left:0.00}, right {right:0.00}, bottom {bottom:0.00} of the edges in the text's colour, glyph {glyph}");
    }

    /// <summary>The share of an edge's steps that must have a pixel in the text's colour for the edge to be drawn.</summary>
    private const float EdgeShare = 0.8f;

    private PanelContainer? HistoryPanel(HudMessageLog log) =>
        Find<PanelContainer>(log, p => p.Name == "MessagesPanel" && !p.GetParent().IsQueuedForDeletion());

    /// <summary>The open history opens downwards from the button, below the bar's edge and above the lists, and the bar's buttons stay under the cursor.</summary>
    private void CheckHistoryPlace(string when, HudMessageLog log, ResourceBar bar)
    {
        var rect = HistoryPanel(log)?.GetGlobalRect() ?? default;
        Check($"it opens downwards from the button, below the bar's edge and above the lists, whole on the screen{when}", log.OpenButton is { } from && rect.Position.Y >= from.GetGlobalRect().End.Y && rect.Position.Y >= HudStyle.TopEdge &&
            rect.End.Y <= HudCornerLayout.ListsTop(GetViewport().GetVisibleRect().Size.Y, HudStyle.Scale) && GetViewport().GetVisibleRect().Encloses(rect), $"{rect}, button {log.OpenButton?.GetGlobalRect()}");
        // At the button's left edge, and a few pixels below it (the bar's edge where that is lower, the replay bar's end where one shows).
        var origin = log.OpenButton?.GetGlobalRect() ?? default;
        var replay = log.GetParent()?.GetNodeOrNull<Persistence.ReplayBar>(Persistence.ReplayBar.NodeName) is { Visible: true };
        var below = rect.Position.Y - origin.End.Y;
        Check($"it opens at the button's left edge, a few pixels below it{when}", Mathf.Abs(rect.Position.X - origin.Position.X) <= 1 && below >= 0 &&
            (replay || below <= Mathf.Max(HudStyle.TopEdge - origin.End.Y, HudStyle.Pxf(6)) + 1.5f), $"{rect}, button {origin}");
        var missed = new List<string>();
        var buttons = Collect<BaseButton>(bar).Where(b => b.IsVisibleInTree()).ToList();
        foreach (var control in buttons)
        {
            if (UnderCursor(control.GetGlobalRect().GetCenter()) is var hit && hit != control)
                missed.Add($"{control.Name}: {hit?.Name.ToString() ?? "nothing"}");
        }

        Check($"the bar's buttons stay under the cursor with the history open{when}", buttons.Count >= 3 && missed.Count == 0, $"{buttons.Count} buttons, missed {string.Join(", ", missed)}");
    }

    /// <summary>The alliance window (skirmish) begins below the toasts, and those below the help: with the help shown it is still whole on the screen.</summary>
    private async Task CornerAlliances()
    {
        if (DiplomacyPanel.Current is not { CanAct: true } panel || !IsInstanceValid(panel))
        {
            GD.Print("QA NOTE corners: the alliance window is not checked, this game has none to act in (start with --level=_Skirmish8 --player=0 --ai=off)");
            return;
        }

        await CornerHelp(_hud, true);
        PressAction(KeyActions.Alliances);
        var open = await Until(() => panel.IsOpen, 30);
        await Frames(6);
        var rect = All<PanelContainer>(panel).Where(p => p.IsVisibleInTree()).Select(p => p.GetGlobalRect()).OrderByDescending(r => r.Area).FirstOrDefault();
        Check("the alliance window is whole on the screen with the help shown", open && GetViewport().GetVisibleRect().Encloses(rect), $"{rect}");
        await Shot("alliances_help");
        PressAction(KeyActions.Alliances);
        await Frames(4);
        await CornerHelp(_hud, false);
    }
}
