using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Mission;

/// <summary>
/// Stand-in for the transporter flights between the home base and a mission where no base world runs alongside.
/// In the original the player flew units from the main base to the mission's landing zone and back
/// (<c>translateCommandMoveToMission</c>); several missions start with nothing but a landing zone, and the LC missions
/// ask for the hero from the base (script unit 0 of the local player, <c>IsInWorld(GetWorldNum())</c>).
/// <list type="bullet">
/// <item>A campaign mission whose local player owns a landing zone but no mobile unit gets the home base level's
/// starting units (<see cref="Kits"/>) next to the zone; one with a zone and mobile units but no builder gets one (UCS, ED;
/// LC has no builder vehicles, its buildings are ordered from the side's own panel).</item>
/// <item>An LC mission whose script reads script units gets the hero (<c>LCUHERO</c>) next to the landing zone (without
/// one, next to the player's start position) as script unit 0, before the script's first tick.</item>
/// <item>"Hero back to base" (<c>translateGoalHeroBackToBase</c>): while that goal is open, the hero standing still
/// within 2 cells of an own landing zone for 3 seconds is flown to the base (removed from the world, so
/// <c>IsInWorld</c> turns 0).</item>
/// </list>
/// Everything happens on sim ticks in a fixed order, so saves and replays re-run it identically.
/// </summary>
public sealed partial class MissionRuntime
{
    /// <summary>Starting units of the home base levels (<c>!baseUCS</c>, <c>!baseED</c>, <c>!baseLC</c>, the LC hero aside) by race.</summary>
    private static readonly Dictionary<int, string[]> Kits = new()
    {
        [1] = ["UCSUBU1", "UCSUOH1", "UCSUSL1 # UCSWTCH1", "UCSUSL1 # UCSWTCH1", "UCSUSL1 # UCSWTCH1"],
        [2] = ["EDUBU1", "EDUOH1 # EDSCA1", "EDUOH1 # EDSCA1", "EDUST1 # EDWCA1", "EDUST1 # EDWCA1", "EDUST1 # EDWCA1"],
        [3] = ["LCULU1 # LCWSR1", "LCULU1 # LCWSR1", "LCULU1 # LCWSR1", "LCULU1 # LCWSR1", "LCULU1 # LCWSR1"],
    };

    /// <summary>Builder vehicles; LC has none (its buildings are ordered from the side's own panel).</summary>
    private static readonly Dictionary<int, string> Builders = new() { [1] = "UCSUBU1", [2] = "EDUBU1" };

    /// <summary>The LC hero as placed on <c>!baseLC</c> (marker 0, which the base script stores as script unit 0).</summary>
    public const string HeroBlueprint = "LCUHERO # LCWHERO";

    private const string HeroBackToBaseGoal = "translateGoalHeroBackToBase";
    private const int HeroBoardTicks = 3 * SimWorld.TicksPerSecond;
    private const int ZoneReach = 2;

    private readonly List<int> _delivered = [];
    private int _hero;
    private int _heroWaiting;
    private bool _heroHinted;

    /// <summary>Units delivered by the home-base stand-in (in spawn order; the hero first when delivered).</summary>
    public IReadOnlyList<int> Delivered => _delivered;

    /// <summary>The hero delivered as script unit 0 (original id; transfers are followed), or 0.</summary>
    public int Hero => _hero;

    /// <summary>The hero was flown back to the base (the "hero back to base" stand-in).</summary>
    public bool HeroSentToBase { get; private set; }

    private static bool IsLandingZone(Unit u) => u.IsStructure && u.TypeId.Split('#')[0].Trim().EndsWith("BLZ", StringComparison.OrdinalIgnoreCase);

    private bool ScriptImports(string native) =>
        Script?.Imports.Any(i => Earth2150.Scripting.NativeFunctions.Get(i.NativeId)?.Name == native) == true;

