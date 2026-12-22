using System.Reflection;

namespace DiskSteward.Core;

/// <summary>
/// The version MinVer stamped from the latest git tag, such as 1.0.0, or 1.0.1-alpha.0.3 between releases.
/// All projects build from one repository, so this assembly's version is the app's and the CLI's.
/// </summary>
public static class AppVersion
{
    public static string Current { get; } =
        Clean(typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    /// <summary>Drops the build metadata (+commit) that MinVer appends; people compare versions, not hashes.</summary>
    public static string Clean(string? informational) =>
        informational is { Length: > 0 } text ? text.Split('+')[0] : "0.0.0";
}
