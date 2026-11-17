using Earth2150.Audio;
using Earth2150.Core;
using Earth2150.Formats;
using Earth2150.Formats.Audio;
using Earth2150.Formats.Par;
using Godot;

namespace Earth2150.Menu;

/// <summary>
/// Root of <c>res://scenes/Menu.tscn</c>: the main menu over a live 3D level, with the campaign, skirmish and options
/// pages. Starting a level goes through <see cref="GameLaunch.Start"/> (switches to Main.tscn).
/// User arguments (after "--"):
///   --game-dir=PATH          original installation (otherwise auto-detected)
///   --menu-demo=PAGE         open main|campaign|skirmish|multiplayer|lobby|lobby-join|options|keys|load|replays|pause directly (screenshots;
///                            lobby hosts on --net-port, lobby-join joins it: see Net/LobbyPage)
///   --menu-keys=STATE        key page state for screenshots: capture:ACTION or conflict:ACTION=KEY (KeyBindingsPage)
///   --keys-selftest          headless hotkey check (Controls.KeyBindingsSelfTest): prints KEYS SELFTEST ok=N failed=M and quits
///   --menu-map=ID            preselect a map/mission (skirmish or campaign page)
///   --menu-bg=ID             background level (default: a random showcase map; _Skirmish4 under --capture)
///   --menu-static            freeze the background simulation
///   --menu-battle=off|on|sync  background battle (MenuBattle) off, on regardless of the option, or pre-warmed on the main
///                            thread (default: the option "Gefecht im Hintergrund"; movie captures always pre-warm there)
///   --menu-seed=N            seed of the background battle (default random; 2150 under --capture)
///   --menu-perf[=vsync]      print the backdrop's frame rate (uncapped unless =vsync), simulation and AI time and CPU
///                            every 10 s (MENU PERF), and frames over 50 ms (MENU SPIKE)
///   --menu-autostart=N       press Start on the open campaign/skirmish page after N frames (tests the switch to the game)
///   --menu-convert           start the music/video conversion when the options page opens (with --media-cache=DIR)
///   --media-prompt=on|off|auto  first-start question "convert music & videos now?" (MediaPrompt): force, suppress, or
///                            force and press its main button (ffmpeg install only with --winget=PATH); --ffmpeg=PATH pins ffmpeg
///   --capture=FILE.png       hidden run: save a screenshot after --capture-frames=N (default 90) and quit
///   --no-save                never write settings
///   --settings-file=PATH     settings file instead of user://settings.cfg (tests)
///   --campaign-dir=DIR       campaign saves in DIR instead of user:// (tests; written even under --no-save)
///   --menu-campaign=UCS|ED|LC  faction shown first on the campaign page
/// </summary>
public partial class MainMenu : Node3D
{
    public enum Page
    {
        Main,
        Campaign,
        Skirmish,
        Options,
        /// <summary>Saved games (Persistence.SaveStore).</summary>
        Load,
        /// <summary>Recorded games.</summary>
        Replays,
        /// <summary>Network games: host, join, lobby (Net.LobbyPage).</summary>
        Multiplayer,
    }

    private readonly Dictionary<string, string> _args = new(StringComparer.OrdinalIgnoreCase);
    private MenuBackground? _background;
    private CanvasLayer _layer = null!;
    private Control _root = null!;
    private Control? _mainPage;
    private Control? _subPage;
    private ColorRect _fade = null!;
    private Label _footerRight = null!;
    private Page _page = Page.Main;
    private bool _mounted;
    private string _mountError = "";
    private Control? _mountHint;
    private int _frame;
    private int _captureFrames = 90;
    private string? _capturePath;
    private Vector2 _builtForSize;
    private bool _pauseDemo;
    private int _lastEntry;
    private bool _reloading;

    /// <summary>Accent of the menu (neutral steel blue; pages may tint themselves by faction).</summary>
    public Color Accent { get; private set; } = MenuStyle.Neutral;

    /// <summary>The main page is up and settled (faded in, no other page): the first-start MediaPrompt waits for this.</summary>
    public bool MainPageIdle => _page == Page.Main && !_pauseDemo && _mainPage is { Visible: true } && _fade is { Visible: false };

    public MediaConverter? Converter { get; private set; }

