using Earth2150.AI;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Menu;
using Earth2150.Rendering;
using Earth2150.UI;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// The end-of-game statistics (<see cref="StatisticsScreen"/>): after the victory and defeat banners (scenarios
/// "victory", "defeat"), after an AI skirmish ("statistics": start with <c>--level=_Skirmish8 --player=N --ai=normal</c>;
/// a computer player plays the local slot too, so every column has numbers) and from a mission's debriefing
/// ("debrief-stats": start a campaign level with <c>--level=!NNN --mission-end=won@S</c>). One shot per tab.
/// </summary>
public partial class QaDriver
{
    /// <summary>After the end banner: the statistics follow with the result, every player and the five tabs; "Weiterspielen" closes them.</summary>
    private async Task StatisticsAfterEnd(bool victory)
    {
        var screen = await WaitFor(() => Find<StatisticsScreen>(GetTree().CurrentScene), 60 * 10);
        Check("statistics follow the banner", screen != null);
        if (screen == null)
            return;
        await Frames(10);
        var texts = string.Join(" ", All<Label>(screen).Select(l => l.Text));
        Check("statistics: result and players", texts.Contains(victory ? "SIEG" : "NIEDERLAGE") && screen.Players.Contains(_player) && screen.Players.Count >= 2,
            $"players {string.Join(",", screen.Players)}");
        await StatisticsTabs(screen, victory ? "victory" : "defeat");
        var resume = Find<Button>(screen, b => b.Text == UiText.L("Weiterspielen"));
        await ClickControl(resume);
        var closed = await Until(() => !IsInstanceValid(screen) || screen.IsQueuedForDeletion(), 120);
        var overlay = Find<GameOverOverlay>(GetTree().CurrentScene);
        Check("statistics: „Weiterspielen“ goes back into the game", closed && !GetTree().Paused && overlay?.Visible != true);
    }

    /// <summary>Every tab through its button: it shows its rows (one shot each).</summary>
    private async Task StatisticsTabs(StatisticsScreen screen, string prefix)
    {
        foreach (var tab in Enum.GetValues<StatisticsScreen.Tab>())
        {
            await ClickControl(Find<Button>(screen, b => b.Name == $"Tab{tab}"));
            await Frames(8);
            Check($"statistics tab {tab}", screen.Current == tab && screen.RowCount >= 3, $"{screen.RowCount} rows");
            await Shot($"{prefix}_{tab}");
        }
    }

    /// <summary>
    /// An AI skirmish (the local slot played by a computer player too) for some game minutes at 16×, then won: the
    /// statistics show numbers for every player (built, spent, destroyed) and their scores.
    /// </summary>
    private async Task StatisticsScenario()
    {
        if (!await RequireGame())
            return;
        var faction = _world.Units.FirstOrDefault(u => u.Owner == _player) is { } own ? UnitComposer.FactionOf(own.TypeId) : ParFaction.ED;
        var ai = new SkirmishAI(_world, _player, faction, AiDifficulty.Normal);
        ai.StartSkirmishScript();
        GetTree().CurrentScene.AddChild(ai);
        ai.Attach(_view);
        await FastForward(() => _world.Winner != null || _world.Player(_player).Defeated, 9 * 60, scale: 16);
        Engine.TimeScale = 1;
        var mine = _world.StatisticsOf(_player);
        var others = _world.StatisticsPlayers().Where(p => p != _player).Select(_world.StatisticsOf).ToList();
        Check("the players built, researched and spent", mine.UnitsBuilt > 0 && mine.MoneySpent > 0 && others.Any(s => s.UnitsBuilt > 0 && s.BuildingsCost > 0),
            $"local: {mine.UnitsBuilt} units, {mine.BuildingsBuilt} buildings, {mine.Researches} research, spent {mine.MoneySpent}, score {mine.Score}; " +
            string.Join("; ", others.Select(s => $"P{s.Player}: {s.UnitsBuilt}/{s.BuildingsBuilt}/{s.Researches}, spent {s.MoneySpent}, killed {s.UnitsDestroyedTotal}+{s.BuildingsDestroyedTotal}, score {s.Score}")));
        ai.QueueFree();
        if (_world.Winner == null && !_world.Player(_player).Defeated)
        {
            foreach (var unit in _world.Units.Where(u => u.Owner != _player && _world.AreHostile(_player, u.Owner)).ToList())
                _world.ScriptKillUnit(unit.Id);
        }

        var won = !_world.Player(_player).Defeated;
        var overlay = Find<GameOverOverlay>(GetTree().CurrentScene);
        await Until(() => overlay?.Visible == true, 600);
        await StatisticsAfterEnd(won);
    }

    /// <summary>A mission's debriefing (--mission-end=won@S): its score row and „Statistik …“, which opens the statistics over it; „Zurück“ returns.</summary>
    private async Task DebriefStatisticsScenario()
    {
        var debriefing = await WaitFor(() => Find<DebriefingScreen>(GetTree().CurrentScene), 60 * 60 * 3);
        Check("debriefing shown", debriefing != null);
        if (debriefing == null)
            return;
        await Frames(20);
        var texts = string.Join(" ", All<Label>(debriefing).Select(l => l.Text));
        Check("debriefing: score row", texts.Contains(MenuText.T("translateStatisticsTotalScore", "Punkte gesamt")));
        await Shot("debriefing");
        var link = Find<Button>(debriefing, b => b.Name == "StatisticsButton");
        Check("debriefing: „Statistik …“", link != null);
        await ClickControl(link);
        var screen = await WaitFor(() => Find<StatisticsScreen>(debriefing), 120);
        Check("statistics over the debriefing", screen != null && screen.Info.Overlay && screen.Players.Count >= 1, screen == null ? "" : $"players {string.Join(",", screen.Players)}");
        if (screen == null)
            return;
        await Frames(10);
        await StatisticsTabs(screen, "mission");
        await ClickControl(Find<Button>(screen, b => b.Text == UiText.L("Zurück").ToUpperInvariant() || b.Text == UiText.L("Zurück")));
        var back = await Until(() => !IsInstanceValid(screen) || screen.IsQueuedForDeletion(), 120);
        Check("„Zurück“ returns to the debriefing", back && IsInstanceValid(debriefing) && debriefing.IsInsideTree());
        await Shot("debriefing_after");
    }
}
