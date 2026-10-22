namespace Earth2150.Mission;

/// <summary>
/// Script object handles (opaque 32-bit values stored in script variables). 0 = null.
/// Units use their simulation id; players and the mission object live in tagged ranges.
/// </summary>
public static class MissionHandles
{
    /// <summary>The mission (or campaign) object that owns the script; implicit <c>this</c> of mission natives.</summary>
    public const int Mission = 0x2000_0001;

    private const int PlayerTag = 0x4000_0000;
    private const int ForeignTag = 0x1000_0000;
    private const int TagMask = 0x7000_0000;

    public static int Player(int player) => PlayerTag | (player & 0xFF);

    public static bool IsPlayer(int handle) => (handle & TagMask) == PlayerTag;

    public static int PlayerOf(int handle) => handle & 0xFF;

    /// <summary>Unit handles are simulation ids (positive, below the tagged ranges).</summary>
    public static bool IsUnit(int handle) => handle > 0 && handle < Mission;

    /// <summary>
    /// A unit of another world of the same campaign (the LC hero in the home base, seen from a mission): world number and
    /// the unit's id there. Resolved through the campaign's world link (<see cref="Campaigns.CampaignWorldLink.Locate"/>).
    /// </summary>
    public static int Foreign(int world, int unitId) => ForeignTag | ((world & 0xF) << 24) | (unitId & 0xFF_FFFF);

    public static bool IsForeign(int handle) => (handle & TagMask) == ForeignTag;

    public static int ForeignWorld(int handle) => (handle >> 24) & 0xF;

    public static int ForeignId(int handle) => handle & 0xFF_FFFF;
}
