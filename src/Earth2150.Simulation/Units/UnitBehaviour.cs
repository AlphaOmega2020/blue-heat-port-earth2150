namespace Earth2150.Simulation.Units;

/// <summary>
/// The unit script a combat unit runs (the original's <c>Scripts\Units\*.eco</c> of class <c>tank</c>; see
/// SimWorld.Behaviour and docs/formats/ECO.md "Combat unit scripts"). The engine gives every new unit its class's
/// default script (the GUID table at 0x748D48): <c>units\Tank</c> for human players, <c>units\Ai\Tank</c> for computer
/// players; the player picks another one with "Skript ändern".
/// </summary>
public enum UnitScript
{
    /// <summary>The owner's default: <see cref="Normal"/> for human players, <see cref="Computer"/> for computer players.</summary>
    Auto,
    /// <summary><c>units\Tank</c>, "Gefechtseinheit (Normal)": follow enemy (back to where the fight began beyond 12 cells) or hold position.</summary>
    Normal,
    /// <summary>
    /// <c>units\AdvancedTank</c>, "Gefechtseinheit (Profi)": fire modes, follow enemy (no limit), hold area (8 cells) or hold
    /// position, nearest or weakest target, automatic retreat and the retreat order.
    /// </summary>
    Advanced,
    /// <summary><c>units\Ai\Tank</c>, the computer players' script: its attacker first, 12 cells, flees with empty ammunition weapons.</summary>
    Computer,
}

/// <summary>"? Reaktion" (SetMovementMode): what a unit does about enemies it sees.</summary>
public enum MovementMode
{
    /// <summary>"*Feind folgen": chase them (Normal and Computer: back to where the fight began beyond 12 cells; Profi: no limit).</summary>
    FollowEnemy,
    /// <summary>"*Gebiet halten" (Profi): chase them up to 8 cells from where the fight began, then go back there.</summary>
    HoldArea,
    /// <summary>"*Feste Position": never move for them; fire at what comes into range.</summary>
    HoldPosition,
}

/// <summary>"? Angriffsart" (SetAttackMode, Profi): when weapons fire on their own.</summary>
public enum FireMode
{
    /// <summary>"*Feuer frei!": engage every enemy in sight.</summary>
    FireAtWill,
    /// <summary>"*Verteidigung": only shoot back at the unit that fired on it.</summary>
    ReturnFire,
    /// <summary>"*Feuerpause": fire only when ordered (attack, ground fire).</summary>
    HoldFire,
}

/// <summary>"? Zielsuche" (Profi): which enemy in sight it picks.</summary>
public enum TargetChoice
{
    /// <summary>"*Nächstes Ziel": the nearest enemy unit, a building only when no unit is in sight.</summary>
    Nearest,
    /// <summary>"*Schwächstes Z.": the one with the fewest hit points.</summary>
    Weakest,
}

/// <summary>"? Rückzug" (Profi): when a unit withdraws from the fight on its own.</summary>
public enum RetreatMode
{
    /// <summary>"*Kein Rückzug".</summary>
    None,
    /// <summary>"*RZ: Munition": when an ammunition weapon runs empty.</summary>
    NoAmmo,
    /// <summary>"*RZ: HP 50%": when hit at half its hit points or less.</summary>
    Hp50,
    /// <summary>"*RZ: HP 25%": when hit below a quarter of its hit points.</summary>
    Hp25,
}

/// <summary>Which setting a <see cref="SetStanceCommand"/> changes.</summary>
public enum StanceKind
{
    Script,
    Movement,
    Fire,
    Targeting,
    Retreat,
    /// <summary>Aircraft "? Angriffsmodus": 0 "*Dyn. Angriff" (attack runs over the target), 1 "*Stat. Angriff" (hover in range; default).</summary>
    AttackMode,
    /// <summary>
    /// "Licht" (SetLights, slot 44 of every vehicle script): <see cref="PlatoonLights"/> Auto, On or Off (the script's member
    /// the engine reads at +0xCE through SetLightsMode). Off hides a vehicle at night beyond half the sight of who looks
    /// and slows it at night and underground (SimWorld.Visibility, SimWorld.Cells).
    /// </summary>
    Lights,
}

