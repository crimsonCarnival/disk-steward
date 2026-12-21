using Microsoft.Win32;

namespace WinOptimizer.Core;

public sealed record OptionalFeature(string Name, string Caption, bool Enabled);

/// <summary>Read-only list of optional Windows features. Windows' own window changes them.</summary>
public static class OptionalFeatures
{
    public static IReadOnlyList<OptionalFeature> List() =>
        (Wmi.Query(@"root\cimv2", "Win32_OptionalFeature", "Name", "Caption", "InstallState") ?? [])
        .Select(f => new OptionalFeature(f[0], f[1].Length > 0 ? f[1] : f[0], f[2] == "1"))
        .OrderBy(f => f.Caption, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    /// <summary>Whether Windows is waiting for a restart to finish a change.</summary>
    public static bool RestartPending(RegistryKey machine)
    {
        using var servicing = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        using var updates = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        return servicing is not null || updates is not null;
    }
}
