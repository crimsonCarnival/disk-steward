using System.Runtime.InteropServices;

namespace DiskSteward.Core;

/// <summary>AtSignIn: a trigger starts it when someone signs in or the PC starts (SYS-01).</summary>
public sealed record ScheduledTaskInfo(string Path, string Name, bool Enabled, DateTime? LastRun, DateTime? NextRun,
    string Actions, string Author, bool AtSignIn = false);

/// <summary>Through the documented Task Scheduler COM API. Tasks under \Microsoft\ are Windows' own and left alone.</summary>
public static class ScheduledTasks
{
    public static bool IsListed(string path) =>
        path.StartsWith('\\') && !path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<ScheduledTaskInfo> List()
    {
        var tasks = new List<ScheduledTaskInfo>();
        var folders = new Stack<dynamic>();
        folders.Push(Connect().GetFolder("\\"));

        while (folders.Count > 0)
        {
            var folder = folders.Pop();
            try
            {
                foreach (var task in folder.GetTasks(1 /* include hidden */))
                {
                    string path = task.Path;
                    if (IsListed(path)) tasks.Add(Read(task, path));
                }
                foreach (var child in folder.GetFolders(0))
                {
                    string path = child.Path;
                    if (!path.Equals(@"\Microsoft", StringComparison.OrdinalIgnoreCase)) folders.Push(child);
                }
            }
            catch (Exception e) when (e is COMException or UnauthorizedAccessException) { }
        }
        return tasks;
    }

    /// <summary><see cref="ActionDetail.None"/> when it was changed, else why not.</summary>
    public static ActionDetail SetEnabled(string path, bool enabled)
    {
        if (!IsListed(path)) return ActionDetail.Protected;
        try
        {
            Connect().GetFolder("\\").GetTask(path.TrimStart('\\')).Enabled = enabled;
            return ActionDetail.None;
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or FileNotFoundException)
        {
            return Failures.Of(e);
        }
    }

    private static dynamic Connect()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        service.Connect();
        return service;
    }

    private static ScheduledTaskInfo Read(dynamic task, string path)
    {
        var actions = new List<string>();
        var author = "";
        var atSignIn = false;
        try
        {
            var definition = task.Definition;
            author = (string?)definition.RegistrationInfo.Author ?? "";
            foreach (var action in definition.Actions)
                if ((int)action.Type == 0 /* run a program */)
                    actions.Add($"{(string?)action.Path} {(string?)action.Arguments}".Trim());
            foreach (var trigger in definition.Triggers)
                if ((int)trigger.Type is 8 or 9 /* TASK_TRIGGER_BOOT, TASK_TRIGGER_LOGON */) atSignIn = true;
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException) { }

        // A task that never ran reports a date in 1899.
        static DateTime? Date(DateTime value) => value.Year < 2000 ? null : value;
        return new ScheduledTaskInfo(path, (string)task.Name, (bool)task.Enabled,
            Date((DateTime)task.LastRunTime), Date((DateTime)task.NextRunTime), string.Join("; ", actions), author, atSignIn);
    }
}
