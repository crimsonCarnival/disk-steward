namespace WinOptimizer.Core;

/// <summary>What it costs to get a developer item back after removing it.</summary>
public enum RemovalRisk { BuiltAgain, DownloadsAgain, DownloadsOrBuildsAgain, Lost }

public static class RemovalRisks
{
    public static RemovalRisk Of(object item) => item switch
    {
        DockerAction.BuildCache => RemovalRisk.BuiltAgain,
        DockerAction.UnusedImages => RemovalRisk.DownloadsOrBuildsAgain,
        DockerAction.StoppedContainers => RemovalRisk.Lost,
        DevCache or CacheFolder or Toolchain => RemovalRisk.DownloadsAgain,
        _ => throw new ArgumentOutOfRangeException(nameof(item)),
    };
}
