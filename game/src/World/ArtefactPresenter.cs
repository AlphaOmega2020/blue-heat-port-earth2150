using Earth2150.Core;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Vision;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Shows the artefacts of the simulation (<see cref="SimWorld.Artefacts"/>: those the level places, NEAAMMO, NEAMAXHP
/// and the others, and those a script creates, NEASPECIAL1, the flags of Capture the Flag) with their original mesh from
/// the rules (<c>NEAAMMO</c>, <c>NEALOC</c>, <c>NEAALIEN1</c>, ...) and its own mesh animation, with a glow, on their
/// layer; mission artefacts also turn and bob over their cell. When one leaves the world (picked up) its model rises,
/// grows and is gone after half a second; a respawned one appears
/// again. Fogged artefacts appear once their cell was seen; one a script gave a player is always seen by that player.
/// In a replay both go by the player watched: what every player has seen is kept, tick by tick, and the artefacts follow a change
/// of the player at once; with the whole map shown (<see cref="FogOfWar.WholeMap"/>) all are there. Presentation only: nothing here
/// touches the simulation.
/// </summary>
public partial class ArtefactPresenter : Node3D
{
    private sealed class Entry
    {
        public required Artefact Artefact;
        public required Node3D Root;
        public required Node3D Model;
        public float Taken = -1f;
    }

    private readonly Dictionary<int, Entry> _entries = [];
    private readonly List<Entry> _leaving = [];
    /// <summary>
    /// By artefact: the players (bit per slot) who have had its cell in sight since it was there, or were shown it with the fog off. Apart from
    /// the models, which only the frames make and free: it is kept on the ticks, also of a world not shown.
    /// </summary>
    private readonly Dictionary<int, int> _seenBy = [];
    private float _time;

    public SimulationView View { get; set; } = null!;

    /// <summary>Artefacts currently shown (for tests and captures).</summary>
    public int Count => _entries.Count;

    /// <summary>Whether an artefact is on screen now (for QaDriver's checks).</summary>
    internal bool IsShown(int artefactId) => _entries.TryGetValue(artefactId, out var e) && e.Root.Visible;

    /// <summary>Artefacts taken whose model rises on screen (for QaDriver's checks).</summary>
    internal int Rising => _leaving.Count(e => e.Root.Visible && e.Root.Scale.X > 1f);

    private void Sync()
    {
        var world = View.World;
        var artefacts = world.Artefacts;
        for (var i = 0; i < artefacts.Count; i++) // no enumerator: runs every frame
        {
            if (!_entries.ContainsKey(artefacts[i].Id))
                _entries[artefacts[i].Id] = Add(artefacts[i]);
        }

        if (_entries.Count != artefacts.Count)
            RemoveTaken(world);
        if (_seenBy.Count <= artefacts.Count)
            return;
        foreach (var id in _seenBy.Keys) // removing while it runs is allowed
        {
            if (!_entries.ContainsKey(id))
                _seenBy.Remove(id);
        }
    }

    /// <summary>Apart from <see cref="Sync"/>, which runs every frame: the search's closure is only made when an artefact is gone.</summary>
    private void RemoveTaken(SimWorld world)
    {
        foreach (var (id, entry) in _entries.Where(e => world.FindArtefact(e.Key) == null).ToList())
        {
            _entries.Remove(id);
            entry.Taken = 0f; // the rise is shown to everyone
            _leaving.Add(entry);
            GD.Print($"Artefact {entry.Artefact.Type} #{entry.Artefact.Number} taken at ({entry.Artefact.X}, {entry.Artefact.Y}).");
        }
    }

    private Entry Add(Artefact artefact)
    {
        var root = new Node3D { Name = $"Artefact_{artefact.Id}_{artefact.Type}" };
        var model = InstantiateModel(artefact.Type);
        root.AddChild(model);
        View.Animator?.Register(model); // the original advances the mesh's frames every tick (0x416590)
        var light = new OmniLight3D
        {
            LightColor = new Color(0.55f, 0.85f, 1f), LightEnergy = 1.6f, OmniRange = 3.5f, ShadowEnabled = false,
            Position = new Vector3(0, 1.0f, 0),
        };
        root.AddChild(light);
        AddChild(root);
        if (artefact.Layer == SimWorld.UndergroundLayer)
            LayerView.SetRenderLayer(root, underground: true);
        root.Position = View.ToWorld(FixVec2.CellCenter(artefact.X, artefact.Y), artefact.Layer, 0.15f);
        root.Visible = false;
        return new Entry { Artefact = artefact, Root = root, Model = model };
    }

    private static Node3D InstantiateModel(string type)
    {
        var mesh = GameAssets.Rules?.Find(type)?.Mesh;
        if (mesh is { Length: > 0 } && GameAssets.InstantiateMesh($"meshes\\{mesh}.msh") is { } model)
            return model;
        // No mesh: a glowing crystal stand-in.
        var material = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.4f, 0.8f, 1f), EmissionEnabled = true, Emission = new Color(0.3f, 0.7f, 1f), EmissionEnergyMultiplier = 2f,
        };
        return new MeshInstance3D { Mesh = new PrismMesh { Size = new Vector3(0.5f, 0.8f, 0.5f) }, MaterialOverride = material, Position = new Vector3(0, 0.4f, 0) };
    }

    public override void _Ready()
    {
        ProcessPriority = MeshAnimation.AfterWorldPriority; // reads MeshAnimation.WorldDelta
        View.Stepped += OnStepped;
    }

    public override void _ExitTree() => View.Stepped -= OnStepped;

    /// <summary>
    /// Keeps who has an artefact in sight on every tick, not only on every frame: a frame takes several ticks at a replay's higher speeds,
    /// and a campaign's home base that is not shown has no frames at all. At the end of the tick, after the mission script, which may have placed
    /// an artefact. Not while a save is fast-forwarded (a replay never is).
    /// </summary>
    private void OnStepped(bool headless)
    {
        if (headless)
            return;
        var artefacts = View.World.Artefacts;
        for (var i = 0; i < artefacts.Count; i++) // no enumerator: runs every tick
            NoteSight(artefacts[i]);
    }

    private void NoteSight(Artefact a) =>
        _seenBy[a.Id] = _seenBy.GetValueOrDefault(a.Id) | View.World.VisionFor(a.Layer).VisibleMask(a.X, a.Y);

    public override void _Process(double delta)
    {
        Sync();
        _time += (float)MeshAnimation.WorldDelta(delta); // the turn and the bob stand still with the world, as the mesh's frames do
        foreach (var e in _entries.Values)
        {
            NoteSight(e.Artefact); // before the first tick too
            // Shown to a player with the fog off (the option), it stays known to them when the fog comes back.
            if (!FogOfWar.Enabled && View.Fog?.Watched is { } player && VisionGrid.IsPlayer(player))
                _seenBy[e.Artefact.Id] |= 1 << player;
            Animate(e);
        }

        for (var i = 0; i < _leaving.Count; i++)
        {
            var e = _leaving[i];
            Animate(e);
            // Pickup: rise and grow over half a second, then the model is freed, in real time: the rise adds up per frame, so a pause must not hold it.
            e.Taken += (float)delta;
            var t = Mathf.Clamp(e.Taken / 0.5f, 0f, 1f);
            e.Root.Scale = Vector3.One * (1f + t * 0.8f);
            e.Model.Position += new Vector3(0, t * 1.5f, 0);
            if (t < 1f)
                continue;
            e.Root.QueueFree();
            _leaving.RemoveAt(i--);
        }
    }

    /// <summary>Whether the player watched knows of the artefact (everybody's are known with the whole map shown and without a fog).</summary>
    private bool IsKnown(Entry e) =>
        View.Fog?.Watched is not { } player || !FogOfWar.Enabled || (e.Artefact.Player >= 0 && e.Artefact.Player == player) ||
        (VisionGrid.IsPlayer(player) && (_seenBy.GetValueOrDefault(e.Artefact.Id) & (1 << player)) != 0);

    private void Animate(Entry e)
    {
        var a = e.Artefact;
        e.Root.Visible = (e.Taken >= 0f || IsKnown(e)) && LayerView.Shows(a.Layer);
        // Bonus artefacts stand still with their own mesh animation; mission artefacts turn and bob to stand out.
        if ((a.Stats.Effects & ArtefactEffects.Special) == 0)
            return;
        var phase = a.Id * 1.7f + a.X * 0.13f;
        e.Model.Rotation = new Vector3(0, _time * 0.8f + phase, 0);
        e.Model.Position = new Vector3(0, 0.12f + 0.12f * Mathf.Sin(_time * 2f + phase), 0);
    }
}
