using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Mission.Campaigns;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Godot;

namespace Earth2150.Campaigns;

/// <summary>
/// The original's "Basis / Einsatzgebiet" switch on the interface (<c>translateInterfaceBarNextLand</c>): two tabs under
/// the HUD's Earth, the world shown highlighted, an arrow button between them, and below them the alerts of the world
/// that is not shown (a click switches to it). Placed under the globe (<c>Hud/Globe</c>) each frame. Between missions
/// (the base on its own) "Einsatzgebiet" is disabled and "Einsatzgebiet wählen" opens the globe, as the original's
/// rotating Earth did once the campaign let the player choose.
/// </summary>
public partial class WorldSwitchBar : VBoxContainer
{
    private const double AlertSeconds = 14;

    /// <summary>Real time between two refreshes of the transport section.</summary>
    public const double RefreshSeconds = 0.25;

    public required CampaignWorlds Worlds { get; init; }

    private Button _mission = null!, _base = null!, _arrow = null!, _choose = null!;
    private Button _alert = null!;
    private Label _flights = null!, _info = null!;
    private Button _action = null!, _secondary = null!, _launch = null!;
    private Func<Command?>? _actionCommand, _secondaryCommand, _launchCommand;
    /// <summary>The selection of the world the commands above were made for.</summary>
    private SelectionController? _commandsFor;
    private (int World, int Unit) _launchFor;
    private double _nextRefresh;
    private double _alertUntil;
    private bool _alertToBase;
    private Vector3? _alertAt;
    private int _alertLayer;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        AddThemeConstantOverride("separation", HudStyle.Px(4));
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", HudStyle.Px(2));
        AddChild(row);
        _mission = Tab(UiText.L("Einsatzgebiet"), toBase: false);
        _arrow = new Button { Text = "⇄", FocusMode = FocusModeEnum.None, CustomMinimumSize = HudStyle.Px(28, 26) };
        _arrow.AddThemeFontSizeOverride("font_size", HudStyle.Px(15));
        _arrow.Pressed += () => Worlds.Switch();
        _base = Tab(UiText.L("Hauptbasis"), toBase: true);
        row.AddChild(_mission);
        row.AddChild(_arrow);
        row.AddChild(_base);

        // Between missions: the campaign's mission choice on the globe (the original: "click the rotating globe").
        _choose = new Button { Name = "ChooseMission", Visible = false, FocusMode = FocusModeEnum.None, ClipText = true };
        _choose.AddThemeFontSizeOverride("font_size", HudStyle.Px(12));
        _choose.AddThemeColorOverride("font_color", HudStyle.Credits);
        _choose.Pressed += () => GetParent()?.GetNodeOrNull<HudGlobe>("Globe")?.Open();
        AddChild(_choose);

        // Long alerts wrap (the whole text is also the tooltip) instead of being cut off at the bar's width.
        _alert = new Button
        {
            Visible = false, FocusMode = FocusModeEnum.None, Alignment = HorizontalAlignment.Left, ClipText = false,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _alert.AddThemeFontSizeOverride("font_size", HudStyle.Px(12));
        _alert.AddThemeColorOverride("font_color", HudStyle.Bad.Lightened(0.15f));
        _alert.AddThemeColorOverride("font_hover_color", HudStyle.Bad.Lightened(0.35f));
        _alert.AddThemeStyleboxOverride("normal", HudStyle.Box(HudStyle.PanelBg, HudStyle.Bad, 1, 4, HudStyle.Px(5)));
        _alert.AddThemeStyleboxOverride("hover", HudStyle.Box(HudStyle.InsetBg, HudStyle.Bad, 1, 4, HudStyle.Px(5)));
        _alert.Pressed += () =>
        {
            _alert.Visible = false;
            Worlds.SwitchTo(_alertToBase, _alertAt, _alertLayer);
        };
        AddChild(_alert);

        // Transport between the worlds: transporters in the air, and the order for what is selected.
        _flights = Small(HudStyle.TextDim);
        AddChild(_flights);
        _info = Small(HudStyle.Credits);
        AddChild(_info);
        var buttons = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        buttons.AddThemeConstantOverride("separation", HudStyle.Px(4));
        AddChild(buttons);
        _action = ActionButton(() => _actionCommand);
        _secondary = ActionButton(() => _secondaryCommand);
        buttons.AddChild(_action);
        buttons.AddChild(_secondary);
        // The landing zone's transporter: take off now ("Zur Mission" / "Zur Basis").
        _launch = ActionButton(() => _launchCommand);
        AddChild(_launch);
        Refresh();
        InputBindings.Changed += Refresh;
    }

