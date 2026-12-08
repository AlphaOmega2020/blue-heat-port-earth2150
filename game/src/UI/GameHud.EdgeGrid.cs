using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The original's edge grid on the HUD (<see cref="EdgeGridOverlay"/>): shown while its key is held, as in the original
/// (Earth2150.exe 0x483C70 tests the key and its modifier every frame; Alt+G there and here), or while the minimap's „Wege“
/// switch is on, the port's own button in the place of the original's render variable Graph.Web (0xA3088C). The switch starts
/// off in every game and is not saved.
/// </summary>
public partial class GameHud
{
    private EdgeGridOverlay? _edgeGrid;
    private Button? _edgeGridButton;
    private KeyChord _edgeGridKey, _edgeGridKey2;
    private int _edgeGridKeysVersion = -1;

    /// <summary>The minimap of this HUD's world, which carries the edge grid's switch (null: no switch).</summary>
    public Minimap? Minimap { get; set; }

    /// <summary>The grid (QA).</summary>
    public EdgeGridOverlay? EdgeGrid => _edgeGrid;

    /// <summary>The minimap's switch (QA).</summary>
    public Button? EdgeGridButton => _edgeGridButton;

    /// <summary>The grid is shown this frame.</summary>
    public bool EdgeGridShown { get; private set; }

    /// <summary>
    /// The player whose vision limits the grid: the one the fog of war shows, while the fog is on (the grid then shows only what that
    /// player sees now); -1 while it is off, or there is no fog presenter. With the fog on and no valid player to show (<see cref="FogOfWar.Player"/>
    /// outside the players' range) there is no knowledge to draw: <see cref="EdgeGridNothingKnown"/>.
    /// </summary>
    public int EdgeGridFogPlayer => View.Fog is { } fog && FogOfWar.Enabled && Simulation.Vision.VisionGrid.IsPlayer(fog.Player) ? fog.Player : -1;

    /// <summary>The fog is on but shows no valid player: the grid draws nothing rather than all of it.</summary>
    public bool EdgeGridNothingKnown => View.Fog is { } fog && FogOfWar.Enabled && !Simulation.Vision.VisionGrid.IsPlayer(fog.Player);

    /// <summary>Per frame: the grid follows the key, the switch, the layer in view and the camera. No allocation unless it changes.</summary>
    private void UpdateEdgeGrid()
    {
        if (_edgeGrid == null)
        {
            // The quads split as the terrain's mesh splits its cells (the view's terrain, the sibling of the view; without one the stored or flatter diagonal).
            Func<int, int, bool>? split = WorksVisuals.TerrainOf(View) is { } terrain ? terrain.SplitsNorthwestSoutheast : null;
            _edgeGrid = new EdgeGridOverlay
            {
                Name = "EdgeGrid", World = World, Terrain = Terrain, Height = View.HeightSampler, UnitShown = View.IsShown, TerrainSplit = split,
                ShownVersion = () => View.ShownVersion,
            };
            _worldRoot.AddChild(_edgeGrid);
        }

        if (_edgeGridButton == null && Minimap != null)
        {
            _edgeGridButton = HudStyle.MinimapToggle("EdgeGridButton", UiText.L("Wege"), EdgeGridTooltip);
            Minimap.AddChild(_edgeGridButton);
        }

        // At the minimap's bottom left: its top row is the tunnel view's switch and, beside it, the tunnel orders' buttons.
        if (_edgeGridButton != null && Minimap != null)
            _edgeGridButton.Position = new Vector2(HudStyle.Px(8), Minimap.Size.Y - _edgeGridButton.Size.Y - HudStyle.Px(8));

        EdgeGridShown = (_edgeGridButton is { ButtonPressed: true } || EdgeGridKeyHeld()) && !EdgeGridNothingKnown;
        _edgeGrid.Show(EdgeGridShown, LayerView.ActiveLayer, Camera.Focus, EdgeGridFogPlayer);
    }

    /// <summary>A new UI language: the switch sits on the minimap, outside the panels that are rebuilt, so its label is set again.</summary>
    private void RelabelEdgeGrid()
    {
        if (_edgeGridButton != null)
            _edgeGridButton.Text = UiText.L("Wege");
    }

    private static string EdgeGridTooltip() => Menu.MenuText.T("translateShortcutShowEdgeGrid", "Befahrbares Gelände zeigen") +
                                               (InputBindings.Label(KeyActions.EdgeGrid) is { Length: > 0 } key ? "\n" + UiText.F("Gedrückt halten: {0}", key) : "");

    /// <summary>Whether one of the action's chords is held now: its key and the modifiers <see cref="KeyBindingMap.ModsMatch"/> asks for, not while typing.</summary>
    private bool EdgeGridKeyHeld()
    {
        if (_edgeGridKeysVersion != InputBindings.Map.Version)
        {
            _edgeGridKeysVersion = InputBindings.Map.Version;
            _edgeGridKey = default;
            _edgeGridKey2 = default;
            foreach (var chord in InputBindings.Map.Chords(KeyActions.EdgeGrid))
            {
                if (_edgeGridKey.IsEmpty)
                    _edgeGridKey = chord;
                else if (_edgeGridKey2.IsEmpty)
                    _edgeGridKey2 = chord;
            }
        }

        if (RunFlags.IgnoreInput || GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit)
            return false;
        return Held(_edgeGridKey) || Held(_edgeGridKey2);
    }

    private static bool Held(KeyChord chord)
    {
        if (chord.IsEmpty || !Input.IsPhysicalKeyPressed(chord.Key))
            return false;
        // The modifier rule of a key press (KeyBindingMap.Matches), Shift priority for another action's Shift chord included.
        var pressed = (Input.IsKeyPressed(Key.Shift) ? KeyMods.Shift : 0) | (Input.IsKeyPressed(Key.Ctrl) ? KeyMods.Ctrl : 0) |
                      (Input.IsKeyPressed(Key.Alt) ? KeyMods.Alt : 0);
        return InputBindings.Map.ModsMatch(chord, pressed);
    }
}
