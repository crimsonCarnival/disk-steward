namespace WinOptimizer.Core;

/// <summary>
/// What counts as safe to suggest for cleanup. These are judgment calls about your own PC,
/// kept apart from the scanning code so they are easy to change.
/// </summary>
public static class CleanupRules
{
    public static readonly TimeSpan TempAge = TimeSpan.FromDays(7);
    public static readonly TimeSpan InstallerAge = TimeSpan.FromDays(30);

    // TODO(you): refine. Seven days since last write is a conservative guess.
    // Shorter frees more space; too short removes files an installer or editor still needs.
    public static bool IsStaleTemp(ScannedFile file, DateTime nowUtc) => nowUtc - file.LastWriteUtc >= TempAge;

    public static bool IsOldInstaller(ScannedFile file, DateTime nowUtc) =>
        Path.GetExtension(file.Path).ToLowerInvariant() is ".exe" or ".msi"
        && nowUtc - file.LastWriteUtc >= InstallerAge;
}
