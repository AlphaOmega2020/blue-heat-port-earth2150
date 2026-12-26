using Earth2150.Core;
using Earth2150.Mission;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Mission presentation for campaign levels: goal list (top left), message log (left), a briefing dialog for
/// incoming briefings (queued, does not pause the game), the "end mission" button and the result banner.
/// Fed by <see cref="World.MissionBridge"/>; owns its child controls. The goals, the message log and the button stand
/// in <see cref="Field"/>, behind the command HUD and its windows; the dialogs and the banner are above them.
/// </summary>
public partial class MissionPanel : Control
{
    /// <summary>The panel's node name in its HUD layer.</summary>
    public static readonly NodePath NodeName = "MissionPanel";

    /// <summary>The name of <see cref="Field"/> in the same layer.</summary>
    public const string FieldName = "MissionField";

    private const int LogLines = 6;
    private const float GoalsY = 44, EndButtonY = 48, EndButtonHeight = 36;

    private readonly Queue<MissionMessage> _pendingBriefings = new();
    private VBoxContainer _goals = null!;
    private VBoxContainer _log = null!;
    private PanelContainer _dialog = null!;
    private Label _dialogTitle = null!;
    private Label _dialogText = null!;
    private ScrollContainer _dialogScroll = null!;
    private Button _endButton = null!;
    private Label _banner = null!;

    /// <summary>The goals, the message lines and the "end mission" button.</summary>
    public Control Field { get; } = new() { Name = FieldName, MouseFilter = MouseFilterEnum.Ignore };

    /// <summary>Puts the panel into a HUD layer, its <see cref="Field"/> behind the layer's command HUD.</summary>
    public void AddTo(CanvasLayer layer)
    {
        Field.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        layer.AddChild(Field);
        GameHud.KeepAbove(Field);
        layer.AddChild(this);
    }

    /// <summary>Called when the player presses the end-mission button (after confirming <see cref="EndMissionQuestion"/>).</summary>
    public Action? EndMissionPressed { get; set; }

    /// <summary>
    /// The original's question before a mission ends ("Mission beenden?", with the resources a secured area sends to the
    /// main base): its text, asked before <see cref="EndMissionPressed"/> runs; null ends at once.
    /// </summary>
    public Func<string>? EndMissionQuestion { get; set; }

    private PanelContainer? _question;

    /// <summary>The world whose script feeds this panel, for the message history (set by World.MissionBridge).</summary>
    public Simulation.SimWorld? World { get; init; }

    /// <summary>The script's time now (ticks), to date messages the panel is given again when it is set up.</summary>
    public Func<int>? ScriptTime { get; init; }

