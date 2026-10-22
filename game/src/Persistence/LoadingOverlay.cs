using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.UI;
using Godot;

namespace Earth2150.Persistence;

/// <summary>Loading screen while a save is fast-forwarded: progress in game time, load speed, and a desync warning.</summary>
public partial class LoadingOverlay : CanvasLayer
{
    public string Title { get; set; } = UiText.L("Spielstand wird geladen");
    /// <summary>Ticks to replay.</summary>
    public int Total { get; set; }

    private ProgressBar _bar = null!;
    private Label _status = null!;
    private Label _problem = null!;
    private Control _root = null!;
    private bool _closing;

    public override void _Ready()
    {
        Layer = 85; // above the HUD (2), debriefing (55) and pause menu (60), below cutscenes (90)
        ProcessMode = ProcessModeEnum.Always;
        _root = new ColorRect { Color = new Color(0.012f, 0.016f, 0.022f, 1f), MouseFilter = Control.MouseFilterEnum.Stop };
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(center);
        var box = new VBoxContainer { CustomMinimumSize = new Vector2(HudStyle.Px(640), 0) };
        box.AddThemeConstantOverride("separation", HudStyle.Px(14));
        center.AddChild(box);

        box.AddChild(MakeLabel(Title, 30, HudStyle.Text));
        _bar = new ProgressBar { MinValue = 0, MaxValue = Math.Max(Total, 1), ShowPercentage = false, CustomMinimumSize = new Vector2(0, HudStyle.Px(14)) };
        _bar.AddThemeStyleboxOverride("background", new StyleBoxFlat { BgColor = HudStyle.InsetBg, BorderColor = HudStyle.Line, BorderWidthBottom = 1, BorderWidthTop = 1, BorderWidthLeft = 1, BorderWidthRight = 1 });
        _bar.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = HudStyle.Accent });
        box.AddChild(_bar);
        _status = MakeLabel(UiText.L("Spielverlauf wird nachgespielt …"), 16, HudStyle.TextDim);
        box.AddChild(_status);
        _problem = MakeLabel("", 16, HudStyle.Bad);
        _problem.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _problem.Visible = false;
        box.AddChild(_problem);
    }

    private static Label MakeLabel(string text, int size, Color color)
    {
        var label = new Label { Text = text, HorizontalAlignment = HorizontalAlignment.Center };
        label.AddThemeFontSizeOverride("font_size", HudStyle.Px(size));
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    /// <summary>Progress: <paramref name="tick"/> of <see cref="Total"/> after <paramref name="seconds"/> real seconds.</summary>
    public void Report(int tick, double seconds)
    {
        if (!IsInsideTree())
            return;
        _bar.Value = tick;
        var speed = seconds > 0.05 ? tick / (double)SimWorld.TicksPerSecond / 60.0 / seconds : 0;
        _status.Text = UiText.F("Spielzeit {0} von {1}", SaveGame.FormatTime(tick), SaveGame.FormatTime(Total)) + (speed > 0 ? UiText.F("   ·   {0:0.0} Spielminuten pro Sekunde", speed) : "");
    }

    public void ShowProblem(string text)
    {
        if (!IsInsideTree())
            return;
        _problem.Text = text;
        _problem.Visible = true;
    }

    /// <summary>Fades out and removes itself (a desync warning stays readable for a moment longer).</summary>
    public void Finish(bool ok)
    {
        if (_closing || !IsInsideTree())
            return;
        _closing = true;
        var tween = CreateTween().SetPauseMode(Tween.TweenPauseMode.Process);
        if (!ok)
            tween.TweenInterval(4.0);
        tween.TweenProperty(_root, "modulate:a", 0f, 0.35);
        tween.TweenCallback(Callable.From(QueueFree));
    }
}
