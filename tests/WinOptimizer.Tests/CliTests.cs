using System.Text.Json;
using WinOptimizer.Cli;

namespace WinOptimizer.Tests;

public sealed class CliTests
{
    private static string Invoke(int expected, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = Program.Run(args, output, error);
        Assert.True(code == expected, $"Exit {code}: {error}");
        if (expected != 0)
        {
            Assert.Empty(output.ToString());
            Assert.NotEmpty(error.ToString());
        }
        return output.ToString();
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("scan")]
    [InlineData("large . --limit 0")]
    [InlineData("large . --min-mb")]
    [InlineData("scan . --limit 1 --limit 2")]
    [InlineData("old . --months 12001")]
    [InlineData("folders . --depth 33")]
    [InlineData("history --apply")]
    [InlineData("recycle file --apply --typo")]
    [InlineData("move file dir extra --apply")]
    [InlineData("undo invalid invalid")]
    public void Invalid_syntax_is_rejected(string line) => Invoke(2, line.Split(' '));

    [Fact]
    public void Help_does_not_execute_changes()
    {
        Assert.Equal(Invoke(0, "--help"), Invoke(0, "-h"));
        Assert.Equal(Invoke(0, "help", "move"), Invoke(0, "move", "--help"));
        Assert.Contains("--keep-both", Invoke(0, "move", "-h"));
        Assert.Contains("stewardex move \"~\\Videos\\example.mp4\"", Invoke(0, "move", "--help"));
    }

    [Theory]
    [InlineData("$HOME\\Downloads")]
    [InlineData("~\\Downloads")]
    [InlineData("%USERPROFILE%\\Downloads")]
    public void Home_paths_work_without_shell_expansion(string path)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(Path.Combine(profile, "Downloads"), Program.ResolvePath(path));
    }

    [Fact]
    public void Missing_directories_report_the_resolved_path()
    {
        var missing = $"$HOME\\missing-{Guid.NewGuid():N}";
        using var error = new StringWriter();
        Assert.Equal(1, Program.Run(["large", missing], TextWriter.Null, error));
        Assert.Contains(Program.ResolvePath(missing), error.ToString());
        Assert.Contains("does not exist", error.ToString());
    }

    [Theory]
    [InlineData("yes", 0, 1)]
    [InlineData("n", 0, 0)]
    [InlineData("\n", 0, 0)]
    [InlineData("maybe\nY", 0, 1)]
    [InlineData(null, 2, 0)]
    public void Desktop_prompt_launches_only_on_confirmation(string? answer, int exitCode, int expectedLaunches)
    {
        using var input = answer is null ? null : new StringReader(answer);
        using var output = new StringWriter();
        var launches = 0;
        var result = Program.PromptForDesktop(input, output, TextWriter.Null, () => launches++);
        Assert.Equal(exitCode, result);
        Assert.Equal(expectedLaunches, launches);
        if (answer is not null)
            Assert.Contains("Open Stewardex Desktop? [y/N]", output.ToString());
    }

    [Fact]
    public void Published_cli_prefers_the_sibling_desktop_directory()
    {
        var dist = Directory.CreateTempSubdirectory();
        try
        {
            var cli = dist.CreateSubdirectory("cli");
            var desktop = dist.CreateSubdirectory("desktop");
            var installation = dist.CreateSubdirectory("installed").CreateSubdirectory("cli");
            var installedDesktop = installation.CreateSubdirectory("desktop");
            var desktopExe = Path.Combine(desktop.FullName, "Stewardex.exe");
            var installedExe = Path.Combine(installedDesktop.FullName, "Stewardex.exe");
            File.WriteAllText(installedExe, "");
            Assert.Equal(installedExe, Program.FindDesktop(cli.FullName, installation.FullName));
            File.WriteAllText(desktopExe, "");
            Assert.Equal(desktopExe, Program.FindDesktop(cli.FullName, installation.FullName));
        }
        finally { dist.Delete(true); }
    }

    [Fact]
    public void Folder_report_includes_descendant_bytes_and_obeys_display_depth()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var child = dir.CreateSubdirectory("parent").CreateSubdirectory("nested");
            File.WriteAllBytes(Path.Combine(child.FullName, "test.data"), new byte[1_000_000]);
            using var report = JsonDocument.Parse(Invoke(0, "folders", dir.FullName, "--depth", "1", "--compact"));
            var folder = Assert.Single(report.RootElement.GetProperty("Folders").EnumerateArray());
            Assert.Equal("parent", folder.GetProperty("Name").GetString());
            Assert.Equal(1m, folder.GetProperty("SizeMB").GetDecimal());
            Assert.Equal(1_000_000L, folder.GetProperty("Bytes").GetInt64());
            Assert.Contains("MB    " + "parent", Invoke(0, "folders", dir.FullName, "--limit", "1"));
            Assert.Contains("nested", Invoke(0, "folders", dir.FullName, "--depth", "2"));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Reports_are_limited_and_preview_leaves_the_source_intact()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(dir.FullName, "sample file.txt");
            File.WriteAllText(file, "sample");
            File.Copy(file, file + ".copy");
            var json = Invoke(0, "scan", dir.FullName, "--limit", "1", "--compact").Trim();
            Assert.DoesNotContain("\n", json);
            using var report = JsonDocument.Parse(json);
            Assert.Equal(2, report.RootElement.GetProperty("FileCount").GetInt32());
            Assert.Equal(1, report.RootElement.GetProperty("Items").GetArrayLength());
            using var preview = JsonDocument.Parse(Invoke(0, "recycle", file));
            Assert.True(preview.RootElement.GetProperty("Preview").GetBoolean());
            Assert.Equal("sample", File.ReadAllText(file));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Cancellation_has_a_distinct_exit_code()
    {
        using var output = new StringWriter();
        Assert.Equal(130, Program.Run(["drives"], output, TextWriter.Null, new CancellationToken(true)));
        Assert.Empty(output.ToString());
    }
}
