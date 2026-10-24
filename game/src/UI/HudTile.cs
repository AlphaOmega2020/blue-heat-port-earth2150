using Godot;

namespace Earth2150.UI;

/// <summary>
/// Square HUD button: a portrait or vector glyph, optional caption, cost, hotkey badge, count badge and progress
/// sweep, with a rich tooltip. Left click raises <see cref="Activated"/> (with Shift state), right click
/// <see cref="Cancelled"/>. Locked tiles stay clickable (to explain why) but are drawn desaturated.
/// <para>The tile redraws only when one of its properties changes (the HUD sets them every frame; redrawing every tile
/// every frame cost about 1 ms per frame with an army selected). Size, theme, visibility and the button's own states
/// (hover, pressed, <see cref="BaseButton.Disabled"/>) redraw it through Godot. A portrait updated in place (PortraitCache)
/// needs no redraw.</para>
/// </summary>
public partial class HudTile : Button
{
    private Texture2D? _portrait;
    private string? _glyph;
    private string _caption = "", _subCaption = "", _hotkey = "", _badge = "", _fallback = "";
    private int? _cost;
    private float _progress = -1;
    private bool _locked, _highlight, _expensive;

    public Texture2D? Portrait { get => _portrait; set => Set(ref _portrait, value); }
    /// <summary>Vector glyph name drawn when there is no portrait (see <see cref="HudIcons"/>).</summary>
    public string? Glyph { get => _glyph; set => Set(ref _glyph, value); }
    public string Caption { get => _caption; set => Set(ref _caption, value); }
    /// <summary>Second, dimmer caption line (main weapon of a design).</summary>
    public string SubCaption { get => _subCaption; set => Set(ref _subCaption, value); }
    public int? Cost { get => _cost; set => Set(ref _cost, value); }
    public string Hotkey { get => _hotkey; set => Set(ref _hotkey, value); }
    public string Badge { get => _badge; set => Set(ref _badge, value); }
    /// <summary>0..1 progress sweep over the icon; negative hides it.</summary>
    public float Progress { get => _progress; set => Set(ref _progress, value); }
    public bool Locked { get => _locked; set => Set(ref _locked, value); }
    /// <summary>Accent outline (active mode, current item).</summary>
    public bool Highlight { get => _highlight; set => Set(ref _highlight, value); }
    /// <summary>Unaffordable: the cost is drawn in red.</summary>
    public bool Expensive { get => _expensive; set => Set(ref _expensive, value); }
    /// <summary>Text drawn when the portrait is still empty (model missing).</summary>
    public string Fallback { get => _fallback; set => Set(ref _fallback, value); }