    /// <summary>Runs once before the script's first tick (after the campaign carry-over).</summary>
    private void DeliverFromHomeBase()
    {
        if (!Context.HomeBaseDelivery || Entry is not { IsBase: false, Flags: > 0 } entry)
            return;
        // The campaign's player race (a few MIS slots name another race, e.g. slot 2 of !242).
        var race = entry.Players.FirstOrDefault(p => p.Number == LocalPlayer)?.Race is >= 1 and <= 3 and var r ? r : RaceOf(LocalPlayer);
        if (!Kits.TryGetValue(race, out var kit))
            return;

        var own = World.Units.Where(u => u.IsAlive && u.Owner == LocalPlayer).OrderBy(u => u.Id).ToList();
        var zone = own.FirstOrDefault(IsLandingZone);
        var mobile = own.Where(u => !u.IsStructure).ToList();
        var load = new List<string>();
        if (zone != null && mobile.Count == 0)
            load.AddRange(kit);
        else if (zone != null && !mobile.Any(u => u.Stats.CanBuild) && Builders.TryGetValue(race, out var builder))
            load.Add(builder);

        var wantsHero = race == 3 && ScriptImports("GetScriptUnit") && ResolveUnit(World.Scripting.Player(LocalPlayer).GetScriptUnit(0)) == null;
        if (load.Count == 0 && !wantsHero)
            return;

        (int X, int Y) anchor;
        if (zone != null)
            anchor = zone.Position.Cell;
        else if (Mission.Players.FirstOrDefault(s => s.Index == LocalPlayer) is { } slot)
            anchor = (slot.StartX, slot.StartY);
        else
            return;

        var taken = new HashSet<(int, int)>(World.Units.Where(u => u.IsAlive && !u.IsStructure).Select(u => u.Position.Cell));
        if (wantsHero && FreeCellNear(anchor, taken) is { } heroCell)
        {
            var id = Spawn(HeroBlueprint, LocalPlayer, heroCell.X, heroCell.Y);
            if (id != 0)
            {
                taken.Add(heroCell);
                _hero = id;
                _delivered.Add(id);
                World.Scripting.Player(LocalPlayer).SetScriptUnit(0, id);
            }
        }

        foreach (var blueprint in load)
        {
            if (FreeCellNear(anchor, taken) is not { } cell)
                break;
            var id = Spawn(blueprint, LocalPlayer, cell.X, cell.Y);
            if (id == 0)
                continue;
            taken.Add(cell);
            _delivered.Add(id);
        }

        if (_delivered.Count == 0)
            return;
        Log($"Mission {LevelId}: home base stand-in delivered {_delivered.Count} unit(s) at ({anchor.X}, {anchor.Y}){(_hero != 0 ? " including the hero" : "")}.");
        Present("HomeBaseDelivery", [anchor.X, anchor.Y, _delivered.Count, _hero]);
    }

    /// <summary>Nearest free, passable surface cell around <paramref name="anchor"/> (ring search, fixed order).</summary>
    private (int X, int Y)? FreeCellNear((int X, int Y) anchor, HashSet<(int, int)> taken)
    {
        var nav = World.Nav;
        for (var r = 1; r <= 16; r++)
        {
            for (var dy = -r; dy <= r; dy++)
            {
                for (var dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                        continue;
                    int x = anchor.X + dx, y = anchor.Y + dy;
                    if (nav.InBounds(x, y) && nav.IsPassable(x, y, MovementClass.Ground) && !nav.IsOccupied(x, y) && !taken.Contains((x, y)))
                        return (x, y);
                }
            }
        }

        return null;
    }

    /// <summary>"Hero back to base": flies the hero out once he waits at an own landing zone while that goal is open.</summary>
    private void CheckHeroReturn()
    {
        if (_hero == 0 || HeroSentToBase)
            return;
        var open = _goals.Values.Any(g => g.Enabled && g.State == GoalState.NotAchieved && g.TextId == HeroBackToBaseGoal);
        var hero = ResolveUnit(_hero);
        if (open && !_heroHinted && hero != null)
        {
            // Tell the player how the stand-in works (the original flew him out by transporter).
            _heroHinted = true;
            Present("HeroReturnHint", [hero.Id]);
        }

        if (!open || hero == null || hero.Owner != LocalPlayer || hero.IsMoving || !NearOwnLandingZone(hero))
        {
            _heroWaiting = 0;
            return;
        }

        if (++_heroWaiting < HeroBoardTicks)
            return;
        var cell = hero.Position.Cell;
        World.ScriptRemoveUnit(hero.Id);
        HeroSentToBase = true;
        Log($"Mission {LevelId}: the hero was flown back to the base (stand-in) at tick {MissionTime}.");
        Present("UnitToBase", [hero.Id, cell.X, cell.Y]);
    }

    private bool NearOwnLandingZone(Unit unit)
    {
        var (x, y) = unit.Position.Cell;
        foreach (var zone in World.Units)
        {
            if (!zone.IsAlive || zone.Owner != unit.Owner || zone.Layer != unit.Layer || !IsLandingZone(zone))
                continue;
            var cells = zone.Footprint.Count > 0 ? zone.Footprint : [zone.Position.Cell];
            if (cells.Any(c => Math.Max(Math.Abs(c.X - x), Math.Abs(c.Y - y)) <= ZoneReach))
                return true;
        }

        return false;
    }
}
