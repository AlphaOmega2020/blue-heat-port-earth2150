namespace Earth2150.Simulation.Units;

/// <summary>
/// What a platoon is made of; the first member decides and units of another kind do not join (the original's platoon
/// type, <c>GetType()</c>: 1 helicopters, 2 ground, 4 ships). Hover units count as ground.
/// </summary>
public enum PlatoonKind
{
    Air = 1,
    Ground = 2,
    Naval = 4,
}

[Flags]
public enum PlatoonFlags
{
    None = 0,
    /// <summary>The original's flag 0x10 for a platoon the computer player sent out on an attack. The port's AI keeps that to itself (its roster knows which platoons are out), so no command sets it; it is only kept in snapshots.</summary>
    OutOnAttack = 0x10,
    /// <summary>The units act on their own (set by attack and enter orders; cleared by move, stop, rotate and the form commands).</summary>
    FreeUnits = 0x1000_0000,
    /// <summary>The units keep their places in the formation.</summary>
    KeepFormation = 0x2000_0000,
    /// <summary>Defensive platoon: answers threats at the base (the original's type "Defensive", "Normal" without the flag).</summary>
    HqDefense = 0x4000_0000,
    /// <summary>(Port) Walls count as targets too (the script's switch that takes the search from mask 13 to mask 29).</summary>
    TargetWalls = 0x0100_0000,
}

/// <summary>What the platoon is doing about enemies (the states of the original script that search and attack).</summary>
public enum PlatoonEngagement
{
    /// <summary>Looking: for whoever attacked a member, then (FollowEnemy) for whatever a member sees.</summary>
    Idle = 0,
    /// <summary>Has picked a target itself: the member that has it in range leads, the others close in (FollowEnemy only) and all fire at it.</summary>
    Chase = 1,
    /// <summary>Attacking what it was ordered to attack until that is dead.</summary>
    Ordered = 2,
}

[Flags]
public enum PlatoonMemberFlags
{
    None = 0,
    /// <summary>Arrived at its place: has taken its path and walked it to the end.</summary>
    Arrived = 0x04,
    /// <summary>Has taken the current chunk of the platoon's path (or its way to its slot).</summary>
    PathValid = 0x08,
    /// <summary>Waits this tick for a member ahead of it.</summary>
    Blocked = 0x10,
    /// <summary>Its path is the platoon's shared chunk, translated to its own cell (not a path of its own).</summary>
    OnPlatoonPath = 0x20,
    /// <summary>(Port) Has been sent to its slot since the last order.</summary>
    Placed = 0x100,
    /// <summary>(Port) Was given an order of its own; the platoon leaves it alone until the next order to the whole platoon.</summary>
    Detached = 0x200,
}

/// <summary>What the platoon is doing as a group.</summary>
public enum PlatoonMotion
{
    /// <summary>Not moving as a group (platoons from before the movement existed, until their next order).</summary>
    None,
    /// <summary>Walking to the goal in chunks of path; the first controlled member sets the pace.</summary>
    Moving,
    /// <summary>Members are stepping into their places around the goal.</summary>
    Forming,
    /// <summary>Arrived and in formation.</summary>
    Holding,
}

[Flags]
public enum PlatoonMoveFlags
{
    None = 0,
    /// <summary>The current chunk reaches the goal.</summary>
    FinalChunk = 1,
    /// <summary>The way is not one the platoon can share (other layer, tunnels, a leader standing where it cannot move): every member plans its own.</summary>
    Individual = 2,
}

/// <summary>The layouts the original's platoon script builds, plus the computer player's.</summary>
public enum PlatoonFormation
{
    /// <summary>A line: the leader in the middle, the others alternately to its right and left.</summary>
    Line = 0,
    /// <summary>A square of the smallest side that holds all, the leader in a corner.</summary>
    Square = 1,
    /// <summary>Four to a row (how the computer player lays out its platoons).</summary>
    Columns4 = 2,
}

/// <summary>"Verfolgen / Position halten": whether the platoon looks for targets itself (SimWorld.PlatoonCombat).</summary>
public enum PlatoonMovementMode
{
    FollowEnemy = 0,
    HoldPosition = 1,
}

/// <summary>
/// Lights of a vehicle (<see cref="UnitBehaviour.Lights"/>) and the platoon's lights button, which sets its members'
/// (units\Platoon.eco: SetLightsMode(-1, mode)): automatic, on, off.
/// </summary>
public enum PlatoonLights
{
    Auto = 0,
    On = 1,
    Off = 2,
}

