using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiskSteward.App;

/// <summary>
/// The icon Windows shows for a file, folder, drive or program. Programs have their own icon; other files get the one of
/// their type, which needs no access to the file. Icons load off the UI thread and are kept, so long lists stay quick.
/// </summary>
public sealed class ShellIcon : Image
{
    public static readonly DependencyProperty FileProperty = DependencyProperty.Register(
        nameof(File), typeof(string), typeof(ShellIcon), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty IsFolderProperty = DependencyProperty.Register(
        nameof(IsFolder), typeof(bool), typeof(ShellIcon), new PropertyMetadata(false, Changed));
    public static readonly DependencyProperty PictureProperty = DependencyProperty.Register(
        nameof(Picture), typeof(string), typeof(ShellIcon), new PropertyMetadata(null, Changed));

    private string _key = "";

    /// <summary>A path, or an icon as the registry records it: "C:\app\app.exe,2". Empty shows nothing.</summary>
    public string? File { get => (string?)GetValue(FileProperty); set => SetValue(FileProperty, value); }
    public bool IsFolder { get => (bool)GetValue(IsFolderProperty); set => SetValue(IsFolderProperty, value); }
    /// <summary>An image file or resource to show as it is, in place of an icon.</summary>
    public string? Picture { get => (string?)GetValue(PictureProperty); set => SetValue(PictureProperty, value); }

    private static async void Changed(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        var icon = (ShellIcon)element;
        var key = Icons.Key(icon.File, icon.IsFolder, icon.Picture);
        if (key == icon._key) return;
        icon._key = key;
        icon.Visibility = key.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var loading = Icons.Load(key);
        if (!loading.IsCompleted) icon.Source = null; // A recycled row must not keep the icon of the row before it.
        var source = await loading;
        if (icon._key == key) icon.Source = source;
    }
}

internal static class Icons
{
    private const int Pixels = 48;
    private const string PictureKey = "picture:", TypeKey = "type:", FolderKey = "folder", ProgramKey = "own:";
    private static readonly string[] WithOwnIcon = [".exe", ".ico", ".dll", ".scr"];
    private static readonly Task<ImageSource?> None = Task.FromResult<ImageSource?>(null);

    private static readonly ConcurrentDictionary<string, Task<ImageSource?>> Loaded = new(StringComparer.OrdinalIgnoreCase);
    private static readonly BlockingCollection<Action> Waiting = [];

    static Icons()
    {
        // One thread: the shell wants a single-threaded apartment, and one disk reader is enough for icons.
        var thread = new Thread(() => { foreach (var load in Waiting.GetConsumingEnumerable()) load(); })
        {
            IsBackground = true, Name = "Icons", Priority = ThreadPriority.BelowNormal,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>Names the icon to load. Files that look the same share one. Empty for none.</summary>
    internal static string Key(string? file, bool isFolder, string? picture)
    {
        if (!string.IsNullOrEmpty(picture)) return PictureKey + picture;
        if (string.IsNullOrEmpty(file)) return isFolder ? FolderKey : "";
        file = Environment.ExpandEnvironmentVariables(file).Replace(@"\\?\", "").Trim('"', ' ');
        if (file.Length == 3 && file.EndsWith(@":\", StringComparison.Ordinal)) return ProgramKey + file;
        if (isFolder) return FolderKey;
        var (path, _) = Split(file);
        var type = Path.GetExtension(path);
        // Only local files are opened: a network one could take long, and would tell its server who is looking.
        // Shortcuts are left out for the same reason: their icon may be on a server.
        return Path.IsPathFullyQualified(path) && path[1] == ':' && WithOwnIcon.Contains(type, StringComparer.OrdinalIgnoreCase)
            && new DriveInfo(path[..1]).DriveType != DriveType.Network
            ? ProgramKey + file : TypeKey + type;
    }

    internal static Task<ImageSource?> Load(string key) => key.Length == 0 ? None : Loaded.GetOrAdd(key, static key =>
    {
        var done = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Waiting.Add(() =>
        {
            try { done.SetResult(Read(key)); }
            // A damaged icon or image is not worth more than a missing picture.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException
                or COMException or InvalidOperationException or OverflowException) { done.SetResult(null); }
        });
        return done.Task;
    });

    /// <summary>"app.exe,2" as path and icon number.</summary>
    internal static (string Path, int Index) Split(string icon)
    {
        var comma = icon.LastIndexOf(',');
        return comma > 0 && int.TryParse(icon[(comma + 1)..], NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out var index)
            ? (icon[..comma].Trim('"', ' '), index) : (icon, 0);
    }

    private static ImageSource? Read(string key)
    {
        if (key.StartsWith(PictureKey, StringComparison.Ordinal))
        {
            var picture = new BitmapImage();
            picture.BeginInit();
            picture.CacheOption = BitmapCacheOption.OnLoad;
            picture.DecodePixelWidth = Pixels;
            picture.UriSource = new Uri(key[PictureKey.Length..]);
            picture.EndInit();
            picture.Freeze();
            return picture;
        }
        if (key.StartsWith(ProgramKey, StringComparison.Ordinal))
        {
            var (path, index) = Split(key[ProgramKey.Length..]);
            if (path.Length == 3) return Shell(path, 0, byType: false);
            // A file that is only in the cloud would be downloaded for its icon.
            const FileAttributes elsewhere = FileAttributes.Offline | (FileAttributes)0x400000; // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS
            if (File.Exists(path) && (File.GetAttributes(path) & elsewhere) == 0)
            {
                var icons = new IntPtr[1];
                if (PrivateExtractIcons(path, index, Pixels, Pixels, icons, null, 1, 0) is > 0 and < uint.MaxValue && icons[0] != IntPtr.Zero)
                    return Take(icons[0]);
                return Shell(path, 0, byType: false);
            }
            return Shell("x" + Path.GetExtension(path), FileAttributes.Normal, byType: true);
        }
        return key == FolderKey ? Shell("x", FileAttributes.Directory, byType: true)
            : Shell("x" + key[TypeKey.Length..], FileAttributes.Normal, byType: true);
    }

    private static ImageSource? Shell(string path, FileAttributes attributes, bool byType)
    {
        const uint icon = 0x100, useAttributes = 0x10;
        var info = new FileInfoResult();
        return SHGetFileInfo(path, (uint)attributes, ref info, (uint)Marshal.SizeOf<FileInfoResult>(), icon | (byType ? useAttributes : 0)) == IntPtr.Zero
            || info.Icon == IntPtr.Zero ? null : Take(info.Icon);
    }

    private static BitmapSource Take(IntPtr icon)
    {
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            DestroyIcon(icon);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoResult
    {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref FileInfoResult info, uint size, uint flags);

    [DllImport("user32.dll", EntryPoint = "PrivateExtractIconsW", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int width, int height, IntPtr[] icons, int[]? ids, uint count, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}
