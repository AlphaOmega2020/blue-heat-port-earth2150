namespace Earth2150.Mission;

/// <summary>Goal states as used by the scripts (goalNotAchieved = 0, goalAchieved = 1, goalFailed = 2).</summary>
public enum GoalState
{
    NotAchieved = 0,
    Achieved = 1,
    Failed = 2,
}

/// <summary>A mission goal. <see cref="Text"/> is localized and already formatted with the script's arguments.</summary>
public sealed record MissionGoal(int Id, string TextId, string Text, bool Enabled, GoalState State);

public enum MessageKind
{
    /// <summary>AddBriefing: a full message (shown in the briefing dialog / message log).</summary>
    Briefing,
    /// <summary>SetConsoleText / SetConsoleTextCol: a one-line status text.</summary>
    Console,
    /// <summary>MessageBox: modal text.</summary>
    MessageBox,
}

/// <summary>
/// A message for the player. <see cref="Speaker"/> is the sender from the text's header block when present
/// (<see cref="BriefingHeader"/>).
/// <see cref="Sound"/> is a suggested sound id (null: the UI decides). <see cref="Color"/> is a player side colour
/// for SetConsoleTextCol, else -1.
/// </summary>
public sealed record MissionMessage(int Tick, MessageKind Kind, string TextId, string Text, string? Speaker, string? Sound, int Color = -1);

/// <summary>
/// Camera request: look at cell (X, Y) on <see cref="Layer"/> (the scripts' "tunnel" argument: 1 = underground view),
/// optionally after <see cref="Delay"/> ticks. Kind "Call" has no position.
/// </summary>
public sealed record CameraRequest(int Tick, CameraRequestKind Kind, int X, int Y, int Delay = 0, int Player = -1, int Layer = 0);

public enum CameraRequestKind
{
    LookAt,
    /// <summary>CallCamera(): the script takes the camera (cut-scene start); the position follows in a LookAt.</summary>
    Call,
    SavePosition,
    RestorePosition,
}

/// <summary>Result of a mission. <see cref="Won"/> is from the local player's point of view.</summary>
public sealed record MissionOutcome(int Tick, bool Won, string Reason);

/// <summary>
/// Other presentation requests (video, weather, revealed/hidden areas, artefacts, unit selection, time of day...).
/// <see cref="Kind"/> is the native's name; arguments are raw script values (cells, ticks, intensities).
/// </summary>
public sealed record PresentationRequest(int Tick, string Kind, IReadOnlyList<int> Args, string? Text = null);

/// <summary>An artefact placed by CreateArtefact; picked up when a unit of a player enters its cell on its layer.</summary>
public sealed record MissionArtefact(string Type, int X, int Y, int Number, int SpecialType, int Player, int Layer = 0);
