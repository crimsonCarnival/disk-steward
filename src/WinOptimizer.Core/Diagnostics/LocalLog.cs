using System.Text;

namespace WinOptimizer.Core;

/// <summary>
/// A small local record of unexpected errors (QR-08). It holds error types, messages and stack traces, never
/// file contents. Two files of at most <see cref="MaxBytes"/> each are kept; the older one is replaced.
/// A marker file says the app is running, so the next start can tell that it did not close normally.
/// </summary>
public sealed class LocalLog(string directory, long maxBytes = 512 * 1024)
{
    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "stewardex", "logs");

    private static readonly object Gate = new();

    public long MaxBytes => maxBytes;
    public string CurrentFile => Path.Combine(directory, "stewardex.log");
    private string OlderFile => Path.Combine(directory, "stewardex.1.log");
    private string RunningMarker => Path.Combine(directory, "running");

    public void Error(string where, Exception error) => Write($"ERROR {where}: {error}");

    public void Info(string message) => Write("INFO " + message);

    /// <summary>True when the previous run never called <see cref="Stopped"/>: it crashed or was killed.</summary>
    public bool Started()
    {
        lock (Gate)
        {
            var crashed = File.Exists(RunningMarker);
            Directory.CreateDirectory(directory);
            File.WriteAllText(RunningMarker, Environment.ProcessId.ToString());
            return crashed;
        }
    }

    public void Stopped()
    {
        lock (Gate)
        {
            try { File.Delete(RunningMarker); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Part of clearing history (QR-05): the log can name paths the user worked on.</summary>
    public void Clear()
    {
        lock (Gate)
        {
            foreach (var file in new[] { CurrentFile, OlderFile })
            {
                try { File.Delete(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public bool HasEntries => File.Exists(CurrentFile) || File.Exists(OlderFile);

    private void Write(string text)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(directory);
                var line = $"{DateTime.UtcNow:O} {text}{Environment.NewLine}";
                if (File.Exists(CurrentFile) && new FileInfo(CurrentFile).Length + Encoding.UTF8.GetByteCount(line) > maxBytes)
                    File.Move(CurrentFile, OlderFile, overwrite: true);
                // A single entry larger than the limit is cut, so the file never grows past it.
                if (Encoding.UTF8.GetByteCount(line) > maxBytes) line = line[..(int)(maxBytes / 4)] + Environment.NewLine;
                File.AppendAllText(CurrentFile, line);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Logging must never be the reason the app fails.
            }
        }
    }
}
