using System.Text;
using System.Text.Json;

namespace DiskSteward.Core;

/// <summary>
/// One append-only file per run, one JSON object per line. Intent for every action is flushed
/// before the first change; later lines replace earlier ones for the same action.
/// </summary>
public sealed class HistoryStore(string directory)
{
    private sealed record Line(Guid? RunId = null, DateTime? StartedUtc = null,
        ActionRecord? Action = null, bool Completed = false);

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "stewardex", "history");

    // Setting values as this process recorded them. History is a file any program of this user can edit, so an
    // elevated undo writes a value back only if it is exactly what this process saw (see WroteHere).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (string Path, string? Old, string? New)> _settings = new();

    public void Create(RunRecord run)
    {
        foreach (var a in run.Actions.Where(a => a.Kind == ChangeKind.Setting)) _settings[a.Id] = (a.Path, a.OldValue, a.NewValue);
        Directory.CreateDirectory(directory);
        Write(run.Id, FileMode.CreateNew,
            [new Line(run.Id, run.StartedUtc), .. run.Actions.Select(a => new Line(Action: a))]);
    }

    /// <summary>
    /// True when a setting action is unchanged since this process created it. Only <see cref="Create"/> counts:
    /// <see cref="Update"/> writes back records read from disk, which would otherwise launder an edited one.
    /// </summary>
    public bool WroteHere(ActionRecord action) => action.Kind != ChangeKind.Setting
        || _settings.TryGetValue(action.Id, out var seen) && seen == (action.Path, action.OldValue, action.NewValue);

    public void Update(Guid runId, ActionRecord action) => Write(runId, FileMode.Append, [new Line(Action: action)]);

    public void Complete(RunRecord run)
    {
        run.Completed = true;
        Write(run.Id, FileMode.Append, [new Line(Completed: true)]);
    }

    public IReadOnlyList<RunRecord> Load()
    {
        if (!Directory.Exists(directory)) return [];
        return Directory.GetFiles(directory, "*.jsonl")
            .Select(Read)
            .OfType<RunRecord>()
            .OrderByDescending(r => r.StartedUtc)
            .ToList();
    }

    /// <summary>Removes the records only. Files, including recycled ones, stay where they are.</summary>
    public void Clear()
    {
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.GetFiles(directory, "*.jsonl")) File.Delete(file);
    }

    /// <summary>Settles runs that never finished by looking at the disk. Nothing is re-executed.</summary>
    /// <param name="startedBefore">When the app opened, if work can already run: a later run is not interrupted but under way.</param>
    public IReadOnlyList<RunRecord> ReconcileInterrupted(DateTime? startedBefore = null)
    {
        var interrupted = Load().Where(r => !r.Completed && (startedBefore is null || r.StartedUtc < startedBefore)).ToList();
        foreach (var run in interrupted)
        {
            foreach (var action in run.Actions.Where(a => a.Status == ActionStatus.Pending))
            {
                if (action.Kind is ChangeKind.Setting or ChangeKind.Maintenance)
                {
                    action.Status = ActionStatus.RecoveryNeeded; // Undo compares with the current value.
                    Update(run.Id, action);
                    continue;
                }
                var current = NativeFile.TryGetSnapshot(action.Path);
                // A folder can lose deep contents without the folder itself changing, so only "gone" is certain.
                action.Status = action.Kind == ChangeKind.DeleteFolder
                    ? Directory.Exists(action.Path) ? ActionStatus.RecoveryNeeded : ActionStatus.Succeeded
                    : action.Kind == ChangeKind.Move ? SettleMove(action, current) : current switch
                {
                    not null when current.SameContentAs(action.Expected) => ActionStatus.Canceled,
                    null when action.Kind == ChangeKind.PermanentDelete && !File.Exists(action.Path) => ActionStatus.Succeeded,
                    _ => ActionStatus.RecoveryNeeded,
                };
                Update(run.Id, action);
            }
            Complete(run);
        }
        return interrupted;
    }

    private static ActionStatus SettleMove(ActionRecord action, FileSnapshot? source)
    {
        var destination = NativeFile.TryGetSnapshot(action.Destination!);
        var untouched = source?.SameContentAs(action.Expected) == true;
        if (untouched && destination is null) return ActionStatus.Canceled;
        if (source is null && !File.Exists(action.Path) && destination?.Length == action.Expected.Length)
        {
            action.Moved = destination;
            return ActionStatus.Succeeded;
        }
        if (untouched) action.Detail = ActionDetail.SourceNotRemoved; // Both copies exist.
        return ActionStatus.RecoveryNeeded;
    }

    private void Write(Guid runId, FileMode mode, IEnumerable<Line> lines)
    {
        var text = new StringBuilder();
        foreach (var line in lines) text.Append(JsonSerializer.Serialize(line)).Append('\n');

        using var stream = new FileStream(Path.Combine(directory, $"{runId:N}.jsonl"), mode, FileAccess.Write);
        stream.Write(Encoding.UTF8.GetBytes(text.ToString()));
        stream.Flush(flushToDisk: true);
    }

    private static RunRecord? Read(string file)
    {
        RunRecord? run = null;
        var order = new List<Guid>();
        var actions = new Dictionary<Guid, ActionRecord>();

        // Others may write or clear history meanwhile: a cleanup must never fail because its record is being read.
        FileStream stream;
        try { stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (FileNotFoundException) { return null; }
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } text)
        {
            Line? line;
            try
            {
                line = JsonSerializer.Deserialize<Line>(text);
            }
            catch (JsonException)
            {
                continue; // A crash can leave a torn line. The earlier state for that action stands.
            }
            if (line is null) continue;

            if (line.RunId is { } id) run = new RunRecord { Id = id, StartedUtc = line.StartedUtc ?? default };
            if (line.Action is { Expected: not null } action)
            {
                if (!actions.ContainsKey(action.Id)) order.Add(action.Id);
                actions[action.Id] = action;
            }
            if (line.Completed && run is not null) run.Completed = true;
        }

        if (run is not null) run.Actions = order.Select(id => actions[id]).ToList();
        return run;
    }
}
