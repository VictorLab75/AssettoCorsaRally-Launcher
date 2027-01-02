using AcrLauncher.Setup;

namespace AcrLauncher.Core.Tests;

/// <summary>The setup puts a new version in place whole, or leaves the one before as it was (Discord report 8SS5SM).</summary>
public sealed class FileSwapTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("acrl-swap").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    string In(string rel) => Path.Combine(_dir, rel);
    static void Write(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }

    static readonly string[] Files = ["App.dll", "App.exe", Path.Combine("tools", "new.txt"), "Zlib.dll"];

    string Stage()
    {
        foreach (var f in new[] { "App.dll", "App.exe", "Zlib.dll", "settings.txt" }) Write(In(f), "old " + f);
        var stage = FileSwap.NewStage(_dir);
        foreach (var f in Files) Write(Path.Combine(stage, f), "new " + f);
        return stage;
    }

    [Fact]
    public void Every_file_is_replaced_and_the_others_stay()
    {
        var stage = Stage();
        FileSwap.Apply(stage, _dir, Files, 0);
        FileSwap.Delete(stage);
        foreach (var f in Files) Assert.Equal("new " + f, File.ReadAllText(In(f)));
        Assert.Equal("old settings.txt", File.ReadAllText(In("settings.txt")));
        Assert.Empty(Directory.EnumerateDirectories(_dir, ".update-*"));
    }

    void AssertAsBefore()
    {
        foreach (var f in new[] { "App.dll", "App.exe", "settings.txt" }) Assert.Equal("old " + f, File.ReadAllText(In(f)));
        Assert.False(File.Exists(In(Path.Combine("tools", "new.txt"))));
    }

    [Fact]
    public void A_file_that_cant_be_put_in_place_leaves_the_version_before_whole()
    {
        var stage = Stage();
        File.Delete(In("Zlib.dll"));
        Directory.CreateDirectory(In("Zlib.dll")); // the last file's place is taken
        Assert.ThrowsAny<Exception>(() => FileSwap.Apply(stage, _dir, Files, 0));
        AssertAsBefore();
    }

    [Fact]
    public void A_file_another_program_holds_leaves_the_version_before_whole()
    {
        if (!OperatingSystem.IsWindows()) return; // elsewhere an open file can be moved
        var stage = Stage();
        using (new FileStream(In("Zlib.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => FileSwap.Apply(stage, _dir, Files, 0));
        AssertAsBefore();
        Assert.Equal("old Zlib.dll", File.ReadAllText(In("Zlib.dll")));
    }

    [Fact]
    public void What_an_earlier_setup_left_is_cleaned_up()
    {
        Write(In(Path.Combine(".update-1", "x.dll")), "left");
        var stage = FileSwap.NewStage(_dir);
        Assert.Equal([stage], Directory.EnumerateDirectories(_dir));
    }
}
