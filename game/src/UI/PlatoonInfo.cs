using Earth2150.Simulation.Units;

namespace Earth2150.UI;

/// <summary>
/// What the platoon panels show and the buttons cycle through (issue #10). Engine-free, so tests/Earth2150.Controls.Tests links this
/// file. The platoon model keeps no "current formation", only each member's offset from the leader, so the shape is recognised
/// from the offsets: turning (the buttons turn by a quarter) and changing the leader move offsets but keep the shape.
/// </summary>
public static class PlatoonInfo
{
    private static readonly PlatoonFormation[] Shapes = [PlatoonFormation.Line, PlatoonFormation.Square, PlatoonFormation.Columns4];

    /// <summary>The formation whose layout the platoon has now, up to turning and shifting (so after a handover of the lead too); null when it matches none (a platoon made from units as they stood).</summary>
    public static PlatoonFormation? Formation(Platoon platoon)
    {
        // The command card asks every frame while a platoon is selected: plain loops, no allocation.
        var members = platoon.Members;
        if (members.Count < 2)
            return null;
        int minX = int.MaxValue, minY = int.MaxValue;
        for (var i = 0; i < members.Count; i++)
        {
            minX = Math.Min(minX, members[i].Dx);
            minY = Math.Min(minY, members[i].Dy);
        }

        foreach (var shape in Shapes)
        {
            for (var turn = 0; turn < 4; turn++)
            {
                if (SameShape(members, minX, minY, shape, turn))
                    return shape;
            }
        }

        return null;
    }

    /// <summary>The <paramref name="index"/>-th place of <paramref name="shape"/> after <paramref name="turn"/> of the buttons' quarter turns ((dx, dy) to (dy, -dx)).</summary>
    private static (int Dx, int Dy) TurnedSlot(PlatoonFormation shape, int index, int count, int turn)
    {
        var slot = Platoon.Slot(shape, index, count);
        for (var t = 0; t < turn; t++)
            slot = (slot.Dy, -slot.Dx);
        return slot;
    }

    /// <summary>
    /// Whether the members' offsets, moved so that the smallest x and y are 0, are the places of the turned shape moved the same
    /// way. A shape's places are all different, so each side holding every point of the other (with as many points) is equality.
    /// </summary>
    private static bool SameShape(IReadOnlyList<PlatoonMember> members, int minX, int minY, PlatoonFormation shape, int turn)
    {
        var count = members.Count;
        int shapeX = int.MaxValue, shapeY = int.MaxValue;
        for (var i = 0; i < count; i++)
        {
            var (dx, dy) = TurnedSlot(shape, i, count, turn);
            shapeX = Math.Min(shapeX, dx);
            shapeY = Math.Min(shapeY, dy);
        }

        for (var i = 0; i < count; i++)
        {
            var (dx, dy) = TurnedSlot(shape, i, count, turn);
            var found = false;
            for (var j = 0; !found && j < count; j++)
                found = members[j].Dx - minX == dx - shapeX && members[j].Dy - minY == dy - shapeY;
            if (!found)
                return false;
        }

        for (var j = 0; j < count; j++)
        {
            var found = false;
            for (var i = 0; !found && i < count; i++)
            {
                var (dx, dy) = TurnedSlot(shape, i, count, turn);
                found = members[j].Dx - minX == dx - shapeX && members[j].Dy - minY == dy - shapeY;
            }

            if (!found)
                return false;
        }

        return true;
    }

    /// <summary>The next layout for the formation button: a line becomes a square, anything else a line.</summary>
    public static PlatoonFormation NextFormation(Platoon platoon) => Formation(platoon) == PlatoonFormation.Line ? PlatoonFormation.Square : PlatoonFormation.Line;

    public static PlatoonMovementMode Next(PlatoonMovementMode mode) =>
        mode == PlatoonMovementMode.FollowEnemy ? PlatoonMovementMode.HoldPosition : PlatoonMovementMode.FollowEnemy;

    /// <summary>How strongly lights that are switched on show in daylight (0..1; at night they are at full strength anyway).</summary>
    public const float LightsOnStrength = 0.6f;

    /// <summary>
    /// How strongly a unit's lights show at <paramref name="darkness"/> (0 = day, 1 = night) under its platoon's lights button:
    /// automatic follows the darkness (units in no platoon too), on keeps them lit by day as well, off shows none.
    /// </summary>
    public static float LightStrength(PlatoonLights lights, float darkness) => lights switch
    {
        PlatoonLights.On => Math.Max(darkness, LightsOnStrength),
        PlatoonLights.Off => 0f,
        _ => darkness,
    };

    public static PlatoonLights Next(PlatoonLights lights) => lights switch
    {
        PlatoonLights.Auto => PlatoonLights.On,
        PlatoonLights.On => PlatoonLights.Off,
        _ => PlatoonLights.Auto,
    };
}
