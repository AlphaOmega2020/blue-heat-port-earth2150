using Earth2150.Campaigns;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Menu;
using Earth2150.Mission.Campaigns;
using Earth2150.Persistence;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA part of the campaign scenario: the home base on its own between missions and the globe's mission choice there,
/// and the home base as a second world next to the mission (Campaigns.CampaignWorlds). Checks lockstep ticks, the switch
/// key, the HUD bar, the world map entry and the camera kept per world, with a shot of the HUD in each world.
/// </summary>
public partial class QaDriver
{
    /// <summary>
    /// Waits for the game scene like <see cref="WaitForGame"/>, skipping the campaign videos on the way as a player would
    /// (Esc): with the converted media the intro and chapter videos play before a campaign mission loads.
    /// </summary>
    private async Task<bool> WaitForGameSkippingVideos(int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            if (GetTree().CurrentScene is Main main && main.GetNodeOrNull<World.SimulationView>("Simulation") != null)
                return await WaitForGame(60);
            if (i % 20 == 0 && Find<Audio.CutscenePlayer>(GetTree().Root) is { } video)
            {
                GD.Print("QA NOTE: video skipped");
                video.Skip();
            }

            await Frames(1);
        }

        return await WaitForGame(1);
    }

    /// <summary>Waits for <paramref name="condition"/>, skipping videos on the way as a player would (Esc): the chapter video before a mission.</summary>
    private async Task<bool> UntilSkippingVideos(Func<bool> condition, int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            if (condition())
                return true;
            if (i % 20 == 0 && Find<Audio.CutscenePlayer>(GetTree().Root) is { } video)
            {
                GD.Print("QA NOTE: video skipped");
                video.Skip();
            }

            await Frames(1);
        }

        return condition();
    }

    /// <summary>
    /// The campaign's home base on its own (videos skipped on the way): it runs by itself with its script, "Einsatzgebiet"
    /// under the Earth is disabled with a tooltip, and the switch key keeps the base. Returns its worlds, or null.
    /// </summary>
    private async Task<CampaignWorlds?> HomeBase(string when)
    {
        var loaded = await WaitForGameSkippingVideos(3000);
        var home = loaded ? GetTree().CurrentScene?.GetNodeOrNull<CampaignWorlds>("CampaignWorlds") : null;
        Check($"home base on its own ({when})", home is { HasMission: false } && GameLaunch.Current?.LevelId == home.BaseLevelId,
            home == null ? "no CampaignWorlds node" : $"{home.BaseName}, level {GameLaunch.Current?.LevelId}, mission {home.HasMission}");
        if (home is not { HasMission: false })
            return null;
        var tick = home.BaseWorld.Tick;
        await Frames(30);
        Check($"the base runs ({when})", home.BaseWorld.Tick > tick && home.Link.Ticks > 0, $"tick {tick} → {home.BaseWorld.Tick}");
        var tab = Find<Button>(GetTree().CurrentScene, b => b.Text == UiText.L("Einsatzgebiet") && b.IsVisibleInTree());
        Check($"\"Einsatzgebiet\" disabled without a mission ({when})", tab is { Disabled: true } && tab.TooltipText.Length > 0, tab?.TooltipText.Replace('\n', ' ') ?? "no tab");
        Key(InputBindings.PrimaryKey(KeyActions.SwitchWorld));
        await Frames(20);
        Check($"the switch key stays in the base ({when})", home.BaseShown && !home.HasMission);
        await DismissMessages();
        await Frames(20);
        return home;
    }

    /// <summary>
    /// The globe's mission choice in the base: "Einsatzgebiet wählen" under the Earth opens the world map; an available
    /// mission in its list and "Mission starten" load the mission next to the base, which goes on there. Returns whether
    /// the mission runs.
    /// </summary>
    private async Task<bool> StartMissionOnGlobe(CampaignWorlds home, string? shot)
    {
        var choose = Find<Button>(GetTree().CurrentScene, b => b.Name == "ChooseMission" && b.IsVisibleInTree());
        Check("\"Einsatzgebiet wählen\" under the Earth", choose is { Disabled: false }, choose?.Text ?? "no button");
        if (choose != null)
            await ClickControl(choose);
        else
            Find<HudGlobe>(GetTree().CurrentScene)?.Open();
        var overlay = await WaitFor(() => GetTree().Root.GetNodeOrNull<WorldMapOverlay>("WorldMapOverlay"), 120);
        await Frames(10);
        var available = overlay == null ? null : Find<Button>(overlay, b => b.Text.Contains(UiText.L("verfügbar")) && b.IsVisibleInTree());
        Check("the globe lists an available mission", available != null);
        await ClickControl(available);
        await Frames(30);
        var start = overlay == null ? null : Find<Button>(overlay, b => b.Text == UiText.L("Mission starten") && b.IsVisibleInTree());
        Check("the globe offers \"Mission starten\"", start is { Disabled: false }, available?.Text.Trim() ?? "");
        if (shot != null)
            await Shot(shot);
        if (start is not { Disabled: false })
            return false;
        var baseLevel = home.BaseLevelId;
        var scriptTime = home.Link.BaseRuntime.MissionTime;
        await ClickControl(start);
        var loaded = await UntilSkippingVideos(() => GameLaunch.Current?.LevelId != baseLevel, 3000) && await WaitForGameSkippingVideos(3000);
        var worlds = loaded ? GetTree().CurrentScene?.GetNodeOrNull<CampaignWorlds>("CampaignWorlds") : null;
        Check("the mission loads next to the running base", worlds is { HasMission: true, Link.Continued: true } && worlds.Link.BaseRuntime.MissionTime >= scriptTime,
            $"{GameLaunch.Current?.LevelId}, base script time {scriptTime} → {worlds?.Link.BaseRuntime.MissionTime}");
        return worlds is { HasMission: true };
    }

    private async Task WorldSwitch()
    {
        var worlds = GetTree().CurrentScene?.GetNodeOrNull<CampaignWorlds>("CampaignWorlds");
        Check("home base runs alongside the mission", worlds is { MissionWorld: not null }, worlds == null ? "no CampaignWorlds node" : $"{worlds.MissionName} + {worlds.BaseName}");
        if (worlds?.MissionWorld is not { } missionWorld)
            return;
        // Lockstep: one base tick per mission tick; the carried base's world goes on counting from where it was left.
        Check("both worlds step together", missionWorld.Tick == worlds.Link.Ticks && worlds.BaseWorld.Tick == worlds.Link.BaseTickAtStart + worlds.Link.Ticks,
            $"mission {missionWorld.Tick}, base {worlds.BaseWorld.Tick} (from {worlds.Link.BaseTickAtStart})");
        var missionView = _camera.SaveView();

        // 1. The switch key (default: the key left of 1).
        Key(InputBindings.PrimaryKey(KeyActions.SwitchWorld));
        Check("switch key shows the home base", await Until(() => worlds.BaseShown, 180), $"key {InputBindings.Label(KeyActions.SwitchWorld)}");
        await Frames(45);
        Check("base HUD shown, mission HUD hidden", worlds.BaseHud.IsVisibleInTree() && !_hud.IsVisibleInTree());
        var bounds = new Rect2(0, 0, worlds.BaseWorld.Nav.Width, worlds.BaseWorld.Nav.Height);
        var focus = _camera.SaveView().Focus;
        Check("camera in the base world", bounds.Grow(1).HasPoint(new Vector2(focus.X, focus.Z)), $"focus ({focus.X:0}, {focus.Z:0}) in {bounds.Size}");
        // A replay's view of another player holds in both worlds (no frame between: nothing is shown or remembered for that player).
        if (GameSession.Current is { } session && worlds.MissionView.Fog is { } missionFog && worlds.BaseView.Fog is { } baseFog)
        {
            var other = worlds.LocalPlayer == 0 ? 1 : 0;
            session.ViewAs(other);
            var watched = (missionFog.Player, baseFog.Player);
            session.ViewAs(worlds.LocalPlayer);
            Check("the player watched is the same in both worlds", watched == (other, other) && missionFog.Player == worlds.LocalPlayer && baseFog.Player == worlds.LocalPlayer,
                $"player {other} watched: mission {watched.Item1}, base {watched.Item2}; back: {missionFog.Player}, {baseFog.Player}");
        }
        else
        {
            Check("both worlds have a fog of war", false);
        }

        var baseTick = worlds.BaseWorld.Tick;
        await Frames(30);
        Check("both worlds keep running", worlds.BaseWorld.Tick > baseTick && worlds.BaseWorld.Tick - missionWorld.Tick == worlds.Link.BaseTickAtStart,
            $"mission {missionWorld.Tick}, base {worlds.BaseWorld.Tick}");
        await Shot("base_world");
        await BaseDriving(worlds);
        await BaseUnderground(worlds);

        // 2. Back with the bar under the HUD's Earth.
        var tab = Find<Button>(worlds.GetTree().CurrentScene, b => b.Text == UiText.L("Einsatzgebiet") && b.IsVisibleInTree());
        await ClickControl(tab);
        Check("bar switches back to the mission", await Until(() => !worlds.BaseShown, 180));
        await Frames(45);
        var back = _camera.SaveView().Focus;
        Check("mission camera kept", back.DistanceTo(missionView.Focus) < 2f, $"({back.X:0}, {back.Z:0}) vs ({missionView.Focus.X:0}, {missionView.Focus.Z:0})");
        Check("mission HUD back", _hud.IsVisibleInTree() && !worlds.BaseHud.IsVisibleInTree());
        await Shot("mission_again");

        // 3. The world map's entry, then the key again to come back.
        Find<HudGlobe>(GetTree().CurrentScene)?.Open();
        var overlay = await WaitFor(() => GetTree().Root.GetNodeOrNull<WorldMapOverlay>("WorldMapOverlay"), 120);
        await Frames(10);
        var entry = overlay == null ? null : Find<Button>(overlay, b => b.Name == "SwitchWorld" && b.IsVisibleInTree());
        Check("world map offers the base", entry?.Text.StartsWith(UiText.F("Zur Hauptbasis ({0})", "").TrimEnd('(', ')', ' '), StringComparison.Ordinal) == true, entry?.Text ?? "no entry");
        await ClickControl(entry);
        Check("world map switches to the base", await Until(() => worlds.BaseShown, 180));
        await Frames(30);
        Key(InputBindings.PrimaryKey(KeyActions.SwitchWorld));
        Check("switch key returns to the mission", await Until(() => !worlds.BaseShown, 180));
        await Frames(30);

        // The flight between the two lasts longer than the background alert's cooldown (400 ticks), which both need.
        await BackgroundTunnelLoss(worlds);
        await Transport(worlds);
        await BackgroundAlert(worlds);

        // The original asked before a mission ended ("Mission beenden?", with the resources a secured area sends home):
        // the end button (shown here as if the script had allowed it) asks; "Nein" plays on.
        if (GetTree().CurrentScene?.GetNodeOrNull<World.MissionBridge>("Mission") is { } asked && !asked.Runtime.Ended)
        {
            worlds.SwitchNow(false);
            asked.Runtime.AllowEndMission();
            await Frames(10);
            var end = Find<Button>(GetTree().CurrentScene, b => b.Text == MenuText.T("translateEndMission", "Mission beenden") && b.IsVisibleInTree());
            await ClickControl(end);
            var question = await WaitFor(() => Find<PanelContainer>(GetTree().CurrentScene, p => p.Name == "EndMissionQuestion" && p.IsVisibleInTree()), 60);
            var text = question == null ? "" : string.Join(" ", All<Label>(question).Select(l => l.Text.Replace('\n', ' ')));
            Check("\"Mission beenden\" asks first", question != null && text.Length > 0 && !asked.Runtime.Ended, text);
            await Shot("end_question");
            await ClickControl(question == null ? null : Find<Button>(question, b => b.Name == "No"));
            await Frames(5);
            Check("\"Nein\" plays on", !asked.Runtime.Ended && Find<PanelContainer>(GetTree().CurrentScene, p => p.Name == "EndMissionQuestion" && p.IsVisibleInTree()) == null);
        }

        await WithFog(() => KnownInBothWorlds(worlds, missionWorld));

        // The rest of the mission up to its forced end (--mission-end) at high speed; the debriefing follows.
        if (GetTree().CurrentScene?.GetNodeOrNull<World.MissionBridge>("Mission") is { } bridge && !bridge.Runtime.Ended)
            await FastForward(() => bridge.Runtime.Ended, 600);
    }

    /// <summary>
    /// An enemy tank appears at the home base while the mission is shown: the attack reaches the player as an alert under
    /// the HUD's Earth, and a click on it switches to the base, looking at the attack.
    /// </summary>
    private async Task BackgroundAlert(CampaignWorlds worlds)
    {
        var base_ = worlds.BaseWorld;
        var player = worlds.LocalPlayer;
        var (enemy, blueprint) = player == 1 ? (2, "EDUST1 # EDWCA1") : (1, "UCSUSL1 # UCSWTCH1");
        var target = base_.Units.Where(u => u.Owner == player && u.IsStructure).OrderBy(u => u.Id).First();
        var (x, y) = target.Position.Cell;
        await LeaveBase(worlds, x, y);
        var attacker = base_.ScriptSpawnUnit(blueprint, enemy, x + 5, y + 1);
        var alerted = await FastForward(() => AlertChip() != null, 40, scale: 4);
        // The place kept is read here, while the base is hidden: once shown, its own presenter adds places too. It must be that of
        // an own unit or building an enemy has hit, not of any one near by (a vehicle may have moved on a little).
        var kept = GetTree().CurrentScene?.GetNodeOrNull<Audio.VoicePresenter>("Voices") is { } ring ? ring.Alerts.Newest(ring.AlertTick) : null;
        var keptOff = kept is not { InBase: true } place ? float.MaxValue : base_.Units
            .Where(u => u.Owner == player && u.Layer == place.Layer && base_.Find(u.LastAttackerId) is { } by && base_.AreHostile(by.Owner, player))
            .Select(u => new Vector2((u.Position.X - place.Position.X).ToFloat(), (u.Position.Y - place.Position.Y).ToFloat()).Length())
            .DefaultIfEmpty(float.MaxValue).Min();
        Check("attack on the base reaches the mission view", alerted && !worlds.BaseShown && keptOff <= 1f,
            $"{AlertChip()?.Text ?? "no alert"}, place {(kept is { InBase: true } ? $"{keptOff:0.0} cells from the nearest own unit or building hit" : "missing")}");
        // No more of this attack: the base's own presenter would add places to the list once the base is shown.
        base_.ScriptKillUnit(attacker.Id);
        // The toast names the switch key as the player's keyboard prints it (German: "^" left of 1).
        var key = InputBindings.Label(KeyActions.SwitchWorld);
        var toastMark = UiText.F("{0} (zur Hauptbasis: {1})", "", "").Split(':')[0].Trim(); // "(zur Hauptbasis" in the UI language
        var toast = All<Label>(GetTree().CurrentScene).FirstOrDefault(l => l.Text.Contains(toastMark) && l.IsVisibleInTree());
        Check("alert toast names the switch key", toast != null && key.Length > 0 && toast.Text.Contains(UiText.F("{0} (zur Hauptbasis: {1})", "", key).Trim()), toast?.Text ?? "no toast");
        Check("alert chip shows its whole text", AlertChip() is { ClipText: false, AutowrapMode: not TextServer.AutowrapMode.Off } chip && chip.TooltipText.StartsWith(chip.Text[2..^3].Trim(), StringComparison.Ordinal),
            AlertChip()?.TooltipText.Replace('\n', ' ') ?? "");
        await DismissMessages();
        await Shot("base_alert");
        await ClickControl(AlertChip());
        var clicked = await Until(() => worlds.BaseShown, 180);
        await Frames(30);
        // Cells from the camera's focus to the alert's place.
        float Off() => kept is { } alertPlace
            ? new Vector2(_camera.SaveView().Focus.X - alertPlace.Position.X.ToFloat(), _camera.SaveView().Focus.Z - alertPlace.Position.Y.ToFloat()).Length()
            : float.MaxValue;
        Check("a click on the alert shows the base", clicked && Off() < 2f, $"{(clicked ? "base" : "mission")} shown, {Off():0.0} cells from the alert's place");
        await Shot("base_attacked");
        await LeaveBase(worlds, x, y);

        // Both worlds' alerts are in one list: Space in the mission reaches the base's (behind up to two newer ones).
        for (var press = 0; press < Audio.AlertPlaces.Capacity && !worlds.BaseShown; press++)
        {
            Key(InputBindings.PrimaryKey(KeyActions.JumpToAlert));
            await Until(() => worlds.BaseShown, 60);
        }

        await Frames(45);
        var onSurface = (worlds.BaseLayers == null || LayerView.Active == worlds.BaseLayers) && !LayerView.IsUnderground;
        Check("Space goes to the alert in the base", worlds.BaseShown && Off() < 2f && onSurface,
            $"{(worlds.BaseShown ? "base" : "mission")} shown, {(onSurface ? "surface" : "not the base's surface")}, {Off():0.0} cells from the alert's place");
        worlds.SwitchNow(false);
        await Frames(10);
        await AlertJumpsDuringSwitch(worlds);

        // The message history keeps the alert with its world, and a click on it there switches to the base as well.
        if (HudMessageLog.Current is not { } log)
        {
            Check("message history in the campaign", false);
            return;
        }

        var entry = log.History.NewestFirst.FirstOrDefault(e => e.Kind == HistoryKind.Alert && e.World == HistoryWorld.Base && e.HasLocation);
        Check("message history keeps the base's alert with its world", entry != null, entry?.Line ?? $"{log.History.Count} entries");
        if (entry == null)
            return;
        log.Open();
        await Frames(4);
        await Shot("history");
        if (Find<PanelContainer>(log, p => p.Name == $"Entry{entry.Id}" && p.IsVisibleInTree()) is { } row)
        {
            await ClickControl(row);
            Check("a click on it in the message history shows the base", await Until(() => worlds.BaseShown, 180));
        }
        else
        {
            Check("the base's alert listed in the message history", false);
        }

        log.Close();
        worlds.SwitchNow(false);
        await Frames(10);
    }

    /// <summary>The button of an attack's or a loss's alert, or null (a script message of either world shows in the same place).</summary>
    private Button? AlertChip() => Find<Button>(GetTree().CurrentScene, b => b.Text.StartsWith("⚠", StringComparison.Ordinal) && !b.Text.Contains(UiText.L("Neue Nachricht in der Hauptbasis")) && !b.Text.Contains(UiText.L("Neue Nachricht im Einsatzgebiet")) && b.IsVisibleInTree());

    /// <summary>
    /// Leaves the base's camera in the map corner farthest from a cell, so that only an alert's place brings it there, and
    /// shows the mission.
    /// </summary>
    private async Task LeaveBase(CampaignWorlds worlds, int x, int y)
    {
        worlds.SwitchNow(true);
        var nav = worlds.BaseWorld.Nav;
        _camera.LookAtPoint(new Vector3(x < nav.Width / 2 ? nav.Width - 1 : 1, 0f, y < nav.Height / 2 ? nav.Height - 1 : 1), instant: true);
        worlds.SwitchNow(false);
        await Frames(10);
    }

    /// <summary>
    /// An own vehicle is lost in the base's tunnels while the mission is shown: the background alert (CampaignWorlds) keeps the
    /// place with the tunnels layer (a real event of the base, not a place put into the ring), and both a click on the alert
    /// and Space from the mission show the base on that layer. Skipped with a note when the base has no tunnels view.
    /// </summary>
    private async Task BackgroundTunnelLoss(CampaignWorlds worlds)
    {
        if (worlds.BaseLayers is not { } baseLayers)
        {
            GD.Print("QA NOTE campaign: a loss in the base's tunnels: not checked, the base has no tunnels view");
            return;
        }

        if (GetTree().CurrentScene?.GetNodeOrNull<Audio.VoicePresenter>("Voices") is not { } ring)
        {
            Check("voices of the mission for a loss in the base's tunnels", false);
            return;
        }

        var base_ = worlds.BaseWorld;
        var player = worlds.LocalPlayer;
        var type = base_.Units.FirstOrDefault(u => u.Owner == player && u is { IsAlive: true, IsStructure: false, IsAircraft: false } &&
                                                   u.Stats.Works == WorksKind.None && u.Stats.Movement != Simulation.Navigation.MovementClass.Naval)?.TypeId
                   ?? CombatBlueprints(_hud.Faction).FirstOrDefault();
        var anchor = base_.Units.Where(u => u.Owner == player && u.IsStructure).OrderBy(u => u.Id).FirstOrDefault();
        if (type == null || anchor == null)
        {
            Check("a vehicle for a loss in the base's tunnels", false, $"type {type}, anchor {anchor?.TypeId}");
            return;
        }

        var (x, y) = anchor.Position.Cell;
        await LeaveBase(worlds, x, y);
        var vehicle = base_.ScriptSpawnUnit(type, player, x, y, layer: SimWorld.UndergroundLayer);
        await Frames(5);
        var at = vehicle.Position;
        base_.ScriptKillUnit(vehicle.Id);
        var kept = await FastForward(() => ring.Alerts.Newest(ring.AlertTick) is { InBase: true } found && found.Position == at, 10, scale: 4);
        var newest = ring.Alerts.Newest(ring.AlertTick);
        var place = $"{type} lost at {at.Cell}, place {(newest is { } found ? $"{(found.InBase ? "base" : "mission")} layer {found.Layer}" : "missing")}";
        kept &= newest is { InBase: true, Layer: SimWorld.UndergroundLayer };
        // The base on its tunnels layer with the camera at the loss; then back to the mission, the base as before.
        async Task Arrives(string check)
        {
            await Until(() => worlds.BaseShown, 180);
            await Frames(45);
            var focus = _camera.SaveView().Focus;
            var off = new Vector2(focus.X - at.X.ToFloat(), focus.Z - at.Y.ToFloat()).Length();
            var shown = LayerView.Active == worlds.BaseLayers && LayerView.IsUnderground;
            Check(check, kept && worlds.BaseShown && shown && off < 2f,
                $"{place}, {(worlds.BaseShown ? "base" : "mission")} shown, {(shown ? "the base's tunnels" : "not the base's tunnels")}, {off:0.0} cells off");
            baseLayers.SetUnderground(false, instant: true);
            await LeaveBase(worlds, x, y);
        }

        await DismissMessages();
        await ClickControl(AlertChip());
        await Arrives("a click on the alert goes to a loss in the base's tunnels");
        Key(InputBindings.PrimaryKey(KeyActions.JumpToAlert));
        await Arrives("Space goes to a loss in the base's tunnels");
    }

    /// <summary>
    /// Space pressed again while a world switch is under way: the last place wins (the mission stays shown when it is the
    /// mission's), and a layer dip the mission's tunnels view had started does not stay frozen over the base.
    /// </summary>
    private async Task AlertJumpsDuringSwitch(CampaignWorlds worlds)
    {
        if (GetTree().CurrentScene?.GetNodeOrNull<Audio.VoicePresenter>("Voices") is not { } voices || worlds.MissionWorld is not { } mission)
        {
            Check("voices of the mission for the jumps during a switch", false);
            return;
        }

        var space = InputBindings.PrimaryKey(KeyActions.JumpToAlert);
        Audio.AlertPlace Place(bool inBase, int numerator, int denominator, int layer = SimWorld.SurfaceLayer)
        {
            var nav = (inBase ? worlds.BaseWorld : mission).Nav;
            return new Audio.AlertPlace(inBase, layer, FixVec2.CellCenter(nav.Width * numerator / denominator, nav.Height * numerator / denominator));
        }

        // Two places in the mission, then one in the base (the newest): the first press starts the switch to the base, the
        // next two, two frames apart, ask for the mission's: the switch turns back and the camera goes to the last one.
        var missionPlace = Place(false, 1, 2);
        voices.Alerts.Add(missionPlace, voices.AlertTick, GameClock.TicksPerRealSecond);
        voices.Alerts.Add(Place(false, 1, 4), voices.AlertTick, GameClock.TicksPerRealSecond);
        voices.Alerts.Add(Place(true, 1, 2), voices.AlertTick, GameClock.TicksPerRealSecond);
        Key(space);
        await Frames(2);
        var underway = worlds.Switching && !worlds.BaseShown; // the switch has started and has not reached the base yet
        Key(space);
        await Frames(2);
        var stillMission = !worlds.BaseShown;
        Key(space);
        await Frames(60);
        var focus = _camera.SaveView().Focus;
        var off = new Vector2(focus.X - missionPlace.Position.X.ToFloat(), focus.Z - missionPlace.Position.Y.ToFloat()).Length();
        Check("Space again during the switch goes to the place pressed last", underway && stillMission && !worlds.BaseShown && !worlds.Switching && off < 2f,
            $"after the first press {(underway ? "switching, mission shown" : "not switching or base shown")}, after the second {(stillMission ? "mission" : "base")} shown; at the end {(worlds.BaseShown ? "base" : "mission")} shown, {off:0.0} cells off");

        // The mission is underground, its newest place on the surface: the first press starts a layer dip, the second
        // switches to the base before it is over; the dip, frozen with the mission's view, must not stay over the base.
        if (GetTree().CurrentScene.GetNodeOrNull<World.LayerView>("LayerView") is not { } layers)
        {
            Check("tunnels view of the mission for the jumps during a switch", false);
            return;
        }

        layers.SetUnderground(true, instant: true);
        voices.Alerts.Add(Place(true, 1, 4), voices.AlertTick, GameClock.TicksPerRealSecond);
        voices.Alerts.Add(Place(false, 3, 4), voices.AlertTick, GameClock.TicksPerRealSecond);
        Key(space);
        await Frames(3);
        var dip = layers.GetNodeOrNull<CanvasLayer>("LayerDip")?.GetChildOrNull<ColorRect>(0);
        Key(space);
        // The dip's alpha of the last frame before the base is shown: it must still have been under way then (else the check
        // below proves nothing).
        var dipBefore = dip?.Color.A ?? 0f;
        var switched = worlds.BaseShown;
        for (var frame = 0; frame < 180 && !switched; frame++)
        {
            await Frames(1);
            if (worlds.BaseShown)
                switched = true;
            else
                dipBefore = dip?.Color.A ?? 0f;
        }

        await Frames(45);
        Check("a layer dip under way does not stay over the other world", switched && dip != null && dipBefore > 0f && Mathf.IsZeroApprox(dip.Color.A),
            dip == null ? "no dip overlay" : $"{(switched ? "base" : "mission")} shown, dip alpha {dipBefore:0.00} in the last frame before, {dip.Color.A:0.00} after");
        worlds.SwitchNow(false);
        await Frames(10);

        // Space while the base is shown: the base's own presenter handles it (the mission's is switched off while hidden, see
        // CampaignWorlds.HideMission), and the place in the mission's tunnels takes the player there, on the tunnels layer.
        worlds.SwitchNow(true);
        await Frames(10);
        var tunnelPlace = Place(false, 5, 8, SimWorld.UndergroundLayer);
        voices.Alerts.Add(tunnelPlace, voices.AlertTick, GameClock.TicksPerRealSecond);
        Key(space);
        var reached = await Until(() => !worlds.BaseShown, 180);
        await Frames(45);
        var tunnelFocus = _camera.SaveView().Focus;
        var tunnelOff = new Vector2(tunnelFocus.X - tunnelPlace.Position.X.ToFloat(), tunnelFocus.Z - tunnelPlace.Position.Y.ToFloat()).Length();
        Check("Space in the base reaches the mission's tunnels", reached && World.LayerView.Active == layers && World.LayerView.IsUnderground && tunnelOff < 2f,
            $"{(worlds.BaseShown ? "base" : "mission")} shown, {(World.LayerView.IsUnderground ? "tunnels" : "surface")}, {tunnelOff:0.0} cells off");
        layers.SetUnderground(false, instant: true);
        worlds.SwitchNow(false);
        await Frames(10);
    }

    /// <summary>
    /// The base's underground view: U shows its tunnels (the base's layer switch is the active one while it is shown),
    /// the base minimap's tunnel button is pressed, and a click on it returns to the surface.
    /// </summary>
    private async Task BaseUnderground(CampaignWorlds worlds)
    {
        var layers = worlds.BaseLayers;
        Check("base world has its layer switch, active while shown", layers != null && World.LayerView.Active == layers);
        if (layers == null)
            return;
        var view = _camera.SaveView();
        // Look at the base's tunnels: its lower entrances, else the open tunnel cell nearest to the camera.
        var base_ = worlds.BaseWorld;
        (int X, int Y)? spot = base_.Units.Where(u => u.IsAlive && u.Layer == Simulation.SimWorld.UndergroundLayer).Select(u => u.Position.Cell).FirstOrDefault();
        if (spot is (0, 0))
        {
            spot = null;
            var best = float.MaxValue;
            for (var y = 0; y < base_.Nav.Height; y++)
            {
                for (var x = 0; x < base_.Nav.Width; x++)
                {
                    var d = new Vector2(x - view.Focus.X, y - view.Focus.Z).LengthSquared();
                    if (base_.Underground.IsPassable(x, y) && d < best)
                    {
                        best = d;
                        spot = (x, y);
                    }
                }
            }
        }

        if (spot is { } cell)
        {
            LookCell(cell.X, cell.Y, 22);
            // Nothing of the player's is down there yet: show the tunnels around the spot as a scout would.
            base_.ScriptShowArea(1 << worlds.LocalPlayer, cell.X, cell.Y, 16, 20 * Simulation.SimWorld.TicksPerSecond, Simulation.SimWorld.UndergroundLayer);
        }

        await DismissMessages();
        Key(InputBindings.PrimaryKey(KeyActions.ToggleLayer));
        Check("U shows the base's tunnels", await Until(() => World.LayerView.IsUnderground && layers.Underground, 120),
            spot is { } c ? $"at ({c.X}, {c.Y})" : "no tunnel cell");
        await Frames(40);
        var button = Find<Button>(GetTree().CurrentScene, b => b.Name == "LayerButton" && b.IsVisibleInTree()); // the mission's is hidden
        Check("base minimap's tunnel button pressed", button is { ButtonPressed: true }, button == null ? "no button" : button.Text);
        await Shot("base_underground");
        await ClickControl(button);
        Check("tunnel button returns the base to the surface", await Until(() => !World.LayerView.IsUnderground, 120));
        await Frames(20);
        _camera.RestoreView(view);
        await Frames(10);
    }

    /// <summary>Closes the mission panel's message boxes (briefings of either world) as a player would, with OK.</summary>
    private async Task DismissMessages()
    {
        for (var i = 0; i < 8; i++)
        {
            var ok = All<Button>(GetTree().CurrentScene).FirstOrDefault(b => b.Text == "OK" && b.IsVisibleInTree() && HasAncestor<MissionPanel>(b));
            if (ok == null)
                return;
            await ClickControl(ok);
            await Frames(4);
        }
    }

    private static bool HasAncestor<T>(Node node) where T : Node
    {
        for (var parent = node.GetParent(); parent != null; parent = parent.GetParent())
        {
            if (parent is T)
                return true;
        }

        return false;
    }

    /// <summary>
    /// A unit a script keeps (the LC hero is the base script's unit 0): the flights leave it at home, since a unit left in
    /// the mission area when it ends is lost, and the LC base script then ends the campaign (CSKilled), as in the original.
    /// </summary>
    private static bool IsScriptUnit(Simulation.SimWorld world, int id) =>
        world.ScriptingIfPresent?.Players.Any(p => p.ScriptUnits.Any(s => s.Value == id)) == true;

    private static bool IsZone(Simulation.Units.Unit u) =>
        u is { IsAlive: true, UnderConstruction: false, Stats.Structure.Role: Simulation.Units.StructureRole.LandingZone };

    /// <summary>The visible transporter models of one world's presenter (0 the mission, else the base).</summary>
    private List<Node3D> Transporters(bool inBase) =>
        All<Node3D>(GetTree().CurrentScene).Where(n => n.Name.ToString().StartsWith("Transporter_", StringComparison.Ordinal) && n.IsVisibleInTree() &&
                                                      n.GetParent() is Campaigns.TransporterPresenter p && (p.WorldNumber != 0) == inBase).ToList();

    /// <summary>
    /// Clicks one of the transport bar's buttons by its text; returns whether it was there, enabled and took the press.
    /// <paramref name="whileHeld"/> runs while the button is held; with <paramref name="hold"/> the bar refreshes after it and
    /// before the release, else the release follows at once.
    /// </summary>
    private async Task<bool> ClickBar(string text, bool hold = false, Action? whileHeld = null)
    {
        // A button the bar shows gets its place a frame later.
        await BarRefresh();
        Button? button = null;
        await Until(() => (button = Find<Button>(GetTree().CurrentScene, b => b.Text == text && b.IsVisibleInTree())) is { Disabled: false }, 120);
        await Frames(3);
        if (button is not { Disabled: false })
        {
            var buttons = All<Button>(GetTree().CurrentScene).Where(b => b.IsVisibleInTree() && b.GetParent() is Campaigns.WorldSwitchBar).Select(b => $"{b.Text}{(b.Disabled ? " (off)" : "")}");
            GD.Print($"QA NOTE {_scenario}: no button \"{text}\" to click ({(button == null ? "not shown" : "disabled")}; the bar shows: {string.Join(", ", buttons)})");
            return false;
        }

        var pressed = false;
        void Pressed() => pressed = true;
        button.ButtonDown += Pressed;
        var at = button.GetGlobalRect().GetCenter();
        Motion(at);
        MouseButtonEvent(at, MouseButton.Left, true);
        try
        {
            await Frames(1);
            whileHeld?.Invoke();
            if (hold)
            {
                await BarRefresh();
                at = button.GetGlobalRect().GetCenter(); // the bar may have moved it: the release is on the button
                Motion(at, MouseButtonMask.Left);
            }
        }
        finally
        {
            MouseButtonEvent(at, MouseButton.Left, false);
            button.ButtonDown -= Pressed;
        }

        await Frames(3);
        return pressed;
    }

    /// <summary>Waits until the transport bar has refreshed at least once (in real time, as it does).</summary>
    private async Task BarRefresh()
    {
        var until = Time.GetTicksMsec() / 1000.0 + Campaigns.WorldSwitchBar.RefreshSeconds;
        while (Time.GetTicksMsec() / 1000.0 < until)
            await Frames(1);
        await Frames(1); // the frame that ends the wait has not reached the bar yet
    }

    /// <summary>
    /// A transporter flight: the mission gets a landing zone (placed like a player would, it assembles itself). At the
    /// base, "5000 ein" on the landing zone puts credits on board its transporter; two armed units of the base are sent
    /// with the bar's "✈ … zum Einsatzgebiet" button. The transporter comes down over the base's landing zone, loads
    /// them, takes off and flies out of the map (shots); in the mission one flies in with "Restzeit" counting down over
    /// the landing zone, lands and unloads them (shots), with the credits on board, which "5000 aus" pays out there.
    /// </summary>
    private async Task Transport(CampaignWorlds worlds)
    {
        var mission = worlds.MissionWorld!;
        var player = worlds.LocalPlayer;
        if (!mission.HasLandingZone(player))
        {
            var blueprint = World.RulesAdapter.BuildingBlueprint(Faction(player) + "BLZ", []);
            var start = mission.Units.Where(u => u.Owner == player && u.IsStructure).Select(u => u.Position.Cell).FirstOrDefault(
                mission.Units.Where(u => u.Owner == player).Select(u => u.Position.Cell).FirstOrDefault());
            (int X, int Y, List<(int X, int Y)> Cells)? site = null;
            for (var r = 4; r < 30 && site == null; r++)
            {
                foreach (var (x, y) in Ring(start, r))
                {
                    var cells = World.LevelLoader.FootprintCells(blueprint, x, y, 64);
                    var ring = cells.SelectMany(c => new[] { (c.X - 1, c.Y), (c.X + 1, c.Y), (c.X, c.Y - 1), (c.X, c.Y + 1), c }).Distinct();
                    if (ring.All(c => mission.Nav.InBounds(c.Item1, c.Item2) && mission.Nav.IsPassable(c.Item1, c.Item2) && !mission.Nav.IsOccupied(c.Item1, c.Item2)))
                    {
                        site = (x, y, cells);
                        break;
                    }
                }
            }

            Check("free site for a landing zone in the mission", site != null);
            if (site is not { } s)
                return;
            mission.Issue(new Simulation.BuildCommand(player, [], blueprint, s.X, s.Y, World.LevelLoader.SimHeading(64)));
            var built = await FastForward(() => mission.HasLandingZone(player), 240);
            Check("landing zone built in the mission", built, $"({s.X}, {s.Y})");
            if (!built)
                return;
        }

        if (worlds.Link.Routes != null)
        {
            await TransportOriginal(worlds); // the original's one transporter (QaDriver.Transporter.cs)
            return;
        }

        worlds.SwitchNow(true);
        await Frames(10);
        var baseWorld = worlds.BaseWorld;
        var baseZone = baseWorld.Units.Where(u => IsZone(u) && u.Owner == player).OrderBy(u => u.Id).FirstOrDefault();
        Check("the base has a landing zone", baseZone != null);
        if (baseZone == null)
            return;

        // Credits on board: the landing zone's "5000 ein".
        baseWorld.SetMoney(player, Math.Max(baseWorld.Player(player).Money, 12000));
        worlds.ShownSelection?.Select([baseZone.Id]);
        var money = baseWorld.Player(player).Money;
        var stored = await ClickBar(TransporterText.Lan("translateCommandGetMoneyToTransporter", "5000 ein")) && await Until(() => baseWorld.TransporterCredits(player) == 5000, 60);
        Check("\"5000 ein\" puts credits on board the base's transporter", stored && Math.Abs(baseWorld.Player(player).Money - (money - 5000)) <= 1000, // the base earns meanwhile (LC)
            $"on board {baseWorld.TransporterCredits(player)}, money {money} → {baseWorld.Player(player).Money}");
        Look(baseZone, 26);
        await DismissMessages();
        await Frames(20);
        await Shot("zone_credits");

        var units = baseWorld.Units.Where(u => u.Owner == player && !u.IsStructure && u.Weapons.Count > 0 && !IsScriptUnit(baseWorld, u.Id)).OrderBy(u => u.Id).Take(2).Select(u => u.Id).ToList();
        worlds.ShownSelection?.Select(units);
        await BarRefresh();
        await Frames(3);
        var fly = Find<Button>(GetTree().CurrentScene, b => b.Text.StartsWith("✈", StringComparison.Ordinal) && b.IsVisibleInTree());
        Check("transport order offered for the selection", fly is { Disabled: false }, fly == null ? "no button" : $"{fly.Text}: {fly.TooltipText}");
        await ClickControl(fly);
        Check("units drive to the base's landing zone", await Until(() => baseWorld.Travelling.Count > 0, 60), $"{baseWorld.Travelling.Count} travelling");
        await Shot("transport_order");

        // The transporter comes down over the base's landing zone and loads; then it takes off and flies out of the map.
        worlds.ShownSelection?.Select([]);
        Look(baseZone, 22);
        var before = worlds.Link.UnitsTransported;
        CampaignFlight? Flight() => worlds.Link.Flights.FirstOrDefault(f => f.Owner == player && f.Source != 0 && f.Credits == 0);
        await FastForward(() => Flight() != null && Transporters(inBase: true).Count > 0, 40, scale: 2);
        await FastForward(() => false, 3, scale: 1);
        Check("a transporter comes down over the base's landing zone", Transporters(inBase: true).Count > 0, $"flight {(Flight() == null ? "none" : "loading")}");
        await DismissMessages();
        await Shot("transporter_loading");
        var takeOff = await FastForward(() => Flight() is { Airborne: true }, 40, scale: 2);
        await FastForward(() => false, 1.6, scale: 1);
        await DismissMessages();
        Check("the transporter takes off with the units and the credits on board", takeOff && Flight() is { CreditsOnBoard: 5000 } && Transporters(inBase: true).Count > 0,
            Flight() is { } f ? $"{f.Units.Count} units, {f.CreditsOnBoard} CR" : "no flight");
        await Shot("transporter_takeoff");
        await TransporterOfThePlayerWatched(worlds, "the transporter taking off", () => Transporters(inBase: true).Count > 0);

        // In the mission: "Restzeit" over the landing zone, the transporter flies in and lands as the units land.
        worlds.SwitchNow(false);
        await Frames(10);
        var missionZone = mission.Units.Where(u => IsZone(u) && u.Owner == player).OrderBy(u => u.Id).First();
        Look(missionZone, 22);
        await DismissMessages();
        var flight = Flight();
        await FastForward(() => Flight() is not { } f || f.Arrives - worlds.Link.Ticks <= 22, worlds.Link.FlightTicks / (double)Simulation.SimWorld.TicksPerSecond + 60);
        var remaining = Find<Label3D>(GetTree().CurrentScene, l => l.Text.Contains(TransporterText.Lan("translateBuildingLandingTimeLong", "Restzeit").TrimEnd(' ', ':')) && l.IsVisibleInTree());
        Check("the mission's landing zone shows \"Restzeit m - ss\"", remaining != null, remaining?.Text.Replace('\n', ' ') ?? "no label");
        await TransporterOfThePlayerWatched(worlds, "\"Restzeit\" over the landing zone", RemainingTimeShown);
        Check("a transporter flies in to the mission's landing zone", Transporters(inBase: false).Count > 0);
        await DismissMessages();
        await Shot("transporter_landing");
        var landed = await FastForward(() => worlds.Link.UnitsTransported >= before + units.Count, 30, scale: 1);
        Check("transporter landed them in the mission area", landed, $"{worlds.Link.UnitsTransported - before} of {units.Count} after {worlds.Link.FlightTicks / Simulation.SimWorld.TicksPerSecond} s flight");
        await FastForward(() => false, 1.5, scale: 1);
        await DismissMessages();
        await Shot("transporter_unloading");

        // The credits came along on board: "5000 aus" at the mission's landing zone pays them out.
        Check("the credits arrived on board in the mission", mission.TransporterCredits(player) == 5000 && flight != null, $"{mission.TransporterCredits(player)} CR on board");
        worlds.ShownSelection?.Select([missionZone.Id]);
        money = mission.Player(player).Money;
        var paid = await ClickBar(TransporterText.Lan("translateCommandPutMoneyFromTransporter", "5000 aus")) && await Until(() => mission.TransporterCredits(player) == 0, 60);
        Check("\"5000 aus\" pays them out in the mission", paid && Math.Abs(mission.Player(player).Money - (money + 5000)) <= 1000, $"money {money} → {mission.Player(player).Money}");
        worlds.ShownSelection?.Select([]);
        if (mission.Units.Where(u => u.Owner == player && !u.IsStructure).OrderByDescending(u => u.Id).FirstOrDefault() is { } arrived)
            Look(arrived, 30);
        await Frames(30);
        await Shot("transport_landed");
    }

    private string Faction(int player) => _world.Units.Where(u => u.Owner == player).Select(u => UI.HudCatalog.FactionOf(u.TypeId).ToString()).FirstOrDefault() ?? "ED";

    // ------------------------------------------------------------------------------------------------ the base goes on

    /// <summary>What the base is busy with when it is taken along, and the clocks then.</summary>
    private sealed class BaseActivity
    {
        public int Builder;
        public readonly List<int> Pieces = [];
        public int Finished;
        public int Topic = -1;
        /// <summary>How much of the topic is done (its time done over its whole time, SimWorld.ResearchPayment).</summary>
        public double Progress;
        public int Seconds = -1;
        public float? Hour;
    }

    /// <summary>
    /// Before the mission starts: a builder of the base on its own gets two long wall lines (the second queued) and the
    /// research a topic, so the base is busy when it is taken along (LC builds by delivery: no builder, research only).
    /// </summary>
    private async Task<BaseActivity> KeepBaseBusy(CampaignWorlds home)
    {
        var activity = new BaseActivity();
        var world = home.BaseWorld;
        var player = home.LocalPlayer;
        world.SetMoney(player, world.Player(player).Money + 30000);
        var builder = world.Units.Where(u => u is { IsAlive: true, IsStructure: false, Layer: 0, Stats.CanBuild: true } && u.Owner == player).OrderBy(u => u.Id).FirstOrDefault();
        if (builder?.Stats.Builder?.Wall is not { } wall)
        {
            GD.Print($"QA NOTE {_scenario}: no builder with a wall in the base");
        }
        else
        {
            foreach (var r in RulesAdapter.ForBlueprint(wall).RequiredResearch)
                world.GrantResearch(player, r);
            bool Free((int X, int Y) a, (int X, int Y) b) => world.PlanWall(player, a, b, wall) is { CanBuild: true } plan && plan.Pieces.All(p => p.Valid);
            int Pieces() => world.Units.Count(u => u.Owner == player && u.Stats.Works == WorksKind.Wall && u.UnderConstruction);
            // Enough wall lines (queued one after the other) to keep the builder at work across the whole round trip.
            var ticks = Math.Max(RulesAdapter.ForBlueprint(wall).BuildTicks, 1);
            var lines = 0;
            for (var length = 31; lines < 10 && Pieces() * ticks < 240 * SimWorld.TicksPerSecond && length >= 7;)
            {
                if (FindLine(builder.Position.Cell, length, Free, 45, minRadius: 5) is not { } l)
                {
                    length -= 4;
                    continue;
                }

                var before = Pieces();
                world.Issue(new BuildWallCommand(player, [builder.Id], l.A, l.B, Queue: lines > 0));
                await Until(() => Pieces() > before, 60); // placed with the next tick (the pieces take their cells)
                lines++;
            }

            if (lines > 0)
            {
                var working = await FastForward(() => builder.Order == UnitOrder.Build && world.Find(builder.BuildSiteId) is { UnderConstruction: true } site &&
                                                      site.BuildProgress > Simulation.Math.Fix.Zero, 120, scale: 4);
                activity.Builder = builder.Id;
                activity.Pieces.AddRange(world.Units.Where(u => u.Owner == player && u.Stats.Works == WorksKind.Wall && u.UnderConstruction).Select(u => u.Id));
                activity.Finished = 0;
                Check("a builder in the base works on wall lines for minutes", working && activity.Pieces.Count * ticks >= 200 * SimWorld.TicksPerSecond,
                    $"{lines} lines, {activity.Pieces.Count} pieces of {ticks} ticks, builder {builder.Order} on {builder.BuildSiteId}");
                Look(builder, 16);
                await Frames(20);
                await Shot("base_builder_before");
            }
        }

        if (Enum.TryParse<ParFaction>(Faction(player), out var faction) &&
            UI.HudCatalog.ResearchTopics(world, faction).FirstOrDefault(t => world.CanResearch(player, t.Id)) is { } topic &&
            world.Units.Any(u => u is { IsAlive: true, UnderConstruction: false, Stats.Structure.Role: StructureRole.ResearchCenter } && u.Owner == player))
        {
            world.Issue(new ResearchCommand(player, topic.Id));
            var researching = await FastForward(() => world.Player(player).Research is { Started: true } r && r.Queue.Contains(topic.Id) && r.DoneOf(topic.Id) > 0, 30, scale: 4);
            Check("the base researches a topic", researching, $"topic {topic.Id}");
            activity.Topic = topic.Id;
        }
        else
        {
            GD.Print($"QA NOTE {_scenario}: nothing to research in the base now ({Faction(player)}: " +
                     $"{world.Units.Count(u => u is { IsAlive: true, UnderConstruction: false, Stats.Structure.Role: StructureRole.ResearchCenter } && u.Owner == player)} research centres, " +
                     $"{(Enum.TryParse<ParFaction>(Faction(player), out var f) ? UI.HudCatalog.ResearchTopics(world, f).Count(t => world.CanResearch(player, t.Id)) : -1)} topics open)");
        }

        activity.Seconds = Find<HudClock>(GetTree().CurrentScene)?.ShownSeconds ?? -1;
        activity.Hour = Atmosphere.EnvironmentController.Instance?.Hour;
        if (activity.Topic >= 0)
            activity.Progress = world.Player(player).Research.DoneOf(activity.Topic);
        return activity;
    }

    /// <summary>
    /// The base goes on from where it was taken along (WorldSnapshot version 3): the builder still works on its wall lines
    /// (as far along as before or further), the research goes on, and the day and the campaign's game time go on.
    /// </summary>
    private async Task BaseWentOn(CampaignWorlds worlds, BaseActivity activity, string when)
    {
        var world = worlds.BaseWorld;
        var player = worlds.LocalPlayer;
        if (activity.Builder != 0)
        {
            var builder = world.Find(activity.Builder);
            var finished = activity.Pieces.Count(id => world.Find(id) is { IsAlive: true, UnderConstruction: false });
            var site = builder == null ? null : world.Find(builder.BuildSiteId);
            var building = builder is { Order: UnitOrder.Build } && site is { UnderConstruction: true } && activity.Pieces.Contains(site.Id);
            Check($"the builder goes on with the wall ({when})", building && finished >= activity.Finished,
                $"builder {builder?.Order} on {builder?.BuildSiteId} ({(site == null ? "none" : $"{site.TypeId} {site.BuildProgress}")}), {finished} of {activity.Pieces.Count} pieces finished (before {activity.Finished})");
            activity.Finished = finished;
        }

        if (activity.Topic >= 0)
        {
            var research = world.Player(player).Research;
            // A change in the research centres truncates the times a little (SimWorld.ResearchPayment): a hair of slack.
            var done = research.DoneOf(activity.Topic);
            var goesOn = research.Completed.Contains(activity.Topic) || (research.IsStarted(activity.Topic) && done >= activity.Progress - 0.01);
            Check($"the research goes on ({when})", goesOn, $"topic {activity.Topic}: done {activity.Progress:0.000} → {done:0.000}, completed {research.Completed.Contains(activity.Topic)}");
            activity.Progress = done;
        }

        await Frames(10);
        var seconds = Find<HudClock>(GetTree().CurrentScene)?.ShownSeconds ?? -1;
        Check($"the campaign's game time goes on ({when})", seconds >= activity.Seconds && activity.Seconds > 0, $"{activity.Seconds} s → {seconds} s");
        var hour = Atmosphere.EnvironmentController.Instance?.Hour;
        if (activity.Hour is { } before && hour is { } now)
        {
            var difference = Mathf.Abs(Mathf.PosMod(now - before + 12f, 24f) - 12f);
            Check($"the day goes on ({when})", difference < 0.75f, $"{before:0.00} h → {now:0.00} h");
        }

        activity.Seconds = seconds;
        activity.Hour = hour;
    }

    /// <summary>The clocks when the mission ends (the base is back from here).</summary>
    private void TakeClocks(BaseActivity activity)
    {
        activity.Seconds = Find<HudClock>(GetTree().CurrentScene)?.ShownSeconds ?? activity.Seconds;
        activity.Hour = Atmosphere.EnvironmentController.Instance?.Hour ?? activity.Hour;
    }
}
