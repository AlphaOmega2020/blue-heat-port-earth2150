using Earth2150.Audio;
using Earth2150.Campaigns;
using Earth2150.Core;
using Earth2150.Formats.Audio;
using Earth2150.Formats.Par;
using Earth2150.Formats.Text;
using Earth2150.Mission.Campaigns;
using Earth2150.UI;
using Godot;

namespace Earth2150.Menu;

/// <summary>
/// Campaign page: the three campaigns (ED "Projekt EXODUS", UCS "Project MARS", LC "Projekt KATHARSIS") as cards with
/// their progress; the campaign's missions by chapter with their state (erfüllt, gescheitert, verfügbar, später
/// freigeschaltet, gesperrt), map preview, goals and briefing; the campaign status (chapter, missions, mission time,
/// evacuation progress). The mission graph comes from the original campaign script (see <see cref="CampaignRuntime"/>),
/// the progress from <see cref="CampaignSession"/>.
/// <para>The page is the campaign's entry point, as the original's campaign selection: "Kampagne starten" (with a
/// difficulty; the campaign video first, when converted) or "Fortsetzen" loads the faction's home base, where the
/// campaign runs: the HUD's Earth there chooses each mission, which loads next to the running base, and after it the
/// player goes back to the base. The mission list is information. Other actions: play any level freely without campaign
/// state (tutorial, home base, any mission), start the campaign over. <c>--menu-autostart</c> presses the primary action
/// (a tutorial or other map is played freely); <c>--menu-campaign=UCS|ED|LC</c> shows that faction first.</para>
/// </summary>
public partial class CampaignPage : Control
{
    public Action? OnBack { get; set; }
    public Action<GameLaunch>? OnStart { get; set; }
    /// <summary>Level id to select on open (e.g. "!211"); its faction is chosen too.</summary>
    public string? Preselect { get; set; }

    private static ParFaction _lastFaction = ParFaction.ED;
    private static string? _lastMission;
    private static int _newDifficulty = 1;
    private static readonly Dictionary<ParFaction, CampaignState> Previews = new();

    private static readonly ParFaction[] Order = [ParFaction.ED, ParFaction.UCS, ParFaction.LC];
    private static readonly string[] Difficulties = [UiText.N("Leicht"), UiText.N("Mittel"), UiText.N("Schwer")];

    private enum RowKind { Tutorial, HomeBase, Mission, Extra }

    private sealed record Row(RowKind Kind, string LevelId, MapInfo? Map, CampaignMissionState? Mission);

    private ParFaction _faction;
    private CampaignState? _state;
    private Row? _selected;
    // The original's mission choice was a globe: it shows the campaign's missions where the script placed them.
    private static bool _showGlobe = true;
    private GlobeView? _globe;
    private Control _previewHost = null!;
    private Button _globeTab = null!, _mapTab = null!;
    private ScrollContainer _listScroll = null!;
    private readonly Dictionary<string, (Row Entry, ListRow Row)> _rows = new(StringComparer.OrdinalIgnoreCase);
    private bool _starting;
    private PageFrame _frame = null!;
    private readonly Dictionary<ParFaction, Button> _cards = new();
    private VBoxContainer _list = null!;
    private MapPreview _preview = null!;
    private Label _missionTitle = null!;
    private Label _missionMeta = null!;
    private Label _missionStatus = null!;
    private VBoxContainer _campaignBox = null!;
    private RichTextLabel _briefing = null!;
    private VBoxContainer _goals = null!;
    private Button _start = null!;
    private Button _free = null!;
    private Button _restart = null!;
    private OptionButton _difficulty = null!;
    private bool _confirmRestart;

    /// <summary>Faction whose campaign the page shows when it opens next.</summary>
    public static void ShowFaction(ParFaction faction) => _lastFaction = faction;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;

        if (OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--menu-campaign=", StringComparison.Ordinal)) is { } arg &&
            Enum.TryParse<ParFaction>(arg["--menu-campaign=".Length..], true, out var argFaction) && Order.Contains(argFaction))
            _lastFaction = argFaction;
        if (Preselect != null && LevelCatalog.Find(Preselect) is { CampaignFaction: { } f } pre)
        {
            _lastFaction = f;
            _lastMission = pre.Id;
        }

        _faction = _lastFaction;
        var accent = MenuStyle.FactionAccent(_faction);
        Theme = MenuStyle.CreateTheme(accent);
        _frame = PageFrame.Build(this, UiText.L("Einzelspieler"), UiText.L("Kampagne"), accent);

        var cards = new HBoxContainer();
        cards.AddThemeConstantOverride("separation", MenuStyle.Px(16));
        foreach (var faction in Order)
        {
            var card = BuildCard(faction);
            _cards[faction] = card;
            cards.AddChild(card);
        }

        _frame.Body.AddChild(cards);

        var split = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        split.AddThemeConstantOverride("separation", MenuStyle.Px(24));
        _frame.Body.AddChild(split);

