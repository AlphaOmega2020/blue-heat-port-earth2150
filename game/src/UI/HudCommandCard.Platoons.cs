using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The platoon block of the command card (issue #10): twelve smaller tiles under the nine commands, shown while the selection
/// holds a platoon or loose units that could join one. Slots keep fixed places: form, add, remove, disband / turn left, line,
/// square, turn right / type, movement mode, lights, walls. Type, mode and lights show what the first selected platoon has and
/// set the next value on every selected platoon. Captions and descriptions are the original's (language.lan), with the port's
/// own text where an install lacks the id; keys are the original's (Controls.KeyActions).
/// </summary>
public partial class HudCommandCard
{
    private sealed record PlatoonDef(Func<HudSelection, (string Glyph, string Caption)> Look, string? Hotkey, Func<string> Description,
        Func<HudSelection, bool> Available, Action Run, Func<HudSelection, bool>? Active = null);

    private PlatoonDef[] _platoonDefs = [];
    private readonly List<HudTile> _platoonTiles = [];
    private VBoxContainer _platoonBox = null!;

    private void BuildPlatoonBlock(VBoxContainer box)
    {
        static string T(string id, string fallback) => Menu.MenuText.T(id, fallback, raw: true);

        _platoonDefs =
        [
            new(s => ("platoon", T("translateCommandFormPlatoon", "Zug bilden")), KeyActions.PlatoonCreate,
                () => T("translateCommandFormPlatoonDescription", "Die ausgewählten Einheiten zu einem Zug zusammenfassen: Sie halten ihre Formation und führen Befehle gemeinsam aus."),
                s => s.Joinable.Count > 0 || s.Platoons.Count > 1, () => Hud.FormPlatoon()),
            new(s => ("platoon_add", T("translateCommandPlatoonAddUnit", "Einheit hinzufügen")), KeyActions.PlatoonAdd,
                () => T("translateCommandPlatoonAddUnitDescription", "Weitere Einheiten dem ausgewählten Zug hinzufügen."),
                s => s.Platoons.Count > 0, () => Hud.AddToPlatoon(), s => Hud.Mode == HudMode.PlatoonAdd),
            new(s => ("platoon_remove", T("translateCommandPlatoonRemoveUnit", "Einheit entfernen")), KeyActions.PlatoonRemove,
                () => T("translateCommandPlatoonRemoveUnitDescription", "Eine Einheit aus dem ausgewählten Zug nehmen."),
                s => s.Platoons.Count > 0, () => Hud.BeginRemoveFromPlatoon(), s => Hud.Mode == HudMode.PlatoonRemove),
            new(s => ("platoon_dispose", T("translateCommandPlatoonDispose", "Zug auflösen")), KeyActions.PlatoonDispose,
                () => T("translateCommandPlatoonDisposeDescription", "Den ausgewählten Zug auflösen; die Einheiten bleiben ausgewählt."),
                s => s.Platoons.Count > 0, () => Hud.DisposePlatoons()),

            new(s => ("platoon_left", T("translateCommandPlatoonTurnLeft", "Links drehen")), KeyActions.PlatoonRotateLeft,
                () => T("translateCommandPlatoonTurnLeftDescription", "Die Aufstellung des Zuges nach links drehen."),
                s => s.Platoons.Count > 0, () => Hud.RotatePlatoons(-64)),
            new(s => ("platoon_line", T("translateCommandPlatoonFormLine", "Linie")), KeyActions.PlatoonFormation,
                () => T("translateCommandPlatoonFormLineDescription", "Den Zug in einer Linie aufstellen."),
                s => s.Platoons.Count > 0, () => Hud.FormPlatoonLayout(PlatoonFormation.Line),
                s => s.Platoons.Count > 0 && PlatoonInfo.Formation(s.Platoons[0]) == PlatoonFormation.Line),
            new(s => ("platoon_square", T("translateCommandPlatoonFormSquare", "Quadrat")), KeyActions.PlatoonFormation,
                () => T("translateCommandPlatoonFormSquareDescription", "Den Zug im Quadrat aufstellen."),
                s => s.Platoons.Count > 0, () => Hud.FormPlatoonLayout(PlatoonFormation.Square),
                s => s.Platoons.Count > 0 && PlatoonInfo.Formation(s.Platoons[0]) == PlatoonFormation.Square),
            new(s => ("platoon_right", T("translateCommandPlatoonTurnRight", "Rechts drehen")), KeyActions.PlatoonRotateRight,
                () => T("translateCommandPlatoonTurnRightDescription", "Die Aufstellung des Zuges nach rechts drehen."),
                s => s.Platoons.Count > 0, () => Hud.RotatePlatoons(64)),

            new(s => s.Platoons.Count > 0 && s.Platoons[0].Has(PlatoonFlags.HqDefense)
                    ? ("platoon_defensive", T("translateCommandPlatoonDefensive", "Defensiv"))
                    : ("platoon_normal", T("translateCommandPlatoonNormal", "Normal")), null,
                () => T("translateCommandPlatoonTypeDescription", "Zugtyp: Ein defensiver Zug antwortet auf Bedrohungen an der Basis."),
                s => s.Platoons.Count > 0, () => Hud.CycleType(), s => s.Platoons.Count > 0 && s.Platoons[0].Has(PlatoonFlags.HqDefense)),
            new(s => s.Platoons.Count > 0 && s.Platoons[0].MovementMode == PlatoonMovementMode.FollowEnemy
                    ? ("platoon_follow", T("translateCommandStateFollowEnemy", "Verfolgen"))
                    : ("platoon_hold", T("translateCommandStateHoldPosition", "Halten")), null,
                () => UiText.L("Bewegungsmodus: Verfolgen – der Zug sucht und verfolgt Feinde selbst. Halten – er feuert nur von seiner Position aus."),
                s => s.Platoons.Count > 0, () => Hud.CycleMode(), s => s.Platoons.Count > 0 && s.Platoons[0].MovementMode == PlatoonMovementMode.FollowEnemy),
            new(s => ("platoon_lights", s.Platoons.Count > 0 && s.Platoons[0].Lights == PlatoonLights.On ? T("translateCommandStateLightsON", "Licht an")
                    : s.Platoons.Count > 0 && s.Platoons[0].Lights == PlatoonLights.Off ? T("translateCommandStateLightsOFF", "Licht aus")
                    : T("translateCommandStateLightsAUTO", "Licht auto")), null,
                () => UiText.L("Scheinwerfer des Zuges: automatisch, an oder aus."),
                s => s.Platoons.Count > 0, () => Hud.CycleLights(), s => s.Platoons.Count > 0 && s.Platoons[0].Lights != PlatoonLights.Auto),
            new(s => ("platoon_walls", UiText.L("Mauern")), null,
                () => UiText.L("Der Zug greift auch Mauern an (sonst werden sie nur auf Befehl beschossen)."),
                s => s.Platoons.Count > 0, () => Hud.ToggleWalls(), s => s.Platoons.Count > 0 && s.Platoons[0].Has(PlatoonFlags.TargetWalls)),
        ];

        _platoonBox = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        _platoonBox.AddThemeConstantOverride("separation", HudStyle.Px(6));
        box.AddChild(_platoonBox);
        var title = HudStyle.Label(Menu.MenuText.T("translateTabPlatoonsShort", "Zug"), 12, HudStyle.TextDim, HudStyle.Medium);
        title.Uppercase = true;
        _platoonBox.AddChild(title);
        var grid = new GridContainer { Columns = 4, MouseFilter = MouseFilterEnum.Ignore };
        grid.AddThemeConstantOverride("h_separation", HudStyle.Px(6));
        grid.AddThemeConstantOverride("v_separation", HudStyle.Px(6));
        _platoonBox.AddChild(grid);
        foreach (var def in _platoonDefs)
        {
            var tile = new HudTile { CustomMinimumSize = HudStyle.Px(52, 52), Disabled = true };
            tile.Activated += _ => def.Run();
            tile.TooltipFactory = () =>
            {
                var look = def.Look(Hud.Current);
                var key = def.Hotkey == null ? "" : InputBindings.Label(def.Hotkey);
                return HudTooltip.Build(look.Caption, def.Description(), [], key.Length > 0 ? UiText.F("Taste: {0}", key) : "");
            };
            grid.AddChild(tile);
            _platoonTiles.Add(tile);
        }
    }

    private void RefreshPlatoonBlock(HudSelection selection)
    {
        var show = Hud.HasPlatoonCommands(selection);
        _platoonBox.Visible = show;
        if (!show)
            return;
        for (var i = 0; i < _platoonDefs.Length; i++)
        {
            var def = _platoonDefs[i];
            var tile = _platoonTiles[i];
            var look = def.Look(selection);
            var available = def.Available(selection);
            tile.Glyph = look.Glyph;
            tile.Caption = look.Caption;
            tile.Hotkey = def.Hotkey == null ? "" : InputBindings.Label(def.Hotkey);
            tile.Disabled = !available;
            tile.Modulate = available ? Colors.White : new Color(1, 1, 1, 0.35f);
            tile.Highlight = available && def.Active?.Invoke(selection) == true;
        }
    }
}
