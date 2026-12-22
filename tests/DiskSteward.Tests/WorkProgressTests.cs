using DiskSteward.App;
using DiskSteward.App.ViewModels;
using DiskSteward.Cli;
using DiskSteward.Core;

namespace DiskSteward.Tests;

public sealed class WorkProgressTests
{
    // Progress<T> reports on another thread; tests need the order.
    private sealed class Log<T> : IProgress<T>
    {
        public List<T> Seen { get; } = [];
        public void Report(T value) => Seen.Add(value);
    }

    [Fact]
    public void Comparing_files_counts_only_what_has_to_be_read()
    {
        using var tree = new TempTree();
        tree.File("a.bin", 5000);
        tree.File("b.bin", 5000);
        tree.File("alone.bin", 9000);
        var log = new Log<WorkProgress>();

        var result = DuplicateFinder.Find(DriveScanner.Scan(tree.Root).Files, 1, progress: log);

        Assert.Single(result.Groups);
        Assert.Equal(new WorkProgress(10000, 10000), log.Seen[^1]);
    }

    [Fact]
    public void Copying_reports_what_it_wrote()
    {
        var log = new Log<WorkProgress>();
        new StreamCopier(log).Copy(new MemoryStream(new byte[3000]), new MemoryStream(), CancellationToken.None);
        Assert.Equal(3000, log.Seen[0].Done);
        Assert.Null(log.Seen[0].Percent);
    }

    private sealed class Pieces(params string[] pieces) : TextReader
    {
        private int _next;
        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken ct = default)
        {
            if (_next == pieces.Length) return ValueTask.FromResult(0);
            var piece = pieces[_next++];
            piece.AsSpan().CopyTo(buffer.Span);
            return ValueTask.FromResult(piece.Length);
        }
    }

    [Fact]
    public async Task Percentages_a_tool_prints_are_read_even_when_split_and_the_output_is_kept()
    {
        var log = new Log<double>();
        var text = await ProcessToolRunner.ReadAsync(new Pieces("[==  20.0%  ]\r", "[====  6", "2,5%  ]\r", "[ 100.0% ]", " done"), log, default);
        Assert.Equal([20, 62.5, 100], log.Seen.Distinct());
        Assert.Equal("[==  20.0%  ]\r[====  62,5%  ]\r[ 100.0% ] done", text);
    }

    [Fact]
    public void Driver_totals_use_the_real_size_once_the_download_says_it()
    {
        var totals = new DriverTotals([1000, 500]);
        Assert.Equal((0L, 1500L), (totals.Downloaded, totals.Expected));
        totals.Download(0, new WorkProgress(0, 0));
        totals.Download(0, new WorkProgress(600, 800));
        totals.Finish();
        Assert.Equal((600L, 1300L, 1, 2), (totals.Downloaded, totals.Expected, totals.Finished, totals.Count));
    }

    private sealed class Page : WorkingViewModel
    {
        public override string PageKey => "nav.drivers";
        public IDisposable Start(out Action<WorkProgress> bytes, out Action next)
        {
            var job = Begin("busy.loading");
            bytes = job.ReportBytes;
            next = () => job.Report("busy.scanning");
            return job;
        }
    }

    [Fact]
    public void The_strip_shows_figures_until_the_next_step_starts()
    {
        var page = new Page();
        var strip = new ActivityViewModel(page) { Front = page };
        using var job = page.Start(out var bytes, out var next);
        Assert.False(strip.HasPercent);

        bytes(new WorkProgress(1 << 20, 4 << 20));
        Assert.Equal((true, 25d), (strip.HasPercent, strip.Percent));
        Assert.Contains(Loc.Size(4 << 20), strip.Figures);

        next();
        Assert.Equal((false, ""), (strip.HasPercent, strip.Figures));
    }

    [Fact]
    public void The_command_line_names_the_work_and_its_share()
    {
        Assert.EndsWith("25%", Terminal.Describe("Copying", new WorkProgress(25, 100)));
        Assert.DoesNotContain("%", Terminal.Describe("Copying", new WorkProgress(25, 0)));
    }
}
