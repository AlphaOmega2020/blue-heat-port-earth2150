using Earth2150.Campaigns;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Menu;
using Earth2150.Mission.Campaigns;
using Earth2150.Persistence;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA of a campaign mission loaded from a save after the campaign went on: whatever starts the mission again (the
/// debriefing's "Mission wiederholen", the pause menu's "Neustart", a save made in the loaded or restarted mission)
/// starts from the save's campaign state, not from the one committed meanwhile, and only a result is committed.
/// The session's start hash covers both worlds, so equal hashes mean the same mission next to the same base.
/// Runs headless (no shots); needs --campaign-dir and --save-dir.
/// </summary>
public partial class QaDriver
{
    private async Task CampaignReload()
    {
        if (!CampaignStore.IsRedirected || !SaveStore.IsRedirected)
        {
            Check("--campaign-dir and --save-dir given", false);
            return;
        }

        var menu = await WaitFor(() => GetTree().CurrentScene as MainMenu, 600);
        var page = menu == null ? null : await WaitFor(() => Find<CampaignPage>(menu), 300);
        Check("campaign page open", page != null);
        if (page == null)
            return;
        await Frames(30);
        page.StartNow();
        var home = await HomeBase("start");
        if (home?.Home is not { } firstBase || firstBase.Runtime?.State.AvailableMissions.FirstOrDefault() is not { } mission)
        {
            Check("the base offers a mission", false);
            return;
        }

        // 1. The mission is started and saved a few seconds in.
        var faction = firstBase.Faction;
        var number = mission.Number;
        var level = mission.Level;
        if (!await StartFromBase(home, number))
            return;
        var origin = Attempt();
        await FastForward(() => false, 5);
        var firstSave = await SaveAndRead("first");
        if (firstSave is not { Launch.Campaign: { } firstCampaign } first)
        {
            if (firstSave != null)
                Check("the first save carries the campaign", false);
            return;
        }

        // 2. The campaign goes on: back to the base (as by the menu and "Fortsetzen"), which runs on, and the same mission again.
        if (await EnterCommittedBase(faction) is not { } later)
            return;
        await FastForward(() => false, 20);
        if (!await StartFromBase(later, number))
            return;
        var second = Attempt();
        Check("the mission started again later runs next to another base", second.Hash != origin.Hash && second.State != origin.State);
        // Without a load the retry starts from the same state and commits it with the attempt counted, as starting a mission does.
        var attempts = CampaignSession.Active?.Mission?.Mission.Attempts ?? 0;
        if (!await LoseAndRetry("without a load"))
            return;
        CheckAttempt("the retry without a load", second);
        Check("a retry without a load commits its attempt", CampaignSession.Get(faction)?.Mission(number)?.Attempts == attempts + 1,
            $"{attempts} → {CampaignSession.Get(faction)?.Mission(number)?.Attempts}");

        // 3. The old save loaded, saved again, and "Neustart" in it with another save.
        var committed = CommittedJson(faction);
        if (!await LoadSave(first, "the old save"))
            return;
        CheckAttempt("the loaded save", origin);
        if (await SaveAndRead("again") is not { } again || !await LoadSave(again, "a save of the loaded mission"))
            return;
        CheckAttempt("the save of the loaded mission", origin);
        if (!await RestartGame("the loaded mission"))
            return;
        CheckAttempt("\"Neustart\" after loading", origin);
        await FastForward(() => false, 5);
        if (await SaveAndRead("restarted") is not { } restarted || !await LoadSave(restarted, "a save of the restarted mission"))
            return;
        CheckAttempt("the save of the restarted mission", origin);

        // 4. The old save lost, "Mission wiederholen": the mission is available in the committed campaign, with another base.
        if (!await LoadSave(first, "the old save once more") || !await LoseAndRetry("with the mission open in the committed campaign"))
            return;
        CheckAttempt("the retry after loading", origin);
        Check("a retry after loading counts as another attempt", CampaignSession.Active?.Mission?.Mission.Attempts == firstCampaign.Attempts + 1,
            $"{firstCampaign.Attempts} → {CampaignSession.Active?.Mission?.Mission.Attempts}");
        Check("neither loading, \"Neustart\" nor the retry touched the committed campaign", CommittedJson(faction) == committed);
        await FastForward(() => false, 5);
        if (await SaveAndRead("retried") is not { } retried || !await LoadSave(retried, "a save of the retried mission"))
            return;
        CheckAttempt("the save of the retried mission", origin);

        // 5. A win goes into the save's campaign, which becomes the committed one.
        if (await EndMission(won: true) == null)
            return;
        var won = CampaignSession.Get(faction);
        Check("a win is committed on the save's campaign", won?.MissionForLevel(level) is { State: CampaignMissionResult.Accomplished } &&
                                                          won.History is [{ Won: true, Attempt: var wonAttempt }] &&
                                                          wonAttempt == firstCampaign.Attempts + 1, HistoryOf(won));

        // 6. The old save once more: the mission is no longer available in the committed campaign.
        committed = CommittedJson(faction);
        if (!await LoadSave(first, "the old save after the win") || !await LoseAndRetry("with the mission won in the committed campaign"))
            return;
        CheckAttempt("the retry after the win", origin);
        Check("the win stays committed until the loaded mission has a result", CommittedJson(faction) == committed);

        // 7. Lost again and accepted: the defeat is committed on the save's campaign.
        if (await EndMission(won: false) is not { } debriefing)
            return;
        PressDebriefing(debriefing, UiText.L("Niederlage akzeptieren"));
        await Frames(5);
        var lost = CampaignSession.Get(faction);
        Check("an accepted defeat is committed on the save's campaign", lost?.MissionForLevel(level) is { State: CampaignMissionResult.Failed } &&
                                                                       lost.History is [{ Won: false }], HistoryOf(lost));
    }

    /// <summary>What the running mission started from: the session's start hash (both worlds) and the campaign state its saves store, without the attempts.</summary>
    private static (ulong Hash, string? State) Attempt()
    {
        var snapshot = GameSession.Current?.Snapshot("QA");
        return (snapshot?.StartHash ?? 0, snapshot?.Launch.Campaign?.StateJson is { } json ? WithoutAttempts(json) : null);
    }

    private static string WithoutAttempts(string json)
    {
        var state = CampaignState.FromJson(json);
        foreach (var mission in state.Missions)
            mission.Attempts = 0;
        return state.ToJson();
    }

    private void CheckAttempt(string what, (ulong Hash, string? State) origin)
    {
        var now = Attempt();
        Check($"{what} starts from the save's mission and base", now.Hash == origin.Hash, $"start hash {origin.Hash:X16} → {now.Hash:X16}");
        Check($"{what} stores the save's campaign state", now.State != null && now.State == origin.State, now.State == null ? "no state" : "");
    }

    private static string? CommittedJson(ParFaction faction) => CampaignSession.Get(faction)?.ToJson();

    private static string HistoryOf(CampaignState? state) =>
        state == null ? "no campaign" : string.Join(", ", state.History.Select(r => $"{r.Level} won={r.Won} attempt={r.Attempt}"));

    private async Task<bool> StartFromBase(CampaignWorlds home, int number)
    {
        var old = _view;
        if (!home.StartMission(number))
        {
            Check("the base starts the mission", false, $"mission {number}");
            return false;
        }

        return await NextGame("the mission starts from the base", old);
    }

    private async Task<CampaignWorlds?> EnterCommittedBase(ParFaction faction)
    {
        var old = _view;
        GameLaunch.Start(GetTree(), CampaignSession.EnterBase(faction).Launch);
        return await NextGame("back to the base", old) ? await HomeBase("later") : null;
    }

    /// <summary>What the pause menu's "Neustart" does once confirmed.</summary>
    private async Task<bool> RestartGame(string what)
    {
        var old = _view;
        if (!GameLaunch.Restart(GetTree()))
        {
            Check($"{what} restarts", false, "no game to restart");
            return false;
        }

        return await NextGame($"{what} restarts", old);
    }

    private async Task<bool> LoadSave(SaveGame save, string what)
    {
        var old = _view;
        if (!GameSession.Load(GetTree(), save, watch: false, out var problem))
        {
            Check($"{what} loads", false, problem ?? "");
            return false;
        }

        if (!await NextGame($"{what} loads", old))
            return false;
        var live = await Until(() => GameSession.Current is { IsLoading: false }, 6000);
        Check($"{what} replays to where it was saved", live && GameSession.LastLoad is { Desync: null }, GameSession.LastLoad?.Desync?.ToString() ?? "");
        return live;
    }

    /// <summary>Waits until another game than <paramref name="old"/> runs.</summary>
    private async Task<bool> NextGame(string what, SimulationView old)
    {
        var started = await UntilSkippingVideos(() => GetTree().CurrentScene?.GetNodeOrNull<SimulationView>("Simulation") is { } view && view != old, 3000) &&
                      await WaitForGameSkippingVideos(3000);
        Check(what, started, GameLaunch.Current?.LevelId ?? "");
        return started;
    }

    private async Task<SaveGame?> SaveAndRead(string name)
    {
        var path = System.IO.Path.Combine(SaveStore.Root, $"qa_campaign_{name}.e2save");
        var save = GameSession.Current?.Save(name, path) is { } written ? SaveStore.Read(written) : null;
        Check($"saved ({name})", save != null);
        await Frames(2);
        return save;
    }

    private async Task<DebriefingScreen?> EndMission(bool won)
    {
        GetTree().CurrentScene?.GetNodeOrNull<MissionBridge>("Mission")?.Runtime.ForceEnd(won, "QA");
        var debriefing = await WaitFor(() => Find<DebriefingScreen>(GetTree().CurrentScene), 3000);
        Check($"debriefing after the {(won ? "win" : "defeat")}", debriefing != null);
        await Frames(10);
        return debriefing;
    }

    /// <summary>Presses a debriefing button by its text. Not a click: without a window the layout puts the buttons out of the mouse's reach.</summary>
    private void PressDebriefing(DebriefingScreen debriefing, string text)
    {
        var button = Find<Button>(debriefing, b => b.Text.Contains(text, StringComparison.OrdinalIgnoreCase) && b.IsVisibleInTree());
        Check($"the debriefing offers \"{text}\"", button is { Disabled: false });
        button?.EmitSignal(BaseButton.SignalName.Pressed);
    }

    private async Task<bool> LoseAndRetry(string when)
    {
        if (await EndMission(won: false) is not { } debriefing)
            return false;
        var old = _view;
        PressDebriefing(debriefing, MenuText.T("translateRestartMissionMessage", "Mission wiederholen?").TrimEnd('?'));
        return await NextGame($"\"Mission wiederholen\" {when}", old);
    }
}
