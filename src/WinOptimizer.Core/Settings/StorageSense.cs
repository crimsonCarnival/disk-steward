using Microsoft.Win32;

namespace WinOptimizer.Core;

public enum StorageSenseSetting { Enabled, Cadence, TemporaryFiles, RecycleBinDays, DownloadsDays }

public sealed record SettingState(StorageSenseSetting Setting, int? UserValue, int? PolicyValue)
{
    public bool Managed => PolicyValue is not null;
    public int? Effective => PolicyValue ?? UserValue;
}

/// <summary>
/// Read only. Microsoft documents the machine policy but no way to change one user's settings, so
/// changes are made in Windows Settings and re-read here. The user value names are not documented;
/// they are what Windows 11 writes and may change.
/// </summary>
public static class StorageSense
{
    public const string SettingsUri = "ms-settings:storagesense";

    private const string UserKey = @"Software\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy";
    private const string PolicyKey = @"SOFTWARE\Policies\Microsoft\Windows\StorageSense";

    public static IReadOnlyList<SettingState> ReadCurrent()
    {
        using var user = Registry.CurrentUser.OpenSubKey(UserKey);
        using var policy = Registry.LocalMachine.OpenSubKey(PolicyKey);
        return Read(name => user?.GetValue(name) as int?, name => policy?.GetValue(name) as int?);
    }

    public static IReadOnlyList<SettingState> Read(Func<string, int?> user, Func<string, int?> policy)
    {
        // An age in days only applies while its switch is on; off means "never".
        int? Days(string toggle, string days) => user(toggle) switch { 0 => 0, 1 => user(days), _ => null };

        return
        [
            new(StorageSenseSetting.Enabled, user("01"), policy("AllowStorageSenseGlobal")),
            new(StorageSenseSetting.Cadence, user("2048"), policy("ConfigStorageSenseGlobalCadence")),
            new(StorageSenseSetting.TemporaryFiles, user("04"), policy("AllowStorageSenseTemporaryFilesCleanup")),
            new(StorageSenseSetting.RecycleBinDays, Days("08", "256"), policy("ConfigStorageSenseRecycleBinCleanupThreshold")),
            new(StorageSenseSetting.DownloadsDays, Days("32", "512"), policy("ConfigStorageSenseDownloadsCleanupThreshold")),
        ];
    }
}
