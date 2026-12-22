using DiskSteward.Core;
using Microsoft.Win32;

namespace DiskSteward.Tests;

public sealed class GameLibraryTests : IDisposable
{
    private readonly TempTree _tree = new();
    private readonly string _keyPath = $@"Software\winopt-tests\{Guid.NewGuid():N}";
    private readonly RegistryKey _user;
    private readonly RegistryKey _machine;

    public GameLibraryTests()
    {
        _user = Registry.CurrentUser.CreateSubKey(_keyPath + @"\user");
        _machine = Registry.CurrentUser.CreateSubKey(_keyPath + @"\machine");
    }

    public void Dispose()
    {
        _user.Dispose();
        _machine.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
        _tree.Dispose();
    }

    private IReadOnlyList<InstalledGame> Find() => GameLibraries.Find(_user, _machine, _tree.At("epic"), [_tree.Root], [_tree.Root]);

    private static void Set(RegistryKey root, string path, params (string Name, string Value)[] values)
    {
        using var key = root.CreateSubKey(path);
        foreach (var (name, value) in values) key.SetValue(name, value);
    }

    private void Text(string relative, string text)
    {
        _tree.File(relative);
        File.WriteAllText(_tree.At(relative), text);
    }

    private void RanAsGame(string program) =>
        Set(_user, $@"System\GameConfigStore\Children\{Guid.NewGuid()}", ("MatchedExeFullPath", program));

    [Fact]
    public void Steam_games_come_from_every_library_folder()
    {
        Set(_user, @"Software\Valve\Steam", ("SteamPath", _tree.At("steam").Replace('\\', '/')));
        Text(@"steam\steamapps\libraryfolders.vdf",
            $"\"libraryfolders\"\n{{\n\t\"1\"\n\t{{\n\t\t\"path\"\t\t\"{_tree.At("second").Replace(@"\", @"\\")}\"\n\t}}\n}}");
        Manifest("steam", "10", "First", "First");
        Manifest("second", "20", "Second", "Second");
        Manifest("steam", "228980", "Steamworks Common Redistributables", "Shared");
        Manifest("steam", "30", "Removed", "Removed", files: false);

        Assert.Equal([("First", "Steam"), ("Second", "Steam")], Find().Select(g => (g.Name, g.Library)));

        void Manifest(string library, string id, string name, string folder, bool files = true)
        {
            Text($@"{library}\steamapps\appmanifest_{id}.acf",
                $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{id}\"\n\t\"name\"\t\t\"{name}\"\n\t\"installdir\"\t\t\"{folder}\"\n}}");
            if (files) _tree.File($@"{library}\steamapps\common\{folder}\game.exe");
        }
    }

