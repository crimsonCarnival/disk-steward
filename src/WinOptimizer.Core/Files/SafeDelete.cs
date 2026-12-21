namespace WinOptimizer.Core;

public static class SafeDelete
{
    /// <summary>Deletes a file or folder without ever following a junction or symlink inside it.</summary>
    public static void Tree(string path)
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);

        if (!attributes.HasFlag(FileAttributes.Directory)) File.Delete(path);
        else
        {
            if (!attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                // Pinned while it is listed and emptied, so it cannot be swapped for a junction in between:
                // the app may be elevated and the folder writable by the user's other programs.
                using var pinned = NativeFile.PinFolder(path)
                    ?? throw new IOException($"The folder became a link before it was emptied: {path}");
                foreach (var child in Directory.GetFileSystemEntries(path)) Tree(child);
            }
            Directory.Delete(path); // On a link this removes the link only.
        }
    }
}
