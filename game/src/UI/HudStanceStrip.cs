using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The combat units' state buttons under the command card, as the original's unit scripts declare them (Simulation
/// SimWorld.Behaviour): "Skript ändern" (Gefechtseinheit Normal / Profi), "? Reaktion", "? Angriffsart", "? Zielsuche",
/// "? Rückzug" and, for aircraft, "? Angriffsmodus", each showing the primary unit's state in the install's words; a click
/// switches the selected units to the next state their script offers, a right click to the previous one. Settings the
/// unit's script lacks (Normal: fire modes, target choice, retreat) are shown dimmed. Below: "Licht" (auto, on, off),
/// which every vehicle's script has, and the order list ("Befehle aufzeichnen", "Befehlsliste ausführen", "Wiederholen").
/// </summary>
public partial class HudStanceStrip : VBoxContainer
{
    /// <summary>One state button: the setting, its title and description (language.lan) and its states by value.</summary>
    private sealed record Setting(StanceKind Kind, string Title, string Description, string[] States, string Glyph, string Key);

    private readonly List<(Setting Setting, HudStanceButton Button)> _settings = [];
    private GridContainer _grid = null!;
    private HudStanceButton _record = null!, _execute = null!, _repeat = null!, _lights = null!;
    private Setting _lightsSetting = null!;
    private Unit? _lit;
    private Label _queue = null!;

    public GameHud Hud { get; set; } = null!;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        AddThemeConstantOverride("separation", HudStyle.Px(4));
        static string T(string id, string fallback) => Clean(Menu.MenuText.T(id, fallback, raw: true));

        var title = HudStyle.Label(UiText.L("Verhalten"), 12, HudStyle.TextDim, HudStyle.Medium);
        title.Uppercase = true;
        AddChild(title);
        _grid = new GridContainer { Columns = 2, MouseFilter = MouseFilterEnum.Ignore };
        _grid.AddThemeConstantOverride("h_separation", HudStyle.Px(6));
        _grid.AddThemeConstantOverride("v_separation", HudStyle.Px(4));
        AddChild(_grid);

        Setting[] settings =
        [
            new(StanceKind.Script, T("translateCommandChangeScript", "Skript ändern"), T("translateCommandChangeScriptDescription", "Skript der Einheit ändern"),
                ["", ScriptName(T("translateScriptNameTank", "Gefechtseinheit (Normal)")), ScriptName(T("translateScriptNameTankAdvanced", "Gefechtseinheit (Profi)"))],
                "script", KeyActions.ChangeScript),
            new(StanceKind.Movement, T("translateCommandStateMovement", "Reaktion"), T("translateCommandStateMovementDescription", "Bewegungsmodus ändern"),
                [T("translateCommandStateFollowEnemy", "Feind folgen"), T("translateCommandStateHoldArea", "Gebiet halten"), T("translateCommandStateHoldPosition", "Feste Position")],
                "movement", KeyActions.MovementMode),
            new(StanceKind.Fire, T("translateCommandStateFireMode", "Angriffsart"), T("translateCommandStateFireModeDescription", "Feuermodus ändern"),
                [T("translateCommandStateFireAtWill", "Feuer frei!"), T("translateCommandStateReturnfire", "Feuer erwidern"), T("translateCommandStateHoldFire", "Feuerpause")],
                "attack", KeyActions.FireMode),
            new(StanceKind.Targeting, T("translateCommandStateTargeting", "Zielsuche"), T("translateCommandStateTargetingDescription", "Zielmodus ändern"),
                [T("translateCommandStateNearestTarget", "Nächstes Ziel"), T("translateCommandStateWeakestTarget", "Schwächstes Ziel")], "target", KeyActions.Targeting),
            new(StanceKind.Retreat, T("translateCommandStateRetreatMode", "Rückzug"), T("translateCommandStateRetreatModeDescription", "Automatischer Rückzug der Einheiten"),
                [T("translateCommandStateNoRetreat", "Kein Rückzug"), T("translateCommandStateRetreatNoAmmo", "Rückzug: Munition"),
                    T("translateCommandStateRetreatHP50", "Rückzug: HP 50 %"), T("translateCommandStateRetreatHP25", "Rückzug: HP 25 %")],
                "retreat", KeyActions.RetreatMode),
            new(StanceKind.AttackMode, T("translateCommandStateAttackMode", "Angriffsmodus"), T("translateCommandStateAttackModeDescription", "Angriffsmodus ändern"),
                [T("translateCommandStateDynamicAttack", "Dynamischer Angriff"), T("translateCommandStateStaticAttack", "Statischer Angriff")], "attackrun", ""),
        ];
        foreach (var setting in settings)
        {
            var button = NewButton();
            var kind = setting.Kind;
            button.Cycled += step => Hud.CycleStance(kind, step);
            _grid.AddChild(button);
            _settings.Add((setting, button));
        }

        // The lights: a button of every vehicle's script (slot 44), so outside the combat settings' grid.
        _lightsSetting = new(StanceKind.Lights, T("translateCommandStateLightsMode", "Licht"), T("translateCommandStateLightsModeDescription", "Lichtmodus ändern"),
            [T("translateCommandStateLightsAUTO", "Licht auto"), T("translateCommandStateLightsON", "Licht an"), T("translateCommandStateLightsOFF", "Licht aus")],
            "platoon_lights", KeyActions.Lights);
        _lights = NewButton();
        _lights.Glyph = "platoon_lights";
        _lights.Cycled += step => Hud.CycleStance(StanceKind.Lights, step);
        // Set once: it reads the vehicle Refresh found (_lit), so a frame allocates no closure.
        _lights.TooltipFactory = () => _lit == null
            ? null
            : StateTip(_lightsSetting, _lightsSetting.States, Hud.CurrentStance(_lit, StanceKind.Lights), Hud.StanceValues(_lit, StanceKind.Lights));
        AddChild(_lights);

        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", HudStyle.Px(6));
        AddChild(row);
        _record = NewButton();
        _record.Glyph = "record";
        _record.Cycled += _ => Hud.ToggleRecording();
        _record.TooltipFactory = () => Tip(T("translateShortcutRecord", "Befehle aufzeichnen"), T("translateCommandRecordDescription", "Aufnahme starten oder beenden"),
            UiText.L("Befehle an die ausgewählten Einheiten werden gespeichert statt ausgeführt, bis die Taste noch einmal gedrückt wird. Gedrückt gehaltene Schnellaufzeichnung: beim Loslassen ausführen."),
            KeyActions.RecordOrders);
        _execute = NewButton();
        _execute.Glyph = "execute";
        _execute.Cycled += _ => Hud.ExecuteOrders();
        _execute.TooltipFactory = () => Tip(T("translateShortcutExecute", "Befehlsliste ausführen"), T("translateCommandExecuteRecordDescription", "Aufnahme ausführen"),
            UiText.L("Die Einheiten führen die aufgezeichneten Befehle der Reihe nach aus."), KeyActions.ExecuteOrders);
        _repeat = NewButton();
        _repeat.Glyph = "loop";
        _repeat.Cycled += _ => Hud.ToggleRepeat();
        _repeat.TooltipFactory = () => Tip(T("translateInterfaceOrderListRepeat", "Wiederholen"), T("translateCommandRepeatRecordDescription", "Befehlsliste wiederholen"),
            UiText.L("Die Befehlsliste läuft immer wieder von vorn, etwa um Wegpunkte abzufahren."), KeyActions.RepeatOrders);
        foreach (var button in new[] { _record, _execute, _repeat })
        {
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(button);
        }

        _queue = HudStyle.Label("", 12, HudStyle.TextDim);
        _queue.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _queue.HorizontalAlignment = HorizontalAlignment.Right;
        row.AddChild(_queue);
    }

    /// <summary>The button of a setting (QA clicks them like a player).</summary>
    public HudStanceButton? ButtonFor(StanceKind kind) => kind == StanceKind.Lights ? _lights : _settings.FirstOrDefault(s => s.Setting.Kind == kind).Button;

    public HudStanceButton RecordButton => _record;
    public HudStanceButton ExecuteButton => _execute;
    public HudStanceButton RepeatButton => _repeat;

    private static HudStanceButton NewButton() => new() { CustomMinimumSize = HudStyle.Px(108, 26) };

    /// <summary>The original's state names carry a "*" (a state) or "? " (the button) in front.</summary>
    private static string Clean(string text) => text.TrimStart('*', '?', ' ').Trim();

    /// <summary>"Gefechtseinheit (Profi)" → "Profi" (the part in brackets, else the whole name).</summary>
    private static string ScriptName(string name)
    {
        int open = name.LastIndexOf('('), close = name.LastIndexOf(')');
        return open >= 0 && close > open + 1 ? name[(open + 1)..close].Trim() : name;
    }

    private static Control Tip(string title, string description, string text, string action)
    {
        var key = action.Length > 0 ? InputBindings.Label(action) : "";
        return HudTooltip.Build(title, description, [(text, "", null)], key.Length > 0 ? UiText.F("Taste: {0}", key) : UiText.L("Keine Taste belegt"));
    }

    public void Refresh(HudSelection selection)
    {
        var mobile = selection.Mobile.Count > 0;
        Visible = mobile;
        if (!mobile)
            return;

        // The primary combat unit (the first whose script has settings at all; computer players' units have none).
        var primary = selection.Armed.FirstOrDefault(u => Hud.StanceValues(u, StanceKind.Movement).Count > 0);
        _grid.Visible = primary != null;
        if (primary != null)
        {
            foreach (var (setting, button) in _settings)
            {
                var values = Hud.StanceValues(primary, setting.Kind);
                var applies = setting.Kind switch
                {
                    StanceKind.AttackMode => primary.IsAircraft,
                    StanceKind.Script or StanceKind.Fire or StanceKind.Targeting or StanceKind.Retreat => !primary.IsAircraft,
                    _ => true,
                };
                button.Visible = applies;
                if (!applies)
                    continue;
                var current = Hud.CurrentStance(primary, setting.Kind);
                button.Label = current >= 0 && current < setting.States.Length ? setting.States[current] : "";
                button.Glyph = setting.Glyph;
                button.Disabled = values.Count < 2;
                button.Modulate = values.Count < 2 ? new Color(1, 1, 1, 0.45f) : Colors.White;
                var states = setting.States;
                var kind = setting.Kind;
                button.TooltipFactory = () => StateTip(setting, states, Hud.CurrentStance(primary, kind), Hud.StanceValues(primary, kind));
            }
        }

        // The lights of the first selected vehicle whose script has them (every human player's vehicle); no allocation per frame
        // (an indexed loop, no list: the tooltip builds its list when it is shown).
        Unit? lit = null;
        var mobileUnits = selection.Mobile;
        for (var i = 0; i < mobileUnits.Count; i++)
        {
            if (Hud.World.Offers(mobileUnits[i], StanceKind.Lights, (int)PlatoonLights.Off))
            {
                lit = mobileUnits[i];
                break;
            }
        }

        _lit = lit;
        _lights.Visible = lit != null;
        if (lit != null)
        {
            var states = _lightsSetting.States;
            var current = Hud.CurrentStance(lit, StanceKind.Lights);
            _lights.Label = current >= 0 && current < states.Length ? states[current] : "";
            _lights.Highlight = current != (int)PlatoonLights.Auto;
        }

        _record.Highlight = Hud.RecordingOrders;
        _repeat.Highlight = Hud.RepeatingOrders;
        var queued = selection.Mobile[0].Behaviour.QueuedOrders.Count + (Hud.World.PlatoonOf(selection.Mobile[0].Id)?.QueuedOrders.Count ?? 0);
        var recorded = selection.Mobile[0].Behaviour.RecordedOrders.Count;
        _queue.Text = queued > 0 ? UiText.F("Liste: {0}", queued) : recorded > 0 ? UiText.F("Aufnahme: {0}", recorded) : "";
    }

    private static Control StateTip(Setting setting, string[] states, int current, List<int> offered)
    {
        var lines = new List<(string, string, Color?)>();
        for (var value = 0; value < states.Length; value++)
        {
            if (states[value].Length == 0)
                continue;
            var available = offered.Contains(value);
            lines.Add(((value == current ? "● " : "○ ") + states[value], "", available ? value == current ? HudStyle.Accent.Lightened(0.3f) : null : HudStyle.TextFaint));
        }

        var key = setting.Key.Length > 0 ? InputBindings.Label(setting.Key) : "";
        var hint = offered.Count < 2
            ? UiText.L("Nur im Skript „Profi“ (Skript ändern)")
            : UiText.L("Klick: nächster Zustand · Rechtsklick: voriger") + (key.Length > 0 ? " · " + UiText.F("Taste: {0}", key) : "");
        return HudTooltip.Build(setting.Title, setting.Description, lines, hint);
    }
}

