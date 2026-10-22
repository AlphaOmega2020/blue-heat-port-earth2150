using System.Collections.Concurrent;
using System.Diagnostics;
using Earth2150.Core;
using Earth2150.Formats.Tex;
using Earth2150.Formats.Wd;
using Godot;

namespace Earth2150.Rendering;

public enum UpscalePhase
{
    Download,
    Plan,
    Convert,
}

/// <summary>Progress snapshot; <see cref="Fraction"/> covers the whole phase.</summary>
public readonly record struct UpscaleProgress(UpscaleMethod Method, UpscalePhase Phase, int Finished, int Total, float Fraction, string? Item);

public sealed record UpscaleResult(UpscaleMethod Method, UpscalePhase Phase, int Converted, int Skipped, int Failed, bool Cancelled, IReadOnlyList<string> Errors);

/// <summary>
/// One-time conversion of the original textures by one method (<see cref="UpscaleTool"/>: Real-ESRGAN or waifu2x) into
/// its cache (<see cref="TextureUpscale.DirectoryOf"/>), and the download of a tool, both in the background. Works like
/// the music and video conversion (Audio.MediaConverter): started only by the player, a hidden child process at
/// below-normal priority, files already converted are skipped (done = the PNG exists and is not empty), partial output
/// is written under another name and renamed, cancel keeps what is finished. One operation runs at a time
/// (<see cref="RunningMethod"/>). Events are raised on the main thread; the menus use <see cref="Shared"/> (a child of
/// the root), so a conversion goes on while a game is played.
/// <para>Steps per batch of frames (<see cref="BatchSize"/>): each frame the method upscales
/// (<see cref="UpscaleCatalog.IsEligible(UpscaleToolSpec, string, TexFile)"/>) is written as an RGB PNG with its hidden
/// colour filled and mirror padding (<see cref="UpscaleImaging"/>); one tool run upscales the folder (Real-ESRGAN 4×,
/// waifu2x 2×; GPU chosen by the tool); every result is checked (<see cref="UpscaleImaging.IsPlausible"/>: a black or
/// empty picture from the GPU is not cached), cropped, resampled to the stored scale and finished by the method's rule
/// (<see cref="UpscaleToolSpec.RestoreOriginal"/>), with the original's alpha. Frames that failed get up to two more runs
/// at the end; a run that writes nothing for two minutes is stopped. Units and buildings come first, then the terrain tile sets. A manifest records the result.
/// Honors <see cref="RunFlags.NoSave"/>: refuses to write into user:// (pass <c>--texture-cache=DIR</c> for tests).</para>
/// </summary>
public partial class TextureUpscaler : Node
{
    private static TextureUpscaler? _shared;

    /// <summary>The converter of the menus (main menu and pause menu share it; it outlives scene changes).</summary>
    public static TextureUpscaler Shared(Node anyNode)
    {
        if (_shared != null && IsInstanceValid(_shared) && !_shared.IsQueuedForDeletion())
            return _shared;
        _shared = new TextureUpscaler { Name = "SharedTextureUpscaler" };
        anyNode.GetTree().Root.CallDeferred(Node.MethodName.AddChild, _shared);
        return _shared;
    }

    /// <summary>Frames per tool run (cancel and resume work per batch).</summary>
    public int BatchSize { get; set; } = 160;

    /// <summary>Extra runs at the end of a conversion for the frames that failed.</summary>
    private const int RetryPasses = 2;

    /// <summary>A tool run that writes no picture for this long is stopped (its missing frames get another run).</summary>
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(120);

    /// <summary>Debug: only textures whose normalised path passes (e.g. a few for a test batch).</summary>
    public Func<string, bool>? PathFilter { get; set; }

    public bool IsRunning => _task is { IsCompleted: false };
    public UpscalePhase? RunningPhase { get; private set; }
    /// <summary>The method of the running download or conversion.</summary>
    public UpscaleMethod? RunningMethod { get; private set; }
    public string? LastError { get; private set; }
    public UpscaleProgress? LastProgress { get; private set; }

