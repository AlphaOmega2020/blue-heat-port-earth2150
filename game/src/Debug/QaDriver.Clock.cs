using Earth2150.Audio;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Formats.Audio;
using Earth2150.Menu;
using Earth2150.Persistence;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "clock" (<c>--level=_Skirmish8 --player=N --ai=off</c>; with <c>--autosave-seconds=8 --save-dir=DIR</c> for
/// the autosave): the speed keys change the tick rate within 25..250 % and show the original's message; the pause key
/// stops the ticks while an order is still given, recorded at the paused tick and carried out on resume; control group
/// 10 on the 0 key; the camera to the selection (Num 0) and the follow camera (End); "select visible" (all, military,
/// civil, air); the autosave writes its slot after the interval and rotates; the music turns to night by the clock and
/// to war when the player is hit; the model animations follow the clock (QaDriver.Animations.cs); units are shown between their
/// last two ticks in frames that run several ticks (QaDriver.Movement.cs). Screenshots: clock_speed,
/// clock_paused, clock_follow, clock_walker_paused.
/// </summary>
public partial class QaDriver
{
    private async Task ClockScenario()
    {
        if (!await RequireGame())
            return;
        var clock = GameClock.Current;
        var session = GameSession.Current;
        Check("game clock attached", clock is { Available: true } && session != null, clock == null ? "none" : $"available {clock.Available}");
        if (clock == null || session == null)
            return;

        await ClockSpeed(clock);
        var squad = SpawnSquad(3, 0);
        Check("test squad", squad.Count == 3, $"{squad.Count}");
        if (squad.Count == 0)
            return;
        await ClockPause(clock, session, squad);
        await ClockGroupsAndCamera(squad);
        await ClockSelectVisible(squad);
        await ClockAutosave(session);
        await ClockMovement(clock);
        await ClockAnimations(clock);
        await ClockMusic(squad);
    }

    /// <summary>Ticks per real second over <paramref name="frames"/> frames.</summary>
    private async Task<double> TickRate(int frames)
    {
        var tick = _world.Tick;
        var start = Time.GetTicksUsec();
        await Frames(frames);
        var seconds = (Time.GetTicksUsec() - start) / 1e6;
        return seconds > 0 ? (_world.Tick - tick) / seconds : 0;
    }

    private List<string> ToastTexts()
    {
        var texts = new List<string>();
        void Walk(Node node)
        {
            if (node is Label label)
                texts.Add(label.Text);
            foreach (var child in node.GetChildren())
                Walk(child);
        }

        foreach (var toasts in Collect<HudToasts>(GetTree().CurrentScene))
            Walk(toasts);
        return texts;
    }

    private static List<T> Collect<T>(Node? root) where T : class
    {
        var list = new List<T>();
        void Walk(Node node)
        {
            if (node is T match)
                list.Add(match);
            foreach (var child in node.GetChildren())
                Walk(child);
        }

        if (root != null)
            Walk(root);
        return list;
    }

    private async Task ClockSpeed(GameClock clock)
    {
        var normal = await TickRate(120);
        for (var i = 0; i < 3; i++)
        {
            Key(InputBindings.PrimaryKey(KeyActions.SpeedUp));
            await Frames(1);
        }

        Check("3 × faster: 175 %", clock.Speed.Rate == 35 && Math.Abs(_view.TimeScale - 1.75) < 1e-9, $"rate {clock.Speed.Rate}, scale {_view.TimeScale}");
        var message = MenuText.T("translateMessageSpeedUp", "Spiel schneller");
        await Frames(1);
        var bar = ShownTopBar;
        Check("the original's message under the top bar", bar?.ShownLine == UiText.F("{0} ({1} %)", message, 175), bar?.ShownLine ?? "no bar");
        Check("the percentage in the top bar", bar?.GameTime.PercentButton.Text == UiText.F("{0} %", 175), bar?.GameTime.PercentButton.Text ?? "no bar");
        Check("no layer over the windows", GetTree().Root.FindChild("ClockLayer", owned: false) == null);
        var fast = await TickRate(120);
        Check("the tick rate follows", fast > normal * 1.4, $"{normal:0.0} → {fast:0.0} ticks per second");
        await Shot("speed");

        for (var i = 0; i < 10; i++)
        {
            Key(InputBindings.PrimaryKey(KeyActions.SpeedUp));
            await Frames(1);
        }

        Check("at most 250 %", clock.Speed.Rate == GameSpeed.MaxRate && Math.Abs(_view.TimeScale - 2.5) < 1e-9, $"{clock.Speed.Rate}");
        for (var i = 0; i < 12; i++)
        {
            Key(InputBindings.PrimaryKey(KeyActions.SpeedDown));
            await Frames(1);
        }

        Check("at least 25 %", clock.Speed.Rate == GameSpeed.MinRate && Math.Abs(_view.TimeScale - 0.25) < 1e-9, $"{clock.Speed.Rate}");
        Key(InputBindings.PrimaryKey(KeyActions.SpeedDefault));
        await Frames(2);
        Check("normal speed key: 100 %", clock.Speed.Rate == GameSpeed.DefaultRate && Math.Abs(_view.TimeScale - 1) < 1e-9 &&
            bar?.GameTime.PercentButton.Text == UiText.F("{0} %", 100),
            $"{clock.Speed.Rate}, {bar?.GameTime.PercentButton.Text}");
    }

    private async Task ClockPause(GameClock clock, GameSession session, List<int> squad)
    {
        var lead = _world.Find(squad[0])!;
        Look(lead, 30);
        _selection.Select(squad);
        await Frames(10);
        Key(InputBindings.PrimaryKey(KeyActions.Pause));
        await Frames(2);
        var pausedTick = _world.Tick;
        var bar = ShownTopBar;
        Check("pause key pauses, the top bar shows it", clock.Paused && _view.TimeScale == 0 && bar is { GameTime.PauseButton.ButtonPressed: true, ShownLine.Length: > 0 }, $"line '{bar?.ShownLine}'");
        await Frames(40);
        Check("no ticks while paused", _world.Tick == pausedTick, $"{pausedTick} → {_world.Tick}");

        // An order while paused: a right click some cells away.
        var from = lead.Position;
        var inputs = session.RecordedInputs;
        var (tx, ty) = (lead.Position.Cell.X + 6, lead.Position.Cell.Y + 4);
        await Click(CellScreen(tx, ty), MouseButton.Right);
        await Frames(20);
        var log = session.Snapshot("qa").Log;
        Check("the order is taken while paused", session.RecordedInputs > inputs && _world.Tick == pausedTick && lead.Position == from,
            $"inputs {inputs} → {session.RecordedInputs}, tick {_world.Tick}");
        Check("recorded at the paused tick", log.Entries.Count > 0 && log.Entries[^1].Tick == pausedTick, log.Entries.Count > 0 ? $"{log.Entries[^1].Tick}" : "none");
        Check("the camera works while paused", await CameraMovesWhilePaused());
        await Shot("paused");

        Key(InputBindings.PrimaryKey(KeyActions.Pause));
        await Frames(90);
        Check("resumed: the order is carried out", !clock.Paused && _world.Tick > pausedTick && lead.Position != from,
            $"tick {pausedTick} → {_world.Tick}, moved {(lead.Position - from).Length.ToFloat():0.00}");
    }

    private async Task<bool> CameraMovesWhilePaused()
    {
        var before = _camera.GlobalPosition;
        _camera.LookAtPoint(before + new Vector3(8, 0, 0), instant: false);
        await Frames(30);
        var moved = _camera.GlobalPosition.DistanceTo(before) > 4;
        _camera.LookAtPoint(before, instant: true);
        return moved;
    }

    private Vector3 SquadCentre(List<int> squad)
    {
        var views = squad.Select(_view.ViewOf).Where(v => v != null).ToList();
        return views.Count == 0 ? Vector3.Zero : views.Aggregate(Vector3.Zero, (sum, v) => sum + v!.GlobalPosition) / views.Count;
    }

    private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();

    private async Task ClockGroupsAndCamera(List<int> squad)
    {
        // Control group 10 on the 0 key.
        _selection.Select(squad);
        Key(InputBindings.PrimaryKey(KeyActions.Group(10)), ctrl: true);
        _selection.Select([]);
        Key(InputBindings.PrimaryKey(KeyActions.Group(10)));
        await Frames(2);
        Check("group 10 (Ctrl+0, 0)", _selection.SelectedIds.Order().SequenceEqual(squad.Order()), Ids());

        // The camera to the selection.
        var centre = SquadCentre(squad);
        _camera.LookAtPoint(centre + new Vector3(30, 0, 25), instant: true);
        await Frames(5);
        Key(InputBindings.PrimaryKey(KeyActions.CameraToSelection));
        await Frames(60);
        Check("Num 0: camera to the selection", Flat(_camera.GlobalPosition, centre) < 2f, $"{Flat(_camera.GlobalPosition, centre):0.0} cells off");

        // The follow camera: on, the squad drives off, the camera keeps up; off again.
        Key(InputBindings.PrimaryKey(KeyActions.CameraFollow));
        await Frames(2);
        Check("follow camera on", _selection.Following && _camera.Follow != null);
        var lead = _world.Find(squad[0])!;
        var target = FreeCells(lead.Position.Cell, 1, 14).FirstOrDefault();
        _selection.IssueOrder(new MoveCommand(_player, squad, target.X, target.Y));
        var start = SquadCentre(squad);
        await FastForward(() => Flat(SquadCentre(squad), start) > 6f, 30, scale: 4);
        await Frames(30);
        Check("the camera follows the moving squad", Flat(SquadCentre(squad), start) > 6f && Flat(_camera.GlobalPosition, SquadCentre(squad)) < 2.5f,
            $"squad moved {Flat(SquadCentre(squad), start):0.0}, camera {Flat(_camera.GlobalPosition, SquadCentre(squad)):0.0} off");
        await Shot("follow");
        Key(InputBindings.PrimaryKey(KeyActions.CameraFollow));
        await Frames(2);
        Check("follow camera off again", !_selection.Following && _camera.Follow == null);
    }

    private async Task ClockSelectVisible(List<int> squad)
    {
        Look(_world.Find(squad[0])!, 40);
        await Frames(20);
        _selection.Select([]);
        Key(InputBindings.PrimaryKey(KeyActions.SelectVisible));
        await Frames(2);
        var all = _selection.SelectedIds.ToList();
        Check("select visible: the squad and no buildings", squad.All(all.Contains) && all.All(id => _world.Find(id) is { IsStructure: false }), Ids());
        Key(InputBindings.PrimaryKey(KeyActions.SelectMilitaryVisible));
        await Frames(2);
        Check("select visible military: armed only", _selection.SelectedIds.Count > 0 && _selection.SelectedIds.All(id => _world.Find(id) is { Stats.Weapons.Count: > 0 }), Ids());
        Key(InputBindings.PrimaryKey(KeyActions.SelectCivilVisible));
        await Frames(2);
        Check("select visible civil: unarmed only", _selection.SelectedIds.All(id => _world.Find(id) is { Stats.Weapons.Count: 0 }), Ids());
        Key(InputBindings.PrimaryKey(KeyActions.SelectAirVisible));
        await Frames(2);
        Check("select visible air: aircraft only", _selection.SelectedIds.All(id => _world.Find(id) is { IsAircraft: true }), Ids());
        Key(InputBindings.PrimaryKey(KeyActions.SelectGroundVisible));
        await Frames(2);
        Check("select visible ground: the squad", squad.All(_selection.SelectedIds.Contains) && _selection.SelectedIds.All(id => _world.Find(id) is { IsAircraft: false }), Ids());
    }

    private async Task ClockAutosave(GameSession session)
    {
        var slot1 = System.IO.Path.Combine(SaveStore.SaveDirectory, AutosaveSlots.FileName(0, SaveStore.SaveExtension));
        if (!SaveStore.IsWritable)
        {
            Check("no autosave under --no-save", session.Autosave() == null && !System.IO.File.Exists(slot1));
            return;
        }

        // A test directory (--save-dir): start from empty slots, so the next autosave goes to slot 1.
        if (SaveStore.IsRedirected)
        {
            for (var slot = 0; slot < AutosaveSlots.Count; slot++)
                System.IO.File.Delete(System.IO.Path.Combine(SaveStore.SaveDirectory, AutosaveSlots.FileName(slot, SaveStore.SaveExtension)));
        }

        var written = await Until(() => System.IO.File.Exists(slot1), 60 * 60);
        var save = written ? SaveStore.Read(slot1) : null;
        Check("autosave writes its first slot after the interval", save is { Kind: SaveGame.KindAutosave } && session.AutosaveClock < 5,
            save == null ? "no file" : $"{save.Name}, tick {save.Ticks}");
        Check("autosave message", ToastTexts().Any(t => t == MenuText.T("translateAutosaveMessage", "Automatisch gespeichert")), string.Join(" | ", ToastTexts()));
        // Two more go to slots 2 and 3, the fourth replaces the oldest (slot 1).
        var paths = new List<string?>();
        for (var i = 0; i < 3; i++)
        {
            await Frames(30); // file times a little apart
            paths.Add(session.Autosave());
        }

        var names = paths.Select(p => p == null ? "-" : System.IO.Path.GetFileName(p)).ToList();
        Check("autosave rotates its slots", names.SequenceEqual(["autosave2.e2save", "autosave3.e2save", "autosave1.e2save"]), string.Join(", ", names));
    }

    private async Task ClockMusic(List<int> squad)
    {
        var director = MusicDirector.Current;
        var music = MusicPlayer.Instance;
        var environment = Atmosphere.EnvironmentController.Instance;
        Check("music director", director != null && music != null && environment != null);
        if (director == null || music == null || environment == null)
            return;

        // The sky and the music follow the simulation's clock in a game (EnvironmentController.OnGameClock): move that clock, not the sky.
        async Task SetClockHour(int hour)
        {
            var dayTick = hour * SimWorld.TicksPerDay / 24;
            _world.Issue(new SetDayClockCommand(_player, _world.DayLengthTicks, TimeOfDay: dayTick));
            await Until(() => _world.ClockStep == dayTick >> 6, 300);
            await Frames(2);
        }

        await SetClockHour(23);
        music.Advance();
        Check("night by the clock: night music", director.Situation == MusicMood.Night && music.Mood == MusicMood.Night,
            $"{director.Situation}, playing {music.Mood} {music.CurrentTrack?.FilePath}");
        await SetClockHour(10);
        music.Advance();
        Check("day again: day music", music.Mood == MusicMood.Day, $"{music.Mood} {music.CurrentTrack?.FilePath}");

        // An enemy tank next to the squad: the hits switch to war at the next check (60 ticks).
        var enemy = _world.Units.Where(u => u.Owner != _player && u.Owner != SimWorld.NeutralOwner && _world.AreHostile(_player, u.Owner)).Select(u => u.Owner).FirstOrDefault(-1);
        var lead = _world.Find(squad[0]);
        var types = CombatBlueprints(_hud.Faction);
        if (enemy < 0 || lead == null || types.Count == 0)
        {
            Check("an enemy to fight", false, $"enemy {enemy}");
            return;
        }

        foreach (var (x, y) in FreeCells(lead.Position.Cell, 2, 3))
            _world.SpawnUnit(types[0], enemy, FixVec2.CellCenter(x, y), 0, RulesAdapter.ForBlueprint(types[0]));
        await FastForward(() => music.Mood == MusicMood.War, 20, scale: 4);
        Check("a hit on the player: war music", music.Mood == MusicMood.War && director.SecondsSinceHit != null,
            $"{music.Mood}, since hit {director.SecondsSinceHit:0.0} s, track {music.CurrentTrack?.FilePath}");
    }
}
