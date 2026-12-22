using Earth2150.Effects;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Combat status effects (presentation only; reads the simulation, never changes it):
/// <list type="bullet">
/// <item>shield hits: the original shield bubble <c>PYSHIELD</c>. The rules give every energy missile's explosion a
/// fifth variant for hits on a shield (<c>EXP_LA1</c> → <c>EXP_LA5</c>, <c>EXP_IO_SM5</c> ...), all using that mesh;</item>
/// <item>laser heat: the target's model glows red-hot (an additive overlay, stronger and faster pulsing towards the
/// explosion);</item>
/// <item>disabled electronics (ion, electro): the original <c>disable</c> spark cloud loops on the unit until it
/// recovers (the executable loads the meshes "Disable" and "Noise" for the interface);</item>
/// <item>heat kills: a brighter, hotter blast on top of the unit's destruction.</item>
/// </list>
/// Effects are children of the unit's view, so they follow it and hide with it under fog of war. A remembered building keeps the heat
/// and the sparks it was last seen with, also as a ghost. The original draws no object its player does not see, and with it none of
/// these effects (Earth2150.exe 0x5D3020 fills the list of the objects drawn, 0x5D41E0 draws them and their effects).
/// </summary>
public partial class CombatPresenter
{
    /// <summary>Shortest time between two shield flashes on one unit (rapid-fire weapons).</summary>
    private const ulong ShieldFlashIntervalMs = 220;
    private const string ShieldMesh = "PYSHIELD";
    private const string DisableMesh = "disable";

    private readonly Dictionary<int, StatusVisual> _status = new();
    private readonly Dictionary<int, ulong> _lastShieldFlash = new();
    private readonly HashSet<int> _heatKills = [];
    private readonly List<int> _statusDone = [];
    private int _viewsMade = -1; // SimulationView.ViewsMade at the last look at the new views
    private static readonly Dictionary<string, string?> ShieldVariantCache = new(StringComparer.OrdinalIgnoreCase);

    private void ResetStatus()
    {
        foreach (var visual in _status.Values)
            visual.Clear();
        _status.Clear();
        _lastShieldFlash.Clear();
        _heatKills.Clear();
        _viewsMade = -1;
    }

    private void OnUnitDamaged(UnitDamaged damaged)
    {
        if (damaged.Effect == WeaponEffect.Heat && damaged.RemainingHp <= 0)
            _heatKills.Add(damaged.UnitId);
        if (_view.World.Find(damaged.UnitId) is not { IsAlive: true } unit || _view.ViewOf(unit.Id) is not { } view)
            return;
        if (_view.World.IsHeated(unit) || unit.IsDisabled)
            Track(unit, view);
        if (damaged.ShieldAbsorbed > 0 && _view.Reveals(unit.Position, unit.Layer))
            ShieldFlash(view, damaged.WeaponId);
    }

    /// <summary>
    /// Forgets a destroyed unit; true if lasers made it explode. Its glow and sparks go with its view (<see cref="UpdateStatus"/>) or stay
    /// with the ghost of a remembered building: to end them here would tell that it was destroyed.
    /// </summary>
    private bool OnStatusUnitDestroyed(int unitId)
    {
        _lastShieldFlash.Remove(unitId);
        return _heatKills.Remove(unitId);
    }

    private void Track(Unit unit, UnitView view)
    {
        if (!_status.ContainsKey(unit.Id))
            _status[unit.Id] = new StatusVisual(view);
    }

    /// <summary>
    /// Per frame for heated or disabled units: glow with the heat, sparks while disabled, cleanup when over. A building out of sight
    /// keeps what was seen last, nothing at all if it was hit there, and shows its state now once it is in sight again.
    /// </summary>
    private void UpdateStatus()
    {
        if (_viewsMade != _view.ViewsMade)
            TrackNewViews();
        _statusDone.Clear();
        foreach (var (id, visual) in _status)
        {
            var view = visual.View;
            if (!IsInstanceValid(view) || !view.IsInsideTree() || view != _view.ViewOf(id))
            {
                _statusDone.Add(id);
                continue;
            }

            // What is shown as seen last keeps its effects, and so does a building remembered while it is hidden (on the other layer, with
            // the fog switched off, while another player is watched). A hidden vehicle follows the world, so that an effect ended there is
            // let go: nobody remembers it.
            if (!_view.Follows(view) && (view.Visible || view.Unit.IsStructure))
                continue;
            var unit = view.Unit;
            if (!unit.IsAlive || (!_view.World.IsHeated(unit) && !unit.IsDisabled))
            {
                visual.Clear();
                _statusDone.Add(id);
                continue;
            }

            // The glow shows what lasers added above the air's warmth (SimWorld.BaseHeat), up to the explosion.
            var capacity = unit.Stats.CalorificCapacity;
            var floor = unit.UntouchedHeat;
            visual.SetHeat(capacity > floor ? Mathf.Clamp((float)(unit.Temperature - floor) / (capacity - floor), 0f, 1f) : 0f);
            visual.SetDisabled(unit.IsDisabled);
        }

        foreach (var id in _statusDone)
            _status.Remove(id);
    }

