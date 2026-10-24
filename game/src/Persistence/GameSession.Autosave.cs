using Earth2150.Menu;
using Earth2150.UI;
using Godot;

namespace Earth2150.Persistence;

/// <summary>
/// The original's autosave (options Game.UseAutoSave / Game.AutoSaveTime, on and 5 minutes by default; Earth2150.exe
/// 0x4696BD saves when the tick count reaches a multiple of the rate × minutes × 60, i.e. every N minutes of play at the
/// running speed; not in network games, 0x464BB5). The port counts real playing time (not while paused, in the pause menu
/// or loading), saves between ticks like every save (both worlds of a campaign mission go into the one log), rotates
/// <see cref="AutosaveSlots.Count"/> slots and shows the original's message. Never when saves are off (--no-save without
/// --save-dir), in replays, network games, after the game ended or during the replay self-test.
/// Debug: <c>--autosave-seconds=N</c> overrides the interval (QA).
/// </summary>
public partial class GameSession
{
    private double _autosaveClock;
    private double? _autosaveOverride;

    /// <summary>Playing time since the last autosave (seconds; QA).</summary>
    public double AutosaveClock => _autosaveClock;

    /// <summary>The autosave interval in seconds (0: off).</summary>
    private double AutosaveInterval()
    {
        _autosaveOverride ??= OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--autosave-seconds=", StringComparison.Ordinal)) is { } arg &&
                              double.TryParse(arg["--autosave-seconds=".Length..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s)
            ? s
            : -1;
        return _autosaveOverride >= 0 ? _autosaveOverride.Value : GameSettings.AutosaveMinutes * 60.0;
    }

    private void ProcessAutosave(double delta)
    {
        if (_mode != Mode.Live || _view.InTick || _view.Hold || _replayWritten || _test != null || Net.NetGame.Active || !SaveStore.IsWritable)
            return;
        // The clock stands while the game does: own pause, pause menu.
        if (_view.TimeScale <= 0 || GetTree().Paused)
            return;
        var interval = AutosaveInterval();
        if (interval <= 0)
            return;
        _autosaveClock += delta;
        if (!AutosaveSlots.IsDue(_autosaveClock, interval))
            return;
        _autosaveClock = 0;
        Autosave();
    }

    /// <summary>Writes the running game into the next autosave slot; returns the path or null.</summary>
    public string? Autosave()
    {
        var times = Enumerable.Range(0, AutosaveSlots.Count)
            .Select(slot => AutosavePath(slot) is var path && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : (DateTime?)null).ToList();
        var next = AutosaveSlots.Next(times);
        var name = $"{MenuText.T("translateAutosaveName", "Autosave")} {next + 1}";
        var written = Save(name, AutosavePath(next), SaveGame.KindAutosave);
        if (written != null)
        {
            Notify(MenuText.T("translateAutosaveMessage", "Automatisch gespeichert"), HudStyle.TextDim);
            GD.Print($"Autosave slot {next + 1}: {written}");
        }

        return written;
    }

    private static string AutosavePath(int slot) => Path.Combine(SaveStore.SaveDirectory, AutosaveSlots.FileName(slot, SaveStore.SaveExtension));
}
