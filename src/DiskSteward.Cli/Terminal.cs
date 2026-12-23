using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using DiskSteward.Core;

namespace DiskSteward.Cli;

/// <summary>
/// How output looks. Plain (no colour, ASCII bars) whenever output is redirected, NO_COLOR is set or the
/// console refuses escape sequences, so pipes, files and tests get stable text.
/// </summary>
public sealed class Terminal
{
    public static readonly Terminal Plain = new(color: false, width: 120, progress: false);

    private Terminal(bool color, int width, bool progress)
    {
        Color = color;
        Width = Math.Clamp(width, 60, 200);
        Progress = progress;
    }

    public bool Color { get; }
    public int Width { get; }
    public bool Progress { get; }

    public static Terminal Detect()
    {
        if (Console.IsOutputRedirected) return Plain;
        var escapes = EnableEscapes();
        var color = escapes && Environment.GetEnvironmentVariable("NO_COLOR") is not { Length: > 0 };
        int width;
        try { width = Console.WindowWidth - 1; } catch (IOException) { width = 120; }
        return new Terminal(color, width, progress: escapes && !Console.IsErrorRedirected);
    }

    // Windows Terminal handles escapes already; the classic console needs them switched on for this handle.
    private static bool EnableEscapes()
    {
        const int StdOutput = -11;
        const uint VirtualTerminal = 0x0004;
        var handle = GetStdHandle(StdOutput);
        return GetConsoleMode(handle, out var mode) && ((mode & VirtualTerminal) != 0 || SetConsoleMode(handle, mode | VirtualTerminal));
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GetStdHandle(int handle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetConsoleMode(nint handle, out uint mode);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetConsoleMode(nint handle, uint mode);

    public string Paint(string text, string code) => Color && text.Length > 0 ? $"\e[{code}m{text}\e[0m" : text;
    public string Bold(string text) => Paint(text, "1");
    public string Dim(string text) => Paint(text, "2");
    public string Heading(string text) => Paint(text, "1;36");
    public string Good(string text) => Paint(text, "32");
    public string Warn(string text) => Paint(text, "33");
    public string Bad(string text) => Paint(text, "31");

    /// <summary>A fixed-width bar. Fill colour follows how full it is when <paramref name="usage"/> is set.</summary>
    public string Bar(double fraction, int width = 20, bool usage = false)
    {
        fraction = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
        var filled = (int)Math.Round(fraction * width);
        var (full, empty) = Color ? ('█', '░') : ('#', '.');
        var fill = new string(full, filled);
        var code = !usage ? "36" : fraction >= 0.9 ? "31" : fraction >= 0.75 ? "33" : "32";
        return Paint(fill, code) + Dim(new string(empty, width - filled));
    }

    /// <summary>Visible length, ignoring escape sequences.</summary>
    public static int Visible(string text)
    {
        var length = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\e') { while (i < text.Length && text[i] != 'm') i++; continue; }
            length++;
        }
        return length;
    }

    /// <summary>
    /// Text from outside, such as a file name, without control characters: an escape sequence in one could rewrite what
    /// the terminal shows. Everything printed that this program did not write itself goes through here.
    /// </summary>
    public static string Clean(string text) =>
        string.Concat(text.ReplaceLineEndings(" ").Select(c => char.IsControl(c) ? ' ' : c));

    public static string Pad(string text, int width, bool right = false)
    {
        var gap = new string(' ', Math.Max(0, width - Visible(text)));
        return right ? gap + text : text + gap;
    }

    /// <summary>Shortens from the middle so both the drive and the file name stay visible.</summary>
    public static string Shorten(string text, int width)
    {
        if (text.Length <= width) return text;
        if (width <= 3) return text[..width];
        var keep = width - 3;
        return text[..(keep / 2)] + "..." + text[^(keep - keep / 2)..];
    }

    public static string Size(long bytes) => Size((double)bytes);

    public static string Size(double bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var unit = 0;
        while (Math.Abs(bytes) >= 1000 && unit < units.Length - 1) { bytes /= 1024; unit++; }
        return unit == 0
            ? bytes.ToString("N0", CultureInfo.CurrentCulture) + " B"
            : bytes.ToString(bytes >= 100 ? "N0" : "N1", CultureInfo.CurrentCulture) + " " + units[unit];
    }

    public IProgress<ScanProgress>? ScanProgress(TextWriter error) => Progress ? new Spinner(error) : null;

    /// <summary>Shows measured work on the same status line as the scan before it.</summary>
    /// <param name="total">For work that does not know its own total.</param>
    public static IProgress<WorkProgress>? Work(IProgress<ScanProgress>? line, string label, long total = 0) =>
        line is Spinner spinner ? new WorkLine(spinner, label, total) : null;

    internal static string Describe(string label, WorkProgress work) => work.Percent is { } percent
        ? $"{label}  {Size(work.Done)} of {Size(work.Total)}  {percent:N0}%" : $"{label}  {Size(work.Done)}";

    private sealed class WorkLine(Spinner spinner, string label, long total) : IProgress<WorkProgress>
    {
        public void Report(WorkProgress value) =>
            spinner.Draw(Describe(label, value.Total > 0 ? value : value with { Total = total }));
    }

    /// <summary>One status line on standard error, redrawn at most every 100 ms and erased by <see cref="Clear"/>.</summary>
    private sealed class Spinner(TextWriter error) : IProgress<ScanProgress>
    {
        private const string Frames = @"|/-\";
        private long _next;
        private int _frame;
        private bool _drawn;
        private readonly object _gate = new();

        public void Report(ScanProgress value) => Draw($"Scanning  {value.Files:N0} files  {Size(value.Bytes)}");

        public void Draw(string text)
        {
            var now = Environment.TickCount64;
            if (now < Interlocked.Read(ref _next)) return;
            lock (_gate)
            {
                if (now < _next) return;
                _next = now + 100;
                _frame = (_frame + 1) % Frames.Length;
                error.Write($"\r\e[2K{Frames[_frame]} {text}");
                error.Flush();
                _drawn = true;
            }
        }

        public void Clear()
        {
            lock (_gate) { if (_drawn) { error.Write("\r\e[2K"); error.Flush(); } _drawn = false; _next = long.MaxValue; }
        }
    }

    public static void EndProgress(IProgress<ScanProgress>? progress) => (progress as Spinner)?.Clear();
}

/// <summary>Turns command results into tables and summaries. JSON output is unchanged and lives in Program.</summary>
internal static class Renderer
{
    private const int MaxDepth = 3;

