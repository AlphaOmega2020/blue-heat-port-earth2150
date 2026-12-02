using Earth2150.Mission.Campaigns;
using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Xunit;

namespace Earth2150.Mission.Tests;

/// <summary>
/// The campaign's one clock (issue #54, CampaignWorldLink): a fresh home base starts at 12:00 and the campaign script's
/// SetTime moves it on; the mission world takes the base's clock, and a SetTime in either world reaches the other.
/// </summary>
public class CampaignClockTests
{
    private static SimWorld World() => new(new NavGrid(20, 20), seed: 5);

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    [Fact]
    public void A_fresh_home_base_starts_at_noon()
    {
        var homeBase = World();
        CampaignWorldLink.StartClock(homeBase, null);
        Assert.Equal(128, homeBase.ClockStep); // 0x2000 of the 0x4000-tick day: 12:00
        Assert.Equal(0, homeBase.Tick); // only the clock moved
        Assert.Equal(0, homeBase.ClockSets);
    }

    [Fact]
    public void The_campaign_scripts_start_time_sets_the_time_of_day()
    {
        var homeBase = World();
        CampaignWorldLink.StartClock(homeBase, 100);
        // 09:22 (the original: of the next day, noon is past step 100; the port keeps the time of day only, SimWorld.ScriptSetTime).
        Assert.Equal(100, homeBase.ClockStep);
        Assert.Equal(0, homeBase.Tick);
        Assert.Equal(1, homeBase.ClockSets);
    }

    [Fact]
    public void The_mission_world_takes_the_clock_of_the_base()
    {
        var homeBase = World();
        var mission = World();
        Run(homeBase, 500); // a base that has run longer
        CampaignWorldLink.StartClock(homeBase, 100);
        mission.SetClockTick(homeBase.ClockTick);
        Assert.Equal(homeBase.ClockStep, mission.ClockStep);
        Run(homeBase, 700);
        Run(mission, 700);
        Assert.Equal(homeBase.ClockStep, mission.ClockStep);
    }

    [Fact]
    public void A_SetTime_in_either_world_reaches_the_other_after_one_sharing_step()
    {
        var homeBase = World();
        var mission = World();
        int missionSets = 0, baseSets = 0;
        CampaignWorldLink.StartClock(homeBase, null);
        mission.SetClockTick(homeBase.ClockTick);
        CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets);
        Assert.Equal(128, mission.ClockStep);

