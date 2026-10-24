using Godot;

namespace Earth2150.Controls;

/// <summary>
/// The live hotkey map (<see cref="KeyActions"/> for ids and defaults). Every gameplay key handler asks
/// <see cref="Is(string, InputEvent)"/>; held camera actions are mirrored into Godot's InputMap, polled by RtsCamera.
/// Keys are physical (position on a US layout) so bindings stay in place on QWERTZ/AZERTY; <see cref="Label(string)"/>
/// shows the key printed on the user's own layout (physical Z shows "Y" on a German keyboard).
/// Bindings are saved in the settings file's <c>[keys]</c> section by Menu.GameSettings (only changed actions).
/// </summary>
public static class InputBindings
{
    // Kept for the camera and older callers.
    public const string CameraForward = KeyActions.CameraForward;
    public const string CameraBack = KeyActions.CameraBack;
    public const string CameraLeft = KeyActions.CameraLeft;
    public const string CameraRight = KeyActions.CameraRight;
    public const string CameraRotateLeft = KeyActions.CameraRotateLeft;
    public const string CameraRotateRight = KeyActions.CameraRotateRight;
    public const string CameraTiltUp = KeyActions.CameraTiltUp;
    public const string CameraTiltDown = KeyActions.CameraTiltDown;
    public const string CameraZoomIn = KeyActions.CameraZoomIn;
    public const string CameraZoomOut = KeyActions.CameraZoomOut;
    public const string CameraReset = KeyActions.CameraReset;
    public const string CameraFast = KeyActions.CameraFast;

    public const string SettingsSection = "keys";

    public static KeyBindingMap Map { get; } = new(KeyActions.All);

    /// <summary>Raised after any binding changed (HUD labels, help text).</summary>
    public static event Action? Changed;

    private static readonly Dictionary<string, string> LabelCache = new(StringComparer.Ordinal);
    private static int _labelVersion = -1;
    private static string _labelLanguage = "";
    private static readonly Dictionary<object, Func<Key, bool>> Suspensions = new();

    /// <summary>Loads the settings (with their [keys]) once and mirrors the held actions into the InputMap.</summary>
    public static void EnsureDefaults()
    {
        Menu.GameSettings.EnsureLoaded();
        SyncInputMap();
    }

