using Earth2150.Formats;
using Earth2150.Formats.Par;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;
using Earth2150.Mission.Campaigns;
using Earth2150.Simulation;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

/// <summary>
/// The campaign flow as in the original (docs/ROADMAP.md, "Two-world campaign"): the campaign starts in its home base,
/// which runs on its own with its base script between missions (no mission area: the original's world 0 was empty); the
/// globe starts a mission next to the running base, which goes on there exactly; after the mission the base goes on
/// alone from the end of the mission. Headless with the original scripts; skipped without an install.
/// </summary>
public class CampaignFlowTests(ITestOutputHelper output)
{
    private sealed record Install(GameFileSystem Fs, ParDatabase Rules, MissionCatalog Catalog, LanguageFile Language);

    private static readonly Lazy<Install?> Game = new(() =>
    {
        var dir = GameInstall.Find();
        if (dir == null)
            return null;
        var fs = GameFileSystem.Mount(dir);
        return new Install(fs, ParDatabase.Load(fs), MissionCatalog.Build(fs), LanguageFile.Load(fs));
    });

    private bool TryGame(out Install game)
    {
        game = Game.Value!;
        if (game != null)
            return true;
        output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
        return false;
    }

    /// <summary>The home base on its own, as the game runs it between missions: its level, its script, the link without a mission.</summary>
    private sealed record Home(SimWorld Base, CampaignWorldLink Link)
    {
        public void Step()
        {
            Base.Step();
            Link.BaseRuntime.Tick();
            Link.Tick();
        }
    }

    private Home EnterBase(Install game, CampaignRuntime campaign, TransportMode mode = TransportMode.Auto)
    {
        var home = campaign.State.HomeBase!;
        var (world, mis) = HeadlessLevel.Load(game.Fs, game.Rules, home.Level);
        var link = CampaignWorldLink.Create(new CampaignWorldSetup
        {
            Base = world, BaseMission = mis, BaseLevel = home.Level, BaseWorldNumber = campaign.State.ActiveWorld, Files = game.Fs, Catalog = game.Catalog,
            Rules = game.Rules, Language = game.Language, Campaign = campaign.State.Campaign, LocalPlayer = campaign.State.LocalPlayer,
            CarryOver = campaign.CarryOver(null), State = campaign.State.BaseWorld, Log = output.WriteLine, TransportMode = mode,
        });
        return new Home(world, link);
    }

    /// <summary>A world's own state hash (a link's part left out: each game's link counts its own ticks).</summary>
    private static ulong WorldHash(SimWorld world)
    {
        var linked = world.LinkedHash;
        world.LinkedHash = null;
        try
        {
            return world.StateHash();
        }
        finally
        {
            world.LinkedHash = linked;
        }
    }

    /// <summary>A free site with open ground around it, near a cell.</summary>
    private static (int X, int Y)? FreeSite(SimWorld world, (int X, int Y) near)
    {
        bool Open(int x, int y) => world.Nav.InBounds(x, y) && world.Nav.IsPassable(x, y) && !world.Nav.IsOccupied(x, y) && !world.Nav.IsWater(x, y) &&
                                   !world.Units.Any(u => u.IsAlive && !u.IsStructure && u.Position.Cell == (x, y));
        for (var r = 4; r < 30; r++)
        {
            for (var dy = -r; dy <= r; dy++)
            {
                for (var dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                        continue;
                    int x0 = near.X + dx, y0 = near.Y + dy;
                    var ok = true;
                    foreach (var (cx, cy) in SimWorld.FootprintOf(world.StatsResolver!("EDBPP"), (x0, y0), 0))
                    {
                        for (var y = cy - 1; y <= cy + 1 && ok; y++)
                        {
                            for (var x = cx - 1; x <= cx + 1 && ok; x++)
                                ok = Open(x, y);
                        }
                    }

                    if (ok)
                        return (x0, y0);
                }
            }
        }

        return null;
    }

    [Theory]
    [InlineData(TransportMode.Auto)]
    [InlineData(TransportMode.Original)]
    public void A_busy_base_left_and_entered_again_goes_on_exactly(TransportMode mode)
    {
        if (!TryGame(out var game))
            return;
        var campaign = CampaignRuntime.New(game.Fs, "CampaignED", log: output.WriteLine);
        var player = campaign.State.LocalPlayer;
        var live = EnterBase(game, campaign, mode);
        for (var t = 0; t < 100; t++)
            live.Step();

        // Busy: the builders put up a power plant, the other units drive off (the original model's transporter takes two
        // of them on board and sets them down again).
        var builders = live.Base.Units.Where(u => u is { IsAlive: true, Stats.CanBuild: true } && u.Owner == player).Select(u => u.Id).ToList();
        Assert.NotEmpty(builders);
        var site = FreeSite(live.Base, live.Base.Find(builders[0])!.Position.Cell);
        Assert.NotNull(site);
        live.Base.SetMoney(player, 20000);
        live.Base.Issue(new BuildCommand(player, builders, "EDBPP", site.Value.X, site.Value.Y, 0));
        var others = live.Base.Units.Where(u => u is { IsAlive: true, IsStructure: false, Stats.CanBuild: false, Stats.TransportCapacity: 0 } && u.Owner == player)
            .Select(u => u.Id).ToList();
        var riders = mode == TransportMode.Original ? others.Take(2).ToList() : [];
        if (riders.Count > 0)
            live.Base.Issue(new TravelCommand(player, riders, CampaignWorldLink.MissionWorldNumber));
        var (cx, cy) = (live.Base.Nav.Width / 2, live.Base.Nav.Height / 2);
        live.Base.Issue(new MoveCommand(player, others.Except(riders).ToList(), cx, cy));
        for (var t = 0; t < 400 && riders.Count > 0 && live.Base.TransporterOf(player) is not { Cargo.Count: 2 }; t++)
            live.Step();
        if (riders.Count > 0)
            Assert.Equal(2, live.Base.TransporterOf(player)!.Cargo.Count);

        var builder = live.Base.Find(builders[0])!;
        for (var t = 0; t < 600 && (t < 15 || live.Base.Find(builder.BuildSiteId) is not { BuildProgress.Raw: > 0 }); t++)
            live.Step();
        // The unloading begins once the site is up (the builder's crane goes up first), so both are under way at the capture.
        if (riders.Count > 0)
        {
            var craft = live.Base.TransporterOf(player)!;
            live.Base.Issue(new TransporterUnloadCommand(player, craft.UnitId));
            for (var t = 0; t < 400 && craft.Cargo.Count > 1; t++)
                live.Step();
        }

        Assert.Equal(Simulation.Units.UnitOrder.Build, builder.Order);
        Assert.True(live.Base.Find(builder.BuildSiteId) is { UnderConstruction: true } building && building.BuildProgress > Simulation.Math.Fix.Zero);
        Assert.Contains(live.Base.Units, u => u.Owner == player && u.IsMoving && u.Order == Simulation.Units.UnitOrder.Move);
        if (riders.Count > 0)
            Assert.Equal(TransporterPhase.Unloading, live.Base.TransporterOf(player)!.Phase);

        // Left for the menu ("Fortsetzen" goes on from here): the campaign takes the base along and is saved.
        var captured = live.Link.CaptureBase();
        var kept = CampaignRuntime.Load(game.Fs, campaign.State.Clone());
        kept.ContinueBase(captured, live.Link.Ticks, Research(live.Base, player));
        var json = kept.State.ToJson();

        // Entered again: the same world on the same tick, going on with everything it was doing, tick by tick like the
        // base that was never left (the script too).
        var again = EnterBase(game, CampaignRuntime.Load(game.Fs, CampaignState.FromJson(json)), mode);
        Assert.True(again.Link.Continued);
        Assert.Equal(live.Base.Tick, again.Base.Tick);
        Assert.Equal(live.Base.Tick, again.Link.BaseTickAtStart);
        Assert.Equal(WorldHash(live.Base), WorldHash(again.Base));
        Assert.Equal(Json(captured.World), Json(again.Base.CaptureSnapshot()));
        Assert.Equal(Simulation.Units.UnitOrder.Build, again.Base.Find(builders[0])!.Order);
        Assert.Equal(builder.BuildSiteId, again.Base.Find(builders[0])!.BuildSiteId);
        if (riders.Count > 0)
            Assert.Equal((TransporterPhase.Unloading, 1), (again.Base.TransporterOf(player)!.Phase, again.Base.TransporterOf(player)!.Cargo.Count));
        for (var t = 0; t < 1200; t++)
        {
            live.Step();
            again.Step();
            Assert.True(WorldHash(live.Base) == WorldHash(again.Base), $"diverged at base tick {live.Base.Tick}");
        }

        Assert.Equal(live.Link.BaseRuntime.MissionTime, again.Link.BaseRuntime.MissionTime);
        Assert.Equal(Json(live.Base.CaptureSnapshot()), Json(again.Base.CaptureSnapshot()));
        Assert.Contains(again.Base.Units, u => u is { TypeId: "EDBPP", UnderConstruction: false } && u.Owner == player);

        // The same base taken to the first mission instead: it goes on there too (the builder on its site, the original
        // model's transporter unloading over the base's landing zone).
        var next = CampaignRuntime.Load(game.Fs, CampaignState.FromJson(json));
        var (mission, missionRuntime, link) = StartMission(game, next, next.State.AvailableMissions.First().Number, mode);
        Assert.NotNull(captured.World);
        Assert.Equal(captured.World!.Tick, link.Base.Tick);
        Assert.Equal(Json(captured.World), Json(link.Base.CaptureSnapshot()));
        Assert.Equal((Simulation.Units.UnitOrder.Build, builder.BuildSiteId), (link.Base.Find(builders[0])!.Order, link.Base.Find(builders[0])!.BuildSiteId));
        if (riders.Count > 0)
        {
            var transporter = link.Base.TransporterOf(player)!;
            Assert.Equal((TransporterPhase.Unloading, 1, captured.World.Transporters[0].PhaseTick), (transporter.Phase, transporter.Cargo.Count, transporter.PhaseTick));
            var unloaded = 0;
            for (var t = 0; t < SimWorld.TransporterUnloadTicks * 2 && transporter.Cargo.Count > 0; t++)
            {
                mission.Step();
                missionRuntime.Tick();
                link.ShareClockNow();
                link.Base.Step();
                link.BaseRuntime.Tick();
                link.Tick();
                unloaded += link.Base.Events.OfType<UnitUnloaded>().Count();
            }

            Assert.Empty(transporter.Cargo);
            Assert.Equal(1, unloaded); // the second unit, set down at the base next to the mission
        }

        output.WriteLine($"{mode}: carried at base tick {captured.World!.Tick} ({captured.World.Entities.Count} entities, {json.Length / 1024} KiB of campaign state), " +
                         $"identical for 1200 ticks after");
    }