    private static Label Small(Color color)
    {
        var label = new Label { Visible = false, MouseFilter = MouseFilterEnum.Ignore, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        label.AddThemeFontSizeOverride("font_size", HudStyle.Px(12));
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeConstantOverride("outline_size", HudStyle.Px(3));
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        return label;
    }

    private Button ActionButton(Func<Func<Command?>?> command)
    {
        var button = new Button { Visible = false, FocusMode = FocusModeEnum.None, SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipText = true };
        button.AddThemeFontSizeOverride("font_size", HudStyle.Px(12));
        button.Pressed += () =>
        {
            // Not between a switch to the other world and the next refresh: the command is still the world's before.
            if (Worlds.ShownSelection is { } selection && selection == _commandsFor && command()?.Invoke() is { } order)
                selection.IssueOrder(order);
            _nextRefresh = 0;
        };
        return button;
    }

    /// <summary>The flights' tooltip between missions: there is no mission area to fly to yet.</summary>
    private static string NoMissionYet => UiText.L("Zurzeit läuft kein Einsatz: Erst auf dem Globus ein Einsatzgebiet wählen, dann fliegt der Transporter dorthin.");

    /// <summary>The transport section: flights in the air, and the order for the selection (fly, space port or transport base credits).</summary>
    private void RefreshTransport()
    {
        if (!Worlds.HasMission)
            UpdateChoose();
        var link = Worlds.Link;
        var lines = new List<string>();
        foreach (var flight in link.Flights.Where(f => f.Owner == Worlds.LocalPlayer))
        {
            var to = flight.Destination == CampaignWorldLink.MissionWorldNumber ? UiText.L("Einsatzgebiet") : UiText.L("Hauptbasis");
            var left = HudStyle.Duration(Math.Max(flight.Arrives - link.Ticks, 0));
            var cargo = flight.Units.Count == 0 ? "" : UiText.P("{0} Einheit", "{0} Einheiten", flight.Units.Count);
            if (flight.CreditsOnBoard > 0)
                cargo += (cargo.Length > 0 ? " + " : "") + $"{HudStyle.Number(flight.CreditsOnBoard)} CR";
            lines.Add(flight.Credits > 0 ? UiText.F("⬆ {0} CR → Raumhafen · {1}", HudStyle.Number(flight.Credits), left)
                : !flight.Airborne ? UiText.F("✈ {0} → {1} · wird beladen", cargo, to)
                : $"✈ {cargo} → {to} · {left}");
        }

        _flights.Text = string.Join('\n', lines);
        _flights.Visible = lines.Count > 0;

        _actionCommand = _secondaryCommand = _launchCommand = null;
        _launchCalls = false;
        _commandsFor = Worlds.ShownSelection;
        // Godot ends the press on a button that is hidden, even for a moment, so each branch shows or hides a button once. The
        // commands are cleared before: hiding sends the button a release (Viewport::_drop_mouse_focus), which can fire Pressed.
        string? info = null;
        var world = Worlds.ShownWorld;
        var player = Worlds.LocalPlayer;
        var selected = _commandsFor?.SelectedIds.Select(world.Find).OfType<Unit>().Where(u => u.IsAlive && u.Owner == player).OrderBy(u => u.Id).ToList() ?? [];
        var mobile = selected.Where(u => !u.IsStructure).Select(u => u.Id).ToList();
        var structure = selected.FirstOrDefault(u => u.IsStructure && !u.UnderConstruction);
        // The original model: the transporter, the landing zone's call and boarding (WorldSwitchBar.Transporter.cs).
        if (link.Routes != null && RefreshTransporter(world, player, selected, structure, out var original))
        {
            _info.Text = original ?? "";
            _info.Visible = original != null;
            return;
        }

        HideTransporterButtons();
        if (mobile.Count > 0)
        {
            var toBase = !Worlds.BaseShown;
            var other = Worlds.OtherWorldNumber;
            var here = world.HasLandingZone(player);
            var there = link.World(other)?.HasLandingZone(player) == true;
            var units = UiText.P("{0} Einheit", "{0} Einheiten", mobile.Count);
            Show(_action, toBase ? UiText.F("✈ {0} zur Hauptbasis", units) : UiText.F("✈ {0} zum Einsatzgebiet", units),
                !Worlds.HasMission ? NoMissionYet :
                !here ? UiText.L("Hier gibt es keine Landezone: erst eine bauen („Landezone“).") :
                !there ? (toBase ? UiText.L("In der Hauptbasis gibt es keine Landezone.") : UiText.L("Im Einsatzgebiet gibt es keine Landezone.")) :
                UiText.F("Die Einheiten fahren zur Landezone und fliegen mit dem Transporter ({0} pro Flug, {1}).", CampaignWorldLink.TransporterCapacity,
                    HudStyle.Duration(link.FlightTicks)),
                here && there);
            var ids = mobile;
            _actionCommand = () => new TravelCommand(player, ids, other);
            _secondary.Visible = false;
        }
        else if (structure?.Stats.Structure?.Role == StructureRole.SpacePort)
        {
            var port = world.SpacePortOf(player);
            info = UiText.P("Raumhafen: {0} CR im Lager · {1}{2} CR im Orbit ({3} Start)", "Raumhafen: {0} CR im Lager · {1}{2} CR im Orbit ({3} Starts)",
                port?.Launches ?? 0, HudStyle.Number((int)(port?.Store ?? 0)),
                HudStyle.Number((int)link.MoneySentToOrbit), Worlds.EvacuationTarget > 0 ? $" / {HudStyle.Number(Worlds.EvacuationTarget)}" : "", port?.Launches ?? 0);
            var id = structure.Id;
            Show(_action, Menu.MenuText.T("translateCommandGetMoneyToSpaceStation", "5000 ein"), UiText.L("5000 Credits für den Raumhafen einholen (sie fliegen mit dem nächsten Start in den Orbit)."),
                world.Player(player).Money >= 5000);
            Show(_secondary, Menu.MenuText.T("translateCommandPutMoneyFromSpaceStation", "5000 aus"), UiText.L("5000 Credits vom Raumhafen auszahlen."), (port?.Store ?? 0) >= 5000);
            _actionCommand = () => new SpacePortCreditsCommand(player, id, 5000);
            _secondaryCommand = () => new SpacePortCreditsCommand(player, id, -5000);
        }
        else if (structure?.Stats.Structure?.Role == StructureRole.LandingZone)
        {
            info = TransporterText.ZoneInfo(link, world, Worlds.ShownWorldNumber, player);
            var id = structure.Id;
            var onBoard = world.TransporterCredits(player);
            var other = Worlds.OtherWorldNumber;
            var there = link.World(other)?.HasLandingZone(player) == true;
            var loading = link.Flights.Any(f => f.Owner == player && f.Source == Worlds.ShownWorldNumber && f.Credits == 0 && !f.Airborne);
            Show(_action, TransporterText.Lan("translateCommandGetMoneyToTransporter", "5000 ein"),
                UiText.F("{0}: an Bord des Transporters; sie fliegen mit ihm in die andere Welt.",
                    TransporterText.Lan("translateCommandGetMoneyToTransporterDescription", "5000 Credits speichern")),
                world.Player(player).Money >= 5000);
            Show(_secondary, TransporterText.Lan("translateCommandPutMoneyFromTransporter", "5000 aus"),
                UiText.F("{0} (vom Transporter).", TransporterText.Lan("translateCommandPutMoneyFromTransporterDescription", "5000 Credits auszahlen")), onBoard >= 5000);
            _actionCommand = () => new TransporterCreditsCommand(player, id, 5000);
            _secondaryCommand = () => new TransporterCreditsCommand(player, id, -5000);
            var toBase = !Worlds.BaseShown;
            ShowLaunch(id, "✈ " + (toBase ? TransporterText.Lan("translateCommandMoveToBase", "Zur Basis") : TransporterText.Lan("translateCommandMoveToMission", "Zur Mission")),
                !Worlds.HasMission ? NoMissionYet :
                !there ? (toBase ? UiText.L("In der Hauptbasis gibt es keine Landezone.") : UiText.L("Im Einsatzgebiet gibt es keine Landezone.")) :
                onBoard > 0 || loading ? UiText.F("Der Transporter startet sofort mit allem, was an Bord ist ({0} Flug).", HudStyle.Duration(link.FlightTicks)) :
                UiText.L("Nichts an Bord: erst Einheiten einsteigen lassen oder Credits einladen („5000 ein“)."),
                there && (onBoard > 0 || loading));
            _launchCommand = () => new LaunchTransporterCommand(player, id, other);
        }
        else if (structure?.Stats.Structure is { ShipsResources: true } && world.ShipsResources)
        {
            info = UiText.F("Transportbasis: {0} / {1} CR für den nächsten Transporter", HudStyle.Number(world.ShipStore(structure.Id)),
                HudStyle.Number(structure.Stats.Structure.ShipmentSize > 0 ? structure.Stats.Structure.ShipmentSize : SimWorld.DefaultShipmentSize));
            var id = structure.Id;
            Show(_action, Menu.MenuText.T("translateCommandGetMoneyToResourceTransportBase", "2000 ein"), UiText.L("2000 Credits mit einem Transporter zur Hauptbasis schicken."), world.Player(player).Money >= 2000);
            _actionCommand = () => new ShipCreditsCommand(player, id, 2000);
            _secondary.Visible = false;
        }
        else
        {
            _action.Visible = _secondary.Visible = false;
        }

        // Only the landing zone offers it here.
        if (_launchCommand == null)
            _launch.Visible = false;
        _info.Text = info ?? "";
        _info.Visible = info != null;
    }

    private static void Show(Button button, string text, string tooltip, bool enabled)
    {
        button.Text = text;
        button.TooltipText = tooltip;
        button.Disabled = !enabled;
        button.Visible = true;
    }

    /// <summary>
    /// Shows the launch button for a transporter or landing zone of the world shown. A press held while the button changes to
    /// another one, or to the other world, ends without an order: the release would give one the player did not press for.
    /// </summary>
    private void ShowLaunch(int unit, string text, string tooltip, bool enabled)
    {
        var launchFor = (Worlds.ShownWorldNumber, unit);
        if (_launchFor != launchFor)
            _launch.Disabled = true; // Godot ends the press on a disabled button
        _launchFor = launchFor;
        Show(_launch, text, tooltip, enabled);
    }

    public override void _ExitTree() => InputBindings.Changed -= Refresh;

    private Button Tab(string text, bool toBase)
    {
        var tab = new Button { Text = text, FocusMode = FocusModeEnum.None, ToggleMode = false, CustomMinimumSize = HudStyle.Px(84, 26) };
        tab.AddThemeFontSizeOverride("font_size", HudStyle.Px(12));
        tab.Pressed += () =>
        {
            if (Worlds.BaseShown != toBase)
                Worlds.SwitchTo(toBase);
        };
        return tab;
    }

    /// <summary>Highlights the world shown and refreshes the tooltips (key bindings may have changed).</summary>
    public void Refresh()
    {
        if (_mission == null)
            return;
        _nextRefresh = 0; // another world may be shown: its transport section in the next frame
        var key = InputBindings.Label(KeyActions.SwitchWorld);
        var keyText = key.Length > 0 ? $" ({key})" : "";
        Style(_base, Worlds.BaseShown, UiText.F("Hauptbasis: {0}", Worlds.BaseName));
        if (!Worlds.HasMission)
        {
            // Between missions: no mission area yet; the globe chooses one.
            var none = UiText.L("Einsatzgebiet: Zurzeit läuft kein Einsatz.\nEin Einsatzgebiet wird auf dem Globus gewählt (Klick auf die Erde oder „Einsatzgebiet wählen“).");
            Style(_mission, false, "");
            _mission.Disabled = _arrow.Disabled = true;
            _mission.TooltipText = _arrow.TooltipText = none;
            _mission.AddThemeStyleboxOverride("disabled", HudStyle.Box(HudStyle.PanelBg with { A = HudStyle.PanelBg.A * 0.6f }, HudStyle.Line, 1, 4, HudStyle.Px(4)));
            _mission.AddThemeColorOverride("font_disabled_color", HudStyle.TextFaint);
            _arrow.AddThemeColorOverride("font_disabled_color", HudStyle.TextFaint);
            UpdateChoose();
            return;
        }

        _mission.Disabled = _arrow.Disabled = false;
        _choose.Visible = false;
        Style(_mission, !Worlds.BaseShown, UiText.F("Einsatzgebiet: {0}", Worlds.MissionName));
        _arrow.TooltipText = UiText.F("Basis / Einsatzgebiet{0}\nJede Welt läuft weiter, während die andere gezeigt wird.", keyText);
    }

    /// <summary>Between missions: "Einsatzgebiet wählen" while the campaign lets the player choose (it opens the globe).</summary>
    private void UpdateChoose()
    {
        var count = Worlds.CanStartMission ? Worlds.Home?.Runtime?.State.AvailableMissions.Count() ?? 0 : 0;
        _choose.Visible = count > 0;
        if (count == 0)
            return;
        _choose.Text = "◉ " + Menu.MenuText.T("translateChooseMission", "Einsatzgebiet wählen");
        _choose.TooltipText = UiText.P("{0} Einsatzgebiet verfügbar: Der Globus zeigt, wo. Die Hauptbasis läuft während des Einsatzes weiter.",
            "{0} Einsatzgebiete verfügbar: Der Globus zeigt, wo. Die Hauptbasis läuft während des Einsatzes weiter.", count);
    }

    private void Style(Button tab, bool active, string tooltip)
    {
        var accent = HudStyle.Accent;
        tab.AddThemeStyleboxOverride("normal", HudStyle.Box(active ? HudStyle.InsetBg : HudStyle.PanelBg, active ? accent : HudStyle.Line, 1, 4, HudStyle.Px(4), active ? 2 : 0));
        tab.AddThemeStyleboxOverride("hover", HudStyle.Box(HudStyle.InsetBg, accent, 1, 4, HudStyle.Px(4), active ? 2 : 0));
        tab.AddThemeColorOverride("font_color", active ? HudStyle.Text : HudStyle.TextDim);
        tab.TooltipText = active ? UiText.F("{0}\n(wird gezeigt)", tooltip) : UiText.F("{0}\nKlick: dorthin wechseln", tooltip);
    }

    /// <summary>An alert of the world not shown: stays for a while; a click switches there (and looks at <paramref name="at"/> on <paramref name="layer"/>).</summary>
    public void ShowAlert(string text, bool toBase, Vector3? at, int layer = SimWorld.SurfaceLayer)
    {
        _alert.Text = $"⚠ {text}  ›";
        var key = InputBindings.Label(KeyActions.SwitchWorld);
        var how = key.Length > 0
            ? toBase ? UiText.F("Klick: zur Hauptbasis wechseln (oder {0})", key) : UiText.F("Klick: zum Einsatzgebiet wechseln (oder {0})", key)
            : toBase ? UiText.L("Klick: zur Hauptbasis wechseln") : UiText.L("Klick: zum Einsatzgebiet wechseln");
        _alert.TooltipText = $"{text}\n{how}";
        _alertToBase = toBase;
        _alertAt = at;
        _alertLayer = layer;
        _alert.Visible = true;
        _alertUntil = Time.GetTicksMsec() / 1000.0 + AlertSeconds;
    }

    /// <summary>Drops an alert about the world that is shown now.</summary>
    public void ClearAlert(bool aboutBase)
    {
        if (_alert.Visible && _alertToBase == aboutBase)
            _alert.Visible = false;
    }

    public override void _Process(double delta)
    {
        if (_alert.Visible && Time.GetTicksMsec() / 1000.0 > _alertUntil)
            _alert.Visible = false;
        var now = Time.GetTicksMsec() / 1000.0;
        if (now >= _nextRefresh)
        {
            _nextRefresh = now + RefreshSeconds;
            RefreshTransport();
        }

        // Under the HUD's Earth, right-aligned with it.
        var width = HudStyle.Px(208);
        var margin = HudStyle.Px(14);
        var top = GetParent()?.GetNodeOrNull<Control>("Globe") is { } globe ? globe.GetGlobalRect().End.Y + HudStyle.Px(2) : HudStyle.Px(250);
        var viewport = GetViewportRect().Size;
        Position = new Vector2(viewport.X - margin - width, top);
        Size = new Vector2(width, Size.Y);
        if (_mission.CustomMinimumSize.X != (width - HudStyle.Px(32)) / 2f)
        {
            _mission.CustomMinimumSize = _base.CustomMinimumSize = new Vector2((width - HudStyle.Px(32)) / 2f, HudStyle.Px(26));
            _alert.CustomMinimumSize = new Vector2(width, HudStyle.Px(24));
        }
    }
}
