using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Earth2150.Core;
using Godot;

namespace Earth2150.Audio;

[Flags]
public enum MediaKinds
{
    Music = 1,
    Video = 2,
    All = Music | Video,
}

/// <summary>One source → target conversion.</summary>
public sealed record MediaConversionJob(MediaKinds Kind, string Name, string Source, string Target);

/// <summary>Progress snapshot. <see cref="Fraction"/> covers the whole run (finished files + partial progress of running ones).</summary>
public readonly record struct MediaConversionProgress(int Finished, int Total, float Fraction, string? LastFile);

public sealed record MediaConversionResult(int Converted, int Skipped, int Failed, bool Cancelled, IReadOnlyList<string> Errors);

/// <summary>
/// One-time conversion of the original music (MPEG-1 Layer II → Ogg Vorbis) and videos (MPEG-1 / Cinepak / MS Video 1
/// AVI → Ogg Theora + Vorbis) into <see cref="MediaCache.Directory"/>, using an external ffmpeg. Godot plays neither
/// source format. Runs only when <see cref="StartConversion"/> is called, in background processes (no console windows,
/// below-normal priority), and skips files that are already converted. Partial output is written as <c>*.part</c> and
/// renamed on success. Events are raised on the main thread, so the node must be in the tree. The menus use
/// <see cref="Shared"/>, which lives on the scene tree's root, so a conversion goes on while a game is played.
/// ffmpeg lookup: <see cref="FfmpegPath"/>, <c>--ffmpeg=PATH</c> (then the only candidate: a wrong path means "no ffmpeg"),
/// <c>EARTH2150_FFMPEG</c>, PATH, winget, scoop, chocolatey, C:\ffmpeg. <see cref="FfmpegSetup"/> installs it through winget.
/// Honors <see cref="RunFlags.NoSave"/>: refuses to write into user:// (pass <c>--media-cache=DIR</c> for tests).
/// </summary>
public partial class MediaConverter : Node
{
    public const string EnvironmentVariable = "EARTH2150_FFMPEG";

    private static MediaConverter? _shared;

    /// <summary>
    /// The converter of the menus (main menu, its options page, the first-start prompt, the pause menu's options): a
    /// child of the root, so a conversion started in the menu goes on in a game and every page shows the same progress.
    /// </summary>
    public static MediaConverter Shared(Node anyNode)
    {
        if (_shared != null && IsInstanceValid(_shared) && !_shared.IsQueuedForDeletion())
            return _shared;
        _shared = new MediaConverter { Name = "SharedMediaConverter" };
        anyNode.GetTree().Root.CallDeferred(Node.MethodName.AddChild, _shared); // the root may be busy adding the scene
        return _shared;
    }

    /// <summary>Explicit ffmpeg executable; auto-detected when null.</summary>
    public string? FfmpegPath { get; set; }

    /// <summary>ffmpeg processes run side by side (each is mostly single-threaded for these codecs).</summary>
    public int MaxParallel { get; set; } = Math.Clamp(System.Environment.ProcessorCount / 2, 1, 4);

    /// <summary>Theora keyframe interval. Keep 1 unless the ffmpeg build's libtheora is known to encode inter frames correctly.</summary>
    public int VideoKeyframeInterval { get; set; } = 1;

    public bool IsRunning => _task is { IsCompleted: false };
    public string? LastError { get; private set; }

    public event Action<MediaConversionProgress>? ProgressChanged;
    public event Action<MediaConversionJob, string?>? FileFinished;
    public event Action<MediaConversionResult>? Completed;

    private readonly ConcurrentQueue<Action> _mainThread = new();
    private CancellationTokenSource? _cancel;
    private Task? _task;

    public override void _Ready() => ProcessMode = ProcessModeEnum.Always;

    public override void _Process(double delta)
    {
        while (_mainThread.TryDequeue(out var action))
            action();
    }

    public override void _ExitTree() => Cancel();

    /// <summary>Jobs whose target is missing or older than the source.</summary>
    public static IReadOnlyList<MediaConversionJob> PlanJobs(MediaKinds kinds = MediaKinds.All, Func<string, bool>? nameFilter = null) =>
        AllJobs(kinds, nameFilter).Where(j => !IsUpToDate(j)).ToList();

    /// <summary>Every possible job of the install (converted or not).</summary>
    public static IReadOnlyList<MediaConversionJob> AllJobs(MediaKinds kinds = MediaKinds.All, Func<string, bool>? nameFilter = null)
    {
        var jobs = new List<MediaConversionJob>();
        if (kinds.HasFlag(MediaKinds.Music))
        {
            foreach (var track in MediaCache.MusicTracks)
            {
                var name = Path.GetFileNameWithoutExtension(track.FilePath);
                jobs.Add(new MediaConversionJob(MediaKinds.Music, name, track.FilePath, MediaCache.MusicPath(track)));
            }
        }

        if (kinds.HasFlag(MediaKinds.Video))
        {
            foreach (var clip in MediaCache.Videos)
                jobs.Add(new MediaConversionJob(MediaKinds.Video, clip.Name, clip.FilePath, MediaCache.VideoPath(clip.Name)));
        }

        return jobs.Where(j => nameFilter == null || nameFilter(j.Name)).ToList();
    }

