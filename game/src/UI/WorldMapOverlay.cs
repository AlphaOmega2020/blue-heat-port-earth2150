using Earth2150.Core;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The world map opened from the HUD's Earth: the original's globe, big and draggable, with the campaign's missions
/// where its script placed them (the one being played highlighted), a list to turn the globe to each, and the home
/// bases. In the campaign's home base between missions it is the mission choice ("Mission starten" loads the mission next
/// to the running base); during a mission the choice is closed and it switches between the worlds. The game keeps
/// running behind it. Esc or "Schließen" closes it.
/// </summary>
public partial class WorldMapOverlay : CanvasLayer
{
    public required WorldMap Map { get; init; }

    private GlobeView _globe = null!;
    private Label _hover = null!;
    private Label _selection = null!;
    private Button _start = null!;
    private GlobeMarker? _selected;
    private bool _confirm;
    /// <summary>The selected marker is a world of the running campaign mission: the button switches there (true: the base).</summary>
    private bool? _switchTo;

    private Campaigns.CampaignWorlds? Worlds => GetTree().CurrentScene?.GetNodeOrNull<Campaigns.CampaignWorlds>("CampaignWorlds");

    public override void _Ready()
    {
        Layer = 50; // above the HUD, below the debriefing (55), pause menu (60) and cutscenes (90)

        var shade = new ColorRect { Color = new Color(0, 0, 0, 0.55f), MouseFilter = Control.MouseFilterEnum.Stop };
        shade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        shade.GuiInput += e =>
        {
            if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
                Close();
        };
        AddChild(shade);

        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", HudStyle.Box(HudStyle.PanelBg with { A = 0.96f }, HudStyle.FactionAccent(Map.Faction), 1, 6, HudStyle.Px(16), 3));
        panel.SetAnchorsPreset(Control.LayoutPreset.Center);
        panel.GrowHorizontal = panel.GrowVertical = Control.GrowDirection.Both;
        AddChild(panel);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", HudStyle.Px(18));
        panel.AddChild(row);

        // The globe, with a line under it naming the place under the pointer.
        var left = new VBoxContainer();
        left.AddThemeConstantOverride("separation", HudStyle.Px(6));
        row.AddChild(left);
        _globe = new GlobeView
        {
            Name = "Globe", Chapter = Map.Chapter, Draggable = true, SpinSpeed = 0.012f, CameraDistance = 2.0f,
            CustomMinimumSize = HudStyle.Px(540, 540), MouseDefaultCursorShape = Control.CursorShape.Drag,
        };
        _globe.HoverChanged += m => _hover.Text = m?.Label ?? UiText.L("Ziehen dreht den Globus");
        _globe.MarkerClicked += Select;
        left.AddChild(_globe);
        _hover = Text(UiText.L("Ziehen dreht den Globus"), 14, HudStyle.TextDim);
        _hover.HorizontalAlignment = HorizontalAlignment.Center;
        left.AddChild(_hover);

        row.AddChild(BuildInfo());

        _globe.SetMarkers(Map.Markers);
        if (Map.Here is { } here)
            _globe.Face(here.Longitude, here.Latitude, instant: true);
        else
            _globe.Face(20, 25, instant: true);
    }

