using Earth2150.Audio;
using Earth2150.Camera;
using Earth2150.Core;
using Godot;

namespace Earth2150.Menu;

public enum DisplayMode
{
    /// <summary>Maximized window, with title bar and taskbar (what RunFlags shows before the settings apply).</summary>
    Maximized,
    Windowed,
    /// <summary>The default: exclusive fullscreen (Godot's <c>ExclusiveFullscreen</c>), the game alone on the screen.</summary>
    Fullscreen,
    /// <summary>A borderless window covering the screen (Godot's <c>Fullscreen</c>); quicker to switch away from.</summary>
    BorderlessFullscreen,
}

public enum ShadowQuality
{
    Off,
    Low,
    Medium,
    High,
}

public enum AntiAliasingMode
{
    Off,
    Fxaa,
    Smaa,
    Msaa4x,
    /// <summary>MSAA 4x for geometry edges plus SMAA for shading and alpha edges (the default).</summary>
    Msaa4xSmaa,
    Msaa8xSmaa,
    /// <summary>Temporal anti-aliasing with AMD FSR 2, which also upscales below 100 % render resolution.</summary>
    Taa,
}

/// <summary>Remastered detail of the original assets (see Rendering.RenderQuality).</summary>
public enum TextureQuality
{
    Low,
    Medium,
    High,
}

/// <summary>Which mouse buttons give orders and turn the camera (option "Maussteuerung").</summary>
public enum MouseScheme
{
    /// <summary>
    /// The original's (Earth2150.exe and LostSouls.exe alike, the default; addresses in Controls.SelectionController.Mouse.cs):
    /// the left button selects and gives the order the cursor shows, a short right click cancels or clears the selection,
    /// the right button held turns and tilts the camera (Camera.RtsCamera).
    /// </summary>
    Original,
    /// <summary>The port's earlier scheme: the right button gives orders, the middle one turns the camera.</summary>
    Modern,
}

/// <summary>When units show their health bar.</summary>
public enum HealthBarMode
{
    /// <summary>Selected, hovered or damaged units (the default).</summary>
    Damaged,
    Always,
    /// <summary>Only selected or hovered units.</summary>
    Selected,
}

/// <summary>
/// Player settings, persisted in <c>user://settings.cfg</c> (never written under <see cref="RunFlags.NoSave"/>).
/// Hotkeys live in its <c>[keys]</c> section (Controls.InputBindings; only changed actions are written).
/// Everything is static so the camera, HUD and audio can read the current values directly.
/// <para>Global state (audio buses, window mode, VSync, shadow atlas, render scale) is applied by <see cref="Apply"/>.
/// Per-scene state (sun shadows, SSAO on the WorldEnvironment, RtsCamera edge scrolling and speed) is applied by
/// <see cref="ApplyToScene"/>, which also remembers those nodes so later changes reach them.</para>
/// Window changes are skipped in <c>--capture</c> runs and headless, so hidden runs never resize or show a window.
/// </summary>
public static class GameSettings
{
    public const string DefaultFilePath = "user://settings.cfg";

    /// <summary>Settings file: <see cref="DefaultFilePath"/>, or <c>--settings-file=PATH</c> (tests).</summary>
    public static string FilePath => _filePath ??= OS.GetCmdlineUserArgs()
        .Where(a => a.StartsWith("--settings-file=", StringComparison.Ordinal))
        .Select(a => a["--settings-file=".Length..].Trim('"')).FirstOrDefault() ?? DefaultFilePath;

    private static string? _filePath;

    // ---- audio (linear 0..1 per bus)
    public static float MasterVolume { get; set; } = 1f;
    public static float MusicVolume { get; set; } = 0.7f;
    public static float EffectsVolume { get; set; } = 1f;
    public static float VoiceVolume { get; set; } = 1f;
    public static float UiVolume { get; set; } = 0.8f;
    /// <summary>Units answer selections and orders (original TALK packs).</summary>
    public static bool UnitVoices { get; set; } = true;
    /// <summary>The faction advisor announces base events (attacks, production, research).</summary>
    public static bool AdvisorMessages { get; set; } = true;
    /// <summary>The original's intro film plays when the game starts (skippable; needs the converted videos).</summary>
    public static bool PlayIntro { get; set; } = true;
    /// <summary>The first-start question "convert the music and videos now?" was answered (MediaPrompt). "Standardwerte" keeps it.</summary>
    public static bool MediaPromptDone { get; set; }
    /// <summary>Subtitles under the films (Audio.CutscenePlayer; the original's "Untertitel"). Applies live.</summary>
    public static bool Subtitles { get; set; } = true;
    /// <summary>Rain, wind and thunder (Atmosphere.WeatherSystem; the original's "Wettergeräusche"). Applies live.</summary>
    public static bool WeatherSounds { get; set; } = true;

