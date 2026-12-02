using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Rules a game is launched with where the original and the port's own choices differ (the main menu's switch
/// "Spielweise: Original / Blue Heat Port", docs/ROADMAP.md "Original or Blue Heat Port"). They are launch settings:
/// skirmish setups carry them (<c>rules=</c>), so saves, replays and the network start message give every peer the
/// host's; campaign and level launches carry them in their saves. None set is how the simulation behaved before the
/// switch (and what tests and direct <c>--level</c> starts get unless asked). The original's military unit limit is the
/// separate <see cref="SimWorld.OriginalUnitLimit"/>.
/// </summary>
[Flags]
public enum PlayRules
{
    None = 0,
    // 1 was SolarDayNight: solar plants and cells follow the game's clock in every game since 2026-12-02
    // (SimWorld.SolarDaylight); "solar" in a setup or save is still read and means nothing.
    /// <summary>
    /// A repair step mends either the hull or the electronics, hull first and electronics first in turn, and the repair
    /// ends at full health with the electronics at or below half the DisableResist (0x40FF20). Original.
    /// </summary>
    AlternatingRepair = 2,
    /// <summary>
    /// The human players' ground combat units start with the "Profi" script (units\AdvancedTank) instead of "Normal",
    /// level units too unless a mission script sets their script. Blue Heat Port.
    /// </summary>
    ProfiScripts = 4,
    /// <summary>
    /// Skirmish and multiplayer with a human player: computer players that are not allies regard each other as neutral
    /// (the original's ai2NeutralAI, on unless the Arena game type clears it), so they fight the humans. Applied once
    /// when the level is set up (World.LevelLoader); the main menu's battle and Arena never get it. Original.
    /// </summary>
    NeutralComputers = 8,
    /// <summary>
    /// A computer player may accept a human player's alliance offer (the original's computer players reject every one,
    /// RejectAlliance): see <see cref="SimWorld.AcceptsAllianceFrom"/>. Blue Heat Port.
    /// </summary>
    ComputerAlliances = 16,
    /// <summary>
    /// Network games: each player may pause the game only <see cref="PlayRuleSet.NetworkPauseLimit"/> times (the
    /// original's limit, 0x48616C). Outside the simulation (Net.NetGame), carried with the setup like the others. Original.
    /// </summary>
    PauseLimit = 32,
    /// <summary>
    /// At night by the original's day clock (<see cref="SimWorld.IsSightNight"/>) units on the surface see one sight
    /// level less, as long as they keep one (Earth2150.exe 0x40ED90); buildings too (their update 0x424F10 runs the same
    /// pass through 0x40E800, or 0x40EAF0 without power). Original.
    /// </summary>
    NightSight = 64,
}

/// <summary>The two presets of <see cref="PlayRules"/> and their text form (the skirmish setup's <c>rules=</c>, saves, <c>--rules=</c>).</summary>
public static class PlayRuleSet
{
    /// <summary>"Spielweise: Original".</summary>
    public const PlayRules Original = PlayRules.AlternatingRepair | PlayRules.NeutralComputers | PlayRules.PauseLimit
        | PlayRules.NightSight;

    /// <summary>"Spielweise: Blue Heat Port" (the default for new players).</summary>
    public const PlayRules BlueHeatPort = PlayRules.ProfiScripts | PlayRules.ComputerAlliances;

    /// <summary>The rules the simulation itself reads every tick (the others act at the start or outside it).</summary>
    public const PlayRules Simulated = PlayRules.AlternatingRepair | PlayRules.ProfiScripts | PlayRules.ComputerAlliances
        | PlayRules.NightSight;

    /// <summary>Every rule.</summary>
    public const PlayRules All = Original | BlueHeatPort;

    /// <summary>Pauses a player may make in a network game with <see cref="PlayRules.PauseLimit"/> (Earth2150.exe 0x48616C: cmp [player+0x358], 5).</summary>
    public const int NetworkPauseLimit = 5;