    private (SimWorld Mission, MissionRuntime Runtime, CampaignWorldLink Link) StartMission(Install game, CampaignRuntime campaign, int number,
        TransportMode mode = TransportMode.Auto)
    {
        var launch = campaign.StartMission(number);
        var (world, mis) = HeadlessLevel.Load(game.Fs, game.Rules, launch.Mission.Level);
        var rt = MissionRuntime.Create(world, game.Fs, mis, launch.Mission.Level, new MissionContext
        {
            Catalog = game.Catalog, Language = game.Language, Rules = game.Rules, CarryOver = launch.CarryOver, Campaign = campaign.State.Campaign,
            LocalPlayer = campaign.State.LocalPlayer, HomeBaseDelivery = false,
        });
        var home = campaign.State.HomeBase!;
        var (baseWorld, baseMis) = HeadlessLevel.Load(game.Fs, game.Rules, home.Level);
        var link = CampaignWorldLink.Create(new CampaignWorldSetup
        {
            Mission = world, MissionRuntime = rt, Base = baseWorld, BaseMission = baseMis, BaseLevel = home.Level,
            BaseWorldNumber = campaign.State.ActiveWorld, Files = game.Fs, Catalog = game.Catalog, Rules = game.Rules, Language = game.Language,
            Campaign = campaign.State.Campaign, LocalPlayer = campaign.State.LocalPlayer, CarryOver = launch.CarryOver,
            State = campaign.State.BaseWorld, FlightDistance = 10, Log = output.WriteLine, TransportMode = mode,
        });
        return (world, rt, link);
    }

    private static List<string> Research(SimWorld world, int player) =>
        world.Player(player).Research.Completed.Order().Select(id => world.ResearchCatalog[id]).Where(d => !d.Gate).Select(d => d.Name).ToList();

    private static string Json<T>(T value) => System.Text.Json.JsonSerializer.Serialize(value);

