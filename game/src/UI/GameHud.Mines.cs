using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Minelayer commands (Simulation SimWorld.Mines) in <see cref="HudMode.Mines"/>: "Mine legen" (the original's AddPoint:
/// click cells, each joins the points the minelayers work through; Shift keeps the mode), "Minenfeld" (drag a rectangle;
/// pressing the button or key again switches between the original's "Minenlegen100%", "50%" and "25%") and "Minenlinie"
/// (click or drag from start to end). A preview shows the cells in the order the first minelayer would mine them (the
/// 25 % field every cell it may pick), with the original mine model. Right click / Esc first drops the start, then
/// leaves. Keys: Controls.KeyActions LayMine (Ctrl+M; the original's M), MineField (Ctrl+F) and MineLine (Ctrl+L).
/// </summary>
public partial class GameHud
{
    /// <summary>Most cells the preview shows (a large field would otherwise load hundreds of models).</summary>
    private const int MinePreviewLimit = 160;

    private MinePattern _minePattern;
    private (int X, int Y)? _mineStart;
    private (int X, int Y) _mineCursor;
    private bool _mineDragging;
    private string _mineHint = "";
    private WorksGhost? _mineGhost;
    private readonly List<WorksPiece> _minePieces = [];

    /// <summary>The pattern of the current mine mode (meaningful while <see cref="HudMode.Mines"/> is on).</summary>
    public MinePattern MinePattern => _minePattern;

    /// <summary>Starts a mine mode; "Minenfeld" again while in a field switches between 100 %, 50 % and 25 %.</summary>
    public void BeginMines(MinePattern pattern)
    {
        if (Current.Minelayers.Count == 0)
            return;
        if (pattern is MinePattern.Close or MinePattern.Medium or MinePattern.Far && Mode == HudMode.Mines &&
            _minePattern is MinePattern.Close or MinePattern.Medium or MinePattern.Far)
        {
            _minePattern = _minePattern switch
            {
                MinePattern.Close => MinePattern.Medium,
                MinePattern.Medium => MinePattern.Far,
                _ => MinePattern.Close,
            };
            PlayClick();
            UpdateMinePreview(force: true);
            return;
        }

        EnterMode(HudMode.Mines);
        _minePattern = pattern;
        _mineStart = null;
        _mineDragging = false;
        if (_mineGhost == null)
        {
            _mineGhost = new WorksGhost { Name = "MineGhost", World = World, Terrain = Terrain, Height = View.HeightSampler };
            _worldRoot.AddChild(_mineGhost);
        }

        UpdateMinePreview(force: true);
    }

    /// <summary>"Minenfeld": a field of every cell first (the button cycles the patterns, see <see cref="BeginMines"/>).</summary>
    public void BeginMineField() => BeginMines(MinePattern.Close);

    private void EndMines()
    {
        _mineStart = null;
        _mineDragging = false;
        _mineGhost?.End();
    }

    /// <summary>The original's command names (language.lan), the port's for the field.</summary>
    private static string MinePatternName(MinePattern pattern) => pattern switch
    {
        MinePattern.Close => Menu.MenuText.T("translateCommandMineClose", "Minenlegen 100%", raw: true),
        MinePattern.Medium => Menu.MenuText.T("translateCommandMineMedium", "Minenlegen 50%", raw: true),
        MinePattern.Far => Menu.MenuText.T("translateCommandMineFar", "Minenlegen 25%", raw: true),
        MinePattern.Line => Menu.MenuText.T("translateCommandMineLine", "Minenlinie", raw: true),
        _ => Menu.MenuText.T("translateCommandAddPoint", "Mine legen", raw: true),
    };

    /// <summary>Follows the mouse (not in capture runs) and refreshes the preview and the hint.</summary>
    private void UpdateMinePreview(bool force = false)
    {
        if (Mode != HudMode.Mines || _mineGhost == null)
            return;
        if (!RunFlags.Capture && PickGround(GetViewport().GetMousePosition()) is { } point)
            _mineCursor = (Mathf.FloorToInt(point.X), Mathf.FloorToInt(point.Z));
        var plan = MinePreview(_mineStart ?? _mineCursor, _mineCursor);
        _mineGhost.Show(plan, _mineCursor, Player);

        var hint = MineHint(plan.Pieces.Count);
        if (force || hint != _mineHint)
        {
            _mineHint = hint;
            UpdateHint();
        }
    }

    /// <summary>
    /// The preview of the current mine mode from <paramref name="from"/> to <paramref name="to"/> (QA asks it too): the cells the first
    /// selected minelayer would mine, in its order, judged by what the player knows of the map (GameHud.KnownSites.cs) and with the
    /// mines the player sees marked; the simulation plans the order itself again, by the map as it is. The plan's pieces list is
    /// reused: it holds until the next call.
    /// </summary>
    internal WorksPlan MinePreview((int X, int Y) from, (int X, int Y) to)
    {
        var sapper = Current.Minelayers.Count > 0 ? Current.Minelayers[0] : null;
        var known = KnownSites;
        IReadOnlyList<(int X, int Y)> cells = sapper == null
            ? []
            : World.PlanMines(sapper, _minePattern, from, to, LayerView.ActiveLayer, MinePreviewLimit, known);
        var type = sapper?.Stats.Sapper?.Mine.Id ?? "EDMINE";
        _minePieces.Clear();
        for (var i = 0; i < cells.Count; i++)
            _minePieces.Add(new WorksPiece(type, cells[i].X, cells[i].Y, 0, !MineShownAt(cells[i].X, cells[i].Y, LayerView.ActiveLayer)));
        return new WorksPlan(WorksKind.Flatten, _minePieces, 0, cells.Count == 0 ? MineProblem(to, known) : null);
    }

    /// <summary>
    /// Whether the player sees a mine on the cell, as World.MinePresenter shows them: their own and their allies', and enemy mines a
    /// minelayer uncovered (with the fog of war off too); every side's while a replay shows the whole map. A cell with one is
    /// marked, as the minelayer skips it when it gets there; a mine the player does not see is not.
    /// </summary>
    private bool MineShownAt(int x, int y, int layer) =>
        World.MineAt(x, y, layer) is { } mine && (View.Fog?.Watched is not { } watched || World.IsMineVisibleTo(watched, mine));

    /// <summary>Why no cell can be mined: the cursor on land the player never explored (only under the fog), or nothing good there.</summary>
    private string MineProblem((int X, int Y) cursor, SiteKnowledge? known) =>
        known != null && World.Nav.InBounds(cursor.X, cursor.Y) && !known.IsExplored(cursor.X, cursor.Y, LayerView.ActiveLayer) ? "unexplored" : "site blocked";

    private string MineHint(int cells)
    {
        var onBoard = Current.Minelayers.Sum(u => u.Mines);
        var status = _minePattern switch
        {
            MinePattern.Point => UiText.L("Linksklick: Mine hierhin (Shift: weitere Felder)"),
            _ when _mineStart == null => _minePattern == MinePattern.Line ? UiText.L("Linksklick: Anfang setzen") : UiText.L("Linksklick: erste Ecke setzen"),
            MinePattern.Line => UiText.L("Linksklick: Ende setzen (oder ziehen)"),
            _ => UiText.L("Linksklick: gegenüberliegende Ecke (oder ziehen)"),
        };
        var size = _mineStart == null && _minePattern != MinePattern.Point ? "" : ": " + UiText.P("{0} Feld", "{0} Felder", cells);
        var toggle = _minePattern is MinePattern.Close or MinePattern.Medium or MinePattern.Far &&
                     InputBindings.Label(KeyActions.MineField) is var key
            ? key.Length > 0 ? UiText.F("   ·   {0}: 100 / 50 / 25 %", key) : UiText.L("   ·   Schaltfläche nochmal: 100 / 50 / 25 %")
            : "";
        return UiText.F("{0}{1}   ·   {2}   ·   {3}{4}   ·   Rechtsklick / Esc: abbrechen", MinePatternName(_minePattern), size, status,
            UiText.F("Minen an Bord: {0}", onBoard), toggle);
    }

    /// <summary>Mouse and keys in mine mode (before GameHud's generic modal handling).</summary>
    private bool OnMineInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } press:
                MineCursorTo(press.Position);
                if (_minePattern == MinePattern.Point)
                {
                    ConfirmMines(_mineCursor, _mineCursor, press.ShiftPressed);
                }
                else if (_mineStart == null)
                {
                    _mineStart = _mineCursor;
                    _mineDragging = true;
                    UpdateMinePreview(force: true);
                }
                else
                {
                    ConfirmMines(_mineStart.Value, _mineCursor, press.ShiftPressed);
                }

                return true;

            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } release:
                if (_mineDragging)
                {
                    _mineDragging = false;
                    MineCursorTo(release.Position);
                    if (_mineStart is { } start && _mineCursor != start)
                        ConfirmMines(start, _mineCursor, release.ShiftPressed);
                }

                return true;

            case InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true }:
            case InputEventKey { Pressed: true, Echo: false, PhysicalKeycode: Key.Escape }:
                if (_mineStart != null)
                {
                    _mineStart = null;
                    _mineDragging = false;
                    UpdateMinePreview(force: true);
                }
                else
                {
                    CancelMode();
                }

                return true;

            case InputEventKey { Pressed: true, Echo: false } key when InputBindings.Is(KeyActions.MineField, key):
                BeginMineField();
                return true;
        }

        return false;
    }

    private void MineCursorTo(Vector2 screen)
    {
        if (PickGround(screen) is { } point)
            _mineCursor = (Mathf.FloorToInt(point.X), Mathf.FloorToInt(point.Z));
    }

    /// <summary>Issues the mine order to every selected minelayer; Shift keeps the mode.</summary>
    private void ConfirmMines((int X, int Y) from, (int X, int Y) to, bool keep)
    {
        var sappers = Current.Minelayers.Select(u => u.Id).ToList();
        if (sappers.Count == 0)
        {
            CancelMode();
            return;
        }

        // As the preview shows it, by what the player knows (the order itself is decided by the map).
        var known = KnownSites;
        if (World.PlanMines(Current.Minelayers[0], _minePattern, from, to, LayerView.ActiveLayer, 1, known).Count == 0)
        {
            Toast(MineProblem(to, known) == "unexplored" ? RejectionText("unexplored") : UiText.L("Hier können keine Minen gelegt werden"), HudStyle.Bad);
            return;
        }

        Selection.IssueOrder(new LayMinesCommand(Player, sappers, _minePattern, from.X, from.Y, to.X, to.Y, LayerView.ActiveLayer));
        MoveMarker.Spawn(View, new Vector3(to.X + 0.5f, View.HeightSampler(to.X + 0.5f, to.Y + 0.5f), to.Y + 0.5f), HudStyle.Accent);
        PlayClick();
        if (Current.Minelayers.All(u => u.Mines == 0))
            Toast(UiText.L("Keine Minen an Bord: Munition anfordern"), HudStyle.Warn);
        if (!keep)
        {
            CancelMode();
            return;
        }

        _mineStart = null;
        _mineDragging = false;
        UpdateMinePreview(force: true);
    }

    private bool HandleMineKey(InputEventKey key)
    {
        if (Current.Minelayers.Count == 0)
            return false;
        if (InputBindings.Is(KeyActions.LayMine, key))
            BeginMines(MinePattern.Point);
        else if (InputBindings.Is(KeyActions.MineField, key))
            BeginMineField();
        else if (InputBindings.Is(KeyActions.MineLine, key))
            BeginMines(MinePattern.Line);
        else
            return false;
        return true;
    }
}
