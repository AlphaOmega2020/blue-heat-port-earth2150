using Earth2150.Controls;
using Earth2150.Persistence;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "messages" (start with a mission level, e.g. <c>--level=!211</c>): the message history ("Nachrichten und
/// Meldungen", <see cref="HudMessageLog"/>) keeps the mission's message from command and an alert with its place (an
/// own unit lost away from the view); its key and its HUD button open it, newest first; the key and Esc close it (Esc
/// without opening the pause menu); a click on the alert moves the camera there and a click on the message shows its
/// whole text; open, it takes the wheel over itself, closed it takes nothing (the wheel zooms where it was); a save loaded
/// again brings the history back. Screenshots: messages_open, messages_jump, messages_text.
/// </summary>
public partial class QaDriver
{
    private async Task MessagesScenario()
    {
        if (!await RequireGame())
            return;
        var log = HudMessageLog.Current;
        Check("message history button in the HUD", log?.OpenButton is { } shown && shown.IsVisibleInTree(), log == null ? "no history" : "");
        if (log?.OpenButton is not { } button)
            return;
        Check("history closed at the start", !log.IsOpen);
        var key = InputBindings.PrimaryKey(KeyActions.MessageHistory);

        // The mission's message from command.
        HistoryEntry? message = null;
        var mission = GetTree().CurrentScene.GetNodeOrNull<MissionBridge>("Mission");
        if (mission != null)
            await FastForward(() => (message = log.History.NewestFirst.FirstOrDefault(e => e.Kind == HistoryKind.Message)) != null, 120, scale: 8);
        Check("message from command kept", message != null, mission == null ? "no mission script (start with a campaign level)" : $"{log.History.Count} entries");
        await DismissMessages();

        // An alert with a place: an own unit away from the view is lost.
        var victim = SpawnSquad(1, 0).FirstOrDefault();
        await Frames(10);
        HistoryEntry? alert = null;
        Vector3 at = default;
        if (_world.Find(victim) is { } unit)
        {
            var place = _view.ToWorld(unit.Position);
            var b = _camera.Bounds;
            var far = new[] { b.Position, b.End, new Vector2(b.Position.X, b.End.Y), new Vector2(b.End.X, b.Position.Y) }
                .MaxBy(c => c.DistanceTo(new Vector2(place.X, place.Z)));
            _camera.LookAtPoint(new Vector3(far.X, 0, far.Y) * 0.8f + place * 0.2f, 40);
            var last = log.History.Newest?.Id ?? 0;
            _world.ScriptKillUnit(victim);
            await Until(() => (alert = log.History.NewestFirst.FirstOrDefault(e => e.Id > last && e.Kind == HistoryKind.Alert && e.HasLocation)) != null, 120);
            at = alert?.At ?? place;
        }

        await Frames(2);
        Check("alert with its place kept", alert != null, alert == null ? $"unit {victim}" : $"{alert.Line} at {alert.At}");
        Check("button counts the new entries", log.History.Unread > 0 && button.Text == $"✉ {log.History.Unread}", button.Text);

        // The key opens it: newest first, the alert above the message.
        Key(key);
        await Frames(4);
        Check("key opens the history", log.IsOpen);
        var lines = RowLines(log);
        var alertRow = alert == null ? -1 : lines.FindIndex(l => l.Contains(alert.Line));
        var messageRow = message == null ? -1 : lines.FindIndex(l => l.Contains(message.Line));
        Check("lists the message and the alert, newest first", alertRow >= 0 && messageRow > alertRow, $"{lines.Count} rows; alert {alertRow}, message {messageRow}");
        Check("opening marks them read", log.History.Unread == 0 && button.Text == "✉", button.Text);
        // Nothing of the mission's message lines (under the panel) shows while it is open.
        Check("the mission's message lines give way while it is open", MissionLogLines().Count == 0, string.Join(" | ", MissionLogLines()));
        await Shot("open");
        if (Find<PanelContainer>(log, p => p.Name == "MessagesPanel") is { } panelControl && Crop(panelControl) is { } panelCrop && Crop(button) is { } buttonCrop)
            SaveStrip([panelCrop, buttonCrop], "panel");

        // Open, the wheel over it scrolls the list, not the camera.
        var panelRect = Find<PanelContainer>(log, p => p.Name == "MessagesPanel")?.GetGlobalRect() ?? default;
        var distance = _camera.Distance;
        await Wheel(panelRect.GetCenter(), 4);
        Check("open, it keeps the wheel from the camera", Mathf.IsEqualApprox(_camera.Distance, distance), $"{distance:0.0} → {_camera.Distance:0.0}");

        Key(key);
        await Frames(3);
        Check("key closes it", !log.IsOpen);
        Check("the mission's message lines come back", mission == null || MissionLogLines().Count > 0, $"{MissionLogLines().Count} lines");

        // Closed, it takes nothing where it was: the wheel zooms there.
        await Wheel(panelRect.GetCenter(), 3);
        Check("closed, the game gets the input where it was", !Mathf.IsEqualApprox(_camera.Distance, distance), $"{distance:0.0} → {_camera.Distance:0.0}");

        // The HUD button opens it; its tooltip names the key.
        await ClickControl(button);
        await Frames(3);
        var label = InputBindings.Label(KeyActions.MessageHistory);
        Check("button opens the history", log.IsOpen);
        Check("button tooltip names the key", label.Length > 0 && button.TooltipText.Contains($"({label})"), button.TooltipText.Split('\n')[0]);

        // Esc closes it, and only it.
        Key(Godot.Key.Escape);
        await Frames(4);
        Check("Esc closes it without the pause menu", !log.IsOpen && !GetTree().Paused, $"open {log.IsOpen}, paused {GetTree().Paused}");

        // A click on the alert moves the camera there.
        Key(key);
        await Frames(4);
        if (alert != null && RowOf(log, alert) is { } row)
        {
            var before = _camera.GlobalPosition;
            await ClickControl(row);
            await Frames(70);
            var focus = _camera.GlobalPosition;
            var off = new Vector2(focus.X - at.X, focus.Z - at.Z).Length();
            Check("click on the alert moves the camera there", off < 3f && new Vector2(focus.X - before.X, focus.Z - before.Z).Length() > 10f,
                $"alert {at.X:0.0},{at.Z:0.0}, camera {before.X:0.0},{before.Z:0.0} → {focus.X:0.0},{focus.Z:0.0}");
            await Shot("jump");
        }
        else
        {
            Check("alert row to click", false);
        }

        // A click on the message shows its whole text.
        if (message != null && RowOf(log, message) is { } messageRowControl)
        {
            await ClickControl(messageRowControl);
            await Frames(4);
            var full = RowOf(log, message) is { } opened ? Find<Label>(opened, l => l.Name == "FullText") : null;
            Check("click on the message shows its whole text", full != null && message.Text != null && full.Text == message.Text,
                full == null ? "no text" : $"{full.Text.Length} characters");
            await Shot("text");
        }
        else
        {
            Check("message row to click", false);
        }

        Key(key);
        await Frames(3);

        // A save loaded again brings the history back.
        if (GameSession.Current is not { } session)
        {
            Check("game session for the save", false);
            return;
        }

        var saved = log.History.NewestFirst.Select(e => e.Line).ToList();
        var save = SaveGame.FromJson(session.Snapshot("QA messages").ToJson());
        Check("save carries the history", save.Messages != null && saved.Count > 0, $"{saved.Count} entries");
        if (!GameSession.Load(GetTree(), save, watch: false, out var problem))
        {
            Check("save loads", false, problem ?? "");
            return;
        }

        var loaded = await Until(() => HudMessageLog.Current is { } next && next != log && GetTree().CurrentScene is Main && !GameSession.FastForwarding &&
                                       GameSession.LastLoad?.Name == "QA messages", 3600);
        var again = HudMessageLog.Current?.History.NewestFirst.Select(e => e.Line).ToList() ?? [];
        Check("loaded save brings the history back", loaded && again.SequenceEqual(saved), $"{saved.Count} saved, {again.Count} after loading");
    }

    /// <summary>The mission panels' message lines on screen (bottom left), not their goals or dialogs.</summary>
    private List<string> MissionLogLines() =>
        All<MissionPanel>(GetTree().CurrentScene)
            .SelectMany(p => All<Label>(p.Field).Where(l => l.IsVisibleInTree() && l.GetParent() is VBoxContainer { AnchorTop: 1 }))
            .Select(l => l.Text).ToList();

    /// <summary>The rows' texts, top to bottom.</summary>
    private static List<string> RowLines(HudMessageLog log) =>
        All<PanelContainer>(log).Where(p => p.Name.ToString().StartsWith("Entry", StringComparison.Ordinal) && p.IsVisibleInTree() && !p.IsQueuedForDeletion())
            .OrderBy(p => p.GetGlobalRect().Position.Y)
            .Select(p => string.Join(" ", All<Label>(p).Select(l => l.Text))).ToList();

    private static PanelContainer? RowOf(HudMessageLog log, HistoryEntry entry) =>
        Find<PanelContainer>(log, p => p.Name == $"Entry{entry.Id}" && p.IsVisibleInTree() && !p.IsQueuedForDeletion());

    private async Task Wheel(Vector2 at, int steps)
    {
        Motion(at);
        for (var i = 0; i < steps; i++)
        {
            MouseButtonEvent(at, MouseButton.WheelUp, true);
            MouseButtonEvent(at, MouseButton.WheelUp, false);
            await Frames(1);
        }

        await Frames(30);
    }
}