    public override void _Ready()
    {
        ParseArgs();
        if (_args.ContainsKey("keys-selftest"))
        {
            // Headless hotkey check (Controls.KeyBindingsSelfTest), no game data needed.
            GetTree().Quit(Controls.KeyBindingsSelfTest.Run() ? 0 : 1);
            return;
        }

        _capturePath = _args.GetValueOrDefault("capture") is { Length: > 0 } path ? path : null;
        _captureFrames = int.TryParse(_args.GetValueOrDefault("capture-frames"), out var n) ? n : 90;

        GameSettings.EnsureLoaded();
        _mounted = GameAssets.Mount(_args.GetValueOrDefault("game-dir"), out _mountError);
        if (!_mounted)
            GD.PushError(_mountError);

        SetupEnvironment();

        if (MusicPlayer.Instance == null)
            AddChild(new MusicPlayer { Name = "MusicPlayer" });
        if (AudioService.Instance == null && _mounted)
            AddChild(new AudioService { Name = "AudioService" });
        if (_capturePath != null)
            AddChild(new FrameCapture { Name = "FrameCapture", Path = _capturePath, Frames = _captureFrames });
        Converter = MediaConverter.Shared(this); // on the root: a conversion goes on in a game

        _layer = new CanvasLayer { Name = "MenuUi", Layer = 1 };
        AddChild(_layer);
        BuildUi();

        GameSettings.ApplyToScene(this);
        if (_mounted)
            MusicPlayer.Instance?.Play(null, MusicMood.Menu);

        // Load the 3D backdrop after the first frame so the menu appears at once; fade in from black.
        if (_mounted)
            CallDeferred(MethodName.LoadBackground);
        else
            FadeIn();

        // Back from a game started on the campaign page (debriefing, pause menu): reopen that campaign.
        if (Campaigns.CampaignSession.TakeReturnPage() is { } campaignFaction)
        {
            CampaignPage.ShowFaction(campaignFaction);
            ShowPage(Page.Campaign, instant: true);
        }

        var demo = _args.GetValueOrDefault("menu-demo", "");
        switch (demo.ToLowerInvariant())
        {
            case "campaign": ShowPage(Page.Campaign, instant: true); break;
            case "skirmish": ShowPage(Page.Skirmish, instant: true); break;
            case "options" or "keys": ShowPage(Page.Options, instant: true); break;
            case "load": ShowPage(Page.Load, instant: true); break;
            case "replays": ShowPage(Page.Replays, instant: true); break;
            case "multiplayer" or "lobby" or "lobby-join": ShowPage(Page.Multiplayer, instant: true); break;
            case "pause":
                // Simulates the game: no main menu underneath; opens once the backdrop has faded in.
                _mainPage!.Visible = false;
                _pauseDemo = true;
                break;
        }

        // The original opened with its intro: once per start of the game (not when coming back from a game), skippable,
        // and silently left out while the videos aren't converted yet. On a first start the question whether to convert
        // the music and videos comes first; the intro follows when it closes or the conversion is done (MediaPrompt).
        var intro = false;
        if (!MenuVideos.IntroOffered && _mounted)
        {
            MenuVideos.IntroOffered = true;
            intro = GameSettings.PlayIntro && !RunFlags.Capture && demo.Length == 0 && !_args.ContainsKey("no-intro");
        }

        if (_mounted && MediaPrompt.Offer(_args.GetValueOrDefault("media-prompt"), Converter, intro, Accent) is { } prompt)
            AddChild(prompt);
        else if (intro)
            MenuVideos.Play(this, MenuVideos.Intro, quietIfMissing: true);
    }

    /// <summary>Releases the archives and cached meshes on quit; keeps them when switching to the game (faster load).</summary>
    public override void _ExitTree()
    {
        if (GameLaunch.Pending == null)
            GameAssets.Shutdown();
    }

    private void LoadBackground()
    {
        var id = _args.GetValueOrDefault("menu-bg") is { Length: > 0 } bg
            ? bg
            : RunFlags.Capture ? MenuBackground.Showcase[0] : MenuBackground.Showcase[new Random().Next(MenuBackground.Showcase.Length)];
        CreateBackground(id);
        FadeIn();
    }