    /// <summary>The columns worth their room in a table. Everything else is in the JSON. Other types show all.</summary>
    private static readonly Dictionary<Type, string[]> Shown = new()
    {
        [typeof(InstalledApp)] = [nameof(InstalledApp.Name), nameof(InstalledApp.Publisher), nameof(InstalledApp.Version),
            nameof(InstalledApp.Bytes), nameof(InstalledApp.Installed)],
        [typeof(DockerItem)] = [nameof(DockerItem.Kind), nameof(DockerItem.Name), nameof(DockerItem.Bytes), nameof(DockerItem.InUse),
            nameof(DockerItem.CreatedUtc), nameof(DockerItem.LastUsedUtc)],
        [typeof(ProcessSample)] = [nameof(ProcessSample.Id), nameof(ProcessSample.Name), nameof(ProcessSample.Cpu),
            nameof(ProcessSample.Memory), nameof(ProcessSample.Io), nameof(ProcessSample.Path)],
        [typeof(ScheduledTaskInfo)] = [nameof(ScheduledTaskInfo.Enabled), nameof(ScheduledTaskInfo.AtSignIn),
            nameof(ScheduledTaskInfo.LastRun), nameof(ScheduledTaskInfo.NextRun), nameof(ScheduledTaskInfo.Path)],
        [typeof(SettingInfo)] = [nameof(SettingInfo.Key), nameof(SettingInfo.Value), nameof(SettingInfo.CanChange),
            nameof(SettingInfo.Managed), nameof(SettingInfo.Choices)],
        [typeof(WindowsSpaceItem)] = [nameof(WindowsSpaceItem.Kind), nameof(WindowsSpaceItem.Bytes),
            nameof(WindowsSpaceItem.Present), nameof(WindowsSpaceItem.NeedsAdministrator)],
    };

