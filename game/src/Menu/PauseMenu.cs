using Earth2150.Core;
using Godot;

namespace Earth2150.Menu;

/// <summary>
/// In-game pause menu on Esc: Fortsetzen, (Neustart), Einstellungen, Zurück zum Hauptmenü, Beenden, over a blurred,
/// darkened frame of the game. Opening pauses the scene tree (the menu itself and the music keep running) and closing
/// restores the previous pause state. Leaving or quitting asks for confirmation.
/// <para>Add it as a child of the game scene. It moves itself to the front of its parent's children so it receives
/// unhandled Esc presses last: the HUD can still use Esc to cancel placement or close its own menus first. A
/// <see cref="CanOpen"/> predicate can veto opening. Input is ignored in --capture runs.</para>
/// </summary>
public partial class PauseMenu : CanvasLayer
{
    /// <summary>Open immediately (hidden screenshot runs).</summary>
    public bool OpenOnReady { get; set; }
    /// <summary>Line above the title (level name). Defaults to the current launch's map name.</summary>
    public string? Subtitle { get; set; }
    /// <summary>Optional veto, e.g. <c>() => hud.Mode == HudMode.None</c>.</summary>
    public Func<bool>? CanOpen { get; set; }

    public bool IsOpen { get; private set; }
    public event Action<bool>? OpenChanged;

    private Control? _root;
    private Control? _content;
    private bool _wasPaused;
    private bool _inOptions;
    private bool _confirming;

    private const string BlurShader = """
        shader_type canvas_item;
        uniform sampler2D screen_tex : hint_screen_texture, filter_linear_mipmap;
        uniform float lod = 2.5;
        uniform vec4 tint : source_color = vec4(0.012, 0.018, 0.026, 0.55);
        void fragment() {
            vec2 o = SCREEN_PIXEL_SIZE * 5.0;
            vec3 c = textureLod(screen_tex, SCREEN_UV, lod).rgb * 0.36;
            c += textureLod(screen_tex, SCREEN_UV + vec2(o.x, o.y), lod).rgb * 0.16;
            c += textureLod(screen_tex, SCREEN_UV + vec2(-o.x, o.y), lod).rgb * 0.16;
            c += textureLod(screen_tex, SCREEN_UV + vec2(o.x, -o.y), lod).rgb * 0.16;
            c += textureLod(screen_tex, SCREEN_UV + vec2(-o.x, -o.y), lod).rgb * 0.16;
            float v = smoothstep(1.15, 0.35, length(SCREEN_UV - 0.5));
            COLOR = vec4(mix(c, tint.rgb, tint.a) * mix(0.7, 1.0, v), 1.0);
        }
        """;

    public override void _Ready()
    {
        Layer = 60;
        ProcessMode = ProcessModeEnum.Always;
        Visible = false;
        // Receive unhandled input after the HUD and everything else in the parent.
        if (GetParent() is { } parent)
            Callable.From(() => { if (IsInstanceValid(this) && GetParent() == parent) parent.MoveChild(this, 0); }).CallDeferred();
        if (OpenOnReady)
            Callable.From(Open).CallDeferred();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunFlags.IgnoreInput)
            return;
        var escape = @event is InputEventKey { Pressed: true, Echo: false, PhysicalKeycode: Key.Escape } || @event.IsActionPressed("ui_cancel");
        if (!escape)
            return;

        if (!IsOpen)
        {
            if (CanOpen?.Invoke() == false)
                return;
            Open();
        }
        else if (_inOptions || _confirming)
        {
            ShowList();
        }
        else
        {
            Close();
        }