    [Fact]
    public void Campaign_lives_in_its_base_between_missions_and_the_base_goes_on_next_to_each_mission()
    {
        if (!TryGame(out var game))
            return;
        var campaign = CampaignRuntime.New(game.Fs, "CampaignED", log: output.WriteLine);
        const int player = 2;

        // The campaign script's SetTime(100) is taken into the state and handed on to the base worlds (CampaignWorldLink.StartClock).
        Assert.Equal(100, campaign.State.StartTime);
        Assert.Equal(100, campaign.CarryOver(null).StartTime);
        Assert.Equal(100, campaign.CarryOver(0).StartTime);

        // 1. A new campaign starts in its main base: the base script's set-up (goals, the opening briefings).
        var first = EnterBase(game, campaign);
        Assert.False(first.Link.HasMission);
        Assert.False(first.Link.Continued);
        Assert.Contains(first.Link.BaseRuntime.Goals, g => g.TextId == "translateGoalSendMoneyToSpace");
        Assert.True(campaign.State.ChooseMissionEnabled);
        Assert.NotEmpty(campaign.State.AvailableMissions);

        // Nothing can fly to a mission area yet; the transporter takes credits on board.
        var zone = first.Base.Units.First(u => u.Owner == player && u.Stats.Structure?.Role == Simulation.Units.StructureRole.LandingZone).Id;
        var unit = first.Base.Units.First(u => u.Owner == player && !u.IsStructure).Id;
        first.Base.Issue(new TravelCommand(player, [unit], CampaignWorldLink.MissionWorldNumber));
        first.Base.Issue(new TransporterCreditsCommand(player, zone, 5000));
        first.Step();
        Assert.Contains(first.Base.Events, e => e is CommandRejected r && r.Player == player);
        Assert.Empty(first.Base.Travelling);
        Assert.Equal(5000, first.Base.TransporterCredits(player));
        for (var t = 0; t < 600; t++)
            first.Step();
        Assert.Equal(first.Base.Tick, first.Link.Ticks);
        // The opening briefings: the campaign's goal and "click the rotating globe to choose the first mission".
        Assert.Contains(first.Link.BaseRuntime.Messages, m => m.TextId == "translateStartFirstMission");

        // The same base run twice hashes the same (the link's state, the base script's clock, is in it).
        var again = EnterBase(game, CampaignRuntime.New(game.Fs, "CampaignED"));
        again.Base.Issue(new TravelCommand(player, [unit], CampaignWorldLink.MissionWorldNumber));
        again.Base.Issue(new TransporterCreditsCommand(player, zone, 5000));
        for (var t = 0; t < 601; t++)
            again.Step();
        Assert.Equal(first.Base.StateHash(), again.Base.StateHash());

        // 2. The globe starts the first mission: the base goes on next to it from exactly here.
        first.Base.SetMoney(player, 4321);
        var captured = first.Link.CaptureBase();
        Assert.Equal(0, captured.Missions);
        Assert.Equal(first.Link.Ticks, captured.Ticks);
        var ticksBefore = campaign.State.CampaignTicks;
        campaign.ContinueBase(captured, first.Link.Ticks, Research(first.Base, player));
        Assert.Equal(ticksBefore + first.Link.Ticks, campaign.State.CampaignTicks);
        var stateJson = campaign.State.ToJson(); // the save point before the mission
        var number = campaign.State.AvailableMissions.First().Number;
        var (mission, missionRuntime, link) = StartMission(game, CampaignRuntime.Load(game.Fs, CampaignState.FromJson(stateJson)), number);
        Assert.True(link.HasMission);
        Assert.True(link.Continued);
        Assert.Equal(Json(captured.World), Json(link.Base.CaptureSnapshot()));
        Assert.Equal(captured.Script!.MissionTime, link.BaseRuntime.MissionTime);
        Assert.Equal(4321, link.Base.Player(player).Money);
        Assert.Equal(5000, link.Base.TransporterCredits(player));

        for (var t = 0; t < 300; t++)
        {
            mission.Step();
            missionRuntime.Tick();
            link.ShareClockNow();
            link.Base.Step();
            link.BaseRuntime.Tick();
            link.Tick();
        }

        // 3. The mission is won: back in the base, which goes on alone from the end of the mission.
        var campaignAfter = CampaignRuntime.Load(game.Fs, CampaignState.FromJson(stateJson));
        campaignAfter.StartMission(number);
        missionRuntime.ForceEnd(won: true);
        var outcome = CampaignMissionOutcome.From(missionRuntime, null);
        Assert.Equal(1, outcome.BaseWorld!.Missions);
        campaignAfter.CompleteMission(outcome);
        Assert.Equal(CampaignMissionResult.Accomplished, campaignAfter.State.Mission(number)!.State);
        var back = EnterBase(game, CampaignRuntime.Load(game.Fs, CampaignState.FromJson(campaignAfter.State.ToJson())));
        Assert.False(back.Link.HasMission);
        Assert.True(back.Link.Continued);
        Assert.Equal(Json(outcome.BaseWorld.World), Json(back.Base.CaptureSnapshot()));
        Assert.Equal(outcome.BaseWorld.Script!.MissionTime, back.Link.BaseRuntime.MissionTime);
        back.Step();
        Assert.Equal(outcome.BaseWorld.Script.MissionTime + 1, back.Link.BaseRuntime.MissionTime);
        output.WriteLine($"base: {captured.Ticks} ticks alone, then {outcome.BaseWorld.Ticks - captured.Ticks} next to {campaignAfter.State.Mission(number)!.Level}; " +
                         $"campaign time {campaignAfter.State.CampaignTicks}; available now {string.Join(", ", campaignAfter.State.AvailableMissions.Select(m => m.Level))}");
    }

    /// <summary>Where the LC hero is when the base is taken along to the campaign's next game.</summary>
    public enum HeroTrip
    {
        BackInTheBase,
        OnBoardAtTheBase,
        FlyingToTheMission,
        OnBoardInTheMission,
        FlyingToTheBase,
        /// <summary>The original's transporter is back over the base's landing zone, not unloaded.</summary>
        BackOnBoardAtTheBase,
        LeftInTheMission,
        /// <summary>Another unit of the player boards before him at the base, so his place on board is the second.</summary>
        SecondOnBoardAtTheBase,
        /// <summary>The same in the mission area.</summary>
        SecondOnBoardInTheMission,
        /// <summary>The mission's script hands him to another player and back after he was set down there (a new id each time).</summary>
        GivenAwayAndBack,
        /// <summary>
        /// The mission's script hands him to another player and back in the very tick he is set down there, before the link's tick
        /// (the original's transporter): the link has not registered him yet, and he boards later under the id of the last hand-over.
        /// </summary>
        HandedOverWhenSetDown,
        /// <summary>On board in the mission area when it ends, and the base has no landing zone to come back to.</summary>
        WithoutALandingZone,
        /// <summary>He still drives to the base's landing zone for the mission area when it ends.</summary>
        DrivingToTheLandingZone,
    }

    private const int LcPlayer = 3;

    /// <summary>What the base script sees of its script unit 0 (the LC hero): in the base, or elsewhere (on board, in the mission area).</summary>
    private static bool BaseScriptFindsTheHero(CampaignWorldLink link, int slot) =>
        link.BaseRuntime.ResolveUnit(slot) != null || link.Locate(link.BaseWorldNumber, slot) != null;

    /// <summary>
    /// Runs "unit.ChangePlayer(GetPlayer(player))" through the real script host of a runtime, as a mission script's GiveTo or
    /// ChangePlayer does (MissionRuntime.Transfer is internal): the unit is re-created under a new id.
    /// </summary>
    private static void ScriptChangePlayer(MissionRuntime runtime, int unit, int player)
    {
        var asm = new EcoAssembler { DataSize = 16, Commands = new (int, int)[10], Events = new int[22] };
        asm.States.Add(asm.Position);
        asm.Prologue()
            .MovEax(player).PushEax().PushEbx().CallNative(894).MovMemberEax(8)                  // m_08 = GetPlayer(player)
            .MovEaxMember(8).PushEax().MovEax(unit).PushEax().CallNative(983)                    // unit.ChangePlayer(m_08)
            .MovEax(1).MovMemberEax(0).MovEax(20).Epilogue();
        asm.States.Add(asm.Position);
        asm.Prologue().MovEax(1).MovMemberEax(0).MovEax(20).Epilogue();
        Assert.NotNull(runtime.Instance);
        var script = Earth2150.Scripting.ScriptInstance.Create(asm.Parse("change-player.eco", 14), runtime.Instance.Host, MissionHandles.Mission);
        script.Tick();
        Assert.Empty(runtime.Faults);
    }

    private static int HeroMission(CampaignRuntime campaign) =>
        campaign.State.Missions.First(m => m.Level.Equals("!312", StringComparison.OrdinalIgnoreCase)).Number;

    /// <summary>The campaign with the base as it was left, through JSON as it is saved.</summary>
    private static CampaignRuntime GoOn(Install game, string campaignJson, CampaignBaseWorldState left)
    {
        var state = CampaignState.FromJson(campaignJson);
        state.BaseWorld = left;
        return CampaignRuntime.Load(game.Fs, state.Clone());
    }

    /// <summary>The hero stands in the base, and the base script finds him as its script unit 0.</summary>
    private static void AssertHeroStandsInTheBase(CampaignWorldLink link)
    {
        var hero = Assert.Single(link.Base.Units, u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint);
        Assert.Same(hero, link.BaseRuntime.ResolveUnit(link.Base.Scripting.Player(LcPlayer).GetScriptUnit(0)));
    }