    /// <summary>The former solar rule's name (solar power follows the clock in every game now): read and ignored.</summary>
    private const string LegacySolar = "solar";

    private static readonly (PlayRules Rule, string Name)[] Names =
    [
        (PlayRules.AlternatingRepair, "repair"),
        (PlayRules.ProfiScripts, "profi"),
        (PlayRules.NeutralComputers, "neutral"),
        (PlayRules.ComputerAlliances, "alliances"),
        (PlayRules.PauseLimit, "pauselimit"),
        (PlayRules.NightSight, "night"),
    ];

    /// <summary>"repair+neutral+pauselimit+night"; "none" for <see cref="PlayRules.None"/>.</summary>
    public static string Format(PlayRules rules)
    {
        var parts = Names.Where(n => rules.HasFlag(n.Rule)).Select(n => n.Name).ToList();
        return parts.Count == 0 ? "none" : string.Join('+', parts);
    }

    /// <summary>
    /// Parses <see cref="Format"/> output, also "original", "bhp" (or "blueheatport") and "none"; names may be joined by
    /// '+' or ','. Unknown names fail.
    /// </summary>
    public static bool TryParse(string? text, out PlayRules rules)
    {
        rules = PlayRules.None;
        text = text?.Trim().ToLowerInvariant() ?? "";
        switch (text)
        {
            case "" or "none" or "0":
                return true;
            case "original":
                rules = Original;
                return true;
            case "bhp" or "blueheatport" or "blue-heat-port":
                rules = BlueHeatPort;
                return true;
        }

        foreach (var part in text.Split(['+', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part == LegacySolar)
                continue;
            var match = Array.FindIndex(Names, n => n.Name == part);
            if (match < 0)
                return false;
            rules |= Names[match].Rule;
        }

        return true;
    }
}

/// <summary>
/// The launch's <see cref="PlayRules"/> as the simulation applies them: the original's night sight, the
/// alternating repair step, the Profi script as the human players' default and the computer players' answer to
/// alliance offers. Integer arithmetic only; the rules and the human players are part of the state hash when set (games launched
/// without them keep their hashes).
/// </summary>
public sealed partial class SimWorld
{
    private readonly SortedSet<int> _humanPlayers = [];

    /// <summary>The launch's rules (see <see cref="PlayRules"/>); set before the first step and never during a game.</summary>
    public PlayRules Rules { get; set; }

    /// <summary>
    /// Marks a human player (a launch setting like <see cref="SetComputerPlayer"/>: the local player, the skirmish setup's
    /// human slots, every network peer's): with <see cref="PlayRules.ProfiScripts"/> its units start as "Profi".
    /// </summary>
    public void SetHumanPlayer(int player, bool human = true)
    {
        if (human)
            _humanPlayers.Add(player);
        else
            _humanPlayers.Remove(player);
    }

    public bool IsHumanPlayer(int player) => _humanPlayers.Contains(player);

    public IReadOnlyCollection<int> HumanPlayers => _humanPlayers;

    /// <summary>
    /// The script a unit without its own (<see cref="UnitScript.Auto"/>) runs when its owner is no computer player:
    /// "Profi" for a human player's ground unit with <see cref="PlayRules.ProfiScripts"/>, else "Normal" (the original's
    /// units\Tank). Aircraft keep their own script (they have no "Skript ändern").
    /// </summary>
    private UnitScript DefaultScriptOf(Unit unit) =>
        (Rules & PlayRules.ProfiScripts) != 0 && !unit.IsAircraft && _humanPlayers.Contains(unit.Owner) ? UnitScript.Advanced : UnitScript.Normal;

    // ---------------------------------------------------------------- the solar clock

    /// <summary>The original's game clock starts at tick 0x1800 (09:00 of a 16,384-tick day).</summary>
    public const int SolarClockStartTick = 0x1800;

