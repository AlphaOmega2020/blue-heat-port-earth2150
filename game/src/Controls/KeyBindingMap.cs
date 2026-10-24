using Godot;

namespace Earth2150.Controls;

// Engine-free part of the rebindable hotkeys: chords, the action table, conflicts and the settings format.
// Only the Godot.Key enum is used (no engine calls), so tests/Earth2150.Controls.Tests links this file directly.

/// <summary>Modifier keys a binding requires.</summary>
[Flags]
public enum KeyMods
{
    None = 0,
    Shift = 1,
    Ctrl = 2,
    Alt = 4,
}

/// <summary>
/// A physical key (US-layout position, so bindings stay in place on QWERTZ/AZERTY) plus the modifiers it needs.
/// <see cref="Key.None"/> is an empty slot.
/// </summary>
public readonly record struct KeyChord(Key Key, KeyMods Mods = KeyMods.None)
{
    public static readonly KeyChord Empty = default;

    public bool IsEmpty => Key == Key.None;

    /// <summary>Shift, Ctrl, Alt or Meta on its own (only allowed for held actions such as fast scrolling).</summary>
    public bool IsModifierKey => IsModifier(Key);

    public static bool IsModifier(Key key) => key is Key.Shift or Key.Ctrl or Key.Alt or Key.Meta;

    /// <summary>Settings text: "Ctrl+Shift+F5", "Kp1", "Comma"; empty for <see cref="Empty"/>.</summary>
    public override string ToString()
    {
        if (IsEmpty)
            return "";
        var text = "";
        if (Mods.HasFlag(KeyMods.Ctrl))
            text += "Ctrl+";
        if (Mods.HasFlag(KeyMods.Shift))
            text += "Shift+";
        if (Mods.HasFlag(KeyMods.Alt))
            text += "Alt+";
        return text + (Enum.GetName(Key) ?? ((long)Key).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Parses <see cref="ToString"/> output (case-insensitive; "Strg" is accepted for Ctrl). "" and "-" are an empty slot.</summary>
    public static bool TryParse(string? text, out KeyChord chord)
    {
        chord = Empty;
        text = text?.Trim() ?? "";
        if (text.Length == 0 || text == "-")
            return true;

        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        var mods = KeyMods.None;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "ctrl" or "strg" or "control": mods |= KeyMods.Ctrl; break;
                case "shift" or "umschalt": mods |= KeyMods.Shift; break;
                case "alt": mods |= KeyMods.Alt; break;
                default: return false;
            }
        }

        var name = parts[^1];
        Key key;
        if (long.TryParse(name, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var code) && name.Length > 1)
            key = (Key)code;
        else if (!Enum.TryParse(name, ignoreCase: true, out key) || !Enum.IsDefined(key))
            return false;
        if (key == Key.None)
            return false;
        chord = new KeyChord(key, mods);
        return true;
    }
}

/// <summary>Groups on the options page.</summary>
public enum KeyCategory
{
    Camera,
    Commands,
    /// <summary>Platoons (issue #10): forming, changing and selecting them.</summary>
    Platoons,
    Build,
    View,
    System,
}

/// <summary>
/// When an action listens. Bindings only conflict when their scopes can be active at the same time
/// (see <see cref="KeyBindingMap.ScopesOverlap"/>).
/// </summary>
public enum KeyScope
{
    /// <summary>Always (camera, groups, view, system).</summary>
    Global,
    /// <summary>Live game HUD: command card, build keys, tray (hidden while watching a replay).</summary>
    Commands,
    /// <summary>While a building ghost is placed; the camera keys on the same key are suspended meanwhile.</summary>
    Placement,
    /// <summary>Only while watching a replay.</summary>
    Replay,
}

[Flags]
public enum KeyActionFlags
{
    None = 0,
    /// <summary>Polled every frame through Godot's InputMap (camera movement).</summary>
    Held = 1,
    /// <summary>May be a lone modifier key (Shift for fast scrolling).</summary>
    ModifierKey = 2,
    /// <summary>Plain keys only: the modifiers have their own meaning (control groups: Ctrl stores, Shift adds).</summary>
    NoModifiers = 4,
}

