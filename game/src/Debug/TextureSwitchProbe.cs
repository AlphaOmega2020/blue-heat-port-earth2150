using Earth2150.Core;
using Earth2150.Rendering;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// DEBUG ONLY: <c>--upscale-switch=METHOD,METHOD,…</c> (off, waifu2x, realesrgan, realsr) switches the option
/// "Texturen hochskalieren" live in a running game, one step every few seconds, as the options page does (the choice is
/// overridden, not saved). Each step checks that the message „Texturen werden geladen …“ appeared and went away, that
/// every loaded texture was replaced and every textured mesh material shows one of the new ones, and the terrain's tile
/// size (64 texels original, more upscaled), and measures the longest frame while it ran. Prints <c>UPSCALE SWITCH
/// to=… message=seen,gone prepare=… ms apply=… ms longest_frame=… ms tiles=A-&gt;B texels=X-&gt;Y … ok|FAIL</c> per step and <c>UPSCALE SWITCH DONE pass|fail</c>, then
/// quits unless <c>--upscale-switch-stay</c> is given (e.g. with <c>--replay-selftest</c>, which then shows that the
/// switches do not change the simulation: its replay checkpoints still match). Installed by <see cref="RunFlags"/>.
/// </summary>
public partial class TextureSwitchProbe : Node
{
    private readonly Queue<UpscaleMethod> _steps = new();
    private readonly bool _stay;
    private UpscaleMethod _target;
    private readonly ulong _everyMs;
    private bool _failed;
    private ulong _nextAt;
    private readonly ulong _giveUpAt = Time.GetTicksMsec() + 180_000;
    private ulong _lastFrameUs;
    private bool _switching;
    private bool _messageSeen;
    private double _longestFrame;
    private (int Tiles, long Texels, ulong[] Ids, int Materials, int Current) _before = (0, 0, [], 0, 0);
    private UpscaleMethod _beforeActive;

    private TextureSwitchProbe(IEnumerable<UpscaleMethod> steps, bool stay, double everySeconds)
    {
        foreach (var step in steps)
            _steps.Enqueue(step);
        _stay = stay;
        _everyMs = (ulong)(everySeconds * 1000);
    }

    public TextureSwitchProbe() : this([], true, 3)
    {
    }

