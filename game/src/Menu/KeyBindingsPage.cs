using Earth2150.Controls;
using Earth2150.Core;
using Godot;

namespace Earth2150.Menu;

/// <summary>
/// "Tastenbelegung", the options sub-page for <see cref="InputBindings"/>: every action grouped by category (Kamera,
/// Auswahl &amp; Befehle, Bauen, Ansicht, System) with two key slots each. Click a slot, then press a key (with
/// Strg/Shift/Alt if wanted); Esc cancels, a right click clears the slot. A key already used where it would clash asks
/// whether to swap, take it away from the other action, or cancel. ↺ restores an action's defaults, "Alle
/// zurücksetzen" all of them. Changes apply at once and are saved with the settings (<c>[keys]</c>, not under --no-save).
/// Fixed controls (mouse, Esc) are listed for reference.
/// <para>Debug (<c>--menu-demo=keys --menu-keys=...</c>): "capture:ACTION" opens the key capture on an action,
/// "conflict:ACTION=KEY" assigns a key (settings name, e.g. "X") and shows the conflict prompt if there is one,
/// "press:ACTION=KEY[=swap|clear]" captures and feeds the key events (e.g. "Ctrl+S", "Shift") through the input handler,
/// answers the prompt and prints a <c>KEYS DEMO</c> line.</para>
/// </summary>
public partial class KeyBindingsPage : Control
{
    public Action? OnBack { get; set; }
    public bool Compact { get; set; }
    /// <summary>Debug state for hidden screenshots (see the class summary).</summary>
    public string? Demo { get; set; }

    private static KeyBindingMap Map => InputBindings.Map;

    private readonly Color _accent = MenuStyle.Neutral;
    private readonly Dictionary<(string Id, int Slot), Button> _slots = new();
    private readonly Dictionary<string, Button> _resets = new();
    private (string Id, int Slot)? _capture;
    private Key _pendingModifier = Key.None;
    private (string Id, int Slot, KeyChord Chord)? _pending;
    private PanelContainer _prompt = null!;
    private Label _promptText = null!;
    private Button _swap = null!;
    private Label _status = null!;

    /// <summary>The fixed mouse controls of the scheme chosen under "Maussteuerung" (<see cref="GameSettings.MouseScheme"/>).</summary>
    private static (KeyCategory Category, string Name, string Keys)[] FixedControls =>
        GameSettings.MouseScheme == MouseScheme.Original ? OriginalMouseControls : ModernMouseControls;

    private static readonly (KeyCategory Category, string Name, string Keys)[] OriginalMouseControls =
    [
        (KeyCategory.Camera, UiText.N("Zoomen"), UiText.N("Mausrad oder Mitteltaste ziehen")),
        (KeyCategory.Camera, UiText.N("Drehen & neigen"), UiText.N("Rechte Maustaste halten und ziehen (mit der linken Taste dazu: zoomen)")),
        (KeyCategory.Camera, UiText.N("Karte ziehen"), UiText.N("Shift+Mitteltaste ziehen")),
        (KeyCategory.Commands, UiText.N("Auswählen"), UiText.N("Linksklick auf eine eigene Einheit, Rahmen ziehen (Shift: hinzufügen, Strg: umschalten, Doppelklick: gleicher Typ)")),
        (KeyCategory.Commands, UiText.N("Befehl geben"), UiText.N("Linksklick (der Mauszeiger zeigt den Befehl)")),
        (KeyCategory.Commands, UiText.N("Modus abbrechen"), UiText.N("Esc / kurzer Rechtsklick")),
        (KeyCategory.Commands, UiText.N("Auswahl aufheben"), UiText.N("Kurzer Rechtsklick")),
        (KeyCategory.Commands, UiText.N("Bewegen auf der Minikarte"), UiText.N("Rechtsklick auf die Minikarte")),
        (KeyCategory.Platoons, UiText.N("Zug auswählen"), UiText.N("Linksklick auf ein Mitglied wählt den ganzen Zug")),
        (KeyCategory.System, UiText.N("Menü"), UiText.N("Esc")),
    ];

