using Earth2150.Core;
using Earth2150.Mission;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Shows the artefacts a mission script places (<c>CreateArtefact</c>, e.g. <c>NEASPECIAL1</c>/<c>NEASPECIAL2</c>) with
/// their original mesh from the rules (<c>NEALOC</c>, <c>NEAALIEN1</c>, ...), turning and bobbing over their cell with a
/// glow, on their layer. The mission runtime decides the pickup (a unit of the player entering the cell) and reports
/// it as <c>ArtefactTaken</c>; the model then flashes and disappears. Fogged artefacts appear once their cell was seen.
/// Presentation only: nothing here touches the simulation.
/// </summary>
public partial class ArtefactPresenter : Node3D
{
    private sealed class Entry
    {
        public required MissionArtefact Artefact;
        public required Node3D Root;
        public required Node3D Model;
        public bool Seen;
        public float Taken = -1f;
    }

    private readonly List<Entry> _entries = [];
    private float _time;

    public SimulationView View { get; set; } = null!;

    /// <summary>Artefacts currently shown (for tests and captures).</summary>
    public int Count => _entries.Count(e => e.Taken < 0);

    public void Add(MissionArtefact artefact)
    {
        var root = new Node3D { Name = $"Artefact_{artefact.Number}_{artefact.X}_{artefact.Y}" };
        var model = InstantiateModel(artefact.Type);
        root.AddChild(model);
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
        _entries.Add(new Entry { Artefact = artefact, Root = root, Model = model });
        GD.Print($"Artefact {artefact.Type} #{artefact.Number} shown at ({artefact.X}, {artefact.Y}) layer {artefact.Layer}.");
    }

    /// <summary>The runtime reported a pickup at (x, y) of artefact <paramref name="number"/>.</summary>
    public void Take(int x, int y, int number)
    {
        var entry = _entries.FirstOrDefault(e => e.Taken < 0 && e.Artefact.X == x && e.Artefact.Y == y && e.Artefact.Number == number);
        if (entry == null)
            return;
        entry.Taken = 0f;
        entry.Seen = true;
        GD.Print($"Artefact {entry.Artefact.Type} #{number} taken at ({x}, {y}).");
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

    public override void _Process(double delta)
    {
        _time += (float)delta;
        for (var i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            var cell = FixVec2.CellCenter(e.Artefact.X, e.Artefact.Y);
            if (!e.Seen && (View.Fog == null || View.Fog.Reveals(cell, e.Artefact.Layer)))
                e.Seen = true;
            e.Root.Visible = e.Seen && LayerView.Shows(e.Artefact.Layer);
            var phase = e.Artefact.Number * 1.7f + e.Artefact.X * 0.13f;
            e.Model.Rotation = new Vector3(0, _time * 0.8f + phase, 0);
            e.Model.Position = new Vector3(0, 0.12f + 0.12f * Mathf.Sin(_time * 2f + phase), 0);
            if (e.Taken < 0)
                continue;

            // Pickup: rise, grow and fade out over half a second.
            e.Taken += (float)delta;
            var t = Mathf.Clamp(e.Taken / 0.5f, 0f, 1f);
            e.Root.Scale = Vector3.One * (1f + t * 0.8f);
            e.Model.Position += new Vector3(0, t * 1.5f, 0);
            if (t >= 1f)
            {
                e.Root.QueueFree();
                _entries.RemoveAt(i--);
            }
        }
    }
}
