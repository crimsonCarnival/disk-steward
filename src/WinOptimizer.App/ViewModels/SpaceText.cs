using WinOptimizer.Core;

namespace WinOptimizer.App.ViewModels;

/// <summary>The measured side of a run's result, shared by cleanup and moves (STO-15).</summary>
public static class SpaceText
{
    public static string Describe(IReadOnlyList<VolumeSpace> volumes) => string.Concat(volumes.Select(v =>
    {
        // A volume that lost space shows a negative "freed" figure: that is what happened.
        var text = Environment.NewLine + Loc.F("optimization.freed.measured", v.Root, Loc.Size(v.FreeBefore),
            Loc.Size(v.FreeAfter), Signed(v.Measured));
        if (v.Recycled > 0) text += " " + Loc.F("optimization.freed.inBin", Loc.Size(v.Recycled));
        if (v.Approximate) text += " " + Loc.T("optimization.freed.approximate");
        return text;
    }));

    private static string Signed(long bytes) => bytes < 0 ? "−" + Loc.Size(-bytes) : Loc.Size(bytes);
}