/// <summary>The last order given to the whole platoon (read by SimWorld.PlatoonMovement and SimWorld.PlatoonCombat).</summary>
public enum PlatoonOrder
{
    None,
    Move,
    AttackMove,
    Attack,
    Enter,
    /// <summary>Shelling a cell (fire at the ground); the units act on their own, like after an attack order.</summary>
    AttackPoint,
}

/// <param name="UnitId">The unit.</param>
/// <param name="Dx">Offset from the leader in cells.</param>
/// <param name="Dy">Offset from the leader in cells.</param>
public readonly record struct PlatoonMember(int UnitId, int Dx, int Dy, PlatoonMemberFlags Flags = PlatoonMemberFlags.None);

/// <summary>
/// A group of units that move and fight together (the original's platoon). Members are ordered with the leader first and
/// carry their offset from the leader in cells; the leader is always at (0, 0) and no unit appears twice. State is only
/// mutated by <see cref="SimWorld"/> during a tick. The rules follow the original engine, see docs/formats/ECO.md.
/// </summary>
public sealed class Platoon
{
    /// <summary>Squares and turns stay far inside this; anything beyond is cut off when a saved platoon is restored.</summary>
    public const int MaxOffset = 1024;

    public required int Id { get; init; }
    public required int Owner { get; init; }
    /// <summary>Set by the first member.</summary>
    public PlatoonKind Kind { get; internal set; }
    /// <summary>A new platoon keeps its formation (the original script's Initialize).</summary>
    public PlatoonFlags Flags { get; internal set; } = PlatoonFlags.KeepFormation;
    public PlatoonMovementMode MovementMode { get; internal set; } = PlatoonMovementMode.HoldPosition;
    public PlatoonLights Lights { get; internal set; }
    /// <summary>Which of the race's five banners (PLATOON_*1-5) the platoon shows, 1..5: the least used when it was made.</summary>
    public int Banner { get; internal set; }
    /// <summary>The lowest number not used by another platoon of the owner with the same banner, from 1.</summary>
    public int Number { get; internal set; }
    public PlatoonOrder Order { get; internal set; }
    public (int X, int Y) TargetCell { get; internal set; }
    public int TargetLayer { get; internal set; }
    public int TargetUnitId { get; internal set; }

    // ---- behaviour (see SimWorld.PlatoonCombat)
    public PlatoonEngagement Engagement { get; internal set; }
    /// <summary>The target of <see cref="PlatoonEngagement.Chase"/> or <see cref="PlatoonEngagement.Ordered"/> (the script's m_18).</summary>
    public int EngageTargetId { get; internal set; }
    /// <summary>The first unit that damaged a member since the platoon last looked for targets (0 = none).</summary>
    public int AttackerId { get; internal set; }

    // ---- movement as a group (see SimWorld.PlatoonMovement)
    /// <summary>Most steps of the shared path handed out at a time (the original keeps 19; longer ways go in chunks).</summary>
    public const int ChunkSteps = 32;
    public PlatoonMotion Motion { get; internal set; }
    /// <summary>Where the leader's place is at the end of the move; members stand at this cell plus their offset (clamped to the map).</summary>
    public (int X, int Y) GoalCell { get; internal set; }
    public int GoalLayer { get; internal set; }
    /// <summary>The leader's place where the current chunk of path starts and ends.</summary>
    public (int X, int Y) ChunkStart { get; internal set; }
    public (int X, int Y) ChunkEnd { get; internal set; }
    /// <summary>The steps of the chunk as 8-direction codes (see <see cref="StepDelta"/>); only the first <see cref="ChunkCount"/> count.</summary>
    internal byte[] ChunkCodes { get; } = new byte[ChunkSteps];
    public int ChunkCount { get; internal set; }
    public PlatoonMoveFlags MoveFlags { get; internal set; }
    /// <summary>Tick at which the pace setter is not waited for any longer (or the forming is over).</summary>
    public int Deadline { get; internal set; }
    /// <summary>Times the platoon at rest has sent members back to their places since the last order (a few times at most).</summary>
    public int Settles { get; internal set; }

    /// <summary>Direction codes in the pathfinder's neighbour order: E, W, S, N, SE, SW, NE, NW.</summary>
    internal static (int Dx, int Dy) StepDelta(int code) => code switch
    {
        0 => (1, 0), 1 => (-1, 0), 2 => (0, 1), 3 => (0, -1), 4 => (1, 1), 5 => (-1, 1), 6 => (1, -1), _ => (-1, -1),
    };