    /// <summary>Call after changing <see cref="Map"/>: refreshes the InputMap and labels and raises <see cref="Changed"/>.</summary>
    public static void NotifyChanged()
    {
        SyncInputMap();
        LabelCache.Clear();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ matching

    /// <summary>Whether a key event (press or release) is bound to <paramref name="action"/>, honouring its modifiers.</summary>
    public static bool Is(string action, InputEvent @event) =>
        @event is InputEventKey key && Map.Matches(action, PhysicalOf(key), ModsOf(key));

    /// <summary>Control group 1..9 whose key this is (Ctrl and Shift allowed; Alt+digit is a platoon), or 0.</summary>
    public static int GroupOf(InputEventKey key)
    {
        if (key.AltPressed)
            return 0;
        var physical = PhysicalOf(key);
        for (var i = 1; i <= KeyActions.GroupCount; i++)
        {
            if (Map.MatchesKey(KeyActions.Group(i), physical))
                return i;
        }

        return 0;
    }

    /// <summary>Select-platoon key 1..10 this is (Shift adds to the selection), or 0.</summary>
    public static int PlatoonOf(InputEventKey key)
    {
        for (var i = 1; i <= KeyActions.PlatoonKeyCount; i++)
        {
            if (Is(KeyActions.SelectPlatoon(i), key))
                return i;
        }

        return 0;
    }

    /// <summary>Tray tile index of this key (Shift allowed), or -1.</summary>
    public static int TrayIndexOf(InputEventKey key)
    {
        for (var i = 0; i < KeyActions.TrayCount; i++)
        {
            if (Is(KeyActions.Tray(i), key))
                return i;
        }

        return -1;
    }

    /// <summary>The first bound physical key of an action (Key.None when unbound); the QA driver presses it.</summary>
    public static Key PrimaryKey(string action) => Map.Primary(action).Key;

    public static Key PhysicalOf(InputEventKey key) => key.PhysicalKeycode != Key.None ? key.PhysicalKeycode : key.Keycode;

    public static KeyMods ModsOf(InputEventWithModifiers e) =>
        (e.ShiftPressed ? KeyMods.Shift : 0) | (e.CtrlPressed ? KeyMods.Ctrl : 0) | (e.AltPressed ? KeyMods.Alt : 0);

    // ------------------------------------------------------------------ labels

    /// <summary>Label of the action's first binding on the user's layout ("Y", "Strg+F5"); "" when unbound.</summary>
    public static string Label(string action)
    {
        if (_labelVersion != Map.Version || _labelLanguage != Core.UiText.Language)
        {
            LabelCache.Clear();
            _labelVersion = Map.Version;
            _labelLanguage = Core.UiText.Language;
        }

        if (LabelCache.TryGetValue(action, out var cached))
            return cached;
        var label = ChordLabel(Map.Primary(action));
        LabelCache[action] = label;
        return label;
    }

    /// <summary>All bindings of an action ("W / ↑"), or "—" when unbound.</summary>
    public static string Labels(string action)
    {
        var labels = Map.Chords(action).Select(ChordLabel).ToList();
        return labels.Count == 0 ? "—" : string.Join(" / ", labels);
    }

    /// <summary>"Strg+Shift+F5" with the layout's key label.</summary>
    public static string ChordLabel(KeyChord chord)
    {
        if (chord.IsEmpty)
            return "";
        var text = "";
        if (chord.Mods.HasFlag(KeyMods.Ctrl))
            text += KeyLabel(Key.Ctrl) + "+";
        if (chord.Mods.HasFlag(KeyMods.Shift))
            text += KeyLabel(Key.Shift) + "+";
        if (chord.Mods.HasFlag(KeyMods.Alt))
            text += KeyLabel(Key.Alt) + "+";
        return text + KeyLabel(chord.Key);
    }

    /// <summary>Display label of a physical key on the user's keyboard layout (physical Z shows "Y" on QWERTZ, ";" shows "Ö").</summary>
    public static string KeyLabel(Key physical)
    {
        if (SpecialNames.TryGetValue(physical, out var name))
            return Core.UiText.L(name);
        if (physical is >= Key.F1 and <= Key.F35)
            return physical.ToString();
        if (physical is >= Key.Kp0 and <= Key.Kp9)
            return Core.UiText.F("Num {0}", (int)(physical - Key.Kp0));

        var local = Key.None;
        if (!Headless) // the headless display server has no keyboard layouts and logs an error when asked
        {
            try
            {
                local = DisplayServer.KeyboardGetLabelFromPhysical(physical); // the printed label (German ";" key: Ö)
            }
            catch (Exception)
            {
                // a display server without keyboard layouts
            }
        }

        // Dead keys come back unchanged (German "^" left of 1 as "`"): Windows still names them.
        if (!Headless && (local == Key.None || local == physical) && DeadKeys.Label(physical) is { } dead)
            return dead;
        var shown = local == Key.None ? physical : local;
        var code = (long)shown;
        if (code is > 32 and < 0x250 && code != 127)
            return char.ToUpperInvariant((char)code).ToString();
        var text = OS.GetKeycodeString(shown);
        return text.Length == 0 ? physical.ToString() : text;
    }

    private static readonly bool Headless = DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase);

