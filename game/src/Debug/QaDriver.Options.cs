using Earth2150.Menu;
using Earth2150.UI;
using Godot;

namespace Earth2150.Debug;

/// <summary>Scenario <c>menu</c>: the tabs of the options page.</summary>
public partial class QaDriver
{
    /// <summary>
    /// The switches, lists and sliders each tab holds, in <see cref="OptionsPage.Category"/> order (buttons are not
    /// counted). A new or moved option changes these numbers.
    /// </summary>
    private static readonly int[] OptionsPerCategory = [9, 9, 23, 8, 6];

    /// <summary>Clicks every tab: only its page shows, and the page holds its options.</summary>
    private async Task CheckOptionTabs(OptionsPage page, string shot)
    {
        foreach (var category in Enum.GetValues<OptionsPage.Category>())
        {
            await OpenOptionsTab(page, category);
            var content = Find<ScrollContainer>(page, s => s.Name == $"Category{category}");
            var count = content == null ? 0 : All<Control>(content).Count(c => c is ToggleSwitch or OptionButton or HSlider);
            Check($"tab {category} shows only its options", OnlyShows(page, category) && count == OptionsPerCategory[(int)category],
                $"{count} options");
            await Shot($"{shot}_{category}");
        }
    }

    private async Task OpenOptionsTab(OptionsPage page, OptionsPage.Category category)
    {
        await ClickControl(Find<Button>(page, b => b.Name == $"Tab{category}"));
        await Frames(2);
    }

    private static bool OnlyShows(OptionsPage page, OptionsPage.Category category) =>
        Enum.GetValues<OptionsPage.Category>().All(c =>
            Find<ScrollContainer>(page, s => s.Name == $"Category{c}") is { } content && content.Visible == (c == category));

    /// <summary>A window of another size rebuilds the main menu; the new options page must show the same tab.</summary>
    private async Task CheckOptionTabSurvivesRebuild(MainMenu menu, OptionsPage page)
    {
        await OpenOptionsTab(page, OptionsPage.Category.Graphics);
        var window = GetWindow();
        var size = window.Size;
        var before = page.GetInstanceId();
        window.Size = size - new Vector2I(64, 36);
        var rebuilt = await WaitFor(() => Find<OptionsPage>(menu, p => p.GetInstanceId() != before && !p.IsQueuedForDeletion()), 120);
        await Frames(10);
        Check("a rebuilt options page keeps its tab", rebuilt != null && OnlyShows(rebuilt, OptionsPage.Category.Graphics));
        window.Size = size;
        await Frames(30);
    }
}
