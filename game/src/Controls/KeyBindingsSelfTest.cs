using Earth2150.Core;
using Earth2150.Menu;
using Godot;

namespace Earth2150.Controls;

/// <summary>
/// Headless check of the live hotkey path (<c>res://scenes/Menu.tscn -- --keys-selftest --no-save</c>): the [keys]
/// section through a real ConfigFile, key events against rebound actions, the InputMap mirror of the camera keys,
/// suspension, labels, and that --no-save writes nothing. Prints <c>KEYS PASS|FAIL</c> lines and
/// <c>KEYS SELFTEST ok=N failed=M</c>; the bindings are restored to the loaded settings afterwards.
/// </summary>
public static class KeyBindingsSelfTest
{
    public static bool Run()
    {
        int ok = 0, failed = 0;
        void Check(string name, bool pass, string detail = "")
        {
            if (pass)
                ok++;
            else
                failed++;
            GD.Print($"KEYS {(pass ? "PASS" : "FAIL")} {name}{(detail.Length > 0 ? $" ({detail})" : "")}");
        }

        GameSettings.EnsureLoaded();
        var map = InputBindings.Map;
        var before = new ConfigFile();
        InputBindings.Save(before);

        try
        {
            map.ResetAll();
            InputBindings.NotifyChanged();
            Check("defaults without conflicts", map.AllConflicts().Count == 0, string.Join(", ", map.AllConflicts().Select(c => $"{c.A}/{c.B}:{c.Chord}")));
            Check("default stop on physical Z", Press(KeyActions.Stop, Key.Z));
            Check("default label", InputBindings.Label(KeyActions.Stop).Length > 0, $"stop shows '{InputBindings.Label(KeyActions.Stop)}'");

            // Rebind: Stop and Attack swapped, quick save on Ctrl+S, camera forward only on ↑, a lone-modifier fast key.
            map.Assign(KeyActions.Stop, 0, new KeyChord(Key.X), KeyBindingMap.Resolution.Swap);
            map.Set(KeyActions.QuickSave, 0, new KeyChord(Key.S, KeyMods.Ctrl));
            map.Clear(KeyActions.CameraForward, 0);
            map.Set(KeyActions.CameraFast, 0, new KeyChord(Key.Ctrl));
            InputBindings.NotifyChanged();
            Check("stop on X", Press(KeyActions.Stop, Key.X) && !Press(KeyActions.Stop, Key.Z));
            Check("attack on Z (swapped)", Press(KeyActions.Attack, Key.Z) && !Press(KeyActions.Attack, Key.X));
            Check("quick save needs Ctrl", Press(KeyActions.QuickSave, Key.S, ctrl: true) && !Press(KeyActions.QuickSave, Key.S) && !Press(KeyActions.QuickSave, Key.F5));
            Check("shift passes to tray keys", InputBindings.TrayIndexOf(Event(Key.T, shift: true)) == 0);
            Check("groups keep Ctrl/Shift", InputBindings.GroupOf(Event(Key.Key3, ctrl: true)) == 3 && InputBindings.GroupOf(Event(Key.Key3, shift: true)) == 3);
            Check("Alt+digit is a platoon, not a group", InputBindings.GroupOf(Event(Key.Key1, alt: true)) == 0 && InputBindings.PlatoonOf(Event(Key.Key1, alt: true)) == 1 &&
                InputBindings.PlatoonOf(Event(Key.Key0, alt: true, shift: true)) == 10 && InputBindings.PlatoonOf(Event(Key.Key1)) == 0 && InputBindings.GroupOf(Event(Key.Key1)) == 1);
            Check("InputMap follows camera keys", ActionKeys(KeyActions.CameraForward).SequenceEqual([Key.Up]) && ActionKeys(KeyActions.CameraFast).SequenceEqual([Key.Ctrl]),
                $"forward={string.Join(",", ActionKeys(KeyActions.CameraForward))}");

            var owner = new object();
            InputBindings.Suspend(owner, key => key == Key.R);
            var suspended = !ActionKeys(KeyActions.CameraTiltUp).Contains(Key.R);
            map.Set(KeyActions.CameraTiltDown, 1, new KeyChord(Key.Pagedown, KeyMods.Shift)); // rebinding while suspended keeps the suspension
            InputBindings.NotifyChanged();
            suspended &= !ActionKeys(KeyActions.CameraTiltUp).Contains(Key.R);
            InputBindings.Resume(owner);
            Check("suspend/resume of the rotation key", suspended && ActionKeys(KeyActions.CameraTiltUp).Contains(Key.R));

            // [keys] through a real ConfigFile (text round trip).
            var config = new ConfigFile();
            InputBindings.Save(config);
            var text = config.EncodeToText();
            var reread = new ConfigFile();
            var parse = reread.Parse(text);
            var expected = Snapshot(map);
            map.ResetAll();
            InputBindings.Load(reread);
            Check("settings round trip", parse == Error.Ok && Snapshot(map).SequenceEqual(expected), $"{reread.GetSectionKeys(InputBindings.SettingsSection).Length} entries");
            Check("only changes are stored", reread.GetSectionKeys(InputBindings.SettingsSection).Length == 6, string.Join(",", reread.GetSectionKeys(InputBindings.SettingsSection)));

            // A hand-written entry in the one-string form.
            var hand = new ConfigFile();
            hand.SetValue(InputBindings.SettingsSection, KeyActions.Harvest, "K, Ctrl+J");
            InputBindings.Load(hand);
            Check("one-string entries", map.Get(KeyActions.Harvest, 0) == new KeyChord(Key.K) && map.Get(KeyActions.Harvest, 1) == new KeyChord(Key.J, KeyMods.Ctrl));

            if (RunFlags.NoSave)
            {
                var path = GameSettings.FilePath;
                var existed = Godot.FileAccess.FileExists(path);
                Check("--no-save writes nothing", !GameSettings.Save() && Godot.FileAccess.FileExists(path) == existed, path);
            }
        }
        finally
        {
            InputBindings.Load(before.HasSection(InputBindings.SettingsSection) ? before : new ConfigFile());
        }

        GD.Print($"KEYS SELFTEST ok={ok} failed={failed}");
        return failed == 0;
    }

    private static InputEventKey Event(Key key, bool shift = false, bool ctrl = false, bool alt = false) =>
        new() { PhysicalKeycode = key, Keycode = key, Pressed = true, ShiftPressed = shift, CtrlPressed = ctrl, AltPressed = alt };

    private static bool Press(string action, Key key, bool shift = false, bool ctrl = false) => InputBindings.Is(action, Event(key, shift, ctrl));

    private static List<Key> ActionKeys(string action) =>
        InputMap.ActionGetEvents(action).OfType<InputEventKey>().Select(e => e.PhysicalKeycode).ToList();

    private static List<KeyChord> Snapshot(KeyBindingMap map) =>
        map.Actions.SelectMany(a => Enumerable.Range(0, KeyBindingMap.SlotCount).Select(s => map.Get(a.Id, s))).ToList();
}