    private void Set<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        QueueRedraw();
    }
    public Func<Control>? TooltipFactory { get; set; }

    public event Action<bool>? Activated;
    public event Action? Cancelled;

    public override void _Ready()
    {
        FocusMode = FocusModeEnum.None;
        MouseFilter = MouseFilterEnum.Stop;
        Text = "";
        ClipContents = true;
        if (TooltipFactory != null && string.IsNullOrEmpty(TooltipText))
            TooltipText = " ";
        Pressed += () => Activated?.Invoke(Input.IsKeyPressed(Key.Shift));
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true })
        {
            Cancelled?.Invoke();
            AcceptEvent();
        }
    }

    public override Control? _MakeCustomTooltip(string forText) => TooltipFactory?.Invoke();

    public override void _Draw()
    {
        var size = Size;
        var pad = HudStyle.Pxf(3);
        var lineHeight = HudStyle.Pxf(15);
        var captionHeight = Caption.Length > 0 ? SubCaption.Length > 0 ? lineHeight * 2 - HudStyle.Pxf(2) : lineHeight : 0;
        var iconRect = new Rect2(pad, pad, size.X - pad * 2, size.Y - pad * 2 - captionHeight);
        var tint = Locked ? new Color(0.45f, 0.47f, 0.5f, 0.75f) : Colors.White;

        // Portrait (fit, centred) or glyph.
        var hasPortrait = false;
        if (Portrait != null && Portrait.GetWidth() > 1)
        {
            var side = Mathf.Min(iconRect.Size.X, iconRect.Size.Y);
            var square = new Rect2(iconRect.Position + (iconRect.Size - new Vector2(side, side)) / 2, new Vector2(side, side));
            DrawTextureRect(Portrait, square, false, tint);
            hasPortrait = true;
        }

        if (Glyph != null)
        {
            var side = Mathf.Min(iconRect.Size.X, iconRect.Size.Y) * 0.56f;
            var glyphRect = new Rect2(iconRect.GetCenter() - new Vector2(side, side) / 2, new Vector2(side, side));
            HudIcons.Draw(this, Glyph, glyphRect, Disabled ? HudStyle.TextFaint : Locked ? HudStyle.TextDim : HudStyle.Text);
        }
        else if (!hasPortrait && Fallback.Length > 0)
        {
            DrawCentered(Fallback, iconRect, HudStyle.Medium, HudStyle.Px(12), HudStyle.TextDim);
        }

        if (Progress >= 0)
        {
            // Dark sweep over the remaining part (clockwise reveal) plus a thin bar at the bottom.
            var bar = new Rect2(pad, iconRect.End.Y - HudStyle.Pxf(4), iconRect.Size.X, HudStyle.Pxf(4));
            DrawRect(bar, new Color(0, 0, 0, 0.6f));
            DrawRect(new Rect2(bar.Position, new Vector2(bar.Size.X * Mathf.Clamp(Progress, 0, 1), bar.Size.Y)), HudStyle.Accent);
        }

        var font = HudStyle.Medium;
        if (Caption.Length > 0)
        {
            var captionRect = new Rect2(pad, size.Y - captionHeight - pad * 0.5f, size.X - pad * 2, lineHeight);
            DrawCentered(Caption, captionRect, font, HudStyle.Px(12), Disabled ? HudStyle.TextFaint : Locked ? HudStyle.TextDim : HudStyle.Text);
            if (SubCaption.Length > 0)
            {
                var subRect = new Rect2(pad, captionRect.End.Y - HudStyle.Pxf(2), size.X - pad * 2, lineHeight);
                DrawCentered(SubCaption, subRect, HudStyle.Regular, HudStyle.Px(10.5f), Locked ? HudStyle.TextFaint : HudStyle.TextDim);
            }
        }

        if (Cost is { } cost)
        {
            var text = HudStyle.Number(cost);
            var fontSize = HudStyle.Px(12);
            var textSize = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize);
            var box = new Rect2(pad, iconRect.End.Y - textSize.Y - HudStyle.Pxf(2), textSize.X + HudStyle.Pxf(8), textSize.Y + HudStyle.Pxf(1));
            if (Progress >= 0)
                box.Position -= new Vector2(0, HudStyle.Pxf(5));
            DrawRect(box, new Color(0, 0, 0, 0.62f));
            var color = Locked ? HudStyle.TextDim : Expensive ? HudStyle.Bad : HudStyle.Credits;
            DrawString(font, new Vector2(box.Position.X + HudStyle.Pxf(4), box.Position.Y + font.GetAscent(fontSize)), text, HorizontalAlignment.Left, -1, fontSize, color);
        }

        if (Hotkey.Length > 0)
        {
            var fontSize = HudStyle.Px(11);
            var textSize = HudStyle.Bold.GetStringSize(Hotkey, HorizontalAlignment.Left, -1, fontSize);
            var box = new Rect2(pad, pad, Mathf.Max(textSize.X + HudStyle.Pxf(6), HudStyle.Pxf(15)), textSize.Y);
            DrawRect(box, new Color(0, 0, 0, 0.6f));
            DrawRect(box, HudStyle.Accent with { A = 0.65f }, false, 1);
            DrawString(HudStyle.Bold, new Vector2(box.Position.X + (box.Size.X - textSize.X) / 2, box.Position.Y + HudStyle.Bold.GetAscent(fontSize)),
                Hotkey, HorizontalAlignment.Left, -1, fontSize, HudStyle.Accent.Lightened(0.35f));
        }

        if (Badge.Length > 0)
        {
            var fontSize = HudStyle.Px(13);
            var textSize = HudStyle.Bold.GetStringSize(Badge, HorizontalAlignment.Left, -1, fontSize);
            var box = new Rect2(size.X - pad - textSize.X - HudStyle.Pxf(8), pad, textSize.X + HudStyle.Pxf(8), textSize.Y);
            DrawRect(box, HudStyle.Accent.Darkened(0.35f) with { A = 0.92f });
            DrawString(HudStyle.Bold, new Vector2(box.Position.X + HudStyle.Pxf(4), box.Position.Y + HudStyle.Bold.GetAscent(fontSize)), Badge,
                HorizontalAlignment.Left, -1, fontSize, Colors.White);
        }

        if (Locked)
        {
            var s = HudStyle.Pxf(12);
            HudIcons.Draw(this, "lock", new Rect2(size.X - pad - s - HudStyle.Pxf(2), iconRect.End.Y - s - HudStyle.Pxf(2), s, s), HudStyle.TextDim);
        }

        if (Highlight)
            DrawRect(new Rect2(Vector2.One, size - Vector2.One * 2), HudStyle.Accent, false, HudStyle.Pxf(2));
    }

    private void DrawCentered(string text, Rect2 rect, Font font, int fontSize, Color color)
    {
        var width = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize).X;
        // A long name first gets a smaller font, down to 75 % ("Land einebnen", "Breite Brücke"), then an ellipsis.
        var smallest = Mathf.Max(1, Mathf.RoundToInt(fontSize * 0.75f));
        while (width > rect.Size.X && fontSize > smallest)
        {
            fontSize--;
            width = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize).X;
        }

        if (width > rect.Size.X)
        {
            // Trim with an ellipsis so long German names never overflow the tile.
            while (text.Length > 2 && font.GetStringSize(text + "…", HorizontalAlignment.Left, -1, fontSize).X > rect.Size.X)
                text = text[..^1];
            text = text.TrimEnd() + "…";
            width = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize).X;
        }

        var y = rect.Position.Y + (rect.Size.Y + font.GetAscent(fontSize) - font.GetDescent(fontSize)) / 2;
        DrawString(font, new Vector2(rect.Position.X + (rect.Size.X - width) / 2, y), text, HorizontalAlignment.Left, -1, fontSize, color);
    }
}

