namespace DiskSteward.Core;

public enum FileCategory { Images, Video, Audio, Documents, Archives, Applications, Other }

public sealed record CategoryTotal(FileCategory Category, int Files, long Bytes);

public static class Categorizer
{
    private static readonly Dictionary<string, FileCategory> ByExtension = Build(
        (FileCategory.Images, "jpg jpeg png gif bmp tif tiff heic webp raw cr2 nef psd svg"),
        (FileCategory.Video, "mp4 mkv avi mov wmv webm m4v flv mpg mpeg"),
        (FileCategory.Audio, "mp3 wav flac aac ogg m4a wma"),
        (FileCategory.Documents, "pdf doc docx xls xlsx ppt pptx txt md csv odt rtf epub"),
        (FileCategory.Archives, "zip 7z rar tar gz bz2 xz iso cab"),
        (FileCategory.Applications, "exe msi msix dll sys appx"));

    public static FileCategory Of(string path) =>
        ByExtension.GetValueOrDefault(Path.GetExtension(path).TrimStart('.'), FileCategory.Other);

    public static IReadOnlyList<CategoryTotal> Breakdown(IEnumerable<ScannedFile> files) =>
        // Adds up as it goes: grouping would hold every file of the drive at once.
        files.AggregateBy(f => Of(f.Name), (Files: 0, Bytes: 0L), (sum, f) => (sum.Files + 1, sum.Bytes + f.Length))
            .Select(g => new CategoryTotal(g.Key, g.Value.Files, g.Value.Bytes))
            .OrderByDescending(t => t.Bytes)
            .ToList();

    private static Dictionary<string, FileCategory> Build(params (FileCategory Category, string Extensions)[] rows) =>
        rows.SelectMany(r => r.Extensions.Split(' ').Select(e => (e, r.Category)))
            .ToDictionary(x => x.e, x => x.Category, StringComparer.OrdinalIgnoreCase);
}