    [Theory]
    [InlineData(TransportMode.Auto, HeroTrip.BackInTheBase, TransportMode.Auto)]
    [InlineData(TransportMode.Auto, HeroTrip.OnBoardAtTheBase, TransportMode.Auto)]
    [InlineData(TransportMode.Auto, HeroTrip.FlyingToTheMission, TransportMode.Auto)]
    [InlineData(TransportMode.Auto, HeroTrip.OnBoardInTheMission, TransportMode.Auto)]
    [InlineData(TransportMode.Auto, HeroTrip.FlyingToTheBase, TransportMode.Auto)]
    [InlineData(TransportMode.Auto, HeroTrip.LeftInTheMission, TransportMode.Auto)]
    [InlineData(TransportMode.Original, HeroTrip.BackInTheBase, TransportMode.Original)]
    [InlineData(TransportMode.Original, HeroTrip.OnBoardAtTheBase, TransportMode.Original)]
    [InlineData(TransportMode.Original, HeroTrip.FlyingToTheMission, TransportMode.Original)]
    [InlineData(TransportMode.Original, HeroTrip.OnBoardInTheMission, TransportMode.Original)]
    [InlineData(TransportMode.Original, HeroTrip.FlyingToTheBase, TransportMode.Original)]
    [InlineData(TransportMode.Original, HeroTrip.BackOnBoardAtTheBase, TransportMode.Original)]
    [InlineData(TransportMode.Original, HeroTrip.LeftInTheMission, TransportMode.Original)]
    [InlineData(TransportMode.Auto, HeroTrip.SecondOnBoardAtTheBase, TransportMode.Auto)]
    [InlineData(TransportMode.Auto, HeroTrip.SecondOnBoardInTheMission, TransportMode.Auto)]
    [InlineData(TransportMode.Auto, HeroTrip.GivenAwayAndBack, TransportMode.Auto)]
    [InlineData(TransportMode.Original, HeroTrip.SecondOnBoardAtTheBase, TransportMode.Original)]
    [InlineData(TransportMode.Original, HeroTrip.SecondOnBoardInTheMission, TransportMode.Original)]
    [InlineData(TransportMode.Original, HeroTrip.GivenAwayAndBack, TransportMode.Original)]
    [InlineData(TransportMode.Original, HeroTrip.HandedOverWhenSetDown, TransportMode.Original)]
    // The option changes between the games: from Auto to Original with the transporter in the air; from Original to Auto with
    // the transporter in the air, with him on board in the mission area, and with an order to board that is not carried out.
    [InlineData(TransportMode.Auto, HeroTrip.FlyingToTheMission, TransportMode.Original)]
    [InlineData(TransportMode.Original, HeroTrip.FlyingToTheBase, TransportMode.Auto)]
    [InlineData(TransportMode.Original, HeroTrip.OnBoardInTheMission, TransportMode.Auto)]
    [InlineData(TransportMode.Auto, HeroTrip.DrivingToTheLandingZone, TransportMode.Auto)]
    [InlineData(TransportMode.Original, HeroTrip.DrivingToTheLandingZone, TransportMode.Auto)]
    [InlineData(TransportMode.Original, HeroTrip.DrivingToTheLandingZone, TransportMode.Original)]
    [InlineData(TransportMode.Original, HeroTrip.WithoutALandingZone, TransportMode.Original)]
    public void The_lc_hero_stays_the_bases_script_unit_after_a_trip(TransportMode mode, HeroTrip tripMade, TransportMode nextMode)
    {
        if (!TryGame(out var game))
            return;
        var campaign = CampaignRuntime.New(game.Fs, "CampaignLC", log: output.WriteLine);
        var json = campaign.State.ToJson();
        var number = HeroMission(campaign);
        var (mission, runtime, link) = StartMission(game, campaign, number, mode);
        var homeBase = link.Base;
        // Some trips go the way of another one; what they add is checked on the way.
        var trip = tripMade switch
        {
            HeroTrip.SecondOnBoardAtTheBase => HeroTrip.OnBoardAtTheBase,
            HeroTrip.SecondOnBoardInTheMission => HeroTrip.OnBoardInTheMission,
            HeroTrip.GivenAwayAndBack or HeroTrip.HandedOverWhenSetDown => HeroTrip.BackInTheBase,
            HeroTrip.DrivingToTheLandingZone => HeroTrip.OnBoardAtTheBase,
            HeroTrip.WithoutALandingZone => HeroTrip.OnBoardInTheMission,
            _ => tripMade,
        };

        // The base script knows him by this slot and asks for him every 600 ticks: on every tick it finds him, in the base, on
        // board (also on the tick he boards) and in the mission area, whatever ids he has been given on the way.
        var slot = homeBase.Scripting.Player(LcPlayer).GetScriptUnit(0);
        Assert.NotEqual(0, slot);

        // What the mission's script does in a tick, after its step, before the link's tick: returns true once it has done it.
        Func<bool>? scriptStep = null;

        void Step()
        {
            mission.Step();
            runtime.Tick();
            if (scriptStep != null && scriptStep())
                scriptStep = null;
            link.ShareClockNow();
            homeBase.Step();
            link.BaseRuntime.Tick();
            Assert.True(BaseScriptFindsTheHero(link, slot), $"the base script finds the hero at tick {link.Ticks}");
            link.Tick();
        }

        void Until(string what, Func<bool> done)
        {
            for (var t = 0; t < 6000 && !done(); t++)
                Step();
            Assert.True(done(), what);
        }

        void Board(SimWorld world, int destination)
        {
            if (tripMade is HeroTrip.SecondOnBoardAtTheBase or HeroTrip.SecondOnBoardInTheMission && trip == (world == homeBase ? HeroTrip.OnBoardAtTheBase : HeroTrip.OnBoardInTheMission))
            {
                // Another unit of the player goes first (one of the world's own, or one set down at its landing zone).
                var zone = world.Units.First(u => u.IsAlive && u.Owner == LcPlayer && u.Stats.Structure?.Role == Simulation.Units.StructureRole.LandingZone).Position.Cell;
                var other = world.Units.FirstOrDefault(u => u.IsAlive && u.Owner == LcPlayer && !u.IsStructure && u.TypeId != MissionRuntime.HeroBlueprint &&
                                                            !world.IsTransporterUnit(u.Id))?.Id
                            ?? world.ScriptSpawnUnit("LCULU1 # LCWSR1", LcPlayer, zone.X + 5, zone.Y + 5).Id;
                world.Issue(new TravelCommand(LcPlayer, [other], destination));
                Until("the other unit boarded", () => world.Find(other) == null);
            }

            var id = world.Units.Single(u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint).Id;
            world.Issue(new TravelCommand(LcPlayer, [id], destination));
            Until("the hero boarded", () => world.Find(id) == null);
        }

        // A transporter per flight takes off by itself, the original's is sent.
        void Fly(SimWorld from, int destination)
        {
            if (mode == TransportMode.Original)
                from.Issue(new TransporterMoveCommand(LcPlayer, from.TransporterOf(LcPlayer)!.UnitId, destination));
            Until("the transporter is between the worlds", () => mode == TransportMode.Original
                ? link.Routes!.TransitOf(LcPlayer) != null
                : link.Flights.Any(f => f.Airborne && f.Units.Count > 0));
        }

        void SetDown(SimWorld world)
        {
            if (mode == TransportMode.Original)
            {
                Until("the transporter landed", () => world.TransporterOf(LcPlayer) is { Phase: TransporterPhase.Docked });
                world.Issue(new TransporterUnloadCommand(LcPlayer, world.TransporterOf(LcPlayer)!.UnitId));
            }

            Until("the hero was set down", () => world.Units.Any(u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint));
        }

        Step();
        if (tripMade == HeroTrip.DrivingToTheLandingZone)
        {
            // Sent to board, and the mission ends before he gets there.
            var driving = homeBase.Units.Single(u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint).Id;
            homeBase.Issue(new TravelCommand(LcPlayer, [driving], CampaignWorldLink.MissionWorldNumber));
            Step();
            Assert.True(homeBase.Travelling.ContainsKey(driving) && homeBase.Find(driving) != null, "he still drives to the landing zone");
        }
        else
        {
            Board(homeBase, CampaignWorldLink.MissionWorldNumber);
        }

        if (trip != HeroTrip.OnBoardAtTheBase)
            Fly(homeBase, CampaignWorldLink.MissionWorldNumber);
        var setDownAs = 0;
        if (tripMade == HeroTrip.HandedOverWhenSetDown)
        {
            // In the tick the transporter sets him down, before the link's tick, the script gives him to player 5 and takes him back.
            scriptStep = () =>
            {
                if (mission.Events.OfType<UnitUnloaded>().FirstOrDefault(e => e.Owner == LcPlayer) is not { } unloaded)
                    return false;
                setDownAs = unloaded.UnitId;
                ScriptChangePlayer(runtime, setDownAs, 5);
                ScriptChangePlayer(runtime, setDownAs, LcPlayer);
                return true;
            };
        }

        if (trip is not (HeroTrip.OnBoardAtTheBase or HeroTrip.FlyingToTheMission))
            SetDown(mission);
        if (tripMade == HeroTrip.HandedOverWhenSetDown)
        {
            Assert.Null(scriptStep);
            var handedBack = mission.Units.Single(u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint);
            Assert.NotEqual(setDownAs, handedBack.Id); // a new entity: the link followed the id of his last hand-over
            Assert.Same(handedBack, link.Locate(link.BaseWorldNumber, slot)?.Unit);
        }

        if (tripMade == HeroTrip.GivenAwayAndBack)
        {
            // The script gives him to player 5 and takes him back: re-created twice, the handle of the first id leads to each.
            var landed = mission.Units.Single(u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint).Id;
            ScriptChangePlayer(runtime, landed, 5);
            Assert.Equal(5, mission.Units.Single(u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint).Owner);
            ScriptChangePlayer(runtime, landed, LcPlayer);
            var given = mission.Units.Single(u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint);
            Assert.Equal(LcPlayer, given.Owner);
            Assert.NotEqual(landed, given.Id);
            Assert.Same(given, link.Locate(link.BaseWorldNumber, slot)?.Unit);
            Step();
        }

        if (trip is HeroTrip.OnBoardInTheMission or HeroTrip.FlyingToTheBase or HeroTrip.BackOnBoardAtTheBase or HeroTrip.BackInTheBase)
            Board(mission, link.BaseWorldNumber);
        if (trip is HeroTrip.FlyingToTheBase or HeroTrip.BackOnBoardAtTheBase or HeroTrip.BackInTheBase)
            Fly(mission, link.BaseWorldNumber);
        if (trip == HeroTrip.BackOnBoardAtTheBase)
            Until("the transporter is back", () => homeBase.TransporterOf(LcPlayer) is { Phase: TransporterPhase.Docked, Cargo.Count: 1 });
        if (trip == HeroTrip.BackInTheBase)
            SetDown(homeBase);
        Assert.DoesNotContain(6, link.BaseCodes);

        // The mission is over: the base goes on alone, long enough for its script's check of the hero (every 600 ticks).
        var left = link.CaptureBase();
        if (tripMade is HeroTrip.SecondOnBoardAtTheBase or HeroTrip.SecondOnBoardInTheMission)
            Assert.Equal(1, Assert.Single(left.ScriptUnitsOnBoard)[3]); // his place on board is stored: the second
        if (tripMade == HeroTrip.DrivingToTheLandingZone)
            Assert.NotEmpty(left.World!.Travelling); // the order to board is saved with the base, whatever the next game runs
        if (tripMade == HeroTrip.WithoutALandingZone)
        {
            // The transporter cannot come down: he waits in the air on board, also when the base is carried once more.
            var zones = left.World!.Entities.Where(e => e.Type == "LCBLZ").Select(e => e.Id).ToList();
            Assert.NotEmpty(zones);
            foreach (var zone in left.World.Entities.Where(e => zones.Contains(e.Id)))
                zone.Type = "LCBSB"; // a solar battery in its place
            for (var carried = 0; carried < 2; carried++)
            {
                var waiting = EnterBase(game, GoOn(game, json, left), mode);
                for (var t = 0; t < 1300; t++)
                    waiting.Step();
                Assert.Null(waiting.Base.TransporterOf(LcPlayer));
                Assert.Single(waiting.Link.Routes!.TransitOf(LcPlayer)!.Cargo);
                Assert.DoesNotContain(6, waiting.Link.BaseCodes);
                left = waiting.Link.CaptureBase();
                Assert.Single(left.ScriptUnitsOnBoard);
            }

            foreach (var zone in left.World!.Entities.Where(e => zones.Contains(e.Id)))
                zone.Type = "LCBLZ"; // and the landing zone again: the rest goes as from the mission area
        }

        var next = GoOn(game, json, left);
        var back = EnterBase(game, next, nextMode);
        if (tripMade == HeroTrip.DrivingToTheLandingZone && nextMode != TransportMode.Original)
            Assert.Empty(back.Base.Travelling); // a transporter per flight has no mission area to take him to: he stays in the base
        if (trip == HeroTrip.BackInTheBase || (nextMode == TransportMode.Original && trip is HeroTrip.OnBoardAtTheBase or HeroTrip.BackOnBoardAtTheBase))
        {
            // The base is restored as it was captured, the script units on board with it.
            Assert.Equal(Json(left.World), Json(back.Base.CaptureSnapshot()));
            Assert.Equal(Json(left.ScriptUnitsOnBoard), Json(back.Link.CaptureBase().ScriptUnitsOnBoard));
        }

        for (var t = 0; t < (tripMade == HeroTrip.DrivingToTheLandingZone ? 2000 : 1300); t++)
            back.Step();
        if (trip == HeroTrip.LeftInTheMission)
        {
            Assert.Contains(6, back.Link.BaseCodes); // lost with the mission area, as in the original
            return;
        }

        Assert.DoesNotContain(6, back.Link.BaseCodes);
        if (back.Base.TransporterOf(LcPlayer) is { Cargo.Count: > 0 } craft)
        {
            // Still on board: a mission started now knows him too, between the worlds; no id of the mission left behind
            // is kept, the next one gives the same ids to units of its own.
            var onBoard = back.Link.CaptureBase();
            Assert.All(onBoard.World!.Transporters.Single().Cargo, c => Assert.Equal(link.BaseWorldNumber, c.World));
            var during = StartMission(game, GoOn(game, json, onBoard), number, nextMode);
            var aboard = during.Mission.Scripting.Player(LcPlayer).GetScriptUnit(0);
            Assert.True(during.Link.Locate(CampaignWorldLink.MissionWorldNumber, aboard) is { InFlight: true });

            // Shot down with him on board, he is dead for the base script.
            var shot = EnterBase(game, GoOn(game, json, onBoard), nextMode);
            shot.Base.ScriptKillUnit(shot.Base.TransporterOf(LcPlayer)!.UnitId);
            for (var t = 0; t < 1300; t++)
                shot.Step();
            Assert.Contains(6, shot.Link.BaseCodes);

            back.Base.Issue(new TransporterUnloadCommand(LcPlayer, craft.UnitId));
            for (var t = 0; t < 100 && craft.Cargo.Count > 0; t++)
                back.Step();
        }

        AssertHeroStandsInTheBase(back.Link);

        // And on into the next mission, where both scripts know him.
        var after = StartMission(game, GoOn(game, json, back.Link.CaptureBase()), number, nextMode);
        AssertHeroStandsInTheBase(after.Link);
        var handle = after.Mission.Scripting.Player(LcPlayer).GetScriptUnit(0);
        Assert.Equal(after.Link.BaseWorldNumber, after.Link.Locate(CampaignWorldLink.MissionWorldNumber, handle)?.World);
    }