    /// <summary>
    /// The original's daylight in percent for the clock step <paramref name="t"/> (0..255, 64 ticks each; Earth2150.exe
    /// 0x4C95D0): 0 up to 70, 4 × (t − 70) up to 95, 100 up to 180, 100 × (210 − t) / 30 up to 210, then 0.
    /// </summary>
    public static int DaylightOf(int t)
    {
        if (t is > 70 and <= 95)
            return 4 * (t - 70);
        if (t is > 180 and <= 210)
            return 100 * (210 - t) / 30;
        return t is > 95 and <= 180 ? 100 : 0;
    }

    /// <summary>
    /// The energy (power × world ticks) a base needs from its batteries over one day of <paramref name="dayLengthTicks"/> world
    /// ticks: its buildings need <paramref name="needed"/> power, its solar cells give <paramref name="solarPower"/> (nominal sum)
    /// × <see cref="DaylightOf"/> / 100 at each of the clock's 256 steps (<c>dayLengthTicks / 256</c> world ticks each), so it is
    /// short through the dark steps and the dawn and dusk ramps. Integer arithmetic only [port: the computer players plan their
    /// batteries with it, the original's did not]; 0 for a stopped clock (<paramref name="dayLengthTicks"/> 0) or no need.
    /// </summary>
    public static long SolarShortfall(int needed, int solarPower, int dayLengthTicks)
    {
        if (needed <= 0 || dayLengthTicks <= 0)
            return 0;
        long steps = 0; // Σ power short over the 256 steps; × the day's ticks, ÷ 256 once at the end (one truncation, not one per step)
        for (var t = 0; t < 256; t++)
        {
            var missing = needed - (long)solarPower * DaylightOf(t) / 100;
            if (missing > 0)
                steps += missing;
        }

        return steps * dayLengthTicks / 256;
    }

    /// <summary>The clock step of a tick: <c>((tick + 0x1800) &gt;&gt; 6) &amp; 255</c> (the original's 0x4C898E).</summary>
    public static int SolarClockStep(int tick) => (int)(((long)tick + SolarClockStartTick) >> 6) & 255;

    /// <summary>The original's daylight at a tick (see <see cref="DaylightOf"/>).</summary>
    public static int DaylightPercent(int tick) => DaylightOf(SolarClockStep(tick));

    /// <summary>
    /// Clock ticks the game's clock is ahead of the clock ticks the world's ticks have run (<see cref="ScaledTicks"/>), 0 ..
    /// <see cref="TicksPerDay"/> − 1: the original keeps one counter for the clock and the game (dword_767A50), which a
    /// mission script's <c>SetTime</c> moves (0x469930) and a campaign starts at 12:00 instead of 09:00 (0x464530 with game
    /// mode 3); here <see cref="Tick"/> keeps counting for timers and replays and the clock runs this far ahead of it. Part
    /// of the state hash whenever it is not zero (it sets the solar power, night sight and the air's temperature, issue #89).
    /// </summary>
    public int ClockOffset { get; private set; }

    /// <summary>
    /// World ticks a day of the game's clock lasts (<see cref="SetDayLength"/>): the original's <see cref="TicksPerDay"/>
    /// (13 min 39 s at normal speed), or the length of day the player chose (the port's option "Tageslänge": a single player
    /// changes it live as a <see cref="SetDayClockCommand"/>, so replays follow it; a network game fixes the host's at the
    /// start, see <see cref="DayClockLocked"/>); 0 stops the clock
    /// ("Tag-und-Nacht-Wechsel" off). The clock still counts the original's 16,384 ticks a day, 64 to a step: a longer day
    /// only makes its ticks come slower, so solar power, night sight, the movement's night and the air's temperature keep the
    /// original's hours. Part of the state hash and of snapshots when it is not the original's.
    /// </summary>
    public int DayLengthTicks { get; private set; } = TicksPerDay;

    /// <summary>The shortest day <see cref="SetDayLength"/> takes: one minute.</summary>
    public const int MinDayLengthTicks = 60 * TicksPerSecond;