    public override void _Ready()
    {
        // Offsets too: anchors alone leave the panel at zero size, which put the result banner in the top-left corner.
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;

        _goals = new VBoxContainer { Position = new Vector2(16, GoalsY), MouseFilter = MouseFilterEnum.Ignore };
        _goals.AddThemeConstantOverride("separation", 2);
        Field.AddChild(_goals);

        _log = new VBoxContainer
        {
            AnchorTop = 1, AnchorBottom = 1, OffsetLeft = 16, OffsetTop = -96 - 22 * LogLines, OffsetBottom = -96, OffsetRight = 720,
            MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End,
        };
        Field.AddChild(_log);

        BuildDialog();

        _endButton = new Button
        {
            Text = Menu.MenuText.T("translateEndMission", "Mission beenden"), Visible = false,
            // Left of the compass and globe in the top-right corner.
            AnchorLeft = 1, AnchorRight = 1, OffsetLeft = -360, OffsetRight = -180, OffsetTop = EndButtonY, OffsetBottom = EndButtonY + EndButtonHeight,
        };
        _endButton.Pressed += AskEndMission;
        Field.AddChild(_endButton);

        _banner = new Label
        {
            Visible = false, HorizontalAlignment = HorizontalAlignment.Center,
            AnchorLeft = 0, AnchorRight = 1, AnchorTop = 0.18f, AnchorBottom = 0.18f, OffsetBottom = 60,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _banner.AddThemeFontSizeOverride("font_size", 40);
        _banner.AddThemeConstantOverride("outline_size", 8);
        _banner.AddThemeColorOverride("font_outline_color", Colors.Black);
        AddChild(_banner);
    }

    private void BuildDialog()
    {
        _dialog = new PanelContainer
        {
            Visible = false,
            AnchorLeft = 0.5f, AnchorRight = 0.5f, AnchorTop = 0.5f, AnchorBottom = 0.5f,
            OffsetLeft = -330, OffsetRight = 330, OffsetTop = -220, OffsetBottom = 220,
        };
        _dialog.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.03f, 0.05f, 0.06f, 0.92f),
            BorderColor = new Color(0.45f, 0.65f, 0.7f, 0.8f),
            BorderWidthTop = 1, BorderWidthBottom = 1, BorderWidthLeft = 1, BorderWidthRight = 1,
            CornerRadiusTopLeft = 6, CornerRadiusTopRight = 6, CornerRadiusBottomLeft = 6, CornerRadiusBottomRight = 6,
            ContentMarginLeft = 20, ContentMarginRight = 20, ContentMarginTop = 14, ContentMarginBottom = 14,
        });
        AddChild(_dialog);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 10);
        _dialog.AddChild(column);
        _dialogTitle = new Label();
        _dialogTitle.AddThemeFontSizeOverride("font_size", 18);
        _dialogTitle.AddThemeColorOverride("font_color", new Color(0.6f, 0.9f, 1f));
        column.AddChild(_dialogTitle);

        _dialogScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        column.AddChild(_dialogScroll);
        _dialogText = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _dialogText.AddThemeFontSizeOverride("font_size", 15);
        _dialogScroll.AddChild(_dialogText);

        var ok = new Button { Text = "OK", SizeFlagsHorizontal = SizeFlags.ShrinkEnd, CustomMinimumSize = new Vector2(96, 32) };
        ok.Pressed += NextBriefing;
        column.AddChild(ok);
    }

    /// <summary>Replaces the goal list (enabled goals only).</summary>
    public void ShowGoals(IReadOnlyList<MissionGoal> goals)
    {
        foreach (var child in _goals.GetChildren())
        {
            _goals.RemoveChild(child); // at once: GoalsBottom must not count the old rows for a frame
            child.QueueFree();
        }

        foreach (var goal in goals.Where(g => g.Enabled))
        {
            var (mark, color) = goal.State switch
            {
                GoalState.Achieved => ("✔", new Color(0.55f, 1f, 0.55f)),
                GoalState.Failed => ("✘", new Color(1f, 0.45f, 0.4f)),
                _ => ("•", Colors.White),
            };
            _goals.AddChild(MakeLabel($"{mark} {GoalText(goal)}", color, 15));
        }
    }

    /// <summary>
    /// A goal's text on one line. A goal whose id the install's language.lan lacks (the runtime then hands back the id)
    /// shows as "Missionsziel", so its state still counts.
    /// </summary>
    public static string GoalText(MissionGoal goal) =>
        IsMissingText(goal.TextId, goal.Text) ? UiText.L("Missionsziel") : goal.Text.Replace('\n', ' ').Trim();

    /// <summary>A translation id ("translate…") the runtime could not resolve: the text is the id itself.</summary>
    private static bool IsMissingText(string textId, string text) =>
        text == textId && textId.StartsWith("translate", StringComparison.OrdinalIgnoreCase);

    /// <summary>The message lines give way while the message history is open: its panel lies over them and repeats them.</summary>
    public override void _Process(double delta)
    {
        var shown = HudMessageLog.Current is not { IsOpen: true };
        if (_log.Visible != shown)
            _log.Visible = shown;
        KeepBelowBar();
    }

    private ResourceBar? _bar;

    /// <summary>
    /// Where the goal list ends on the screen, 0 while no goal shows: what stands below it at the left (the platoon strip,
    /// <see cref="GameHud"/>) begins there or lower.
    /// </summary>
    public float GoalsBottom => _goals is { } goals && goals.GetChildCount() > 0 && goals.IsVisibleInTree() ? goals.Position.Y + goals.GetCombinedMinimumSize().Y : 0;

    /// <summary>Where the "end mission" button ends on the screen, 0 while it does not show: the tray (<see cref="GameHud"/>) begins below it.</summary>
    public float EndButtonBottom => _endButton is { } button && button.IsVisibleInTree() ? button.OffsetBottom : 0;

    /// <summary>The goals and the end button keep below the top bar, its line and the level's name.</summary>
    private void KeepBelowBar()
    {
        _bar ??= GetParent()?.GetNodeOrNull<ResourceBar>(ResourceBar.NodeName);
        var goals = Mathf.Max(GoalsY, _bar?.LeftTop ?? 0);
        if (_goals.Position.Y != goals)
            _goals.Position = _goals.Position with { Y = goals };
        var button = Mathf.Max(EndButtonY, HudStyle.TopEdge);
        if (_endButton.OffsetTop != button)
            (_endButton.OffsetTop, _endButton.OffsetBottom) = (button, button + EndButtonHeight);
    }

    /// <summary>Adds a message: briefings open the dialog (queued); all messages go to the log.</summary>
    public void AddMessage(MissionMessage message)
    {
        // A message whose id the install's language.lan lacks comes back as the bare id: nothing to show.
        if (IsMissingText(message.TextId, message.Text))
            return;
        // Every message shown here goes into the message history too (HudMessageLog: "Nachrichten und Meldungen").
        HudMessageLog.RecordMission(message, World, ScriptTime?.Invoke());
        var line = message.Kind == MessageKind.Console ? message.Text : FirstContentLine(message);
        _log.AddChild(MakeLabel(line, message.Kind == MessageKind.Console ? new Color(1f, 0.9f, 0.6f) : new Color(0.75f, 0.9f, 1f), 14));
        while (_log.GetChildCount() > LogLines)
        {
            var oldest = _log.GetChild(0);
            _log.RemoveChild(oldest);
            oldest.QueueFree();
        }

        if (message.Kind is MessageKind.Briefing or MessageKind.MessageBox)
        {
            _pendingBriefings.Enqueue(message);
            if (!_dialog.Visible)
                NextBriefing();
        }
    }

    public void SetEndMissionButton(bool visible)
    {
        _endButton.Visible = visible;
        if (!visible)
            CloseQuestion();
    }

    /// <summary>"Mission beenden": the original asked first; "Ja" ends the mission (the recorded press), "Nein" plays on.</summary>
    private void AskEndMission()
    {
        if (EndMissionQuestion?.Invoke() is not { Length: > 0 } question)
        {
            EndMissionPressed?.Invoke();
            return;
        }

        CloseQuestion();
        _question = new PanelContainer
        {
            Name = "EndMissionQuestion",
            // Centred, as big as its text and buttons.
            AnchorLeft = 0.5f, AnchorRight = 0.5f, AnchorTop = 0.5f, AnchorBottom = 0.5f,
            GrowHorizontal = GrowDirection.Both, GrowVertical = GrowDirection.Both,
        };
        _question.AddThemeStyleboxOverride("panel", _dialog.GetThemeStylebox("panel"));
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 14);
        _question.AddChild(column);
        var text = new Label { Text = question, AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(420, 0) };
        text.AddThemeFontSizeOverride("font_size", 16);
        column.AddChild(text);
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        buttons.AddThemeConstantOverride("separation", 10);
        column.AddChild(buttons);
        var no = new Button { Name = "No", Text = Menu.MenuText.T("translateConstructorShootToAirNo", "Nein"), CustomMinimumSize = new Vector2(96, 32) };
        no.Pressed += CloseQuestion;
        var yes = new Button { Name = "Yes", Text = Menu.MenuText.T("translateConstructorShootToAirYes", "Ja"), CustomMinimumSize = new Vector2(96, 32) };
        yes.Pressed += () =>
        {
            CloseQuestion();
            EndMissionPressed?.Invoke();
        };
        buttons.AddChild(no);
        buttons.AddChild(yes);
        AddChild(_question);
        no.CallDeferred(Control.MethodName.GrabFocus);
    }

    private void CloseQuestion()
    {
        _question?.QueueFree();
        _question = null;
    }

    /// <summary>Hides the result banner (the debriefing screen takes over).</summary>
    public void HideOutcome() => _banner.Visible = false;

    public void ShowOutcome(MissionOutcome outcome)
    {
        _endButton.Visible = false;
        _banner.Text = outcome.Won ? UiText.L("Mission erfüllt") : UiText.L("Mission gescheitert");
        _banner.AddThemeColorOverride("font_color", outcome.Won ? new Color(0.6f, 1f, 0.6f) : new Color(1f, 0.5f, 0.45f));
        _banner.Visible = true;
    }

    /// <summary>Closes the briefing dialog and drops queued briefings (after a save was loaded: they were read before).</summary>
    public void SkipBriefings()
    {
        _pendingBriefings.Clear();
        _dialog.Visible = false;
    }

    private void NextBriefing()
    {
        if (!_pendingBriefings.TryDequeue(out var message))
        {
            _dialog.Visible = false;
            return;
        }

        _dialogTitle.Text = message.Speaker ?? UiText.L("Nachricht");
        _dialogText.Text = message.Text.Trim('\n', ' ');
        _dialogScroll.ScrollVertical = 0;
        _dialog.Visible = true;
    }

    /// <summary>
    /// While a message from command waits to be acknowledged, the mouse wheel scrolls its text wherever the pointer is,
    /// and the camera keeps still: the wheel returns to zooming once the player presses OK.
    /// </summary>
    public override void _Input(InputEvent @event)
    {
        if (!_dialog.Visible || @event is not InputEventMouseButton { Pressed: true } wheel ||
            wheel.ButtonIndex is not (MouseButton.WheelUp or MouseButton.WheelDown))
            return;

        var step = Mathf.RoundToInt(48 * (wheel.Factor > 0 ? wheel.Factor : 1f));
        _dialogScroll.ScrollVertical += wheel.ButtonIndex == MouseButton.WheelDown ? step : -step;
        GetViewport().SetInputAsHandled();
    }

    /// <summary>The line a message shows in the log: a briefing's subject (with its sender), else its first line.</summary>
    public static string FirstContentLine(MissionMessage message)
    {
        // Briefings start with a mail-style header (sender, recipient, subject; the labels differ per release and
        // faction, so it is found by layout): the subject makes the best log line.
        if (BriefingHeader.Subject(message.Text) is { Length: > 0 } subject)
            return message.Speaker is { Length: > 0 } speaker ? $"{speaker}: {subject}" : subject;

        return message.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? message.TextId;
    }

    private static Label MakeLabel(string text, Color color, int size)
    {
        var label = new Label { Text = text, MouseFilter = MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeConstantOverride("outline_size", 3);
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        return label;
    }
}
