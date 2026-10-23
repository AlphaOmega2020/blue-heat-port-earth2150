using Earth2150.Controls;
using Godot;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>Hotkey map: defaults, conflicts and their resolution, event matching and the [keys] settings format.</summary>
public class KeyBindingTests
{
    private static KeyBindingMap NewMap() => new(KeyActions.All);

    private static KeyMods M(bool shift = false, bool ctrl = false, bool alt = false) =>
        (shift ? KeyMods.Shift : 0) | (ctrl ? KeyMods.Ctrl : 0) | (alt ? KeyMods.Alt : 0);

    [Fact]
    public void Defaults_have_no_conflicts_and_unique_ids()
    {
        var map = NewMap();
        Assert.Empty(map.AllConflicts());
        Assert.Equal(KeyActions.All.Count, KeyActions.All.Select(a => a.Id).Distinct().Count());
        foreach (var def in KeyActions.All)
        {
            Assert.True(KeyBindingMap.IsAllowed(def, def.Primary), def.Id);
            Assert.True(KeyBindingMap.IsAllowed(def, def.Secondary), def.Id);
            Assert.False(def.Primary.IsEmpty, def.Id);
            Assert.False(string.IsNullOrWhiteSpace(def.Name), def.Id);
        }

        // Every category of the options page has entries.
        foreach (var category in Enum.GetValues<KeyCategory>())
            Assert.Contains(KeyActions.All, a => a.Category == category);
    }

    [Fact]
    public void Defaults_keep_the_established_keys()
    {
        var map = NewMap();
        Assert.Equal(Key.Z, map.Primary(KeyActions.Stop).Key); // German keyboard: Y
        Assert.Equal(Key.X, map.Primary(KeyActions.Attack).Key);
        Assert.Equal(Key.C, map.Primary(KeyActions.Harvest).Key);
        Assert.Equal(Key.B, map.Primary(KeyActions.Build).Key);
        Assert.Equal(Key.V, map.Primary(KeyActions.Rally).Key);
        Assert.Equal(Key.Comma, map.Primary(KeyActions.Wall).Key);
        Assert.Equal(Key.Semicolon, map.Primary(KeyActions.Terraform).Key); // German keyboard: Ö
        Assert.Equal(Key.G, map.Primary(KeyActions.Designer).Key);
        Assert.Equal(Key.U, map.Primary(KeyActions.ToggleLayer).Key);
        Assert.Equal(Key.Space, map.Primary(KeyActions.JumpToAlert).Key);
        // The message history: F7 (every letter is taken); global, in "Ansicht", without a clash.
        Assert.Equal(new KeyChord(Key.F7), map.Primary(KeyActions.MessageHistory));
        Assert.Single(map.Chords(KeyActions.MessageHistory));
        Assert.Empty(map.FindConflicts(KeyActions.MessageHistory, new KeyChord(Key.F7)));
        Assert.Contains(KeyActions.All, a => a.Id == KeyActions.MessageHistory && a.Category == KeyCategory.View && a.Scope == KeyScope.Global && a.Hint != null);
        Assert.Equal(Key.F5, map.Primary(KeyActions.QuickSave).Key);
        Assert.Equal(Key.F9, map.Primary(KeyActions.QuickLoad).Key);
        Assert.Equal(Key.F1, map.Primary(KeyActions.Help).Key);
        // H: the original's "Feste Position" (halting is what Stop does).
        Assert.Equal(Key.H, map.Primary(KeyActions.HoldPosition).Key);
        // The order lists on the original's keys where they are free here: Caps Lock, Shift on its Z and X.
        Assert.Equal(new KeyChord(Key.Capslock), map.Primary(KeyActions.QuickRecord));
        Assert.Equal(new KeyChord(Key.X, KeyMods.Shift), map.Primary(KeyActions.ExecuteOrders));
        Assert.Equal(new KeyChord(Key.Z, KeyMods.Shift), map.Primary(KeyActions.RepeatOrders));
        Assert.True(map.Matches(KeyActions.ExecuteOrders, Key.X, KeyMods.Shift) && !map.Matches(KeyActions.Attack, Key.X, KeyMods.Shift));
        Assert.Equal(Key.Key1, map.Primary(KeyActions.Group(1)).Key);
        Assert.Equal(Key.Key9, map.Primary(KeyActions.Group(9)).Key);
        Assert.Equal([Key.T, Key.Y, Key.I, Key.O, Key.P, Key.J, Key.K, Key.L, Key.N, Key.M],
            Enumerable.Range(0, KeyActions.TrayCount).Select(i => map.Primary(KeyActions.Tray(i)).Key));
        Assert.Equal([Key.W, Key.Up], map.Chords(KeyActions.CameraForward).Select(c => c.Key));
    }