/// <summary>
/// One rebindable action: id (settings key), name, page group, scope and up to two default chords. Name and hint are
/// given as German source text (marked with Core.UiText.N) and read in the UI language; with <paramref name="NameArg"/>
/// the name is a format ("Gruppe {0}"). <paramref name="Lan"/> names the original's language.lan entry for the same
/// shortcut or command ("translateShortcutStop"): the install's text is shown then, the German name is the fallback.
/// </summary>
public sealed record KeyActionDef(string Id, string Name, KeyCategory Category, KeyScope Scope, KeyChord Primary, KeyChord Secondary = default,
    KeyActionFlags Flags = KeyActionFlags.None, string? Hint = null, int? NameArg = null, string? Lan = null)
{
    private readonly string _name = Name;
    private readonly string? _hint = Hint;

    /// <summary>
    /// Looks up a language.lan id with a German fallback (Menu.MenuText.T; set by InputBindings, so this file stays
    /// engine-free). Unset (tests): the fallback in the UI language.
    /// </summary>
    public static Func<string, string, string>? LanText { get; set; }

    /// <summary>The install's text of <paramref name="id"/>, else <paramref name="german"/> in the UI language.</summary>
    public static string Original(string id, string german) => LanText?.Invoke(id, german) ?? Core.UiText.L(german);

    /// <summary>The name in the UI language (the install's text when <see cref="Lan"/> is set).</summary>
    public string Name
    {
        get
        {
            if (NameArg is not { } arg)
                return Lan != null ? Original(Lan, _name) : Core.UiText.L(_name);
            // A numbered action has the install's text of its own when it has one ("Zug 3 auswählen"); otherwise the numbered German format.
            if (Lan != null && Original(Lan, _name) is var original && original != Core.UiText.L(_name))
                return original;
            return Core.UiText.F(_name, arg);
        }
    }

    /// <summary>The tooltip in the UI language (null: none).</summary>
    public string? Hint => _hint == null ? null : Core.UiText.L(_hint);

    public bool Held => Flags.HasFlag(KeyActionFlags.Held);
}

/// <summary>A slot of another action that already uses a chord.</summary>
public readonly record struct KeyConflict(KeyActionDef Action, int Slot);

/// <summary>
/// Current bindings: two slots per action, defaults, conflict detection, event matching and the
/// <c>[keys]</c> settings format (only actions that differ from their defaults are stored).
/// </summary>
public sealed class KeyBindingMap
{
    public const int SlotCount = 2;

    /// <summary>Keys that can never be bound: Esc opens the menu and cancels (also the key capture), Meta opens the OS menu.</summary>
    public static bool IsReserved(Key key) => key is Key.None or Key.Unknown or Key.Escape or Key.Meta or Key.Print;

    private readonly Dictionary<string, KeyActionDef> _byId;
    private readonly Dictionary<string, int> _order;
    private readonly Dictionary<string, KeyChord[]> _bindings = new(StringComparer.Ordinal);
    private readonly HashSet<KeyChord> _bound = [];

    public KeyBindingMap(IEnumerable<KeyActionDef> actions)
    {
        Actions = actions.ToList();
        _byId = Actions.ToDictionary(a => a.Id, StringComparer.Ordinal);
        _order = Actions.Select((a, i) => (a.Id, i)).ToDictionary(p => p.Id, p => p.i, StringComparer.Ordinal);
        ResetAll();
    }

    public IReadOnlyList<KeyActionDef> Actions { get; }

    /// <summary>Bumped on every change (label caches compare it).</summary>
    public int Version { get; private set; }

    public KeyActionDef? Find(string id) => _byId.GetValueOrDefault(id);

    public KeyActionDef Def(string id) => _byId.TryGetValue(id, out var def) ? def : throw new KeyNotFoundException($"Unknown key action '{id}'");

    public static KeyChord Default(KeyActionDef def, int slot) => slot == 0 ? def.Primary : def.Secondary;

    public KeyChord Get(string id, int slot) => _bindings.TryGetValue(id, out var chords) && slot is >= 0 and < SlotCount ? chords[slot] : KeyChord.Empty;

    /// <summary>The bound chords of an action in slot order, without empty slots.</summary>
    public IEnumerable<KeyChord> Chords(string id) => _bindings.TryGetValue(id, out var chords) ? chords.Where(c => !c.IsEmpty) : [];

    /// <summary>First bound chord (what the HUD shows), or <see cref="KeyChord.Empty"/>.</summary>
    public KeyChord Primary(string id) => Chords(id).FirstOrDefault();

    public bool IsDefault(string id)
    {
        var def = Def(id);
        return Get(id, 0) == def.Primary && Get(id, 1) == def.Secondary;
    }

