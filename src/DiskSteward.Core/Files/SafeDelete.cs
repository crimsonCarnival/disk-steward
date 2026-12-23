namespace DiskSteward.Core;

public static class SafeDelete
{
    /// <summary>Deletes a file or folder without ever following a junction or symlink inside it.</summary>
    /// <param name="deleted">Told the size of every file once it is gone.</param>
    /// <param name="ct">Stops before the next file. What is already deleted stays deleted.</param>
    public static void Tree(string path, Action<long>? deleted = null, CancellationToken ct = default) =>
        Remove(NativeFile.LongPath(Path.GetFullPath(path)), deleted, ct);

    private static void Remove(string path, Action<long>? deleted, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var attributes = File.GetAttributes(path);
        var isFolder = attributes.HasFlag(FileAttributes.Directory);
        if (isFolder && !attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            // Pinned while it is listed and emptied, so it cannot be renamed or replaced in between: the app may be
            // elevated and the folder writable by the user's other programs. They can still empty it and make it a
            // link in place, so DeleteExact checks where each item really is.
            using var pinned = NativeFile.PinFolder(path)
                ?? throw new IOException($"The folder became a link before it was emptied: {path}");
            foreach (var child in Directory.GetFileSystemEntries(path)) Remove(child, deleted, ct);
        }
        var size = NativeFile.DeleteExact(path); // On a link this removes the link only.
        if (!isFolder) deleted?.Invoke(size);
    }
}
