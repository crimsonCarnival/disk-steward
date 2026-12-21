namespace WinOptimizer.Core;

public enum AiKind { Instructions, Skill, Memory, History }

public sealed record AiFile(string Tool, AiKind Kind, string Path, string Project, long Bytes, DateTime ModifiedUtc, bool Managed);

/// <summary>
/// Finds what AI coding tools keep on this PC. It is an allowlist: only instruction, skill, memory and
/// session files are ever returned, so logins, keys and settings cannot be shown or removed.
/// </summary>
public static class AiFiles
{
    public const int MinimumHistoryAgeDays = 7;
    private const int PreviewCharacters = 64 * 1024;

    public static IReadOnlyList<(string Folder, string Tool)> Tools { get; } =
    [
        (".claude", "Claude"), (".codex", "Codex"), (".gemini", "Gemini"), (".cursor", "Cursor"),
        (".windsurf", "Windsurf"), (".copilot", "Copilot"), (".continue", "Continue"), (".agents", "Agents"),
    ];

    private static readonly string[] InstructionNames =
        ["CLAUDE.md", "AGENTS.md", "GEMINI.md", ".cursorrules", ".windsurfrules", "copilot-instructions.md"];

    // Files here were installed by the tool or a plugin. Removing one breaks the plugin.
    private static readonly string[] ManagedFolders =
        ["plugins", "cache", "marketplaces", "builtin", "vendor_imports", ".system", "node_modules", "extensions"];

    private static readonly string[] MemoryFolders = ["memory", "memories", "knowledge"];
    private static readonly string[] SkipInProjects = ["node_modules", ".git", "bin", "obj", "target", ".venv", "venv"];

    public static IReadOnlyList<AiFile> Find(string profile, IEnumerable<string> projectRoots, CancellationToken ct = default)
    {
        var found = new List<AiFile>();
        foreach (var (folder, tool) in Tools)
        {
            var root = Path.Combine(profile, folder);
            foreach (var (file, parts) in Walk(root, [".git"], maxDepth: 16, ct))
                if (Classify(folder, parts) is { } kind)
                    found.Add(Make(tool, kind, file, Project(parts),
                        managed: parts.SkipLast(1).Any(p => ManagedFolders.Contains(p, StringComparer.OrdinalIgnoreCase))));
        }

        foreach (var root in projectRoots)
            foreach (var (file, parts) in Walk(root, SkipInProjects, maxDepth: 8, ct))
                if (ClassifyDocument(parts) is { } kind && found.All(f => !f.Path.Equals(file.FullName, StringComparison.OrdinalIgnoreCase)))
                    found.Add(Make(parts.Length > 1 ? "Project" : "Folder", kind, file,
                        parts.Length > 1 ? parts[0] : Path.GetFileName(root), managed: false));

        return found;
    }

    /// <summary>Null for history: conversations can hold secrets, so their contents are never read.</summary>
    public static string? Preview(AiFile file)
    {
        if (file.Kind == AiKind.History) return null;
        using var reader = new StreamReader(file.Path);
        var buffer = new char[PreviewCharacters];
        var read = reader.ReadBlock(buffer, 0, buffer.Length);
        return new string(buffer, 0, read) + (reader.Peek() >= 0 ? "\n[...]" : "");
    }

    /// <summary>Recent history may belong to a session that is still open.</summary>
    public static bool CanRemove(AiFile file, DateTime nowUtc) =>
        !file.Managed && (file.Kind != AiKind.History || nowUtc - file.ModifiedUtc >= TimeSpan.FromDays(MinimumHistoryAgeDays));

    private static AiFile Make(string tool, AiKind kind, FileInfo file, string project, bool managed) =>
        new(tool, kind, file.FullName, project, file.Length, file.LastWriteTimeUtc, managed);

    private static AiKind? Classify(string toolFolder, string[] parts)
    {
        if (ClassifyDocument(parts) is { } kind) return kind;

        var name = parts[^1];
        var folders = parts.SkipLast(1).ToArray();
        if (name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            && folders.Any(f => MemoryFolders.Contains(f, StringComparer.OrdinalIgnoreCase)))
            return AiKind.Memory;

        if (!name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) || folders.Length == 0) return null;
        var history = toolFolder switch
        {
            ".claude" => folders[0] == "projects",
            ".codex" => folders[0] is "sessions" or "archived_sessions",
            ".gemini" => folders[0] == "tmp" || folders.Contains("brain"),
            _ => false,
        };
        return history ? AiKind.History : null;
    }

    private static AiKind? ClassifyDocument(string[] parts)
    {
        var name = parts[^1];
        if (name.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase)) return AiKind.Skill;
        if (name.Equals("MEMORY.md", StringComparison.OrdinalIgnoreCase)) return AiKind.Memory;
        if (InstructionNames.Contains(name, StringComparer.OrdinalIgnoreCase)) return AiKind.Instructions;
        var isRule = name.EndsWith(".mdc", StringComparison.OrdinalIgnoreCase)
            && parts.Length > 1 && parts[^2].Equals("rules", StringComparison.OrdinalIgnoreCase);
        return isRule ? AiKind.Instructions : null;
    }

    /// <summary>Claude names project folders after their path; elsewhere the parent folder says enough.</summary>
    private static string Project(string[] parts) =>
        parts.Length > 2 && parts[0] == "projects" ? parts[1] : parts.Length > 1 ? parts[^2] : "";

    private static IEnumerable<(FileInfo File, string[] Parts)> Walk(string root, string[] skip, int maxDepth, CancellationToken ct)
    {
        if (!Directory.Exists(root)) yield break;
        var pending = new Stack<(DirectoryInfo Directory, string[] Parts)>();
        pending.Push((new DirectoryInfo(root), []));

        while (pending.Count > 0 && !ct.IsCancellationRequested)
        {
            var (directory, parts) = pending.Pop();
            FileSystemInfo[] entries;
            try { entries = directory.GetFileSystemInfos(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }

            foreach (var entry in entries)
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (entry is FileInfo file) yield return (file, [.. parts, file.Name]);
                else if (parts.Length < maxDepth && !skip.Contains(entry.Name, StringComparer.OrdinalIgnoreCase))
                    pending.Push(((DirectoryInfo)entry, [.. parts, entry.Name]));
            }
        }
    }
}
