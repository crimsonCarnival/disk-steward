using System.Globalization;
using Microsoft.Win32;

namespace DiskSteward.Core;

public enum StorageSenseSetting { Enabled, Cadence, TemporaryFiles, RecycleBinDays, DownloadsDays }

public sealed record SettingState(StorageSenseSetting Setting, int? UserValue, int? PolicyValue)
{
    public bool Managed => PolicyValue is not null;
    public int? Effective => PolicyValue ?? UserValue;
}

/// <summary>
/// Windows 11 per-user preferences. The user values are undocumented and can change with Windows.
/// Machine policy is read separately and never written.
/// </summary>
public static class StorageSense
{
    internal const string UserKey = @"Software\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy";
    internal const string PolicyKey = @"SOFTWARE\Policies\Microsoft\Windows\StorageSense";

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

public sealed class StorageSenseSettings(RegistryKey user, RegistryKey machine) : ISettingStore
{
    public const string KeyPrefix = "storageSense:";

    public static StorageSenseSettings ForThisUser() => new(Registry.CurrentUser, Registry.LocalMachine);

    public static string Key(StorageSenseSetting setting) => KeyPrefix + setting;

    public string? Read(string key)
    {
        if (SettingOf(key) is not { } setting) return null;
        using var preferences = user.OpenSubKey(StorageSense.UserKey);
        using var policy = machine.OpenSubKey(StorageSense.PolicyKey);
        return StorageSense.Read(name => preferences?.GetValue(name) as int?,
                name => policy?.GetValue(name) as int?)
            .Single(row => row.Setting == setting).Effective?.ToString(CultureInfo.InvariantCulture);
    }

    public bool Write(string key, string value)
    {
        if (SettingOf(key) is not { } setting ||
            !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            !IsValid(setting, number) || value != number.ToString(CultureInfo.InvariantCulture)) return false;

        try { return WritePreference(key, setting, number); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private bool WritePreference(string key, StorageSenseSetting setting, int number)
    {
        using var policy = machine.OpenSubKey(StorageSense.PolicyKey);
        var state = StorageSense.Read(_ => null, name => policy?.GetValue(name) as int?);
        if (state.Single(row => row.Setting == setting).Managed) return false;

        using var preferences = user.CreateSubKey(StorageSense.UserKey);
        switch (setting)
        {
            case StorageSenseSetting.Enabled: Write("01", number); break;
            case StorageSenseSetting.Cadence: Write("2048", number); break;
            case StorageSenseSetting.TemporaryFiles: Write("04", number); break;
            case StorageSenseSetting.RecycleBinDays: WriteRetention("08", "256"); break;
            case StorageSenseSetting.DownloadsDays: WriteRetention("32", "512"); break;
        }
        return Read(key) == number.ToString(CultureInfo.InvariantCulture);

        void Write(string name, int settingValue) => preferences.SetValue(name, settingValue, RegistryValueKind.DWord);
        void WriteRetention(string toggle, string days)
        {
            if (number > 0) Write(days, number);
            var enabled = number > 0 ? 1 : 0;
            if (preferences.GetValue(toggle) as int? != enabled) Write(toggle, enabled);
        }
    }

    private static StorageSenseSetting? SettingOf(string key) =>
        key.StartsWith(KeyPrefix, StringComparison.Ordinal) &&
        Enum.TryParse<StorageSenseSetting>(key[KeyPrefix.Length..], out var setting) &&
        key == Key(setting) && Enum.IsDefined(setting) ? setting : null;

    private static bool IsValid(StorageSenseSetting setting, int value) => setting switch
    {
        StorageSenseSetting.Cadence => value is 0 or 1 or 7 or 30,
        StorageSenseSetting.RecycleBinDays or StorageSenseSetting.DownloadsDays => value is >= 0 and <= 365,
        _ => value is 0 or 1,
    };
}
