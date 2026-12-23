namespace DiskSteward.Core;

/// <summary>A folder that the project's own tooling can recreate. The marker must be inside it.</summary>
public sealed record Artifact(string Folder, string RebuildCommand, string? Marker = null);

public static class ProjectRules
{
    private static readonly string[] WebCaches = [".next", ".nuxt", ".turbo", ".svelte-kit", ".angular", ".parcel-cache", "coverage"];
    private static readonly string[] WebOutputs = ["dist", "build"];
    private static readonly string[] EnvironmentNames = [".venv", "venv", "env"];

    /// <summary>
    /// What may be removed from a directory, judged by the files beside it. This is also the
    /// allowlist the executor checks again before it touches a folder.
    /// </summary>
    public static IEnumerable<Artifact> For(string directory, IReadOnlySet<string> fileNames)
    {
        if (fileNames.Contains("package.json"))
        {
            var tool = PackageManager(directory) ?? "npm";
            yield return new Artifact("node_modules", $"{tool} install");
            var build = $"{tool} run build";
            foreach (var cache in WebCaches) yield return new Artifact(cache, build);
            // "dist" and "build" are sometimes hand-written and committed. Ignored ones are generated.
            var ignored = Ignored(directory);
            foreach (var output in WebOutputs.Where(ignored.Contains)) yield return new Artifact(output, build);
        }
        if (fileNames.Any(n => Path.GetExtension(n).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj"))
        {
            yield return new Artifact("bin", "dotnet build");
            yield return new Artifact("obj", "dotnet build");
        }
        if (fileNames.Contains("Cargo.toml")) yield return new Artifact("target", "cargo build", "CACHEDIR.TAG");

        var restore = fileNames.Contains("uv.lock") ? "uv sync"
            : fileNames.Contains("poetry.lock") ? "poetry install"
            : fileNames.Contains("Pipfile") ? "pipenv install"
            : fileNames.Contains("requirements.txt") ? "python -m venv .venv; .venv\\Scripts\\pip install -r requirements.txt"
            : fileNames.Contains("pyproject.toml") ? "python -m venv .venv; .venv\\Scripts\\pip install ."
            : null;
        if (restore is not null)
            foreach (var name in EnvironmentNames) yield return new Artifact(name, restore, "pyvenv.cfg");
    }

    private static readonly (string File, string Tool)[] Lockfiles =
        [("pnpm-lock.yaml", "pnpm"), ("yarn.lock", "yarn"), ("bun.lock", "bun"), ("bun.lockb", "bun"),
         ("package-lock.json", "npm"), ("npm-shrinkwrap.json", "npm")];

    /// <summary>
    /// The tool whose lockfile is nearest, here or in a folder above, as in a workspace. The search ends at the
    /// repository's root. Null without a lockfile: nothing then says which versions were installed.
    /// </summary>
    public static string? PackageManager(string directory)
    {
        for (var folder = directory; folder is not null; folder = Path.GetDirectoryName(folder))
        {
            foreach (var (file, tool) in Lockfiles)
                if (File.Exists(Path.Combine(folder, file))) return tool;
            if (Path.Exists(Path.Combine(folder, ".git"))) return null; // A file in a worktree or submodule.
        }
        return null;
    }

    public static HashSet<string> FileNames(string directory) =>
        Directory.EnumerateFiles(directory).Select(f => Path.GetFileName(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>A real folder (not a link), with its marker if the rule needs one.</summary>
    public static bool Holds(Artifact artifact, string folder) =>
        Directory.Exists(folder)
        && !File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)
        && (artifact.Marker is null || File.Exists(Path.Combine(folder, artifact.Marker)));

    public static bool IsArtifact(string folder)
    {
        var parent = Path.GetDirectoryName(folder);
        return parent is not null && For(parent, FileNames(parent)).Any(a =>
            a.Folder.Equals(Path.GetFileName(folder), StringComparison.OrdinalIgnoreCase) && Holds(a, folder));
    }

    private static HashSet<string> Ignored(string directory)
    {
        var file = Path.Combine(directory, ".gitignore");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(file)) return names;

        var lines = File.ReadAllLines(file).Select(l => l.Trim()).ToList();
        foreach (var name in WebOutputs)
        {
            var listed = lines.Any(l => l.Trim('/').Equals(name, StringComparison.OrdinalIgnoreCase));
            // An exception such as "!dist/keep" means something in there is meant to be kept.
            var excepted = lines.Any(l => l.StartsWith('!') && l[1..].TrimStart('/').StartsWith(name, StringComparison.OrdinalIgnoreCase));
            if (listed && !excepted) names.Add(name);
        }
        return names;
    }
}
