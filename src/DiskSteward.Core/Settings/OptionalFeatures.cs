using Microsoft.Win32;

namespace DiskSteward.Core;

public sealed record OptionalFeature(string Name, string Caption, bool Enabled);

/// <summary>Reads optional Windows features and changes them through Windows servicing.</summary>
public static class OptionalFeatures
{
    public static IReadOnlyList<OptionalFeature> List() =>
        (Wmi.Query(@"root\cimv2", "Win32_OptionalFeature", "Name", "Caption", "InstallState") ?? [])
        .Select(f => new OptionalFeature(f[0], f[1].Length > 0 ? f[1] : f[0], f[2] == "1"))
        .OrderBy(f => f.Caption, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    public static ToolResult? SetEnabled(IToolRunner runner, string systemDirectory, OptionalFeature feature,
        bool enabled, bool elevated)
    {
        if (!elevated || feature.Name.Length == 0 ||
            feature.Name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))
            return null;

        List<string> arguments =
        [
            "/Online", enabled ? "/Enable-Feature" : "/Disable-Feature",
            "/FeatureName:" + feature.Name, "/NoRestart",
        ];
        if (enabled) arguments.Add("/All");
        return runner.Run(Path.Combine(systemDirectory, "dism.exe"), arguments, CancellationToken.None);
    }

    /// <summary>Whether Windows is waiting for a restart to finish a change.</summary>
    public static bool RestartPending(RegistryKey machine)
    {
        using var servicing = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        using var updates = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        return servicing is not null || updates is not null;
    }
}
