using Earth2150.Camera;
using Earth2150.Campaigns;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Mission;
using Earth2150.Simulation;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// "Nachrichten und Meldungen": the message history. A button in the top left corner, beside the level's name, and
/// the key <see cref="KeyActions.MessageHistory"/> open a panel with the last <see cref="MessageHistory.DefaultCapacity"/>
/// messages, newest first: messages from command (briefings and message boxes, whose whole text a click shows again),
/// the script's console lines, and the alerts and advisor notes (attack, loss, enemy sighted, unit or building ready,
/// research done, shortages) with their game time and, in a two-world campaign game, the world they came from. A click on
/// an entry with a place moves the camera there, switching worlds first when needed (as the alert under the world bar
/// does, but not the layer, which an entry does not keep: an event in the tunnels may show the surface above it). Esc or the
/// key close it; the button shows how many came since it was last open.
/// <para>Presentation only: nothing here reaches the simulation, so replays stay identical. The history goes into save
/// games (<see cref="Persistence.SaveGame.Messages"/>) and comes back when one is loaded.</para>
/// <para>Created by Main; the panel is on a canvas layer of its own above both worlds' HUDs (so the base world's HUD of a
/// campaign mission does not cover it). The button stands in the mission's HUD layer, under the command HUD, so that no
/// window has it on top (issue #226); that layer stays shown in the home base, and with it the button.
/// <see cref="Record"/> is called by the mission panel, the voices (advisor lines, sightings, calls for help), the command
/// HUD (buildings, research) and the campaign's alerts of the world not shown.</para>
/// </summary>
public partial class HudMessageLog : CanvasLayer
{
    /// <summary>Above the HUDs (2) and the network chat (3), below the replay bar (6), world map, debriefing and pause menu.</summary>
    public const int LayerIndex = 4;

    /// <summary>The button's node name in the mission's HUD layer; the top bar moves it down where it needs its place (<see cref="ResourceBar"/>).</summary>
    public static readonly NodePath ButtonName = "MessagesButton";

    private static readonly NodePath MissionHudPath = "Hud", LevelNamePath = "LevelName";

    public static HudMessageLog? Current { get; private set; }

    public required RtsCamera Camera { get; init; }

    public MessageHistory History { get; } = new();

    /// <summary>Whether the panel is open.</summary>
    public bool IsOpen => _panel is { Visible: true };

    /// <summary>The HUD button that opens the panel (QA).</summary>
    public PanelTabButton? OpenButton => _button;

    private Control? _root;
    private PanelTabButton? _button;
    private PanelContainer? _panel;
    private ScrollContainer _scroll = null!;
    private VBoxContainer _rows = null!;
    private Label _count = null!;
    private readonly HashSet<long> _expanded = [];
    private int _shownVersion = -1;
    private int _buttonVersion = -1;
    private (Vector2 Viewport, float Scale, Color Accent, string Language, int Keys) _builtFor;

    public override void _EnterTree()
    {
        Layer = LayerIndex;
        Current = this;
    }

    public override void _ExitTree()
    {
        if (Current == this)
            Current = null;
    }

    // ------------------------------------------------------------------ recording

    /// <summary>
    /// Adds an entry to the history of the game being played (dropped without one). <paramref name="world"/> is the world
    /// it happened in: it dates the entry by the HUD clock and, in a two-world campaign game, names the world.
    /// <paramref name="ticksAgo"/> dates it that many ticks back (messages shown again when a panel is set up).
    /// </summary>
    public static void Record(HistoryKind kind, string line, SimWorld? world, Vector3? at = null, HistoryTone tone = HistoryTone.Info,
        string? title = null, string? text = null, int ticksAgo = 0)
    {
        if (Current is not { } log || string.IsNullOrWhiteSpace(line))
            return;
        var ticks = world != null ? Math.Max(HudClock.GameTicks(world) - ticksAgo, 0) : -1;
        log.History.Add(new HistoryEntry(kind, ticks, line.Trim(), WorldOf(world), title, text, at, tone));
    }