    [Fact]
    public void Scopes_decide_what_clashes()
    {
        var map = NewMap();
        // R: camera tilt (global) and building rotation (placement suspends the camera key) share a key by design.
        Assert.Equal(Key.R, map.Primary(KeyActions.PlaceRotate).Key);
        Assert.Empty(map.FindConflicts(KeyActions.PlaceRotate, new KeyChord(Key.R)));
        // P: tray tile 5 (live HUD) and replay pause never run together.
        Assert.Empty(map.FindConflicts(KeyActions.ReplayPause, new KeyChord(Key.P)));
        // A global key clashes with a HUD command.
        var conflicts = map.FindConflicts(KeyActions.Stop, new KeyChord(Key.W));
        Assert.Equal(KeyActions.CameraForward, Assert.Single(conflicts).Action.Id);
        // Two HUD commands clash.
        Assert.Equal(KeyActions.Attack, Assert.Single(map.FindConflicts(KeyActions.Stop, new KeyChord(Key.X))).Action.Id);
        // Modifiers make a different chord.
        Assert.Empty(map.FindConflicts(KeyActions.Stop, new KeyChord(Key.X, KeyMods.Ctrl)));
    }

    [Fact]
    public void Swap_gives_the_other_action_the_previous_key()
    {
        var map = NewMap();
        map.Assign(KeyActions.Stop, 0, new KeyChord(Key.X), KeyBindingMap.Resolution.Swap);
        Assert.Equal(Key.X, map.Primary(KeyActions.Stop).Key);
        Assert.Equal(Key.Z, map.Primary(KeyActions.Attack).Key);
        Assert.Empty(map.AllConflicts());
    }

    [Fact]
    public void Clear_takes_the_key_from_the_other_action()
    {
        var map = NewMap();
        map.Assign(KeyActions.Stop, 0, new KeyChord(Key.X), KeyBindingMap.Resolution.Clear);
        Assert.Equal(Key.X, map.Primary(KeyActions.Stop).Key);
        Assert.True(map.Primary(KeyActions.Attack).IsEmpty);
        Assert.Empty(map.AllConflicts());
        Assert.False(map.IsDefault(KeyActions.Attack));
        map.ResetAction(KeyActions.Attack);
        // Attack is back on X, which Stop now uses: shown as a conflict until resolved.
        Assert.Single(map.AllConflicts());
        map.ResetAll();
        Assert.Empty(map.AllConflicts());
        Assert.All(KeyActions.All, a => Assert.True(map.IsDefault(a.Id)));
    }

    [Fact]
    public void Swap_into_an_empty_slot_clears_the_other_action()
    {
        var map = NewMap();
        // Camera forward's second slot is ↑; slot 1 of Stop is empty, so swapping leaves the camera without ↑.
        map.Assign(KeyActions.Stop, 1, new KeyChord(Key.Up), KeyBindingMap.Resolution.Swap);
        Assert.Equal(new KeyChord(Key.Up), map.Get(KeyActions.Stop, 1));
        Assert.True(map.Get(KeyActions.CameraForward, 1).IsEmpty);
        Assert.Empty(map.AllConflicts());
    }

    [Fact]
    public void Swap_that_would_clash_again_clears_instead()
    {
        var map = NewMap();
        // A clash kept on purpose: group 1's second slot on X, like Attack.
        map.Assign(KeyActions.Group(1), 1, new KeyChord(Key.X), KeyBindingMap.Resolution.Keep);
        Assert.Single(map.AllConflicts());
        // Stop takes X with a swap: Attack gets Stop's Z; group 1 would get Z as well and clash with Attack, so it is cleared.
        map.Assign(KeyActions.Stop, 0, new KeyChord(Key.X), KeyBindingMap.Resolution.Swap);
        Assert.Equal(Key.X, map.Primary(KeyActions.Stop).Key);
        Assert.Equal(Key.Z, map.Primary(KeyActions.Attack).Key);
        Assert.True(map.Get(KeyActions.Group(1), 1).IsEmpty);
        Assert.Equal(Key.Key1, map.Primary(KeyActions.Group(1)).Key);
        Assert.Empty(map.AllConflicts());
    }

