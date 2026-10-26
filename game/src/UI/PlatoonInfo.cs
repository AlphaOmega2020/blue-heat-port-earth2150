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
        var members = platoon.Members;
        if (members.Count < 2)
            return null;
        var actual = Normalise(members.Select(m => (m.Dx, m.Dy)).ToList());
        foreach (var shape in Shapes)
        {
            var offsets = Enumerable.Range(0, members.Count).Select(i => Platoon.Slot(shape, i, members.Count)).ToList();
            for (var turn = 0; turn < 4; turn++)
            {
                if (Normalise(offsets).SequenceEqual(actual))
                    return shape;
                offsets = offsets.Select(o => (Dx: o.Dy, Dy: -o.Dx)).ToList(); // the buttons' quarter turn: (dx, dy) -> (dy, -dx)
            }
        }

        return null;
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

    /// <summary>Offsets moved so that the smallest x and y are 0, in a fixed order: equal shapes compare equal wherever they sit.</summary>
    private static List<(int Dx, int Dy)> Normalise(List<(int Dx, int Dy)> offsets)
    {
        int minX = offsets.Min(o => o.Dx), minY = offsets.Min(o => o.Dy);
        return offsets.Select(o => (Dx: o.Dx - minX, Dy: o.Dy - minY)).OrderBy(o => o.Dy).ThenBy(o => o.Dx).ToList();
    }
}