    // ---- game (World.GameClock, Persistence.GameSession autosave)
    /// <summary>
    /// The speed a single-player game starts at, as the original's <c>gamerate</c>: ticks per real second, 5..50 in steps
    /// of 5, 20 = 100 % (World.GameSpeed). The speed keys change the running game only. Applies live in a game.
    /// </summary>
    public static int GameSpeed { get; set; } = World.GameSpeed.DefaultRate;
    /// <summary>The speed keys show a message ("Spielgeschwindigkeit erhöht"; the original's interface.ShowSetSpeedTextInSingle, on).</summary>
    public static bool ShowSpeedMessages { get; set; } = true;
    /// <summary>
    /// While a shipyard is being placed, every spot in view where one fits at the heading it is turned to is marked on the ground (UI.ShipyardSpots; the
    /// original's interface.DrawWaterBasePlaces, on). Applies live.
    /// </summary>
    public static bool ShipyardSpots { get; set; } = true;
    /// <summary>The game pauses while the unit designer is open (the original's "Pause im Konstruktionsfenster").</summary>
    public static bool PauseInDesigner { get; set; }
    /// <summary>The game pauses while a research centre's topics are shown (the original's "Pause im Forschungsfenster").</summary>
    public static bool PauseInResearch { get; set; }
    /// <summary>
    /// Autosave interval in minutes of playing time, 0 = off (the original's Game.UseAutoSave / Game.AutoSaveTime: on,
    /// every 5 minutes). Single player only, never under --no-save (Persistence.GameSession.Autosave).
    /// </summary>
    public static int AutosaveMinutes { get; set; } = DefaultAutosaveMinutes;
    public const int DefaultAutosaveMinutes = 5;

    /// <summary>Folder of the original game the player chose (empty: auto-detect). "Standardwerte" leaves it alone.</summary>
    public static string GameDirectory { get; set; } = "";

    // ---- world (day/night, weather, lights: applied to Atmosphere.EnvironmentSettings)
    public static bool DayNightCycle { get; set; } = true;
    /// <summary>Real minutes per in-game day, 6..120; the original's by default (since 2026-12-02; before, 24).</summary>
    public static float DayLengthMinutes { get; set; } = OriginalDayMinutes;
    /// <summary>The original's day: 16,384 ticks at 20 per second, 13 min 39 s (its campaign countdown counts these days).</summary>
    public const float OriginalDayMinutes = 16384f / 20f / 60f;
    /// <summary>The port's former default day (real minutes), migrated to the original's once in settings saved before the change.</summary>
    private const float OldDefaultDayMinutes = 24f;

    /// <summary>
    /// The length of day the options ask for, in world ticks (SimWorld.DayLengthTicks): 0 with "Tag-und-Nacht-Wechsel" off,
    /// else "Tageslänge" within 6..120 minutes (the same as Atmosphere.EnvironmentController.WantedDayLengthTicks without
    /// test arguments). The host's value goes into a network game's setup (<c>daylength=</c>).
    /// </summary>
    public static int WantedDayLengthTicks =>
        DayNightCycle ? Mathf.RoundToInt(Mathf.Clamp(DayLengthMinutes, 6f, 120f) * 60f * Simulation.SimWorld.TicksPerSecond) : 0;
    public static bool RandomWeather { get; set; } = true;
    public static bool WeatherParticles { get; set; } = true;
    public static bool WeatherSystems { get; set; } = true;
    public static bool Clouds { get; set; } = true;
    public static bool GroundFog { get; set; } = true;
    public static bool UnitLights { get; set; } = true;
    /// <summary>Generated landscape beyond the map edge (World.Outskirts; off: black void). Applies on the next level load.</summary>
    public static bool Outskirts { get; set; } = true;
    /// <summary>Light barrier along the playable area's edge (World.MapBoundary; only with the outskirts). Applies live.</summary>
    public static bool MapBoundary { get; set; } = true;
    /// <summary>
    /// The original's ore glints on the ground and its ore marks on the minimap (World.OreDeposits; default on like the
    /// original's Graph.Resources). Applies live.
    /// </summary>
    public static bool OreDeposits { get; set; } = true;
    /// <summary>Modern water shader (World.WaterStyle; off: the default water). Applies live.</summary>
    public static bool NewWater { get; set; }
    /// <summary>Fog of war presentation (World.FogOfWar): Original mist or Modern darkening. Applies live.</summary>
    public static World.FogOfWarStyle FogStyle { get; set; } = World.FogOfWarStyle.Original;
    /// <summary>Fog of war off: the whole map and every unit shown (for checking maps; ignored in network games).</summary>
    public static bool FogOfWarOff { get; set; }
    /// <summary>With <see cref="FogOfWarOff"/>: the minimap keeps the fog ("Nur Minikarte").</summary>
    public static bool FogOfWarKeepMinimap { get; set; }
    /// <summary>
    /// "Transport zwischen den Welten" in the campaign: the original's one transporter the player sends and calls, or a
    /// transporter per flight (Simulation.TransportMode). Applies to the next campaign mission or base started; a running
    /// game, its saves and replays keep theirs (the campaign state records it). Test argument <c>--transport=original|auto</c>.
    /// </summary>
    public static Simulation.TransportMode TransportMode { get; set; } = Simulation.TransportMode.Original;
    /// <summary>
    /// The original's military unit limit (Simulation.SimWorld.OriginalUnitLimit: a credit budget per player that the
    /// missions set). Off (default): no limit on armies. Applies to games started afterwards; a game, its saves and
    /// replays keep the setting they started with, network games the host's.
    /// </summary>
    public static bool OriginalUnitLimit { get; set; }

    // ---- controls / interface
    public static bool EdgeScroll { get; set; } = true;
    /// <summary>Keeps the mouse inside the game window during a game (Camera.RtsCamera.ConfineMouse), so edge scrolling also works in a window.</summary>
    public static bool ConfineMouse { get; set; } = true;
    /// <summary>Multiplier on the camera's pan speed (keyboard and edge scrolling), 0.25..3.</summary>
    public static float ScrollSpeed { get; set; } = 1f;
    /// <summary>How far the camera may zoom out (up to <see cref="RtsCamera.FarthestZoom"/>, the default).</summary>
    public static float CameraMaxDistance { get; set; } = RtsCamera.FarthestZoom;
    /// <summary>Wheel up zooms out instead of in. The camera has to read this (see wiring notes).</summary>
    public static bool InvertWheelZoom { get; set; }
    /// <summary>Which mouse buttons give orders and turn the camera (<see cref="Menu.MouseScheme"/>); read live by the selection and the camera.</summary>
    public static MouseScheme MouseScheme
    {
        get => _mouseScheme;
        set
        {
            if (_mouseScheme == value)
                return;
            _mouseScheme = value;
            MouseSchemeChanged?.Invoke();
        }
    }