    /// <param name="limit">The --limit given, for the lists that are only shortened on screen.</param>
    public static void Write(object? result, TextWriter output, Terminal t, int? limit = null)
    {
        switch (result)
        {
            case FolderReport folders: Folders(folders, output, t); break;
            case ScanReport scan: Scan(scan, output, t); break;
            case IEnumerable<DriveSpace> drives: Drives(drives.ToList(), output, t); break;
            case IReadOnlyList<RunRecord> runs: History(runs, output, t, limit ?? 50); break;
            case RunRecord run: Run(run, output, t); break;
            case ChangePreview { Change: var c }:
                Planned(c.Kind == ChangeKind.Move ? "Move" : "Send to the Recycle Bin", c.Path, c.Destination, c.Kind == ChangeKind.RecycleFolder ? NativeFile.SizeOf(c.Path) : c.Expected.Length, output, t);
                break;
            case UndoPreview { Action: var a }:
                Planned("Restore", a.Kind == ChangeKind.Move ? a.Destination! : a.Path, a.Kind == ChangeKind.Move ? a.Path : null,
                    a.Expected.Length, output, t);
                break;
            case ActionRecord done:
                output.WriteLine($"{Words(done.Status.ToString())}{(done.Detail == ActionDetail.None ? "" : ": " + Words(done.Detail.ToString()))}  {Terminal.Clean(done.Path)}{(done.Note is null ? "" : "  " + Terminal.Clean(done.Note))}");
                break;
            case IReadOnlyList<RecommendationReport> reports: Recommendations(reports, output, t, limit ?? 10); break;
            case ResourceSample sample: Monitor(sample, output, t); break;
            default: Value(result, output, t, 0); break;
        }
    }

    /// <summary>Paths are never shortened here: this is what someone reads before adding --apply.</summary>
    private static void Planned(string what, string from, string? to, long bytes, TextWriter o, Terminal t)
    {
        o.WriteLine($"{t.Heading(what)}  {t.Bold(Terminal.Size(bytes))}");
        o.WriteLine("  " + Terminal.Clean(from));
        if (to is not null) o.WriteLine("  to " + Terminal.Clean(to));
        o.WriteLine(t.Warn("Preview only. Nothing changed. Add --apply to do it."));
    }

    private static void History(IReadOnlyList<RunRecord> runs, TextWriter o, Terminal t, int limit)
    {
        if (runs.Count == 0) { o.WriteLine(t.Dim("No changes recorded.")); return; }
        Table(runs.Take(limit).Select(r => (object)new
        {
            Run = r.Id,
            r.StartedUtc,
            Change = string.Join(", ", r.Actions.GroupBy(a => a.Kind).Select(g => Words(g.Key.ToString()))),
            Result = r.Completed ? string.Join(", ", r.Actions.GroupBy(a => a.Status)
                .Select(g => (r.Actions.Count > 1 ? g.Count().ToString("N0", CultureInfo.CurrentCulture) + " " : "") + Words(g.Key.ToString()))) : "Interrupted",
            CanUndo = r.Completed && r.Actions.Any(Undoable),
            Path = r.Actions.Count == 0 ? "" : r.Actions[0].Path + (r.Actions.Count > 1 ? $" (+{r.Actions.Count - 1:N0})" : ""),
        }).ToList(), o, t, 0);
        More(runs.Count, limit, "runs", o, t);
        o.WriteLine(t.Dim("Use history RUN to see its actions and undo RUN to restore a file."));
    }

    private static void Run(RunRecord run, TextWriter o, Terminal t)
    {
        o.WriteLine($"{t.Heading("Run " + run.Id.ToString()[..8])}  {Cell(run.StartedUtc, "", t).Text}" +
                    (run.Completed ? "" : "  " + t.Warn("interrupted")));
        Table(run.Actions.Select(a => (object)new
        {
            Action = a.Id, a.Kind, a.Status, Detail = (a.Detail == ActionDetail.None ? "" : Words(a.Detail.ToString())) + (a.Note is null ? "" : " " + a.Note),
            CanUndo = run.Completed && Undoable(a), a.Path,
        }).ToList(), o, t, 1);
        foreach (var a in run.Actions.Where(a => a.Destination is not null))
            o.WriteLine($"  {a.Id.ToString()[..8]} moved to {Terminal.Clean(a.Destination!)}");
    }

    private static bool Undoable(ActionRecord action) => Program.CanUndo(action) && UndoService.StillInBin(action);

    private static void Recommendations(IReadOnlyList<RecommendationReport> reports, TextWriter o, Terminal t, int limit)
    {
        if (reports.Count == 0) { o.WriteLine(t.Dim("Nothing to clean up.")); return; }
        foreach (var r in reports)
        {
            o.WriteLine($"{t.Heading(Words(r.Kind.ToString()))}  {t.Bold(Terminal.Size(r.EstimatedBytes))} in {r.FileCount:N0} files" +
                        (r.Preselected ? "" : t.Dim("  (check each one: these are your own downloads)")));
            if (r.Partial) o.WriteLine(t.Warn("! Some locations could not be read."));
            Table(r.Files.Take(limit).Cast<object>().ToList(), o, t, 1);
            More(r.FileCount, limit, "files", o, t, "  ");
            o.WriteLine();
        }
        o.WriteLine(t.Dim("Nothing was removed. Review and clean up in the desktop app."));
    }

