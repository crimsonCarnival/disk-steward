using System.ComponentModel;
using System.Runtime.CompilerServices;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Notify(name);
    }

    protected void Notify(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One part of a drive map bar, and the card for the same area.</summary>
public sealed record AreaPart(DriveArea Area, string Name, string Size, double Share, string Hint)
{
    public string Tip => $"{Name}, {Size}";
}

public sealed record DriveRow(string Root, string Name, string Free, string Detail, bool IsNearlyFull,
    IReadOnlyList<AreaPart> Parts, IReadOnlyList<AreaPart> Cards, string Note, string ScanText);

public sealed class FolderRow(FolderNode node, long parentBytes, bool expanded = false)
{
    private List<FolderRow>? _children;

    public bool IsExpanded { get; set; } = expanded;
    public string Name => node.Name;
    public string Path => node.Path;
    public string Size => Loc.Size(node.Bytes);
    public double PercentOfParent => parentBytes == 0 ? 0 : 100.0 * node.Bytes / parentBytes;

    // Built only for folders the tree actually shows.
    public IReadOnlyList<FolderRow> Children => _children ??=
        node.Children.OrderByDescending(c => c.Bytes).Select(c => new FolderRow(c, node.Bytes)).ToList();
}

public sealed record CategoryRow(FileCategory Category, string Name, string Files, string Size, double Share);

public sealed record SkippedRow(string Path, string Reason);

public sealed class FileRow(string path, long bytes, DateTime? modifiedUtc) : Observable
{
    private bool _isSelected;

    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public long Bytes { get; } = bytes;
    public string Size => Loc.Size(Bytes);
    public string Modified => modifiedUtc?.ToLocalTime().ToString("d", Loc.Instance.Culture) ?? "";
    public int Group { get; init; }
    public DuplicateCopy? Copy { get; init; }
    public string GroupLabel => Group == 0 ? "" : Loc.F("storage.duplicates.group", Group);
    /// <summary>What the file takes on disk, when compression or sparseness makes that differ from its size (STO-16).</summary>
    public long? OnDiskBytes { get; init; }

    public string Note => Copy is { Paths.Count: > 1 } ? Loc.T("storage.duplicates.hardlink")
        : OnDiskBytes is { } disk && Math.Abs(disk - Bytes) > Bytes / 100 ? Loc.F("storage.onDisk", Loc.Size(disk))
        : "";
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    public void Refresh() => Notify(string.Empty);
}

public sealed class RecommendationRow(Recommendation recommendation) : Observable
{
    private bool _isSelected = recommendation.Preselected;

    public Recommendation Recommendation => recommendation;
    public string Name => Loc.T($"rec.{recommendation.Kind}.name");
    public string Reason => Loc.T($"rec.{recommendation.Kind}.reason");
    public string Glyph => recommendation.Kind switch
    {
        RecommendationKind.CrashDumps => "\uE783", RecommendationKind.OldInstallers => "\uE896", _ => "\uEA99",
    };
    public string Manual => Loc.T($"rec.{recommendation.Kind}.manual");
    public string Size => Loc.Size(recommendation.EstimatedBytes);
    public string Count => Loc.F("storage.recommendations.files",
        recommendation.Files.Count.ToString("N0", Loc.Instance.Culture));
    public string Recovery => Loc.T("recovery.recyclable")
        + (recommendation.Partial ? ". " + Loc.T("storage.scan.partial") : "");
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    public void Refresh() => Notify(string.Empty);
}

/// <summary>What the user wants reviewed. The keeper is set for duplicates only.</summary>
public sealed record Candidate(string Path, long Bytes, string ReasonKey, bool Preselected = true, string? Keeper = null,
    ChangeKind Kind = ChangeKind.Recycle);

/// <summary>One line of the overview of where space can be freed (STO-18).</summary>
public sealed record FreeSourceRow(FreeSource Source)
{
    public string Name => Loc.T($"free.{Source.Kind}");
    public string Glyph => Source.Kind switch
    {
        FreeSourceKind.LargeFiles => "\uE8A5", FreeSourceKind.Duplicates => "\uE8C8", FreeSourceKind.Downloads => "\uE896",
        FreeSourceKind.Developer => "\uE943", FreeSourceKind.RecycleBin => "\uE74D", FreeSourceKind.Windows => "\uE713", _ => "\uEA99",
    };
    public string Size => Source.Bytes is { } bytes ? Loc.Size(bytes) : Loc.T("free.unmeasured");
    public string Recovery => Loc.T($"free.recovery.{Source.Recovery}");
}