    public event Action<UpscaleProgress>? ProgressChanged;
    public event Action<UpscaleResult>? Completed;

    private readonly ConcurrentQueue<Action> _mainThread = new();
    private CancellationTokenSource? _cancel;
    private Task? _task;

    public override void _Ready() => ProcessMode = ProcessModeEnum.Always;

    public override void _Process(double delta)
    {
        while (_mainThread.TryDequeue(out var action))
            action();
    }

    /// <summary>The tool process of the running batch (killed at once when the game quits).</summary>
    private static System.Diagnostics.Process? _process;

    public override void _ExitTree()
    {
        Cancel();
        // The background task would kill it within a quarter second, but the game may exit first.
        if (Interlocked.Exchange(ref _process, null) is { } process)
            UpscaleTool.Kill(process);
    }

    public void Cancel() => _cancel?.Cancel();

    /// <summary>Starts the download of a method's tool (see <see cref="UpscaleTool.DownloadAsync"/>).</summary>
    public bool StartDownload(UpscaleMethod method)
    {
        LastError = null;
        if (UpscaleTool.For(method) is not { } tool)
            return false;
        if (IsRunning)
            return Fail(UiText.L("Es läuft bereits ein Vorgang."));
        if (!tool.CanDownload)
            return Fail(tool.CannotDownloadReason);
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        RunningPhase = UpscalePhase.Download;
        RunningMethod = method;
        GD.Print($"{tool.Name}: downloading {tool.Spec.DownloadUrl} into {tool.ToolDirectory}");
        _task = Task.Run(async () =>
        {
            string? error;
            var cancelled = false;
            long last = 0;
            try
            {
                error = await tool.DownloadAsync(f =>
                {
                    var now = System.Environment.TickCount64;
                    if (now - last < 150 && f < 1f)
                        return;
                    last = now;
                    Post(new UpscaleProgress(method, UpscalePhase.Download, 0, 1, f, null));
                }, token);
            }
            catch (OperationCanceledException)
            {
                error = null;
                cancelled = true;
            }
            catch (Exception e)
            {
                error = e.Message;
            }

            Finish(new UpscaleResult(method, UpscalePhase.Download, error == null && !cancelled ? 1 : 0, 0, error == null ? 0 : 1, cancelled,
                error == null ? [] : [error]));
        });
        return true;
    }

    /// <summary>
    /// Starts converting every frame <paramref name="method"/> upscales and has not converted yet. Returns false (and
    /// sets <see cref="LastError"/>) if something runs already, writing is not allowed, the install is not mounted or the
    /// tool or its model is missing.
    /// </summary>
    public bool StartConversion(UpscaleMethod method)
    {
        LastError = null;
        if (UpscaleTool.For(method) is not { } tool)
            return false;
        if (IsRunning)
            return Fail(UiText.L("Es läuft bereits ein Vorgang."));
        var directory = TextureUpscale.DirectoryOf(method);
        if (!TextureUpscale.IsWritable(method))
            return Fail(UiText.F("--no-save: Der Textur-Cache wird nicht in die Spieldaten geschrieben ({0}); dafür --texture-cache=ORDNER angeben.", directory));
        if (GameAssets.GameDirectory is not { } gameDirectory)
            return Fail(UiText.L("Keine Originaldaten gefunden."));
        if (tool.Locate() is not { } exe)
            return Fail(UiText.F("{0} nicht gefunden.", tool.Name));
        var model = TextureUpscale.ModelOf(tool.Spec);
        if (!tool.HasModel(exe, model))
            return Fail(UiText.F("Das Modell {0} fehlt im Ordner von {1}.", model, exe));

        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        var job = new ConversionJob(tool.Spec, exe, model, TextureUpscale.Scale, directory, gameDirectory, BatchSize, PathFilter);
        RunningPhase = UpscalePhase.Plan;
        RunningMethod = method;
        GD.Print($"Texture upscaling: converting with {exe} ({model}, stored at {job.Scale}x) into {job.Directory}");
        _task = Task.Run(() => RunConversion(job, token));
        return true;
    }

