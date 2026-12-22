using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace DiskSteward.App;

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

    /// <summary>Opens a web page or a launcher's address. As with Settings, its handler must not inherit administrator rights.</summary>
    public static void Address(string uri) => Start($"\"{uri}\"");

    /// <summary>Runs a script in a new administrator PowerShell window that closes when it ends. False when the UAC prompt was declined.</summary>
    public static bool ElevatedPowerShell(string script)
    {
        const int elevationDeclined = 1223;
        // Without the profile: a script any program can edit must not run elevated. Nor with -NoExit, which loads
        // PSReadLine from the user's own module folder before the script starts.
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoLogo", "-NoProfile", "-Command", script]) { UseShellExecute = true, Verb = "runas" };
        try
        {
            Process.Start(start)?.Dispose();
            return true;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == elevationDeclined)
        {
            return false;
        }
    }

    private static void Start(string arguments) =>
        Process.Start(new ProcessStartInfo(Explorer, arguments) { UseShellExecute = false })?.Dispose();
}
