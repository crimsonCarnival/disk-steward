using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace DiskSteward.Core;

public enum DockerAction { StoppedContainers, BuildCache, UnusedImages }
public enum ContainerAction { Start, Stop, Remove }
public enum DockerState { NotInstalled, Elevated, Remote, NotRunning, Ready }
public sealed record DockerUsage(string Type, string Size, string Reclaimable);
public enum DockerItemKind { Image, Container, Volume, BuildCache }

/// <param name="Bytes">For an image, with the layers it shares. For a container, only what it wrote itself.</param>
/// <param name="InUse">A running container, or anything a container or build uses.</param>
/// <param name="SharedBytes">The part of an image that other images use too, so removing it alone does not free that.</param>
/// <param name="Containers">How many containers use an image or volume.</param>
/// <param name="Image">What a container was made from.</param>
/// <param name="Status">Docker's own words for a container's state.</param>
/// <param name="UsedBy">Names of the containers that use a volume.</param>
public sealed record DockerItem(DockerItemKind Kind, string Name, string Id, long? Bytes, bool InUse, DateTime? CreatedUtc = null,
    DateTime? LastUsedUtc = null, long? SharedBytes = null, int? Containers = null, string Image = "", string Status = "", string UsedBy = "");

public sealed record DockerReport(DockerState State, IReadOnlyList<DockerUsage> Usage, IReadOnlyList<DockerItem> Items)
{
    /// <summary>Docker counts shared layers once here, so this can be less than the sum of the items.</summary>
    public long? Total(DockerItemKind kind) => DockerDetails.Bytes(Of(kind)?.Size);
    public long? Reclaimable(DockerItemKind kind) => DockerDetails.Bytes(Of(kind)?.Reclaimable);

