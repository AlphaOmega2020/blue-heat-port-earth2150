using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The platoons tab of the tray (issue #10; the original has one, "translateTabPlatoons*"): one tile per platoon of the player in
/// the order of the select-platoon keys (Alt+1..0), showing the banner colour, the name, the number of members, the type and the
/// movement mode and the health of the weakest member. Left click selects the platoon (Shift adds; a second click looks at it),
/// right click looks at it. It opens with Alt+C, and by itself while the selection is made of whole platoons and nothing else
/// wants the tray.
/// </summary>
public partial class HudTray
{
    private readonly List<Platoon> _platoonList = [];

    private string PlatoonSignature()
    {
        PlatoonSelection.OwnPlatoons(Hud.World, Hud.Player, _platoonList);
        return string.Join(",", _platoonList.Select(p => $"{p.Id}/{p.Members.Count}/{p.Banner}.{p.Number}"));
    }

    private void BuildPlatoons()
    {
        SetTabs([]);
        _title.Text = Menu.MenuText.T("translateTabPlatoonsLong", "Züge");
        PlatoonSelection.OwnPlatoons(Hud.World, Hud.Player, _platoonList);
        _info.Text = _platoonList.Count == 0 ? UiText.L("Noch kein Zug gebildet") : UiText.P("{0} Zug", "{0} Züge", _platoonList.Count);
        for (var i = 0; i < _platoonList.Count; i++)
        {
            var id = _platoonList[i].Id;
            var index = i;
            var tile = new HudTile
            {
                Glyph = "platoon",
                Caption = HudCatalog.PlatoonName(Hud.Faction, _platoonList[i].Banner, _platoonList[i].Number),
                TooltipFactory = () => PlatoonTooltip(id),
            };
            tile.Activated += shift =>
            {
                if (Hud.World.FindPlatoon(id) is not { } platoon)
                    return;
                var alreadySelected = platoon.Members.All(m => Hud.Selection.SelectedIds.Contains(m.UnitId));
                if (alreadySelected && !shift)
                    Hud.Selection.CenterCameraOn(platoon.Members.Select(m => m.UnitId));
                else
                    Hud.Selection.SelectPlatoon(index, shift);
            };
            tile.Cancelled += () =>
            {
                if (Hud.World.FindPlatoon(id) is { } platoon)
                    Hud.Selection.CenterCameraOn(platoon.Members.Select(m => m.UnitId));
            };
            _grid.AddChild(tile);
            _items.Add(new Item { Tile = tile, Run = _ => { }, Update = () => UpdatePlatoonTile(tile, id) });
        }
    }

    private void UpdatePlatoonTile(HudTile tile, int id)
    {
        if (Hud.World.FindPlatoon(id) is not { } platoon)
            return;
        tile.Badge = platoon.Members.Count.ToString();
        tile.SubCaption = (platoon.Has(PlatoonFlags.HqDefense) ? Menu.MenuText.T("translateCommandPlatoonDefensive", "Defensiv", raw: true) : Menu.MenuText.T("translateCommandPlatoonNormal", "Normal", raw: true)) + " · " +
                          (platoon.MovementMode == PlatoonMovementMode.FollowEnemy ? Menu.MenuText.T("translateCommandStateFollowEnemy", "Verfolgen", raw: true) : Menu.MenuText.T("translateCommandStateHoldPosition", "Halten", raw: true));
        var selected = true;
        var weakest = 1f;
        foreach (var member in platoon.Members)
        {
            selected &= Hud.Selection.SelectedIds.Contains(member.UnitId);
            if (Hud.World.Find(member.UnitId) is { IsAlive: true } unit)
                weakest = Math.Min(weakest, unit.Hp / (float)Math.Max(unit.Stats.MaxHp, 1));
        }

        tile.Highlight = selected;
        tile.Progress = weakest;
        tile.Locked = false;
    }

    private Control PlatoonTooltip(int id)
    {
        if (Hud.World.FindPlatoon(id) is not { } platoon)
            return HudTooltip.Build("?", "", [], "");
        var kind = platoon.Kind switch
        {
            PlatoonKind.Air => UiText.L("Luft"),
            PlatoonKind.Naval => UiText.L("Wasser"),
            _ => UiText.L("Boden"),
        };
        var lines = new List<(string, string, Color?)>
        {
            (UiText.L("Einheiten"), platoon.Members.Count.ToString(), null),
            (UiText.L("Art"), kind, null),
            (UiText.L("Typ"), platoon.Has(PlatoonFlags.HqDefense) ? Menu.MenuText.T("translateCommandPlatoonDefensive", "Defensiv", raw: true) : Menu.MenuText.T("translateCommandPlatoonNormal", "Normal", raw: true), null),
            (UiText.L("Modus"), platoon.MovementMode == PlatoonMovementMode.FollowEnemy ? Menu.MenuText.T("translateCommandStateFollowEnemy", "Verfolgen", raw: true) : Menu.MenuText.T("translateCommandStateHoldPosition", "Halten", raw: true), null),
        };
        var index = _platoonList.FindIndex(p => p.Id == id);
        var key = index is >= 0 and < KeyActions.PlatoonKeyCount ? InputBindings.Label(KeyActions.SelectPlatoon(index + 1)) : "";
        var foot = UiText.L("Linksklick: auswählen (nochmal: Kamera dorthin) · Rechtsklick: Kamera dorthin") + (key.Length > 0 ? UiText.F(" · Taste: {0}", key) : "");
        return HudTooltip.Build(HudCatalog.PlatoonName(Hud.Faction, platoon.Banner, platoon.Number), "", lines, foot);
    }
}