        mission.ScriptSetTime(10);
        Assert.NotEqual(mission.ClockStep, homeBase.ClockStep);
        CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets);
        Assert.Equal(10, mission.ClockStep);
        Assert.Equal(10, homeBase.ClockStep);

        homeBase.ScriptSetTime(200);
        CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets);
        Assert.Equal(200, homeBase.ClockStep);
        Assert.Equal(200, mission.ClockStep);

        // Nothing new set: the worlds stay as they are.
        CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets);
        Assert.Equal(200, mission.ClockStep);
        Assert.Equal(200, homeBase.ClockStep);
    }

    [Fact]
    public void A_SetTime_of_the_base_scripts_set_up_is_shared_before_the_missions_first_tick_and_does_not_win_over_it()
    {
        // CampaignWorldLink.Create: the link counts the sets made so far, the base script's set-up (before any step) sets the
        // time, and Create shares it at once (ShareClock(0): no world stepped in between). The mission script's SetTime on
        // its first tick then reaches the base through ShareClockNow (1 behind) instead of losing to the set-up's set.
        var homeBase = World();
        var mission = World();
        CampaignWorldLink.StartClock(homeBase, 100);
        mission.SetClockTick(homeBase.ClockTick);
        int missionSets = mission.ClockSets, baseSets = homeBase.ClockSets;

        homeBase.ScriptSetTime(50); // the base script's set-up
        CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets, 0);
        Assert.Equal(50, homeBase.ClockStep);
        Assert.Equal(homeBase.ClockTick, mission.ClockTick); // the mission's first step runs on the set-up's time

        mission.Step();
        mission.ScriptSetTime(10); // the mission script's first tick
        CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets, 1);
        homeBase.Step();
        CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets);
        Assert.Equal(10, mission.ClockStep);
        Assert.Equal(10, homeBase.ClockStep);
        Assert.Equal(mission.ClockTick, homeBase.ClockTick);

        // Without the share in Create both sets would be new at the first ShareClockNow, and the base's earlier one would win.
        var lateBase = World();
        var lateMission = World();
        CampaignWorldLink.StartClock(lateBase, 100);
        lateMission.SetClockTick(lateBase.ClockTick);
        int lateMissionSets = lateMission.ClockSets, lateBaseSets = lateBase.ClockSets;
        lateBase.ScriptSetTime(50);
        lateMission.Step();
        lateMission.ScriptSetTime(10);
        CampaignWorldLink.ShareClock(lateMission, lateBase, ref lateMissionSets, ref lateBaseSets, 1);
        Assert.NotEqual(10, lateMission.ClockStep);
    }

    [Theory]
    [InlineData(32768)]
    [InlineData(40960)]
    [InlineData(24576 + 7)] // a length that divides nothing evenly
    public void At_a_longer_day_the_link_keeps_both_worlds_on_one_clock_every_tick(int length)
    {
        // The carried base keeps its own tick count while the mission starts at 0, so floor(tick × 16384 / length) from each
        // world's own tick 0 would put the clocks one clock tick apart across a step boundary (length 32768: step 71 against
        // step 70, 4 % against 0 %). The link gives the mission world the tick origin of the base's count (SimWorld.ClockTickOrigin)
        // and shares the sets (the game's order: mission step, share 1 behind, base step, share 0 behind), so the clocks agree
        // inside the mission's own step too, also after a script's SetTime of either world.
        var homeBase = World();
        var mission = World();
        homeBase.SetDayLength(length);
        Run(homeBase, 1001);
        CampaignWorldLink.StartClock(homeBase, 60);
        int missionSets = mission.ClockSets, baseSets = homeBase.ClockSets;
        CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets, 0);
        Assert.Equal(length, mission.DayLengthTicks); // the mission takes the base's length of day
        Assert.Equal(homeBase.ClockTick, mission.ClockTick);

        for (var i = 0; i < 600; i++)
        {
            mission.Step();
            // The clock the mission's step just read (it reads the tick before its own increment) is the one the base's step
            // is about to read: the base has not stepped yet, so its clock now is that of the same logical tick.
            Assert.Equal(homeBase.ClockTick, mission.ClockTickAt(mission.Tick - 1));
            if (i == 150)
                mission.ScriptSetTime(66); // the mission script's SetTime: moves the base's clock
            if (i == 400)
                homeBase.ScriptSetTime(176); // the base script's SetTime: moves the mission's
            CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets, 1);
            homeBase.Step();
            CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets, 0);
            Assert.Equal(homeBase.ClockTick, mission.ClockTick);
            Assert.Equal(homeBase.ClockStep, mission.ClockStep);
            Assert.Equal(SimWorld.DaylightOf(homeBase.ClockStep), SimWorld.DaylightOf(mission.ClockStep));
        }
    }

    /// <summary>
    /// One tick of two linked worlds in the game's order (mission step, share 1 behind, base step, share 0 behind): the clock
    /// the mission's step read is the one the base's step reads (the base has not stepped yet), and after the tick both worlds
    /// show one clock.
    /// </summary>
    private static void LinkedTick(SimWorld mission, SimWorld homeBase, ref int missionSets, ref int baseSets)
    {
        mission.Step();
        Assert.Equal(homeBase.ClockTick, mission.ClockTickAt(mission.Tick - 1));
        CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets, 1);
        homeBase.Step();
        CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets, 0);
        Assert.Equal(homeBase.ClockTick, mission.ClockTick);
        Assert.Equal(homeBase.ClockStep, mission.ClockStep);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void At_a_longer_day_a_mission_SetTime_leaves_both_worlds_on_the_set_step(int extraTicks)
    {
        // Length 32768: a world's clock goes up by one on every second tick, and the base (1001 ticks ahead of the mission, an
        // odd number) counts its odd ticks where the mission counts its even ones. A mission SetTime(71) lands on the first
        // clock tick of step 71 (4 % daylight); the base takes the mission's clock of the tick before and its own step adds
        // that tick's increment. With each world scaling its own tick count, one of the two parities (extraTicks 0 or 1) took
        // one clock tick off at the boundary and both worlds ended on step 70 (0 %), as the worlds only compared with each other.
        const int length = 32768;
        var homeBase = World();
        var mission = World();
        homeBase.SetDayLength(length);
        Run(homeBase, 1001);
        CampaignWorldLink.StartClock(homeBase, null);
        int missionSets = mission.ClockSets, baseSets = homeBase.ClockSets;
        CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets, 0);
        for (var i = 0; i < 20 + extraTicks; i++)
            LinkedTick(mission, homeBase, ref missionSets, ref baseSets);

        mission.Step();
        mission.ScriptSetTime(71);
        Assert.Equal(71, mission.ClockStep);
        CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets, 1);
        homeBase.Step();
        CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets, 0);
        Assert.Equal(71, homeBase.ClockStep);
        Assert.Equal(71, mission.ClockStep);
        Assert.Equal(4, SimWorld.DaylightOf(homeBase.ClockStep));
        Assert.Equal(4, SimWorld.DaylightOf(mission.ClockStep));
        Assert.Equal(homeBase.ClockTick, mission.ClockTick);

        for (var i = 0; i < 100; i++)
            LinkedTick(mission, homeBase, ref missionSets, ref baseSets);
    }

    [Fact]
    public void Returning_to_the_original_length_after_a_stopped_clock_leaves_the_worlds_on_one_clock()
    {
        // The day clock command runs in the base's step: the base's tick goes up after the length changed, so at the original's
        // length its clock has gone one tick on, while the mission world takes the length at the share after (its clock kept
        // its phase while stopped). The link copies the base's clock with the changed length, and no later SetTime is needed.
        var homeBase = World();
        var mission = World();
        homeBase.SetDayLength(32768);
        Run(homeBase, 1001);
        CampaignWorldLink.StartClock(homeBase, null);
        int missionSets = mission.ClockSets, baseSets = homeBase.ClockSets;
        CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets, 0);
        for (var i = 0; i < 30; i++)
            LinkedTick(mission, homeBase, ref missionSets, ref baseSets);

        homeBase.Issue(new SetDayClockCommand(1, 0)); // the clock stops
        LinkedTick(mission, homeBase, ref missionSets, ref baseSets);
        Assert.Equal(0, mission.DayLengthTicks);
        var frozen = homeBase.ClockTick;
        for (var i = 0; i < 50; i++)
        {
            LinkedTick(mission, homeBase, ref missionSets, ref baseSets);
            Assert.Equal(frozen, mission.ClockTick);
        }

        homeBase.Issue(new SetDayClockCommand(1, SimWorld.TicksPerDay)); // back to the original's length
        LinkedTick(mission, homeBase, ref missionSets, ref baseSets);
        Assert.Equal(SimWorld.TicksPerDay, mission.DayLengthTicks);
        Assert.Equal((frozen + 1) % SimWorld.TicksPerDay, homeBase.ClockTick % SimWorld.TicksPerDay); // the base's clock went one tick on in that step
        for (var i = 0; i < 100; i++)
            LinkedTick(mission, homeBase, ref missionSets, ref baseSets);
        Assert.Equal((frozen + 101) % SimWorld.TicksPerDay, mission.ClockTick % SimWorld.TicksPerDay);
    }

    [Fact]
    public void A_day_clock_command_with_a_time_to_the_base_reaches_the_mission_at_the_original_length()
    {
        // The game (DayClockSync) sends the command to the home base only; at the original's length of day nothing else would
        // carry the time to the mission world, so the command's time counts as a clock set (SimWorld.SetTimeOfDay).
        var homeBase = World();
        var mission = World();
        CampaignWorldLink.StartClock(homeBase, null);
        mission.SetClockTick(homeBase.ClockTick);
        int missionSets = mission.ClockSets, baseSets = homeBase.ClockSets;
        CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets, 0);
        Assert.Equal(128, mission.ClockStep);

        const int time = 5 * 64; // the start of clock step 5, in ticks of the original's day
        homeBase.Issue(new SetDayClockCommand(1, SimWorld.TicksPerDay, time));
        for (var i = 0; i < 3; i++)
        {
            mission.Step();
            CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets, 1);
            homeBase.Step();
            CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets, 0);
            Assert.Equal(homeBase.ClockTick, mission.ClockTick);
            Assert.Equal(homeBase.ClockStep, mission.ClockStep);
        }

        Assert.Equal(5, homeBase.ClockStep);
        Assert.Equal(5, mission.ClockStep);
    }

    [Fact]
    public void When_both_worlds_set_the_time_in_one_tick_the_bases_wins()
    {
        var homeBase = World();
        var mission = World();
        int missionSets = 0, baseSets = 0;
        mission.ScriptSetTime(10);
        homeBase.ScriptSetTime(200);
        CampaignWorldLink.ShareClock(mission, homeBase, ref missionSets, ref baseSets);
        Assert.Equal(200, homeBase.ClockStep);
        Assert.Equal(200, mission.ClockStep);
    }
}
