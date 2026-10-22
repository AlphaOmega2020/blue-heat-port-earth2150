using Godot;

namespace Earth2150.Menu;

/// <summary>
/// "--capture=FILE.png" for the menu scene: saves the viewport after <see cref="Frames"/> frames and quits. Runs while
/// the tree is paused (pause-menu screenshots).
/// </summary>
public partial class FrameCapture : Node
{
    public string Path { get; set; } = "";
    public int Frames { get; set; } = 90;

    private int _frame;

    public override void _Ready() => ProcessMode = ProcessModeEnum.Always;

    public override void _Process(double delta)
    {
        if (++_frame != Frames || Path.Length == 0)
            return;
        var image = GetViewport().GetTexture().GetImage();
        image.SavePng(Path);
        GD.Print($"Captured {Path}");
        GetTree().Quit();
    }
}