    /// <summary>A message of a mission script as the mission panel shows it (<paramref name="scriptTime"/>: its script's time now).</summary>
    public static void RecordMission(MissionMessage message, SimWorld? world, int? scriptTime)
    {
        var console = message.Kind == MessageKind.Console;
        var line = console ? message.Text.Replace('\n', ' ').Trim() : MissionPanel.FirstContentLine(message);
        var ago = scriptTime is { } now ? Math.Max(now - message.Tick, 0) : 0;
        Record(console ? HistoryKind.Console : HistoryKind.Message, line, world, null, console ? HistoryTone.Credits : HistoryTone.Info,
            console ? null : message.Speaker, console ? null : message.Text.Trim('\n', ' '), ago);
    }

    /// <summary>The HUD colour as a tone of the history.</summary>
    public static HistoryTone ToneOf(Color color) =>
        color == HudStyle.Bad ? HistoryTone.Bad
        : color == HudStyle.Warn ? HistoryTone.Warn
        : color == HudStyle.Good ? HistoryTone.Good
        : color == HudStyle.Power ? HistoryTone.Power
        : color == HudStyle.Credits ? HistoryTone.Credits
        : HistoryTone.Info;

    private static HistoryWorld WorldOf(SimWorld? world) =>
        world == null || CampaignWorlds.Current is not { HasMission: true } worlds ? HistoryWorld.None
        : world == worlds.BaseWorld ? HistoryWorld.Base
        : world == worlds.MissionWorld ? HistoryWorld.Mission
        : HistoryWorld.None;

    /// <summary>Replaces the history with a saved one (a save game being loaded); false if there was none to read.</summary>
    public bool Restore(string? json)
    {
        if (!History.Restore(json))
            return false;
        _expanded.Clear();
        return true;
    }

    // ------------------------------------------------------------------ opening and closing

    public void Toggle()
    {
        if (IsOpen)
            Close();
        else
            Open();
    }

    public void Open()
    {
        if (_panel == null)
            return;
        _panel.Visible = true;
        History.MarkRead();
        _shownVersion = -1;
        _scroll.ScrollVertical = 0; // the newest on top
    }

