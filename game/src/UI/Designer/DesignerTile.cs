using Godot;

namespace Earth2150.UI.Designer;

/// <summary>Production-tray tile that opens the Konstruktionszentrum: a blueprint sheet with a tank outline as its icon.</summary>
public partial class DesignerTile : HudTile
{
    public override void _Draw()
    {
        base._Draw();

        // Same icon area as HudTile: above the one- or two-line caption.
        var pad = HudStyle.Pxf(3);
        var lineHeight = HudStyle.Pxf(15);
        var captionHeight = Caption.Length > 0 ? SubCaption.Length > 0 ? lineHeight * 2 - HudStyle.Pxf(2) : lineHeight : 0;
        var icon = new Rect2(pad, pad, Size.X - pad * 2, Size.Y - pad * 2 - captionHeight);
        var side = Mathf.Min(icon.Size.X, icon.Size.Y) * 0.62f;
        var r = new Rect2(icon.GetCenter() - new Vector2(side, side) / 2, new Vector2(side, side));
        Vector2 P(float x, float y) => r.Position + new Vector2(x * r.Size.X, y * r.Size.Y);
        var line = Mathf.Max(side * 0.035f, 1f);
        var ink = Disabled ? HudStyle.TextFaint : HudStyle.Text;

        // Blueprint sheet with a faint grid.
        DrawRect(r, HudStyle.Accent with { A = 0.14f });
        for (var i = 1; i < 4; i++)
        {
            DrawLine(P(i / 4f, 0), P(i / 4f, 1), HudStyle.Accent with { A = 0.22f }, 1);
            DrawLine(P(0, i / 4f), P(1, i / 4f), HudStyle.Accent with { A = 0.22f }, 1);
        }

        DrawRect(r, HudStyle.Accent with { A = 0.85f }, false, line);

        // Tank outline: hull, turret, barrel, road wheels.
        DrawPolyline([P(0.14f, 0.62f), P(0.86f, 0.62f), P(0.78f, 0.76f), P(0.22f, 0.76f), P(0.14f, 0.62f)], ink, line * 1.4f, true);
        DrawPolyline([P(0.34f, 0.62f), P(0.38f, 0.47f), P(0.6f, 0.47f), P(0.64f, 0.62f)], ink, line * 1.4f, true);
        DrawLine(P(0.62f, 0.53f), P(0.9f, 0.49f), ink, line * 1.6f, true);
        foreach (var x in new[] { 0.3f, 0.43f, 0.57f, 0.7f })
            DrawArc(P(x, 0.76f), side * 0.045f, 0, Mathf.Tau, 12, ink, line, true);

        // "New" plus in the corner.
        var plus = HudStyle.Accent.Lightened(0.35f);
        DrawLine(P(0.14f, 0.24f), P(0.34f, 0.24f), plus, line * 2f);
        DrawLine(P(0.24f, 0.14f), P(0.24f, 0.34f), plus, line * 2f);
    }
}