    /// <summary>The longest day <see cref="SetDayLength"/> takes: four hours.</summary>
    public const int MaxDayLengthTicks = 4 * 60 * 60 * TicksPerSecond;

    /// <summary>
    /// Whether <see cref="SetDayClockCommand"/> is refused: a network game's length of day is a launch setting (the setup's
    /// <c>daylength=</c>, set on every peer before the first tick), because a client option must not change the shared rules
    /// mid-match. Not state and not in snapshots: replays and loaded saves relaunch from the same setup string and set it again.
    /// </summary>
    public bool DayClockLocked { get; set; }

    /// <summary>
    /// Clock ticks the world ticks up to <paramref name="tick"/> come to at <see cref="DayLengthTicks"/>: the tick itself at
    /// the original's length, <c>(tick + <see cref="ClockTickOrigin"/>) × 16384 / DayLengthTicks</c> (rounded toward zero) at another,
    /// none with the clock stopped. Counted from the origin: two worlds with the same length of day whose ticks differ (a
    /// campaign's carried base and its mission) would step their clocks within one clock tick of each other (1/64 of a clock
    /// step) when each counted from its own tick 0, so the campaign's link gives the mission world the origin that makes the
    /// same logical tick the same number in both (CampaignWorldLink.ShareClock) and the two worlds read one clock in every step.
    /// </summary>
    public long ScaledTicks(long tick) => DayLengthTicks switch
    {
        TicksPerDay => tick,
        0 => 0,
        var length => (tick + ClockTickOrigin) * TicksPerDay / length,
    };

    /// <summary>
    /// The world tick count the scaled clock (<see cref="ScaledTicks"/>) counts from, added to a tick before it is scaled; used
    /// only at a length of day other than the original's (at the original's the tick is the clock tick: the origin changes no
    /// clock value). 0 for a world on its own. In snapshots (null when 0), as
    /// <see cref="ClockOffset"/> is saved relative to it and a restored world must go on tick for tick; in the state hash only
    /// at a length of day other than the original's (and not stopped), where it decides when the next clock tick comes (the
    /// campaign's mission world has one also at the original's length, where it changes nothing, so its hash is unchanged
    /// there); the campaign's link sets it on the mission world on every sharing.
    /// </summary>
    public long ClockTickOrigin { get; private set; }

    /// <summary>
    /// Sets the <see cref="ClockTickOrigin"/>. The clock the world shows stays as it is (as <see cref="SetDayLength"/>): only
    /// the way it goes on from here changes. The origin is part of a snapshot, and of the state hash at a length of day other
    /// than the original's.
    /// </summary>
    public void SetClockTickOrigin(long origin)
    {
        if (origin == ClockTickOrigin)
            return;
        var clock = ClockTick;
        ClockTickOrigin = origin;
        ClockOffset = DayPhase(clock - ScaledTicks(Tick));
    }

    /// <summary>The clock step now (0..255): <see cref="SolarClockStep"/> of <see cref="ClockTick"/>.</summary>
    public int ClockStep => SolarClockStep((int)(ClockTick % TicksPerDay));

    /// <summary>
    /// Sets the length of a day (<see cref="DayLengthTicks"/>; 0 stops the clock, other values are kept within
    /// <see cref="MinDayLengthTicks"/>..<see cref="MaxDayLengthTicks"/>). The clock goes on from the time it shows, and the
    /// energy batteries keep how full they are: their capacity is a day's worth (<see cref="BatteryCapacityOf"/>).
    /// </summary>
    public void SetDayLength(int ticks)
    {
        ticks = ticks <= 0 ? 0 : System.Math.Clamp(ticks, MinDayLengthTicks, MaxDayLengthTicks);
        if (ticks == DayLengthTicks)
            return;
        var clock = ClockTick;
        var batteryDay = BatteryDayTicks;
        DayLengthTicks = ticks;
        ClockOffset = DayPhase(clock - ScaledTicks(Tick));
        if (BatteryDayTicks != batteryDay)
        {
            foreach (var unit in _units)
            {
                // Clamped to the capacity at the new length: it is rounded (and at least 1), so the ratio alone may overshoot it,
                // and a snapshot restore clips stored energy to the capacity (SimWorld.Snapshot).
                if (unit.StoredEnergy > 0 && unit.Stats.Structure is { BatteryCapacity: > 0 } structure)
                    unit.StoredEnergy = (int)System.Math.Min((long)unit.StoredEnergy * BatteryDayTicks / batteryDay, BatteryCapacityOf(structure));
            }
        }
    }

