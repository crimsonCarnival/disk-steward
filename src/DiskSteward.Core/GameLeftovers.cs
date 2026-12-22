using Microsoft.Win32;

namespace DiskSteward.Core;

/// <param name="Files">Files inside, at any depth. Links are not followed.</param>
public sealed record FolderStats(long Bytes, int Files, DateTime? NewestUtc)
{
    public static FolderStats Of(string folder, CancellationToken ct = default)
    {
        var (bytes, files, newest) = (0L, 0, (DateTime?)null);
        try
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions
                     {
                         RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
                     }))
            {
                ct.ThrowIfCancellationRequested();
                bytes += file.Length;
                files++;
                if (newest is null || file.LastWriteTimeUtc > newest) newest = file.LastWriteTimeUtc;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new(bytes, files, newest);
    }
}