using Earth2150.Core;
using Earth2150.Formats.Text;
using Godot;

namespace Earth2150.Audio;

/// <summary>
/// Full-screen player for the original videos (<c>Video\*.wd1</c>, converted to Ogg Theora by <see cref="MediaConverter"/>)
/// with the subtitles from <c>Language\subtitles.txt</c>. Cue times there are fractions of the clip length.
/// Esc, ui_cancel or a mouse click skips; input is ignored in <c>--capture</c> runs. Emits <see cref="SignalName.Finished"/>
/// (also right away when the clip is not converted) and frees itself unless <see cref="FreeOnFinish"/> is false.
/// Runs while the tree is paused, so the caller may pause the game during a cutscene.
/// </summary>
public partial class CutscenePlayer : Control
{
    [Signal]
    public delegate void FinishedEventHandler(bool skipped);

    public bool FreeOnFinish { get; set; } = true;

    /// <summary>Bus for the video's soundtrack (speech + music, so Master by default).</summary>
    public string AudioBus { get; set; } = AudioBuses.Master;

    public string? ClipName { get; private set; }
    public bool IsPlaying => _video?.IsPlaying() == true;

    private static SubtitleFile? _subtitleFile;
    private static bool _subtitlesUnavailable;

    private VideoStreamPlayer _video = null!;
    private AspectRatioContainer _frame = null!;
    private Label _subtitle = null!;
    private CutsceneSubtitles? _cues;
    private string? _pending;
    private bool _finished, _ratioSet;
    private Vector2 _laidOutSize;

    /// <summary>Subtitles of the mounted install, loaded on first use (null if unavailable).</summary>
    public static SubtitleFile? Subtitles
    {
        get
        {
            if (_subtitleFile != null || _subtitlesUnavailable || GameAssets.Files == null)
                return _subtitleFile;
            try
            {
                _subtitleFile = SubtitleFile.Load(GameAssets.Files);
            }
            catch (Exception e)
            {
                _subtitlesUnavailable = true;
                GD.PushWarning($"Subtitles: {e.Message}");
            }

            return _subtitleFile;
        }
    }

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;

        var background = new ColorRect { Name = "Background", Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore };
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(background);

        _frame = new AspectRatioContainer
        {
            Name = "Frame",
            Ratio = 4f / 3f,
            StretchMode = AspectRatioContainer.StretchModeEnum.Fit,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _frame.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_frame);

        _video = new VideoStreamPlayer { Name = "Video", Expand = true, Bus = AudioBus, MouseFilter = MouseFilterEnum.Ignore };
        _video.Finished += () => Finish(false);
        _frame.AddChild(_video);

        _subtitle = new Label
        {
            Name = "Subtitle",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _subtitle.AddThemeColorOverride("font_color", new Color(1f, 1f, 0.92f));
        _subtitle.AddThemeColorOverride("font_outline_color", Colors.Black);
        _subtitle.AddThemeConstantOverride("outline_size", 8);
        AddChild(_subtitle);

        if (_pending != null)
            Play(_pending);
    }

    /// <summary>Starts a clip by name (e.g. <c>CS101</c>, <c>intro3</c>). Returns false (and finishes on the next frame) if not converted.</summary>
    public bool Play(string clipName)
    {
        ClipName = clipName;
        if (!IsNodeReady())
        {
            _pending = clipName;
            return MediaCache.HasVideo(clipName);
        }

        _pending = null;
        _finished = false;
        _ratioSet = false;
        if (!MediaCache.HasVideo(clipName))
        {
            GD.Print($"Cutscene {clipName}: no converted video in {MediaCache.VideoDirectory}; skipping.");
            Callable.From(() => Finish(false)).CallDeferred();
            return false;
        }

        _cues = Subtitles?.Find(clipName);
        _subtitle.Text = "";
        _laidOutSize = default;
        _video.Bus = AudioBus;
        _video.Stream = new VideoStreamTheora { File = MediaCache.VideoPath(clipName) };
        _video.Play();
        return true;
    }

    /// <summary>Stops playback and finishes as skipped.</summary>
    public void Skip() => Finish(true);

    public override void _Process(double delta)
    {
        if (_finished || !_video.IsPlaying())
            return;

        if (!_ratioSet && _video.GetVideoTexture() is { } texture && texture.GetHeight() > 0)
        {
            _frame.Ratio = (float)texture.GetWidth() / texture.GetHeight();
            _ratioSet = true;
        }

        LayoutSubtitle();
        var length = _video.GetStreamLength();
        // Option "Untertitel" (Menu.GameSettings.Subtitles), live.
        _subtitle.Text = Menu.GameSettings.Subtitles && _cues != null && length > 0 ? _cues.TextAt((float)(_video.StreamPosition / length)) ?? "" : "";
    }

    public override void _Input(InputEvent @event)
    {
        if (_finished || RunFlags.Capture || !IsVisibleInTree())
            return;

        var skip = @event switch
        {
            InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } => true,
            InputEventMouseButton { Pressed: true } => true,
            _ => @event.IsActionPressed("ui_cancel"),
        };
        if (!skip)
            return;
        GetViewport().SetInputAsHandled();
        Skip();
    }

    private void LayoutSubtitle()
    {
        // PosY 0 → bottom, 1 → top (placement in the original is unverified).
        var size = GetRect().Size;
        if (size == _laidOutSize)
            return;
        _laidOutSize = size;
        var fontSize = Mathf.Max(14, Mathf.RoundToInt(size.Y * 0.03f));
        _subtitle.AddThemeFontSizeOverride("font_size", fontSize);
        var height = fontSize * 3.2f;
        var margin = size.Y * 0.04f;
        var top = _cues?.PosY == 1 ? margin : size.Y - margin - height;
        _subtitle.Position = new Vector2(size.X * 0.1f, top);
        _subtitle.Size = new Vector2(size.X * 0.8f, height);
    }

    private void Finish(bool skipped)
    {
        if (_finished)
            return;
        _finished = true;
        if (IsNodeReady())
        {
            if (_video.IsPlaying())
                _video.Stop();
            _subtitle.Text = "";
        }

        EmitSignal(SignalName.Finished, skipped);
        if (FreeOnFinish)
            QueueFree();
    }
}
