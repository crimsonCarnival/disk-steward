using System.Security;
using Microsoft.Win32;

namespace WinOptimizer.Core;

public enum StartupSource { UserRun, MachineRun, MachineRun32, UserFolder, CommonFolder }
/// <summary>ReAdded: a copy this app saved when it turned the entry off, while the program has put its own entry back.</summary>
public enum StartupState { On, Off, OffByWindows, ReAdded }
public enum StartupOutcome { Done, NeedsAdministrator, Changed, Conflict, Failed }
public sealed record StartupEntry(StartupSource Source, string Name, string Command, StartupState State);

/// <summary>
/// Turns startup entries off by taking them out of the documented Run keys and Startup folders, after
/// copying them to a backup key in the same registry hive. A machine-wide backup is therefore writable
/// only by administrators, so nobody else can plant what "turn on" will restore.
/// </summary>
public sealed class StartupManager(RegistryKey user, RegistryKey machine, string userFolder, string commonFolder, bool elevated)
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    private const string Backup = @"Software\stewardex\DisabledStartup\";
    private const int MaxShortcutBytes = 256 * 1024;

    public IReadOnlyList<StartupEntry> List()
    {
        var entries = new List<StartupEntry>();
        foreach (var source in Enum.GetValues<StartupSource>())
        {
            using var approved = Hive(source).OpenSubKey(Approved + source switch
            {
                StartupSource.MachineRun32 => "Run32",
                StartupSource.UserFolder or StartupSource.CommonFolder => "StartupFolder",
                _ => "Run",
            });
            var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, command) in Active(source))
            {
                active.Add(name);
                entries.Add(new StartupEntry(source, name, command,
                    // Task Manager marks a disabled entry with an odd first byte.
                    approved?.GetValue(name) is byte[] { Length: > 0 } data && (data[0] & 1) == 1
                        ? StartupState.OffByWindows : StartupState.On));
            }

            using var backup = Hive(source).OpenSubKey(Backup + source);
            foreach (var name in backup?.GetValueNames() ?? [])
                entries.Add(new StartupEntry(source, name,
                    backup!.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "",
                    active.Contains(name) ? StartupState.ReAdded : StartupState.Off));
        }
        return entries;
    }

    public StartupOutcome Disable(StartupEntry entry) => Change(entry, () =>
    {
        using var backup = Hive(entry.Source).CreateSubKey(Backup + entry.Source);
        if (KeyPath(entry.Source) is { } path)
        {
            using var key = Hive(entry.Source).OpenSubKey(path, writable: true);
            var value = key?.GetValue(entry.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value is null) return StartupOutcome.Changed;
            backup.SetValue(entry.Name, value, key!.GetValueKind(entry.Name));
            key.DeleteValue(entry.Name);
        }
        else
        {
            var file = new FileInfo(Path.Combine(Folder(entry.Source), entry.Name));
            if (!file.Exists) return StartupOutcome.Changed;
            if (file.Length > MaxShortcutBytes) return StartupOutcome.Failed;
            backup.SetValue(entry.Name, File.ReadAllBytes(file.FullName), RegistryValueKind.Binary);
            file.Delete();
        }
        return StartupOutcome.Done;
    });

    public StartupOutcome Enable(StartupEntry entry) => Change(entry, () =>
    {
        using var backup = Hive(entry.Source).OpenSubKey(Backup + entry.Source, writable: true);
        var value = backup?.GetValue(entry.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value is null) return StartupOutcome.Changed;

        if (KeyPath(entry.Source) is { } path)
        {
            using var key = Hive(entry.Source).CreateSubKey(path);
            if (key.GetValue(entry.Name) is not null) return StartupOutcome.Conflict;
            key.SetValue(entry.Name, value, backup!.GetValueKind(entry.Name));
        }
        else
        {
            var file = Path.Combine(Folder(entry.Source), entry.Name);
            if (File.Exists(file)) return StartupOutcome.Conflict;
            if (value is not byte[] bytes || Path.GetFileName(entry.Name) != entry.Name) return StartupOutcome.Failed;
            Directory.CreateDirectory(Folder(entry.Source));
            using var stream = new FileStream(file, FileMode.CreateNew);
            stream.Write(bytes);
        }
        backup!.DeleteValue(entry.Name);
        return StartupOutcome.Done;
    });

    /// <summary>Keeps the program's own entry and drops the copy this app saved (SYS-01).</summary>
    public StartupOutcome DiscardSaved(StartupEntry entry) => entry.State != StartupState.ReAdded ? StartupOutcome.Changed
        : Change(entry, () =>
        {
            using var backup = Hive(entry.Source).OpenSubKey(Backup + entry.Source, writable: true);
            if (backup?.GetValue(entry.Name) is null) return StartupOutcome.Changed;
            backup.DeleteValue(entry.Name);
            return StartupOutcome.Done;
        });

    private StartupOutcome Change(StartupEntry entry, Func<StartupOutcome> work)
    {
        var machineWide = entry.Source is StartupSource.MachineRun or StartupSource.MachineRun32 or StartupSource.CommonFolder;
        if (machineWide && !elevated) return StartupOutcome.NeedsAdministrator;
        try { return work(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            return StartupOutcome.Failed;
        }
    }

    private RegistryKey Hive(StartupSource source) =>
        source is StartupSource.UserRun or StartupSource.UserFolder ? user : machine;

    private static string? KeyPath(StartupSource source) => source switch
    {
        StartupSource.UserRun or StartupSource.MachineRun => Run,
        StartupSource.MachineRun32 => Run32,
        _ => null,
    };

    private string Folder(StartupSource source) => source == StartupSource.UserFolder ? userFolder : commonFolder;

    private IEnumerable<(string Name, string Command)> Active(StartupSource source)
    {
        if (KeyPath(source) is { } path)
        {
            using var key = Hive(source).OpenSubKey(path);
            foreach (var name in key?.GetValueNames() ?? [])
                if (name.Length > 0)
                    yield return (name, key!.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? "");
        }
        else if (Directory.Exists(Folder(source)))
        {
            foreach (var file in Directory.GetFiles(Folder(source)))
                if (!Path.GetFileName(file).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                    yield return (Path.GetFileName(file), file);
        }
    }
}
