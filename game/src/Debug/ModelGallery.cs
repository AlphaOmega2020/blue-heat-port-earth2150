using Earth2150.Core;
using Earth2150.Rendering;
using Godot;

namespace Earth2150.Debug;

/// <summary>Lays out every static mesh (optionally filtered by name prefix) on a grid, grouped by faction prefix.</summary>
public partial class ModelGallery : Node3D
{
    public const float Spacing = 4f;

    public string Filter { get; set; } = "";
    public PartAnimator? Animator { get; set; }

    /// <summary>Size of the laid-out area in Godot X/Z.</summary>
    public Vector2 Extent { get; private set; }

    public override void _Ready()
    {
        var files = GameAssets.RequireFiles();
        var names = files.List("meshes\\", ".msh")
            .Select(e => System.IO.Path.GetFileNameWithoutExtension(e.Name))
            .Where(n => n.StartsWith(Filter, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var groups = names.GroupBy(GroupOf).OrderBy(g => g.Key);
        var row = 0;
        var maxColumns = 0;
        foreach (var group in groups)
        {
            AddLabel(group.Key, new Vector3(-Spacing, 0.2f, row * Spacing), 96);
            var column = 0;
            foreach (var name in group.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                var model = GameAssets.InstantiateMesh($"meshes\\{name}.msh");
                if (model == null)
                    continue; // dynamic effect meshes are not shown here

                if (column == 24)
                {
                    column = 0;
                    row++;
                }

                model.Position = new Vector3(column * Spacing, 0, row * Spacing);
                AddChild(model);
                Animator?.Register(model);
                AddLabel(name, model.Position + new Vector3(0, 0.05f, 1.6f), 24);
                column++;
                maxColumns = Math.Max(maxColumns, column);
            }

            row += 2;
        }

        Extent = new Vector2(maxColumns * Spacing, row * Spacing);
        GD.Print($"Gallery: {names.Count} meshes matching '{Filter}'");
    }

    private void AddLabel(string text, Vector3 position, int fontSize)
    {
        AddChild(new Label3D
        {
            Text = text,
            Position = position,
            FontSize = fontSize,
            PixelSize = 0.004f,
            RotationDegrees = new Vector3(-90, 0, 0),
            Modulate = new Color(0.85f, 0.9f, 0.95f),
            OutlineSize = 6,
        });
    }

    /// <summary>Faction/category from the naming scheme (ED.., UCS.., LC.., others by first letters).</summary>
    private static string GroupOf(string name)
    {
        var upper = name.ToUpperInvariant();
        foreach (var prefix in new[] { "UCS", "ED", "LC" })
        {
            if (upper.StartsWith(prefix))
                return upper.Length > prefix.Length + 1 ? upper[..(prefix.Length + 2)] : upper;
        }

        return upper.Length >= 2 ? upper[..2] : upper;
    }
}