    internal static int StepCode(int dx, int dy) => (dx, dy) switch
    {
        (1, 0) => 0, (-1, 0) => 1, (0, 1) => 2, (0, -1) => 3, (1, 1) => 4, (-1, 1) => 5, (1, -1) => 6, _ => 7,
    };

    internal List<PlatoonMember> MembersInternal { get; } = [];
    /// <summary>The members, leader first.</summary>
    public IReadOnlyList<PlatoonMember> Members => MembersInternal;

    /// <summary>
    /// Orders given to the whole platoon with Shift (SimWorld.Platoons): each starts as an order to every member once the one
    /// before is done. They name the members of the moment they were given; the members of the moment they start get them.
    /// </summary>
    internal List<Command> QueueInternal { get; } = [];
    public IReadOnlyList<Command> QueuedOrders => QueueInternal;
    /// <summary>The unit that leads (0 for a platoon without members, which does not exist for long).</summary>
    public int LeaderId => MembersInternal.Count > 0 ? MembersInternal[0].UnitId : 0;

    public bool Has(PlatoonFlags flags) => (Flags & flags) == flags;

    /// <summary>
    /// Offset of member <paramref name="index"/> in a platoon of <paramref name="count"/> members, as the original's script
    /// computes it. Index 0 (the leader) stays at (0, 0).
    /// </summary>
    public static (int Dx, int Dy) Slot(PlatoonFormation formation, int index, int count)
    {
        if (index <= 0)
            return (0, 0);
        switch (formation)
        {
            case PlatoonFormation.Line:
                return index % 2 != 0 ? (index / 2 + 1, 0) : (-(index / 2), 0);
            case PlatoonFormation.Square:
            {
                var side = 1;
                while (count > side * side)
                    side++;
                return (index % side, index / side);
            }

            case PlatoonFormation.Columns4:
                return (index % 4, index / 4);
            default:
                return (0, 0);
        }
    }

    /// <summary>Lays all members out in <paramref name="formation"/>.</summary>
    internal void Form(PlatoonFormation formation)
    {
        for (var i = 1; i < MembersInternal.Count; i++)
        {
            var (dx, dy) = Slot(formation, i, MembersInternal.Count);
            MembersInternal[i] = MembersInternal[i] with { Dx = dx, Dy = dy };
        }
    }

    /// <summary>
    /// Turns the layout like the original's <c>Turn</c>: only <c>angle &amp; 0xE0</c> counts. 0x40 maps (dx, dy) to
    /// (dy, -dx), 0xC0 to (-dy, dx); 0x80 only negates dx (a mirror, not a half turn); the other values do nothing.
    /// </summary>
    internal void Turn(int angle)
    {
        for (var i = 0; i < MembersInternal.Count; i++)
        {
            var m = MembersInternal[i];
            switch (angle & 0xE0)
            {
                case 0x40:
                    MembersInternal[i] = m with { Dx = m.Dy, Dy = -m.Dx };
                    break;
                case 0x80:
                    MembersInternal[i] = m with { Dx = -m.Dx };
                    break;
                case 0xC0:
                    MembersInternal[i] = m with { Dx = -m.Dy, Dy = m.Dx };
                    break;
            }
        }
    }

    /// <summary>
    /// Makes member <paramref name="index"/> the leader (the original's <c>SetLeader</c>): every offset moves so that this
    /// member is at (0, 0), and it swaps places with the old leader in the list. The shape does not change.
    /// </summary>
    internal void SetLeader(int index)
    {
        if (index <= 0 || index >= MembersInternal.Count)
            return;
        var (ox, oy) = (MembersInternal[index].Dx, MembersInternal[index].Dy);
        for (var i = 0; i < MembersInternal.Count; i++)
            MembersInternal[i] = MembersInternal[i] with { Dx = MembersInternal[i].Dx - ox, Dy = MembersInternal[i].Dy - oy };
        (MembersInternal[0], MembersInternal[index]) = (MembersInternal[index], MembersInternal[0]);
        // The anchors are the leader's place: every slot (anchor + offset) stays where it was.
        GoalCell = (GoalCell.X + ox, GoalCell.Y + oy);
        ChunkStart = (ChunkStart.X + ox, ChunkStart.Y + oy);
        ChunkEnd = (ChunkEnd.X + ox, ChunkEnd.Y + oy);
    }
}
