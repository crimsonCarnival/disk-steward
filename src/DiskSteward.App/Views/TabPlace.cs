using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace DiskSteward.App.Views;

/// <summary>
/// Which page is open, and which tab inside it, as "1.3" or "2". Passed to the copy that restarts as administrator,
/// which is the same program, so positions mean the same there.
/// </summary>
internal static class TabPlace
{
    public static string Of(TabControl pages) =>
        Inner(pages.SelectedItem as TabItem) is { SelectedIndex: >= 0 } tabs
            ? string.Create(CultureInfo.InvariantCulture, $"{pages.SelectedIndex}.{tabs.SelectedIndex}")
            : pages.SelectedIndex.ToString(CultureInfo.InvariantCulture);

    /// <summary>Anything that is not a place in these pages is ignored: it comes from the command line.</summary>
    public static void Open(TabControl pages, string place)
    {
        var parts = place.Split('.');
        if (!TryIndex(parts[0], pages, out var page)) return;
        // The inner tab first, so the page does not start loading the one it opens on by default.
        if (parts.Length == 2 && Inner(pages.Items[page] as TabItem) is { } tabs && TryIndex(parts[1], tabs, out var tab))
            tabs.SelectedIndex = tab;
        pages.SelectedIndex = page;
    }

    private static bool TryIndex(string text, TabControl tabs, out int index) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out index) && index < tabs.Items.Count;

    /// <summary>The outermost tabs in a page.</summary>
    private static TabControl? Inner(DependencyObject? parent) => parent is null ? null
        : LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>()
            .Select(child => child as TabControl ?? Inner(child)).FirstOrDefault(found => found is not null);
}