    private void CreateBackground(string levelId)
    {
        var mode = _args.GetValueOrDefault("menu-battle", "").ToLowerInvariant();
        _background = new MenuBackground
        {
            Name = "Background", LevelId = levelId, Live = !_args.ContainsKey("menu-static"), Battle = WantsBattle(),
            // Movie captures run on a fixed frame clock: the battle must be ready before the first frame, not after some real time.
            WarmupBlocking = mode == "sync" || Engine.GetWriteMoviePath().Length > 0,
            Seed = int.TryParse(_args.GetValueOrDefault("menu-seed"), out var seed) ? seed : RunFlags.Capture ? 2150 : Random.Shared.Next(),
            PerfLog = _args.ContainsKey("menu-perf"),
            PerfVsync = _args.GetValueOrDefault("menu-perf") == "vsync",
        };
        AddChild(_background);
        _background.Load();
        GameSettings.ApplyToScene(this);
        UpdateFooter();
    }

    /// <summary>The background battle: the option, unless --menu-battle=off|on decides.</summary>
    private bool WantsBattle() => _args.GetValueOrDefault("menu-battle", "").ToLowerInvariant() switch
    {
        "off" or "0" or "false" => false,
        "on" or "1" or "true" or "sync" => true,
        _ => GameSettings.MenuBattle,
    };

    /// <summary>
    /// The option "Gefecht im Hintergrund" changed while the menu is open: the backdrop dips to black, reloads the same
    /// map with or without the battle (about a second's load, as at the start) and comes back. The menu stays visible.
    /// </summary>
    private void ReloadBackground()
    {
        if (_background == null || _reloading)
            return;
        _reloading = true;
        var layer = new CanvasLayer { Name = "BackdropVeil", Layer = 0 };
        AddChild(layer);
        var veil = new ColorRect { Color = new Color(0, 0, 0, 0), MouseFilter = Control.MouseFilterEnum.Ignore };
        veil.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        layer.AddChild(veil);
        var tween = CreateTween();
        tween.TweenProperty(veil, "color:a", 1f, 0.35f);
        tween.TweenCallback(Callable.From(() =>
        {
            var old = _background;
            var id = old?.LevelId ?? MenuBackground.Showcase[0];
            if (old != null)
            {
                RemoveChild(old); // leaves the tree now: its battle stops before the new one starts
                old.QueueFree();
            }

            CreateBackground(id);
        }));
        tween.TweenProperty(veil, "color:a", 0f, 0.9f);
        tween.TweenCallback(Callable.From(() =>
        {
            layer.QueueFree();
            _reloading = false;
        }));
    }

    private void FadeIn()
    {
        var tween = CreateTween();
        tween.TweenProperty(_fade, "color:a", 0f, RunFlags.Capture ? 0.05f : 1.2f).SetTrans(Tween.TransitionType.Sine);
        tween.TweenCallback(Callable.From(() =>
        {
            _fade.Visible = false;
            if (_pauseDemo)
                AddChild(new PauseMenu { Name = "PauseMenu", OpenOnReady = true, Subtitle = _background?.LevelName });
        }));
    }

