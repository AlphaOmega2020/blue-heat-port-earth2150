using System.Diagnostics;
using System.Text.RegularExpressions;
using Earth2150.Core;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// DEBUG ONLY (<c>res://scenes/debug/TextureUpscale.tscn</c>): drives the texture option without the menus, for the
/// method named by <c>--upscale=waifu2x|realesrgan|realsr</c> (default Real-ESRGAN).
/// <list type="bullet">
/// <item><c>--upscale-download</c>: downloads and checks the tool into its path argument (<c>--waifu2x=DIR</c>,
/// <c>--realesrgan=DIR</c>, <c>--realsr=DIR</c>); prints <c>UPSCALE DOWNLOAD ok|failed</c>.</item>
/// <item><c>--upscale-convert[=REGEX]</c>: converts every texture the method upscales (or those whose path matches) into
/// <c>--texture-cache=DIR</c>; prints <c>UPSCALE CONVERT converted=… skipped=… failed=… seconds=…</c>.</item>
/// <item><c>--upscale-bench=LEVEL</c>: loads a level with terrain and units (as the game does, with the method of
/// <c>--upscale=…</c> or off), renders a few frames in a hidden window and prints <c>UPSCALE BENCH … load=… texmem=…</c>.</item>
/// </list>
/// All modes honour <c>--no-save</c> (use the DIR arguments) and quit when done.
/// </summary>
public partial class TextureUpscaleDebug : Node3D
{
    private readonly Dictionary<string, string> _args = new(StringComparer.OrdinalIgnoreCase);
    private int _frames = -1;
    private double _loadSeconds;
    private string _level = "";

    public override void _Ready()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            var trimmed = arg.TrimStart('-');
            var eq = trimmed.IndexOf('=');
            _args[eq < 0 ? trimmed : trimmed[..eq]] = eq < 0 ? "" : trimmed[(eq + 1)..].Trim('"');
        }

        if (!GameAssets.Mount(_args.GetValueOrDefault("game-dir"), out var error))
        {
            GD.PushError(error);
            GetTree().Quit(1);
            return;
        }

        if (_args.ContainsKey("upscale-download"))
            Download();
        else if (_args.TryGetValue("upscale-convert", out var filter))
            Convert(filter);
        else if (_args.TryGetValue("upscale-bench", out var level))
            Bench(level.Length > 0 ? level : "_Skirmish8");
        else
        {
            GD.PushError("TextureUpscale debug scene: pass --upscale-download, --upscale-convert[=REGEX] or --upscale-bench=LEVEL");
            GetTree().Quit(1);
        }
    }

    private TextureUpscaler NewUpscaler()
    {
        var upscaler = new TextureUpscaler { Name = "Upscaler" };
        AddChild(upscaler);
        return upscaler;
    }

    private void Download()
    {
        var upscaler = NewUpscaler();
        var lastReported = -1;
        upscaler.ProgressChanged += p =>
        {
            var percent = (int)(p.Fraction * 10) * 10;
            if (percent != lastReported)
                GD.Print($"UPSCALE DOWNLOAD progress {percent} %");
            lastReported = percent;
        };
        var method = TextureUpscale.CommandLineMethod;
        upscaler.Completed += r =>
        {
            GD.Print($"UPSCALE DOWNLOAD {UpscaleTools.Key(method)} {(r.Failed == 0 && !r.Cancelled ? "ok" : "failed")} tool={UpscaleTool.For(method)?.Locate()} {string.Join(" | ", r.Errors)}");
            GetTree().Quit(r.Failed == 0 ? 0 : 1);
        };
        if (!upscaler.StartDownload(method))
        {
            GD.Print($"UPSCALE DOWNLOAD failed {upscaler.LastError}");
            GetTree().Quit(1);
        }
    }

    private void Convert(string filter)
    {
        var upscaler = NewUpscaler();
        if (filter.Length > 0)
        {
            var regex = new Regex(filter, RegexOptions.IgnoreCase);
            upscaler.PathFilter = regex.IsMatch;
        }

        var clock = Stopwatch.StartNew();
        var lastReported = -1;
        upscaler.ProgressChanged += p =>
        {
            var percent = (int)(p.Fraction * 20) * 5;
            if (p.Phase == UpscalePhase.Convert && percent != lastReported)
                GD.Print($"UPSCALE CONVERT progress {percent} % ({p.Finished}/{p.Total}) {clock.Elapsed.TotalSeconds:0} s {p.Item}");
            lastReported = percent;
        };
        var method = TextureUpscale.CommandLineMethod;
        upscaler.Completed += r =>
        {
            var manifest = TextureUpscale.ManifestOf(method);
            GD.Print($"UPSCALE CONVERT {UpscaleTools.Key(method)} converted={r.Converted} skipped={r.Skipped} failed={r.Failed} cancelled={r.Cancelled} " +
                     $"seconds={clock.Elapsed.TotalSeconds:0.0} textures={manifest?.Textures.Count} frames={manifest?.Frames} " +
                     $"complete={manifest?.Complete} mb={(manifest?.Bytes ?? 0) / 1048576.0:0.0} dir={TextureUpscale.DirectoryOf(method)} {string.Join(" | ", r.Errors)}");
            GetTree().Quit(r.Failed == 0 && r.Errors.Count == 0 ? 0 : 1);
        };
        if (!upscaler.StartConversion(method))
        {
            GD.Print($"UPSCALE CONVERT failed {upscaler.LastError}");
            GetTree().Quit(1);
        }
    }

    private void Bench(string level)
    {
        _level = level;
        var clock = Stopwatch.StartNew();
        var statics = new Node3D { Name = "Objects" };
        AddChild(statics);
        var loaded = LevelLoader.Load(level, statics);
        var terrain = new TerrainRenderer { Name = "Terrain", Lava = loaded.Mission.Mode == 2 };
        AddChild(terrain);
        terrain.Build(loaded.Terrain);
        var view = new SimulationView { Name = "Simulation", HeightSampler = terrain.SampleHeight };
        AddChild(view);
        view.Initialize(loaded.World);
        _loadSeconds = clock.Elapsed.TotalSeconds;

        AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-52, -35, 0) });
        var camera = new Camera3D { Current = true, Far = 4000 };
        AddChild(camera);
        var center = new Vector3(loaded.Terrain.CellsX / 2f, 0, loaded.Terrain.CellsY / 2f);
        camera.Position = center + new Vector3(0, 220, 160);
        camera.LookAt(center);
        _frames = 0;
    }

    public override void _Process(double delta)
    {
        if (_frames < 0 || ++_frames < 10)
            return;
        _frames = -1;
        var textures = RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TextureMemUsed) / 1048576.0;
        var video = RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.VideoMemUsed) / 1048576.0;
        GD.Print($"UPSCALE BENCH level={_level} upscale={UpscaleTools.Key(TextureUpscale.ActiveMethod)} load={_loadSeconds:0.00}s " +
                 $"texmem={textures:0.0}MB videomem={video:0.0}MB cache={(TextureUpscale.Active ? TextureUpscale.DirectoryOf(TextureUpscale.ActiveMethod) : "-")}");
        foreach (var child in GetChildren())
            child.QueueFree();
        GameAssets.Shutdown();
        GetTree().Quit();
    }
}
