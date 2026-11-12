using Earth2150.Simulation;

namespace Earth2150.AI;

public enum AiDifficulty
{
    Easy,
    Normal,
    Hard,
    /// <summary>
    /// The original's fourth skirmish level (the patch's <c>aiplayers\Expert</c> script): Hard's profile, with the
    /// script's own platoons, attack frequency and free research topics at the start.
    /// </summary>
    Expert,
}

/// <summary>
/// Tuning knobs that scale with difficulty: reaction speed (APM), economy targets, information and aggression.
/// Times are in simulation ticks (20 per second).
/// <list type="table">
/// <item><term>Easy</term><description>decides every 2 s with 3 commands; small economy; fog of war only; scouts late;
/// attacks from minute 9 with whatever it has and fights to the end; picks the nearest target; no help for allies,
/// no walls, no raids.</description></item>
/// <item><term>Normal</term><description>every second with 6 commands; a mid-sized economy (3 factories, one research
/// centre); fog of war only, scouts from minute 2 and every 3
/// minutes; waits for an even fight (counting the defender's remembered army in part); prefers weakly defended
/// economy targets; counters the enemy's weapon mix; helps allies; one wall line.</description></item>
/// <item><term>Hard</term><description>every half second with 12 commands; biggest economy and up to 8 factories;
/// limited omniscience (knows enemy buildings and ore through the fog and judges attacks by the real enemy army
/// strength, but sees units only in sight); attacks only with an edge (1.4× the defence) and retreats early; raids the
/// enemy economy every 3 minutes, splits overwhelming waves into two prongs; two wall lines.</description></item>
/// </list>
/// </summary>
public sealed record AiProfile
{
    /// <summary>Ticks between two decisions.</summary>
    public int ThinkInterval { get; init; }
    /// <summary>Most commands issued per decision (an APM cap).</summary>
    public int MaxCommandsPerThink { get; init; }

    // ---- economy
    /// <summary>Harvesters (UCS) or container transporters (ED) per refinery/mine.</summary>
    public int HarvestersPerSource { get; init; }
    public int MaxHarvesters { get; init; }
    public int Builders { get; init; }
    public int MaxFactories { get; init; }
    /// <summary>Most ore sites (mines / mining refineries) to run at the same time.</summary>
    public int MaxOreSites { get; init; }
    /// <summary>Power kept in reserve above demand before the next plant is built.</summary>
    public int PowerMargin { get; init; }
    /// <summary>Credits kept back for buildings when queueing army units.</summary>
    public int ProductionReserve { get; init; }
    /// <summary>One more factory (up to <see cref="MaxFactories"/>) per this many banked credits: money factories can't spend.</summary>
    public int FactoryMoneyStep { get; init; } = 10000;
    /// <summary>One more ore site is wanted every this many minutes (up to <see cref="MaxOreSites"/>).</summary>
    public int ExpandMinutes { get; init; }
    /// <summary>
    /// Minutes of mining left in the worked fields (at the recent rate) below which the next field is opened at once,
    /// ahead of the army and with credits saved for it (0 = only when they are empty).
    /// </summary>
    public int ExpandLeadMinutes { get; init; }

    // ---- research
    public int ResearchStartMinutes { get; init; }
    public int MaxResearchCenters { get; init; }
    /// <summary>Credits needed before a topic is queued (research is paid in parts while it runs).</summary>
    public int ResearchMinMoney { get; init; }
    /// <summary>Most credits one research goal (a design and its missing prerequisites) may cost.</summary>
    public int MaxResearchGoalCost { get; init; }

    // ---- defence
    public int MaxTowers { get; init; }
    /// <summary>Credits needed before a tower is considered ("build towers when rich").</summary>
    public int TowerMoneyThreshold { get; init; }

    // ---- military
    public int FirstAttackTick { get; init; }
    public int FirstWaveSize { get; init; }
    public int WaveGrowth { get; init; }
    public int MaxWaveSize { get; init; }
    /// <summary>
    /// Strength a wave needs relative to the defence at its target before it leaves (0 = attack regardless);
    /// a full <see cref="MaxWaveSize"/> army always goes.
    /// </summary>
    public double AttackAdvantage { get; init; }
    /// <summary>Cells from home along the path to the enemy where new units gather (closer = under the towers' cover).</summary>
    public int RallyDistance { get; init; } = 8;
    /// <summary>A wave below this share of its starting strength, facing a stronger enemy, falls back.</summary>
    public double WaveRetreat { get; init; } = 0.35;
    /// <summary>Share of the target owner's remembered army elsewhere counted into the defence a wave must beat.</summary>
    public double ReinforcementWeight { get; init; }
    /// <summary>Units below this health fraction leave the fight (0 = never).</summary>
    public float RetreatHealth { get; init; }
    /// <summary>Distance (cells) around own buildings in which enemies count as attackers.</summary>
    public int DefenceRadius { get; init; }
    /// <summary>Queue length kept per factory.</summary>
    public int QueuePerFactory { get; init; }