    /// <summary>
    /// Sets the time of day: <paramref name="dayTick"/> ticks of the original's 16,384-tick day after midnight (the test
    /// argument <c>--time</c>, as <see cref="SetDayClockCommand"/>). Counts as a set of the clock like a script's
    /// <see cref="ScriptSetTime"/>: a campaign's other world takes the time over (<see cref="ClockSets"/>).
    /// </summary>
    public void SetTimeOfDay(int dayTick)
    {
        SetClockTick((long)DayPhase(dayTick) - SolarClockStartTick);
        ClockSets++;
    }

    /// <summary>A clock tick count within one day (0 .. <see cref="TicksPerDay"/> − 1).</summary>
    private static int DayPhase(long clockTicks) => (int)((clockTicks % TicksPerDay + TicksPerDay) % TicksPerDay);

    /// <summary>
    /// The day an energy battery's capacity covers, in world ticks: <see cref="DayLengthTicks"/>, the original's day while the
    /// clock is stopped.
    /// </summary>
    private int BatteryDayTicks => DayLengthTicks == 0 ? TicksPerDay : DayLengthTicks;

    /// <summary>
    /// An energy battery's capacity (power × world ticks) at the length of day set: the rules give it for the original's day
    /// (<c>FullEnergyPowerInDay</c> × 16,384, UnitStats.StructureStats.BatteryCapacity), and a longer day lengthens the night
    /// it has to bridge, so it grows with the day [port: the original has one length of day].
    /// </summary>
    public int BatteryCapacityOf(StructureStats structure) =>
        structure.BatteryCapacity <= 0 || BatteryDayTicks == TicksPerDay
            ? structure.BatteryCapacity
            : (int)System.Math.Clamp((long)structure.BatteryCapacity * BatteryDayTicks / TicksPerDay, 1, int.MaxValue); // at least 1: callers divide by it

    /// <summary>
    /// A mission script's <c>SetTime(dayTick)</c>: the clock goes forward to the next <c>dayTick × 64</c> of the day, a whole
    /// day later when that point is not ahead (Earth2150.exe 0x469930: <c>(counter &amp; 0x3FFF) &gt;= dayTick &lt;&lt; 6</c>
    /// adds 0x4000). Only the clock moves: <see cref="Tick"/>, timers and the command log go on as they were. The port keeps
    /// only the phase, the time of day (<see cref="ClockOffset"/> modulo a day), while the original's counter is absolute: a
    /// move to the next day sets the same time of day, and <see cref="ClockTick"/> may then fall back by up to a day (it wraps).
    /// </summary>
    public void ScriptSetTime(int dayTick)
    {
        var step = ClockStep;
        var counter = ClockTick + SolarClockStartTick;
        var target = (long)dayTick << 6;
        var day = counter & ~(long)(TicksPerDay - 1);
        var moved = (counter & (TicksPerDay - 1)) >= target ? day + target + TicksPerDay : day + target;
        ClockOffset = DayPhase(ClockOffset + moved - counter);
        ClockSets++;
        if (ClockStep != step && (Rules & PlayRules.NightSight) != 0)
            _visionDirty = true; // night may have begun or ended: the next vision pass reads the new clock
    }

    /// <summary>How often a script or the day clock command set the clock in this run (not state: a campaign's other world takes the clock over when it changes).</summary>
    public int ClockSets { get; private set; }