    private Control BuildInfo()
    {
        var info = new VBoxContainer { CustomMinimumSize = new Vector2(HudStyle.Px(380), 0) };
        info.AddThemeConstantOverride("separation", HudStyle.Px(8));
        info.AddChild(Text(UiText.L("WELTKARTE"), 13, HudStyle.FactionAccent(Map.Faction)));
        info.AddChild(Text(Map.IsCampaign ? UiText.F("Kapitel {0}", Map.Chapter) : UiText.L("Erde, 2150"), 24, HudStyle.Text));

        if (Map.Here is { } here)
        {
            // In the home base between missions the place is the base itself ("Hauptbasis …").
            var atBase = Menu.LevelCatalog.Find(here.Id)?.IsBase == true;
            info.AddChild(Text(atBase ? WorldMap.NameOf(here.Id) : UiText.F("Einsatzgebiet: {0}", WorldMap.NameOf(here.Id)), 15, HudStyle.Text));
            info.AddChild(Text(WorldMap.Coordinates(here.Longitude, here.Latitude), 13, HudStyle.TextDim));
        }
        else
        {
            var note = Text(UiText.L("Skirmish-Karten haben keinen Ort auf dem Globus. Die drei Hauptbasen sind auf der Erde markiert."), 14, HudStyle.TextDim);
            note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            info.AddChild(note);
        }

        if (Map.Markers.Count > 0)
        {
            info.AddChild(Legend());
            var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, HudStyle.Px(300)), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
            var list = new VBoxContainer();
            list.AddThemeConstantOverride("separation", HudStyle.Px(2));
            scroll.AddChild(list);
            foreach (var marker in Map.Markers.OrderByDescending(m => m.Highlight).ThenBy(m => m.Id, StringComparer.Ordinal))
            {
                var entry = new Button { Text = $"●  {marker.Label}", Alignment = HorizontalAlignment.Left, Flat = true, FocusMode = Control.FocusModeEnum.None };
                entry.AddThemeColorOverride("font_color", marker.Color);
                entry.AddThemeColorOverride("font_hover_color", marker.Color.Lightened(0.3f));
                entry.AddThemeFontSizeOverride("font_size", HudStyle.Px(13));
                entry.Pressed += () => Select(marker);
                list.AddChild(entry);
            }

            info.AddChild(scroll);

            // The chosen mission: start it from here (the original's globe was the campaign's mission choice).
            if (Worlds is { HasMission: false, CanStartMission: true })
            {
                var choose = Text(UiText.L("Ein verfügbares Einsatzgebiet anklicken, dann „Mission starten“: Der Einsatz beginnt, die Hauptbasis läuft daneben weiter."), 13, HudStyle.TextDim);
                choose.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                info.AddChild(choose);
            }

            _selection = Text(UiText.L("Klick auf eine Mission wählt sie aus."), 14, HudStyle.TextDim);
            _selection.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            info.AddChild(_selection);
            _start = new Button { Text = UiText.L("Mission starten"), Visible = false, CustomMinimumSize = HudStyle.Px(260, 38) };
            _start.Pressed += StartSelected;
            info.AddChild(_start);
        }

        // A campaign mission with its home base running alongside: switch between the two worlds from here too. Between
        // missions there is no mission area to switch to yet.
        if (GetTree().CurrentScene?.GetNodeOrNull<Campaigns.CampaignWorlds>("CampaignWorlds") is { HasMission: false })
        {
            info.AddChild(new Button
            {
                Name = "SwitchWorld", Text = UiText.L("Zum Einsatzgebiet"), Disabled = true, CustomMinimumSize = HudStyle.Px(260, 36),
                TooltipText = UiText.L("Kein Einsatz läuft: Ein Einsatzgebiet wird auf dem Globus gewählt (Klick auf die Erde)."),
            });
        }
        else if (GetTree().CurrentScene?.GetNodeOrNull<Campaigns.CampaignWorlds>("CampaignWorlds") is { } worlds)
        {
            var key = Controls.InputBindings.Label(Controls.KeyActions.SwitchWorld);
            var toBase = !worlds.BaseShown;
            var go = new Button
            {
                Name = "SwitchWorld", Text = toBase ? UiText.F("Zur Hauptbasis ({0})", worlds.BaseName) : UiText.F("Zum Einsatzgebiet ({0})", worlds.MissionName),
                TooltipText = key.Length > 0 ? UiText.F("Basis / Einsatzgebiet (Taste {0}): Beide Welten laufen weiter.", key)
                    : UiText.L("Basis / Einsatzgebiet: Beide Welten laufen weiter."),
                CustomMinimumSize = HudStyle.Px(260, 36),
            };
            go.Pressed += () =>
            {
                worlds.SwitchTo(toBase);
                Close();
            };
            info.AddChild(go);
        }
        else
        {
            var hint = Text(UiText.L("Hauptbasis und Einsatzgebiet laufen in Kampagnenmissionen nebeneinander; gewechselt wird hier, mit der Leiste unter der Erde oder per Taste."), 12, HudStyle.TextFaint);
            hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            info.AddChild(hint);
        }

