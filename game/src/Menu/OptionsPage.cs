using Earth2150.Audio;
using Earth2150.Core;
using Earth2150.Formats.Audio;
using Godot;

namespace Earth2150.Menu;

/// <summary>
/// Settings page (main menu and pause menu): volumes per bus, camera and interface, graphics, and the one-time
/// conversion of the original music and videos. Changes apply immediately; the owner saves on close
/// (<see cref="GameSettings.Save"/>, which is a no-op under --no-save).
/// </summary>
public partial class OptionsPage : Control
{
    public Action? OnBack { get; set; }
    /// <summary>Converter node to use; one is created under this page if none is given or found.</summary>
    public MediaConverter? Converter { get; set; }
    /// <summary>The UI scale or the UI language changed; the owner rebuilds its UI (reopening this page). Without it the page rebuilds itself.</summary>
    public Action? OnUiScaleChanged { get; set; }
    /// <summary>Compact layout for the pause menu (single column, no header kicker).</summary>
    public bool Compact { get; set; }
    /// <summary>Debug (--menu-convert): press "convert" as soon as the page opens.</summary>
    public bool AutoStartConversion { get; set; }
    /// <summary>Debug (--menu-demo=keys): open the "Tastenbelegung" sub-page at once, with <see cref="KeysDemo"/>.</summary>
    public bool OpenKeys { get; set; }
    /// <summary>Debug state for the key page (--menu-keys=capture:ACTION|conflict:ACTION=KEY).</summary>
    public string? KeysDemo { get; set; }

    private static readonly Vector2I[] CommonResolutions =
    [
        new(1280, 720), new(1366, 768), new(1600, 900), new(1920, 1080), new(1920, 1200), new(2560, 1080), new(2560, 1440),
        new(3440, 1440), new(3840, 2160),
    ];

    private static readonly float[] UiScales = [0.75f, 0.9f, 1f, 1.1f, 1.25f, 1.5f];

    /// <summary>Render sizes offered outside windowed mode, as parts of the screen (within "Renderauflösung"'s 50-100 %).</summary>
    private static readonly float[] RenderScales = [1f, 0.9f, 0.8f, 0.75f, 2f / 3f, 0.6f, 0.5f];

    private readonly Color _accent = MenuStyle.Neutral;
    private ProgressBar _progress = null!;
    private Label _mediaStatus = null!;
    private Label _mediaFile = null!;
    private Button _convert = null!;
    private Button _cancel = null!;
    private OptionButton? _resolution;
    /// <summary>
    /// The choices behind <see cref="_resolution"/>'s items: window sizes in windowed mode (Scale unused), else 3D render
    /// sizes with the render scale each one sets.
    /// </summary>
    private readonly List<(Vector2I Size, float Scale)> _resolutionChoices = [];
    private HSlider? _renderScale;
    private Label? _renderScaleReadout;
    private bool _subscribed;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        Theme = MenuStyle.CreateTheme(_accent);
        GameSettings.EnsureLoaded();
        var frame = PageFrame.Build(this, Compact ? MenuText.T("translatePauseMode", "Pause") : UiText.L("System"), MenuText.T("translateMenuOptions", "Optionen"), _accent);
        if (RunFlags.NoSave)
            frame.HeaderRight.AddChild(MenuWidgets.Text(UiText.L("--no-save: Änderungen werden nicht gespeichert"), 13, MenuStyle.Warn));

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        frame.Body.AddChild(scroll);
        var columns = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        columns.AddThemeConstantOverride("separation", MenuStyle.Px(56));
        scroll.AddChild(columns);

        var left = Column();
        var right = Column();
        columns.AddChild(left);
        columns.AddChild(right);

        // "Steuerung & Oberfläche" first: its first row is the UI language, easy to find in either language.
        BuildControls(left);
        left.AddChild(MenuWidgets.Spacer(18));
        BuildGame(left); // OptionsPage.Game.cs
        left.AddChild(MenuWidgets.Spacer(18));
        BuildAudio(left);
        BuildGraphics(right);
        right.AddChild(MenuWidgets.Spacer(18));
        BuildWorld(right);
        right.AddChild(MenuWidgets.Spacer(18));
        BuildMedia(right);