    // ---- information and teamwork (see AiPlayer.Intel)
    /// <summary>
    /// Knows where every enemy building is through the fog (Hard's limited omniscience: a player who knows the map's
    /// start positions); otherwise only buildings it has seen count.
    /// </summary>
    public bool KnowsEnemyBases { get; init; }
    /// <summary>
    /// Estimates the defence of an attack target from the enemy's real armies (Hard's limited omniscience); otherwise
    /// from the units seen in the last two minutes. Targets and threats always need sight.
    /// </summary>
    public bool KnowsEnemyStrength { get; init; }
    /// <summary>Knows every ore field; otherwise only explored ones are used.</summary>
    public bool KnowsMap { get; init; }
    /// <summary>Tick at which the first scout leaves (0 = never scouts).</summary>
    public int ScoutStartTick { get; init; }
    /// <summary>Ticks between scouting trips.</summary>
    public int RescoutInterval { get; init; }
    /// <summary>Sends reserve units to an ally whose base is attacked.</summary>
    public bool HelpAllies { get; init; }
    /// <summary>Picks designs against the enemy's seen weapons (armour against physical, hit points against energy).</summary>
    public bool CounterComposition { get; init; }
    /// <summary>Attack targets weigh distance against the defence seen there and prefer the economy; otherwise the nearest.</summary>
    public bool SmartTargets { get; init; }
    /// <summary>Wall lines (with a gate gap) across chokepoints of the main approach, ED/UCS builders only.</summary>
    public int MaxWallLines { get; init; }
    /// <summary>Big waves split off a second prong against a distant target.</summary>
    public bool MultiPronged { get; init; }
    /// <summary>Ticks between harassment raids on the enemy economy (0 = none), from <see cref="RaidStartTick"/>.</summary>
    public int RaidInterval { get; init; }
    public int RaidStartTick { get; init; }
    public int RaidSize { get; init; }

    public static AiProfile For(AiDifficulty difficulty) => difficulty switch
    {
        // Expert (the remake's own tuning; the original's difference is its script): Hard, deciding faster and with a
        // bigger economy and research budget, so the free topics of its script are followed up.
        AiDifficulty.Expert => For(AiDifficulty.Hard) with
        {
            ThinkInterval = 8, MaxCommandsPerThink = 16, MaxHarvesters = 10, MaxFactories = 10, MaxOreSites = 6, FactoryMoneyStep = 5000,
            ExpandLeadMinutes = 7, MaxResearchCenters = 3, ResearchMinMoney = 2500, MaxResearchGoalCost = 20000, QueuePerFactory = 3,
        },
        AiDifficulty.Easy => new AiProfile
        {
            ThinkInterval = 40, MaxCommandsPerThink = 3,
            HarvestersPerSource = 1, MaxHarvesters = 3, Builders = 1, MaxFactories = 2, MaxOreSites = 2, PowerMargin = 0, ProductionReserve = 1500, ExpandMinutes = 7, ExpandLeadMinutes = 2,
            ResearchStartMinutes = 6, MaxResearchCenters = 1, ResearchMinMoney = 6000, MaxResearchGoalCost = 6000,
            MaxTowers = 1, TowerMoneyThreshold = 12000,
            FirstAttackTick = Minutes(9), FirstWaveSize = 6, WaveGrowth = 1, MaxWaveSize = 12, AttackAdvantage = 0, RetreatHealth = 0f, DefenceRadius = 10,
            WaveRetreat = 0.25, ReinforcementWeight = 0,
            QueuePerFactory = 1,
            KnowsEnemyBases = false, KnowsMap = false, ScoutStartTick = Minutes(5), RescoutInterval = Minutes(6), HelpAllies = false, CounterComposition = false,
            SmartTargets = false, MultiPronged = false, RaidInterval = 0,
        },
        AiDifficulty.Hard => new AiProfile
        {
            ThinkInterval = 10, MaxCommandsPerThink = 12,
            HarvestersPerSource = 3, MaxHarvesters = 8, Builders = 3, MaxFactories = 8, MaxOreSites = 5, PowerMargin = 100, ProductionReserve = 800, ExpandMinutes = 3, ExpandLeadMinutes = 6,
            FactoryMoneyStep = 6000,
            ResearchStartMinutes = 0, MaxResearchCenters = 2, ResearchMinMoney = 3000, MaxResearchGoalCost = 15000,
            MaxTowers = 5, TowerMoneyThreshold = 6000,
            FirstAttackTick = Minutes(5), FirstWaveSize = 12, WaveGrowth = 4, MaxWaveSize = 40, AttackAdvantage = 1.4, RetreatHealth = 0.3f, DefenceRadius = 14,
            WaveRetreat = 0.55, ReinforcementWeight = 0.6, RallyDistance = 5,
            QueuePerFactory = 2,
            KnowsEnemyBases = true, KnowsMap = true, KnowsEnemyStrength = true, ScoutStartTick = Minutes(2), RescoutInterval = Minutes(2), HelpAllies = true, CounterComposition = true,
            SmartTargets = true, MultiPronged = true, RaidInterval = Minutes(3), RaidStartTick = Minutes(6), RaidSize = 4, MaxWallLines = 2,
        },
        _ => new AiProfile
        {
            ThinkInterval = 20, MaxCommandsPerThink = 6,
            HarvestersPerSource = 2, MaxHarvesters = 5, Builders = 2, MaxFactories = 3, MaxOreSites = 4, PowerMargin = 50, ProductionReserve = 1000, ExpandMinutes = 5, ExpandLeadMinutes = 5,
            ResearchStartMinutes = 1, MaxResearchCenters = 1, ResearchMinMoney = 4000, MaxResearchGoalCost = 10000,
            MaxTowers = 3, TowerMoneyThreshold = 8000,
            FirstAttackTick = Minutes(6), FirstWaveSize = 6, WaveGrowth = 2, MaxWaveSize = 20, AttackAdvantage = 1.0, RetreatHealth = 0.25f, DefenceRadius = 12,
            WaveRetreat = 0.4, ReinforcementWeight = 0.3,
            QueuePerFactory = 2,
            KnowsEnemyBases = false, KnowsMap = false, ScoutStartTick = Minutes(2), RescoutInterval = Minutes(3), HelpAllies = true, CounterComposition = true,
            SmartTargets = true, MultiPronged = false, RaidInterval = 0, MaxWallLines = 1,
        },
    };

