using Earth2150.UI.Designer;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The windows over the field: the construction center (<see cref="UnitDesigner"/>), the building upgrade window
/// (<see cref="BuildingUpgradeDialog"/>) and the research window (<see cref="ResearchTreeDialog"/>). One at a time, all
/// placed by <see cref="HudWindowLayout"/>, and above every other part of the HUD, so that nothing lies over their buttons
/// (issue #205). Only the toasts, the mission's dialogs and result (<see cref="MissionPanel"/>), the skirmish's result
/// banner (<c>GameOverOverlay</c>), the network game's texts, the replay's bar, and what the player opens on layers of
/// their own (message history, alliance window) are above them.
/// </summary>
public partial class GameHud
{
    /// <summary>The construction center's full size in HUD units, whatever the design; its contents give way below it.</summary>
    private const float DesignerWidthUnits = 1300, DesignerHeightUnits = 660;

    /// <summary>The research window takes the room there is, up to this width; the tree scrolls below that. The smallest height is what its header and details need (up to 357 measured).</summary>
    private const float ResearchWidthUnits = 1720, ResearchMinHeightUnits = 360;

    private Control _windows = null!;

    /// <summary>The window placed last, null while none is open, and the right edge and the research window's top it got (see <see cref="PlaceOnce"/>).</summary>
    private Control? _placedWindow;
    private float _placedRight, _placedTop, _placedMinimap;

    /// <summary>The windows' own container: after the panels, lists and platoon icons, before the toasts.</summary>
    private void BuildWindows(bool designerOpen)
    {
        _placedWindow = null;
        _windows = new Control { Name = "Windows", MouseFilter = MouseFilterEnum.Ignore };
        _root.AddChild(_windows);
        _designer = new UnitDesigner { Name = "Designer", Hud = this, State = _designerState, Visible = false };
        _windows.AddChild(_designer);
        if (designerOpen)
        {
            _designer.Visible = true;
            _designer.Refresh();
        }

        _researchTree = new ResearchTreeDialog { Name = "ResearchTree", Hud = this, Visible = false };
        _windows.AddChild(_researchTree);
        if (_researchTreeWanted)
            _researchTree.Open();
    }

    /// <summary>
    /// Moves a part of the HUD that stands in the same layer (compass, globe, the mission's goals, the bar between the
    /// worlds) before the command HUD: the windows are drawn over it and get the clicks where they lie.
    /// </summary>
    public static void KeepAbove(Control part)
    {
        if (part.GetParent() is { } layer && layer.GetNodeOrNull<GameHud>("GameHud") is { } hud && hud.GetIndex() < part.GetIndex())
            layer.MoveChild(part, hud.GetIndex());
    }

    /// <summary>One window at a time: closes the others, without a sound. Choices not applied yet are dropped, as with Esc.</summary>
    private void CloseWindowsBut(Control? kept)
    {
        if (DesignerOpen && _designer != kept)
            _designer.Visible = false;
        if (_researchTree != kept)
            CloseResearchTree(silent: true); // also when it is only wanted: it would come back with the next build of the HUD
        if (BuildingDialogOpen && _buildingDialog != kept)
            _buildingDialog!.Visible = false; // open, so not null
    }

    /// <summary>Places the open window; after everything it keeps clear of (the lists, the command card, the minimap).</summary>
    private void LayoutWindow(Vector2 vp, float margin, float gap, Rect2 minimap)
    {
        Control? window = DesignerOpen ? _designer : ResearchTreeOpen ? _researchTree : BuildingDialogOpen ? _buildingDialog : null;
        if (window == null)
        {
            _placedWindow = null;
            return;
        }

        HudWindowSize size;
        if (window == _designer)
        {
            size = new HudWindowSize(HudStyle.Pxf(DesignerWidthUnits), HudStyle.Pxf(DesignerHeightUnits),
                HudStyle.Pxf(HudWindowLayout.MinWidthUnits), HudStyle.Pxf(HudWindowLayout.MinHeightUnits));
        }
        else if (window == _researchTree)
        {
            size = new HudWindowSize(HudStyle.Pxf(ResearchWidthUnits), vp.Y, HudStyle.Pxf(HudWindowLayout.MinWidthUnits), HudStyle.Pxf(ResearchMinHeightUnits));
        }
        else
        {
            var needed = window.GetCombinedMinimumSize(); // always whole
            size = new HudWindowSize(needed.X, needed.Y, needed.X, needed.Y);
        }

        PlaceOnce(window, vp, margin, gap, minimap, size);
        var (x, width) = HudWindowLayout.Across(margin, _placedRight, size);
        var (y, height) = HudWindowLayout.Down(_placedTop, _roster.Position.Y - gap, vp.Y - margin, size);
        window.Size = new Vector2(width, height);
        window.Position = new Vector2(x, y);
    }

    /// <summary>
    /// The right edge and the top, chosen when the window opens (a new build of the HUD opens it again) or the minimap moves,
    /// and kept: the command card grows with the units selected, F1 shows and hides the help, and the window would jump with
    /// them. The research window begins below the help where that shows when it opens (as the toasts do), the others at the edge.
    /// </summary>
    private void PlaceOnce(Control window, Vector2 vp, float margin, float gap, Rect2 minimap, HudWindowSize size)
    {
        if (_placedWindow == window && _placedMinimap == minimap.Position.X)
            return;
        _placedWindow = window;
        _placedMinimap = minimap.Position.X;
        _placedRight = HudWindowLayout.RightEdge(margin, _commandCard.Position.X - gap, minimap.Position.X - gap, vp.X - margin, size);
        _placedTop = window == _researchTree ? Mathf.Max(HudStyle.TopEdge, Mathf.Max(100, HelpBottom + 15)) : HudStyle.TopEdge;
    }
}
