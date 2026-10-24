using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Platoon commands (issue #10): forming, adding and removing units, disbanding, turning, the layout, the type (normal or
/// defensive), the movement mode (follow enemies or hold position), the lights and whether walls are targets. They act on
/// the platoons in the selection (which is always closed over whole platoons, Controls.PlatoonSelection) and, for forming and
/// adding, on the loose units that can join one. The UI only issues commands, between ticks, so replays and the network see them
/// like any other order. Keys are the original's (Controls.KeyActions): P form, K change the layout, = add, - remove, Shift+\
/// disband, [ and ] turn, Alt+C the platoons tab, Alt+1..0 select platoon 1..10.
/// </summary>
public partial class GameHud
{
    /// <summary>The platoons tab of the tray was asked for with its key (it also opens by itself while a whole platoon is selected).</summary>
    public bool PlatoonsTabRequested { get; set; }

    /// <summary>Whether the platoon block of the command card has anything to act on.</summary>
    public bool HasPlatoonCommands(HudSelection s) => s.Platoons.Count > 0 || s.Joinable.Count > 0;

    private List<Platoon> SelectedPlatoons => Current.Platoons;

    /// <summary>Forms a platoon of the selected loose units and the units of the selected platoons (which a new platoon takes over).</summary>
    public void FormPlatoon()
    {
        var units = new List<Unit>(Current.Joinable);
        foreach (var platoon in Current.Platoons)
        {
            foreach (var member in platoon.Members)
            {
                if (World.Find(member.UnitId) is { IsAlive: true } unit)
                    units.Add(unit);
            }
        }

        if (units.Count == 0 || (Current.Platoons.Count == 1 && Current.Joinable.Count == 0))
        {
            Toast(Current.Platoons.Count == 1 ? UiText.L("Das ist schon ein Zug") : UiText.L("Keine Einheiten für einen Zug ausgewählt"), HudStyle.Warn);
            return;
        }

        Selection.IssueOrder(new CreatePlatoonCommand(Player, PlatoonSelection.CreateOrder(units)));
        PlayClick();
    }

    /// <summary>Adds the selected loose units to the selected platoon, or asks which units to add.</summary>
    public void AddToPlatoon()
    {
        if (Current.Platoons.Count == 0)
        {
            Toast(UiText.L("Zuerst einen Zug auswählen"), HudStyle.Warn);
            return;
        }

        if (Current.Platoons.Count == 1 && Current.Joinable.Count > 0)
        {
            Selection.IssueOrder(new AddToPlatoonCommand(Player, Current.Platoons[0].Id, Current.Joinable.Select(u => u.Id).ToList()));
            PlayClick();
            return;
        }

        EnterMode(HudMode.PlatoonAdd);
    }

    /// <summary>Asks which member to take out of its platoon (the unit stays selected, as a loose unit).</summary>
    public void BeginRemoveFromPlatoon()
    {
        if (Current.Platoons.Count == 0)
        {
            Toast(UiText.L("Zuerst einen Zug auswählen"), HudStyle.Warn);
            return;
        }

        EnterMode(HudMode.PlatoonRemove);
    }

    public void DisposePlatoons()
    {
        if (Current.Platoons.Count == 0)
            return;
        foreach (var platoon in Current.Platoons)
            Selection.IssueOrder(new DisposePlatoonCommand(Player, platoon.Id));
        PlayClick();
    }

    /// <summary>Turns the selected platoons' layout by a quarter (the original's buttons send +64 for right and -64 for left).</summary>
    public void RotatePlatoons(int angle)
    {
        foreach (var platoon in Current.Platoons)
            Selection.IssueOrder(new RotatePlatoonCommand(Player, platoon.Id, angle));
        if (Current.Platoons.Count > 0)
            PlayClick();
    }

    public void FormPlatoonLayout(PlatoonFormation formation)
    {
        foreach (var platoon in Current.Platoons)
            Selection.IssueOrder(new SetPlatoonFormationCommand(Player, platoon.Id, formation));
        if (Current.Platoons.Count > 0)
            PlayClick();
    }

    /// <summary>The layout key: a line becomes a square, anything else a line.</summary>
    public void CycleFormation()
    {
        if (Current.Platoons.Count > 0)
            FormPlatoonLayout(PlatoonInfo.NextFormation(Current.Platoons[0]));
    }

    public void CycleType()
    {
        if (Current.Platoons.Count == 0)
            return;
        var defensive = !Current.Platoons[0].Has(PlatoonFlags.HqDefense);
        foreach (var platoon in Current.Platoons)
            Selection.IssueOrder(new SetPlatoonTypeCommand(Player, platoon.Id, defensive));
        PlayClick();
    }

    public void CycleMode()
    {
        if (Current.Platoons.Count == 0)
            return;
        var mode = PlatoonInfo.Next(Current.Platoons[0].MovementMode);
        foreach (var platoon in Current.Platoons)
            Selection.IssueOrder(new SetPlatoonMovementModeCommand(Player, platoon.Id, mode));
        PlayClick();
    }

    public void CycleLights()
    {
        if (Current.Platoons.Count == 0)
            return;
        var lights = PlatoonInfo.Next(Current.Platoons[0].Lights);
        foreach (var platoon in Current.Platoons)
            Selection.IssueOrder(new SetPlatoonLightsCommand(Player, platoon.Id, lights));
        PlayClick();
    }

    public void ToggleWalls()
    {
        if (Current.Platoons.Count == 0)
            return;
        var on = !Current.Platoons[0].Has(PlatoonFlags.TargetWalls);
        foreach (var platoon in Current.Platoons)
            Selection.IssueOrder(new SetPlatoonWallsCommand(Player, platoon.Id, on));
        PlayClick();
    }

    public void TogglePlatoonsTab()
    {
        PlatoonsTabRequested = !PlatoonsTabRequested;
        PlayClick();
    }

    /// <summary>The platoon keys; true when one was used.</summary>
    private bool HandlePlatoonKey(InputEventKey key)
    {
        if (InputBindings.Is(KeyActions.PlatoonCreate, key))
            FormPlatoon();
        else if (InputBindings.Is(KeyActions.PlatoonFormation, key))
            CycleFormation();
        else if (InputBindings.Is(KeyActions.PlatoonAdd, key))
            AddToPlatoon();
        else if (InputBindings.Is(KeyActions.PlatoonRemove, key))
            BeginRemoveFromPlatoon();
        else if (InputBindings.Is(KeyActions.PlatoonDispose, key))
            DisposePlatoons();
        else if (InputBindings.Is(KeyActions.PlatoonRotateLeft, key))
            RotatePlatoons(-64);
        else if (InputBindings.Is(KeyActions.PlatoonRotateRight, key))
            RotatePlatoons(64);
        else if (InputBindings.Is(KeyActions.PlatoonsTab, key))
            TogglePlatoonsTab();
        else
            return false;
        return true;
    }

    /// <summary>A click while adding to or removing from a platoon.</summary>
    private void ConfirmPlatoon(Vector2 screen, bool keep)
    {
        if (Selection.UnitAtScreen(screen) is { } view && World.Find(view.Unit.Id) is { IsAlive: true } unit)
        {
            if (Mode == HudMode.PlatoonAdd && Current.Platoons.Count > 0)
            {
                var platoon = Current.Platoons[0];
                if (!World.CanJoinPlatoon(unit) || unit.PlatoonId == platoon.Id)
                    Toast(unit.PlatoonId == platoon.Id ? UiText.L("Schon in diesem Zug") : UiText.L("Diese Einheit kann keinem Zug beitreten"), HudStyle.Warn);
                else
                    Selection.IssueOrder(new AddToPlatoonCommand(Player, platoon.Id, [unit.Id]));
            }
            else if (Mode == HudMode.PlatoonRemove)
            {
                if (unit.PlatoonId == 0)
                    Toast(UiText.L("Diese Einheit ist in keinem Zug"), HudStyle.Warn);
                else
                    Selection.IssueOrder(new RemoveFromPlatoonCommand(Player, [unit.Id]));
            }
        }

        if (!keep)
            CancelMode();
    }

    private CursorKind PlatoonCursorAt(Vector2 mouse)
    {
        if (Selection.UnitAtScreen(mouse) is not { } view || World.Find(view.Unit.Id) is not { IsAlive: true } unit)
            return CursorKind.Forbidden;
        var ok = Mode == HudMode.PlatoonAdd
            ? World.CanJoinPlatoon(unit) && Current.Platoons.Count > 0 && unit.PlatoonId != Current.Platoons[0].Id
            : unit.PlatoonId != 0;
        return ok ? CursorKind.Target : CursorKind.Forbidden;
    }
}
