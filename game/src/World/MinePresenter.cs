using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Shows the simulation's mines (<see cref="SimWorld.Mines"/>) with their original mesh (EDWMI) on their cell, to the
/// players who see them (<see cref="SimWorld.IsMineVisibleTo"/>: the owner and its allies, and those an enemy minelayer
/// uncovered them for, who get a red warning ring around each). In a replay that is the player watched; with the whole map shown
/// (<see cref="FogOfWar.WholeMap"/>) every side's mines are there, without rings. Presentation only: nothing here touches the simulation.
/// </summary>
public partial class MinePresenter : Node3D
{
    private sealed class Entry
    {
        public required Mine Mine;
        public required Node3D Root;
        public Node3D? Ring;
    }

    private readonly Dictionary<int, Entry> _entries = [];
    private StandardMaterial3D? _ringMaterial;
    private float _time;

    public SimulationView View { get; set; } = null!;

    /// <summary>Mines currently shown (for tests and captures).</summary>
    public int Shown => _entries.Values.Count(e => e.Root.Visible);

    /// <summary>Whether a mine is shown now, and with the red ring of an uncovered enemy mine (for QaDriver's checks).</summary>
    internal (bool Visible, bool Ringed) ShownAs(int mineId) =>
        _entries.TryGetValue(mineId, out var e) && e.Root.Visible ? (true, e.Ring?.Visible == true) : (false, false);

    public override void _Process(double delta)
    {
        var world = View.World;
        _time += (float)delta;
        foreach (var mine in world.Mines)
        {
            if (!_entries.ContainsKey(mine.Id))
                _entries[mine.Id] = Add(mine);
        }

        if (_entries.Count != world.Mines.Count)
        {
            foreach (var id in _entries.Keys.Where(id => world.Mines.All(m => m.Id != id)).ToList())
            {
                _entries[id].Root.QueueFree();
                _entries.Remove(id);
            }
        }

        var watched = View.Fog?.Watched; // null: everybody's mines
        var pulse = 0.55f + 0.45f * Mathf.Sin(_time * 5f);
        foreach (var e in _entries.Values)
        {
            var mine = e.Mine;
            var visible = (watched is not { } player || world.IsMineVisibleTo(player, mine)) && LayerView.Shows(mine.Layer);
            e.Root.Visible = visible;
            if (!visible)
                continue;
            var enemy = watched is { } viewer && !world.SharesVision(mine.Owner, viewer) && mine.Owner != viewer;
            if (e.Ring != null)
            {
                e.Ring.Visible = enemy;
                e.Ring.Scale = Vector3.One * (0.85f + 0.15f * pulse);
            }
        }
    }

    private Entry Add(Mine mine)
    {
        var root = new Node3D { Name = $"Mine_{mine.Id}" };
        var mesh = mine.Stats.Mesh is { Length: > 0 } own ? own : GameAssets.Rules?.Find(mine.Type)?.Mesh;
        if (mesh is { Length: > 0 } && GameAssets.InstantiateMesh($"meshes\\{mesh}.msh") is { } model)
        {
            Rendering.UnitComposer.ApplyPlayer(model, mine.Owner, Rendering.UnitComposer.FactionOf(mine.Type));
            root.AddChild(model);
        }
        else
        {
            // No mesh: a small dark disc.
            root.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.18f, BottomRadius = 0.2f, Height = 0.06f },
                MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.2f, 0.2f, 0.18f) },
                Position = new Vector3(0, 0.03f, 0),
            });
        }

        _ringMaterial ??= new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(1f, 0.25f, 0.2f, 0.7f), NoDepthTest = true, DisableFog = true, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
        var ring = new MeshInstance3D
        {
            Name = "Uncovered", Mesh = new TorusMesh { InnerRadius = 0.36f, OuterRadius = 0.44f, Rings = 24, RingSegments = 6 },
            MaterialOverride = _ringMaterial, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Position = new Vector3(0, 0.05f, 0),
            Visible = false,
        };
        root.AddChild(ring);
        AddChild(root);
        if (mine.Layer == SimWorld.UndergroundLayer)
            LayerView.SetRenderLayer(root, underground: true);
        root.Position = View.ToWorld(FixVec2.CellCenter(mine.X, mine.Y), mine.Layer, 0.02f);
        root.Visible = false;
        return new Entry { Mine = mine, Root = root, Ring = ring };
    }
}