    [Theory]
    [InlineData(TransportMode.Original)]
    [InlineData(TransportMode.Auto)]
    public void The_lc_hero_on_board_between_missions_is_kept_in_either_transport_mode(TransportMode nextMode)
    {
        if (!TryGame(out var game))
            return;
        var campaign = CampaignRuntime.New(game.Fs, "CampaignLC", log: output.WriteLine);
        var json = campaign.State.ToJson();
        var home = EnterBase(game, campaign, TransportMode.Original);
        home.Step();
        var hero = home.Base.Scripting.Player(LcPlayer).GetScriptUnit(0);
        home.Base.Issue(new TravelCommand(LcPlayer, [hero], CampaignWorldLink.MissionWorldNumber));
        for (var t = 0; t < 3000 && home.Base.Find(hero) != null; t++)
            home.Step();
        Assert.Single(home.Base.TransporterOf(LcPlayer)!.Cargo);

        // Carried on board twice in a row, then set down (with a transporter per flight he comes down at once).
        var left = home.Link.CaptureBase();
        var again = EnterBase(game, GoOn(game, json, left), nextMode);
        if (nextMode == TransportMode.Original)
        {
            // The transporter at the base goes on with the base's world: the base entered again is the base that was left,
            // tick by tick, until the hero is set down (the same command to both).
            Assert.Equal(WorldHash(home.Base), WorldHash(again.Base));
            for (var t = 0; t < 1300; t++)
            {
                home.Step();
                again.Step();
                Assert.True(WorldHash(home.Base) == WorldHash(again.Base), $"diverged at base tick {home.Base.Tick}");
            }

            foreach (var world in new[] { home.Base, again.Base })
                world.Issue(new TransporterUnloadCommand(LcPlayer, world.TransporterOf(LcPlayer)!.UnitId));
            for (var t = 0; t < 100; t++)
            {
                home.Step();
                again.Step();
                Assert.True(WorldHash(home.Base) == WorldHash(again.Base), $"diverged at base tick {home.Base.Tick} (unloading)");
            }

            Assert.Empty(again.Base.TransporterOf(LcPlayer)!.Cargo);
            again = EnterBase(game, GoOn(game, json, left), nextMode);
        }

        // Loaded again or replayed, the same state gives the same hash, the link's own part (the passenger) included.
        var twin = EnterBase(game, GoOn(game, json, left), nextMode);
        for (var t = 0; t < 200; t++)
        {
            Assert.True(again.Link.Hash() == twin.Link.Hash(), $"the same state diverged at base tick {again.Base.Tick}");
            if (t == 50 && nextMode == TransportMode.Original)
            {
                foreach (var world in new[] { again.Base, twin.Base })
                    world.Issue(new TransporterUnloadCommand(LcPlayer, world.TransporterOf(LcPlayer)!.UnitId));
            }

            again.Step();
            twin.Step();
        }

        AssertHeroStandsInTheBase(twin.Link);
        again = EnterBase(game, GoOn(game, json, left), nextMode);
        again.Step();
        again = EnterBase(game, GoOn(game, json, again.Link.CaptureBase()), nextMode);
        for (var t = 0; t < 1300; t++)
            again.Step();
        Assert.DoesNotContain(6, again.Link.BaseCodes);
        if (again.Base.TransporterOf(LcPlayer) is { } craft)
        {
            Assert.Single(craft.Cargo);
            again.Base.Issue(new TransporterUnloadCommand(LcPlayer, craft.UnitId));
            for (var t = 0; t < 100 && craft.Cargo.Count > 0; t++)
                again.Step();
        }

        AssertHeroStandsInTheBase(again.Link);
    }