    public void Close()
    {
        if (_panel != null)
            _panel.Visible = false;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunFlags.IgnoreInput || @event is not InputEventKey { Pressed: true, Echo: false } key || !InputBindings.Is(KeyActions.MessageHistory, key))
            return;
        Toggle();
        GetViewport().SetInputAsHandled();
    }

    /// <summary>Esc closes the open panel before anything else (the pause menu comes with the next Esc).</summary>
    public override void _Input(InputEvent @event)
    {
        if (!IsOpen || RunFlags.IgnoreInput)
            return;
        if (@event is InputEventKey { Pressed: true, Echo: false, PhysicalKeycode: Key.Escape } || @event.IsActionPressed("ui_cancel"))
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }

    // ------------------------------------------------------------------ frame

    public override void _Process(double delta)
    {
        var viewport = GetViewport().GetVisibleRect().Size;
        var now = (viewport, HudStyle.Scale, HudStyle.Accent, UiText.Language, InputBindings.Map.Version);
        if (_root == null || now != _builtFor)
        {
            _builtFor = now;
            Build();
        }

        if (IsOpen && History.Unread > 0)
            History.MarkRead();
        if (_buttonVersion != History.Version)
            RefreshButton();
        if (IsOpen && _shownVersion != History.Version)
            RefreshRows();
        Layout(viewport);
    }

    // ------------------------------------------------------------------ widgets

    /// <summary>(Re)creates the button and the panel for the current HUD scale, language and keys.</summary>
    private void Build()
    {
        var open = IsOpen;
        _root?.QueueFree();
        _root = new Control { Name = "Root", MouseFilter = Control.MouseFilterEnum.Ignore, Theme = HudStyle.CreateTheme() };
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);
        BuildButton(_root);

        // It keeps the wheel over itself: Godot passes scroll events through stopping controls unless told not to.
        _panel = new PanelContainer { Name = "MessagesPanel", Visible = open, MouseFilter = Control.MouseFilterEnum.Stop, MouseForcePassScrollEvents = false };
        // Fully opaque: it lies over the mission's message lines (which also give way while it is open, MissionPanel).
        _panel.AddThemeStyleboxOverride("panel", HudStyle.Box(HudStyle.PanelBg with { A = 1f }, HudStyle.Accent with { A = 0.5f }, 1, 5, 8, topAccent: 2));
        _root.AddChild(_panel);
        var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", HudStyle.Px(6));
        _panel.AddChild(column);

        var header = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        header.AddThemeConstantOverride("separation", HudStyle.Px(8));
        column.AddChild(header);
        var title = HudStyle.Label(UiText.L("Nachrichten und Meldungen"), 16, HudStyle.Text, HudStyle.Medium);
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        title.VerticalAlignment = VerticalAlignment.Center;
        header.AddChild(title);
        _count = HudStyle.Label("", 12.5f, HudStyle.TextDim);
        _count.VerticalAlignment = VerticalAlignment.Center;
        header.AddChild(_count);
        var close = new Button { Text = "✕", FocusMode = Control.FocusModeEnum.None, CustomMinimumSize = HudStyle.Px(28, 26) };
        close.AddThemeFontSizeOverride("font_size", HudStyle.Px(13));
        var key = InputBindings.Label(KeyActions.MessageHistory);
        close.TooltipText = $"{UiText.L("Schließen")} (Esc{(key.Length > 0 ? $" / {key}" : "")})";
        close.Pressed += Close;
        header.AddChild(close);

        _scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            FocusMode = Control.FocusModeEnum.None, MouseFilter = Control.MouseFilterEnum.Pass,
        };
        _scroll.GetVScrollBar().FocusMode = Control.FocusModeEnum.None;
        column.AddChild(_scroll);
        _rows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore };
        _rows.AddThemeConstantOverride("separation", HudStyle.Px(3));
        _scroll.AddChild(_rows);

        _shownVersion = _buttonVersion = -1;
    }

    /// <summary>
    /// The button, in the mission's HUD layer under the command HUD. It takes its corner here, with the level's name beside
    /// it, so that both stand right without a top bar too (a level that did not load); the bar of the world shown lowers them.
    /// </summary>
    private void BuildButton(Control root)
    {
        if (_button is { } old && IsInstanceValid(old))
        {
            old.GetParent()?.RemoveChild(old); // at once: the new one takes its name
            old.QueueFree();
        }

        _button = new PanelTabButton
        {
            Name = ButtonName.ToString(), Glyph = static (ci, r, c) => HudIcons.Draw(ci, "message", r, c), Theme = HudStyle.CreateTheme(),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        _button.Pressed += Toggle;
        var layer = GetParent()?.GetNodeOrNull(MissionHudPath);
        (layer ?? root).AddChild(_button);
        GameHud.KeepAbove(_button);
        _button.Size = _button.GetCombinedMinimumSize();
        _button.Position = new Vector2(HudWindowLayout.Margin, HudCornerLayout.ButtonTop(Mathf.Ceil(HudStyle.TopEdge), _button.Size.Y));
        if (layer?.GetNodeOrNull<Label>(LevelNamePath) is { } name)
            name.Position = name.Position with { X = HudCornerLayout.NameLeft(HudStyle.Scale) };
    }

    /// <summary>
    /// The panel opens downwards from the button, below the top bar and its line, and ends above the lists. As tall as its
    /// entries, at most 560 px (at 1080p); longer lists scroll. It may lie over everything else at the left.
    /// </summary>
    private void Layout(Vector2 viewport)
    {
        if (_button is not { } button)
            return;
        button.Active = IsOpen;
        if (_panel is not { Visible: true } panel)
            return;
        const float margin = HudWindowLayout.Margin;
        var width = Mathf.Min(HudStyle.Pxf(500), viewport.X - 2 * margin);
        var top = Mathf.Ceil(Mathf.Max(HudStyle.TopEdge, button.Position.Y + button.Size.Y + HudStyle.Pxf(6)));
        // Below the replay bar while one is shown (it stands in a layer above, top centre): its header and close button stay free.
        if (GetParent()?.GetNodeOrNull<Persistence.ReplayBar>(Persistence.ReplayBar.NodeName) is { } replay && replay.PanelRect is var bar && bar.Position.X < margin + width)
            top = Mathf.Max(top, Mathf.Ceil(bar.End.Y + HudStyle.Pxf(6)));
        var room = HudCornerLayout.ListsTop(viewport.Y, HudStyle.Scale) - HudStyle.Pxf(HudCornerLayout.GapUnits) - top;
        var most = Mathf.Max(Mathf.Min(HudStyle.Pxf(560), room), HudStyle.Pxf(100));
        var content = panel.GetCombinedMinimumSize().Y + _rows.GetCombinedMinimumSize().Y + HudStyle.Pxf(4);
        panel.Position = new Vector2(margin, top);
        panel.Size = new Vector2(width, Mathf.Clamp(content, HudStyle.Pxf(100), most));
    }

    private void RefreshButton()
    {
        if (_button is not { } button)
            return;
        _buttonVersion = History.Version;
        button.Count = IsOpen ? 0 : History.Unread;
        var key = InputBindings.Label(KeyActions.MessageHistory);
        var name = UiText.L("Nachrichten und Meldungen");
        button.TooltipText = $"{(key.Length > 0 ? $"{name} ({key})" : name)}\n" +
                              UiText.L("Die letzten Nachrichten und Meldungen, die neueste oben. Ein Klick auf einen Eintrag mit Ort führt die Kamera dorthin.");
    }

    private void RefreshRows()
    {
        _shownVersion = History.Version;
        foreach (var child in _rows.GetChildren())
        {
            _rows.RemoveChild(child);
            child.QueueFree();
        }

        var entries = History.NewestFirst;
        _count.Text = entries.Count > 0 ? $"{entries.Count} / {History.Capacity}" : "";
        if (entries.Count == 0)
        {
            var empty = HudStyle.Label(UiText.L("Noch keine Nachrichten oder Meldungen."), 14, HudStyle.TextDim);
            empty.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _rows.AddChild(empty);
            return;
        }

        foreach (var entry in entries)
            _rows.AddChild(Row(entry));
    }

    /// <summary>One entry: game time, world, line and what a click does; a message from command opens to its whole text.</summary>
    private Control Row(HistoryEntry entry)
    {
        var normal = HudStyle.Box(new Color(1, 1, 1, 0.035f), Colors.Transparent, 0, 3, 5);
        var hover = HudStyle.Box(HudStyle.InsetBg, HudStyle.Accent with { A = 0.6f }, 1, 3, 5);
        var row = new PanelContainer { Name = $"Entry{entry.Id}", MouseFilter = Control.MouseFilterEnum.Pass };
        row.SetMeta("entry", entry.Id);
        row.AddThemeStyleboxOverride("panel", normal);
        var expanded = entry.HasText && _expanded.Contains(entry.Id);
        var clickable = entry.HasLocation || entry.HasText;
        if (clickable)
        {
            row.MouseDefaultCursorShape = Control.CursorShape.PointingHand;
            row.MouseEntered += () => row.AddThemeStyleboxOverride("panel", hover);
            row.MouseExited += () => row.AddThemeStyleboxOverride("panel", normal);
            row.GuiInput += e =>
            {
                if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
                    return;
                row.AcceptEvent();
                Activate(entry);
            };
            row.TooltipText = TooltipOf(entry, expanded);
        }

        var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", HudStyle.Px(4));
        row.AddChild(column);
        var line = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        line.AddThemeConstantOverride("separation", HudStyle.Px(8));
        column.AddChild(line);

        var time = HudStyle.Label(entry.GameTicks >= 0 ? HudClock.Elapsed((int)(entry.GameTicks / SimWorld.TicksPerSecond)) : "", 12.5f, HudStyle.TextFaint);
        time.CustomMinimumSize = new Vector2(HudStyle.Pxf(46), 0);
        time.HorizontalAlignment = HorizontalAlignment.Right;
        line.AddChild(time);
        if (entry.World != HistoryWorld.None)
            line.AddChild(HudChip.Create(entry.World == HistoryWorld.Base ? UiText.L("Hauptbasis") : UiText.L("Einsatzgebiet"), HudStyle.Accent.Lightened(0.2f)));

        var text = HudStyle.Label(entry.Line, 14, ColorOf(entry), entry.Kind == HistoryKind.Message ? HudStyle.Medium : null);
        text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        text.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        line.AddChild(text);
        if (clickable)
            line.AddChild(HudStyle.Label(entry.HasLocation ? "⌖" : expanded ? "▾" : "▸", 14, HudStyle.TextDim));

        if (expanded)
        {
            var body = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            body.AddThemeStyleboxOverride("panel", HudStyle.Inset(8));
            column.AddChild(body);
            var lines = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            lines.AddThemeConstantOverride("separation", HudStyle.Px(4));
            body.AddChild(lines);
            if (entry.Title is { Length: > 0 } sender)
                lines.AddChild(HudStyle.Label(sender, 13, HudStyle.Power, HudStyle.Medium));
            var full = HudStyle.Label(entry.Text!, 13.5f, HudStyle.Text);
            full.Name = "FullText";
            full.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            lines.AddChild(full);
        }

        return row;
    }

    private static Color ColorOf(HistoryEntry entry) => entry.Kind switch
    {
        HistoryKind.Message => new Color(0.75f, 0.9f, 1f), // as the mission panel's message lines
        HistoryKind.Console => new Color(1f, 0.9f, 0.6f),
        _ => entry.Tone switch
        {
            HistoryTone.Bad => HudStyle.Bad.Lightened(0.15f),
            HistoryTone.Warn => HudStyle.Warn,
            HistoryTone.Good => HudStyle.Good,
            HistoryTone.Power => HudStyle.Power,
            HistoryTone.Credits => HudStyle.Credits,
            _ => HudStyle.Text,
        },
    };

    private static string TooltipOf(HistoryEntry entry, bool expanded)
    {
        if (!entry.HasLocation)
            return expanded ? UiText.L("Klick: Text einklappen") : UiText.L("Klick: ganzen Text zeigen");
        if (CampaignWorlds.Current is { HasMission: true } worlds && entry.World != HistoryWorld.None && (entry.World == HistoryWorld.Base) != worlds.BaseShown)
            return entry.World == HistoryWorld.Base ? UiText.L("Klick: zur Hauptbasis wechseln") : UiText.L("Klick: zum Einsatzgebiet wechseln");
        return UiText.L("Klick: Kamera dorthin");
    }

    /// <summary>A click on an entry: to its place (in its world), or its whole text open or closed.</summary>
    public void Activate(HistoryEntry entry)
    {
        if (entry.At is { } at)
        {
            // While a switch is under way the world shown is not the one the player is going to: the place goes to the switch.
            if (CampaignWorlds.Current is { HasMission: true } worlds && entry.World != HistoryWorld.None &&
                ((entry.World == HistoryWorld.Base) != worlds.BaseShown || worlds.Switching))
                worlds.SwitchTo(entry.World == HistoryWorld.Base, at);
            else
                Camera.LookAtPoint(at, instant: false);
            _shownVersion = -1; // the tooltips name the world shown
            return;
        }

        if (!entry.HasText)
            return;
        if (!_expanded.Remove(entry.Id))
            _expanded.Add(entry.Id);
        _shownVersion = -1;
    }
}
