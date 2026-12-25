using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Earth2150.Camera;
using Earth2150.Core;
using Earth2150.Rendering;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Atmosphere;

/// <summary>
/// Night lights of units and buildings from the meshes' own light records (<see cref="MeshLights"/>): vehicles get
/// headlight flares, soft beams and one shadowless <see cref="SpotLight3D"/>; buildings get flares on their lamps and
/// a pool of light on the ground where each lamp points, the original's terrain-light stamp (<see cref="LampLight"/>,
/// drawn by the terrain shader on the ground; overlapping pools keep the brighter, they do not add up; the original
/// also lights meshes from the same grid at half strength, which the port leaves out, #220). A building underground
/// keeps the port's <see cref="OmniLight3D"/> pool instead: the terrain is not drawn there.
/// Meshes without records (a few chassis and most small structures) fall back to two headlights at the model's front,
/// or one roof flare on large buildings (without a pool: the original has no light there). Everything fades with <see cref="Update"/>'s darkness (a vehicle's lights button, or its
/// platoon's, may switch its lights off, or on also by day, <see cref="PlatoonInfo.LightStrength"/>). Flares and beams are drawn in two
/// MultiMeshes, one instance per flare or beam, filled every frame from where the models are (issue #22: about 470
/// draw calls fewer in a big battle); real lights are nodes on the models, capped
/// (<see cref="EnvironmentSettings.MaxUnitLights"/>, nearest to the view first) and distance-faded. Units hidden by
/// fog of war hide their lights with them; remembered buildings show none.
/// </summary>
public partial class UnitLights : Node3D
{
    private const float HeadlightReach = 2.6f;
    private const float HeadlightLift = 1.3f;
    private const float HeadlightRange = 6f;
    private const float HeadlightEnergy = 1.8f;
    private const float LampRange = 4.6f;
    private const float LampEnergy = 1.6f;
    private const float RescanSeconds = 0.25f;
    private const int BuildsPerScan = 60;
    /// <summary>Reach of a flare or beam around its origin (a beam is at most 2.6 long; a far flare 0.8 wide).</summary>
    private const float GlowReach = 3f;

    /// <summary>A flare or beam in the model's space; its colour linear, as the shader takes it.</summary>
    private readonly record struct Glow(Transform3D Local, Color Color);

    private sealed class Rig
    {
        public required UnitView View;
        public readonly List<(Light3D Light, float Energy)> Lights = [];
        public readonly List<Glow> Flares = [];
        public readonly List<Glow> Beams = [];
        /// <summary>A building's pools on the ground: the lamp's terrain point in the model's space, colour and amplitude.</summary>
        public readonly List<(Vector3 Point, Color Color, float Amplitude)> Pools = [];
        public bool Live = true;
        /// <summary>Its platoon's lights are switched on: lit by day as well.</summary>
        public bool On;
    }

    /// <summary>One MultiMesh of flares or beams and its instance data.</summary>
    private sealed class GlowBatch
    {
        private readonly MultiMesh _multiMesh;
        private int _shownCount = -1;

        public GlowBatch(Node parent, string name, Mesh mesh, Material material)
        {
            _multiMesh = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseCustomData = true, Mesh = mesh };
            Instance = new MultiMeshInstance3D
            {
                Name = name,
                Multimesh = _multiMesh,
                MaterialOverride = material,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                SortingOffset = 1000f,
            };
            parent.AddChild(Instance);
        }

        public MultiMeshInstance3D Instance { get; }
        public GlowBuffer Buffer { get; } = new();

        /// <summary>Fits the capacity to <paramref name="instances"/> (allocates only when it changes; not per frame).</summary>
        public void Reserve(int instances)
        {
            if (!Buffer.Fit(instances))
                return;
            _multiMesh.InstanceCount = Buffer.Capacity;
            _shownCount = -1;
        }