    /// <summary>Sets the clock to <paramref name="clockTick"/> (the game clock's tick, <see cref="ClockTick"/> of another world).</summary>
    public void SetClockTick(long clockTick)
    {
        var step = ClockStep;
        ClockOffset = DayPhase(clockTick - ScaledTicks(Tick));
        if (ClockStep != step && (Rules & PlayRules.NightSight) != 0)
            _visionDirty = true; // the other world's script moved the clock: the next vision pass reads it
    }

    /// <summary>
    /// The game clock's tick: <see cref="ClockOffset"/> + <see cref="ScaledTicks"/> of <see cref="Tick"/>; at the original's
    /// length of day <see cref="Tick"/> + <see cref="ClockOffset"/> (another world sharing the clock takes it, see
    /// <see cref="SetClockTick"/>).
    /// </summary>
    public long ClockTick => ClockTickAt(Tick);

    /// <summary>The game clock's tick at world tick <paramref name="tick"/>, as long as nothing moves the clock (see <see cref="ClockTick"/>).</summary>
    public long ClockTickAt(long tick) => ClockOffset + ScaledTicks(tick);

    /// <summary>
    /// Whether a clock step is night for sight: steps up to 80 or from 195, so night falls at 18:17 and lasts through
    /// step 80 (07:30 to 07:35), day coming with step 81 at 07:35; the original's sight bounds
    /// (Earth2150.exe 0x40ED90, the branch to loc_40EE26). The solar table (<see cref="DaylightOf"/>) and the movement's
    /// night have bounds of their own.
    /// </summary>
    public static bool IsNightStep(int t) => t <= 80 || t >= 195;

    /// <summary>Night for sight now: <see cref="PlayRules.NightSight"/> and the clock of the tick at night.</summary>
    public bool IsSightNight => (Rules & PlayRules.NightSight) != 0 && IsNightStep(ClockStep);

    /// <summary>
    /// Whether a clock step is night for movement: below 70 or above 205 (Earth2150.exe 0x4B50C0, the lights-off factor);
    /// other bounds than sight's (<see cref="IsNightStep"/>).
    /// </summary>
    public static bool IsMoveNightStep(int t) => t < 70 || t > 205;

    /// <summary>
    /// Daylight solar buildings work with now: the original's day clock (Earth2150.exe 0x4C95D0, read on the game's clock,
    /// <see cref="ClockStep"/>): none at night (<see cref="DaylightOf"/>). In every game since 2026-12-02 (before, only with
    /// a rule no launch set).
    /// </summary>
    public int SolarDaylight => DaylightOf(ClockStep);

    // ---------------------------------------------------------------- repair steps

    /// <summary>Electronics damage a repair leaves: half the DisableResist with <see cref="PlayRules.AlternatingRepair"/> (0x40FFEE), else none.</summary>
    public int ElectronicsRepairedTo(Unit unit) => (Rules & PlayRules.AlternatingRepair) != 0 ? unit.DisableThreshold / 2 : 0;

    /// <summary>Whether a repair unit would still work on the entity (see <see cref="ElectronicsRepairedTo"/>).</summary>
    public bool RepairNeeded(Unit unit) => unit.IsAlive && (unit.Hp < unit.MaxHp || unit.Electronics > ElectronicsRepairedTo(unit));

