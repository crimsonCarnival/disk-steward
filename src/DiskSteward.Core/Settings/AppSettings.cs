namespace DiskSteward.Core;

/// <summary>
/// Everything history can put back that is not a file: Windows settings, startup entries and
/// scheduled tasks. Each write goes through the owner's own allowlist.
/// </summary>
public sealed class AppSettings(ISettingStore system, StartupManager startup) : ISettingStore
{
    private readonly ISettingStore _storageSense = StorageSenseSettings.ForThisUser();
    private const string Startup = "startup:", Task = "task:";

    public static string StartupKey(StartupEntry entry) => $"{Startup}{entry.Source}:{entry.Name}";
    public static string TaskKey(string path) => Task + path;

    public string? Read(string key)
    {
        if (key.StartsWith(StorageSenseSettings.KeyPrefix, StringComparison.Ordinal)) return _storageSense.Read(key);
        if (key.StartsWith(Startup, StringComparison.Ordinal))
            return Entry(key) is { } entry ? entry.State == StartupState.On ? "on" : "off" : null;
        if (key.StartsWith(Task, StringComparison.Ordinal))
            return ScheduledTasks.List().FirstOrDefault(t => t.Path == key[Task.Length..]) is { } task
                ? task.Enabled ? "on" : "off" : null;
        return system.Read(key);
    }

    public bool Write(string key, string value)
    {
        if (key.StartsWith(StorageSenseSettings.KeyPrefix, StringComparison.Ordinal)) return _storageSense.Write(key, value);
        if (!key.StartsWith(Startup, StringComparison.Ordinal) && !key.StartsWith(Task, StringComparison.Ordinal))
            return system.Write(key, value);
        if (value is not ("on" or "off")) return false;
        if (key.StartsWith(Task, StringComparison.Ordinal)) return ScheduledTasks.SetEnabled(key[Task.Length..], value == "on") == ActionDetail.None;
        if (Entry(key) is not { } entry) return false;
        return (value == "on" ? startup.Enable(entry) : startup.Disable(entry)) == StartupOutcome.Done;
    }

    private StartupEntry? Entry(string key)
    {
        var parts = key.Split(':', 3);
        return parts.Length == 3 && Enum.TryParse<StartupSource>(parts[1], out var source)
            ? startup.List().FirstOrDefault(e => e.Source == source && e.Name == parts[2]) : null;
    }
}
