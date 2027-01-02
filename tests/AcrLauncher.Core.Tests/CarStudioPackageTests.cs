using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

public sealed class CarStudioPackageTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "acrl-studio-" + Guid.NewGuid().ToString("N"));
    string Dir => Path.Combine(_root, "CarStudio");

    public CarStudioPackageTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    sealed class Server(byte[]? file) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Asked.Add(req.RequestUri!.ToString());
            return Task.FromResult(file == null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file) });
        }
    }

    static (CarStudioPackage Package, byte[] File) Make(params (string Name, string Text)[] files)
    {
        using var ms = new MemoryStream();
        using (var br = new BrotliStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(br, TarEntryFormat.Pax))
            foreach (var (n, text) in files)
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, n) { DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)) });
        var b = ms.ToArray();
        return (new("7", b.Length, Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant(), files.Sum(f => f.Text.Length)), b);
    }

    [Fact]
    public async Task Download_installs_then_uninstall_leaves_nothing()
    {
        var (p, file) = Make(("carstudio_rt.exe", "exe"), ("studio_data.json", "{}"), ("Engine/a/b.dll", "dll"), ("../outside.txt", "no"));
        var server = new Server(file);
        Assert.Null(await p.InstallAsync(null, default, Dir, server));
        Assert.EndsWith("/releases/download/carstudio-7/CarStudio-7.tar.br", Assert.Single(server.Asked));
        Assert.True(CarStudioPackage.IsStudio(Dir));
        Assert.Equal("7", CarStudioPackage.InstalledId(Dir));
        Assert.Equal("dll", File.ReadAllText(Path.Combine(Dir, "Engine", "a", "b.dll")));
        Assert.False(File.Exists(Path.Combine(_root, "outside.txt")));
        Assert.Equal([Dir], Directory.GetFileSystemEntries(_root)); // no download or half-unpacked folder left

        CarStudioPackage.Uninstall(Dir);
        Assert.Null(CarStudioPackage.InstalledId(Dir));
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task A_bad_or_missing_download_keeps_the_installed_one()
    {
        var (old, file) = Make(("carstudio_rt.exe", "exe"), ("studio_data.json", "{}"));
        Assert.Null(await old.InstallAsync(null, default, Dir, new Server(file)));

        Assert.Contains("404", await (old with { Id = "8" }).InstallAsync(null, default, Dir, new Server(null)));
        Assert.NotNull(await (old with { Id = "8", Sha256 = new string('0', 64) }).InstallAsync(null, default, Dir, new Server(file)));
        var (empty, other) = Make(("readme.txt", "not a studio"));
        Assert.NotNull(await empty.InstallAsync(null, default, Dir, new Server(other)));
        Assert.Equal("7", CarStudioPackage.InstalledId(Dir));
        Assert.Equal([Dir], Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task A_stopped_unpacking_carries_on_without_downloading_again()
    {
        var (p, file) = Make(("carstudio_rt.exe", "exe"), ("studio_data.json", "{}"));
        using var stop = new CancellationTokenSource();
        Assert.Equal(Downloads.Cancelled, await p.InstallAsync(new OnUnpack(stop.Cancel), stop.Token, Dir, new Server(file)));
        Assert.False(Directory.Exists(Dir));
        var server = new Server(file);
        Assert.Null(await p.InstallAsync(null, default, Dir, server));
        Assert.Empty(server.Asked);
    }

    sealed class OnUnpack(Action act) : IProgress<(double Done, bool Unpacking)>
    {
        public void Report((double Done, bool Unpacking) v) { if (v.Unpacking) act(); }
    }
}

public class DeleteTests
{
    static bool NotRunning() => false;

    [Fact]
    public void Delete_removes_the_set_and_the_emptied_folders_only()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Cars", "One"), "one_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Cars", "Two"), "two_P");
        var readme = f.Write(Path.Combine(f.Game.ModsDir, "Cars", "Two", "readme.txt"));
        f.IoStoreSet(Path.Combine(f.Game.DisabledModsDir, "Off"), "off_P");

        Assert.Empty(ModStore.Delete(f.Game, [f.Mod("Cars/One/one_P")], NotRunning));
        Assert.False(Directory.Exists(Path.Combine(f.Game.ModsDir, "Cars", "One")));
        Assert.Equal([Path.GetDirectoryName(readme)!], ModStore.Delete(f.Game, [f.Mod("Cars/Two/two_P")], NotRunning));
        Assert.Equal([readme], Directory.GetFiles(Path.GetDirectoryName(readme)!));
        Assert.Empty(ModStore.Delete(f.Game, [f.Mod("Off/off_P")], NotRunning));
        Assert.Empty(f.Scan());
        Assert.True(Directory.Exists(f.Game.ModsDir));
    }

    [Fact]
    public void Delete_is_all_or_nothing_and_refused_while_the_game_runs()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "G"), "a_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "G"), "b_P");
        Assert.Throws<ModOperationException>(() => ModStore.Delete(f.Game, f.Scan(), () => true));
        using (File.Open(Path.Combine(f.Game.ModsDir, "G", "b_P.ucas"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<ModOperationException>(() => ModStore.Delete(f.Game, f.Scan(), NotRunning));
        Assert.Equal(2, f.Scan().Count);
        Assert.Equal(6, Directory.GetFiles(Path.Combine(f.Game.ModsDir, "G")).Length);
    }

    static string Ue4ssMod(FakeGame f, string name)
    {
        f.Write(Path.Combine(f.Game.Ue4ssModsDir, name, "Scripts", "main.lua"), "--");
        Ue4ssMods.SetEnabled(f.Game, name, true);
        return Path.Combine(f.Game.Ue4ssModsDir, name);
    }

    [Fact]
    public void A_ue4ss_mod_goes_with_its_folder_and_its_lines_and_the_others_stay()
    {
        using var f = new FakeGame();
        File.WriteAllText(Ue4ssMods.ModsTxt(f.Game), "; a note\nKeybinds : 1\n");
        var one = Ue4ssMod(f, "One");
        var two = Ue4ssMod(f, "OneMore");
        Ue4ssMods.SetFolder(f.Game, "One", "Debug");
        Ue4ssMods.SetFolder(f.Game, "OneMore", "Debug");
        var ro = f.Write(Path.Combine(one, "data", "keys-user.txt"));
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        f.Write(Path.Combine(f.Game.Ue4ssDir, "One.deleting", "old.txt")); // an earlier delete cut short

        Assert.True(Ue4ssMods.SizeOf(Ue4ssMods.List(f.Game).Single(m => m.Name == "One")) > 0);
        Ue4ssMods.Delete(f.Game, "One", NotRunning);

        Assert.False(Directory.Exists(one));
        Assert.False(Directory.Exists(Path.Combine(f.Game.Ue4ssDir, "One.deleting")));
        Assert.True(File.Exists(Path.Combine(two, "Scripts", "main.lua")));
        Assert.Equal(["; a note", "OneMore : 1", "Keybinds : 1"], File.ReadAllLines(Ue4ssMods.ModsTxt(f.Game)));
        Assert.Equal(["OneMore"], Ue4ssMods.ReadFolders(Ue4ssMods.FoldersTxt(f.Game)).Keys);
    }

    [Fact]
    public void A_ue4ss_mod_stays_whole_when_it_cant_be_deleted()
    {
        using var f = new FakeGame();
        var one = Ue4ssMod(f, "One");
        Assert.Throws<ModOperationException>(() => Ue4ssMods.Delete(f.Game, "One", () => true));
        if (OperatingSystem.IsWindows()) // Linux lets an open file go
            using (File.Open(Path.Combine(one, "Scripts", "main.lua"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.Throws<ModOperationException>(() => Ue4ssMods.Delete(f.Game, "One", NotRunning));
        foreach (var bad in new[] { "", ".", "..", "../Mods", "One/Scripts", "NotThere" })
            Assert.Throws<ModOperationException>(() => Ue4ssMods.Delete(f.Game, bad, NotRunning));
        Assert.True(File.Exists(Path.Combine(one, "Scripts", "main.lua")));
        Assert.True(Ue4ssMods.IsOn(f.Game, "One"));
    }

    [Fact]
    public void The_launchers_ue4ss_mods_and_acr_dailys_cant_be_deleted()
    {
        using var f = new FakeGame();
        foreach (var name in new[] { QuickLaunch.ModName, Extras.ModName, "shared", "ACRDailyGhosts" }) Ue4ssMod(f, name);
        var manifest = f.Write(Path.Combine(f.Game.Win64Dir, "ue4ss", AcrDaily.Ue4ssManifest), "{}");
        foreach (var name in new[] { QuickLaunch.ModName, Extras.ModName, "shared", "ACRDailyGhosts" })
        {
            Assert.False(Ue4ssMods.CanDelete(f.Game, name));
            Assert.Throws<ModOperationException>(() => Ue4ssMods.Delete(f.Game, name, NotRunning));
        }
        File.Delete(manifest); // ACR Daily is gone: what it left can go
        Ue4ssMods.Delete(f.Game, "ACRDailyGhosts", NotRunning);
        Assert.False(Directory.Exists(Path.Combine(f.Game.Ue4ssModsDir, "ACRDailyGhosts")));
    }

    [Fact]
    public void A_linked_ue4ss_mod_loses_only_its_link()
    {
        using var f = new FakeGame();
        var real = Path.GetDirectoryName(f.Write(Path.Combine(f.Root, "work", "main.lua")))!;
        var link = Path.Combine(f.Game.Ue4ssModsDir, "Linked");
        if (OperatingSystem.IsWindows()) // a junction: a symbolic link needs admin rights
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{real}\"") { CreateNoWindow = true })!.WaitForExit();
        else Directory.CreateSymbolicLink(link, real);
        Assert.True(Directory.Exists(link));
        Ue4ssMods.Delete(f.Game, "Linked", NotRunning);
        Assert.False(Directory.Exists(link));
        Assert.True(File.Exists(Path.Combine(real, "main.lua")));
    }

    [Fact]
    public void Favorites_and_sorting_are_saved()
    {
        var path = Path.Combine(Path.GetTempPath(), "acrl-fav-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var s = LauncherSettings.Load(path);
            s.FavoriteCars.Add("AlpineA110"); s.FavoriteStages.Add("Turini"); s.FavoriteStageFilter = "Only"; s.SetupsSort = "Class";
            s.Save();
            var r = LauncherSettings.Load(path);
            Assert.Equal(["AlpineA110"], r.FavoriteCars);
            Assert.Equal(["Turini"], r.FavoriteStages);
            Assert.Equal((null, "Only", "Class"), (r.FavoriteFilter, r.FavoriteStageFilter, r.SetupsSort));
        }
        finally { File.Delete(path); }
    }
}
