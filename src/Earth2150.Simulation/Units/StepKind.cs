namespace Earth2150.Simulation.Units;

/// <summary>
/// What a step from cell to cell is, as the original's movement segments (Earth2150.exe 0x4A96C0, 0x4A9330; SimWorld.Cells). A
/// ground unit at rest stands on its cell's centre; under way it runs from the entry point of one cell to the entry point of the
/// next (the middle of the edge it crossed, or the corner after a diagonal step), so it turns inside a cell, along an arc. Saved
/// and hashed with the step.
/// </summary>
public enum StepKind : byte
{
    /// <summary>From centre to centre, turning on the way: aircraft, and ground steps of snapshots from before the segments.</summary>
    Plain,
    /// <summary>From the centre of a cell at rest to the entry point of the next, turned towards it first.</summary>
    Start,
    /// <summary>Across a cell, from its entry point to the next cell's: straight on, or along an arc into the new direction.</summary>
    Cross,
    /// <summary>
    /// From the entry point of a cell to its centre, where the unit comes to rest (<see cref="Unit.StepFrom"/> is <see cref="Unit.StepTo"/>).
    /// A start given up while its unit turns on the spot becomes one on the centre itself, until the turn segment under way ends.
    /// </summary>
    Stop,
}
