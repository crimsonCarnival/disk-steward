using System.Text;

namespace WinOptimizer.Core;

/// <summary>
/// Read-only WMI queries through Windows PowerShell. Enumerating the scripting objects from .NET
/// fails with "Unspecified error" for some providers, and System.Management is a separate package.
/// </summary>
internal static class Wmi
{
    /// <summary>One line per object, the requested properties separated by tabs. Null when the query fails.</summary>
    public static IReadOnlyList<string[]>? Query(string scope, string className, params string[] properties)
    {
        // Every argument comes from this assembly; nothing here is user input.
        // The module is loaded from the Windows folder: the default search order starts in the user's
        // documents, where anything planted would run with this app's administrator rights.
        var script = "$ErrorActionPreference='Stop';[Console]::OutputEncoding=[Text.Encoding]::UTF8;"
            + @"Import-Module ""$PSHOME\Modules\CimCmdlets\CimCmdlets.psd1"";"
            + $"CimCmdlets\\Get-CimInstance -Namespace '{scope}' -ClassName {className} | ForEach-Object {{ "
            + string.Join(" + [char]9 + ", properties.Select(p => $"[string]$_.{p}")) + " }";
        var shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        try
        {
            var result = new ProcessToolRunner().Run(shell,
                ["-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script))],
                CancellationToken.None);
            return result.ExitCode != 0 ? null : result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.TrimEnd('\r').Split('\t')).Where(fields => fields.Length == properties.Length).ToList();
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            return null;
        }
    }
}
