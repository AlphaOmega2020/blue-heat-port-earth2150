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
        {
            var craft = live.Base.TransporterOf(player)!;
            Assert.Equal(2, craft.Cargo.Count);
            live.Base.Issue(new TransporterUnloadCommand(player, craft.UnitId));
        }

        var builder = live.Base.Find(builders[0])!;
        for (var t = 0; t < 600 && (t < 15 || live.Base.Find(builder.BuildSiteId) is not { BuildProgress.Raw: > 0 }); t++)
            live.Step();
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
