using Earth2150.Simulation.Math;
using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;
using Earth2150.Simulation.Vision;

namespace Earth2150.Simulation;

/// <summary>
/// Fog of war. Every <see cref="VisionInterval"/> ticks each living unit and building of a player slot reveals the cells
/// within its <see cref="UnitStats.SightRadius"/>, and areas revealed by mission scripts are added. A player sees what
/// its own entities see plus what every player that regards it as an ally sees; the neutral owner has no vision.
/// Explored cells are remembered. Combat depends on it: automatic targeting only picks enemies the shooter's side can
/// see, and an attack order whose target is out of sight heads for the last seen position and is dropped there.
/// Vision is derived from positions, ownership, diplomacy, script reveals, the weather, the clock (night sight with
/// <see cref="PlayRules.NightSight"/>) and the vehicles' lights (<see cref="UpdateDark"/>: a vehicle with its lights off is
/// seen at night only from half range), so the grids are not part of <see cref="StateHash"/>. The vehicles' dark marks are
/// (<see cref="DarkHash"/>): they decide <see cref="IsVisibleTo"/> until the next pass, also after the lights changed. With
/// night sight so is whether a pass is due before its interval (the dirty flag): that pass sets the marks anew.
/// Each layer has its own grid: units underground reveal <see cref="UndergroundVision"/>, and a unit is seen through
/// the grid of the layer it is on.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks between vision rebuilds (5 per second).</summary>
    public const int VisionInterval = 4;

    /// <summary>How long a script's ShowArea keeps an area visible (scripts that track something repeat the call).</summary>
    public const int ShowAreaTicks = 10 * TicksPerSecond;

    /// <summary>The mask with every player slot's bit (UpdateDark stops looking for observers once all of them see a vehicle).</summary>
    private const ushort AllPlayers = (1 << VisionGrid.MaxPlayers) - 1;

    private readonly List<Reveal> _reveals = [];
    private readonly ushort[] _viewersOf = new ushort[VisionGrid.MaxPlayers];
    private VisionGrid? _vision;
    private VisionGrid? _undergroundVision;
    private bool _visionDirty = true;

    /// <summary>An area revealed by a script for the players in <see cref="Viewers"/> on a layer until <see cref="Until"/>.</summary>
    private readonly record struct Reveal(ushort Viewers, int X, int Y, int Radius, int Until, int Layer = SurfaceLayer);

    /// <summary>Visible and explored cells of every player, as of the last rebuild (updated by <see cref="Step"/>).</summary>
    public VisionGrid Vision => _vision ??= new VisionGrid(Nav.Width, Nav.Height);

    /// <summary>Visible and explored underground cells of every player (see <see cref="Vision"/>).</summary>
    public VisionGrid UndergroundVision => _undergroundVision ??= new VisionGrid(Nav.Width, Nav.Height);

    /// <summary>The vision grid of a layer (0 surface, 1 underground).</summary>
    public VisionGrid VisionFor(int layer) => layer == UndergroundLayer ? UndergroundVision : Vision;

    /// <summary>
    /// Whether <paramref name="viewer"/> gets the vision of <paramref name="owner"/>'s entities: its own, or an owner
    /// whose script relation towards the viewer is <see cref="Relation.Ally"/>. Neutral entities give no vision.
    /// </summary>
    public bool SharesVision(int owner, int viewer) =>
        VisionGrid.IsPlayer(owner) && VisionGrid.IsPlayer(viewer) &&
        (owner == viewer || _scripting?.GetRelation(owner, viewer) == Relation.Ally);

    /// <summary>
    /// Whether <paramref name="player"/> can see <paramref name="unit"/>: always for its own and allied entities,
    /// otherwise when the unit's cell (or any footprint cell of a building) is currently visible to the player on the
    /// unit's layer. Stealth (SimWorld.Stealth): a vehicle a shadow generator hides from the player is not seen there;
    /// an entity the player's radar, detector or screamer reaches is seen in any case. Targeting, the computer players'
    /// knowledge, scripts and the display all ask this.
    /// </summary>
    public bool IsVisibleTo(int player, Unit unit)
    {
        if (unit.Owner == player || SharesVision(unit.Owner, player))
            return true;
        if (!VisionGrid.IsPlayer(player))
            return false;
        // Stealth (SimWorld.Stealth): radar-type equipment of the player's side shows the entity without sight; a shadow
        // generator hides it from the player's sight otherwise.
        if ((unit.DetectedBy & (1 << player)) != 0)
            return true;
        if ((unit.HiddenFrom & (1 << player)) != 0)
            return false;
        // At night a vehicle with its lights off is seen only from within half the sight of who looks (UpdateDark). Only with
        // night sight (a snapshot's mark makes no vehicle dark in a world without it) and only on the surface: a vehicle that
        // went down a lift since the last pass keeps its mark until the next one (the mark stays as it is, so snapshots restore
        // it exactly), and underground it is seen through that layer's grid as before. A destroyed one is no longer passed (UpdateDark
        // walks the living list), so its last mark says nothing: the cell it stood on is what the display asks about (a building's memory).
        if (unit.Dark && unit.IsAlive && unit.Layer == SurfaceLayer && (Rules & PlayRules.NightSight) != 0)
            return (unit.DarkSeenBy & (1 << player)) != 0;

        var vision = VisionFor(unit.Layer);
        var (x, y) = unit.Position.Cell;
        if (vision.IsVisible(player, x, y))
            return true;
        // An index loop: foreach over the IReadOnlyList would box its enumerator, and this runs for every candidate of the
        // target, repair and capture scans.
        var footprint = unit.Footprint;
        for (var i = 0; i < footprint.Count; i++)
        {
            var (fx, fy) = footprint[i];
            if (vision.IsVisible(player, fx, fy))
                return true;
        }

        return false;
    }

    /// <summary>Whether the cell (on a layer) is currently visible to the player.</summary>
    public bool IsCellVisible(int player, int x, int y, int layer = SurfaceLayer) => VisionFor(layer).IsVisible(player, x, y);

    /// <summary>Whether the player has ever seen the cell (on a layer).</summary>
    public bool IsExplored(int player, int x, int y, int layer = SurfaceLayer) => VisionFor(layer).IsExplored(player, x, y);

    /// <summary>
    /// Whether the player has explored any cell of the block of 4 × 4 cells that holds (x, y) on a layer: the original keeps
    /// what was explored per block (the scripts' IsPointLocated asks it). A point off the map, or underground in a world without an
    /// underground, is not explored.
    /// </summary>
    public bool IsPointExplored(int player, int x, int y, int layer = SurfaceLayer) =>
        (layer != UndergroundLayer || HasUnderground) && NavFor(layer).InBounds(x, y) && BlockExplored(player, layer, x, y);

    /// <summary>
    /// Reveals the cells within <paramref name="radius"/> of (x, y) to the players in <paramref name="playerMask"/> (bit
    /// per slot, as the scripts' IFF masks) on <paramref name="layer"/> for <paramref name="ticks"/> ticks. Repeating a
    /// reveal extends it.
    /// </summary>
    public void ScriptShowArea(int playerMask, int x, int y, int radius, int ticks = ShowAreaTicks, int layer = SurfaceLayer)
    {
        var viewers = (ushort)(playerMask & 0xFFFF);
        if (viewers == 0 || radius < 0 || ticks <= 0)
            return;
        layer = layer == UndergroundLayer ? UndergroundLayer : SurfaceLayer;
        var until = Tick + ticks;
        var existing = _reveals.FindIndex(r => r.Viewers == viewers && r.X == x && r.Y == y && r.Radius == radius && r.Layer == layer);
        if (existing >= 0)
            _reveals[existing] = _reveals[existing] with { Until = System.Math.Max(_reveals[existing].Until, until) };
        else
            _reveals.Add(new Reveal(viewers, x, y, radius, until, layer));
        _visionDirty = true;
    }

    /// <summary>Ends script reveals centred on (x, y) for the players in <paramref name="playerMask"/> (on one layer, or on both).</summary>
    public void ScriptHideArea(int playerMask, int x, int y, int? layer = null)
    {
        var hidden = (ushort)(playerMask & 0xFFFF);
        for (var i = 0; i < _reveals.Count; i++)
        {
            var reveal = _reveals[i];
            if (reveal.X != x || reveal.Y != y || (reveal.Viewers & hidden) == 0 || (layer is { } l && reveal.Layer != l))
                continue;
            var remaining = (ushort)(reveal.Viewers & ~hidden);
            if (remaining == 0)
                _reveals.RemoveAt(i--);
            else
                _reveals[i] = reveal with { Viewers = remaining };
        }

        _visionDirty = true;
    }

    /// <summary>Rebuilds vision every <see cref="VisionInterval"/> ticks, or at once after a script reveal changed.</summary>
    private void UpdateVision()
    {
        if (Tick % VisionInterval != 0 && !_visionDirty)
            return;
        _visionDirty = false;

        for (var owner = 0; owner < VisionGrid.MaxPlayers; owner++)
        {
            var viewers = 0;
            for (var viewer = 0; viewer < VisionGrid.MaxPlayers; viewer++)
            {
                if (SharesVision(owner, viewer))
                    viewers |= 1 << viewer;
            }

            _viewersOf[owner] = (ushort)viewers;
        }

        // The underground grid is only kept on levels that have an underground.
        var vision = Vision;
        var underground = HasUnderground ? UndergroundVision : null;
        vision.BeginUpdate();
        underground?.BeginUpdate();
        var night = IsSightNight; // one reading of the clock for the whole pass (SimWorld.Rules)
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || !VisionGrid.IsPlayer(unit.Owner))
                continue;
            var (x, y) = unit.Position.Cell;
            // Experience: the weapons see a level further; night and snow: a level less each (SimWorld.Weather).
            (unit.Layer == UndergroundLayer ? underground : vision)?.Stamp(x, y, SightNow(unit, unit.SightRadius, night), _viewersOf[unit.Owner]);
        }

        _reveals.RemoveAll(r => r.Until <= Tick);
        foreach (var reveal in _reveals)
            (reveal.Layer == UndergroundLayer ? underground : vision)?.Stamp(reveal.X, reveal.Y, reveal.Radius, reveal.Viewers);
        vision.EndUpdate(Tick);
        underground?.EndUpdate(Tick);
        UpdateDark(night);
    }

    /// <summary>
    /// Vehicles and buildings at night with their lights off (<see cref="LightsOff"/>, on the surface): the original's vision
    /// pass marks such a unit seen by an observer only when it is within half the observer's sight now (Earth2150.exe 0x40ED90,
    /// loc_40F192–loc_40F1C2: at night, for a unit whose byte +0xCE is 2, the distance max(dx, dy) + min(dx, dy) / 2 against
    /// half the radius already lowered by night and snow). The underground pass (0x40F650) reads no clock. A script reveal
    /// over the unit's cell shows it as before. Cost: the units with their lights off times the observers.
    /// </summary>
    private void UpdateDark(bool night)
    {
        foreach (var unit in _units)
        {
            if (!unit.Dark && (!night || !LightsOff(unit)))
                continue;
            unit.Dark = night && unit.IsAlive && unit.Layer == SurfaceLayer && LightsOff(unit);
            unit.DarkSeenBy = 0;
            if (!unit.Dark)
                continue;
            // Its own side and allies see it in any case (IsVisibleTo), so they need no observer here.
            var seen = VisionGrid.IsPlayer(unit.Owner) ? _viewersOf[unit.Owner] : (ushort)0;
            foreach (var observer in _units)
            {
                if (seen == AllPlayers)
                    break;
                if (!observer.IsAlive || observer.Layer != SurfaceLayer || !VisionGrid.IsPlayer(observer.Owner) || observer == unit)
                    continue;
                var viewers = _viewersOf[observer.Owner];
                if ((seen & viewers) == viewers)
                    continue;
                var dx = Fix.Abs(unit.Position.X - observer.Position.X);
                var dy = Fix.Abs(unit.Position.Y - observer.Position.Y);
                var distance = Fix.Max(dx, dy) + Fix.Min(dx, dy) / 2;
                if (distance * 2 <= Fix.FromInt(SightNow(observer, observer.SightRadius, true)))
                    seen |= viewers;
            }

            var (x, y) = unit.Position.Cell;
            foreach (var reveal in _reveals)
            {
                if (reveal.Layer == SurfaceLayer && VisionGrid.InDisc(x - reveal.X, y - reveal.Y, reveal.Radius))
                    seen |= reveal.Viewers;
            }

            unit.DarkSeenBy = seen;
        }
    }

    /// <summary>
    /// The dark marks for <see cref="StateHash"/>, as the stealth marks (SimWorld.Stealth): between two vision passes they can
    /// differ from the current lights, and <see cref="IsVisibleTo"/> reads them. 0 while no vehicle is dark, so worlds without
    /// one hash as before.
    /// </summary>
    private ulong DarkHash()
    {
        ulong hash = 0;
        foreach (var unit in _units)
        {
            if (!unit.Dark)
                continue;
            hash = hash * 1099511628211UL + (ulong)unit.Id;
            hash = hash * 1099511628211UL + unit.DarkSeenBy + 1UL;
        }

        return hash;
    }
}
