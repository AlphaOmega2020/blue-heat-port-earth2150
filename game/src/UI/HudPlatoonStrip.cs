using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The platoons at the top left of the screen, below the message button, the help and the goals (issue #10): one small icon per platoon of the player, side by side, each
/// with its number (<see cref="PlatoonNumbers"/>: the lowest one free, the same as the key Alt+number) and the colour of its
/// banner. The icons are kept in order of the numbers, lowest first, whenever a platoon is formed, lost or disbanded. A left click selects the platoon (a second one, or a right click, looks at
/// it), Shift adds it to the selection. They wrap into rows within the width and the height <see cref="Place"/> is given
/// (<see cref="HudCornerLayout.IconGrid"/>): the lowest numbers show, and where the rest does not fit the last place is a
/// "+N" tile (<see cref="PlatoonMoreTile"/>), so many platoons never run under the command card, over the lists or off the screen.
/// </summary>
public partial class HudPlatoonStrip : GridContainer
{
    public GameHud Hud { get; set; } = null!;

    /// <summary>An icon's side and the gap between icons, in pixels (the engine's own, rounded as its sizes are).</summary>
    public static float IconSide => HudStyle.Px(40);

    public static float IconGap => HudStyle.Px(4);

    private readonly List<Platoon> _list = [];
    private readonly List<(int Id, int Banner, int Number)> _shown = [];
    private readonly List<PlatoonIcon> _icons = [];
    private PlatoonMoreTile? _more;

    /// <summary>The icons, left to right and top to bottom, those left out of the grid too (QA).</summary>
    public IReadOnlyList<PlatoonIcon> Icons => _icons;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        AddThemeConstantOverride("h_separation", (int)IconGap);
        AddThemeConstantOverride("v_separation", (int)IconGap);
    }

    /// <summary>
    /// Wraps the icons into rows within <paramref name="column"/> and <paramref name="room"/> (height) and gives the strip the
    /// size they take, at once (<see cref="HudCornerLayout.IconGrid"/>): the height is what the message lines below keep clear
    /// of. Icons that do not fit are hidden, and the tile names their number.
    /// </summary>
    public void Place(float column, float room)
    {
        var grid = HudCornerLayout.IconGrid(_icons.Count, IconSide, IconGap, column, room);
        if (Columns != grid.Columns)
            Columns = grid.Columns;
        for (var i = 0; i < _icons.Count; i++)
        {
            var shown = i < grid.Shown;
            if (_icons[i].Visible != shown)
                _icons[i].Visible = shown;
        }

        if (_more is { } more)
        {
            more.Count = grid.Hidden;
            var show = grid.Rows > 0 && grid.Hidden > 0;
            if (more.Visible != show)
                more.Visible = show;
        }

        Size = new Vector2(grid.Width, grid.Height);
    }

    /// <summary>The "+N" tile in the last place of the grid (QA); hidden where all icons show.</summary>
    public PlatoonMoreTile? MoreTile => _more;

    public void Refresh()
    {
        var numbers = Hud.Selection.Numbers;
        numbers.Update(Hud.World, Hud.Player);
        numbers.Sorted(Hud.World, Hud.Player, _list);
        var changed = _list.Count != _shown.Count;
        for (var i = 0; !changed && i < _list.Count; i++)
            changed = _shown[i] != (_list[i].Id, _list[i].Banner, numbers.NumberOf(_list[i].Id));
        if (changed)
            Rebuild();
        Visible = _icons.Count > 0;

        var selected = Hud.Selection.SelectedIds;
        for (var i = 0; i < _icons.Count && i < _list.Count; i++)
        {
            var members = _list[i].Members;
            var all = members.Count > 0;
            for (var m = 0; all && m < members.Count; m++)
                all = selected.Contains(members[m].UnitId); // indexed: a foreach over the interface would allocate every frame
            _icons[i].Update(members.Count, all);
        }
    }

    private void Rebuild()
    {
        foreach (var child in GetChildren())
        {
            RemoveChild(child);
            child.QueueFree();
        }

        _icons.Clear();
        _shown.Clear();
        foreach (var platoon in _list)
        {
            var number = Hud.Selection.Numbers.NumberOf(platoon.Id);
            _shown.Add((platoon.Id, platoon.Banner, number));
            var id = platoon.Id;
            var icon = new PlatoonIcon { PlatoonId = id, Banner = platoon.Banner, Number = number, TooltipFactory = () => Tooltip(id) };
            icon.Activated += shift => OnClick(id, shift);
            icon.Looked += () => LookAt(id);
            _icons.Add(icon);
            AddChild(icon);
        }

        // After the icons: the grid skips the hidden ones, so the tile stands right after the last one shown.
        _more = new PlatoonMoreTile { Visible = false, TooltipFactory = () => HudPanelTabs.Tooltip(HudPanel.Platoons) };
        _more.Activated += () => Hud.ShowPanel(HudPanel.Platoons); // the list; never closes it
        AddChild(_more);
    }

    private void OnClick(int id, bool shift)
    {
        if (Hud.World.FindPlatoon(id) is not { } platoon)
            return;
        var ids = platoon.Members.Select(m => m.UnitId).ToList();
        var alreadySelected = ids.All(Hud.Selection.SelectedIds.Contains);
        if (alreadySelected && !shift)
            Hud.Selection.CenterCameraOn(ids);
        else
            Hud.Selection.Select(ids, additive: shift);
        Hud.PlayClick();
    }

    private void LookAt(int id)
    {
        if (Hud.World.FindPlatoon(id) is { } platoon)
            Hud.Selection.CenterCameraOn(platoon.Members.Select(m => m.UnitId));
    }

    private Control Tooltip(int id)
    {
        if (Hud.World.FindPlatoon(id) is not { } platoon)
            return HudTooltip.Build("?", "", [], "");
        var kind = platoon.Kind switch
        {
            PlatoonKind.Air => UiText.L("Luft"),
            PlatoonKind.Naval => UiText.L("Wasser"),
            _ => UiText.L("Boden"),
        };
        var lines = new List<(string, string, Color?)>
        {
            (UiText.L("Art"), kind, null),
            (UiText.L("Typ"), HudRoster.PlatoonTypeText(platoon), null),
            (UiText.L("Modus"), HudRoster.PlatoonModeText(platoon), null),
        };
        var number = Hud.Selection.Numbers.NumberOf(id);
        var key = number is >= 1 and <= KeyActions.PlatoonKeyCount ? InputBindings.Label(KeyActions.SelectPlatoon(number)) : "";
        return HudTooltip.Build(HudCatalog.PlatoonName(Hud.Faction, platoon.Banner, platoon.Number),
            UiText.P("{0} Einheit", "{0} Einheiten", platoon.Members.Count), lines,
            UiText.L("Linksklick: wählen · Rechtsklick: hinspringen") + (key.Length > 0 ? UiText.F(" · Taste: {0}", key) : ""));
    }
}

