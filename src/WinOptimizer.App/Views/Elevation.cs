using System.Windows;

namespace WinOptimizer.App.Views;

/// <summary>Lets any page offer the restart as administrator that the main window performs.</summary>
internal static class Elevation
{
    public static void Request(DependencyObject from)
    {
        if (Window.GetWindow(from) is MainWindow main) main.RequestElevation();
        else if (Application.Current?.MainWindow is MainWindow fallback) fallback.RequestElevation();
    }
}
