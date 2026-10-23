using System.Collections.Concurrent;

namespace Earth2150.Scripting;

/// <summary>How a native receives its arguments.</summary>
public enum NativeForm
{
    /// <summary>Only the declared arguments are on the stack.</summary>
    Static,
    /// <summary>The object (the script owner via <c>ebx</c>, or an explicit receiver) is pushed last, i.e. it is the first stack argument.</summary>
    Method,
    /// <summary>Compiler-generated serialize / reference-counting helper; handled by the runtime, never by the host.</summary>
    Helper,
}

/// <summary>How the id was established.</summary>
public enum NativeConfidence
{
    /// <summary>Called by shipped scripts and matched against their sources; arity confirmed by stack balance in every function.</summary>
    Verified,
    /// <summary>Not called by any 2.8.7 script; id interpolated from the per-class ordering between verified neighbours.</summary>
    Inferred,
}

/// <summary>Kind of a compiler helper native.</summary>
public enum NativeHelperKind { None, Serialize, AddRef, Release }

/// <summary>One parameter of a native: EarthC type (int, string, unit, unitex, punit, player, platoon) and a descriptive name.</summary>
public readonly record struct NativeParameter(string Type, string Name)
{
    public bool IsString => Type == "string";
    /// <summary>The argument is an object handle (unit, unitex, punit, player, platoon).</summary>
    public bool IsObject => Type is "unit" or "unitex" or "punit" or "player" or "platoon";
    public override string ToString() => $"{Type} {Name}";
}

/// <summary>Description of an engine function callable from scripts (stdcall, arguments pushed right to left).</summary>
public sealed class NativeFunction
{
    public int Id { get; }
    /// <summary>Script API class that declares the function (object, objectX, campaign, mission, player, unit, tank, ...).</summary>
    public string Class { get; }
    public string Name { get; }
    /// <summary>EarthC return type (void, int, string, unit, unitex, punit, player).</summary>
    public string ReturnType { get; }
    public IReadOnlyList<NativeParameter> Parameters { get; }
    public NativeForm Form { get; }
    public NativeConfidence Confidence { get; }
    public NativeHelperKind HelperKind { get; }
    /// <summary>Object type handled by a helper (int, unit, player, unitex, punit), else null.</summary>
    public string? HelperType { get; }

    public int ArgumentCount => Parameters.Count;
    public bool HasThis => Form == NativeForm.Method;
    /// <summary>Number of 32-bit stack slots the callee pops (arguments plus the object for methods).</summary>
    public int StackArgumentCount => ArgumentCount + (HasThis ? 1 : 0);
    public bool ReturnsString => ReturnType == "string";
    public bool ReturnsObject => ReturnType is "unit" or "unitex" or "punit" or "player" or "platoon";
    public string Signature => $"{ReturnType} {Name}({string.Join(", ", Parameters)})";

    public NativeFunction(int id, string cls, string name, string returnType, string parameters, NativeForm form,
        NativeConfidence confidence)
    {
        Id = id;
        Class = cls;
        Name = name;
        ReturnType = returnType;
        Form = form;
        Confidence = confidence;
        Parameters = parameters.Length == 0
            ? []
            : parameters.Split(',').Select(p => p.Trim().Split(' ')).Select(t => new NativeParameter(t[0], t[^1])).ToArray();
        if (form == NativeForm.Helper)
        {
            foreach (var kind in new[] { NativeHelperKind.Serialize, NativeHelperKind.AddRef, NativeHelperKind.Release })
            {
                if (name.EndsWith(kind.ToString(), StringComparison.Ordinal))
                {
                    HelperKind = kind;
                    HelperType = name[2..^kind.ToString().Length];
                }
            }
        }
    }

    public override string ToString() => $"#{Id} {Class}.{Signature}";
}

/// <summary>
/// Native function table of Earth 2150 EFTBP (game 2.8.7): id -> name, arity and calling form. Ids are global
/// (0-1239). 364 verified ids cover every native used by the shipped scripts except id 439; 119 ids are inferred.
/// Parameter names are descriptive, not original. The engine's actual behaviour must be supplied by the host
/// (<see cref="IScriptHost"/>); see docs/formats/ECO.md for semantics.
/// </summary>
public static class NativeFunctions
{
    private static readonly ConcurrentDictionary<int, NativeFunction> ById = new();

    static NativeFunctions()
    {
        foreach (var f in Table)
            ById[f.Id] = f;
    }

    /// <summary>All known natives, ordered by id.</summary>
    public static IReadOnlyList<NativeFunction> All => ById.Values.OrderBy(f => f.Id).ToArray();

    public static bool TryGet(int id, out NativeFunction function) => ById.TryGetValue(id, out function!);

    public static NativeFunction? Get(int id) => ById.GetValueOrDefault(id);

    /// <summary>All overloads/classes with this name.</summary>
    public static IEnumerable<NativeFunction> ByName(string name) =>
        ById.Values.Where(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Id);

    /// <summary>Adds or replaces a native description (for mods that call ids not in the table). Process-wide.</summary>
    public static void Register(NativeFunction function) => ById[function.Id] = function;