        var listScroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(MenuStyle.Px(460), 0), SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        listScroll.AddThemeStyleboxOverride("panel", MenuStyle.Inset(6));
        _list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _list.AddThemeConstantOverride("separation", MenuStyle.Px(2));
        listScroll.AddChild(_list);
        split.AddChild(listScroll);
        _listScroll = listScroll;

        var detail = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        detail.AddThemeConstantOverride("separation", MenuStyle.Px(28));
        split.AddChild(detail);

        var left = new VBoxContainer();
        left.AddThemeConstantOverride("separation", MenuStyle.Px(8));
        // Globe or map preview, switched by two tabs.
        var tabs = new HBoxContainer();
        tabs.AddThemeConstantOverride("separation", MenuStyle.Px(6));
        var tabGroup = new ButtonGroup();
        _globeTab = new Button { Text = UiText.L("Globus"), ToggleMode = true, ButtonGroup = tabGroup, ButtonPressed = _showGlobe, FocusMode = FocusModeEnum.None, CustomMinimumSize = MenuStyle.Px(110, 30) };
        _mapTab = new Button { Text = MenuText.T("translateInterfaceBarMap", "Karte"), ToggleMode = true, ButtonGroup = tabGroup, ButtonPressed = !_showGlobe, FocusMode = FocusModeEnum.None, CustomMinimumSize = MenuStyle.Px(110, 30) };
        _globeTab.Pressed += () => ShowGlobe(true);
        _mapTab.Pressed += () => ShowGlobe(false);
        tabs.AddChild(_globeTab);
        tabs.AddChild(_mapTab);
        left.AddChild(tabs);

        _previewHost = new Control { CustomMinimumSize = MenuStyle.Px(360, 360) };
        _preview = new MapPreview { Accent = accent, Visible = !_showGlobe };
        _preview.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _previewHost.AddChild(_preview);
        left.AddChild(_previewHost);
        _missionTitle = MenuWidgets.Text("", 28, MenuStyle.Text, MenuStyle.Tracked(400, 1.5f));
        _missionTitle.CustomMinimumSize = new Vector2(MenuStyle.Px(360), 0);
        _missionTitle.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        left.AddChild(_missionTitle);
        _missionMeta = MenuWidgets.Text("", 14, MenuStyle.TextDim);
        left.AddChild(_missionMeta);
        _missionStatus = MenuWidgets.Text("", 14, accent, MenuStyle.Tracked(600, 2f));
        _missionStatus.CustomMinimumSize = new Vector2(MenuStyle.Px(360), 0);
        _missionStatus.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        left.AddChild(_missionStatus);
        left.AddChild(MenuWidgets.Spacer(6));
        _campaignBox = new VBoxContainer { CustomMinimumSize = new Vector2(MenuStyle.Px(360), 0) };
        _campaignBox.AddThemeConstantOverride("separation", MenuStyle.Px(5));
        left.AddChild(_campaignBox);
        detail.AddChild(left);

        var right = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        right.AddThemeConstantOverride("separation", MenuStyle.Px(10));
        right.AddChild(MenuWidgets.Section(MenuText.T("translateDialogGoals", "Ziele"), accent));
        _goals = new VBoxContainer();
        _goals.AddThemeConstantOverride("separation", MenuStyle.Px(4));
        right.AddChild(_goals);
        right.AddChild(MenuWidgets.Spacer(8));
        right.AddChild(MenuWidgets.Section(MenuText.T("translateDialogBriefings", "Einsatzbesprechung"), accent));
        _briefing = new RichTextLabel
        {
            SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ScrollActive = true, SelectionEnabled = false, FitContent = false, BbcodeEnabled = false,
            FocusMode = FocusModeEnum.None,
        };
        right.AddChild(_briefing);
        detail.AddChild(right);

