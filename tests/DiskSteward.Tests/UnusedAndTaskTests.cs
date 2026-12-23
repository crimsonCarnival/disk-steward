using System.Diagnostics;
using System.Text;
using Microsoft.Win32;
using DiskSteward.Core;

namespace DiskSteward.Tests;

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

    [Theory]
    [InlineData("MsiExec.exe /I{12345678-1234-1234-1234-123456789ABC}", "", "C:\\Sys\\msiexec.exe", "/X{12345678-1234-1234-1234-123456789ABC} /qb /norestart", true)]
    [InlineData("\"C:\\a\\u.exe\" /x", "\"C:\\a\\u.exe\" /S", "C:\\a\\u.exe", "/S", true)]
    [InlineData("\"C:\\a\\u.exe\" /x", "cmd.exe /c del x", "C:\\a\\u.exe", "/x", false)]
    [InlineData("\"C:\\a\\u.exe\" /x", "", "C:\\a\\u.exe", "/x", false)]
    public void Apps_are_removed_with_the_fewest_windows(string normal, string quiet, string file, string arguments, bool isQuiet)
    {
        var app = new InstalledApp("a", "", "", null, null, "", normal, PerUser: false, QuietCommand: quiet);

        Assert.Equal(new UninstallPlan(new Launch(file, arguments), isQuiet), Uninstaller.Plan(app, _ => true, @"C:\Sys"));
    }

    [Fact]
    public void An_app_without_a_safe_command_has_no_uninstall_plan() =>
        Assert.Null(Uninstaller.Plan(new InstalledApp("a", "", "", null, null, "", "cmd.exe /c del x", PerUser: false), _ => true, @"C:\Sys"));

    [Fact]
    public void An_entry_is_a_leftover_only_when_its_uninstaller_and_folder_are_both_gone()
    {
        var app = new InstalledApp("a", "", "", 5, null, @"C:\Games\a", @"""C:\Games\a\unins000.exe""", PerUser: false,
            Key: @"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\a_is1");
        bool Leftover(InstalledApp a, params string[] there) => Uninstaller.IsLeftover(a, there.Contains, there.Contains, @"C:\Sys");

        Assert.True(Leftover(app, @"C:\"));
        Assert.False(Leftover(app)); // The drive is not connected.
        Assert.False(Leftover(app, @"C:\", @"C:\Games\a"));
        Assert.False(Leftover(app, @"C:\", @"C:\Games\a\unins000.exe"));
        Assert.False(Leftover(app with { UninstallCommand = "" }, @"C:\"));
        Assert.False(Leftover(app with { InstallFolder = "" }, @"C:\"));
        Assert.False(Leftover(app with { UninstallCommand = "MsiExec.exe /X{1234}" }, @"C:\", @"C:\Sys\msiexec.exe"));
    }

    [Theory]
    [InlineData(@"HKLM\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Operation7_is1", true)]
    [InlineData(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\{1234}", true)]
    [InlineData(@"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall", false)]
    [InlineData(@"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\", false)]
    [InlineData(@"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\a\b", false)]
    [InlineData(@"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\a"" /va", false)]
    [InlineData(@"HKLM\Software\Microsoft\Windows", false)]
    [InlineData("", false)]
    public void Only_a_single_entry_of_the_app_list_can_be_forgotten(string key, bool allowed) =>
        Assert.Equal(allowed, Uninstaller.ForgetEntry(key, "b", "reg") is not null);

    [Fact]
    public void A_forgotten_entry_is_copied_aside_first_and_its_command_puts_it_back()
    {
        var name = "ds-test-'$(x)' " + Guid.NewGuid().ToString("N");
        var entry = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + name;
        var copy = @"Software\DiskSteward\RemovedEntries\" + name;
        var user = Microsoft.Win32.Registry.CurrentUser;
        var had = user.OpenSubKey(@"Software\DiskSteward") is not null;
        try
        {
            using (var key = user.CreateSubKey(entry)) key.SetValue("DisplayName", "Test");
            var steps = Uninstaller.ForgetEntry(@"HKCU\" + entry, name, Path.Combine(Environment.SystemDirectory, "reg.exe"))!.Value;

            Assert.Equal(0, PowerShell(steps.Remove));
            Assert.Null(user.OpenSubKey(entry));
            Assert.Equal("Test", user.OpenSubKey(copy)!.GetValue("DisplayName"));

            Assert.Equal(0, PowerShell(steps.Restore));
            Assert.Equal("Test", user.OpenSubKey(entry)!.GetValue("DisplayName"));
        }
        finally
        {
            user.DeleteSubKeyTree(entry, throwOnMissingSubKey: false);
            user.DeleteSubKeyTree(copy, throwOnMissingSubKey: false);
            if (!had) user.DeleteSubKeyTree(@"Software\DiskSteward", throwOnMissingSubKey: false);
        }

        static int PowerShell(string script) => new ProcessToolRunner().Run(
            Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-Command", script], default).ExitCode;
    }

    [Fact]
    public void Packages_of_the_windows_package_manager_are_removed_with_it()
    {
        var app = new InstalledApp("a", "", "", null, null, "", "winget uninstall --product-code a_b", PerUser: true);

        var plan = Uninstaller.Plan(app, path => path.EndsWith(@"\WindowsApps\winget.exe"), @"C:\Sys")!;

        Assert.Equal((true, "uninstall --product-code a_b"), (plan.Quiet, plan.Launch.Arguments));
        Assert.Null(Uninstaller.Plan(app, _ => false, @"C:\Sys"));
    }

    /// <summary>Its file is writable by the user, so running it as administrator would hand those rights to any program.</summary>
    [Fact]
    public void The_windows_package_manager_never_runs_as_administrator()
    {
        const string command = "winget uninstall --product-code a_b";
        var app = new InstalledApp("a", "", "", null, null, "", command, PerUser: false);

        Assert.Null(Uninstaller.Plan(app, _ => true, @"C:\Sys"));
        Assert.Null(Uninstaller.Plan(app with { UninstallCommand = "", QuietCommand = command }, _ => true, @"C:\Sys"));
        Assert.False(Uninstaller.MayRun(app with { PerUser = true }, elevated: true));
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

            Assert.Equal(ActionDetail.Missing, Processes.End(sample with { StartedUtc = sample.StartedUtc!.Value.AddSeconds(-5) }));
            Assert.False(process.HasExited);
            Assert.Equal(ActionDetail.None, Processes.End(sample));
            Assert.True(process.WaitForExit(5000));
            Assert.Equal(ActionDetail.Missing, Processes.End(sample));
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
        Assert.Equal(ActionDetail.Protected, ScheduledTasks.SetEnabled(@"\Microsoft\Windows\Defrag\ScheduledDefrag", false));
        Assert.Equal(ActionDetail.Missing, ScheduledTasks.SetEnabled(@"\disksteward-no-such-task", false));
        Assert.All(ScheduledTasks.List(), t => Assert.True(ScheduledTasks.IsListed(t.Path), t.Path));
    }
}

public sealed class StoreAppTests
{
    [Fact]
    public void Store_apps_are_read_from_appx_lines_with_the_package_that_removes_them()
    {
        var apps = StoreApps.Parse("Microsoft.WindowsCalculator\tCN=Microsoft Corporation, O=Microsoft, C=US\t11.2\tC:\\Program Files\\WindowsApps\\calc\tCalc_11.2_x64__8wekyb3d8bbwe\r\n"
            + "broken line\r\n");

        var calc = Assert.Single(apps);
        Assert.Equal(("Microsoft.WindowsCalculator", "Microsoft Corporation", "11.2", true), (calc.Name, calc.Publisher, calc.Version, calc.Store));
        Assert.Equal("Calc_11.2_x64__8wekyb3d8bbwe", calc.Package);
        Assert.Null(Uninstaller.Parse(calc.UninstallCommand, _ => true, @"C:\Windows\System32"));
    }

    [Theory]
    [InlineData(@"C:\Tools\Editor", "", @"C:\Tools\Editor\u.exe", @"C:\Tools\Editor")]
    [InlineData(@"C:\Tools\Pg\..\Gnu", "", "", @"C:\Tools\Gnu")]
    // Only the icon told the folder, and the uninstaller sits above it.
    [InlineData(@"C:\Tools\Studio\bin", @"C:\Tools\Studio\bin\studio.exe,0", @"C:\Tools\Studio\uninstall.exe", @"C:\Tools\Studio")]
    // A game the launcher uninstalls is not the launcher.
    [InlineData(@"C:\Tools\Steam\steamapps\common\Game", @"C:\Tools\Steam\steam\games\a.ico", @"C:\Tools\Steam\steam.exe", @"C:\Tools\Steam\steamapps\common\Game")]
    [InlineData("", "", @"C:\Tools\Cap\Uninstall.exe", @"C:\Tools\Cap")]
    [InlineData("", "", @"C:\Tools\shared\bin\tool.exe", null)]
    [InlineData("", "", "", null)]
    [InlineData(@"C:\", "", "", null)]
    [InlineData(@"C:\Tools\NVIDIA Corporation\Installer2\Display.Driver.{99C2}", "", "", null)]
    public void The_folder_that_tells_an_apps_size_is_its_own_or_none(string folder, string icon, string uninstall, string? expected) =>
        Assert.Equal(expected, MeasuredSize.FolderOf(new InstalledApp("a", "", "", null, null, folder, uninstall, PerUser: false, Icon: icon)));

    [Fact]
    public void Folders_many_programs_share_tell_no_size()
    {
        foreach (var shared in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.Windows,
                     Environment.SpecialFolder.System, Environment.SpecialFolder.CommonProgramFiles, Environment.SpecialFolder.UserProfile,
                     Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.CommonApplicationData })
            Assert.Null(MeasuredSize.FolderOf(new InstalledApp("a", "", "", null, null, Environment.GetFolderPath(shared), "", PerUser: false)));
    }

    [Fact]
    public void Only_apps_that_reported_no_size_are_measured()
    {
        using var tree = new TempTree();
        tree.File(@"app\data.bin", 5000);
        var app = new InstalledApp("a", "", "", null, null, tree.At("app"), "", PerUser: true);

        var sized = MeasuredSize.Fill([app, app with { Bytes = 7 }, app with { InstallFolder = tree.At("missing") }]);

        Assert.Equal([(5000L, true), (7L, false), (null, false)], sized.Select(a => (a.Bytes, a.Measured)));
    }

    [Fact]
    public void The_measured_size_comes_from_the_scanned_folder_and_only_an_exact_match_counts()
    {
        var root = new FolderNode("C:", @"C:\") { Bytes = 1000 };
        var programs = root.Add("Program Files");
        programs.Bytes = 600;
        programs.Add("Editor").Bytes = 250;
        var scan = new ScanResult(root, [], [], false, TimeSpan.Zero);

        Assert.Equal(250, MeasuredSize.Of(scan, @"C:\Program Files\Editor\"));
        Assert.Equal(1000, MeasuredSize.Of(scan, @"C:\"));
        Assert.Null(MeasuredSize.Of(scan, @"C:\Program Files\Edit"));
        Assert.Null(MeasuredSize.Of(scan, @"D:\Program Files\Editor"));
        Assert.Null(MeasuredSize.Of(null, @"C:\Program Files\Editor"));
    }


    [Fact]
    public void Only_a_package_name_reaches_the_remove_command()
    {
        var runner = new Runner();

        Assert.Null(StoreApps.Remove(runner, @"C:\Sys", "a'; calc; '"));
        Assert.Null(StoreApps.Remove(runner, @"C:\Sys", ""));
        Assert.Empty(runner.Scripts);

        StoreApps.Remove(runner, @"C:\Sys", "Calc_11.2_x64__8wekyb3d8bbwe");
        Assert.Contains("Remove-AppxPackage -Package 'Calc_11.2_x64__8wekyb3d8bbwe'", Assert.Single(runner.Scripts));
    }

    private sealed class Runner : IToolRunner
    {
        public List<string> Scripts { get; } = [];
        public ToolResult Run(string file, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            Scripts.Add(System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(arguments[^1])));
            return new ToolResult(0, "");
        }
    }


    [Fact]
    public void A_store_app_gets_its_display_name_and_measured_size_from_its_folder()
    {
        using var tree = new TempTree();
        File.WriteAllText(tree.At("AppxManifest.xml"), """
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10">
              <Properties><DisplayName>ms-resource:AppStoreName</DisplayName><PublisherDisplayName>NVIDIA Corp.</PublisherDisplayName></Properties>
            </Package>
            """);
        tree.File(@"sub\data.bin", 5000);
        var app = new InstalledApp("Vendor.App", "D6816951", "1", null, null, tree.Root, "", PerUser: true, Store: true, Package: "Vendor.App_1_x64__abc");

        var described = StoreApps.Describe(app, source =>
            source == "@{Vendor.App_1_x64__abc?ms-resource://Vendor.App/Resources/AppStoreName}" ? "Nice App" : null);

        Assert.Equal(("Nice App", "NVIDIA Corp."), (described.Name, described.Publisher));
        Assert.Equal((NativeFile.SizeOf(tree.Root), true), (described.Bytes!.Value, described.Measured));
        Assert.True(described.Bytes >= 5000);
        Assert.Equal("Vendor.App", StoreApps.Describe(app, _ => null).Name); // Never the raw resource reference.
        var gone = app with { InstallFolder = tree.At("missing") };
        Assert.Equal(gone, StoreApps.Describe(gone, _ => null));
    }

    [Theory]
    [InlineData("ms-resource:AppName", "ms-resource://V.A/Resources/AppName")]
    [InlineData("ms-resource:Resources/AppName", "ms-resource://V.A/Resources/AppName")]
    [InlineData("ms-resource:/Lens/Resources/AppName", "ms-resource://V.A/Lens/Resources/AppName")]
    [InlineData("ms-resource:///Resources/AppName", "ms-resource://V.A/Resources/AppName")]
    [InlineData("ms-resource://Other/Resources/AppName", "ms-resource://Other/Resources/AppName")]
    public void Store_name_references_are_completed(string written, string full) =>
        Assert.Equal($"@{{V.A_1?{full}}}", StoreApps.ResourceSource("V.A_1", "V.A", written));

    [Fact]
    public void A_store_logo_is_found_among_its_size_and_theme_variants()
    {
        using var tree = new TempTree();
        File.WriteAllText(tree.At("AppxManifest.xml"), """
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10" xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10">
              <Applications><Application><uap:VisualElements Square44x44Logo="Assets\Logo.png"/></Application></Applications>
            </Package>
            """);
        foreach (var name in new[] { "Logo.scale-200.png", "Logo.targetsize-48.png", "Logo.targetsize-48_altform-unplated.png",
                     "Logo.targetsize-48_altform-lightunplated.png", "Logo.targetsize-48_altform-unplated_contrast-white.png", "LogoWide.scale-200.png" })
            tree.File(@"Assets\" + name);

        Assert.Equal("Logo.targetsize-48_altform-unplated.png", Path.GetFileName(StoreApps.Logo(tree.Root, light: false)));
        Assert.Equal("Logo.targetsize-48_altform-lightunplated.png", Path.GetFileName(StoreApps.Logo(tree.Root, light: true)));
        Assert.Null(StoreApps.Logo(tree.At("missing"), light: false));
    }
}