    /// <summary>
    /// Starts converting everything not yet converted (optionally limited by kind/name). Returns false (and sets
    /// <see cref="LastError"/>) if already running, writing is not allowed, the install is not mounted or ffmpeg is missing.
    /// When nothing is pending, <see cref="Completed"/> still fires on the next frame.
    /// </summary>
    public bool StartConversion(MediaKinds kinds = MediaKinds.All, Func<string, bool>? nameFilter = null)
    {
        LastError = null;
        if (IsRunning)
            return Fail(UiText.L("Die Umwandlung läuft bereits."));
        if (!MediaCache.IsWritable)
            return Fail(UiText.F("--no-save: Der Medien-Cache wird nicht in die Benutzerdaten geschrieben ({0}); dafür --media-cache=ORDNER angeben.", MediaCache.Directory));
        if (GameAssets.GameDirectory == null)
            return Fail(UiText.L("Keine Originaldaten gefunden."));

        var ffmpeg = FfmpegPath ?? LocateFfmpeg();
        if (ffmpeg == null)
            return Fail(UiText.F("ffmpeg wurde nicht gefunden. Bitte installieren (z. B. „winget install Gyan.FFmpeg“) oder das Spiel mit --ffmpeg=PFAD starten bzw. {0} setzen.", EnvironmentVariable));

        var candidates = AllJobs(kinds, nameFilter);
        var jobs = candidates.Where(j => !IsUpToDate(j)).ToList();
        var skipped = candidates.Count - jobs.Count;
        GD.Print($"Media conversion: {jobs.Count} file(s) ({skipped} already done) with {ffmpeg} into {MediaCache.Directory}");
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        var keyframeInterval = VideoKeyframeInterval;
        _task = Task.Run(() => RunAsync(ffmpeg, jobs, skipped, keyframeInterval, token));
        return true;
    }

    public void Cancel() => _cancel?.Cancel();

    /// <summary>First ffmpeg found in the configured/common locations, or null.</summary>
    public static string? LocateFfmpeg()
    {
        var exe = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            if (!arg.StartsWith("--ffmpeg=", StringComparison.Ordinal))
                continue;
            var pinned = arg["--ffmpeg=".Length..].Trim('"');
            return File.Exists(pinned) ? Path.GetFullPath(pinned) : null;
        }

        foreach (var candidate in Candidates(exe))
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

    /// <summary>ffmpeg arguments for a job writing to <paramref name="output"/> (Ogg container forced, since the temp name has no media extension).</summary>
    public static IReadOnlyList<string> BuildArguments(MediaConversionJob job, string output, int keyframeInterval = 1)
    {
        var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-i", job.Source };
        if (job.Kind == MediaKinds.Music)
        {
            args.AddRange(["-vn", "-map_metadata", "-1", "-c:a", "libvorbis", "-q:a", "5"]);
        }
        else
        {
            // Keyframe interval 1 (all intra) by default: the libtheora in current ffmpeg builds (verified with 8.1.1) emits
            // corrupt inter frames (ffmpeg: "error in unpack_block_qpis"/"Coefficient index overflow", even for a test
            // pattern); Godot shows them as stale blocks. Intra-only streams decode cleanly, at roughly 2x the size.
            args.AddRange(["-map", "0:v:0", "-map", "0:a:0?", "-c:v", "libtheora", "-q:v", "7",
                "-g", Math.Max(1, keyframeInterval).ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p",
                "-c:a", "libvorbis", "-q:a", "4"]);
        }
        args.AddRange(["-f", "ogg", "-progress", "pipe:1", "-nostats", output]);
        return args;
    }

