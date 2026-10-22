using System.Diagnostics;
using Earth2150.Core;
using Earth2150.Menu;
using Earth2150.World;
using Godot;

namespace Earth2150.Rendering;

/// <summary>
/// A live switch of the option "Texturen hochskalieren" (<see cref="TextureUpscale.ApplyChoice"/>): a message
/// „Texturen werden geladen …“ over everything (also over the pause menu), the textures of the new method prepared in
/// the background while the game goes on (every loaded texture and its derived normal and ORM maps, and every loaded
/// terrain tile set with its relief and detail layers: <see cref="GameAssets.PrepareTextureSwap"/>,
/// <see cref="TerrainTextures.Prepare"/>), then all of them put in place in one frame (only the uploads to the GPU), so
/// a map never shows two sources at once. A terrain set switches only when its cache has all 512 tiles (else it stays
/// original, as at a map load). Presentation only: nothing of the simulation is touched. A choice changed again while
/// one switch runs is applied right after it. Timings of the last switch: <see cref="LastPrepareMs"/>,
/// <see cref="LastApplyMs"/> (the frame the game stands still for).
/// </summary>
public partial class TextureSwitch : CanvasLayer
{
    private static TextureSwitch? _current;

    /// <summary>A switch is under way (its message is up).</summary>
    public static bool IsRunning => _current != null && IsInstanceValid(_current);

    /// <summary>The message is on screen (debug checks).</summary>
    public static bool MessageShown => IsRunning && _current!._panel is { } panel && panel.IsVisibleInTree();

    public static double LastPrepareMs { get; private set; }
    public static double LastApplyMs { get; private set; }
    public static int Completed { get; private set; }

    private enum Step
    {
        Show,
        Preparing,
        Hide,
    }

    private Step _step;
    private bool _reload;
    private int _shownFrames;
    private UpscaleMethod _target;
    private Task<(GameAssets.TextureSwap Textures, List<TerrainTextures.PreparedSet> Terrain)>? _task;
    private Stopwatch _clock = new();
    private PanelContainer? _panel;

    /// <summary>
    /// Starts a switch to <see cref="TextureUpscale.Wanted"/> unless it is shown already (<paramref name="reload"/>: also
    /// then, to show frames a conversion just added); a running switch follows up by itself.
    /// </summary>
    public static void Request(Node anyNode, bool reload = false)
    {
        if (IsRunning)
        {
            _current!._reload |= reload;
            return;
        }

        if (!reload && TextureUpscale.Wanted == TextureUpscale.ActiveMethod)
            return;
        _current = new TextureSwitch { Name = "TextureSwitch", _reload = reload };
        anyNode.GetTree().Root.CallDeferred(Node.MethodName.AddChild, _current);
    }

    public override void _Ready()
    {
        Layer = 120; // above the HUD, the pause menu (60) and cutscenes (90)
        ProcessMode = ProcessModeEnum.Always;
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(center);
        _panel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _panel.AddThemeStyleboxOverride("panel", MenuStyle.Box(MenuStyle.PanelBgSolid, MenuStyle.Line, 1, 4, 18));
        _panel.AddChild(MenuWidgets.Text(UiText.L("Texturen werden geladen …"), 20, MenuStyle.Text));
        center.AddChild(_panel);
        _step = Step.Show;
    }

    public override void _Process(double delta)
    {
        switch (_step)
        {
            case Step.Show:
                // The message is drawn once before anything else happens.
                if (++_shownFrames < 2)
                    return;
                Start();
                break;
            case Step.Preparing:
                if (_task is not { IsCompleted: true } task)
                    return;
                Finish(task);
                break;
            case Step.Hide:
                _current = null;
                QueueFree();
                break;
        }
    }

    private void Start()
    {
        _target = TextureUpscale.Wanted;
        if ((_target == TextureUpscale.ActiveMethod && !_reload) || GameAssets.Files == null)
        {
            _step = Step.Hide;
            return;
        }

        _reload = false;

        // The keys are taken here, on the main thread; textures loaded meanwhile are loaded again when applying.
        var (textures, maps) = GameAssets.LoadedTextureKeys();
        var sets = TerrainTextures.LoadedSets.ToArray();
        var target = _target;
        GD.Print($"Texture upscaling: switching to {UpscaleTools.Key(target)} ({textures.Length} textures, {maps.Length} material maps, tile sets {string.Join(",", sets)})");
        _clock = Stopwatch.StartNew();
        _task = Task.Run(() =>
        {
            var swap = GameAssets.PrepareTextureSwap(target, textures, maps);
            var terrain = sets.Select(n => TerrainTextures.Prepare(target, n)).ToList();
            return (swap, terrain);
        });
        _step = Step.Preparing;
    }

    private void Finish(Task<(GameAssets.TextureSwap Textures, List<TerrainTextures.PreparedSet> Terrain)> task)
    {
        LastPrepareMs = _clock.Elapsed.TotalMilliseconds;
        if (task.IsFaulted)
        {
            GD.PushError($"Texture upscaling: switch to {UpscaleTools.Key(_target)} failed: {task.Exception?.GetBaseException().Message}");
            _step = Step.Hide;
            return;
        }

        var apply = Stopwatch.StartNew();
        var (textures, terrain) = task.Result;
        TextureUpscale.SetActive(_target);
        foreach (var set in terrain)
            TerrainTextures.Install(set);
        GameAssets.ApplyTextureSwap(textures);
        TextureUpscale.RaiseApplied();
        LastApplyMs = apply.Elapsed.TotalMilliseconds;
        Completed++;
        GD.Print($"Texture upscaling: switched live to {UpscaleTools.Key(_target)}: prepared in {LastPrepareMs:0} ms while the game ran, " +
                 $"applied in {LastApplyMs:0} ms");

        // Changed again meanwhile: the next switch at once, under the same message.
        if (TextureUpscale.Wanted != TextureUpscale.ActiveMethod || _reload)
        {
            Start();
            return;
        }

        _step = Step.Hide;
    }
}
