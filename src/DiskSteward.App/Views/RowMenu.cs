using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace DiskSteward.App.Views;

/// <summary>One line of a row's menu. A null entry stands for a separator.</summary>
public sealed record MenuEntry(string Text, Action Run, bool Enabled = true);

/// <summary>
/// Right-click menus for list rows, also opened by Shift+F10 and the Menu key. A menu is built when it opens, for the
/// row under the pointer or with the focus, so it never acts on rows that are only ticked elsewhere in the list.
/// </summary>
public static class RowMenu
{
    public static void On<T>(FrameworkElement list, Func<T, IEnumerable<MenuEntry?>> entries) where T : class =>
        list.ContextMenuOpening += (_, e) =>
        {
            if (Find<T>(e.OriginalSource as DependencyObject, list) is not var (row, element)) return;
            e.Handled = true;
            var menu = Build(entries(row));
            menu.PlacementTarget = element;
            // Opened from the keyboard there is no pointer position, and the menu belongs under its row.
            menu.Placement = e.CursorLeft < 0 ? PlacementMode.Bottom : PlacementMode.MousePoint;
            menu.IsOpen = true;
        };

    /// <summary>The two entries every row with a path has. A path that is gone cannot be shown.</summary>
    public static IEnumerable<MenuEntry?> Paths(string path) =>
    [
        new(Loc.T("scan.reveal"), () => Shell.Reveal(path), Path.Exists(path)),
        CopyPath(path),
    ];

    public static MenuEntry CopyPath(string path) => new(Loc.T("app.menu.copyPath"), () => Copy(path));

    public static MenuEntry Tick(bool ticked, Action toggle, bool enabled) =>
        new(Loc.T(ticked ? "app.menu.untick" : "app.menu.tick"), toggle, enabled);

    public static void Copy(string text)
    {
        try { Clipboard.SetText(text); }
        catch (COMException) // Another program is holding the clipboard.
        {
            ConfirmDialog.Inform(null, Loc.T("app.menu.copyPath"), Loc.T("app.menu.copyFailed"));
        }
    }

    internal static ContextMenu Build(IEnumerable<MenuEntry?> entries)
    {
        var menu = new ContextMenu();
        foreach (var entry in entries)
        {
            if (entry is null)
            {
                menu.Items.Add(new Separator());
                continue;
            }
            // A single underscore would be read as an access key and vanish from the text.
            var item = new MenuItem { Header = entry.Text.Replace("_", "__"), IsEnabled = entry.Enabled };
            item.Click += (_, _) => entry.Run();
            menu.Items.Add(item);
        }
        return menu;
    }

    private static (T Row, FrameworkElement Element)? Find<T>(DependencyObject? from, DependencyObject list) where T : class
    {
        (T, FrameworkElement)? found = null;
        for (var at = from; at is not null && at != list; at = Parent(at))
        {
            if (found is null && at is FrameworkElement { DataContext: T row } element) found = (row, element);
            // Lists select a row on right-click; trees do not, and the user should see which row the menu is for.
            if (found is null || at is not TreeViewItem item) continue;
            item.IsSelected = true;
            break;
        }
        return found;
    }

    private static DependencyObject? Parent(DependencyObject at) =>
        at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at);
}
