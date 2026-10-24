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
    /// <summary>The computer player sent the platoon out on an attack (the original's flag 0x10; set by the AI, stage 5).</summary>
    OutOnAttack = 0x10,
    /// <summary>The units act on their own (set by attack and enter orders; cleared by move, stop, rotate and the form commands).</summary>
    FreeUnits = 0x1000_0000,
    /// <summary>The units keep their places in the formation.</summary>
    KeepFormation = 0x2000_0000,
    /// <summary>Defensive platoon: answers threats at the base (the original's type "Defensive", "Normal" without the flag).</summary>
    HqDefense = 0x4000_0000,
}

[Flags]
public enum PlatoonMemberFlags
{
    None = 0,
    /// <summary>Arrived at its place (set by the movement of stage 2).</summary>
    Arrived = 0x04,
    PathValid = 0x08,
    /// <summary>Waits for a neighbour.</summary>
    Blocked = 0x10,
    OnPlatoonPath = 0x20,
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

/// <summary>"Verfolgen / Position halten": whether the platoon looks for targets itself (stage 3).</summary>
public enum PlatoonMovementMode
{
    FollowEnemy = 0,
    HoldPosition = 1,
}

/// <summary>Lights button of the platoon: automatic, on, off (presentation only).</summary>
public enum PlatoonLights
{
    Auto = 0,
    On = 1,
    Off = 2,
}

/// <summary>The last order given to the whole platoon (read by the movement and behaviour of the later stages).</summary>
public enum PlatoonOrder
{
    None,
    Move,
    AttackMove,
    Attack,
    Enter,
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

    internal List<PlatoonMember> MembersInternal { get; } = [];
    /// <summary>The members, leader first.</summary>
    public IReadOnlyList<PlatoonMember> Members => MembersInternal;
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
    }
}
