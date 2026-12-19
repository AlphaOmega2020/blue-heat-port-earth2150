using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Builder works in the HUD, placed in <see cref="HudMode.Line"/>: wall lines (ED/UCS builders; LC bases raise laser
/// fences), bridges (wide or narrow), levelled areas and trenches. Click the start cell, then the end cell (or drag; for
/// levelling the opposite corner), with a preview of the pieces, their validity and the total price. Shift keeps the
/// mode and queues the order (walls and trenches continue from the end); right click / Esc first drops the start, then
/// leaves. Pressing the bridge or terraform button (or key) again switches wide/narrow and levelling/trench.
/// <para>
/// Debug: "--hud-demo=works-wall|works-bridge|works-fence|works-flatten|works-trench" (hidden capture runs) selects a
/// constructor of the local player, finds a site nearby (or takes "--works-from=X,Y --works-to=X,Y"), previews the lines
/// and confirms them; two helper builders are added so the capture doesn't take minutes.
/// </para>
/// </summary>
public partial class GameHud
{
    // Current physical keys (rebindable, Controls.KeyActions; defaults , . ;). The QA driver presses these.
    public static Key WallKey => InputBindings.PrimaryKey(KeyActions.Wall);
    public static Key BridgeKey => InputBindings.PrimaryKey(KeyActions.Bridge);
    public static Key TerraformKey => InputBindings.PrimaryKey(KeyActions.Terraform);
    /// <summary>LC's wall: laser-fence posts delivered like other LC buildings.</summary>
    private const string LaserFence = "LCLASERWALL";

    private WorksGhost? _worksGhost;
    private LineTool? _line;
    private (int X, int Y)? _lineStart;
    private (int X, int Y) _lineCursor;
    private bool _lineDragging;
    private WorksPlan? _linePlan;
    private string _lineHint = "";

    /// <summary>What line mode places: a wall type (or the LC fence) or a builder's bridge set.</summary>
    private sealed record LineTool(WorksKind Kind, string Name, string? Blueprint, BridgePieces? Bridge, bool Wide);

    /// <summary>Kind of works being placed in line mode (None otherwise).</summary>
    public WorksKind LineKind => Mode == HudMode.Line && _line != null ? _line.Kind : WorksKind.None;

    /// <summary>Wall type the selection can build: the builders' own (Builder.WallId), or LC's laser fence from the side's panel.</summary>
    public string? WallBlueprintFor(HudSelection selection) =>
        selection.Constructors.Select(u => u.Stats.Builder?.Wall).FirstOrDefault(w => w != null)
        ?? (LcBuildPanel && GameAssets.Rules.Find(LaserFence) != null ? LaserFence : null);

    public static BridgePieces? BridgeFor(HudSelection selection) =>
        selection.Constructors.Select(u => u.Stats.Builder?.Bridge).FirstOrDefault(b => b != null);

    /// <summary>Whether the selection has builders that can level ground and dig trenches (on maps with terrain heights).</summary>
    public bool CanTerraform(HudSelection selection) =>
        World?.Heights != null && selection.Constructors.Any(u => u.Stats is { CanBuild: true, Builder: not null });

    /// <summary>Starts levelling an area (drag a rectangle); while already in it, switches between levelling and trenches.</summary>
    public void BeginTerraform()
    {
        if (!CanTerraform(Current))
            return;
        var trench = LineKind == WorksKind.Flatten;
        BeginLine(new LineTool(trench ? WorksKind.Trench : WorksKind.Flatten,
            trench ? Menu.MenuText.T("translateCommandTrench", "Graben") : Menu.MenuText.T("translateCommandFlatten", "Land einebnen"), null, null, false));
    }

    /// <summary>Called from _Ready: terrain updates and markers of flatten / trench orders; placement follows the layer view.</summary>
    private void SetupWorks()
    {
        _worldRoot.AddChild(new TerraformPresenter { Name = "Terraform", World = World, View = View, Terrain = Terrain, Player = Player });
        LayerView.UndergroundChanged += OnUndergroundChanged;
    }

    /// <summary>Called from _ExitTree.</summary>
    private void TeardownWorks() => LayerView.UndergroundChanged -= OnUndergroundChanged;

    /// <summary>
    /// Buildings, walls, bridges and terraforming are placed on the surface: switching to the underground view ends a
    /// placement (its ghost would sit on the tunnel floor).
    /// </summary>
    private void OnUndergroundChanged(bool underground)
    {
        if (underground && Mode is HudMode.Place or HudMode.Line)
            CancelMode();
    }

    /// <summary>Whether surface placement is possible now; underground it tells the player to switch back.</summary>
    private bool OnSurfaceView()
    {
        if (!LayerView.IsUnderground)
            return true;
        Toast(UiText.L("Nur in der Oberflächenansicht möglich"), HudStyle.Warn);
        return false;
    }

    /// <summary>Starts placing a wall line (ED/UCS segments built by the selected builders; LC: the laser fence, delivered post by post).</summary>
    public void BeginWall()
    {
        if (WallBlueprintFor(Current) is not { } blueprint)
            return;
        var stats = RulesAdapter.ForBlueprint(blueprint);
        if (!World.MeetsRequirements(Player, stats.RequiredResearch))
        {
            Toast(UiText.F("Forschung erforderlich: {0}", string.Join(", ", HudCatalog.MissingResearch(World, Player, stats.RequiredResearch))), HudStyle.Warn);
            return;
        }

        var name = stats.Works == WorksKind.LaserWall ? HudCatalog.Name(blueprint) : Menu.MenuText.T("translateCommandWall", "Mauer");
        BeginLine(new LineTool(stats.Works, name, blueprint, null, false));
    }

    /// <summary>Starts placing a bridge; while already placing one, switches between wide and narrow.</summary>
    public void BeginBridge()
    {
        if (BridgeFor(Current) is not { } set)
            return;
        var wide = _line is not { Kind: WorksKind.Bridge } current || Mode != HudMode.Line || !current.Wide;
        if (Mode == HudMode.Line && _line is { Kind: WorksKind.Bridge } && _lineStart is { } start)
        {
            // Switching width keeps the start cell.
            _line = BridgeTool(set, wide);
            _lineStart = start;
            PlayClick();
            RefreshLinePlan(force: true);
            return;
        }

        BeginLine(BridgeTool(set, wide));
    }

    private static LineTool BridgeTool(BridgePieces set, bool wide) =>
        new(WorksKind.Bridge, wide ? Menu.MenuText.T("translateCommandBridge2", "Breite Brücke") : Menu.MenuText.T("translateCommandBridge1", "Schmale Brücke"),
            null, set, wide);

    private void BeginLine(LineTool tool)
    {
        if (!OnSurfaceView())
            return;
        EnterMode(HudMode.Line);
        _line = tool;
        _lineStart = null;
        _lineDragging = false;
        if (_worksGhost == null)
        {
            _worksGhost = new WorksGhost { Name = "WorksGhost", World = World, Terrain = Terrain, Height = View.HeightSampler, KnownSites = () => KnownSites };
            _worldRoot.AddChild(_worksGhost);
        }

        UpdateLine();
    }

    private void EndLine()
    {
        _line = null;
        _lineStart = null;
        _lineDragging = false;
        _linePlan = null;
        _worksGhost?.End();
    }

    /// <summary>Follows the mouse (not in capture runs, where the demo drives the cells) and refreshes the preview.</summary>
    private void UpdateLine()
    {
        if (!RunFlags.Capture && PickGround(GetViewport().GetMousePosition()) is { } point)
            _lineCursor = (Mathf.FloorToInt(point.X), Mathf.FloorToInt(point.Z));
        RefreshLinePlan();
    }

    private void RefreshLinePlan(bool force = false)
    {
        if (_line == null || _worksGhost == null)
            return;
        var from = _lineStart ?? _lineCursor;
        // By what the player knows of the map (GameHud.KnownSites.cs); the simulation plans the order itself again, by the map as it is.
        var known = KnownSites;
        _linePlan = _line.Kind switch
        {
            WorksKind.Bridge => World.PlanBridge(Player, from, _lineCursor, _line.Bridge!, _line.Wide, known),
            WorksKind.Flatten => World.PlanFlatten(Player, from, _lineCursor, known),
            WorksKind.Trench => World.PlanTrench(Player, from, _lineCursor, known),
            _ => World.PlanWall(Player, from, _lineCursor, _line.Blueprint!, known),
        };
        _worksGhost.Show(_lineStart == null && _line.Kind == WorksKind.Bridge ? new WorksPlan(WorksKind.Bridge, [], 0, null) : _linePlan, _lineCursor, Player);

        var hint = LineHint();
        if (force || hint != _lineHint)
        {
            _lineHint = hint;
            UpdateHint();
        }
    }

    private string LineHint()
    {
        if (_line == null || _linePlan == null)
            return "";
        var plan = _linePlan;
        var count = plan.Pieces.Count(p => p.Valid && p.Existing == 0);
        var amount = _line.Kind switch
        {
            WorksKind.Bridge => UiText.P("{0} Teil", "{0} Teile", count),
            WorksKind.LaserWall => UiText.P("{0} Turm", "{0} Türme", count),
            WorksKind.Flatten or WorksKind.Trench => UiText.P("{0} Feld", "{0} Felder", count),
            _ => UiText.P("{0} Segment", "{0} Segmente", count),
        };
        var status = _lineStart == null
            ? _line.Kind switch
            {
                WorksKind.Bridge => UiText.L("Linksklick: Ufer (Anfang) wählen"),
                WorksKind.Flatten => UiText.L("Linksklick: erste Ecke setzen"),
                _ => UiText.L("Linksklick: Anfang setzen"),
            }
            : plan.Problem != null ? RejectionText(plan.Problem)
            : World.Player(Player).Money < plan.Cost ? RejectionText("not enough credits")
            : _line.Kind == WorksKind.Flatten ? UiText.L("Linksklick: gegenüberliegende Ecke (oder ziehen)")
            : UiText.L("Linksklick: Ende setzen (oder ziehen)");
        var price = plan.Cost > 0 ? $", {HudStyle.Number(plan.Cost)} CR" : "";
        var size = _lineStart == null ? "" : $": {amount}{price}";
        var toggle = _line.Kind switch
        {
            WorksKind.Bridge when InputBindings.Label(KeyActions.Bridge) is { Length: > 0 } key => UiText.F("   ·   {0}: schmal/breit", key),
            WorksKind.Flatten or WorksKind.Trench when InputBindings.Label(KeyActions.Terraform) is { Length: > 0 } key => UiText.F("   ·   {0}: Einebnen/Graben", key),
            _ => "",
        };
        return UiText.F("{0}{1}   ·   {2}   ·   Shift: weiterbauen{3}   ·   Rechtsklick / Esc: abbrechen", _line.Name, size, status, toggle);
    }

    /// <summary>Mouse and keys in line mode (before GameHud's generic modal handling).</summary>
    private bool OnLineInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } press:
                CursorTo(press.Position);
                if (_lineStart == null)
                {
                    _lineStart = _lineCursor;
                    _lineDragging = true;
                    RefreshLinePlan();
                }
                else
                {
                    ConfirmLine(press.ShiftPressed);
                }

                return true;

            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } release:
                if (_lineDragging)
                {
                    _lineDragging = false;
                    CursorTo(release.Position);
                    if (_lineCursor != _lineStart)
                        ConfirmLine(release.ShiftPressed);
                }

                return true;

            case InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true }:
            case InputEventKey { Pressed: true, Echo: false, PhysicalKeycode: Key.Escape }:
                if (_lineStart != null)
                {
                    _lineStart = null;
                    _lineDragging = false;
                    RefreshLinePlan();
                }
                else
                {
                    CancelMode();
                }

                return true;

            case InputEventKey { Pressed: true, Echo: false } bridge when _line?.Kind == WorksKind.Bridge && InputBindings.Is(KeyActions.Bridge, bridge):
                BeginBridge();
                return true;

            case InputEventKey { Pressed: true, Echo: false } terraform when _line?.Kind is WorksKind.Flatten or WorksKind.Trench &&
                                                                         InputBindings.Is(KeyActions.Terraform, terraform):
                BeginTerraform();
                return true;
        }

        return false;
    }

    private void CursorTo(Vector2 screen)
    {
        if (PickGround(screen) is { } point)
            _lineCursor = (Mathf.FloorToInt(point.X), Mathf.FloorToInt(point.Z));
    }

    /// <summary>Issues the wall or bridge order for the current line; Shift keeps the mode (walls chain on).</summary>
    private bool ConfirmLine(bool keep)
    {
        if (_line == null || _lineStart is not { } start)
            return false;
        RefreshLinePlan();
        if (_linePlan is not { } plan || !plan.CanBuild)
        {
            Toast(RejectionText(_linePlan?.Problem ?? "site blocked"), HudStyle.Bad);
            return false;
        }

        // LC's fence is ordered unpaid, post by post (SimWorld.LcDelivery).
        var delivered = _line.Blueprint != null && RulesAdapter.ForBlueprint(_line.Blueprint).Structure?.DeliveredBy != null;
        if (!delivered && World.Player(Player).Money < plan.Cost)
        {
            Toast(RejectionText("not enough credits"), HudStyle.Bad);
            return false;
        }

        var builders = Current.Constructors.Where(u => u.Stats.CanBuild).Select(u => u.Id).ToList();
        Selection.IssueOrder(_line.Kind switch
        {
            WorksKind.Bridge => new BuildBridgeCommand(Player, builders, start, _lineCursor, _line.Wide, Queue: keep),
            WorksKind.Flatten => new FlattenCommand(Player, builders, start, _lineCursor, Queue: keep),
            WorksKind.Trench => new DigTrenchCommand(Player, builders, start, _lineCursor, Queue: keep),
            _ => new BuildWallCommand(Player, builders, start, _lineCursor, _line.Blueprint, Queue: keep),
        });
        var end = plan.Pieces[^1];
        MoveMarker.Spawn(View, new Vector3(end.X + 0.5f, View.HeightSampler(end.X + 0.5f, end.Y + 0.5f), end.Y + 0.5f), HudStyle.Accent);
        PlayClick();

        if (!keep)
        {
            CancelMode();
            return true;
        }

        // Walls and trenches continue from where this line ended; bridges and levelled areas start over.
        _lineStart = _line.Kind is WorksKind.Bridge or WorksKind.Flatten ? null : (end.X, end.Y);
        _lineDragging = false;
        RefreshLinePlan(force: true);
        return true;
    }

    // ------------------------------------------------------------------ debug demo (hidden capture runs)

    private List<((int X, int Y) From, (int X, int Y) To)> _demoLegs = [];

    private void RunWorksDemo(string demo)
    {
        var fence = demo == "works-fence";
        // A fence comes from LC's panel; one of the side's buildings only gives the demo a place to start from.
        var constructor = World.Units.Where(u => u.Owner == Player && u.IsAlive)
            .FirstOrDefault(u => fence ? LcBuildPanel && u.IsStructure : u.Stats.Builder != null);
        if (constructor == null)
        {
            GD.PushWarning($"{demo}: player {Player} has no {(fence ? "LC building" : "builder")}");
            return;
        }

        World.SetMoney(Player, Math.Max(World.Player(Player).Money, 20000));
        var ids = new List<int> { constructor.Id };
        if (!fence)
        {
            // Two helpers: three builders work three times as fast.
            for (var i = 1; i <= 2; i++)
                ids.Add(World.SpawnUnit(constructor.TypeId, Player, constructor.Position + Simulation.Math.FixVec2.FromInt(i, 1), constructor.Heading, constructor.Stats).Id);
        }

        Selection.Select(ids);
        if (DemoCell("works-from") is { } from && DemoCell("works-to") is { } to)
            _demoLegs = DemoLegs(demo, from, to, constructor.Position.Cell);
        else
            _demoLegs = demo switch
            {
                "works-bridge" => FindBridgeSite(constructor),
                "works-flatten" => FindFlattenSite(constructor),
                _ => FindWallSite(demo, constructor),
            };
        if (_demoLegs.Count == 0)
        {
            GD.PushWarning($"{demo}: no site found");
            return;
        }

        var cells = _demoLegs.SelectMany(l => new[] { l.From, l.To }).ToList();
        GD.Print($"{demo}: {string.Join(", ", _demoLegs.Select(l => $"{l.From} -> {l.To}"))}");
        if (Arg("camera") == null) // an explicit --camera wins (close-ups)
            Camera.LookAtPoint(new Vector3((cells.Min(c => c.X) + cells.Max(c => c.X)) / 2f + 0.5f, 0, (cells.Min(c => c.Y) + cells.Max(c => c.Y)) / 2f + 2.5f), 24);
    }

    /// <summary>
    /// The demo's lines: the given one, then for walls a corner at its end and a T in its middle, for fences a diagonal
    /// leg from its end post.
    /// </summary>
    private static List<((int X, int Y) From, (int X, int Y) To)> DemoLegs(string demo, (int X, int Y) a, (int X, int Y) b, (int X, int Y) builders)
    {
        var legs = new List<((int X, int Y) From, (int X, int Y) To)> { (a, b) };
        if (demo == "works-flatten")
            return legs; // one area, corner to corner
        // Perpendicular, towards the builders (they need not walk around the finished line to reach the others).
        var (px, py) = a.Y == b.Y ? (0, builders.Y < a.Y ? -1 : 1) : (builders.X < a.X ? -1 : 1, 0);
        if (demo == "works-wall")
        {
            (int X, int Y) middle = ((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            legs.Add((b, (b.X + px * 4, b.Y + py * 4)));
            legs.Add((middle, (middle.X + px * 3, middle.Y + py * 3)));
        }
        else if (demo == "works-fence")
        {
            legs.Add((b, (b.X + 3, b.Y + 3)));
        }

        return legs;
    }

    /// <summary>
    /// Demo timeline: the first line is previewed from frame 10; every 40 frames one line is confirmed (queued, as with
    /// Shift) and the next one previewed; after the last one the mode ends.
    /// </summary>
    private void WorksDemoFrame()
    {
        if (_demoLegs.Count > 0 && _demoFrames % 300 == 0)
        {
            // Progress for the run log: builders' orders and terraform orders.
            var builders = Current.Constructors.Select(u => $"{u.Id}:{u.Order}@{u.Position.Cell}");
            var jobs = World.TerraformJobs.Select(j => $"{j.Kind} {j.Index}/{j.Cells.Count} ({j.Progress}/{j.TicksPerCell})");
            GD.Print($"{_demo} @{_demoFrames}: builders {string.Join(" ", builders)}; terraform {string.Join(", ", jobs)}");
        }

        if (_demoLegs.Count == 0 || _demoFrames < 10 || (_demoFrames - 10) % 40 != 0)
            return;
        var step = (_demoFrames - 10) / 40;
        if (step > _demoLegs.Count)
            return;
        if (step == 0)
        {
            Current = ReadSelection(); // physics frames can run before the HUD's frame update saw the demo selection
            switch (_demo)
            {
                case "works-bridge":
                    BeginBridge();
                    break;
                case "works-flatten":
                    BeginTerraform();
                    break;
                case "works-trench":
                    BeginTerraform();
                    BeginTerraform(); // the second press switches to trenches
                    break;
                default:
                    BeginWall();
                    break;
            }
        }
        else if (Mode == HudMode.Line && !ConfirmLine(keep: true))
        {
            GD.PushWarning($"{_demo}: line {step} not built: {_linePlan?.Problem}");
        }

        if (step == _demoLegs.Count)
        {
            CancelMode();
            return;
        }

        (_lineStart, _lineCursor) = _demoLegs[step];
        RefreshLinePlan(force: true);
        GD.Print($"{_demo}: line {step + 1}: {_linePlan?.Pieces.Count} pieces, {_linePlan?.Cost} CR, problem: {_linePlan?.Problem ?? "none"}");
    }

    private static (int X, int Y)? DemoCell(string name)
    {
        if (Arg(name) is not { } text || text.Split(',') is not [var x, var y] || !int.TryParse(x, out var cx) || !int.TryParse(y, out var cy))
            return null;
        return (cx, cy);
    }

    /// <summary>A wide bridge site near the builder: the nearest straight crossing with dry ends and only water between.</summary>
    private List<((int X, int Y) From, (int X, int Y) To)> FindBridgeSite(Unit builder)
    {
        if (builder.Stats.Builder?.Bridge is not { } set)
            return [];
        var (bx, by) = builder.Position.Cell;
        for (var radius = 2; radius <= 40; radius++)
        {
            for (var dy = -radius; dy <= radius; dy++)
            {
                for (var dx = -radius; dx <= radius; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != radius)
                        continue;
                    int x = bx + dx, y = by + dy;
                    foreach (var (sx, sy) in new[] { (1, 0), (0, 1) })
                    {
                        var length = 1;
                        while (length < 16 && World.Nav.IsWater(x + sx * length, y + sy * length))
                            length++;
                        if (length < 3 || length >= 16)
                            continue;
                        (int X, int Y) end = (x + sx * length, y + sy * length);
                        var plan = World.PlanBridge(Player, (x, y), end, set, wide: true, KnownSites);
                        var lanes = plan.Pieces.Count / (length + 1);
                        var middleIsWater = plan.Pieces.Skip(lanes).Take(plan.Pieces.Count - 2 * lanes).All(p => World.Nav.IsWater(p.X, p.Y));
                        if (plan.CanBuild && middleIsWater && World.Nav.IsPassable(x - sx, y - sy) && World.Nav.IsPassable(end.X + sx, end.Y + sy))
                            return [((x, y), end)];
                    }
                }
            }
        }

        return [];
    }

    /// <summary>The 5×5 area near the builder with the most steep or blocked ground that can be levelled completely.</summary>
    private List<((int X, int Y) From, (int X, int Y) To)> FindFlattenSite(Unit builder)
    {
        var (bx, by) = builder.Position.Cell;
        ((int X, int Y), (int X, int Y))? best = null;
        var bestScore = 0;
        for (var y = by - 20; y <= by + 20; y++)
        {
            for (var x = bx - 20; x <= bx + 20; x++)
            {
                var plan = World.PlanFlatten(Player, (x, y), (x + 4, y + 4), KnownSites);
                if (plan.Pieces.Count != 25 || plan.Pieces.Any(p => !p.Valid) || !World.Nav.IsPassable(x - 1, y + 2))
                    continue;
                var score = plan.Pieces.Count(p => World.Nav.TerrainCost(p.X, p.Y) != Simulation.Navigation.NavGrid.Normal);
                if (score > bestScore)
                    (best, bestScore) = (((x, y), (x + 4, y + 4)), score);
            }
        }

        return best is { } site ? [site] : [];
    }

    /// <summary>Free ground near the constructor for the demo's wall (or fence) lines, with room for the builders.</summary>
    private List<((int X, int Y) From, (int X, int Y) To)> FindWallSite(string demo, Unit constructor)
    {
        var blueprint = demo == "works-fence" ? LaserFence : constructor.Stats.Builder?.Wall;
        if (blueprint == null && demo != "works-trench")
            return [];
        bool Open((int X, int Y) c) => demo == "works-trench"
            ? World.PlanTrench(Player, c, c, KnownSites).Pieces is [{ Valid: true }]
            : World.PlanWall(Player, c, c, blueprint!, KnownSites).Pieces is [{ Valid: true }];
        var (cx, cy) = constructor.Position.Cell;
        for (var radius = 4; radius <= 30; radius++)
        {
            for (var dy = -radius; dy <= radius; dy++)
            {
                for (var dx = -radius; dx <= radius; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != radius)
                        continue;
                    var legs = DemoLegs(demo, (cx + dx, cy + dy), (cx + dx + 9, cy + dy), (cx, cy));
                    var cells = legs.SelectMany(l => SimWorld.WorksLine(l.From, l.To, axisOnly: false, SimWorld.MaxWorksLength)).ToHashSet();
                    // Every cell open, with open ground around the shape so the builders can reach it.
                    var clear = cells.All(Open) &&
                                cells.All(c => Neighbours(c).All(n => cells.Contains(n) || World.Nav.IsPassable(n.X, n.Y)));
                    if (clear)
                        return legs;
                }
            }
        }

        return [];

        static IEnumerable<(int X, int Y)> Neighbours((int X, int Y) c) => [(c.X + 1, c.Y), (c.X - 1, c.Y), (c.X, c.Y + 1), (c.X, c.Y - 1)];
    }
}
