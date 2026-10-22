using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Formats.Tex;
using Earth2150.Menu;
using Godot;

namespace Earth2150.UI;

/// <summary>What the mouse cursor shows (see <see cref="GameCursor"/> for the original's frames).</summary>
public enum CursorKind
{
    Arrow,
    /// <summary>Text input (I-beam).</summary>
    Text,
    /// <summary>Spinning arrows: turning the camera, dragging a globe, waiting.</summary>
    Rotate,
    /// <summary>Own unit or building under the mouse: a click selects it.</summary>
    Select,
    Move,
    Attack,
    /// <summary>Crosshair: pick a point (attack-move on the ground).</summary>
    Target,
    Forbidden,
    Repair,
    /// <summary>Supply transporters bring ammunition to the unit under the mouse.</summary>
    Supply,
    /// <summary>Load at the building under the mouse (harvesters at a mine, ammunition at a supply centre).</summary>
    Load,
    /// <summary>Unload at the building under the mouse (harvesters at a refinery).</summary>
    Unload,
    Build,
    Wall,
    Bridge,
    /// <summary>Earthworks: levelling ground, digging tunnels.</summary>
    Dig,
    Trench,
    ScrollUp,
    ScrollUpRight,
    ScrollRight,
    ScrollDownRight,
    ScrollDown,
    ScrollDownLeft,
    ScrollLeft,
    ScrollUpLeft,
}

/// <summary>
/// The original's mouse cursors (option "Mauszeiger", <see cref="GameSettings.OriginalCursor"/>; test override
/// <c>--cursor=original|system</c>). They come from <c>Interface\Cursors{ED,UCS,LC}.tex</c>, one sheet per faction colour
/// (ED green, UCS gold, LC light blue). Each of its 64×64 frames holds one cursor as four 32×32 animation steps (top left,
/// top right, bottom left, bottom right), played here at about 5.5 frames per second:
/// 0 arrow (the edge glints), 1 I-beam, 2 scroll arrows (pointing up; turned in 45° steps for the other edges),
/// 3 spinning arrows, 5 select, 10 move, 11 supply, 12 repair, 14 attack, 15 crosshair, 16 load, 17 unload, 18 build,
/// 20 bridge, 21 wall, 22 dig, 23 trench, 25 forbidden. (4 repeats the arrow; 6-9, 13, 19, 24, 26 and 27 are badges
/// of orders the remake has no context for; 28-35 are ground markers, not cursors.)
/// <para>
/// The menus use the LC sheet, the cursor file the original's executable names; in a game the HUD sets the player's
/// faction (<see cref="Faction"/>) and a <see cref="Context"/> that picks the cursor for what lies under the mouse
/// (GameHud.Cursor.cs). Godot's cursor shapes are mapped to the original's cursors (arrow, I-beam, crosshair, drag,
/// forbidden ...); the context replaces the arrow and crosshair while the mouse is over the 3D view. Images are scaled
/// with the UI (1080p: the original 32 px, in half steps above that) and handed to Godot as <see cref="Image"/>s, so
/// changing frames needs no GPU read-back. Without game data, or when switched off, every shape is the system cursor.
/// </para>
/// </summary>
public partial class GameCursor : Node
{
    private const double FrameSeconds = 0.18;
    private const double ContextSeconds = 0.05;

    /// <summary>The shapes this service draws; the resize shapes and "help" stay system cursors.</summary>
    private static readonly Input.CursorShape[] Shapes =
    [
        Input.CursorShape.Arrow, Input.CursorShape.Ibeam, Input.CursorShape.PointingHand, Input.CursorShape.Cross, Input.CursorShape.Wait,
        Input.CursorShape.Busy, Input.CursorShape.Drag, Input.CursorShape.CanDrop, Input.CursorShape.Forbidden, Input.CursorShape.Move,
    ];

    /// <summary>Faction of the local player in a game (its cursor colour); null in the menus.</summary>
    public static ParFaction? Faction { get; set; }

    /// <summary>
    /// Cursor for the mouse's current position in a game, or null for the shape's own cursor (over the HUD, nothing to
    /// do). Polled 20 times a second; the HUD sets it while a game runs.
    /// </summary>
    public static Func<CursorKind?>? Context
    {
        get => _contextSource;
        set
        {
            _contextSource = value;
            if (_instance != null)
                _instance._contextFailed = false; // a context that failed before gets another chance
        }
    }

    private static Func<CursorKind?>? _contextSource;