/// <summary>Small vector glyphs for command buttons (crisp at any UI scale, no textures needed).</summary>
public static class HudIcons
{
    public static void Draw(CanvasItem ci, string name, Rect2 r, Color c)
    {
        var w = Mathf.Max(r.Size.X * 0.085f, 1.5f);
        var cx = r.GetCenter();
        Vector2 P(float x, float y) => r.Position + new Vector2(x * r.Size.X, y * r.Size.Y);
        switch (name)
        {
            case "stop":
                ci.DrawRect(new Rect2(P(0.18f, 0.18f), r.Size * 0.64f), c);
                break;
            case "attack":
                ci.DrawArc(cx, r.Size.X * 0.34f, 0, Mathf.Tau, 32, c, w, true);
                ci.DrawLine(P(0.5f, 0f), P(0.5f, 0.3f), c, w);
                ci.DrawLine(P(0.5f, 0.7f), P(0.5f, 1f), c, w);
                ci.DrawLine(P(0f, 0.5f), P(0.3f, 0.5f), c, w);
                ci.DrawLine(P(0.7f, 0.5f), P(1f, 0.5f), c, w);
                ci.DrawCircle(cx, w * 0.9f, c);
                break;
            case "harvest":
                // Ore crystal cluster.
                ci.DrawColoredPolygon([P(0.2f, 0.95f), P(0.12f, 0.55f), P(0.3f, 0.25f), P(0.45f, 0.6f), P(0.42f, 0.95f)], c with { A = c.A * 0.85f });
                ci.DrawColoredPolygon([P(0.45f, 0.95f), P(0.5f, 0.45f), P(0.65f, 0.05f), P(0.8f, 0.45f), P(0.78f, 0.95f)], c);
                ci.DrawColoredPolygon([P(0.8f, 0.95f), P(0.82f, 0.62f), P(0.92f, 0.45f), P(0.98f, 0.7f), P(0.95f, 0.95f)], c with { A = c.A * 0.7f });
                break;
            case "build":
                // Hammer.
                ci.DrawColoredPolygon([P(0.15f, 0.12f), P(0.72f, 0.12f), P(0.82f, 0.22f), P(0.72f, 0.38f), P(0.15f, 0.38f)], c);
                ci.DrawRect(new Rect2(P(0.4f, 0.38f), new Vector2(r.Size.X * 0.18f, r.Size.Y * 0.58f)), c);
                break;
            case "rally":
                ci.DrawLine(P(0.25f, 0.05f), P(0.25f, 1f), c, w);
                ci.DrawColoredPolygon([P(0.25f, 0.05f), P(0.9f, 0.25f), P(0.25f, 0.48f)], c);
                ci.DrawLine(P(0.08f, 0.98f), P(0.45f, 0.98f), c, w);
                break;
            case "cancel":
                ci.DrawLine(P(0.15f, 0.15f), P(0.85f, 0.85f), c, w * 1.4f);
                ci.DrawLine(P(0.85f, 0.15f), P(0.15f, 0.85f), c, w * 1.4f);
                break;
            case "back":
                ci.DrawPolyline([P(0.55f, 0.15f), P(0.2f, 0.5f), P(0.55f, 0.85f)], c, w * 1.3f, true);
                ci.DrawLine(P(0.22f, 0.5f), P(0.9f, 0.5f), c, w * 1.3f);
                break;
            case "research":
                // Flask.
                ci.DrawPolyline([P(0.38f, 0.05f), P(0.38f, 0.38f), P(0.1f, 0.92f), P(0.9f, 0.92f), P(0.62f, 0.38f), P(0.62f, 0.05f)], c, w, true);
                ci.DrawLine(P(0.3f, 0.05f), P(0.7f, 0.05f), c, w);
                ci.DrawColoredPolygon([P(0.22f, 0.7f), P(0.78f, 0.7f), P(0.88f, 0.9f), P(0.12f, 0.9f)], c);
                break;
            case "lock":
                ci.DrawArc(P(0.5f, 0.42f), r.Size.X * 0.22f, Mathf.Pi, Mathf.Tau, 12, c, w, true);
                ci.DrawRect(new Rect2(P(0.18f, 0.42f), new Vector2(r.Size.X * 0.64f, r.Size.Y * 0.5f)), c);
                break;
            case "wall":
                // Two courses of bricks.
                foreach (var (x, y, width) in new[] { (0.05f, 0.52f, 0.42f), (0.53f, 0.52f, 0.42f), (0.05f, 0.2f, 0.2f), (0.31f, 0.2f, 0.42f), (0.79f, 0.2f, 0.16f), (0.05f, 0.84f, 0.9f) })
                    ci.DrawRect(new Rect2(P(x, y - 0.13f), new Vector2(r.Size.X * width, r.Size.Y * (y > 0.8f ? 0.1f : 0.26f))), c);
                break;
            case "terraform":
                // A levelled mound and a spade.
                ci.DrawColoredPolygon([P(0.02f, 0.96f), P(0.24f, 0.62f), P(0.66f, 0.62f), P(0.98f, 0.96f)], c with { A = c.A * 0.8f });
                ci.DrawLine(P(0.3f, 0.04f), P(0.3f, 0.36f), c, w);
                ci.DrawLine(P(0.2f, 0.04f), P(0.4f, 0.04f), c, w);
                ci.DrawColoredPolygon([P(0.18f, 0.34f), P(0.42f, 0.34f), P(0.42f, 0.5f), P(0.3f, 0.58f), P(0.18f, 0.5f)], c);
                break;
            case "bridge":
                // Deck on an arch over water.
                ci.DrawRect(new Rect2(P(0.02f, 0.3f), new Vector2(r.Size.X * 0.96f, r.Size.Y * 0.12f)), c);
                ci.DrawArc(P(0.5f, 0.95f), r.Size.X * 0.36f, Mathf.Pi, Mathf.Tau, 16, c, w, true);
                ci.DrawLine(P(0.14f, 0.42f), P(0.14f, 0.95f), c, w);
                ci.DrawLine(P(0.86f, 0.42f), P(0.86f, 0.95f), c, w);
                ci.DrawLine(P(0.25f, 0.98f), P(0.75f, 0.98f), c with { A = c.A * 0.6f }, w * 0.7f);
                break;
            case "repair" or "autorepair":
                // Open-ended wrench (with a circular arrow for the automatic mode).
                ci.DrawLine(P(0.22f, 0.82f), P(0.62f, 0.42f), c, w * 1.5f);
                ci.DrawArc(P(0.7f, 0.32f), r.Size.X * 0.17f, Mathf.Pi * 0.1f, Mathf.Pi * 1.4f, 14, c, w * 1.2f, true);
                ci.DrawCircle(P(0.2f, 0.84f), w * 1.1f, c);
                if (name == "autorepair")
                {
                    ci.DrawArc(cx, r.Size.X * 0.46f, Mathf.Pi * 0.65f, Mathf.Pi * 1.85f, 20, c with { A = c.A * 0.75f }, w * 0.8f, true);
                    ci.DrawColoredPolygon([P(0.9f, 0.18f), P(0.98f, 0.42f), P(0.76f, 0.36f)], c with { A = c.A * 0.75f });
                }

                break;
            case "ammo" or "reload":
                // Three shells (with a return arrow for reloading at the depot).
                foreach (var x in new[] { 0.14f, 0.4f, 0.66f })
                {
                    ci.DrawRect(new Rect2(P(x, 0.42f), new Vector2(r.Size.X * 0.2f, r.Size.Y * 0.5f)), c);
                    ci.DrawColoredPolygon([P(x, 0.42f), P(x + 0.1f, 0.2f), P(x + 0.2f, 0.42f)], c);
                }

                if (name == "reload")
                {
                    ci.DrawArc(P(0.5f, 0.2f), r.Size.X * 0.3f, Mathf.Pi * 1.05f, Mathf.Pi * 1.95f, 14, c with { A = c.A * 0.8f }, w * 0.8f, true);
                    ci.DrawColoredPolygon([P(0.86f, 0.06f), P(0.9f, 0.3f), P(0.7f, 0.2f)], c with { A = c.A * 0.8f });
                }

                break;
            case "move":
                ci.DrawColoredPolygon([P(0.1f, 0.4f), P(0.55f, 0.4f), P(0.55f, 0.15f), P(0.95f, 0.5f), P(0.55f, 0.85f), P(0.55f, 0.6f), P(0.1f, 0.6f)], c);
                break;

            // Platoons (issue #10): the units as dots in their layout, with a sign for what the button does.
            case "platoon":
                foreach (var (x, y) in new[] { (0.5f, 0.2f), (0.25f, 0.55f), (0.75f, 0.55f), (0.12f, 0.88f), (0.5f, 0.88f), (0.88f, 0.88f) })
                    ci.DrawCircle(P(x, y), w * 1.25f, c);
                break;
            case "platoon_add" or "platoon_remove":
                foreach (var (x, y) in new[] { (0.12f, 0.2f), (0.38f, 0.2f), (0.12f, 0.5f) })
                    ci.DrawCircle(P(x, y), w * 1.1f, c);
                ci.DrawLine(P(0.55f, 0.72f), P(0.95f, 0.72f), c, w * 1.4f);
                if (name == "platoon_add")
                    ci.DrawLine(P(0.75f, 0.5f), P(0.75f, 0.94f), c, w * 1.4f);
                break;
            case "platoon_dispose":
                foreach (var (x, y) in new[] { (0.14f, 0.2f), (0.84f, 0.3f), (0.3f, 0.85f), (0.78f, 0.82f) })
                    ci.DrawCircle(P(x, y), w * 1.1f, c);
                ci.DrawLine(P(0.35f, 0.4f), P(0.65f, 0.6f), c, w);
                ci.DrawLine(P(0.65f, 0.4f), P(0.35f, 0.6f), c, w);
                break;
            case "platoon_left" or "platoon_right":
            {
                var flip = name == "platoon_right";
                ci.DrawArc(cx, r.Size.X * 0.36f, flip ? Mathf.Pi * 1.25f : Mathf.Pi * -0.25f, flip ? Mathf.Pi * 2.5f : Mathf.Pi * 1.0f, 18, c, w * 1.2f, true);
                ci.DrawColoredPolygon(flip
                    ? [P(0.96f, 0.46f), P(0.74f, 0.4f), P(0.88f, 0.66f)]
                    : [P(0.04f, 0.46f), P(0.26f, 0.4f), P(0.12f, 0.66f)], c);
                break;
            }
            case "platoon_line":
                foreach (var x in new[] { 0.08f, 0.29f, 0.5f, 0.71f, 0.92f })
                    ci.DrawCircle(P(x, 0.5f), w * 1.15f, c);
                break;
            case "platoon_square":
                foreach (var (x, y) in new[] { (0.22f, 0.22f), (0.5f, 0.22f), (0.78f, 0.22f), (0.22f, 0.5f), (0.5f, 0.5f), (0.78f, 0.5f), (0.22f, 0.78f), (0.5f, 0.78f), (0.78f, 0.78f) })
                    ci.DrawCircle(P(x, y), w * 1.0f, c);
                break;
            case "platoon_normal" or "platoon_defensive":
                // A shield; the defensive one has a bar across it.
                ci.DrawPolyline([P(0.18f, 0.12f), P(0.82f, 0.12f), P(0.82f, 0.55f), P(0.5f, 0.92f), P(0.18f, 0.55f), P(0.18f, 0.12f)], c, w, true);
                if (name == "platoon_defensive")
                    ci.DrawColoredPolygon([P(0.18f, 0.12f), P(0.82f, 0.12f), P(0.82f, 0.55f), P(0.5f, 0.92f), P(0.18f, 0.55f)], c with { A = c.A * 0.55f });
                break;
            case "platoon_follow":
                ci.DrawColoredPolygon([P(0.05f, 0.35f), P(0.5f, 0.35f), P(0.5f, 0.1f), P(0.95f, 0.5f), P(0.5f, 0.9f), P(0.5f, 0.65f), P(0.05f, 0.65f)], c);
                break;
            case "platoon_hold":
                ci.DrawRect(new Rect2(P(0.2f, 0.15f), new Vector2(r.Size.X * 0.2f, r.Size.Y * 0.7f)), c);
                ci.DrawRect(new Rect2(P(0.6f, 0.15f), new Vector2(r.Size.X * 0.2f, r.Size.Y * 0.7f)), c);
                break;
            case "platoon_lights":
                // A lamp with rays.
                ci.DrawCircle(P(0.5f, 0.42f), r.Size.X * 0.2f, c);
                ci.DrawRect(new Rect2(P(0.4f, 0.66f), new Vector2(r.Size.X * 0.2f, r.Size.Y * 0.16f)), c);
                foreach (var (x0, y0, x1, y1) in new[] { (0.5f, 0.02f, 0.5f, 0.12f), (0.1f, 0.42f, 0.2f, 0.42f), (0.8f, 0.42f, 0.9f, 0.42f), (0.2f, 0.1f, 0.27f, 0.17f), (0.8f, 0.1f, 0.73f, 0.17f) })
                    ci.DrawLine(P(x0, y0), P(x1, y1), c, w * 0.8f);
                break;
            case "platoon_walls":
                ci.DrawRect(new Rect2(P(0.05f, 0.5f), new Vector2(r.Size.X * 0.9f, r.Size.Y * 0.4f)), c with { A = c.A * 0.7f });
                ci.DrawArc(P(0.5f, 0.3f), r.Size.X * 0.16f, 0, Mathf.Tau, 14, c, w, true);
                ci.DrawCircle(P(0.5f, 0.3f), w * 0.8f, c);
                break;
            default:
                ci.DrawArc(cx, r.Size.X * 0.4f, 0, Mathf.Tau, 24, c, w, true);
                break;
        }
    }
}
