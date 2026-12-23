using DiskSteward.App;
using DiskSteward.App.ViewModels;

namespace DiskSteward.Tests;

/// <summary>Scans nobody looks at are cleared, but never one that is on screen, in use or partly ticked.</summary>
public sealed class IdleScansTests : IDisposable
{
    private static readonly DateTime Start = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly TempTree _tree = new();
    public void Dispose() => _tree.Dispose();

    private sealed class Page : IScanHolder
    {
        public bool CanFree { get; set; } = true;
        public int Freed { get; private set; }
        public void Free() => (Freed, CanFree) = (Freed + 1, false);
    }

    [Fact]
    public void A_scan_is_cleared_once_after_ten_minutes_out_of_sight()
    {
        var (shown, hidden) = (new Page(), new Page());
        var idle = new IdleScans(shown, hidden);

        idle.Check(shown, Start);
        idle.Check(shown, Start + IdleScans.After - TimeSpan.FromSeconds(1));
        Assert.Equal(0, hidden.Freed);
        idle.Check(shown, Start + IdleScans.After);
        idle.Check(shown, Start + IdleScans.After * 3);

        Assert.Equal((0, 1), (shown.Freed, hidden.Freed));
    }

    [Fact]
    public void Looking_at_the_page_or_using_the_scan_starts_the_wait_again()
    {
        var page = new Page();
        var idle = new IdleScans(page);
        var minute = TimeSpan.FromMinutes(1);

        idle.Check(null, Start);
        idle.Check(page, Start + 9 * minute);
        idle.Check(null, Start + 10 * minute);
        page.CanFree = false;
        idle.Check(null, Start + 19 * minute);
        page.CanFree = true;
        idle.Check(null, Start + 21 * minute);
        idle.Check(null, Start + 30 * minute);
        Assert.Equal(0, page.Freed);

        idle.Check(null, Start + 31 * minute);
        Assert.Equal(1, page.Freed);
    }

    [Fact]
    public void A_cleared_folder_scan_shows_nothing_and_refresh_opens_the_same_folder_again() => UiThread.Run(async () =>
    {
        _tree.File(@"sub\deep\a.bin", 10);
        var model = new FolderScanViewModel();
        await model.ScanAsync(_tree.Root);
        model.Open(model.Rows.Single().Entry.Folder!);
        var open = model.Crumbs[^1].Path;

        ((IScanHolder)model).Free();

        Assert.Equal((false, 0, 0, 0), (model.HasScan, model.Crumbs.Count, model.Rows.Count, model.Insights.Count));
        Assert.Contains(_tree.Root, model.Hint);
        Assert.False(((IScanHolder)model).CanFree);
        model.Refresh(); // As when the language changes.

        await model.RescanAsync();

        Assert.Equal((true, open), (model.HasScan, model.Crumbs[^1].Path));
    });

    [Fact]
    public async Task Old_files_with_a_tick_are_kept_and_others_can_be_scanned_again()
    {
        _tree.File("old.bin", 10, ageDays: 400);
        var model = new UnusedViewModel();
        await model.ScanAsync(_tree.Root);
        var holder = (IScanHolder)model;

        model.Files.Single().IsSelected = true;
        Assert.False(holder.CanFree);
        model.Files.Single().IsSelected = false;
        Assert.True(holder.CanFree);
        holder.Free();
        Assert.Empty(model.Files);
        Assert.Contains(_tree.Root, model.FilesHint);

        await model.RescanAsync();
        Assert.Single(model.Files);
    }
}