    [Fact]
    public void A_base_left_before_script_units_on_board_were_kept_still_loads()
    {
        if (!TryGame(out var game))
            return;
        var campaign = CampaignRuntime.New(game.Fs, "CampaignLC", log: output.WriteLine);
        var json = campaign.State.ToJson();
        var home = EnterBase(game, campaign, TransportMode.Original);
        home.Step();

        // The state as older versions wrote it: without the list.
        var state = System.Text.Json.Nodes.JsonNode.Parse(Json(home.Link.CaptureBase()))!.AsObject();
        Assert.True(state.Remove(nameof(CampaignBaseWorldState.ScriptUnitsOnBoard)));
        var older = System.Text.Json.JsonSerializer.Deserialize<CampaignBaseWorldState>(state.ToJsonString())!;
        var again = EnterBase(game, GoOn(game, json, older), TransportMode.Original);
        Assert.True(again.Link.Continued);
        AssertHeroStandsInTheBase(again.Link);
    }

    [Fact]
    public void A_base_left_with_the_hero_on_board_before_script_units_on_board_were_kept_loads_and_the_base_script_loses_him()
    {
        if (!TryGame(out var game))
            return;
        var campaign = CampaignRuntime.New(game.Fs, "CampaignLC", log: output.WriteLine);
        var json = campaign.State.ToJson();
        var home = EnterBase(game, campaign, TransportMode.Original);
        home.Step();
        var hero = home.Base.Scripting.Player(LcPlayer).GetScriptUnit(0);
        home.Base.Issue(new TravelCommand(LcPlayer, [hero], CampaignWorldLink.MissionWorldNumber));
        for (var t = 0; t < 3000 && home.Base.Find(hero) != null; t++)
            home.Step();
        Assert.Single(home.Base.TransporterOf(LcPlayer)!.Cargo);

        // The state as older versions wrote it, with him on board: without the list, nothing tells which place on board is his.
        var left = home.Link.CaptureBase();
        Assert.Single(left.ScriptUnitsOnBoard);
        var state = System.Text.Json.Nodes.JsonNode.Parse(Json(left))!.AsObject();
        Assert.True(state.Remove(nameof(CampaignBaseWorldState.ScriptUnitsOnBoard)));
        var older = System.Text.Json.JsonSerializer.Deserialize<CampaignBaseWorldState>(state.ToJsonString())!;
        var again = EnterBase(game, GoOn(game, json, older), TransportMode.Original);
        Assert.True(again.Link.Continued);
        Assert.Single(again.Base.TransporterOf(LcPlayer)!.Cargo);
        for (var t = 0; t < 1300; t++)
            again.Step();
        Assert.Contains(6, again.Link.BaseCodes); // as the state of before: he is lost for the base script (docs/roadmap/campaign-lc.md)
    }

