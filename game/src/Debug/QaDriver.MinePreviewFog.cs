using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// A part of the QA scenario "mines" (run with the fog on): the mine preview judges by what the player knows (GameHud.MinePreview,
/// Simulation.SiteKnowledge). On explored ground out of sight an enemy tank stands on a mine line and an enemy mine lies on it: the
/// preview keeps the tank's cell, which the simulation's own plan skips, and does not mark the mine; the player's own mine is marked;
/// land never explored gets no cell ("unexplored") and a click on it gives no order, with the toast that says why; a click on the hidden
/// tank's cell, which the map refuses, orders the mine without a refusal; a line over known land is ordered. With the fog off the tank's
/// cell drops out, as the map has it, and the enemy mine is still not marked, as the screen does not show it.
/// </summary>
public partial class QaDriver
{
    private async Task MinePreviewOutOfSight(Unit sapper, int enemy, Mine ownMine, string tankType)
    {
        if (sapper.Stats.Sapper is not { } laying)
        {
            Check("the minelayer has mines", false, sapper.TypeId);
            return;
        }

        // A line of six good cells on the map, far from the player's units (so out of their sight once the look is taken back).
        var own = _world.Units.Where(u => u.Owner == _player && u.IsAlive).Select(u => u.Position.Cell).ToList();
        var (sx, sy) = sapper.Position.Cell;
        (int X, int Y)? found = null;
        for (var r = 20; r <= 60 && found == null; r += 2)
        {
            for (var dy = -r; dy <= r && found == null; dy += 2)
            {
                for (var dx = -r; dx <= r && found == null; dx += 2)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                        continue;
                    (int X, int Y) start = (sx + dx, sy + dy);
                    if (!_world.Nav.InBounds(start.X, start.Y) || !_world.Nav.InBounds(start.X + 5, start.Y) ||
                        own.Any(c => Math.Max(Math.Abs(c.X - start.X - 2), Math.Abs(c.Y - start.Y)) < 18) ||
                        _world.PlanMines(sapper, MinePattern.Line, start, (start.X + 5, start.Y)).Count != 6)
                        continue;
                    found = start;
                }
            }
        }

