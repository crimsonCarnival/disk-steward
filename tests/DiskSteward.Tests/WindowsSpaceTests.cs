using DiskSteward.Core;

namespace DiskSteward.Tests;

/// <summary>Runs no Windows tool: every DISM and PowerShell call goes to a fake.</summary>
public sealed class WindowsSpaceTests : IDisposable
{
    private readonly TempTree _tree = new();
    private readonly Recorder _tools = new();

    public void Dispose() => _tree.Dispose();

    private WindowsSpace Space(bool elevated) => new(_tools, _tree.At("Windows"), _tree.At("local"), elevated);

    [Fact]
    public void The_component_store_analysis_is_read_from_dism_in_english()
    {
        var report = WindowsSpace.ParseAnalysis("""
            Component Store (WinSxS) information:

            Windows Explorer Reported Size of Component Store : 8.04 GB

            Actual Size of Component Store : 7.81 GB

                Shared with Windows : 5.34 GB
                Backups and Disabled Features : 2.22 GB
                Cache and Temporary Data :  248.42 MB

            Date of Last Cleanup : 2026-11-01 10:12:33

            Number of Reclaimable Packages : 3
            Component Store Cleanup Recommended : Yes

            The operation completed successfully.
            """);

        Assert.Equal((long)(7.81 * (1L << 30)), report.ActualBytes);
        Assert.Equal((long)(2.22 * (1L << 30)), report.BackupsBytes);
        Assert.Equal(3, report.ReclaimablePackages);
        Assert.True(report.CleanupRecommended);
        Assert.Null(WindowsSpace.ParseAnalysis("Error: 740").ActualBytes);
    }

    [Fact]
    public void Without_administrator_rights_nothing_runs_and_history_says_why()
    {
        var history = new HistoryStore(_tree.At("history"));

        var action = Space(elevated: false).Clean(WindowsSpaceKind.ComponentStore, history);

        Assert.Empty(_tools.Calls);
        Assert.Null(Space(elevated: false).AnalyzeComponentStore(CancellationToken.None));
        Assert.Equal((ActionStatus.Failed, ActionDetail.NeedsAdministrator), (action.Status, action.Detail));
        var recorded = Assert.Single(Assert.Single(history.Load()).Actions);
        Assert.Equal(ChangeKind.Maintenance, recorded.Kind);
        Assert.False(UndoService.CanUndo(recorded));
    }

    [Fact]
    public void Cleanups_run_only_windows_own_tools_from_system32_and_never_reset_the_base()
    {
        var history = new HistoryStore(_tree.At("history"));
        var space = Space(elevated: true);

        var store = space.Clean(WindowsSpaceKind.ComponentStore, history);
        _tools.ExitCode = 1;
        var delivery = space.Clean(WindowsSpaceKind.DeliveryOptimization, history);

        Assert.Equal(ActionStatus.Succeeded, store.Status);
        Assert.Equal((ActionStatus.Failed, ActionDetail.ToolFailed), (delivery.Status, delivery.Detail));
        Assert.Equal(Path.Combine(_tree.At("Windows"), "System32", "dism.exe"), _tools.Calls[0].Executable);
        Assert.Equal("/Online /Cleanup-Image /StartComponentCleanup", _tools.Calls[0].Arguments);
        Assert.StartsWith(Path.Combine(_tree.At("Windows"), "System32"), _tools.Calls[1].Executable);
        Assert.EndsWith("Delete-DeliveryOptimizationCache -Force", _tools.Calls[1].Arguments);
        Assert.DoesNotContain(_tools.Calls, c => c.Arguments.Contains("ResetBase", StringComparison.OrdinalIgnoreCase));
        Assert.Throws<ArgumentOutOfRangeException>(() => space.Clean(WindowsSpaceKind.PreviousWindows, history));
    }

    [Fact]
    public void Shader_caches_are_measured_and_listed_and_missing_ones_are_left_out()
    {
        _tree.File(@"local\D3DSCache\a\b.bin", 300);
        _tree.File(@"local\NVIDIA\DXCache\c.bin", 200);

        var items = Space(elevated: false).Measure(CancellationToken.None);

        var shaders = items.Single(i => i.Kind == WindowsSpaceKind.ShaderCache);
        Assert.Equal(500, shaders.Bytes);
        Assert.Equal(2, shaders.Folders.Count);
        Assert.True(items.Single(i => i.Kind == WindowsSpaceKind.DeliveryOptimization).NeedsAdministrator);
        Assert.Equal(Enum.GetValues<WindowsSpaceKind>(), items.Select(i => i.Kind));
    }

    private sealed class Recorder : IToolRunner
    {
        public int ExitCode;
        public List<(string Executable, string Arguments)> Calls { get; } = [];

        public ToolResult Run(string executable, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            Calls.Add((executable, string.Join(' ', arguments)));
            return new(ExitCode, "");
        }
    }

    [Fact]
    public void Every_shader_cache_the_page_offers_may_be_removed_but_its_neighbours_may_not()
    {
        var guard = PathGuard.ForCurrentUser();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        Assert.All(WindowsSpace.ShaderFolders, f => Assert.False(guard.IsProtected(Path.Combine(local, f, "a", "b.bin")), f));
        Assert.True(guard.IsProtected(Path.Combine(local, "NVIDIA", "settings.dat")));
        Assert.True(guard.IsProtected(Path.Combine(local, "D3DSCache2", "a.bin")));
    }
}