    /// <summary>
    /// The mission's end captures the base from the mission's script, before the link's tick of that tick: what boarded in the
    /// mission area in that tick (the unit of a transporter per flight, the original's transporter that left with him) is not in
    /// a flight yet, but it comes along. The capture changes nothing.
    /// </summary>
    [Theory]
    [InlineData(TransportMode.Auto)]
    [InlineData(TransportMode.Original)]
    public void The_hero_who_boards_in_the_mission_in_the_tick_it_ends_comes_along(TransportMode mode)
    {
        if (!TryGame(out var game))
            return;
        var campaign = CampaignRuntime.New(game.Fs, "CampaignLC", log: output.WriteLine);
        var json = campaign.State.ToJson();
        var (mission, runtime, link) = StartMission(game, campaign, HeroMission(campaign), mode);
        var homeBase = link.Base;
        var slot = homeBase.Scripting.Player(LcPlayer).GetScriptUnit(0);
        Func<bool>? scriptStep = null; // the mission's script, after its step: returns true once it has done its work

        void Step()
        {
            mission.Step();
            runtime.Tick();
            if (scriptStep != null && scriptStep())
                scriptStep = null;
            link.ShareClockNow();
            homeBase.Step();
            link.BaseRuntime.Tick();
            Assert.True(BaseScriptFindsTheHero(link, slot), $"the base script finds the hero at tick {link.Ticks}");
            link.Tick();
        }

        void Until(string what, Func<bool> done)
        {
            for (var t = 0; t < 6000 && !done(); t++)
                Step();
            Assert.True(done(), what);
        }

        bool HeroIn(SimWorld world) => world.Units.Any(u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint);

        // To the mission area and set down there.
        Step();
        var id = homeBase.Units.Single(u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint).Id;
        homeBase.Issue(new TravelCommand(LcPlayer, [id], CampaignWorldLink.MissionWorldNumber));
        Until("the hero boarded at the base", () => homeBase.Find(id) == null);
        if (mode == TransportMode.Original)
        {
            homeBase.Issue(new TransporterMoveCommand(LcPlayer, homeBase.TransporterOf(LcPlayer)!.UnitId, CampaignWorldLink.MissionWorldNumber));
            Until("the transporter landed in the mission area", () => mission.TransporterOf(LcPlayer) is { Phase: TransporterPhase.Docked });
            mission.Issue(new TransporterUnloadCommand(LcPlayer, mission.TransporterOf(LcPlayer)!.UnitId));
        }

        Until("the hero stands in the mission area", () => HeroIn(mission));

        // Back to the base: the mission ends in the tick he boards (a transporter per flight) or the transporter leaves (the original's).
        id = mission.Units.Single(u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint).Id;
        CampaignBaseWorldState? left = null;
        var credits = 0; // on board the original's transporter
        ulong hashBefore = 0, hashAfter = 0, missionBefore = 0, missionAfter = 0;
        scriptStep = () =>
        {
            if ((mode == TransportMode.Auto ? mission.PendingDepartures.Count : mission.PendingTransporterDepartures.Count) == 0)
                return false;
            hashBefore = link.Hash();
            missionBefore = mission.StateHash();
            left = link.CaptureBase();
            hashAfter = link.Hash();
            missionAfter = mission.StateHash();
            return true;
        };
        mission.Issue(new TravelCommand(LcPlayer, [id], link.BaseWorldNumber));
        if (mode == TransportMode.Original)
        {
            Until("the hero boarded in the mission area", () => mission.Find(id) == null);
            mission.SetMoney(LcPlayer, 5000);
            mission.Issue(new TransporterMoneyCommand(LcPlayer, mission.TransporterOf(LcPlayer)!.UnitId, Load: true));
            Step();
            credits = mission.TransporterOf(LcPlayer)!.Credits;
            Assert.True(credits > 0);
            mission.Issue(new TransporterMoveCommand(LcPlayer, mission.TransporterOf(LcPlayer)!.UnitId, link.BaseWorldNumber));
        }

        Until("the mission ends", () => left != null);
        Assert.Equal(hashBefore, hashAfter); // reading the pending lists changes nothing: not in the base and the link ...
        Assert.Equal(missionBefore, missionAfter); // ... and not in the mission world, which holds the pending departures
        if (mode == TransportMode.Auto)
        {
            Assert.Contains(left!.PendingArrivals, u => u.Type == MissionRuntime.HeroBlueprint);

            // The same tick's link tick still starts the live flight with him.
            Assert.Contains(link.Flights, f => f.Units.Any(u => u.Unit.Type == MissionRuntime.HeroBlueprint));
        }
        else
        {
            Assert.Single(left!.Transporter!.Cargo);
            Assert.Equal(credits, left.Transporter.Credits);

            // The transporter left in this very tick: it keeps its whole flight, as the live one that the link tick starts.
            Assert.Equal(link.FlightTicks, left.Transporter.ArrivesIn);
            var flight = link.Routes!.TransitOf(LcPlayer);
            Assert.NotNull(flight);
            Assert.Contains(flight.Cargo, c => c.Unit.Type == MissionRuntime.HeroBlueprint);
            Assert.Equal(link.FlightTicks, flight.Arrives - flight.Departed);
        }

        Assert.Single(left.ScriptUnitsOnBoard);
        Assert.DoesNotContain(6, link.BaseCodes);

        // The next game: he is found on board or standing, and the base script does not end the campaign.
        var back = EnterBase(game, GoOn(game, json, left), mode);
        var next = back.Base.Scripting.Player(LcPlayer).GetScriptUnit(0);
        Assert.True(BaseScriptFindsTheHero(back.Link, next));
        if (mode == TransportMode.Original)
        {
            // Still in the air shortly before its time, not over the landing zone at once.
            for (var t = 0; t < left.Transporter!.ArrivesIn - 20; t++)
                back.Step();
            Assert.NotNull(back.Link.Routes!.TransitOf(LcPlayer));
            Assert.DoesNotContain(back.Base.Units, u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint);
            Assert.True(BaseScriptFindsTheHero(back.Link, next));
        }

        for (var t = 0; t < 1300; t++)
            back.Step();
        Assert.DoesNotContain(6, back.Link.BaseCodes);
        Assert.True(BaseScriptFindsTheHero(back.Link, next));
    }

    /// <summary>
    /// The mission's script destroys the original's transporter with the hero on board in the tick that ends the mission: it is
    /// lost with him (the next step would report it so), so the base is carried without it, and the base script ends the campaign.
    /// </summary>
    [Fact]
    public void The_transporter_destroyed_in_the_tick_the_mission_ends_is_lost_with_the_hero()
    {
        if (!TryGame(out var game))
            return;
        var campaign = CampaignRuntime.New(game.Fs, "CampaignLC", log: output.WriteLine);
        var json = campaign.State.ToJson();
        var (mission, runtime, link) = StartMission(game, campaign, HeroMission(campaign), TransportMode.Original);
        var homeBase = link.Base;
        Action? scriptStep = null; // the mission's script, after its step

        void Step()
        {
            mission.Step();
            runtime.Tick();
            var step = scriptStep;
            scriptStep = null;
            step?.Invoke();
            link.ShareClockNow();
            homeBase.Step();
            link.BaseRuntime.Tick();
            link.Tick();
        }

        void Until(string what, Func<bool> done)
        {
            for (var t = 0; t < 6000 && !done(); t++)
                Step();
            Assert.True(done(), what);
        }

        // To the mission area and set down there, then on board again for the way back.
        Step();
        var id = homeBase.Units.Single(u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint).Id;
        homeBase.Issue(new TravelCommand(LcPlayer, [id], CampaignWorldLink.MissionWorldNumber));
        Until("the hero boarded at the base", () => homeBase.Find(id) == null);
        homeBase.Issue(new TransporterMoveCommand(LcPlayer, homeBase.TransporterOf(LcPlayer)!.UnitId, CampaignWorldLink.MissionWorldNumber));
        Until("the transporter landed in the mission area", () => mission.TransporterOf(LcPlayer) is { Phase: TransporterPhase.Docked });
        mission.Issue(new TransporterUnloadCommand(LcPlayer, mission.TransporterOf(LcPlayer)!.UnitId));
        Until("the hero stands in the mission area", () => mission.Units.Any(u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint));
        id = mission.Units.Single(u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint).Id;
        mission.Issue(new TravelCommand(LcPlayer, [id], link.BaseWorldNumber));
        Until("the hero boarded in the mission area", () => mission.Find(id) == null);
        var craft = mission.TransporterOf(LcPlayer)!;
        Assert.Single(craft.Cargo);

        // The script destroys the transporter and ends the mission in one tick, before the link's tick.
        CampaignBaseWorldState? left = null;
        scriptStep = () =>
        {
            Assert.True(mission.IsOnBoard(id, out _));
            Assert.True(mission.ScriptKillUnit(craft.UnitId));
            Assert.False(mission.IsOnBoard(id, out _));
            left = link.CaptureBase();
        };
        Step();
        Assert.NotNull(left);
        Assert.Null(left.Transporter);
        Assert.Empty(left.ScriptUnitsOnBoard);
        Assert.Empty(left.PendingArrivals);

        // The next game: no transporter brings him back, and the base script finds him lost.
        var back = EnterBase(game, GoOn(game, json, left), TransportMode.Original);
        for (var t = 0; t < 1300; t++)
            back.Step();
        Assert.DoesNotContain(back.Base.Units, u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint);
        Assert.Contains(6, back.Link.BaseCodes);
    }

