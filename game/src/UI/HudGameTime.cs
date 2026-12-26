using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Pause and game speed in the top bar (<see cref="ResourceBar"/>): pause, slower, the speed in percent (a click goes back to
/// 100 %) and faster, the original's commands one to one. The buttons do what the keys do (<see cref="GameClock"/>): the
/// pause button sets and ends the player's own pause and is lit while that is on; a pause of the options "Pause im
/// Konstruktionsfenster" and "Pause im Forschungsfenster" shows in the line under the bar only. Hidden where speed and
/// pause do not apply (network games, replays, a save being loaded, the sandbox).
/// </summary>
public partial class HudGameTime : HBoxContainer
{
    private HudGameTimeButton _pause = null!, _slower = null!, _percent = null!, _faster = null!;
    private int _shownPercent = -1;

    /// <summary>The buttons (QA).</summary>
    public Button PauseButton => _pause;
    public Button SlowerButton => _slower;
    public Button PercentButton => _percent;
    public Button FasterButton => _faster;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop; // the gaps between the buttons are the bar's, not the field's
        AddThemeConstantOverride("separation", HudStyle.Px(3));
        _pause = Add("Pause", HudGameTimeButton.Glyph.Pause, clock => clock.TogglePause(), PauseTooltip);
        _pause.ToggleMode = true;
        _slower = Add("Slower", HudGameTimeButton.Glyph.Slower, clock => clock.SpeedDown(), () => Tooltip(KeyActions.SpeedDown));
        _percent = Add("Percent", HudGameTimeButton.Glyph.None, clock => clock.SpeedNormal(), () => Tooltip(KeyActions.SpeedDefault));
        _faster = Add("Faster", HudGameTimeButton.Glyph.Faster, clock => clock.SpeedUp(), () => Tooltip(KeyActions.SpeedUp));
        // Room for the widest percentage, so the buttons keep their places at every speed.
        var widest = HudStyle.Medium.GetStringSize(PercentText(GameSpeed.MaxRate * 100 / GameSpeed.DefaultRate), fontSize: HudStyle.Px(15)).X;
        _percent.CustomMinimumSize = new Vector2(Mathf.Ceil(widest) + HudStyle.Px(12), HudStyle.Px(HudGameTimeButton.Units));
        Refresh();
    }

    private HudGameTimeButton Add(string name, HudGameTimeButton.Glyph icon, Action<GameClock> pressed, Func<string> tooltip)
    {
        var button = new HudGameTimeButton { Name = name, Drawn = icon };
        button.Pressed += () =>
        {
            if (GameClock.Current is { Available: true } clock)
                pressed(clock);
            Refresh();
            button.TooltipText = tooltip();
        };
        // Read again whenever the mouse enters: the pause may have changed by key.
        button.MouseEntered += () => button.TooltipText = tooltip();
        AddChild(button);
        button.TooltipText = tooltip();
        return button;
    }

    /// <summary>Shows the clock's state; compares values only, so it costs nothing while nothing changes. The bar calls it every frame.</summary>
    public void Refresh()
    {
        var clock = GameClock.Current is { Available: true } current ? current : null;
        if (Visible != (clock != null))
            Visible = clock != null;
        if (clock == null)
            return;
        var speed = clock.Speed;
        var paused = speed.Reasons.HasFlag(PauseReason.Player);
        if (_pause.ButtonPressed != paused)
            _pause.SetPressedNoSignal(paused);
        SetDisabled(_slower, speed.Rate <= GameSpeed.MinRate);
        SetDisabled(_faster, speed.Rate >= GameSpeed.MaxRate);
        if (speed.Percent == _shownPercent)
            return;
        _shownPercent = speed.Percent;
        _percent.Text = PercentText(speed.Percent);
        _percent.AddThemeColorOverride("font_color", speed.Rate == GameSpeed.DefaultRate ? HudStyle.TextDim : HudStyle.Credits);
    }

    private static void SetDisabled(BaseButton button, bool disabled)
    {
        if (button.Disabled != disabled)
            button.Disabled = disabled;
    }

    private static string PercentText(int percent) => UiText.F("{0} %", percent);

    /// <summary>The key action's name and hint, and its key.</summary>
    private static string Tooltip(string action)
    {
        var def = InputBindings.Map.Def(action);
        return def.Name + (def.Hint is { Length: > 0 } hint ? "\n" + hint : "") + KeyLine(action);
    }

    private static string PauseTooltip() =>
        InputBindings.Map.Def(KeyActions.Pause).Name + "\n" +
        (GameClock.Current?.Speed.Reasons.HasFlag(PauseReason.Player) == true
            ? UiText.L("Klick: eigene Pause beenden.")
            : UiText.L("Klick: Spiel anhalten. Befehle können weiter gegeben werden.")) + KeyLine(KeyActions.Pause);

    private static string KeyLine(string action) => InputBindings.Label(action) is { Length: > 0 } key ? "\n" + UiText.F("Taste: {0}", key) : "";
}

/// <summary>A small button of <see cref="HudGameTime"/> with a drawn icon (or its text). Takes no keyboard focus.</summary>
public partial class HudGameTimeButton : Button
{
    public enum Glyph { None, Pause, Slower, Faster }

    /// <summary>The button's height, and an icon button's width, in HUD units.</summary>
    public const float Units = 26;

    public Glyph Drawn { get; init; }

    public override void _Ready()
    {
        FocusMode = FocusModeEnum.None;
        CustomMinimumSize = HudStyle.Px(Units, Units);
        SizeFlagsVertical = SizeFlags.ShrinkCenter;
        AddThemeFontSizeOverride("font_size", HudStyle.Px(15));
        // The theme's buttons have margins for larger ones; the bar's height leaves none.
        foreach (var state in (string[])["normal", "hover", "pressed", "hover_pressed", "disabled"])
        {
            var box = (StyleBox)GetThemeStylebox(state).Duplicate();
            box.SetContentMarginAll(0);
            AddThemeStyleboxOverride(state, box);
        }
    }

    public override void _Draw()
    {
        if (Drawn == Glyph.None)
            return;
        var unit = Mathf.Min(Size.X, Size.Y) / Units;
        var color = Disabled ? HudStyle.TextFaint : ButtonPressed || IsHovered() ? Colors.White : HudStyle.Text;
        var c = Size / 2f;
        if (Drawn == Glyph.Pause)
        {
            DrawRect(new Rect2(c + new Vector2(-5, -6) * unit, new Vector2(3.5f, 12) * unit), color);
            DrawRect(new Rect2(c + new Vector2(1.5f, -6) * unit, new Vector2(3.5f, 12) * unit), color);
            return;
        }

        // Two arrow heads, to the right for faster and to the left for slower.
        var way = Drawn == Glyph.Faster ? unit : -unit;
        Arrow(c + new Vector2(-6 * way, 0), way, unit, color);
        Arrow(c + new Vector2(0.5f * way, 0), way, unit, color);
    }

    private void Arrow(Vector2 back, float way, float unit, Color color) =>
        DrawPrimitive([back + new Vector2(0, -5 * unit), back + new Vector2(6 * way, 0), back + new Vector2(0, 5 * unit)], [color, color, color], []);
}
