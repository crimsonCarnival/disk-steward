using System.Globalization;
using System.Text.RegularExpressions;

namespace DiskSteward.Core;

/// <summary>Space Windows manages itself (STO-17). The names are stored in history: append only.</summary>
public enum WindowsSpaceKind { ComponentStore, DeliveryOptimization, PreviousWindows, Hibernation, ShaderCache }

/// <summary>Bytes is null when it could not be measured, for example without administrator rights.</summary>
public sealed record WindowsSpaceItem(WindowsSpaceKind Kind, long? Bytes, bool Present, bool NeedsAdministrator,
    IReadOnlyList<string> Folders);

/// <summary>What DISM reports about the component store. Sizes are as DISM rounds them.</summary>
public sealed record ComponentStoreReport(long? ActualBytes, long? BackupsBytes, int? ReclaimablePackages,
    bool? CleanupRecommended);

/// <summary>
/// Measures Windows-managed space and runs the two documented cleanups. Both cleanups cannot be undone,
/// so each is recorded as maintenance, not as something to undo. Superseded updates are never removed
/// permanently (no /ResetBase) and component store files are never deleted directly.
/// </summary>
public sealed partial class WindowsSpace(IToolRunner runner, string windows, string localAppData, bool elevated)
{
    /// <summary>Caches that graphics drivers and DirectX rebuild when a game or app needs them.</summary>
    public static IReadOnlyList<string> ShaderFolders { get; } =
    [
        "D3DSCache", @"NVIDIA\DXCache", @"NVIDIA\GLCache", @"NVIDIA Corporation\NV_Cache",
        @"AMD\DxCache", @"AMD\DxcCache", @"AMD\VkCache", @"AMD\GLCache", @"Intel\ShaderCache",
    ];

    public static WindowsSpace ForThisPc(bool elevated, IProgress<double>? percent = null) => new(new ProcessToolRunner(Timeout.InfiniteTimeSpan, percent),
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), elevated);

    private string System32 => Path.Combine(windows, "System32");
    private string SystemRoot => Path.GetPathRoot(windows)!;
    private string DeliveryCache => Path.Combine(windows,
        @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache");

    /// <summary>Everything but the component store, which needs a DISM analysis of its own.</summary>
    public IReadOnlyList<WindowsSpaceItem> Measure(CancellationToken ct)
    {
        var old = Path.Combine(SystemRoot, "Windows.old");
        var hiberfil = Path.Combine(SystemRoot, "hiberfil.sys");
        var shaders = ShaderFolders.Select(f => Path.Combine(localAppData, f)).Where(Directory.Exists).ToList();
        var delivery = FolderBytes(DeliveryCache, ct);
        var hibernation = File.Exists(hiberfil) ? new FileInfo(hiberfil).Length : (long?)null;
        return
        [
            new(WindowsSpaceKind.ComponentStore, null, true, !elevated, []),
            new(WindowsSpaceKind.DeliveryOptimization, delivery, delivery is not null || !elevated, delivery is null && !elevated, []),
            new(WindowsSpaceKind.PreviousWindows, Directory.Exists(old) ? FolderBytes(old, ct) : null, Directory.Exists(old), false, []),
            new(WindowsSpaceKind.Hibernation, hibernation, hibernation is not null, false, []),
            new(WindowsSpaceKind.ShaderCache, shaders.Sum(f => FolderBytes(f, ct) ?? 0), shaders.Count > 0, false, shaders),
        ];
    }

    /// <summary>DISM's own analysis, run in English so it can be read. Administrator only; takes minutes.</summary>
    public ComponentStoreReport? AnalyzeComponentStore(CancellationToken ct)
    {
        if (!elevated) return null;
        var result = Dism(["/English", "/Online", "/Cleanup-Image", "/AnalyzeComponentStore"], ct);
        return result is { ExitCode: 0 } ? ParseAnalysis(result.Output) : null;
    }

    public static ComponentStoreReport ParseAnalysis(string output)
    {
        string? Field(string name) => Regex.Match(output, $@"^\s*{Regex.Escape(name)}\s*:\s*(.+?)\s*$", RegexOptions.Multiline)
            is { Success: true } m ? m.Groups[1].Value : null;
        return new(
            Size(Field("Actual Size of Component Store")),
            Size(Field("Backups and Disabled Features")),
            int.TryParse(Field("Number of Reclaimable Packages"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null,
            Field("Component Store Cleanup Recommended") switch { "Yes" => true, "No" => false, _ => null });
    }

    /// <summary>
    /// Runs the documented cleanup for the component store or the Delivery Optimization cache and records it.
    /// The tool is never canceled once started: stopping DISM midway is worse than waiting for it.
    /// </summary>
    public ActionRecord Clean(WindowsSpaceKind kind, HistoryStore history)
    {
        if (kind is not (WindowsSpaceKind.ComponentStore or WindowsSpaceKind.DeliveryOptimization))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Windows cleans only these two through the app.");
        var action = new ActionRecord
        {
            Kind = ChangeKind.Maintenance,
            Path = kind.ToString(),
            Expected = new FileSnapshot(default!, 0, 0, 0), // No file identity.
            ReasonKey = "reason.maintenance",
        };
        var run = new RunRecord { Actions = [action] };
        history.Create(run);
        if (!elevated)
        {
            (action.Status, action.Detail) = (ActionStatus.Failed, ActionDetail.NeedsAdministrator);
        }
        else
        {
            var result = kind == WindowsSpaceKind.ComponentStore
                ? Dism(["/Online", "/Cleanup-Image", "/StartComponentCleanup"], CancellationToken.None)
                : Run(Path.Combine(System32, @"WindowsPowerShell\v1.0\powershell.exe"),
                    ["-NoProfile", "-NonInteractive", "-Command", "Delete-DeliveryOptimizationCache -Force"], CancellationToken.None);
            (action.Status, action.Detail) = result is { ExitCode: 0 }
                ? (ActionStatus.Succeeded, ActionDetail.None)
                : (ActionStatus.Failed, ActionDetail.ToolFailed);
        }
        history.Update(run.Id, action);
        history.Complete(run);
        return action;
    }

    private ToolResult? Dism(string[] arguments, CancellationToken ct) => Run(Path.Combine(System32, "dism.exe"), arguments, ct);

    // Only programs in System32, which a standard user cannot replace, are started elevated.
    private ToolResult? Run(string executable, string[] arguments, CancellationToken ct)
    {
        try { return runner.Run(executable, arguments, ct); }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { return null; }
    }

    private static long? FolderBytes(string folder, CancellationToken ct)
    {
        try
        {
            if (!Directory.Exists(folder)) return null;
            var scan = DriveScanner.Scan(folder, ct: ct);
            return scan.Skipped.Any(s => s.Unreadable && s.Path == folder) ? null : scan.Root.Bytes;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return null; }
    }

    private static long? Size(string? text)
    {
        var m = SizeText().Match(text ?? "");
        if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return null;
        var unit = m.Groups[2].Value.ToUpperInvariant() switch { "KB" => 1L << 10, "MB" => 1L << 20, "GB" => 1L << 30, "TB" => 1L << 40, _ => 1L };
        return (long)(n * unit);
    }

    [GeneratedRegex(@"([\d.]+)\s*(bytes|KB|MB|GB|TB)", RegexOptions.IgnoreCase)]
    private static partial Regex SizeText();
}