    private sealed record ConversionJob(UpscaleToolSpec Tool, string Exe, string Model, int Scale, string Directory, string GameDirectory, int BatchSize,
        Func<string, bool>? Filter)
    {
        public UpscaleMethod Method => Tool.Method;
    }

    /// <summary>One frame to upscale.</summary>
    private sealed record Frame(string Path, int Index, int Width, int Height, string Target);

    private void RunConversion(ConversionJob job, CancellationToken token)
    {
        var errors = new List<string>();
        int converted = 0, failed = 0, skipped = 0;
        var cancelled = false;
        var clock = Stopwatch.StartNew();
        UpscaleManifest? planned = null;
        var frames = new List<Frame>();
        try
        {
            using var files = GameFileSystem.Mount(job.GameDirectory);
            PrepareDirectory(job);

            // Plan: every eligible frame, units and buildings first, then the terrain tile sets.
            Post(new UpscaleProgress(job.Method, UpscalePhase.Plan, 0, 1, 0f, null));
            var manifest = new UpscaleManifest
            {
                Version = job.Tool.PipelineVersion, Method = job.Tool.Key, Tool = job.Tool.Version, Model = job.Model, Scale = job.Scale,
                Grain = job.Tool.RestoreOriginal ? UpscaleCatalog.Grain : 0f,
            };
            var paths = files.Paths.Where(p => p.EndsWith(".tex", StringComparison.Ordinal) && (job.Filter?.Invoke(p) ?? true))
                .OrderBy(p => UpscaleCatalog.IsTerrainTileSet(p) ? 1 : 0).ThenBy(p => p, StringComparer.Ordinal).ToList();
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                TexFile tex;
                try
                {
                    tex = TexFile.Parse(files.Read(path));
                }
                catch (Exception)
                {
                    continue; // unreadable textures stay original
                }

                if (!UpscaleCatalog.IsEligible(job.Tool, path, tex))
                    continue;
                var first = tex.Frames[0];
                manifest.Textures.Add(new UpscaleManifestEntry(path, tex.Frames.Count, first.Width, first.Height, first.Width * job.Scale, first.Height * job.Scale));
                for (var i = 0; i < tex.Frames.Count; i++)
                    frames.Add(new Frame(path, i, tex.Frames[i].Width, tex.Frames[i].Height, UpscaleCatalog.FrameFile(job.Directory, path, i)));
            }

            var pending = frames.Where(f => !TextureUpscale.IsComplete(f.Target)).ToList();
            skipped = frames.Count - pending.Count;
            manifest.Frames = frames.Count;
            planned = manifest;
            GD.Print($"Texture upscaling: {manifest.Textures.Count} textures, {frames.Count} frames ({skipped} already done)");

            var work = Path.Combine(job.Directory, "_work");
            var broken = false;
            for (var start = 0; start < pending.Count; start += job.BatchSize)
            {
                token.ThrowIfCancellationRequested();
                var batch = pending.Skip(start).Take(job.BatchSize).ToList();
                var done = start;
                var (ok, bad, error) = RunBatch(job, files, batch, work, f => Post(new UpscaleProgress(job.Method, UpscalePhase.Convert, done,
                    pending.Count, (done + f * batch.Count) / pending.Count, batch[0].Path)), token);
                converted += ok;
                failed += bad;
                if (error != null)
                {
                    errors.Add(error);
                    if (ok == 0)
                    {
                        broken = true;
                        break; // the tool fails as a whole (no Vulkan device, ...): stop instead of retrying every batch
                    }
                }

                Post(new UpscaleProgress(job.Method, UpscalePhase.Convert, start + batch.Count, pending.Count, (start + batch.Count) / (float)pending.Count, batch[^1].Path));
            }

            // Up to two more runs for the frames that failed (black pictures a busy GPU writes now and then, a file the
            // tool did not write); in one full waifu2x run 1 of 144 such frames needed the second.
            for (var pass = 0; pass < RetryPasses && !broken; pass++)
            {
                var retry = pending.Where(f => !TextureUpscale.IsComplete(f.Target)).ToList();
                if (retry.Count == 0)
                    break;
                GD.Print($"Texture upscaling: {retry.Count} frames failed, converting them once more");
                for (var start = 0; start < retry.Count; start += job.BatchSize)
                {
                    token.ThrowIfCancellationRequested();
                    var batch = retry.Skip(start).Take(job.BatchSize).ToList();
                    var (ok, _, _) = RunBatch(job, files, batch, work, _ => { }, token);
                    converted += ok;
                    failed -= ok;
                }

                if (failed <= 0)
                {
                    failed = 0;
                    errors.Clear(); // what went wrong in the first run is mended
                }
            }

            WriteManifest(manifest, frames, job.Directory);
            TryDeleteDirectory(work);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            TryDeleteDirectory(Path.Combine(job.Directory, "_work"));
            // What is finished stays usable (and the next run goes on from there).
            if (planned != null)
                TryWriteManifest(planned, frames, job.Directory);
        }
        catch (Exception e)
        {
            errors.Add(e.Message);
            if (planned != null)
                TryWriteManifest(planned, frames, job.Directory);
        }