    /// <summary>The containers made from an image. Docker names the image as the container was told, or by ID once its tag moved.</summary>
    public IReadOnlyList<DockerItem> UsersOf(DockerItem image) => Items.Where(c => c.Kind == DockerItemKind.Container && c.Image.Length > 0
        && (c.Image == image.Name || c.Image + ":latest" == image.Name || c.Image == image.Id
            || c.Image.Length >= 12 && image.Id.StartsWith("sha256:" + c.Image, StringComparison.Ordinal))).ToList();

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

/// <summary>Cleans a local engine only. Volumes hold data, so they are never cleared together, only one the user chose.</summary>
/// <param name="desktop">The Docker Desktop program, if it can be started from here.</param>
/// <param name="open">Replaces opening it, for tests.</param>
public sealed class DockerCleaner(IToolRunner runner, bool elevated, string? executable, string? hostVariable,
    string? desktop = null, Action<string>? open = null)
{
    /// <summary>Docker Desktop keeps its command line tool in resources\bin. Null for a Docker without it.</summary>
    public static string? FindDesktop(string? executable) =>
        Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(executable))) is { } folder
            && Path.Combine(folder, "Docker Desktop.exe") is var program && File.Exists(program) ? program : null;

    public bool CanStart => desktop is not null && !elevated;

    /// <summary>
    /// Opens Docker Desktop if the engine is off and waits until it answers, 3 minutes unless given. Opened like any
    /// program, not run as a tool: those are ended with everything they started when their time is up.
    /// </summary>
    public DockerReport Start(CancellationToken ct = default, TimeSpan? limit = null, TimeSpan? every = null)
    {
        var report = Inspect(ct);
        if (report.State != DockerState.NotRunning || !CanStart) return report;
        (open ?? Open)(desktop!);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(limit ?? TimeSpan.FromMinutes(3));
        try
        {
            while (report.State == DockerState.NotRunning)
            {
                stop.Token.WaitHandle.WaitOne(every ?? TimeSpan.FromSeconds(2));
                stop.Token.ThrowIfCancellationRequested();
                report = Inspect(stop.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { } // Out of time, still not running.
        return report;
    }

    private static void Open(string program)
    {
        using var process = Process.Start(new ProcessStartInfo(program)
        {
            UseShellExecute = true, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        });
    }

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
        return new(DockerState.Ready, usage, details.ExitCode == 0 ? WithVolumeUsers(DockerDetails.Parse(details.Output), ct) : []);
    }

    /// <summary>A mount can also be a folder of this PC. Only names of listed volumes are kept.</summary>
    private IReadOnlyList<DockerItem> WithVolumeUsers(IReadOnlyList<DockerItem> items, CancellationToken ct)
    {
        if (items.All(i => i.Kind != DockerItemKind.Volume)) return items;
        var mounts = runner.Run(executable!, ["ps", "--all", "--no-trunc", "--format", "{{.Names}}|{{.Mounts}}"], ct);
        if (mounts.ExitCode != 0) return items;
        var users = mounts.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('|', 2)).Where(parts => parts.Length == 2)
            .SelectMany(parts => parts[1].Split(','), (parts, mount) => (Mount: mount, Container: parts[0]))
            .ToLookup(use => use.Mount, use => use.Container);
        return items.Select(i => i.Kind == DockerItemKind.Volume && users.Contains(i.Id)
            ? i with { UsedBy = string.Join(", ", users[i.Id]), InUse = true } : i).ToList();
    }

    public ToolResult? Prune(DockerAction action, bool approved, CancellationToken ct = default)
    {
        // Locality is checked again: the selected engine can change at any time.
        if (!approved || elevated || executable is null || !IsLocal(ct)) return null;
        return runner.Run(executable, Arguments(action).Split(' '), ct);
    }

    /// <summary>What to call an image. Without a tag Docker would take the name for ":latest", so then it is the ID.</summary>
    public static string ReferenceTo(DockerItem image) => image.Name.LastIndexOf(':') > image.Name.LastIndexOf('/') ? image.Name : image.Id;

    /// <summary>
    /// Deletes one image, never by force: Docker refuses while a container uses it, even a stopped one. Null when it was
    /// not tried, as when the tag has moved to another image since it was listed.
    /// </summary>
    public ToolResult? RemoveImage(DockerItem image, bool approved, CancellationToken ct = default)
    {
        if (!approved || image.Kind != DockerItemKind.Image || image.InUse || elevated || executable is null || !IsLocal(ct)) return null;
        var reference = ReferenceTo(image);
        var now = runner.Run(executable, ["image", "inspect", "--format", "{{.Id}}", reference], ct);
        return now.ExitCode == 0 && now.Output.Trim() == image.Id ? runner.Run(executable, ["image", "rm", reference], ct) : null;
    }

    /// <summary>
    /// Deletes one volume and the data in it for good, never by force: Docker refuses while a container uses it. Null when
    /// it was not tried.
    /// </summary>
    public ToolResult? RemoveVolume(DockerItem volume, bool approved, CancellationToken ct = default) =>
        !approved || volume.Kind != DockerItemKind.Volume || volume.InUse || elevated || executable is null || !IsLocal(ct)
            ? null : runner.Run(executable, ["volume", "rm", volume.Id], ct);

    public static string Arguments(DockerItem container, ContainerAction action) =>
        $"container {(action == ContainerAction.Remove ? "rm" : action.ToString().ToLowerInvariant())} {Short(container.Id)}";

    /// <summary>As Docker prints it. Docker refuses it if two containers start the same.</summary>
    private static string Short(string id) => id.Length > 12 ? id[..12] : id;

    /// <summary>
    /// Starts, stops or deletes one container. Deleting is never forced, so it must be stopped, and leaves its volumes.
    /// Null when it was not tried.
    /// </summary>
    public ToolResult? Run(DockerItem container, ContainerAction action, bool approved, CancellationToken ct = default) =>
        !approved || container.Kind != DockerItemKind.Container || action == ContainerAction.Remove && container.InUse
            || elevated || executable is null || !IsLocal(ct) ? null : runner.Run(executable, Arguments(container, action).Split(' '), ct);

    /// <summary>A pipe on this PC. DOCKER_HOST overrides the selected context, so both must be local.</summary>
    private bool IsLocal(CancellationToken ct)
    {
        static bool Pipe(string host) => host.StartsWith("npipe:", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(hostVariable) && !Pipe(hostVariable)) return false;
        var context = runner.Run(executable!, ["context", "inspect", "--format", "{{.Endpoints.docker.Host}}"], ct);
        return context.ExitCode == 0 && Pipe(context.Output.Trim());
    }
}