    /// <summary>Key names as printed on German keyboards (German source text; shown in the UI language through Core.UiText).</summary>
    private static readonly Dictionary<Key, string> SpecialNames = new()
    {
        [Key.Escape] = "Esc", [Key.Tab] = "Tab", [Key.Backspace] = Core.UiText.N("Rücktaste"), [Key.Enter] = Core.UiText.N("Eingabe"),
        [Key.KpEnter] = Core.UiText.N("Num Eingabe"),
        [Key.Insert] = Core.UiText.N("Einfg"), [Key.Delete] = Core.UiText.N("Entf"), [Key.Pause] = "Pause", [Key.Home] = Core.UiText.N("Pos1"),
        [Key.End] = Core.UiText.N("Ende"),
        [Key.Left] = "←", [Key.Up] = "↑", [Key.Right] = "→", [Key.Down] = "↓", [Key.Pageup] = Core.UiText.N("Bild↑"), [Key.Pagedown] = Core.UiText.N("Bild↓"),
        [Key.Shift] = "Shift", [Key.Ctrl] = Core.UiText.N("Strg"), [Key.Alt] = "Alt", [Key.Capslock] = Core.UiText.N("Feststell"), [Key.Numlock] = "Num",
        [Key.Scrolllock] = Core.UiText.N("Rollen"), [Key.Space] = Core.UiText.N("Leertaste"), [Key.Menu] = Core.UiText.N("Menü"),
        [Key.KpMultiply] = "Num *", [Key.KpDivide] = "Num /", [Key.KpSubtract] = "Num -", [Key.KpAdd] = "Num +", [Key.KpPeriod] = Core.UiText.N("Num ,"),
    };

    // ------------------------------------------------------------------ InputMap (held camera actions)

    /// <summary>
    /// Takes the held (camera) actions off the keys <paramref name="filter"/> picks until <see cref="Resume"/>: the
    /// building rotation key, or every key while the designer's name field is focused. Survives rebinding.
    /// </summary>
    public static void Suspend(object owner, Func<Key, bool> filter)
    {
        Suspensions[owner] = filter;
        SyncInputMap();
    }

    public static void Resume(object owner)
    {
        if (Suspensions.Remove(owner))
            SyncInputMap();
    }

    /// <summary>Rebuilds the InputMap events of every held action from <see cref="Map"/>, minus suspended keys.</summary>
    public static void SyncInputMap()
    {
        foreach (var def in Map.Actions)
        {
            if (!def.Held)
                continue;
            if (!InputMap.HasAction(def.Id))
                InputMap.AddAction(def.Id);
            else
                InputMap.ActionEraseEvents(def.Id);
            foreach (var chord in Map.Chords(def.Id))
            {
                if (Suspensions.Values.Any(f => f(chord.Key)))
                    continue;
                InputMap.ActionAddEvent(def.Id, new InputEventKey
                {
                    PhysicalKeycode = chord.Key,
                    ShiftPressed = chord.Mods.HasFlag(KeyMods.Shift),
                    CtrlPressed = chord.Mods.HasFlag(KeyMods.Ctrl),
                    AltPressed = chord.Mods.HasFlag(KeyMods.Alt),
                });
            }
        }
    }

    // ------------------------------------------------------------------ settings

    /// <summary>Reads the [keys] section on top of the defaults (missing section: defaults).</summary>
    public static void Load(ConfigFile config)
    {
        // Action names the original had come from the install's language.lan (KeyActionDef.Lan).
        KeyActionDef.LanText ??= (id, german) => Menu.MenuText.T(id, german);
        Map.ResetAll();
        if (config.HasSection(SettingsSection))
        {
            var entries = new List<KeyValuePair<string, string[]>>();
            foreach (var id in config.GetSectionKeys(SettingsSection))
            {
                var value = config.GetValue(SettingsSection, id);
                string[] slots = value.VariantType switch
                {
                    Variant.Type.PackedStringArray => value.AsStringArray(),
                    Variant.Type.Array => value.AsGodotArray().Select(v => v.AsString()).ToArray(),
                    _ => [value.AsString()],
                };
                entries.Add(new KeyValuePair<string, string[]>(id, slots));
            }

            var warnings = new List<string>();
            Map.LoadOverrides(entries, warnings);
            foreach (var warning in warnings)
                GD.PushWarning($"Settings [keys]: {warning}");
        }

        NotifyChanged();
    }

    /// <summary>Writes the changed actions into the [keys] section.</summary>
    public static void Save(ConfigFile config)
    {
        foreach (var (id, slots) in Map.Overrides())
            config.SetValue(SettingsSection, id, slots);
    }
}
