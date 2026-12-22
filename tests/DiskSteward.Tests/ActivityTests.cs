using DiskSteward.App;
using DiskSteward.App.ViewModels;

namespace DiskSteward.Tests;

/// <summary>What pages say while they work, and which page the activity strip describes.</summary>
public sealed class ActivityTests
{
    private sealed class Page(string pageKey = "nav.ai") : WorkingViewModel
    {
        public override string PageKey => pageKey;
        protected override string Outcome => "done";
        public Action<string, object[]>? Report { get; private set; }

        public IDisposable Start(string key, string target = "", bool cancelable = false)
        {
            var job = Begin(key, target, cancelable);
            Report = job.Report;
            return job;
        }
    }

    [Fact]
    public void A_page_is_busy_until_its_last_job_ends_and_hides_the_old_result_meanwhile()
    {
        var page = new Page();
        Assert.Equal("done", page.Message);

        var first = page.Start("busy.loading");
        var second = page.Start("busy.scanning", target: @"C:\");
        Assert.Equal(("busy.scanning", @"C:\", ""), (page.Work, page.WorkTarget, page.Message));

        second.Dispose();
        Assert.Equal((true, "busy.loading", ""), (page.IsBusy, page.Work, page.WorkTarget));

        first.Dispose();
        first.Dispose();
        Assert.Equal((true, "", "done"), (page.IsIdle, page.WorkText, page.Message));
    }

    [Fact]
    public void Progress_changes_the_text_but_not_which_button_is_busy_and_late_reports_are_ignored()
    {
        var page = new Page();
        using (page.Start("busy.scanning"))
        {
            page.Report!("storage.scan.progress", ["12", "1 MB"]);
            Assert.Equal((Loc.F("storage.scan.progress", "12", "1 MB"), "busy.scanning"), (page.WorkText, page.Work));
        }

        page.Report!("storage.scan.progress", ["13", "2 MB"]);

        Assert.Equal("", page.WorkText);
    }

    [Fact]
    public void Canceling_says_so_until_the_work_stops_and_can_only_be_asked_once()
    {
        var page = new Page();
        using var job = page.Start("busy.scanning", cancelable: true);
        Assert.True(page.CanCancel);

        page.Cancel();
        page.Report!("storage.scan.progress", ["12", "1 MB"]);

        Assert.Equal((false, true, Loc.T("busy.canceling")), (page.CanCancel, page.IsBusy, page.WorkText));
    }

    [Fact]
    public void Work_that_cannot_stop_offers_no_cancel()
    {
        var page = new Page();
        using var job = page.Start("busy.deleting");

        page.Cancel();

        Assert.Equal((false, Loc.T("busy.deleting")), (page.CanCancel, page.WorkText));
    }

    [Fact]
    public void The_open_page_comes_first_and_work_elsewhere_is_named()
    {
        var (ai, bin) = (new Page("nav.ai"), new Page("nav.bin"));
        var strip = new ActivityViewModel(ai, bin) { Front = bin };
        Assert.False(strip.IsBusy);

        using var other = ai.Start("busy.scanning", cancelable: true);
        Assert.Equal((Loc.F("busy.elsewhere", Loc.T("nav.ai"), Loc.T("busy.scanning")), true, ""), (strip.Text, strip.CanCancel, strip.More));

        using var own = bin.Start("busy.deleting");
        Assert.Equal((Loc.T("busy.deleting"), false, Loc.F("busy.more", 1)), (strip.Text, strip.CanCancel, strip.More));

        strip.Cancel(); // Acts on what the strip shows, never on the page behind it.
        Assert.True(ai.CanCancel);
    }
}
