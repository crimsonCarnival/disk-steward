using System.Text.RegularExpressions;

namespace WinOptimizer.Core;

public sealed record Toolchain(string Name, bool InUse, long Bytes);

public sealed partial class RustToolchains(IToolRunner runner, bool elevated, string? executable, string folder)
{
    public IReadOnlyList<Toolchain> List(CancellationToken ct = default)
    {
        if (!Directory.Exists(folder)) return [];
        // Without rustup's answer nothing is known to be unused, so nothing is offered for removal.
        List<(string Name, bool InUse)> names = [];
        if (!elevated && executable is not null)
        {
            var result = runner.Run(executable, ["toolchain", "list"], ct);
            if (result.ExitCode == 0)
                names = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(line => (Name: line.Split(' ')[0], InUse: line.Contains('(')))
                    .Where(t => Directory.Exists(Path.Combine(folder, t.Name)))
                    .ToList();
        }
        if (names.Count == 0) names = Directory.GetDirectories(folder).Select(d => (Path.GetFileName(d), true)).ToList();
        return names.Select(t => new Toolchain(t.Name, t.InUse, NativeFile.SizeOf(Path.Combine(folder, t.Name)))).ToList();
    }

    public ToolResult? Uninstall(Toolchain toolchain, bool approved, CancellationToken ct = default)
    {
        if (!approved || elevated || executable is null || toolchain.InUse || !SafeName().IsMatch(toolchain.Name))
            return null;
        return runner.Run(executable, ["toolchain", "uninstall", toolchain.Name], ct);
    }

    [GeneratedRegex(@"^[A-Za-z0-9._][A-Za-z0-9._-]*$")]
    private static partial Regex SafeName();
}