    /// <summary>
    /// Views were made or brought up to date since the last look. Their units may be heated or disabled already, without a hit that
    /// would tell: a model built anew (refitted or taken over, for a remembered building when it comes back into sight), a building a
    /// script handed over (a new unit with the old one's state), a game loaded, a world of the campaign shown again.
    /// </summary>
    private void TrackNewViews()
    {
        _viewsMade = _view.ViewsMade;
        var units = _view.World.Units;
        for (var i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            if (!unit.IsAlive || (!_view.World.IsHeated(unit) && !unit.IsDisabled) || _view.ViewOf(unit.Id) is not { } view)
                continue;
            if (!_status.TryGetValue(unit.Id, out var visual) || visual.View != view)
                _status[unit.Id] = new StatusVisual(view); // the old view takes its glow and sparks with it
        }
    }

    /// <summary>The shield bubble around a unit whose shield absorbed a hit (the weapon's "5" explosion variant).</summary>
    private void ShieldFlash(UnitView view, string? weaponId)
    {
        var now = Time.GetTicksMsec();
        if (_lastShieldFlash.TryGetValue(view.Unit.Id, out var last) && now - last < ShieldFlashIntervalMs)
            return;
        _lastShieldFlash[view.Unit.Id] = now;

        var variant = ShieldVariant(weaponId);
        var mesh = EffectMeshOf(variant) ?? (EffectFactory.IsEffect(ShieldMesh) ? ShieldMesh : null);
        var (radius, top, ground, _) = StatusVisual.SizeOf(view);
        var centre = new Vector3(ground.X, top * 0.5f, ground.Y);
        if (mesh != null && EffectFactory.Spawn(view, mesh, view.GlobalPosition, new EffectOptions { Sparks = false }) is { } bubble)
        {
            bubble.Position = centre;
            bubble.Scale = Vector3.One * Mathf.Clamp(radius * 1.5f, 0.7f, 3.5f);
        }
        else
        {
            Flash.Spawn(view, view.GlobalTransform * centre, new Color(0.35f, 0.6f, 1f, 0.6f), size: radius * 3f, life: 0.3f, light: 1.5f);
        }

        if (variant != null)
            PlaySound(SoundOf(variant), view.GlobalPosition);
    }

    /// <summary>
    /// The shield-hit explosion of a weapon: its missile's explosion with the last digit 5 (EXP_LA1 → EXP_LA5), if the
    /// rules have it.
    /// </summary>
    private static string? ShieldVariant(string? weaponId)
    {
        if (string.IsNullOrEmpty(weaponId))
            return null;
        if (ShieldVariantCache.TryGetValue(weaponId, out var cached))
            return cached;
        string? variant = null;
        var ammo = (Rules.Find(weaponId)?.Model as EarthTool.PAR.Models.Weapon)?.AmmoId;
        var explosion = (Rules.Find(ammo ?? "")?.Model as EarthTool.PAR.Models.Missile)?.ExplosionId;
        if (explosion is { Length: > 1 } && char.IsDigit(explosion[^1]))
        {
            var candidate = explosion[..^1] + "5";
            if (Rules.Find(candidate) != null)
                variant = candidate;
        }

        ShieldVariantCache[weaponId] = variant;
        return variant;
    }

    /// <summary>A unit lasers made explode: a white-hot flash and a fire burst on top of its destruction.</summary>
    private void HeatBlast(Vector3 at, string? killExplosion)
    {
        SpawnFlash(at + Vector3.Up * 0.2f, new Color(1f, 0.92f, 0.7f), size: 2.2f, life: 0.35f, light: 14f);
        SpawnFlash(at + Vector3.Up * 0.5f, new Color(1f, 0.4f, 0.08f), size: 3.2f, life: 0.8f, light: 6f);
        if (killExplosion != null)
            SpawnEffect(killExplosion, at + Vector3.Up * 0.6f, speedScale: 0.8f);
    }