        Check("a mine line on open ground far from the player's units", found != null, $"around {(sx, sy)}");
        if (found is not { } from)
            return;
        (int X, int Y) to = (from.X + 5, from.Y), tankCell = (from.X + 2, from.Y), mineCell = (from.X + 4, from.Y);
        _world.ScriptShowArea(1 << _player, tankCell.X, tankCell.Y, 5);
        await FastForward(() => _world.IsCellVisible(_player, to.X, to.Y), 5);
        _world.ScriptHideArea(1 << _player, tankCell.X, tankCell.Y);
        await FastForward(() => !_world.IsCellVisible(_player, from.X, from.Y) && !_world.IsCellVisible(_player, to.X, to.Y), 5);
        var tank = _world.SpawnUnit(tankType, enemy, FixVec2.CellCenter(tankCell.X, tankCell.Y), 0, RulesAdapter.ForBlueprint(tankType));
        var mine = _world.PlaceMine(Blank(laying.Mine), enemy, mineCell.X, mineCell.Y); // QaDriver.WatchedPlayer.cs: taken away again below
        try
        {
            await FastForward(() => false, 0.5);
            await Frames(3);

            _selection.Select([sapper.Id]);
            await Frames(3);
            Key(InputBindings.PrimaryKey(KeyActions.MineLine), ctrl: true);
            await Frames(3);
            Check("Ctrl+L starts a mine line again", _hud.Mode == HudMode.Mines && _hud.MinePattern == MinePattern.Line, $"mode {_hud.Mode}");
            var map = _world.PlanMines(sapper, MinePattern.Line, from, to);
            var preview = _hud.MinePreview(from, to);
            Check("an enemy tank out of sight does not shape the mine preview",
                _hud.KnownSites != null && !_world.IsVisibleTo(_player, tank) && !map.Contains(tankCell) && preview.Pieces.Count == 6 &&
                preview.Pieces.Any(p => (p.X, p.Y) == tankCell),
                $"map {map.Count} cells, preview {Cells(preview)}, tank seen {_world.IsVisibleTo(_player, tank)}");
            Check("an enemy mine the player does not see is not marked",
                mine != null && !_world.IsMineVisibleTo(_player, mine) && preview.Pieces.Any(p => (p.X, p.Y) == mineCell && p.Valid), Cells(preview));
            var mined = _hud.MinePreview((ownMine.X, ownMine.Y), (ownMine.X, ownMine.Y));
            Check("the player's own mine is marked", mined.Pieces is [{ Valid: false }], Cells(mined));

            (int X, int Y)? mist = null;
            for (var y = 4; y < _world.Nav.Height - 4 && mist == null; y += 3)
            {
                for (var x = 4; x < _world.Nav.Width - 4 && mist == null; x += 3)
                {
                    if (!_world.IsExplored(_player, x, y) && _world.PlanMines(sapper, MinePattern.Line, (x, y), (x, y)).Count == 1)
                        mist = (x, y);
                }
            }

            var unexplored = mist is { } m ? _hud.MinePreview(m, m) : null;
            Check("land never explored gets no mine", unexplored is { Pieces.Count: 0, Problem: "unexplored" },
                mist is { } c ? $"{c}: {unexplored?.Problem ?? "ok"}, {unexplored?.Pieces.Count} cells" : "no unexplored cell");

            // The click judges by what the player knows too: land never explored takes no order and says why; a line over known land is ordered.
            if (mist is { } blind)
            {
                await CancelMode();
                _orders.Clear();
                Key(InputBindings.PrimaryKey(KeyActions.LayMine), ctrl: true);
                await Frames(3);
                var started = _hud.Mode == HudMode.Mines && _hud.MinePattern == MinePattern.Point;
                LookCell(blind.X, blind.Y, 16);
                await Frames(4);
                await Click(CellScreen(blind.X, blind.Y));
                Check("a click on land never explored gives no mine order and says why",
                    started && !_orders.OfType<LayMinesCommand>().Any() && ToastTexts().Contains(UiText.L("Gelände noch unerforscht")),
                    $"mode started {started}, {OrderNames()}, toasts: {string.Join(" | ", ToastTexts())}");
            }

            // The other half: the hidden tank's cell, which the map refuses and the player knows as free, takes the order without the refusal
            // toast (before #171 the click judged by the map, refused it and so gave the tank away).
            await CancelMode();
            _orders.Clear();
            var refused = UiText.L("Hier können keine Minen gelegt werden");
            var before = ToastTexts().Count(t => t == refused);
            Key(InputBindings.PrimaryKey(KeyActions.LayMine), ctrl: true);
            await Frames(3);
            var pointMode = _hud.Mode == HudMode.Mines && _hud.MinePattern == MinePattern.Point;
            LookCell(tankCell.X, tankCell.Y, 16);
            await Frames(4);
            await Click(CellScreen(tankCell.X, tankCell.Y));
            var points = _orders.OfType<LayMinesCommand>().ToList();
            var mapRefuses = _world.PlanMines(sapper, MinePattern.Point, tankCell, tankCell).Count == 0;
            Check("a click on a hidden enemy's cell the player knows as free orders the mine and gives nothing away",
                pointMode && mapRefuses && !_world.IsVisibleTo(_player, tank) &&
                points is [{ Pattern: MinePattern.Point } point] && (point.X1, point.Y1) == tankCell &&
                ToastTexts().Count(t => t == refused) == before,
                $"mode started {pointMode}, map refuses {mapRefuses}, tank seen {_world.IsVisibleTo(_player, tank)}, {OrderNames()}, toasts: {string.Join(" | ", ToastTexts())}");
            _world.Issue(new StopCommand(_player, [sapper.Id]));

            await CancelMode();
            _orders.Clear();
            Key(InputBindings.PrimaryKey(KeyActions.MineLine), ctrl: true);
            await Frames(3);
            LookCell((from.X + to.X) / 2, from.Y, 20);
            await Frames(4);
            await Click(CellScreen(from.X, from.Y));
            await Click(CellScreen(to.X, to.Y));
            var lines = _orders.OfType<LayMinesCommand>().ToList();
            Check("a line over land the player knows is ordered once",
                lines is [{ Pattern: MinePattern.Line } order] &&
                (order.X1, order.Y1, order.X2, order.Y2) == (from.X, from.Y, to.X, to.Y),
                OrderNames());
            _world.Issue(new StopCommand(_player, [sapper.Id]));

            FogOfWar.Enabled = false;
            await Frames(2);
            var live = _hud.MinePreview(from, to);
            Check("without the fog the preview reads the map, and still keeps the enemy's mine from the player",
                _hud.KnownSites == null && live.Pieces.Select(p => (p.X, p.Y)).SequenceEqual(map) && live.Pieces.Any(p => (p.X, p.Y) == mineCell && p.Valid),
                Cells(live));
            FogOfWar.Enabled = true;
        }
        finally
        {
            // A refused line click leaves the start set: the first Esc drops it, the second ends the mode (CancelMode sends none with the mode off: Esc then would open the pause menu).
            for (var i = 0; i < 2; i++)
                await CancelMode();
            _world.ScriptRemoveUnit(tank.Id);
            if (mine != null)
                Check("the check's mine is gone again", await SetOff(_world, mine, _player));
        }

        static string Cells(WorksPlan plan) => string.Join(" ", plan.Pieces.Select(p => $"{(p.X, p.Y)}{(p.Valid ? "" : "x")}")) + $" ({plan.Problem ?? "ok"})";
    }
}
