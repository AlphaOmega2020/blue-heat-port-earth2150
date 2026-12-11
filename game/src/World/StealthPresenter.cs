using Earth2150.Effects;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Shows stealth and teleporters (Simulation SimWorld.Stealth, SimWorld.Teleport) for the local player (in a replay the
/// player watched; with the whole map shown, <see cref="FogOfWar.WholeMap"/>, for every side): own and allied
/// vehicles a shadow generator hides from every enemy (<see cref="SimWorld.IsCloaked"/>; the original marks them on
/// the owner's screen, 0x5D4BE9) are drawn half transparent, and a vehicle going through a teleporter flashes out at the
/// pad and in at the destination's door with the teleporter's effect (UCSBTE's ShootExplosionId, EXP_TELEPORT_B) and
/// jumps there instead of gliding. Enemy vehicles a shadow hides are not drawn at all: SimulationView asks
/// <see cref="SimWorld.IsVisibleTo"/> through the fog. Presentation only: nothing here touches the simulation.
/// </summary>
public partial class StealthPresenter : Node3D
{
    /// <summary>How transparent a hidden own vehicle is drawn (GeometryInstance3D.Transparency).</summary>
    private const float CloakedTransparency = 0.55f;

    private const string TeleportEffect = "EXP_TELEPORT_B";

    /// <summary>Views drawn see-through now, by unit id (the view instance, as a refit replaces it).</summary>
    private readonly Dictionary<int, UnitView> _cloaked = [];
    private readonly HashSet<int> _seen = [];
    private SimulationView? _view;

    /// <summary>Vehicles currently drawn as hidden: those of the player watched and their allies, or every side's (for tests and captures).</summary>
    public int CloakedShown => _cloaked.Count;

    /// <summary>Whether a vehicle is drawn as hidden now (for QaDriver's checks).</summary>
    internal bool ShowsCloaked(int unitId) => _cloaked.TryGetValue(unitId, out var view) && IsInstanceValid(view) && view.CloakTransparency > 0f;

    public void Attach(SimulationView view)
    {
        _view = view;
        view.TickEvents += OnTickEvents;
    }

    public override void _ExitTree()
    {
        if (_view != null)
            _view.TickEvents -= OnTickEvents;
    }

    public override void _Process(double delta)
    {
        if (_view?.World is not { } world)
            return;
        var watched = _view.Fog?.Watched; // null: everybody's hidden vehicles
        _seen.Clear();
        foreach (var view in _view.Views)
        {
            var unit = view.Unit;
            if (!unit.IsAlive || unit.IsStructure || unit.HiddenFrom == 0 ||
                (watched is { } player && unit.Owner != player && !world.SharesVision(unit.Owner, player)) || !world.IsCloaked(unit))
                continue;
            _seen.Add(unit.Id);
            if (_cloaked.TryGetValue(unit.Id, out var shown) && shown == view)
                continue;
            if (shown != null && IsInstanceValid(shown))
                SetTransparency(shown, 0f);
            SetTransparency(view, CloakedTransparency);
            _cloaked[unit.Id] = view;
        }

        if (_cloaked.Count == _seen.Count)
            return;
        foreach (var id in _cloaked.Keys.Where(id => !_seen.Contains(id)).ToList())
        {
            if (IsInstanceValid(_cloaked[id]))
                SetTransparency(_cloaked[id], 0f);
            _cloaked.Remove(id);
        }
    }

    private static void SetTransparency(Node node, float value)
    {
        if (node is UnitView unitView)
            unitView.CloakTransparency = value; // the unit lights dim with the geometry
        if (node is GeometryInstance3D geometry)
            geometry.Transparency = value;
        foreach (var child in node.GetChildren())
            SetTransparency(child, value);
    }

    private void OnTickEvents(IReadOnlyList<SimEvent> events)
    {
        if (_view == null)
            return;
        foreach (var e in events)
        {
            if (e is not UnitTeleported jump)
                continue;
            // Its work animation is current while presented; a hidden unit settles when shown again (SimulationView.ApplyFog).
            _view.ViewOf(jump.UnitId)?.Snap(settleWork: false);
            foreach (var (x, y) in new[] { (jump.FromX, jump.FromY), (jump.ToX, jump.ToY) })
            {
                var cell = FixVec2.CellCenter(x, y);
                if (!_view.Reveals(cell, jump.Layer))
                    continue;
                var at = _view.ToWorld(cell, jump.Layer, 0.3f);
                if (!SpawnEffect(at))
                    Flash.Spawn(this, at, new Color(0.45f, 0.75f, 1f), size: 1.6f, life: 0.6f, light: 5f);
            }
        }
    }

    private static string? _effectMesh;
    private static bool _effectLooked;

    /// <summary>The teleporter's effect (EXP_TELEPORT_B's mesh, or its first part's), when the effects know it.</summary>
    private bool SpawnEffect(Vector3 at)
    {
        if (!_effectLooked)
        {
            _effectLooked = true;
            var rules = Core.GameAssets.Rules;
            var entity = rules?.Find(TeleportEffect);
            foreach (var candidate in new[] { entity?.Mesh }.Concat(entity?.StringValues.Take(8) ?? []))
            {
                if (string.IsNullOrEmpty(candidate))
                    continue;
                var name = rules!.Find(candidate)?.Mesh ?? candidate;
                if (EffectFactory.IsEffect(name))
                {
                    _effectMesh = name;
                    break;
                }
            }
        }

        return _effectMesh != null && EffectFactory.Spawn(this, _effectMesh, at) != null;
    }
}