    /// <summary>Whether the original cursors are installed right now.</summary>
    public static bool Installed => _instance is { _installed: true };

    private static GameCursor? _instance;
    private static bool _argRead;
    private static readonly bool Headless = DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase);

    /// <summary>Cursor sheets by file (null: missing or unreadable).</summary>
    private static readonly Dictionary<string, IReadOnlyList<TexImage>?> Sheets = new();
    private static readonly Dictionary<(string Sheet, CursorKind Kind, int Step, float Factor), (Image Image, Vector2 Hotspot)?> Images = new();

    private readonly Dictionary<Input.CursorShape, Image> _shownImage = new();
    private readonly Dictionary<Input.CursorShape, CursorKind> _shownKind = new();
    private bool _installed;
    private double _clock, _contextWait;
    private CursorKind? _context;
    private float _factor;
    private string? _sheet;
    private bool _contextFailed;

    /// <summary>
    /// Follows <see cref="GameSettings.OriginalCursor"/> (called by GameSettings.Apply and the options page): creates the
    /// cursor node under the scene tree's root once; it installs or restores the cursors from its next frame on, also
    /// while the game is paused. The first call takes over <c>--cursor=original|system</c>.
    /// </summary>
    public static void Apply()
    {
        if (!_argRead)
        {
            _argRead = true;
            var arg = OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--cursor=", StringComparison.OrdinalIgnoreCase));
            if (arg != null)
                GameSettings.OriginalCursor = !arg["--cursor=".Length..].Trim('"').Equals("system", StringComparison.OrdinalIgnoreCase);
        }

        if ((_instance != null && IsInstanceValid(_instance)) || Engine.GetMainLoop() is not SceneTree { Root: { } root })
            return;
        _instance = new GameCursor { Name = "GameCursor", ProcessMode = ProcessModeEnum.Always };
        root.CallDeferred(Node.MethodName.AddChild, _instance);
    }

    /// <summary>Scroll cursor for an edge-scroll direction (-1, 0, 1 per axis; y down), or null when not scrolling.</summary>
    public static CursorKind? ScrollKind(int x, int y) => (Math.Sign(x), Math.Sign(y)) switch
    {
        (0, -1) => CursorKind.ScrollUp,
        (1, -1) => CursorKind.ScrollUpRight,
        (1, 0) => CursorKind.ScrollRight,
        (1, 1) => CursorKind.ScrollDownRight,
        (0, 1) => CursorKind.ScrollDown,
        (-1, 1) => CursorKind.ScrollDownLeft,
        (-1, 0) => CursorKind.ScrollLeft,
        (-1, -1) => CursorKind.ScrollUpLeft,
        _ => null,
    };

    public override void _ExitTree()
    {
        Uninstall();
        if (_instance == this)
            _instance = null;
    }

    public override void _Process(double delta)
    {
        if (!GameSettings.OriginalCursor || Headless)
        {
            Uninstall();
            return;
        }

        var sheet = SheetFile(Faction);
        if (!Sheets.TryGetValue(sheet, out var frames))
        {
            // Game data not mounted (yet, or between scenes): keep what is shown; without anything shown that is the
            // system cursor.
            if (GameAssets.Files == null)
                return;
            frames = Sheets[sheet] = LoadSheet(sheet);
        }

        if (frames == null)
        {
            Uninstall();
            return;
        }

        var factor = ScaleFactor();
        if (sheet != _sheet || !Mathf.IsEqualApprox(factor, _factor))
        {
            _sheet = sheet;
            _factor = factor;
            _shownImage.Clear();
            _shownKind.Clear();
        }

        _installed = true;
        _clock += delta;
        var step = (int)(_clock / FrameSeconds) % 4;
        _contextWait -= delta;
        if (_contextWait <= 0)
        {
            _contextWait = ContextSeconds;
            _context = ReadContext();
        }

        // Only the shape on screen animates; the others are kept at their first step until they show.
        var current = Input.GetCurrentCursorShape();
        foreach (var shape in Shapes)
        {
            var kind = _context is { } context && shape is Input.CursorShape.Arrow or Input.CursorShape.Cross ? context : BaseKind(shape);
            if (shape == current)
                Show(frames, shape, kind, step);
            else if (!_shownKind.TryGetValue(shape, out var shown) || shown != kind)
                Show(frames, shape, kind, 0);
        }
    }

    private CursorKind? ReadContext()
    {
        if (Context is not { } context || GetTree().Paused || _contextFailed)
            return null;
        try
        {
            return context();
        }
        catch (Exception e)
        {
            // A broken context must not take the cursor down every frame.
            _contextFailed = true;
            GD.PushWarning($"Cursor context: {e.Message}");
            return null;
        }
    }

    private void Show(IReadOnlyList<TexImage> frames, Input.CursorShape shape, CursorKind kind, int step)
    {
        var cursor = Cursor(frames, kind, step) ?? Cursor(frames, CursorKind.Arrow, step);
        if (cursor is not { } found)
            return;
        _shownKind[shape] = kind;
        if (_shownImage.TryGetValue(shape, out var shown) && shown == found.Image)
            return;
        Input.SetCustomMouseCursor(found.Image, shape, found.Hotspot);
        _shownImage[shape] = found.Image;
    }

    /// <summary>Gives every shape back to the system cursor.</summary>
    private void Uninstall()
    {
        if (!_installed)
            return;
        _installed = false;
        foreach (var shape in Shapes)
            Input.SetCustomMouseCursor(null, shape);
        _shownImage.Clear();
        _shownKind.Clear();
        _sheet = null;
    }

    private static CursorKind BaseKind(Input.CursorShape shape) => shape switch
    {
        Input.CursorShape.Ibeam => CursorKind.Text,
        Input.CursorShape.Cross => CursorKind.Target,
        Input.CursorShape.Forbidden => CursorKind.Forbidden,
        Input.CursorShape.Wait or Input.CursorShape.Busy or Input.CursorShape.Drag or Input.CursorShape.CanDrop or Input.CursorShape.Move => CursorKind.Rotate,
        _ => CursorKind.Arrow,
    };

    private static string SheetFile(ParFaction? faction) => faction switch
    {
        ParFaction.ED => "Interface\\CursorsED.tex",
        ParFaction.UCS => "Interface\\CursorsUCS.tex",
        _ => "Interface\\CursorsLC.tex",
    };

    private static IReadOnlyList<TexImage>? LoadSheet(string path)
    {
        try
        {
            var frames = GameAssets.Files?.Find(path) is { } entry ? TexFile.Parse(entry.Read()).Frames : null;
            return frames is { Count: > 25 } && frames.All(f => f.Width == f.Height && f.Width >= 32 && f.Mips.Count > 0) ? frames : null;
        }
        catch (Exception)
        {
            return null; // falls back to the system cursor
        }
    }

    /// <summary>Cursor size relative to the original's 32 px: the HUD's resolution and UI scale, in half steps, at least 1.</summary>
    private float ScaleFactor()
    {
        var height = GetTree().Root.Size.Y;
        var scale = Mathf.Clamp(height / 1080f, 0.7f, 2.5f) * GameSettings.UiScale;
        return Mathf.Max(1f, Mathf.Round(scale * 2f) / 2f);
    }

    /// <summary>Sheet frame and hotspot (in the 32 px cell) of a cursor; scroll cursors also an eighth turn clockwise from "up".</summary>
    private static (int Frame, Vector2 Hotspot, int Turn) Source(CursorKind kind) => kind switch
    {
        CursorKind.Arrow => (0, new Vector2(1, 4), 0),
        CursorKind.Text => (1, new Vector2(16, 16), 0),
        CursorKind.Rotate => (3, new Vector2(16, 16), 0),
        CursorKind.Select => (5, Vector2.Zero, 0),
        CursorKind.Move => (10, Vector2.Zero, 0),
        CursorKind.Supply => (11, Vector2.Zero, 0),
        CursorKind.Repair => (12, Vector2.Zero, 0),
        CursorKind.Attack => (14, Vector2.Zero, 0),
        CursorKind.Target => (15, new Vector2(14, 17), 0),
        CursorKind.Load => (16, Vector2.Zero, 0),
        CursorKind.Unload => (17, Vector2.Zero, 0),
        CursorKind.Build => (18, Vector2.Zero, 0),
        CursorKind.Bridge => (20, Vector2.Zero, 0),
        CursorKind.Wall => (21, Vector2.Zero, 0),
        CursorKind.Dig => (22, Vector2.Zero, 0),
        CursorKind.Trench => (23, Vector2.Zero, 0),
        CursorKind.Forbidden => (25, new Vector2(1, 4), 0),
        >= CursorKind.ScrollUp => (2, new Vector2(15, 0), kind - CursorKind.ScrollUp),
        _ => (0, new Vector2(1, 4), 0),
    };

    /// <summary>One animation step of a cursor at the current scale, cached; null if the sheet lacks its frame.</summary>
    private (Image Image, Vector2 Hotspot)? Cursor(IReadOnlyList<TexImage> frames, CursorKind kind, int step)
    {
        var key = (_sheet!, kind, step, _factor);
        if (!Images.TryGetValue(key, out var cursor))
            Images[key] = cursor = Build(frames, kind, step, _factor);
        return cursor;
    }

    /// <summary>Cuts an animation step out of its sheet frame, turns (scroll cursors) and scales it.</summary>
    public static (Image Image, Vector2 Hotspot)? Build(IReadOnlyList<TexImage> frames, CursorKind kind, int step, float factor)
    {
        var (index, hotspot, turn) = Source(kind);
        if (index >= frames.Count)
            return null;
        var frame = frames[index];
        var cell = frame.Width / 2;
        if (frame.Mips[0].Length < frame.Width * frame.Height * 4)
            return null;
        var sheet = Image.CreateFromData(frame.Width, frame.Height, false, Image.Format.Rgba8, frame.Mips[0]);
        var image = sheet.GetRegion(new Rect2I(step % 2 * cell, step / 2 * cell, cell, cell));
        hotspot *= cell / 32f;

        for (var i = 0; i < turn / 2; i++)
        {
            image.Rotate90(ClockDirection.Clockwise);
            hotspot = new Vector2(cell - 1 - hotspot.Y, hotspot.X);
        }

        if (turn % 2 == 1)
            (image, hotspot) = TurnEighth(image, hotspot);

        if (factor > 1f)
        {
            var size = new Vector2I(Mathf.RoundToInt(image.GetWidth() * factor), Mathf.RoundToInt(image.GetHeight() * factor));
            var whole = Mathf.IsEqualApprox(factor, Mathf.Round(factor));
            image.Resize(size.X, size.Y, whole ? Image.Interpolation.Nearest : Image.Interpolation.Bilinear);
            hotspot *= factor;
        }

        hotspot = hotspot.Floor().Clamp(Vector2.Zero, new Vector2(image.GetWidth() - 1, image.GetHeight() - 1));
        return (image, hotspot);
    }

    /// <summary>
    /// Turns a square image 45° clockwise onto a canvas large enough for its corners (bilinear, premultiplied so the
    /// transparent surroundings don't bleed into the edges); returns the moved hotspot.
    /// </summary>
    private static (Image Image, Vector2 Hotspot) TurnEighth(Image source, Vector2 hotspot)
    {
        var n = source.GetWidth();
        var size = Mathf.CeilToInt(n * Mathf.Sqrt2);
        var canvas = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        var c = Mathf.Cos(Mathf.Pi / 4f);
        var center = new Vector2(n / 2f, n / 2f);
        var target = new Vector2(size / 2f, size / 2f);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                // Inverse turn: where in the source this pixel centre comes from.
                var d = new Vector2(x + 0.5f, y + 0.5f) - target;
                var s = new Vector2(d.X * c + d.Y * c, -d.X * c + d.Y * c) + center - new Vector2(0.5f, 0.5f);
                canvas.SetPixel(x, y, Sample(source, s));
            }
        }

        var h = hotspot - center;
        return (canvas, new Vector2(h.X * c - h.Y * c, h.X * c + h.Y * c) + target);
    }

    private static Color Sample(Image image, Vector2 at)
    {
        int x0 = Mathf.FloorToInt(at.X), y0 = Mathf.FloorToInt(at.Y);
        float fx = at.X - x0, fy = at.Y - y0;
        float r = 0, g = 0, b = 0, a = 0;
        for (var j = 0; j < 2; j++)
        {
            for (var i = 0; i < 2; i++)
            {
                int x = x0 + i, y = y0 + j;
                if (x < 0 || y < 0 || x >= image.GetWidth() || y >= image.GetHeight())
                    continue;
                var w = (i == 0 ? 1 - fx : fx) * (j == 0 ? 1 - fy : fy);
                var p = image.GetPixel(x, y);
                r += p.R * p.A * w;
                g += p.G * p.A * w;
                b += p.B * p.A * w;
                a += p.A * w;
            }
        }

        return a <= 0.0001f ? new Color(0, 0, 0, 0) : new Color(r / a, g / a, b / a, a);
    }
}
