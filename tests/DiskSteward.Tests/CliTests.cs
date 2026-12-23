using System.Text.Json;
using DiskSteward.Cli;
using DiskSteward.Core;

namespace DiskSteward.Tests;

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
    [InlineData("scan . --json --compact")]
    [InlineData("--version extra")]
    public void Invalid_syntax_is_rejected(string line) => Invoke(2, line.Split(' '));

    [Fact]
    public void Version_prints_the_tagged_version_without_the_commit()
    {
        var text = Invoke(0, "--version").Trim();

        Assert.Equal("disksteward " + DiskSteward.Core.AppVersion.Current, text);
        Assert.DoesNotContain("+", text);
        Assert.Matches(@"^disksteward \d+\.\d+\.\d+", text);
        Assert.Contains("--version", Invoke(0, "--help"));
    }

    [Theory]
    [InlineData("1.2.3+abc123", "1.2.3")]
    [InlineData("1.0.1-alpha.0.3+abc", "1.0.1-alpha.0.3")]
    [InlineData("2.0.0", "2.0.0")]
    [InlineData(null, "0.0.0")]
    public void Versions_drop_build_metadata(string? informational, string expected) =>
        Assert.Equal(expected, DiskSteward.Core.AppVersion.Clean(informational));

    [Fact]
    public void Text_from_elsewhere_cannot_send_control_codes_to_the_terminal()
    {
        using var output = new StringWriter();

        Renderer.Write(new[] { new DockerItem(DockerItemKind.Image, "a\e]0;x\u0007b\u009b2J", "id", 1, false) }, output, Terminal.Plain);

        Assert.DoesNotContain(output.ToString().ReplaceLineEndings(""), char.IsControl);
        Assert.Contains("a ]0;x b 2J", output.ToString());
    }

    [Fact]
    public void Names_and_paths_printed_outside_tables_are_cleaned_too()
    {
        const string evil = "C:\\a\e[2J\u009bb";
        var action = Moved(evil);
        action.Destination = evil;
        action.Note = evil;
        var duplicates = new[] { new DuplicateGroup(1, [new DuplicateCopy(default!, [evil]), new DuplicateCopy(default!, [evil])]) };
        object[] results =
        [
            new FolderReport(new DiskSteward.Cli.FolderSize(evil, evil, 0, 1), [new DiskSteward.Cli.FolderSize(evil, evil, 1, 1)], false, 0, false),
            new ScanReport(evil, 1, 1, 0, false, 0, [], [], duplicates),
            new ChangePreview(true, new ProposedChange(Guid.NewGuid(), ChangeKind.Move, evil, action.Expected, "", Destination: evil)),
            new UndoPreview(true, action),
            action,
            Finished(action),
            new[] { Finished(action) },
        ];

        Assert.All(results, result =>
        {
            var text = Render(result);
            Assert.Contains("a [2J b", text);
            Assert.DoesNotContain(text.ReplaceLineEndings(""), char.IsControl);
        });

        using var error = new StringWriter();
        Program.Run(["scan", evil], TextWriter.Null, error);
        Assert.Contains("[2J", error.ToString());
        Assert.DoesNotContain(error.ToString().ReplaceLineEndings(""), char.IsControl);
    }

    [Fact]
    public void Help_does_not_execute_changes()
    {
        Assert.Equal(Invoke(0, "--help"), Invoke(0, "-h"));
        Assert.Equal(Invoke(0, "help", "move"), Invoke(0, "move", "--help"));
        Assert.Contains("--keep-both", Invoke(0, "move", "-h"));
        Assert.Contains("disksteward move \"~\\Videos\\example.mp4\"", Invoke(0, "move", "--help"));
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
            Assert.Contains("Open Disk Steward Desktop? [y/N]", output.ToString());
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
            var desktopExe = Path.Combine(desktop.FullName, "DiskSteward.exe");
            var installedExe = Path.Combine(installedDesktop.FullName, "DiskSteward.exe");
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
            Assert.Contains("100%  parent", Invoke(0, "folders", dir.FullName, "--limit", "1"));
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
            using var preview = JsonDocument.Parse(Invoke(0, "recycle", file, "--json"));
            Assert.True(preview.RootElement.GetProperty("Preview").GetBoolean());
            Assert.Equal("sample", File.ReadAllText(file));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Generated_folders_can_be_previewed_for_recycling_but_other_folders_cannot()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var root = NativeFile.LongPath(dir.FullName);
            var modules = Directory.CreateDirectory(Path.Combine(root, "node_modules")).FullName;
            File.WriteAllBytes(Path.Combine(modules, "a.js"), new byte[2048]);
            using var refused = new StringWriter();
            Assert.Equal(1, Program.Run(["recycle", modules], TextWriter.Null, refused));
            Assert.Contains("not a generated project folder", refused.ToString());

            File.WriteAllText(Path.Combine(root, "package.json"), "{}");
            using var preview = JsonDocument.Parse(Invoke(0, "recycle", modules + @"\", "--json"));
            Assert.Equal("RecycleFolder", preview.RootElement.GetProperty("Change").GetProperty("Kind").GetString());
            Assert.Contains("2.0 KB", Invoke(0, "recycle", modules).Replace(",", "."));

            Assert.DoesNotContain("node_modules", Invoke(0, "node-modules", root)); // No lockfile yet.
            File.WriteAllText(Path.Combine(root, "bun.lock"), "");
            Assert.Contains("bun install", Invoke(0, "node-modules", root));
            Assert.True(Directory.Exists(modules));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Results_print_as_plain_tables_unless_json_is_asked_for()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllBytes(Path.Combine(dir.FullName, "photo.jpg"), new byte[2048]);
            var text = Invoke(0, "scan", dir.FullName);
            Assert.Contains("Categories", text);
            Assert.Contains("Images", text);
            Assert.Contains("photo.jpg", text);
            Assert.DoesNotContain('\u001b', text);
            Assert.DoesNotContain("{", text);
            Assert.Equal(JsonValueKind.Object, JsonDocument.Parse(Invoke(0, "scan", dir.FullName, "--json")).RootElement.ValueKind);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(999L, "999 B")]
    [InlineData(1_048_576L, "1.0 MB")]
    [InlineData(1_072_693_248L, "1.0 GB")]
    public void Sizes_use_the_largest_unit_under_a_thousand(long bytes, string expected) =>
        Assert.Equal(expected, Terminal.Size(bytes).Replace(",", "."));

    [Fact]
    public void Long_paths_are_shortened_in_the_middle() =>
        Assert.Equal(@"C:\Use...ile.txt", Terminal.Shorten(@"C:\Users\someone\deep\folder\file.txt", 16));

    private static string Render(object result, int? limit = null)
    {
        using var output = new StringWriter();
        Renderer.Write(result, output, Terminal.Plain, limit);
        return output.ToString();
    }

    private static ActionRecord Moved(string path) => new()
    {
        Kind = ChangeKind.Move, Path = path, Destination = @"D:\Archive\file", Status = ActionStatus.Succeeded,
        Moved = new FileSnapshot(default, 1, 1, 1), Expected = new FileSnapshot(default, 1, 1, 1),
    };

    private static RunRecord Finished(params ActionRecord[] actions) => new() { Completed = true, Actions = [.. actions] };

    [Fact]
    public void Folder_limit_keeps_the_largest_folders_of_any_level()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            void Fill(string path, int bytes) =>
                File.WriteAllBytes(Path.Combine(dir.CreateSubdirectory(path).FullName, "data"), new byte[bytes]);
            Fill(@"big\inner", 5000);
            Fill(@"big\crumb", 10);
            Fill("second", 3000);
            using var report = JsonDocument.Parse(Invoke(0, "folders", dir.FullName, "--limit", "3", "--compact"));
            Assert.Equal(["big", "inner", "second"],
                report.RootElement.GetProperty("Folders").EnumerateArray().Select(f => f.GetProperty("Name").GetString()));
            Assert.True(report.RootElement.GetProperty("Limited").GetBoolean());
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("scna", "Did you mean scan?")]
    [InlineData("History", "Did you mean history?")]
    [InlineData("qqqq", "Unknown command 'qqqq'. See")]
    public void Unknown_commands_suggest_a_near_one(string name, string expected)
    {
        using var error = new StringWriter();
        Assert.Equal(2, Program.Run([name], TextWriter.Null, error));
        Assert.Contains(expected, error.ToString());
    }

    [Fact]
    public void Help_flag_works_after_arguments() =>
        Assert.Equal(Invoke(0, "help", "recycle"), Invoke(0, "recycle", "missing.txt", "--apply", "--help"));

    [Fact]
    public void Ids_can_be_shortened_but_not_ambiguous()
    {
        Guid[] ids = [new("abcd1111-0000-0000-0000-000000000000"), new("abcd2222-0000-0000-0000-000000000000")];
        Assert.Equal(ids[1], Program.ById(ids, i => i, "ABCD2", "Run"));
        Assert.Equal(ids[0], Program.ById(ids, i => i, ids[0].ToString(), "Run"));
        Assert.Contains("More than one", Assert.ThrowsAny<Exception>(() => Program.ById(ids, i => i, "abcd", "Run")).Message);
        Assert.Contains("at least", Assert.ThrowsAny<Exception>(() => Program.ById(ids, i => i, "abc", "Run")).Message);
        Assert.Throws<IOException>(() => Program.ById(ids, i => i, "ffff", "Run"));
    }

    [Fact]
    public void Undo_last_never_reaches_past_the_newest_run()
    {
        var move = Moved(@"C:\one");
        var older = Finished(move);
        var setting = Finished(new ActionRecord { Kind = ChangeKind.Setting, Path = "effects.animations", OldValue = "on", Status = ActionStatus.Succeeded });

        Assert.Same(move, Program.FindUndo([older], "last", null).Action);
        Assert.Same(move, Program.FindUndo([setting, older], older.Id.ToString()[..8], null).Action);
        Assert.Throws<IOException>(() => Program.FindUndo([setting, older], "last", null));
        Assert.Throws<IOException>(() => Program.FindUndo([new RunRecord { Actions = [move] }], "last", null));
        Assert.Throws<IOException>(() => Program.FindUndo([], "last", null));
    }

    [Fact]
    public void Undo_asks_for_the_action_when_a_run_has_several()
    {
        var second = Moved(@"C:\two");
        var run = Finished(Moved(@"C:\one"), second);
        Assert.Contains("Choose one", Assert.ThrowsAny<Exception>(() => Program.FindUndo([run], "last", null)).Message);
        Assert.Same(second, Program.FindUndo([run], "last", second.Id.ToString()).Action);
    }

    [Fact]
    public void History_names_what_changed_and_says_when_it_is_shortened()
    {
        var run = Finished(Moved(@"C:\one"), Moved(@"C:\two"));
        var text = Render(new List<RunRecord> { run, Finished(Moved(@"C:\three")) }, limit: 1);
        Assert.Contains(run.Id.ToString()[..8], text);
        Assert.Contains(@"C:\one (+1)", text);
        Assert.DoesNotContain("three", text);
        Assert.Contains("1 more runs", text);

        var detail = Render(run);
        Assert.All(run.Actions, a => Assert.Contains(a.Id.ToString()[..8], detail));
        Assert.Contains(@"C:\two", detail);
    }

    [Fact]
    public void Recommendations_list_files_and_keep_the_full_totals()
    {
        ScannedFile[] files = [new(@"C:\Temp", "a.tmp", 2048, DateTime.UtcNow), new(@"C:\Temp", "b.tmp", 1024, DateTime.UtcNow)];
        var text = Render(new List<RecommendationReport> { new(RecommendationKind.UserTemp, true, false, 2, 3072, files) }, limit: 1);
        Assert.Contains("in 2 files", text);
        Assert.Contains(@"C:\Temp\a.tmp", text);
        Assert.DoesNotContain("b.tmp", text);
        Assert.Contains("1 more files", text);
    }

    [Fact]
    public void Tables_fit_when_the_first_row_misses_a_value()
    {
        var path = @"C:\" + new string('x', 300) + ".exe";
        var text = Render(new List<ProcessSample> { new(4, "System", null, null, null, null, 0), new(15280, "app", null, null, 2048, path, 1) });
        Assert.All(text.Split(Environment.NewLine), line => Assert.True(line.Length <= Terminal.Plain.Width, line));
        Assert.Contains("15280", text);
    }

    [Fact]
    public void Previews_show_whole_paths_and_that_nothing_changed()
    {
        var action = Moved(@"C:\" + new string('x', 200));
        var text = Render(new UndoPreview(true, action));
        Assert.Contains("Restore", text);
        Assert.Contains("to " + action.Path, text);
        Assert.Contains("Nothing changed", text);
        Assert.DoesNotContain("Identity", text);
    }

    [Fact]
    public void Empty_sections_say_none() =>
        Assert.Equal(2, Render(new { Profiles = Array.Empty<string>(), Captures = Array.Empty<string>() }).Split("None.").Length - 1);

    [Fact]
    public void Cancellation_has_a_distinct_exit_code()
    {
        using var output = new StringWriter();
        Assert.Equal(130, Program.Run(["drives"], output, TextWriter.Null, new CancellationToken(true)));
        Assert.Empty(output.ToString());
    }
}
