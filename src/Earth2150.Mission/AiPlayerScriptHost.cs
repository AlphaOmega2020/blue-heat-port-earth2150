using Earth2150.Scripting;
using Earth2150.Simulation;

namespace Earth2150.Mission;

/// <summary>
/// Natives of a computer-player configuration script (<see cref="AiPlayerScript"/>) where no mission script runs
/// (skirmish): the player methods those scripts call (name, race, side number, money, military unit limit, research,
/// and the AI configuration of <see cref="AiConfigNatives"/>) on the owning player. Inside missions the mission host
/// (<see cref="MissionScriptHost"/>) serves them instead, with the same results. Unknown natives return 0 and are
/// counted in <see cref="Missing"/>.
/// </summary>
public sealed class AiPlayerScriptHost(SimWorld world, int race) : IScriptHost
{
    private readonly SortedDictionary<string, int> _missing = new(StringComparer.Ordinal);

    public SimWorld World { get; } = world;

    /// <summary>The player's race as the scripts number it (GetRace): 1 UCS, 2 ED, 3 LC.</summary>
    public int Race { get; } = race;

    /// <summary>Natives the host does not serve, with their call counts (diagnostics).</summary>
    public IReadOnlyDictionary<string, int> Missing => _missing;

    public int CallNative(in NativeCall c)
    {
        if (c.Function.HasThis && MissionHandles.IsPlayer(c.This) && PlayerMethod(c, MissionHandles.PlayerOf(c.This), out var result))
            return result;
        _missing[c.Name] = _missing.GetValueOrDefault(c.Name) + 1;
        return c.Function.ReturnsString ? c.ReturnString(string.Empty) : 0;
    }

    private bool PlayerMethod(in NativeCall c, int p, out int result)
    {
        result = 0;
        var script = World.Scripting.Player(p);
        if (AiConfigNatives.TryHandle(c, script, out result))
            return true;
        switch (c.Name)
        {
            case "SetName":
                script.Name = c.GetStringOrNull(0);
                return true;
            case "GetRace":
                result = Race;
                return true;
            case "GetIFFNumber":
                result = p;
                return true;
            case "GetIFF":
                result = 1 << (p & 31);
                return true;
            case "GetMoney":
                result = World.Player(p).Money;
                return true;
            case "SetMoney":
                World.SetMoney(p, c.Arg(0));
                return true;
            case "AddMoney":
                World.SetMoney(p, World.Player(p).Money + c.Arg(0));
                return true;
            case "EnableMilitaryUnitsLimit":
                script.MilitaryUnitsLimitEnabled = c.Arg(0) != 0;
                return true;
            case "SetMilitaryUnitsLimit":
                script.MilitaryUnitsLimit = c.Arg(0);
                return true;
            case "GetMilitaryUnitsLimit":
                result = script.MilitaryUnitsLimit;
                return true;
            case "AddResearch":
                if (!World.ScriptGrantResearch(p, c.GetString(0)))
                    _missing[$"research {c.GetString(0)}"] = _missing.GetValueOrDefault($"research {c.GetString(0)}") + 1;
                return true;
            case "EnableResearch":
                World.ScriptSetResearchEnabled(p, c.GetString(0), c.Arg(1) != 0);
                return true;
            default:
                return false;
        }
    }
}
