using System.Globalization;
using System.Text.Json;

namespace DiskSteward.Core;

public enum DockerAction { StoppedContainers, BuildCache, UnusedImages }
public enum DockerState { NotInstalled, Elevated, Remote, NotRunning, Ready }
public sealed record DockerUsage(string Type, string Size, string Reclaimable);
public enum DockerItemKind { Image, Container, Volume, BuildCache }

/// <param name="Bytes">For an image, with the layers it shares. For a container, only what it wrote itself.</param>
/// <param name="InUse">A running container, or anything a container or build uses.</param>
/// <param name="SharedBytes">The part of an image that other images use too, so removing it alone does not free that.</param>
/// <param name="Containers">How many containers use an image or volume.</param>
/// <param name="Image">What a container was made from.</param>
/// <param name="Status">Docker's own words for a container's state.</param>
public sealed record DockerItem(DockerItemKind Kind, string Name, string Id, long? Bytes, bool InUse, DateTime? CreatedUtc = null,
    DateTime? LastUsedUtc = null, long? SharedBytes = null, int? Containers = null, string Image = "", string Status = "");

public sealed record DockerReport(DockerState State, IReadOnlyList<DockerUsage> Usage, IReadOnlyList<DockerItem> Items)
{
    /// <summary>Docker counts shared layers once here, so this can be less than the sum of the items.</summary>
    public long? Total(DockerItemKind kind) => DockerDetails.Bytes(Of(kind)?.Size);
    public long? Reclaimable(DockerItemKind kind) => DockerDetails.Bytes(Of(kind)?.Reclaimable);

    private DockerUsage? Of(DockerItemKind kind) => Usage.FirstOrDefault(u => u.Type == kind switch
    {
        DockerItemKind.Image => "Images",
        DockerItemKind.Container => "Containers",
        DockerItemKind.Volume => "Local Volumes",
        _ => "Build Cache",
    });
}

/// <summary>
/// Reads "docker system df -v" as JSON. A container's command, labels and mounts are left out: they can hold secrets.
/// </summary>
public static partial class DockerDetails
{
    public static IReadOnlyList<DockerItem> Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return [];
            return
            [
                .. Rows("Images").Select(r => new DockerItem(DockerItemKind.Image,
                    Text(r, "Repository") is "" or "<none>" ? Short(Text(r, "ID"))
                        : Text(r, "Tag") is "" or "<none>" ? Text(r, "Repository") : $"{Text(r, "Repository")}:{Text(r, "Tag")}",
                    Text(r, "ID"), Bytes(Text(r, "Size")), Count(r, "Containers") > 0, Time(r, "CreatedAt"),
                    SharedBytes: Bytes(Text(r, "SharedSize")), Containers: Count(r, "Containers"))),
                // Pausing or restarting is not stopped: only these three are what Docker's prune removes.
                .. Rows("Containers").Select(r => new DockerItem(DockerItemKind.Container, Text(r, "Names"), Text(r, "ID"),
                    Bytes(Text(r, "Size")), Text(r, "State") is not ("created" or "exited" or "dead"), Time(r, "CreatedAt"),
                    Image: Text(r, "Image"), Status: Text(r, "Status"))),
                .. Rows("Volumes").Select(r => new DockerItem(DockerItemKind.Volume, Short(Text(r, "Name")), Text(r, "Name"),
                    Bytes(Text(r, "Size")), Count(r, "Links") > 0, Containers: Count(r, "Links"))),
                .. Rows("BuildCache").Select(r => new DockerItem(DockerItemKind.BuildCache,
                    Step(Text(r, "Description")) ?? Text(r, "ID"), Text(r, "ID"),
                    Bytes(Text(r, "Size")), Text(r, "InUse") == "true", Time(r, "CreatedAt"), Time(r, "LastUsedAt"))),
            ];

            IEnumerable<JsonElement> Rows(string name) =>
                document.RootElement.TryGetProperty(name, out var rows) && rows.ValueKind == JsonValueKind.Array
                    ? rows.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object) : [];
        }
        catch (JsonException) // An older Docker without this output. The totals still work.
        {
            return [];
        }
    }

    /// <summary>
    /// What made a cache entry: the base image, or the step number and instruction. The rest of a step is the command
    /// itself, which can hold secrets, so only these known forms are used.
    /// </summary>
    private static string? Step(string description) =>
        description.StartsWith("mount / from exec ", StringComparison.Ordinal) ? "RUN"
        : KnownStep().Match(description) is { Success: true } match ? match.Groups["shown"].Value : null;

    [System.Text.RegularExpressions.GeneratedRegex(@"\A(pulled from (?<shown>\S+)\z|(?<shown>\[[\w./ -]+\] [A-Z]+)(\s|\z))")]
    private static partial System.Text.RegularExpressions.Regex KnownStep();

    /// <summary>Docker prints decimal units, as in "1.16GB" or "1.5GB (75%)". Null for "N/A".</summary>
    public static long? Bytes(string? text)
    {
        text = text?.Split(' ')[0] ?? "";
        var unit = text.TrimStart("0123456789.".ToCharArray());
        double? scale = unit switch { "B" => 1, "kB" or "KB" => 1e3, "MB" => 1e6, "GB" => 1e9, "TB" => 1e12, "PB" => 1e15, _ => null };
        return scale is { } s && double.TryParse(text[..^unit.Length], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
            ? (long)Math.Round(n * s) : null;
    }

    private static string Text(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) ? value.ValueKind == JsonValueKind.String ? value.GetString()! : value.ToString() : "";

    private static int? Count(JsonElement row, string name) =>
        int.TryParse(Text(row, name), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>An image without a tag and an anonymous volume are only known by a hash, which Docker shortens to 12.</summary>
    private static string Short(string id)
    {
        id = id.StartsWith("sha256:", StringComparison.Ordinal) ? id[7..] : id;
        return id.Length == 64 && id.All(char.IsAsciiHexDigit) ? id[..12] : id;
    }

    // "2026-05-12 16:47:44.41106797 +0000 UTC": the fraction and the zone name vary, the rest does not.
    private static DateTime? Time(JsonElement row, string name) =>
        Text(row, name).Split(' ') is [var date, { Length: >= 8 } time, { Length: 5 } zone, ..]
        && DateTimeOffset.TryParseExact($"{date} {time[..8]} {zone[..3]}:{zone[3..]}", "yyyy-MM-dd HH:mm:ss zzz",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at.UtcDateTime : null;
}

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
        if (executable is null) return new(DockerState.NotInstalled, [], []);
        if (elevated) return new(DockerState.Elevated, [], []);
        if (!IsLocal(ct)) return new(DockerState.Remote, [], []);

        var result = runner.Run(executable, ["system", "df", "--format", "{{.Type}}|{{.Size}}|{{.Reclaimable}}"], ct);
        if (result.ExitCode != 0) return new(DockerState.NotRunning, [], []);
        var usage = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('|'))
            .Where(parts => parts.Length == 3)
            .Select(parts => new DockerUsage(parts[0], parts[1], parts[2]))
            .ToList();
        var details = runner.Run(executable, ["system", "df", "-v", "--format", "{{json .}}"], ct);
        return new(DockerState.Ready, usage, details.ExitCode == 0 ? DockerDetails.Parse(details.Output) : []);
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