    private static void More(int total, int limit, string what, TextWriter o, Terminal t, string indent = "")
    {
        if (total > limit) o.WriteLine(indent + t.Dim($"{total - limit:N0} more {what}. Increase --limit to show them."));
    }

    private static void Drives(IReadOnlyList<DriveSpace> drives, TextWriter o, Terminal t)
    {
        o.WriteLine(t.Heading("Drives"));
        foreach (var d in drives)
        {
            var used = d.Total - d.Free;
            var share = d.Total > 0 ? (double)used / d.Total : 0;
            o.WriteLine($"  {t.Bold(Terminal.Pad(d.Root, 5))} {t.Bar(share, 28, usage: true)} {Terminal.Pad(Percent(share), 5, true)}  " +
                        $"{Terminal.Size(used)} of {Terminal.Size(d.Total)}  {t.Dim(Terminal.Size(d.Free) + " free")}");
        }
    }

    private static void Monitor(ResourceSample s, TextWriter o, Terminal t)
    {
        o.WriteLine(t.Heading("Resources"));
        Line("CPU", s.CpuPercent, null);
        Line("Memory", s.MemoryPercent, s.MemoryUsedBytes is { } used && s.MemoryTotalBytes is { } total
            ? $"{Terminal.Size(used)} of {Terminal.Size(total)}" : null);
        Line("Disk", s.DiskPercent, null);
        Line("GPU", s.GpuPercent, null);

        void Line(string label, double? percent, string? detail) => o.WriteLine(percent is { } p
            ? $"  {Terminal.Pad(label, 7)} {t.Bar(p / 100, 28, usage: true)} {Terminal.Pad(Percent(p / 100), 5, true)}  {t.Dim(detail ?? "")}".TrimEnd()
            : $"  {Terminal.Pad(label, 7)} {t.Dim("no reading")}");
    }

    private static void Folders(FolderReport r, TextWriter o, Terminal t)
    {
        o.WriteLine($"{t.Heading(Terminal.Clean(r.Root.Path))}  {t.Bold(Terminal.Size(r.Root.Bytes))}");
        var nameWidth = t.Width - 2 - 10 - 1 - 20 - 1 - 5 - 2;
        foreach (var f in r.Folders)
        {
            var share = r.Root.Bytes > 0 ? (double)f.Bytes / r.Root.Bytes : 0;
            var indent = new string(' ', (f.Depth - 1) * 2);
            o.WriteLine($"  {Terminal.Pad(Terminal.Size(f.Bytes), 10, true)} {t.Bar(share)} {Terminal.Pad(Percent(share), 5, true)}  " +
                        $"{indent}{Terminal.Shorten(Terminal.Clean(f.Name), Math.Max(12, nameWidth - indent.Length))}");
        }
        if (r.Partial) o.WriteLine(t.Warn("! Scan is partial. Some locations could not be read."));
        if (r.SkippedCount > 0) o.WriteLine(t.Dim($"Skipped locations: {r.SkippedCount}. Use scan for details."));
        if (r.Limited) o.WriteLine(t.Dim($"Only the {r.Folders.Count:N0} largest folders are shown. Increase --limit to show more."));
    }