    [Fact]
    public void Same_chord_in_both_slots_moves()
    {
        var map = NewMap();
        map.Set(KeyActions.CameraForward, 0, new KeyChord(Key.Up));
        Assert.Equal(new KeyChord(Key.Up), map.Get(KeyActions.CameraForward, 0));
        Assert.True(map.Get(KeyActions.CameraForward, 1).IsEmpty);
    }

    [Fact]
    public void Reserved_and_modifier_rules()
    {
        var group = KeyActions.All.First(a => a.Id == KeyActions.Group(1));
        var fast = KeyActions.All.First(a => a.Id == KeyActions.CameraFast);
        var stop = KeyActions.All.First(a => a.Id == KeyActions.Stop);
        Assert.False(KeyBindingMap.IsAllowed(stop, new KeyChord(Key.Escape)));
        Assert.False(KeyBindingMap.IsAllowed(stop, new KeyChord(Key.Shift)));
        Assert.True(KeyBindingMap.IsAllowed(fast, new KeyChord(Key.Shift)));
        Assert.True(KeyBindingMap.IsAllowed(fast, new KeyChord(Key.Ctrl)));
        Assert.True(KeyBindingMap.IsAllowed(stop, new KeyChord(Key.S, KeyMods.Ctrl | KeyMods.Shift)));
        // Groups keep their modifiers for storing/adding: a captured Ctrl+5 becomes 5.
        Assert.Equal(new KeyChord(Key.Key5), KeyBindingMap.Normalize(group, new KeyChord(Key.Key5, KeyMods.Ctrl)));
        Assert.Throws<ArgumentException>(() => NewMap().Set(KeyActions.Stop, 0, new KeyChord(Key.Escape)));
    }

    [Fact]
    public void Matching_honours_modifiers()
    {
        var map = NewMap();
        Assert.True(map.Matches(KeyActions.Rally, Key.V, M()));
        Assert.True(map.Matches(KeyActions.Rally, Key.V, M(shift: true))); // Shift is free when not bound
        Assert.False(map.Matches(KeyActions.Rally, Key.V, M(ctrl: true)));
        Assert.False(map.Matches(KeyActions.Rally, Key.V, M(alt: true)));
        Assert.True(map.Matches(KeyActions.Tray(0), Key.T, M(shift: true))); // Shift+tray: five
        // Shift+Z is the order list's "Wiederholen" (the original's Z): Stop stays on plain Z.
        Assert.True(map.Matches(KeyActions.Stop, Key.Z, M()));
        Assert.False(map.Matches(KeyActions.Stop, Key.Z, M(shift: true)));

        // Shift+V bound elsewhere: plain V no longer fires on Shift+V.
        map.Set(KeyActions.Harvest, 0, new KeyChord(Key.V, KeyMods.Shift));
        Assert.False(map.Matches(KeyActions.Rally, Key.V, M(shift: true)));
        Assert.True(map.Matches(KeyActions.Harvest, Key.V, M(shift: true)));
        Assert.False(map.Matches(KeyActions.Harvest, Key.V, M()));
        Assert.True(map.Matches(KeyActions.Rally, Key.V, M()));

        map.Set(KeyActions.QuickSave, 0, new KeyChord(Key.S, KeyMods.Ctrl));
        Assert.True(map.Matches(KeyActions.QuickSave, Key.S, M(ctrl: true)));
        Assert.False(map.Matches(KeyActions.QuickSave, Key.S, M()));
        Assert.False(map.Matches(KeyActions.QuickSave, Key.F5, M()));

        // Groups match on the key alone (Ctrl stores, Shift adds).
        Assert.True(map.MatchesKey(KeyActions.Group(3), Key.Key3));
        Assert.False(map.MatchesKey(KeyActions.Group(3), Key.Key4));
    }

    [Fact]
    public void Chord_text_round_trips()
    {
        foreach (var chord in new[]
                 {
                     new KeyChord(Key.W), new KeyChord(Key.F5, KeyMods.Ctrl | KeyMods.Shift), new KeyChord(Key.Semicolon), new KeyChord(Key.KpAdd),
                     new KeyChord(Key.Key1, KeyMods.Alt), new KeyChord(Key.Pageup), new KeyChord(Key.Shift), KeyChord.Empty,
                 })
        {
            Assert.True(KeyChord.TryParse(chord.ToString(), out var parsed), chord.ToString());
            Assert.Equal(chord, parsed);
        }

        Assert.Equal("Ctrl+Shift+F5", new KeyChord(Key.F5, KeyMods.Ctrl | KeyMods.Shift).ToString());
        Assert.True(KeyChord.TryParse("strg+k", out var german));
        Assert.Equal(new KeyChord(Key.K, KeyMods.Ctrl), german);
        Assert.False(KeyChord.TryParse("Hyperspace", out _));
        Assert.False(KeyChord.TryParse("Meta+X", out _));
    }

