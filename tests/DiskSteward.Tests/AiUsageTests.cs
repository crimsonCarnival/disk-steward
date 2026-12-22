using DiskSteward.App.ViewModels;
using DiskSteward.Core;

namespace DiskSteward.Tests;

public sealed class AiUsageTests
{
    [Fact]
    public void Provider_total_matches_folder_breakdown_including_data_outside_ai_file_list()
    {
        var profile = Directory.CreateTempSubdirectory();
        try
        {
            var root = profile.CreateSubdirectory(".gemini");
            var cache = root.CreateSubdirectory("cache");
            var data = Path.Combine(cache.FullName, "tool-data.bin");
            File.WriteAllBytes(data, new byte[1024]);
            File.WriteAllBytes(Path.Combine(root.FullName, "GEMINI.md"), new byte[23]);

            var total = Assert.Single(AiViewModel.MeasureTools(profile.FullName));
            var scan = DriveScanner.Scan(total.Folder);
            var breakdown = new FolderMap(scan).Of(scan.Root);

            Assert.Equal("Gemini", total.Tool);
            Assert.Equal(1047, total.Bytes);
            Assert.Equal(total.Bytes, breakdown.Sum(entry => entry.Bytes));
            var cacheEntry = Assert.Single(breakdown, entry => entry.Name == "cache");
            Assert.Equal(data, Assert.Single(new FolderMap(scan).Of(cacheEntry.Folder!)).Path);
        }
        finally { profile.Delete(true); }
    }
}