/// <summary>One platoon's icon: the banner's colour on top, the platoon number in the middle, the members' number small below.</summary>
public partial class PlatoonIcon : Control
{
    /// <summary>The banner colours (PLATOON_*1-5), in the order of the banners.</summary>
    private static readonly Color[] BannerColors =
    [
        new(0.86f, 0.28f, 0.25f), new(0.3f, 0.52f, 0.92f), new(0.34f, 0.74f, 0.4f), new(0.93f, 0.76f, 0.25f), new(0.7f, 0.45f, 0.88f),
    ];

    public int PlatoonId { get; init; }
    public int Banner { get; init; }
    public int Number { get; init; }
    public Func<Control>? TooltipFactory { get; set; }

    public event Action<bool>? Activated;
    public event Action? Looked;

    private int _members;
    private bool _selected;
    private bool _hover;

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(HudPlatoonStrip.IconSide, HudPlatoonStrip.IconSide);
        MouseFilter = MouseFilterEnum.Stop;
        TooltipText = " ";
        MouseEntered += () =>
        {
            _hover = true;
            QueueRedraw();
        };
        MouseExited += () =>
        {
            _hover = false;
            QueueRedraw();
        };
    }

    public void Update(int members, bool selected)
    {
        if (members == _members && selected == _selected)
            return;
        _members = members;
        _selected = selected;
        QueueRedraw();
    }

    public override GodotObject? _MakeCustomTooltip(string forText) => TooltipFactory?.Invoke();

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true } click)
            return;
        if (click.ButtonIndex == MouseButton.Left)
            Activated?.Invoke(click.ShiftPressed);
        else if (click.ButtonIndex == MouseButton.Right)
            Looked?.Invoke();
        else
            return;
        AcceptEvent();
    }

    public override void _Draw()
    {
        var size = Size;
        var hover = _hover;
        var color = BannerColors[Math.Clamp(Banner - 1, 0, BannerColors.Length - 1)];
        var fill = _selected ? HudStyle.Accent.Darkened(0.55f) with { A = 0.95f } : hover ? new Color(0.11f, 0.135f, 0.155f, 0.97f) : new Color(0.05f, 0.065f, 0.08f, 0.88f);
        var border = _selected ? HudStyle.Accent.Lightened(0.2f) : hover ? HudStyle.Accent with { A = 0.85f } : color with { A = 0.7f };
        DrawStyleBox(HudStyle.Box(fill, border, 1, 4, 0), new Rect2(Vector2.Zero, size));
        DrawRect(new Rect2(HudStyle.Pxf(3), HudStyle.Pxf(3), size.X - HudStyle.Pxf(6), HudStyle.Pxf(4)), color);
        var fontSize = HudStyle.Px(20);
        var font = HudStyle.Bold;
        var number = Number.ToString();
        var textSize = font.GetStringSize(number, HorizontalAlignment.Left, -1, fontSize);
        DrawString(font, new Vector2((size.X - textSize.X) / 2, HudStyle.Pxf(9) + (size.Y - HudStyle.Pxf(9) + textSize.Y * 0.62f) / 2 - HudStyle.Pxf(3)), number,
            HorizontalAlignment.Left, -1, fontSize, _selected || hover ? Colors.White : HudStyle.Text);
        var small = HudStyle.Px(10);
        var members = _members.ToString();
        var memberSize = HudStyle.Regular.GetStringSize(members, HorizontalAlignment.Left, -1, small);
        DrawString(HudStyle.Regular, new Vector2(size.X - memberSize.X - HudStyle.Pxf(4), size.Y - HudStyle.Pxf(4)), members, HorizontalAlignment.Left, -1, small, HudStyle.TextDim);
    }
}

