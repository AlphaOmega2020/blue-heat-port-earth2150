using Earth2150.Core;
using Earth2150.Controls;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI.Designer;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Power networks, buildings' shields and the headquarters' automation on the HUD (Simulation.SimWorld.Power,
/// SimWorld.Refit): the networks' reach on the ground ("Energiereichweite zeigen", rebindable; also while placing a
/// building that needs power and while a power building is selected), "*Strom an" / "*Strom aus", the headquarters'
/// modes ("Forschung", "Konstruktion", "Autoupgrade", "Verteidigung", "Stop") and the building upgrade window
/// ("Zentrum für Gebäude-Upgrades": weapons per hard point and the shield generator).
/// </summary>
public partial class GameHud
{
    private PowerNetworkOverlay? _powerOverlay;
    private BuildingUpgradeDialog? _buildingDialog;

    /// <summary>The networks' reach is switched on with its key (it also shows while placing and with power buildings selected).</summary>
    public bool PowerNetworkShown { get; private set; }

    /// <summary>The overlay (QA).</summary>
    public PowerNetworkOverlay? PowerOverlay => _powerOverlay;

    /// <summary>The building upgrade window is open.</summary>
    public bool BuildingDialogOpen => _buildingDialog != null && IsInstanceValid(_buildingDialog) && _buildingDialog.Visible;

    public BuildingUpgradeDialog? BuildingDialog => BuildingDialogOpen ? _buildingDialog : null;

    public void TogglePowerNetwork()
    {
        PowerNetworkShown = !PowerNetworkShown;
        Toast(PowerNetworkShown ? Menu.MenuText.T("translateShortcutPowerNetwork", "Energiereichweite zeigen", raw: true) : UiText.L("Energiereichweite aus"),
            HudStyle.Power);
        PlayClick();
    }

    /// <summary>Per frame: the overlay follows the toggle, the placement ghost and the selection.</summary>
    private void UpdatePowerOverlay()
    {
        if (_powerOverlay == null)
        {
            _powerOverlay = new PowerNetworkOverlay { Name = "PowerNetwork", World = World, Terrain = Terrain, Height = View.HeightSampler, Player = Player };
            _worldRoot.AddChild(_powerOverlay);
        }

        var placing = Mode == HudMode.Place && _ghost.Design is { } design && _ghost.HasPosition && _ghost.AddOnMaster == null
            ? (_ghost.Anchor.X, _ghost.Anchor.Y, design.Stats)
            : ((int, int, UnitStats)?)null;
        var powerSelected = Current.Units.Any(u => u.Stats.Structure is { } s && (s.IsPowerPlant || s.Transmitter || s.BatteryCapacity > 0));
        var networks = PowerNetworkShown || powerSelected || placing is { Item3.Structure.NeedsNetwork: true };
        _powerOverlay.Player = Player;
        _powerOverlay.Show(networks && OnSurfaceView(), placing);
        if (BuildingDialogOpen)
            LayoutBuildingDialog();
    }

    // ------------------------------------------------------------------ power on/off

    /// <summary>Selected own buildings that need power ("*Strom an" / "*Strom aus").</summary>
    public static IEnumerable<Unit> PowerSwitchable(HudSelection s) =>
        s.Units.Where(u => u is { IsStructure: true, UnderConstruction: false } && u.Stats.Works == WorksKind.None && u.Stats.Structure!.PowerNeeded > 0);

    /// <summary>Switches the selected buildings' power: off unless all of them are off already.</summary>
    public void TogglePower()
    {
        var buildings = PowerSwitchable(Current).ToList();
        if (buildings.Count == 0)
            return;
        var on = buildings.All(b => b.PowerOff);
        foreach (var building in buildings)
            Selection.IssueOrder(new SetPowerCommand(Player, building.Id, on));
        PlayClick();
    }

    // ------------------------------------------------------------------ headquarters

    /// <summary>The selected own finished headquarters.</summary>
    public static Unit? Headquarters(HudSelection s) => s.Units.FirstOrDefault(u => u is { UnderConstruction: false } && u.Stats.Structure is { Headquarters: true });

    /// <summary>The original shows a mode's button while no headquarters of the player runs it (0x436EF0).</summary>
    public bool OffersHeadquartersMode(HudSelection s, HeadquartersMode mode) =>
        Headquarters(s) is { } hq && hq.HeadquartersMode != mode && (World.HeadquartersModes(Player) & mode) == 0;

    public void SetHeadquartersMode(HeadquartersMode mode)
    {
        if (Headquarters(Current) is not { } hq)
            return;
        Selection.IssueOrder(new HeadquartersCommand(Player, hq.Id, mode));
        PlayClick();
    }

    /// <summary>"Status: Auto-Forschung" and the like (the original's headquarters panel, 0x4DE75D), or null.</summary>
    public static string HeadquartersStatus(Unit hq) => hq.HeadquartersMode switch
    {
        HeadquartersMode.Research => Menu.MenuText.T("translateHeadquatersStatusResearches", "Status: Auto-Forschung"),
        HeadquartersMode.Construction => Menu.MenuText.T("translateHeadquatersStatusConstructions", "Status: Auto-Konstruktion"),
        HeadquartersMode.CannonsAuto => Menu.MenuText.T("translateHeadquatersStatusCannons", "Status: Waffenupgrade"),
        HeadquartersMode.Defence => Menu.MenuText.T("translateHeadquatersStatusDefence", "Status: Auto-Verteidigung"),
        _ => Menu.MenuText.T("translateHeadquatersStatusNothing", "Status: -inaktiv-"),
    };

    // ------------------------------------------------------------------ building upgrade window

    /// <summary>Selected finished own buildings the upgrade window works on: hard points or a shield generator line.</summary>
    public IEnumerable<Unit> BuildingUpgradable(HudSelection s) =>
        s.Units.Where(u => u is { IsStructure: true, UnderConstruction: false } && u.Stats.Works == WorksKind.None &&
                           (World.HardPointsOf(u).Any(m => m != 0) || u.Stats.ShieldOptions.Count > 0));

    /// <summary>"Waffenwechsel": the building upgrade window for the first selected building.</summary>
    public void OpenBuildingDialog()
    {
        if (BuildingUpgradable(Current).FirstOrDefault() is not { } building)
            return;
        CancelMode(silent: true);
        if (DesignerOpen)
            CloseDesigner();
        if (_buildingDialog == null || !IsInstanceValid(_buildingDialog))
        {
            _buildingDialog = new BuildingUpgradeDialog { Name = "BuildingUpgrade", Hud = this, Visible = false };
            _root.AddChild(_buildingDialog);
        }

        _buildingDialog.Open(building);
        _buildingDialog.Visible = true;
        LayoutBuildingDialog();
        PlayClick();
    }

    public void CloseBuildingDialog()
    {
        if (!BuildingDialogOpen)
            return;
        _buildingDialog!.Visible = false;
        PlayClick();
    }

    /// <summary>Centred over the play area left of the command card, like the unit designer.</summary>
    private void LayoutBuildingDialog()
    {
        var dialog = _buildingDialog!;
        var vp = GetViewportRect().Size;
        var margin = HudStyle.Pxf(12);
        var top = HudStyle.TopEdge;
        var right = _commandCard != null && IsInstanceValid(_commandCard) && _commandCard.Visible ? _commandCard.Position.X - margin : vp.X - margin;
        var bottom = (_selectionPanel.Visible ? _selectionPanel.Position.Y : vp.Y) - margin;
        var area = new Rect2(margin, top, Mathf.Max(right - margin, 100), Mathf.Max(bottom - top, 100));
        var min = dialog.GetCombinedMinimumSize();
        var size = new Vector2(Mathf.Min(min.X, area.Size.X), Mathf.Min(min.Y, area.Size.Y));
        dialog.Size = size;
        dialog.Position = (area.Position + (area.Size - size) / 2).Floor();
    }

    /// <summary>Keys of this file: the networks' reach (anywhere in the game).</summary>
    private bool HandlePowerKey(InputEventKey key)
    {
        if (!InputBindings.Is(KeyActions.PowerNetwork, key))
            return false;
        TogglePowerNetwork();
        return true;
    }
}
