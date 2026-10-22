using Earth2150.Core;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The original's small spinning Earth below the compass. It marks where the level being played lies (campaign
/// missions) and opens the world map (<see cref="WorldMapOverlay"/>) when clicked.
/// </summary>
public partial class HudGlobe : Control
{
    /// <summary>Size at 1080p; scaled with the HUD.</summary>
    public const float BaseSize = 116f;

    public required WorldMap Map { get; init; }

    private GlobeView _globe = null!;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Pass;
        _globe = new GlobeView { Name = "Globe", Chapter = Map.Chapter, SpinSpeed = 0.035f, CameraDistance = 2.05f };
        _globe.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _globe.MouseDefaultCursorShape = CursorShape.PointingHand;
        _globe.TooltipText = Map.Here is { } here
            ? UiText.F("Weltkarte öffnen\nEinsatzgebiet: {0}", WorldMap.NameOf(here.Id))
            : UiText.L("Weltkarte öffnen");
        _globe.Pressed += Open;
        AddChild(_globe);
        _globe.SetMarkers(Map.Here is { } h ? [h] : []);
        if (Map.Here is { } place)
            _globe.Face(place.Longitude, place.Latitude, instant: true);

        // Debug: --world-map opens the world map at the start (hidden capture runs ignore clicks).
        if (OS.GetCmdlineUserArgs().Contains("--world-map"))
            Callable.From(Open).CallDeferred();
    }

    /// <summary>
    /// The campaign's home base between missions: the Earth is the mission choice, as the original's rotating globe was
    /// ("Einsatzgebiet wählen").
    /// </summary>
    public void ShowMissionChoice()
    {
        if (_globe != null)
            _globe.TooltipText = Menu.MenuText.T("translateChooseMission", "Einsatzgebiet wählen") + "\n" + UiText.L("Weltkarte öffnen");
    }

    /// <summary>Opens the world map (also bound to no key yet; the original used the globe for the mission choice).</summary>
    public void Open()
    {
        if (GetTree().Root.GetNodeOrNull("WorldMapOverlay") != null)
            return;
        GetTree().Root.AddChild(new WorldMapOverlay { Name = "WorldMapOverlay", Map = Map });
    }
}