    /// <summary>Whether a chord may go into this action at all (reserved keys, lone modifiers, groups without modifiers).</summary>
    public static bool IsAllowed(KeyActionDef def, KeyChord chord)
    {
        if (chord.IsEmpty)
            return true;
        if (IsReserved(chord.Key))
            return false;
        if (chord.IsModifierKey)
            return def.Flags.HasFlag(KeyActionFlags.ModifierKey) && chord.Mods == KeyMods.None;
        return !def.Flags.HasFlag(KeyActionFlags.NoModifiers) || chord.Mods == KeyMods.None;
    }

    /// <summary>Normalises a captured chord for an action (groups drop their modifiers).</summary>
    public static KeyChord Normalize(KeyActionDef def, KeyChord chord)
    {
        if (chord.IsModifierKey)
            return chord with { Mods = KeyMods.None };
        return def.Flags.HasFlag(KeyActionFlags.NoModifiers) ? chord with { Mods = KeyMods.None } : chord;
    }

    /// <summary>
    /// Whether two actions can be triggered by the same key event. The global scope overlaps everything; the HUD's
    /// commands and the replay controls never run together; building rotation suspends the camera keys on its key.
    /// </summary>
    public static bool ScopesOverlap(KeyActionDef a, KeyActionDef b)
    {
        if (a.Scope == KeyScope.Placement || b.Scope == KeyScope.Placement)
        {
            var other = a.Scope == KeyScope.Placement ? b : a;
            return other.Scope switch
            {
                KeyScope.Placement or KeyScope.Commands => true,
                KeyScope.Replay => false,
                _ => other.Category != KeyCategory.Camera,
            };
        }

        if (a.Scope == KeyScope.Global || b.Scope == KeyScope.Global)
            return true;
        return a.Scope == b.Scope;
    }

    /// <summary>Other actions (and slots) that already use <paramref name="chord"/> where it would clash with <paramref name="id"/>.</summary>
    public List<KeyConflict> FindConflicts(string id, KeyChord chord)
    {
        var result = new List<KeyConflict>();
        if (chord.IsEmpty)
            return result;
        var def = Def(id);
        foreach (var other in Actions)
        {
            if (other.Id == id || !ScopesOverlap(def, other))
                continue;
            for (var slot = 0; slot < SlotCount; slot++)
            {
                if (Get(other.Id, slot) == chord)
                    result.Add(new KeyConflict(other, slot));
            }
        }

        return result;
    }

    /// <summary>Whether a bound slot clashes with another action (shown in red on the options page).</summary>
    public bool HasConflict(string id, int slot) => FindConflicts(id, Get(id, slot)).Count > 0;

    /// <summary>All clashing pairs (each pair once), for checks and tests.</summary>
    public List<(string A, string B, KeyChord Chord)> AllConflicts()
    {
        var list = new List<(string, string, KeyChord)>();
        for (var i = 0; i < Actions.Count; i++)
        {
            foreach (var chord in Chords(Actions[i].Id))
            {
                foreach (var conflict in FindConflicts(Actions[i].Id, chord))
                {
                    if (_order[conflict.Action.Id] > i)
                        list.Add((Actions[i].Id, conflict.Action.Id, chord));
                }
            }
        }

        return list;
    }

    /// <summary>Sets one slot as is (no conflict handling). A chord already in the action's other slot moves here.</summary>
    public void Set(string id, int slot, KeyChord chord)
    {
        var def = Def(id);
        if (slot is < 0 or >= SlotCount)
            throw new ArgumentOutOfRangeException(nameof(slot));
        chord = Normalize(def, chord);
        if (!IsAllowed(def, chord))
            throw new ArgumentException($"{chord} cannot be bound to {id}");
        var chords = _bindings[id];
        if (!chord.IsEmpty && chords[1 - slot] == chord)
            chords[1 - slot] = KeyChord.Empty;
        chords[slot] = chord;
        Touch();
    }

    public void Clear(string id, int slot) => Set(id, slot, KeyChord.Empty);

    public enum Resolution
    {
        /// <summary>The other action gets this slot's previous chord (or nothing if it was empty).</summary>
        Swap,
        /// <summary>The chord is removed from the other action.</summary>
        Clear,
        /// <summary>Bind anyway; both keep it (shown as a conflict).</summary>
        Keep,
    }

