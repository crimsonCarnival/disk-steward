using System.Text.RegularExpressions;
using System.Xml.Linq;
using DiskSteward.Core;

namespace DiskSteward.Tests;

public partial class LocalizationTests
{
    private static readonly string App = Path.Combine(RepositoryRoot(), "src", "DiskSteward.App");

    private static Dictionary<string, string> Load(string file) =>
        XDocument.Load(Path.Combine(App, file)).Root!.Elements("data")
            .ToDictionary(d => d.Attribute("name")!.Value, d => d.Element("value")!.Value);

    [Fact]
    public void Both_locales_have_the_same_keys_and_placeholders()
    {
        var en = Load("Strings.resx");
        var es = Load("Strings.es.resx");

        Assert.Equal(en.Keys.Order(), es.Keys.Order());
        foreach (var (key, text) in en)
        {
            Assert.Equal(Placeholders(text), Placeholders(es[key]));
            if (key != "detail.None") Assert.False(string.IsNullOrWhiteSpace(es[key]), key);
        }
    }

    /// <summary>The build ignores case in names and drops the second of two that differ only by it.</summary>
    [Fact]
    public void No_two_keys_differ_only_by_case() =>
        Assert.Empty(Load("Strings.resx").Keys.GroupBy(k => k, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key));

    [Fact]
    public void Every_key_the_app_asks_for_exists()
    {
        var keys = Load("Strings.resx").Keys.ToHashSet();
        var used = Directory.EnumerateFiles(App, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml")) && !f.Contains(@"\obj\") && !f.Contains(@"\bin\"))
            .SelectMany(f => KeyUse().Matches(File.ReadAllText(f)).Select(m => m.Groups["key"].Value))
            .Where(k => !k.EndsWith(".txt"))
            .ToHashSet();

        // Keys assembled from enum names.
        used.UnionWith(Names<FileCategory>("category."));
        used.UnionWith(Names<SkipReason>("skip."));
        used.UnionWith(Names<ChangeKind>("kind."));
        used.UnionWith(Names<ActionStatus>("status."));
        used.UnionWith(Names<ActionDetail>("detail."));
        used.UnionWith(Names<RecommendationKind>("reason."));
        used.UnionWith(Names<StorageSenseSetting>("sense."));
        used.UnionWith(Names<CacheKind>("dev.folder."));
        used.UnionWith(Names<CacheKind>("dev.folder.note."));
        used.UnionWith(Names<DockerState>("dev.docker.state."));
        used.UnionWith(Names<DockerAction>("dev.docker."));
        used.UnionWith(Names<DockerItemKind>("dev.docker.kind."));
        used.UnionWith(Names<DockerAction>("dev.docker.warn."));
        used.UnionWith(Names<AiKind>("ai.kind."));
        used.UnionWith(Names<StartupState>("tasks.startup.state."));
        used.UnionWith(Names<StartupSource>("tasks.startup.source."));
        used.UnionWith(Names<StartupOutcome>("tasks.startup.outcome."));
        used.UnionWith(Names<DriveArea>("area."));
        used.UnionWith(Names<DriveArea>("area.hint."));
        used.UnionWith(Names<RemovalRisk>("risk."));
        used.UnionWith(Names<InsightKind>("scan.insight."));
        used.UnionWith(Names<FolderChangeKind>("storage.change."));
        used.UnionWith(SystemSettings.Keys.Select(k => "setting." + k));
        used.UnionWith(Names<RestorePointOutcome>("restore."));
        used.UnionWith(Names<AlertKind>("alert."));
        used.UnionWith(Names<CaptureProblem>("games.problem."));
        used.UnionWith(Names<SetVerdict>("games.verdict."));
        used.UnionWith(Names<WindowsSpaceKind>("windows."));
        used.UnionWith(Names<FreeSourceKind>("free."));
        used.UnionWith(Names<RecoveryClass>("free.recovery."));
        used.UnionWith(Names<WindowsSpaceKind>("windows.").Select(k => k + ".how"));
        used.UnionWith(Names<SkipReason>("skip."));
        used.UnionWith(Names<DriveArea>("area."));
        used.UnionWith(Names<DriveArea>("area.hint."));
        foreach (var suffix in new[] { ".what", ".risk", ".restore" })
            used.UnionWith(Names<ItemKind>("explain.").Select(k => k + suffix));
        foreach (var suffix in new[] { ".name", ".reason", ".manual" })
            used.UnionWith(Names<RecommendationKind>("rec.").Select(k => k + suffix));

        Assert.Empty(used.Except(keys).Order());
    }

    private static IEnumerable<string> Names<T>(string prefix) where T : struct, Enum =>
        Enum.GetNames<T>().Select(n => prefix + n);

    private static IEnumerable<string> Placeholders(string text) =>
        Regex.Matches(text, @"\{\d+\}").Select(m => m.Value).Order();

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "DiskSteward.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    // {app:T key}, Loc.T("key"), Loc.F("key", ...), SetStatus("key"), quoted column and reason keys.
    [GeneratedRegex("""(?:\{app:T |Loc\.[TF]\("|SetStatus\("|ShowMessage\("|")(?<key>(?:dashboard|review|app|nav|language|storage|drive|column|optimization|cleanup|dialog|recovery|elevation|history|reason|move|bin|dev|sense|scan|ai|unused|tasks|map|area|risk|explain|system|setting|value|restore|monitor|alert|widget|games|windows|crash|free|busy)\.[A-Za-z.]*[A-Za-z])(?=["}])""")]
    private static partial Regex KeyUse();
}