    [Fact]
    public void Epic_add_ons_and_broken_manifests_are_left_out()
    {
        _tree.File(@"games\main\game.exe");
        var folder = _tree.At(@"games\main").Replace(@"\", @"\\");
        Text(@"epic\a.item", $$"""{"DisplayName":"Main","AppName":"m","MainGameAppName":"m","InstallLocation":"{{folder}}"}""");
        Text(@"epic\b.item", $$"""{"DisplayName":"Extra","AppName":"x","MainGameAppName":"m","InstallLocation":"{{folder}}"}""");
        Text(@"epic\c.item", "{ not json");

        var game = Assert.Single(Find());
        Assert.Equal(("Main", "Epic Games"), (game.Name, game.Library));
    }

    [Theory]
    [InlineData("Rockstar Games", @"""C:\Program Files\Rockstar Games\Launcher\Launcher.exe"" -enableFullMode -uninstall=gta5")]
    [InlineData("Ubisoft Connect", @"""C:\Ubisoft\UbisoftConnect.exe"" uplay://uninstall/42")]
    [InlineData("EA", @"""C:\Program Files\Common Files\EAInstaller\Game\Cleanup.exe"" uninstall_game -autologging")]
    [InlineData("Battle.net", @"""C:\ProgramData\Battle.net\Agent\Blizzard Uninstaller.exe"" --lang=enUS --uid=x")]
    [InlineData("Riot Games", @"""C:\Riot Games\Riot Client\RiotClientServices.exe"" --uninstall-product=valorant --uninstall-patchline=live")]
    [InlineData(null, @"""C:\Tools\unins000.exe""")]
    [InlineData(null, @"""C:\Program Files\Rockstar Games\Launcher\Launcher.exe"" -uninstall")]
    public void Other_launchers_are_known_by_their_uninstall_command(string? library, string command)
    {
        _tree.File(@"g\game.exe");
        Set(_machine, @"Software\Microsoft\Windows\CurrentVersion\Uninstall\g",
            ("DisplayName", "G"), ("InstallLocation", _tree.At("g")), ("UninstallString", command));

        Assert.Equal(library is null ? [] : [library], Find().Select(g => g.Library));
    }

    [Fact]
    public void Gog_and_Xbox_games_are_found()
    {
        _tree.File(@"gog\game.exe");
        Set(_machine, @"SOFTWARE\WOW6432Node\GOG.com\Games\1", ("gameName", "Old"), ("path", _tree.At("gog")));
        Set(_machine, @"SOFTWARE\WOW6432Node\GOG.com\Games\2", ("gameName", "Old extra"), ("path", _tree.At("gog")), ("dependsOn", "1"));
        File.WriteAllBytes(_tree.At(".GamingRoot"), [.. "RGBX"u8, 1, 0, 0, 0, .. System.Text.Encoding.Unicode.GetBytes("XboxGames\0")]);
        Text(@"XboxGames\Race\Content\MicrosoftGame.config", """<Game><ShellVisuals DefaultDisplayName="Race 5"/></Game>""");
        _tree.File(@"XboxGames\GameSave\wgs\x");

        Assert.Equal([("Old", "GOG"), ("Race 5", "Xbox")], Find().Select(g => (g.Name, g.Library)));
    }

    [Fact]
    public void The_program_is_the_game_and_not_its_starter_or_a_helper()
    {
        Set(_machine, @"SOFTWARE\WOW6432Node\GOG.com\Games\1", ("gameName", "G"), ("path", _tree.At("g")));
        _tree.File(@"g\G.exe", 10);
        _tree.File(@"g\UnityCrashHandler64.exe", 5000);
        var game = _tree.File(@"g\G\Binaries\Win64\G-Win64-Shipping.exe", 500);
        Assert.Equal(game, Assert.Single(Find()).Executable, ignoreCase: true);

        // What Windows saw running wins over the guess.
        RanAsGame(_tree.At(@"g\G.exe"));
        Assert.Equal(_tree.At(@"g\G.exe"), Assert.Single(Find()).Executable, ignoreCase: true);
    }

    [Fact]
    public void Games_only_Windows_knows_are_listed_while_their_program_exists()
    {
        RanAsGame(_tree.File(@"solo\solo.exe"));
        RanAsGame(_tree.At(@"gone\gone.exe"));
        RanAsGame(_tree.File(@"java\javaw.exe"));

        var game = Assert.Single(Find());
        Assert.Equal(("solo", ""), (game.Name, game.Library));
    }

    [Fact]
    public void Games_kept_in_a_games_folder_are_listed_once_and_installers_are_not()
    {
        _tree.File(@"Games\Old Racer\bin\racer.exe");
        _tree.File(@"Juegos\Aventura\aventura.exe");
        _tree.File(@"Games\Repack\setup.exe");
        _tree.File(@"Games\Pictures\a.png");
        _tree.File(@"Games\Library\steamapps\common\x\x.exe");
        _tree.File(@"Games\Bought\bought.exe");
        Set(_machine, @"SOFTWARE\WOW6432Node\GOG.com\Games\1", ("gameName", "Bought"), ("path", _tree.At(@"Games\Bought")));
        RanAsGame(_tree.At(@"Games\Old Racer\bin\racer.exe"));

        Assert.Equal([("Aventura", ""), ("Bought", "GOG"), ("Old Racer", "")], Find().Select(g => (g.Name, g.Library)));
    }

    [Fact]
    public void Network_folders_are_never_opened()
    {
        Set(_machine, @"SOFTWARE\WOW6432Node\GOG.com\Games\1", ("gameName", "G"), ("path", @"\\localhost\c$\Windows"));
        RanAsGame(@"\\localhost\c$\Windows\notepad.exe");
        Assert.Empty(Find());
    }

    private string Steam(params string[] installed)
    {
        Set(_user, @"Software\Valve\Steam", ("SteamPath", _tree.At("steam")));
        foreach (var name in installed)
            Text($@"steam\steamapps\appmanifest_{name.Length}{name[0]}.acf",
                $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{name.Length}\"\n\t\"name\"\t\t\"{name}\"\n\t\"installdir\"\t\t\"{name}\"\n\t\"LastPlayed\"\t\t\"1700000000\"\n}}");
        return _tree.At(@"steam\steamapps\common");
    }

    [Fact]
    public void Leftovers_are_the_Steam_folders_no_game_claims()
    {
        Steam("Kept");
        _tree.File(@"steam\steamapps\common\Kept\k.exe");
        _tree.File(@"steam\steamapps\common\Gone\saves\1.sav", 300);
        _tree.File(@"steam\steamapps\common\Copy\copy.exe", 200);
        _tree.File(@"steam\steamapps\common\Steam Controller Configs\a.vdf");

        var found = GameLibraries.Leftovers(_user);

        Assert.Equal([("Gone", 300L, ""), ("Copy", 200L, "copy.exe")],
            found.Select(f => (Path.GetFileName(f.Path), f.Stats.Bytes, Path.GetFileName(f.Program))));
        Assert.Equal(new DateTime(2023, 11, 14), Assert.Single(Find()).LastPlayedUtc!.Value.Date);
    }

    [Fact]
    public void Nothing_is_a_leftover_when_a_Steam_record_cannot_be_read()
    {
        Steam("Kept");
        _tree.File(@"steam\steamapps\common\Gone\x");
        Text(@"steam\steamapps\appmanifest_9.acf", "damaged");
        Assert.Empty(GameLibraries.Leftovers(_user));
    }

    [Fact]
    public void A_leftover_goes_to_the_bin_and_back_while_its_neighbours_stay_protected()
    {
        var common = Steam("Kept");
        var kept = Path.GetDirectoryName(_tree.File(@"steam\steamapps\common\Kept\k.exe"))!;
        var save = _tree.File(@"steam\steamapps\common\Gone\saves\1.sav");
        var gone = Path.Combine(common, "Gone");
        var guard = new PathGuard([_tree.At("steam")], [], gameFolders: GameLibraries.SteamGameFolders(_user));
        var history = new HistoryStore(_tree.At("history"));
        var outside = Path.GetDirectoryName(_tree.File(@"steam\userdata\x"))!;

        var review = guard.Allowing([gone, outside]);
        Assert.False(review.IsProtected(gone));
        Assert.True(review.IsProtected(kept) && review.IsProtected(outside) && review.IsProtected(common) && guard.IsProtected(gone));

        var run = new CleanupExecutor(review, history, new ShellRecycler()).Execute(
            [ProposedChange.TryCreate(gone, ChangeKind.RecycleFolder, "reason.gameLeftover")!, ProposedChange.TryCreate(kept, ChangeKind.RecycleFolder, "x")!],
            new HashSet<Guid>());
        Assert.Equal([ActionStatus.Succeeded, ActionStatus.Skipped], run.Actions.Select(a => a.Status));
        Assert.False(Directory.Exists(gone));

        // History uses the ordinary guard, after a restart too.
        new UndoService(guard, history, System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value).UndoRun(run);
        Assert.True(File.Exists(save));
    }
}
