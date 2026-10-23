using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Experience in the unit info (Simulation SimWorld.Experience): "Stufe 3 · 14 Abschüsse", gold for the unit's own
/// level and light blue while a banner adds to it (the health bar's rank pips use the same colours); the tooltip lists
/// what the level gives (the rules'
/// EXPERIENCE_PARAMn), the kills the next level needs, and the banner. The original's statistics call the levels
/// "Erfahrungsstufe" (translateStatisticsExperience).
/// </summary>
public partial class HudSelectionPanel
{
    private static readonly Color RankGold = new(1f, 0.78f, 0.22f);
    private static readonly Color RankBanner = new(0.5f, 0.82f, 1f);

    private Control BuildExperienceChip(Unit unit)
    {
        var chip = HudChip.Create("", RankGold, " ");
        var label = chip.GetChild<Label>(0);
        var shown = (-1, -1, -1);
        _updaters.Add(() =>
        {
            var key = (unit.ExperienceLevel, unit.EffectiveLevel, unit.Kills);
            if (key == shown)
                return;
            shown = key;
            label.Text = UiText.F("Stufe {0}", unit.EffectiveLevel) + (unit.Kills > 0 ? "  ·  " + UiText.P("{0} Abschuss", "{0} Abschüsse", unit.Kills) : "");
            label.AddThemeColorOverride("font_color", unit.EffectiveLevel > unit.ExperienceLevel ? RankBanner : unit.EffectiveLevel > 0 ? RankGold : HudStyle.TextDim);
            chip.TooltipText = ExperienceTooltip(unit);
        });
        return chip;
    }

    private string ExperienceTooltip(Unit unit)
    {
        var bonus = Hud.World.BonusOf(unit.EffectiveLevel);
        var hp = Hud.World.BonusOf(unit.ExperienceLevel).HpPercent;
        var lines = new List<string>
        {
            Menu.MenuText.T("translateStatisticsExperience", "Erfahrungsstufe", raw: true) + $": {unit.EffectiveLevel}",
            UiText.F("Schaden +{0} %, Schussfolge −{1} %, Trefferpunkte +{2} %", bonus.DamagePercent, bonus.ShootDelayPercent, hp),
            UiText.F("Reichweite +{0}, Sicht +{1} Stufe, Bewegung −{2} Takte je Feld", bonus.RangeCells, bonus.SightLevels, bonus.MoveDelay),
        };
        lines.Add(Experience.KillsForLevel(unit.ExperienceLevel) is { } next
            ? UiText.F("Nächste Stufe nach {0} Abschüssen ({1} bisher)", next, unit.Kills)
            : UiText.F("Höchste Stufe ({0} Abschüsse)", unit.Kills));
        if (unit.EffectiveLevel > unit.ExperienceLevel)
            lines.Add(UiText.F("Banner in der Nähe: +{0} Stufen (nicht für Trefferpunkte)", unit.EffectiveLevel - unit.ExperienceLevel));
        return string.Join("\n", lines);
    }
}