    public static void Install(SceneTree tree, IReadOnlyList<string> args)
    {
        var arg = args.FirstOrDefault(a => a.StartsWith("--upscale-switch=", StringComparison.Ordinal));
        if (arg == null)
            return;
        var steps = arg["--upscale-switch=".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(UpscaleTools.Parse).ToList();
        if (steps.Any(s => s == null))
        {
            GD.PushError($"{arg}: expected methods off, waifu2x, realesrgan, realsr");
            return;
        }

        // --upscale-switch-every=SECONDS: real time between the steps (default 3; the first one a second later).
        var every = args.FirstOrDefault(a => a.StartsWith("--upscale-switch-every=", StringComparison.Ordinal)) is { } e &&
                    double.TryParse(e["--upscale-switch-every=".Length..], System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 3;
        tree.Root.CallDeferred(Node.MethodName.AddChild, new TextureSwitchProbe(steps.Select(m => m!.Value), args.Contains("--upscale-switch-stay"), every)
        {
            Name = "TextureSwitchProbe", ProcessMode = ProcessModeEnum.Always,
        });
    }

    public override void _Process(double delta)
    {
        // Frame times in real time (the game may run faster than real time, e.g. a replay self-test).
        var nowUs = Time.GetTicksUsec();
        var frameMs = _lastFrameUs == 0 ? 0 : (nowUs - _lastFrameUs) / 1000.0;
        _lastFrameUs = nowUs;
        var now = Time.GetTicksMsec();
        if (_switching)
        {
            _longestFrame = Math.Max(_longestFrame, frameMs);
            _messageSeen |= TextureSwitch.MessageShown;
            if (TextureSwitch.IsRunning)
                return;
            _switching = false;
            Report();
            _nextAt = now + _everyMs;
            return;
        }

        if (Terrain() is not { TileTextures: not null })
        {
            // No map yet (or a scene change).
            if (now > _giveUpAt && _nextAt == 0)
            {
                GD.Print("UPSCALE SWITCH DONE fail (no terrain found)");
                SetProcess(false);
                if (!_stay)
                    GetTree().Quit(1);
            }

            return;
        }

        if (_nextAt == 0)
            _nextAt = now + _everyMs + 1000;
        if (now < _nextAt)
            return;
        if (_steps.Count == 0)
        {
            GD.Print($"UPSCALE SWITCH DONE {(_failed ? "fail" : "pass")}");
            SetProcess(false);
            if (!_stay)
                GetTree().Quit(_failed ? 1 : 0);
            return;
        }

        _target = _steps.Dequeue();
        _before = Measure();
        _beforeActive = TextureUpscale.ActiveMethod;
        _messageSeen = false;
        _longestFrame = 0;
        var completed = TextureSwitch.Completed;
        TextureUpscale.OverrideRequested(_target);
        TextureUpscale.ApplyChoice(this);
        _switching = true;
        if (TextureUpscale.Wanted == TextureUpscale.ActiveMethod && TextureSwitch.Completed == completed && !TextureSwitch.IsRunning)
            GD.Print($"UPSCALE SWITCH to={UpscaleTools.Key(_target)}: already shown (wanted {UpscaleTools.Key(TextureUpscale.Wanted)})");
    }

    private void Report()
    {
        var after = Measure();
        var active = TextureUpscale.ActiveMethod;
        var expected = _target != UpscaleMethod.Off && TextureUpscale.HasConversion(_target) ? _target : UpscaleMethod.Off;
        var changed = after.Ids.Count(id => !_before.Ids.Contains(id));
        var swapped = _beforeActive == active || changed == after.Ids.Length; // every loaded texture is a new one
        var tilesOk = expected == UpscaleMethod.Off || !TileSetComplete(expected) ? after.Tiles == 64 : after.Tiles == 64 * TextureUpscale.Scale;
        var materialsOk = after.Current == after.Materials;
        var needed = _beforeActive != expected; // nothing to switch (the method has no conversion, or is shown already): no message
        var ok = active == expected && (!needed || (_messageSeen && swapped)) && !TextureSwitch.MessageShown && tilesOk && materialsOk;
        _failed |= !ok;
        GD.Print($"UPSCALE SWITCH to={UpscaleTools.Key(_target)} active={UpscaleTools.Key(active)} message={(_messageSeen ? "seen" : "missing")},{(TextureSwitch.MessageShown ? "still" : "gone")} " +
                 $"prepare={TextureSwitch.LastPrepareMs:0}ms apply={TextureSwitch.LastApplyMs:0}ms longest_frame={_longestFrame:0}ms " +
                 $"tiles={_before.Tiles}->{after.Tiles} texels={_before.Texels}->{after.Texels} textures_replaced={changed}/{after.Ids.Length} " +
                 $"materials_on_new={after.Current}/{after.Materials} {(ok ? "ok" : "FAIL")}");
    }

    private (int Tiles, long Texels, ulong[] Ids, int Materials, int Current) Measure()
    {
        var stats = GameAssets.TextureStats();
        return (Terrain()?.TileTextures?.GetWidth() ?? 0, stats.Texels, stats.Ids, stats.Materials, stats.Current);
    }

    /// <summary>The cache of <paramref name="method"/> has every tile of the terrain's set (then the terrain must show them).</summary>
    private bool TileSetComplete(UpscaleMethod method)
    {
        if (Terrain()?.TileTextures is not { } tiles)
            return false;
        var directory = TextureUpscale.DirectoryOf(method);
        return Enumerable.Range(0, tiles.GetLayers()).All(i => TextureUpscale.IsComplete(UpscaleCatalog.FrameFile(directory, $"terrains\\teren{_tileSet}.tex", i)));
    }

    private int _tileSet;

    /// <summary>The visible map terrain (script classes are not found by FindChildren's type filter, so the tree is walked).</summary>
    private TerrainRenderer? Terrain()
    {
        TerrainRenderer? Walk(Node node)
        {
            if (node is TerrainRenderer { TerrainMaterial: not null } terrain && terrain.IsVisibleInTree())
                return terrain;
            foreach (var child in node.GetChildren())
            {
                if (Walk(child) is { } found)
                    return found;
            }

            return null;
        }

        var result = Walk(GetTree().Root);
        if (result != null)
            _tileSet = result.TileSetNumber;
        return result;
    }
}
