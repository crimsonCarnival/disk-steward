using System.Diagnostics;
using System.IO;

namespace WinOptimizer.App;

/// <summary>Hands a path to Explorer. Explorer runs as the signed-in user even when this app is elevated,
/// so whatever opens the file does not inherit administrator rights.</summary>
public static class Shell
{
    private static readonly string Explorer =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    public static void Open(string path) => Start($"\"{path}\"");

    public static void Reveal(string path) => Start($"/select,\"{path}\"");

    /// <summary>Opens a Windows Settings page. A user-registered handler must not inherit administrator rights.</summary>
    public static void Settings(string uri) => Start(uri);

    private static void Start(string arguments) =>
        Process.Start(new ProcessStartInfo(Explorer, arguments) { UseShellExecute = false })?.Dispose();
}