    public override void _Process(double delta)
    {
        _frame++;
        if (_frame % 60 == 0)
            UpdateFooter();
        // The option "Gefecht im Hintergrund" applies at once.
        if (_frame % 30 == 0 && !_reloading && _background is { Loaded: true } background && background.Battle != WantsBattle())
            ReloadBackground();
        var size = GetViewport().GetVisibleRect().Size;
        if ((size - _builtForSize).Length() > 1f)
            RebuildForScale();

        if (_args.TryGetValue("menu-autostart", out var auto) && int.TryParse(auto, out var at) && _frame == at)
        {
            switch (_subPage?.GetChild(0))
            {
                case SkirmishPage skirmish: skirmish.StartNow(); break;
                case CampaignPage campaign: campaign.StartNow(); break;
            }
        }

    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunFlags.IgnoreInput)
            return;
        if (@event.IsActionPressed("ui_cancel") && _page != Page.Main)
        {
            ShowPage(Page.Main);
            GetViewport().SetInputAsHandled();
        }
    }

    // ------------------------------------------------------------------ navigation

    /// <summary>Switches page (fade + slide). The main page stays alive underneath so focus returns to it.</summary>
    public void ShowPage(Page page, bool instant = false)
    {
        if (page == Page.Options && _page != Page.Options)
            GameSettings.EnsureLoaded();
        if (_page == Page.Options && page != Page.Options)
            GameSettings.Save();
        _page = page;

        if (_subPage != null)
        {
            var old = _subPage;
            _subPage = null;
            if (instant)
                old.QueueFree();
            else
            {
                var t = old.CreateTween();
                t.TweenProperty(old, "modulate:a", 0f, 0.15f);
                t.TweenCallback(Callable.From(old.QueueFree));
            }
        }

        if (page == Page.Main)
        {
            MenuSounds.Faction = "MM";
            MenuSounds.PageOut();
            if (_mounted)
                MusicPlayer.Instance?.Play(null, MusicMood.Menu);
            Slide(_mainPage!, true, instant);
            if (_mainPage!.FindChild("Entries", true, false) is Control entries && entries.GetChildCount() > _lastEntry)
                entries.GetChild<Control>(_lastEntry).CallDeferred(Control.MethodName.GrabFocus);
            return;
        }

        MenuSounds.PageIn();
        _lastEntry = page switch { Page.Campaign => 0, Page.Skirmish => 1, Page.Multiplayer => 2, Page.Load => 3, Page.Replays => 4, _ => 5 };
        Slide(_mainPage!, false, instant);
        _subPage = page switch
        {
            Page.Campaign => new CampaignPage
            {
                Name = "CampaignPage", OnBack = () => ShowPage(Page.Main), OnStart = StartGame,
                Preselect = _args.GetValueOrDefault("menu-map"),
            },
            Page.Skirmish => new SkirmishPage
            {
                Name = "SkirmishPage", OnBack = () => ShowPage(Page.Main), OnStart = StartGame,
                Preselect = _args.GetValueOrDefault("menu-map"),
            },
            Page.Multiplayer => new Net.LobbyPage { Name = "LobbyPage", OnBack = () => ShowPage(Page.Main), OnStart = StartGame },
            Page.Load or Page.Replays => new SaveGamesPage
            {
                Name = "SaveGamesPage", Mode = page == Page.Load ? SaveGamesMode.Load : SaveGamesMode.Replays, OnBack = () => ShowPage(Page.Main),
            },
            _ => new OptionsPage
            {
                Name = "OptionsPage", OnBack = () => ShowPage(Page.Main), Converter = Converter, OnUiScaleChanged = RebuildForScale,
                AutoStartConversion = _args.ContainsKey("menu-convert"),
                OpenKeys = _args.GetValueOrDefault("menu-demo", "").Equals("keys", StringComparison.OrdinalIgnoreCase),
                KeysDemo = _args.GetValueOrDefault("menu-keys"),
            },
        };
        var host = new MarginContainer { Name = "PageHost", MouseFilter = Control.MouseFilterEnum.Ignore };
        host.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        host.AddThemeConstantOverride("margin_left", MenuStyle.Px(72));
        host.AddThemeConstantOverride("margin_right", MenuStyle.Px(72));
        host.AddThemeConstantOverride("margin_top", MenuStyle.Px(56));
        host.AddThemeConstantOverride("margin_bottom", MenuStyle.Px(56));
        host.AddChild(_subPage);
        _root.AddChild(host);
        _subPage = host;
        if (!instant)
        {
            host.Modulate = Colors.Transparent;
            host.Position = new Vector2(MenuStyle.Px(40), 0);
            var t = host.CreateTween().SetParallel();
            t.TweenProperty(host, "modulate:a", 1f, 0.22f);
            t.TweenProperty(host, "position:x", 0f, 0.28f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        }
    }

    private static void Slide(Control page, bool visible, bool instant)
    {
        if (instant)
        {
            page.Visible = visible;
            page.Modulate = Colors.White with { A = visible ? 1f : 0f };
            page.Position = Vector2.Zero;
            return;
        }

        page.Visible = true;
        var tween = page.CreateTween().SetParallel();
        tween.TweenProperty(page, "modulate:a", visible ? 1f : 0f, 0.2f);
        tween.TweenProperty(page, "position:x", visible ? 0f : -MenuStyle.Px(40), 0.25f).From(visible ? -MenuStyle.Px(40) : 0f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        if (!visible)
            tween.Chain().TweenCallback(Callable.From(() => page.Visible = false));
    }

    private void StartGame(GameLaunch launch)
    {
        GD.Print($"Menu: starting {launch.LevelId}" + (launch.Skirmish != null ? $" ({launch.Skirmish.Serialize()})" : ""));
        GameSettings.Save();
        _fade.Visible = true;
        var tween = CreateTween();
        tween.TweenProperty(_fade, "color:a", 1f, 0.35f);
        tween.TweenCallback(Callable.From(() => GameLaunch.Start(GetTree(), launch)));
    }

    private void RebuildForScale()
    {
        var page = _page;
        BuildUi();
        if (page != Page.Main)
            ShowPage(page, instant: true);
    }

    // ------------------------------------------------------------------ UI

    private void BuildUi()
    {
        _builtForSize = GetViewport().GetVisibleRect().Size;
        MenuStyle.UpdateScale(_builtForSize);
        MenuStyle.ResetCaches();
        foreach (var child in _layer.GetChildren())
        {
            _layer.RemoveChild(child);
            child.QueueFree();
        }

        _subPage = null;
        _root = new Control { Name = "Root", Theme = MenuStyle.CreateTheme(Accent), MouseFilter = Control.MouseFilterEnum.Ignore };
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _layer.AddChild(_root);

        // Legibility: dark gradient from the left and the bottom over the 3D scene.
        _root.AddChild(Gradient(horizontal: true, 0.86f, 0.62f));
        _root.AddChild(Gradient(horizontal: false, 0.55f, 0.35f));

        _mainPage = BuildMainPage();
        _root.AddChild(_mainPage);

        _fade = new ColorRect { Name = "Fade", Color = _fade?.Color ?? Colors.Black, MouseFilter = Control.MouseFilterEnum.Ignore };
        _fade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _fade.Visible = _fade.Color.A > 0.001f;
        _root.AddChild(_fade);
        _page = Page.Main;
    }

    private static TextureRect Gradient(bool horizontal, float strength, float extent)
    {
        var gradient = new Gradient();
        gradient.SetColor(0, new Color(0.01f, 0.015f, 0.02f, strength));
        gradient.SetColor(1, new Color(0.01f, 0.015f, 0.02f, 0f));
        gradient.SetOffset(1, extent);
        gradient.AddPoint(extent * 0.45f, new Color(0.01f, 0.015f, 0.02f, strength * 0.7f));
        var texture = new GradientTexture2D
        {
            Gradient = gradient, Width = 256, Height = 256,
            FillFrom = horizontal ? new Vector2(0, 0) : new Vector2(0, 1),
            FillTo = horizontal ? new Vector2(1, 0) : new Vector2(0, 0),
        };
        var rect = new TextureRect { Texture = texture, StretchMode = TextureRect.StretchModeEnum.Scale, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore };
        rect.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        return rect;
    }

    private Control BuildMainPage()
    {
        var page = new Control { Name = "MainPage", MouseFilter = Control.MouseFilterEnum.Ignore };
        page.SetAnchorsPreset(Control.LayoutPreset.FullRect);

        // Title block.
        var title = new VBoxContainer { Name = "Title", Position = MenuStyle.Px(112, 110) };
        title.AddThemeConstantOverride("separation", MenuStyle.Px(4));
        var kicker = MenuWidgets.Text("ESCAPE FROM THE BLUE PLANET", 15, Accent with { A = 0.9f }, MenuStyle.Tracked(500, 6f));
        var name = MenuWidgets.Text("EARTH 2150", 104, MenuStyle.Text, MenuStyle.Tracked(300, 14f));
        name.AddThemeConstantOverride("line_spacing", 0);
        const float barWidth = 64f, barGap = 6f, tracking = 7f;
        var rule = new HBoxContainer();
        rule.AddThemeConstantOverride("separation", MenuStyle.Px(barGap));
        foreach (var faction in new[] { ParFaction.ED, ParFaction.UCS, ParFaction.LC })
            rule.AddChild(new ColorRect { Color = MenuStyle.FactionAccent(faction), CustomMinimumSize = MenuStyle.Px(barWidth, 3) });
        // The name under the three faction bars, one word centred under each bar (labels exactly a bar wide; the letter
        // spacing is not added after the last letter, so centring the label centres the letters).
        var tag = new HBoxContainer();
        tag.AddThemeConstantOverride("separation", MenuStyle.Px(barGap));
        foreach (var word in new[] { "BLUE", "HEAT", "PORT" })
        {
            var label = MenuWidgets.Text(word, 13, MenuStyle.TextFaint, MenuStyle.Tracked(500, tracking), HorizontalAlignment.Center);
            label.CustomMinimumSize = new Vector2(MenuStyle.Px(barWidth), 0);
            tag.AddChild(label);
        }
        title.AddChild(name);
        title.AddChild(kicker);
        title.AddChild(MenuWidgets.Spacer(14));
        title.AddChild(rule);
        title.AddChild(MenuWidgets.Spacer(4));
        title.AddChild(tag);
        page.AddChild(title);

        // Entries.
        // Seven entries (with Mehrspieler) fit above the footer from y = 410 at 1080p.
        var entries = new VBoxContainer { Name = "Entries", Position = MenuStyle.Px(100, 410) };
        entries.AddThemeConstantOverride("separation", MenuStyle.Px(6));
        var campaignCount = _mounted ? LevelCatalog.All.Count(m => m.MissionNumber != null) : 0;
        var skirmishCount = _mounted ? LevelCatalog.Skirmish.Count : 0;
        var campaigns = _mounted
            ? UiText.P("{0} · {1} · {2}  —  {3} Mission", "{0} · {1} · {2}  —  {3} Missionen", campaignCount, MenuStyle.CampaignName(ParFaction.UCS), MenuStyle.CampaignName(ParFaction.ED), MenuStyle.CampaignName(ParFaction.LC), campaignCount)
            : "";
        entries.AddChild(Entry(UiText.L("Kampagne"), campaigns, () => ShowPage(Page.Campaign), _mounted));
        entries.AddChild(Entry(MenuText.T("translateMainMenuSkirmish", "Skirmish"), _mounted ? UiText.P("{0} Karte gegen den Computer", "{0} Karten gegen den Computer", skirmishCount) : "", () => ShowPage(Page.Skirmish), _mounted));
        entries.AddChild(Entry(MenuText.T("translateMainMenuMultiplayer", "Multiplayer"), _mounted ? UiText.L("Im Netzwerk gegeneinander und miteinander spielen") : "",
            () => ShowPage(Page.Multiplayer), _mounted));
        entries.AddChild(Entry(MenuText.T("translateGameMenuLoadGame", "Spiel laden"), UiText.L("Gespeicherte Spiele fortsetzen"), () => ShowPage(Page.Load), _mounted));
        entries.AddChild(Entry(UiText.L("Wiederholungen"), UiText.L("Aufgezeichnete Spiele ansehen"), () => ShowPage(Page.Replays), _mounted));
        entries.AddChild(Entry(MenuText.T("translateMenuOptions", "Optionen"), UiText.L("Grafik, Audio, Steuerung, Musik & Videos"), () => ShowPage(Page.Options), true));
        entries.AddChild(Entry(MenuText.T("translateMainMenuExit", "Beenden"), "", () => GetTree().Quit(), true));
        page.AddChild(entries);
        entries.GetChild<Control>(_mounted ? 0 : 5).CallDeferred(Control.MethodName.GrabFocus); // else Optionen

        if (!_mounted)
        {
            // No original found: a panel beside the (disabled) entries says so and offers the folder dialog.
            // Anchored to the right half, so it fits beside the entries at any aspect ratio (4:3 included).
            var panel = new PanelContainer { Name = "GameDir", AnchorLeft = 0.5f, AnchorRight = 1f, OffsetTop = MenuStyle.Px(420), OffsetRight = -MenuStyle.Px(96) };
            panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
            {
                BgColor = new Color(0, 0, 0, 0.5f), BorderColor = MenuStyle.Warn with { A = 0.7f }, BorderWidthLeft = MenuStyle.Px(3),
                ContentMarginLeft = MenuStyle.Px(22), ContentMarginRight = MenuStyle.Px(22), ContentMarginTop = MenuStyle.Px(18), ContentMarginBottom = MenuStyle.Px(18),
            });
            var box = new VBoxContainer();
            box.AddThemeConstantOverride("separation", MenuStyle.Px(10));
            var error = MenuWidgets.Text(UiText.L(_mountError), 16, MenuStyle.Warn); // German source text from GameAssets.Mount
            error.Set("autowrap_mode", (int)TextServer.AutowrapMode.WordSmart);
            box.AddChild(error);
            _mountHint = MenuWidgets.Text(UiText.L("Blue Heat Port benötigt das Originalspiel (GOG oder Steam). Bitte wählen Sie den Ordner, in dem Earth2150.exe liegt."), 14, MenuStyle.TextDim);
            _mountHint.Set("autowrap_mode", (int)TextServer.AutowrapMode.WordSmart);
            box.AddChild(_mountHint);
            box.AddChild(MenuWidgets.Spacer(2));
            var pick = MenuWidgets.Button(UiText.L("Earth-2150-Ordner wählen …"), PickGameDirectory, Accent, primary: true, minWidth: 320);
            pick.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
            box.AddChild(pick);
            panel.AddChild(box);
            page.AddChild(panel);
        }

        // Footer: data source left, backdrop + track right.
        var left = MenuWidgets.Text(_mounted ? UiText.F("Originaldaten: {0}", GameAssets.GameDirectory) : UiText.L("Keine Originaldaten gefunden"), 12, MenuStyle.TextDim);
        Shadow(left);
        left.SetAnchorsPreset(Control.LayoutPreset.BottomLeft);
        left.OffsetLeft = MenuStyle.Px(112);
        left.OffsetRight = MenuStyle.Px(900);
        left.OffsetTop = -MenuStyle.Px(72);
        left.OffsetBottom = -MenuStyle.Px(40);
        page.AddChild(left);

        // The original's films to watch again: the intro and the credits.
        if (_mounted)
        {
            var films = new HBoxContainer { Name = "Films" };
            films.AddThemeConstantOverride("separation", MenuStyle.Px(10));
            films.AddChild(MenuWidgets.Button(UiText.L("▶  Intro"), () => MenuVideos.Play(this, MenuVideos.Intro), minWidth: 150));
            films.AddChild(MenuWidgets.Button($"▶  {MenuText.T("translateMainMenuCredits", "Credits")}", () => MenuVideos.Play(this, [MenuVideos.Credits]), minWidth: 150));
            films.SetAnchorsPreset(Control.LayoutPreset.BottomLeft);
            films.OffsetLeft = MenuStyle.Px(112);
            films.OffsetTop = -MenuStyle.Px(132);
            films.OffsetBottom = -MenuStyle.Px(82);
            page.AddChild(films);
        }

        _footerRight = MenuWidgets.Text("", 12, MenuStyle.TextDim, align: HorizontalAlignment.Right);
        Shadow(_footerRight);
        _footerRight.SetAnchorsPreset(Control.LayoutPreset.BottomRight);
        _footerRight.GrowHorizontal = Control.GrowDirection.Begin;
        _footerRight.OffsetLeft = -MenuStyle.Px(700);
        _footerRight.OffsetRight = -MenuStyle.Px(56);
        _footerRight.OffsetTop = -MenuStyle.Px(72);
        _footerRight.OffsetBottom = -MenuStyle.Px(40);
        page.AddChild(_footerRight);
        UpdateFooter();
        return page;
    }

    /// <summary>Soft drop shadow for small text over the bright parts of the backdrop.</summary>
    private static void Shadow(Label label)
    {
        label.AddThemeColorOverride("font_shadow_color", new Color(0, 0, 0, 0.75f));
        label.AddThemeConstantOverride("shadow_offset_x", 1);
        label.AddThemeConstantOverride("shadow_offset_y", 1);
        label.AddThemeConstantOverride("shadow_outline_size", MenuStyle.Px(3));
    }

    private MenuEntry Entry(string title, string caption, Action action, bool enabled)
    {
        var entry = new MenuEntry { Title = title, Caption = caption, Accent = Accent, Disabled = !enabled };
        entry.Pressed += () =>
        {
            MenuSounds.Click();
            action();
        };
        return entry;
    }

    private void UpdateFooter()
    {
        if (_footerRight == null || !IsInstanceValid(_footerRight))
            return;
        var parts = new List<string>();
        if (_background is { Loaded: true })
            parts.Add(UiText.F("Schauplatz: {0}", _background.LevelName));
        if (_background?.BattleState is { Phase: MenuBattlePhase.Running } battle)
            parts.Add(UiText.F("Gefecht: {0}", string.Join(" · ", battle.Setup.ComputerSlots.Select(s => s.Faction))));
        if (MusicPlayer.Instance?.CurrentTrack is { } track)
            parts.Add($"♪ {System.IO.Path.GetFileNameWithoutExtension(track.FilePath)}");
        _footerRight.Text = string.Join("     ", parts);
    }

    // ------------------------------------------------------------------ scene

    private void SetupEnvironment()
    {
        // Late afternoon: low warm sun, cool sky, aerial haze for depth.
        var haze = new Color(0.6f, 0.57f, 0.55f);
        var sky = new ProceduralSkyMaterial
        {
            SkyTopColor = new Color(0.1f, 0.16f, 0.27f),
            SkyHorizonColor = haze,
            SkyCurve = 0.18f,
            // Below the horizon (beyond the map edge) the sky is the same haze as the fog, so the edge dissolves.
            GroundHorizonColor = haze,
            GroundBottomColor = haze.Darkened(0.06f),
            GroundCurve = 0.5f,
            SunAngleMax = 14f,
        };
        var environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Sky,
            Sky = new Sky { SkyMaterial = sky },
            AmbientLightSource = Godot.Environment.AmbientSource.Sky,
            AmbientLightEnergy = 0.55f,
            TonemapMode = Godot.Environment.ToneMapper.Aces,
            TonemapExposure = 1.05f,
            SsaoEnabled = true,
            SsaoRadius = 1.4f,
            SsaoIntensity = 1.8f,
            GlowEnabled = true,
            GlowIntensity = 0.55f,
            GlowBloom = 0.06f,
            FogEnabled = true,
            FogMode = Godot.Environment.FogModeEnum.Depth,
            FogDepthBegin = 45f,
            FogDepthEnd = 150f,
            FogDepthCurve = 1.1f,
            FogLightColor = haze,
            FogDensity = 1f,
            FogSkyAffect = 0f,
            FogAerialPerspective = 0f,
            AdjustmentEnabled = true,
            AdjustmentSaturation = 0.92f,
            AdjustmentContrast = 1.06f,
        };
        AddChild(new WorldEnvironment { Name = "WorldEnvironment", Environment = environment });
        AddChild(new DirectionalLight3D
        {
            Name = "Sun",
            RotationDegrees = new Vector3(-24, -128, 0),
            LightEnergy = 1.45f,
            LightColor = new Color(1f, 0.84f, 0.66f),
            ShadowEnabled = true,
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel4Splits,
            DirectionalShadowMaxDistance = 160f,
        });
    }

    private void ParseArgs()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            var trimmed = arg.TrimStart('-');
            var eq = trimmed.IndexOf('=');
            if (eq < 0)
                _args[trimmed] = "";
            else
                _args[trimmed[..eq]] = trimmed[(eq + 1)..];
        }
    }

    // ------------------------------------------------------------------ original game folder

    /// <summary>Lets the player point the port at the original game: the OS folder dialog where there is one.</summary>
    private void PickGameDirectory()
    {
        var dialog = new FileDialog
        {
            Title = UiText.L("Earth-2150-Ordner wählen"), FileMode = FileDialog.FileModeEnum.OpenDir, Access = FileDialog.AccessEnum.Filesystem,
            UseNativeDialog = true, CurrentDir = GameSettings.GameDirectory.Length > 0 ? GameSettings.GameDirectory : @"C:\",
        };
        // The OS dialog is a window of its own; in exclusive fullscreen opening it would make the screen switch modes
        // (and may leave it behind the game). While it is open the game shows as a borderless window over the screen.
        var exclusive = !RunFlags.Capture && DisplayServer.WindowGetMode() == DisplayServer.WindowMode.ExclusiveFullscreen;
        if (exclusive)
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Fullscreen);
        dialog.DirSelected += dir =>
        {
            dialog.QueueFree();
            if (exclusive)
                GameSettings.ApplyDisplay();
            ApplyGameDirectory(dir);
        };
        dialog.Canceled += () =>
        {
            dialog.QueueFree();
            if (exclusive)
                GameSettings.ApplyDisplay();
        };
        AddChild(dialog);
        dialog.PopupCenteredRatio(0.6f);
    }

    /// <summary>Saves the installation a chosen folder belongs to (see <see cref="GameInstall.Resolve"/>) and restarts the menu with it.</summary>
    private void ApplyGameDirectory(string chosen)
    {
        var dir = GameInstall.Resolve(chosen);
        if (dir == null)
        {
            _mountHint?.Set("text", UiText.F("In „{0}“ liegt kein Earth 2150 (WDFiles\\Meshes.wd fehlt). Bitte wählen Sie den Ordner, in dem Earth2150.exe liegt.", chosen));
            return;
        }

        GameSettings.GameDirectory = dir;
        GameSettings.Save(); // under --no-save the choice holds for this run only
        GetTree().ChangeSceneToFile("res://scenes/Menu.tscn");
    }
}
