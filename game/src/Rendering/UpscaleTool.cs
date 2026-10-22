using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Earth2150.Core;
using Godot;

namespace Earth2150.Rendering;

/// <summary>
/// An external upscaler for <see cref="TextureUpscaler"/> (facts in <see cref="UpscaleToolSpec"/>): the official
/// Windows build of waifu2x (waifu2x-ncnn-vulkan, MIT), Real-ESRGAN (realesrgan-ncnn-vulkan, BSD-3-Clause) or RealSR
/// (realsr-ncnn-vulkan, MIT). All run on any Vulkan GPU without Python and are not part of the port. The options page offers to download exactly the
/// pinned URL over HTTPS into <see cref="ToolDirectory"/>; the zip must have the pinned size and SHA-256, then the
/// program and its models are unpacked (fixed names, no paths from the zip) and the program is started once with
/// <c>-h</c>. A copy placed by hand is found through the path argument (<c>--realesrgan=PATH</c>,
/// <c>--waifu2x=PATH</c>, <c>--realsr=PATH</c>: the program or its folder; then the only candidate), the environment variable, the tool folder
/// in the game's data folder, or the PATH. Honors <see cref="RunFlags.NoSave"/>: nothing is downloaded into user://
/// (pass the path argument for tests).
/// </summary>
public sealed class UpscaleTool
{
    public static readonly UpscaleTool RealEsrgan = new(UpscaleTools.RealEsrgan);
    public static readonly UpscaleTool Waifu2x = new(UpscaleTools.Waifu2x);
    public static readonly UpscaleTool RealSr = new(UpscaleTools.RealSr);

    /// <summary>In the order the option shows them.</summary>
    public static IReadOnlyList<UpscaleTool> All { get; } = [Waifu2x, RealEsrgan, RealSr];

    public static UpscaleTool? For(UpscaleMethod method) => All.FirstOrDefault(t => t.Spec.Method == method);

    public UpscaleToolSpec Spec { get; }

    private string? _pinned;
    private bool _pinnedRead;

    private UpscaleTool(UpscaleToolSpec spec) => Spec = spec;

    public string Name => Spec.Name;

    /// <summary>Licence and source, for the options page's tooltip.</summary>
    public string Credits => Spec.Method switch
    {
        UpscaleMethod.Waifu2x => UiText.L("waifu2x-ncnn-vulkan von nihui (MIT-Lizenz): waifu2x von nagadomi (MIT) auf Grundlage von Tencent ncnn. " +
                   "Quelle: github.com/nihui/waifu2x-ncnn-vulkan, Release 20250915. " +
                   "Nicht Teil des Spiels: wird nur auf Wunsch geladen und mit einer festen SHA-256-Prüfsumme geprüft."),
        UpscaleMethod.RealSr => UiText.L("realsr-ncnn-vulkan von nihui (MIT-Lizenz): RealSR von Xiaozhong Ji u. a., Tencent YouTu Lab " +
                   "(Apache-2.0), Modell DF2K, auf Grundlage von Tencent ncnn. Quelle: github.com/nihui/realsr-ncnn-vulkan, Release 20220728. " +
                   "Nicht Teil des Spiels: wird nur auf Wunsch geladen und mit einer festen SHA-256-Prüfsumme geprüft."),
        _ => UiText.L("Real-ESRGAN von Xintao Wang u. a. (BSD-3-Clause), Windows-Fassung realesrgan-ncnn-vulkan auf Grundlage von " +
                   "Tencent ncnn und realsr-ncnn-vulkan (nihui). Quelle: github.com/xinntao/Real-ESRGAN, Release v0.2.5.0. " +
                   "Nicht Teil des Spiels: wird nur auf Wunsch geladen und mit einer festen SHA-256-Prüfsumme geprüft."),
    };

    /// <summary>The path argument as given (program or folder), or null.</summary>
    private string? Pinned
    {
        get
        {
            if (_pinnedRead)
                return _pinned;
            _pinnedRead = true;
            var prefix = Spec.PathArgument + "=";
            foreach (var arg in OS.GetCmdlineUserArgs())
            {
                if (arg.StartsWith(prefix, StringComparison.Ordinal))
                    _pinned = Path.GetFullPath(arg[prefix.Length..].Trim('"'));
            }

            return _pinned;
        }
    }

    /// <summary>Folder the download goes into: the folder of the path argument, else the tool's folder in user://tools.</summary>
    public string ToolDirectory =>
        Pinned is { } pinned
            ? pinned.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(pinned)! : pinned
            : Path.GetFullPath(ProjectSettings.GlobalizePath(Spec.DefaultDirectory));

    /// <summary>False under <c>--no-save</c> when the tool folder is in user://.</summary>
    public bool CanDownload =>
        OperatingSystem.IsWindows() &&
        !(RunFlags.NoSave && ToolDirectory.StartsWith(Path.GetFullPath(OS.GetUserDataDir()), StringComparison.OrdinalIgnoreCase));