        /// <summary>Hands this frame's instances to the renderer.</summary>
        public void Push()
        {
            var count = Buffer.Count;
            if (count > 0)
            {
                RenderingServer.MultimeshSetBuffer(_multiMesh.GetRid(), Buffer.Data);
                _multiMesh.CustomAabb = Buffer.Bounds(GlowReach);
            }

            if (count != _shownCount)
            {
                _multiMesh.VisibleInstanceCount = count;
                _shownCount = count;
            }
        }
    }

    private readonly Dictionary<int, Rig> _rigs = new();
    private readonly HashSet<int> _seen = [];
    private readonly List<int> _gone = [];
    private readonly Dictionary<string, Aabb> _bounds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(float Distance, Light3D Light, float Energy, bool On)> _candidates = [];
    private readonly HashSet<Light3D> _enabled = [];
    private readonly HashSet<Light3D> _keep = [];
    // Created in _Ready, which runs before the first Update (EnvironmentController's _Process) and _Process.
    private GlowBatch _flares = null!, _beams = null!;
    private float _rescan, _darkness, _on;
    private bool _glowing;
    /// <summary>Some vehicle or building has its lights switched on (looked at every rescan, also by day).</summary>
    private bool _anyOn;
    private SimulationView? _view;
    // The pools on the ground (LampLight), made for the map's size: the lamps of buildings whose lights are on automatic
    // (they follow the darkness), and those of buildings whose lights the player switched on (which light by day as well). Two maps, because the
    // darkness changes every frame and the stamping only at the rescan: the shader scales each map by its own strength and
    // keeps the brighter of the two, which is what stamping every lamp into one map would give at the vertices.
    private PoolMap? _autoPools, _onPools;
    // Whether each map holds a pool (as of the last stamping), and whether the strengths are set to something but 0.
    private bool _autoShown, _onShown, _strengthSet;
    private static readonly StringName LampLightName = WeatherGlobals.LampLight;
    private static readonly StringName LampLightOnName = WeatherGlobals.LampLightOn;
    private static readonly StringName LampLightRectName = WeatherGlobals.LampLightRect;
    private static readonly StringName LampLightStrengthName = WeatherGlobals.LampLightStrength;

    /// <summary>The world whose units are lit; a new one (the campaign's base and mission) drops every rig.</summary>
    public SimulationView? View
    {
        get => _view;
        set
        {
            if (value == _view)
                return;
            DisableAll();
            // A hidden campaign world keeps its models: the dropped rigs' light nodes would stay on them.
            foreach (var rig in _rigs.Values)
                FreeLights(rig);
            _rigs.Clear();
            _rescan = 0f;
            _view = value;
            HideLamps();
            _autoPools = _onPools = null;
        }
    }

    public RtsCamera? Camera { get; set; }

    /// <summary>Diagnosis (PerfBench --diag-no-glows): rigs are built without flares and beams.</summary>
    internal static bool DiagNoGlows { get; set; }

    /// <summary>Diagnosis (PerfBench --diag-no-light-nodes): rigs are built without real light nodes.</summary>
    internal static bool DiagNoLightNodes { get; set; }

    /// <summary>The current darkness, rigs, flares and beams, real light nodes and enabled real lights (PerfBench).</summary>
    internal string DescribeForBench()
    {
        int flares = 0, beams = 0, lights = 0;
        foreach (var rig in _rigs.Values)
        {
            flares += rig.Flares.Count;
            beams += rig.Beams.Count;
            lights += rig.Lights.Count;
        }

        var dropped = _flares.Buffer.Dropped + _beams.Buffer.Dropped;
        return string.Create(CultureInfo.InvariantCulture,
            $"darkness {_darkness:0.00}, rigs {_rigs.Count}, flares {flares} (drawn {_flares.Buffer.Count}), beams {beams} (drawn {_beams.Buffer.Count}), dropped {dropped}, light nodes {lights}, enabled {_enabled.Count} (cap {EnvironmentSettings.MaxUnitLights})");
    }

    /// <summary>Diagnosis (PerfBench --diag-hide-glows): the flares and beams are filled but not drawn.</summary>
    internal void DiagHideGlows()
    {
        _flares.Instance.Visible = false;
        _beams.Instance.Visible = false;
    }

    public override void _Ready()
    {
        // Each batch is one transparent object, sorted by its bounding box's centre (one MultiMesh cannot be sorted per
        // instance): against the alpha-blended smoke (blend_mix effects, priority 0) the whole batch would switch between drawn
        // over and under it as the camera moves. The materials keep priority 0, so every overlay at 1 and above (selection
        // rings, HUD marks on the ground) still draws over the glows, as does fog of war (98) and the weather pass (99). The
        // large sorting offset (GlowBatch) draws the batches after the alpha-blended effects at 0, whose offsets are
        // hundredths, and the rain and snow: a light behind smoke shines through it instead of the batch flipping in front
        // of and behind it. 1000 is more than any distance on screen (zoom up to 320 cells, maps up to 256 cells across).
        var flareMaterial = WeatherShaders.Material(WeatherShaders.Flare);
        var beamMaterial = WeatherShaders.Material(WeatherShaders.Beam);
        _flares = new GlowBatch(this, "Flares", new QuadMesh { Size = Vector2.One }, flareMaterial);
        _beams = new GlowBatch(this, "Beams", CreateCone(), beamMaterial);
        // The flares and beams are filled after every other node's process, so the models stand where this frame shows them
        // (the views are presented by SimulationView, the campaign transporter turns its view afterwards).
        ProcessPriority = int.MaxValue;
    }

    /// <summary>
    /// Fades all lights to <paramref name="darkness"/> (0 = off; 1 = full: night with its dawn and dusk fade, or the gloom
    /// of heavy weather at the camera, which lights the automatic lights by day too). <paramref name="exposure"/> is the
    /// camera's exposure this frame, which the pools on the ground are divided by, so their own light, before the tone
    /// curve, does not grow with the night's brighter exposure. (The original adds a pool to the ground's light and clamps
    /// the sum at 1, 0x5BC310; the port adds it to the lit ground, which the tone curve may take above that.)
    /// </summary>
    public void Update(float darkness, float exposure, double delta)
    {
        var enabled = EnvironmentSettings.UnitLights && View?.World != null;
        if (!enabled)
            darkness = 0f;
        _darkness = darkness;
        // Vehicles and buildings with their lights switched on (their own button or their platoon's) are lit by day as well.
        var on = _on = enabled ? PlatoonInfo.LightStrength(PlatoonLights.On, darkness) : 0f;
        _rescan -= (float)delta;
        var rescan = _rescan <= 0f;
        if (rescan)
        {
            _rescan = RescanSeconds;
            _anyOn = enabled && AnyLightsOn(View!.World);
        }

        if (darkness <= 0.001f && !_anyOn)
        {
            if (_enabled.Count > 0 || _glowing)
                DisableAll();
            HideLamps();
            return;
        }

        // Glowing resumes after a day: the Live flags are worked out at once instead of being last night's.
        var resume = !_glowing;
        _glowing = true;
        if (rescan || resume)
        {
            if (resume)
                _rescan = RescanSeconds;
            SyncRigs();
            ChooseLights();
            StampLamps();
        }

        foreach (var (_, light, energy, lit) in _candidates)
        {
            if (_enabled.Contains(light) && IsInstanceValid(light))
                light.LightEnergy = energy * (lit ? on : darkness);
        }

        // Every frame, so the pools fade with the darkness as the flares do (the stamped maps change only at the rescan):
        // those of automatic lights with the darkness, those of lights switched on with theirs, which holds by day.
        if (_autoShown || _onShown)
        {
            var scale = 1f / Mathf.Max(exposure, 0.05f);
            RenderingServer.GlobalShaderParameterSet(LampLightStrengthName,
                new Vector2(_autoShown ? darkness * scale : 0f, _onShown ? on * scale : 0f));
            _strengthSet = true;
        }
    }

    public override void _ExitTree() => HideLamps();

    /// <summary>
    /// Stamps the pools of every lit building (<see cref="Rig.Live"/>: in sight, not a remembered ghost) into the map of
    /// its kind (lights switched on, or automatic, which follow the darkness; a building whose lights are off is not live) at their
    /// terrain points and hands the textures to the terrain shader. Runs with the rescan, so a building that comes into
    /// sight or goes lights its ground at the next rescan (every quarter of a second) once it has a rig; a new building
    /// waits for its rig, of which a rescan builds at most <see cref="BuildsPerScan"/>.
    /// </summary>
    private void StampLamps()
    {
        if (View is not { World: { } world } view)
            return;
        if (_autoPools is not { } auto || _onPools is not { } lit || auto.Light.Width != world.Nav.Width + 1 ||
            auto.Light.Height != world.Nav.Height + 1)
        {
            auto = _autoPools = new PoolMap(world.Nav.Width, world.Nav.Height);
            lit = _onPools = new PoolMap(world.Nav.Width, world.Nav.Height);
            RenderingServer.GlobalShaderParameterSet(LampLightName, auto.Texture);
            RenderingServer.GlobalShaderParameterSet(LampLightOnName, lit.Texture);
            RenderingServer.GlobalShaderParameterSet(LampLightRectName, auto.Light.Rect);
        }

        auto.Light.Clear();
        lit.Light.Clear();
        var space = view.GlobalTransform;
        foreach (var rig in _rigs.Values)
        {
            if (!rig.Live || rig.Pools.Count == 0)
                continue;
            // A view never placed yet (UnitView.Placed) stands at the origin: its pool is stamped once it is presented
            // (rescanning every frame until then, e.g. while a save loads), not a rescan later.
            if (!rig.View.Placed)
            {
                _rescan = 0f;
                continue;
            }

            var map = (rig.On ? lit : auto).Light;
            var model = space * rig.View.ModelTransform;
            foreach (var (point, color, amplitude) in rig.Pools)
            {
                var at = model * point;
                map.Stamp(at.X, at.Z, color, amplitude);
            }
        }

        _autoShown = auto.Upload();
        _onShown = lit.Upload();
        if (!_autoShown && !_onShown)
            HideLamps();
    }

    /// <summary>The terrain shows no pools (no darkness and no lights switched on, another world, no lit building, or the node leaves).</summary>
    private void HideLamps()
    {
        _autoShown = _onShown = false;
        if (!_strengthSet)
            return;
        RenderingServer.GlobalShaderParameterSet(LampLightStrengthName, Vector2.Zero);
        _strengthSet = false;
    }

    /// <summary>One map of pools on the ground with its image and texture.</summary>
    private sealed class PoolMap
    {
        public readonly LampLight Light;
        private readonly Image _image;
        public readonly ImageTexture Texture;

        public PoolMap(int cellsX, int cellsY)
        {
            Light = new LampLight(cellsX, cellsY);
            _image = Image.CreateFromData(Light.Width, Light.Height, false, Image.Format.Rgba8, Light.Texels);
            Texture = ImageTexture.CreateFromImage(_image);
        }

        /// <summary>Hands the stamped pools to the texture; false (and nothing sent) when the map holds none.</summary>
        public bool Upload()
        {
            if (Light.Empty)
                return false;
            _image.SetData(Light.Width, Light.Height, false, Image.Format.Rgba8, Light.Texels);
            Texture.Update(_image);
            return true;
        }
    }

    /// <summary>
    /// Fills the flares and beams of the live rigs whose views were presented and on screen this frame, from where their
    /// models stand (<see cref="UnitView.ModelTransform"/>), and hands them to the renderer. Allocates nothing.
    /// </summary>
    public override void _Process(double delta)
    {
        var timed = TimeFill;
        var start = timed ? Stopwatch.GetTimestamp() : 0;
        _flares.Buffer.Clear();
        _beams.Buffer.Clear();
        if (_glowing && _view is { } view && view.IsVisibleInTree())
            Fill(view.PresentFrame, GlobalTransform.AffineInverse() * view.GlobalTransform);

        if (!timed)
        {
            _flares.Push();
            _beams.Push();
            return;
        }

        var filled = Stopwatch.GetTimestamp();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        _flares.Push();
        _beams.Push();
        _pushAllocated += GC.GetAllocatedBytesForCurrentThread() - allocated;
        _fillTicks += filled - start;
        _pushTicks += Stopwatch.GetTimestamp() - filled;
        _timedFrames++;
    }

    /// <summary>
    /// The instances of one frame. The products are worked out on the components (<see cref="TransformMath"/>,
    /// <see cref="GlowBuffer.Add(in Transform3D, in Transform3D, Color, float)"/>): with Godot's operators the same loop
    /// took about 1 ms per frame for 380 units at whole-map zoom, against 0.10 ms (issue #22).
    /// </summary>
    private void Fill(int frame, in Transform3D space)
    {
        // Beams only read in real darkness; in daytime gloom they would look like solid wedges.
        float flare = _darkness, beam = _darkness * _darkness * _darkness, onBeam = _on * _on * _on;
        var flares = _flares.Buffer;
        var beams = _beams.Buffer;
        var identity = space.IsEqualApprox(Transform3D.Identity);
        foreach (var rig in _rigs.Values)
        {
            // OnScreen is tested on the simulation position; a view moved after Present (the campaign transporter, a tunnel lift)
            // can be drawn on screen while that position is not, and its glows were children of the model before.
            if (!rig.Live || rig.Flares.Count + rig.Beams.Count == 0 || !rig.View.PresentedIn(frame) ||
                !(rig.View.OnScreen || rig.View.MovedAfterPresent))
                continue;
            var model = identity ? rig.View.ModelTransform : TransformMath.Multiply(space, rig.View.ModelTransform);
            // A cloaked unit's flares and beams are dimmed with its geometry (StealthPresenter).
            var visible = 1f - rig.View.CloakTransparency;
            var flareStrength = (rig.On ? _on : flare) * visible;
            var beamStrength = (rig.On ? onBeam : beam) * visible;
            foreach (ref readonly var glow in CollectionsMarshal.AsSpan(rig.Flares))
                flares.Add(model, glow.Local, glow.Color, flareStrength);
            foreach (ref readonly var glow in CollectionsMarshal.AsSpan(rig.Beams))
                beams.Add(model, glow.Local, glow.Color, beamStrength);
        }
    }

    /// <summary>Times the filling and handing over of the batches (PerfBench's LIGHTS line); off in the game.</summary>
    internal static bool TimeFill { get; set; }

    // Time spent filling the batches and handing them over (PerfBench's LIGHTS line).
    private long _fillTicks, _pushTicks;
    /// <summary>Managed bytes the two Push calls allocated since the last <see cref="TakeFillTimes"/> (the native copy into the buffer should add none).</summary>
    private long _pushAllocated;
    private int _timedFrames;

    /// <summary>Average milliseconds per frame for filling and for handing the batches over since the last call (PerfBench).</summary>
    internal string TakeFillTimes()
    {
        var frames = Math.Max(_timedFrames, 1);
        var text = string.Create(CultureInfo.InvariantCulture,
            $"fill {Stopwatch.GetElapsedTime(0, _fillTicks).TotalMilliseconds / frames:0.000} ms, push {Stopwatch.GetElapsedTime(0, _pushTicks).TotalMilliseconds / frames:0.000} ms per frame, push allocates {(double)_pushAllocated / frames:0} B per frame");
        _fillTicks = _pushTicks = 0;
        _pushAllocated = 0;
        _timedFrames = 0;
        return text;
    }

    /// <summary>Whether a vehicle has its lights switched on (its own button, or its platoon's, which sets the members').</summary>
    private static bool AnyLightsOn(Simulation.SimWorld world)
    {
        var units = world.Units;
        for (var i = 0; i < units.Count; i++)
        {
            if (units[i].Behaviour.Lights == PlatoonLights.On)
                return true;
        }

        return false;
    }

    /// <summary>Daylight: switches off the real lights; the flares and beams are no longer filled.</summary>
    private void DisableAll()
    {
        foreach (var light in _enabled)
        {
            if (IsInstanceValid(light))
                light.Visible = false;
        }

        _enabled.Clear();
        _candidates.Clear();
        _glowing = false;
    }

    /// <summary>Frees the real light nodes of a dropped rig (the models outlive it, e.g. in a hidden campaign world).</summary>
    private static void FreeLights(Rig rig)
    {
        foreach (var (light, _) in rig.Lights)
        {
            if (IsInstanceValid(light))
                light.QueueFree();
        }
    }

    /// <summary>
    /// Creates rigs for new or rebuilt unit views (a limited number per scan, so nightfall over a big base does not
    /// stall one frame), drops those of removed units and makes room for every flare and beam in the batches.
    /// </summary>
    private void SyncRigs()
    {
        _seen.Clear();
        var budget = BuildsPerScan;
        foreach (var view in View!.Views)
        {
            var unit = view.Unit;
            _seen.Add(unit.Id);
            _rigs.TryGetValue(unit.Id, out var old);
            if (old != null && old.View == view && IsInstanceValid(view) || budget <= 0)
                continue;
            if (unit.UnderConstruction || view.Model == null || view.Model.HasMeta(SimulationView.ConstructionSiteMeta))
            {
                if (old != null)
                    FreeLights(old);
                _rigs.Remove(unit.Id);
                continue;
            }

            if (old != null)
                FreeLights(old);
            _rigs[unit.Id] = Build(view, unit, view.Model);
            budget--;
        }

        _gone.Clear();
        int flares = 0, beams = 0;
        foreach (var (id, rig) in _rigs)
        {
            if (!_seen.Contains(id))
            {
                _gone.Add(id);
                continue;
            }

            flares += rig.Flares.Count;
            beams += rig.Beams.Count;
        }

        foreach (var id in _gone)
        {
            FreeLights(_rigs[id]);
            _rigs.Remove(id);
        }

        _flares.Reserve(flares);
        _beams.Reserve(beams);
    }

    /// <summary>
    /// Decides which rigs are lit (fog of war, platoon lights) and enables the real lights nearest to the camera focus,
    /// up to the cap; the rest only keep their flares.
    /// </summary>
    private void ChooseLights()
    {
        var focus = Camera?.GlobalPosition ?? Vector3.Zero;
        var cameraDistance = Camera?.Camera is { } camera ? camera.GlobalPosition.DistanceTo(focus) : 40f;
        var radius = Mathf.Clamp(cameraDistance * 1.4f, 30f, 140f);
        _candidates.Clear();
        var fog = View!.Fog;
        foreach (var rig in _rigs.Values)
        {
            if (!IsInstanceValid(rig.View))
            {
                rig.Live = false;
                continue;
            }

            // Remembered buildings in the fog keep their last look, but not their (live) lights.
            // The vehicle's lights button (a platoon's sets its members'): automatic follows the darkness, on keeps the
            // lights lit by day, off shows none.
            var lights = rig.View.Unit.Behaviour.Lights;
            rig.Live = rig.View.IsVisibleInTree() &&
                       (fog == null || (!rig.View.Ghost && (fog.IsFriendly(rig.View.Unit) || fog.Reveals(rig.View.Unit)))) &&
                       PlatoonInfo.LightStrength(lights, _darkness) > 0.001f;
            rig.On = lights == PlatoonLights.On;
            if (!rig.Live)
                continue;
            foreach (var (light, energy) in rig.Lights)
            {
                var distance = light.GlobalPosition.DistanceTo(focus);
                if (distance < radius)
                    _candidates.Add((distance, light, energy, rig.On));
            }
        }

        _candidates.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        if (_candidates.Count > EnvironmentSettings.MaxUnitLights)
            _candidates.RemoveRange(EnvironmentSettings.MaxUnitLights, _candidates.Count - EnvironmentSettings.MaxUnitLights);

        _keep.Clear();
        foreach (var candidate in _candidates)
            _keep.Add(candidate.Light);
        foreach (var light in _enabled)
        {
            if (!_keep.Contains(light) && IsInstanceValid(light))
                light.Visible = false;
        }

        _enabled.Clear();
        foreach (var light in _keep)
        {
            light.Visible = true;
            _enabled.Add(light);
        }
    }

    private Rig Build(UnitView view, Unit unit, Node3D model)
    {
        var rig = new Rig { View = view };
        var chassis = unit.TypeId.Split('#')[0].Trim();
        var mesh = GameAssets.Rules.Find(chassis)?.Mesh ?? chassis;
        var records = GameAssets.GetMeshInfo($"meshes\\{mesh}.msh")?.Lights ?? [];
        if (unit.IsStructure)
        {
            if (unit.Layer == Simulation.SimWorld.UndergroundLayer)
                BuildUndergroundBuilding(rig, model, records, mesh);
            else
                BuildBuilding(rig, model, records, mesh);
        }
        else
            BuildVehicle(rig, model, records, mesh, unit.IsAircraft);
        return rig;
    }

    private void BuildVehicle(Rig rig, Node3D model, MeshLight[] records, string mesh, bool airborne)
    {
        // Headlights: the spot records that look forward (or down, for aircraft searchlights).
        var heads = records.Where(l => l.Spot && (airborne || l.Direction.X > 0.35f)).ToList();
        if (heads.Count == 0)
        {
            var box = Bounds(model, mesh);
            if (box.Size.X <= 0.05f)
                return;
            var front = box.End.X - 0.02f;
            var y = box.Position.Y + box.Size.Y * 0.35f;
            var half = Mathf.Max(box.Size.Z * 0.28f, 0.08f);
            var forward = new Vector3(1, -0.45f, 0).Normalized();
            heads.Add(new MeshLight(true, new Vector3(front, y, -half), new Color(1f, 0.95f, 0.85f), forward, 0.5f, 0.39f, 1f));
            heads.Add(new MeshLight(true, new Vector3(front, y, half), new Color(1f, 0.95f, 0.85f), forward, 0.5f, 0.39f, 1f));
        }

        foreach (var head in heads)
        {
            if (DiagNoGlows)
                break;
            AddFlare(rig, head.Position, Warm(head.Color));
            if (!airborne)
                AddBeam(rig, head);
        }

        if (DiagNoLightNodes)
            return;

        // One shadowless spot for the pair. Headlights sit a hand's breadth above the ground, which would only graze
        // flat terrain (and light far slopes instead), so the light is raised above the unit and aimed at a point a few
        // cells ahead: a pool in front of the unit, like the original's terrain-light stamp at the beam's target.
        var source = heads.Aggregate(Vector3.Zero, (sum, l) => sum + l.Position) / heads.Count;
        var color = Warm(heads.Aggregate(Colors.Black, (sum, l) => sum + l.Color) / heads.Count);
        var heading = heads.Aggregate(Vector3.Zero, (sum, l) => sum + new Vector3(l.Direction.X, 0, l.Direction.Z)).Normalized();
        if (!heading.IsFinite() || heading.LengthSquared() < 0.5f)
            heading = Vector3.Right;
        var origin = airborne ? source : new Vector3(source.X, Mathf.Max(source.Y, 0f) + HeadlightLift, source.Z) - heading * 0.2f;
        var aim = airborne
            ? (heading * 0.6f + Vector3.Down).Normalized() // searchlight under the aircraft
            : (new Vector3(source.X, 0, source.Z) + heading * HeadlightReach - origin).Normalized();
        var spot = new SpotLight3D
        {
            Name = "Headlight",
            Transform = new Transform3D(Basis.LookingAt(aim, Mathf.Abs(aim.Y) > 0.95f ? Vector3.Right : Vector3.Up), origin),
            LightColor = color,
            SpotRange = airborne ? HeadlightRange * 1.6f : HeadlightRange,
            SpotAngle = 28f,
            SpotAngleAttenuation = 0.7f,
            SpotAttenuation = 1.2f,
            LightSpecular = 0.25f,
            ShadowEnabled = false,
            DistanceFadeEnabled = true,
            DistanceFadeBegin = 90f,
            DistanceFadeLength = 30f,
            Visible = false,
        };
        model.AddChild(spot);
        rig.Lights.Add((spot, airborne ? HeadlightEnergy * 1.3f : HeadlightEnergy));
    }

    private void BuildBuilding(Rig rig, Node3D model, MeshLight[] records, string mesh)
    {
        if (records.Length == 0)
        {
            // Large buildings without lamps get one warm flare on the roof (the port's; the original shows nothing there),
            // without a pool on the ground; walls, towers and small parts stay dark.
            var box = Bounds(model, mesh);
            if (box.Size.X < 1.5f || box.Size.Z < 1.5f || DiagNoGlows)
                return;
            AddFlare(rig, box.GetCenter() with { Y = box.End.Y + 0.05f }, new Color(1f, 0.8f, 0.55f));
            return;
        }

        // Every lamp record the original reads (four spots and four omnis at most): a flare on the lamp and its pool on
        // the ground, at the spot's target point or under the omni, with the record's own colour and amplitude.
        foreach (var lamp in records)
        {
            if (!DiagNoGlows)
                AddFlare(rig, lamp.Position, lamp.Color);
            rig.Pools.Add((lamp.Target, lamp.Color, lamp.Amplitude * (lamp.Spot ? LampLight.SpotMul : LampLight.OmniMul)));
        }
    }

    /// <summary>
    /// A building in the tunnels: the terrain, which draws the pools on the ground, is not shown there, so each lamp keeps the
    /// port's own light, an <see cref="OmniLight3D"/> where it points. (The original lights tunnels with its stamp too, on a
    /// 5-by-5 kernel and half the target distance, 0x606180; not done, see rendering.md.)
    /// </summary>
    private void BuildUndergroundBuilding(Rig rig, Node3D model, MeshLight[] records, string mesh)
    {
        var lamps = records.ToList();
        if (lamps.Count == 0)
        {
            // Large buildings without lamps get one warm light on the roof; walls, towers and small parts stay dark.
            var box = Bounds(model, mesh);
            if (box.Size.X < 1.5f || box.Size.Z < 1.5f)
                return;
            var top = box.GetCenter() with { Y = box.End.Y + 0.05f };
            lamps.Add(new MeshLight(false, top, new Color(1f, 0.8f, 0.55f), Vector3.Down, 0f, 0f, 1f));
        }

        foreach (var lamp in lamps.Take(3))
        {
            if (!DiagNoGlows)
                AddFlare(rig, lamp.Position, lamp.Color);
            if (DiagNoLightNodes)
                continue;
            // The lit pool: at the spot's target point (or under the omni), one cell above the ground like the original's kernel.
            var target = lamp.Target;
            var pool = new OmniLight3D
            {
                Name = "Lamp",
                Position = new Vector3(target.X, Mathf.Max(lamp.Spot ? 0.9f : lamp.Position.Y, 0.9f), target.Z),
                LightColor = lamp.Color.Lerp(new Color(1f, 0.85f, 0.65f), 0.25f),
                OmniRange = LampRange * Mathf.Clamp(lamp.Amplitude, 0.5f, 1.5f),
                OmniAttenuation = 1.2f,
                LightSpecular = 0.2f,
                ShadowEnabled = false,
                DistanceFadeEnabled = true,
                DistanceFadeBegin = 100f,
                DistanceFadeLength = 30f,
                Visible = false,
            };
            model.AddChild(pool);
            rig.Lights.Add((pool, LampEnergy * Mathf.Clamp(lamp.Amplitude, 0.3f, 1.5f)));
        }
    }

    /// <summary>
    /// A flare at <paramref name="position"/> in the model's space. Its size is the shader's, from the distance to the
    /// camera; the shader ignores the instance's basis, so it is the identity.
    /// </summary>
    private static void AddFlare(Rig rig, Vector3 position, Color color) =>
        rig.Flares.Add(new Glow(new Transform3D(Basis.Identity, position), Linear(color)));

    private static void AddBeam(Rig rig, MeshLight head)
    {
        var length = Mathf.Clamp(head.Length * 4f, 1.4f, 2.6f);
        var radius = length * Mathf.Clamp(head.ConeTangent * 0.8f, 0.15f, 0.35f);
        var direction = (new Vector3(head.Direction.X, 0, head.Direction.Z).Normalized() + new Vector3(0, -0.12f, 0)).Normalized();
        if (!direction.IsFinite())
            return;
        var local = new Transform3D(Basis.LookingAt(direction, Vector3.Up) * Basis.FromScale(new Vector3(radius, radius, length)), head.Position);
        rig.Beams.Add(new Glow(local, Linear(Warm(head.Color))));
    }

    /// <summary>
    /// The colour as the shaders work with it: the flare and beam colours were <c>source_color</c> instance uniforms,
    /// which Godot turns from sRGB into linear; the instances' custom data is passed as it is.
    /// </summary>
    private static Color Linear(Color color) => color.SrgbToLinear() with { A = 1f };

    /// <summary>The records' neutral grey-white lights read better as warm halogen.</summary>
    private static Color Warm(Color color) =>
        color.S < 0.15f ? new Color(1f, 0.93f, 0.8f) : color.Lerp(Colors.White, 0.2f);

    /// <summary>Model-space bounds of a mesh's visible geometry (cached per mesh).</summary>
    private Aabb Bounds(Node3D model, string mesh)
    {
        if (_bounds.TryGetValue(mesh, out var cached))
            return cached;
        var box = new Aabb();
        var first = true;
        foreach (var node in model.FindChildren("*", nameof(MeshInstance3D), recursive: true, owned: false))
        {
            if (node is not MeshInstance3D { Mesh: not null } instance)
                continue;
            var local = RelativeTransform(model, instance) * instance.GetAabb();
            box = first ? local : box.Merge(local);
            first = false;
        }

        _bounds[mesh] = box;
        return box;
    }

    private static Transform3D RelativeTransform(Node3D root, Node3D node)
    {
        var transform = Transform3D.Identity;
        for (Node? n = node; n != null && n != root; n = n.GetParent())
        {
            if (n is Node3D spatial)
                transform = spatial.Transform * transform;
        }

        return transform;
    }

    /// <summary>A unit cone along -Z (apex at the origin, radius 1 at z = -1), open at the base.</summary>
    private static ArrayMesh CreateCone()
    {
        const int segments = 16;
        var surface = new SurfaceTool();
        surface.Begin(Mesh.PrimitiveType.Triangles);
        for (var i = 0; i < segments; i++)
        {
            float a0 = Mathf.Tau * i / segments, a1 = Mathf.Tau * (i + 1) / segments;
            var b0 = new Vector3(Mathf.Cos(a0), Mathf.Sin(a0), -1);
            var b1 = new Vector3(Mathf.Cos(a1), Mathf.Sin(a1), -1);
            foreach (var (p, n) in new[] { (Vector3.Zero, (b0 + b1) * 0.5f), (b0, b0), (b1, b1) })
            {
                surface.SetNormal(new Vector3(n.X, n.Y, 0.5f).Normalized());
                surface.AddVertex(p);
            }
        }

        return surface.Commit();
    }
}