    private static void Scan(ScanReport r, TextWriter o, Terminal t)
    {
        o.WriteLine($"{t.Heading(Terminal.Clean(r.Root))}  {t.Bold(Terminal.Size(r.Bytes))} in {r.FileCount:N0} files" +
                    (r.CloudLocalBytes > 0 ? t.Dim($"  ({Terminal.Size(r.CloudLocalBytes)} cloud files kept on this PC)") : ""));
        if (r.Partial) o.WriteLine(t.Warn("! Scan is partial. Some locations could not be read."));

        if (r.Categories.Count > 0)
        {
            o.WriteLine();
            o.WriteLine(t.Heading("Categories"));
            var width = r.Categories.Max(c => Words(c.Category.ToString()).Length);
            foreach (var c in r.Categories.OrderByDescending(c => c.Bytes))
            {
                var share = r.Bytes > 0 ? (double)c.Bytes / r.Bytes : 0;
                o.WriteLine($"  {Terminal.Pad(Words(c.Category.ToString()), width)}  {t.Bar(share)} {Terminal.Pad(Percent(share), 5, true)}  " +
                            $"{Terminal.Pad(Terminal.Size(c.Bytes), 9, true)}  {t.Dim($"{c.Files:N0} files")}");
            }
        }

        var items = ((IEnumerable)r.Items).Cast<object>().ToList();
        o.WriteLine();
        if (items.FirstOrDefault() is DuplicateGroup)
        {
            o.WriteLine(t.Heading("Duplicate groups"));
            foreach (DuplicateGroup g in items)
            {
                var copies = g.Copies.Sum(c => c.Paths.Count);
                o.WriteLine($"  {t.Bold(Terminal.Size(g.ReclaimableBytes))} reclaimable  {t.Dim($"{copies} copies of {Terminal.Size(g.Length)}")}");
                foreach (var path in g.Copies.SelectMany(c => c.Paths))
                    o.WriteLine($"    {Terminal.Shorten(Terminal.Clean(path), t.Width - 4)}");
            }
        }
        else
        {
            o.WriteLine(t.Heading("Items"));
            Table(items, o, t, 1);
        }

        if (r.SkippedCount > 0)
        {
            o.WriteLine();
            o.WriteLine(t.Warn($"Skipped {r.SkippedCount:N0} locations"));
            Table(r.Skipped.Cast<object>().ToList(), o, t, 1);
        }
    }

    /// <summary>Lists become tables; objects become label/value lines with their lists as sections.</summary>
    private static void Value(object? value, TextWriter o, Terminal t, int depth)
    {
        if (value is null) { o.WriteLine(t.Dim("Nothing to show.")); return; }
        if (value is not string && value is IEnumerable list)
        {
            Table(list.Cast<object>().ToList(), o, t, depth);
            return;
        }
        if (IsScalar(value.GetType())) { o.WriteLine(Cell(value, "", t).Text); return; }

        var indent = new string(' ', depth * 2);
        var properties = Properties(value.GetType());
        var labelWidth = properties.Where(p => IsScalar(p.PropertyType)).Select(p => Header(p.Name).Length).DefaultIfEmpty(0).Max();
        foreach (var p in properties.Where(p => IsScalar(p.PropertyType)))
            o.WriteLine($"{indent}{t.Dim(Terminal.Pad(Header(p.Name), labelWidth))}  {Cell(p.GetValue(value), p.Name, t).Text}");
        var first = labelWidth == 0;
        foreach (var p in properties.Where(p => !IsScalar(p.PropertyType)))
        {
            var child = p.GetValue(value);
            if (child is null) continue;
            if (depth > 0 && child is IEnumerable items && !items.Cast<object>().Any()) continue;
            if (!first) o.WriteLine();
            first = false;
            o.WriteLine(indent + t.Heading(Words(p.Name)));
            if (depth + 1 < MaxDepth) Value(child, o, t, depth + 1);
        }
    }

    private static void Table(IReadOnlyList<object> rows, TextWriter o, Terminal t, int depth)
    {
        var indent = new string(' ', depth * 2);
        if (rows.Count == 0) { o.WriteLine(indent + t.Dim("None.")); return; }
        if (IsScalar(rows[0].GetType()))
        {
            foreach (var row in rows) o.WriteLine(indent + Cell(row, "", t).Text);
            return;
        }

        var all = Properties(rows[0].GetType());
        var names = all.Select(p => p.Name).ToHashSet();
        // ScannedFile carries Directory, Name and their combined Path; the path alone says it.
        var shown = Shown.GetValueOrDefault(rows[0].GetType());
        var columns = shown is not null ? shown.Select(name => all.Single(p => p.Name == name)).ToList() : all.Where(p => !(names.Contains("Path") && p.Name is "Directory" || names.Contains("Directory") && p.Name == "Name"))
            .OrderBy(p => p.Name is "Path" or "Command" ? 1 : 0).ToList();
        var cells = rows.Select(row => columns.Select(c => Cell(c.GetValue(row), c.Name, t)).ToArray()).ToList();
        var headers = columns.Select(c => Header(c.Name)).ToArray();
        var widths = headers.Select((h, i) => Math.Max(h.Length, cells.Max(r => Terminal.Visible(r[i].Text)))).ToArray();

        // Any row decides, not the first: a missing value there says nothing about the column.
        var right = Enumerable.Range(0, widths.Length).Select(i => cells.Any(r => r[i].Right)).ToArray();

        // Too wide: give the widest text column what is left, shortening from the middle.
        var room = t.Width - indent.Length - 2 * (widths.Length - 1);
        // One column at a time, so two long columns end up sharing the room.
        var flexible = Enumerable.Range(0, widths.Length).Where(i => cells.Any(r => !r[i].Fixed)).ToList();
        while (widths.Sum() > room && flexible.Count > 0)
        {
            var widest = flexible.MaxBy(i => widths[i]);
            if (widths[widest] <= 12) break;
            widths[widest]--;
        }

        o.WriteLine(indent + string.Join("  ", headers.Select((h, i) => Terminal.Pad(t.Bold(h), widths[i], right[i]))).TrimEnd());
        foreach (var row in cells)
            o.WriteLine((indent + string.Join("  ", row.Select((c, i) =>
                Terminal.Pad(c.Fixed ? c.Text : Terminal.Shorten(c.Text, widths[i]), widths[i], right[i])))).TrimEnd());
    }

