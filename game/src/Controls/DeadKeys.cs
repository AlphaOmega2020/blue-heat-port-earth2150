using System.Runtime.InteropServices;
using Godot;

namespace Earth2150.Controls;

/// <summary>
/// Labels of dead keys on the user's Windows keyboard layout. Godot's <c>DisplayServer.KeyboardGetLabelFromPhysical</c>
/// asks Windows with <c>ToUnicodeEx</c>, which reports no character for a dead key, so it falls back to the US key: the
/// German key left of 1 (a dead "^") was shown as "`". Windows' character map of the key (<c>MapVirtualKeyEx</c>, which
/// marks dead keys with the top bit and changes no keyboard state) still names it. Only the punctuation keys that are
/// dead keys on common layouts are asked; everywhere else, and on other systems, this answers null.
/// </summary>
internal static class DeadKeys
{
    private const uint MapScanToVirtual = 1, MapVirtualToChar = 2, DeadKeyFlag = 0x80000000;

    /// <summary>Set-1 scan codes of the physical keys (US positions) that are dead keys on some layouts.</summary>
    private static readonly Dictionary<Key, uint> ScanCodes = new()
    {
        [Key.Quoteleft] = 0x29, [Key.Minus] = 0x0C, [Key.Equal] = 0x0D, [Key.Bracketleft] = 0x1A, [Key.Bracketright] = 0x1B,
        [Key.Semicolon] = 0x27, [Key.Apostrophe] = 0x28, [Key.Backslash] = 0x2B,
    };

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint thread);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyEx(uint code, uint mapType, IntPtr layout);

    /// <summary>The printed label of a physical key that is a dead key on the current layout ("^" on German), or null.</summary>
    public static string? Label(Key physical)
    {
        if (!OperatingSystem.IsWindows() || !ScanCodes.TryGetValue(physical, out var scanCode))
            return null;
        try
        {
            var layout = GetKeyboardLayout(0);
            var virtualKey = MapVirtualKeyEx(scanCode, MapScanToVirtual, layout);
            if (virtualKey == 0)
                return null;
            var character = MapVirtualKeyEx(virtualKey, MapVirtualToChar, layout);
            if ((character & DeadKeyFlag) == 0 || (character & 0xFFFF) == 0)
                return null; // not a dead key: Godot's label is right
            return char.ToUpperInvariant((char)(character & 0xFFFF)).ToString();
        }
        catch (Exception)
        {
            return null; // no user32 (not Windows after all)
        }
    }
}