/// <summary>
/// The last place of the platoon icons' grid where they do not all fit: "+N" for the N platoons left out, framed as an icon.
/// A left click shows the platoons tab, which lists them all.
/// </summary>
public partial class PlatoonMoreTile : Control
{
    public Func<Control>? TooltipFactory { get; set; }

    public event Action? Activated;

    private int _count;
    private string _text = "";
    private bool _hover;

    /// <summary>The text the tile draws (QA).</summary>
    public string Text => _text;

    /// <summary>How many platoons the tile names; its text is built only when that changes.</summary>
    public int Count
    {
        get => _count;
        set
        {
            if (_count == value)
                return;
            _count = value;
            _text = "+" + value;
            QueueRedraw();
        }
    }

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(HudPlatoonStrip.IconSide, HudPlatoonStrip.IconSide);
        MouseFilter = MouseFilterEnum.Stop;
        TooltipText = " ";
        MouseEntered += () =>
        {
            _hover = true;
            QueueRedraw();
        };
        MouseExited += () =>
        {
            _hover = false;
            QueueRedraw();
        };
    }

    public override GodotObject? _MakeCustomTooltip(string forText) => TooltipFactory?.Invoke();

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
            return;
        Activated?.Invoke();
        AcceptEvent();
    }

    public override void _Draw()
    {
        var size = Size;
        var fill = _hover ? new Color(0.11f, 0.135f, 0.155f, 0.97f) : new Color(0.05f, 0.065f, 0.08f, 0.88f);
        var border = HudStyle.Accent with { A = _hover ? 0.85f : 0.5f };
        DrawStyleBox(HudStyle.Box(fill, border, 1, 4, 0), new Rect2(Vector2.Zero, size));
        var font = HudStyle.Bold;
        var fontSize = HudStyle.Px(16);
        var textSize = font.GetStringSize(_text, HorizontalAlignment.Left, -1, fontSize);
        for (var smaller = 13; textSize.X > size.X - HudStyle.Pxf(6) && smaller >= 8; smaller -= 2)
        {
            fontSize = HudStyle.Px(smaller);
            textSize = font.GetStringSize(_text, HorizontalAlignment.Left, -1, fontSize);
        }

        DrawString(font, new Vector2((size.X - textSize.X) / 2, (size.Y - textSize.Y) / 2 + font.GetAscent(fontSize)), _text, HorizontalAlignment.Left, -1, fontSize,
            _hover ? Colors.White : HudStyle.Text);
    }
}
