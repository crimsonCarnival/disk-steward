using System.Diagnostics;
using WinOptimizer.Core;
using Xunit.Abstractions;

namespace WinOptimizer.Tests;

/// <summary>QR-01: a reproducible scan workload. Run with --logger "console;verbosity=detailed" to see the numbers.</summary>
public class ScanOverheadTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Benchmark")]
    public void Scan_20000_small_files_in_200_folders()
    {
        using var tree = new TempTree();
        for (var folder = 0; folder < 200; folder++)
            for (var file = 0; file < 100; file++)
                tree.File($@"d{folder}\f{file}.bin");

        for (var run = 1; run <= 3; run++)
        {
            var before = GC.GetTotalAllocatedBytes();
            var cpu = Process.GetCurrentProcess().TotalProcessorTime;
            var result = DriveScanner.Scan(tree.Root);
            output.WriteLine($"run {run}: {result.Duration.TotalMilliseconds:N0} ms, "
                + $"CPU {(Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds:N0} ms, "
                + $"allocated {(GC.GetTotalAllocatedBytes() - before) / 1048576.0:N1} MB");
            Assert.Equal(20_000, result.Files.Count);
        }
    }
}