/// <summary>
/// What started a unit's current attack (<see cref="UnitOrder.Attack"/>), and so what it does when the target is gone.
/// </summary>
public enum Engagement
{
    /// <summary>An attack order: idle afterwards (the next queued order).</summary>
    Ordered,
    /// <summary>Seen from where it stood: the next enemy in sight, else back to <see cref="UnitBehaviour.Anchor"/> (by its movement mode).</summary>
    Idle,
    /// <summary>Met on patrol: the patrol goes on.</summary>
    Patrol,
    /// <summary>Met while escorting: back to the escorted unit.</summary>
    Escort,
}

/// <summary>
/// A unit's script, its settings and what they keep track of (the original script's members; see SimWorld.Behaviour).
/// Settings travel with the unit (<see cref="EntitySnapshot"/>); the rest is its activity.
/// </summary>
public sealed class UnitBehaviour
{
    // ---- settings (the script's buttons)
    public UnitScript Script { get; internal set; }
    public MovementMode Movement { get; internal set; }
    public FireMode Fire { get; internal set; }
    public TargetChoice Targeting { get; internal set; }
    public RetreatMode Retreat { get; internal set; }
    /// <summary>Aircraft: attack runs over the target ("*Dyn. Angriff") instead of hovering in range ("*Stat. Angriff", the default).</summary>
    public bool AttackRuns { get; internal set; }
    /// <summary>
    /// The lights of a vehicle or finished building (<see cref="StanceKind.Lights"/>; byte +0xCE: 0 auto, 1 on, 2 off). Auto lights them at night and
    /// underground (0x40E6E0); only Off changes the rules (Earth2150.exe 0x40ED90 loc_40F1C2, 0x4B50C0).
    /// </summary>
    public PlatoonLights Lights { get; internal set; }

    // ---- what the script keeps track of
    /// <summary>Where the current fight began (m_1C): the leash's centre; null = none.</summary>
    public (int X, int Y)? Anchor { get; internal set; }
    /// <summary>What started the current attack.</summary>
    public Engagement Engagement { get; internal set; }
    /// <summary>The unit that last hit it and is still to be answered (GetAttacker until ClearAttacker), 0 = none.</summary>
    public int Attacker { get; internal set; }
    /// <summary>
    /// What the weapons fire at without the unit moving for it (the script's CannonFireToTarget): the target of a unit
    /// holding its position, or the attacker a "Verteidigung" unit answers on the move; 0 = none.
    /// </summary>
    public int FireTarget { get; internal set; }
    /// <summary>It was hit since the last behaviour step (the OnHit event).</summary>
    internal bool WasHit { get; set; }
    /// <summary>An ammunition weapon ran empty since the last behaviour step (the OnCannonNoAmmo event).</summary>
    internal bool AmmoRanOut { get; set; }
    /// <summary>Aircraft: a weapon ran dry since its last reload; it flies to rearm when it can (units\Helicopter.eco m_48; SimWorld.Rearm).</summary>
    internal bool ReloadDue { get; set; }
    /// <summary>Aircraft on a rearming trip: the cell it broke off at, where it flies back to (m_30, m_34).</summary>
    internal (int X, int Y) ReloadReturn { get; set; } = NoReloadReturn;
    /// <summary>"No point to go back to" for <see cref="ReloadReturn"/>: cell (0, 0) is a real one, so it cannot stand for it.</summary>
    internal static readonly (int X, int Y) NoReloadReturn = (-1, -1);
    /// <summary>Aircraft on a rearming trip: what it goes on with when it is back (m_44).</summary>
    internal ReloadResume ReloadResume { get; set; }
    /// <summary>Aircraft on a rearming trip: the unit it attacks again when it is back (m_08; 0 = none).</summary>
    internal int ReloadTarget { get; set; }
    /// <summary>Ticks to the script's next state cycle for patrol, escort, retreat and ground fire (the states' "return S, 20").</summary>
    internal int CycleTicks { get; set; }
    /// <summary>Retreat: state cycles until the nearest enemy is looked up again (m_34; 16 cycles while moving).</summary>
    internal int RetreatCycles { get; set; }
    /// <summary>Retreat: the unit it withdraws from (presentation; 0 = none).</summary>
    public int RetreatFrom { get; internal set; }

