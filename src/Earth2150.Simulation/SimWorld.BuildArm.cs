using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// A builder's crane at buildings, walls and bridges, as in Earth2150.exe (0x43AFB0). Turned to its work, the builder raises the
/// crane (0x43BF80, state 66: a countdown of the start range's length), and only then puts the scaffold up. It holds the crane
/// while it works or waits for money (states 67-68), then lowers it (0x43C240, state 69) and is locked until that is over. An
/// order that takes it away meanwhile, a stop too, waits for the crane as well, which always runs the whole end range, also from
/// half way up (0x43BCE0, 0x43B860). The next piece of a wall starts with the crane down again. A builder that is knocked out
/// stands still with its crane as it is. Port: the order is taken over at once and only its execution waits. A builder without
/// the ranges in its rules has no crane to wait for.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>One tick of a builder that is ready to work, turned to its site: raises the crane; true once it is up.</summary>
    private static bool RaiseBuildArm(Unit builder)
    {
        switch (builder.BuildArm)
        {
            case BuildArmPhase.Down when !builder.Stats.HasBuildArm:
            case BuildArmPhase.Up:
                return true;
            case BuildArmPhase.Down:
                builder.BuildArm = BuildArmPhase.Raising;
                builder.BuildArmTicks = builder.Stats.BuildArmRaiseTicks;
                return false;
            case BuildArmPhase.Raising when builder.BuildArmTicks > 0:
                builder.BuildArmTicks--;
                return false;
            case BuildArmPhase.Raising:
                builder.BuildArm = BuildArmPhase.Up;
                return true;
            default:
                return false; // still on its way down
        }
    }

    /// <summary>Starts lowering the crane unless it is down or on its way down.</summary>
    private static void LowerBuildArm(Unit builder)
    {
        if (builder.BuildArm is not (BuildArmPhase.Raising or BuildArmPhase.Up))
            return;
        builder.BuildArm = BuildArmPhase.Lowering;
        builder.BuildArmTicks = builder.Stats.BuildArmLowerTicks;
    }

    /// <summary>One tick of a crane on its way down; true while the builder still has to wait for it.</summary>
    private static bool LoweringBuildArm(Unit builder)
    {
        if (builder.BuildArm != BuildArmPhase.Lowering)
            return false;
        if (builder.IsDisabled)
            return true;
        if (builder.BuildArmTicks > 0)
        {
            builder.BuildArmTicks--;
            return true;
        }

        builder.BuildArm = BuildArmPhase.Down;
        return false;
    }

    /// <summary>After a builder's tick: the crane goes down when the builder no longer stands at a site to build.</summary>
    private static void SettleBuildArm(Unit builder)
    {
        if (builder.Order != UnitOrder.Build || builder.Path.Count > 0)
            LowerBuildArm(builder);
    }
}
