namespace Earth2150.Simulation.Units;

/// <summary>
/// Where an aircraft is between its flight and the ground (issue #6; the original's move modes and states, Earth2150.exe
/// 0x4AD420, 0x4B1B70, 0x4A8A40; SimWorld.Landing). Every value but <see cref="Flying"/> is saved and hashed.
/// </summary>
public enum AirPhase : byte
{
    /// <summary>In its band; an idle one goes back to the cruising band.</summary>
    Flying,
    /// <summary>A landing was refused (water, a building, a closed cell): it stays in the band it reached, low over the cell.</summary>
    Low,
    /// <summary>Sinking band by band over its cell to land ("Landen").</summary>
    Descending,
    /// <summary>On the ground: it holds the cell like a ground unit and is a ground target.</summary>
    Grounded,
    /// <summary>On the ground, its rotor spinning up before it climbs.</summary>
    SpinningUp,
    /// <summary>Climbing band by band over its cell to the cruising band after a take-off.</summary>
    Climbing,
    /// <summary>
    /// Sinking band by band over a supply centre's pad to the lowest free band, to be rearmed there (SimWorld.Rearm), or over a mine's
    /// or refinery's TR3 to load or unload a container (SimWorld.Containers): the "land" mode with the point's height, 0x4A8FC0; it
    /// takes no ground cell.
    /// </summary>
    PadDescending,
    /// <summary>Hanging low over a supply centre's pad while it is rearmed, or over TR3 while its grabber works.</summary>
    OnPad,
}
