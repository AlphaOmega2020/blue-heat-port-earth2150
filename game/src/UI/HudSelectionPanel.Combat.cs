using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Combat status of the selected unit (see docs/formats/PAR.md, "Combat model"): shield bar ("Energieschild"), laser
/// heat ("Temp: %d C"), disabled electronics ("Gelähmt" with the time left) and, per weapon, the battery charge of energy
/// weapons or the ammunition with the resupply countdown. Texts use the original language.lan ids where they exist.
/// </summary>
public partial class HudSelectionPanel
{
    /// <summary>Status text of a unit whose electronics an ion or electro hit disabled (no .lan text exists).</summary>
    public static string DisabledText => UiText.L("Gelähmt");
    public static readonly Color DisabledColor = new(0.45f, 0.75f, 1f);
    public static readonly Color ShieldColor = new(0.3f, 0.58f, 1f);

    /// <summary>"Energieschild 400 / 600" bar under the hull bar.</summary>
    private Control BuildShieldBar(Unit unit)
    {
        var bar = new HudBar { CustomMinimumSize = new Vector2(0, HudStyle.Px(13)), FillColor = ShieldColor };
        var name = Menu.MenuText.T("translateOptionsSelectionPowerShield", "Energieschild");
        bar.TooltipText = unit.ShieldGenerator is { } generator ? HudCatalog.Name(generator.Id) : "";
        _updaters.Add(() =>
        {
            bar.Value = unit.MaxShield > 0 ? (float)unit.Shield / unit.MaxShield : 0;
            bar.Caption = $"{name} {HudStyle.Number(unit.Shield)} / {HudStyle.Number(unit.MaxShield)}";
        });
        return bar;
    }

    /// <summary>Tooltip lines of a group in the multi-selection: count, hull, shield (when fitted) and how many are disabled.</summary>
    private static List<(string, string, Color?)> GroupLines(IReadOnlyList<Unit> units)
    {
        var lines = new List<(string, string, Color?)>
        {
            (UiText.L("Anzahl"), units.Count.ToString(), null),
            ("HP", $"{HudStyle.Number(units.Sum(u => u.Hp))} / {HudStyle.Number(units.Sum(u => u.Stats.MaxHp))}", null),
        };
        if (units.Sum(u => u.MaxShield) is var shieldMax and > 0)
            lines.Add((Menu.MenuText.T("translateOptionsSelectionPowerShield", "Energieschild"), $"{HudStyle.Number(units.Sum(u => u.Shield))} / {HudStyle.Number(shieldMax)}", ShieldColor));
        if (units.Count(u => u.IsDisabled) is var disabled and > 0)
            lines.Add((DisabledText, disabled.ToString(), DisabledColor));
        return lines;
    }

    /// <summary>
    /// Laser heat ("Temp: 45 C"), shown while the unit is heated above the air's warmth (SimWorld.BaseHeat); amber, then
    /// red near its calorific capacity.
    /// </summary>
    private Control BuildHeatLabel(Unit unit)
    {
        var format = Menu.MenuText.T("translateTemperatureFormat", "Temp: %d C", raw: true);
        var label = HudStyle.Label("", 14, HudStyle.Warn, HudStyle.Medium);
        label.MouseFilter = MouseFilterEnum.Stop;
        label.TooltipText = UiText.F("Temperatur: explodiert bei {0}", unit.Stats.CalorificCapacity);
        var shown = -1;
        _updaters.Add(() =>
        {
            var heat = unit.Temperature;
            var heated = heat > unit.UntouchedHeat; // above what the unit holds without lasers
            label.Visible = heated;
            if (heat == shown || !heated)
                return;
            shown = heat;
            label.Text = format.Replace("%d", heat.ToString()) + $" / {unit.Stats.CalorificCapacity}";
            var ratio = (float)heat / Math.Max(unit.Stats.CalorificCapacity, 1);
            label.AddThemeColorOverride("font_color", ratio >= 0.7f ? HudStyle.Bad : HudStyle.Warn);
        });
        return label;
    }

    /// <summary>The weapon runs dry: an energy battery, or ammunition that supply refills (or the timed refill).</summary>
    private static bool HasSupply(WeaponStats weapon) => weapon.Regenerates || weapon.NeedsSupply || weapon.ReloadDelay > 0;

    private static string WeaponSupplyTooltip(WeaponStats weapon)
    {
        var seconds = weapon.ReloadDelay / (float)SimWorld.TicksPerSecond;
        if (weapon.Regenerates)
            return UiText.P("\nBatterie: {0} Ladung, 1 je {1:0.##} s", "\nBatterie: {0} Ladungen, 1 je {1:0.##} s", weapon.MagazineSize, weapon.MagazineSize, seconds);
        var ammo = Menu.MenuText.T("translateConstructorAmmo", "Munition: %d", raw: true).Replace("%d", weapon.MagazineSize.ToString());
        if (weapon.NeedsSupply)
            return UiText.F("\n{0}, Nachschub: Versorgungstransporter", ammo);
        return weapon.ReloadDelay > 0 ? UiText.F("\n{0}, dann {1:0} s Nachladen", ammo, seconds) : "";
    }

    /// <summary>
    /// Battery charge ("Ladung 12/16") or ammunition ("Munition: 3/5"; "Nachladen 24 s" during the resupply pause) of the
    /// weapons of one type.
    /// </summary>
    private Control BuildSupplyChip(IReadOnlyList<WeaponState> weapons)
    {
        var chip = HudChip.Create("");
        var label = chip.GetChild<Label>(0);
        var stats = weapons[0].Stats;
        var ammoFormat = Menu.MenuText.T("translateConstructorAmmo", "Munition: %d", raw: true);
        var reload = Menu.MenuText.T("translateCommandGetSupply", "Nachladen");
        var shownText = "";
        _updaters.Add(() =>
        {
            int ammo = 0, max = 0, pause = 0;
            var hasSalvo = false;
            foreach (var weapon in weapons)
            {
                ammo += weapon.Ammo;
                max += weapon.Stats.MagazineSize;
                // The original fires whole salvos only: rounds short of one are as good as none (SimWorld.LacksSalvo).
                if (weapon.Stats.NeedsSupply && !SimWorld.LacksSalvo(weapon))
                    hasSalvo = true;
                // Timed refill (CombatTuning.AmmoFallback): an emptied magazine refills at once, the weapon held back until then.
                if (!stats.Regenerates && weapon.Cooldown > weapon.Stats.ShootDelay)
                    pause = Math.Max(pause, weapon.Cooldown);
            }

            string text;
            Color color;
            if (pause > 0)
            {
                text = $"{reload} {Mathf.CeilToInt(pause / (float)SimWorld.TicksPerSecond)} s";
                color = HudStyle.Warn;
            }
            else if (stats.Regenerates)
            {
                text = UiText.F("Ladung {0}/{1}", ammo, max);
                color = ammo == 0 ? HudStyle.Warn : HudStyle.Power;
            }
            else
            {
                // Supply refills ammunition weapons (SimWorld.Support); an empty one cannot fire until it arrives.
                var empty = ammo == 0 || (stats.NeedsSupply && !hasSalvo);
                text = ammoFormat.Replace("%d", $"{ammo}/{max}") + (empty ? UiText.L(" – leer") : "");
                color = empty ? HudStyle.Bad : ammo * 4 <= max ? HudStyle.Warn : HudStyle.TextDim;
            }

            if (text == shownText)
                return;
            shownText = text;
            label.Text = text;
            label.AddThemeColorOverride("font_color", color);
        });
        return chip;
    }
}