    /// <summary>
    /// Binds <paramref name="chord"/> to a slot and resolves clashes. With <see cref="Resolution.Swap"/> every clashing
    /// slot receives this slot's previous chord, unless that would clash again there, in which case it is cleared.
    /// </summary>
    public void Assign(string id, int slot, KeyChord chord, Resolution resolution)
    {
        var def = Def(id);
        chord = Normalize(def, chord);
        var previous = Get(id, slot);
        // Primary slots first: with several clashes, the main binding of another action is the one that gets the swap.
        var conflicts = FindConflicts(id, chord).OrderBy(c => c.Slot).ThenBy(c => _order[c.Action.Id]).ToList();
        Set(id, slot, chord);
        if (resolution == Resolution.Keep)
            return;
        foreach (var conflict in conflicts)
        {
            var replacement = KeyChord.Empty;
            if (resolution == Resolution.Swap && !previous.IsEmpty && IsAllowed(conflict.Action, Normalize(conflict.Action, previous)))
            {
                replacement = Normalize(conflict.Action, previous);
                if (FindConflicts(conflict.Action.Id, replacement).Any(c => c.Action.Id != id || c.Slot != slot))
                    replacement = KeyChord.Empty;
            }

            _bindings[conflict.Action.Id][conflict.Slot] = replacement;
        }

        Touch();
    }

    public void ResetAction(string id)
    {
        var def = Def(id);
        _bindings[id] = [def.Primary, def.Secondary];
        Touch();
    }

    public void ResetAll()
    {
        foreach (var def in Actions)
            _bindings[def.Id] = [def.Primary, def.Secondary];
        Touch();
    }

    private void Touch()
    {
        Version++;
        _bound.Clear();
        foreach (var chords in _bindings.Values)
        {
            foreach (var chord in chords)
            {
                if (!chord.IsEmpty)
                    _bound.Add(chord);
            }
        }
    }

    // ------------------------------------------------------------------ matching key events

    /// <summary>
    /// Whether a key press triggers action <paramref name="id"/>. Ctrl and Alt must match the binding exactly; Shift is
    /// required when the binding has it and otherwise ignored (Shift+tray key queues five, Shift+R rotates back),
    /// unless another action is bound to the same key with Shift.
    /// </summary>
    public bool Matches(string id, Key physical, KeyMods pressed)
    {
        if (physical == Key.None || !_bindings.TryGetValue(id, out var chords))
            return false;
        foreach (var chord in chords)
        {
            if (chord.Key != physical || chord.IsEmpty)
                continue;
            if (chord.IsModifierKey)
                return true;
            const KeyMods strict = KeyMods.Ctrl | KeyMods.Alt;
            if ((pressed & strict) != (chord.Mods & strict))
                continue;
            if (chord.Mods.HasFlag(KeyMods.Shift))
            {
                if (pressed.HasFlag(KeyMods.Shift))
                    return true;
                continue;
            }

            if (!pressed.HasFlag(KeyMods.Shift) || !_bound.Contains(chord with { Mods = chord.Mods | KeyMods.Shift }))
                return true;
        }

        return false;
    }

    /// <summary>Whether the key is bound to the action at all, whatever the modifiers (control groups).</summary>
    public bool MatchesKey(string id, Key physical) =>
        physical != Key.None && _bindings.TryGetValue(id, out var chords) && chords.Any(c => c.Key == physical);

    // ------------------------------------------------------------------ settings ([keys] section)

    /// <summary>Settings entries for actions that differ from their defaults: id → two slot strings ("" = empty).</summary>
    public Dictionary<string, string[]> Overrides()
    {
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var def in Actions)
        {
            if (!IsDefault(def.Id))
                result[def.Id] = [Get(def.Id, 0).ToString(), Get(def.Id, 1).ToString()];
        }

        return result;
    }

    /// <summary>
    /// Applies saved entries on top of the defaults (call <see cref="ResetAll"/> first for a clean load). Unknown ids,
    /// unparsable or disallowed chords are skipped with a warning. One string may also hold both slots ("W, Up").
    /// </summary>
    public void LoadOverrides(IEnumerable<KeyValuePair<string, string[]>> entries, List<string>? warnings = null)
    {
        foreach (var (id, raw) in entries)
        {
            if (Find(id) is not { } def)
            {
                warnings?.Add($"unknown key action '{id}'");
                continue;
            }

            var values = raw.Length == 1 ? raw[0].Split(',') : raw;
            var chords = new KeyChord[SlotCount];
            var ok = true;
            for (var slot = 0; slot < SlotCount; slot++)
            {
                var text = slot < values.Length ? values[slot] : "";
                if (!KeyChord.TryParse(text, out var chord) || !IsAllowed(def, Normalize(def, chord)))
                {
                    warnings?.Add($"{id}: cannot bind '{text.Trim()}'");
                    ok = false;
                    break;
                }

                chords[slot] = Normalize(def, chord);
            }

            if (!ok)
                continue;
            if (chords[0] == chords[1])
                chords[1] = KeyChord.Empty;
            _bindings[id] = chords;
        }

        Touch();
    }
}
