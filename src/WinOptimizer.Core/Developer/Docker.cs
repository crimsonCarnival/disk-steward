namespace WinOptimizer.Core;

public enum DockerAction { StoppedContainers, BuildCache, UnusedImages }
public enum DockerState { NotInstalled, Elevated, Remote, NotRunning, Ready }
public sealed record DockerUsage(string Type, string Size, string Reclaimable);
public sealed record DockerReport(DockerState State, IReadOnlyList<DockerUsage> Usage);

/// <summary>Prunes a local engine only. Volumes hold data and are never touched.</summary>
public sealed class DockerCleaner(IToolRunner runner, bool elevated, string? executable, string? hostVariable)
{
    public static string Arguments(DockerAction action) => action switch
    {
        DockerAction.StoppedContainers => "container prune --force",
        DockerAction.BuildCache => "builder prune --force",
        _ => "image prune --all --force",
    };

    public DockerReport Inspect(CancellationToken ct = default)
    {
        if (executable is null) return new(DockerState.NotInstalled, []);
        if (elevated) return new(DockerState.Elevated, []);
        if (!IsLocal(ct)) return new(DockerState.Remote, []);

        var result = runner.Run(executable, ["system", "df", "--format", "{{.Type}}|{{.Size}}|{{.Reclaimable}}"], ct);
        if (result.ExitCode != 0) return new(DockerState.NotRunning, []);
        var usage = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('|'))
            .Where(parts => parts.Length == 3)
            .Select(parts => new DockerUsage(parts[0], parts[1], parts[2]))
            .ToList();
        return new(DockerState.Ready, usage);
    }

    public ToolResult? Prune(DockerAction action, bool approved, CancellationToken ct = default)
    {
        // Locality is checked again: the selected engine can change at any time.
        if (!approved || elevated || executable is null || !IsLocal(ct)) return null;
        return runner.Run(executable, Arguments(action).Split(' '), ct);
    }

    /// <summary>A pipe on this PC. DOCKER_HOST overrides the selected context, so both must be local.</summary>
    private bool IsLocal(CancellationToken ct)
    {
        static bool Pipe(string host) => host.StartsWith("npipe:", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(hostVariable) && !Pipe(hostVariable)) return false;
        var context = runner.Run(executable!, ["context", "inspect", "--format", "{{.Endpoints.docker.Host}}"], ct);
        return context.ExitCode == 0 && Pipe(context.Output.Trim());
    }
}
