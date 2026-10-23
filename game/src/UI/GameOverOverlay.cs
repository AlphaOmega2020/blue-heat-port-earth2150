using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Full-screen banner when the local player wins or is defeated; the statistics window (<see cref="StatisticsScreen"/>)
/// follows it, as the original's statistics followed the end of a game.
/// </summary>
public partial class GameOverOverlay : Control
{
    private Label _title = null!;
    private Label _subtitle = null!;
    private float _fade;
    private SimulationView? _view;
    private bool _ended;

    /// <summary>Seconds the banner stands alone before the statistics follow (as a mission's debriefing follows its banner).</summary>
    private const double StatisticsDelay = 2.5;

    public int Player { get; set; }

    /// <summary>Set by <see cref="MissionBridge"/>: in missions the script decides the end (result banner and debriefing).</summary>
    public bool Suppressed { get; set; }

    public void Attach(SimulationView view)
    {
        _view = view;
        view.TickEvents += OnEvents;
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect); // in the tree already: plain anchors would keep the zero size
        MouseFilter = MouseFilterEnum.Ignore;
        Visible = false;

        var shade = new ColorRect { Color = new Color(0, 0, 0, 0.45f), MouseFilter = MouseFilterEnum.Ignore };
        shade.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(shade);

        var box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Center };
        box.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(box);
        _title = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        _title.AddThemeFontSizeOverride("font_size", 72);
        _title.AddThemeConstantOverride("outline_size", 10);
        _title.AddThemeColorOverride("font_outline_color", Colors.Black);
        _subtitle = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        _subtitle.AddThemeFontSizeOverride("font_size", 24);
        _subtitle.AddThemeConstantOverride("outline_size", 5);
        _subtitle.AddThemeColorOverride("font_outline_color", Colors.Black);
        box.AddChild(_title);
        box.AddChild(_subtitle);
    }

    public override void _Process(double delta)
    {
        if (!Visible || _fade >= 1f)
            return;
        _fade = Mathf.Min(1f, _fade + (float)delta * 1.5f);
        Modulate = new Color(1, 1, 1, _fade);
    }

    private void OnEvents(IReadOnlyList<SimEvent> events)
    {
        if (Suppressed)
            return;
        foreach (var e in events)
        {
            switch (e)
            {
                // With a game type its script decides (SimWorld.ScriptedOutcome): its goal, not "everything destroyed".
                case PlayerWon won when won.Player == Player:
                    Show(Menu.MenuText.T("translateVictoryMessage", "Sieg!").ToUpperInvariant(), new Color(1f, 0.85f, 0.35f),
                        _view?.World is { ScriptedOutcome: true } ? UiText.L("Das Ziel des Spieltyps ist erreicht.") : UiText.L("Alle Gegner wurden besiegt."), true);
                    break;
                case PlayerDefeated defeated when defeated.Player == Player:
                    Show(Menu.MenuText.T("translateDefeatMessage", "Niederlage!").ToUpperInvariant(), new Color(1f, 0.35f, 0.3f),
                        _view?.World is { ScriptedOutcome: true } ? UiText.L("Das Spiel ist nach den Regeln des Spieltyps entschieden.") : UiText.L("Alle Einheiten und Gebäude wurden zerstört."), false);
                    break;
            }
        }
    }

    private void Show(string title, Color color, string subtitle, bool won)
    {
        if (Visible || _ended)
            return;
        _ended = true;
        _title.Text = title;
        _title.AddThemeColorOverride("font_color", color);
        _subtitle.Text = subtitle;
        _fade = 0;
        Modulate = new Color(1, 1, 1, 0);
        Visible = true;
        GetTree().CreateTimer(StatisticsDelay, processAlways: true).Timeout += () => ShowStatistics(won);
    }

    /// <summary>The statistics window, which takes the banner's place.</summary>
    private void ShowStatistics(bool won)
    {
        if (!IsInsideTree() || _view?.World is not { } world || GetTree().CurrentScene is not { } scene)
            return;
        var launch = Menu.GameLaunch.Current;
        var network = Net.NetGame.Active;
        StatisticsScreen.Open(scene, new StatisticsInfo
        {
            World = world, LocalPlayer = Player, Won = won, LevelId = launch?.LevelId ?? "", Network = network,
            Kicker = network ? Menu.MenuText.T("translateMainMenuMultiplayer", "Multiplayer") : Menu.MenuText.T("translateMainMenuSkirmish", "Skirmish"),
            Faction = launch?.Skirmish?.Slot(Player)?.Faction,
        });
        Visible = false; // the window shows the result itself; the banner would shine through it
    }
}
