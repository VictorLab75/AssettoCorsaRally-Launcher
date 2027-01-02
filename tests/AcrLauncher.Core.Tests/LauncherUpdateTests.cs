using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;

namespace AcrLauncher.Core.Tests;

/// <summary>The launcher updating itself: which file, when, and putting it in place.</summary>
public class LauncherUpdateTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("acrl-update").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    const string Root = "https://github.com/VictorLab75/AssettoCorsaRally-Launcher/releases/download/";
    static readonly string Sha = new('A', 64);
    static UpdateCheck.Asset A(string name, string? digest = null, string root = Root, long size = 5) =>
        new() { Name = name, Url = root + "v0.2.0/" + name, Size = size, Digest = digest ?? "sha256:" + Sha };

    [Fact]
    public void Takes_the_file_of_this_system()
    {
        UpdateCheck.Asset[] all = [A("AcrLauncher-Setup-0.2.0.exe.sha256"), A("AcrLauncher-Linux-0.2.0.tar.gz"), A("AcrLauncher-Setup-0.2.0.exe")];
        Assert.Equal("AcrLauncher-Setup-0.2.0.exe", LauncherUpdate.PackageOf(all, "0.2.0", windows: true)?.Name);
        var linux = LauncherUpdate.PackageOf(all, "0.2.0", windows: false)!;
        Assert.Equal("AcrLauncher-Linux-0.2.0.tar.gz", linux.Name);
        Assert.Equal(new string('a', 64), linux.Sha256);
    }

    [Fact]
    public void Takes_nothing_it_cannot_check()
    {
        const string n = "AcrLauncher-Setup-0.2.0.exe";
        Assert.Null(LauncherUpdate.PackageOf(null, "0.2.0", true));
        Assert.Null(LauncherUpdate.PackageOf([A(n)], "0.2.1", true));
        Assert.Null(LauncherUpdate.PackageOf([A(n, "")], "0.2.0", true));
        Assert.Null(LauncherUpdate.PackageOf([A(n, "md5:" + Sha)], "0.2.0", true));
        Assert.Null(LauncherUpdate.PackageOf([A(n, size: 0)], "0.2.0", true));
        Assert.Null(LauncherUpdate.PackageOf([A(n, root: "https://example.com/")], "0.2.0", true));
    }

    [Fact]
    public void Only_an_installed_launcher_updates_itself()
    {
        Assert.False(LauncherUpdate.CanInstall(_dir)); // a build folder: the release's page instead
        File.WriteAllText(Path.Combine(_dir, OperatingSystem.IsWindows() ? "installed-files.txt" : "README-Linux.md"), "x");
        Assert.True(LauncherUpdate.CanInstall(_dir));
        Assert.Single(Directory.GetFiles(_dir)); // the trial file is gone
    }

    [Fact]
    public async Task A_file_already_there_is_not_downloaded_again()
    {
        var data = "setup"u8.ToArray();
        var p = new LauncherUpdate.Package("s.exe", "http://127.0.0.1:1/none", data.Length, Convert.ToHexStringLower(SHA256.HashData(data)));
        File.WriteAllBytes(Path.Combine(_dir, "s.exe"), data);
        Assert.Null(await LauncherUpdate.DownloadAsync(p, null, default, _dir));
        File.WriteAllBytes(Path.Combine(_dir, "s.exe"), "sETUP"u8.ToArray()); // changed since: asked for again
        Assert.NotNull(await LauncherUpdate.DownloadAsync(p, null, default, _dir));
    }

    [Fact]
    public void Old_downloads_go()
    {
        foreach (var f in new[] { "AcrLauncher-Setup-0.1.23.exe", "AcrLauncher-Linux-0.1.22.tar.gz.part", "AcrLauncher-Setup-0.1.24.exe.part", "other.txt" })
            File.WriteAllText(Path.Combine(_dir, f), "");
        LauncherUpdate.CleanUp(_dir, "0.1.23");
        Assert.Equal(["AcrLauncher-Setup-0.1.24.exe.part", "other.txt"], Directory.GetFiles(_dir).Select(Path.GetFileName).Order());
    }

    string Archive(params (string Name, string Text)[] files)
    {
        var path = Path.Combine(_dir, "a.tar.gz");
        using var gz = new GZipStream(File.Create(path), CompressionLevel.Fastest);
        using var tar = new TarWriter(gz);
        foreach (var (name, text) in files)
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)) });
        return path;
    }

    string App(params (string Name, string Text)[] files)
    {
        var app = Path.Combine(_dir, "app");
        foreach (var (name, text) in files)
        {
            var f = Path.Combine(app, name);
            Directory.CreateDirectory(Path.GetDirectoryName(f)!);
            File.WriteAllText(f, text);
        }
        return app;
    }

    [Fact]
    public void Unpacks_over_the_folder_and_keeps_what_is_not_its_own()
    {
        var app = App(("AcrLauncher", "old"), ("tools/same", "same"), ("gone.dll", "old"), ("mine.txt", "mine"), ("installed-files.txt", "AcrLauncher\ngone.dll\n../outside.txt"));
        var outside = Path.Combine(_dir, "outside.txt");
        File.WriteAllText(outside, "");
        var same = Path.Combine(app, "tools", "same");
        File.SetLastWriteTimeUtc(same, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        LauncherUpdate.Unpack(Archive(("ACR Launcher/AcrLauncher", "new"), ("ACR Launcher/tools/same", "same"), ("ACR Launcher/sub/added", "added")), app);
        Assert.Equal("new", File.ReadAllText(Path.Combine(app, "AcrLauncher")));
        Assert.Equal("added", File.ReadAllText(Path.Combine(app, "sub", "added")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(app, "mine.txt")));
        Assert.Equal(2020, File.GetLastWriteTimeUtc(same).Year); // left alone: it keeps its permissions
        Assert.False(File.Exists(Path.Combine(app, "gone.dll")));
        Assert.True(File.Exists(outside));
        Assert.False(Directory.Exists(Path.Combine(app, ".update")));
    }

    [Theory]
    [InlineData("ACR Launcher/../../evil")]
    [InlineData("elsewhere/file")]
    public void A_wrong_archive_changes_nothing(string bad)
    {
        var app = App(("AcrLauncher", "old"));
        Assert.Throws<InvalidDataException>(() => LauncherUpdate.Unpack(Archive(("ACR Launcher/AcrLauncher", "new"), (bad, "x")), app));
        Assert.Equal("old", File.ReadAllText(Path.Combine(app, "AcrLauncher")));
        Assert.False(File.Exists(Path.Combine(_dir, "evil")));
        Assert.Single(Directory.GetFileSystemEntries(app));
    }

    [Fact]
    public void A_damaged_archive_changes_nothing()
    {
        var app = App(("AcrLauncher", "old"));
        var a = Archive(("ACR Launcher/AcrLauncher", new string('n', 5000)));
        using (var f = File.OpenWrite(a)) f.SetLength(f.Length / 2);
        Assert.ThrowsAny<Exception>(() => LauncherUpdate.Unpack(a, app));
        Assert.Equal("old", File.ReadAllText(Path.Combine(app, "AcrLauncher")));
    }
}
