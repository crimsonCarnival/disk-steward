using WinOptimizer.Core;

namespace WinOptimizer.Tests;

/// <summary>Read-only calls into this Windows, which fakes cannot stand in for.</summary>
public sealed class WindowsReadTests
{
    [Fact]
    public void Windows_lists_its_optional_features()
    {
        var features = OptionalFeatures.List();

        Assert.NotEmpty(features);
        Assert.All(features, f => Assert.False(string.IsNullOrWhiteSpace(f.Caption)));
    }
}