        GD.Print($"Texture upscaling: {converted} converted, {skipped} skipped, {failed} failed{(cancelled ? ", cancelled" : "")} in {clock.Elapsed.TotalSeconds:0.0} s");
        Finish(new UpscaleResult(job.Method, UpscalePhase.Convert, converted, skipped, failed, cancelled, errors));
    }

    /// <summary>Creates the cache folder; one written by another method or other steps (<see cref="UpscaleToolSpec.PipelineVersion"/>) is emptied first.</summary>
    private static void PrepareDirectory(ConversionJob job)
    {
        var manifestFile = Path.Combine(job.Directory, UpscaleCatalog.ManifestName);
        if (UpscaleManifest.Read(manifestFile) is { } old && !old.IsCurrent(job.Tool))
        {
            GD.Print($"Texture upscaling: cache of {old.Method} pipeline version {old.Version} is replaced");
            TryDeleteDirectory(job.Directory);
        }

        System.IO.Directory.CreateDirectory(job.Directory);
    }

    /// <summary>Exports, upscales and finishes one batch. Returns the number written, failed, and an error of the run.</summary>
    private static (int Converted, int Failed, string? Error) RunBatch(ConversionJob job, GameFileSystem files, List<Frame> batch, string work,
        Action<float> progress, CancellationToken token)
    {
        var input = Path.Combine(work, "in");
        var output = Path.Combine(work, "out");
        TryDeleteDirectory(work);
        System.IO.Directory.CreateDirectory(input);
        System.IO.Directory.CreateDirectory(output);

        // Originals of the batch (each file parsed once).
        var sources = new Dictionary<string, TexFile>();
        var originals = new byte[batch.Count][];
        for (var i = 0; i < batch.Count; i++)
        {
            var frame = batch[i];
            if (!sources.TryGetValue(frame.Path, out var tex))
                sources[frame.Path] = tex = TexFile.Parse(files.Read(frame.Path));
            originals[i] = tex.Frames[frame.Index].Mips[0];
        }

        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, System.Environment.ProcessorCount / 2), CancellationToken = token };
        Parallel.For(0, batch.Count, parallel, i =>
        {
            var frame = batch[i];
            var pad = UpscaleCatalog.Padding(frame.Width, frame.Height);
            var rgb = UpscaleImaging.MirrorPad(UpscaleImaging.OpaqueRgb(originals[i], frame.Width, frame.Height), frame.Width, frame.Height, 3, pad);
            var image = Image.CreateFromData(frame.Width + 2 * pad, frame.Height + 2 * pad, false, Image.Format.Rgb8, rgb);
            image.SavePng(Path.Combine(input, $"{i:D5}.png"));
        });

        var error = RunTool(job, input, output, batch.Count, progress, token);

        var converted = 0;
        var failed = 0;
        Parallel.For(0, batch.Count, parallel, i =>
        {
            var frame = batch[i];
            var result = Path.Combine(output, $"{i:D5}.png");
            try
            {
                if (!File.Exists(result))
                {
                    Interlocked.Increment(ref failed);
                    return;
                }

                var image = new Image();
                if (image.LoadPngFromBuffer(File.ReadAllBytes(result)) != Error.Ok)
                    throw new InvalidDataException("unreadable result");
                if (image.GetFormat() is not (Image.Format.Rgb8 or Image.Format.Rgba8))
                    image.Convert(Image.Format.Rgb8);
                var channels = image.GetFormat() == Image.Format.Rgba8 ? 4 : 3;
                var pad = UpscaleCatalog.Padding(frame.Width, frame.Height);
                var networkScale = job.Tool.NetworkScale;
                if (image.GetWidth() != (frame.Width + 2 * pad) * networkScale || image.GetHeight() != (frame.Height + 2 * pad) * networkScale)
                    throw new InvalidDataException($"unexpected size {image.GetWidth()}x{image.GetHeight()}");
                var network = image.GetData();
                if (!UpscaleImaging.IsPlausible(originals[i], frame.Width, frame.Height, network, channels, networkScale, pad))
                    throw new InvalidDataException("implausible result (black or empty), left for another run");

                var rgba = job.Tool.RestoreOriginal
                    ? UpscaleImaging.Compose(originals[i], frame.Width, frame.Height, network, channels, networkScale, pad, job.Scale, UpscaleCatalog.Grain)
                    : UpscaleImaging.ComposeDirect(originals[i], frame.Width, frame.Height, network, channels, networkScale, pad, job.Scale);
                int w = frame.Width * job.Scale, h = frame.Height * job.Scale;
                var final = UpscaleImaging.IsOpaque(rgba)
                    ? Image.CreateFromData(w, h, false, Image.Format.Rgb8, ToRgb(rgba))
                    : Image.CreateFromData(w, h, false, Image.Format.Rgba8, rgba);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(frame.Target)!);
                var temp = frame.Target[..^4] + ".part.png";
                if (final.SavePng(temp) != Error.Ok)
                    throw new IOException("cannot write " + temp);
                File.Move(temp, frame.Target, overwrite: true);
                Interlocked.Increment(ref converted);
            }
            catch (Exception e)
            {
                Interlocked.Increment(ref failed);
                GD.PushWarning($"Texture upscaling: {frame.Path} frame {frame.Index}: {e.Message}");
            }
        });

        TryDeleteDirectory(work);
        return (converted, failed, error);
    }

    /// <summary>One hidden run of the method's tool over a folder; reports the share of results written. Null on success.</summary>
    private static string? RunTool(ConversionJob job, string input, string output, int count, Action<float> progress, CancellationToken token)
    {
        var tail = new Queue<string>();
        var name = job.Tool.Name;
        using var process = new Process { StartInfo = UpscaleTool.StartInfo(job.Exe, job.Tool.Arguments(input, output, job.Model, job.Exe)) };
        void Keep(string? line)
        {
            // Per-image percentages ("12,50%") are noise; keep the last real messages for errors.
            if (string.IsNullOrWhiteSpace(line) || line.TrimEnd().EndsWith('%'))
                return;
            lock (tail)
            {
                tail.Enqueue(line.Trim());
                if (tail.Count > 6)
                    tail.Dequeue();
            }
        }

        process.OutputDataReceived += (_, e) => Keep(e.Data);
        process.ErrorDataReceived += (_, e) => Keep(e.Data);
        try
        {
            if (!process.Start())
                return UiText.F("{0} startet nicht.", name);
            _process = process;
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
            var seen = 0;
            var sinceLast = Stopwatch.StartNew();
            while (!process.WaitForExit(250))
            {
                if (token.IsCancellationRequested)
                {
                    UpscaleTool.Kill(process);
                    token.ThrowIfCancellationRequested();
                }

                var now = System.IO.Directory.EnumerateFiles(output, "*.png").Count();
                progress(now / (float)count);
                if (now != seen)
                {
                    seen = now;
                    sinceLast.Restart();
                }
                else if (sinceLast.Elapsed > StallLimit)
                {
                    // Seen once with waifu2x on a busy GPU: 159 of 160 pictures written, then no progress. The frames
                    // missing are converted again at the end of the run.
                    GD.Print($"Texture upscaling: {name} wrote nothing for {StallLimit.TotalSeconds:0} s ({now} of {count}), stopped");
                    UpscaleTool.Kill(process);
                    break;
                }
            }

            process.WaitForExit(); // flush the redirected output
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            UpscaleTool.Kill(process);
            return $"{name}: {e.Message}";
        }
        finally
        {
            Interlocked.CompareExchange(ref _process, null, process);
        }

        var written = System.IO.Directory.EnumerateFiles(output, "*.png").Count();
        if (written >= count)
            return null;
        lock (tail)
            return UiText.P("{0} (Exit-Code {1}) hat {2} von {3} Bild geschrieben: {4}", "{0} (Exit-Code {1}) hat {2} von {3} Bildern geschrieben: {4}", count, name,
                process.ExitCode, written, count, string.Join(" | ", tail));
    }

    private static byte[] ToRgb(byte[] rgba)
    {
        var rgb = new byte[rgba.Length / 4 * 3];
        for (int i = 0, j = 0; i < rgba.Length; i += 4, j += 3)
        {
            rgb[j] = rgba[i];
            rgb[j + 1] = rgba[i + 1];
            rgb[j + 2] = rgba[i + 2];
        }

        return rgb;
    }

    private static void TryWriteManifest(UpscaleManifest manifest, List<Frame> frames, string directory)
    {
        try
        {
            WriteManifest(manifest, frames, directory);
        }
        catch (Exception e)
        {
            GD.PushWarning($"Texture upscaling: manifest: {e.Message}");
        }
    }

    private static void WriteManifest(UpscaleManifest manifest, List<Frame> frames, string directory)
    {
        long bytes = 0;
        var present = 0;
        foreach (var frame in frames)
        {
            var info = new FileInfo(frame.Target);
            if (!info.Exists || info.Length == 0)
                continue;
            present++;
            bytes += info.Length;
        }

        manifest.Converted = present;
        manifest.Bytes = bytes;
        manifest.Complete = present == frames.Count;
        manifest.Written = DateTime.UtcNow;
        File.WriteAllText(Path.Combine(directory, UpscaleCatalog.ManifestName), manifest.ToJson());
    }

    private void Post(UpscaleProgress progress) => _mainThread.Enqueue(() =>
    {
        RunningPhase = progress.Phase;
        RunningMethod = progress.Method;
        LastProgress = progress;
        ProgressChanged?.Invoke(progress);
    });

    private void Finish(UpscaleResult result) => _mainThread.Enqueue(() =>
    {
        RunningPhase = null;
        RunningMethod = null;
        LastProgress = null;
        TextureUpscale.Refresh();
        // A conversion of the method in use (or the one chosen, if it had nothing yet) shows its new frames at once.
        if (result.Phase == UpscalePhase.Convert && result.Converted > 0 && TextureUpscale.HasLoaded && GameAssets.Files != null &&
            (TextureUpscale.ActiveMethod == result.Method || TextureUpscale.Wanted == result.Method))
            TextureSwitch.Request(this, reload: TextureUpscale.ActiveMethod == result.Method);
        foreach (var error in result.Errors)
            GD.PushWarning("Texture upscaling: " + error);
        Completed?.Invoke(result);
    });

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (System.IO.Directory.Exists(path))
                System.IO.Directory.Delete(path, recursive: true);
        }
        catch (Exception)
        {
            // Best effort (a virus scanner may hold a file).
        }
    }

    private bool Fail(string message)
    {
        LastError = message;
        GD.PushWarning(message);
        return false;
    }
}
