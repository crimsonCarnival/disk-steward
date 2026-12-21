using WinOptimizer.Core;

namespace WinOptimizer.App.ViewModels;

/// <summary>What the selected file or folder is, what removing it risks, and how to get it back.</summary>
public sealed record About(string Path, ItemKind Kind)
{
    private static readonly Explainer Explainer = Explainer.ForCurrentUser();

    public static About? Of(string? path) => path is null ? null : new About(path, Explainer.Of(path));

    public string What => Loc.T($"explain.{Kind}.what");
    public string Risk => Loc.F("storage.about.risk", Loc.T($"explain.{Kind}.risk"));
    public string Restore => Loc.F("storage.about.restore", Loc.T($"explain.{Kind}.restore"));
    public bool IsUnknown => Kind == ItemKind.Unknown;
}
