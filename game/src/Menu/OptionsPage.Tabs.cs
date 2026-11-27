using Earth2150.Core;
using Godot;

namespace Earth2150.Menu;

/// <summary>
/// The five tabs of the settings page: the row of tab buttons and one scrolled page per category, of which one shows.
/// All are built at once, so event handlers always find their widgets. A category's two columns stand side by side where
/// they fit and under each other otherwise (a large "Größe der Oberfläche"). The open category lasts until the game
/// quits, so a page rebuilt for a new language, size or window shows it again; nothing is saved. Debug:
/// <c>--menu-demo=keys</c>, <c>--menu-convert</c> and <c>--menu-upscale=METHOD</c> open their category, once per run.
/// </summary>
public partial class OptionsPage
{
    /// <summary>The tabs in their order; the QA driver finds a tab as "Tab{name}" and its page as "Category{name}".</summary>
    public enum Category
    {
        Game,
        Gameplay,
        Graphics,
        Sound,
        Controls,
    }

    private static Category _category = Category.Game;
    private static bool _debugCategoryTaken;
    private readonly ScrollContainer[] _categoryPages = new ScrollContainer[Enum.GetValues<Category>().Length];

    private static string CategoryName(Category category) => category switch
    {
        Category.Game => UiText.L("Spiel"),
        Category.Gameplay => UiText.L("Spielablauf"),
        // The original's own names for these three tabs of its settings.
        Category.Graphics => MenuText.T("translateSettingsTabGraphics", "Grafik"),
        Category.Sound => MenuText.T("translateSettingsTabSound", "Audio"),
        _ => MenuText.T("translateSettingsTabKeyboard", "Bedienung"),
    };

    private void BuildCategories(VBoxContainer body)
    {
        TakeDebugCategory();

        var tabs = new HFlowContainer();
        tabs.AddThemeConstantOverride("h_separation", MenuStyle.Px(6));
        tabs.AddThemeConstantOverride("v_separation", MenuStyle.Px(6));
        body.AddChild(tabs);

        var group = new ButtonGroup();
        foreach (var category in Enum.GetValues<Category>())
        {
            var button = new Button
            {
                Text = CategoryName(category), ToggleMode = true, ButtonGroup = group, ButtonPressed = category == _category,
                FocusMode = FocusModeEnum.All, CustomMinimumSize = MenuStyle.Px(150, 36), Name = $"Tab{category}",
            };
            button.Pressed += () =>
            {
                MenuSounds.Click();
                ShowCategory(category);
            };
            tabs.AddChild(button);

            var scroll = new ScrollContainer
            {
                Name = $"Category{category}", Visible = category == _category, SizeFlagsVertical = SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            };
            body.AddChild(scroll);
            _categoryPages[(int)category] = scroll;

            var columns = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            columns.AddThemeConstantOverride("h_separation", MenuStyle.Px(56));
            columns.AddThemeConstantOverride("v_separation", MenuStyle.Px(18));
            scroll.AddChild(columns);
            var first = Column();
            var second = Column();
            columns.AddChild(first);
            columns.AddChild(second);
            BuildCategory(category, first, second);
        }
    }

    private void BuildCategory(Category category, VBoxContainer first, VBoxContainer second)
    {
        switch (category)
        {
            case Category.Game:
                BuildGame(first, second);
                break;
            case Category.Gameplay:
                BuildGameplay(first, second);
                break;
            case Category.Graphics:
                BuildGraphics(first);
                BuildWorld(second);
                break;
            case Category.Sound:
                BuildSound(first, second);
                break;
            default:
                BuildControls(first, second);
                break;
        }
    }

    private void ShowCategory(Category category)
    {
        _category = category;
        for (var i = 0; i < _categoryPages.Length; i++)
            _categoryPages[i].Visible = i == (int)category;
    }

    /// <summary>A debug switch picks the first page's category; later pages keep what the player picked.</summary>
    private void TakeDebugCategory()
    {
        if (_debugCategoryTaken)
            return;
        Category? wanted = OpenKeys ? Category.Controls
            : AutoStartConversion ? Category.Game
            : UpscaleDemo() != null ? Category.Graphics
            : null;
        if (wanted is not { } category)
            return;
        _debugCategoryTaken = true;
        _category = category;
    }
}