        info.AddChild(new Control { SizeFlagsVertical = Control.SizeFlags.ExpandFill });
        var close = new Button { Text = Menu.MenuText.T("translateDialogButtonClose", "Schließen"), CustomMinimumSize = HudStyle.Px(160, 36), SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd };
        close.Pressed += Close;
        info.AddChild(close);
        return info;
    }

    private Control Legend()
    {
        var legend = new HFlowContainer();
        legend.AddThemeConstantOverride("h_separation", HudStyle.Px(12));
        foreach (var (color, text) in new[]
                 {
                     (HudStyle.FactionAccent(Map.Faction).Lightened(0.25f), UiText.L("hier")), (WorldMap.Available, UiText.L("verfügbar")),
                     (WorldMap.Completed, UiText.L("erfüllt")), (WorldMap.Failed, UiText.L("gescheitert")), (WorldMap.Upcoming, UiText.L("später")),
                     (WorldMap.Base, UiText.L("Hauptbasis")),
                 })
            legend.AddChild(Text($"● {text}", 12, color));
        return legend;
    }

    private void Select(GlobeMarker marker)
    {
        _globe.Face(marker.Longitude, marker.Latitude);
        if (_start == null)
            return;
        _selected = marker;
        _confirm = false;
        _selection.Text = $"{marker.Label}\n{WorldMap.Coordinates(marker.Longitude, marker.Latitude)}";
        _selection.AddThemeColorOverride("font_color", marker.Color);
        _start.Visible = marker.Available;
        _start.Disabled = false;
        _start.TooltipText = "";
        _start.Text = UiText.L("Mission starten");
        _switchTo = null;
        if (Worlds is { HasMission: false } home)
        {
            // The home base between missions: an available mission starts next to it (the base marker is "here").
            _start.Disabled = !home.CanStartMission;
            return;
        }

        if (Worlds is { } worlds && (marker.Highlight || marker.Id.Equals(worlds.BaseLevelId, StringComparison.OrdinalIgnoreCase)))
        {
            // The mission area or the home base of the running mission: both worlds run, the button shows the other one.
            _switchTo = !marker.Highlight;
            _start.Visible = worlds.BaseShown != _switchTo;
            _start.Text = _switchTo == true ? UiText.L("Zur Hauptbasis") : UiText.L("Zum Einsatzgebiet");
        }
        else if (Worlds != null && marker.Available)
        {
            // As in the original, the mission choice is closed while a mission runs: the next one is chosen in the base.
            var closed = UiText.L("Während eines Einsatzes wird kein weiteres Einsatzgebiet gewählt: erst diesen beenden, dann in der Hauptbasis wählen.");
            _start.Disabled = true;
            _start.TooltipText = closed;
            _selection.Text += "\n" + closed;
        }
    }

    /// <summary>
    /// Starts the chosen mission. In the campaign's home base it loads next to the running base. Elsewhere a game is
    /// running behind the map, so the first click asks to confirm: it is left without a result (the campaign keeps the
    /// state from before it, as on quitting).
    /// </summary>
    private void StartSelected()
    {
        if (_switchTo is { } toBase && Worlds is { } worlds)
        {
            worlds.SwitchTo(toBase);
            Close();
            return;
        }

        if (_selected is not { Available: true } marker)
            return;
        if (Worlds is { HasMission: false })
        {
            if (WorldMap.StartMission(this, Map.Faction, marker))
                Close();
            return;
        }

        if (!_confirm)
        {
            _confirm = true;
            _start.Text = UiText.L("Laufendes Spiel verlassen und starten?");
            return;
        }

        if (WorldMap.StartMission(this, Map.Faction, marker))
            Close();
    }

    public override void _Input(InputEvent @event)
    {
        if (RunFlags.IgnoreInput)
            return;
        if (@event is InputEventKey { Pressed: true, Echo: false, PhysicalKeycode: Key.Escape } || @event.IsActionPressed("ui_cancel"))
        {
            GetViewport().SetInputAsHandled();
            Close();
        }
    }

    private void Close() => QueueFree();

    private static Label Text(string text, int size, Color color)
    {
        var label = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", HudStyle.Px(size));
        label.AddThemeColorOverride("font_color", color);
        return label;
    }
}