    private readonly record struct Rendered(string Text, bool Right = false, bool Fixed = false);

    private static Rendered Cell(object? value, string name, Terminal t)
    {
        switch (value)
        {
            case null: return new(t.Dim("-"), Fixed: true);
            case bool b: return new(b ? t.Good("yes") : t.Dim("no"), Fixed: true);
            case double share when name == "Share": return new($"{t.Bar(share, 12)} {Terminal.Pad(Percent(share), 4, true)}", Fixed: true);
            case double p when name.EndsWith("Percent", StringComparison.Ordinal):
                return new($"{t.Bar(p / 100, 12, usage: true)} {Terminal.Pad(Percent(p / 100), 4, true)}", Fixed: true);
            case long or int or double when IsBytes(name): return new(Terminal.Size(Convert.ToDouble(value, CultureInfo.InvariantCulture)), true, true);
            case int when name == "Id": return new(value.ToString()!, true, true); // Typed back into other tools, so no separators.
            case int or long: return new(((IFormattable)value).ToString("N0", CultureInfo.CurrentCulture), true, true);
            case double d: return new(d.ToString("N1", CultureInfo.CurrentCulture), true, true);
            case DateTime time: return new(time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), Fixed: true);
            case TimeSpan span: return new(span.ToString(span.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture), true, true);
            case Enum e: return new(Words(e.ToString()));
            case Guid id: return new(id.ToString()[..8], Fixed: true); // Commands accept the start of an ID.
            case IEnumerable<SettingChoice> choices: return new(Terminal.Clean(string.Join(", ", choices.Select(c => Guid.TryParse(c.Value, out _) ? c.Name : c.Value))));
            case string s: return new(Terminal.Clean(s));
            case IEnumerable items: return new(t.Dim($"{items.Cast<object>().Count():N0} items"), true, true);
            default: return new(t.Dim("..."), Fixed: true);
        }
    }

    private static string Header(string name) =>
        name is "Bytes" or "Length" ? "Size" : name.Length > 5 && name.EndsWith("Bytes", StringComparison.Ordinal) ? Words(name[..^5]) : Words(name);

    private static bool IsBytes(string name) =>
        name.EndsWith("Bytes", StringComparison.Ordinal) || name is "Length" or "Total" or "Free" or "Memory";

    private static bool IsScalar(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) ||
               type == typeof(DateTime) || type == typeof(TimeSpan) || type == typeof(Guid);
    }

    private static PropertyInfo[] Properties(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0).ToArray();

    private static string Percent(double fraction) => (fraction * 100).ToString("0", CultureInfo.CurrentCulture) + "%";

    /// <summary>"LastWriteUtc" reads as "Last write".</summary>
    private static string Words(string name)
    {
        // Times are shown in local time, so the Utc suffix would mislead.
        if (name.Length > 3 && name.EndsWith("Utc", StringComparison.Ordinal)) name = name[..^3];
        var text = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (i > 0 && char.IsUpper(c) && (char.IsLower(name[i - 1]) || i + 1 < name.Length && char.IsLower(name[i + 1])))
                text.Append(' ').Append(char.ToLowerInvariant(c));
            else text.Append(i == 0 ? char.ToUpperInvariant(c) : c);
        }
        return text.ToString();
    }
}
