namespace Earth2150.Simulation.Units;

/// <summary>
/// What a headquarters automates for its human player (Earth2150.exe: commands 0x10F with the mode, 0x110 "Stop"; the
/// player's mode bits at +0x128, 0x4CFA60). Each mode switches one feature of the player's own computer player on while
/// the headquarters has power (0x4CFB30 → 0x58E010): research 0x1000 (aiControlResearches), construction 0x2 (the unit
/// designs, 0x57A6D5), cannons 0x20000000 (aiUpgradeCannons), defence 0x2000 (aiControlDefense). See SimWorld.Power.
/// </summary>
[Flags]
public enum HeadquartersMode
{
    None = 0,
    /// <summary>"Forschung": automatic research (status "Status: Auto-Forschung").</summary>
    Research = 1,
    /// <summary>"Konstruktion": automatic unit designs (status "Status: Auto-Konstruktion").</summary>
    Construction = 2,
    /// <summary>"Autoupgrade": the buildings' weapons are upgraded automatically (status "Status: Waffenupgrade").</summary>
    CannonsAuto = 4,
    /// <summary>"Verteidigung": base defence by platoons (status "Status: Auto-Verteidigung").</summary>
    Defence = 8,
}