    private static MouseScheme _mouseScheme = MouseScheme.Original;

    /// <summary>Raised when <see cref="MouseScheme"/> changes (the pause menu's option), so texts that describe the mouse follow it.</summary>
    public static event Action? MouseSchemeChanged;
    /// <summary>Extra UI scale on top of the resolution scale, 0.75..1.5.</summary>
    public static float UiScale { get; set; } = 1f;
    /// <summary>When units show health bars (World.UnitView).</summary>
    public static HealthBarMode HealthBars { get; set; } = HealthBarMode.Damaged;
    /// <summary>The original's animated mouse cursors (UI.GameCursor); off: the system cursor. Applies live.</summary>
    public static bool OriginalCursor { get; set; } = true;
    /// <summary>The in-game clock, game time and campaign countdown in the top bar (UI.HudClock). Applies live.</summary>
    public static bool ShowClock { get; set; } = true;
    /// <summary>The clock in the original's 12-hour format with AM/PM (UI.HudClock); off: 24-hour format. Applies live.</summary>
    public static bool Clock12Hour { get; set; }
    /// <summary>
    /// Language of the port's own texts ("Sprache der Oberfläche", Core.UiText): "auto" (the default: follow the
    /// install, see <see cref="AutoUiLanguage"/>) or a code the player chose ("de", "en", "fr", "pl", "ru"), which stays
    /// as chosen. "Standardwerte" keeps it.
    /// </summary>
    public static string UiLanguage { get; set; } = UiText.Auto;

    // ---- graphics
    public static DisplayMode DisplayMode { get; set; } = DisplayMode.Fullscreen;
    /// <summary>Window size in <see cref="DisplayMode.Windowed"/> mode (the other modes fill the screen; their resolution choice is <see cref="RenderScale"/>).</summary>
    public static Vector2I Resolution { get; set; } = new(1920, 1080);
    public static bool VSync { get; set; } = true;
    public static ShadowQuality Shadows { get; set; } = ShadowQuality.High;
    public static bool Ssao { get; set; } = true;
    /// <summary>3D render resolution relative to the window, 0.5..1 (FSR upscaling below 1).</summary>
    public static float RenderScale { get; set; } = 1f;
    /// <summary>
    /// Gamma of the game world's picture, 0.5..2 (1 = unchanged; above 1 brighter), the original's "Gamma-Korrektur".
    /// Applied as the environment's colour correction (<see cref="ApplyTo"/>), so the HUD and menus keep their colours.
    /// </summary>
    public static float Gamma { get; set; } = 1f;
    public static AntiAliasingMode AntiAliasing { get; set; } = AntiAliasingMode.Msaa4xSmaa;
    /// <summary>Terrain detail, material maps derived from the original textures, water; and texture anisotropy.</summary>
    public static TextureQuality TextureQuality { get; set; } = TextureQuality.High;
    /// <summary>
    /// Textures from an upscaler's cache (Rendering.TextureUpscale; off: the originals). Saved as <c>upscale_method</c>,
    /// plus the older switch <c>upscale_textures</c> (true = Real-ESRGAN), which builds without the method still read.
    /// Applies live (Rendering.TextureSwitch) or at the next map load.
    /// </summary>
    public static Rendering.UpscaleMethod UpscaleMethod { get; set; }
    /// <summary>Computer players fight on the main menu's background map (Menu.MenuBattle); off: the plain fly-over.</summary>
    public static bool MenuBattle { get; set; } = true;
    /// <summary>Health bars of damaged units in the menu's background battle (off: a calmer backdrop). Applies live.</summary>
    public static bool MenuBattleHealthBars { get; set; }

    /// <summary>Raised after <see cref="Apply"/> (any setting may have changed).</summary>
    public static event Action? Changed;

    public static bool IsLoaded { get; private set; }

    private const string OriginalShadowMeta = "e2150_settings_shadow";
    private const string OriginalSsaoMeta = "e2150_settings_ssao";
    private const string BasePanSpeedMeta = "e2150_settings_pan_speed";
    /// <summary>Lowest setting of the zoom limit (still well above the start distance).</summary>
    public const float MinCameraMaxDistance = 60f;
    private static readonly List<WeakReference<GodotObject>> Tracked = new();

    /// <summary>Loads the settings file once (later calls do nothing).</summary>
    public static void EnsureLoaded()
    {
        if (!IsLoaded)
            Load();
    }