    /// <summary>Heat glow and disable sparks of one unit view.</summary>
    private sealed class StatusVisual(UnitView view)
    {
        private const string GlowCode = """
            shader_type spatial;
            render_mode unshaded, blend_add, depth_draw_never, cull_back, shadows_disabled, fog_disabled;

            // Laser heat relative to the calorific capacity.
            uniform float heat = 0.0;

            void fragment() {
                float rim = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 2.0);
                float pulse = 0.8 + 0.2 * sin(TIME * (5.0 + heat * 16.0));
                vec3 hot = mix(vec3(0.85, 0.12, 0.02), vec3(1.0, 0.55, 0.15), heat * heat);
                ALBEDO = hot;
                ALPHA = clamp((0.12 + 0.88 * heat) * (0.3 + 0.9 * rim) * pulse, 0.0, 1.0); // visible from the first hit
            }
            """;

        private static Shader? _glowShader;
        private static readonly Dictionary<ulong, (float Radius, float Top, Vector2 Centre, Vector2 Half)> Sizes = new();

        private readonly List<GeometryInstance3D> _overlaid = [];
        private ShaderMaterial? _glow;
        private EffectInstance? _sparks;
        private float _shownHeat = -1f;

        public UnitView View { get; } = view;

        /// <summary>Footprint radius, model top, ground centre and half sides of a view (measured once per view).</summary>
        public static (float Radius, float Top, Vector2 Centre, Vector2 Half) SizeOf(UnitView view)
        {
            var key = view.GetInstanceId();
            if (Sizes.TryGetValue(key, out var size))
                return size;
            size = view.Model switch
            {
                null => (0.5f, 1f, Vector2.Zero, new Vector2(0.5f, 0.5f)),
                ScaffoldModel site => site.Size, // not the dome's pose of the moment
                var model => SelectionRing.Measure(model, view.Unit.IsStructure),
            };
            if (Sizes.Count > 512)
                Sizes.Clear();
            Sizes[key] = size;
            return size;
        }

        public void SetHeat(float heat)
        {
            var step = Mathf.Round(heat * 32f) / 32f;
            if (step == _shownHeat)
                return;
            _shownHeat = step;
            if (step <= 0f)
            {
                RemoveGlow();
                return;
            }

            if (_glow == null && View.Model != null)
            {
                _glowShader ??= new Shader { Code = GlowCode };
                _glow = new ShaderMaterial { Shader = _glowShader };
                Overlay(View.Model);
            }

            _glow?.SetShaderParameter("heat", Mathf.Max(step, 0.08f));
        }

        public void SetDisabled(bool disabled)
        {
            if (disabled == (_sparks != null))
                return;
            if (!disabled)
            {
                FreeSparks();
                return;
            }

            if (!EffectFactory.IsEffect(DisableMesh))
                return;
            var (radius, top, ground, _) = SizeOf(View);
            _sparks = EffectFactory.Spawn(View, DisableMesh, View.GlobalPosition, new EffectOptions { Loop = true, Sparks = false });
            if (_sparks == null)
                return;
            _sparks.Position = new Vector3(ground.X, top * 0.55f, ground.Y);
            _sparks.Scale = Vector3.One * Mathf.Clamp(radius * 1.4f, 0.6f, 3f);
        }

        public void Clear()
        {
            RemoveGlow();
            FreeSparks();
            _shownHeat = -1f;
        }

        private void FreeSparks()
        {
            if (_sparks != null && GodotObject.IsInstanceValid(_sparks))
                _sparks.QueueFree();
            _sparks = null;
        }

        private void Overlay(Node node)
        {
            foreach (var child in node.GetChildren())
            {
                if (child is EffectInstance or HealthBar or SelectionRing)
                    continue;
                if (child is GeometryInstance3D geometry && geometry.MaterialOverlay == null)
                {
                    geometry.MaterialOverlay = _glow;
                    _overlaid.Add(geometry);
                }

                Overlay(child);
            }
        }

        private void RemoveGlow()
        {
            foreach (var geometry in _overlaid)
            {
                if (GodotObject.IsInstanceValid(geometry) && geometry.MaterialOverlay == _glow)
                    geometry.MaterialOverlay = null;
            }

            _overlaid.Clear();
            _glow = null;
        }
    }
}
