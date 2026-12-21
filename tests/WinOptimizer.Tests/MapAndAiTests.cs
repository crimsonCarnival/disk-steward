using WinOptimizer.Core;

namespace WinOptimizer.Tests;

public sealed class MapAndAiTests : IDisposable
{
    private readonly TempTree _tree = new();
    public void Dispose() => _tree.Dispose();

    [Fact]
    public void Folder_map_lists_subfolders_and_direct_files_largest_first_with_shares()
    {
        _tree.File(@"big\a.bin", 600);
        _tree.File("own.bin", 300);
        _tree.File(@"small\b.bin", 100);
        var scan = DriveScanner.Scan(_tree.Root);

        var entries = new FolderMap(scan).Of(scan.Root);

        Assert.Equal(["big", "own.bin", "small"], entries.Select(e => e.Name));
        Assert.Equal([0.6, 0.3, 0.1], entries.Select(e => Math.Round(e.Share, 3)));
        Assert.Equal([true, false, true], entries.Select(e => e.IsFolder));
    }

    [Fact]
    public void Treemap_tiles_are_proportional_stay_inside_and_never_overlap()
    {
        double[] values = [60, 25, 10, 5, 0];

        var tiles = Treemap.Layout(values, 400, 200);

        Assert.Equal(values.Length, tiles.Count);
        for (var i = 0; i < values.Length; i++)
            Assert.Equal(values[i] / 100 * 400 * 200, tiles[i].Width * tiles[i].Height, 3);
        Assert.All(tiles, t => Assert.True(t.X >= -0.001 && t.Y >= -0.001
            && t.X + t.Width <= 400.001 && t.Y + t.Height <= 200.001));
        for (var i = 0; i < 4; i++)
            for (var j = i + 1; j < 4; j++)
            {
                var (a, b) = (tiles[i], tiles[j]);
                Assert.True(a.X + a.Width <= b.X + 0.001 || b.X + b.Width <= a.X + 0.001
                    || a.Y + a.Height <= b.Y + 0.001 || b.Y + b.Height <= a.Y + 0.001);
            }
    }

    [Fact]
    public void Treemap_keeps_tiles_close_to_square_and_copes_with_nothing()
    {
        Assert.All(Treemap.Layout([1, 1, 1, 1], 100, 100), t => Assert.Equal(1, t.Width / t.Height, 3));
        Assert.Empty(Treemap.Layout([], 100, 100));
        Assert.All(Treemap.Layout([0, 0], 100, 100), t => Assert.Equal(0, t.Width * t.Height));
    }

    private IReadOnlyList<(string Path, AiKind Kind, bool Managed)> Ai(params string[] projectRoots) =>
        AiFiles.Find(_tree.At("home"), projectRoots)
            .Select(f => (Path.GetRelativePath(_tree.Root, f.Path), f.Kind, f.Managed))
            .OrderBy(f => f.Item1, StringComparer.Ordinal).ToList();

    [Fact]
    public void Ai_files_are_listed_by_kind_and_nothing_else_ever_appears()
    {
        _tree.File(@"home\.claude\CLAUDE.md");
        _tree.File(@"home\.claude\skills\mine\SKILL.md");
        _tree.File(@"home\.claude\projects\proj\memory\note.md");
        _tree.File(@"home\.claude\projects\proj\s1.jsonl");
        _tree.File(@"home\.codex\sessions\2026\r.jsonl");
        _tree.File(@"home\.gemini\antigravity\brain\x\log.jsonl");
        _tree.File(@"home\.claude\.credentials.json");
        _tree.File(@"home\.claude\history.jsonl");
        _tree.File(@"home\.claude\projects\proj\secrets.env");
        _tree.File(@"home\.codex\auth.json");
        _tree.File(@"home\.gemini\oauth_creds.json");

        Assert.Equal(
        [
            (@"home\.claude\CLAUDE.md", AiKind.Instructions, false),
            (@"home\.claude\projects\proj\memory\note.md", AiKind.Memory, false),
            (@"home\.claude\projects\proj\s1.jsonl", AiKind.History, false),
            (@"home\.claude\skills\mine\SKILL.md", AiKind.Skill, false),
            (@"home\.codex\sessions\2026\r.jsonl", AiKind.History, false),
            (@"home\.gemini\antigravity\brain\x\log.jsonl", AiKind.History, false),
        ], Ai());
    }

    [Fact]
    public void Installed_plugin_files_are_marked_managed_and_links_are_not_followed()
    {
        _tree.File(@"home\.claude\plugins\cache\p\skills\s\SKILL.md");
        _tree.File(@"home\.codex\skills\.system\x\SKILL.md");
        _tree.File(@"elsewhere\SKILL.md");
        _tree.Junction(@"home\.claude\linked", _tree.At("elsewhere"));

        Assert.All(Ai(), f => Assert.True(f.Managed));
        Assert.Equal(2, Ai().Count);
    }

    [Fact]
    public void Project_folders_contribute_instruction_files_but_not_dependencies()
    {
        _tree.File(@"code\app\AGENTS.md");
        _tree.File(@"code\app\.cursor\rules\style.mdc");
        _tree.File(@"code\app\README.md");
        _tree.File(@"code\app\node_modules\dep\AGENTS.md");

        Assert.Equal([@"code\app\.cursor\rules\style.mdc", @"code\app\AGENTS.md"],
            Ai(_tree.At("code")).Select(f => f.Path));
    }

    [Fact]
    public void History_has_no_preview_and_recent_history_cannot_be_removed()
    {
        _tree.File(@"home\.claude\CLAUDE.md");
        _tree.File(@"home\.claude\projects\p\old.jsonl", ageDays: 40);
        _tree.File(@"home\.claude\projects\p\new.jsonl", ageDays: 2);
        var files = AiFiles.Find(_tree.At("home"), []);
        AiFile Named(string name) => files.Single(f => Path.GetFileName(f.Path) == name);

        Assert.NotNull(AiFiles.Preview(Named("CLAUDE.md")));
        Assert.Null(AiFiles.Preview(Named("old.jsonl")));
        Assert.True(AiFiles.CanRemove(Named("old.jsonl"), DateTime.UtcNow));
        Assert.False(AiFiles.CanRemove(Named("new.jsonl"), DateTime.UtcNow));
        Assert.True(AiFiles.CanRemove(Named("CLAUDE.md"), DateTime.UtcNow));
    }
}
