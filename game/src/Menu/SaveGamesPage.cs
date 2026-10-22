using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Persistence;
using Godot;

namespace Earth2150.Menu;

/// <summary>
/// Saves and replays (see <see cref="SaveStore"/>), as a menu page:
/// <list type="bullet">
/// <item><see cref="SaveGamesMode.Load"/> "Spiel laden": the saves, newest first (name, map, faction, game time, date); load or delete.</item>
/// <item><see cref="SaveGamesMode.Replays"/> "Wiederholungen": the recorded games; watch or delete.</item>
/// <item><see cref="SaveGamesMode.Save"/> "Spiel speichern" (pause menu): a name, or an existing save to overwrite.</item>
/// </list>
/// Loading and watching go through <see cref="GameSession.Load"/> (the level is rebuilt and fast-forwarded).
/// </summary>
public enum SaveGamesMode
{
    Load,
    Replays,
    Save,
}

public partial class SaveGamesPage : Control
{
    public SaveGamesMode Mode { get; set; } = SaveGamesMode.Load;
    public Action? OnBack { get; set; }
    /// <summary>Called after a successful save (the pause menu closes).</summary>
    public Action? OnSaved { get; set; }

    private static readonly Color Accent = MenuStyle.Neutral;
    private readonly List<(ListRow Row, SaveGame Save)> _rows = [];
    private VBoxContainer _list = null!;
    private Label _status = null!;
    private LineEdit? _name;
    private Button? _primary;
    private Button? _delete;
    private SaveGame? _selected;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        var (kicker, title) = Mode switch
        {
            SaveGamesMode.Replays => (UiText.L("Aufgezeichnete Spiele"), UiText.L("Wiederholungen")),
            SaveGamesMode.Save => (GameSession.Current?.LevelName ?? "", UiText.L("Spiel speichern")),
            _ => (UiText.L("Gespeicherte Spiele"), MenuText.T("translateGameMenuLoadGame", "Spiel laden")),
        };
        var frame = PageFrame.Build(this, kicker, title, Accent);

