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
                foreach (var child in Directory.GetFileSystemEntries(path)) Tree(child);
            Directory.Delete(path); // On a link this removes the link only.
        }
    }
}