    /// <summary>Reads <see cref="FilePath"/>; missing keys keep their defaults.</summary>
    public static void Load()
    {
        IsLoaded = true;
        var config = new ConfigFile();
        if (config.Load(FilePath) != Error.Ok)
        {
            Controls.InputBindings.Load(new ConfigFile()); // default keys
            ApplyLanguage();
            return;
        }

        MasterVolume = Get(config, "audio", "master", MasterVolume);
        MusicVolume = Get(config, "audio", "music", MusicVolume);
        EffectsVolume = Get(config, "audio", "effects", EffectsVolume);
        VoiceVolume = Get(config, "audio", "voice", VoiceVolume);
        UiVolume = Get(config, "audio", "ui", UiVolume);
        UnitVoices = Get(config, "audio", "unit_voices", UnitVoices);
        AdvisorMessages = Get(config, "audio", "advisor", AdvisorMessages);
        PlayIntro = Get(config, "audio", "intro", PlayIntro);
        MediaPromptDone = Get(config, "audio", "media_prompt_done", MediaPromptDone);
        Subtitles = Get(config, "audio", "subtitles", Subtitles);
        WeatherSounds = Get(config, "audio", "weather_sounds", WeatherSounds);

        GameDirectory = Get(config, "game", "dir", GameDirectory);
        GameSpeed = Get(config, "game", "speed", GameSpeed);
        ShowSpeedMessages = Get(config, "interface", "speed_messages", ShowSpeedMessages);
        ShipyardSpots = Get(config, "interface", "shipyard_spots", ShipyardSpots);
        PauseInDesigner = Get(config, "game", "pause_in_designer", PauseInDesigner);
        PauseInResearch = Get(config, "game", "pause_in_research", PauseInResearch);
        AutosaveMinutes = Get(config, "game", "autosave_minutes", AutosaveMinutes);

        DayNightCycle = Get(config, "world", "day_night", DayNightCycle);
        DayLengthMinutes = Get(config, "world", "day_length", DayLengthMinutes);
        // Migration (2026-12-02): the default became the original's day, and the length now sets the simulation's clock. Settings
        // saved before wrote 24 for everybody who never changed it; without the version key that 24 is the old default, not a choice.
        if (!config.HasSectionKey("world", "day_length_v2") && Mathf.IsEqualApprox(DayLengthMinutes, OldDefaultDayMinutes))
            DayLengthMinutes = OriginalDayMinutes;
        RandomWeather = Get(config, "world", "random_weather", RandomWeather);
        WeatherParticles = Get(config, "world", "weather_particles", WeatherParticles);
        WeatherSystems = Get(config, "world", "weather_systems", WeatherSystems);
        Clouds = Get(config, "world", "clouds", Clouds);
        GroundFog = Get(config, "world", "ground_fog", GroundFog);
        UnitLights = Get(config, "world", "unit_lights", UnitLights);
        Outskirts = Get(config, "world", "outskirts", Outskirts);
        MapBoundary = Get(config, "world", "map_boundary", MapBoundary);
        OreDeposits = Get(config, "world", "ore_deposits", OreDeposits);
        NewWater = Get(config, "world", "new_water", NewWater);
        FogStyle = Enum.TryParse<World.FogOfWarStyle>(Get(config, "world", "fog_style", FogStyle.ToString()), true, out var fogStyle) ? fogStyle : FogStyle;
        FogOfWarOff = Get(config, "world", "fog_off", FogOfWarOff);
        FogOfWarKeepMinimap = Get(config, "world", "fog_off_minimap", FogOfWarKeepMinimap);
        TransportMode = Enum.TryParse<Simulation.TransportMode>(Get(config, "world", "transport_mode", TransportMode.ToString()), true, out var transport) ? transport : TransportMode;
        OriginalUnitLimit = Get(config, "world", "original_unit_limit", OriginalUnitLimit);

        EdgeScroll = Get(config, "controls", "edge_scroll", EdgeScroll);
        ConfineMouse = Get(config, "controls", "confine_mouse", ConfineMouse);
        ScrollSpeed = Get(config, "controls", "scroll_speed", ScrollSpeed);
        CameraMaxDistance = Get(config, "controls", "camera_max_distance", CameraMaxDistance);
        InvertWheelZoom = Get(config, "controls", "invert_wheel_zoom", InvertWheelZoom);
        MouseScheme = Enum.TryParse<MouseScheme>(Get(config, "controls", "mouse_scheme", MouseScheme.ToString()), true, out var scheme) && Enum.IsDefined(scheme) ? scheme : MouseScheme; // "7" parses too: only the defined schemes count
        UiScale = Get(config, "interface", "ui_scale", UiScale);
        HealthBars = Enum.TryParse<HealthBarMode>(Get(config, "interface", "health_bars", HealthBars.ToString()), true, out var bars) ? bars : HealthBars;
        OriginalCursor = Get(config, "interface", "original_cursor", OriginalCursor);
        ShowClock = Get(config, "interface", "clock", ShowClock);
        Clock12Hour = Get(config, "interface", "clock_12h", Clock12Hour);
        UiLanguage = Get(config, "interface", "language", UiLanguage).Trim().ToLowerInvariant();
        if (!UiText.IsSupported(UiLanguage))
            UiLanguage = UiText.Auto; // also "" from builds before "Automatisch"

        DisplayMode = Enum.TryParse<DisplayMode>(Get(config, "graphics", "display_mode", DisplayMode.ToString()), true, out var mode) ? mode : DisplayMode;
        Resolution = new Vector2I(Get(config, "graphics", "width", Resolution.X), Get(config, "graphics", "height", Resolution.Y));
        VSync = Get(config, "graphics", "vsync", VSync);
        Shadows = Enum.TryParse<ShadowQuality>(Get(config, "graphics", "shadows", Shadows.ToString()), true, out var shadows) ? shadows : Shadows;
        Ssao = Get(config, "graphics", "ssao", Ssao);
        RenderScale = Get(config, "graphics", "render_scale", RenderScale);
        Gamma = Get(config, "graphics", "gamma", Gamma);
        AntiAliasing = Enum.TryParse<AntiAliasingMode>(Get(config, "graphics", "anti_aliasing", AntiAliasing.ToString()), true, out var aa) ? aa : AntiAliasing;
        TextureQuality = Enum.TryParse<TextureQuality>(Get(config, "graphics", "texture_quality", TextureQuality.ToString()), true, out var quality) ? quality : TextureQuality;
        // The method, else the older on/off switch (true was Real-ESRGAN: a finished conversion stays in use).
        UpscaleMethod = Rendering.UpscaleTools.FromSettings(config.HasSectionKey("graphics", "upscale_method") ? Get(config, "graphics", "upscale_method", "") : null,
            config.HasSectionKey("graphics", "upscale_textures") ? Get(config, "graphics", "upscale_textures", false) : null);
        MenuBattle = Get(config, "graphics", "menu_battle", MenuBattle);
        MenuBattleHealthBars = Get(config, "graphics", "menu_battle_health_bars", MenuBattleHealthBars);
        Controls.InputBindings.Load(config);
        Clamp();
        ApplyLanguage();
    }