    /// <summary>The program, or null. With the path argument only that place counts.</summary>
    public string? Locate()
    {
        if (Pinned is { } pinned)
        {
            var exe = pinned.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? pinned : Path.Combine(pinned, Spec.ExeName);
            return File.Exists(exe) ? exe : null;
        }

        foreach (var candidate in Candidates())
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }
            catch (Exception)
            {
                // Malformed PATH entries etc.
            }
        }

        return null;
    }

    private IEnumerable<string?> Candidates()
    {
        if (System.Environment.GetEnvironmentVariable(Spec.EnvironmentVariable) is { Length: > 0 } env)
            yield return env.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? env : Path.Combine(env, Spec.ExeName);
        yield return Path.Combine(ToolDirectory, Spec.ExeName);
        foreach (var dir in (System.Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            yield return Path.Combine(dir.Trim().Trim('"'), Spec.ExeName);
    }

    /// <summary>The model's files are next to the program.</summary>
    public bool HasModel(string exe, string model) => Spec.ModelFiles(exe, model).All(File.Exists);

    /// <summary>Process settings for a hidden run (no window); the caller lowers the priority after the start.</summary>
    public static ProcessStartInfo StartInfo(string exe, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        return start;
    }

    /// <summary>Starts the program once with <c>-h</c>: null if it answered with its usage text, else the error.</summary>
    public async Task<string?> VerifyAsync(string exe, CancellationToken token)
    {
        try
        {
            using var process = new Process { StartInfo = StartInfo(exe, ["-h"]) };
            if (!process.Start())
                return UiText.F("{0} startet nicht.", Name);
            var output = process.StandardOutput.ReadToEndAsync(token);
            var error = process.StandardError.ReadToEndAsync(token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                Kill(process);
                throw;
            }

            var text = await output + await error;
            return Spec.IsUsageText(text)
                ? null
                : UiText.F("Unerwartete Antwort von {0} -h: {1}", Spec.ExeName, text.Trim()[..Math.Min(text.Trim().Length, 200)]);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            return UiText.F("{0} startet nicht: {1}", Name, e.Message);
        }
    }

    /// <summary>The message why the download cannot run here.</summary>
    public string CannotDownloadReason => OperatingSystem.IsWindows()
        ? UiText.F("--no-save: {0} wird nicht in die Spieldaten geladen ({1}); dafür {2}=ORDNER angeben.", Name, ToolDirectory, Spec.PathArgument)
        : UiText.F("Den Download gibt es nur für Windows; {0} mit {1}=PFAD angeben.", Name, Spec.PathArgument);

    /// <summary>
    /// Downloads the pinned zip (HTTPS only, also after redirects), checks its size and SHA-256, unpacks the program and
    /// models into <see cref="ToolDirectory"/> and runs <see cref="VerifyAsync"/>. Returns null on success or the error.
    /// <paramref name="progress"/> gets 0..1 of the download.
    /// </summary>
    public async Task<string?> DownloadAsync(Action<float> progress, CancellationToken token)
    {
        if (!CanDownload)
            return CannotDownloadReason;

        var directory = ToolDirectory;
        Directory.CreateDirectory(directory);
        var zip = Path.Combine(directory, "download.zip.part");
        try
        {
            using (var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(15) })
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("BlueHeatPort/1.0");
                using var response = await client.GetAsync(Spec.DownloadUrl, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, token);
                if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
                    return UiText.L("Download abgebrochen: keine HTTPS-Verbindung.");
                if (!response.IsSuccessStatusCode)
                    return UiText.F("Download fehlgeschlagen: HTTP {0} {1}", (int)response.StatusCode, response.ReasonPhrase);
                var total = response.Content.Headers.ContentLength ?? Spec.DownloadBytes;
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long done = 0;
                await using (var input = await response.Content.ReadAsStreamAsync(token))
                await using (var output = File.Create(zip))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = await input.ReadAsync(buffer, token)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), token);
                        sha.AppendData(buffer, 0, read);
                        done += read;
                        if (done > Spec.DownloadBytes)
                            return UiText.L("Download abgebrochen: Die Datei ist größer als erwartet.");
                        progress((float)Math.Clamp(done / (double)total, 0, 1));
                    }
                }

                var hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                if (done != Spec.DownloadBytes || hash != Spec.DownloadSha256)
                    return UiText.F("Prüfsumme stimmt nicht (SHA-256 {0}); die Datei wurde verworfen.", hash);
            }

            Extract(zip, directory);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            return UiText.F("Download fehlgeschlagen: {0}", e.Message);
        }
        finally
        {
            TryDelete(zip);
        }

        var exe = Path.Combine(directory, Spec.ExeName);
        return await VerifyAsync(exe, token);
    }

    /// <summary>Unpacks the program, its runtime libraries and the models (fixed names only, no paths from the zip).</summary>
    private void Extract(string zip, string directory)
    {
        var root = Path.GetFullPath(directory);
        using var archive = ZipFile.OpenRead(zip);
        foreach (var entry in archive.Entries)
        {
            if (Spec.ExtractPath(entry.FullName) is not { } name)
                continue;
            var target = Path.GetFullPath(Path.Combine(root, name));
            if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    public static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch (Exception)
        {
            // Already exited.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
            // Best effort.
        }
    }
}