    public static int Minutes(double minutes) => (int)(minutes * 60 * SimWorld.TicksPerSecond);

    /// <summary>
    /// A computer player's own random seed (design variety) when its host gives none: from the game's seed
    /// (<see cref="SimWorld.Seed"/>), the player and the level, so another game seed makes other choices while the same
    /// game always makes the same ones. Integer mixing only (the same on every machine and in every replay).
    /// </summary>
    public static int SeedFor(ulong gameSeed, int player, AiDifficulty difficulty)
    {
        var x = unchecked(gameSeed * 0x9E3779B97F4A7C15UL + (ulong)(player + 1) * 0xBF58476D1CE4E5B9UL + (ulong)difficulty * 0x94D049BB133111EBUL);
        x ^= x >> 31;
        x = unchecked(x * 0xD6E8FEB86659FD93UL);
        x ^= x >> 32;
        var seed = (int)(x & 0x7FFFFFFF);
        return seed == 0 ? 7919 * (player + 1) : seed;
    }

    /// <summary>
    /// The original computer-player script a skirmish slot of this level runs (<c>Scripts\AIPlayers\{name}.eco</c>).
    /// The original's skirmish and multiplayer setup offer the scripts of <c>AIPlayers\*.eco</c> (Easy, medium, hard and
    /// the patch's Expert), not the campaign's <c>Single\single*</c> ones: one-time top-up to 20 000 credits, no military
    /// unit limit, platoons, attack frequency (Hard: timed pauses) and feature bits.
    /// </summary>
    public static string SkirmishScript(AiDifficulty difficulty) => difficulty switch
    {
        AiDifficulty.Easy => "Easy",
        AiDifficulty.Hard => "hard",
        AiDifficulty.Expert => "Expert",
        _ => "medium",
    };

    /// <summary>
    /// The level an original computer-player script stands for: campaign missions call
    /// <c>LoadScript("single\\singleEasy|singleMedium|singleHard")</c> by the campaign difficulty (GetDifficultyLevel),
    /// multiplayer setups <c>aiplayers\Easy|medium|hard|Expert</c>. Null for other or no scripts.
    /// </summary>
    public static AiDifficulty? ForScript(string? script)
    {
        if (string.IsNullOrWhiteSpace(script))
            return null;
        var name = script.Trim();
        name = name[(name.LastIndexOfAny(['\\', '/']) + 1)..];
        if (name.EndsWith(".eco", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        if (name.StartsWith("single", StringComparison.OrdinalIgnoreCase))
            name = name[6..];
        return name.ToLowerInvariant() switch
        {
            "easy" => AiDifficulty.Easy,
            "medium" => AiDifficulty.Normal,
            "hard" => AiDifficulty.Hard,
            "expert" => AiDifficulty.Expert,
            _ => null,
        };
    }
}