    /// <summary>
    /// The UI language in effect: --ui-lang, else the option; "auto" (either of them) means <see cref="AutoUiLanguage"/>.
    /// </summary>
    public static string EffectiveUiLanguage
    {
        get
        {
            var choice = RunFlags.UiLanguage ?? UiLanguage;
            return UiText.IsSupported(choice) ? choice : AutoUiLanguage;
        }
    }

    /// <summary>Whether the language follows the install ("Automatisch" in the options, or --ui-lang=auto).</summary>
    public static bool UiLanguageIsAuto => !UiText.IsSupported(RunFlags.UiLanguage ?? UiLanguage);

    /// <summary>
    /// The language of "Automatisch": the install's (GOG's info file, else language.lan's words:
    /// <see cref="GameAssets.LanguageCode"/>), without an install or when its language is unclear the system's; a
    /// language the port has no table for becomes English (<see cref="UiText.Detect"/>).
    /// </summary>
    public static string AutoUiLanguage =>
        UiText.Detect(GameAssets.Files != null ? GameAssets.LanguageCode : "", OS.GetLocaleLanguage());

    /// <summary>Switches Core.UiText to <see cref="EffectiveUiLanguage"/> (pages built afterwards use it).</summary>
    public static void ApplyLanguage() => UiText.Select(EffectiveUiLanguage);

    /// <summary>Writes <see cref="FilePath"/>. Returns false (and writes nothing) under --no-save.</summary>
    public static bool Save()
    {
        if (RunFlags.NoSave)
            return false;

        var config = new ConfigFile();
        if (GameDirectory.Length > 0)
            config.SetValue("game", "dir", GameDirectory);
        config.SetValue("audio", "master", MasterVolume);
        config.SetValue("audio", "music", MusicVolume);
        config.SetValue("audio", "effects", EffectsVolume);
        config.SetValue("audio", "voice", VoiceVolume);
        config.SetValue("audio", "ui", UiVolume);
        config.SetValue("audio", "unit_voices", UnitVoices);
        config.SetValue("audio", "advisor", AdvisorMessages);
        config.SetValue("audio", "intro", PlayIntro);
        config.SetValue("audio", "media_prompt_done", MediaPromptDone);
        config.SetValue("audio", "subtitles", Subtitles);
        config.SetValue("audio", "weather_sounds", WeatherSounds);
        config.SetValue("game", "speed", GameSpeed);
        config.SetValue("game", "pause_in_designer", PauseInDesigner);
        config.SetValue("game", "pause_in_research", PauseInResearch);
        config.SetValue("game", "autosave_minutes", AutosaveMinutes);
        config.SetValue("interface", "speed_messages", ShowSpeedMessages);
        config.SetValue("interface", "shipyard_spots", ShipyardSpots);
        config.SetValue("world", "day_night", DayNightCycle);
        config.SetValue("world", "day_length", DayLengthMinutes);
        config.SetValue("world", "day_length_v2", true); // marks the length as chosen under the new default (see Load)
        config.SetValue("world", "random_weather", RandomWeather);
        config.SetValue("world", "weather_particles", WeatherParticles);
        config.SetValue("world", "weather_systems", WeatherSystems);
        config.SetValue("world", "clouds", Clouds);
        config.SetValue("world", "ground_fog", GroundFog);
        config.SetValue("world", "unit_lights", UnitLights);
        config.SetValue("world", "outskirts", Outskirts);
        config.SetValue("world", "map_boundary", MapBoundary);
        config.SetValue("world", "ore_deposits", OreDeposits);
        config.SetValue("world", "new_water", NewWater);
        config.SetValue("world", "fog_style", FogStyle.ToString());
        config.SetValue("world", "fog_off", FogOfWarOff);
        config.SetValue("world", "fog_off_minimap", FogOfWarKeepMinimap);
        config.SetValue("world", "transport_mode", TransportMode.ToString().ToLowerInvariant());
        config.SetValue("world", "original_unit_limit", OriginalUnitLimit);
        config.SetValue("controls", "edge_scroll", EdgeScroll);
        config.SetValue("controls", "confine_mouse", ConfineMouse);
        config.SetValue("controls", "scroll_speed", ScrollSpeed);
        config.SetValue("controls", "camera_max_distance", CameraMaxDistance);
        config.SetValue("controls", "invert_wheel_zoom", InvertWheelZoom);
        config.SetValue("controls", "mouse_scheme", MouseScheme.ToString());
        config.SetValue("interface", "ui_scale", UiScale);
        config.SetValue("interface", "health_bars", HealthBars.ToString());
        config.SetValue("interface", "original_cursor", OriginalCursor);
        config.SetValue("interface", "clock", ShowClock);
        config.SetValue("interface", "clock_12h", Clock12Hour);
        config.SetValue("interface", "language", UiLanguage);
        config.SetValue("graphics", "display_mode", DisplayMode.ToString());
        config.SetValue("graphics", "width", Resolution.X);
        config.SetValue("graphics", "height", Resolution.Y);
        config.SetValue("graphics", "vsync", VSync);
        config.SetValue("graphics", "shadows", Shadows.ToString());
        config.SetValue("graphics", "ssao", Ssao);
        config.SetValue("graphics", "render_scale", RenderScale);
        config.SetValue("graphics", "gamma", Gamma);
        config.SetValue("graphics", "anti_aliasing", AntiAliasing.ToString());
        config.SetValue("graphics", "texture_quality", TextureQuality.ToString());
        config.SetValue("graphics", "upscale_method", Rendering.UpscaleTools.Key(UpscaleMethod));
        config.SetValue("graphics", "upscale_textures", UpscaleMethod == Rendering.UpscaleMethod.RealEsrgan); // for builds with the on/off switch
        config.SetValue("graphics", "menu_battle", MenuBattle);
        config.SetValue("graphics", "menu_battle_health_bars", MenuBattleHealthBars);
        Controls.InputBindings.Save(config);
        var error = config.Save(FilePath);
        if (error != Error.Ok)
            GD.PushWarning($"Settings: cannot write {FilePath}: {error}");
        return error == Error.Ok;
    }

