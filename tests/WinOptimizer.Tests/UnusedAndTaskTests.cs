using System.Diagnostics;
using System.Text;
using Microsoft.Win32;
using WinOptimizer.Core;

namespace WinOptimizer.Tests;

/// <summary>Uses the real Recycle Bin, test registry keys under HKCU or real processes (QR-08).</summary>
[Trait("Category", "System")]
public sealed class UnusedAndTaskTests : IDisposable
{
    private readonly TempTree _tree = new();
    private readonly string _keyPath = $@"Software\winopt-tests\{Guid.NewGuid():N}";
    private readonly RegistryKey _user;
    private readonly RegistryKey _machine;

    public UnusedAndTaskTests()
    {
        _user = Registry.CurrentUser.CreateSubKey(_keyPath + @"\user");
        _machine = Registry.CurrentUser.CreateSubKey(_keyPath + @"\machine");
    }

    public void Dispose()
    {
        _user.Dispose();
        _machine.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
        _tree.Dispose();
    }

    [Fact]
    public void Old_files_are_those_unchanged_for_the_period_outside_tool_folders()
    {
        _tree.File("old-big.bin", 50, ageDays: 400);
        _tree.File("old-small.bin", 5, ageDays: 400);
        _tree.File("recent.bin", ageDays: 30);
        _tree.File(@"p\node_modules\x.js", ageDays: 400);
        _tree.File(@"p\.git\objects\y", ageDays: 400);

        var found = OldFiles.In(DriveScanner.Scan(_tree.Root), DateTime.UtcNow, months: 6);

        Assert.Equal(["old-big.bin", "old-small.bin"], found.Select(f => f.Name));
    }

    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    private static void App(RegistryKey root, string id, params (string Name, object Value)[] values)
    {
        using var key = root.CreateSubKey($@"{UninstallKey}\{id}");
        foreach (var (name, value) in values) key.SetValue(name, value);
    }

    [Fact]
    public void Installed_apps_skip_updates_and_system_parts()
    {
        App(_machine, "a", ("DisplayName", "Editor"), ("EstimatedSize", 2048), ("InstallDate", "20250131"),
            ("UninstallString", "\"C:\\x\\u.exe\""), ("InstallLocation", "\"C:\\Tools\\Editor\\\""));
        App(_user, "b", ("DisplayName", "Chat"));
        App(_machine, "c", ("DisplayName", "Hidden"), ("SystemComponent", 1));
        App(_machine, "d", ("DisplayName", "Patch"), ("ParentKeyName", "a"));
        App(_machine, "e", ("Publisher", "nameless"));

        var apps = InstalledApps.Read(_user, _machine);

        Assert.Equal(["Chat", "Editor"], apps.Select(a => a.Name).Order());
        var editor = apps.Single(a => a.Name == "Editor");
        Assert.Equal((2048L * 1024, new DateTime(2025, 1, 31), @"C:\Tools\Editor", false),
            (editor.Bytes, editor.Installed, editor.InstallFolder, editor.PerUser));
        Assert.True(apps.Single(a => a.Name == "Chat").PerUser);
    }

    [Theory]
    [InlineData("\"C:\\A B\\unins000.exe\" /SILENT", "C:\\A B\\unins000.exe", "/SILENT")]
    [InlineData("C:\\A B\\Sub Dir\\un.exe /x y", "C:\\A B\\Sub Dir\\un.exe", "/x y")]
    [InlineData("MsiExec.exe /X{1234}", "C:\\Sys\\msiexec.exe", "/X{1234}")]
    public void Uninstall_commands_are_split_safely(string command, string file, string arguments)
    {
        var launch = Uninstaller.Parse(command, _ => true, @"C:\Sys");

        Assert.Equal(new Launch(file, arguments), launch);
    }

    [Theory]
    [InlineData("cmd.exe /c del x")]
    [InlineData("powershell -c something")]
    [InlineData("\"relative\\u.exe\"")]
    [InlineData("C:\\missing\\u.exe")]
    [InlineData("")]
    public void Unclear_uninstall_commands_are_not_run(string command)
    {
        Assert.Null(Uninstaller.Parse(command, path => !path.Contains("missing"), @"C:\Sys"));
    }

    [Fact]
    public void An_elevated_app_never_runs_a_command_the_user_account_could_have_written()
    {
        var perUser = new InstalledApp("a", "", "", null, null, "", "x", PerUser: true);

        Assert.False(Uninstaller.MayRun(perUser, elevated: true));
        Assert.True(Uninstaller.MayRun(perUser, elevated: false));
        Assert.True(Uninstaller.MayRun(perUser with { PerUser = false }, elevated: true));
    }

