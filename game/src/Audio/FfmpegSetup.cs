using System.Diagnostics;
using System.Text;
using Godot;

namespace Earth2150.Audio;

/// <summary>
/// Installs ffmpeg for the media conversion (<see cref="MediaConverter"/>) through winget, Windows' package manager,
/// with the same command the setup runs (<c>tools/installer/BlueHeatPort.iss</c>): hidden, without a console window.
/// Afterwards <see cref="MediaConverter.LocateFfmpeg"/> finds it in winget's package folder (the running game's PATH
/// does not change). Test arg <c>--winget=PATH</c> pins the winget executable; a path that does not exist means "no winget".
/// </summary>
public static class FfmpegSetup
{
    public static readonly IReadOnlyList<string> WingetArguments =
        ["install", "--id", "Gyan.FFmpeg", "--exact", "--silent", "--accept-source-agreements", "--accept-package-agreements"];

    /// <summary>The <c>--winget=PATH</c> test argument, or null.</summary>
    public static string? PinnedWinget => OS.GetCmdlineUserArgs()
        .Where(a => a.StartsWith("--winget=", StringComparison.Ordinal))
        .Select(a => a["--winget=".Length..].Trim('"')).FirstOrDefault();

    /// <summary>winget.exe on the PATH or as the WindowsApps alias (or the pinned one), or null.</summary>
    public static string? LocateWinget()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        if (PinnedWinget is { } pinned)
            return File.Exists(pinned) ? Path.GetFullPath(pinned) : null;

        var local = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        var dirs = (System.Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Append(Path.Combine(local, "Microsoft", "WindowsApps"));
        foreach (var dir in dirs)
        {
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('"'), "winget.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (Exception)
            {
                // Malformed PATH entries.
            }
        }

        return null;
    }

    /// <summary>
    /// Runs <c>winget install --id Gyan.FFmpeg …</c> hidden and passes its output lines to <paramref name="output"/>
    /// (on a worker thread). Returns winget's exit code, or -1 and a message when it could not start.
    /// </summary>
    public static async Task<(int ExitCode, string? Error)> InstallFfmpegAsync(string winget, Action<string> output)
    {
        var start = new ProcessStartInfo(winget)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in WingetArguments)
            start.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => { if (e.Data != null) output(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) output(e.Data); };
        try
        {
            if (!process.Start())
                return (-1, "winget did not start");
            process.StandardInput.Close(); // a question winget might still ask gets no answer instead of waiting forever
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync();
            return (process.ExitCode, null);
        }
        catch (Exception e)
        {
            return (-1, e.Message);
        }
    }
}