    /// <summary>Restores every default (does not apply or save).</summary>
    public static void ResetToDefaults()
    {
        MasterVolume = 1f;
        MusicVolume = 0.7f;
        EffectsVolume = 1f;
        VoiceVolume = 1f;
        UiVolume = 0.8f;
        UnitVoices = true;
        AdvisorMessages = true;
        PlayIntro = true;
        Subtitles = true;
        WeatherSounds = true;
        GameSpeed = World.GameSpeed.DefaultRate;
        ShowSpeedMessages = true;
        ShipyardSpots = true;
        PauseInDesigner = false;
        PauseInResearch = false;
        AutosaveMinutes = DefaultAutosaveMinutes;
        DayNightCycle = true;
        DayLengthMinutes = OriginalDayMinutes;
        RandomWeather = true;
        WeatherParticles = true;
        WeatherSystems = true;
        Clouds = true;
        GroundFog = true;
        UnitLights = true;
        Outskirts = true;
        MapBoundary = true;
        OreDeposits = true;
        NewWater = false;
        FogStyle = World.FogOfWarStyle.Original;
        FogOfWarOff = false;
        FogOfWarKeepMinimap = false;
        TransportMode = Simulation.TransportMode.Original;
        OriginalUnitLimit = false;
        EdgeScroll = true;
        ConfineMouse = true;
        ScrollSpeed = 1f;
        CameraMaxDistance = RtsCamera.FarthestZoom;
        InvertWheelZoom = false;
        MouseScheme = MouseScheme.Original;
        UiScale = 1f;
        DisplayMode = DisplayMode.Fullscreen;
        Resolution = new Vector2I(1920, 1080);
        VSync = true;
        Shadows = ShadowQuality.High;
        Ssao = true;
        RenderScale = 1f;
        Gamma = 1f;
        AntiAliasing = AntiAliasingMode.Msaa4xSmaa;
        TextureQuality = TextureQuality.High;
        UpscaleMethod = Rendering.UpscaleMethod.Off;
        MenuBattle = true;
        MenuBattleHealthBars = false;
        HealthBars = HealthBarMode.Damaged;
        OriginalCursor = true;
        ShowClock = true;
        Clock12Hour = false;
    }

    /// <summary>Applies everything: audio, window, rendering, and the tracked scene nodes. Raises <see cref="Changed"/>.</summary>
    public static void Apply(bool display = true)
    {
        EnsureLoaded();
        Clamp();
        ApplyAudio();
        ApplyWorld();
        if (display)
            ApplyDisplay();
        ApplyRendering();
        ApplyTracked();
        UI.GameCursor.Apply();
        Changed?.Invoke();
    }

    /// <summary>
    /// Loads the settings if needed, applies the global part and walks <paramref name="root"/> once for
    /// <see cref="WorldEnvironment"/> (SSAO), <see cref="DirectionalLight3D"/> (shadows) and <see cref="RtsCamera"/>
    /// (edge scrolling, pan speed). Call it after the scene is built (end of Main._Ready).
    /// </summary>
    public static void ApplyToScene(Node root)
    {
        EnsureLoaded();
        Tracked.RemoveAll(w => !w.TryGetTarget(out var o) || !GodotObject.IsInstanceValid(o));
        Walk(root);
        Apply();
    }

    /// <summary>Registers and configures one node (for nodes created after <see cref="ApplyToScene"/>).</summary>
    public static void Track(Node node)
    {
        EnsureLoaded();
        if (node is not (WorldEnvironment or DirectionalLight3D or RtsCamera))
            return;
        if (!Tracked.Any(w => w.TryGetTarget(out var o) && o == node))
            Tracked.Add(new WeakReference<GodotObject>(node));
        ApplyTo(node);
    }

    private static void Walk(Node node)
    {
        if (node is WorldEnvironment or DirectionalLight3D or RtsCamera)
        {
            if (!Tracked.Any(w => w.TryGetTarget(out var o) && o == node))
                Tracked.Add(new WeakReference<GodotObject>(node));
            return; // none of these hosts the others
        }

        foreach (var child in node.GetChildren())
            Walk(child);
    }

