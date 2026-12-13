using Earth2150.Campaigns;
using Earth2150.Core;
using Earth2150.Mission.Campaigns;
using Earth2150.Simulation;
using Godot;

namespace Earth2150.Debug;

/// <summary>QA part of the campaign scenario in the original transport model (one transporter, SimWorld.Transporter).</summary>
public partial class QaDriver
{
    /// <summary>
    /// The original's transporter: it waits over the base's landing zone (shot); selected, "5000 ein" puts credits on
    /// board; two armed base units are sent with the bar's "✈ … einsteigen" and board it (shot); "✈ Zur Mission" sends it
    /// off (shot of the take-off); in the mission "Restzeit m - ss" counts down over the landing zone, it flies in and comes
    /// down (shot), "Entladen" sets the units down (shot), "5000 aus" pays the credits out; a press on the base's
    /// "Transporter rufen" held while the view goes to the mission gives no order; then the base's landing zone calls it
    /// back ("Transporter rufen").
    /// </summary>
    private async Task TransportOriginal(CampaignWorlds worlds)
    {
        var mission = worlds.MissionWorld!;
        var player = worlds.LocalPlayer;
        var baseWorld = worlds.BaseWorld;
        worlds.SwitchNow(true);
        await Frames(10);
        var craft = baseWorld.TransporterOf(player);
        Check("the transporter waits over the base's landing zone", craft is { Phase: TransporterPhase.Docked or TransporterPhase.Resting },
            craft == null ? "none in the base" : $"{craft.Phase}, unit {craft.UnitId} ({baseWorld.Find(craft.UnitId)?.TypeId})");
        if (craft == null || baseWorld.Find(craft.UnitId) is not { } unit)
            return;
        Look(unit, 18);
        await DismissMessages();
        await Frames(40);
        Check("its model is shown over the zone", worlds.BaseView.ViewOf(unit.Id) is { } shown && shown.IsVisibleInTree() &&
                                                   shown.GlobalPosition.Y > worlds.BaseView.HeightSampler(shown.GlobalPosition.X, shown.GlobalPosition.Z) + 1f,
            worlds.BaseView.ViewOf(unit.Id) is { } v ? $"at height {v.GlobalPosition.Y - worlds.BaseView.HeightSampler(v.GlobalPosition.X, v.GlobalPosition.Z):0.0}" : "no view");
        await Shot("transporter_docked");

        // Selected: its status and commands in the bar; "5000 ein" fills up to 5000 credits on board.
        baseWorld.SetMoney(player, Math.Max(baseWorld.Player(player).Money, 12000));
        worlds.ShownSelection?.Select([craft.UnitId]);
        var money = baseWorld.Player(player).Money;
        var stored = await ClickBar(TransporterText.Lan("translateCommandGetMoneyToTransporter", "5000 ein")) && await Until(() => craft.Credits == 5000, 60);
        Check("\"5000 ein\" puts 5000 credits on board the transporter", stored && Math.Abs(baseWorld.Player(player).Money - (money - 5000)) <= 1000, // the base earns meanwhile (LC)
            $"on board {craft.Credits}, money {money} → {baseWorld.Player(player).Money}");
        // The bar refreshes four times a second: 20 frames are less than that at a high frame rate, so wait for the text.
        Label? status = null;
        await Until(() => (status = Find<Label>(GetTree().CurrentScene, l => l.Text.Contains(TransporterText.OnBoard(5000)) && l.IsVisibleInTree())) != null, 60);
        Check("the bar shows the transporter's status", status != null, status?.Text.Replace('\n', ' ') ?? "no label");

        // Two armed units of the base board it.
        var units = baseWorld.Units.Where(u => u.Owner == player && !u.IsStructure && u.Weapons.Count > 0 && !baseWorld.IsTransporterUnit(u.Id) && !IsScriptUnit(baseWorld, u.Id))
            .OrderBy(u => u.Id).Take(2).Select(u => u.Id).ToList();
        worlds.ShownSelection?.Select(units);
        await BarRefresh();
        await Frames(3);
        var board = Find<Button>(GetTree().CurrentScene, b => b.Text.StartsWith("✈", StringComparison.Ordinal) && b.IsVisibleInTree());
        Check("boarding offered for the selection", board is { Disabled: false }, board == null ? "no button" : $"{board.Text}: {board.TooltipText}");
        await ClickControl(board);
        Check("units drive to the transporter", await Until(() => baseWorld.Travelling.Count > 0 || craft.Cargo.Count > 0, 60), $"{baseWorld.Travelling.Count} on their way");
        worlds.ShownSelection?.Select([]);
        var boarded = await FastForward(() => craft.Cargo.Count >= units.Count, 90, scale: 4);
        Check("they board it", boarded, $"{craft.Cargo.Count} of {units.Count} on board");
        await DismissMessages();
        await Shot("transporter_boarded");

        // "Zur Mission": it closes, rises and flies off. The press is held while the bar refreshes, which must not cancel it.
        worlds.ShownSelection?.Select([craft.UnitId]);
        var go = await ClickBar("✈ " + TransporterText.Lan("translateCommandMoveToMission", "Zur Mission"), hold: true);
        Check("\"Zur Mission\", held while the bar refreshes, sends it off", go && await Until(() => craft.Phase == TransporterPhase.Leaving, 60),
            $"{craft.Phase}, clicked {go}, selected {string.Join(",", worlds.ShownSelection?.SelectedIds ?? [])}, base shown {worlds.BaseShown}, " +
            $"mission zone {mission.ActiveLandingZone(player)?.Id}, base tick {baseWorld.Tick}");
        worlds.ShownSelection?.Select([]);
        await FastForward(() => false, 2.2, scale: 1);
        await DismissMessages();
        await Shot("transporter_takeoff");
        var left = await FastForward(() => baseWorld.TransporterOf(player) == null, 10, scale: 2);
        Check("it left the base and flies to the mission", left && worlds.Link.Routes!.TransitOf(player) is { Destination: CampaignWorldLink.MissionWorldNumber },
            worlds.Link.Routes!.TransitOf(player) is { } t ? $"{t.Cargo.Count} units, {t.Credits} CR, due at {t.Arrives}" : "not in the air");
        await FastForward(() => false, 2, scale: 1);
        await Shot("transporter_away");
        await TransporterOfThePlayerWatched(worlds, "the transporter flying off the map", () => Transporters(inBase: true).Count > 0);

        // In the mission: "Restzeit" over the landing zone, then it flies in and comes down.
        worlds.SwitchNow(false);
        await Frames(10);
        var zone = mission.ActiveLandingZone(player);
        Check("the mission has an active landing zone", zone != null);
        if (zone == null)
            return;
        Look(zone, 24);
        await DismissMessages();
        await FastForward(() => TransporterText.Eta(worlds.Link, CampaignWorldLink.MissionWorldNumber, player) is <= 200 || mission.TransporterOf(player) != null,
            worlds.Link.FlightTicks / (double)SimWorld.TicksPerSecond + 30);
        await Frames(15);
        var remaining = Find<Label3D>(GetTree().CurrentScene, l => l.Text.Contains(TransporterText.Lan("translateBuildingLandingTimeLong", "Restzeit").TrimEnd(' ', ':')) && l.IsVisibleInTree());
        Check("the mission's landing zone shows \"Restzeit m - ss\"", remaining != null, remaining?.Text.Replace('\n', ' ') ?? "no label");
        await TransporterOfThePlayerWatched(worlds, "\"Restzeit\" over the landing zone", RemainingTimeShown);
        var arriving = await FastForward(() => mission.TransporterOf(player) != null, 30, scale: 2);
        await FastForward(() => false, 3.8, scale: 1); // coming down over the zone
        await DismissMessages();
        Check("it comes in over the mission's landing zone", arriving, mission.TransporterOf(player)?.Phase.ToString() ?? "not there");
        await Shot("transporter_landing");
        var there = mission.TransporterOf(player);
        var docked = await FastForward(() => there is { Phase: TransporterPhase.Docked }, 15, scale: 1);
        Check("it is down with the units and credits on board", docked && there is { Credits: 5000 } && there.Cargo.Count == units.Count,
            there == null ? "gone" : $"{there.Phase}, {there.Cargo.Count} units, {there.Credits} CR");
        if (there == null)
            return;

        // "Entladen": the units come down around the zone.
        var before = mission.Units.Count(u => u.Owner == player && !u.IsStructure);
        worlds.ShownSelection?.Select([there.UnitId]);
        var unloadText = TransporterText.Lan("translateCommandUnloadTransporter", "Entladen");
        var unloading = await ClickBar(unloadText) && await Until(() => there.Phase == TransporterPhase.Unloading, 60);
        Check("\"Entladen\" unloads it", unloading, there.Phase.ToString());
        await FastForward(() => there.Cargo.Count < units.Count, 3, scale: 1);
        await DismissMessages();
        await Shot("transporter_unloading");
        var out_ = await FastForward(() => there.Cargo.Count == 0, 10, scale: 1);
        Check("the units are in the mission area", out_ && mission.Units.Count(u => u.Owner == player && !u.IsStructure) == before + units.Count,
            $"{there.Cargo.Count} still on board, {mission.Units.Count(u => u.Owner == player && !u.IsStructure) - before} came down");

        // "5000 aus" pays the credits on board out here.
        money = mission.Player(player).Money;
        var paid = await ClickBar(TransporterText.Lan("translateCommandPutMoneyFromTransporter", "5000 aus")) && await Until(() => there.Credits == 0, 60);
        Check("\"5000 aus\" pays them out in the mission", paid && Math.Abs(mission.Player(player).Money - (money + 5000)) <= 1000, $"money {money} → {mission.Player(player).Money}");
        worlds.ShownSelection?.Select([]);
        await Frames(20);
        await Shot("transport_landed");

        // The base's landing zone calls it back ("Transporter rufen"). First the press is held while the view goes to the mission,
        // where the same button is the selected transporter's "Zur Basis": the release must not give that order.
        worlds.ShownSelection?.Select([there.UnitId]);
        worlds.SwitchNow(true);
        await Frames(10);
        if (baseWorld.ActiveLandingZone(player) is { } baseZone)
        {
            worlds.ShownSelection?.Select([baseZone.Id]);
            foreach (var refreshed in new[] { false, true })
            {
                var orders = 0;
                void Count(Command order) => orders++;
                var atBase = worlds.ShownSelection;
                if (atBase != null)
                    atBase.OrderIssued += Count;
                var held = await ClickBar(TransporterText.Lan("translateCommandCallTransporterDescription", "Transporter rufen"), hold: refreshed, whileHeld: () =>
                {
                    worlds.SwitchNow(false);
                    if (worlds.ShownSelection is { } selection)
                        selection.OrderIssued += Count;
                });
                if (worlds.ShownSelection is { } inMission)
                    inMission.OrderIssued -= Count;
                if (atBase != null)
                    atBase.OrderIssued -= Count;
                var other = Find<Button>(GetTree().CurrentScene, b => b.Text == "✈ " + TransporterText.Lan("translateCommandMoveToBase", "Zur Basis") && b.IsVisibleInTree());
                Check($"a press released {(refreshed ? "after" : "before")} the bar shows the other world gives no order", held && !worlds.BaseShown && other is { Disabled: false } && orders == 0,
                    $"{orders} orders, pressed {held}, the button then: {(other == null ? "not shown" : other.Disabled ? "off" : other.Text)}");
                worlds.SwitchNow(true);
                await Frames(10);
            }

            var called = await ClickBar(TransporterText.Lan("translateCommandCallTransporterDescription", "Transporter rufen")) &&
                         await Until(() => mission.TransporterOf(player) is { Phase: TransporterPhase.Leaving, Destination: var d } && d == worlds.Link.BaseWorldNumber, 60);
            Check("\"Transporter rufen\" at the base calls it back", called, mission.TransporterOf(player)?.Phase.ToString() ?? "not in the mission");
            worlds.ShownSelection?.Select([]);
        }

        worlds.SwitchNow(false);
        await Frames(10);
        worlds.ShownSelection?.Select([]);
    }
}
