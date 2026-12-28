using Godot;

namespace Earth2150.UI;

/// <summary>
/// A label that wraps at the width it is given and knows its height at once. Godot's own minimum size of a wrapped label
/// follows only with the next frame, and what stands below it would overlap it until then. For labels placed by hand
/// (<see cref="Fit"/>); the text is measured only when it or the width changes, so a call per frame costs nothing.
/// </summary>
public partial class WrappedLabel : Label
{
    private float _width = -1, _height;

    public WrappedLabel()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        AutowrapMode = TextServer.AutowrapMode.WordSmart;
    }

    /// <summary>Sets the text; use this instead of <see cref="Label.Text"/>, which would keep the old height.</summary>
    public void Say(string text)
    {
        Text = text;
        _width = -1;
    }

    /// <summary>Wraps the text at <paramref name="width"/> and returns its height.</summary>
    public float Fit(float width)
    {
        if (!IsInsideTree())
            return _height; // no font to measure with yet
        if (width != _width)
        {
            _width = width;
            Size = new Vector2(width, 0);
            var lines = GetLineCount(); // shapes the text for the size just set
            _height = (lines - 1) * GetThemeConstant("line_spacing");
            for (var i = 0; i < lines; i++)
                _height += GetLineHeight(i);
        }

        var size = new Vector2(width, _height);
        if (Size != size)
            Size = size;
        return _height;
    }
}
