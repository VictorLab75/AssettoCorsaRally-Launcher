using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

/// <summary>The Linux side (the game under Proton), on made-up folders and files: runs on Windows too.</summary>
public class ProtonTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "acrl-proton-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    string Dir(params string[] parts) => Directory.CreateDirectory(Path.Combine([_root, .. parts])).FullName;

    const string Section = @"[Software\\Wine\\AppDefaults\\acr.exe\\DllOverrides]";
    const string Reg = "WINE REGISTRY Version 2\n;; All keys relative to REGISTRY\\\\User\\\\S-1-5-21-0-0-0-1000\n\n#arch=win64\n\n" +
                       "[Environment] 1700000000\n#time=1da0000\n\"TEMP\"=\"C:\\\\Temp\"\n\n[Software\\\\Wine\\\\DllOverrides] 1700000000\n#time=1da0000\n\"dwmapi\"=\"builtin\"\n";

    [Fact]
    public void The_prefix_is_the_one_in_the_games_own_library()
    {
        var game = Dir("lib2", "steamapps", "common", "Assetto Corsa Rally");
        var expected = Path.Combine(_root, "lib2", "steamapps", "compatdata", "3917090", "pfx");
        Assert.Equal(expected, GameFolders.PrefixOf(game, [])); // before the first start too
        var other = Dir("lib1", "steamapps", "compatdata", "3917090", "pfx");
        Assert.Equal(other, GameFolders.PrefixOf(game, [Path.Combine(_root, "lib1")]));
        Directory.CreateDirectory(expected);
        Assert.Equal(expected, GameFolders.PrefixOf(game, [Path.Combine(_root, "lib1")]));
    }

    [Fact]
    public void A_game_folder_outside_steam_uses_the_library_that_has_a_prefix()
    {
        var game = Dir("games", "ACR");
        Assert.Null(GameFolders.PrefixOf(game, []));
        var pfx = Dir("lib", "steamapps", "compatdata", "3917090", "pfx");
        Assert.Equal(pfx, GameFolders.PrefixOf(game, [Path.Combine(_root, "lib")]));
    }

    [Fact]
    public void Documents_of_an_old_prefix_are_found()
    {
        var user = Dir("user");
        Assert.Equal(Path.Combine(user, "Documents"), GameFolders.DocumentsIn(user));
        Directory.CreateDirectory(Path.Combine(user, "My Documents"));
        Assert.Equal(Path.Combine(user, "My Documents"), GameFolders.DocumentsIn(user));
        Directory.CreateDirectory(Path.Combine(user, "Documents"));
        Assert.Equal(Path.Combine(user, "Documents"), GameFolders.DocumentsIn(user));
    }

    [Fact]
    public void Steam_libraries_listed_in_a_root_are_followed()
    {
        var steam = Dir("Steam", "steamapps");
        var sd = Dir("sdcard");
        File.WriteAllText(Path.Combine(steam, "libraryfolders.vdf"), $"\"libraryfolders\"\n{{\n \"1\"\n {{\n  \"path\"  \"{sd.Replace("\\", "\\\\")}\"\n }}\n}}\n");
        Assert.Equal([Path.Combine(_root, "Steam"), sd], GameLocator.LibrariesOf([Path.Combine(_root, "Steam"), Path.Combine(_root, "none"), sd]));
    }

    [Fact]
    public void Loaders_are_added_once_for_the_game_only()
    {
        var once = Proton.WithOverrides(Reg, "acr.exe", ["dwmapi", "version"]);
        Assert.StartsWith(Reg, once); // nothing else changed
        Assert.Matches("\n\n" + System.Text.RegularExpressions.Regex.Escape(Section) + " \\d+\n\"dwmapi\"=\"native,builtin\"\n\"version\"=\"native,builtin\"\n$", once);
        Assert.Equal(once, Proton.WithOverrides(once, "acr.exe", ["dwmapi", "version"]));
    }

    [Theory]
    [InlineData("\n[Zoo] 1\n\"dwmapi\"=\"x\"\n")] // the next section's values don't count
    [InlineData("")]
    public void An_existing_section_is_filled_and_the_players_choice_kept(string after)
    {
        var reg = Reg + "\n" + Section + " 1700000000\n#time=1da0000\n\"version\"=\"builtin\"\n" + after;
        var r = Proton.WithOverrides(reg, "acr.exe", ["dwmapi", "version"]);
        Assert.Contains(Section + " 1700000000\n#time=1da0000\n\"dwmapi\"=\"native,builtin\"\n\"version\"=\"builtin\"\n" + after, r);
        Assert.Equal(r, Proton.WithOverrides(r, "acr.exe", ["dwmapi", "version"]));
    }

    [Fact]
    public void Only_loaders_in_the_game_folder_are_allowed_and_the_file_keeps_its_bytes()
    {
        using var f = new FakeGame();
        var pfx = Dir("pfx");
        var reg = Path.Combine(pfx, "user.reg");
        Assert.False(Proton.AllowLoaders(f.Game, pfx)); // the game never ran
        byte[] bytes = [.. System.Text.Encoding.ASCII.GetBytes(Reg), 0x22, 0xE9, 0xFF, 0x22, 0x0A];
        File.WriteAllBytes(reg, bytes);
        Assert.False(Proton.AllowLoaders(f.Game, pfx)); // no loader there
        Assert.Equal(bytes, File.ReadAllBytes(reg));
        f.Write(Path.Combine(f.Game.Win64Dir, "dwmapi.dll"));
        Assert.True(Proton.AllowLoaders(f.Game, pfx));
        Assert.Equal(bytes, File.ReadAllBytes(reg)[..bytes.Length]);
        Assert.DoesNotContain("version", File.ReadAllText(reg));
        Assert.False(Proton.AllowLoaders(f.Game, pfx));
    }

    [Theory]
    [InlineData("acr.exe\n", "", true)]
    [InlineData("GameThread\n", "Z:\\games\\acr\\Binaries\\Win64\\acr.exe\0-flag\0", true)] // its main thread renamed
    [InlineData("acr-Win64-Shipp\n", "", true)] // cut at 15 characters
    [InlineData("reaper\n", "/home/u/.steam/reaper\0SteamLaunch\0AppId=3917090\0--\0/games/acr.exe\0", false)]
    [InlineData("python3\n", "python3\0/proton\0waitforexitandrun\0/games/acr.exe\0", false)]
    [InlineData("acrl\n", "/opt/acrl\0", false)]
    public void The_running_game_is_told_from_steams_helpers(string comm, string cmdline, bool game)
    {
        Assert.Equal(game, Proton.IsGame(comm, cmdline, ["acr", "acr-Win64-Shipping"]));
        var p = Dir("proc", "1234");
        Dir("proc", "sys"); // not a process
        File.WriteAllText(Path.Combine(p, "comm"), comm);
        File.WriteAllText(Path.Combine(p, "cmdline"), cmdline);
        Dir("proc", "99"); // ended meanwhile: no files
        Assert.Equal(game, Proton.IsRunning(["acr", "acr-Win64-Shipping"], Path.Combine(_root, "proc")));
    }

    [Fact]
    public void Steam_is_asked_first_through_the_one_that_has_the_game()
    {
        static string Order(string? root, bool flatpak, bool system) => string.Join(" ", Proton.SteamCommands("steam://x", root, flatpak, system).Select(c => c.Exe));
        Assert.Equal("steam xdg-open", Order("/home/u/.local/share/Steam/steamapps/common/ACR", false, true));
        Assert.Equal("flatpak steam xdg-open", Order(null, true, false));
        Assert.Equal("steam flatpak xdg-open", Order("/home/u/.local/share/Steam/steamapps/common/ACR", true, true));
        Assert.Equal("flatpak steam xdg-open", Order("/home/u/.var/app/com.valvesoftware.Steam/.local/share/Steam/steamapps/common/ACR", true, true));
    }
}