    public static void ApplyAudio()
    {
        AudioBuses.Ensure();
        AudioBuses.SetVolume(AudioBuses.Master, MasterVolume);
        AudioBuses.SetVolume(AudioBuses.Music, MusicVolume);
        AudioBuses.SetVolume(AudioBuses.Effects, EffectsVolume);
        AudioBuses.SetVolume(AudioBuses.Voice, VoiceVolume);
        AudioBuses.SetVolume(AudioBuses.Ui, UiVolume);
        VoicePresenter.UnitVoicesEnabled = UnitVoices;
        VoicePresenter.AdvisorEnabled = AdvisorMessages;
    }

    /// <summary>Day/night, weather and light options (command-line test overrides stay with the controller).</summary>
    public static void ApplyWorld()
    {
        Atmosphere.EnvironmentSettings.DayNightCycle = DayNightCycle;
        Atmosphere.EnvironmentSettings.DayLengthMinutes = Mathf.Clamp(DayLengthMinutes, 6f, 120f);
        // The original's day ("Original" in Tageslänge) also starts as the original's games did, at 09:00.
        Atmosphere.EnvironmentSettings.StartHour = Mathf.IsEqualApprox(DayLengthMinutes, OriginalDayMinutes) ? 9f : 10f;
        Atmosphere.EnvironmentSettings.RandomWeather = RandomWeather;
        Atmosphere.EnvironmentSettings.WeatherParticles = WeatherParticles;
        Atmosphere.EnvironmentSettings.WeatherSounds = WeatherSounds;
        Atmosphere.EnvironmentSettings.WeatherSystems = WeatherSystems;
        Atmosphere.EnvironmentSettings.Clouds = Clouds;
        Atmosphere.EnvironmentSettings.GroundFog = GroundFog;
        Atmosphere.EnvironmentSettings.UnitLights = UnitLights;
        World.FogOfWar.Style = FogStyle;
        World.FogOfWar.HiddenByOption = FogOfWarOff;
        World.FogOfWar.MinimapKeepsFog = FogOfWarOff && FogOfWarKeepMinimap;
        World.WaterStyle.Refresh();
    }

    /// <summary>Window mode, size and VSync. Never touches the window in --capture runs or headless.</summary>
    public static void ApplyDisplay()
    {
        if (RunFlags.Capture || DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase))
            return;