    [Fact]
    public void Usage_traces_give_a_last_run_date_only_for_apps_that_have_one()
    {
        var when = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);
        var blob = new byte[72];
        BitConverter.GetBytes(when.ToFileTimeUtc()).CopyTo(blob, 60);
        using (var key = _user.CreateSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count"))
        {
            key.SetValue(Rot13(@"C:\Tools\Editor\bin\edit.exe"), blob);
            key.SetValue(Rot13("UEME_CTLSESSION"), new byte[8]);
        }

        var traces = UsageTraces.Read(_user);
        var app = new InstalledApp("Editor", "", "", null, null, @"C:\Tools\Editor", "", false);

        Assert.Equal(when, UsageTraces.ForApp(app, traces));
        Assert.Null(UsageTraces.ForApp(app with { InstallFolder = @"C:\Tools\Other" }, traces));
        Assert.Null(UsageTraces.ForApp(app with { InstallFolder = @"C:\" }, traces));
    }

    private static string Rot13(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var c in text)
            result.Append(c is >= 'a' and <= 'z' ? (char)('a' + (c - 'a' + 13) % 26)
                : c is >= 'A' and <= 'Z' ? (char)('A' + (c - 'A' + 13) % 26) : c);
        return result.ToString();
    }

    private static ProcessSample Sample(string name = "app", string? path = @"C:\Apps\app.exe", int id = 100, int session = 1,
        double cpuSeconds = 0) =>
        new(id, name, DateTime.UtcNow.Date, TimeSpan.FromSeconds(cpuSeconds), 10, path, session);

    [Fact]
    public void Cpu_use_is_measured_between_two_samples_and_unknown_is_not_zero()
    {
        var before = Sample(cpuSeconds: 1);

        Assert.Equal(25, Processes.CpuPercent(before, before with { Cpu = TimeSpan.FromSeconds(2) },
            TimeSpan.FromSeconds(1), cores: 4));
        Assert.Null(Processes.CpuPercent(null, before, TimeSpan.FromSeconds(1), 4));
        Assert.Null(Processes.CpuPercent(before, before with { Cpu = null }, TimeSpan.FromSeconds(1), 4));
    }

    [Fact]
    public void Only_the_users_own_ordinary_processes_can_be_ended()
    {
        bool Can(ProcessSample s) => Processes.CanEnd(s, ownId: 1, ownSession: 1, @"C:\Windows");

        Assert.True(Can(Sample()));
        Assert.False(Can(Sample(path: @"C:\Windows\System32\svchost.exe")));
        Assert.False(Can(Sample(name: "lsass", path: @"C:\Elsewhere\lsass.exe")));
        Assert.False(Can(Sample(path: null)));
        Assert.False(Can(Sample(session: 0)));
        Assert.False(Can(Sample(id: 1)));
        Assert.False(Can(Sample(id: 4)));
    }

    [Fact]
    public void Ending_checks_that_it_is_still_the_same_process()
    {
        var copy = _tree.At("waiter.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), copy);
        using var process = Process.Start(new ProcessStartInfo(copy, "/k")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true,
        })!;
        try
        {
            var sample = Processes.Sample().Single(s => s.Id == process.Id);
            Assert.Equal(copy, sample.Path, ignoreCase: true);

            Assert.False(Processes.End(sample with { StartedUtc = sample.StartedUtc!.Value.AddSeconds(-5) }));
            Assert.False(process.HasExited);
            Assert.True(Processes.End(sample));
            Assert.True(process.WaitForExit(5000));
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            process.WaitForExit(5000);
        }
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private StartupManager Startup(bool elevated = false) =>
        new(_user, _machine, _tree.At("startup"), _tree.At("common"), elevated);

    private object? RunValue(string name)
    {
        using var key = _user.CreateSubKey(RunKey);
        return key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
    }

    [Fact]
    public void Turning_a_startup_entry_off_keeps_what_is_needed_to_put_it_back()
    {
        using (var key = _user.CreateSubKey(RunKey))
            key.SetValue("Chat", @"%LOCALAPPDATA%\chat.exe", RegistryValueKind.ExpandString);

        var entry = Assert.Single(Startup().List());
        Assert.Equal((StartupSource.UserRun, "Chat", StartupState.On), (entry.Source, entry.Name, entry.State));
        Assert.Equal(StartupOutcome.Done, Startup().Disable(entry));
        Assert.Null(RunValue("Chat"));

        var off = Assert.Single(Startup().List()); // A new instance reads the backup back.
        Assert.Equal(StartupState.Off, off.State);
        Assert.Equal(StartupOutcome.Done, Startup().Enable(off));

        Assert.Equal(@"%LOCALAPPDATA%\chat.exe", RunValue("Chat"));
        using var restored = _user.CreateSubKey(RunKey);
        Assert.Equal(RegistryValueKind.ExpandString, restored.GetValueKind("Chat"));
    }

    [Fact]
    public void Turning_back_on_never_overwrites_a_newer_entry()
    {
        using (var key = _user.CreateSubKey(RunKey)) key.SetValue("Chat", "old.exe");
        var manager = Startup();
        manager.Disable(manager.List().Single());
        using (var key = _user.CreateSubKey(RunKey)) key.SetValue("Chat", "new.exe");
        var saved = manager.List().Single(e => e.State == StartupState.ReAdded); // Shown beside the new entry.

        Assert.Equal(StartupOutcome.Conflict, manager.Enable(saved));
        Assert.Equal("new.exe", RunValue("Chat"));
    }

    [Fact]
    public void A_re_added_entry_is_kept_and_only_the_saved_copy_is_discarded()
    {
        using (var key = _user.CreateSubKey(RunKey)) key.SetValue("Chat", "old.exe");
        var manager = Startup();
        manager.Disable(manager.List().Single());
        using (var key = _user.CreateSubKey(RunKey)) key.SetValue("Chat", "new.exe");
        var entries = manager.List();

        Assert.Equal([StartupState.On, StartupState.ReAdded], entries.Select(e => e.State).Order());
        Assert.Equal(StartupOutcome.Changed, manager.DiscardSaved(entries.Single(e => e.State == StartupState.On)));
        Assert.Equal(StartupOutcome.Done, manager.DiscardSaved(entries.Single(e => e.State == StartupState.ReAdded)));

        var left = Assert.Single(manager.List());
        Assert.Equal((StartupState.On, "new.exe"), (left.State, left.Command));
    }

    [Fact]
    public void Machine_entries_need_administrator_and_windows_disabled_ones_are_shown_as_such()
    {
        using (var key = _machine.CreateSubKey(RunKey)) key.SetValue("Agent", "agent.exe");
        using (var key = _user.CreateSubKey(RunKey)) key.SetValue("Chat", "chat.exe");
        using (var key = _user.CreateSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"))
            key.SetValue("Chat", new byte[] { 3, 0, 0, 0 });

        var entries = Startup().List();

        Assert.Equal(StartupState.OffByWindows, entries.Single(e => e.Name == "Chat").State);
        Assert.Equal(StartupOutcome.NeedsAdministrator, Startup().Disable(entries.Single(e => e.Name == "Agent")));
        Assert.Equal(StartupOutcome.Done, Startup(elevated: true).Disable(entries.Single(e => e.Name == "Agent")));
    }

    [Fact]
    public void A_startup_folder_shortcut_is_set_aside_and_put_back()
    {
        var link = _tree.File(@"startup\Chat.lnk", 9);
        var entry = Assert.Single(Startup().List());

        Assert.Equal(StartupOutcome.Done, Startup().Disable(entry));
        Assert.False(File.Exists(link));
        Assert.Equal(StartupOutcome.Done, Startup().Enable(Assert.Single(Startup().List())));
        Assert.Equal(9, new FileInfo(link).Length);
    }

    [Fact]
    public void Windows_own_scheduled_tasks_are_neither_listed_nor_changed()
    {
        Assert.False(ScheduledTasks.IsListed(@"\Microsoft\Windows\Defrag\ScheduledDefrag"));
        Assert.True(ScheduledTasks.IsListed(@"\MyUpdater"));
        Assert.False(ScheduledTasks.SetEnabled(@"\Microsoft\Windows\Defrag\ScheduledDefrag", false));
        Assert.All(ScheduledTasks.List(), t => Assert.True(ScheduledTasks.IsListed(t.Path), t.Path));
    }
}

public sealed class StoreAppTests
{
    [Fact]
    public void Store_apps_are_read_from_appx_lines_and_go_to_settings_to_be_removed()
    {
        var apps = StoreApps.Parse("Microsoft.WindowsCalculator\tCN=Microsoft Corporation, O=Microsoft, C=US\t11.2\tC:\\Program Files\\WindowsApps\\calc\r\n"
            + "broken line\r\n");

        var calc = Assert.Single(apps);
        Assert.Equal(("Microsoft.WindowsCalculator", "Microsoft Corporation", "11.2", true), (calc.Name, calc.Publisher, calc.Version, calc.Store));
        Assert.Null(Uninstaller.Parse(calc.UninstallCommand, _ => true, @"C:\Windows\System32"));
    }

    [Fact]
    public void The_measured_size_comes_from_the_scanned_folder_and_only_an_exact_match_counts()
    {
        var root = new FolderNode("C:", @"C:\") { Bytes = 1000 };
        var programs = new FolderNode("Program Files", @"C:\Program Files") { Bytes = 600 };
        var editor = new FolderNode("Editor", @"C:\Program Files\Editor") { Bytes = 250 };
        programs.Children.Add(editor);
        root.Children.Add(programs);
        var scan = new ScanResult(root, [], [], false, TimeSpan.Zero);

        Assert.Equal(250, MeasuredSize.Of(scan, @"C:\Program Files\Editor\"));
        Assert.Equal(1000, MeasuredSize.Of(scan, @"C:\"));
        Assert.Null(MeasuredSize.Of(scan, @"C:\Program Files\Edit"));
        Assert.Null(MeasuredSize.Of(scan, @"D:\Program Files\Editor"));
        Assert.Null(MeasuredSize.Of(null, @"C:\Program Files\Editor"));
    }
}
