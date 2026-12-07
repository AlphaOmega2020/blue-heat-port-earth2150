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

    /// <summary>Per frame: the grid follows the key, the switch, the layer in view and the camera. No allocation unless it changes.</summary>
    private void UpdateEdgeGrid()
    {
        if (_edgeGrid == null)
        {
            _edgeGrid = new EdgeGridOverlay { Name = "EdgeGrid", World = World, Terrain = Terrain, Height = View.HeightSampler };
            _worldRoot.AddChild(_edgeGrid);
        }

        if (_edgeGridButton == null && Minimap != null)
        {
            _edgeGridButton = HudStyle.MinimapToggle("EdgeGridButton", UiText.L("Wege"), EdgeGridTooltip);
            Minimap.AddChild(_edgeGridButton);
        }

        if (_edgeGridButton != null && Minimap != null)
            _edgeGridButton.Position = new Vector2(Minimap.Size.X - _edgeGridButton.Size.X - HudStyle.Px(8), HudStyle.Px(8));

        EdgeGridShown = _edgeGridButton is { ButtonPressed: true } || EdgeGridKeyHeld();
        _edgeGrid.Show(EdgeGridShown, LayerView.ActiveLayer, Camera.SaveView().Focus);
    }

    private static string EdgeGridTooltip() => Menu.MenuText.T("translateShortcutShowEdgeGrid", "Befahrbares Gelände zeigen") +
                                               (InputBindings.Label(KeyActions.EdgeGrid) is { Length: > 0 } key ? "\n" + UiText.F("Gedrückt halten: {0}", key) : "");

    /// <summary>Whether one of the action's chords is held now: its key and exactly its Ctrl and Alt (Shift if it has it), not while typing.</summary>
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

        if (GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit)
            return false;
        return Held(_edgeGridKey) || Held(_edgeGridKey2);
    }

    private static bool Held(KeyChord chord)
    {
        if (chord.IsEmpty || !Input.IsPhysicalKeyPressed(chord.Key))
            return false;
        var ctrl = Input.IsKeyPressed(Key.Ctrl);
        var alt = Input.IsKeyPressed(Key.Alt);
        return ctrl == chord.Mods.HasFlag(KeyMods.Ctrl) && alt == chord.Mods.HasFlag(KeyMods.Alt) &&
               (!chord.Mods.HasFlag(KeyMods.Shift) || Input.IsKeyPressed(Key.Shift));
    }
}