        DisplayServer.WindowSetVsyncMode(VSync ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled);
        var current = DisplayServer.WindowGetMode();
        switch (DisplayMode)
        {
            case DisplayMode.Fullscreen:
                if (current != DisplayServer.WindowMode.ExclusiveFullscreen)
                    DisplayServer.WindowSetMode(DisplayServer.WindowMode.ExclusiveFullscreen);
                break;
            case DisplayMode.BorderlessFullscreen:
                if (current != DisplayServer.WindowMode.Fullscreen)
                    DisplayServer.WindowSetMode(DisplayServer.WindowMode.Fullscreen);
                break;
            case DisplayMode.Maximized:
                if (current != DisplayServer.WindowMode.Maximized)
                    DisplayServer.WindowSetMode(DisplayServer.WindowMode.Maximized);
                break;
            case DisplayMode.Windowed:
            {
                if (current != DisplayServer.WindowMode.Windowed)
                    DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
                var screen = DisplayServer.WindowGetCurrentScreen();
                var usable = DisplayServer.ScreenGetUsableRect(screen);
                var size = new Vector2I(Math.Min(Resolution.X, usable.Size.X), Math.Min(Resolution.Y, usable.Size.Y));
                if (DisplayServer.WindowGetSize() != size)
                {
                    DisplayServer.WindowSetSize(size);
                    DisplayServer.WindowSetPosition(usable.Position + (usable.Size - size) / 2);
                }

                break;
            }
        }
    }

    /// <summary>
    /// Directional shadow atlas and filter, and on the main viewport: 3D render scale, anti-aliasing (TAA runs through
    /// FSR 2, which also handles render scales below 1), texture anisotropy; plus RenderQuality.
    /// </summary>
    public static void ApplyRendering()
    {
        var (size, filter) = Shadows switch
        {
            ShadowQuality.Low => (2048, RenderingServer.ShadowQuality.SoftLow),
            ShadowQuality.Medium => (4096, RenderingServer.ShadowQuality.SoftLow),
            _ => (8192, RenderingServer.ShadowQuality.SoftMedium),
        };
        RenderingServer.DirectionalShadowAtlasSetSize(size, true);
        RenderingServer.DirectionalSoftShadowFilterSetQuality(filter);

        if (Engine.GetMainLoop() is SceneTree { Root: { } root })
        {
            var temporal = AntiAliasing == AntiAliasingMode.Taa;
            root.Scaling3DScale = RenderScale;
            root.Scaling3DMode = temporal ? Viewport.Scaling3DModeEnum.Fsr2
                : RenderScale < 0.999f ? Viewport.Scaling3DModeEnum.Fsr : Viewport.Scaling3DModeEnum.Bilinear;
            // FSR's sharpening (0 = sharpest) offsets the softness of upscaling and temporal accumulation.
            root.FsrSharpness = temporal ? 0.35f : 0.2f;
            root.UseTaa = false;
            root.Msaa3D = AntiAliasing switch
            {
                AntiAliasingMode.Msaa4x or AntiAliasingMode.Msaa4xSmaa => Viewport.Msaa.Msaa4X,
                AntiAliasingMode.Msaa8xSmaa => Viewport.Msaa.Msaa8X,
                _ => Viewport.Msaa.Disabled,
            };
            root.ScreenSpaceAA = AntiAliasing switch
            {
                AntiAliasingMode.Fxaa => Viewport.ScreenSpaceAAEnum.Fxaa,
                AntiAliasingMode.Smaa or AntiAliasingMode.Msaa4xSmaa or AntiAliasingMode.Msaa8xSmaa => Viewport.ScreenSpaceAAEnum.Smaa,
                _ => Viewport.ScreenSpaceAAEnum.Disabled,
            };
            root.AnisotropicFilteringLevel = TextureQuality switch
            {
                TextureQuality.Low => Viewport.AnisotropicFiltering.Anisotropy4X,
                TextureQuality.Medium => Viewport.AnisotropicFiltering.Anisotropy8X,
                _ => Viewport.AnisotropicFiltering.Anisotropy16X,
            };
        }

        Rendering.RenderQuality.Set((int)TextureQuality);
    }

    private static void ApplyTracked()
    {
        Tracked.RemoveAll(w => !w.TryGetTarget(out var o) || !GodotObject.IsInstanceValid(o));
        foreach (var weak in Tracked)
        {
            if (weak.TryGetTarget(out var target) && target is Node node)
                ApplyTo(node);
        }
    }

    private static void ApplyTo(Node node)
    {
        switch (node)
        {
            case DirectionalLight3D light:
                if (!light.HasMeta(OriginalShadowMeta))
                    light.SetMeta(OriginalShadowMeta, light.ShadowEnabled);
                light.ShadowEnabled = Shadows != ShadowQuality.Off && light.GetMeta(OriginalShadowMeta).AsBool();
                break;
            case WorldEnvironment { Environment: { } environment }:
                if (!environment.HasMeta(OriginalSsaoMeta))
                    environment.SetMeta(OriginalSsaoMeta, environment.SsaoEnabled);
                environment.SsaoEnabled = Ssao && environment.GetMeta(OriginalSsaoMeta).AsBool();
                // "Gamma-Korrektur": a per-channel lookup v → v^(1/gamma) on the graded picture (none at 1).
                var lut = GammaLut();
                if (lut != null)
                    environment.AdjustmentEnabled = true;
                environment.AdjustmentColorCorrection = lut;
                break;
            case RtsCamera camera:
                if (!camera.HasMeta(BasePanSpeedMeta))
                    camera.SetMeta(BasePanSpeedMeta, camera.PanSpeed);
                camera.PanSpeed = (float)camera.GetMeta(BasePanSpeedMeta).AsDouble() * ScrollSpeed;
                camera.EdgeScrolling = EdgeScroll;
                camera.ConfineMouse = ConfineMouse;
                camera.ZoomOutLimit = CameraMaxDistance;
                break;
        }
    }

    private static void Clamp()
    {
        MasterVolume = Mathf.Clamp(MasterVolume, 0f, 1f);
        MusicVolume = Mathf.Clamp(MusicVolume, 0f, 1f);
        EffectsVolume = Mathf.Clamp(EffectsVolume, 0f, 1f);
        VoiceVolume = Mathf.Clamp(VoiceVolume, 0f, 1f);
        UiVolume = Mathf.Clamp(UiVolume, 0f, 1f);
        ScrollSpeed = Mathf.Clamp(ScrollSpeed, 0.25f, 3f);
        CameraMaxDistance = Mathf.Clamp(CameraMaxDistance, MinCameraMaxDistance, RtsCamera.FarthestZoom);
        UiScale = Mathf.Clamp(UiScale, 0.75f, 1.5f);
        RenderScale = Mathf.Clamp(RenderScale, 0.5f, 1f);
        Resolution = new Vector2I(Math.Clamp(Resolution.X, 640, 7680), Math.Clamp(Resolution.Y, 480, 4320));
        Gamma = Mathf.Clamp(Gamma, MinGamma, MaxGamma);
        GameSpeed = World.GameSpeed.Clamp(GameSpeed);
        AutosaveMinutes = Math.Clamp(AutosaveMinutes, 0, 120);
    }

    public const float MinGamma = 0.5f, MaxGamma = 2f;
    private static GradientTexture1D? _gammaLut;
    private static float _gammaLutFor = float.NaN;

    /// <summary>The colour-correction lookup of <see cref="Gamma"/> (null at 1: the picture unchanged).</summary>
    private static GradientTexture1D? GammaLut()
    {
        if (Mathf.IsEqualApprox(Gamma, 1f))
            return null;
        if (_gammaLut != null && Mathf.IsEqualApprox(_gammaLutFor, Gamma))
            return _gammaLut;
        const int points = 48;
        var offsets = new float[points];
        var colors = new Color[points];
        for (var i = 0; i < points; i++)
        {
            // Denser near black, where the curve bends most.
            var x = Mathf.Pow(i / (points - 1f), 2f);
            var y = Mathf.Pow(x, 1f / Gamma);
            offsets[i] = x;
            colors[i] = new Color(y, y, y);
        }

        _gammaLut = new GradientTexture1D { Gradient = new Gradient { Offsets = offsets, Colors = colors }, Width = 256 };
        _gammaLutFor = Gamma;
        return _gammaLut;
    }

    private static float Get(ConfigFile config, string section, string key, float fallback) =>
        config.HasSectionKey(section, key) ? (float)config.GetValue(section, key).AsDouble() : fallback;

    private static int Get(ConfigFile config, string section, string key, int fallback) =>
        config.HasSectionKey(section, key) ? config.GetValue(section, key).AsInt32() : fallback;

    private static bool Get(ConfigFile config, string section, string key, bool fallback) =>
        config.HasSectionKey(section, key) ? config.GetValue(section, key).AsBool() : fallback;

    private static string Get(ConfigFile config, string section, string key, string fallback) =>
        config.HasSectionKey(section, key) ? config.GetValue(section, key).AsString() : fallback;
}