    [Fact]
    public void A_saved_list_of_script_units_on_board_with_malformed_entries_is_skipped()
    {
        if (!TryGame(out var game))
            return;
        var campaign = CampaignRuntime.New(game.Fs, "CampaignLC", log: output.WriteLine);
        var json = campaign.State.ToJson();
        var home = EnterBase(game, campaign, TransportMode.Original);
        home.Step();
        var hero = home.Base.Scripting.Player(LcPlayer).GetScriptUnit(0);
        home.Base.Issue(new TravelCommand(LcPlayer, [hero], CampaignWorldLink.MissionWorldNumber));
        for (var t = 0; t < 3000 && home.Base.Find(hero) != null; t++)
            home.Step();
        Assert.Single(home.Base.TransporterOf(LcPlayer)!.Cargo);
        var other = home.Base.Units.First(u => u.IsAlive && u.Owner == LcPlayer && !u.IsStructure && !home.Base.IsTransporterUnit(u.Id)).Id;
        home.Base.Issue(new TravelCommand(LcPlayer, [other], CampaignWorldLink.MissionWorldNumber));
        for (var t = 0; t < 3000 && home.Base.Find(other) != null; t++)
            home.Step();
        Assert.Equal([hero, other], home.Base.TransporterOf(LcPlayer)!.Cargo.Select(c => c.Id)); // a second passenger, no script unit

        // Entries that no version wrote, then the valid one: the malformed ones are skipped (too short, a place on board that is
        // not there, an id the base has not given out: 0, or -1 and -5, which would collide with the placeholder ids of the cargo,
        // a unit of another world, or the snapshot's next id, which a unit created later would take; or one of a unit alive in
        // the base; or the valid unit's own id for a slot that holds a living unit of the base already; or the id of one
        // passenger for the place of the other; or a player number there is not), and after it one that gives its slot to the
        // other passenger.
        var standing = home.Base.Units.First(u => u.IsAlive && u.Id != hero).Id;
        home.Base.Scripting.Player(LcPlayer).SetScriptUnit(7, standing);
        var captured = home.Link.CaptureBase();
        var valid = Assert.Single(captured.ScriptUnitsOnBoard);
        Assert.Equal(hero, valid[2]);
        var aliveInTheBase = captured.World!.Entities.First(e => e.Id != hero).Id;
        int[]?[] entries = [null, [], [LcPlayer, 0, hero], [LcPlayer, 0, hero, -1], [LcPlayer, 0, hero, int.MaxValue], [int.MinValue, int.MaxValue, -5, 0],
            [LcPlayer, 1, 0, 0], [LcPlayer, 2, -1, 0], [LcPlayer, 3, -5, 0],
            [LcPlayer, 4, MissionHandles.Foreign(CampaignWorldLink.MissionWorldNumber, hero), 0],
            [LcPlayer, 5, captured.World.NextId, 0], [LcPlayer, 6, aliveInTheBase, 0], [LcPlayer, 7, hero, 0], [LcPlayer, 1, other, 0], [16, 0, hero, 0], valid,
            [LcPlayer, 0, other, 1]];
        var state = System.Text.Json.Nodes.JsonNode.Parse(Json(captured))!.AsObject();
        state[nameof(CampaignBaseWorldState.ScriptUnitsOnBoard)] = System.Text.Json.JsonSerializer.SerializeToNode(entries);
        var damaged = System.Text.Json.JsonSerializer.Deserialize<CampaignBaseWorldState>(state.ToJsonString())!;
        var again = EnterBase(game, GoOn(game, json, damaged), TransportMode.Original);
        Assert.All(Enumerable.Range(1, 6), slot => Assert.Equal(0, again.Base.Scripting.Player(LcPlayer).GetScriptUnit(slot)));
        Assert.Equal(standing, again.Base.Scripting.Player(LcPlayer).GetScriptUnit(7)); // the unit that stands there, not the hero
        for (var t = 0; t < 1300; t++)
            again.Step();
        Assert.DoesNotContain(6, again.Link.BaseCodes);
        Assert.Equal(Json(new[] { valid }), Json(again.Link.CaptureBase().ScriptUnitsOnBoard)); // none of the skipped ones is carried on
    }

    [Fact]
    public void A_mission_area_is_secured_once_no_hostile_entity_is_left()
    {
        if (!TryGame(out var game))
            return;
        var campaign = CampaignRuntime.New(game.Fs, "CampaignED", log: output.WriteLine);
        var (mission, _, link) = StartMission(game, campaign, campaign.State.AvailableMissions.First().Number);
        var player = campaign.State.LocalPlayer;
        List<Simulation.Units.Unit> Hostile() => mission.Units.Where(u => u.IsAlive && u.Owner != player && mission.AreHostile(u.Owner, player)).ToList();
        if (Hostile().Count == 0)
        {
            var at = mission.Units.First(u => u.Owner == player).Position.Cell;
            mission.ScriptSpawnUnit("UCSUSL1 # UCSWTCH1", 1, at.X + 6, at.Y + 6);
        }

        Assert.NotEmpty(Hostile());
        Assert.False(link.MissionLeftovers(player).Secured);
        foreach (var unit in Hostile())
            mission.ScriptKillUnit(unit.Id);
        mission.Step();
        Assert.True(link.MissionLeftovers(player).Secured);
        Assert.Equal(0, link.MissionLeftovers(player).Credits); // no transport base yet
    }

    [Theory]
    [InlineData("CampaignED", 4, CampaignEnding.Won, "OutroED")]
    [InlineData("CampaignUCS", 5, CampaignEnding.Lost, "OutroLost")]
    public void The_base_ends_the_campaign_between_missions_at_once(string name, int code, CampaignEnding ending, string outro)
    {
        if (!TryGame(out var game))
            return;
        var campaign = CampaignRuntime.New(game.Fs, name, log: output.WriteLine);
        Assert.Equal(CampaignEnding.None, campaign.EndFromBase(3)); // not a code that ends anything
        Assert.Equal(ending, campaign.EndFromBase(code));
        Assert.Equal(outro, campaign.State.EndVideo);
        Assert.True(campaign.State.HasEnded);
        Assert.Empty(campaign.State.AvailableMissions);
    }
}