    /// <summary>Patrol: the two points and the layer; heading for <see cref="PatrolB"/> when <see cref="PatrolToB"/>.</summary>
    public (int X, int Y) PatrolA { get; internal set; }
    public (int X, int Y) PatrolB { get; internal set; }
    internal int PatrolLayer { get; set; }
    internal bool PatrolToB { get; set; }

    /// <summary>Escort: the escorted unit and the place next to it the unit keeps (at most 2 cells each way).</summary>
    public int EscortId { get; internal set; }
    public (int X, int Y) EscortOffset { get; internal set; }

    /// <summary>Ground fire (AttackOnPoint): the cell fired at and its layer.</summary>
    public (int X, int Y) FirePoint { get; internal set; }
    internal int FireLayer { get; set; }
    /// <summary>Ground fire: weapons (bit per weapon) that still owe a shot of this state cycle (CannonFireGround(-1, …, 1)).</summary>
    internal int GroundShots { get; set; }

    // ---- order list (the original's order recording, and the port's Shift queue)
    /// <summary>Orders waiting to be carried out, first next (each a command for this unit alone).</summary>
    internal List<Command> Queue { get; } = [];
    /// <summary>The recorded orders ("Befehle aufzeichnen"); "Aufnahme ausführen" copies them into <see cref="Queue"/>.</summary>
    internal List<Command> Recording { get; } = [];
    /// <summary>"Wiederholen": an order taken from the queue goes to its back again, so the list runs for ever.</summary>
    public bool Repeat { get; internal set; }

    /// <summary>Orders waiting (read only).</summary>
    public IReadOnlyList<Command> QueuedOrders => Queue;
    /// <summary>Recorded orders (read only).</summary>
    public IReadOnlyList<Command> RecordedOrders => Recording;

    /// <summary>
    /// Whether every setting and every tracked value is the default (snapshots and the state hash skip it then), except
    /// <see cref="Lights"/>: it is not tested here, the lights are hashed separately (only with <see cref="PlayRules.NightSight"/>).
    /// </summary>
    internal bool IsDefault =>
        Script == UnitScript.Auto && Movement == MovementMode.FollowEnemy && Fire == FireMode.FireAtWill && Targeting == TargetChoice.Nearest &&
        Retreat == RetreatMode.None && !AttackRuns && FireTarget == 0 && Anchor == null && Engagement == Engagement.Ordered && Attacker == 0 && !WasHit && !AmmoRanOut && CycleTicks == 0 &&
        RetreatCycles == 0 && RetreatFrom == 0 && EscortId == 0 && GroundShots == 0 && Queue.Count == 0 && Recording.Count == 0 && !Repeat &&
        PatrolA == default && PatrolB == default && EscortOffset == default && FirePoint == default && !PatrolToB && PatrolLayer == 0 && FireLayer == 0 &&
        !ReloadDue && ReloadReturn == NoReloadReturn && ReloadResume == ReloadResume.None && ReloadTarget == 0;
}

/// <summary>What an aircraft goes on with when it is back from rearming (units\Helicopter.eco m_44; SimWorld.Rearm).</summary>
public enum ReloadResume : byte
{
    /// <summary>Nothing: it takes its next order.</summary>
    None,
    /// <summary>Its attack on a unit (state S6).</summary>
    Attack,
    /// <summary>Its fire at a ground point (AttackOnPoint, state S7).</summary>
    FireAtPoint,
    /// <summary>The port's attack-move: the fight it was in, else on to the goal [port].</summary>
    AttackMove,
}
