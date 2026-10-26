using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The platoons tab of the panel (issue #10; the original's fifth tab, "translateTabPlatoons*", Alt+C): one tile per platoon of
/// the player by their numbers (PlatoonNumbers; the keys Alt+1..0 select by number), showing the name (banner and number), the number of members,
/// the type and the movement mode and the health of the weakest member. Left click selects the platoon (Shift adds), right
/// click looks at its leader.
/// </summary>
public partial class HudRoster
{
    private readonly List<Platoon> _platoonList = [];

    private List<Entry> PlatoonEntries()
    {
        Hud.Selection.Numbers.Update(Hud.World, Hud.Player);
        Hud.Selection.Numbers.Sorted(Hud.World, Hud.Player, _platoonList);
        var entries = new List<Entry>(_platoonList.Count);
        foreach (var platoon in _platoonList)
        {
            var members = platoon.Members.Select(m => Hud.World.Find(m.UnitId)).Where(u => u is { IsAlive: true }).Cast<Unit>().ToList();
            if (members.Count == 0)
                continue;
            entries.Add(new Entry($"p{platoon.Id}", HudCatalog.PlatoonName(Hud.Faction, platoon.Banner, platoon.Number), members[0].TypeId, members, PlatoonTypeAndMode(platoon)));
        }

        return entries;
    }

    private static string PlatoonTypeAndMode(Platoon platoon) =>
        PlatoonTypeText(platoon) + " · " + PlatoonModeText(platoon);

    internal static string PlatoonTypeText(Platoon platoon) => platoon.Has(PlatoonFlags.HqDefense)
        ? Menu.MenuText.T("translateCommandPlatoonDefensive", "Defensiv", raw: true)
        : Menu.MenuText.T("translateCommandPlatoonNormal", "Normal", raw: true);

    internal static string PlatoonModeText(Platoon platoon) => platoon.MovementMode == PlatoonMovementMode.FollowEnemy
        ? Menu.MenuText.T("translateCommandStateFollowEnemy", "Verfolgen", raw: true)
        : Menu.MenuText.T("translateCommandStateHoldPosition", "Halten", raw: true);

    private Control PlatoonTooltip(Entry entry)
    {
        var id = int.Parse(entry.Key[1..], System.Globalization.CultureInfo.InvariantCulture);
        if (Hud.World.FindPlatoon(id) is not { } platoon)
            return HudTooltip.Build(entry.Name, "", [], "");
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
            (UiText.L("Typ"), PlatoonTypeText(platoon), null),
            (UiText.L("Modus"), PlatoonModeText(platoon), null),
        };
        var number = Hud.Selection.Numbers.NumberOf(id);
        var key = number is >= 1 and <= KeyActions.PlatoonKeyCount ? InputBindings.Label(KeyActions.SelectPlatoon(number)) : "";
        var foot = UiText.L("Linksklick: wählen · Rechtsklick: hinspringen") + (key.Length > 0 ? UiText.F(" · Taste: {0}", key) : "");
        return HudTooltip.Build(entry.Name, "", lines, foot);
    }
}