        // "Zurück" on the left like on every other page.
        frame.Footer.AddChild(MenuWidgets.Button(MenuText.T("translateGameMenuBack", "Zurück"), Close, _accent, primary: true, minWidth: 200));
        frame.Footer.AddChild(MenuWidgets.Expander());
        frame.Footer.AddChild(MenuWidgets.Button(UiText.L("Standardwerte"), ResetDefaults, minWidth: 180));
        if (OpenKeys)
            Callable.From(ShowKeys).CallDeferred();
    }

    /// <summary>Shows the "Tastenbelegung" sub-page in place of the options (its Back returns here).</summary>
    private void ShowKeys()
    {
        var frame = GetNodeOrNull<Control>("Frame");
        if (frame == null || GetNodeOrNull("KeyBindings") != null)
            return;
        frame.Visible = false;
        var page = new KeyBindingsPage { Name = "KeyBindings", Compact = Compact, Demo = KeysDemo };
        KeysDemo = null;
        page.OnBack = () =>
        {
            page.QueueFree();
            frame.Visible = true;
        };
        AddChild(page);
    }

    private static VBoxContainer Column()
    {
        var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        column.AddThemeConstantOverride("separation", MenuStyle.Px(4));
        // The scroll container clips at its top edge; keep accents (Ä) of the first heading visible.
        column.AddChild(MenuWidgets.Spacer(6));
        return column;
    }

    private void Close()
    {
        GameSettings.Save();
        OnBack?.Invoke();
    }

    private void ResetDefaults()
    {
        var scale = GameSettings.UiScale;
        GameSettings.ResetToDefaults();
        GameSettings.Apply();
        Rendering.TextureUpscale.ApplyChoice(this); // "Texturen hochskalieren" back to Aus switches live too
        if (!Mathf.IsEqualApprox(scale, GameSettings.UiScale) && OnUiScaleChanged != null)
        {
            OnUiScaleChanged();
            return;
        }

        // Rebuild in place so every widget shows the defaults.
        RebuildInPlace();
    }

    private void RebuildInPlace()
    {
        var parent = GetParent();
        var index = GetIndex();
        var copy = new OptionsPage { Name = Name, OnBack = OnBack, Converter = Converter, OnUiScaleChanged = OnUiScaleChanged, Compact = Compact };
        parent.RemoveChild(this);
        parent.AddChild(copy);
        parent.MoveChild(copy, index);
        QueueFree();
    }

    // ------------------------------------------------------------------ sections

    private void BuildAudio(VBoxContainer column)
    {
        column.AddChild(MenuWidgets.Section(MenuText.T("translateOptionsVolume", "Lautstärke"), _accent));
        column.AddChild(Volume(UiText.L("Gesamt"), GameSettings.MasterVolume, v => GameSettings.MasterVolume = v));
        column.AddChild(Volume(MenuText.T("translateOptionsMusic", "Musik"), GameSettings.MusicVolume, v => GameSettings.MusicVolume = v));
        column.AddChild(Volume(MenuText.T("translateOptionsSoundFX", "Soundeffekte"), GameSettings.EffectsVolume, v => GameSettings.EffectsVolume = v));
        column.AddChild(Volume(MenuText.T("translateOptionsUnitSpeech", "Sprachausgabe"), GameSettings.VoiceVolume, v => GameSettings.VoiceVolume = v));
        column.AddChild(Volume(MenuText.T("translateOptionsInterfaceSound", "Interface"), GameSettings.UiVolume, v => GameSettings.UiVolume = v));
        column.AddChild(MenuWidgets.Row(UiText.L("Einheitenstimmen"), Toggle(GameSettings.UnitVoices, on => { GameSettings.UnitVoices = on; GameSettings.ApplyAudio(); }),
            UiText.L("Einheiten antworten auf Auswahl und Befehle.")));
        column.AddChild(MenuWidgets.Row(MenuText.T("translateOptionsBuildingsSpeech", "Basismeldungen"), Toggle(GameSettings.AdvisorMessages, on => { GameSettings.AdvisorMessages = on; GameSettings.ApplyAudio(); }),
            UiText.L("Angriffe, Produktion und Forschung werden angesagt.")));
        column.AddChild(WeatherSoundsRow()); // OptionsPage.Game.cs
    }

    private static Control Volume(string label, float value, Action<float> set) =>
        MenuWidgets.Row(label, MenuWidgets.Slider(0, 1, 0.01, value, MenuWidgets.Percent, v =>
        {
            set((float)v);
            GameSettings.ApplyAudio();
        }));

    private void BuildControls(VBoxContainer column)
    {
        column.AddChild(MenuWidgets.Section(UiText.L("Steuerung & Oberfläche"), _accent));
        // "Automatisch" first (named after the language it picks), then every language with a table, each in its own language.
        var auto = GameSettings.AutoUiLanguage;
        var autoLabel = GameAssets.Files != null && UiText.IsSupported(GameAssets.LanguageCode)
            ? UiText.F("Automatisch (wie das Originalspiel: {0})", UiText.NameOf(auto))
            : UiText.F("Automatisch ({0})", UiText.NameOf(auto));
        var languages = UiText.Available.Prepend((Code: UiText.Auto, Name: autoLabel)).ToArray();
        var languageIndex = GameSettings.UiLanguageIsAuto ? 0 : Array.FindIndex(languages, l => l.Code == GameSettings.EffectiveUiLanguage);
        column.AddChild(MenuWidgets.Row(UiText.L("Sprache der Oberfläche"), MenuWidgets.Options(languages.Select(l => l.Name), Math.Max(languageIndex, 0), i =>
        {
            GameSettings.UiLanguage = languages[i].Code;
            GameSettings.ApplyLanguage();
            // The menus are rebuilt in the new language (main menu and this page; in a game also the HUD, GameHud).
            Callable.From(() => (OnUiScaleChanged ?? RebuildInPlace)()).CallDeferred();
        }), UiText.L("Sprache der eigenen Texte von Blue Heat Port: Menüs, Optionen, HUD und Hinweise. Texte des Originalspiels " +
            "(Einheiten, Befehle, Missionen) kommen aus der Installation und bleiben in deren Sprache.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Rand-Scrollen"), Toggle(GameSettings.EdgeScroll, on => { GameSettings.EdgeScroll = on; GameSettings.Apply(display: false); }),
            UiText.L("Die Kamera bewegt sich, wenn der Mauszeiger den Bildschirmrand berührt.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Mauszeiger im Fenster halten"), Toggle(GameSettings.ConfineMouse, on => { GameSettings.ConfineMouse = on; GameSettings.Apply(display: false); }),
            UiText.L("Im Spiel bleibt der Mauszeiger im Spielfenster, damit das Rand-Scrollen auch im Fenster, neben einem zweiten Bildschirm " +
            "und im Godot-Editor funktioniert. Alt+Tab oder ein Klick in ein anderes Fenster gibt ihn frei.")));
        column.AddChild(MenuWidgets.Row(MenuText.T("translateOptionsScrollingSpeed", "Scrollgeschwindigkeit"),
            MenuWidgets.Slider(0.25, 3, 0.05, GameSettings.ScrollSpeed, v => UiText.F("{0:0.00}×", v), v =>
            {
                GameSettings.ScrollSpeed = (float)v;
                GameSettings.Apply(display: false);
            }), UiText.L("Kamera mit W A S D oder den Pfeiltasten bewegen, mit gehaltener Shift-Taste schneller (änderbar unter „Tastenbelegung“).")));
        column.AddChild(MenuWidgets.Row(UiText.L("Maximaler Zoom"),
            MenuWidgets.Slider(GameSettings.MinCameraMaxDistance, Camera.RtsCamera.FarthestZoom, 10, GameSettings.CameraMaxDistance,
                v => UiText.F("{0} %", Mathf.RoundToInt(v / Camera.RtsCamera.FarthestZoom * 100)), v =>
                {
                    GameSettings.CameraMaxDistance = (float)v;
                    GameSettings.Apply(display: false);
                }), UiText.L("Wie weit die Kamera herauszoomen kann. 100 % ist die größte Entfernung; weniger hält die Ansicht näher am Geschehen.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Mausrad-Zoom umkehren"), Toggle(GameSettings.InvertWheelZoom, on => { GameSettings.InvertWheelZoom = on; GameSettings.Apply(display: false); })));
        column.AddChild(MenuWidgets.Row(UiText.L("Maussteuerung"),
            MenuWidgets.Options([UiText.L("Original (Linksklick: Befehle)"), UiText.L("Modern (Rechtsklick: Befehle)")], (int)GameSettings.MouseScheme,
                i => GameSettings.MouseScheme = (MouseScheme)i),
            UiText.L("Original wie in Earth 2150: Linksklick wählt aus und gibt den Befehl, den der Mauszeiger zeigt; ein kurzer Rechtsklick " +
            "bricht ab oder hebt die Auswahl auf; rechte Maustaste halten und ziehen dreht und neigt die Kamera (mit der linken Taste dazu: " +
            "zoomen), Mitteltaste ziehen zoomt (wie in Lost Souls). Modern: Rechtsklick gibt Befehle, Mitteltaste ziehen dreht und neigt die Kamera.")));
        var keys = new HBoxContainer();
        keys.AddChild(MenuWidgets.Button(UiText.L("Tasten ändern …"), ShowKeys, minWidth: 220));
        column.AddChild(MenuWidgets.Row(UiText.L("Tastenbelegung"), keys, UiText.L("Alle Spieltasten: Kamera, Befehle, Bauen, Ansicht und System.")));
        var scaleIndex = Array.FindIndex(UiScales, s => Mathf.IsEqualApprox(s, GameSettings.UiScale));
        column.AddChild(MenuWidgets.Row(UiText.L("Größe der Oberfläche"), MenuWidgets.Options(UiScales.Select(s => UiText.F("{0} %", Mathf.RoundToInt(s * 100))), scaleIndex < 0 ? 2 : scaleIndex, i =>
        {
            GameSettings.UiScale = UiScales[i];
            GameSettings.Apply(display: false);
            OnUiScaleChanged?.Invoke();
        })));
        var bars = new[] { UiText.L("Auswahl & beschädigt"), UiText.L("Immer"), UiText.L("Nur Auswahl") };
        column.AddChild(MenuWidgets.Row(UiText.L("Lebensbalken"), MenuWidgets.Options(bars, (int)GameSettings.HealthBars, i =>
        {
            GameSettings.HealthBars = (HealthBarMode)i;
            GameSettings.Apply(display: false);
        }), UiText.L("Wann Einheiten ihren Lebensbalken zeigen. Unter dem Mauszeiger immer.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Mauszeiger"), MenuWidgets.Options([UiText.L("Original"), UiText.L("Normal (System)")], GameSettings.OriginalCursor ? 0 : 1, i =>
        {
            GameSettings.OriginalCursor = i == 0;
            UI.GameCursor.Apply();
        }), UiText.L("Original: der animierte Mauszeiger des Originals in der Farbe der eigenen Rasse, im Spiel mit dem Symbol des Befehls unter der Maus " +
            "(Angreifen, Fahren, Reparieren, Bauen …) und Pfeilen beim Rand-Scrollen. Normal: der gewohnte Mauszeiger von Windows.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Uhrzeit anzeigen"), Toggle(GameSettings.ShowClock, on => GameSettings.ShowClock = on),
            UiText.L("Uhrzeit im Spiel oben in der Leiste, dazu die Spielzeit und in der Kampagne die verbleibenden Tage bis zur Evakuierung.")));
        column.AddChild(MenuWidgets.Row(UiText.L("12-Stunden-Uhr (AM/PM)"), Toggle(GameSettings.Clock12Hour, on => GameSettings.Clock12Hour = on),
            UiText.L("Uhrzeit wie im Original im 12-Stunden-Format mit AM und PM. Aus: 24-Stunden-Format (z. B. 14:30).")));
        column.AddChild(MenuWidgets.Row(UiText.L("Werftplätze anzeigen"), Toggle(GameSettings.ShipyardSpots, on => GameSettings.ShipyardSpots = on),
            UiText.L("Wie im Original: Beim Bauen einer Werft sind alle Stellen im Bild am Boden markiert, an denen sie stehen kann.")));
    }

    private static readonly float[] DayLengths = [GameSettings.OriginalDayMinutes, 12f, 24f, 36f, 48f];

    private void BuildWorld(VBoxContainer column)
    {
        column.AddChild(MenuWidgets.Section(UiText.L("Welt & Wetter"), _accent));
        column.AddChild(MenuWidgets.Row(UiText.L("Tag-und-Nacht-Wechsel"), Toggle(GameSettings.DayNightCycle, on => { GameSettings.DayNightCycle = on; GameSettings.ApplyWorld(); })));
        var lengthIndex = Array.FindIndex(DayLengths, d => Mathf.IsEqualApprox(d, GameSettings.DayLengthMinutes));
        column.AddChild(MenuWidgets.Row(UiText.L("Tageslänge"), MenuWidgets.Options(DayLengths.Select(d => Mathf.IsEqualApprox(d, GameSettings.OriginalDayMinutes)
            ? UiText.L("Original (13 Min. 39 s)")
            : UiText.P("{0:0} Minute", "{0:0} Minuten", Mathf.RoundToInt(d), d)), lengthIndex < 0 ? 2 : lengthIndex, i =>
        {
            GameSettings.DayLengthMinutes = DayLengths[i];
            GameSettings.ApplyWorld();
        }), UiText.L("Echtzeit für einen ganzen Tag bei normaler Spielgeschwindigkeit. Original: wie in Earth 2150 dauert ein Tag 13 Min. 39 s und beginnt um 9 Uhr; der Countdown der Kampagne zählt diese Tage.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Wetter"), Toggle(GameSettings.RandomWeather, on => { GameSettings.RandomWeather = on; GameSettings.ApplyWorld(); }),
            UiText.L("Regen, Schnee, Gewitter, Sandstürme, Asche und Nebel je nach Klima der Karte. Aus: kein Zufallswetter (das Wetter der Missionen bleibt).")));
        column.AddChild(MenuWidgets.Row(UiText.L("Niederschlag anzeigen"), Toggle(GameSettings.WeatherParticles, on => { GameSettings.WeatherParticles = on; GameSettings.ApplyWorld(); })));
        column.AddChild(MenuWidgets.Row(UiText.L("Neues Wetter"), Toggle(GameSettings.WeatherSystems, on => { GameSettings.WeatherSystems = on; GameSettings.ApplyWorld(); }),
            UiText.L("Wetterfronten, Gewitterzellen, Schneeböen, Sandstürme, Aschewolken und Nebelbänke ziehen mit dem Wind über die Karte; der Boden wird nur dort nass, wo es regnet. Aus: einheitliches Wetter auf der ganzen Karte.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Wolken"), Toggle(GameSettings.Clouds, on => { GameSettings.Clouds = on; GameSettings.ApplyWorld(); }),
            UiText.L("Ziehende Wolken mit Schatten auf Gelände, Wasser, Einheiten und Gebäuden; weit herausgezoomt sichtbare Wolkenfetzen.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Nebel"), Toggle(GameSettings.GroundFog, on => { GameSettings.GroundFog = on; GameSettings.ApplyWorld(); }),
            UiText.L("Bodennebel wie im Original: dicht in der Morgendämmerung, mittags klar, bei Schnee, Regen und Nebelbänken dichter. Die Umgebung der Kamera bleibt frei.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Nebel des Krieges"), MenuWidgets.Options([UiText.L("Original (Nebel)"), UiText.L("Modern (abgedunkelt)"), UiText.L("Aus (alles sichtbar)"), UiText.L("Nur Minikarte")],
            GameSettings.FogOfWarOff ? GameSettings.FogOfWarKeepMinimap ? 3 : 2 : GameSettings.FogStyle == World.FogOfWarStyle.Modern ? 1 : 0, i =>
            {
                GameSettings.FogOfWarOff = i >= 2;
                GameSettings.FogOfWarKeepMinimap = i == 3;
                if (i < 2)
                    GameSettings.FogStyle = i == 1 ? World.FogOfWarStyle.Modern : World.FogOfWarStyle.Original;
                GameSettings.ApplyWorld();
            }), UiText.L("Original: Unerforschtes liegt unter dichtem, ziehendem Nebel, der dem Tageslicht folgt; Erforschtes bleibt klar. Modern: Erforschtes außer Sicht abgedunkelt, Unerforschtes dunkel. Auf der Minikarte ist Unerforschtes immer schwarz. Aus: ganze Karte und alle Einheiten sichtbar, zum Ansehen der Karten. Nur Minikarte: im Spielfeld ist alles sichtbar, die Minikarte zeigt Unerforschtes weiter schwarz und Gegner nur in Sichtweite. „Aus“ und „Nur Minikarte“ gelten nicht im Netzwerkspiel.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Scheinwerfer & Lichter"), Toggle(GameSettings.UnitLights, on => { GameSettings.UnitLights = on; GameSettings.ApplyWorld(); }),
            UiText.L("Fahrzeug- und Gebäudebeleuchtung bei Dämmerung und Nacht.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Umgebung jenseits des Kartenrands"), Toggle(GameSettings.Outskirts, on => GameSettings.Outskirts = on),
            UiText.L("Die Landschaft geht über den spielbaren Bereich hinaus weiter (Hügel, Berge, Meer); der Kartenrand ist leicht abgedunkelt. Aus: schwarzer Rand wie im Original. Gilt ab dem nächsten Laden einer Karte.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Kartengrenze anzeigen"), Toggle(GameSettings.MapBoundary, on => GameSettings.MapBoundary = on),
            UiText.L("Eine feine, leicht leuchtende Linie zeigt den Rand des spielbaren Bereichs; nah an der Kamera und bei eigenen Einheiten in Randnähe heller, weit herausgezoomt kaum sichtbar. Das Land dahinter ist etwas blasser und dunkler. Nur mit der Umgebung jenseits des Kartenrands.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Rohstoffvorkommen anzeigen"), Toggle(GameSettings.OreDeposits, on => GameSettings.OreDeposits = on),
            UiText.L("Erzfelder glitzern wie im Original: Je mehr Erz ein Feld hat, desto größer sein Glanzpunkt; abgebaute Felder werden kleiner, leere verschwinden. Reiche Felder sind auch auf der Minikarte weiß markiert. Gezeigt wird nur Erforschtes, außer Sicht der zuletzt gesehene Stand. Ab der Texturqualität „Mittel“ funkeln die Glanzpunkte leicht.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Neues Wasser"), Toggle(GameSettings.NewWater, on => { GameSettings.NewWater = on; GameSettings.ApplyWorld(); }),
            UiText.L("Wasser mit Tiefenfärbung (türkis im Flachen, tiefblau draußen), Lichtmustern am Grund, Wellen und Schaumkronen je nach Wind, Brandung am Ufer, Regenringen und Spiegelung von Himmel und Wolken. Aus: bisheriges Wasser.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Transport zwischen den Welten"),
            MenuWidgets.Options([UiText.L("Original (ein Transporter an der Landezone)"), UiText.L("Automatisch (Transporter je Flug)")],
                GameSettings.TransportMode == Simulation.TransportMode.Auto ? 1 : 0,
                i => GameSettings.TransportMode = i == 1 ? Simulation.TransportMode.Auto : Simulation.TransportMode.Original),
            UiText.L("Kampagne, Hauptbasis und Einsatzgebiet: Original: wie in Earth 2150 gibt es einen Transporter. Er schwebt über der Landezone; Einheiten fahren hin und steigen ein, „Zur Mission“ / „Zur Basis“ schickt ihn los, „Entladen“ setzt sie ab, „5000 ein/aus“ lädt Credits, und die Landezone der anderen Welt ruft ihn („Transporter rufen“). Automatisch: Einheiten, die zur Landezone geschickt werden, holt für jeden Flug ein Transporter ab und setzt sie drüben ab. Gilt ab der nächsten Mission; ein laufendes Spiel, seine Spielstände und Wiederholungen behalten ihre Art.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Einheitenlimit wie im Original"), Toggle(GameSettings.OriginalUnitLimit, on => GameSettings.OriginalUnitLimit = on),
            UiText.L("Wie in Earth 2150 dürfen die Kampfeinheiten eines Spielers zusammen nur eine bestimmte Summe an Credits wert sein (die Missionen legen sie fest, sonst 150.000 CR); ist sie erreicht, wartet die Fabrik, bis Einheiten zerstört werden. Die Waffenfabrik zeigt, wie viel noch frei ist. Aus: keine Obergrenze für Armeen. Gilt ab dem nächsten Spiel; im Netzwerkspiel gilt die Einstellung des Hosts.")));
    }

    private void BuildGraphics(VBoxContainer column)
    {
        column.AddChild(MenuWidgets.Section(MenuText.T("translateSettingsTabGraphics", "Grafik"), _accent));
        // Items in DisplayMode order.
        var modes = new[]
        {
            // Both fullscreen items from the port's texts, like the tooltip below, so they name the modes alike.
            UiText.L("Fenster (maximiert)"), UiText.L("Fenster"), UiText.L("Vollbild"), UiText.L("Vollbild (randlos)"),
        };
        column.AddChild(MenuWidgets.Row(UiText.L("Anzeigemodus"), MenuWidgets.Options(modes, (int)GameSettings.DisplayMode, i =>
        {
            GameSettings.DisplayMode = (DisplayMode)i;
            GameSettings.Apply();
            // The window takes a moment to change its mode and size; OnWindowSizeChanged lists the sizes again then.
            RefreshResolutions();
        }), UiText.L("Vollbild: das Spiel allein auf dem Bildschirm. Vollbild (randlos): ein randloses Fenster über den ganzen Bildschirm, schneller beim Wechsel zu anderen Programmen. Fenster (maximiert): mit Titelleiste und Taskleiste.")));

        _resolution = MenuWidgets.Options([], 0, i =>
        {
            if (i < 0 || i >= _resolutionChoices.Count)
                return;
            var choice = _resolutionChoices[i];
            if (GameSettings.DisplayMode == DisplayMode.Windowed)
            {
                GameSettings.Resolution = choice.Size;
                GameSettings.Apply();
            }
            else
            {
                // The scale the item was listed with, not one derived from the window now: its label may be from before a resize.
                GameSettings.RenderScale = choice.Scale;
                GameSettings.ApplyRendering();
                ShowRenderScale();
            }
        });
        column.AddChild(MenuWidgets.Row(UiText.L("Auflösung"), _resolution));

        column.AddChild(MenuWidgets.Row("VSync", Toggle(GameSettings.VSync, on => { GameSettings.VSync = on; GameSettings.Apply(); })));
        var shadows = new[]
        {
            UiText.L("Aus"), MenuText.T("translateGameMenuTechLevelLow", "Niedrig"), MenuText.T("translateGameMenuTechLevelMedium", "Mittel"),
            MenuText.T("translateGameMenuTechLevelHigh", "Hoch"),
        };
        column.AddChild(MenuWidgets.Row(UiText.L("Schattenqualität"), MenuWidgets.Options(shadows, (int)GameSettings.Shadows, i =>
        {
            GameSettings.Shadows = (ShadowQuality)i;
            GameSettings.Apply(display: false);
        })));
        column.AddChild(MenuWidgets.Row(UiText.L("Umgebungsverdeckung (SSAO)"), Toggle(GameSettings.Ssao, on => { GameSettings.Ssao = on; GameSettings.Apply(display: false); })));
        // Steps of 5 % for keyboard and gamepad; a size from "Auflösung" between them (e.g. 2/3) keeps its exact scale and read-out.
        var renderScale = MenuWidgets.Slider(0.5, 1, 0.05, GameSettings.RenderScale, MenuWidgets.Percent, v =>
        {
            GameSettings.RenderScale = (float)v;
            GameSettings.ApplyRendering();
            if (GameSettings.DisplayMode != DisplayMode.Windowed)
                RefreshResolutions();
        }, out var renderScaleSlider, out var renderScaleReadout);
        _renderScale = renderScaleSlider;
        _renderScaleReadout = renderScaleReadout;
        column.AddChild(MenuWidgets.Row(UiText.L("Renderauflösung"), renderScale, UiText.L("3D-Auflösung relativ zum Fenster; unter 100 % wird mit AMD FSR hochskaliert.")));
        RefreshResolutions();
        column.AddChild(GammaRow()); // OptionsPage.Game.cs
        var antiAliasing = new[] { UiText.L("Aus"), "FXAA", "SMAA", "MSAA 4×", "MSAA 4× + SMAA", "MSAA 8× + SMAA", "TAA (FSR 2)" };
        column.AddChild(MenuWidgets.Row(UiText.L("Kantenglättung"), MenuWidgets.Options(antiAliasing, (int)GameSettings.AntiAliasing, i =>
        {
            GameSettings.AntiAliasing = (AntiAliasingMode)i;
            GameSettings.ApplyRendering();
        }), UiText.L("MSAA glättet Kanten von Modellen, SMAA zusätzlich Texturen und Gitter. TAA (AMD FSR 2) ist am ruhigsten, aber etwas weicher.")));
        var quality = new[]
        {
            MenuText.T("translateGameMenuTechLevelLow", "Niedrig"), MenuText.T("translateGameMenuTechLevelMedium", "Mittel"),
            MenuText.T("translateGameMenuTechLevelHigh", "Hoch"),
        };
        column.AddChild(MenuWidgets.Row(UiText.L("Texturqualität"), MenuWidgets.Options(quality, (int)GameSettings.TextureQuality, i =>
        {
            GameSettings.TextureQuality = (TextureQuality)i;
            GameSettings.ApplyRendering();
        }), UiText.L("Mittel: Relief und weiche Kachelränder im Gelände, Normal- und Materialkarten für Einheiten. Hoch: zusätzlich Detailstruktur und schärfere Nahansicht.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Gefecht im Hintergrund"), Toggle(GameSettings.MenuBattle, on => GameSettings.MenuBattle = on),
            UiText.L("Im Hauptmenü spielen Computergegner auf der Hintergrundkarte gegeneinander. Aus: nur der Kameraflug über die Karte (spart Rechenzeit).")));
        column.AddChild(MenuWidgets.Row(UiText.L("Lebensbalken im Hintergrund"), Toggle(GameSettings.MenuBattleHealthBars, on => GameSettings.MenuBattleHealthBars = on),
            UiText.L("Zeigt im Gefecht hinter dem Hauptmenü die Lebensbalken beschädigter Einheiten.")));
        BuildUpscale(column); // OptionsPage.Upscale.cs
    }

    /// <summary>
    /// Fills "Auflösung" for the display mode: in windowed mode the window sizes that fit the screen
    /// (<see cref="GameSettings.Resolution"/>); in the modes that fill the screen or the maximized window, the 3D render
    /// sizes from half to full size (<see cref="GameSettings.RenderScale"/>, the same setting as "Renderauflösung").
    /// The interface always draws at the full size.
    /// </summary>
    private void RefreshResolutions()
    {
        if (_resolution == null || !IsInstanceValid(_resolution))
            return;
        _resolutionChoices.Clear();
        int selected;
        if (GameSettings.DisplayMode == DisplayMode.Windowed)
        {
            foreach (var size in AvailableResolutions())
                _resolutionChoices.Add((size, 1f));
            selected = _resolutionChoices.FindIndex(c => c.Size == GameSettings.Resolution);
            if (selected < 0)
            {
                _resolutionChoices.Add((GameSettings.Resolution, 1f));
                selected = _resolutionChoices.Count - 1;
            }

            _resolution.TooltipText = UiText.L("Größe des Fensters.");
        }
        else
        {
            var output = OutputSize();
            var current = GameSettings.RenderScale;
            selected = -1;
            foreach (var scale in RenderScales)
            {
                if (selected < 0 && Math.Abs(scale - current) < 0.001f)
                    selected = _resolutionChoices.Count;
                _resolutionChoices.Add((RenderSize(output, scale), scale));
            }

            if (selected < 0)
            {
                // A render scale set on the slider between the steps: listed in its place among them.
                selected = _resolutionChoices.FindIndex(c => c.Scale < current);
                if (selected < 0)
                    selected = _resolutionChoices.Count;
                _resolutionChoices.Insert(selected, (RenderSize(output, current), current));
            }

            _resolution.TooltipText = UiText.L("3D-Auflösung, wie die Renderauflösung: unter der vollen Größe skaliert AMD FSR hoch; die Oberfläche bleibt scharf.");
        }

        _resolution.Clear();
        foreach (var c in _resolutionChoices)
            _resolution.AddItem($"{c.Size.X} × {c.Size.Y}");
        _resolution.Selected = Math.Max(selected, 0);
    }

    /// <summary>
    /// Lists the render sizes again when the window changed its size, e.g. a moment after a switch to
    /// "Fenster (maximiert)": they are parts of the window's or the screen's size.
    /// </summary>
    private void OnWindowSizeChanged()
    {
        if (IsInstanceValid(this) && IsInsideTree() && GameSettings.DisplayMode != DisplayMode.Windowed)
            RefreshResolutions();
    }

    /// <summary>The size the 3D view fills outside windowed mode: the screen, or the inside of the maximized window.</summary>
    private static Vector2I OutputSize()
    {
        if (DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase))
            return new Vector2I(3840, 2160);
        return GameSettings.DisplayMode == DisplayMode.Maximized
            ? DisplayServer.WindowGetSize()
            : DisplayServer.ScreenGetSize(DisplayServer.WindowGetCurrentScreen());
    }

    private static Vector2I RenderSize(Vector2I output, float scale) => new(Mathf.RoundToInt(output.X * scale), Mathf.RoundToInt(output.Y * scale));

    /// <summary>"Renderauflösung" after "Auflösung" changed the render scale.</summary>
    private void ShowRenderScale()
    {
        if (_renderScale == null || !IsInstanceValid(_renderScale))
            return;
        _renderScale.SetValueNoSignal(GameSettings.RenderScale);
        if (_renderScaleReadout != null)
            _renderScaleReadout.Text = MenuWidgets.Percent(GameSettings.RenderScale);
    }

    private static List<Vector2I> AvailableResolutions()
    {
        var screen = DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase)
            ? new Vector2I(3840, 2160)
            : DisplayServer.ScreenGetSize(DisplayServer.WindowGetCurrentScreen());
        var list = CommonResolutions.Where(r => r.X <= screen.X && r.Y <= screen.Y).ToList();
        if (!list.Contains(screen))
            list.Add(screen);
        return list.OrderBy(r => r.X * r.Y).ToList();
    }

    private static ToggleSwitch Toggle(bool on, Action<bool> changed)
    {
        var toggle = new ToggleSwitch();
        toggle.SetOn(on);
        toggle.Toggled += value => changed(value);
        return toggle;
    }

    // ------------------------------------------------------------------ media conversion

    private void BuildMedia(VBoxContainer column)
    {
        column.AddChild(MenuWidgets.Section(UiText.L("Musik & Videos"), _accent));
        column.AddChild(MenuWidgets.Row(MenuText.T("translateSetupMiscPlayIntro", "Intro beim Start"), Toggle(GameSettings.PlayIntro, on => GameSettings.PlayIntro = on),
            UiText.L("Das Intro des Originals läuft beim Spielstart (Esc oder Klick überspringt).")));
        column.AddChild(SubtitlesRow()); // OptionsPage.Game.cs
        var info = MenuWidgets.Text(UiText.L("Die Musik (MP2) und die Videos (MPEG/AVI) des Originals kann Blue Heat Port nicht direkt abspielen. " +
                                    "Sie werden dazu einmalig mit ffmpeg umgewandelt und im Medien-Cache gespeichert."), 14, MenuStyle.TextDim);
        info.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        info.CustomMinimumSize = new Vector2(MenuStyle.Px(300), 0);
        column.AddChild(info);
        column.AddChild(MenuWidgets.Spacer(6));

        _mediaStatus = MenuWidgets.Text("", 15, MenuStyle.Text);
        column.AddChild(_mediaStatus);
        _progress = new ProgressBar { MinValue = 0, MaxValue = 1, Step = 0.001, ShowPercentage = true, CustomMinimumSize = new Vector2(0, MenuStyle.Px(22)) };
        column.AddChild(_progress);
        _mediaFile = MenuWidgets.Text("", 13, MenuStyle.TextFaint);
        _mediaFile.ClipText = true;
        column.AddChild(_mediaFile);
        column.AddChild(MenuWidgets.Spacer(4));

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", MenuStyle.Px(12));
        _convert = MenuWidgets.Button(UiText.L("Musik & Videos umwandeln"), StartConversion, _accent, primary: true, minWidth: 320);
        _convert.TooltipText = UiText.L("Wandelt nur um, was noch fehlt. Zum erneuten Umwandeln den Ordner „media_cache“ in den Spieldaten löschen.");
        _cancel = MenuWidgets.Button(MenuText.T("translateDialogButtonCancel", "Abbrechen"), () => FindConverter()?.Cancel(), minWidth: 140);
        buttons.AddChild(_convert);
        buttons.AddChild(_cancel);
        column.AddChild(buttons);
        UpdateMediaStatus();
        if (AutoStartConversion)
            Callable.From(StartConversion).CallDeferred();
    }

    /// <summary>The given converter, else the menus' shared one (the same one in the main menu and the pause menu).</summary>
    private MediaConverter FindConverter()
    {
        if (Converter == null || !IsInstanceValid(Converter))
            Converter = MediaConverter.Shared(this);
        return Converter;
    }

    private MediaConverter Ensure() => FindConverter();

    private void StartConversion()
    {
        var converter = Ensure();
        Subscribe(converter);
        if (!converter.StartConversion())
        {
            _mediaStatus.Text = UiText.L("Umwandlung nicht möglich");
            _mediaFile.Text = converter.LastError ?? "";
            _mediaFile.AddThemeColorOverride("font_color", MenuStyle.Warn);
            _mediaFile.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _mediaFile.ClipText = false;
            return;
        }

        _mediaFile.RemoveThemeColorOverride("font_color");
        _mediaFile.AddThemeColorOverride("font_color", MenuStyle.TextFaint);
        UpdateMediaStatus();
    }

    private void Subscribe(MediaConverter converter)
    {
        if (_subscribed)
            return;
        _subscribed = true;
        converter.ProgressChanged += OnProgress;
        converter.Completed += OnCompleted;
    }

    public override void _EnterTree()
    {
        GetWindow().SizeChanged += OnWindowSizeChanged;
        if (Converter != null && IsInstanceValid(Converter) && Converter.IsRunning)
            Subscribe(Converter);
    }

    public override void _ExitTree()
    {
        GetWindow().SizeChanged -= OnWindowSizeChanged;
        if (_subscribed && Converter != null && IsInstanceValid(Converter))
        {
            Converter.ProgressChanged -= OnProgress;
            Converter.Completed -= OnCompleted;
        }

        _subscribed = false;
    }

    private void OnProgress(MediaConversionProgress progress)
    {
        if (!IsInstanceValid(this))
            return;
        _progress.Value = progress.Fraction;
        _mediaStatus.Text = MediaConversionText.Progress(progress);
        if (progress.LastFile != null)
            _mediaFile.Text = progress.LastFile;
        _convert.Disabled = true;
        _cancel.Visible = true;
    }

    private void OnCompleted(MediaConversionResult result)
    {
        if (!IsInstanceValid(this))
            return;
        UpdateMediaStatus();
        _mediaFile.Text = MediaConversionText.Result(result);
        if (result.Failed > 0 && result.Errors.Count > 0)
            _mediaFile.TooltipText = string.Join("\n", result.Errors.Take(10));
        // Music becomes available: start the menu theme (or keep the in-game playlist).
        if (MusicPlayer.Instance is { } music && music.CurrentTrack == null)
            music.Play(music.Faction, music.Mood ?? MusicMood.Menu, restart: true);
    }

    private void UpdateMediaStatus()
    {
        var running = FindConverter()?.IsRunning == true;
        if (GameAssets.Files == null)
        {
            _mediaStatus.Text = UiText.L("Keine Originaldaten gefunden.");
            _progress.Value = 0;
            _convert.Disabled = true;
            _cancel.Visible = false;
            return;
        }

        var (converted, total) = MediaCache.CountConverted();
        _progress.Value = total == 0 ? 0 : (double)converted / total;
        _mediaStatus.Text = running ? UiText.L("Umwandlung läuft …") : total == 0 ? UiText.L("Keine Musik- oder Videodateien gefunden.") : UiText.P("{0} von {1} Datei umgewandelt", "{0} von {1} Dateien umgewandelt", total, converted, total);
        _convert.Disabled = running || (total > 0 && converted >= total);
        _convert.Text = (total > 0 && converted >= total ? UiText.L("Alles umgewandelt") : UiText.L("Musik & Videos umwandeln")).ToUpperInvariant();
        _cancel.Visible = running;
        if (running && FindConverter() is { } converter)
            Subscribe(converter);
    }
}
