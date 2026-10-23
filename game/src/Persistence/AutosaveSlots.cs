namespace Earth2150.Persistence;

/// <summary>
/// The autosave's rotating slots (engine-free; tests/Earth2150.Controls.Tests links this file). The original wrote its
/// autosave ("Autosave", every Game.AutoSaveTime minutes, default 5: Earth2150.exe 0x4696BD) as one more save each time;
/// the port keeps <see cref="Count"/> files and overwrites the oldest, so autosaves never pile up but a save from before
/// a mishap is still there.
/// </summary>
public static class AutosaveSlots
{
    public const int Count = 3;

    /// <summary>File name of a slot (0-based): autosave1, autosave2, autosave3 plus the extension.</summary>
    public static string FileName(int slot, string extension) => $"autosave{slot + 1}{extension}";

    /// <summary>
    /// The slot to write next: the first one without a file, else the one written longest ago (ties: the lowest).
    /// <paramref name="written"/> holds each slot's last write time (null: no file).
    /// </summary>
    public static int Next(IReadOnlyList<DateTime?> written)
    {
        var best = 0;
        for (var slot = 0; slot < Math.Min(Count, written.Count); slot++)
        {
            if (written[slot] is not { } time)
                return slot;
            if (written[best] is { } bestTime && time < bestTime)
                best = slot;
        }

        return written.Count < Count ? written.Count : best;
    }

    /// <summary>Whether an autosave is due after <paramref name="playedSeconds"/> of playing time (0 minutes: never).</summary>
    public static bool IsDue(double playedSeconds, double intervalSeconds) => intervalSeconds > 0 && playedSeconds >= intervalSeconds;
}