    private async Task RunAsync(string ffmpeg, List<MediaConversionJob> jobs, int skipped, int keyframeInterval, CancellationToken token)
    {
        var fractions = new float[jobs.Count];
        var errors = new ConcurrentBag<string>();
        int converted = 0, failed = 0, finished = 0;
        var cancelled = false;
        long lastReport = 0;

        void Report(string? file, bool force)
        {
            var now = System.Environment.TickCount64;
            if (!force && now - Interlocked.Read(ref lastReport) < 200)
                return;
            Interlocked.Exchange(ref lastReport, now);
            var progress = new MediaConversionProgress(Volatile.Read(ref finished), jobs.Count,
                jobs.Count == 0 ? 1f : fractions.Sum() / jobs.Count, file);
            _mainThread.Enqueue(() => ProgressChanged?.Invoke(progress));
        }

        try
        {
            var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, MaxParallel), CancellationToken = token };
            await Parallel.ForEachAsync(Enumerable.Range(0, jobs.Count), options, async (index, ct) =>
            {
                var job = jobs[index];
                var error = await ConvertAsync(ffmpeg, job, keyframeInterval, f =>
                {
                    fractions[index] = f;
                    Report(job.Name, false);
                }, ct);
                fractions[index] = 1f;
                Interlocked.Increment(ref finished);
                if (error == null)
                {
                    Interlocked.Increment(ref converted);
                }
                else
                {
                    Interlocked.Increment(ref failed);
                    errors.Add($"{job.Name}: {error}");
                }

                _mainThread.Enqueue(() => FileFinished?.Invoke(job, error));
                Report(job.Name, true);
            });
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception e)
        {
            errors.Add(e.Message);
        }

        var result = new MediaConversionResult(converted, skipped, failed, cancelled, errors.ToList());
        _mainThread.Enqueue(() =>
        {
            GD.Print($"Media conversion done: {result.Converted} converted, {result.Failed} failed{(result.Cancelled ? ", cancelled" : "")}.");
            foreach (var error in result.Errors)
                GD.PushWarning("Media conversion: " + error);
            Completed?.Invoke(result);
        });
    }

    /// <summary>Runs one ffmpeg process; returns null on success or an error message.</summary>
    private static async Task<string?> ConvertAsync(string ffmpeg, MediaConversionJob job, int keyframeInterval, Action<float> progress, CancellationToken token)
    {
        var temp = job.Target + ".part";
        Directory.CreateDirectory(Path.GetDirectoryName(job.Target)!);
        var start = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in BuildArguments(job, temp, keyframeInterval))
            start.ArgumentList.Add(arg);

        var duration = 0.0;
        var tail = new Queue<string>();
        using var process = new Process { StartInfo = start };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null)
                return;
            var match = DurationRegex().Match(e.Data);
            if (match.Success && duration <= 0)
            {
                duration = int.Parse(match.Groups[1].Value) * 3600 + int.Parse(match.Groups[2].Value) * 60 +
                           double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            }

            lock (tail)
            {
                tail.Enqueue(e.Data);
                if (tail.Count > 8)
                    tail.Dequeue();
            }
        };
        process.OutputDataReceived += (_, e) =>
        {
            // -progress lines: out_time_us=12345678 (out_time_ms is also microseconds).
            if (e.Data == null || duration <= 0)
                return;
            var eq = e.Data.IndexOf('=');
            if (eq < 0)
                return;
            var key = e.Data.AsSpan(0, eq);
            if ((key.SequenceEqual("out_time_us") || key.SequenceEqual("out_time_ms")) &&
                long.TryParse(e.Data.AsSpan(eq + 1), out var micros))
                progress((float)Math.Clamp(micros / 1e6 / duration, 0, 1));
        };

        try
        {
            if (!process.Start())
                return UiText.L("ffmpeg ließ sich nicht starten");
            try
            {
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch (Exception)
            {
                // Not permitted on some systems; conversion still works.
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
            catch (Exception)
            {
                // Already exited.
            }

            TryDelete(temp);
            throw;
        }
        catch (Exception e)
        {
            TryDelete(temp);
            return e.Message;
        }

        var info = new FileInfo(temp);
        if (process.ExitCode != 0 || !info.Exists || info.Length == 0)
        {
            TryDelete(temp);
            lock (tail)
                return UiText.F("ffmpeg-Fehlercode {0}: {1}", process.ExitCode, string.Join(" | ", tail));
        }

        File.Move(temp, job.Target, overwrite: true);
        MediaCache.WriteStamp(job.Source, job.Target);
        return null;
    }

    /// <summary>
    /// A converted file counts as done when it exists, has content and was made from this source (its stamp, see
    /// <see cref="MediaCache.IsCurrent"/>). The sources' dates are not compared: a GOG or Steam file check, a reinstall
    /// or a copied game folder gives them new dates, which would convert all 88 files again for nothing; switching the
    /// install's language brings other dubbed videos under the same names, which are converted again. Deleting the
    /// media cache forces a new conversion.
    /// </summary>
    private static bool IsUpToDate(MediaConversionJob job) => MediaCache.IsCurrent(job.Source, job.Target);

    private static IEnumerable<string?> Candidates(string exe)
    {
        yield return System.Environment.GetEnvironmentVariable(EnvironmentVariable);

        foreach (var dir in (System.Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            yield return Path.Combine(dir.Trim().Trim('"'), exe);

        if (!OperatingSystem.IsWindows())
            yield break;

        var local = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(local, "Microsoft", "WinGet", "Links", exe);
        var packages = Path.Combine(local, "Microsoft", "WinGet", "Packages");
        if (Directory.Exists(packages))
        {
            foreach (var package in Directory.EnumerateDirectories(packages, "*FFmpeg*"))
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
                foreach (var file in Directory.EnumerateFiles(package, exe, options))
                    yield return file;
            }
        }

        var home = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        yield return Path.Combine(home, "scoop", "shims", exe);
        yield return Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData), "chocolatey", "bin", exe);
        yield return Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles), "ffmpeg", "bin", exe);
        yield return @"C:\ffmpeg\bin\" + exe;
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

    private bool Fail(string message)
    {
        LastError = message;
        GD.PushWarning(message);
        return false;
    }

    [GeneratedRegex(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)")]
    private static partial Regex DurationRegex();
}