/// <summary>A compact HUD button with a vector glyph and one line of text; left click steps forward, right click back.</summary>
public partial class HudStanceButton : Button
{
    private string _label = "";
    private string? _glyph;
    private bool _highlight;

    public string Label { get => _label; set => Set(ref _label, value); }
    public string? Glyph { get => _glyph; set => Set(ref _glyph, value); }
    public bool Highlight { get => _highlight; set => Set(ref _highlight, value); }
    public Func<Control?>? TooltipFactory { get; set; }

    /// <summary>+1 for a left click, −1 for a right click.</summary>
    public event Action<int>? Cycled;

    private void Set<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        QueueRedraw();
    }

    public override void _Ready()
    {
        FocusMode = FocusModeEnum.None;
        MouseFilter = MouseFilterEnum.Stop;
        Text = "";
        ClipContents = true;
        TooltipText = " ";
        Pressed += () => Cycled?.Invoke(1);
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true } && !Disabled)
        {
            Cycled?.Invoke(-1);
            AcceptEvent();
        }
    }

    public override GodotObject? _MakeCustomTooltip(string forText) => TooltipFactory?.Invoke();

    public override void _Draw()
    {
        var size = Size;
        var pad = HudStyle.Pxf(4);
        var color = Disabled ? HudStyle.TextFaint : HudStyle.Text;
        var x = pad;
        if (Glyph != null)
        {
            var side = size.Y - pad * 2.4f;
            var left = Label.Length == 0 ? (size.X - side) / 2 : pad;
            HudIcons.Draw(this, Glyph, new Rect2(left, (size.Y - side) / 2, side, side), color);
            x = left + side + pad * 1.5f;
        }

        if (Label.Length > 0)
        {
            var font = HudStyle.Medium;
            var fontSize = HudStyle.Px(12);
            var room = size.X - x - pad;
            var text = Label;
            while (fontSize > HudStyle.Px(9) && font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize).X > room)
                fontSize--;
            while (text.Length > 2 && font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize).X > room)
                text = text[..^2] + "…";
            var y = (size.Y + font.GetAscent(fontSize) - font.GetDescent(fontSize)) / 2;
            DrawString(font, new Vector2(x, y), text, HorizontalAlignment.Left, -1, fontSize, color);
        }

        if (Highlight)
            DrawRect(new Rect2(Vector2.One, size - Vector2.One * 2), HudStyle.Accent, false, HudStyle.Pxf(2));
    }
}