        BuildFooter(accent);
        SelectFaction(_faction, initial: true);
    }

    private void BuildFooter(Color accent)
    {
        foreach (var child in _frame.Footer.GetChildren())
            child.QueueFree();
        _frame.Footer.AddChild(MenuWidgets.Button(MenuText.T("translateGameMenuBack", "Zurück"), () => OnBack?.Invoke(), minWidth: 160));
        _restart = MenuWidgets.Button(UiText.L("Neu beginnen"), RestartCampaign, minWidth: 200);
        _frame.Footer.AddChild(_restart);
        _difficulty = MenuWidgets.Options(Difficulties.Select(d => UiText.F("Schwierigkeit: {0}", UiText.L(d))), _newDifficulty, i =>
        {
            _newDifficulty = i;
            if (_state is { HasStarted: false })
                _state.Difficulty = i;
        });
        _frame.Footer.AddChild(_difficulty);
        _frame.Footer.AddChild(MenuWidgets.Expander());
        _free = MenuWidgets.Button(UiText.L("Freies Spiel"), () => StartFree(), minWidth: 190);
        _free.TooltipText = UiText.L("Die Karte ohne Kampagnenstand spielen (kein Fortschritt).");
        _frame.Footer.AddChild(_free);
        // The main button follows the selected row: the tutorial or another map is played freely, else the campaign.
        _start = MenuWidgets.Button(UiText.L("Kampagne starten"), StartNow, accent, primary: true, minWidth: 260);
        _frame.Footer.AddChild(_start);
    }

    private Button BuildCard(ParFaction faction)
    {
        var card = new Button { ToggleMode = true, FocusMode = FocusModeEnum.All, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, MenuStyle.Px(104)) };
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.SetAnchorsPreset(LayoutPreset.FullRect);
        row.OffsetLeft = MenuStyle.Px(18);
        row.OffsetRight = -MenuStyle.Px(18);
        row.AddThemeConstantOverride("separation", MenuStyle.Px(18));
        card.AddChild(row);

        var logo = new TextureRect
        {
            Texture = MenuStyle.FactionLogo(faction), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = MenuStyle.Px(76, 76),
            SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore, Name = "Logo",
        };
        row.AddChild(logo);

        var text = new VBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
        text.AddThemeConstantOverride("separation", MenuStyle.Px(2));
        var accent = MenuStyle.FactionAccent(faction);
        text.AddChild(MenuWidgets.Text(MenuStyle.FactionLong(faction).ToUpperInvariant(), 12, accent, MenuStyle.Tracked(600, 2.5f)));
        text.AddChild(MenuWidgets.Text(MenuStyle.CampaignName(faction), 26, MenuStyle.Text, MenuStyle.Tracked(400, 1f)));
        var progress = MenuWidgets.Text(CardProgress(faction), 13, MenuStyle.TextDim);
        progress.Name = "Progress";
        text.AddChild(progress);
        foreach (var child in text.GetChildren())
            ((Control)child).MouseFilter = MouseFilterEnum.Ignore;
        row.AddChild(text);

        // The faction's own video, as the original showed in its campaign selection. The button takes its own clicks,
        // so watching doesn't also switch the selected campaign.
        row.AddChild(MenuWidgets.Expander());
        var video = MenuWidgets.Button(UiText.L("▶  Video"), () => MenuVideos.Play(this, [MenuVideos.FactionVideo(faction)]), accent, minWidth: 116);
        video.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        video.FocusMode = FocusModeEnum.None;
        video.TooltipText = UiText.F("Das Kampagnenvideo von {0} ansehen", MenuStyle.FactionLong(faction));
        row.AddChild(video);

        card.Pressed += () =>
        {
            MenuSounds.Faction = faction.ToString();
            MenuSounds.Click();
            SelectFaction(faction);
        };
        return card;
    }

    private static string CardProgress(ParFaction faction)
    {
        var state = StateOf(faction);
        if (state == null)
            return UiText.P("{0} Mission", "{0} Missionen", LevelCatalog.Campaign(faction).Count(m => m.MissionNumber != null));
        var total = state.Missions.Count(m => !m.IsBase);
        var done = state.Missions.Count(m => !m.IsBase && m.State == CampaignMissionResult.Accomplished);
        if (state.HasEnded)
            return state.Ending == CampaignEnding.Won ? UiText.P("Abgeschlossen  ·  {0}/{1} Mission", "Abgeschlossen  ·  {0}/{1} Missionen", total, done, total)
            : UiText.P("Gescheitert  ·  {0}/{1} Mission", "Gescheitert  ·  {0}/{1} Missionen", total, done, total);
        return state.HasStarted ? UiText.P("{0}/{1} Mission erfüllt  ·  Kapitel {2}", "{0}/{1} Missionen erfüllt  ·  Kapitel {2}", total, done, total, state.CurrentChapter)
            : UiText.P("{0} Mission  ·  Neue Kampagne", "{0} Missionen  ·  Neue Kampagne", total);
    }

    /// <summary>The faction's committed campaign, else a fresh preview (cached); null if the campaign cannot be run.</summary>
    private static CampaignState? StateOf(ParFaction faction)
    {
        if (Core.GameAssets.Files == null)
            return null;
        try
        {
            if (CampaignSession.Get(faction) is { } committed)
                return committed;
            if (!Previews.TryGetValue(faction, out var preview))
                Previews[faction] = preview = CampaignSession.Preview(faction, _newDifficulty);
            return preview;
        }
        catch (Exception e) when (e is FileNotFoundException or InvalidDataException or Scripting.ScriptFaultException)
        {
            GD.PushWarning($"Campaign {faction}: {e.Message}");
            return null;
        }
    }

    private void StyleCards()
    {
        foreach (var (faction, card) in _cards)
        {
            var accent = MenuStyle.FactionAccent(faction);
            var on = faction == _faction;
            card.SetPressedNoSignal(on);
            var normal = on
                ? MenuStyle.Box(accent.Darkened(0.72f) with { A = 0.7f }, accent, 1, 4, 0, topAccent: 3, accentColor: accent)
                : MenuStyle.Box(new Color(0.05f, 0.06f, 0.07f, 0.6f), MenuStyle.Line, 1, 4, 0);
            var hover = on ? normal : MenuStyle.Box(new Color(0.09f, 0.11f, 0.12f, 0.8f), accent with { A = 0.7f }, 1, 4, 0);
            card.AddThemeStyleboxOverride("normal", normal);
            card.AddThemeStyleboxOverride("hover", hover);
            card.AddThemeStyleboxOverride("pressed", normal);
            card.AddThemeStyleboxOverride("hover_pressed", normal);
            card.AddThemeStyleboxOverride("focus", MenuStyle.Box(new Color(0, 0, 0, 0), accent with { A = 0.5f }, 1, 4, 0));
            if (card.FindChild("Logo", true, false) is TextureRect logo)
                logo.Modulate = on ? Colors.White : new Color(0.75f, 0.75f, 0.75f, 0.75f);
            if (card.FindChild("Progress", true, false) is Label progress)
                progress.Text = CardProgress(faction);
        }
    }

    // ------------------------------------------------------------------------------------------- list

    private void SelectFaction(ParFaction faction, bool initial = false)
    {
        _faction = faction;
        _lastFaction = faction;
        _state = StateOf(faction);
        _confirmRestart = false;
        var accent = MenuStyle.FactionAccent(faction);
        if (!initial)
        {
            Theme = MenuStyle.CreateTheme(accent);
            _frame.SetAccent(accent);
            BuildFooter(accent);
            _preview.Accent = accent;
            _missionStatus.AddThemeColorOverride("font_color", accent);
        }

        StyleCards();
        if (Core.GameAssets.Files != null)
            MusicPlayer.Instance?.Play(faction.ToString(), MusicMood.Menu);

        foreach (var child in _list.GetChildren())
            child.QueueFree();
        _rows.Clear();

        var group = new ButtonGroup();
        var rows = new Dictionary<string, ListRow>(StringComparer.OrdinalIgnoreCase);
        var entries = Rows(faction).ToList();
        string? lastHeader = null;
        foreach (var (header, entry) in entries)
        {
            if (header != lastHeader)
            {
                lastHeader = header;
                if (header.Length > 0)
                    _list.AddChild(Header(header));
            }

            var row = BuildRow(entry, group, accent);
            _list.AddChild(row);
            rows[entry.LevelId] = row;
            _rows[entry.LevelId] = (entry, row);
        }

        RebuildGlobe();

        // Default: the remembered level, else the next available mission, else the first mission.
        var target = (_lastMission != null ? entries.Select(e => e.Entry).FirstOrDefault(e => string.Equals(e.LevelId, _lastMission, StringComparison.OrdinalIgnoreCase)) : null)
                     ?? entries.Select(e => e.Entry).FirstOrDefault(e => e.Mission != null && _state?.StatusOf(e.Mission) == CampaignMissionStatus.Available)
                     ?? entries.Select(e => e.Entry).FirstOrDefault(e => e.Kind == RowKind.Mission);
        if (target != null && rows.TryGetValue(target.LevelId, out var selected))
        {
            selected.SetPressedNoSignal(true);
            selected.ApplyStyle();
        }

        ShowRow(target);
    }

    /// <summary>Tutorial and home base, then the campaign's missions by chapter, opened base worlds, other levels.</summary>
    private IEnumerable<(string Header, Row Entry)> Rows(ParFaction faction)
    {
        var maps = LevelCatalog.Campaign(faction);
        foreach (var map in maps.Where(m => m.IsTutorial))
            yield return ("", new Row(RowKind.Tutorial, map.Id, map, null));
        var home = _state?.HomeBase?.Level;
        foreach (var map in maps.Where(m => m.IsBase && (home == null || string.Equals(m.Id, home, StringComparison.OrdinalIgnoreCase))))
            yield return ("", new Row(RowKind.HomeBase, map.Id, map, null));
        if (_state == null)
        {
            foreach (var map in maps.Where(m => m.MissionNumber != null))
                yield return (UiText.F("KAPITEL {0}", map.MissionNumber / 10 % 10), new Row(RowKind.Extra, map.Id, map, null));
            yield break;
        }

        var missions = _state.PlayableMissions.ToList();
        foreach (var mission in missions.Where(m => !m.IsBase).OrderBy(m => m.Chapter).ThenBy(m => m.Level, StringComparer.OrdinalIgnoreCase))
            yield return (UiText.F("KAPITEL {0}", mission.Chapter), new Row(RowKind.Mission, mission.Level, LevelCatalog.Find(mission.Level), mission));
        foreach (var mission in missions.Where(m => m.IsBase))
            yield return (UiText.L("FEINDLICHE HAUPTBASIS"), new Row(RowKind.Mission, mission.Level, LevelCatalog.Find(mission.Level), mission));
        var registered = _state.Missions.Select(m => m.Level).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var map in maps.Where(m => m.MissionNumber != null && !registered.Contains(m.Id)))
            yield return (UiText.L("WEITERE KARTEN"), new Row(RowKind.Extra, map.Id, map, null));
    }

    private static Control Header(string text)
    {
        var header = MenuWidgets.Text(text, 11, MenuStyle.TextFaint, MenuStyle.Tracked(600, 3f));
        header.CustomMinimumSize = new Vector2(0, MenuStyle.Px(30));
        header.VerticalAlignment = VerticalAlignment.Bottom;
        var pad = new MarginContainer();
        pad.AddThemeConstantOverride("margin_left", MenuStyle.Px(16));
        pad.AddChild(header);
        return pad;
    }

    private ListRow BuildRow(Row entry, ButtonGroup group, Color accent)
    {
        var row = new ListRow { ButtonGroup = group, Accent = accent };
        var status = entry.Mission is { } mission && _state != null ? _state.StatusOf(mission) : (CampaignMissionStatus?)null;
        var (glyph, glyphColor) = status switch
        {
            CampaignMissionStatus.Completed => ("✔", MenuStyle.Good),
            CampaignMissionStatus.Failed => ("✘", MenuStyle.Bad),
            CampaignMissionStatus.Available => ("▸", accent),
            CampaignMissionStatus.Upcoming => ("○", MenuStyle.TextDim),
            CampaignMissionStatus.Locked => ("·", MenuStyle.TextFaint),
            _ => ("", MenuStyle.TextFaint),
        };
        var mark = MenuWidgets.Text(glyph, 16, glyphColor, MenuStyle.Bold, HorizontalAlignment.Center);
        mark.CustomMinimumSize = new Vector2(MenuStyle.Px(18), 0);
        row.Content.AddChild(mark);
        var codeText = entry.Kind switch
        {
            RowKind.Tutorial => "TUT",
            RowKind.HomeBase => "HQ",
            _ when entry.Mission?.IsBase == true => "HB",
            _ => entry.Map?.Code ?? "",
        };
        var code = MenuWidgets.Text(codeText, 15, status == CampaignMissionStatus.Locked ? MenuStyle.TextFaint : accent, MenuStyle.Tracked(600, 1f));
        code.CustomMinimumSize = new Vector2(MenuStyle.Px(40), 0);
        row.Content.AddChild(code);
        var nameColor = status switch
        {
            CampaignMissionStatus.Locked => MenuStyle.TextFaint,
            CampaignMissionStatus.Completed or CampaignMissionStatus.Failed or CampaignMissionStatus.Upcoming => MenuStyle.TextDim,
            _ => MenuStyle.Text,
        };
        var name = MenuWidgets.Text(entry.Map?.Name ?? entry.LevelId, 17, nameColor, MenuStyle.Medium);
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        name.ClipText = true;
        row.Content.AddChild(name);
        var right = status switch
        {
            CampaignMissionStatus.Completed => UiText.L("erfüllt"),
            CampaignMissionStatus.Failed => UiText.L("gescheitert"),
            CampaignMissionStatus.Available => UiText.L("verfügbar"),
            CampaignMissionStatus.Upcoming => UiText.L("später"),
            CampaignMissionStatus.Locked => UiText.L("gesperrt"),
            _ => entry.Map is { } map ? $"{map.Width}×{map.Height}" : "",
        };
        row.Content.AddChild(MenuWidgets.Text(right, 12, status == CampaignMissionStatus.Available ? accent : MenuStyle.TextFaint));
        foreach (var child in row.Content.GetChildren())
            ((Control)child).MouseFilter = MouseFilterEnum.Ignore;
        row.Pressed += () =>
        {
            MenuSounds.Click();
            ShowRow(entry);
        };
        return row;
    }

    // ------------------------------------------------------------------------------------------- detail

    private void ShowRow(Row? entry)
    {
        _selected = entry;
        foreach (var child in _goals.GetChildren())
            child.QueueFree();
        UpdateCampaignBox();
        UpdateButtons();
        if (entry == null)
        {
            _missionTitle.Text = "";
            _missionMeta.Text = "";
            _missionStatus.Text = "";
            _briefing.Text = "";
            _preview.SetMap(null);
            return;
        }

        _lastMission = entry.LevelId;
        UpdateGlobe(entry);
        var map = entry.Map;
        // The original's per-faction titles are uneven ("Tutorial ED", "TUTORIAL", none for LC): the menu's own entry for all.
        _missionTitle.Text = entry.Kind == RowKind.Tutorial ? MenuText.T("translateGameMenuTutorial", "Tutorial") : map?.Name ?? entry.LevelId;
        var kind = entry.Kind switch
        {
            RowKind.Tutorial => MenuText.T("translateGameMenuTutorial", "Tutorial"),
            RowKind.HomeBase => UiText.L("Hauptbasis"),
            _ when entry.Mission?.IsBase == true => UiText.L("Feindliche Hauptbasis"),
            _ => map is { Code.Length: > 0 } ? UiText.F("Mission {0}", map.Code) : UiText.L("Mission"),
        };
        _missionMeta.Text = map != null ? UiText.P("{0}  ·  {1} × {2}  ·  {3} Partei", "{0}  ·  {1} × {2}  ·  {3} Parteien", map.StartPositions.Count, kind, map.Width, map.Height, map.StartPositions.Count) : kind;
        _missionStatus.Text = StatusText(entry);

        _preview.SetMap(map);
        var player = map?.CampaignPlayer;
        _preview.Markers = map == null ? [] : map.StartPositions.OrderBy(p => p == player).Select(p => new PreviewMarker(p.StartX, p.StartY,
            MenuStyle.FactionAccent((ParFaction)p.Race), p == player ? "★" : "", Highlight: p == player, Small: p != player)).ToList();

        if (entry.Kind == RowKind.HomeBase && _state?.HomeBase is { } home)
        {
            ShowHomeBase(home);
            return;
        }

        var goals = map?.Goals ?? [];
        if (goals.Count == 0)
        {
            var text = entry.Kind == RowKind.Tutorial ? UiText.L("Einführung in Steuerung, Bau und Kampf.")
                : entry.Mission?.IsBase == true ? UiText.L("Keine Missionsziele: Die feindliche Hauptbasis kann jederzeit wieder verlassen werden.")
                : UiText.L("Siehe Einsatzbesprechung.");
            _goals.AddChild(MenuWidgets.Text(text, 15, MenuStyle.TextDim));
        }

        foreach (var goal in goals)
            _goals.AddChild(GoalLine(LanguageFile.FormatPlaceholders(goal, UiText.L("Kommandant"), "…", "…", "…", "…"), null));

        var briefing = map?.Briefing ?? "";
        _briefing.Text = briefing.Length > 0
            ? LanguageFile.FormatPlaceholders(briefing, UiText.L("Kommandant"), "…", "…", "…", "…")
            : entry.Mission?.IsBase == true
                ? UiText.L("Die Hauptbasis des Gegners. Im Original brachten Transporter Einheiten aus der eigenen Basis hierher.")
                : UiText.L("Keine Einsatzbesprechung für diese Karte.");
        _briefing.ScrollToLine(0);
    }

    // ------------------------------------------------------------------------------------------- globe

    private void ShowGlobe(bool globe)
    {
        _showGlobe = globe;
        _preview.Visible = !globe;
        if (_globe != null)
            _globe.Visible = globe;
        MenuSounds.Click();
    }

    /// <summary>A globe of the campaign's current chapter (the original's seven Earth models) with its opened missions.</summary>
    private void RebuildGlobe()
    {
        _globe?.QueueFree();
        _globe = null;
        if (_state == null || Core.GameAssets.Files == null)
            return;
        _globe = new GlobeView
        {
            Name = "Globe", Chapter = _state.HasStarted ? _state.CurrentChapter : 1, Draggable = true, SpinSpeed = 0.01f, CameraDistance = 2.05f,
            Visible = _showGlobe, MouseDefaultCursorShape = CursorShape.Drag,
        };
        _globe.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _globe.MarkerClicked += SelectOnGlobe;
        _globe.HoverChanged += m => _globe.TooltipText = m?.Label ?? "";
        _previewHost.AddChild(_globe);
    }

    /// <summary>Marks the selected mission on the globe and turns the globe to it.</summary>
    private void UpdateGlobe(Row entry)
    {
        if (_globe == null || _state == null)
            return;
        _globe.SetMarkers(WorldMap.MarkersOf(_state, _faction, entry.Mission != null ? entry.LevelId : null));
        if (entry.Mission is { } mission)
            _globe.Face(mission.Longitude, mission.Latitude);
        else if (_state.HomeBase?.Level is { } home && _state.Missions.FirstOrDefault(m => m.Level.Equals(home, StringComparison.OrdinalIgnoreCase)) is { } baseWorld)
            _globe.Face(baseWorld.Longitude, baseWorld.Latitude);
    }

    /// <summary>A mission clicked on the globe is selected in the list (its details show; it is started from the base's globe).</summary>
    private void SelectOnGlobe(GlobeMarker marker)
    {
        if (!_rows.TryGetValue(marker.Id, out var found))
            return;
        MenuSounds.Click();
        found.Row.SetPressedNoSignal(true);
        found.Row.ApplyStyle();
        _listScroll.EnsureControlVisible(found.Row);
        ShowRow(found.Entry);
    }

    /// <summary>The home base: the evacuation goal and its phases, and the campaign's opening briefings.</summary>
    private void ShowHomeBase(CampaignHomeBase home)
    {
        var sent = _state!.MoneySentToOrbit;
        for (var i = 0; i < home.Goals.Count; i++)
        {
            var goal = home.Goals[i];
            if (goal.TextId.Length == 0)
                continue;
            var args = i == 0 && home.EvacuationTarget > 0
                ? new object?[] { MenuText.Number(home.EvacuationTarget), (int)Math.Min(100, sent * 100 / home.EvacuationTarget) }
                : goal.Args.Select(a => (object?)a).ToArray();
            // Phases 1..5 are reached at 10, 30, 50, 70 and 90 % of the target (the base scripts' thresholds).
            bool? done = i == 0 ? sent >= home.EvacuationTarget : home.EvacuationTarget > 0 && sent * 10 >= (long)home.EvacuationTarget * (2 * i - 1);
            if (Format(goal.TextId, args) is { Length: > 0 } text) // a goal the install's language.lan lacks is left out
                _goals.AddChild(GoalLine(text, done));
        }

        var texts = home.Briefings.Select(b => Format(b.TextId, b.Args.Select(a => (object?)(int.TryParse(a, out var n) && n >= 10000 ? MenuText.Number(n) : a)).ToArray()));
        _briefing.Text = string.Join("\n\n", texts.Where(t => t.Length > 0)).Trim('\n', ' ');
        if (_briefing.Text.Length == 0)
            _briefing.Text = UiText.L("Ausgangspunkt der Kampagne.");
        _briefing.ScrollToLine(0);
    }

    private static string Format(string textId, object?[] args)
    {
        var template = MenuText.T(textId, "", stripColon: false, raw: true).Replace("\r", ""); // "": missing texts drop out
        var filled = args.Length == 0 ? template : LanguageFile.FormatPlaceholders(template, args);
        return filled.Replace(HomeBaseRecorder.PlayerNameMarker, UiText.L("Kommandant")).Trim('\n', ' ');
    }

    private Control GoalLine(string text, bool? done)
    {
        var line = new HBoxContainer();
        line.AddThemeConstantOverride("separation", MenuStyle.Px(10));
        if (done == true)
            line.AddChild(MenuWidgets.Text("✔", 14, MenuStyle.Good, MenuStyle.Bold));
        else
            line.AddChild(new ColorRect { Color = MenuStyle.FactionAccent(_faction), CustomMinimumSize = MenuStyle.Px(6, 6), SizeFlagsVertical = SizeFlags.ShrinkCenter });
        var label = MenuWidgets.Text(text, 15, done == true ? MenuStyle.TextDim : MenuStyle.Text);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        line.AddChild(label);
        return line;
    }

    private string StatusText(Row entry)
    {
        if (entry.Kind is RowKind.Tutorial or RowKind.HomeBase or RowKind.Extra || entry.Mission == null || _state == null)
            return entry.Kind == RowKind.HomeBase ? UiText.L("HAUPTBASIS  ·  HIER BEGINNT DIE KAMPAGNE UND GEHT NACH JEDEM EINSATZ WEITER") : UiText.L("FREIES SPIEL");
        var mission = entry.Mission;
        var attempts = mission.Attempts switch { <= 0 => "", var n => UiText.P("  ·  {0} Versuch", "  ·  {0} Versuche", n) };
        return _state.StatusOf(mission) switch
        {
            CampaignMissionStatus.Completed => UiText.L("ERFÜLLT") + attempts,
            CampaignMissionStatus.Failed => UiText.L("GESCHEITERT") + attempts,
            CampaignMissionStatus.Available => UiText.L("VERFÜGBAR") + attempts,
            CampaignMissionStatus.Upcoming => UiText.F("FREIGESCHALTET  ·  AB KAPITEL {0}", mission.Chapter),
            _ => _state.HasEnded ? UiText.L("KAMPAGNE BEENDET") : UiText.L("GESPERRT  ·  WIRD DURCH ANDERE EINSÄTZE FREIGESCHALTET"),
        };
    }

    private void UpdateCampaignBox()
    {
        foreach (var child in _campaignBox.GetChildren())
            child.QueueFree();
        if (_state == null)
            return;
        var accent = MenuStyle.FactionAccent(_faction);
        var total = _state.Missions.Count(m => !m.IsBase);
        var done = _state.Missions.Count(m => !m.IsBase && m.State == CampaignMissionResult.Accomplished);
        string headline;
        if (_state.HasEnded)
            headline = _state.Ending == CampaignEnding.Won ? UiText.L("KAMPAGNE ABGESCHLOSSEN") : UiText.L("KAMPAGNE GESCHEITERT");
        else
            headline = _state.HasStarted ? UiText.F("KAPITEL {0} VON 7", _state.CurrentChapter) : UiText.L("NEUE KAMPAGNE");
        _campaignBox.AddChild(MenuWidgets.Text(headline, 13, _state.Ending switch
        {
            CampaignEnding.Won => MenuStyle.Good,
            CampaignEnding.Lost => MenuStyle.Bad,
            _ => accent,
        }, MenuStyle.Tracked(600, 2.5f)));
        var minutes = _state.CampaignTicks / Simulation.SimWorld.TicksPerSecond / 60;
        _campaignBox.AddChild(MenuWidgets.Text(
            UiText.P("{0}/{1} Mission erfüllt  ·  Einsatzzeit {2}:{3:00} h  ·  {4}", "{0}/{1} Missionen erfüllt  ·  Einsatzzeit {2}:{3:00} h  ·  {4}", total, done, total, minutes / 60, minutes % 60, UiText.L(Difficulties[Math.Clamp(_state.Difficulty, 0, 2)])), 13, MenuStyle.TextDim));
        if (_state.HomeBase is { EvacuationTarget: > 0 } home)
            _campaignBox.AddChild(DebriefingScreen.EvacuationBar(MenuStyle.CampaignName(_faction), _state.MoneySentToOrbit, home.EvacuationTarget, accent));
        if (!_state.HasEnded)
        {
            var where = MenuWidgets.Text(UiText.L("Die Kampagne läuft in der Hauptbasis: Dort wählt der Globus die Einsätze, und nach jedem Einsatz geht es dort weiter."), 13, MenuStyle.TextDim);
            where.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _campaignBox.AddChild(where);
        }
    }

    private void UpdateButtons()
    {
        var entry = _selected;
        if (entry?.Kind is RowKind.Tutorial or RowKind.Extra)
        {
            // Played on its own, without the campaign: the main button starts it (before, it started the campaign's home
            // base, and the tutorial was only reachable through "Freies Spiel").
            var tutorial = entry.Kind == RowKind.Tutorial;
            _start.Text = (tutorial ? UiText.L("Tutorial starten") : UiText.L("Freies Spiel")).ToUpperInvariant();
            _start.Disabled = false;
            _start.TooltipText = tutorial ? UiText.L("Einführung in Steuerung, Bau und Kampf.") : UiText.L("Die Karte ohne Kampagnenstand spielen (kein Fortschritt).");
            _free.Visible = false;
            _restart.Visible = _state is { HasStarted: true } or { HasEnded: true };
            _restart.Text = _confirmRestart ? UiText.L("Wirklich neu beginnen?") : UiText.L("Neu beginnen");
            _difficulty.Visible = _state is null or { HasStarted: false };
            return;
        }

        var started = _state?.HasStarted == true;
        // The campaign runs in its main base: start it there, or go on there.
        _start.Text = (_state?.HasEnded == true ? UiText.L("Kampagne beendet") : started ? UiText.L("Fortsetzen") : UiText.L("Kampagne starten")).ToUpperInvariant();
        _start.Disabled = _state == null || _state.HasEnded;
        _start.TooltipText = _state?.HasEnded == true ? UiText.L("Diese Kampagne ist zu Ende: „Neu beginnen“ startet sie noch einmal.")
            : started ? UiText.L("Weiter in der Hauptbasis, wie sie verlassen wurde: Der Globus dort wählt das nächste Einsatzgebiet.")
            : UiText.L("Die Kampagne beginnt in der Hauptbasis: Der Globus dort wählt das erste Einsatzgebiet.");
        _free.Visible = entry != null;
        _free.Disabled = entry == null;
        _restart.Visible = _state is { HasStarted: true } or { HasEnded: true };
        _restart.Text = _confirmRestart ? UiText.L("Wirklich neu beginnen?") : UiText.L("Neu beginnen");
        _difficulty.Visible = _state is null or { HasStarted: false };
        if (_state is { HasStarted: false })
            _difficulty.Select(Math.Clamp(_state.Difficulty, 0, 2));
    }

    // ------------------------------------------------------------------------------------------- actions

    /// <summary>Presses the primary action (debug: --menu-autostart): the campaign, or a tutorial or other map played freely.</summary>
    public void StartNow()
    {
        if (_selected?.Kind is RowKind.Tutorial or RowKind.Extra)
            StartFree();
        else
            Start();
    }

    /// <summary>Starts or continues the campaign in its home base (the campaign video first for a new one).</summary>
    private void Start()
    {
        if (_starting || _state == null || _state.HasEnded)
            return;
        _starting = true;
        Previews.Remove(_faction);
        var context = CampaignSession.EnterBase(_faction, _state.HasStarted ? _state.Difficulty : _newDifficulty);
        CutsceneSequence.Play(this, context.VideosBefore, () => OnStart?.Invoke(context.Launch));
    }

    private void StartFree()
    {
        if (_selected == null || _starting)
            return;
        _starting = true;
        var local = _selected.Kind is RowKind.Mission or RowKind.HomeBase && _state != null ? _state.LocalPlayer : _selected.Map?.CampaignPlayer?.Index ?? (int)_faction;
        var context = CampaignSession.FreePlay(_faction, _selected.LevelId, local, _state?.Difficulty ?? _newDifficulty);
        OnStart?.Invoke(context.Launch);
    }

    private void RestartCampaign()
    {
        if (!_confirmRestart)
        {
            _confirmRestart = true;
            UpdateButtons();
            GetTree().CreateTimer(4).Timeout += () =>
            {
                if (!IsInstanceValid(this))
                    return;
                _confirmRestart = false;
                UpdateButtons();
            };
            return;
        }

        Previews.Remove(_faction);
        CampaignSession.NewCampaign(_faction, _newDifficulty);
        _lastMission = null;
        SelectFaction(_faction);
    }
}