    private static readonly (KeyCategory Category, string Name, string Keys)[] ModernMouseControls =
    [
        (KeyCategory.Camera, UiText.N("Zoomen"), UiText.N("Mausrad")),
        (KeyCategory.Camera, UiText.N("Drehen & neigen"), UiText.N("Mitteltaste ziehen")),
        (KeyCategory.Camera, UiText.N("Karte ziehen"), UiText.N("Shift+Mitteltaste ziehen")),
        (KeyCategory.Commands, UiText.N("Auswählen"), UiText.N("Linksklick, Rahmen ziehen (Shift: hinzufügen, Strg: umschalten, Doppelklick: gleicher Typ)")),
        (KeyCategory.Commands, UiText.N("Bewegen / angreifen"), UiText.N("Rechtsklick")),
        (KeyCategory.Commands, UiText.N("Modus abbrechen"), UiText.N("Esc / Rechtsklick")),
        (KeyCategory.Commands, UiText.N("Bewegen auf der Minikarte"), UiText.N("Rechtsklick auf die Minikarte")),
        (KeyCategory.Platoons, UiText.N("Zug auswählen"), UiText.N("Linksklick auf ein Mitglied wählt den ganzen Zug")),
        (KeyCategory.System, UiText.N("Menü"), UiText.N("Esc")),
    ];

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect); // added to a sized page: fill it (plain anchors would keep the zero size)
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        Theme = MenuStyle.CreateTheme(_accent);
        var options = MenuText.T("translateMenuOptions", "Optionen");
        var frame = PageFrame.Build(this, Compact ? UiText.F("Pause · {0}", options) : options, UiText.L("Tastenbelegung"), _accent);
        var hint = MenuWidgets.Text(UiText.L("Feld anklicken, dann Taste drücken  ·  Esc: abbrechen  ·  Rechtsklick: Belegung entfernen"), 13, MenuStyle.TextDim);
        frame.HeaderRight.AddChild(hint);
        if (RunFlags.NoSave)
            frame.HeaderRight.AddChild(MenuWidgets.Text(UiText.L("--no-save: wird nicht gespeichert"), 13, MenuStyle.Warn));

        frame.Body.AddChild(BuildPrompt());

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        frame.Body.AddChild(scroll);
        var columns = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        columns.AddThemeConstantOverride("separation", MenuStyle.Px(48));
        scroll.AddChild(columns);
        var left = Column();
        var right = Column();
        columns.AddChild(left);
        columns.AddChild(right);
        BuildCategory(left, KeyCategory.Camera);
        BuildCategory(left, KeyCategory.Commands);
        BuildCategory(left, KeyCategory.Platoons);
        BuildCategory(right, KeyCategory.Build);
        BuildCategory(right, KeyCategory.View);
        BuildCategory(right, KeyCategory.System);

        // "Zurück" on the left like on every other page.
        frame.Footer.AddChild(MenuWidgets.Button(MenuText.T("translateGameMenuBack", "Zurück"), Close, _accent, primary: true, minWidth: 200));
        _status = MenuWidgets.Text("", 14, MenuStyle.TextDim);
        _status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _status.ClipText = true;
        frame.Footer.AddChild(_status);
        frame.Footer.AddChild(MenuWidgets.Button(UiText.L("Alle zurücksetzen"), ResetAll, minWidth: 200));
        RefreshAll();
        if (Demo is { Length: > 0 } demo)
            Callable.From(() => RunDemo(demo)).CallDeferred();
    }

    private static VBoxContainer Column()
    {
        var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        column.AddThemeConstantOverride("separation", MenuStyle.Px(2));
        column.AddChild(MenuWidgets.Spacer(6));
        return column;
    }

    private void BuildCategory(VBoxContainer column, KeyCategory category)
    {
        if (column.GetChildCount() > 1)
            column.AddChild(MenuWidgets.Spacer(16));
        column.AddChild(MenuWidgets.Section(KeyActions.CategoryTitle(category), _accent));
        column.AddChild(MenuWidgets.Spacer(2));
        foreach (var def in Map.Actions.Where(a => a.Category == category))
            column.AddChild(ActionRow(def));
        foreach (var (_, name, keys) in FixedControls.Where(f => f.Category == category))
            column.AddChild(FixedRow(name, keys));
    }

    private Control ActionRow(KeyActionDef def)
    {
        var row = new HBoxContainer { CustomMinimumSize = new Vector2(0, MenuStyle.Px(38)) };
        row.AddThemeConstantOverride("separation", MenuStyle.Px(8));
        var name = MenuWidgets.Text(def.Name, 15, MenuStyle.Text);
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        name.CustomMinimumSize = new Vector2(MenuStyle.Px(220), 0);
        name.ClipText = true;
        if (def.Hint != null)
        {
            name.TooltipText = def.Hint;
            name.MouseFilter = MouseFilterEnum.Pass;
        }

        row.AddChild(name);
        for (var slot = 0; slot < KeyBindingMap.SlotCount; slot++)
        {
            var index = slot;
            var button = new Button
            {
                FocusMode = FocusModeEnum.All,
                CustomMinimumSize = new Vector2(MenuStyle.Px(150), MenuStyle.Px(32)),
                SizeFlagsVertical = SizeFlags.ShrinkCenter,
                ClipText = true,
            };
            button.AddThemeFontSizeOverride("font_size", MenuStyle.Px(14));
            button.Pressed += () =>
            {
                MenuSounds.Click();
                BeginCapture(def.Id, index);
            };
            button.GuiInput += e =>
            {
                if (e is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true })
                {
                    ClearSlot(def.Id, index);
                    button.AcceptEvent();
                }
            };
            _slots[(def.Id, slot)] = button;
            row.AddChild(button);
        }

        var reset = new Button
        {
            Text = "↺",
            FocusMode = FocusModeEnum.All,
            CustomMinimumSize = new Vector2(MenuStyle.Px(36), MenuStyle.Px(32)),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            TooltipText = UiText.F("Standard: {0}", DefaultLabels(def)),
        };
        reset.AddThemeFontSizeOverride("font_size", MenuStyle.Px(16));
        reset.Pressed += () =>
        {
            MenuSounds.Click();
            EndCapture();
            Map.ResetAction(def.Id);
            Apply(UiText.F("{0}: Standard ({1})", def.Name, DefaultLabels(def)));
        };
        _resets[def.Id] = reset;
        row.AddChild(reset);
        return row;
    }

    private static Control FixedRow(string name, string keys)
    {
        var row = new HBoxContainer { CustomMinimumSize = new Vector2(0, MenuStyle.Px(32)) };
        row.AddThemeConstantOverride("separation", MenuStyle.Px(8));
        var label = MenuWidgets.Text(UiText.L(name), 15, MenuStyle.TextFaint);
        label.CustomMinimumSize = new Vector2(MenuStyle.Px(220), 0);
        row.AddChild(label);
        var value = MenuWidgets.Text(UiText.L(keys), 14, MenuStyle.TextFaint);
        value.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        value.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        value.TooltipText = UiText.L("Fest belegt");
        value.MouseFilter = MouseFilterEnum.Pass;
        row.AddChild(value);
        return row;
    }

    private Control BuildPrompt()
    {
        _prompt = new PanelContainer { Visible = false };
        _prompt.AddThemeStyleboxOverride("panel", MenuStyle.Box(new Color(0.12f, 0.08f, 0.04f, 0.92f), MenuStyle.Warn with { A = 0.8f }, 1, 3, 12, leftAccent: 3,
            accentColor: MenuStyle.Warn));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", MenuStyle.Px(12));
        _prompt.AddChild(row);
        _promptText = MenuWidgets.Text("", 15, MenuStyle.Text);
        _promptText.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _promptText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        row.AddChild(_promptText);
        _swap = MenuWidgets.Button(UiText.L("Tauschen"), () => Resolve(KeyBindingMap.Resolution.Swap), minWidth: 130);
        row.AddChild(_swap);
        row.AddChild(MenuWidgets.Button(UiText.L("Dort entfernen"), () => Resolve(KeyBindingMap.Resolution.Clear), minWidth: 160));
        row.AddChild(MenuWidgets.Button(MenuText.T("translateDialogButtonCancel", "Abbrechen"), ClosePrompt, minWidth: 130));
        return _prompt;
    }

    // ------------------------------------------------------------------ capture

    private void BeginCapture(string id, int slot)
    {
        ClosePrompt();
        _capture = (id, slot);
        _pendingModifier = Key.None;
        RefreshAll();
        _status.Text = UiText.F("{0}: Taste drücken …  (Esc: abbrechen)", Map.Def(id).Name);
        _status.AddThemeColorOverride("font_color", _accent);
    }

    private void EndCapture()
    {
        if (_capture == null)
            return;
        _capture = null;
        _pendingModifier = Key.None;
        RefreshAll();
    }

    public override void _Input(InputEvent @event)
    {
        if (!IsVisibleInTree() || RunFlags.IgnoreInput)
            return;
        if (OnInput(@event))
            GetViewport().SetInputAsHandled(); // nothing else sees keys while capturing (GUI focus, game, menus)
    }

    /// <summary>Key capture, Esc handling; true when the event is consumed.</summary>
    private bool OnInput(InputEvent @event)
    {
        if (_capture is { } capture)
        {
            switch (@event)
            {
                case InputEventKey key:
                    if (key.Echo)
                        return true;
                    var physical = InputBindings.PhysicalOf(key);
                    if (key.Pressed)
                    {
                        if (physical == Key.Escape)
                        {
                            EndCapture();
                            Status(UiText.L("Abgebrochen."), MenuStyle.TextDim);
                            return true;
                        }

                        if (KeyChord.IsModifier(physical))
                        {
                            _pendingModifier = physical; // Shift alone (fast scrolling) is taken on release
                            return true;
                        }

                        _pendingModifier = Key.None;
                        Commit(capture.Id, capture.Slot, new KeyChord(physical, InputBindings.ModsOf(key)));
                    }
                    else if (physical == _pendingModifier && physical != Key.None)
                    {
                        _pendingModifier = Key.None;
                        if (Map.Def(capture.Id).Flags.HasFlag(KeyActionFlags.ModifierKey))
                            Commit(capture.Id, capture.Slot, new KeyChord(physical));
                        else
                            Status(UiText.L("Strg, Shift und Alt nur zusammen mit einer anderen Taste."), MenuStyle.Warn);
                    }

                    return true;
                case InputEventMouseButton { Pressed: true }:
                    EndCapture(); // the click goes on (a click on another field starts capturing that one)
                    _status.Text = "";
                    return false;
            }

            return false;
        }

        if (@event is not InputEventKey { Pressed: true, Echo: false } esc || esc.PhysicalKeycode != Key.Escape)
            return false;
        if (_prompt.Visible)
            ClosePrompt();
        else
            Close();
        return true;
    }

    private void Commit(string id, int slot, KeyChord chord)
    {
        var def = Map.Def(id);
        chord = KeyBindingMap.Normalize(def, chord);
        EndCapture();
        if (KeyBindingMap.IsReserved(chord.Key))
        {
            Status(UiText.F("{0} ist fest belegt.", InputBindings.KeyLabel(chord.Key)), MenuStyle.Warn);
            return;
        }

        if (!KeyBindingMap.IsAllowed(def, chord))
        {
            Status(UiText.L("Diese Taste ist hier nicht belegbar."), MenuStyle.Warn);
            return;
        }

        if (Map.Get(id, slot) == chord)
        {
            Status(UiText.F("{0}: unverändert ({1}).", def.Name, InputBindings.ChordLabel(chord)), MenuStyle.TextDim);
            return;
        }

        var conflicts = Map.FindConflicts(id, chord);
        if (conflicts.Count == 0)
        {
            Map.Set(id, slot, chord);
            Apply($"{def.Name}: {InputBindings.ChordLabel(chord)}");
            return;
        }

        _pending = (id, slot, chord);
        var others = string.Join(", ", conflicts.Select(c => UiText.F("„{0}“", c.Action.Name)).Distinct());
        var previous = Map.Get(id, slot);
        _promptText.Text = UiText.F("„{0}“ ist schon belegt: {1}. Für „{2}“ übernehmen?", InputBindings.ChordLabel(chord), others, def.Name);
        _swap.Visible = !previous.IsEmpty;
        _swap.TooltipText = previous.IsEmpty ? "" : UiText.F("{0} bekommt „{1}“.", others, InputBindings.ChordLabel(previous));
        _prompt.Visible = true;
        Status(UiText.L("Doppelte Belegung – bitte wählen."), MenuStyle.Warn);
        RefreshAll();
    }

    private void Resolve(KeyBindingMap.Resolution resolution)
    {
        if (_pending is not { } pending)
        {
            ClosePrompt();
            return;
        }

        var previous = Map.Get(pending.Id, pending.Slot);
        Map.Assign(pending.Id, pending.Slot, pending.Chord, resolution);
        _pending = null;
        _prompt.Visible = false;
        var name = Map.Def(pending.Id).Name;
        Apply(resolution == KeyBindingMap.Resolution.Swap && !previous.IsEmpty
            ? UiText.F("{0}: {1} (getauscht gegen {2})", name, InputBindings.ChordLabel(pending.Chord), InputBindings.ChordLabel(previous))
            : $"{name}: {InputBindings.ChordLabel(pending.Chord)}");
    }

    private void ClosePrompt()
    {
        _pending = null;
        if (_prompt.Visible)
        {
            _prompt.Visible = false;
            Status("", MenuStyle.TextDim);
        }

        RefreshAll();
    }

    private void ClearSlot(string id, int slot)
    {
        EndCapture();
        ClosePrompt();
        if (Map.Get(id, slot).IsEmpty)
            return;
        Map.Clear(id, slot);
        Apply(UiText.F("{0}: Feld {1} entfernt", Map.Def(id).Name, slot + 1));
    }

    private void ResetAll()
    {
        EndCapture();
        ClosePrompt();
        Map.ResetAll();
        Apply(UiText.L("Alle Tasten auf Standard zurückgesetzt."));
    }

    private void Close()
    {
        EndCapture();
        GameSettings.Save(); // no-op under --no-save
        OnBack?.Invoke();
    }

    /// <summary>A binding changed: live map (InputMap, HUD labels, help) and this page.</summary>
    private void Apply(string message)
    {
        InputBindings.NotifyChanged();
        Status(message, MenuStyle.Good);
        RefreshAll();
    }

    private void Status(string text, Color color)
    {
        _status.Text = text;
        _status.AddThemeColorOverride("font_color", color);
    }

    // ------------------------------------------------------------------ display

    private static string DefaultLabels(KeyActionDef def)
    {
        var labels = new[] { def.Primary, def.Secondary }.Where(c => !c.IsEmpty).Select(InputBindings.ChordLabel).ToList();
        return labels.Count == 0 ? UiText.L("keine") : string.Join(" / ", labels);
    }

    private void RefreshAll()
    {
        foreach (var ((id, slot), button) in _slots)
        {
            var chord = Map.Get(id, slot);
            var capturing = _capture is { } c && c.Id == id && c.Slot == slot;
            KeyChord? pendingChord = _pending is { } p && p.Id == id && p.Slot == slot ? p.Chord : null;
            var pending = pendingChord != null;
            List<KeyConflict> conflicts = chord.IsEmpty ? [] : Map.FindConflicts(id, chord);
            button.Text = capturing ? UiText.L("Taste drücken …") : pendingChord is { } shown ? InputBindings.ChordLabel(shown) + " ?" : chord.IsEmpty ? "—" : InputBindings.ChordLabel(chord);
            var color = capturing || pending ? _accent.Lightened(0.3f) : chord.IsEmpty ? MenuStyle.TextFaint : conflicts.Count > 0 ? MenuStyle.Bad : MenuStyle.Text;
            foreach (var state in new[] { "font_color", "font_hover_color", "font_focus_color", "font_pressed_color", "font_hover_pressed_color" })
                button.AddThemeColorOverride(state, color);
            if (capturing || pending)
                button.AddThemeStyleboxOverride("normal", MenuStyle.Box(_accent.Darkened(0.6f) with { A = 0.95f }, _accent, 1, 3, 9));
            else
                button.RemoveThemeStyleboxOverride("normal");
            button.TooltipText = capturing ? UiText.L("Taste drücken (mit Strg/Shift/Alt möglich) · Esc: abbrechen")
                : conflicts.Count > 0 ? UiText.F("Doppelt belegt mit {0}", string.Join(", ", conflicts.Select(x => UiText.F("„{0}“", x.Action.Name)).Distinct()))
                : UiText.L("Klicken und neue Taste drücken · Rechtsklick: entfernen");
        }

        foreach (var (id, reset) in _resets)
            reset.Disabled = Map.IsDefault(id);
    }

    private void RunDemo(string demo)
    {
        var colon = demo.IndexOf(':');
        var kind = colon < 0 ? demo : demo[..colon];
        var arg = colon < 0 ? "" : demo[(colon + 1)..];
        switch (kind)
        {
            case "capture" when Map.Find(arg) != null:
                BeginCapture(arg, 0);
                break;
            case "conflict":
                var eq = arg.IndexOf('=');
                if (eq > 0 && Map.Find(arg[..eq]) != null && KeyChord.TryParse(arg[(eq + 1)..], out var chord))
                    Commit(arg[..eq], 0, chord);
                break;
            case "press":
            {
                // Like a player: capture on slot 1, then the key events (modifiers down, key down/up, modifiers up)
                // through the same handler as real input; "swap"/"clear" after a second '=' answer the conflict prompt.
                var parts = arg.Split('=');
                if (parts.Length < 2 || Map.Find(parts[0]) == null || !KeyChord.TryParse(parts[1], out var pressed) || pressed.IsEmpty)
                    break;
                BeginCapture(parts[0], 0);
                var mods = new List<Key>();
                if (pressed.Mods.HasFlag(KeyMods.Ctrl))
                    mods.Add(Key.Ctrl);
                if (pressed.Mods.HasFlag(KeyMods.Shift))
                    mods.Add(Key.Shift);
                if (pressed.Mods.HasFlag(KeyMods.Alt))
                    mods.Add(Key.Alt);
                InputEventKey Event(Key key, bool down) => new()
                {
                    PhysicalKeycode = key, Keycode = key, Pressed = down, CtrlPressed = pressed.Mods.HasFlag(KeyMods.Ctrl),
                    ShiftPressed = pressed.Mods.HasFlag(KeyMods.Shift), AltPressed = pressed.Mods.HasFlag(KeyMods.Alt),
                };
                foreach (var mod in mods)
                    OnInput(Event(mod, true));
                if (!pressed.IsModifierKey)
                {
                    OnInput(Event(pressed.Key, true));
                    OnInput(Event(pressed.Key, false));
                }

                foreach (var mod in mods)
                    OnInput(Event(mod, false));
                if (pressed.IsModifierKey)
                {
                    OnInput(Event(pressed.Key, true));
                    OnInput(Event(pressed.Key, false));
                }

                if (parts.Length > 2 && _prompt.Visible)
                    Resolve(parts[2] == "swap" ? KeyBindingMap.Resolution.Swap : KeyBindingMap.Resolution.Clear);
                GD.Print($"KEYS DEMO {parts[0]} = {InputBindings.Labels(parts[0])}; prompt {(_prompt.Visible ? "open" : "closed")}; status '{_status.Text}'");
                break;
            }
        }
    }
}
