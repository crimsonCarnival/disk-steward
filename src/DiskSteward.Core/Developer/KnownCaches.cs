namespace DiskSteward.Core;

public enum CacheKind { Npx, Gradle, CargoRegistry, VsCodeDownloads, Playwright, Electron, Yarn, YarnBerry, Bun }

public sealed record CacheFolder(CacheKind Kind, string Path);

/// <summary>
/// Download folders whose tools offer no command that empties them, or, for Yarn and Bun, one that differs
/// between versions and is gone once the tool is uninstalled. Only these exact folders may be
/// removed, to the Recycle Bin by default. Their contents are fetched again when needed.
/// </summary>
public static class KnownCaches
{
    public static IReadOnlyList<CacheFolder> ForCurrentUser()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return
        [
            new(CacheKind.Npx, Path.Combine(local, "npm-cache", "_npx")),
            new(CacheKind.Gradle, Path.Combine(profile, ".gradle", "caches")),
            new(CacheKind.CargoRegistry, Path.Combine(profile, ".cargo", "registry")),
            new(CacheKind.VsCodeDownloads, Path.Combine(roaming, "Code", "CachedExtensionVSIXs")),
            new(CacheKind.Playwright, Path.Combine(local, "ms-playwright")),
            new(CacheKind.Electron, Path.Combine(local, "electron", "Cache")),
            new(CacheKind.Yarn, Path.Combine(local, "Yarn", "Cache")),
            new(CacheKind.YarnBerry, Path.Combine(local, "Yarn", "Berry", "cache")),
            new(CacheKind.Bun, Path.Combine(profile, ".bun", "install", "cache")),
        ];
    }
}
