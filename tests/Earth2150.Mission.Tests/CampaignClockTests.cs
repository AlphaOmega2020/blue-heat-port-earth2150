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