        GetViewport().SetInputAsHandled();
    }

    public void Open()
    {
        if (IsOpen)
            return;
        IsOpen = true;
        var tree = GetTree();
        _wasPaused = tree.Paused;
        tree.Paused = !Net.NetGame.Active; // multiplayer: the game goes on for everyone (Net/NetGame)
        GameSettings.EnsureLoaded();
        Build();
        Visible = true;
        MenuSounds.PageIn();
        if (_root != null)
        {
            _root.Modulate = Colors.Transparent;
            CreateTween().TweenProperty(_root, "modulate:a", 1f, RunFlags.Capture ? 0.01f : 0.15f);
        }

        OpenChanged?.Invoke(true);
    }

    public void Close()
    {
        if (!IsOpen)
            return;
        if (_inOptions)
            GameSettings.Save();
        IsOpen = false;
        _inOptions = false;
        _confirming = false;
        MenuSounds.PageOut();
        GetTree().Paused = _wasPaused;
        Visible = false;
        _root?.QueueFree();
        _root = null;
        _content = null;
        OpenChanged?.Invoke(false);
    }

    private void Build()
    {
        _root?.QueueFree();
        _content = null;
        MenuStyle.UpdateScale(GetViewport().GetVisibleRect().Size);
        _root = new Control { Name = "PauseRoot", Theme = MenuStyle.CreateTheme(MenuStyle.Neutral) };
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        var blur = new ColorRect { MouseFilter = Control.MouseFilterEnum.Stop, Material = new ShaderMaterial { Shader = new Shader { Code = BlurShader } } };
        blur.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(blur);
        ShowList();
    }

    private void SetContent(Control content)
    {
        _content?.QueueFree();
        _content = content;
        _root!.AddChild(content);
    }

    private void ShowList()
    {
        if (_root == null)
            return;
        if (_inOptions)
            GameSettings.Save();
        _inOptions = false;
        _confirming = false;

        var center = new CenterContainer();
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", MenuStyle.Panel(MenuStyle.Neutral, 36));
        center.AddChild(panel);
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(MenuStyle.Px(420), 0) };
        column.AddThemeConstantOverride("separation", MenuStyle.Px(6));
        panel.AddChild(column);

        var subtitle = Subtitle ?? (GameLaunch.Current is { } current ? LevelCatalog.Find(current.LevelId)?.Name : null) ?? "";
        column.AddChild(MenuWidgets.Heading(subtitle, MenuText.T("translatePauseMode", "Pause"), MenuStyle.Neutral, 44));
        column.AddChild(MenuWidgets.Spacer(18));

        var entries = new VBoxContainer();
        entries.AddThemeConstantOverride("separation", MenuStyle.Px(2));
        entries.AddChild(Entry(UiText.L("Fortsetzen"), Close));
        // The original's in-game menu entry "Verbündete" (UI.DiplomacyPanel).
        if (UI.DiplomacyPanel.Current is { } diplomacy && IsInstanceValid(diplomacy))
            entries.AddChild(Entry(MenuText.T("translateMenuGameAlliance", "Verbündete"), () =>
            {
                Close();
                diplomacy.Open();
            }));
        // Save games (Persistence.GameSession): saving in a live game, loading always.
        if (Persistence.GameSession.Current is { } session)
        {
            if (session.CanSave)
                entries.AddChild(Entry(UiText.L("Spiel speichern"), () => ShowSaves(SaveGamesMode.Save)));
            if (!Net.NetGame.Active)
                entries.AddChild(Entry(MenuText.T("translateGameMenuLoadGame", "Spiel laden"), () => ShowSaves(SaveGamesMode.Load)));
        }
        // The campaign: the original's restart asks by the worlds loaded (Earth2150.exe 0x487870): with a mission area
        // "Mission wiederholen?" (back to the mission's start, the base as it was then), in the main base alone
        // "Neustart in der Hauptbasis?" (back to when the base was entered).
        var worlds = Campaigns.CampaignWorlds.Current;
        if (GameLaunch.Current is { } launch && !Net.NetGame.Active)
        {
            var mission = LevelCatalog.Find(launch.LevelId)?.MissionNumber != null;
            var question = worlds switch
            {
                { HasMission: false } => MenuText.T("translateRestartBaseMessage", "Neustart in der Hauptbasis?", stripColon: false),
                { HasMission: true } => MenuText.T("translateRestartMissionMessage", "Mission wiederholen?", stripColon: false),
                _ => mission ? UiText.L("Mission neu starten?") : UiText.L("Spiel neu starten?"),
            };
            entries.AddChild(Entry(MenuText.T("translateMenuGameRestart", "Neustart"), () => Confirm(question, () => GameLaunch.Restart(GetTree()))));
        }

        // Leaving the campaign's main base keeps it as it is ("Fortsetzen" on the campaign page goes on from there).
        var keepsBase = worlds is { HasMission: false };
        var leaveNote = keepsBase ? UiText.L("Die Hauptbasis bleibt, wie sie ist: „Fortsetzen“ auf der Kampagnenseite geht hier weiter.") : null;
        entries.AddChild(Entry(MenuText.T("translateMenuOptions", "Optionen"), ShowOptions));
        entries.AddChild(Entry(UiText.L("Zurück zum Hauptmenü"), () => Confirm(MenuText.T("translateMenuEndMissionQuestion", "Wollen Sie das Spiel verlassen?", stripColon: false),
            () =>
            {
                worlds?.KeepBaseForLater();
                GameLaunch.ReturnToMenu(GetTree());
            }, leaveNote)));
        entries.AddChild(Entry(MenuText.T("translateMainMenuExit", "Beenden"),
            () => Confirm(MenuText.T("translateExitQuestion", "Wollen Sie Earth 2150 beenden?", stripColon: false), () =>
            {
                worlds?.KeepBaseForLater();
                GetTree().Quit();
            }, leaveNote)));
        column.AddChild(entries);
        column.AddChild(MenuWidgets.Spacer(10));
        column.AddChild(MenuWidgets.Text(UiText.L("Esc – Fortsetzen"), 12, MenuStyle.TextFaint));

        SetContent(center);
        entries.GetChild<Control>(0).CallDeferred(Control.MethodName.GrabFocus);
    }

    private MenuEntry Entry(string title, Action action)
    {
        var entry = new MenuEntry { Title = title, Accent = MenuStyle.Neutral, TitleSize = 24 };
        entry.Pressed += () =>
        {
            MenuSounds.Click();
            action();
        };
        return entry;
    }

    private void Confirm(string question, Action yes, string? note = null)
    {
        _confirming = true;
        var center = new CenterContainer();
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", MenuStyle.Panel(MenuStyle.Warn, 36));
        center.AddChild(panel);
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(MenuStyle.Px(460), 0) };
        column.AddThemeConstantOverride("separation", MenuStyle.Px(18));
        panel.AddChild(column);
        var text = MenuWidgets.Text(question, 22, MenuStyle.Text, MenuStyle.Tracked(400, 0.5f));
        text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        column.AddChild(text);
        var noteLabel = MenuWidgets.Text(note ?? UiText.L("Nicht gespeicherter Fortschritt geht verloren."), 14, MenuStyle.TextDim);
        noteLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        column.AddChild(noteLabel);
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        buttons.AddThemeConstantOverride("separation", MenuStyle.Px(12));
        var no = MenuWidgets.Button(MenuText.T("translateConstructorShootToAirNo", "Nein"), ShowList, minWidth: 140);
        buttons.AddChild(no);
        buttons.AddChild(MenuWidgets.Button(MenuText.T("translateConstructorShootToAirYes", "Ja"), () =>
        {
            GameSettings.Save();
            yes();
        }, MenuStyle.Warn, primary: true, minWidth: 140));
        column.AddChild(buttons);
        SetContent(center);
        no.CallDeferred(Control.MethodName.GrabFocus);
    }

    /// <summary>Opens the menu on its "Spiel speichern" or "Spiel laden" page (debug: <c>--save-demo</c>).</summary>
    public void OpenSaves(SaveGamesMode mode)
    {
        Open();
        ShowSaves(mode);
    }

    /// <summary>"Spiel speichern" / "Spiel laden" (Esc goes back to the list).</summary>
    private void ShowSaves(SaveGamesMode mode)
    {
        _confirming = true;
        var host = new MarginContainer();
        host.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        host.AddThemeConstantOverride("margin_left", MenuStyle.Px(160));
        host.AddThemeConstantOverride("margin_right", MenuStyle.Px(160));
        host.AddThemeConstantOverride("margin_top", MenuStyle.Px(100));
        host.AddThemeConstantOverride("margin_bottom", MenuStyle.Px(100));
        host.AddChild(new SaveGamesPage { Mode = mode, OnBack = ShowList, OnSaved = Close });
        SetContent(host);
    }

    private void ShowOptions()
    {
        _inOptions = true;
        var host = new MarginContainer();
        host.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        host.AddThemeConstantOverride("margin_left", MenuStyle.Px(120));
        host.AddThemeConstantOverride("margin_right", MenuStyle.Px(120));
        host.AddThemeConstantOverride("margin_top", MenuStyle.Px(80));
        host.AddThemeConstantOverride("margin_bottom", MenuStyle.Px(80));
        host.AddChild(new OptionsPage { Compact = true, OnBack = ShowList, OnUiScaleChanged = () => { Build(); ShowOptions(); } });
        SetContent(host);
    }
}