    /// <summary>
    /// One repair step on <paramref name="target"/>; returns the hit points mended. Port: hull and electronics together.
    /// Original (<see cref="PlayRules.AlternatingRepair"/>, 0x40FF20 with the repair unit's +0x1B8 toggled each step):
    /// either the hull (when damaged, else the electronics) or the electronics (when damaged, else the hull), the hull
    /// first on odd steps; <paramref name="step"/> counts the steps of this repair from 1.
    /// </summary>
    private int RepairStep(RepairStats repair, Unit target, int step)
    {
        var hullDamaged = target.Hp < target.MaxHp;
        var electronicsDamaged = target.Electronics > 0;
        var hp = 0;
        if ((Rules & PlayRules.AlternatingRepair) == 0)
        {
            hp = System.Math.Clamp(repair.HpPerStep, 0, target.MaxHp - target.Hp);
            target.Hp += hp;
            target.Electronics -= System.Math.Clamp(repair.ElectronicsPerStep, 0, target.Electronics);
            return hp;
        }

        var hullFirst = (step & 1) == 1;
        if (hullDamaged && (hullFirst || !electronicsDamaged))
        {
            hp = System.Math.Clamp(repair.HpPerStep, 0, target.MaxHp - target.Hp);
            target.Hp += hp;
        }
        else if (electronicsDamaged)
        {
            target.Electronics -= System.Math.Clamp(repair.ElectronicsPerStep, 0, target.Electronics);
        }

        return hp;
    }

    // ---------------------------------------------------------------- computer players and alliances

    /// <summary>
    /// <see cref="PlayRules.NeutralComputers"/>: two computer players regard each other as neutral (both ways; allies stay
    /// allies). Called by the level setup before the first step.
    /// </summary>
    public void MakeNeutral(int a, int b)
    {
        if (a == b || RelationTowards(a, b) == Relation.Ally || RelationTowards(b, a) == Relation.Ally)
            return;
        Scripting.SetRelation(a, b, Relation.Neutral);
        Scripting.SetRelation(b, a, Relation.Neutral);
        _visionDirty = true;
    }

    /// <summary>
    /// <see cref="PlayRules.ComputerAlliances"/>: whether <paramref name="computer"/> takes <paramref name="human"/>'s offer.
    /// It does when the human is not its main enemy (the player that destroyed most of its units and buildings, if any
    /// did), it is not losing (it lost no more units and buildings than it destroyed of others) and another enemy is left
    /// after the alliance (so no game ends by everyone allying with the humans). Reads the statistics, which every peer
    /// counts the same way.
    /// </summary>
    public bool AcceptsHumanAlliance(int computer, int human)
    {
        var others = false;
        foreach (var player in AlivePlayers())
        {
            if (player != computer && player != human && RelationTowards(computer, player) == Relation.Enemy)
            {
                others = true;
                break;
            }
        }

        if (!others)
            return false;
        long byHuman = 0, byOthers = 0;
        foreach (var player in StatisticsPlayers())
        {
            if (player == computer)
                continue;
            var stats = StatisticsOf(player);
            long kills = stats.UnitsDestroyedOf(computer) + stats.BuildingsDestroyedOf(computer);
            if (player == human)
                byHuman = kills;
            else
                byOthers = System.Math.Max(byOthers, kills);
        }

        if (byHuman > 0 && byHuman >= byOthers)
            return false; // the human is its main enemy
        var own = StatisticsOf(computer);
        long lost = own.UnitsLost + own.BuildingsLost;
        long destroyed = own.UnitsDestroyedTotal - own.UnitsDestroyedOf(computer) + own.BuildingsDestroyedTotal - own.BuildingsDestroyedOf(computer);
        return lost <= destroyed;
    }

    /// <summary>Players with a living unit or building (not the neutral owner), in id order.</summary>
    private SortedSet<int> AlivePlayers()
    {
        var players = new SortedSet<int>();
        foreach (var unit in _units)
        {
            if (unit.IsAlive && unit.Owner != NeutralOwner)
                players.Add(unit.Owner);
        }

        return players;
    }

    /// <summary>The rules the simulation reads and, with the Profi default, the human players (0 without rules: hashes stay as they were).</summary>
    private long RulesHash()
    {
        var rules = Rules & PlayRuleSet.Simulated;
        if (rules == PlayRules.None)
            return 0;
        long hash = 0x52554C4553L ^ (long)rules;
        if ((rules & PlayRules.ProfiScripts) != 0)
        {
            foreach (var player in _humanPlayers)
                hash = hash * 31 + player + 1;
        }

        return hash;
    }
}