    private static readonly NativeFunction[] Table =
    [
        // ---- compiler-generated helpers: per-type serialize / reference counting (handled by the runtime itself)
        new(5, "helper", "__intSerialize", "void", "int slotAddress", NativeForm.Helper, NativeConfidence.Verified),
        new(105, "helper", "__unitSerialize", "void", "int slotAddress", NativeForm.Helper, NativeConfidence.Verified),
        new(106, "helper", "__unitAddRef", "void", "int reference", NativeForm.Helper, NativeConfidence.Verified),
        new(107, "helper", "__unitRelease", "void", "int reference", NativeForm.Helper, NativeConfidence.Verified),
        new(477, "helper", "__playerSerialize", "void", "int slotAddress", NativeForm.Helper, NativeConfidence.Verified),
        new(478, "helper", "__playerAddRef", "void", "int reference", NativeForm.Helper, NativeConfidence.Verified),
        new(479, "helper", "__playerRelease", "void", "int reference", NativeForm.Helper, NativeConfidence.Verified),
        new(1000, "helper", "__unitexSerialize", "void", "int slotAddress", NativeForm.Helper, NativeConfidence.Verified),
        new(1001, "helper", "__unitexAddRef", "void", "int reference", NativeForm.Helper, NativeConfidence.Verified),
        new(1002, "helper", "__unitexRelease", "void", "int reference", NativeForm.Helper, NativeConfidence.Verified),
        new(1220, "helper", "__punitAddRef", "void", "int reference", NativeForm.Helper, NativeConfidence.Verified),
        new(1221, "helper", "__punitRelease", "void", "int reference", NativeForm.Helper, NativeConfidence.Verified),
        // ---- object: static utilities available to every script
        new(0, "object", "Distance", "int", "int x1, int y1, int x2, int y2", NativeForm.Static, NativeConfidence.Verified),
        new(1, "object", "GetMaxSideColor", "int", "", NativeForm.Static, NativeConfidence.Verified),
        new(2, "object", "GetEntranceZ", "int", "unit target", NativeForm.Static, NativeConfidence.Verified),
        new(3, "object", "GetEntranceY", "int", "unit target", NativeForm.Static, NativeConfidence.Verified),
        new(4, "object", "GetEntranceX", "int", "unit target", NativeForm.Static, NativeConfidence.Verified),
        new(7, "object", "TraceD", "void", "int value", NativeForm.Static, NativeConfidence.Verified),
        new(9, "object", "TraceD", "void", "string text", NativeForm.Static, NativeConfidence.Verified),
        // ---- objectX: static functions shared by campaign and mission scripts (camera, video, worlds, difficulty)
        new(352, "objectX", "GetDifficultyLevel", "int", "", NativeForm.Static, NativeConfidence.Verified),
        new(353, "objectX", "SetTime", "void", "int dayTick", NativeForm.Static, NativeConfidence.Verified),
        new(354, "objectX", "EndGame", "void", "string outro", NativeForm.Static, NativeConfidence.Verified),
        new(355, "objectX", "GetAvailableWorlds", "int", "", NativeForm.Static, NativeConfidence.Verified),
        new(356, "objectX", "SetAvailableWorlds", "void", "int worldsMask", NativeForm.Static, NativeConfidence.Verified),
        new(357, "objectX", "MessageBox", "void", "string message", NativeForm.Static, NativeConfidence.Inferred),
        new(358, "objectX", "ShowVideo", "void", "string videoName", NativeForm.Static, NativeConfidence.Verified),
        new(359, "objectX", "EnableInterface", "void", "int enable", NativeForm.Static, NativeConfidence.Inferred), // documented as not implemented
        new(360, "objectX", "EnableCameraMovement", "void", "int enable", NativeForm.Static, NativeConfidence.Inferred), // documented as not implemented
        new(361, "objectX", "LookAt", "void", "int x, int y, int z, int alpha, int viewNum, int tunnel, int worldNum, int delay, int cameraNum", NativeForm.Static, NativeConfidence.Inferred),
        new(362, "objectX", "LookAt", "void", "int x, int y, int z, int alpha, int viewNum, int tunnel, int worldNum, int delay", NativeForm.Static, NativeConfidence.Inferred),
        new(363, "objectX", "LookAt", "void", "int x, int y, int z, int alpha, int viewNum, int tunnel, int worldNum, int cameraNum", NativeForm.Static, NativeConfidence.Inferred),
        new(364, "objectX", "LookAt", "void", "int x, int y, int z, int alpha, int viewNum, int tunnel, int worldNum", NativeForm.Static, NativeConfidence.Verified),
        new(1135, "objectX", "SendCustomEvent", "void", "int param1, int param2, int param3, int param4, int param5", NativeForm.Static, NativeConfidence.Verified),
        // ---- campaign: static mission-graph and world management
        new(370, "campaign", "SetMissionState", "void", "int missionNum, int state", NativeForm.Static, NativeConfidence.Verified),
        new(371, "campaign", "SetSeason", "void", "int season", NativeForm.Static, NativeConfidence.Verified),
        new(374, "campaign", "CreateGamePlayer", "void", "int playerNum, int race, int playerType, string script", NativeForm.Static, NativeConfidence.Verified),
        new(375, "campaign", "EnableChooseMissionButton", "void", "int enable", NativeForm.Static, NativeConfidence.Verified),
        new(377, "campaign", "SetActivePlayerAndWorld", "void", "int playerNum, int worldNum", NativeForm.Static, NativeConfidence.Verified),
        new(378, "campaign", "LoadBase", "void", "int worldNum, int missionNum, int owner", NativeForm.Static, NativeConfidence.Verified),
        new(379, "campaign", "LoadMission", "void", "int worldNum, int missionNum", NativeForm.Static, NativeConfidence.Verified),
        new(380, "campaign", "GetCurrentMission", "int", "", NativeForm.Static, NativeConfidence.Inferred),
        new(381, "campaign", "GetNextMission", "int", "int missionNum, int nextPosition", NativeForm.Static, NativeConfidence.Verified),
        new(382, "campaign", "AreMissionsActiveEq", "int", "int flagsAndValue, int flagsEqValue", NativeForm.Static, NativeConfidence.Inferred),
        new(383, "campaign", "AreMissionsEnabledEq", "int", "int flagsAndValue, int flagsEqValue", NativeForm.Static, NativeConfidence.Verified),
        new(384, "campaign", "AreMissionsActive", "int", "int flagsAndValue", NativeForm.Static, NativeConfidence.Inferred),
        new(385, "campaign", "AreMissionsEnabled", "int", "int flagsAndValue, int flagsEqValue", NativeForm.Static, NativeConfidence.Inferred),
        new(386, "campaign", "IsMissionActive", "int", "int missionNum", NativeForm.Static, NativeConfidence.Inferred),
        new(387, "campaign", "IsMissionEnabled", "int", "int missionNum", NativeForm.Static, NativeConfidence.Inferred),
        new(388, "campaign", "ActivateMissions", "void", "int flagsAndValue, int activate", NativeForm.Static, NativeConfidence.Verified),
        new(389, "campaign", "ActivateMissionsEq", "void", "int flagsAndValue, int flagsEqValue, int activate", NativeForm.Static, NativeConfidence.Verified),
        new(390, "campaign", "EnableMissions", "void", "int flagsAndValue, int enable", NativeForm.Static, NativeConfidence.Inferred),
        new(391, "campaign", "EnableMissionsEq", "void", "int flagsAndValue, int flagsEqValue, int enable", NativeForm.Static, NativeConfidence.Verified), // only used by 1.0 builds
        new(392, "campaign", "ActivateMission", "void", "int missionNum, int activate", NativeForm.Static, NativeConfidence.Inferred),
        new(393, "campaign", "EnableMission", "void", "int missionNum, int enable", NativeForm.Static, NativeConfidence.Verified),
        new(394, "campaign", "RegisterMission", "void", "int missionNum, string missionLevel, string missionScript, string shortBriefing, int flags, int longitude, int latitude, int distanceToBase1, int distanceToBase2, int distanceToBase3", NativeForm.Static, NativeConfidence.Verified),
        new(395, "campaign", "RegisterMission", "void", "int missionNum, string missionLevel, string missionScript, string shortBriefing, int flags, int longitude, int latitude, int distanceToBase1, int distanceToBase2, int distanceToBase3, int nextMission0", NativeForm.Static, NativeConfidence.Verified),
        new(396, "campaign", "RegisterMission", "void", "int missionNum, string missionLevel, string missionScript, string shortBriefing, int flags, int longitude, int latitude, int distanceToBase1, int distanceToBase2, int distanceToBase3, int nextMission0, int nextMission1", NativeForm.Static, NativeConfidence.Verified),
        new(397, "campaign", "RegisterMission", "void", "int missionNum, string missionLevel, string missionScript, string shortBriefing, int flags, int longitude, int latitude, int distanceToBase1, int distanceToBase2, int distanceToBase3, int nextMission0, int nextMission1, int nextMission2", NativeForm.Static, NativeConfidence.Verified),
        new(398, "campaign", "RegisterMission", "void", "int missionNum, string missionLevel, string missionScript, string shortBriefing, int flags, int longitude, int latitude, int distanceToBase1, int distanceToBase2, int distanceToBase3, int nextMission0, int nextMission1, int nextMission2, int nextMission3", NativeForm.Static, NativeConfidence.Verified),
        new(399, "campaign", "GetCampaignTime", "int", "", NativeForm.Static, NativeConfidence.Verified),
        // ---- mission: methods on the mission object (goals, briefings, timers, players, map points, weather, areas)
        new(604, "mission", "SetConsoleText", "void", "string text, int arg1, int arg2", NativeForm.Method, NativeConfidence.Verified), // format arguments: int or string pointer, see NativeCall.TryGetString
        new(606, "mission", "SetConsoleText", "void", "string text, int arg1", NativeForm.Method, NativeConfidence.Verified), // format arguments: int or string pointer, see NativeCall.TryGetString
        new(686, "mission", "AddBriefing", "void", "string text, int arg1, int arg2, int arg3, int arg4, int arg5", NativeForm.Method, NativeConfidence.Verified), // format arguments: int or string pointer, see NativeCall.TryGetString
        new(702, "mission", "AddBriefing", "void", "string text, int arg1, int arg2, int arg3, int arg4, int arg5", NativeForm.Method, NativeConfidence.Verified), // format arguments: int or string pointer, see NativeCall.TryGetString
        new(710, "mission", "AddBriefing", "void", "string text, int arg1, int arg2, int arg3, int arg4", NativeForm.Method, NativeConfidence.Verified), // format arguments: int or string pointer, see NativeCall.TryGetString
        new(728, "mission", "AddBriefing", "void", "string text, int arg1, int arg2", NativeForm.Method, NativeConfidence.Verified), // format arguments: int or string pointer, see NativeCall.TryGetString
        new(729, "mission", "AddBriefing", "void", "string text, int arg1, int arg2", NativeForm.Method, NativeConfidence.Verified), // format arguments: int or string pointer, see NativeCall.TryGetString
        new(731, "mission", "AddBriefing", "void", "string text, int arg1", NativeForm.Method, NativeConfidence.Verified), // format arguments: int or string pointer, see NativeCall.TryGetString
        new(732, "mission", "AddBriefing", "void", "string text, int arg1", NativeForm.Method, NativeConfidence.Verified), // format arguments: int or string pointer, see NativeCall.TryGetString
        new(733, "mission", "AddBriefing", "void", "string text", NativeForm.Method, NativeConfidence.Verified),
        new(857, "mission", "RegisterGoal", "void", "int goalNum, string text, int arg2, int arg3", NativeForm.Method, NativeConfidence.Verified), // format arguments: int or string pointer, see NativeCall.TryGetString
        new(859, "mission", "RegisterGoal", "void", "int goalNum, string text, int arg2", NativeForm.Method, NativeConfidence.Verified), // format arguments: int or string pointer, see NativeCall.TryGetString
        new(860, "mission", "SetConsoleText", "void", "string text", NativeForm.Method, NativeConfidence.Verified),
        new(861, "mission", "CreateArtefact", "void", "string artefactID, int x, int y, int z, int artefactNumber, int artefactSpecialType", NativeForm.Method, NativeConfidence.Verified),
        new(862, "mission", "RegisterGoal", "void", "int goalNum, string goalText", NativeForm.Method, NativeConfidence.Verified),
        new(863, "mission", "ResourcesLeftInMoney", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(864, "mission", "GetPointZ", "int", "int markNum", NativeForm.Method, NativeConfidence.Verified),
        new(865, "mission", "GetPointY", "int", "int markNum", NativeForm.Method, NativeConfidence.Verified),
        new(866, "mission", "GetPointX", "int", "int markNum", NativeForm.Method, NativeConfidence.Verified),
        new(867, "mission", "PointExist", "int", "int markNum", NativeForm.Method, NativeConfidence.Verified),
        new(868, "mission", "ResourcesPerContainer", "void", "int resourcesPerContainer", NativeForm.Static, NativeConfidence.Verified),
        new(869, "mission", "CallCamera", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(870, "mission", "IsGoalEnabled", "int", "int goalNum", NativeForm.Method, NativeConfidence.Verified),
        new(871, "mission", "EnableMissionGoalsButton", "void", "int enable", NativeForm.Method, NativeConfidence.Inferred),
        new(872, "mission", "EnableEndMissionButton", "void", "int enable, int result", NativeForm.Method, NativeConfidence.Verified),
        new(873, "mission", "EnableEndMissionButton", "void", "int enable", NativeForm.Method, NativeConfidence.Verified),
        new(874, "mission", "GetBottom", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(875, "mission", "GetTop", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(876, "mission", "GetRight", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(877, "mission", "GetLeft", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(878, "mission", "GetUnit", "unitex", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(879, "mission", "GetUnit", "unitex", "int x, int y", NativeForm.Method, NativeConfidence.Inferred),
        new(880, "mission", "HideArea", "void", "int iFFMask, int x, int y, int z, int range", NativeForm.Method, NativeConfidence.Inferred),
        new(881, "mission", "ShowArea", "void", "int iFFMask, int x, int y, int z, int range", NativeForm.Method, NativeConfidence.Verified),
        new(882, "mission", "DamageArea", "void", "int iFFMask, int x, int y, int z, int range", NativeForm.Method, NativeConfidence.Inferred),
        new(883, "mission", "KillArea", "void", "int iFFMask, int x, int y, int z, int range", NativeForm.Method, NativeConfidence.Verified),
        new(884, "mission", "Meteor", "void", "int x, int y, int power", NativeForm.Method, NativeConfidence.Inferred),
        new(885, "mission", "Lighting", "void", "int x, int y, int power", NativeForm.Method, NativeConfidence.Inferred),
        new(886, "mission", "Wind", "void", "int upTime, int constTime, int downTime, int intensity, int alphaAngle", NativeForm.Method, NativeConfidence.Inferred),
        new(887, "mission", "MeteorRain", "void", "int x, int y, int range, int upTime, int constTime, int downTime, int intensity, int power", NativeForm.Method, NativeConfidence.Inferred),
        new(888, "mission", "Storm", "void", "int x, int y, int range, int upTime, int constTime, int downTime, int rainIntensity, int stormIntensity, int stormPower", NativeForm.Method, NativeConfidence.Inferred),
        new(889, "mission", "Snow", "void", "int x, int y, int range, int upTime, int constTime, int downTime, int intensity", NativeForm.Method, NativeConfidence.Verified),
        new(890, "mission", "Rain", "void", "int x, int y, int range, int upTime, int constTime, int downTime, int intensity", NativeForm.Method, NativeConfidence.Verified),
        new(891, "mission", "GetGoalState", "int", "int goalNum", NativeForm.Method, NativeConfidence.Verified),
        new(892, "mission", "SetGoalState", "void", "int goalNum, int state", NativeForm.Method, NativeConfidence.Verified),
        new(893, "mission", "EnableGoal", "void", "int goalNum, int enable", NativeForm.Method, NativeConfidence.Verified),
        new(894, "mission", "GetPlayer", "player", "int playerNum", NativeForm.Method, NativeConfidence.Verified),
        new(895, "mission", "GetMissionTime", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(896, "mission", "EndMission", "void", "int result", NativeForm.Method, NativeConfidence.Verified),
        new(897, "mission", "SetTimer", "void", "int timerNum, int interval", NativeForm.Method, NativeConfidence.Verified),
        new(898, "mission", "EnableNextMission", "void", "int missionNum, int enable", NativeForm.Static, NativeConfidence.Verified),
        new(899, "mission", "GetWorldNum", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(1126, "mission", "SetConsoleTextCol", "void", "int sideColor, string text, int arg2, int arg3, int arg4", NativeForm.Method, NativeConfidence.Verified), // format arguments: int or string pointer, see NativeCall.TryGetString
        new(1224, "mission", "SetTimeDivider", "void", "int divider", NativeForm.Static, NativeConfidence.Verified),
        // No shipped script calls it; Earth2150.exe registers 0x5912F0 as native 1225, which stores the research price divider.
        new(1225, "mission", "SetPriceDivider", "void", "int divider", NativeForm.Static, NativeConfidence.Inferred),
        new(1230, "mission", "SelectUnit", "void", "unitex unit, int addToSelection", NativeForm.Static, NativeConfidence.Verified),
        new(1235, "mission", "CreateArtefact", "void", "string artefactID, int x, int y, int z, int artefactNumber, int artefactSpecialType, int playerNum", NativeForm.Method, NativeConfidence.Verified),
        // ---- player: money, diplomacy, research/build permissions, unit creation and computer-AI configuration
        new(402, "player", "SetMaxAttackFrequency", "void", "int frequency", NativeForm.Method, NativeConfidence.Verified),
        new(403, "player", "ClearPreferenceList", "void", "", NativeForm.Method, NativeConfidence.Inferred),
        new(404, "player", "AddToPreferenceList", "void", "int buildingType", NativeForm.Method, NativeConfidence.Inferred),
        new(405, "player", "ClearMainTargetList", "void", "", NativeForm.Method, NativeConfidence.Inferred),
        new(406, "player", "AddToMainTargetList", "void", "unit target", NativeForm.Method, NativeConfidence.Inferred),
        new(407, "player", "CopyResearches", "void", "player fromPlayer", NativeForm.Method, NativeConfidence.Verified),
        new(408, "player", "EnableStatistics", "void", "int enable", NativeForm.Method, NativeConfidence.Verified),
        new(409, "player", "LoadScript", "void", "string script", NativeForm.Method, NativeConfidence.Verified),
        new(410, "player", "SetNumberOfDefensiveHelicopterPlatoons", "void", "int count", NativeForm.Method, NativeConfidence.Verified),
        new(411, "player", "SetNumberOfDefensiveShipPlatoons", "void", "int count", NativeForm.Method, NativeConfidence.Verified),
        new(412, "player", "SetNumberOfDefensiveTankPlatoons", "void", "int count", NativeForm.Method, NativeConfidence.Verified),
        new(413, "player", "SetNumberOfOffensiveHelicopterPlatoons", "void", "int count", NativeForm.Method, NativeConfidence.Verified),
        new(414, "player", "SetNumberOfOffensiveShipPlatoons", "void", "int count", NativeForm.Method, NativeConfidence.Verified),
        new(415, "player", "SetNumberOfOffensiveTankPlatoons", "void", "int count", NativeForm.Method, NativeConfidence.Verified),
        new(416, "player", "SetMaxShipPlatoonSize", "void", "int size", NativeForm.Method, NativeConfidence.Verified),
        new(417, "player", "SetMaxHelicopterPlatoonSize", "void", "int size", NativeForm.Method, NativeConfidence.Verified),
        new(418, "player", "SetMaxTankPlatoonSize", "void", "int size", NativeForm.Method, NativeConfidence.Verified),
        new(419, "player", "ChooseEnemy", "void", "player enemyPlayer", NativeForm.Method, NativeConfidence.Verified),
        new(420, "player", "RussianAttack", "void", "unit target", NativeForm.Method, NativeConfidence.Inferred),
        new(421, "player", "Attack", "void", "unit target", NativeForm.Method, NativeConfidence.Inferred),
        new(422, "player", "Attack", "void", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(423, "player", "RussianAttack", "void", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(424, "player", "CreateDefaultUnit", "void", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(425, "player", "GetRace", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(426, "player", "CreateUnit", "unitex", "int x, int y, int z, string script, string chasis, string weapon0, string weapon1, string weapon2, string weapon3", NativeForm.Method, NativeConfidence.Inferred),
        new(427, "player", "EnableBuilding", "void", "string buildingID, int enable", NativeForm.Method, NativeConfidence.Verified),
        new(428, "player", "AddResearch", "void", "string researchID", NativeForm.Method, NativeConfidence.Verified),
        new(429, "player", "EnableResearch", "void", "string researchID, int enable", NativeForm.Method, NativeConfidence.Verified),
        new(430, "player", "GetIFFNumber", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(431, "player", "GetIFF", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(432, "player", "SetPointToQuarter", "void", "int pointNum, int x, int y, int z", NativeForm.Method, NativeConfidence.Inferred),
        new(433, "player", "SetPointToAvoid", "void", "int pointNum, int x, int y, int z", NativeForm.Method, NativeConfidence.Inferred),
        new(434, "player", "SetPointToGuard", "void", "int pointNum, int x, int y, int z", NativeForm.Method, NativeConfidence.Inferred),
        new(435, "player", "SetPointToAssemble", "void", "int pointNum, int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(436, "player", "GetMilitaryUnitsLimit", "void", "", NativeForm.Method, NativeConfidence.Inferred),
        new(437, "player", "SetMilitaryUnitsLimit", "void", "int unitsLimit", NativeForm.Method, NativeConfidence.Verified),
        new(438, "player", "EnableMilitaryUnitsLimit", "void", "int enable", NativeForm.Method, NativeConfidence.Verified),
        new(439, "player", "EnableSendingToBase", "void", "int enable", NativeForm.Method, NativeConfidence.Inferred), // only used by 1.0 builds; id inferred
        new(440, "player", "GetMoneySentToOrbit", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(441, "player", "GetMoneySentToBase", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(442, "player", "GetMoneyCollectedByNow", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(443, "player", "GetName", "string", "", NativeForm.Method, NativeConfidence.Verified),
        new(444, "player", "SetName", "void", "string playerName", NativeForm.Method, NativeConfidence.Verified),
        new(445, "player", "DelayedLookAt", "void", "int x, int y, int z, int alpha, int view, int tunnel, int delay, int direction", NativeForm.Method, NativeConfidence.Verified),
        new(446, "player", "LookAt", "void", "int x, int y, int z, int alpha, int view, int tunnel", NativeForm.Method, NativeConfidence.Verified),
        new(447, "player", "Victory", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(448, "player", "Defeat", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(449, "player", "IsPointLocated", "int", "int x, int y", NativeForm.Method, NativeConfidence.Inferred),
        new(450, "player", "IsPointLocated", "int", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(451, "player", "GetStartingPointY", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(452, "player", "GetStartingPointX", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(453, "player", "EnableAIFeatures2", "void", "int flags, int enable", NativeForm.Method, NativeConfidence.Verified),
        new(454, "player", "EnableAIFeatures", "void", "int flags, int enable", NativeForm.Method, NativeConfidence.Verified),
        new(455, "player", "EnableAI", "void", "int enable", NativeForm.Method, NativeConfidence.Verified),
        new(456, "player", "GetNumberOfBuildings", "int", "int x, int y, int range", NativeForm.Method, NativeConfidence.Inferred), // documented as not implemented
        new(457, "player", "GetNumberOfBuildings", "int", "int buildingType", NativeForm.Method, NativeConfidence.Verified),
        new(458, "player", "GetNumberOfBuildings", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(459, "player", "GetNumberOfUnits", "int", "int x, int y, int range", NativeForm.Method, NativeConfidence.Inferred), // documented as not implemented
        new(460, "player", "GetNumberOfUnits", "int", "int unitFlags", NativeForm.Method, NativeConfidence.Verified),
        new(461, "player", "GetNumberOfUnits", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(462, "player", "GiveTo", "void", "player player, unit unit", NativeForm.Method, NativeConfidence.Inferred),
        new(463, "player", "GiveAllBuildingsTo", "void", "player player, int x, int y, int range", NativeForm.Method, NativeConfidence.Inferred), // documented as not implemented
        new(464, "player", "GiveAllBuildingsTo", "void", "player player", NativeForm.Method, NativeConfidence.Verified),
        new(465, "player", "GiveAllUnitsTo", "void", "player player, int x, int y, int range", NativeForm.Method, NativeConfidence.Inferred), // documented as not implemented
        new(466, "player", "GiveAllUnitsTo", "void", "player player", NativeForm.Method, NativeConfidence.Verified),
        new(467, "player", "GetScriptUnit", "unitex", "int unitIndex", NativeForm.Method, NativeConfidence.Verified),
        new(468, "player", "SetScriptUnit", "void", "int unitIndex, unitex unit", NativeForm.Method, NativeConfidence.Verified),
        new(469, "player", "GetScriptData", "int", "int dataIndex", NativeForm.Method, NativeConfidence.Verified),
        new(470, "player", "SetScriptData", "void", "int dataIndex, int dataValue", NativeForm.Method, NativeConfidence.Verified),
        new(471, "player", "SetAlly", "void", "player newAllyPlayer", NativeForm.Method, NativeConfidence.Verified),
        new(472, "player", "SetNeutral", "void", "player newNeutralPlayer", NativeForm.Method, NativeConfidence.Verified),
        new(473, "player", "SetEnemy", "void", "player newEnemyPlayer", NativeForm.Method, NativeConfidence.Verified),
        new(474, "player", "GetMoney", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(475, "player", "SetMoney", "void", "int money", NativeForm.Method, NativeConfidence.Verified),
        new(476, "player", "AddMoney", "void", "int money", NativeForm.Method, NativeConfidence.Verified),
        new(1003, "player", "GetMoneyFromFinishedMissions", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(1004, "player", "IsNeutral", "int", "player player", NativeForm.Method, NativeConfidence.Inferred),
        new(1005, "player", "IsAlly", "int", "player player", NativeForm.Method, NativeConfidence.Verified),
        new(1007, "player", "IsAlive", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(1136, "player", "CreateUnitEx", "unitex", "int x, int y, int z, string script, string chasis, string weapon0, string weapon1, string weapon2, string weapon3", NativeForm.Method, NativeConfidence.Verified),
        new(1227, "player", "SetAllowGiveUnits", "void", "int set", NativeForm.Method, NativeConfidence.Verified),
        new(1228, "player", "CreateUnitEx", "unitex", "int x, int y, int z, string script, string chasis, string weapon0, string weapon1, string weapon2, string weapon3, int shieldUpdateNum", NativeForm.Method, NativeConfidence.Verified),
        new(1233, "player", "SetAllowGiveMoney", "void", "int set", NativeForm.Method, NativeConfidence.Verified),
        // ---- commandobject: shared by unit and platoon scripts
        new(1231, "commandobject", "ChangedCommandValue", "void", "", NativeForm.Method, NativeConfidence.Verified),
        // ---- unit: methods on the script's own unit (state, movement calls, targeting, order queue, supply)
        new(14, "unit", "InPlatoon", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(23, "unit", "GetFoundSupplyCenterPlaceZ", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(24, "unit", "GetFoundSupplyCenterPlaceY", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(25, "unit", "GetFoundSupplyCenterPlaceX", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(26, "unit", "FindSupplyCenterPlace", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(27, "unit", "IsAllowingWithdraw", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(28, "unit", "AllowScriptWithdraw", "void", "int allow", NativeForm.Method, NativeConfidence.Verified),
        new(29, "unit", "FindClosestEnemyUnitOrBuilding", "unit", "int targetType", NativeForm.Method, NativeConfidence.Verified),
        new(30, "unit", "FindClosestEnemyEx", "unit", "int targetType", NativeForm.Method, NativeConfidence.Inferred),
        new(31, "unit", "FindClosestEnemy", "unit", "", NativeForm.Method, NativeConfidence.Verified),
        new(32, "unit", "EndEnumTargetsArray", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(33, "unit", "GetNextTarget", "unit", "", NativeForm.Method, NativeConfidence.Verified),
        new(34, "unit", "StartEnumTargetsArray", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(35, "unit", "GetTargetsCount", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(36, "unit", "SortFoundTargetsArray", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(37, "unit", "BuildTargetsArray", "void", "int targetType, int sideSelection, int destinationSelection", NativeForm.Method, NativeConfidence.Verified),
        new(38, "unit", "FindTarget", "unit", "int targetType, int sideSelection, int kindSelection, int destinationSelection", NativeForm.Method, NativeConfidence.Verified),
        new(39, "unit", "GetAngleToPoint", "int", "int x, int y, int z", NativeForm.Method, NativeConfidence.Inferred),
        new(40, "unit", "GetAngleToTarget", "int", "unit target", NativeForm.Method, NativeConfidence.Inferred),
        new(41, "unit", "SetTargetObject", "void", "unit target", NativeForm.Method, NativeConfidence.Verified),
        new(42, "unit", "ClearAttacker", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(43, "unit", "GetAttacker", "unit", "", NativeForm.Method, NativeConfidence.Verified),
        new(44, "unit", "SendSupplyRequest", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(45, "unit", "IsFreePoint", "int", "int x, int y, int z", NativeForm.Method, NativeConfidence.Inferred),
        new(46, "unit", "SetLightsMode", "void", "int mode", NativeForm.Method, NativeConfidence.Verified),
        new(56, "unit", "IsDisabled", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(57, "unit", "IsLive", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(58, "unit", "IsGettingSupply", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(60, "unit", "CallGetFlyingSupply", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(61, "unit", "CallTurnToAngle", "void", "int alphaAngle", NativeForm.Method, NativeConfidence.Verified),
        new(62, "unit", "CallLand", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(64, "unit", "CallMoveInsideObject", "void", "unit target", NativeForm.Method, NativeConfidence.Verified),
        new(66, "unit", "CallMoveOneField", "void", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(68, "unit", "CallMoveLowToPoint", "void", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(69, "unit", "CallMoveAndLandToPointForce", "void", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(71, "unit", "CallMoveToPointForce", "void", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(72, "unit", "CallMoveToPoint", "void", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(73, "unit", "DistanceTo", "int", "int x, int y", NativeForm.Method, NativeConfidence.Verified),
        new(74, "unit", "GetWorldBottom", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(75, "unit", "GetWorldRight", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(76, "unit", "GetWorldTop", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(77, "unit", "GetWorldLeft", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(78, "unit", "IsVisible", "int", "unit target", NativeForm.Method, NativeConfidence.Inferred),
        new(79, "unit", "IsAlliance", "int", "unit target", NativeForm.Method, NativeConfidence.Inferred),
        new(80, "unit", "IsNeutral", "int", "unit target", NativeForm.Method, NativeConfidence.Inferred),
        new(81, "unit", "IsEnemy", "int", "unit target", NativeForm.Method, NativeConfidence.Verified),
        new(82, "unit", "IsContainerInPoint", "int", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(83, "unit", "GetResourcesCount", "int", "int x, int y, int z", NativeForm.Method, NativeConfidence.Inferred),
        new(84, "unit", "IsResourceInPoint", "int", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(85, "unit", "IsBlackFog", "int", "int x, int y, int z", NativeForm.Method, NativeConfidence.Inferred),
        new(86, "unit", "GetPlayerSideColor", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(87, "unit", "GetSideColor", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(88, "unit", "HaveEmptyCall", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(89, "unit", "NextCommand", "void", "int prevCommandStatus", NativeForm.Method, NativeConfidence.Verified),
        new(90, "unit", "IsFroozen", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(91, "unit", "CallFreeze", "void", "int freezeTicks", NativeForm.Method, NativeConfidence.Verified),
        new(99, "unit", "IsHelicopter", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(1239, "unit", "IsOnWorkingSupplyCenter", "int", "", NativeForm.Method, NativeConfidence.Verified),
        // ---- names documented for both unit and unitex
        new(54, "unit/unitex", "GetMaxHP", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(55, "unit/unitex", "GetHP", "int", "", NativeForm.Method, NativeConfidence.Verified),
        // ---- names documented for both platoon and unit
        new(51, "platoon/unit", "GetLocationZ", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(52, "platoon/unit", "GetLocationY", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(53, "platoon/unit", "GetLocationX", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(59, "platoon/unit", "IsMoving", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(63, "platoon/unit", "CallStopMoving", "void", "", NativeForm.Method, NativeConfidence.Verified),
        // ---- names documented for both player and unit
        new(103, "player/unit", "GetIFFNumber", "int", "", NativeForm.Method, NativeConfidence.Verified),
        // ---- unitex: external control of a unit from mission/player scripts
        new(983, "unitex", "ChangePlayer", "void", "player newPlayer", NativeForm.Method, NativeConfidence.Verified),
        new(984, "unitex", "IsInWorld", "int", "int worldNum", NativeForm.Method, NativeConfidence.Verified),
        // ---- tank: cannon control
        new(111, "tank", "GetAmmoCount", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(112, "tank", "HaveCannonsMissingAmmo", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(113, "tank", "CanCannonTurnFullAngle", "int", "int cannonNum", NativeForm.Method, NativeConfidence.Inferred),
        new(114, "tank", "GetCannonAngleToPoint", "int", "int cannonNum, int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(115, "tank", "GetCannonAngleToTarget", "int", "int cannonNum, unit target", NativeForm.Method, NativeConfidence.Verified),
        new(116, "tank", "CanCannonFireToAircraft", "int", "int cannonNum", NativeForm.Method, NativeConfidence.Verified),
        new(117, "tank", "CannonRequiresSupply", "int", "int cannonNum", NativeForm.Method, NativeConfidence.Verified),
        new(118, "tank", "StopCannonFire", "void", "int cannonNum", NativeForm.Method, NativeConfidence.Verified),
        new(119, "tank", "SetCannonFireMode", "void", "int cannonNum, int fireMode", NativeForm.Method, NativeConfidence.Verified),
        new(120, "tank", "IsPointInCannonRange", "int", "int cannonNum, int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(121, "tank", "IsTargetInCannonRange", "int", "int cannonNum, unit target", NativeForm.Method, NativeConfidence.Verified),
        new(122, "tank", "CannonFireGround", "void", "int cannonNum, int x, int y, int z, int shootCount", NativeForm.Method, NativeConfidence.Verified),
        new(123, "tank", "CannonFireToTarget", "void", "int cannonNum, unit target, int shootCount", NativeForm.Method, NativeConfidence.Verified),
        new(124, "tank", "GetCannonSightRange", "int", "int cannonNum", NativeForm.Method, NativeConfidence.Inferred),
        new(125, "tank", "GetCannonShootRange", "int", "int cannonNum", NativeForm.Method, NativeConfidence.Verified),
        new(126, "tank", "GetCannonType", "int", "int cannonNum", NativeForm.Method, NativeConfidence.Verified),
        new(127, "tank", "GetCannonsCount", "int", "", NativeForm.Method, NativeConfidence.Verified),
        // ---- sapper: mine laying
        new(138, "sapper", "IsCurrentMineArea", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(139, "sapper", "NextMinePoint", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(140, "sapper", "GetCurrMinePointZ", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(141, "sapper", "GetCurrMinePointY", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(142, "sapper", "GetCurrMinePointX", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(143, "sapper", "HaveMinePoints", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(144, "sapper", "ResetMinePoints", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(145, "sapper", "AddMinePoint", "int", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(146, "sapper", "AddMineLine", "int", "int x1, int y1, int z1, int x2, int y2, int z2", NativeForm.Method, NativeConfidence.Verified),
        new(147, "sapper", "AddMineAreaFar", "int", "int x1, int y1, int z1, int x2, int y2, int z2", NativeForm.Method, NativeConfidence.Verified),
        new(148, "sapper", "AddMineAreaMedium", "int", "int x1, int y1, int z1, int x2, int y2, int z2", NativeForm.Method, NativeConfidence.Verified),
        new(149, "sapper", "AddMineAreaClose", "int", "int x1, int y1, int z1, int x2, int y2, int z2", NativeForm.Method, NativeConfidence.Verified),
        new(150, "sapper", "IsGoodPointForMine", "int", "int x, int y, int z", NativeForm.Method, NativeConfidence.Inferred),
        new(151, "sapper", "GetMinesCount", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(152, "sapper", "HaveMines", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(153, "sapper", "IsPuttingMine", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(154, "sapper", "CallPutMine", "void", "", NativeForm.Method, NativeConfidence.Verified),
        // ---- harvester: resource harvesting cycle
        new(159, "harvester", "FindHarvesterRefineryBuilding", "unit", "", NativeForm.Method, NativeConfidence.Verified),
        new(160, "harvester", "GetFoundResourceZ", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(161, "harvester", "GetFoundResourceY", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(162, "harvester", "GetFoundResourceX", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(163, "harvester", "FindResource", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(164, "harvester", "HaveSomeResources", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(165, "harvester", "HaveFullResources", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(166, "harvester", "GetHarvesterBuildingPutLocationZ", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(167, "harvester", "GetHarvesterBuildingPutLocationY", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(168, "harvester", "GetHarvesterBuildingPutLocationX", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(169, "harvester", "InvalidateCurrentHarvestPoint", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(170, "harvester", "SetCurrentHarvestPoint", "void", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(171, "harvester", "GetHarvesterBuilding", "unit", "", NativeForm.Method, NativeConfidence.Verified),
        new(172, "harvester", "SetHarvesterBuilding", "int", "unit building", NativeForm.Method, NativeConfidence.Verified),
        new(173, "harvester", "IsPuttingResource", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(174, "harvester", "IsHarvesting", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(175, "harvester", "CallPutResource", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(176, "harvester", "CallHarvest", "void", "", NativeForm.Method, NativeConfidence.Verified),
        // ---- carrier: container transport cycle
        new(180, "carrier", "FindSingleContainer", "unit", "", NativeForm.Method, NativeConfidence.Verified),
        new(181, "carrier", "FindContainerTransportBaseBuilding", "unit", "", NativeForm.Method, NativeConfidence.Inferred),
        new(182, "carrier", "FindContainerRefineryBuilding", "unit", "", NativeForm.Method, NativeConfidence.Verified),
        new(183, "carrier", "FindContainerMineBuilding", "unit", "", NativeForm.Method, NativeConfidence.Verified),
        new(184, "carrier", "GetContainerTakeLocationZ", "int", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(185, "carrier", "GetContainerTakeLocationY", "int", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(186, "carrier", "GetContainerTakeLocationX", "int", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(187, "carrier", "GetDestinationBuildingPutLocationZ", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(188, "carrier", "GetDestinationBuildingPutLocationY", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(189, "carrier", "GetDestinationBuildingPutLocationX", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(190, "carrier", "GetDestinationBuilding", "unit", "", NativeForm.Method, NativeConfidence.Verified),
        new(191, "carrier", "SetDestinationBuilding", "int", "unit building", NativeForm.Method, NativeConfidence.Verified),
        new(192, "carrier", "GetSourceBuildingTakeLocationZ", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(193, "carrier", "GetSourceBuildingTakeLocationY", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(194, "carrier", "GetSourceBuildingTakeLocationX", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(195, "carrier", "GetSourceBuilding", "unit", "", NativeForm.Method, NativeConfidence.Verified),
        new(196, "carrier", "SetSourceBuilding", "int", "unit building", NativeForm.Method, NativeConfidence.Verified),
        new(197, "carrier", "HaveContainer", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(198, "carrier", "IsPuttingContainer", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(199, "carrier", "IsGettingContainer", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(200, "carrier", "CallGetSingleContainer", "void", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(201, "carrier", "CallPutContainer", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(202, "carrier", "CallGetContainer", "void", "", NativeForm.Method, NativeConfidence.Verified),
        // ---- repairer: repair / convert / repaint / upgrade
        new(206, "repairer", "SetUpgradeShield", "void", "int notUpgrade", NativeForm.Method, NativeConfidence.Verified),
        new(207, "repairer", "SetUpgradeChasis", "void", "int notUpgrade", NativeForm.Method, NativeConfidence.Verified),
        new(208, "repairer", "SetUpgradeWeapons", "void", "int notUpgrade", NativeForm.Method, NativeConfidence.Verified),
        new(209, "repairer", "SetRepaintSideColor", "int", "int sideColor", NativeForm.Method, NativeConfidence.Verified),
        new(210, "repairer", "GetOperateOnTargetLocationZ", "int", "unit target", NativeForm.Method, NativeConfidence.Verified),
        new(211, "repairer", "GetOperateOnTargetLocationY", "int", "unit target", NativeForm.Method, NativeConfidence.Verified),
        new(212, "repairer", "GetOperateOnTargetLocationX", "int", "unit target", NativeForm.Method, NativeConfidence.Verified),
        new(213, "repairer", "IsGoodPointForOperateOnTarget", "int", "unit target, int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(214, "repairer", "IsInGoodPointForOperateOnTarget", "int", "unit target", NativeForm.Method, NativeConfidence.Verified),
        new(215, "repairer", "CanBeUpgraded", "int", "unit target", NativeForm.Method, NativeConfidence.Verified),
        new(216, "repairer", "CanBeRepainted", "int", "unit target", NativeForm.Method, NativeConfidence.Verified),
        new(217, "repairer", "CanBeConverted", "int", "unit target", NativeForm.Method, NativeConfidence.Verified),
        new(218, "repairer", "CanBeRepaired", "int", "unit target", NativeForm.Method, NativeConfidence.Verified),
        new(219, "repairer", "CanUpgrade", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(220, "repairer", "CanRepaint", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(221, "repairer", "CanConvertBuildings", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(222, "repairer", "CanConvertTanks", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(223, "repairer", "CanRepairBuildings", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(224, "repairer", "CanRepairTanks", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(225, "repairer", "IsUpgrading", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(226, "repairer", "IsRepainting", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(227, "repairer", "IsConverting", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(228, "repairer", "IsRepairing", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(229, "repairer", "CallUpgrade", "void", "unit target", NativeForm.Method, NativeConfidence.Verified),
        new(231, "repairer", "CallConvert", "void", "unit target", NativeForm.Method, NativeConfidence.Verified),
        new(232, "repairer", "CallRepair", "void", "unit target", NativeForm.Method, NativeConfidence.Verified),
        // ---- supplier: ammunition supply cycle
        new(236, "supplier", "FindSupplyCenter", "unit", "", NativeForm.Method, NativeConfidence.Verified),
        new(237, "supplier", "CheckCurrentPutSupplyLocation", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(238, "supplier", "IsInGoodCurrentPutSupplyLocation", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(239, "supplier", "GetCurrentPutSupplyPositionZ", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(240, "supplier", "GetCurrentPutSupplyPositionY", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(241, "supplier", "GetCurrentPutSupplyPositionX", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(242, "supplier", "NextObjectForSupply", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(243, "supplier", "WasCurrentObjectSupplied", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(244, "supplier", "CanCurrentObjectBeSupplied", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(245, "supplier", "GetCurrentObjectForSupply", "unit", "", NativeForm.Method, NativeConfidence.Inferred),
        new(246, "supplier", "GetSupplyCenterAssemblyPositionZ", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(247, "supplier", "GetSupplyCenterAssemblyPositionY", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(248, "supplier", "GetSupplyCenterAssemblyPositionX", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(249, "supplier", "GetSupplyCenterLoadPositionZ", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(250, "supplier", "GetSupplyCenterLoadPositionY", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(251, "supplier", "GetSupplyCenterLoadPositionX", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(252, "supplier", "GetSupplyCenterBuilding", "unit", "", NativeForm.Method, NativeConfidence.Verified),
        new(253, "supplier", "SetSupplyCenterBuilding", "int", "unit building", NativeForm.Method, NativeConfidence.Verified),
        new(254, "supplier", "HaveObjectsForSupply", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(255, "supplier", "IsPuttingAmmo", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(256, "supplier", "IsLoadingAmmo", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(257, "supplier", "CallPutAmmo", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(258, "supplier", "CallLoadAmmo", "void", "", NativeForm.Method, NativeConfidence.Verified),
        // ---- builder: buildings and terrain elements
        new(262, "builder", "NextElementPoint", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(263, "builder", "HaveElementsForBuild", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(264, "builder", "GetCurrentElementZ", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(265, "builder", "GetCurrentElementY", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(266, "builder", "GetCurrentElementX", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(267, "builder", "RemoveAllElements", "void", "", NativeForm.Method, NativeConfidence.Inferred),
        new(268, "builder", "IsGoodElementPointForBuild", "int", "int x, int y, int z", NativeForm.Method, NativeConfidence.Inferred),
        new(269, "builder", "AddElementPoint", "int", "int x, int y, int z", NativeForm.Method, NativeConfidence.Inferred),
        new(270, "builder", "AddElementsLine", "int", "int x1, int y1, int z1, int x2, int y2, int z2", NativeForm.Method, NativeConfidence.Verified),
        new(271, "builder", "GetCurrentBuildLocationZ", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(272, "builder", "GetCurrentBuildLocationY", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(273, "builder", "GetCurrentBuildLocationX", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(274, "builder", "IsGoodPointForCurrentBuild", "int", "int x, int y, int z", NativeForm.Method, NativeConfidence.Inferred),
        new(275, "builder", "IsInGoodPointForCurrentBuild", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(276, "builder", "GetCurrentBuildType", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(277, "builder", "SetBuildTypeBuildElements", "void", "int buildType", NativeForm.Method, NativeConfidence.Verified),
        new(278, "builder", "SetBuildTypeBuildBuilding", "void", "int x, int y, int z, int alphaAngle, int buildingID", NativeForm.Method, NativeConfidence.Verified),
        new(279, "builder", "IsBuildWorking", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(280, "builder", "CallBuildCurrentElement", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(281, "builder", "CallBuildBuilding", "void", "", NativeForm.Method, NativeConfidence.Verified),
        // ---- platoon: per-member unit/tank functions, formation and membership
        new(285, "platoon", "GetType", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(286, "platoon", "SwapUnits", "void", "int one, int two", NativeForm.Method, NativeConfidence.Inferred),
        new(287, "platoon", "Turn", "void", "int angle", NativeForm.Method, NativeConfidence.Verified),
        new(288, "platoon", "EnableFeatures", "void", "int flags, int enable", NativeForm.Method, NativeConfidence.Verified),
        new(289, "platoon", "InPlatoon", "int", "unit unit", NativeForm.Method, NativeConfidence.Inferred),
        new(290, "platoon", "SetLeader", "void", "int unit", NativeForm.Method, NativeConfidence.Verified),
        new(291, "platoon", "GetPositionY", "int", "int unit", NativeForm.Method, NativeConfidence.Inferred),
        new(292, "platoon", "GetPositionX", "int", "int unit", NativeForm.Method, NativeConfidence.Inferred),
        new(293, "platoon", "SetPosition", "void", "int unit, int dx, int dy", NativeForm.Method, NativeConfidence.Verified),
        new(294, "platoon", "GetUnit", "punit", "int arg0", NativeForm.Method, NativeConfidence.Verified),
        new(295, "platoon", "GetUnitsCount", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(296, "platoon", "GetCannonAngleToPoint", "int", "int unit, int cannonNum, int x, int y, int z", NativeForm.Method, NativeConfidence.Inferred),
        new(297, "platoon", "GetCannonAngleToTarget", "int", "int unit, int cannonNum, unit target", NativeForm.Method, NativeConfidence.Inferred),
        new(298, "platoon", "ClearAttacker", "void", "int unit", NativeForm.Method, NativeConfidence.Verified),
        new(299, "platoon", "GetAttacker", "unit", "int unit", NativeForm.Method, NativeConfidence.Verified),
        new(300, "platoon", "IsFrozen", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(305, "platoon", "CallStopMoving", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(306, "platoon", "IsMoving", "int", "", NativeForm.Method, NativeConfidence.Verified),
        new(307, "platoon", "CallMoveToPoint", "void", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(308, "platoon", "RemoveUnitFromPlatoon", "void", "unit unitToRemove", NativeForm.Method, NativeConfidence.Verified),
        new(309, "platoon", "AddUnitToPlatoon", "void", "unit unitToAdd", NativeForm.Method, NativeConfidence.Verified),
        new(310, "platoon", "SetLightsMode", "void", "int unit, int lightsMode", NativeForm.Method, NativeConfidence.Verified),
        new(311, "platoon", "SendSupplyRequest", "void", "int unit", NativeForm.Method, NativeConfidence.Verified),
        new(312, "platoon", "StopCannonFire", "void", "int unit, int cannonNum", NativeForm.Method, NativeConfidence.Inferred),
        new(313, "platoon", "SetCannonFireMode", "void", "int unit, int cannonNum, int mode", NativeForm.Method, NativeConfidence.Verified),
        new(314, "platoon", "IsPointInCannonRange", "int", "int unit, int cannonNum, int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(315, "platoon", "IsTargetInCannonRange", "int", "int unit, int cannonNum, unit target", NativeForm.Method, NativeConfidence.Verified),
        new(316, "platoon", "CannonFireGround", "void", "int unit, int cannonNum, int x, int y, int z, int shootCount", NativeForm.Method, NativeConfidence.Verified),
        new(317, "platoon", "CannonFireToTarget", "void", "int unit, int cannonNum, unit target, int shootCount", NativeForm.Method, NativeConfidence.Verified),
        new(318, "platoon", "GetCannonSightRange", "int", "int unit, int cannonNum", NativeForm.Method, NativeConfidence.Inferred),
        new(319, "platoon", "GetCannonShootRange", "int", "int unit, int cannonNum", NativeForm.Method, NativeConfidence.Inferred),
        new(320, "platoon", "GetCannonType", "int", "int unit, int cannonNum", NativeForm.Method, NativeConfidence.Inferred),
        new(321, "platoon", "GetCannonsCount", "int", "int unit", NativeForm.Method, NativeConfidence.Inferred),
        new(322, "platoon", "Dispose", "void", "", NativeForm.Method, NativeConfidence.Verified),
        new(323, "platoon", "KeepFormation", "void", "int keep", NativeForm.Method, NativeConfidence.Inferred),
        new(324, "platoon", "FindClosestEnemyEx", "unit", "int unit, int targetType", NativeForm.Method, NativeConfidence.Inferred),
        new(325, "platoon", "FindClosestEnemy", "unit", "int unit", NativeForm.Method, NativeConfidence.Inferred),
        new(326, "platoon", "EndEnumTargetsArray", "void", "int unit", NativeForm.Method, NativeConfidence.Inferred),
        new(327, "platoon", "GetNextTarget", "unit", "int unit", NativeForm.Method, NativeConfidence.Inferred),
        new(328, "platoon", "StartEnumTargetsArray", "int", "int unit", NativeForm.Method, NativeConfidence.Inferred),
        new(329, "platoon", "GetTargetsCount", "int", "int unit", NativeForm.Method, NativeConfidence.Inferred),
        new(330, "platoon", "SortFoundTargetsArray", "void", "int unit", NativeForm.Method, NativeConfidence.Inferred),
        new(331, "platoon", "BuildTargetsArray", "void", "int unit, int targetType, int sideSelection, int destinationSelection", NativeForm.Method, NativeConfidence.Inferred),
        new(332, "platoon", "FindTarget", "unit", "int unit, int targetType, int sideSelection, int kindSelection, int destinationSelection", NativeForm.Method, NativeConfidence.Verified),
        new(333, "platoon", "HaveShadow", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(334, "platoon", "HaveScreamer", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(335, "platoon", "HaveRadar", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(336, "platoon", "HaveBanner", "int", "", NativeForm.Method, NativeConfidence.Inferred),
        new(337, "platoon", "DistanceTo", "int", "int x, int y", NativeForm.Method, NativeConfidence.Verified),
        new(348, "platoon", "NextCommand", "void", "int prevCommandStatus", NativeForm.Method, NativeConfidence.Verified),
        // ---- punit: orders to a platoon member
        new(979, "punit", "CommandMove", "void", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(1202, "punit", "CommandEnter", "void", "unit buildingOrUnitsTransporter", NativeForm.Method, NativeConfidence.Verified),
        new(1203, "punit", "CommandSetContainerDestination", "void", "unit refineryOrTransportBase", NativeForm.Method, NativeConfidence.Inferred),
        new(1204, "punit", "CommandGetSingleContainer", "void", "unit container", NativeForm.Method, NativeConfidence.Inferred),
        new(1205, "punit", "CommandSetContainerSource", "void", "unit buildingMine", NativeForm.Method, NativeConfidence.Inferred),
        new(1206, "punit", "CommandUpgrade", "void", "unit target", NativeForm.Method, NativeConfidence.Inferred),
        new(1207, "punit", "CommandRepaint", "void", "unit target", NativeForm.Method, NativeConfidence.Inferred),
        new(1208, "punit", "CommandConvert", "void", "unit target", NativeForm.Method, NativeConfidence.Inferred),
        new(1209, "punit", "CommandRepair", "void", "unit target", NativeForm.Method, NativeConfidence.Inferred),
        new(1210, "punit", "CommandSetHarvestPoint", "void", "int x, int y, int z", NativeForm.Method, NativeConfidence.Inferred),
        new(1211, "punit", "CommandPatrol", "void", "int x, int y, int z", NativeForm.Method, NativeConfidence.Inferred),
        new(1212, "punit", "CommandHoldPosition", "void", "", NativeForm.Method, NativeConfidence.Inferred),
        new(1213, "punit", "CommandEscort", "void", "unit escortTarget", NativeForm.Method, NativeConfidence.Inferred),
        new(1214, "punit", "CommandAttackOnPoint", "void", "int x, int y, int z", NativeForm.Method, NativeConfidence.Inferred),
        new(1215, "punit", "CommandAttack", "void", "unit target", NativeForm.Method, NativeConfidence.Verified),
        new(1216, "punit", "CommandMove", "void", "int x, int y, int z", NativeForm.Method, NativeConfidence.Verified),
        new(1217, "punit", "CommandLand", "void", "", NativeForm.Method, NativeConfidence.Inferred),
        new(1218, "punit", "CommandStop", "void", "", NativeForm.Method, NativeConfidence.Verified),
        // ---- not in the SDK reference (behaviour inferred from use)
        new(70, "?", "CallMoveAndLandToPoint", "int", "int arg0, int arg1, int arg2", NativeForm.Method, NativeConfidence.Verified), // undocumented; arity and form from shipped scripts
        new(230, "?", "CallRepaint", "int", "int arg0, int arg1", NativeForm.Method, NativeConfidence.Verified), // undocumented; arity and form from shipped scripts
        new(1236, "?", "IsPlayer", "int", "int arg0", NativeForm.Static, NativeConfidence.Verified), // undocumented; arity and form from shipped scripts
    ];
}