    [Fact]
    public void Settings_store_only_changes_and_load_them_back()
    {
        var map = NewMap();
        Assert.Empty(map.Overrides());
        map.Assign(KeyActions.Stop, 0, new KeyChord(Key.X), KeyBindingMap.Resolution.Swap);
        map.Set(KeyActions.QuickSave, 1, new KeyChord(Key.S, KeyMods.Ctrl));
        map.Clear(KeyActions.CameraForward, 1);
        var saved = map.Overrides();
        Assert.Equal(4, saved.Count); // stop, attack (swapped), quick save, camera forward
        Assert.Equal(["X", ""], saved[KeyActions.Stop]);
        Assert.Equal(["Z", ""], saved[KeyActions.Attack]);
        Assert.Equal(["F5", "Ctrl+S"], saved[KeyActions.QuickSave]);
        Assert.Equal(["W", ""], saved[KeyActions.CameraForward]);

        var loaded = NewMap();
        var warnings = new List<string>();
        loaded.LoadOverrides(saved, warnings);
        Assert.Empty(warnings);
        foreach (var def in KeyActions.All)
        {
            for (var slot = 0; slot < KeyBindingMap.SlotCount; slot++)
                Assert.Equal(map.Get(def.Id, slot), loaded.Get(def.Id, slot));
        }
    }

    [Fact]
    public void Broken_settings_entries_are_skipped_with_a_warning()
    {
        var map = NewMap();
        var warnings = new List<string>();
        map.LoadOverrides(new Dictionary<string, string[]>
        {
            ["no_such_action"] = ["K"],
            [KeyActions.Stop] = ["Banana", ""],
            [KeyActions.Attack] = ["Escape", ""],
            [KeyActions.Harvest] = ["K, Ctrl+J"], // one string with both slots
            [KeyActions.Group(2)] = ["Ctrl+Key7", ""], // groups drop modifiers
        }, warnings);
        Assert.Equal(3, warnings.Count);
        Assert.Equal(Key.Z, map.Primary(KeyActions.Stop).Key);
        Assert.Equal(Key.X, map.Primary(KeyActions.Attack).Key);
        Assert.Equal([new KeyChord(Key.K), new KeyChord(Key.J, KeyMods.Ctrl)], map.Chords(KeyActions.Harvest));
        Assert.Equal(new KeyChord(Key.Key7), map.Primary(KeyActions.Group(2)));
        // Group 2 on 7 now clashes with group 7.
        Assert.Contains(map.AllConflicts(), c => c.Chord == new KeyChord(Key.Key7));
    }

    [Fact]
    public void Alliance_keys_are_the_originals_F5_and_F6_with_Ctrl()
    {
        // The original's F5 ("Allianzen zeigen") and F6 ("Verbündeten Credits geben") save quickly and reload here.
        var map = NewMap();
        Assert.Equal(new KeyChord(Key.F5, KeyMods.Ctrl), map.Primary(KeyActions.Alliances));
        Assert.Equal(new KeyChord(Key.F6, KeyMods.Ctrl), map.Primary(KeyActions.GiveMoneyToAlly));
        Assert.Empty(map.FindConflicts(KeyActions.Alliances, new KeyChord(Key.F5, KeyMods.Ctrl)));
        Assert.Empty(map.FindConflicts(KeyActions.GiveMoneyToAlly, new KeyChord(Key.F6, KeyMods.Ctrl)));
        Assert.True(map.Matches(KeyActions.Alliances, Key.F5, KeyMods.Ctrl) && !map.Matches(KeyActions.QuickSave, Key.F5, KeyMods.Ctrl));
        Assert.True(map.Matches(KeyActions.QuickSave, Key.F5, KeyMods.None) && !map.Matches(KeyActions.Alliances, Key.F5, KeyMods.None));
        Assert.True(map.Matches(KeyActions.FetchSupply, Key.F6, KeyMods.None) && !map.Matches(KeyActions.GiveMoneyToAlly, Key.F6, KeyMods.None));
    }
}