        if (Mode == SaveGamesMode.Save)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", MenuStyle.Px(12));
            _name = new LineEdit
            {
                PlaceholderText = UiText.L("Name des Spielstands"), SizeFlagsHorizontal = SizeFlags.ExpandFill, MaxLength = 60,
                Text = $"{GameSession.Current?.LevelName} {DateTime.Now:dd.MM. HH-mm}".Trim(),
            };
            _name.TextSubmitted += _ => SaveNow();
            row.AddChild(_name);
            frame.Body.AddChild(row);
            frame.Body.AddChild(MenuWidgets.Text(UiText.F("Einen bestehenden Spielstand wählen, um ihn zu überschreiben. " +
                                                 "{0} speichert schnell, " +
                                                 "{1} lädt die Schnellspeicherung.", Controls.InputBindings.Labels(Controls.KeyActions.QuickSave), Controls.InputBindings.Labels(Controls.KeyActions.QuickLoad)), 13,
                MenuStyle.TextFaint));
        }

        frame.Body.AddChild(Header());
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        frame.Body.AddChild(scroll);
        _list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _list.AddThemeConstantOverride("separation", MenuStyle.Px(2));
        scroll.AddChild(_list);
        _status = MenuWidgets.Text("", 14, MenuStyle.TextDim);
        _status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        frame.Body.AddChild(_status);

        frame.Footer.AddChild(MenuWidgets.Button(MenuText.T("translateGameMenuBack", "Zurück"), () => OnBack?.Invoke(), minWidth: 140));
        frame.Footer.AddChild(MenuWidgets.Expander());
        _delete = MenuWidgets.Button(MenuText.T("translateContructorButtonDelete", "Löschen"), DeleteSelected, MenuStyle.Bad, minWidth: 140);
        frame.Footer.AddChild(_delete);
        _primary = Mode switch
        {
            SaveGamesMode.Save => MenuWidgets.Button(MenuText.T("translateMenuSave", "Speichern"), SaveNow, Accent, primary: true, minWidth: 180),
            SaveGamesMode.Replays => MenuWidgets.Button(UiText.L("Ansehen"), StartSelected, Accent, primary: true, minWidth: 180),
            _ => MenuWidgets.Button(MenuText.T("translateMenuLoad", "Laden"), StartSelected, Accent, primary: true, minWidth: 180),
        };
        frame.Footer.AddChild(_primary);
        Refresh();
        (_name ?? (Control?)_rows.FirstOrDefault().Row ?? _primary)?.CallDeferred(Control.MethodName.GrabFocus);
    }

    private static Control Header()
    {
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", MenuStyle.Px(12));
        header.AddChild(new Control { CustomMinimumSize = new Vector2(MenuStyle.Px(16 + 22), 0) });
        foreach (var (text, width) in Columns)
        {
            var label = MenuWidgets.Text(UiText.L(text), 12, MenuStyle.TextFaint);
            label.CustomMinimumSize = new Vector2(MenuStyle.Px(width), 0);
            if (width == 0)
                label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            header.AddChild(label);
        }

        return header;
    }

    /// <summary>Name (fills), map, game time, saved at.</summary>
    private static readonly (string Text, float Width)[] Columns =
        [(UiText.N("NAME"), 0), (UiText.N("KARTE"), 260), (UiText.N("SPIELZEIT"), 110), (UiText.N("DATUM"), 170)];

    private void Refresh()
    {
        foreach (var child in _list.GetChildren())
            child.QueueFree();
        _rows.Clear();
        _selected = null;
        var saves = SaveStore.List(replays: Mode == SaveGamesMode.Replays);
        foreach (var save in saves)
        {
            var row = new ListRow { Accent = Accent };
            row.Content.AddChild(FactionIcon(save.Faction));
            var name = save.Kind == SaveGame.KindQuickSave ? UiText.L("Schnellspeicherung") : save.Name;
            if (save.Result != null)
                name += $"  ·  {UiText.L(save.Result)}"; // German source text (GameSession.WriteReplay)
            var cells = new[]
            {
                (name, Columns[0].Width, MenuStyle.Text), (LevelCatalog.Find(save.Launch.LevelId)?.Name ?? save.LevelName, Columns[1].Width, MenuStyle.TextDim),
                (SaveGame.FormatTime(save.Ticks), Columns[2].Width, MenuStyle.TextDim),
                (save.Created == DateTime.MinValue ? "" : save.Created.ToLocalTime().ToString(UiText.L("dd.MM.yyyy HH:mm"), System.Globalization.CultureInfo.InvariantCulture), Columns[3].Width,
                    MenuStyle.TextDim),
            };
            foreach (var (text, width, color) in cells)
            {
                var label = MenuWidgets.Text(text, 16, color);
                label.VerticalAlignment = VerticalAlignment.Center;
                label.ClipText = true;
                label.MouseFilter = MouseFilterEnum.Ignore;
                label.CustomMinimumSize = new Vector2(MenuStyle.Px(width), 0);
                label.SizeFlagsVertical = SizeFlags.ShrinkCenter;
                if (width == 0)
                    label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                row.Content.AddChild(label);
            }

            var captured = save;
            row.Pressed += () => Select(captured);
            row.GuiInput += e =>
            {
                if (e is InputEventMouseButton { DoubleClick: true, ButtonIndex: MouseButton.Left })
                {
                    if (Mode == SaveGamesMode.Save)
                        SaveNow();
                    else
                        StartSelected();
                }
            };
            _list.AddChild(row);
            _rows.Add((row, save));
        }

        if (saves.Count == 0)
        {
            _list.AddChild(MenuWidgets.Text(Mode == SaveGamesMode.Replays
                ? UiText.L("Noch keine Wiederholungen. Jedes Spiel wird am Ende automatisch aufgezeichnet.")
                : UiText.F("Noch keine Spielstände. Im Spiel speichert Esc → „Spiel speichern“ oder {0}.", Controls.InputBindings.Labels(Controls.KeyActions.QuickSave)), 15,
                    MenuStyle.TextFaint));
        }

        var folder = Mode == SaveGamesMode.Replays ? SaveStore.ReplayDirectory : SaveStore.SaveDirectory;
        SetStatus(SaveStore.IsWritable ? UiText.F("Ordner: {0}", folder) : UiText.L("Speichern ist in diesem Lauf abgeschaltet (--no-save)."), MenuStyle.TextFaint);
        if (Mode == SaveGamesMode.Save && GameSession.Current?.CanSave != true)
            SetStatus(UiText.L("Jetzt kann nicht gespeichert werden (Wiederholung oder Ladevorgang)."), MenuStyle.Warn);
        UpdateButtons();
    }

    private static Control FactionIcon(string faction)
    {
        var size = MenuStyle.Px(22);
        var icon = new TextureRect
        {
            CustomMinimumSize = new Vector2(size, size), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore,
        };
        if (Enum.TryParse<ParFaction>(faction, ignoreCase: true, out var f) && f != ParFaction.Neutral)
            icon.Texture = MenuIcons.Faction(f, size);
        return icon;
    }

    private void Select(SaveGame save)
    {
        _selected = save;
        foreach (var (row, s) in _rows)
            row.SetPressedNoSignal(ReferenceEquals(s, save));
        foreach (var (row, _) in _rows)
            row.ApplyStyle();
        if (Mode == SaveGamesMode.Save && _name != null && save.Kind != SaveGame.KindQuickSave)
            _name.Text = save.Name;
        var details = UiText.P("{0} ({1})  ·  Spielzeit {2}  ·  {3} Befehl", "{0} ({1})  ·  Spielzeit {2}  ·  {3} Befehle", save.Log.Entries.Count, save.LevelName, save.Launch.LevelId, SaveGame.FormatTime(save.Ticks), save.Log.Entries.Count);
        if (save.Faction.Length > 0)
            details += $"  ·  {save.Faction}";
        if (save.Launch.Campaign is { Mission: { } mission } campaign)
            details += UiText.F("  ·  Kampagne {0}, Mission {1}", campaign.Faction, mission);
        if (save.Build != SaveGame.CurrentBuild)
            details += UiText.L("  ·  aus einer anderen Spielversion");
        SetStatus(details, MenuStyle.TextDim);
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        if (_delete != null)
            _delete.Disabled = _selected == null || !SaveStore.IsWritable;
        if (_primary != null)
            _primary.Disabled = Mode == SaveGamesMode.Save ? GameSession.Current?.CanSave != true || !SaveStore.IsWritable : _selected == null;
    }

    private void SetStatus(string text, Color color)
    {
        _status.Text = text;
        _status.AddThemeColorOverride("font_color", color);
    }

    private void StartSelected()
    {
        if (_selected == null)
            return;
        MenuSounds.Click();
        if (!GameSession.Load(GetTree(), _selected, watch: Mode == SaveGamesMode.Replays, out var problem))
            SetStatus(problem ?? UiText.L("Der Spielstand kann nicht geladen werden."), MenuStyle.Bad);
    }

    private void SaveNow()
    {
        if (Mode != SaveGamesMode.Save || GameSession.Current is not { CanSave: true } session)
            return;
        var name = _name?.Text.Trim() is { Length: > 0 } n ? n : UiText.L("Spielstand");
        var path = SaveStore.PathForName(name);
        if (session.Save(name, path) is { } written)
        {
            MenuSounds.Click();
            SetStatus(UiText.F("Gespeichert: {0}", written), MenuStyle.Good);
            session.Notify(UiText.F("Spiel gespeichert: {0}", name), MenuStyle.Good);
            OnSaved?.Invoke();
        }
        else
        {
            SetStatus(SaveStore.IsWritable ? UiText.L("Speichern fehlgeschlagen.") : UiText.L("Speichern ist abgeschaltet (--no-save)."), MenuStyle.Bad);
        }
    }

    private void DeleteSelected()
    {
        if (_selected?.Path is not { } path)
            return;
        MenuSounds.Click();
        if (SaveStore.Delete(path))
            Refresh();
    }
}
