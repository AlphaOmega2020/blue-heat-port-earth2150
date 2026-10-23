using Earth2150.Controls;
using Earth2150.Simulation;
using Earth2150.Simulation.Scripting;
using Earth2150.UI;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "diplomacy" (start with a skirmish setup where everyone is on a team of their own, e.g.
/// <c>--level=_Skirmish8 "--skirmish=_Skirmish8;money=20000;p0=human/ED/0/1;p1=normal/UCS/1/2;p2=normal/LC/2/3;p3=easy/ED/3/4"</c>):
/// the alliance window (<see cref="DiplomacyPanel"/>) opens with its key; an offer to a computer player is rejected as in
/// the original (its RejectAlliance bit), and accepted once a script clears the bit; the ally gets 1000 credits and a unit
/// through the window; "Neutral" ends the alliance for both; another player's offer shows the card at the top, whose
/// "Annehmen" makes the alliance; Esc closes the window. Screenshots: diplomacy_open, _rejected, _allied, _gifts,
/// _neutral, _card, _accepted.
/// </summary>
public partial class QaDriver
{
    private async Task DiplomacyScenario()
    {
        if (!await RequireGame())
            return;
        var panel = DiplomacyPanel.Current;
        Check("alliance window exists", panel != null && IsInstanceValid(panel));
        if (panel == null)
            return;
        Check("diplomacy allowed in a skirmish", panel.CanAct);
        var computers = _world.Units.Where(u => u.IsAlive && u.Owner >= 0 && u.Owner != _player && _world.IsComputerPlayer(u.Owner))
            .Select(u => u.Owner).Distinct().Order().ToList();
        Check("computer opponents", computers.Count >= 2, string.Join(",", computers));
        if (computers.Count < 2)
            return;
        var ai = computers[0];
        var other = computers[1];

        // The key (Ctrl+F5 by default; the original's F5) opens the window.
        var key = InputBindings.Map.Primary(KeyActions.Alliances);
        Key(key.Key, ctrl: (key.Mods & KeyMods.Ctrl) != 0, shift: (key.Mods & KeyMods.Shift) != 0);
        Check("the key opens the alliance window", await Until(() => panel.IsOpen, 30), $"key {InputBindings.Label(KeyActions.Alliances)}");
        await Frames(15);
        Check("a row per other player", Find<Control>(panel, c => c.Name == $"Player{ai}") != null && Find<Control>(panel, c => c.Name == $"Player{other}") != null);
        await Shot("open");

        // An offer to a computer player: rejected at once (RejectAlliance, on from the AI's start).
        var mark = _events.Count;
        await ClickControl(Find<Button>(panel, b => b.Name == $"Ally{ai}"));
        var rejected = await FastForward(() => _events.Skip(mark).OfType<AllianceRejected>().Any(r => r.From == _player && r.To == ai), 3, 1);
        Check("a computer player rejects a human's offer", rejected && _world.RelationTowards(ai, _player) == Relation.Enemy,
            $"status {_world.StatusTowards(_player, ai)}");
        Check("the rejection is in the message history", HudMessageLog.Current?.History.NewestFirst.Take(5).Any(e => e.Line.Contains(panel.PlayerName(ai))) == true);
        await Frames(15);
        await Shot("rejected");

        // A script clears the bit (EnableAIFeatures(aiRejectAlliance, false)): the next offer is accepted at once.
        _world.Scripting.Player(ai).Ai.SetFeatures(AiFeatures.RejectAlliance, false);
        await Frames(15);
        await ClickControl(Find<Button>(panel, b => b.Name == $"Ally{ai}"));
        var allied = await FastForward(() => _world.AreAllied(_player, ai), 3, 1);
        Check("a computer player without RejectAlliance accepts", allied, $"status {_world.StatusTowards(_player, ai)} / {_world.StatusTowards(ai, _player)}");
        Check("allies stop being hostile", !_world.AreHostile(_player, ai) && !_world.AreHostile(ai, _player));
        await FastForward(() => false, 1, 1);
        var allyUnit = _world.Units.FirstOrDefault(u => u.IsAlive && u.Owner == ai);
        Check("the ally's units are in sight", allyUnit != null && _world.IsVisibleTo(_player, allyUnit));
        await Shot("allied");

        // Gifts: 1000 credits through the amount and "CR senden", then a selected vehicle through "Einheit senden".
        await Frames(15);
        var money = _world.Player(_player).Money;
        var theirs = _world.Player(ai).Money;
        if (Find<SpinBox>(panel, s => s.Name == $"Amount{ai}") is { } amount)
            amount.Value = 1000;
        await ClickControl(Find<Button>(panel, b => b.Name == $"GiveMoney{ai}"));
        var paid = await FastForward(() => _world.Player(ai).Money >= theirs + 1000, 3, 1);
        Check("1000 credits to the ally", paid && _world.Player(_player).Money <= money - 1000,
            $"{money} → {_world.Player(_player).Money}, ally {theirs} → {_world.Player(ai).Money}");
        Check("statistics count the credits given", _world.StatisticsOf(_player).MoneyGiven >= 1000 && _world.StatisticsOf(ai).MoneyReceived >= 1000,
            $"{_world.StatisticsOf(_player).MoneyGiven} / {_world.StatisticsOf(ai).MoneyReceived}");

        var gift = _world.Units.Where(u => u.Owner == _player && _world.IsGiftable(u) && u.Stats.Harvest == null && !u.Stats.CanBuild).OrderBy(u => u.Id).FirstOrDefault()
                   ?? _world.Units.Where(u => u.Owner == _player && _world.IsGiftable(u)).OrderBy(u => u.Id).FirstOrDefault();
        if (gift != null)
        {
            _selection.Select([gift.Id]);
            await Frames(20); // the window refreshes its button ("Einheit senden (1)")
            await ClickControl(Find<Button>(panel, b => b.Name == $"GiveUnits{ai}"));
            var given = await FastForward(() => gift.Owner == ai, 3, 1);
            Check("a selected vehicle to the ally", given && _world.Find(gift.Id) == gift, $"unit {gift.Id} {gift.TypeId} owner {gift.Owner}");
            Check("the gift leaves the selection", !_selection.SelectedIds.Contains(gift.Id));
        }
        else
        {
            Check("a vehicle to give", false);
        }

        await Frames(15);
        await Shot("gifts");

        // "Neutral" ends the alliance for both.
        await ClickControl(Find<Button>(panel, b => b.Name == $"Neutral{ai}"));
        var neutral = await FastForward(() => _world.RelationTowards(_player, ai) == Relation.Neutral, 3, 1);
        Check("neutral ends the alliance for both", neutral && _world.RelationTowards(ai, _player) == Relation.Neutral,
            $"{_world.RelationTowards(_player, ai)} / {_world.RelationTowards(ai, _player)}");
        await Frames(15);
        await Shot("neutral");

        // Esc closes the window.
        Key(Godot.Key.Escape);
        Check("Esc closes the alliance window", await Until(() => !panel.IsOpen, 20) && !GetTree().Paused);

        // Another player's offer: the card at the top, "Annehmen" makes the alliance.
        _world.Issue(new RequestAllianceCommand(other, _player));
        Check("an offer shows the card", await FastForward(() => panel.RequestCard is { Visible: true }, 3, 1) && _world.HasAllianceRequest(other, _player));
        await Frames(10);
        await Shot("card");
        await ClickControl(Find<Button>(panel.RequestCard, b => b.Name == "Accept"));
        var accepted = await FastForward(() => _world.AreAllied(_player, other), 3, 1);
        Check("Annehmen on the card makes the alliance", accepted && panel.RequestCard is { Visible: false });
        await Frames(10);
        await Shot("accepted");
    }
}
